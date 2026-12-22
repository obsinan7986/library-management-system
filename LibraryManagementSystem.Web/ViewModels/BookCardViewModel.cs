using LibraryManagementSystem.Web.Services;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class BookCardViewModel
{
    public string Id { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Author { get; set; } = string.Empty;

    public string Category { get; set; } = string.Empty;

    public string Isbn { get; set; } = string.Empty;

    public int PublishedYear { get; set; }

    public int TotalCopies { get; set; }

    public int AvailableCopies { get; set; }

    public int HeldCopies { get; set; }

    public int WaitingCount { get; set; }

    public string ShelfLocation { get; set; } = string.Empty;

    public Models.BookFormat Format { get; set; } = Models.BookFormat.Physical;

    public string Summary { get; set; } = string.Empty;

    public string CoverAccent { get; set; } = "#172C49";

    public string? CoverImagePath { get; set; }

    public string? FallbackCoverPath { get; set; } = ICoverImageService.DefaultCoverPath;

    public bool IsArchived { get; set; }

    public bool IsRealDatabaseRecord { get; set; } = true;

    public bool CanBorrowDirectly { get; set; }

    public bool CanReserveDirectly { get; set; }

    public string? ActiveReservationId { get; set; }

    public Models.ReservationStatus? ActiveReservationStatus { get; set; }

    public int? ReservationQueuePosition { get; set; }

    public string? ReadyExpiresAtEat { get; set; }

    public bool IsAlreadyBorrowedOrRequested { get; set; }

    public string? BorrowRestrictionReason { get; set; }

    public bool IsAvailable => AvailableCopies > 0;
}
