using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public sealed record ReservationSummary(
    string Id,
    string BookId,
    string BookTitle,
    string BookAuthor,
    string BookIsbn,
    int BookAvailableCopies,
    int BookHeldCopies,
    int BookTotalCopies,
    string StudentId,
    string StudentName,
    string StudentEmail,
    ReservationStatus Status,
    int? QueuePosition,
    DateTime CreatedAtUtc,
    DateTime? ReadyAtUtc,
    DateTime? ExpiresAtUtc,
    DateTime? FulfilledAtUtc,
    string? FulfilledBorrowRequestId,
    DateTime? CancelledAtUtc,
    DateTime? ExpiredAtUtc);

public sealed record BookQueueOverview(
    string BookId,
    string BookTitle,
    string BookAuthor,
    string BookIsbn,
    int AvailableCopies,
    int HeldCopies,
    int TotalCopies,
    int ReadyCount,
    int WaitingCount,
    DateTime? EarliestExpiryUtc);

public sealed record BookQueueDetails(
    Book Book,
    IReadOnlyList<ReservationSummary> ReadyHolds,
    IReadOnlyList<ReservationSummary> WaitingQueue,
    IReadOnlyList<ReservationSummary> History);

public sealed record StudentBookReservationState(
    Reservation? ActiveReservation,
    int? QueuePosition,
    int WaitingCount);

public interface IReservationService
{
    public const int DefaultMaxActiveReservations = 3;
    public const int DefaultHoldDurationHours = 48;

    Task<ServiceResult<Reservation>> CreateReservationAsync(
        string studentUserId,
        string bookId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> CancelReservationAsync(
        string reservationId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<BorrowRequest>> FulfillReservationAsync(
        string reservationId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<bool> TryAllocateReturnedCopyAsync(
        string bookId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<int> PromoteWaitingFromHeldCopiesAsync(
        string bookId,
        int heldSlotsAdded,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<Reservation?> PromoteNextWaitingOrReleaseHeldCopyAsync(
        string bookId,
        DateTime utcNow,
        CancellationToken cancellationToken = default);

    Task<int> ProcessExpiredReservationsAsync(
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ReservationSummary>> GetStudentReservationsAsync(
        string studentUserId,
        CancellationToken cancellationToken = default);

    Task<StudentBookReservationState> GetStudentBookReservationStateAsync(
        string studentUserId,
        string bookId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BookQueueOverview>> GetQueueOverviewsAsync(
        CancellationToken cancellationToken = default);

    Task<BookQueueDetails?> GetBookQueueAsync(
        string bookId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, int>> GetWaitingCountsByBookIdsAsync(
        IEnumerable<string> bookIds,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, Reservation>> GetActiveByStudentGroupedByBookAsync(
        string studentUserId,
        CancellationToken cancellationToken = default);
}
