using System.Security.Claims;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Rendering;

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
    private readonly ICategoryService? _categoryService;
    private readonly IPurchaseService? _purchaseService;
    private readonly TimeProvider _timeProvider;

    public BooksController(
        IBookService bookService,
        ICoverImageService coverImageService,
        IDigitalResourceService? digitalResourceService = null,
        IReservationService? reservationService = null,
        ICategoryService? categoryService = null,
        TimeProvider? timeProvider = null,
        IPurchaseService? purchaseService = null)
    {
        _bookService = bookService;
        _coverImageService = coverImageService;
        _digitalResourceService = digitalResourceService;
        _reservationService = reservationService;
        _categoryService = categoryService;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _purchaseService = purchaseService;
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

        IReadOnlyList<string> categories;
        IReadOnlyList<CategoryCardViewModel> categoryChips;
        if (_categoryService is not null)
        {
            var summaries = await _categoryService.GetAllWithCountsAsync(
                includeInactive: showArchived,
                includeArchivedBooks: showArchived,
                cancellationToken);

            var visibleSummaries = summaries
                .Where(c => c.IsActive || c.BookCount > 0 || string.Equals(c.Name, category, StringComparison.OrdinalIgnoreCase))
                .ToList();

            categoryChips = visibleSummaries.Select(c => new CategoryCardViewModel
            {
                Id = c.Id,
                Name = c.Name,
                Description = c.Description,
                IsActive = c.IsActive,
                BookCount = c.BookCount,
                AvailableCopies = c.AvailableCopies
            }).ToList();

            categories = visibleSummaries
                .Select(c => c.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        else
        {
            categories = await _bookService.GetCategoriesAsync(showArchived, cancellationToken);
            categoryChips = categories.Select(c => new CategoryCardViewModel { Name = c }).ToList();
        }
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
            CategoryChips = categoryChips,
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

        var purchasedResourceIds = !canManage && !string.IsNullOrWhiteSpace(currentUserId) && _purchaseService is not null
            ? await _purchaseService.GetPurchasedResourceIdsForUserAsync(currentUserId, cancellationToken)
            : new HashSet<string>(StringComparer.Ordinal);

        var resourceViewModels = new List<DigitalResourceViewModel>(resources.Count);
        foreach (var resource in resources)
        {
            var vm = MapToResourceViewModel(resource);
            if (!canManage && resource.AccessType == DigitalResourceAccessType.BorrowToRead && _digitalResourceService is not null)
            {
                var decision = await _digitalResourceService.AuthorizeOpenAsync(
                    book.Id,
                    resource.Id,
                    isStaff: false,
                    actingUserId: currentUserId,
                    cancellationToken);

                vm.CanUserOpen = decision.Allowed;
                vm.IsAccessEndedForUser = decision.IsAccessEnded;
                vm.AccessHint = decision.ErrorMessage;
            }
            else if (!canManage && resource.AccessType == DigitalResourceAccessType.Paid)
            {
                var isPurchased = purchasedResourceIds.Contains(resource.Id);
                vm.IsPurchasedByUser = isPurchased;
                vm.CanUserOpen = isPurchased;
                vm.AccessHint = isPurchased ? "Purchased — available anytime." : null;
            }
            else
            {
                vm.CanUserOpen = true;
            }

            resourceViewModels.Add(vm);
        }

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
            DigitalResources = resourceViewModels,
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
    public async Task<IActionResult> ReadPdf(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var isStaff = CanManageBooks();
        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var decision = await _digitalResourceService.PrepareViewerAsync(
            bookId,
            resourceId,
            isStaff,
            actingUserId,
            cancellationToken);

        ApplyNoStoreAndNoSniffHeaders();

        if (!decision.Allowed || decision.Resource is null || decision.Book is null)
        {
            if (Response is not null)
            {
                Response.StatusCode = StatusCodes.Status403Forbidden;
            }

            return View("AccessEnded", new AccessEndedViewModel
            {
                BookId = bookId,
                BookTitle = decision.Book?.Title ?? "Library Book",
                ResourceTitle = decision.Resource?.Title ?? "Digital Resource",
                IsAccessEnded = decision.IsAccessEnded,
                Message = decision.ErrorMessage ?? "Reading access is unavailable for this resource."
            });
        }

        var vm = MapToResourceViewModel(decision.Resource);
        string? dueAtEat = null;
        string? daysLeftLabel = null;
        if (decision.ActiveLoan?.DueDateUtc is DateTime dueUtc)
        {
            dueAtEat = TimeZoneHelper.FormatEastAfrica(dueUtc, "MMM dd, yyyy HH:mm");
            var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
            var daysLeft = (TimeZoneHelper.ToEastAfricaDate(dueUtc).DayNumber - TimeZoneHelper.ToEastAfricaDate(utcNow).DayNumber);
            daysLeftLabel = daysLeft switch
            {
                > 1 => $"{daysLeft} days left",
                1 => "1 day left",
                0 => "Due today",
                _ => "Due date passed"
            };
        }

        return View("ReadPdf", new PdfReaderViewModel
        {
            BookId = decision.Book.Id,
            BookTitle = decision.Book.Title,
            ResourceId = decision.Resource.Id,
            ResourceTitle = decision.Resource.Title,
            AccessLabel = vm.AccessLabel,
            IsStaffPreview = isStaff,
            DueAtEat = dueAtEat,
            DaysLeftLabel = daysLeftLabel
        });
    }

    [HttpGet]
    public async Task<IActionResult> ViewPdfStream(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        ApplyNoStoreAndNoSniffHeaders();
        if (Response is not null)
        {
            Response.Headers["X-Frame-Options"] = "SAMEORIGIN";
            Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; frame-ancestors 'self'; object-src 'self' blob:; base-uri 'self'";
        }

        var isStaff = CanManageBooks();
        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var result = await _digitalResourceService.OpenFileContentAsync(
            bookId,
            resourceId,
            isStaff,
            actingUserId,
            inlinePdfOnly: true,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            return StatusCode(StatusCodes.Status403Forbidden, result.ErrorMessage ?? "Your reading access has ended.");
        }

        if (Response is not null)
        {
            Response.Headers["Content-Disposition"] = $"inline; filename=\"{result.Data.SafeFileName}\"";
        }

        return File(result.Data.Content, "application/pdf");
    }

    [HttpGet]
    public async Task<IActionResult> OpenResourceLink(
        string bookId,
        string resourceId,
        CancellationToken cancellationToken = default)
    {
        if (_digitalResourceService is null)
        {
            return NotFound();
        }

        var isStaff = CanManageBooks();
        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var decision = await _digitalResourceService.AuthorizeOpenAsync(
            bookId,
            resourceId,
            isStaff,
            actingUserId,
            cancellationToken);

        ApplyNoStoreAndNoSniffHeaders();

        if (!decision.Allowed || decision.Resource is null || decision.Resource.Kind != DigitalResourceKind.Link || string.IsNullOrWhiteSpace(decision.Resource.Url))
        {
            if (Response is not null)
            {
                Response.StatusCode = StatusCodes.Status403Forbidden;
            }

            return View("AccessEnded", new AccessEndedViewModel
            {
                BookId = bookId,
                BookTitle = decision.Book?.Title ?? "Library Book",
                ResourceTitle = decision.Resource?.Title ?? "Online Resource",
                IsAccessEnded = decision.IsAccessEnded,
                Message = decision.ErrorMessage ?? "Access to this resource is restricted."
            });
        }

        return Redirect(decision.Resource.Url);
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

        ApplyNoStoreAndNoSniffHeaders();

        var isStaff = CanManageBooks();
        var actingUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier) ?? string.Empty;
        var decision = await _digitalResourceService.AuthorizeOpenAsync(
            bookId,
            resourceId,
            isStaff,
            actingUserId,
            cancellationToken);

        if (!decision.Allowed)
        {
            if (decision.IsAccessEnded)
            {
                if (Response is not null)
                {
                    Response.StatusCode = StatusCodes.Status403Forbidden;
                }

                return View("AccessEnded", new AccessEndedViewModel
                {
                    BookId = bookId,
                    BookTitle = decision.Book?.Title ?? "Library Book",
                    ResourceTitle = decision.Resource?.Title ?? "Digital Resource",
                    IsAccessEnded = true,
                    Message = decision.ErrorMessage ?? "Your reading access has ended."
                });
            }

            TempData["BookError"] = decision.ErrorMessage ?? "Digital file is unavailable.";
            return RedirectToAction(nameof(Details), new { id = bookId });
        }

        if (decision.ShouldOpenInlinePdf
            && !isStaff
            && decision.Resource?.AccessType == DigitalResourceAccessType.BorrowToRead
            && decision.ActiveLoan is not null)
        {
            return RedirectToAction(nameof(ReadPdf), new { bookId, resourceId });
        }

        var result = await _digitalResourceService.PrepareDownloadAsync(
            bookId,
            resourceId,
            isStaff,
            actingUserId,
            cancellationToken);

        if (!result.Succeeded || result.Data is null)
        {
            TempData["BookError"] = result.ErrorMessage ?? "Digital file is unavailable.";
            return RedirectToAction(nameof(Details), new { id = bookId });
        }

        return File(result.Data.Content, result.Data.ContentType, result.Data.SafeFileName);
    }

    private void ApplyNoStoreAndNoSniffHeaders()
    {
        if (Response is null)
        {
            return;
        }

        Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate, max-age=0";
        Response.Headers["Pragma"] = "no-cache";
        Response.Headers["Expires"] = "0";
        Response.Headers["X-Content-Type-Options"] = "nosniff";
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
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        string? returnTo = null,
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
            accessType,
            priceKes,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Uploaded digital file '{result.Data!.Title}'."
            : result.ErrorMessage ?? "Unable to upload digital file.";

        return RedirectAfterResourceMutation(bookId, returnTo);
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
        DigitalResourceAccessType? accessType = null,
        decimal? priceKes = null,
        string? returnTo = null,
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
            accessType,
            priceKes,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Replaced file for '{result.Data!.Title}'."
            : result.ErrorMessage ?? "Unable to replace digital file.";

        return RedirectAfterResourceMutation(bookId, returnTo);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> AddResourceLink(
        string bookId,
        string? title,
        string? url,
        DigitalResourceAccessType accessType = DigitalResourceAccessType.BorrowToRead,
        decimal? priceKes = null,
        string? returnTo = null,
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
            accessType,
            priceKes,
            cancellationToken);

        TempData[result.Succeeded ? "BookSuccess" : "BookError"] = result.Succeeded
            ? $"Added online link '{result.Data!.Title}'."
            : result.ErrorMessage ?? "Unable to add online link.";

        return RedirectAfterResourceMutation(bookId, returnTo);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    public async Task<IActionResult> RemoveResource(
        string bookId,
        string resourceId,
        string? returnTo = null,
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

        return RedirectAfterResourceMutation(bookId, returnTo);
    }

    private IActionResult RedirectAfterResourceMutation(string bookId, string? returnTo)
    {
        return string.Equals(returnTo, "edit", StringComparison.OrdinalIgnoreCase)
            ? RedirectToAction(nameof(Edit), new { id = bookId })
            : RedirectToAction(nameof(Details), new { id = bookId });
    }

    [HttpGet]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    public async Task<IActionResult> Create(CancellationToken cancellationToken = default)
    {
        var model = new BookFormViewModel();
        EnsureDefaultPendingRows(model);
        await PopulateCategoryOptionsAsync(model, null, cancellationToken);
        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(104_857_600)]
    [RequestFormLimits(MultipartBodyLengthLimit = 104_857_600, ValueCountLimit = 4096)]
    public async Task<IActionResult> Create(BookFormViewModel model, CancellationToken cancellationToken)
    {
        NormalizeDigitalOnlyFields(model);
        if (model.Format != BookFormat.DigitalOnly && model.TotalCopies < 1)
        {
            ModelState.AddModelError(nameof(model.TotalCopies), "Total copies must be at least 1 for Physical or Both format books.");
        }

        await ValidateCategorySelectionAsync(model, existingBookCategory: null, cancellationToken);

        if (ModelState.IsValid)
        {
            await ValidatePendingDigitalInputsAsync(model, cancellationToken);
        }

        if (!ModelState.IsValid)
        {
            EnsureDefaultPendingRows(model);
            await PopulateCategoryOptionsAsync(model, null, cancellationToken);
            return View(model);
        }

        string? uploadedCoverPath = null;
        if (model.CoverImage is not null && model.CoverImage.Length > 0)
        {
            var coverResult = await _coverImageService.SaveCoverAsync(model.CoverImage, cancellationToken);
            if (!coverResult.Succeeded)
            {
                ModelState.AddModelError(nameof(model.CoverImage), coverResult.ErrorMessage ?? "Invalid cover image.");
                EnsureDefaultPendingRows(model);
                await PopulateCategoryOptionsAsync(model, null, cancellationToken);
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
            uploadedCoverPath,
            model.Format);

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
            EnsureDefaultPendingRows(model);
            await PopulateCategoryOptionsAsync(model, null, cancellationToken);
            return View(model);
        }

        var digitalWarnings = await PersistPendingDigitalResourcesAsync(result.Data.Id, model, actingUserId, cancellationToken);
        if (digitalWarnings.Count > 0)
        {
            TempData["BookError"] = $"Book created, but some digital resources could not be saved: {string.Join(" ", digitalWarnings)}";
        }
        else
        {
            TempData["BookSuccess"] = $"Added '{result.Data.Title}' to the catalog.";
        }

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
            Format = book.Format,
            ShelfLocation = book.ShelfLocation,
            TotalCopies = book.TotalCopies,
            AvailableCopies = book.AvailableCopies,
            HeldCopies = book.HeldCopies,
            ExistingCoverImagePath = _coverImageService.ResolveEffectiveCoverPath(book.CoverImagePath),
            IsArchived = book.IsArchived,
            Notice = ReadTempNotice()
        };

        EnsureDefaultPendingRows(model);
        await PopulateExistingResourcesAsync(model, book.Id, cancellationToken);
        await PopulateCategoryOptionsAsync(model, book.Category, cancellationToken);
        return View(model);
    }

    [HttpPost]
    [Authorize(Roles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}")]
    [ValidateAntiForgeryToken]
    [RequestSizeLimit(104_857_600)]
    [RequestFormLimits(MultipartBodyLengthLimit = 104_857_600, ValueCountLimit = 4096)]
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

        NormalizeDigitalOnlyFields(model);
        await ValidateCategorySelectionAsync(model, existingBookCategory: existing.Category, cancellationToken);

        if (ModelState.IsValid)
        {
            await ValidatePendingDigitalInputsAsync(model, cancellationToken);
        }

        if (!ModelState.IsValid)
        {
            EnsureDefaultPendingRows(model);
            await PopulateExistingResourcesAsync(model, existing.Id, cancellationToken);
            await PopulateCategoryOptionsAsync(model, existing.Category, cancellationToken);
            return View(model);
        }

        string? newCoverPath = null;
        if (model.CoverImage is not null && model.CoverImage.Length > 0)
        {
            var coverResult = await _coverImageService.SaveCoverAsync(model.CoverImage, cancellationToken);
            if (!coverResult.Succeeded)
            {
                ModelState.AddModelError(nameof(model.CoverImage), coverResult.ErrorMessage ?? "Invalid cover image.");
                EnsureDefaultPendingRows(model);
                await PopulateExistingResourcesAsync(model, existing.Id, cancellationToken);
                await PopulateCategoryOptionsAsync(model, existing.Category, cancellationToken);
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
            newCoverPath,
            model.Format);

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
            EnsureDefaultPendingRows(model);
            await PopulateExistingResourcesAsync(model, existing.Id, cancellationToken);
            await PopulateCategoryOptionsAsync(model, existing.Category, cancellationToken);
            return View(model);
        }

        if (!string.IsNullOrWhiteSpace(newCoverPath) &&
            !string.Equals(oldCoverPath, newCoverPath, StringComparison.OrdinalIgnoreCase))
        {
            _coverImageService.DeleteCoverIfUploaded(oldCoverPath);
        }

        var digitalWarnings = await PersistPendingDigitalResourcesAsync(result.Data.Id, model, actingUserId, cancellationToken);
        if (digitalWarnings.Count > 0)
        {
            TempData["BookError"] = $"Book updated, but some digital resources could not be saved: {string.Join(" ", digitalWarnings)}";
        }
        else if (result.Data.Format == BookFormat.DigitalOnly)
        {
            TempData["BookSuccess"] = $"Updated digital edition '{result.Data.Title}'.";
        }
        else
        {
            TempData["BookSuccess"] = $"Updated '{result.Data.Title}' ({result.Data.AvailableCopies}/{result.Data.TotalCopies} available).";
        }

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
            Format = book.Format,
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
            AccessType = resource.AccessType,
            PriceKes = resource.PriceKes,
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

    private async Task PopulateCategoryOptionsAsync(
        BookFormViewModel model,
        string? existingBookCategory,
        CancellationToken cancellationToken)
    {
        var activeNames = _categoryService is not null
            ? await _categoryService.GetActiveCategoryNamesAsync(cancellationToken)
            : await _bookService.GetCategoriesAsync(includeArchived: true, cancellationToken);

        var selectedKey = string.IsNullOrWhiteSpace(model.Category)
            ? string.Empty
            : Category.NormalizeKey(model.Category);

        var options = activeNames
            .Select(name => new SelectListItem
            {
                Text = name,
                Value = name,
                Selected = !string.IsNullOrEmpty(selectedKey)
                    && string.Equals(selectedKey, Category.NormalizeKey(name), StringComparison.Ordinal)
            })
            .ToList();

        if (!string.IsNullOrWhiteSpace(existingBookCategory)
            && !options.Any(o => string.Equals(Category.NormalizeKey(o.Value), Category.NormalizeKey(existingBookCategory), StringComparison.Ordinal)))
        {
            options.Add(new SelectListItem
            {
                Text = $"{existingBookCategory} (Inactive)",
                Value = existingBookCategory,
                Selected = !string.IsNullOrEmpty(selectedKey)
                    && string.Equals(selectedKey, Category.NormalizeKey(existingBookCategory), StringComparison.Ordinal)
            });
        }

        model.CategoryOptions = options;
    }

    private async Task ValidateCategorySelectionAsync(
        BookFormViewModel model,
        string? existingBookCategory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(model.Category))
        {
            if ((ModelState[nameof(model.Category)]?.Errors.Count ?? 0) == 0)
            {
                ModelState.AddModelError(nameof(model.Category), "Please select an active category.");
            }
            return;
        }

        if (_categoryService is null)
        {
            return;
        }

        var selectedKey = Category.NormalizeKey(model.Category);
        var activeNames = await _categoryService.GetActiveCategoryNamesAsync(cancellationToken);
        var matchedActive = activeNames.FirstOrDefault(
            name => string.Equals(Category.NormalizeKey(name), selectedKey, StringComparison.Ordinal));

        if (matchedActive is not null)
        {
            model.Category = matchedActive;
            return;
        }

        var keepingExisting = !string.IsNullOrWhiteSpace(existingBookCategory)
            && string.Equals(Category.NormalizeKey(existingBookCategory), selectedKey, StringComparison.Ordinal);

        if (keepingExisting)
        {
            model.Category = existingBookCategory!.Trim();
            return;
        }

        ModelState.AddModelError(
            nameof(model.Category),
            "Selected category does not exist or is inactive. Please choose an active category.");
    }

    private void NormalizeDigitalOnlyFields(BookFormViewModel model)
    {
        if (model.Format == BookFormat.DigitalOnly)
        {
            ModelState.Remove(nameof(model.TotalCopies));
            ModelState.Remove(nameof(model.ShelfLocation));
            model.TotalCopies = 0;
            model.ShelfLocation = string.Empty;
        }
    }

    private static void EnsureDefaultPendingRows(BookFormViewModel model)
    {
        if (model.NewDigitalFiles.Count == 0)
        {
            model.NewDigitalFiles.Add(new PendingDigitalFileInputViewModel());
        }

        if (model.NewDigitalLinks.Count == 0)
        {
            model.NewDigitalLinks.Add(new PendingDigitalLinkInputViewModel());
        }
    }

    private async Task PopulateExistingResourcesAsync(
        BookFormViewModel model,
        string bookId,
        CancellationToken cancellationToken)
    {
        if (_digitalResourceService is null)
        {
            model.ExistingResources = Array.Empty<DigitalResourceViewModel>();
            return;
        }

        var existing = await _digitalResourceService.GetForBookAsync(bookId, cancellationToken);
        model.ExistingResources = existing.Select(MapToResourceViewModel).ToList();
    }

    private async Task ValidatePendingDigitalInputsAsync(
        BookFormViewModel model,
        CancellationToken cancellationToken)
    {
        if (_digitalResourceService is null)
        {
            return;
        }

        for (var i = 0; i < model.NewDigitalFiles.Count; i++)
        {
            var row = model.NewDigitalFiles[i];
            var hasFiles = row.Files is { Count: > 0 } && row.Files.Any(f => f is not null);
            if (!hasFiles)
            {
                if (!string.IsNullOrWhiteSpace(row.Title))
                {
                    ModelState.AddModelError($"NewDigitalFiles[{i}].Files", "Please choose a file (PDF, DOC, DOCX, PPT, PPTX) or clear the title.");
                }
                continue;
            }

            foreach (var file in row.Files.Where(f => f is not null))
            {
                var fileTitle = ResolvePendingFileTitle(row.Title, file, row.Files.Count);
                var validation = await _digitalResourceService.ValidateNewFileAsync(
                    fileTitle,
                    file,
                    row.RightsConfirmed,
                    row.AccessType,
                    row.PriceKes,
                    cancellationToken);

                if (!validation.Succeeded)
                {
                    ModelState.AddModelError($"NewDigitalFiles[{i}].Files", validation.ErrorMessage ?? "Invalid digital file.");
                    break;
                }
            }
        }

        for (var i = 0; i < model.NewDigitalLinks.Count; i++)
        {
            var row = model.NewDigitalLinks[i];
            var hasAny = !string.IsNullOrWhiteSpace(row.Title) || !string.IsNullOrWhiteSpace(row.Url);
            if (!hasAny)
            {
                continue;
            }

            var validation = _digitalResourceService.ValidateNewLink(
                row.Title,
                row.Url,
                row.AccessType,
                row.PriceKes);

            if (!validation.Succeeded)
            {
                ModelState.AddModelError($"NewDigitalLinks[{i}].Url", validation.ErrorMessage ?? "Invalid online link.");
            }
        }
    }

    private async Task<List<string>> PersistPendingDigitalResourcesAsync(
        string bookId,
        BookFormViewModel model,
        string actingUserId,
        CancellationToken cancellationToken)
    {
        var errors = new List<string>();
        if (_digitalResourceService is null)
        {
            return errors;
        }

        foreach (var row in model.NewDigitalFiles)
        {
            if (row.Files is not { Count: > 0 })
            {
                continue;
            }

            var nonNullFiles = row.Files.Where(f => f is not null).ToList();
            foreach (var file in nonNullFiles)
            {
                var fileTitle = ResolvePendingFileTitle(row.Title, file, nonNullFiles.Count);
                var res = await _digitalResourceService.AddFileAsync(
                    bookId,
                    fileTitle,
                    file,
                    row.RightsConfirmed,
                    actingUserId,
                    row.AccessType,
                    row.PriceKes,
                    cancellationToken);

                if (!res.Succeeded)
                {
                    errors.Add(res.ErrorMessage ?? $"Failed to upload '{file.FileName}'.");
                }
            }
        }

        foreach (var row in model.NewDigitalLinks)
        {
            if (string.IsNullOrWhiteSpace(row.Title) && string.IsNullOrWhiteSpace(row.Url))
            {
                continue;
            }

            var res = await _digitalResourceService.AddLinkAsync(
                bookId,
                row.Title,
                row.Url,
                actingUserId,
                row.AccessType,
                row.PriceKes,
                cancellationToken);

            if (!res.Succeeded)
            {
                errors.Add(res.ErrorMessage ?? $"Failed to add link '{row.Title}'.");
            }
        }

        return errors;
    }

    private static string ResolvePendingFileTitle(string? groupTitle, IFormFile file, int filesInRow)
    {
        var baseName = Path.GetFileNameWithoutExtension(file.FileName);
        if (string.IsNullOrWhiteSpace(groupTitle))
        {
            return baseName;
        }

        var trimmed = groupTitle.Trim();
        return filesInRow > 1 && !string.IsNullOrWhiteSpace(baseName)
            ? $"{trimmed} ({baseName})"
            : trimmed;
    }
}
