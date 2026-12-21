using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Manages FIFO book reservations, atomic copy holds, fulfillment into borrow requests, cancellations, and hold expiry.
/// </summary>
public sealed class ReservationService : IReservationService
{
    private readonly IReservationRepository _reservationRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IUserRepository _userRepository;
    private readonly IFineRepository _fineRepository;
    private readonly IEventPublisher _eventPublisher;
    private readonly IOptions<ReservationSettings> _reservationSettings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<ReservationService> _logger;

    public ReservationService(
        IReservationRepository reservationRepository,
        IBookRepository bookRepository,
        IBorrowRequestRepository borrowRequestRepository,
        IUserRepository userRepository,
        IFineRepository fineRepository,
        IEventPublisher eventPublisher,
        IOptions<ReservationSettings> reservationSettings,
        TimeProvider timeProvider,
        ILogger<ReservationService> logger)
    {
        _reservationRepository = reservationRepository;
        _bookRepository = bookRepository;
        _borrowRequestRepository = borrowRequestRepository;
        _userRepository = userRepository;
        _fineRepository = fineRepository;
        _eventPublisher = eventPublisher;
        _reservationSettings = reservationSettings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<ServiceResult<Reservation>> CreateReservationAsync(
        string studentUserId,
        string bookId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow ?? _timeProvider.GetUtcNow().UtcDateTime);
        var maxActive = GetMaxActiveReservations();

        var student = await _userRepository.GetByIdAsync(studentUserId, cancellationToken);
        if (student is null || !student.IsActive)
        {
            return ServiceResult<Reservation>.Fail("Your account is deactivated and cannot reserve books.");
        }

        if (await _borrowRequestRepository.HasOverdueByUserAsync(studentUserId, now, cancellationToken))
        {
            return ServiceResult<Reservation>.Fail("You cannot reserve a book while you have an overdue loan.");
        }

        if (await _fineRepository.HasUnpaidByUserAsync(studentUserId, cancellationToken))
        {
            return ServiceResult<Reservation>.Fail("You cannot reserve a book while you have an unpaid fine.");
        }

        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null || book.IsArchived)
        {
            return ServiceResult<Reservation>.Fail("This book is not available in the active catalog.");
        }

        if (book.AvailableCopies > 0)
        {
            return ServiceResult<Reservation>.Fail("Copies are currently available. Please borrow this book directly instead of reserving it.");
        }

        if (await _borrowRequestRepository.HasPendingOrApprovedForBookAsync(studentUserId, bookId, cancellationToken))
        {
            return ServiceResult<Reservation>.Fail("You already have an active loan or pending borrow request for this book.");
        }

        if (await _reservationRepository.HasActiveForUserAndBookAsync(studentUserId, bookId, cancellationToken))
        {
            return ServiceResult<Reservation>.Fail("You already have an active reservation for this book.");
        }

        var activeCount = await _reservationRepository.CountActiveByUserAsync(studentUserId, cancellationToken);
        if (activeCount >= maxActive)
        {
            return ServiceResult<Reservation>.Fail($"You can have at most {maxActive} active reservations at one time.");
        }

        var reservation = new Reservation
        {
            BookId = book.Id,
            UserId = student.Id,
            Status = ReservationStatus.Waiting,
            CreatedAtUtc = now
        };

        try
        {
            await _reservationRepository.CreateAsync(reservation, cancellationToken);
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return ServiceResult<Reservation>.Fail("You already have an active reservation for this book.");
        }

        // Guard against concurrent inserts exceeding max active reservations on standalone MongoDB deployments.
        var userReservations = await _reservationRepository.GetByUserIdAsync(student.Id, cancellationToken);
        var activeOrdered = userReservations
            .Where(r => r.IsActive)
            .OrderBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var ownRank = activeOrdered.FindIndex(r => string.Equals(r.Id, reservation.Id, StringComparison.Ordinal));
        if (ownRank >= maxActive)
        {
            await _reservationRepository.DeleteAsync(reservation.Id, cancellationToken);
            return ServiceResult<Reservation>.Fail($"You can have at most {maxActive} active reservations at one time.");
        }

        var queuePosition = await CalculateWaitingPositionAsync(book.Id, reservation.Id, cancellationToken) ?? 1;

        await _eventPublisher.PublishAsync(
            new ReservationCreated(reservation.Id, book.Id, book.Title, student.Id, student.FullName, queuePosition),
            cancellationToken);

        _logger.LogInformation(
            "Student {StudentId} reserved book {BookId} (Reservation {ReservationId}, Queue #{QueuePosition}).",
            student.Id,
            book.Id,
            reservation.Id,
            queuePosition);

        return ServiceResult<Reservation>.Success(reservation);
    }

    public async Task<ServiceResult> CancelReservationAsync(
        string reservationId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow ?? _timeProvider.GetUtcNow().UtcDateTime);

        var previous = await _reservationRepository.TryCancelActiveAndReturnPreviousAsync(
            reservationId,
            studentUserId,
            now,
            cancellationToken);

        if (previous is null)
        {
            var existing = await _reservationRepository.GetByIdAsync(reservationId, cancellationToken);
            if (existing is null || !string.Equals(existing.UserId, studentUserId, StringComparison.Ordinal))
            {
                return ServiceResult.Fail("Reservation was not found.");
            }

            return ServiceResult.Fail("Only Waiting or Ready reservations can be cancelled.");
        }

        // If a Ready reservation held a copy, pass it atomically to the next waiting student or release it to Available.
        Reservation? promoted = null;
        if (previous.Status == ReservationStatus.Ready)
        {
            promoted = await AdvanceQueueOrReleaseCopyCoreAsync(previous.BookId, now, cancellationToken);
        }

        var book = await _bookRepository.GetByIdAsync(previous.BookId, cancellationToken);
        var student = await _userRepository.GetByIdAsync(previous.UserId, cancellationToken);
        var bookTitle = book?.Title ?? "Book";
        var studentName = student?.FullName ?? "Student";

        await _eventPublisher.PublishAsync(
            new ReservationCancelled(previous.Id, previous.BookId, bookTitle, previous.UserId, studentName, previous.Status, now),
            cancellationToken);

        if (promoted is not null)
        {
            await PublishReservationReadyAsync(promoted, bookTitle, cancellationToken);
        }

        _logger.LogInformation(
            "Student {StudentId} cancelled {PreviousStatus} reservation {ReservationId} for book {BookId}.",
            studentUserId,
            previous.Status,
            previous.Id,
            previous.BookId);

        return ServiceResult.Success();
    }

    public async Task<ServiceResult<BorrowRequest>> FulfillReservationAsync(
        string reservationId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow ?? _timeProvider.GetUtcNow().UtcDateTime);

        var reservation = await _reservationRepository.GetByIdAsync(reservationId, cancellationToken);
        if (reservation is null || !string.Equals(reservation.UserId, studentUserId, StringComparison.Ordinal))
        {
            return ServiceResult<BorrowRequest>.Fail("Reservation was not found.");
        }

        if (reservation.Status != ReservationStatus.Ready)
        {
            return ServiceResult<BorrowRequest>.Fail("Only Ready reservations can be fulfilled by borrowing.");
        }

        if (reservation.IsExpiredAt(now))
        {
            await ExpireSingleReservationAsync(reservation.Id, now, cancellationToken);
            return ServiceResult<BorrowRequest>.Fail("Your reservation hold has expired and can no longer be fulfilled.");
        }

        var student = await _userRepository.GetByIdAsync(studentUserId, cancellationToken);
        if (student is null || !student.IsActive)
        {
            return ServiceResult<BorrowRequest>.Fail("Your account is deactivated and cannot request books.");
        }

        if (await _borrowRequestRepository.HasOverdueByUserAsync(studentUserId, now, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You cannot borrow this reserved book while you have an overdue loan.");
        }

        if (await _fineRepository.HasUnpaidByUserAsync(studentUserId, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You cannot borrow this reserved book while you have an unpaid fine.");
        }

        var book = await _bookRepository.GetByIdAsync(reservation.BookId, cancellationToken);
        if (book is null || book.IsArchived)
        {
            return ServiceResult<BorrowRequest>.Fail("This book is not available in the active catalog.");
        }

        if (await _borrowRequestRepository.HasPendingOrApprovedForBookAsync(studentUserId, book.Id, cancellationToken))
        {
            return ServiceResult<BorrowRequest>.Fail("You already have a pending or approved borrow request for this book.");
        }

        var activeBorrowCount = await _borrowRequestRepository.CountPendingOrApprovedByUserAsync(studentUserId, cancellationToken);
        if (activeBorrowCount >= IBorrowService.MaxActiveOrPendingRequests)
        {
            return ServiceResult<BorrowRequest>.Fail(
                $"You can have at most {IBorrowService.MaxActiveOrPendingRequests} pending or approved book requests at one time.");
        }

        var fulfilled = await _reservationRepository.TryFulfillReadyAsync(reservation.Id, studentUserId, now, cancellationToken);
        if (!fulfilled)
        {
            await ExpireSingleReservationAsync(reservation.Id, now, cancellationToken);
            return ServiceResult<BorrowRequest>.Fail("This reservation is no longer ready or has already been processed.");
        }

        var borrowRequest = new BorrowRequest
        {
            BookId = book.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Pending,
            RequestDateUtc = now,
            ReservationId = reservation.Id,
            Notes = "Fulfilled from Ready reservation."
        };

        try
        {
            await _borrowRequestRepository.CreateAsync(borrowRequest, cancellationToken);
        }
        catch
        {
            await _reservationRepository.TryRevertFulfilledToReadyAsync(reservation.Id, cancellationToken);
            throw;
        }

        await _reservationRepository.SetFulfilledBorrowRequestIdAsync(reservation.Id, borrowRequest.Id, cancellationToken);

        await _eventPublisher.PublishAsync(
            new BookRequested(borrowRequest.Id, book.Id, book.Title, student.Id, student.FullName),
            cancellationToken);

        await _eventPublisher.PublishAsync(
            new ReservationFulfilled(reservation.Id, borrowRequest.Id, book.Id, book.Title, student.Id, student.FullName, now),
            cancellationToken);

        _logger.LogInformation(
            "Student {StudentId} fulfilled reservation {ReservationId} with borrow request {BorrowRequestId}.",
            student.Id,
            reservation.Id,
            borrowRequest.Id);

        return ServiceResult<BorrowRequest>.Success(borrowRequest);
    }

    public async Task<bool> TryAllocateReturnedCopyAsync(
        string bookId,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow);

        // Elevate HeldCopies directly without touching AvailableCopies so no outsider can borrow the returned copy first.
        var reservedSlot = await _bookRepository.TryIncrementHeldCopiesAsync(bookId, cancellationToken);
        if (!reservedSlot)
        {
            _logger.LogWarning("Could not allocate returned copy for book {BookId}: total copy limit already reached.", bookId);
            return false;
        }

        var promoted = await PromoteNextWaitingOrReleaseHeldCopyAsync(bookId, now, cancellationToken);
        return promoted is not null;
    }

    public async Task<int> PromoteWaitingFromHeldCopiesAsync(
        string bookId,
        int heldSlotsAdded,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        if (heldSlotsAdded <= 0)
        {
            return 0;
        }

        var now = NormalizeUtc(utcNow);
        var promotedCount = 0;

        for (var i = 0; i < heldSlotsAdded; i++)
        {
            var promoted = await PromoteNextWaitingOrReleaseHeldCopyAsync(bookId, now, cancellationToken);
            if (promoted is not null)
            {
                promotedCount++;
            }
        }

        return promotedCount;
    }

    public async Task<Reservation?> PromoteNextWaitingOrReleaseHeldCopyAsync(
        string bookId,
        DateTime utcNow,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow);
        var promoted = await AdvanceQueueOrReleaseCopyCoreAsync(bookId, now, cancellationToken);

        if (promoted is not null)
        {
            var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
            await PublishReservationReadyAsync(promoted, book?.Title ?? "Book", cancellationToken);
        }

        return promoted;
    }

    public async Task<int> ProcessExpiredReservationsAsync(
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default)
    {
        var now = NormalizeUtc(utcNow ?? _timeProvider.GetUtcNow().UtcDateTime);
        var expiredCandidates = await _reservationRepository.GetExpiredReadyAsync(now, cancellationToken);

        var expiredCount = 0;
        foreach (var candidate in expiredCandidates)
        {
            if (await ExpireSingleReservationAsync(candidate.Id, now, cancellationToken))
            {
                expiredCount++;
            }
        }

        if (expiredCount > 0)
        {
            _logger.LogInformation("Expired {Count} Ready reservation(s) and advanced queues.", expiredCount);
        }

        return expiredCount;
    }

    public async Task<IReadOnlyList<ReservationSummary>> GetStudentReservationsAsync(
        string studentUserId,
        CancellationToken cancellationToken = default)
    {
        var reservations = await _reservationRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        if (reservations.Count == 0)
        {
            return Array.Empty<ReservationSummary>();
        }

        var bookIds = reservations.Select(r => r.BookId).Distinct(StringComparer.Ordinal).ToList();
        var bookCache = new Dictionary<string, Book?>(StringComparer.Ordinal);
        var waitingPositions = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var bookId in bookIds)
        {
            bookCache[bookId] = await _bookRepository.GetByIdAsync(bookId, cancellationToken);

            var active = await _reservationRepository.GetActiveByBookIdAsync(bookId, cancellationToken);
            var waiting = active
                .Where(r => r.Status == ReservationStatus.Waiting)
                .OrderBy(r => r.CreatedAtUtc)
                .ThenBy(r => r.Id, StringComparer.Ordinal)
                .ToList();

            for (var i = 0; i < waiting.Count; i++)
            {
                waitingPositions[waiting[i].Id] = i + 1;
            }
        }

        var student = await _userRepository.GetByIdAsync(studentUserId, cancellationToken);

        return reservations
            .OrderBy(r => r.Status switch
            {
                ReservationStatus.Ready => 0,
                ReservationStatus.Waiting => 1,
                _ => 2
            })
            .ThenByDescending(r => r.CreatedAtUtc)
            .Select(r =>
            {
                var book = bookCache.GetValueOrDefault(r.BookId);
                int? queuePos = r.Status == ReservationStatus.Waiting && waitingPositions.TryGetValue(r.Id, out var pos)
                    ? pos
                    : null;

                return MapSummary(r, book, student, queuePos);
            })
            .ToList();
    }

    public async Task<StudentBookReservationState> GetStudentBookReservationStateAsync(
        string studentUserId,
        string bookId,
        CancellationToken cancellationToken = default)
    {
        var activeForBook = await _reservationRepository.GetActiveByBookIdAsync(bookId, cancellationToken);
        var waiting = activeForBook
            .Where(r => r.Status == ReservationStatus.Waiting)
            .OrderBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var studentActive = string.IsNullOrWhiteSpace(studentUserId)
            ? null
            : activeForBook.FirstOrDefault(r => string.Equals(r.UserId, studentUserId, StringComparison.Ordinal));

        int? queuePosition = null;
        if (studentActive?.Status == ReservationStatus.Waiting)
        {
            var idx = waiting.FindIndex(r => string.Equals(r.Id, studentActive.Id, StringComparison.Ordinal));
            if (idx >= 0)
            {
                queuePosition = idx + 1;
            }
        }

        return new StudentBookReservationState(studentActive, queuePosition, waiting.Count);
    }

    public async Task<IReadOnlyList<BookQueueOverview>> GetQueueOverviewsAsync(
        CancellationToken cancellationToken = default)
    {
        var activeReservations = await _reservationRepository.GetAllActiveAsync(cancellationToken);
        if (activeReservations.Count == 0)
        {
            return Array.Empty<BookQueueOverview>();
        }

        var results = new List<BookQueueOverview>();
        foreach (var group in activeReservations.GroupBy(r => r.BookId, StringComparer.Ordinal))
        {
            var book = await _bookRepository.GetByIdAsync(group.Key, cancellationToken);
            if (book is null)
            {
                continue;
            }

            var ready = group.Where(r => r.Status == ReservationStatus.Ready).ToList();
            var waiting = group.Where(r => r.Status == ReservationStatus.Waiting).ToList();
            var earliestExpiry = ready
                .Where(r => r.ExpiresAtUtc.HasValue)
                .OrderBy(r => r.ExpiresAtUtc!.Value)
                .Select(r => r.ExpiresAtUtc)
                .FirstOrDefault();

            results.Add(new BookQueueOverview(
                book.Id,
                book.Title,
                book.Author,
                book.Isbn,
                book.AvailableCopies,
                book.HeldCopies,
                book.TotalCopies,
                ready.Count,
                waiting.Count,
                earliestExpiry));
        }

        return results
            .OrderByDescending(o => o.ReadyCount)
            .ThenByDescending(o => o.WaitingCount)
            .ThenBy(o => o.BookTitle, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<BookQueueDetails?> GetBookQueueAsync(
        string bookId,
        CancellationToken cancellationToken = default)
    {
        var book = await _bookRepository.GetByIdAsync(bookId, cancellationToken);
        if (book is null)
        {
            return null;
        }

        var allReservations = await _reservationRepository.GetByBookIdAsync(bookId, cancellationToken);
        var userCache = new Dictionary<string, User?>(StringComparer.Ordinal);

        async Task<User?> GetUserAsync(string userId)
        {
            if (!userCache.TryGetValue(userId, out var user))
            {
                user = await _userRepository.GetByIdAsync(userId, cancellationToken);
                userCache[userId] = user;
            }

            return user;
        }

        var readyList = allReservations
            .Where(r => r.Status == ReservationStatus.Ready)
            .OrderBy(r => r.ExpiresAtUtc ?? DateTime.MaxValue)
            .ThenBy(r => r.ReadyAtUtc ?? r.CreatedAtUtc)
            .ToList();

        var waitingList = allReservations
            .Where(r => r.Status == ReservationStatus.Waiting)
            .OrderBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var historyList = allReservations
            .Where(r => !r.IsActive)
            .OrderByDescending(r => r.FulfilledAtUtc ?? r.CancelledAtUtc ?? r.ExpiredAtUtc ?? r.CreatedAtUtc)
            .ToList();

        var readySummaries = new List<ReservationSummary>(readyList.Count);
        foreach (var r in readyList)
        {
            readySummaries.Add(MapSummary(r, book, await GetUserAsync(r.UserId), null));
        }

        var waitingSummaries = new List<ReservationSummary>(waitingList.Count);
        for (var i = 0; i < waitingList.Count; i++)
        {
            waitingSummaries.Add(MapSummary(waitingList[i], book, await GetUserAsync(waitingList[i].UserId), i + 1));
        }

        var historySummaries = new List<ReservationSummary>(historyList.Count);
        foreach (var r in historyList)
        {
            historySummaries.Add(MapSummary(r, book, await GetUserAsync(r.UserId), null));
        }

        return new BookQueueDetails(book, readySummaries, waitingSummaries, historySummaries);
    }

    public async Task<IReadOnlyDictionary<string, int>> GetWaitingCountsByBookIdsAsync(
        IEnumerable<string> bookIds,
        CancellationToken cancellationToken = default)
    {
        var ids = bookIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        if (ids.Count == 0)
        {
            return new Dictionary<string, int>(StringComparer.Ordinal);
        }

        var allActive = await _reservationRepository.GetAllActiveAsync(cancellationToken);
        var idSet = ids.ToHashSet(StringComparer.Ordinal);

        return allActive
            .Where(r => r.Status == ReservationStatus.Waiting && idSet.Contains(r.BookId))
            .GroupBy(r => r.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
    }

    public async Task<IReadOnlyDictionary<string, Reservation>> GetActiveByStudentGroupedByBookAsync(
        string studentUserId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(studentUserId))
        {
            return new Dictionary<string, Reservation>(StringComparer.Ordinal);
        }

        var reservations = await _reservationRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        return reservations
            .Where(r => r.IsActive)
            .GroupBy(r => r.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    private async Task<bool> ExpireSingleReservationAsync(
        string reservationId,
        DateTime nowUtc,
        CancellationToken cancellationToken)
    {
        var expired = await _reservationRepository.TryExpireReadyAsync(reservationId, nowUtc, cancellationToken);
        if (!expired)
        {
            return false;
        }

        var reservation = await _reservationRepository.GetByIdAsync(reservationId, cancellationToken);
        if (reservation is null)
        {
            return true;
        }

        var promoted = await AdvanceQueueOrReleaseCopyCoreAsync(reservation.BookId, nowUtc, cancellationToken);

        var book = await _bookRepository.GetByIdAsync(reservation.BookId, cancellationToken);
        var student = await _userRepository.GetByIdAsync(reservation.UserId, cancellationToken);
        var bookTitle = book?.Title ?? "Book";
        var studentName = student?.FullName ?? "Student";

        await _eventPublisher.PublishAsync(
            new ReservationExpired(reservation.Id, reservation.BookId, bookTitle, reservation.UserId, studentName, nowUtc),
            cancellationToken);

        if (promoted is not null)
        {
            await PublishReservationReadyAsync(promoted, bookTitle, cancellationToken);
        }

        return true;
    }

    private async Task<Reservation?> AdvanceQueueOrReleaseCopyCoreAsync(
        string bookId,
        DateTime utcNow,
        CancellationToken cancellationToken)
    {
        var expiresAtUtc = utcNow.AddHours(GetHoldDurationHours());
        var promoted = await _reservationRepository.TryPromoteOldestWaitingToReadyAsync(
            bookId,
            utcNow,
            expiresAtUtc,
            cancellationToken);

        if (promoted is null)
        {
            await _bookRepository.TryReleaseHeldCopyToAvailableAsync(bookId, cancellationToken);
        }

        return promoted;
    }

    private async Task PublishReservationReadyAsync(
        Reservation promoted,
        string bookTitle,
        CancellationToken cancellationToken)
    {
        var nextStudent = await _userRepository.GetByIdAsync(promoted.UserId, cancellationToken);
        var readyAt = promoted.ReadyAtUtc ?? NormalizeUtc(_timeProvider.GetUtcNow().UtcDateTime);
        var expiresAt = promoted.ExpiresAtUtc ?? readyAt.AddHours(GetHoldDurationHours());

        await _eventPublisher.PublishAsync(
            new ReservationReady(
                promoted.Id,
                promoted.BookId,
                bookTitle,
                promoted.UserId,
                nextStudent?.FullName ?? "Student",
                readyAt,
                expiresAt),
            cancellationToken);
    }

    private async Task<int?> CalculateWaitingPositionAsync(
        string bookId,
        string reservationId,
        CancellationToken cancellationToken)
    {
        var active = await _reservationRepository.GetActiveByBookIdAsync(bookId, cancellationToken);
        var waiting = active
            .Where(r => r.Status == ReservationStatus.Waiting)
            .OrderBy(r => r.CreatedAtUtc)
            .ThenBy(r => r.Id, StringComparer.Ordinal)
            .ToList();

        var index = waiting.FindIndex(r => string.Equals(r.Id, reservationId, StringComparison.Ordinal));
        return index >= 0 ? index + 1 : null;
    }

    private int GetHoldDurationHours()
    {
        var configured = _reservationSettings.Value.HoldDurationHours;
        return configured > 0 ? configured : IReservationService.DefaultHoldDurationHours;
    }

    private int GetMaxActiveReservations()
    {
        var configured = _reservationSettings.Value.MaxActiveReservations;
        return configured > 0 ? configured : IReservationService.DefaultMaxActiveReservations;
    }

    private static DateTime NormalizeUtc(DateTime value)
    {
        return value.Kind == DateTimeKind.Utc
            ? value
            : DateTime.SpecifyKind(value, DateTimeKind.Utc);
    }

    private static ReservationSummary MapSummary(
        Reservation r,
        Book? book,
        User? student,
        int? queuePosition)
    {
        return new ReservationSummary(
            r.Id,
            r.BookId,
            book?.Title ?? "Unknown Book",
            book?.Author ?? "Unknown Author",
            book?.Isbn ?? string.Empty,
            book?.AvailableCopies ?? 0,
            book?.HeldCopies ?? 0,
            book?.TotalCopies ?? 0,
            r.UserId,
            student?.FullName ?? "Unknown Student",
            student?.Email ?? string.Empty,
            r.Status,
            queuePosition,
            r.CreatedAtUtc,
            r.ReadyAtUtc,
            r.ExpiresAtUtc,
            r.FulfilledAtUtc,
            r.FulfilledBorrowRequestId,
            r.CancelledAtUtc,
            r.ExpiredAtUtc);
    }
}
