using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class PurchaseRowViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string ResourceId { get; set; } = string.Empty;

    public string ResourceTitle { get; set; } = string.Empty;

    public DigitalResourceKind ResourceKind { get; set; }

    public string ExtensionLabel { get; set; } = "FILE";

    public bool IsPdf { get; set; }

    public decimal AmountKes { get; set; }

    public string Currency { get; set; } = "KES";

    public PurchaseStatus Status { get; set; }

    public string Reference { get; set; } = string.Empty;

    public string Provider { get; set; } = "Fake";

    public string? FailureReason { get; set; }

    public string CreatedAtEat { get; set; } = "—";

    public string CompletedAtEat { get; set; } = "—";
}

public sealed class MyPurchasesViewModel
{
    public int PaidCount { get; set; }

    public decimal TotalSpentKes { get; set; }

    public string Currency { get; set; } = "KES";

    public IReadOnlyList<PurchaseRowViewModel> Items { get; set; } = Array.Empty<PurchaseRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class FakeCheckoutViewModel
{
    public string PurchaseId { get; set; } = string.Empty;

    public string Reference { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string ResourceId { get; set; } = string.Empty;

    public string ResourceTitle { get; set; } = string.Empty;

    public decimal AmountKes { get; set; }

    public string Currency { get; set; } = "KES";

    public string Provider { get; set; } = "Fake";

    public string CreatedAtEat { get; set; } = "—";
}
