using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace LibraryManagementSystem.Web.Controllers;

/// <summary>
/// Authenticated book catalog search plus Librarian/Admin book management (add, edit, archive).
/// </summary>
[Authorize]
public class BooksController : Controller
{
    private const int DefaultPageSize = 6;

    private readonly IBookService _bookService;
    private readonly ICoverImageService _coverImageService;
    private readonly IDigitalResourceService? _digitalResourceService;
    private readonly IReservationService? _reservationService;

    public BooksController(
        IBookService bookService,
        ICoverImageService coverImageService,
        IDigitalResourceService? digitalResourceService = null,
        IReservationService? reservationService = null)
    {
        _bookService = bookService;
        _coverImageService = coverImageService;
        _digitalResourceService = digitalResourceService;
        _reservationService = reservationService;
    }

    [HttpGet]
    public async Task<IActionResult> Index(
        string? query = null,
        string? category = null,
        string? availability = null,
        BookSortOption sortBy = BookSortOption.TitleAsc,
        bool includeArchived = false,
        int page = 1,
        CancellationToken cancellationToken = default)
    {
        var canManage = CanManageBooks();
        var showArchived = canManage && includeArchived;

        bool? onlyAvailable = availability?.ToLowerInvariant() switch
        {
            "available" => true,
            "unavailable" => false,
            _ => null
        };

        var paged = await _bookService.SearchBooksAsync(
            query,
            category,
            onlyAvailable,
            showArchived,
            sortBy,
            page,
            DefaultPageSize,
            cancellationToken);

        var categories = await _bookService.GetCategoriesAsync(showArchived, cancellationToken);
        var bookIds = paged.Items.Select(b => b.Id).ToList();
        var waitingCounts = _reservationService is null
            ? new Dictionary<string, int>(StringComparer.Ordinal)
            : await _reservationService.GetWaitingCountsByBookIdsAsync(bookIds, cancellationToken);

        var currentUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var isStudent = User?.IsInRole(nameof(UserRole.Student)) == true;
        var studentActiveReservations = isStudent && _reservationService is not null
            ? await _reservationService.GetActiveByStudentGroupedByBookAsync(currentUserId, cancellationToken)
            : new Dictionary<string, Reservation>(StringComparer.Ordinal);

        var cards = paged.Items.Select(book =>
        {
            var card = MapToCard(book);
            card.WaitingCount = waitingCounts.GetValueOrDefault(book.Id);
            if (isStudent && studentActiveReservations.TryGetValue(book.Id, out var res))
            {
                card.ActiveReservationId = res.Id;
                card.ActiveReservationStatus = res.Status;
                card.ReadyExpiresAtEat = TimeZoneHelper.FormatEastAfrica(res.ExpiresAtUtc);
            }
            else if (isStudent && !book.IsArchived && book.AvailableCopies <= 0)
            {
                card.CanReserveDirectly = true;
            }

            return card;
        }).ToList();

        var model = new BookListViewModel
        {
            Query = query,
            SelectedCategory = category,
            Availability = availability,
            SortBy = sortBy,
            IncludeArchived = showArchived,
            CanManageBooks = canManage,
            Page = paged.Page,
            PageSize = paged.PageSize,
            TotalPages = paged.TotalPages,
            TotalCount = paged.TotalCount,
            Categories = categories,
            Books = cards,
            Notice = ReadTempNotice()
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> Details(string id, CancellationToken cancellationToken = default)
    {
        var book = await _bookService.GetByIdAsync(id, cancellationToken);
        var canManage = CanManageBooks();

        if (book is null || (book.IsArchived && !canManage))
        {
            return NotFound();
        }

        var resources = _digitalResourceService is null
            ? Array.Empty<DigitalResource>()
            : await _digitalResourceService.GetForBookAsync(book.Id, cancellationToken);

        var currentUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var isStudent = User?.IsInRole(nameof(UserRole.Student)) == true;
        StudentBookReservationState? reservationState = null;
        if (_reservationService is not null)
        {
            reservationState = await _reservationService.GetStudentBookReservationStateAsync(
                isStudent ? currentUserId : string.Empty,
                book.Id,
                cancellationToken);
        }

        var activeQueueCount = 0;
        if (canManage && _reservationService is not null)
        {
            var queue = await _reservationService.GetBookQueueAsync(book.Id, cancellationToken);
            if (queue is not null)
            {
                activeQueueCount = queue.ReadyHolds.Count + queue.WaitingQueue.Count;
            }
        }

        var card = MapToCard(book);
        card.WaitingCount = reservationState?.WaitingCount ?? 0;

        var model = new BookDetailsViewModel
        {
            Book = card,
            CanManageBooks = canManage,
            WaitingQueueCount = reservationState?.WaitingCount ?? 0,
            ActiveQueueCount = activeQueueCount,
            StudentReservationId = reservationState?.ActiveReservation?.Id,
            StudentReservationStatus = reservationState?.ActiveReservation?.Status,
            StudentQueuePosition = reservationState?.QueuePosition,
            StudentReservationExpiresAtEat = TimeZoneHelper.FormatEastAfrica(reservationState?.ActiveReservation?.ExpiresAtUtc),
            DigitalResources = resources.Select(MapToResourceViewModel).ToList(),
            PreviewNotice = ReadTempNotice(),
            RecentBorrowings = new BorrowTableViewModel
            {
                Title = "Borrowing Activity",
                Subtitle = "View active loans, pending requests, or full borrowing history from your circulation menu",
                ShowBorrowerColumn = true,
                ShowActionButtons = false,
                Records = Array.Empty<BorrowRecordViewModel>()
            }
        };

        return View(model);
    }

    [HttpGet]
    public async Task<IActionResult> DownloadResource(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.PrepareDownloadAsync(
            bookId,
            resourceId,
            CanManageBooks(),
            actingUserId,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Digital file is unavailable.";
            return RedirectToAction(nameof(Details), new { id = bookId });
        }

        return File(result.Data.Content, result.Data.ContentType, result.Data.SafeFileName);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(26_214_400)]
    [RequestFormLimits(MultipartBodyLengthLimit = 26_214_400)]
    public async Task<IActionResult> UploadResourceFile(
        string bookId,
        string? title,
        IFormFile? resourceFile,
        bool rightsConfirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.AddFileAsync(
            bookId,
            title,
            resourceFile,
            rightsConfirmed,
            actingUserId,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Uploaded digital file '{result.Data!.Title}' ({result.Data.SafeFileName})."
            : result.ErrorMessage ?? "Unable to upload digital file.";

        return RedirectToAction(nameof(Details), new { id = bookId });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(26_214_400)]
    [RequestFormLimits(MultipartBodyLengthLimit = 26_214_400)]
    public async Task<IActionResult> ReplaceResourceFile(
        string bookId,
        string resourceId,
        IFormFile? resourceFile,
        bool rightsConfirmed = false,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.ReplaceFileAsync(
            bookId,
            resourceId,
            resourceFile,
            rightsConfirmed,
            actingUserId,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Replaced file for '{result.Data!.Title}' ({result.Data.SafeFileName})."
            : result.ErrorMessage ?? "Unable to replace digital file.";

        return RedirectToAction(nameof(Details), new { id = bookId });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddResourceLink(
        string bookId,
        string? title,
        string? url,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.AddLinkAsync(
            bookId,
            title,
            url,
            actingUserId,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Added online link '{result.Data!.Title}'."
            : result.ErrorMessage ?? "Unable to add online link.";

        return RedirectToAction(nameof(Details), new { id = bookId });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveResource(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.RemoveResourceAsync(
            bookId,
            resourceId,
            actingUserId,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? "Digital resource removed."
            : result.ErrorMessage ?? "Unable to remove digital resource.";

        return RedirectToAction(nameof(Details), new { id = bookId });
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public IActionResult Create()
    {
        return View(new BookFormViewModel());
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Create(BookFormViewModel model, CancellationToken cancellationToken)
    {
        if (!ModelState.IsValid)
        {
            return View(model);
        }

        string? uploadedCoverPath = null;
        if (model.CoverImage is not null && model.CoverImage.Length > 0)
        {
            var coverResult = await _coverImageService.SaveCoverAsync(model.CoverImage, cancellationToken);
            if (!coverResult.Succeeded)
            {
                ModelState.AddModelError(nameof(model.CoverImage), coverResult.ErrorMessage ?? "Invalid cover image.");
                return View(model);
            }

            uploadedCoverPath = coverResult.Data;
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var input = new BookUpsertInput(
            model.Title,
            model.Author,
            model.Isbn,
            model.Category,
            model.Description,
            model.PublicationYear,
            model.ShelfLocation,
            model.TotalCopies,
            uploadedCoverPath);

        var result = await _bookService.CreateBookAsync(input, actingUserId, cancellationToken);
        if (!result.Succeeded || result.Data is null)
        {
            _coverImageService.DeleteCoverIfUploaded(uploadedCoverPath);
            model.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Could Not Add Book",
                Message = result.ErrorMessage ?? "Unable to save book."
            };
            return View(model);
        }

        TempData["BookSuccess"] = $"Added '{result.Data.Title}' to the catalog.";
        return RedirectToAction(nameof(Details), new { id = result.Data.Id });
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Edit(string id, CancellationToken cancellationToken)
    {
        var book = await _bookService.GetByIdAsync(id, cancellationToken);
        if (book is null)
        {
            return NotFound();
        }

        var model = new BookFormViewModel
        {
            Id = book.Id,
            Title = book.Title,
            Author = book.Author,
            Isbn = book.Isbn,
            Category = book.Category,
            Description = book.Summary,
            PublicationYear = book.PublishedYear,
            ShelfLocation = book.ShelfLocation,
            TotalCopies = book.TotalCopies,
            AvailableCopies = book.AvailableCopies,
            HeldCopies = book.HeldCopies,
            ExistingCoverImagePath = _coverImageService.ResolveEffectiveCoverPath(book.CoverImagePath),
            IsArchived = book.IsArchived
        };

        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Edit(string id, BookFormViewModel model, CancellationToken cancellationToken)
    {
        var existing = await _bookService.GetByIdAsync(id, cancellationToken);
        if (existing is null)
        {
            return NotFound();
        }

        model.Id = existing.Id;
        model.AvailableCopies = existing.AvailableCopies;
        model.HeldCopies = existing.HeldCopies;
        model.ExistingCoverImagePath = existing.CoverImagePath;
        model.IsArchived = existing.IsArchived;

        if (!ModelState.IsValid)
        {
            return View(model);
        }

        string? newCoverPath = null;
        if (model.CoverImage is not null && model.CoverImage.Length > 0)
        {
            var coverResult = await _coverImageService.SaveCoverAsync(model.CoverImage, cancellationToken);
            if (!coverResult.Succeeded)
            {
                ModelState.AddModelError(nameof(model.CoverImage), coverResult.ErrorMessage ?? "Invalid cover image.");
                return View(model);
            }

            newCoverPath = coverResult.Data;
        }

        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var input = new BookUpsertInput(
            model.Title,
            model.Author,
            model.Isbn,
            model.Category,
            model.Description,
            model.PublicationYear,
            model.ShelfLocation,
            model.TotalCopies,
            newCoverPath);

        var oldCoverPath = existing.CoverImagePath;
        var result = await _bookService.UpdateBookAsync(id, input, actingUserId, cancellationToken);
        if (!result.Succeeded || result.Data is null)
        {
            _coverImageService.DeleteCoverIfUploaded(newCoverPath);
            model.Notice = new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Could Not Update Book",
                Message = result.ErrorMessage ?? "Unable to update book."
            };
            return View(model);
        }

        if (!string.IsNullOrWhiteSpace(newCoverPath) &&
            !string.Equals(oldCoverPath, newCoverPath, StringComparison.OrdinalIgnoreCase))
        {
            _coverImageService.DeleteCoverIfUploaded(oldCoverPath);
        }

        TempData["BookSuccess"] = $"Updated '{result.Data.Title}' ({result.Data.AvailableCopies}/{result.Data.TotalCopies} available).";
        return RedirectToAction(nameof(Details), new { id = result.Data.Id });
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Archive(string id, CancellationToken cancellationToken)
    {
        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _bookService.ArchiveBookAsync(id, actingUserId, cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Unable to archive book.";
            return RedirectToAction(nameof(Details), new { id });
        }

        TempData["BookSuccess"] = $"Archived '{result.Data!.Title}'. Historical records are preserved.";
        return RedirectToAction(nameof(Index));
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> Restore(string id, CancellationToken cancellationToken)
    {
        var actingUserId = User.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _bookService.RestoreBookAsync(id, actingUserId, cancellationToken);

        if (!result.Succeeded)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Unable to restore book.";
        }
        else
        {
            TempData["BookSuccess"] = $"Restored '{result.Data!.Title}' to the active catalog.";
        }

        return RedirectToAction(nameof(Details), new { id });
    }

    private bool CanManageBooks()
    {
        return User?.IsInRole(nameof(UserRole.Librarian)) == true
            || User?.IsInRole(nameof(UserRole.Admin)) == true;
    }

    private AlertBannerViewModel? ReadTempNotice()
    {
        if (TempData?["BookSuccess"] is string successMsg)
        {
            return new AlertBannerViewModel { Tone = "success", Title = "Success", Message = successMsg };
        }

        if (TempData?["BookError"] is string errorMsg)
        {
            return new AlertBannerViewModel { Tone = "danger", Title = "Action Blocked", Message = errorMsg };
        }

        return null;
    }

    private BookCardViewModel MapToCard(Book book)
    {
        return new BookCardViewModel
        {
            Id = book.Id,
            Title = book.Title,
            Author = book.Author,
            Category = book.Category,
            Isbn = book.Isbn,
            PublishedYear = book.PublishedYear,
            TotalCopies = book.TotalCopies,
            AvailableCopies = book.AvailableCopies,
            HeldCopies = book.HeldCopies,
            ShelfLocation = book.ShelfLocation,
            Summary = book.Summary,
            CoverImagePath = _coverImageService.ResolveEffectiveCoverPath(book.CoverImagePath),
            FallbackCoverPath = ICoverImageService.DefaultCoverPath,
            IsArchived = book.IsArchived
        };
    }

    private static DigitalResourceViewModel MapToResourceViewModel(DigitalResource resource)
    {
        return new DigitalResourceViewModel
        {
            Id = resource.Id,
            BookId = resource.BookId,
            Kind = resource.Kind,
            Title = resource.Title,
            SafeFileName = resource.SafeFileName,
            ExtensionLabel = string.IsNullOrWhiteSpace(resource.DetectedExtension)
                ? (resource.Kind == DigitalResourceKind.Link ? "LINK" : "FILE")
                : resource.DetectedExtension.TrimStart('.').ToUpperInvariant(),
            FormattedSize = FormatFileSize(resource.FileSizeBytes),
            Url = resource.Url,
            RightsConfirmed = resource.RightsConfirmed,
            CreatedAtEat = TimeZoneHelper.FormatEastAfrica(resource.CreatedAtUtc, "MMM dd, yyyy HH:mm")
        };
    }

    private static string FormatFileSize(long bytes)
    {
        if (bytes <= 0)
        {
            return "—";
        }

        if (bytes >= 1024 * 1024)
        {
            return $"{bytes / (1024d * 1024d):F2} MB";
        }

        if (bytes >= 1024)
        {
            return $"{Math.Round(bytes / 1024d):F0} KB";
        }

        return $"{bytes} B";
    }
}
