using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;

namespace LibraryManagementSystem.Tests;

public class Part17BookCategoriesTests
{
    [Fact]
    public async Task CategoryService_EnforcesUniqueNamesIgnoringCaseAndExtraSpaces_AndBuildsUniqueIndex()
    {
        var indexes = MongoDbIndexInitializer.BuildCategoryIndexes();
        var uniqueIndex = indexes.FirstOrDefault(i => i.Options?.Name == "ux_categories_normalized_name");
        Assert.NotNull(uniqueIndex);
        Assert.True(uniqueIndex.Options?.Unique);

        var harness = CreateHarness();
        var created = await harness.CategoryService.CreateAsync("Distributed Systems", "Consensus and messaging.", "admin-1");
        Assert.True(created.Succeeded);
        Assert.Equal("Distributed Systems", created.Data!.Name);
        Assert.Equal("distributed systems", created.Data.NormalizedName);

        var dupUpper = await harness.CategoryService.CreateAsync("distributed   SYSTEMS", "Duplicate test.", "admin-1");
        Assert.False(dupUpper.Succeeded);
        Assert.Contains("already exists", dupUpper.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        var second = await harness.CategoryService.CreateAsync("Databases", "Storage engines.", "admin-1");
        Assert.True(second.Succeeded);

        var collidingRename = await harness.CategoryService.RenameAsync(second.Data!.Id, "DISTRIBUTED systems", null, "admin-1");
        Assert.False(collidingRename.Succeeded);
        Assert.Contains("already exists", collidingRename.ErrorMessage, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CategoryService_Migration_ExtractsUniqueNormalizedCategories_IdempotentlyWithoutDuplicates()
    {
        var harness = CreateHarness();

        await harness.BookRepository.CreateAsync(MakeBook("Book A", "978-0000000101", "Databases", 3, 3));
        await harness.BookRepository.CreateAsync(MakeBook("Book B", "978-0000000102", "  databases  ", 2, 1));
        await harness.BookRepository.CreateAsync(MakeBook("Book C", "978-0000000103", "Software   Engineering", 4, 4));
        await harness.BookRepository.CreateAsync(MakeBook("Book D", "978-0000000104", "software engineering", 2, 2, isArchived: true));

        var firstRun = await harness.CategoryService.MigrateExistingCategoriesAsync();
        Assert.Equal(2, firstRun.CategoriesCreated);
        Assert.Equal(3, firstRun.BooksNormalized);

        var categories = await harness.CategoryRepository.GetAllAsync(includeInactive: true);
        Assert.Equal(2, categories.Count);
        Assert.Contains(categories, c => c.Name == "Databases" && c.IsActive);
        Assert.Contains(categories, c => c.Name == "Software Engineering" && c.IsActive);

        var allBooks = await harness.BookRepository.GetAllAsync();
        Assert.All(allBooks.Where(b => b.Isbn.EndsWith("101") || b.Isbn.EndsWith("102")), b => Assert.Equal("Databases", b.Category));
        Assert.All(allBooks.Where(b => b.Isbn.EndsWith("103") || b.Isbn.EndsWith("104")), b => Assert.Equal("Software Engineering", b.Category));

        var secondRun = await harness.CategoryService.MigrateExistingCategoriesAsync();
        Assert.Equal(0, secondRun.CategoriesCreated);
        Assert.Equal(0, secondRun.BooksNormalized);
        Assert.Equal(2, (await harness.CategoryRepository.GetAllAsync(includeInactive: true)).Count);
    }

    [Fact]
    public async Task CategoryService_DeactivationAndDeleteGuards_AndRenameCascadesToBooks()
    {
        var harness = CreateHarness();
        var catA = (await harness.CategoryService.CreateAsync("Web Development", null, "lib-1")).Data!;
        var catB = (await harness.CategoryService.CreateAsync("Cloud Systems", null, "lib-1")).Data!;
        var unused = (await harness.CategoryService.CreateAsync("Temporary Topic", null, "lib-1")).Data!;

        var createdBook = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("ASP.NET Core", "Andrew Lock", "978-0000000201", "Web Development", "Guide to ASP.NET Core MVC.", 2024, "Floor 1", 3),
            "lib-1");
        Assert.True(createdBook.Succeeded);

        // Cannot delete a category that has assigned books
        var blockedDelete = await harness.CategoryService.DeleteAsync(catA.Id, "lib-1");
        Assert.False(blockedDelete.Succeeded);
        Assert.Contains("Cannot delete", blockedDelete.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Can delete an unused category
        var allowedDelete = await harness.CategoryService.DeleteAsync(unused.Id, "lib-1");
        Assert.True(allowedDelete.Succeeded);

        // Rename cascades cleanly onto assigned books
        var renamed = await harness.CategoryService.RenameAsync(catA.Id, "Modern Web", "Web frameworks.", "lib-1");
        Assert.True(renamed.Succeeded);
        var updatedBook = await harness.BookRepository.GetByIdAsync(createdBook.Data!.Id);
        Assert.Equal("Modern Web", updatedBook!.Category);

        // Deactivate Cloud Systems: excluded from active list and rejected on new book creation
        var deactivated = await harness.CategoryService.SetActiveAsync(catB.Id, isActive: false, "lib-1");
        Assert.True(deactivated.Succeeded);
        Assert.False(deactivated.Data!.IsActive);

        var activeNames = await harness.CategoryService.GetActiveCategoryNamesAsync();
        Assert.DoesNotContain("Cloud Systems", activeNames);
        Assert.Contains("Modern Web", activeNames);

        var createInInactive = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("Cloud Native", "Author", "978-0000000202", "Cloud Systems", "Cloud patterns overview.", 2024, "Floor 2", 2),
            "lib-1");
        Assert.False(createInInactive.Succeeded);
        Assert.Contains("inactive", createInInactive.ErrorMessage, StringComparison.OrdinalIgnoreCase);

        // Deactivating Modern Web preserves existing book edits when keeping existing category
        await harness.CategoryService.SetActiveAsync(catA.Id, isActive: false, "lib-1");
        var keepExistingEdit = await harness.BookService.UpdateBookAsync(
            createdBook.Data.Id,
            new BookUpsertInput("ASP.NET Core Updated", "Andrew Lock", "978-0000000201", "Modern Web", "Updated description here.", 2025, "Floor 1", 4),
            "lib-1");
        Assert.True(keepExistingEdit.Succeeded);

        // Switching to a different inactive category is still blocked
        var switchToOtherInactive = await harness.BookService.UpdateBookAsync(
            createdBook.Data.Id,
            new BookUpsertInput("ASP.NET Core Updated", "Andrew Lock", "978-0000000201", "Cloud Systems", "Updated description here.", 2025, "Floor 1", 4),
            "lib-1");
        Assert.False(switchToOtherInactive.Succeeded);
    }

    [Fact]
    public async Task CategoriesController_AndBooksController_ExposeBrowseCountsDropdownAndChips_WithRoleAndAntiforgeryProtection()
    {
        var harness = CreateHarness();
        var active = (await harness.CategoryService.CreateAsync("Databases", "Storage & query internals.", "admin-1")).Data!;
        var inactive = (await harness.CategoryService.CreateAsync("Legacy Systems", "Retired subject.", "admin-1")).Data!;
        await harness.CategoryService.SetActiveAsync(inactive.Id, isActive: false, "admin-1");

        await harness.BookRepository.CreateAsync(MakeBook("Mongo Guide", "978-0000000301", "Databases", 4, 2));

        var categoriesController = new CategoriesController(harness.CategoryService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, nameof(UserRole.Student))], "Test"))
                }
            }
        };

        var browseResult = Assert.IsType<ViewResult>(await categoriesController.Browse("data"));
        var browseModel = Assert.IsType<CategoryBrowseViewModel>(browseResult.Model);
        var card = Assert.Single(browseModel.Categories);
        Assert.Equal("Databases", card.Name);
        Assert.Equal(1, card.BookCount);

        var booksController = new BooksController(
            harness.BookService,
            new StubCoverImageService(),
            categoryService: harness.CategoryService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, nameof(UserRole.Librarian))], "Test"))
                }
            }
        };

        var createView = Assert.IsType<ViewResult>(await booksController.Create());
        var formModel = Assert.IsType<BookFormViewModel>(createView.Model);
        Assert.Contains(formModel.CategoryOptions, o => o.Value == "Databases");
        Assert.DoesNotContain(formModel.CategoryOptions, o => o.Value == "Legacy Systems");

        var catalogView = Assert.IsType<ViewResult>(await booksController.Index(category: "Databases"));
        var catalogModel = Assert.IsType<BookListViewModel>(catalogView.Model);
        Assert.Single(catalogModel.Books);
        Assert.Contains(catalogModel.CategoryChips, c => c.Name == "Databases" && c.BookCount == 1);

        // Role and anti-forgery verification on management endpoints
        AssertStaffAuthorize(nameof(CategoriesController.Manage), isPost: false);
        AssertStaffAuthorize(nameof(CategoriesController.Create), isPost: true);
        AssertStaffAuthorize(nameof(CategoriesController.Rename), isPost: true);
        AssertStaffAuthorize(nameof(CategoriesController.ToggleActive), isPost: true);
        AssertStaffAuthorize(nameof(CategoriesController.Delete), isPost: true);
    }

    [Fact]
    public async Task BookForm_CategoryDropdown_UsesRequiredActiveValidation_NoStringLength_AndPreservesSelection()
    {
        // 1. Ensure BookFormViewModel.Category uses [Required] without [StringLength], so jQuery Validate on <select> never fires length-min=2.
        var categoryProp = typeof(BookFormViewModel).GetProperty(nameof(BookFormViewModel.Category))!;
        Assert.NotNull(categoryProp.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.RequiredAttribute), false).FirstOrDefault());
        Assert.Null(categoryProp.GetCustomAttributes(typeof(System.ComponentModel.DataAnnotations.StringLengthAttribute), false).FirstOrDefault());

        var harness = CreateHarness();
        await harness.CategoryService.CreateAsync("Event Driven Programming", "Events and messaging.", "admin-1");
        var inactiveCat = (await harness.CategoryService.CreateAsync("Archived Topic", "Inactive.", "admin-1")).Data!;
        await harness.CategoryService.SetActiveAsync(inactiveCat.Id, isActive: false, "admin-1");

        var controller = new BooksController(
            harness.BookService,
            new StubCoverImageService(),
            categoryService: harness.CategoryService)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                    [
                        new Claim(ClaimTypes.NameIdentifier, "lib-1"),
                        new Claim(ClaimTypes.Role, nameof(UserRole.Librarian))
                    ], "Test"))
                }
            },
            TempData = new Microsoft.AspNetCore.Mvc.ViewFeatures.TempDataDictionary(
                new DefaultHttpContext(),
                new StubTempDataProvider())
        };

        // 2. Rejects empty, unknown, or inactive categories with field-level ModelState error on Category
        var invalidCatModel = new BookFormViewModel
        {
            Title = "Reactive Design",
            Author = "Mr. Kibru",
            Isbn = "978-0000000401",
            Category = "Archived Topic",
            Description = "Event-driven systems architecture guide.",
            PublicationYear = 2026,
            Format = BookFormat.DigitalOnly
        };
        var rejectedView = Assert.IsType<ViewResult>(await controller.Create(invalidCatModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.True(controller.ModelState.ContainsKey(nameof(BookFormViewModel.Category)));

        // 3. Keeps selected active category after an unrelated failed submit (e.g., DigitalOnly omitted no, duplicate ISBN or invalid Physical copies)
        controller.ModelState.Clear();
        var failedSubmitModel = new BookFormViewModel
        {
            Title = "Reactive Design",
            Author = "Mr. Kibru",
            Isbn = "978-0000000402",
            Category = "Event Driven Programming",
            Description = "Event-driven systems architecture guide.",
            PublicationYear = 2026,
            Format = BookFormat.Physical,
            TotalCopies = 0 // triggers Physical copy error after Category validation passes
        };
        var failedView = Assert.IsType<ViewResult>(await controller.Create(failedSubmitModel, CancellationToken.None));
        var returnedVm = Assert.IsType<BookFormViewModel>(failedView.Model);
        Assert.False(controller.ModelState.ContainsKey(nameof(BookFormViewModel.Category)));
        Assert.Equal("Event Driven Programming", returnedVm.Category);
        Assert.Contains(returnedVm.CategoryOptions, o => o.Value == "Event Driven Programming" && o.Selected);

        // 4. Valid submit creates book and Edit GET keeps selected category selected
        controller.ModelState.Clear();
        failedSubmitModel.Format = BookFormat.DigitalOnly;
        var createRedirect = Assert.IsType<RedirectToActionResult>(await controller.Create(failedSubmitModel, CancellationToken.None));
        Assert.Equal(nameof(BooksController.Details), createRedirect.ActionName);

        var savedBook = Assert.Single(await harness.BookRepository.GetAllAsync());
        Assert.Equal("Event Driven Programming", savedBook.Category);

        var editView = Assert.IsType<ViewResult>(await controller.Edit(savedBook.Id, CancellationToken.None));
        var editVm = Assert.IsType<BookFormViewModel>(editView.Model);
        Assert.Equal("Event Driven Programming", editVm.Category);
        Assert.Contains(editVm.CategoryOptions, o => o.Value == "Event Driven Programming" && o.Selected);
    }

    private sealed class StubTempDataProvider : Microsoft.AspNetCore.Mvc.ViewFeatures.ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private static void AssertStaffAuthorize(string actionName, bool isPost)
    {
        var method = typeof(CategoriesController).GetMethod(actionName);
        Assert.NotNull(method);
        var auth = method!.GetCustomAttributes(typeof(AuthorizeAttribute), true).OfType<AuthorizeAttribute>().FirstOrDefault();
        Assert.NotNull(auth);
        Assert.Contains(nameof(UserRole.Librarian), auth!.Roles);
        Assert.Contains(nameof(UserRole.Admin), auth.Roles);

        if (isPost)
        {
            Assert.NotNull(method.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), true).FirstOrDefault());
        }
    }

    private static Book MakeBook(string title, string isbn, string category, int total, int available, bool isArchived = false)
    {
        var book = new Book
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = title,
            Author = "Test Author",
            Isbn = isbn,
            Category = category,
            Summary = "Book summary text.",
            PublishedYear = 2023,
            ShelfLocation = "Floor 1",
            IsArchived = isArchived
        };
        book.SetCopies(total, available);
        return book;
    }

    private static Harness CreateHarness()
    {
        var categoryRepo = new InMemoryCategoryRepository();
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new NoOpBorrowRequestRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var publisher = new NoOpEventPublisher();
        var categoryService = new CategoryService(categoryRepo, bookRepo, activityRepo, NullLogger<CategoryService>.Instance);
        var bookService = new BookService(
            bookRepo,
            borrowRepo,
            activityRepo,
            publisher,
            NullLogger<BookService>.Instance,
            categoryRepository: categoryRepo);

        return new Harness(categoryRepo, bookRepo, categoryService, bookService);
    }

    private sealed record Harness(
        InMemoryCategoryRepository CategoryRepository,
        InMemoryBookRepository BookRepository,
        CategoryService CategoryService,
        BookService BookService);

    private sealed class InMemoryCategoryRepository : ICategoryRepository
    {
        private readonly Dictionary<string, Category> _items = new(StringComparer.Ordinal);

        public Task<Category?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.GetValueOrDefault(id));

        public Task<Category?> GetByNormalizedNameAsync(string normalizedName, CancellationToken cancellationToken = default)
        {
            var key = Category.NormalizeKey(normalizedName);
            return Task.FromResult(_items.Values.FirstOrDefault(c => c.NormalizedName == key));
        }

        public Task<IReadOnlyList<Category>> GetAllAsync(bool includeInactive = true, CancellationToken cancellationToken = default)
        {
            var list = _items.Values
                .Where(c => includeInactive || c.IsActive)
                .OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
            return Task.FromResult<IReadOnlyList<Category>>(list);
        }

        public Task<Category> CreateAsync(Category category, CancellationToken cancellationToken = default)
        {
            category.SetName(category.Name);
            _items[category.Id] = category;
            return Task.FromResult(category);
        }

        public Task<bool> UpdateAsync(Category category, CancellationToken cancellationToken = default)
        {
            if (!_items.ContainsKey(category.Id))
            {
                return Task.FromResult(false);
            }

            category.SetName(category.Name);
            _items[category.Id] = category;
            return Task.FromResult(true);
        }

        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Remove(id));
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.FirstOrDefault(b => b.Isbn == Book.NormalizeIsbn(isbn)));
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.Values.OrderBy(b => b.Title, StringComparer.OrdinalIgnoreCase).ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>([]);

        public Task<PagedResult<Book>> SearchPagedAsync(
            string? query = null,
            string? category = null,
            bool? onlyAvailable = null,
            bool includeArchived = false,
            BookSortOption sortBy = BookSortOption.TitleAsc,
            int page = 1,
            int pageSize = 9,
            CancellationToken cancellationToken = default)
        {
            var filtered = _items.Values
                .Where(b => includeArchived || !b.IsArchived)
                .Where(b => string.IsNullOrWhiteSpace(category) || string.Equals(b.Category, category.Trim(), StringComparison.OrdinalIgnoreCase))
                .ToList();
            return Task.FromResult(new PagedResult<Book>(filtered, filtered.Count, page, pageSize));
        }

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(_items.Values.Select(b => b.Category).Distinct(StringComparer.OrdinalIgnoreCase).ToList());

        public Task<long> CountByCategoryAsync(string categoryName, bool includeArchived = true, CancellationToken cancellationToken = default)
        {
            var key = Category.NormalizeKey(categoryName);
            long count = _items.Values.Count(b =>
                (includeArchived || !b.IsArchived)
                && !string.IsNullOrWhiteSpace(b.Category)
                && Category.NormalizeKey(b.Category) == key);
            return Task.FromResult(count);
        }

        public Task<long> UpdateCategoryNameAsync(string oldCategoryName, string newCategoryName, CancellationToken cancellationToken = default)
        {
            var oldKey = Category.NormalizeKey(oldCategoryName);
            long modified = 0;
            foreach (var b in _items.Values.Where(b => !string.IsNullOrWhiteSpace(b.Category) && Category.NormalizeKey(b.Category) == oldKey))
            {
                b.Category = newCategoryName;
                modified++;
            }

            return Task.FromResult(modified);
        }

        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default)
        {
            if (!_items.ContainsKey(book.Id)) return Task.FromResult(false);
            _items[book.Id] = book;
            return Task.FromResult(true);
        }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class NoOpBorrowRequestRepository : IBorrowRequestRepository
    {
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<BorrowRequest?>(null);
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(request);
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

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<ActivityLog?>(null);
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<ActivityLog>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) => Task.FromResult(log);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default) where TEvent : IDomainEvent => Task.CompletedTask;
    }

    private sealed class StubCoverImageService : ICoverImageService
    {
        public Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default) => Task.FromResult(ServiceResult<string>.Success(ICoverImageService.DefaultCoverPath));
        public string ResolveEffectiveCoverPath(string? existingPath) => string.IsNullOrWhiteSpace(existingPath) ? ICoverImageService.DefaultCoverPath : existingPath;
        public void DeleteCoverIfUploaded(string? coverImagePath) { }
    }
}
