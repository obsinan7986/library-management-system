using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Manages the authenticated user's own notifications, read tracking, and click-through navigation.
/// </summary>
[Authorize]
public class NotificationsController : Controller
{
    private readonly INotificationService _notificationService;
    private readonly ISidebarBadgeService? _sidebarBadgeService;

    public NotificationsController(
        INotificationService notificationService,
        ISidebarBadgeService? sidebarBadgeService = null)
    {
        _notificationService = notificationService;
        _sidebarBadgeService = sidebarBadgeService;
    }

    [HttpGet]
    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public async Task<IActionResult> SidebarBadges(CancellationToken cancellationToken = default)
    {
        if (_sidebarBadgeService is not null)
        {
            var counts = await _sidebarBadgeService.GetBadgesAsync(User, cancellationToken);
            return Json(new
            {
                unreadNotifications = counts.UnreadNotifications,
                readyReservations = counts.ReadyReservations,
                overdueBooks = counts.OverdueBooks
            });
        }

        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var unreadCount = string.IsNullOrWhiteSpace(userId)
            ? 0
            : await _notificationService.GetUnreadCountAsync(userId, cancellationToken);

        return Json(new
        {
            unreadNotifications = unreadCount,
            readyReservations = 0L,
            overdueBooks = 0L
        });
    }

    [HttpGet]
    public async Task<IActionResult> Index(bool unreadOnly = false, CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var items = await _notificationService.GetForUserAsync(userId, limit: 100, unreadOnly, cancellationToken);
        var unreadCount = await _notificationService.GetUnreadCountAsync(userId, cancellationToken);

        AlertBannerViewModel? notice = TempData?["NotificationSuccess"] is string msg
            ? new AlertBannerViewModel { Tone = "success", Title = "Updated", Message = msg }
            : null;

        var model = new NotificationListViewModel
        {
            UnreadOnly = unreadOnly,
            UnreadCount = unreadCount,
            Items = items.Select(MapToViewModel).ToList(),
            Notice = notice
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Open(string id, CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var notification = await _notificationService.OpenAndMarkReadAsync(id, userId, cancellationToken);
        if (notification is null)
        {
            return NotFound();
        }

        if (!string.IsNullOrWhiteSpace(notification.LinkUrl) && Url.IsLocalUrl(notification.LinkUrl))
        {
            return Redirect(notification.LinkUrl);
        }

        return RedirectToAction("Index", "Home");
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkRead(
        string id,
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var updated = await _notificationService.MarkAsReadAsync(id, userId, cancellationToken);

        if (IsAjaxRequest())
        {
            var unreadCount = await _notificationService.GetUnreadCountAsync(userId, cancellationToken);
            return Json(new { updated, unreadCount });
        }

        if (!updated)
        {
            return NotFound();
        }

        TempData["NotificationSuccess"] = "Notification marked as read.";
        return RedirectToAction(nameof(Index), new { unreadOnly });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkAllRead(
        bool unreadOnly = false,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var count = await _notificationService.MarkAllAsReadAsync(userId, cancellationToken);

        if (IsAjaxRequest())
        {
            return Json(new { updatedCount = count, unreadCount = 0 });
        }

        TempData["NotificationSuccess"] = count > 0
            ? $"Marked {count} notification(s) as read."
            : "All notifications are already read.";

        return RedirectToAction(nameof(Index), new { unreadOnly });
    }

    private bool IsAjaxRequest()
    {
        return string.Equals(Request?.Headers["X-Requested-With"], "XMLHttpRequest", StringComparison.OrdinalIgnoreCase);
    }

    private static NotificationItemViewModel MapToViewModel(Notification n)
    {
        return new NotificationItemViewModel
        {
            Id = n.Id,
            Title = n.Title,
            Message = n.Message,
            Type = n.Type,
            LinkUrl = n.LinkUrl,
            IsRead = n.IsRead,
            CreatedAtEat = TimeZoneHelper.FormatEastAfrica(n.CreatedAtUtc)
        };
    }
}
