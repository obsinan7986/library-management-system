using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public interface INotificationService
{
    Task<Notification?> SendAsync(
        string userId,
        string title,
        string message,
        string type,
        string linkUrl,
        string deduplicationKey,
        DateTime? createdAtUtc = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Notification>> GetForUserAsync(
        string userId,
        int limit = 50,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default);

    Task<long> GetUnreadCountAsync(string userId, CancellationToken cancellationToken = default);

    Task<Notification?> OpenAndMarkReadAsync(
        string notificationId,
        string userId,
        CancellationToken cancellationToken = default);

    Task<bool> MarkAsReadAsync(
        string notificationId,
        string userId,
        CancellationToken cancellationToken = default);

    Task<long> MarkAllAsReadAsync(
        string userId,
        CancellationToken cancellationToken = default);

    Task<int> ProcessDueSoonRemindersAsync(CancellationToken cancellationToken = default);
}
