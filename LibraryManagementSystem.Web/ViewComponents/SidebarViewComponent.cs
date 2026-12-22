using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.ViewComponents;

public sealed class SidebarViewComponent : ViewComponent
{
    private readonly ISidebarBadgeService _badgeService;

    public SidebarViewComponent(ISidebarBadgeService badgeService)
    {
        _badgeService = badgeService;
    }

    public async Task<IViewComponentResult> InvokeAsync()
    {
        var principal = HttpContext.User;
        var isAuthenticated = principal.Identity?.IsAuthenticated == true;
        var rawName = principal.Identity?.Name?.Trim();
        var displayName = isAuthenticated
            ? (string.IsNullOrWhiteSpace(rawName) ? "Library User" : rawName)
            : "Library Visitor";
        var roleClaim = principal.FindFirstValue(ClaimTypes.Role);
        var roleLabel = isAuthenticated
            ? (string.IsNullOrWhiteSpace(roleClaim) ? "Member" : roleClaim)
            : "Guest";

        var currentController = ViewContext.RouteData.Values["controller"]?.ToString();
        var currentAction = ViewContext.RouteData.Values["action"]?.ToString();

        var badges = isAuthenticated
            ? await _badgeService.GetBadgesAsync(principal, HttpContext.RequestAborted)
            : new SidebarBadgeCounts(0, 0, 0);

        var groups = SidebarMenuCatalog.BuildGroups(principal, currentController, currentAction, badges);

        var model = new SidebarViewModel
        {
            IsAuthenticated = isAuthenticated,
            RoleKey = SidebarMenuCatalog.ResolveRoleKey(principal),
            DisplayName = displayName,
            Initials = NameInitialsHelper.GetInitials(displayName),
            RoleLabel = roleLabel,
            Badges = badges,
            Groups = groups
        };

        return View(model);
    }
}
