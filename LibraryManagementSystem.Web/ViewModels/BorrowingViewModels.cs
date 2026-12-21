namespace LibraryManagementSystem.Web.ViewModels;

public sealed class BorrowRequestRowViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string BookAuthor { get; set; } = string.Empty;

    public string BookIsbn { get; set; } = string.Empty;

    public int BookAvailableCopies { get; set; }

    public int BookTotalCopies { get; set; }

    public string StudentName { get; set; } = string.Empty;

    public string StudentEmail { get; set; } = string.Empty;

    public BorrowStatus DisplayStatus { get; set; }

    public bool CanCancel { get; set; }

    public int DaysLateEat { get; set; }

    public decimal AccruedOverdueAmountKes { get; set; }

    public string RequestedAtEat { get; set; } = "—";

    public string BorrowedAtEat { get; set; } = "—";

    public string DueAtEat { get; set; } = "—";

    public string ReturnedAtEat { get; set; } = "—";

    public string? RejectionReason { get; set; }

    public int ExtensionCount { get; set; }

    public string? ExtensionReason { get; set; }

    public string ExtendedAtEat { get; set; } = "—";

    public bool HasUnpaidFine { get; set; }

    public bool CanExtend { get; set; }

    public string? ReservationId { get; set; }

    public bool UsesHeldCopy => !string.IsNullOrWhiteSpace(ReservationId);
}

public sealed class FineRowViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BorrowRequestId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string StudentName { get; set; } = string.Empty;

    public string StudentEmail { get; set; } = string.Empty;

    public decimal Amount { get; set; }

    public string Currency { get; set; } = "KES";

    public string Reason { get; set; } = string.Empty;

    public bool IsPaid { get; set; }

    public bool IsWaived { get; set; }

    public bool IsSettled { get; set; }

    public string StatusLabel => IsWaived ? "Waived" : IsPaid ? "Paid" : "Unpaid";

    public string IssuedAtEat { get; set; } = "—";

    public string SettledAtEat { get; set; } = "—";

    public string? WaiveReason { get; set; }
}

public sealed class MyBooksViewModel
{
    public int ActiveOrPendingCount { get; set; }

    public int MaxAllowed { get; set; } = 3;

    public decimal CurrentOverdueTotalKes { get; set; }

    public decimal UnpaidFinesTotalKes { get; set; }

    public IReadOnlyList<BorrowRequestRowViewModel> Items { get; set; } = Array.Empty<BorrowRequestRowViewModel>();

    public IReadOnlyList<FineRowViewModel> Fines { get; set; } = Array.Empty<FineRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class PendingRequestsViewModel
{
    public IReadOnlyList<BorrowRequestRowViewModel> Items { get; set; } = Array.Empty<BorrowRequestRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class ActiveLoansViewModel
{
    public string? Query { get; set; }

    public bool IsDevelopment { get; set; }

    public IReadOnlyList<BorrowRequestRowViewModel> Items { get; set; } = Array.Empty<BorrowRequestRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class FineListViewModel
{
    public string? StatusFilter { get; set; }

    public string? Query { get; set; }

    public bool IsAdmin { get; set; }

    public IReadOnlyList<FineRowViewModel> Fines { get; set; } = Array.Empty<FineRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}
