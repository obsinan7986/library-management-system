using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;

namespace LibraryManagementSystem.Web.Controllers;

public class HomeController : Controller
{
    private readonly ILogger<HomeController> _logger;
    private readonly IBookRepository? _bookRepository;
    private readonly IBorrowRequestRepository? _borrowRequestRepository;
    private readonly IUserRepository? _userRepository;
    private readonly IFineRepository? _fineRepository;
    private readonly ICoverImageService? _coverImageService;
    private readonly IReservationRepository? _reservationRepository;
    private readonly ICategoryService? _categoryService;
    private readonly TimeProvider _timeProvider;

    public HomeController(ILogger<HomeController> logger)
    {
        _logger = logger;
        _timeProvider = TimeProvider.System;
    }

    [ActivatorUtilitiesConstructor]
    public HomeController(
        ILogger<HomeController> logger,
        IBookRepository bookRepository,
        IBorrowRequestRepository borrowRequestRepository,
        IUserRepository userRepository,
        IFineRepository fineRepository,
        TimeProvider timeProvider,
        ICoverImageService? coverImageService = null,
        IReservationRepository? reservationRepository = null,
        ICategoryService? categoryService = null)
    {
        _logger = logger;
        _bookRepository = bookRepository;
        _borrowRequestRepository = borrowRequestRepository;
        _userRepository = userRepository;
        _fineRepository = fineRepository;
        _coverImageService = coverImageService;
        _reservationRepository = reservationRepository;
        _categoryService = categoryService;
        _timeProvider = timeProvider;
    }

    public IActionResult Index()
    {
        _logger.LogDebug("Rendering the library home page.");

        if (_bookRepository is null || _borrowRequestRepository is null)
        {
            return View(BuildFallbackViewModel());
        }

        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            var model = BuildLiveViewModelAsync(cts.Token).GetAwaiter().GetResult();
            return View(model);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Falling back to offline preview data on Home/Index because database query failed.");
            return View(BuildFallbackViewModel());
        }
    }

    [ResponseCache(Duration = 0, Location = ResponseCacheLocation.None, NoStore = true)]
    public IActionResult Error(int? statusCode = null)
    {
        var requestId = Activity.Current?.Id ?? HttpContext?.TraceIdentifier;

        var (title, message) = statusCode switch
        {
            404 => ("Page Not Found", "The page you are looking for could not be found. It may have been moved or does not exist."),
            403 => ("Access Denied", "You do not have permission to view this page."),
            400 => ("Bad Request", "The request could not be understood. Please check the URL or try again."),
            _ => ("Something Went Wrong", "An unexpected error occurred while processing your request. Please try again later.")
        };

        if (statusCode is >= 400 and < 500)
        {
            _logger.LogWarning("Handled HTTP {StatusCode} error for RequestId {RequestId}.", statusCode, requestId);
        }
        else
        {
            _logger.LogError("Handled unexpected error (StatusCode: {StatusCode}) for RequestId {RequestId}.", statusCode, requestId);
        }

        return View(new ErrorViewModel
        {
            RequestId = requestId,
            StatusCode = statusCode,
            Title = title,
            Message = message
        });
    }

    private async Task<HomeViewModel> BuildLiveViewModelAsync(CancellationToken cancellationToken)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var currentUserId = User?.FindFirstValue(ClaimTypes.NameIdentifier);
        var isAuthenticated = User?.Identity?.IsAuthenticated == true && !string.IsNullOrWhiteSpace(currentUserId);
        var isStudent = isAuthenticated && User!.IsInRole(nameof(UserRole.Student));
        var isStaff = isAuthenticated && (User!.IsInRole(nameof(UserRole.Librarian)) || User!.IsInRole(nameof(UserRole.Admin)));

        var booksTask = _bookRepository!.GetAllAsync(cancellationToken);
        var pendingTask = _borrowRequestRepository!.GetByStatusAsync(BorrowRequestStatus.Pending, cancellationToken);
        var userRequestsTask = isStudent
            ? _borrowRequestRepository.GetByUserIdAsync(currentUserId!, cancellationToken)
            : Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        var studentTask = isStudent && _userRepository is not null
            ? _userRepository.GetByIdAsync(currentUserId!, cancellationToken)
            : Task.FromResult<User?>(null);
        var hasUnpaidFineTask = isStudent && _fineRepository is not null
            ? _fineRepository.HasUnpaidByUserAsync(currentUserId!, cancellationToken)
            : Task.FromResult(false);
        var activeReservationsTask = _reservationRepository is not null
            ? _reservationRepository.GetAllActiveAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<Reservation>>([]);

        await Task.WhenAll(booksTask, pendingTask, userRequestsTask, studentTask, hasUnpaidFineTask, activeReservationsTask);

        var allBooks = (await booksTask).Where(b => !b.IsArchived).ToList();
        var pendingAll = await pendingTask;
        var userRequests = await userRequestsTask;
        var student = await studentTask;
        var hasUnpaidFine = await hasUnpaidFineTask;
        var allActiveReservations = await activeReservationsTask;

        var waitingCountByBook = allActiveReservations
            .Where(r => r.Status == ReservationStatus.Waiting)
            .GroupBy(r => r.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

        var studentReservationsByBook = isStudent
            ? allActiveReservations
                .Where(r => string.Equals(r.UserId, currentUserId, StringComparison.Ordinal))
                .GroupBy(r => r.BookId, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal)
            : new Dictionary<string, Reservation>(StringComparer.Ordinal);

        var studentActiveReservationCount = studentReservationsByBook.Count;

        var bookLookup = allBooks.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var heldByBookId = userRequests
            .Where(r => r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested)
            .GroupBy(r => r.BookId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First().Status, StringComparer.Ordinal);

        var heldBookIds = heldByBookId.Keys.ToHashSet(StringComparer.Ordinal);
        var activeOrPendingCount = userRequests.Count(r => r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested);
        var hasOverdueLoan = userRequests.Any(r => r.IsOverdueAt(utcNow));

        var isBlockedFromBorrowAndReserve = isStudent && (
            (student is not null && !student.IsActive)
            || hasOverdueLoan
            || hasUnpaidFine);

        string? globalStudentRestriction = null;
        if (isStudent)
        {
            if (student is not null && !student.IsActive)
            {
                globalStudentRestriction = "Your account is currently deactivated. Contact an administrator before borrowing.";
            }
            else if (hasOverdueLoan)
            {
                globalStudentRestriction = "Borrowing paused: you have an overdue book. Return it to resume borrowing.";
            }
            else if (hasUnpaidFine)
            {
                globalStudentRestriction = "Borrowing paused: you have an unpaid library fine. Settle it to resume borrowing.";
            }
            else if (activeOrPendingCount >= IBorrowService.MaxActiveOrPendingRequests)
            {
                globalStudentRestriction =
                    $"Borrowing limit reached ({activeOrPendingCount} of {IBorrowService.MaxActiveOrPendingRequests} active or pending books).";
            }
        }

        var canCreateMoreReservations = isStudent
            && !isBlockedFromBorrowAndReserve
            && studentActiveReservationCount < IReservationService.DefaultMaxActiveReservations;

        var totalBooksCount = allBooks.Count;
        var totalCopies = allBooks.Sum(b => b.TotalCopies);
        var availableCopies = allBooks.Sum(b => b.AvailableCopies);
        var availableTitlesCount = allBooks.Count(b => b.AvailableCopies > 0);
        var pendingCount = isStudent
            ? userRequests.Count(r => r.Status == BorrowRequestStatus.Pending)
            : pendingAll.Count;
        var myBorrowedCount = isStudent
            ? userRequests.Count(r => r.Status is BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested)
            : 0;

        var featuredBooks = allBooks
            .OrderByDescending(b => b.AvailableCopies > 0)
            .ThenByDescending(b => b.TotalCopies)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .Select(b => MapBookCard(b, isStudent, heldByBookId, globalStudentRestriction, waitingCountByBook, studentReservationsByBook, canCreateMoreReservations))
            .ToList();

        var recentlyAdded = allBooks
            .OrderByDescending(b => b.CreatedAtUtc)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .Take(8)
            .Select(b => MapBookCard(b, isStudent, heldByBookId, globalStudentRestriction, waitingCountByBook, studentReservationsByBook, canCreateMoreReservations))
            .ToList();

        var featuredIds = featuredBooks.Select(b => b.Id).ToHashSet(StringComparer.Ordinal);
        var recommended = allBooks
            .Where(b => b.AvailableCopies > 0 && !heldBookIds.Contains(b.Id))
            .OrderBy(b => featuredIds.Contains(b.Id) ? 1 : 0)
            .ThenByDescending(b => b.AvailableCopies)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .Take(4)
            .Select(b => MapBookCard(b, isStudent, heldByBookId, globalStudentRestriction, waitingCountByBook, studentReservationsByBook, canCreateMoreReservations))
            .ToList();

        IReadOnlyList<HomeCategoryViewModel> categories;
        if (_categoryService is not null)
        {
            var summaries = await _categoryService.GetAllWithCountsAsync(
                includeInactive: false,
                includeArchivedBooks: false,
                cancellationToken);

            categories = summaries
                .Select(c => new HomeCategoryViewModel
                {
                    Name = c.Name,
                    BookCount = c.BookCount,
                    AvailableCopies = c.AvailableCopies
                })
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }
        else
        {
            categories = allBooks
                .Where(b => !string.IsNullOrWhiteSpace(b.Category))
                .GroupBy(b => b.Category.Trim(), StringComparer.OrdinalIgnoreCase)
                .Select(g => new HomeCategoryViewModel
                {
                    Name = g.First().Category.Trim(),
                    BookCount = g.Count(),
                    AvailableCopies = g.Sum(x => x.AvailableCopies)
                })
                .OrderByDescending(c => c.BookCount)
                .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .Take(8)
                .ToList();
        }

        var myBorrowings = userRequests
            .Where(r => r.Status is BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested or BorrowRequestStatus.Pending)
            .OrderBy(r => r.Status == BorrowRequestStatus.Approved ? 0 : r.Status == BorrowRequestStatus.ReturnRequested ? 1 : 2)
            .ThenBy(r => r.DueDateUtc ?? r.RequestDateUtc)
            .Take(5)
            .Select(r =>
            {
                bookLookup.TryGetValue(r.BookId, out var book);
                var status = r.IsOverdueAt(utcNow)
                    ? BorrowStatus.Overdue
                    : r.Status switch
                    {
                        BorrowRequestStatus.Approved => BorrowStatus.Approved,
                        BorrowRequestStatus.ReturnRequested => BorrowStatus.ReturnRequested,
                        _ => BorrowStatus.Pending
                    };

                return new BorrowingHistoryRowViewModel
                {
                    Id = r.Id,
                    BookId = r.BookId,
                    BookTitle = book?.Title ?? "Library Book",
                    BookAuthor = book?.Author ?? "Unknown Author",
                    BookIsbn = book?.Isbn ?? "—",
                    Status = status,
                    RequestDateEat = TimeZoneHelper.FormatEastAfrica(r.RequestDateUtc, "MMM dd, yyyy"),
                    BorrowDateEat = TimeZoneHelper.FormatEastAfrica(r.BorrowDateUtc, "MMM dd, yyyy"),
                    DueDateEat = TimeZoneHelper.FormatEastAfrica(r.DueDateUtc, "MMM dd, yyyy"),
                    DaysLate = TimeZoneHelper.CalculateDaysLateEat(r.DueDateUtc, utcNow)
                };
            })
            .ToList();

        return new HomeViewModel
        {
            IsUsingLiveDatabase = true,
            IsStudentAuthenticated = isStudent,
            IsStaffAuthenticated = isStaff,
            CurrentRole = User?.FindFirstValue(ClaimTypes.Role),
            StudentEligibilityBanner = globalStudentRestriction,
            Stats =
            [
                new StatCardViewModel
                {
                    Title = "Total Books",
                    Value = totalBooksCount.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"{totalCopies} total copies in collection",
                    Tone = "primary",
                    IconName = "book"
                },
                new StatCardViewModel
                {
                    Title = "Available Books",
                    Value = availableCopies.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"Across {availableTitlesCount} ready titles",
                    Tone = "success",
                    IconName = "check"
                },
                new StatCardViewModel
                {
                    Title = "Pending Requests",
                    Value = pendingCount.ToString(CultureInfo.InvariantCulture),
                    Subtitle = isStudent ? "Your requests awaiting approval" : "Awaiting librarian review",
                    Tone = "warning",
                    IconName = "clock"
                },
                new StatCardViewModel
                {
                    Title = "My Borrowed Books",
                    Value = myBorrowedCount.ToString(CultureInfo.InvariantCulture),
                    Subtitle = isStudent ? "Active loans on your account" : isStaff ? "Student active loans tracked on desk" : "Sign in to view your loans",
                    Tone = "info",
                    IconName = "users"
                }
            ],
            FeaturedBooks = featuredBooks,
            RecentlyAddedBooks = recentlyAdded,
            Categories = categories,
            MyCurrentBorrowings = myBorrowings,
            RecommendedBooks = recommended
        };
    }

    private HomeViewModel BuildFallbackViewModel()
    {
        var sampleBooks = SampleLibraryData.Books
            .Select(b => new BookCardViewModel
            {
                Id = b.Id,
                Title = b.Title,
                Author = b.Author,
                Category = b.Category,
                Isbn = b.Isbn,
                PublishedYear = b.PublishedYear,
                TotalCopies = b.TotalCopies,
                AvailableCopies = b.AvailableCopies,
                ShelfLocation = b.ShelfLocation,
                Summary = b.Summary,
                CoverAccent = b.CoverAccent,
                CoverImagePath = ResolveCoverUrl(b.CoverImagePath),
                FallbackCoverPath = ICoverImageService.DefaultCoverPath,
                IsRealDatabaseRecord = false,
                CanBorrowDirectly = false
            })
            .ToList();

        return new HomeViewModel
        {
            IsUsingLiveDatabase = false,
            IsStudentAuthenticated = User?.IsInRole(nameof(UserRole.Student)) == true,
            IsStaffAuthenticated = User?.IsInRole(nameof(UserRole.Librarian)) == true || User?.IsInRole(nameof(UserRole.Admin)) == true,
            CurrentRole = User?.FindFirstValue(ClaimTypes.Role),
            Stats =
            [
                new StatCardViewModel { Title = "Total Books", Value = sampleBooks.Count.ToString(CultureInfo.InvariantCulture), Subtitle = $"{sampleBooks.Sum(b => b.TotalCopies)} catalog copies", Tone = "primary", IconName = "book" },
                new StatCardViewModel { Title = "Available Books", Value = sampleBooks.Sum(b => b.AvailableCopies).ToString(CultureInfo.InvariantCulture), Subtitle = "Ready for borrowing", Tone = "success", IconName = "check" },
                new StatCardViewModel { Title = "Pending Requests", Value = "0", Subtitle = "Connect MongoDB for live counts", Tone = "warning", IconName = "clock" },
                new StatCardViewModel { Title = "My Borrowed Books", Value = "0", Subtitle = "Sign in to view your loans", Tone = "info", IconName = "users" }
            ],
            FeaturedBooks = sampleBooks.Take(4).ToList(),
            RecentlyAddedBooks = sampleBooks.OrderByDescending(b => b.PublishedYear).Take(8).ToList(),
            Categories = sampleBooks
                .GroupBy(b => b.Category)
                .Select(g => new HomeCategoryViewModel { Name = g.Key, BookCount = g.Count(), AvailableCopies = g.Sum(x => x.AvailableCopies) })
                .ToList(),
            RecommendedBooks = sampleBooks.Where(b => b.IsAvailable).Take(4).ToList()
        };
    }

    private BookCardViewModel MapBookCard(
        Book book,
        bool isStudent,
        IReadOnlyDictionary<string, BorrowRequestStatus> heldByBookId,
        string? globalStudentRestriction,
        IReadOnlyDictionary<string, int> waitingCountByBook,
        IReadOnlyDictionary<string, Reservation> studentReservationsByBook,
        bool canCreateMoreReservations)
    {
        var hasHeld = heldByBookId.TryGetValue(book.Id, out var heldStatus);
        var hasReservation = studentReservationsByBook.TryGetValue(book.Id, out var activeReservation);
        var waitingCount = waitingCountByBook.GetValueOrDefault(book.Id);

        string? restrictionReason = null;
        if (book.AvailableCopies <= 0)
        {
            restrictionReason = "Unavailable (0 copies available)";
        }
        else if (isStudent)
        {
            if (hasHeld)
            {
                restrictionReason = heldStatus switch
                {
                    BorrowRequestStatus.Pending => "Your borrow request is pending",
                    BorrowRequestStatus.ReturnRequested => "Return pending librarian confirmation",
                    _ => "Currently borrowed by you"
                };
            }
            else if (hasReservation)
            {
                restrictionReason = activeReservation!.Status == ReservationStatus.Ready
                    ? "Reserved copy ready for you"
                    : "You have a waiting reservation for this book";
            }
            else if (!string.IsNullOrWhiteSpace(globalStudentRestriction))
            {
                restrictionReason = globalStudentRestriction;
            }
        }

        var canBorrow = isStudent
            && !book.IsArchived
            && book.AvailableCopies > 0
            && !hasHeld
            && !hasReservation
            && string.IsNullOrWhiteSpace(globalStudentRestriction);

        var canReserve = isStudent
            && !book.IsArchived
            && book.AvailableCopies <= 0
            && !hasHeld
            && !hasReservation
            && canCreateMoreReservations;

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
            WaitingCount = waitingCount,
            ShelfLocation = book.ShelfLocation,
            Summary = book.Summary,
            CoverImagePath = ResolveCoverUrl(book.CoverImagePath),
            FallbackCoverPath = ICoverImageService.DefaultCoverPath,
            IsArchived = book.IsArchived,
            IsRealDatabaseRecord = true,
            IsAlreadyBorrowedOrRequested = hasHeld,
            BorrowRestrictionReason = restrictionReason,
            CanBorrowDirectly = canBorrow,
            CanReserveDirectly = canReserve,
            ActiveReservationId = activeReservation?.Id,
            ActiveReservationStatus = activeReservation?.Status,
            ReadyExpiresAtEat = activeReservation is not null ? TimeZoneHelper.FormatEastAfrica(activeReservation.ExpiresAtUtc) : null
        };
    }

    private string ResolveCoverUrl(string? existingPath)
    {
        return _coverImageService is not null
            ? _coverImageService.ResolveEffectiveCoverPath(existingPath)
            : (string.IsNullOrWhiteSpace(existingPath) ? ICoverImageService.DefaultCoverPath : existingPath.Trim());
    }
}
