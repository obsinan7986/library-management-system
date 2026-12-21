using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IReservationRepository
{
    Task<Reservation?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Reservation>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Reservation>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Reservation>> GetActiveByBookIdAsync(string bookId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Reservation>> GetAllActiveAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Reservation>> GetExpiredReadyAsync(DateTime asOfUtc, CancellationToken cancellationToken = default);
    Task<Reservation?> GetActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default);
    Task<bool> HasActiveForBookAsync(string bookId, CancellationToken cancellationToken = default);
    Task<bool> HasActiveForUserAndBookAsync(string userId, string bookId, CancellationToken cancellationToken = default);
    Task<long> CountActiveByUserAsync(string userId, CancellationToken cancellationToken = default);
    Task<long> CountWaitingByBookAsync(string bookId, CancellationToken cancellationToken = default);
    Task<Reservation> CreateAsync(Reservation reservation, CancellationToken cancellationToken = default);
    Task<Reservation?> TryPromoteOldestWaitingToReadyAsync(
        string bookId,
        DateTime readyAtUtc,
        DateTime expiresAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryFulfillReadyAsync(
        string reservationId,
        string studentUserId,
        DateTime fulfilledAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> SetFulfilledBorrowRequestIdAsync(
        string reservationId,
        string borrowRequestId,
        CancellationToken cancellationToken = default);
    Task<bool> TryRevertFulfilledToReadyAsync(
        string reservationId,
        CancellationToken cancellationToken = default);
    Task<Reservation?> TryCancelActiveAndReturnPreviousAsync(
        string reservationId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryExpireReadyAsync(
        string reservationId,
        DateTime expiredAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}
