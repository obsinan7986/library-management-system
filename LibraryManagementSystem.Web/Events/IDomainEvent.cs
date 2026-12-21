namespace LibraryManagementSystem.Web.Events;

/// <summary>
/// Marker interface for domain events published after state changes are saved.
/// </summary>
public interface IDomainEvent
{
    Guid EventId { get; }

    DateTime OccurredAtUtc { get; }
}
