using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Manages fine listing, Librarian/Admin payment marking, and Admin-only fine waiving.
/// </summary>
[Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
public class FinesController : Controller
{
    private readonly IReturnAndFineService _returnAndFineService;

    public FinesController(IReturnAndFineService returnAndFineService)
    {
        _returnAndFineService = returnAndFineService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? status = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var fines = await _returnAndFineService.GetFinesAsync(status, query, cancellationToken);

        var model = new FineListViewModel
        {
            StatusFilter = status,
            Query = query,
            IsAdmin = User?.IsInRole(nameof(UserRole.Admin)) == true,
            Fines = fines.Select(BorrowingsController.MapFineToRow).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> MarkPaid(
        string id,
        string? status = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var userId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.MarkFinePaidAsync(id, userId, cancellationToken);

        if (!result.Succeeded)
        {
            TempData["FineError"] = result.ErrorMessage ?? "Unable to mark fine as paid.";
        }
        else
        {
            TempData["FineSuccess"] = "Fine marked as paid.";
        }

        return RedirectToAction(nameof(Index), new { status, query });
    }

    [HttpPost]
    [Authorize(Roles = nameof(UserRole.Admin))]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Waive(
        string id,
        string reason,
        string? status = null,
        string? query = null,
        CancellationToken cancellationToken = default)
    {
        var adminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _returnAndFineService.WaiveFineAsync(id, adminId, reason, cancellationToken);

        if (!result.Succeeded)
        {
            TempData["FineError"] = result.ErrorMessage ?? "Unable to waive fine.";
        }
        else
        {
            TempData["FineSuccess"] = "Fine waived with reason recorded.";
        }

        return RedirectToAction(nameof(Index), new { status, query });
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["FineSuccess"] is string successMsg)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Success", Message = successMsg };
        }

        if (TempData?["FineError"] is string errorMsg)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = errorMsg };
        }

        return null;
    }
}
