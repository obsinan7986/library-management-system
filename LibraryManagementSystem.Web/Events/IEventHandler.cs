namespace LibraryManagementSystem.Web.Events;

/// <summary>
/// Handles a specific domain event asynchronously.
/// </summary>
public interface IEventHandler<in TEvent> where TEvent : IDomainEvent
{
    Task HandleAsync(TEvent domainEvent, CancellationToken cancellationToken = default);
}
