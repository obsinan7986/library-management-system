using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;

namespace LibraryManagementSystem.Tests;

public class Part13FeaturedBooksAndBorrowEligibilityTests
{
    [Fact]
    public async Task FeaturedBooks_EligibleStudent_SeesBorrowButtonOnAvailableBooks_AndClearReasonOnHeldOrZeroCopyBooks()
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, users, books, requests, _) = CreateControllerWithRepos(clock);

        var student = new User { Id = ObjectId.GenerateNewId().ToString(), FullName = "Maya Patel", Role = UserRole.Student, IsActive = true };
        await users.CreateAsync(student);

        var aspBook = MakeBook("ASP.NET Core in Action", "Andrew Lock", "978-1633439979", 7, 5);
        var csharpBook = MakeBook("C# 12 in a Nutshell", "Joseph Albahari", "978-1098147440", 6, 5);
        var ddiaBook = MakeBook("Designing Data-Intensive Applications", "Martin Kleppmann", "978-1449373320", 6, 4);
        var zeroBook = MakeBook("Out of Stock Book", "Some Author", "978-0000000001", 3, 0);

        await books.CreateAsync(aspBook);
        await books.CreateAsync(csharpBook);
        await books.CreateAsync(ddiaBook);
        await books.CreateAsync(zeroBook);

        // Student already has C# 12 in a Nutshell approved (explaining why 1 copy is out)
        await requests.CreateAsync(new BorrowRequest
        {
            Id = ObjectId.GenerateNewId().ToString(),
            BookId = csharpBook.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = clock.GetUtcNow().UtcDateTime.AddDays(-2),
            DueDateUtc = clock.GetUtcNow().UtcDateTime.AddDays(12)
        });

        SetUser(controller, student.Id, nameof(UserRole.Student));

        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        Assert.True(model.IsStudentAuthenticated);
        Assert.Null(model.StudentEligibilityBanner);

        var aspCard = Assert.Single(model.FeaturedBooks, b => b.Id == aspBook.Id);
        var csharpCard = Assert.Single(model.FeaturedBooks, b => b.Id == csharpBook.Id);
        var ddiaCard = Assert.Single(model.FeaturedBooks, b => b.Id == ddiaBook.Id);
        var zeroCard = Assert.Single(model.FeaturedBooks, b => b.Id == zeroBook.Id);

        // Case 1 & 3: Eligible student sees Borrow on unheld available books
        Assert.True(aspCard.CanBorrowDirectly);
        Assert.True(ddiaCard.CanBorrowDirectly);

        // Held book clearly explains why Borrow is omitted instead of silently disappearing
        Assert.False(csharpCard.CanBorrowDirectly);
        Assert.Equal("Currently borrowed by you", csharpCard.BorrowRestrictionReason);

        // Case 2: Zero available copies
        Assert.False(zeroCard.IsAvailable);
        Assert.False(zeroCard.CanBorrowDirectly);
        Assert.Equal("Unavailable (0 copies available)", zeroCard.BorrowRestrictionReason);
    }

    [Fact]
    public async Task FeaturedBooks_StudentAtBorrowLimit_BlocksBorrowWithExplanation()
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, users, books, requests, _) = CreateControllerWithRepos(clock);

        var student = new User { Id = ObjectId.GenerateNewId().ToString(), FullName = "Student Limit", Role = UserRole.Student, IsActive = true };
        await users.CreateAsync(student);

        var b1 = MakeBook("Book One", "A", "978-1111111111", 5, 5);
        var b2 = MakeBook("Book Two", "B", "978-2222222222", 5, 5);
        var b3 = MakeBook("Book Three", "C", "978-3333333333", 5, 5);
        var b4 = MakeBook("Book Four", "D", "978-4444444444", 5, 5);
        await books.CreateAsync(b1);
        await books.CreateAsync(b2);
        await books.CreateAsync(b3);
        await books.CreateAsync(b4);

        foreach (var held in new[] { b1, b2, b3 })
        {
            await requests.CreateAsync(new BorrowRequest
            {
                Id = ObjectId.GenerateNewId().ToString(),
                BookId = held.Id,
                UserId = student.Id,
                Status = BorrowRequestStatus.Pending,
                RequestDateUtc = clock.GetUtcNow().UtcDateTime
            });
        }

        SetUser(controller, student.Id, nameof(UserRole.Student));
        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        // Case 4: Student reached 3-book limit
        Assert.Contains("Borrowing limit reached (3 of 3", model.StudentEligibilityBanner);
        var b4Card = Assert.Single(model.FeaturedBooks, b => b.Id == b4.Id);
        Assert.False(b4Card.CanBorrowDirectly);
        Assert.Contains("Borrowing limit reached", b4Card.BorrowRestrictionReason);
    }

    [Theory]
    [InlineData(false, false, false, "deactivated")]
    [InlineData(true, true, false, "overdue")]
    [InlineData(true, false, true, "unpaid library fine")]
    public async Task FeaturedBooks_StudentWithAccountOrFineOrOverdueRestriction_ShowsReasonAndHidesBorrow(
        bool isActive,
        bool hasOverdue,
        bool hasUnpaidFine,
        string expectedReasonFragment)
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, users, books, requests, fines) = CreateControllerWithRepos(clock);

        var student = new User { Id = ObjectId.GenerateNewId().ToString(), FullName = "Restricted Student", Role = UserRole.Student, IsActive = isActive };
        await users.CreateAsync(student);

        var availableBook = MakeBook("Available Book", "Author", "978-5555555555", 5, 5);
        await books.CreateAsync(availableBook);

        if (hasOverdue)
        {
            var overdueBook = MakeBook("Overdue Book", "Author", "978-6666666666", 2, 1);
            await books.CreateAsync(overdueBook);
            await requests.CreateAsync(new BorrowRequest
            {
                Id = ObjectId.GenerateNewId().ToString(),
                BookId = overdueBook.Id,
                UserId = student.Id,
                Status = BorrowRequestStatus.Approved,
                BorrowDateUtc = clock.GetUtcNow().UtcDateTime.AddDays(-16),
                DueDateUtc = clock.GetUtcNow().UtcDateTime.AddDays(-2)
            });
        }

        if (hasUnpaidFine)
        {
            await fines.CreateAsync(new Fine
            {
                Id = ObjectId.GenerateNewId().ToString(),
                BorrowRequestId = ObjectId.GenerateNewId().ToString(),
                UserId = student.Id,
                Amount = 40m,
                IsPaid = false,
                IsWaived = false
            });
        }

        SetUser(controller, student.Id, nameof(UserRole.Student));
        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        // Case 5: Student with restriction
        Assert.NotNull(model.StudentEligibilityBanner);
        Assert.Contains(expectedReasonFragment, model.StudentEligibilityBanner, StringComparison.OrdinalIgnoreCase);

        var card = Assert.Single(model.FeaturedBooks, b => b.Id == availableBook.Id);
        Assert.False(card.CanBorrowDirectly);
        Assert.Contains(expectedReasonFragment, card.BorrowRestrictionReason!, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(nameof(UserRole.Librarian))]
    [InlineData(nameof(UserRole.Admin))]
    public async Task FeaturedBooks_GuestLibrarianAndAdmin_NeverReceiveStudentBorrowButton(string? role)
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, users, books, _, _) = CreateControllerWithRepos(clock);

        var user = new User { Id = ObjectId.GenerateNewId().ToString(), FullName = "User", IsActive = true };
        await users.CreateAsync(user);

        var book = MakeBook("Design Patterns", "Gamma", "978-0201633610", 5, 5);
        await books.CreateAsync(book);

        if (role is null)
        {
            controller.ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
            };
        }
        else
        {
            SetUser(controller, user.Id, role);
        }

        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        // Cases 6 & 7: Guest, Librarian, Admin do not get Student Borrow actions
        Assert.False(model.IsStudentAuthenticated);
        Assert.Equal(role is not null, model.IsStaffAuthenticated);
        Assert.All(model.FeaturedBooks, card => Assert.False(card.CanBorrowDirectly));
    }

    [Fact]
    public async Task FeaturedBooks_LongTitleAndMissingImage_PreserveFullTitleAndDefaultFallbackCover()
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, _, books, _, _) = CreateControllerWithRepos(clock);

        var longTitle = "Comprehensive Principles of Distributed Systems Architecture, Event Sourcing, and Resilient Cloud Computing Infrastructure";
        var bookWithNoCoverOrValidIsbn = MakeBook(longTitle, "Dr. Very Long Author Name Example", "NOT-AN-ISBN", 4, 4);
        await books.CreateAsync(bookWithNoCoverOrValidIsbn);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
        };

        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        // Cases 8 & 9: Long title preserved cleanly and missing cover/ISBN falls back to default SVG
        var card = Assert.Single(model.FeaturedBooks);
        Assert.Equal(longTitle, card.Title);
        Assert.Equal(ICoverImageService.DefaultCoverPath, card.CoverImagePath);
        Assert.Equal(ICoverImageService.DefaultCoverPath, card.FallbackCoverPath);
    }

    [Fact]
    public async Task RecentlyAddedBooks_ReturnsNewestActiveBooksFirst_WithoutDuplicates()
    {
        var clock = new FixedTimeProvider(new DateTime(2026, 12, 17, 10, 0, 0, DateTimeKind.Utc));
        var (controller, _, books, _, _) = CreateControllerWithRepos(clock);

        for (var i = 1; i <= 10; i++)
        {
            var b = MakeBook($"Book {i:D2}", "Author", $"978-00000000{i:D2}", 4, 2);
            b.CreatedAtUtc = new DateTime(2026, 12, i, 8, 0, 0, DateTimeKind.Utc);
            await books.CreateAsync(b);
        }

        var archivedNewest = MakeBook("Archived Book 11", "Author", "978-0000000011", 4, 4);
        archivedNewest.CreatedAtUtc = new DateTime(2026, 12, 15, 8, 0, 0, DateTimeKind.Utc);
        archivedNewest.IsArchived = true;
        await books.CreateAsync(archivedNewest);

        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
        };

        var result = Assert.IsType<ViewResult>(controller.Index());
        var model = Assert.IsType<HomeViewModel>(result.Model);

        Assert.Equal(8, model.RecentlyAddedBooks.Count);
        Assert.Equal(8, model.RecentlyAddedBooks.Select(b => b.Id).Distinct().Count());
        Assert.Equal("Book 10", model.RecentlyAddedBooks[0].Title);
        Assert.Equal("Book 09", model.RecentlyAddedBooks[1].Title);
        Assert.Equal("Book 03", model.RecentlyAddedBooks[7].Title);
        Assert.DoesNotContain(model.RecentlyAddedBooks, b => b.Title == "Archived Book 11");
    }

    [Fact]
    public void RecentlyAddedCarousel_UsesPureCssInfiniteKeyframes_HoverPause_AndReducedMotionFallback()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LibraryManagementSystem.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var indexHtml = File.ReadAllText(Path.Combine(dir!.FullName, "LibraryManagementSystem.Web", "Views", "Home", "Index.cshtml"));
        var cardHtml = File.ReadAllText(Path.Combine(dir.FullName, "LibraryManagementSystem.Web", "Views", "Home", "_HomeBookCard.cshtml"));
        var siteCss = File.ReadAllText(Path.Combine(dir.FullName, "LibraryManagementSystem.Web", "wwwroot", "css", "site.css"));

        Assert.Contains("lms-recent-carousel", indexHtml);
        Assert.Contains("lms-carousel-track-animated", indexHtml);
        Assert.Contains("--lms-marquee-duration", indexHtml);
        Assert.Contains("aria-hidden=\"true\" inert", indexHtml);
        Assert.DoesNotContain("Previous", indexHtml);
        Assert.DoesNotContain("Next", indexHtml);

        Assert.Contains("EagerLoadCover", cardHtml);

        Assert.Contains("@keyframes lms-recent-marquee", siteCss);
        Assert.Contains("transform: translate3d(-50%, 0, 0);", siteCss);
        Assert.Contains("animation-play-state: paused;", siteCss);
        Assert.Contains(".lms-carousel-track-animated {\r\n    animation: none !important;", siteCss.Replace("\n", "\r\n").Replace("\r\r\n", "\r\n"));
    }

    private static Book MakeBook(string title, string author, string isbn, int total, int available)
    {
        var book = new Book
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = title,
            Author = author,
            Isbn = isbn,
            Category = "Software Engineering",
            PublishedYear = 2023,
            ShelfLocation = "Floor 1 · Aisle A1",
            Summary = "Book summary."
        };
        book.SetCopies(total, available);
        return book;
    }

    private static void SetUser(Controller controller, string userId, string role)
    {
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                    [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role)],
                    "TestAuth"))
            }
        };
    }

    private static (
        HomeController Controller,
        InMemoryUserRepository Users,
        InMemoryBookRepository Books,
        InMemoryBorrowRequestRepository Requests,
        InMemoryFineRepository Fines) CreateControllerWithRepos(TimeProvider clock)
    {
        var users = new InMemoryUserRepository();
        var books = new InMemoryBookRepository();
        var requests = new InMemoryBorrowRequestRepository();
        var fines = new InMemoryFineRepository();

        var controller = new HomeController(
            NullLogger<HomeController>.Instance,
            books,
            requests,
            users,
            fines,
            clock);

        return (controller, users, books, requests, fines);
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        private readonly DateTimeOffset _now = new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _items = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_items.Values.ToList());
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(user); }
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult<Book?>(null);
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(true); }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.UserId == userId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.BookId == bookId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == status).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(request); }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _items = new(StringComparer.Ordinal);
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.ToList());
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId).ToList());
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId && !f.IsSettled).ToList());
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.Any(f => f.UserId == userId && !f.IsSettled));
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(fine); }
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
