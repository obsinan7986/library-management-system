namespace LibraryManagementSystem.Web.Events;

/// <summary>
/// Dispatches domain events to all registered handlers resolved via Dependency Injection.
/// </summary>
public interface IEventPublisher
{
    Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
        where TEvent : IDomainEvent;
}
