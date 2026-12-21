using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class ReservationRowViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string BookAuthor { get; set; } = string.Empty;

    public string BookIsbn { get; set; } = string.Empty;

    public int BookAvailableCopies { get; set; }

    public int BookHeldCopies { get; set; }

    public int BookTotalCopies { get; set; }

    public string StudentName { get; set; } = string.Empty;

    public string StudentEmail { get; set; } = string.Empty;

    public ReservationStatus Status { get; set; }

    public int? QueuePosition { get; set; }

    public string CreatedAtEat { get; set; } = "—";

    public string ReadyAtEat { get; set; } = "—";

    public string ExpiresAtEat { get; set; } = "—";

    public string FulfilledAtEat { get; set; } = "—";

    public string? FulfilledBorrowRequestId { get; set; }

    public string CancelledAtEat { get; set; } = "—";

    public string ExpiredAtEat { get; set; } = "—";

    public bool CanCancel => Status is ReservationStatus.Waiting or ReservationStatus.Ready;

    public bool CanFulfill => Status == ReservationStatus.Ready;
}

public sealed class MyReservationsViewModel
{
    public int ActiveCount { get; set; }

    public int MaxAllowed { get; set; } = 3;

    public int HoldDurationHours { get; set; } = 48;

    public IReadOnlyList<ReservationRowViewModel> ActiveReservations { get; set; } = Array.Empty<ReservationRowViewModel>();

    public IReadOnlyList<ReservationRowViewModel> HistoryReservations { get; set; } = Array.Empty<ReservationRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class ReservationQueueOverviewItemViewModel
{
    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string BookAuthor { get; set; } = string.Empty;

    public string BookIsbn { get; set; } = string.Empty;

    public int AvailableCopies { get; set; }

    public int HeldCopies { get; set; }

    public int TotalCopies { get; set; }

    public int ReadyCount { get; set; }

    public int WaitingCount { get; set; }

    public string EarliestExpiryEat { get; set; } = "—";
}

public sealed class ReservationQueuesViewModel
{
    public int TotalReadyHolds { get; set; }

    public int TotalWaitingEntries { get; set; }

    public IReadOnlyList<ReservationQueueOverviewItemViewModel> Queues { get; set; } = Array.Empty<ReservationQueueOverviewItemViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class BookReservationQueueViewModel
{
    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string BookAuthor { get; set; } = string.Empty;

    public string BookIsbn { get; set; } = string.Empty;

    public int AvailableCopies { get; set; }

    public int HeldCopies { get; set; }

    public int TotalCopies { get; set; }

    public bool IsArchived { get; set; }

    public IReadOnlyList<ReservationRowViewModel> ReadyHolds { get; set; } = Array.Empty<ReservationRowViewModel>();

    public IReadOnlyList<ReservationRowViewModel> WaitingQueue { get; set; } = Array.Empty<ReservationRowViewModel>();

    public IReadOnlyList<ReservationRowViewModel> History { get; set; } = Array.Empty<ReservationRowViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}
