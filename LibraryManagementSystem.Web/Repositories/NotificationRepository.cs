using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class NotificationRepository : INotificationRepository
{
    private readonly IMongoCollection<Notification> _notifications;

    public NotificationRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _notifications = context.GetCollection<Notification>(MongoCollectionNames.Notifications);
    }

    public async Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _notifications.Find(n => n.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Notification>> GetByUserIdAsync(
        string userId,
        int limit = 50,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        var filter = unreadOnly
            ? Builders<Notification>.Filter.And(
                Builders<Notification>.Filter.Eq(n => n.UserId, userId),
                Builders<Notification>.Filter.Eq(n => n.IsRead, false))
            : Builders<Notification>.Filter.Eq(n => n.UserId, userId);

        return await _notifications.Find(filter)
            .SortByDescending(n => n.CreatedAtUtc)
            .Limit(Math.Clamp(limit, 1, 200))
            .ToListAsync(cancellationToken);
    }

    public async Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _notifications.CountDocumentsAsync(
            n => n.UserId == userId && !n.IsRead,
            cancellationToken: cancellationToken);
    }

    public async Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);
        await _notifications.InsertOneAsync(notification, cancellationToken: cancellationToken);
        return notification;
    }

    public async Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(notification);

        if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey))
        {
            var exists = await _notifications
                .Find(n => n.DeduplicationKey == notification.DeduplicationKey)
                .AnyAsync(cancellationToken);

            if (exists)
            {
                return null;
            }
        }

        try
        {
            await _notifications.InsertOneAsync(notification, cancellationToken: cancellationToken);
            return notification;
        }
        catch (MongoWriteException ex) when (ex.WriteError?.Category == ServerErrorCategory.DuplicateKey)
        {
            return null;
        }
    }

    public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default)
    {
        var update = Builders<Notification>.Update
            .Set(n => n.IsRead, true)
            .Set(n => n.ReadAtUtc, DateTime.UtcNow);

        return UpdateReadAsync(n => n.Id == id && !n.IsRead, update, cancellationToken);
    }

    public Task<bool> TryMarkAsReadForUserAsync(
        string id,
        string userId,
        DateTime readAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _) || !ObjectId.TryParse(userId, out _))
        {
            return Task.FromResult(false);
        }

        var update = Builders<Notification>.Update
            .Set(n => n.IsRead, true)
            .Set(n => n.ReadAtUtc, readAtUtc);

        return UpdateReadAsync(n => n.Id == id && n.UserId == userId && !n.IsRead, update, cancellationToken);
    }

    public async Task<long> MarkAllAsReadForUserAsync(
        string userId,
        DateTime readAtUtc,
        CancellationToken cancellationToken = default)
    {
        var update = Builders<Notification>.Update
            .Set(n => n.IsRead, true)
            .Set(n => n.ReadAtUtc, readAtUtc);

        var result = await _notifications.UpdateManyAsync(
            n => n.UserId == userId && !n.IsRead,
            update,
            cancellationToken: cancellationToken);

        return result.ModifiedCount;
    }

    private async Task<bool> UpdateReadAsync(
        System.Linq.Expressions.Expression<Func<Notification, bool>> filter,
        UpdateDefinition<Notification> update,
        CancellationToken cancellationToken)
    {
        var result = await _notifications.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }
}
