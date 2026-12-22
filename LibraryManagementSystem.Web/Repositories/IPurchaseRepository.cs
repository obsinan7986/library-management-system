using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IPurchaseRepository
{
    Task<Purchase?> GetByIdAsync(string id, CancellationToken cancellationToken = default);

    Task<Purchase?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Purchase>> GetAllAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Purchase>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Purchase>> GetPaidByUserIdAsync(string userId, CancellationToken cancellationToken = default);

    Task<bool> HasPaidPurchaseAsync(string userId, string resourceId, CancellationToken cancellationToken = default);

    Task<Purchase?> GetLatestPendingAsync(string userId, string resourceId, CancellationToken cancellationToken = default);

    Task<Purchase> CreateAsync(Purchase purchase, CancellationToken cancellationToken = default);

    Task<bool> TryMarkPaidAsync(
        string purchaseId,
        string userId,
        DateTime completedAtUtc,
        CancellationToken cancellationToken = default);

    Task<bool> TryMarkFailedAsync(
        string purchaseId,
        string userId,
        string? failureReason,
        DateTime completedAtUtc,
        CancellationToken cancellationToken = default);
}
