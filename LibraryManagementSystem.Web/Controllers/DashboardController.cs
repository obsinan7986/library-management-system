using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Role-protected dashboards backed by live MongoDB circulation, catalog, user, and fine data.
/// </summary>
[Authorize]
public class DashboardController : Controller
{
    private readonly IDashboardAndReportService _dashboardAndReportService;

    public DashboardController(IDashboardAndReportService dashboardAndReportService)
    {
        _dashboardAndReportService = dashboardAndReportService;
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Student))]
    public async Task<IActionResult> Student(CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var model = await _dashboardAndReportService.GetStudentDashboardAsync(userId, cancellationToken);
        return View(model);
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Librarian))]
    public async Task<IActionResult> Librarian(CancellationToken cancellationToken = default)
    {
        var model = await _dashboardAndReportService.GetLibrarianDashboardAsync(cancellationToken);
        return View(model);
    }

    [HttpGet]
    [Authorize(Roles = nameof(UserRole.Admin))]
    public async Task<IActionResult> Admin(CancellationToken cancellationToken = default)
    {
        var model = await _dashboardAndReportService.GetAdminDashboardAsync(cancellationToken);
        return View(model);
    }
}
