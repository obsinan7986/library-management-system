using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class FineRepository : IFineRepository
{
    private readonly IMongoCollection<Fine> _fines;

    public FineRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _fines = context.GetCollection<Fine>(MongoCollectionNames.Fines);
    }

    public async Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _fines.Find(f => f.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _fines.Find(FilterDefinition<Fine>.Empty)
            .SortByDescending(f => f.IssuedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _fines.Find(f => f.UserId == userId)
            .SortByDescending(f => f.IssuedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _fines.Find(f => f.UserId == userId && !f.IsPaid && !f.IsWaived)
            .SortByDescending(f => f.IssuedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default)
    {
        return await _fines.Find(f => f.BorrowRequestId == borrowRequestId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default)
    {
        return await _fines.Find(f => f.UserId == userId && !f.IsPaid && !f.IsWaived)
            .AnyAsync(cancellationToken);
    }

    public async Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fine);
        await _fines.InsertOneAsync(fine, cancellationToken: cancellationToken);
        return fine;
    }

    public async Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(fine);
        var result = await _fines.ReplaceOneAsync(f => f.Id == fine.Id, fine, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryMarkPaidAsync(
        string fineId,
        string librarianUserId,
        DateTime paidAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(fineId, out _))
        {
            return false;
        }

        var filter = Builders<Fine>.Filter.And(
            Builders<Fine>.Filter.Eq(f => f.Id, fineId),
            Builders<Fine>.Filter.Eq(f => f.IsPaid, false),
            Builders<Fine>.Filter.Eq(f => f.IsWaived, false));

        var update = Builders<Fine>.Update
            .Set(f => f.IsPaid, true)
            .Set(f => f.PaidAtUtc, paidAtUtc)
            .Set(f => f.PaidByUserId, librarianUserId);

        var result = await _fines.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> TryWaiveAsync(
        string fineId,
        string adminUserId,
        string reason,
        DateTime waivedAtUtc,
        CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(fineId, out _))
        {
            return false;
        }

        var filter = Builders<Fine>.Filter.And(
            Builders<Fine>.Filter.Eq(f => f.Id, fineId),
            Builders<Fine>.Filter.Eq(f => f.IsPaid, false),
            Builders<Fine>.Filter.Eq(f => f.IsWaived, false));

        var update = Builders<Fine>.Update
            .Set(f => f.IsWaived, true)
            .Set(f => f.WaiveReason, reason)
            .Set(f => f.WaivedAtUtc, waivedAtUtc)
            .Set(f => f.WaivedByUserId, adminUserId);

        var result = await _fines.UpdateOneAsync(filter, update, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }
}
