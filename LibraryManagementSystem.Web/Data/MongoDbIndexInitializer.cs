using LibraryManagementSystem.Web.Models;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// Creates unique and search-supporting indexes across all MongoDB collections.
/// Safe to invoke repeatedly; MongoDB skips indexes that already exist with matching keys.
/// </summary>
public sealed class MongoDbIndexInitializer
{
    private readonly MongoDbContext _context;
    private readonly ILogger<MongoDbIndexInitializer> _logger;

    public MongoDbIndexInitializer(MongoDbContext context, ILogger<MongoDbIndexInitializer> logger)
    {
        _context = context;
        _logger = logger;
    }

    public async Task EnsureIndexesAsync(CancellationToken cancellationToken = default)
    {
        await _context.GetCollection<User>(MongoCollectionNames.Users)
            .Indexes.CreateManyAsync(BuildUserIndexes(), cancellationToken);

        await _context.GetCollection<Book>(MongoCollectionNames.Books)
            .Indexes.CreateManyAsync(BuildBookIndexes(), cancellationToken);

        await _context.GetCollection<BorrowRequest>(MongoCollectionNames.BorrowRequests)
            .Indexes.CreateManyAsync(BuildBorrowRequestIndexes(), cancellationToken);

        var finesCollection = _context.GetCollection<Fine>(MongoCollectionNames.Fines);
        try
        {
            await finesCollection.Indexes.DropOneAsync("ix_fines_borrow_request", cancellationToken);
        }
        catch (MongoCommandException)
        {
            // Ignore when legacy non-unique index does not exist.
        }

        await finesCollection.Indexes.CreateManyAsync(BuildFineIndexes(), cancellationToken);

        await _context.GetCollection<Notification>(MongoCollectionNames.Notifications)
            .Indexes.CreateManyAsync(BuildNotificationIndexes(), cancellationToken);

        await _context.GetCollection<ActivityLog>(MongoCollectionNames.ActivityLogs)
            .Indexes.CreateManyAsync(BuildActivityLogIndexes(), cancellationToken);

        await _context.GetCollection<DigitalResource>(MongoCollectionNames.DigitalResources)
            .Indexes.CreateManyAsync(BuildDigitalResourceIndexes(), cancellationToken);

        await _context.GetCollection<Reservation>(MongoCollectionNames.Reservations)
            .Indexes.CreateManyAsync(BuildReservationIndexes(), cancellationToken);

        await _context.GetCollection<Category>(MongoCollectionNames.Categories)
            .Indexes.CreateManyAsync(BuildCategoryIndexes(), cancellationToken);

        await _context.GetCollection<Purchase>(MongoCollectionNames.Purchases)
            .Indexes.CreateManyAsync(BuildPurchaseIndexes(), cancellationToken);

        _logger.LogInformation("Ensured MongoDB indexes across all library collections.");
    }

    public static IReadOnlyList<CreateIndexModel<User>> BuildUserIndexes() =>
    [
        new CreateIndexModel<User>(
            Builders<User>.IndexKeys.Ascending(u => u.Email),
            new CreateIndexOptions { Name = "ux_users_email", Unique = true }),
        new CreateIndexModel<User>(
            Builders<User>.IndexKeys.Ascending(u => u.Role),
            new CreateIndexOptions { Name = "ix_users_role" })
    ];

    public static IReadOnlyList<CreateIndexModel<Book>> BuildBookIndexes() =>
    [
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Ascending(b => b.Isbn),
            new CreateIndexOptions { Name = "ux_books_isbn", Unique = true }),
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Ascending(b => b.Title).Ascending(b => b.Author),
            new CreateIndexOptions { Name = "ix_books_title_author" }),
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Ascending(b => b.Author),
            new CreateIndexOptions { Name = "ix_books_author" }),
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Ascending(b => b.IsArchived).Ascending(b => b.Title),
            new CreateIndexOptions { Name = "ix_books_archived_title" }),
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Ascending(b => b.Category).Ascending(b => b.AvailableCopies),
            new CreateIndexOptions { Name = "ix_books_category_available" }),
        new CreateIndexModel<Book>(
            Builders<Book>.IndexKeys.Text(b => b.Title).Text(b => b.Author).Text(b => b.Category),
            new CreateIndexOptions { Name = "tx_books_search" })
    ];

    public static IReadOnlyList<CreateIndexModel<Category>> BuildCategoryIndexes() =>
    [
        new CreateIndexModel<Category>(
            Builders<Category>.IndexKeys.Ascending(c => c.NormalizedName),
            new CreateIndexOptions { Name = "ux_categories_normalized_name", Unique = true }),
        new CreateIndexModel<Category>(
            Builders<Category>.IndexKeys.Ascending(c => c.IsActive).Ascending(c => c.Name),
            new CreateIndexOptions { Name = "ix_categories_active_name" })
    ];

    public static IReadOnlyList<CreateIndexModel<BorrowRequest>> BuildBorrowRequestIndexes() =>
    [
        new CreateIndexModel<BorrowRequest>(
            Builders<BorrowRequest>.IndexKeys.Ascending(r => r.UserId).Descending(r => r.RequestDateUtc),
            new CreateIndexOptions { Name = "ix_borrow_user_date" }),
        new CreateIndexModel<BorrowRequest>(
            Builders<BorrowRequest>.IndexKeys.Ascending(r => r.Status).Ascending(r => r.DueDateUtc),
            new CreateIndexOptions { Name = "ix_borrow_status_due" }),
        new CreateIndexModel<BorrowRequest>(
            Builders<BorrowRequest>.IndexKeys.Ascending(r => r.BookId),
            new CreateIndexOptions { Name = "ix_borrow_book" })
    ];

    public static IReadOnlyList<CreateIndexModel<Fine>> BuildFineIndexes() =>
    [
        new CreateIndexModel<Fine>(
            Builders<Fine>.IndexKeys.Ascending(f => f.UserId).Ascending(f => f.IsPaid),
            new CreateIndexOptions { Name = "ix_fines_user_paid" }),
        new CreateIndexModel<Fine>(
            Builders<Fine>.IndexKeys.Ascending(f => f.BorrowRequestId),
            new CreateIndexOptions { Name = "ux_fines_borrow_request", Unique = true })
    ];

    public static IReadOnlyList<CreateIndexModel<Notification>> BuildNotificationIndexes() =>
    [
        new CreateIndexModel<Notification>(
            Builders<Notification>.IndexKeys
                .Ascending(n => n.UserId)
                .Ascending(n => n.IsRead)
                .Descending(n => n.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_notifications_user_read_date" }),
        new CreateIndexModel<Notification>(
            Builders<Notification>.IndexKeys.Ascending(n => n.DeduplicationKey),
            new CreateIndexOptions { Name = "ux_notifications_dedup_key", Unique = true, Sparse = true })
    ];

    public static IReadOnlyList<CreateIndexModel<ActivityLog>> BuildActivityLogIndexes() =>
    [
        new CreateIndexModel<ActivityLog>(
            Builders<ActivityLog>.IndexKeys.Descending(l => l.TimestampUtc),
            new CreateIndexOptions { Name = "ix_activity_timestamp" }),
        new CreateIndexModel<ActivityLog>(
            Builders<ActivityLog>.IndexKeys.Ascending(l => l.EntityType).Ascending(l => l.EntityId),
            new CreateIndexOptions { Name = "ix_activity_entity" })
    ];

    public static IReadOnlyList<CreateIndexModel<DigitalResource>> BuildDigitalResourceIndexes() =>
    [
        new CreateIndexModel<DigitalResource>(
            Builders<DigitalResource>.IndexKeys.Ascending(r => r.BookId).Descending(r => r.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_digital_resources_book_created" })
    ];

    public static IReadOnlyList<CreateIndexModel<Reservation>> BuildReservationIndexes() =>
    [
        new CreateIndexModel<Reservation>(
            Builders<Reservation>.IndexKeys
                .Ascending(r => r.BookId)
                .Ascending(r => r.Status)
                .Ascending(r => r.CreatedAtUtc)
                .Ascending(r => r.Id),
            new CreateIndexOptions { Name = "ix_reservations_book_status_created" }),
        new CreateIndexModel<Reservation>(
            Builders<Reservation>.IndexKeys
                .Ascending(r => r.UserId)
                .Descending(r => r.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_reservations_user_created" }),
        new CreateIndexModel<Reservation>(
            Builders<Reservation>.IndexKeys
                .Ascending(r => r.Status)
                .Ascending(r => r.ExpiresAtUtc),
            new CreateIndexOptions { Name = "ix_reservations_status_expires" }),
        new CreateIndexModel<Reservation>(
            Builders<Reservation>.IndexKeys
                .Ascending(r => r.UserId)
                .Ascending(r => r.BookId),
            new CreateIndexOptions<Reservation>
            {
                Name = "ux_reservations_active_user_book",
                Unique = true,
                PartialFilterExpression = Builders<Reservation>.Filter.In(
                    r => r.Status,
                    [ReservationStatus.Waiting, ReservationStatus.Ready])
            })
    ];

    public static IReadOnlyList<CreateIndexModel<Purchase>> BuildPurchaseIndexes() =>
    [
        new CreateIndexModel<Purchase>(
            Builders<Purchase>.IndexKeys.Ascending(p => p.Reference),
            new CreateIndexOptions { Name = "ux_purchases_reference", Unique = true }),
        new CreateIndexModel<Purchase>(
            Builders<Purchase>.IndexKeys.Ascending(p => p.UserId).Descending(p => p.CreatedAtUtc),
            new CreateIndexOptions { Name = "ix_purchases_user_date" }),
        new CreateIndexModel<Purchase>(
            Builders<Purchase>.IndexKeys.Ascending(p => p.Status).Descending(p => p.CompletedAtUtc),
            new CreateIndexOptions { Name = "ix_purchases_status_date" }),
        new CreateIndexModel<Purchase>(
            Builders<Purchase>.IndexKeys.Ascending(p => p.UserId).Ascending(p => p.ResourceId),
            new CreateIndexOptions<Purchase>
            {
                Name = "ux_purchases_user_resource_paid",
                Unique = true,
                PartialFilterExpression = Builders<Purchase>.Filter.Eq(p => p.Status, PurchaseStatus.Paid)
            })
    ];
}
