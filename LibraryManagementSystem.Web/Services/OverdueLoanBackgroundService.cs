using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Periodically scans for overdue loans at startup and once every hour, publishing BookOverdue once per loan.
/// </summary>
public sealed class OverdueLoanBackgroundService : BackgroundService
{
    private static readonly TimeSpan CheckInterval = TimeSpan.FromHours(1);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<MongoDbSettings> _mongoSettings;
    private readonly ILogger<OverdueLoanBackgroundService> _logger;

    public OverdueLoanBackgroundService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<MongoDbSettings> mongoSettings,
        ILogger<OverdueLoanBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _mongoSettings = mongoSettings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_mongoSettings.Value.ConnectionString))
        {
            _logger.LogWarning("OverdueLoanBackgroundService disabled because MongoDB connection string is not configured.");
            return;
        }

        // Initial check right at startup.
        await RunCheckSafelyAsync(stoppingToken);

        using var timer = new PeriodicTimer(CheckInterval, _timeProvider);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                await RunCheckSafelyAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal graceful shutdown.
        }
    }

    private async Task RunCheckSafelyAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var returnAndFineService = scope.ServiceProvider.GetRequiredService<IReturnAndFineService>();
            var notificationService = scope.ServiceProvider.GetRequiredService<INotificationService>();

            await returnAndFineService.ProcessOverdueLoansAsync(cancellationToken);
            await notificationService.ProcessDueSoonRemindersAsync(cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore cancellation during shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while scanning for overdue loans.");
        }
    }
}
