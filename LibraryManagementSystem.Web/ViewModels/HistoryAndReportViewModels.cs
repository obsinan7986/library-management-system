using LibraryManagementSystem.Web.Repositories;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class BorrowingHistoryRowViewModel
{
    public string Id { get; set; } = string.Empty;
    public string BookId { get; set; } = string.Empty;
    public string BookTitle { get; set; } = string.Empty;
    public string BookAuthor { get; set; } = string.Empty;
    public string BookIsbn { get; set; } = string.Empty;
    public string BorrowerUserId { get; set; } = string.Empty;
    public string BorrowerName { get; set; } = string.Empty;
    public string BorrowerEmail { get; set; } = string.Empty;
    public BorrowStatus Status { get; set; }
    public string RequestDateEat { get; set; } = "—";
    public string BorrowDateEat { get; set; } = "—";
    public string DueDateEat { get; set; } = "—";
    public string ReturnDateEat { get; set; } = "—";
    public int DaysLate { get; set; }
    public decimal EstimatedFineKes { get; set; }
    public string? RejectionReason { get; set; }
}

public sealed class BorrowingHistoryPageViewModel
{
    public bool IsStaffView { get; set; }
    public string? Query { get; set; }
    public string? Status { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public PagedResult<BorrowingHistoryRowViewModel> Results { get; set; }
        = new(Array.Empty<BorrowingHistoryRowViewModel>(), 0, 1, 10);
}

public enum ReportTab
{
    Borrowing,
    Overdue,
    Fines,
    Sales
}

public sealed class OverdueReportRowViewModel
{
    public string BorrowRequestId { get; set; } = string.Empty;
    public string BookId { get; set; } = string.Empty;
    public string BookTitle { get; set; } = string.Empty;
    public string BookIsbn { get; set; } = string.Empty;
    public string BorrowerName { get; set; } = string.Empty;
    public string BorrowerEmail { get; set; } = string.Empty;
    public string BorrowDateEat { get; set; } = "—";
    public string DueDateEat { get; set; } = "—";
    public int DaysLate { get; set; }
    public decimal AccruedFineKes { get; set; }
}

public sealed class FineReportRowViewModel
{
    public string FineId { get; set; } = string.Empty;
    public string BorrowRequestId { get; set; } = string.Empty;
    public string BookTitle { get; set; } = string.Empty;
    public string BorrowerName { get; set; } = string.Empty;
    public string BorrowerEmail { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "KES";
    public string Status { get; set; } = "Unpaid";
    public string Reason { get; set; } = string.Empty;
    public string IssuedAtEat { get; set; } = "—";
    public string SettledAtEat { get; set; } = "—";
}

public sealed class SalesReportRowViewModel
{
    public string PurchaseId { get; set; } = string.Empty;
    public string Reference { get; set; } = string.Empty;
    public string BookTitle { get; set; } = string.Empty;
    public string ResourceTitle { get; set; } = string.Empty;
    public string BuyerName { get; set; } = string.Empty;
    public string BuyerEmail { get; set; } = string.Empty;
    public decimal AmountKes { get; set; }
    public string Currency { get; set; } = "KES";
    public string Status { get; set; } = "Pending";
    public string Provider { get; set; } = "Fake";
    public string DateEat { get; set; } = "—";
}

public sealed class ReportsPageViewModel
{
    public ReportTab ActiveTab { get; set; } = ReportTab.Borrowing;
    public bool IsAdmin { get; set; }
    public decimal TotalDigitalSalesKes { get; set; }
    public int TotalPaidPurchasesCount { get; set; }
    public DateOnly? FromDate { get; set; }
    public DateOnly? ToDate { get; set; }
    public string? StatusFilter { get; set; }
    public string GeneratedAtEat { get; set; } = string.Empty;

    // Summary metrics for whichever report is active
    public IReadOnlyList<StatCardViewModel> SummaryCards { get; set; } = Array.Empty<StatCardViewModel>();

    public IReadOnlyList<BorrowingHistoryRowViewModel> BorrowingRows { get; set; } = Array.Empty<BorrowingHistoryRowViewModel>();
    public IReadOnlyList<OverdueReportRowViewModel> OverdueRows { get; set; } = Array.Empty<OverdueReportRowViewModel>();
    public IReadOnlyList<FineReportRowViewModel> FineRows { get; set; } = Array.Empty<FineReportRowViewModel>();
    public IReadOnlyList<SalesReportRowViewModel> SalesRows { get; set; } = Array.Empty<SalesReportRowViewModel>();
}
