using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class CategoryRepository : ICategoryRepository
{
    private readonly IMongoCollection<Category> _categories;

    public CategoryRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _categories = context.GetCollection<Category>(MongoCollectionNames.Categories);
    }

    public async Task<Category?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _categories.Find(c => c.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<Category?> GetByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(normalizedName))
        {
            return null;
        }

        var key = Category.NormalizeKey(normalizedName);
        return await _categories.Find(c => c.NormalizedName == key).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<Category>> GetAllAsync(bool includeInactive = true, CancellationToken cancellationToken = default)
    {
        var filter = includeInactive
            ? FilterDefinition<Category>.Empty
            : Builders<Category>.Filter.Eq(c => c.IsActive, true);

        return await _categories.Find(filter)
            .SortBy(c => c.Name)
            .ToListAsync(cancellationToken);
    }

    public async Task<Category> CreateAsync(Category category, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(category);
        category.SetName(category.Name);
        await _categories.InsertOneAsync(category, cancellationToken: cancellationToken);
        return category;
    }

    public async Task<bool> UpdateAsync(Category category, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(category);
        category.SetName(category.Name);
        var result = await _categories.ReplaceOneAsync(c => c.Id == category.Id, category, cancellationToken: cancellationToken);
        return result.IsAcknowledged && result.MatchedCount > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return false;
        }

        var result = await _categories.DeleteOneAsync(c => c.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }
}
