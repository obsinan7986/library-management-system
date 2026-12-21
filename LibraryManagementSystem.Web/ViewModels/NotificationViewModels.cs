namespace LibraryManagementSystem.Web.ViewModels;

public sealed class NotificationItemViewModel
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Message { get; set; } = string.Empty;

    public string Type { get; set; } = "Info";

    public string LinkUrl { get; set; } = "/";

    public string OpenUrl => $"/Notifications/Open/{Id}";

    public bool IsRead { get; set; }

    public string CreatedAtEat { get; set; } = string.Empty;
}

public sealed class NotificationBellViewModel
{
    public long UnreadCount { get; set; }

    public IReadOnlyList<NotificationItemViewModel> RecentItems { get; set; } = Array.Empty<NotificationItemViewModel>();
}

public sealed class NotificationListViewModel
{
    public bool UnreadOnly { get; set; }

    public long UnreadCount { get; set; }

    public IReadOnlyList<NotificationItemViewModel> Items { get; set; } = Array.Empty<NotificationItemViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}
