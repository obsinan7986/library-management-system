using System.Reflection;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Tests;

public class MongoDbContextTests
{
    [Fact]
    public void Constructor_ThrowsWhenDatabaseNameIsBlank()
    {
        var client = MongoClientStub.Create(out _);
        var options = Options.Create(new MongoDbSettings { DatabaseName = "   " });

        Assert.Throws<ArgumentException>(() => new MongoDbContext(client, options));
    }

    [Fact]
    public void Constructor_RequestsConfiguredDatabaseFromClient()
    {
        var client = MongoClientStub.Create(out var clientRecorder);
        var options = Options.Create(new MongoDbSettings { DatabaseName = "library_db" });

        var context = new MongoDbContext(client, options);

        Assert.NotNull(context.Database);
        Assert.Equal("library_db", clientRecorder.RequestedDatabaseName);
    }

    [Fact]
    public void GetCollection_ThrowsWhenNameIsBlank()
    {
        var client = MongoClientStub.Create(out _);
        var context = new MongoDbContext(client, Options.Create(new MongoDbSettings()));

        Assert.Throws<ArgumentException>(() => context.GetCollection<BsonDocument>(" "));
    }

    [Fact]
    public void GetCollection_DelegatesToDatabase()
    {
        var client = MongoClientStub.Create(out var clientRecorder);
        var context = new MongoDbContext(client, Options.Create(new MongoDbSettings()));

        _ = context.GetCollection<BsonDocument>("books");

        Assert.Equal("books", clientRecorder.DatabaseRecorder.LastCollectionName);
    }

    [Fact]
    public async Task PingAsync_RunsPingCommandOnDatabase()
    {
        var client = MongoClientStub.Create(out var clientRecorder);
        var context = new MongoDbContext(client, Options.Create(new MongoDbSettings()));

        await context.PingAsync(CancellationToken.None);

        Assert.Equal(1, clientRecorder.DatabaseRecorder.RunCommandCount);
    }

    internal sealed class ClientCallRecorder
    {
        public string? RequestedDatabaseName { get; set; }
        public DatabaseCallRecorder DatabaseRecorder { get; } = new();
    }

    internal sealed class DatabaseCallRecorder
    {
        public string? LastCollectionName { get; set; }
        public int RunCommandCount { get; set; }
    }

    public class MongoClientStub : DispatchProxy
    {
        private ClientCallRecorder _recorder = new();

        public static IMongoClient Create()
        {
            return Create<IMongoClient, MongoClientStub>();
        }

        internal static IMongoClient Create(out ClientCallRecorder recorder)
        {
            var proxy = Create<IMongoClient, MongoClientStub>();
            var stub = (MongoClientStub)(object)proxy;
            recorder = stub._recorder;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IMongoClient.GetDatabase))
            {
                _recorder.RequestedDatabaseName = args?[0] as string;
                return MongoDatabaseStub.Create(_recorder.DatabaseRecorder);
            }

            return null;
        }
    }

    public class MongoDatabaseStub : DispatchProxy
    {
        private DatabaseCallRecorder _recorder = new();

        internal static IMongoDatabase Create(DatabaseCallRecorder recorder)
        {
            var proxy = Create<IMongoDatabase, MongoDatabaseStub>();
            var stub = (MongoDatabaseStub)(object)proxy;
            stub._recorder = recorder;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name == nameof(IMongoDatabase.GetCollection))
            {
                _recorder.LastCollectionName = args?[0] as string;
                return null;
            }

            if (targetMethod?.Name == nameof(IMongoDatabase.RunCommandAsync))
            {
                _recorder.RunCommandCount++;
                return Task.FromResult(new BsonDocument("ok", 1));
            }

            return null;
        }
    }
}
