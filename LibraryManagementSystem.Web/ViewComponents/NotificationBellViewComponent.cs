using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.ViewComponents;

public sealed class NotificationBellViewComponent : ViewComponent
{
    private readonly INotificationService _notificationService;

    public NotificationBellViewComponent(INotificationService notificationService)
    {
        _notificationService = notificationService;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var userId = HttpContext.User.FindFirstValue(ClaimTypes.NameIdentifier);
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Content(string.Empty);
        }

        var unreadCount = await _notificationService.GetUnreadCountAsync(userId, HttpContext.RequestAborted);
        var recent = await _notificationService.GetForUserAsync(userId, limit: 5, unreadOnly: false, HttpContext.RequestAborted);

        var model = new NotificationBellViewModel
        {
            UnreadCount = unreadCount,
            RecentItems = recent.Select(n => new NotificationItemViewModel
            {
                Id = n.Id,
                Title = n.Title,
                Message = n.Message,
                Type = n.Type,
                LinkUrl = n.LinkUrl,
                IsRead = n.IsRead,
                CreatedAtEat = TimeZoneHelper.FormatEastAfrica(n.CreatedAtUtc)
            }).ToList()
        };

        return View(model);
    }
}
