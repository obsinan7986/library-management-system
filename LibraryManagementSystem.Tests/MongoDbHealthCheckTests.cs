using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Driver;

namespace LibraryManagementSystem.Tests;

public class MongoDbHealthCheckTests
{
    [Fact]
    public async Task CheckHealthAsync_ReturnsHealthy_WhenPingSucceeds()
    {
        var services = new ServiceCollection();
        var options = Options.Create(new MongoDbSettings { DatabaseName = "library_db" });
        var client = MongoDbContextTests.MongoClientStub.Create();
        services.AddSingleton<MongoDbContext>(_ => new FakeMongoDbContext(client, options, shouldFail: false));

        var provider = services.BuildServiceProvider();
        var healthCheck = new MongoDbHealthCheck(provider, options, NullLogger<MongoDbHealthCheck>.Instance);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Healthy, result.Status);
        Assert.Equal("library_db", result.Data["database"]);
    }

    [Fact]
    public async Task CheckHealthAsync_ReturnsUnhealthy_WhenPingThrows()
    {
        var services = new ServiceCollection();
        var options = Options.Create(new MongoDbSettings { DatabaseName = "library_db" });
        var client = MongoDbContextTests.MongoClientStub.Create();
        services.AddSingleton<MongoDbContext>(_ => new FakeMongoDbContext(client, options, shouldFail: true));

        var provider = services.BuildServiceProvider();
        var healthCheck = new MongoDbHealthCheck(provider, options, NullLogger<MongoDbHealthCheck>.Instance);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.NotNull(result.Exception);
        Assert.Equal("library_db", result.Data["database"]);
    }

    [Fact]
    public async Task CheckHealthAsync_ReturnsUnhealthy_WhenConnectionStringIsMissing()
    {
        var services = new ServiceCollection();
        var options = Options.Create(new MongoDbSettings
        {
            ConnectionString = string.Empty,
            DatabaseName = "library_db"
        });

        services.AddSingleton<IMongoClient>(_ =>
            throw new InvalidOperationException("MongoDB connection string is missing."));
        services.AddSingleton<MongoDbContext>();

        var provider = services.BuildServiceProvider();
        var healthCheck = new MongoDbHealthCheck(provider, options, NullLogger<MongoDbHealthCheck>.Instance);

        var result = await healthCheck.CheckHealthAsync(new HealthCheckContext());

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.IsType<InvalidOperationException>(result.Exception);
    }

    private sealed class FakeMongoDbContext : MongoDbContext
    {
        private readonly bool _shouldFail;

        public FakeMongoDbContext(
            IMongoClient client,
            IOptions<MongoDbSettings> options,
            bool shouldFail)
            : base(client, options)
        {
            _shouldFail = shouldFail;
        }

        public override Task PingAsync(CancellationToken cancellationToken = default)
        {
            if (_shouldFail)
            {
                throw new TimeoutException("Simulated MongoDB ping timeout.");
            }

            return Task.CompletedTask;
        }
    }
}
