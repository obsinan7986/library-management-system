using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public interface INotificationRealtimePublisher
{
    Task PushNotificationAsync(
        string userId,
        Notification notification,
        long unreadCount,
        CancellationToken cancellationToken = default);
}
