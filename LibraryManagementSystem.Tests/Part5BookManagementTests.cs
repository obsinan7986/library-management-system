using System.Reflection;
using System.Text;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class Part5BookManagementTests
{
    [Fact]
    public async Task CreateAndEditBook_AdjustsAvailableCopiesCorrectly_AndRejectsBelowActiveLoans()
    {
        var (service, _, borrowRepo) = CreateBookSystem();

        var created = await service.CreateBookAsync(
            new BookUpsertInput("Clean Code", "Robert Martin", "978-0132350884", "Software", "Clean code handbook.", 2008, "A1", 5),
            "admin-1");

        Assert.True(created.Succeeded);
        Assert.Equal(5, created.Data!.TotalCopies);
        Assert.Equal(5, created.Data.AvailableCopies);

        // Simulate 2 active loans (3 available out of 5 total).
        created.Data.DecrementAvailableCopies();
        created.Data.DecrementAvailableCopies();
        borrowRepo.ActiveLoanBookIds.Add(created.Data.Id);

        // Increasing total copies from 5 to 8 must raise available copies from 3 to 6.
        var increased = await service.UpdateBookAsync(
            created.Data.Id,
            new BookUpsertInput("Clean Code", "Robert Martin", "978-0132350884", "Software", "Clean code handbook.", 2008, "A1", 8),
            "librarian-1");
        Assert.True(increased.Succeeded);
        Assert.Equal(8, increased.Data!.TotalCopies);
        Assert.Equal(6, increased.Data.AvailableCopies);

        // Decreasing total copies from 8 to 2 (exact active loan count) yields 0 available.
        var exact = await service.UpdateBookAsync(
            created.Data.Id,
            new BookUpsertInput("Clean Code", "Robert Martin", "978-0132350884", "Software", "Clean code handbook.", 2008, "A1", 2),
            "librarian-1");
        Assert.True(exact.Succeeded);
        Assert.Equal(2, exact.Data!.TotalCopies);
        Assert.Equal(0, exact.Data.AvailableCopies);

        // Decreasing total copies below 2 active loans must fail.
        var invalid = await service.UpdateBookAsync(
            created.Data.Id,
            new BookUpsertInput("Clean Code", "Robert Martin", "978-0132350884", "Software", "Clean code handbook.", 2008, "A1", 1),
            "librarian-1");
        Assert.False(invalid.Succeeded);
        Assert.Equal(2, exact.Data.TotalCopies);
        Assert.Equal(0, exact.Data.AvailableCopies);
    }

    [Fact]
    public async Task CreateAndEditBook_RejectsDuplicateIsbn()
    {
        var (service, _, _) = CreateBookSystem();

        var first = await service.CreateBookAsync(
            new BookUpsertInput("Book One", "Author A", "978-0000000001", "Systems", "First sample book.", 2020, "B1", 3),
            "admin-1");
        var second = await service.CreateBookAsync(
            new BookUpsertInput("Book Two", "Author B", "978-0000000002", "Systems", "Second sample book.", 2021, "B2", 4),
            "admin-1");

        Assert.True(first.Succeeded);
        Assert.True(second.Succeeded);

        var duplicateCreate = await service.CreateBookAsync(
            new BookUpsertInput("Duplicate", "Author C", " 978-0000000001 ", "Systems", "Duplicate ISBN book.", 2022, "B3", 2),
            "admin-1");
        Assert.False(duplicateCreate.Succeeded);

        var duplicateEdit = await service.UpdateBookAsync(
            second.Data!.Id,
            new BookUpsertInput("Book Two", "Author B", "978-0000000001", "Systems", "Second sample book.", 2021, "B2", 4),
            "admin-1");
        Assert.False(duplicateEdit.Succeeded);
    }

    [Fact]
    public async Task ArchiveBook_BlocksWhenActiveLoansExist_AndSucceedsWhenAllReturned()
    {
        var (service, bookRepo, borrowRepo) = CreateBookSystem();

        var created = await service.CreateBookAsync(
            new BookUpsertInput("Domain-Driven Design", "Eric Evans", "978-0321125215", "Engineering", "Modeling complex software.", 2003, "A3", 3),
            "admin-1");

        var book = created.Data!;
        book.DecrementAvailableCopies();
        borrowRepo.ActiveLoanBookIds.Add(book.Id);

        var blockedResult = await service.ArchiveBookAsync(book.Id, "librarian-1");
        Assert.False(blockedResult.Succeeded);
        Assert.False((await bookRepo.GetByIdAsync(book.Id))!.IsArchived);

        // Return the loaned copy and clear active loans.
        book.IncrementAvailableCopies();
        borrowRepo.ActiveLoanBookIds.Remove(book.Id);

        var archivedResult = await service.ArchiveBookAsync(book.Id, "librarian-1");
        Assert.True(archivedResult.Succeeded);
        Assert.True(archivedResult.Data!.IsArchived);
        Assert.NotNull(archivedResult.Data.ArchivedAtUtc);
    }

    [Fact]
    public async Task CoverImageService_ValidatesFormatAndSize_AndUsesRandomFileName()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"lbms-cover-tests-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var service = new CoverImageService(new StubWebHostEnvironment(tempRoot), NullLogger<CoverImageService>.Instance);

            // 1. Valid PNG header under 2 MB succeeds with random filename.
            byte[] pngBytes = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x01, 0x02];
            var pngFile = CreateFormFile(pngBytes, "my-secret-original-name.png", "image/png");
            var pngResult = await service.SaveCoverAsync(pngFile);

            Assert.True(pngResult.Succeeded);
            Assert.StartsWith("/uploads/covers/", pngResult.Data);
            Assert.EndsWith(".png", pngResult.Data);
            Assert.DoesNotContain("my-secret-original-name", pngResult.Data);

            // 2. Spoofed file (text bytes with .png extension) must be rejected.
            var spoofedFile = CreateFormFile(Encoding.UTF8.GetBytes("<svg><script>alert(1)</script></svg>"), "fake.png", "image/png");
            var spoofedResult = await service.SaveCoverAsync(spoofedFile);
            Assert.False(spoofedResult.Succeeded);

            // 3. Oversized (> 2 MB) file must be rejected.
            var oversizedBytes = new byte[ICoverImageService.MaxFileSizeBytes + 1];
            oversizedBytes[0] = 0xFF;
            oversizedBytes[1] = 0xD8;
            oversizedBytes[2] = 0xFF;
            var largeJpg = CreateFormFile(oversizedBytes, "huge.jpg", "image/jpeg");
            var largeResult = await service.SaveCoverAsync(largeJpg);
            Assert.False(largeResult.Succeeded);

            // 4. Existing stored file resolves cleanly; missing/null/traversal paths resolve to DefaultCoverPath.
            Assert.Equal(pngResult.Data, service.ResolveEffectiveCoverPath(pngResult.Data));
            Assert.Equal(ICoverImageService.DefaultCoverPath, service.ResolveEffectiveCoverPath(null));
            Assert.Equal(ICoverImageService.DefaultCoverPath, service.ResolveEffectiveCoverPath("/uploads/covers/does-not-exist.jpg"));
            Assert.Equal(ICoverImageService.DefaultCoverPath, service.ResolveEffectiveCoverPath("/../../appsettings.json"));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void BooksController_EnforcesAuthenticationAndRoleProtection()
    {
        var controllerAuth = typeof(BooksController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(controllerAuth);
        Assert.Null(controllerAuth!.Roles);

        var expectedRoles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}";

        foreach (var methodName in new[] { nameof(BooksController.Create), nameof(BooksController.Edit), nameof(BooksController.Archive), nameof(BooksController.Restore) })
        {
            var methods = typeof(BooksController).GetMethods().Where(m => m.Name == methodName);
            Assert.NotEmpty(methods);
            foreach (var method in methods)
            {
                var authAttr = method.GetCustomAttribute<AuthorizeAttribute>();
                Assert.NotNull(authAttr);
                Assert.Equal(expectedRoles, authAttr!.Roles);
            }
        }
    }

    private static IFormFile CreateFormFile(byte[] content, string fileName, string contentType)
    {
        var stream = new MemoryStream(content);
        return new FormFile(stream, 0, content.Length, "CoverImage", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static (BookService Service, InMemoryBookRepository BookRepo, InMemoryBorrowRequestRepository BorrowRepo) CreateBookSystem()
    {
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var activityRepo = new InMemoryActivityLogRepository();

        var service = new BookService(
            bookRepo,
            borrowRepo,
            activityRepo,
            new NoOpEventPublisher(),
            NullLogger<BookService>.Instance);

        return (service, bookRepo, borrowRepo);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent => Task.CompletedTask;
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public StubWebHostEnvironment(string webRootPath)
        {
            WebRootPath = webRootPath;
            ContentRootPath = webRootPath;
        }

        public string WebRootPath { get; set; }
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ApplicationName { get; set; } = "LibraryManagementSystem.Web";
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; }
        public string EnvironmentName { get; set; } = "Development";
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly List<Book> _items = [];

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(b => b.Id == id));

        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
        {
            var normalized = Book.NormalizeIsbn(isbn);
            return Task.FromResult(_items.FirstOrDefault(b => b.Isbn == normalized));
        }

        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.ToList());

        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.Where(b => !b.IsArchived).ToList());

        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default)
        {
            var filtered = _items.Where(b => includeArchived || !b.IsArchived).ToList();
            return Task.FromResult(new PagedResult<Book>(filtered, filtered.Count, page, pageSize));
        }

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_items.Select(b => b.Category).Distinct().ToList());

        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default)
        {
            book.Isbn = Book.NormalizeIsbn(book.Isbn);
            book.SetCopies(book.TotalCopies, book.AvailableCopies);
            _items.Add(book);
            return Task.FromResult(book);
        }

        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default)
        {
            var idx = _items.FindIndex(b => b.Id == book.Id);
            if (idx < 0) return Task.FromResult(false);
            _items[idx] = book;
            return Task.FromResult(true);
        }

        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        public HashSet<string> ActiveLoanBookIds { get; } = [];

        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult(ActiveLoanBookIds.Contains(bookId));

        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<BorrowRequest?>(null);
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(request);
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<ActivityLog?>(null);
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<ActivityLog>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) => Task.FromResult(log);
    }
}
