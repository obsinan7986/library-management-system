namespace LibraryManagementSystem.Web.Events;

public sealed record DomainEventSnapshot(
    Guid EventId,
    string EventName,
    int HandlerCount,
    int FailureCount,
    DateTime OccurredAtUtc);

public sealed class DomainEventPublishedEventArgs : EventArgs
{
    public DomainEventPublishedEventArgs(DomainEventSnapshot snapshot)
    {
        Snapshot = snapshot;
    }

    public DomainEventSnapshot Snapshot { get; }
}

/// <summary>
/// C# delegate used by the EventPublished event on DomainEventTelemetry.
/// </summary>
public delegate void DomainEventPublishedHandler(object? sender, DomainEventPublishedEventArgs e);

/// <summary>
/// Tracks live in-process domain event metrics and raises a C# event using a custom delegate.
/// </summary>
public sealed class DomainEventTelemetry
{
    private long _totalEventsPublished;
    private long _totalHandlerFailures;
    private DomainEventSnapshot? _lastEvent;
    private readonly Lock _syncLock = new();

    /// <summary>
    /// Raised whenever a domain event finishes dispatching to its DI handlers.
    /// </summary>
    public event DomainEventPublishedHandler? EventPublished;

    public long TotalEventsPublished => Interlocked.Read(ref _totalEventsPublished);

    public long TotalHandlerFailures => Interlocked.Read(ref _totalHandlerFailures);

    public DomainEventSnapshot? LastEvent
    {
        get
        {
            lock (_syncLock)
            {
                return _lastEvent;
            }
        }
    }

    public void Record(DomainEventSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        Interlocked.Increment(ref _totalEventsPublished);
        if (snapshot.FailureCount > 0)
        {
            Interlocked.Add(ref _totalHandlerFailures, snapshot.FailureCount);
        }

        lock (_syncLock)
        {
            _lastEvent = snapshot;
        }

        EventPublished?.Invoke(this, new DomainEventPublishedEventArgs(snapshot));
    }
}
