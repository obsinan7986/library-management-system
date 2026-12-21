using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IActivityLogRepository
{
    Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default);
    Task<PagedResult<ActivityLog>> GetPagedAsync(
        string? action = null,
        string? entityType = null,
        int page = 1,
        int pageSize = 15,
        CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default);
    Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default);
}
