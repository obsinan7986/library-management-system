using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Enforces borrowing rules, atomic copy-safe approvals, cancellations, rejections, and domain event publishing.
/// </summary>
public sealed class BorrowService : IBorrowService
{
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IUserRepository _userRepository;
    private readonly IFineRepository _fineRepository;
    private readonly IActivityLogRepository _activityLogRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<FineSettings> _fineSettings;
    private readonly ILogger<BorrowService> _logger;
    private readonly IReservationRepository? _reservationRepository;
    private readonly IReservationService? _reservationService;
    private readonly IDigitalResourceRepository? _digitalResourceRepository;

    public BorrowService(
        IBorrowRequestRepository borrowRequestRepository,
        IBookRepository bookRepository,
        IUserRepository userRepository,
        IFineRepository fineRepository,
        IActivityLogRepository activityLogRepository,
        IEventPublisher eventPublisher,
        ILogger<BorrowService> logger,
        TimeProvider? timeProvider = null,
        IOptions<FineSettings>? fineSettings = null,
        IReservationRepository? reservationRepository = null,
        IReservationService? reservationService = null,
        IDigitalResourceRepository? digitalResourceRepository = null)
    {
        _borrowRequestRepository = borrowRequestRepository;
        _bookRepository = bookRepository;
        _userRepository = userRepository;
        _fineRepository = fineRepository;
        _activityLogRepository = activityLogRepository;
        _eventPublisher = eventPublisher;
        _logger = logger;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _fineSettings = fineSettings ?? Options.Create(new FineSettings());
        _reservationRepository = reservationRepository;
        _reservationService = reservationService;
        _digitalResourceRepository = digitalResourceRepository;
    }

    public async Task<ServiceResult<BorrowRequest>> RequestBorrowAsync(
        string studentUserId,
        string bookId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;

        var student = await _userRepository.GetByIdAsync(studentUserId, cancellationToken);
        if (student is null || !student.IsActive)
        {
            return ServiceResult<BorrowRequest>.Fail("Your account is deactivated and cannot request books.");
        }

        if (await _borrowRequestRepository.HasOverdueByUserAsync(studentUserId, now, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You cannot request a book while you have an overdue loan.");
        }

        if (await _fineRepository.HasUnpaidByUserAsync(studentUserId, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You cannot request a book while you have an unpaid fine.");
        }

        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null || book.IsArchived)
        {
            return ServiceResult<BorrowRequest>.Fail("This book is not available in the active catalog.");
        }

        if (_reservationRepository is not null)
        {
            var activeReservation = await _reservationRepository.GetActiveForUserAndBookAsync(
                studentUserId,
                bookId,
                cancellationToken);

            if (activeReservation?.Status == ReservationStatus.Ready)
            {
                return ServiceResult<BorrowRequest>.Fail(
                    "You have a Ready reservation for this book. Please borrow it from My Reservations to fulfill your hold.");
            }

            if (activeReservation?.Status == ReservationStatus.Waiting)
            {
                return ServiceResult<BorrowRequest>.Fail(
                    "You already have a Waiting reservation in the queue for this book.");
            }
        }

        var isDigitalOnlyBook = book.TotalCopies == 0
            && _digitalResourceRepository is not null
            && (await _digitalResourceRepository.GetByBookIdAsync(book.Id, cancellationToken)).Count > 0;

        if (!isDigitalOnlyBook && book.AvailableCopies <= 0)
        {
            return ServiceResult<BorrowRequest>.Fail("No available copies remain for this book. You can reserve it instead.");
        }

        if (await _borrowRequestRepository.HasPendingOrApprovedForBookAsync(studentUserId, bookId, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You already have a pending or approved request for this book.");
        }

        var activeCount = await _borrowRequestRepository.CountPendingOrApprovedByUserAsync(studentUserId, cancellationToken);
        if (activeCount >= IBorrowService.MaxActiveOrPendingRequests)
        {
            return ServiceResult<BorrowRequest>.Fail(
                $"You can have at most {IBorrowService.MaxActiveOrPendingRequests} pending or approved book requests at one time.");
        }

        var request = new BorrowRequest
        {
            BookId = book.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Pending,
            RequestDateUtc = now,
            IsDigitalLoan = isDigitalOnlyBook
        };

        await _borrowRequestRepository.CreateAsync(request, cancellationToken);

        await _eventPublisher.PublishAsync(
            new BookRequested(request.Id, book.Id, book.Title, student.Id, student.FullName),
            cancellationToken);

        _logger.LogInformation("Student {StudentId} requested book {BookId} (Request {RequestId}).", student.Id, book.Id, request.Id);
        return ServiceResult<BorrowRequest>.Success(request);
    }

    public async Task<ServiceResult> CancelRequestAsync(
        string requestId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;

        var existing = await _borrowRequestRepository.GetByIdAsync(requestId, cancellationToken);
        if (existing is null || !string.Equals(existing.UserId, studentUserId, StringComparison.Ordinal))
        {
            return ServiceResult.Fail("Borrow request was not found.");
        }

        var cancelled = await _borrowRequestRepository.TryCancelPendingAsync(requestId, studentUserId, now, cancellationToken);
        if (!cancelled)
        {
            return ServiceResult.Fail("Only pending requests can be cancelled.");
        }

        if (!string.IsNullOrWhiteSpace(existing.ReservationId) && _reservationService is not null)
        {
            await _reservationService.PromoteNextWaitingOrReleaseHeldCopyAsync(existing.BookId, now, cancellationToken);
        }

        await _activityLogRepository.CreateAsync(new ActivityLog
        {
            ActorUserId = studentUserId,
            Action = "RequestCancelled",
            EntityType = nameof(BorrowRequest),
            EntityId = requestId,
            Details = $"Student cancelled pending borrow request '{requestId}'.",
            TimestampUtc = now
        }, cancellationToken);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult<BorrowRequest>> ApproveRequestAsync(
        string requestId,
        string librarianUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;
        var dueDateUtc = now.AddDays(IBorrowService.LoanDurationDays);

        var request = await _borrowRequestRepository.GetByIdAsync(requestId, cancellationToken);
        if (request is null)
        {
            return ServiceResult<BorrowRequest>.Fail("Borrow request was not found.");
        }

        if (request.Status != BorrowRequestStatus.Pending)
        {
            return ServiceResult<BorrowRequest>.Fail("This borrow request has already been processed.");
        }

        var student = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);
        if (student is null || !student.IsActive)
        {
            return ServiceResult<BorrowRequest>.Fail("Cannot approve because the student account is deactivated.");
        }

        var book = await _bookRepository.GetByIdAsync(request.BookId, cancellationToken);
        if (book is null || book.IsArchived)
        {
            return ServiceResult<BorrowRequest>.Fail("Cannot approve because the book is archived or missing.");
        }

        var usesHeldCopy = !string.IsNullOrWhiteSpace(request.ReservationId);
        var isDigitalLoan = request.IsDigitalLoan
            || (book.TotalCopies == 0
                && _digitalResourceRepository is not null
                && (await _digitalResourceRepository.GetByBookIdAsync(book.Id, cancellationToken)).Count > 0);

        if (isDigitalLoan)
        {
            // Digital-only loans do not consume a physical copy.
        }
        else if (usesHeldCopy)
        {
            var consumed = await _bookRepository.TryConsumeHeldCopyAsync(book.Id, cancellationToken);
            if (!consumed)
            {
                return ServiceResult<BorrowRequest>.Fail("The held reservation copy for this request is no longer available.");
            }
        }
        else
        {
            var decremented = await _bookRepository.TryDecrementAvailableCopiesAsync(book.Id, cancellationToken);
            if (!decremented)
            {
                return ServiceResult<BorrowRequest>.Fail("No available copies remain for this book.");
            }
        }

        var approved = await _borrowRequestRepository.TryApprovePendingAsync(
            request.Id,
            librarianUserId,
            now,
            dueDateUtc,
            now,
            cancellationToken);

        if (!approved)
        {
            if (!isDigitalLoan)
            {
                if (usesHeldCopy)
                {
                    await _bookRepository.TryIncrementHeldCopiesAsync(book.Id, cancellationToken);
                }
                else
                {
                    await _bookRepository.TryIncrementAvailableCopiesAsync(book.Id, cancellationToken);
                }
            }

            return ServiceResult<BorrowRequest>.Fail("This borrow request has already been processed.");
        }

        request.Status = BorrowRequestStatus.Approved;
        request.BorrowDateUtc = now;
        request.DueDateUtc = dueDateUtc;
        request.ReviewedByUserId = librarianUserId;
        request.ReviewedAtUtc = now;

        await _eventPublisher.PublishAsync(
            new RequestApproved(request.Id, book.Id, book.Title, student.Id, student.FullName, librarianUserId, dueDateUtc),
            cancellationToken);

        _logger.LogInformation("Librarian {LibrarianId} approved request {RequestId} for book {BookId}.", librarianUserId, request.Id, book.Id);
        return ServiceResult<BorrowRequest>.Success(request);
    }

    public async Task<ServiceResult> RejectRequestAsync(
        string requestId,
        string librarianUserId,
        string reason,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return ServiceResult.Fail("Please provide a reason for rejecting this request.");
        }

        var trimmedReason = reason.Trim();
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;

        var request = await _borrowRequestRepository.GetByIdAsync(requestId, cancellationToken);
        if (request is null)
        {
            return ServiceResult.Fail("Borrow request was not found.");
        }

        if (request.Status != BorrowRequestStatus.Pending)
        {
            return ServiceResult.Fail("This borrow request has already been processed.");
        }

        var rejected = await _borrowRequestRepository.TryRejectPendingAsync(
            request.Id,
            librarianUserId,
            trimmedReason,
            now,
            cancellationToken);

        if (!rejected)
        {
            return ServiceResult.Fail("This borrow request has already been processed.");
        }

        if (!string.IsNullOrWhiteSpace(request.ReservationId) && _reservationService is not null)
        {
            await _reservationService.PromoteNextWaitingOrReleaseHeldCopyAsync(request.BookId, now, cancellationToken);
        }

        var book = await _bookRepository.GetByIdAsync(request.BookId, cancellationToken);
        var student = await _userRepository.GetByIdAsync(request.UserId, cancellationToken);

        await _eventPublisher.PublishAsync(
            new RequestRejected(
                request.Id,
                request.BookId,
                book?.Title ?? "Book",
                request.UserId,
                student?.FullName ?? "Student",
                librarianUserId,
                trimmedReason),
            cancellationToken);

        _logger.LogInformation("Librarian {LibrarianId} rejected request {RequestId}.", librarianUserId, request.Id);
        return ServiceResult.Success();
    }

    public async Task<IReadOnlyList<BorrowRequestSummary>> GetStudentBorrowingsAsync(
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;
        var requests = await _borrowRequestRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        return await EnrichAsync(requests, now, cancellationToken);
    }

    public async Task<IReadOnlyList<BorrowRequestSummary>> GetPendingRequestsAsync(
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = utcNow ?? _timeProvider.GetUtcNow().UtcDateTime;
        var requests = await _borrowRequestRepository.GetByStatusAsync(BorrowRequestStatus.Pending, cancellationToken);
        return await EnrichAsync(requests, now, cancellationToken);
    }

    private async Task<IReadOnlyList<BorrowRequestSummary>> EnrichAsync(
        IReadOnlyList<BorrowRequest> requests,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return Array.Empty<BorrowRequestSummary>();
        }

        var bookCache = new Dictionary<string, Book?>(StringComparer.Ordinal);
        var userCache = new Dictionary<string, User?>(StringComparer.Ordinal);
        var results = new List<BorrowRequestSummary>(requests.Count);
        var dailyRate = _fineSettings.Value.DailyRateKes;

        foreach (var req in requests)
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

            var isOverdue = req.IsOverdueAt(utcNow);
            var daysLateEat = req.Status == BorrowRequestStatus.Approved
                ? TimeZoneHelper.CalculateDaysLateEat(req.DueDateUtc, utcNow)
                : req.Status == BorrowRequestStatus.ReturnRequested && req.ReturnRequestedAtUtc.HasValue
                    ? TimeZoneHelper.CalculateDaysLateEat(req.DueDateUtc, req.ReturnRequestedAtUtc.Value)
                    : 0;
            var accruedKes = daysLateEat * dailyRate;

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
                isOverdue,
                daysLateEat,
                accruedKes,
                req.RequestDateUtc,
                req.BorrowDateUtc,
                req.DueDateUtc,
                req.ReturnDateUtc,
                req.RejectionReason,
                req.CancelledAtUtc,
                req.ExtensionCount,
                req.ExtensionReason,
                req.ExtendedAtUtc,
                HasUnpaidFine: false,
                ReservationId: req.ReservationId,
                IsDigitalLoan: req.IsDigitalLoan || (book?.TotalCopies == 0),
                ReturnRequestedAtUtc: req.ReturnRequestedAtUtc));
        }

        return results;
    }
}
