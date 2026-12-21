namespace LibraryManagementSystem.Web.Events;

/// <summary>
/// Resolves all IEventHandler&lt;TEvent&gt; instances from DI and runs them independently.
/// Failures in one handler are logged without stopping remaining handlers or rolling back the main action.
/// </summary>
public sealed class InProcessEventPublisher : IEventPublisher
{
    private readonly IServiceProvider _serviceProvider;
    private readonly DomainEventTelemetry _telemetry;
    private readonly ILogger<InProcessEventPublisher> _logger;

    public InProcessEventPublisher(
        IServiceProvider serviceProvider,
        DomainEventTelemetry telemetry,
        ILogger<InProcessEventPublisher> logger)
    {
        _serviceProvider = serviceProvider;
        _telemetry = telemetry;
        _logger = logger;
    }

    public async Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent
    {
        ArgumentNullException.ThrowIfNull(domainEvent);

        var handlers = _serviceProvider.GetServices<IEventHandler<TEvent>>().ToList();
        var failures = 0;

        foreach (var handler in handlers)
        {
            try
            {
                await handler.HandleAsync(domainEvent, cancellationToken);
            }
            catch (Exception ex)
            {
                failures++;
                _logger.LogError(
                    ex,
                    "Event handler {HandlerType} failed while processing {EventType} ({EventId}). Continuing remaining handlers.",
                    handler.GetType().Name,
                    typeof(TEvent).Name,
                    domainEvent.EventId);
            }
        }

        _telemetry.Record(new DomainEventSnapshot(
            domainEvent.EventId,
            typeof(TEvent).Name,
            handlers.Count,
            failures,
            domainEvent.OccurredAtUtc));
    }
}
