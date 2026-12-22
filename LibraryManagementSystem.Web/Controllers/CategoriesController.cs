using System.Security.Claims;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Public "Browse by Category" hub and Librarian/Admin category management actions.
/// </summary>
public class CategoriesController : Controller
{
    private readonly ICategoryService _categoryService;
    private readonly ILogger<CategoriesController> _logger;

    public CategoriesController(
        ICategoryService categoryService,
        ILogger<CategoriesController>? logger = null)
    {
        _categoryService = categoryService;
        _logger = logger ?? NullLogger<CategoriesController>.Instance;
    }

    [HttpGet]
    [AllowAnonymous]
    public async Task<IActionResult> Browse(string? search = null, CancellationToken cancellationToken = default)
    {
        IReadOnlyList<CategorySummary> all;
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            cts.CancelAfter(TimeSpan.FromSeconds(5));
            all = await _categoryService.GetAllWithCountsAsync(
                includeInactive: false,
                includeArchivedBooks: false,
                cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Falling back to sample category counts on Categories/Browse because database query failed.");
            all = SampleLibraryData.Books
                .Where(b => !string.IsNullOrWhiteSpace(b.Category))
                .GroupBy(b => Category.NormalizeDisplayName(b.Category), StringComparer.OrdinalIgnoreCase)
                .Select(g => new CategorySummary(
                    string.Empty,
                    g.Key,
                    "Library subject collection.",
                    IsActive: true,
                    BookCount: g.Count(),
                    TotalBookCountIncludingArchived: g.Count(),
                    AvailableCopies: g.Sum(x => x.AvailableCopies)))
                .ToList();
        }

        var filtered = string.IsNullOrWhiteSpace(search)
            ? all
            : all.Where(c =>
                    c.Name.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)
                    || (!string.IsNullOrWhiteSpace(c.Description) && c.Description.Contains(search.Trim(), StringComparison.OrdinalIgnoreCase)))
                .ToList();

        var model = new CategoryBrowseViewModel
        {
            Search = search?.Trim(),
            CanManageCategories = User?.IsInRole(nameof(UserRole.Librarian)) == true || User?.IsInRole(nameof(UserRole.Admin)) == true,
            Categories = filtered
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Select(c => new CategoryCardViewModel
                {
                    Id = c.Id,
                    Name = c.Name,
                    Description = c.Description,
                    IsActive = c.IsActive,
                    BookCount = c.BookCount,
                    AvailableCopies = c.AvailableCopies
                })
                .ToList()
        };

        return View(model);
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Manage(CancellationToken cancellationToken = default)
    {
        var model = await BuildManageViewModelAsync(new CategoryCreateInputModel(), cancellationToken);
        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(
        [Bind(Prefix = "NewCategory")] CategoryCreateInputModel input,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            var invalidModel = await BuildManageViewModelAsync(input, cancellationToken);
            invalidModel.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Invalid Category",
                Message = "Please check the category name and description."
            };
            return View(nameof(Manage), invalidModel);
        }

        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _categoryService.CreateAsync(input.Name, input.Description, actingUserId, cancellationToken);
        if (!result.Succeeded || result.Data is null)
        {
            var errorModel = await BuildManageViewModelAsync(input, cancellationToken);
            errorModel.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Could Not Add Category",
                Message = result.ErrorMessage ?? "Unable to create category."
            };
            return View(nameof(Manage), errorModel);
        }

        TempData["CategorySuccess"] = $"Added category '{result.Data.Name}'.";
        return RedirectToAction(nameof(Manage));
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Rename(
        CategoryRenameInputModel input,
        CancellationToken cancellationToken = default)
    {
        if (!ModelState.IsValid)
        {
            TempData["CategoryError"] = "Category name must be between 2 and 80 characters (description max 300).";
            return RedirectToAction(nameof(Manage));
        }

        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _categoryService.RenameAsync(input.Id, input.NewName, input.Description, actingUserId, cancellationToken);
        if (!result.Succeeded || result.Data is null)
        {
            TempData["CategoryError"] = result.ErrorMessage ?? "Unable to rename category.";
            return RedirectToAction(nameof(Manage));
        }

        TempData["CategorySuccess"] = $"Updated category to '{result.Data.Name}'.";
        return RedirectToAction(nameof(Manage));
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> ToggleActive(
        string id,
        bool activate,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            TempData["CategoryError"] = "Category identifier is required.";
            return RedirectToAction(nameof(Manage));
        }

        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _categoryService.SetActiveAsync(id, activate, actingUserId, cancellationToken);
        if (!result.Succeeded || result.Data is null)
        {
            TempData["CategoryError"] = result.ErrorMessage ?? "Unable to update category status.";
            return RedirectToAction(nameof(Manage));
        }

        TempData["CategorySuccess"] = activate
            ? $"Activated category '{result.Data.Name}'."
            : $"Deactivated category '{result.Data.Name}'. It will no longer appear in new-book dropdowns.";

        return RedirectToAction(nameof(Manage));
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Delete(string id, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            TempData["CategoryError"] = "Category identifier is required.";
            return RedirectToAction(nameof(Manage));
        }

        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _categoryService.DeleteAsync(id, actingUserId, cancellationToken);
        if (!result.Succeeded)
        {
            TempData["CategoryError"] = result.ErrorMessage ?? "Unable to delete category.";
            return RedirectToAction(nameof(Manage));
        }

        TempData["CategorySuccess"] = "Category deleted permanently.";
        return RedirectToAction(nameof(Manage));
    }

    private async Task<CategoryManageViewModel> BuildManageViewModelAsync(
        CategoryCreateInputModel createInput,
        CancellationToken cancellationToken)
    {
        var all = await _categoryService.GetAllWithCountsAsync(
            includeInactive: true,
            includeArchivedBooks: false,
            cancellationToken);

        return new CategoryManageViewModel
        {
            NewCategory = createInput,
            Categories = all,
            Notice = ReadTempNotice()
        };
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["CategorySuccess"] is string success)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Saved", Message = success };
        }

        if (TempData?["CategoryError"] is string error)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = error };
        }

        return null;
    }
}
