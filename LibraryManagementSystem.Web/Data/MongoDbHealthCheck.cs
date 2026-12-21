using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Data;

/// <summary>
/// Health check that pings MongoDB to report whether the database is reachable.
/// </summary>
public sealed class MongoDbHealthCheck : IHealthCheck
{
    private static readonly TimeSpan PingTimeout = TimeSpan.FromSeconds(5);

    private readonly IServiceProvider _serviceProvider;
    private readonly IOptions<MongoDbSettings> _settings;
    private readonly ILogger<MongoDbHealthCheck> _logger;

    public MongoDbHealthCheck(
        IServiceProvider serviceProvider,
        IOptions<MongoDbSettings> settings,
        ILogger<MongoDbHealthCheck> logger)
    {
        _serviceProvider = serviceProvider;
        _settings = settings;
        _logger = logger;
    }

    public async Task<HealthCheckResult> CheckHealthAsync(
        HealthCheckContext context,
        CancellationToken cancellationToken = default)
    {
        var databaseName = _settings.Value.DatabaseName;
        var metadata = new Dictionary<string, object> { ["database"] = databaseName };

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(PingTimeout);

            var dbContext = _serviceProvider.GetRequiredService<MongoDbContext>();
            await dbContext.PingAsync(timeoutCts.Token);

            _logger.LogDebug("MongoDB health check succeeded for database '{DatabaseName}'.", databaseName);

            return HealthCheckResult.Healthy(
                $"Successfully pinged MongoDB database '{databaseName}'.",
                metadata);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "MongoDB health check failed for database '{DatabaseName}'.", databaseName);

            return HealthCheckResult.Unhealthy(
                $"Failed to ping MongoDB database '{databaseName}'.",
                ex,
                metadata);
        }
    }
}
