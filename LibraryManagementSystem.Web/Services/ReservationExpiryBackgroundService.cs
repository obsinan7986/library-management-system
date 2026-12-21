using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Services;

/// <summary>
/// Periodically scans for expired Ready reservations at startup and on a configured interval, advancing each queue once only.
/// </summary>
public sealed class ReservationExpiryBackgroundService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly TimeProvider _timeProvider;
    private readonly IOptions<MongoDbSettings> _mongoSettings;
    private readonly IOptions<ReservationSettings> _reservationSettings;
    private readonly ILogger<ReservationExpiryBackgroundService> _logger;

    public ReservationExpiryBackgroundService(
        IServiceScopeFactory scopeFactory,
        TimeProvider timeProvider,
        IOptions<MongoDbSettings> mongoSettings,
        IOptions<ReservationSettings> reservationSettings,
        ILogger<ReservationExpiryBackgroundService> logger)
    {
        _scopeFactory = scopeFactory;
        _timeProvider = timeProvider;
        _mongoSettings = mongoSettings;
        _reservationSettings = reservationSettings;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(_mongoSettings.Value.ConnectionString))
        {
            _logger.LogWarning("ReservationExpiryBackgroundService disabled because MongoDB connection string is not configured.");
            return;
        }

        await RunCheckSafelyAsync(stoppingToken);

        var intervalMinutes = Math.Max(1, _reservationSettings.Value.ExpiryCheckIntervalMinutes);
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(intervalMinutes), _timeProvider);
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
            var reservationService = scope.ServiceProvider.GetRequiredService<IReservationService>();
            await reservationService.ProcessExpiredReservationsAsync(cancellationToken: cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Ignore cancellation during shutdown.
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while expiring Ready reservations.");
        }
    }
}
