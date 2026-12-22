using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class PurchaseRepository : IPurchaseRepository
{
    private readonly IMongoCollection<Purchase> _purchases;

    public PurchaseRepository(MongoDbContext context)
    {
        _purchases = context.GetCollection<Purchase>(MongoCollectionNames.Purchases);
    }

    public async Task<Purchase?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _purchases.Find(p => p.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Purchase?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(reference))
        {
            return null;
        }

        return await _purchases.Find(p => p.Reference == reference.Trim()).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Purchase>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _purchases.Find(Builders<Purchase>.Filter.Empty)
            .SortByDescending(p => p.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Purchase>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(userId, out _))
        {
            return Array.Empty<Purchase>();
        }

        return await _purchases.Find(p => p.UserId == userId)
            .SortByDescending(p => p.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Purchase>> GetPaidByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(userId, out _))
        {
            return Array.Empty<Purchase>();
        }

        return await _purchases.Find(p => p.UserId == userId && p.Status == PurchaseStatus.Paid)
            .SortByDescending(p => p.CompletedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<bool> HasPaidPurchaseAsync(string userId, string resourceId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(userId, out _) || !ObjectId.TryParse(resourceId, out _))
        {
            return false;
        }

        var filter = Builders<Purchase>.Filter.And(
            Builders<Purchase>.Filter.Eq(p => p.UserId, userId),
            Builders<Purchase>.Filter.Eq(p => p.ResourceId, resourceId),
            Builders<Purchase>.Filter.Eq(p => p.Status, PurchaseStatus.Paid));

        return await _purchases.Find(filter).AnyAsync(cancellationToken);
    }

    public async Task<Purchase?> GetLatestPendingAsync(string userId, string resourceId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(userId, out _) || !ObjectId.TryParse(resourceId, out _))
        {
            return null;
        }

        var filter = Builders<Purchase>.Filter.And(
            Builders<Purchase>.Filter.Eq(p => p.UserId, userId),
            Builders<Purchase>.Filter.Eq(p => p.ResourceId, resourceId),
            Builders<Purchase>.Filter.Eq(p => p.Status, PurchaseStatus.Pending));

        return await _purchases.Find(filter)
            .SortByDescending(p => p.CreatedAtUtc)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Purchase> CreateAsync(Purchase purchase, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(purchase);
        await _purchases.InsertOneAsync(purchase, cancellationToken: cancellationToken);
        return purchase;
    }

    public async Task<bool> TryMarkPaidAsync(
        string purchaseId,
        string userId,
        DateTime completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(purchaseId, out _) || !ObjectId.TryParse(userId, out _))
        {
            return false;
        }

        var filter = Builders<Purchase>.Filter.And(
            Builders<Purchase>.Filter.Eq(p => p.Id, purchaseId),
            Builders<Purchase>.Filter.Eq(p => p.UserId, userId),
            Builders<Purchase>.Filter.Eq(p => p.Status, PurchaseStatus.Pending));

        var update = Builders<Purchase>.Update
            .Set(p => p.Status, PurchaseStatus.Paid)
            .Set(p => p.FailureReason, (string?)null)
            .Set(p => p.CompletedAtUtc, completedAtUtc);

        var result = await _purchases.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryMarkFailedAsync(
        string purchaseId,
        string userId,
        string? failureReason,
        DateTime completedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(purchaseId, out _) || !ObjectId.TryParse(userId, out _))
        {
            return false;
        }

        var filter = Builders<Purchase>.Filter.And(
            Builders<Purchase>.Filter.Eq(p => p.Id, purchaseId),
            Builders<Purchase>.Filter.Eq(p => p.UserId, userId),
            Builders<Purchase>.Filter.Eq(p => p.Status, PurchaseStatus.Pending));

        var update = Builders<Purchase>.Update
            .Set(p => p.Status, PurchaseStatus.Failed)
            .Set(p => p.FailureReason, string.IsNullOrWhiteSpace(failureReason) ? "Payment did not complete." : failureReason.Trim())
            .Set(p => p.CompletedAtUtc, completedAtUtc);

        var result = await _purchases.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }
}
