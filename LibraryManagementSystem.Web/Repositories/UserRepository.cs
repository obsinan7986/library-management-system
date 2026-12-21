using System.Text.RegularExpressions;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Repositories;

public sealed class UserRepository : IUserRepository
{
    private readonly IMongoCollection<User> _users;

    public UserRepository(MongoDbContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        _users = context.GetCollection<User>(MongoCollectionNames.Users);
    }

    public async Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
    {
        if (!ObjectId.TryParse(id, out _))
        {
            return null;
        }

        return await _users.Find(u => u.Id == id).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalizedEmail = User.NormalizeEmail(email);
        return await _users.Find(u => u.Email == normalizedEmail).FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _users.Find(FilterDefinition<User>.Empty)
            .SortBy(u => u.FullName)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default)
    {
        return await _users.Find(u => u.Role == role)
            .SortBy(u => u.FullName)
            .ToListAsync(cancellationToken);
    }

    public async Task<IReadOnlyList<User>> SearchAsync(
        string? query = null,
        UserRole? role = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var filters = new List<FilterDefinition<User>>();

        if (!string.IsNullOrWhiteSpace(query))
        {
            var regex = new BsonRegularExpression(Regex.Escape(query.Trim()), "i");
            filters.Add(Builders<User>.Filter.Or(
                Builders<User>.Filter.Regex(u => u.FullName, regex),
                Builders<User>.Filter.Regex(u => u.Email, regex),
                Builders<User>.Filter.Regex(u => u.Department, regex)));
        }

        if (role.HasValue)
        {
            filters.Add(Builders<User>.Filter.Eq(u => u.Role, role.Value));
        }

        if (isActive.HasValue)
        {
            filters.Add(Builders<User>.Filter.Eq(u => u.IsActive, isActive.Value));
        }

        var combinedFilter = filters.Count == 0
            ? FilterDefinition<User>.Empty
            : Builders<User>.Filter.And(filters);

        return await _users.Find(combinedFilter)
            .SortBy(u => u.FullName)
            .ToListAsync(cancellationToken);
    }

    public async Task<User> CreateAsync(User user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        user.Email = User.NormalizeEmail(user.Email);
        await _users.InsertOneAsync(user, cancellationToken: cancellationToken);
        return user;
    }

    public async Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(user);
        user.Email = User.NormalizeEmail(user.Email);
        var result = await _users.ReplaceOneAsync(u => u.Id == user.Id, user, cancellationToken: cancellationToken);
        return result.ModifiedCount > 0;
    }

    public async Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
    {
        var result = await _users.DeleteOneAsync(u => u.Id == id, cancellationToken);
        return result.DeletedCount > 0;
    }

    public async Task<long> CountAsync(CancellationToken cancellationToken = default)
    {
        return await _users.CountDocumentsAsync(FilterDefinition<User>.Empty, cancellationToken: cancellationToken);
    }
}
