using System.ComponentModel.DataAnnotations;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Rendering;

namespace LibraryManagementSystem.Web.ViewModels;

public sealed class BookListViewModel
{
    public string? Query { get; set; }

    public string? SelectedCategory { get; set; }

    public string? Availability { get; set; }

    public BookSortOption SortBy { get; set; } = BookSortOption.TitleAsc;

    public bool IncludeArchived { get; set; }

    public bool CanManageBooks { get; set; }

    public int Page { get; set; } = 1;

    public int PageSize { get; set; } = 9;

    public int TotalPages { get; set; } = 1;

    public long TotalCount { get; set; }

    public bool HasPreviousPage => Page > 1;

    public bool HasNextPage => Page < TotalPages;

    public IReadOnlyList<string> Categories { get; set; } = Array.Empty<string>();

    public IReadOnlyList<CategoryCardViewModel> CategoryChips { get; set; } = Array.Empty<CategoryCardViewModel>();

    public IReadOnlyList<BookCardViewModel> Books { get; set; } = Array.Empty<BookCardViewModel>();

    public AlertBannerViewModel? Notice { get; set; }
}

public sealed class BookDetailsViewModel
{
    public BookCardViewModel Book { get; set; } = new();

    public bool CanManageBooks { get; set; }

    public int WaitingQueueCount { get; set; }

    public int ActiveQueueCount { get; set; }

    public bool HasActiveStudentReservation => !string.IsNullOrWhiteSpace(StudentReservationId);

    public string? StudentReservationId { get; set; }

    public ReservationStatus? StudentReservationStatus { get; set; }

    public int? StudentQueuePosition { get; set; }

    public string? StudentReservationExpiresAtEat { get; set; }

    public IReadOnlyList<DigitalResourceViewModel> DigitalResources { get; set; } = Array.Empty<DigitalResourceViewModel>();

    public BorrowTableViewModel RecentBorrowings { get; set; } = new();

    public AlertBannerViewModel? PreviewNotice { get; set; }
}

public sealed class DigitalResourceViewModel
{
    public string Id { get; set; } = string.Empty;

    public string BookId { get; set; } = string.Empty;

    public DigitalResourceKind Kind { get; set; }

    public string Title { get; set; } = string.Empty;

    public string? SafeFileName { get; set; }

    public string? ExtensionLabel { get; set; }

    public string FormattedSize { get; set; } = string.Empty;

    public string? Url { get; set; }

    public DigitalResourceAccessType AccessType { get; set; } = DigitalResourceAccessType.BorrowToRead;

    public decimal? PriceKes { get; set; }

    public bool RightsConfirmed { get; set; }

    public string CreatedAtEat { get; set; } = string.Empty;

    public string AccessLabel => AccessType switch
    {
        DigitalResourceAccessType.Free => "Free",
        DigitalResourceAccessType.Paid => PriceKes.HasValue
            ? $"Paid · KES {PriceKes.Value:N2}"
            : "Paid",
        _ => "Borrow to Read"
    };

    public string AccessBadgeClass => AccessType switch
    {
        DigitalResourceAccessType.Free => "text-bg-success",
        DigitalResourceAccessType.Paid => "text-bg-warning",
        _ => "text-bg-info"
    };

    public bool IsPdf =>
        Kind == DigitalResourceKind.File
        && string.Equals(ExtensionLabel, "PDF", StringComparison.OrdinalIgnoreCase);

    public bool CanUserOpen { get; set; } = true;

    public bool IsAccessEndedForUser { get; set; }

    public bool IsPurchasedByUser { get; set; }

    public string? AccessHint { get; set; }
}

public sealed class PdfReaderViewModel
{
    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string ResourceId { get; set; } = string.Empty;

    public string ResourceTitle { get; set; } = string.Empty;

    public string AccessLabel { get; set; } = "Borrow to Read";

    public bool IsStaffPreview { get; set; }

    public string? DueAtEat { get; set; }

    public string? DaysLeftLabel { get; set; }
}

public sealed class AccessEndedViewModel
{
    public string BookId { get; set; } = string.Empty;

    public string BookTitle { get; set; } = string.Empty;

    public string ResourceTitle { get; set; } = string.Empty;

    public bool IsAccessEnded { get; set; }

    public string Message { get; set; } = string.Empty;
}

public sealed class PendingDigitalFileInputViewModel
{
    public string? Title { get; set; }

    public List<IFormFile> Files { get; set; } = [];

    public DigitalResourceAccessType AccessType { get; set; } = DigitalResourceAccessType.BorrowToRead;

    [Range(1, 100000, ErrorMessage = "Paid price must be between KES 1 and KES 100,000.")]
    public decimal? PriceKes { get; set; }

    public bool RightsConfirmed { get; set; }
}

public sealed class PendingDigitalLinkInputViewModel
{
    public string? Title { get; set; }

    public string? Url { get; set; }

    public DigitalResourceAccessType AccessType { get; set; } = DigitalResourceAccessType.BorrowToRead;

    [Range(1, 100000, ErrorMessage = "Paid price must be between KES 1 and KES 100,000.")]
    public decimal? PriceKes { get; set; }
}

public sealed class BookFormViewModel : IValidatableObject
{
    public string? Id { get; set; }

    [Required(ErrorMessage = "Book title is required.")]
    [StringLength(200, MinimumLength = 2, ErrorMessage = "Title must be between 2 and 200 characters.")]
    public string Title { get; set; } = string.Empty;

    [Required(ErrorMessage = "Author name is required.")]
    [StringLength(150, MinimumLength = 2, ErrorMessage = "Author must be between 2 and 150 characters.")]
    public string Author { get; set; } = string.Empty;

    [Required(ErrorMessage = "ISBN is required.")]
    [StringLength(32, MinimumLength = 5, ErrorMessage = "ISBN must be between 5 and 32 characters.")]
    [Display(Name = "ISBN")]
    public string Isbn { get; set; } = string.Empty;

    [Required(ErrorMessage = "Category is required.")]
    [StringLength(80, MinimumLength = 2, ErrorMessage = "Category must be between 2 and 80 characters.")]
    public string Category { get; set; } = string.Empty;

    public IReadOnlyList<SelectListItem> CategoryOptions { get; set; } = Array.Empty<SelectListItem>();

    [Required(ErrorMessage = "Description is required.")]
    [StringLength(2000, MinimumLength = 10, ErrorMessage = "Description must be between 10 and 2000 characters.")]
    public string Description { get; set; } = string.Empty;

    [Required(ErrorMessage = "Publication year is required.")]
    [Range(1450, 2100, ErrorMessage = "Publication year must be between 1450 and 2100.")]
    [Display(Name = "Publication Year")]
    public int PublicationYear { get; set; } = DateTime.UtcNow.Year;

    [Display(Name = "Format")]
    public BookFormat Format { get; set; } = BookFormat.Physical;

    [StringLength(80, ErrorMessage = "Shelf location cannot exceed 80 characters.")]
    [Display(Name = "Shelf Location")]
    public string? ShelfLocation { get; set; } = "Floor 1 · General";

    [Range(0, 1000, ErrorMessage = "Total copies must be between 0 and 1000.")]
    [Display(Name = "Total Copies")]
    public int TotalCopies { get; set; } = 1;

    public int AvailableCopies { get; set; }

    public int HeldCopies { get; set; }

    public string? ExistingCoverImagePath { get; set; }

    public bool IsArchived { get; set; }

    [Display(Name = "Cover Image (JPG or PNG, max 2 MB)")]
    public IFormFile? CoverImage { get; set; }

    public List<PendingDigitalFileInputViewModel> NewDigitalFiles { get; set; } = [];

    public List<PendingDigitalLinkInputViewModel> NewDigitalLinks { get; set; } = [];

    public IReadOnlyList<DigitalResourceViewModel> ExistingResources { get; set; } = Array.Empty<DigitalResourceViewModel>();

    public AlertBannerViewModel? Notice { get; set; }

    public string EffectiveCoverPath =>
        string.IsNullOrWhiteSpace(ExistingCoverImagePath)
            ? ICoverImageService.DefaultCoverPath
            : ExistingCoverImagePath;

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (Format != BookFormat.DigitalOnly && TotalCopies < 1 && string.IsNullOrWhiteSpace(Id))
        {
            yield return new ValidationResult(
                "Total copies must be at least 1 for Physical or Both format books.",
                [nameof(TotalCopies)]);
        }
    }
}
