using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Hubs;
using LibraryManagementSystem.Web.Models;
using Microsoft.AspNetCore.SignalR;

namespace LibraryManagementSystem.Web.Services;

public sealed class SignalRNotificationPublisher : INotificationRealtimePublisher
{
    private readonly IHubContext<NotificationHub> _hubContext;

    public SignalRNotificationPublisher(IHubContext<NotificationHub> hubContext)
    {
        _hubContext = hubContext;
    }

    public Task PushNotificationAsync(
        string userId,
        Notification notification,
        long unreadCount,
        CancellationToken cancellationToken = default)
    {
        var payload = new
        {
            id = notification.Id,
            title = notification.Title,
            message = notification.Message,
            type = notification.Type,
            openUrl = $"/Notifications/Open/{notification.Id}",
            createdAtEat = TimeZoneHelper.FormatEastAfrica(notification.CreatedAtUtc),
            unreadCount
        };

        return _hubContext.Clients
            .User(userId)
            .SendAsync("ReceiveNotification", payload, cancellationToken);
    }
}
