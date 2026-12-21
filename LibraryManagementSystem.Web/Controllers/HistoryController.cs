using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Paged borrowing history with EAT date and status filters.
/// Students see only their own records; Librarians and Admins can inspect all circulation records.
/// </summary>
[Authorize]
public class HistoryController : Controller
{
    private readonly IDashboardAndReportService _dashboardAndReportService;

    public HistoryController(IDashboardAndReportService dashboardAndReportService)
    {
        _dashboardAndReportService = dashboardAndReportService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        string? status = null,
        string? query = null,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var currentUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        if (string.IsNullOrWhiteSpace(currentUserId))
        {
            return Challenge();
        }

        var isStaff = User.IsInRole(nameof(UserRole.Librarian)) || User.IsInRole(nameof(UserRole.Admin));

        var model = await _dashboardAndReportService.GetBorrowingHistoryAsync(
            currentUserId,
            isStaff,
            fromDate,
            toDate,
            status,
            query,
            page,
            pageSize: 10,
            cancellationToken);

        return View(model);
    }
}
