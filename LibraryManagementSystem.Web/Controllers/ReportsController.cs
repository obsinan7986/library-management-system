using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Staff-only circulation reports (Borrowing, Overdue Books, and Fines) with EAT date filtering, print layout, and safe CSV export.
/// </summary>
[Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
public class ReportsController : Controller
{
    private readonly IDashboardAndReportService _dashboardAndReportService;

    public ReportsController(IDashboardAndReportService dashboardAndReportService)
    {
        _dashboardAndReportService = dashboardAndReportService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        ReportTab tab = ReportTab.Borrowing,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        var isAdmin = User?.IsInRole(nameof(UserRole.Admin)) == true;
        if (tab == ReportTab.Sales && !isAdmin)
        {
            return Forbid();
        }

        var model = await _dashboardAndReportService.GetReportAsync(
            tab,
            fromDate,
            toDate,
            status,
            cancellationToken);
        model.IsAdmin = isAdmin;

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> ExportCsv(
        ReportTab tab = ReportTab.Borrowing,
        DateOnly? fromDate = null,
        DateOnly? toDate = null,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        if (tab == ReportTab.Sales && User?.IsInRole(nameof(UserRole.Admin)) != true)
        {
            return Forbid();
        }

        var (content, fileName) = await _dashboardAndReportService.ExportReportCsvAsync(
            tab,
            fromDate,
            toDate,
            status,
            cancellationToken);

        return File(content, "text/csv; charset=utf-8", fileName);
    }
}
