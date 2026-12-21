using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class DigitalResourceRepository : IDigitalResourceRepository
{
    private readonly IMongoCollection<DigitalResource> _resources;

    public DigitalResourceRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _resources = context.GetCollection<DigitalResource>(MongoCollectionNames.DigitalResources);
    }

    public async Task<DigitalResource?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _resources.Find(r => r.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<DigitalResource>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(bookId, out _))
        {
            return Array.Empty<DigitalResource>();
        }

        return await _resources.Find(r => r.BookId == bookId)
            .SortByDescending(r => r.CreatedAtUtc)
            .ToListAsync(cancellationToken);
    }

    public async Task<DigitalResource> CreateAsync(DigitalResource resource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        await _resources.InsertOneAsync(resource, cancellationToken: cancellationToken);
        return resource;
    }

    public async Task<bool> UpdateAsync(DigitalResource resource, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var result = await _resources.ReplaceOneAsync(r => r.Id == resource.Id, resource, cancellationToken: cancellationToken);
        return result.IsAcknowledged && result.MatchedCount > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return false;
        }

        var result = await _resources.DeleteOneAsync(r => r.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }
}
