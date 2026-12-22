using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Manages Paid digital resource checkout, simulated provider confirmation, and "My Purchases".
/// </summary>
[Authorize]
public class PurchasesController : Controller
{
    private readonly IPurchaseService _purchaseService;
    private readonly PaymentSettings _paymentSettings;

    public PurchasesController(
        IPurchaseService purchaseService,
        IOptions<PaymentSettings>? paymentSettings = null)
    {
        _purchaseService = purchaseService;
        _paymentSettings = paymentSettings?.Value ?? new PaymentSettings();
    }

    [HttpGet]
    public async Task<IActionResult> MyPurchases(CancellationToken cancellationToken = default)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var items = await _purchaseService.GetUserPurchasesAsync(userId, cancellationToken);
        var paidItems = items.Where(i => i.Status == PurchaseStatus.Paid).ToList();

        var model = new MyPurchasesViewModel
        {
            PaidCount = paidItems.Count,
            TotalSpentKes = paidItems.Sum(i => i.AmountKes),
            Currency = string.IsNullOrWhiteSpace(_paymentSettings.Currency) ? "KES" : _paymentSettings.Currency,
            Items = items.Select(i => new PurchaseRowViewModel
            {
                Id = i.Id,
                BookId = i.BookId,
                BookTitle = i.BookTitle,
                ResourceId = i.ResourceId,
                ResourceTitle = i.ResourceTitle,
                ResourceKind = i.ResourceKind,
                ExtensionLabel = i.ExtensionLabel,
                IsPdf = i.IsPdf,
                AmountKes = i.AmountKes,
                Currency = i.Currency,
                Status = i.Status,
                Reference = i.Reference,
                Provider = i.Provider,
                FailureReason = i.FailureReason,
                CreatedAtEat = TimeZoneHelper.FormatEastAfrica(i.CreatedAtUtc, "MMM dd, yyyy HH:mm"),
                CompletedAtEat = TimeZoneHelper.FormatEastAfrica(i.CompletedAtUtc, "MMM dd, yyyy HH:mm")
            }).ToList(),
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Checkout(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _purchaseService.StartCheckoutAsync(userId, bookId, resourceId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["PurchaseError"] = result.ErrorMessage ?? "Unable to initiate purchase.";
            return RedirectToAction("Details", "Books", new { id = bookId });
        }

        var initiation = result.Data.Initiation;
        if (!string.IsNullOrWhiteSpace(initiation.RedirectAction) && !string.IsNullOrWhiteSpace(initiation.RedirectController))
        {
            return RedirectToAction(initiation.RedirectAction, initiation.RedirectController, initiation.RouteValues);
        }

        return RedirectToAction(nameof(Simulate), new { id = result.Data.Purchase.Id });
    }

    [HttpGet]
    public async Task<IActionResult> Simulate(string id, CancellationToken cancellationToken = default)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _purchaseService.GetPendingCheckoutForUserAsync(id, userId, cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["PurchaseError"] = result.ErrorMessage ?? "Pending checkout was not found.";
            return RedirectToAction(nameof(MyPurchases));
        }

        var purchase = result.Data;
        return View(new FakeCheckoutViewModel
        {
            PurchaseId = purchase.Id,
            Reference = purchase.Reference,
            BookId = purchase.BookId,
            BookTitle = purchase.BookTitle,
            ResourceId = purchase.ResourceId,
            ResourceTitle = purchase.ResourceTitle,
            AmountKes = purchase.AmountKes,
            Currency = purchase.Currency,
            Provider = purchase.Provider,
            CreatedAtEat = TimeZoneHelper.FormatEastAfrica(purchase.CreatedAtUtc, "MMM dd, yyyy HH:mm")
        });
    }

    [HttpPost]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> SimulateResult(
        string purchaseId,
        string outcome,
        CancellationToken cancellationToken = default)
    {
        var userId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var succeeded = string.Equals(outcome, "success", StringComparison.OrdinalIgnoreCase);

        var result = await _purchaseService.CompletePaymentAsync(
            purchaseId,
            userId,
            succeeded,
            succeeded ? null : "Payment declined in simulated checkout.",
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["PurchaseError"] = result.ErrorMessage ?? "Unable to process payment result.";
            return RedirectToAction(nameof(MyPurchases));
        }

        var purchase = result.Data;
        if (purchase.Status == PurchaseStatus.Paid)
        {
            TempData["PurchaseSuccess"] =
                $"Payment succeeded ({purchase.Currency} {purchase.AmountKes:N2}, Ref: {purchase.Reference}). '{purchase.ResourceTitle}' is unlocked for download anytime.";
            return RedirectToAction(nameof(MyPurchases));
        }

        TempData["PurchaseError"] =
            $"Payment failed (Ref: {purchase.Reference}). No charge was recorded. You can retry checkout anytime.";
        return RedirectToAction("Details", "Books", new { id = purchase.BookId });
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["PurchaseSuccess"] is string success)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Purchase Complete", Message = success };
        }

        if (TempData?["PurchaseError"] is string error)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Payment Notice", Message = error };
        }

        return null;
    }
}
