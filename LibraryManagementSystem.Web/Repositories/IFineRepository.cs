using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IFineRepository
{
    Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default);
    Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default);
    Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default);
    Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default);
    Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default);
}
