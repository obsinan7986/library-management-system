using System.Security.Claims;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Admin-only user management controller for listing/searching users, creating Librarians, and toggling active state.
/// </summary>
[Authorize(Roles = nameof(UserRole.Admin))]
public class UsersController : Controller
{
    private readonly IUserManagementService _userManagementService;

    public UsersController(IUserManagementService userManagementService)
    {
        _userManagementService = userManagementService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? query = null,
        UserRole? role = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var users = await _userManagementService.SearchUsersAsync(query, role, isActive, cancellationToken);
        var currentAdminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;

        AlertBannerViewModel? notice = null;
        if (TempData["UserSuccess"] is string successMsg)
        {
            notice = new AlertBannerViewModel { Tone = "success", Title = "Success", Message = successMsg };
        }
        else if (TempData["UserError"] is string errorMsg)
        {
            notice = new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = errorMsg };
        }

        var model = new AdminUserListViewModel
        {
            Query = query,
            SelectedRole = role,
            SelectedActiveState = isActive,
            CurrentAdminId = currentAdminId,
            Users = users,
            Notice = notice
        };

        return View(model);
    }

    [HttpGet]
    public IActionResult CreateLibrarian()
    {
        return View(new CreateLibrarianViewModel());
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> CreateLibrarian(
        CreateLibrarianViewModel model,
        CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        var actingAdminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _userManagementService.CreateLibrarianAsync(
            model.FullName,
            model.Email,
            model.Department,
            model.Password,
            actingAdminId,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            model.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Could Not Create Librarian",
                Message = result.ErrorMessage ?? "Unable to create librarian account."
            };
            model.Password = string.Empty;
            model.ConfirmPassword = string.Empty;
            return View(model);
        }

        TempData["UserSuccess"] = $"Librarian account '{result.Data.Email}' was created.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleStatus(
        string id,
        bool activate,
        string? query = null,
        UserRole? role = null,
        bool? isActive = null,
        CancellationToken cancellationToken = default)
    {
        var actingAdminId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _userManagementService.SetUserActiveStatusAsync(
            id,
            actingAdminId,
            activate,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["UserError"] = result.ErrorMessage ?? "Unable to update account status.";
        }
        else
        {
            TempData["UserSuccess"] = activate
                ? $"Activated account '{result.Data.Email}'."
                : $"Deactivated account '{result.Data.Email}'. Their active session has been revoked.";
        }

        return RedirectToAction(nameof(Index), new { query, role, isActive });
    }
}
