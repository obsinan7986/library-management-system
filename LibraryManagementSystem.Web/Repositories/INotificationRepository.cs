using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface INotificationRepository
{
    Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Notification>> GetByUserIdAsync(
        string userId,
        int limit = 50,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default);
    Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default);
    Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default);
    Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default);
    Task<bool> TryMarkAsReadForUserAsync(
        string id,
        string userId,
        DateTime readAtUtc,
        CancellationToken cancellationToken = default);
    Task<long> MarkAllAsReadForUserAsync(
        string userId,
        DateTime readAtUtc,
        CancellationToken cancellationToken = default);
}
