using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Handles atomic book returns, EAT calendar-date late fine creation, overdue detection, and fine settlement.
/// </summary>
public sealed class ReturnAndFineService : IReturnAndFineService
{
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IUserRepository _userRepository;
    private readonly IFineRepository _fineRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<FineSettings> _fineSettings;
    private readonly ILogger<ReturnAndFineService> _logger;
    private readonly IReservationService? _reservationService;

    public ReturnAndFineService(
        IBorrowRequestRepository borrowRequestRepository,
        IBookRepository bookRepository,
        IUserRepository userRepository,
        IFineRepository fineRepository,
        IActivityLogRepository activityLogRepository,
        IEventPublisher eventPublisher,
        TimeProvider timeProvider,
        IOptions<FineSettings> fineSettings,
        ILogger<ReturnAndFineService> logger,
        IReservationService? reservationService = null)
    {
        _borrowRequestRepository = borrowRequestRepository;
        _bookRepository = bookRepository;
        _userRepository = userRepository;
        _fineRepository = fineRepository;
        _activityLogRepository = activityLogRepository;
        _eventPublisher = eventPublisher;
        _timeProvider = timeProvider;
        _fineSettings = fineSettings;
        _logger = logger;
        _reservationService = reservationService;
    }

    public async Task<IReadOnlyList<BorrowRequestSummary>> SearchActiveLoansAsync(
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var activeRequests = await _borrowRequestRepository.GetByStatusAsync(BorrowRequestStatus.Approved, cancellationToken);

        var bookCache = new Dictionary<string, Book?>(StringComparer.Ordinal);
        var userCache = new Dictionary<string, User?>(StringComparer.Ordinal);
        var unpaidFineCache = new Dictionary<string, bool>(StringComparer.Ordinal);
        var dailyRate = _fineSettings.Value.DailyRateKes;
        var results = new List<BorrowRequestSummary>();
        var term = query?.Trim();

        foreach (var req in activeRequests)
        {
            if (!bookCache.TryGetValue(req.BookId, out var book))
            {
                book = await _bookRepository.GetByIdAsync(req.BookId, cancellationToken);
                bookCache[req.BookId] = book;
            }

            if (!userCache.TryGetValue(req.UserId, out var student))
            {
                student = await _userRepository.GetByIdAsync(req.UserId, cancellationToken);
                userCache[req.UserId] = student;
            }

            if (!string.IsNullOrWhiteSpace(term))
            {
                var matches =
                    (book?.Title.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (book?.Author.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (book?.Isbn.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (student?.FullName.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false) ||
                    (student?.Email.Contains(term, StringComparison.OrdinalIgnoreCase) ?? false);

                if (!matches)
                {
                    continue;
                }
            }

            if (!unpaidFineCache.TryGetValue(req.UserId, out var hasUnpaidFine))
            {
                hasUnpaidFine = await _fineRepository.HasUnpaidByUserAsync(req.UserId, cancellationToken);
                unpaidFineCache[req.UserId] = hasUnpaidFine;
            }

            var daysLateEat = TimeZoneHelper.CalculateDaysLateEat(req.DueDateUtc, now);
            results.Add(new BorrowRequestSummary(
                req.Id,
                req.BookId,
                book?.Title ?? "Unknown Book",
                book?.Author ?? "Unknown Author",
                book?.Isbn ?? string.Empty,
                book?.AvailableCopies ?? 0,
                book?.TotalCopies ?? 0,
                req.UserId,
                student?.FullName ?? "Unknown Student",
                student?.Email ?? string.Empty,
                req.Status,
                req.IsOverdueAt(now),
                daysLateEat,
                daysLateEat * dailyRate,
                req.RequestDateUtc,
                req.BorrowDateUtc,
                req.DueDateUtc,
                req.ReturnDateUtc,
                req.RejectionReason,
                req.CancelledAtUtc,
                req.ExtensionCount,
                req.ExtensionReason,
                req.ExtendedAtUtc,
                hasUnpaidFine));
        }

        return results.OrderBy(r => r.DueDateUtc ?? DateTime.MaxValue).ToList();
    }

    public async Task<ServiceResult<ReturnOutcome>> ReturnBookAsync(
        string requestId,
        string librarianUserId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;

        var request = await _borrowRequestRepository.GetByIdAsync(requestId, cancellationToken);
        if (request is null)
        {
            return ServiceResult<ReturnOutcome>.Fail("Borrow record was not found.");
        }

        if (request.Status != BorrowRequestStatus.Approved)
        {
            return ServiceResult<ReturnOutcome>.Fail("This loan has already been returned or is not active.");
        }

        var returned = await _borrowRequestRepository.TryReturnApprovedAsync(
            request.Id,
            librarianUserId,
            now,
            cancellationToken);

        if (!returned)
        {
            return ServiceResult<ReturnOutcome>.Fail("This loan has already been returned.");
        }

        if (_reservationService is not null)
        {
            await _reservationService.TryAllocateReturnedCopyAsync(request.BookId, now, cancellationToken);
        }
        else
        {
            await _bookRepository.TryIncrementAvailableCopiesAsync(request.BookId, cancellationToken);
        }

        request.Status = BorrowRequestStatus.Returned;
        request.ReturnDateUtc = now;
        request.ReturnedByUserId = librarianUserId;

        var book = await _bookRepository.GetByIdAsync(request.BookId, cancellationToken);
        var student = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
        var bookTitle = book?.Title ?? "Book";
        var studentName = student?.FullName ?? "Student";

        await _eventPublisher.PublishAsync(
            new BookReturned(request.Id, request.BookId, bookTitle, request.UserId, studentName, now),
            cancellationToken);

        var daysLateEat = TimeZoneHelper.CalculateDaysLateEat(request.DueDateUtc, now);
        Fine? createdFine = null;

        if (daysLateEat > 0)
        {
            var existingFine = await _fineRepository.GetByBorrowRequestIdAsync(request.Id, cancellationToken);
            if (existingFine is null)
            {
                var settings = _fineSettings.Value;
                var amount = daysLateEat * settings.DailyRateKes;

                createdFine = new Fine
                {
                    BorrowRequestId = request.Id,
                    UserId = request.UserId,
                    Amount = amount,
                    Currency = settings.Currency,
                    Reason = $"Returned '{bookTitle}' {daysLateEat} day(s) late (due {TimeZoneHelper.FormatEastAfrica(request.DueDateUtc, "MMM dd, yyyy")}).",
                    IsPaid = false,
                    IsWaived = false,
                    IssuedAtUtc = now
                };

                try
                {
                    await _fineRepository.CreateAsync(createdFine, cancellationToken);

                    await _eventPublisher.PublishAsync(
                        new FineCreated(
                            createdFine.Id,
                            request.Id,
                            request.UserId,
                            studentName,
                            createdFine.Amount,
                            createdFine.Reason),
                        cancellationToken);
                }
                catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
                {
                    // Concurrent fine insertion hit ux_fines_borrow_request; reuse the existing fine without failing the return.
                    createdFine = await _fineRepository.GetByBorrowRequestIdAsync(request.Id, cancellationToken);
                }
            }
        }

        _logger.LogInformation(
            "Librarian {LibrarianId} recorded return for request {RequestId} ({DaysLate} day(s) late).",
            librarianUserId,
            request.Id,
            daysLateEat);

        return ServiceResult<ReturnOutcome>.Success(new ReturnOutcome(request, createdFine, daysLateEat));
    }

    public async Task<ServiceResult<BorrowRequest>> ExtendDueDateAsync(
        string requestId,
        int extensionDays,
        string reason,
        string librarianUserId,
        CancellationToken cancellationToken = default)
    {
        if (extensionDays < 1 || extensionDays > IReturnAndFineService.MaxExtensionDays)
        {
            return ServiceResult<BorrowRequest>.Fail(
                $"Extension duration must be between 1 and {IReturnAndFineService.MaxExtensionDays} days.");
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return ServiceResult<BorrowRequest>.Fail("Please provide a reason for extending the due date.");
        }

        var trimmedReason = reason.Trim();
        if (trimmedReason.Length > 200)
        {
            return ServiceResult<BorrowRequest>.Fail("Extension reason cannot exceed 200 characters.");
        }

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var request = await _borrowRequestRepository.GetByIdAsync(requestId, cancellationToken);
        if (request is null || request.Status != BorrowRequestStatus.Approved || !request.DueDateUtc.HasValue)
        {
            return ServiceResult<BorrowRequest>.Fail("Only active approved loans can be extended.");
        }

        if (request.ExtensionCount >= IReturnAndFineService.MaxExtensionsPerLoan || request.ExtendedAtUtc.HasValue)
        {
            return ServiceResult<BorrowRequest>.Fail("This loan has already used its maximum of 1 due-date extension.");
        }

        if (request.IsOverdueAt(now) || TimeZoneHelper.CalculateDaysLateEat(request.DueDateUtc, now) > 0)
        {
            return ServiceResult<BorrowRequest>.Fail("Overdue loans cannot be extended. Please record the book return instead.");
        }

        if (await _fineRepository.HasUnpaidByUserAsync(request.UserId, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("Cannot extend due date while the student has an unpaid fine.");
        }

        var previousDueDateUtc = request.DueDateUtc.Value;
        var newDueDateUtc = previousDueDateUtc.AddDays(extensionDays);

        var updated = await _borrowRequestRepository.TryExtendDueDateAsync(
            request.Id,
            previousDueDateUtc,
            newDueDateUtc,
            trimmedReason,
            librarianUserId,
            now,
            cancellationToken);

        if (!updated)
        {
            return ServiceResult<BorrowRequest>.Fail("Unable to extend this loan because it was modified or already extended.");
        }

        // Keep ReturnDateUtc automatic (null until return) and reset the 2-day due reminder marker.
        request.DueDateUtc = newDueDateUtc;
        request.ExtensionCount = 1;
        request.ExtensionReason = trimmedReason;
        request.ExtendedByUserId = librarianUserId;
        request.ExtendedAtUtc = now;
        request.DueSoonNotifiedAtUtc = null;

        var book = await _bookRepository.GetByIdAsync(request.BookId, cancellationToken);
        var student = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        await _eventPublisher.PublishAsync(
            new DueDateExtended(
                request.Id,
                request.BookId,
                book?.Title ?? "Book",
                request.UserId,
                student?.FullName ?? "Student",
                librarianUserId,
                previousDueDateUtc,
                newDueDateUtc,
                extensionDays,
                trimmedReason),
            cancellationToken);

        _logger.LogInformation(
            "Librarian {LibrarianId} extended due date for loan {RequestId} by {ExtensionDays} day(s).",
            librarianUserId,
            request.Id,
            extensionDays);

        return ServiceResult<BorrowRequest>.Success(request);
    }

    public async Task<int> ProcessOverdueLoansAsync(CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var overdueLoans = await _borrowRequestRepository.GetUnnotifiedOverdueAsync(now, cancellationToken);

        var notifiedCount = 0;
        foreach (var loan in overdueLoans)
        {
            var claimed = await _borrowRequestRepository.TryMarkOverdueNotifiedAsync(loan.Id, now, cancellationToken);
            if (!claimed || !loan.DueDateUtc.HasValue)
            {
                continue;
            }

            var book = await _bookRepository.GetByIdAsync(loan.BookId, cancellationToken);
            var student = await _userRepository.GetByIdAsync(loan.UserId, cancellationToken);

            await _eventPublisher.PublishAsync(
                new BookOverdue(
                    loan.Id,
                    loan.BookId,
                    book?.Title ?? "Book",
                    loan.UserId,
                    student?.FullName ?? "Student",
                    loan.DueDateUtc.Value),
                cancellationToken);

            notifiedCount++;
        }

        if (notifiedCount > 0)
        {
            _logger.LogInformation("Published BookOverdue for {Count} newly overdue loan(s).", notifiedCount);
        }

        return notifiedCount;
    }

    public async Task<IReadOnlyList<FineSummary>> GetStudentFinesAsync(
        string studentUserId,
        CancellationToken cancellationToken = default)
    {
        var fines = await _fineRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        return await EnrichFinesAsync(fines, cancellationToken);
    }

    public async Task<IReadOnlyList<FineSummary>> GetFinesAsync(
        string? statusFilter = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var allFines = await _fineRepository.GetAllAsync(cancellationToken);
        IEnumerable<Fine> filtered = allFines;

        if (string.Equals(statusFilter, "unpaid", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(f => !f.IsPaid && !f.IsWaived);
        }
        else if (string.Equals(statusFilter, "paid", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(f => f.IsPaid);
        }
        else if (string.Equals(statusFilter, "waived", StringComparison.OrdinalIgnoreCase))
        {
            filtered = filtered.Where(f => f.IsWaived);
        }

        var enriched = await EnrichFinesAsync(filtered.ToList(), cancellationToken);
        if (!string.IsNullOrWhiteSpace(query))
        {
            var term = query.Trim();
            enriched = enriched
                .Where(f =>
                    f.StudentName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    f.StudentEmail.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    f.BookTitle.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                    f.Reason.Contains(term, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        return enriched;
    }

    public async Task<ServiceResult> MarkFinePaidAsync(
        string fineId,
        string librarianUserId,
        CancellationToken cancellationToken = default)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var fine = await _fineRepository.GetByIdAsync(fineId, cancellationToken);
        if (fine is null)
        {
            return ServiceResult.Fail("Fine record was not found.");
        }

        var marked = await _fineRepository.TryMarkPaidAsync(fineId, librarianUserId, now, cancellationToken);
        if (!marked)
        {
            return ServiceResult.Fail("This fine has already been settled.");
        }

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = librarianUserId,
            Action = "FinePaid",
            EntityType = nameof(Fine),
            EntityId = fine.Id,
            Details = $"Marked fine {fine.Id} ({fine.Currency} {fine.Amount:N2}) as paid.",
            TimestampUtc = now
        }, cancellationToken);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult> WaiveFineAsync(
        string fineId,
        string adminUserId,
        string reason,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ServiceResult.Fail("Please provide a reason for waiving this fine.");
        }

        var trimmedReason = reason.Trim();
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var fine = await _fineRepository.GetByIdAsync(fineId, cancellationToken);
        if (fine is null)
        {
            return ServiceResult.Fail("Fine record was not found.");
        }

        var waived = await _fineRepository.TryWaiveAsync(fineId, adminUserId, trimmedReason, now, cancellationToken);
        if (!waived)
        {
            return ServiceResult.Fail("This fine has already been settled.");
        }

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = adminUserId,
            Action = "FineWaived",
            EntityType = nameof(Fine),
            EntityId = fine.Id,
            Details = $"Admin waived fine {fine.Id} ({fine.Currency} {fine.Amount:N2}). Reason: {trimmedReason}",
            TimestampUtc = now
        }, cancellationToken);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult> MakeLoanOverdueForDevelopmentAsync(
        string requestId,
        int daysPastDue = 3,
        CancellationToken cancellationToken = default)
    {
        var safeDays = Math.Clamp(daysPastDue, 1, 60);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var pastDueUtc = now.AddDays(-safeDays);

        var updated = await _borrowRequestRepository.TrySetDueDateForDevelopmentAsync(
            requestId,
            pastDueUtc,
            cancellationToken);

        if (!updated)
        {
            return ServiceResult.Fail("Could not update due date (loan may no longer be active).");
        }

        await ProcessOverdueLoansAsync(cancellationToken);
        return ServiceResult.Success();
    }

    private async Task<IReadOnlyList<FineSummary>> EnrichFinesAsync(
        IReadOnlyList<Fine> fines,
        CancellationToken cancellationToken)
    {
        if (fines.Count == 0)
        {
            return Array.Empty<FineSummary>();
        }

        var requestCache = new Dictionary<string, BorrowRequest?>(StringComparer.Ordinal);
        var bookCache = new Dictionary<string, Book?>(StringComparer.Ordinal);
        var userCache = new Dictionary<string, User?>(StringComparer.Ordinal);
        var summaries = new List<FineSummary>(fines.Count);

        foreach (var fine in fines)
        {
            if (!requestCache.TryGetValue(fine.BorrowRequestId, out var req))
            {
                req = await _borrowRequestRepository.GetByIdAsync(fine.BorrowRequestId, cancellationToken);
                requestCache[fine.BorrowRequestId] = req;
            }

            Book? book = null;
            if (req is not null && !bookCache.TryGetValue(req.BookId, out book))
            {
                book = await _bookRepository.GetByIdAsync(req.BookId, cancellationToken);
                bookCache[req.BookId] = book;
            }

            if (!userCache.TryGetValue(fine.UserId, out var student))
            {
                student = await _userRepository.GetByIdAsync(fine.UserId, cancellationToken);
                userCache[fine.UserId] = student;
            }

            summaries.Add(new FineSummary(
                fine.Id,
                fine.BorrowRequestId,
                book?.Title ?? "Library Book",
                fine.UserId,
                student?.FullName ?? "Unknown Student",
                student?.Email ?? string.Empty,
                fine.Amount,
                fine.Currency,
                fine.Reason,
                fine.IsPaid,
                fine.IsWaived,
                fine.IsSettled,
                fine.IssuedAtUtc,
                fine.PaidAtUtc,
                fine.WaivedAtUtc,
                fine.WaiveReason));
        }

        return summaries;
    }
}
