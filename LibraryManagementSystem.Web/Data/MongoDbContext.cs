using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// Central database context wrapping the configured MongoDB database and connectivity checks.
/// </summary>
public class MongoDbContext
{
    public IMongoDatabase Database { get; }

    public MongoDbContext(IMongoClient client, IOptions<MongoDbSettings> options)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);

        var settings = options.Value;
        if (string.IsNullOrWhiteSpace(settings.DatabaseName))
        {
            throw new ArgumentException("MongoDB DatabaseName cannot be empty.", nameof(options));
        }

        Database = client.GetDatabase(settings.DatabaseName);
    }

    /// <summary>
    /// Gets a strongly-typed MongoDB collection from the configured database.
    /// </summary>
    public IMongoCollection<T> GetCollection<T>(string collectionName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(collectionName);
        return Database.GetCollection<T>(collectionName);
    }

    /// <summary>
    /// Executes a lightweight ping command against MongoDB to verify connectivity.
    /// </summary>
    public virtual async Task PingAsync(CancellationToken cancellationToken = default)
    {
        var pingCommand = new BsonDocument("ping", 1);
        await Database.RunCommandAsync<BsonDocument>(pingCommand, cancellationToken: cancellationToken);
    }
}
