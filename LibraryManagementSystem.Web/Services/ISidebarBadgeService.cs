using System.Security.Claims;
using LibraryManagementSystem.Web.ViewModels;

namespace LibraryManagementSystem.Web.Services;

public interface ISidebarBadgeService
{
    Task<SidebarBadgeCounts> GetBadgesAsync(
        ClaimsPrincipal? principal,
        CancellationToken cancellationToken = default);
}
