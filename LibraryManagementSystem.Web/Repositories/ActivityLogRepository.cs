using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class ActivityLogRepository : IActivityLogRepository
{
    private readonly IMongoCollection<ActivityLog> _logs;

    public ActivityLogRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _logs = context.GetCollection<ActivityLog>(MongoCollectionNames.ActivityLogs);
    }

    public async Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        return await _logs.Find(l => l.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
    {
        return await _logs.Find(FilterDefinition<ActivityLog>.Empty)
            .SortByDescending(l => l.TimestampUtc)
            .Limit(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<PagedResult<ActivityLog>> GetPagedAsync(
        string? action = null,
        string? entityType = null,
        int page = 1,
        int pageSize = 15,
        CancellationToken cancellationToken = default)
    {
        var safePageSize = Math.Clamp(pageSize, 1, 100);
        var safePage = Math.Max(1, page);

        var filters = new List<FilterDefinition<ActivityLog>>();
        if (!string.IsNullOrWhiteSpace(action))
        {
            filters.Add(Builders<ActivityLog>.Filter.Eq(l => l.Action, action.Trim()));
        }
        if (!string.IsNullOrWhiteSpace(entityType))
        {
            filters.Add(Builders<ActivityLog>.Filter.Eq(l => l.EntityType, entityType.Trim()));
        }

        var filter = filters.Count == 0
            ? FilterDefinition<ActivityLog>.Empty
            : Builders<ActivityLog>.Filter.And(filters);

        var totalCount = await _logs.CountDocumentsAsync(filter, cancellationToken: cancellationToken);
        var totalPages = Math.Max(1, (int)Math.Ceiling((double)totalCount / safePageSize));
        if (safePage > totalPages)
        {
            safePage = totalPages;
        }

        var items = await _logs.Find(filter)
            .SortByDescending(l => l.TimestampUtc)
            .Skip((safePage - 1) * safePageSize)
            .Limit(safePageSize)
            .ToListAsync(cancellationToken);

        return new PagedResult<ActivityLog>(items, totalCount, safePage, safePageSize);
    }

    public async Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default)
    {
        var actions = await _logs.Distinct(l => l.Action, FilterDefinition<ActivityLog>.Empty, cancellationToken: cancellationToken)
            .ToListAsync(cancellationToken);

        return actions.Where(a => !string.IsNullOrWhiteSpace(a)).OrderBy(a => a).ToList();
    }

    public async Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default)
    {
        var entities = await _logs.Distinct(l => l.EntityType, FilterDefinition<ActivityLog>.Empty, cancellationToken: cancellationToken)
            .ToListAsync(cancellationToken);

        return entities.Where(e => !string.IsNullOrWhiteSpace(e)).OrderBy(e => e).ToList();
    }

    public async Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default)
    {
        return await _logs.Find(l => l.ActorUserId == actorUserId)
            .SortByDescending(l => l.TimestampUtc)
            .Limit(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default)
    {
        return await _logs.Find(l => l.EntityType == entityType && l.EntityId == entityId)
            .SortByDescending(l => l.TimestampUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(log);
        await _logs.InsertOneAsync(log, cancellationToken: cancellationToken);
        return log;
    }
}
