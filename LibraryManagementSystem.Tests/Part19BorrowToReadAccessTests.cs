using System.IO.Compression;
using System.Reflection;
using System.Security.Claims;
using System.Text;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;

namespace LibraryManagementSystem.Tests;

public class Part19BorrowToReadAccessTests
{
    [Fact]
    public async Task BorrowToRead_AllowsBeforeDueDate_PublishesFirstOpenOnce_AndSetsNoStoreNoSniffHeaders()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        var book = await SeedBookAsync(harness);

        var pdfFile = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n%Body"), "handbook.pdf", "application/pdf");
        var pdfRes = (await harness.ResourceService.AddFileAsync(book.Id, "Handbook PDF", pdfFile, true, "lib-1", DigitalResourceAccessType.BorrowToRead)).Data!;

        var docxFile = CreateFormFile(BuildMinimalOpenXmlBytes("word/document.xml"), "notes.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        var docxRes = (await harness.ResourceService.AddFileAsync(book.Id, "Lecture Notes DOCX", docxFile, true, "lib-1", DigitalResourceAccessType.BorrowToRead)).Data!;

        var req = (await harness.BorrowService.RequestBorrowAsync("student-1", book.Id, clock.GetUtcNow().UtcDateTime)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(req.Id, "lib-1", clock.GetUtcNow().UtcDateTime)).Succeeded);

        clock.AdvanceDays(3);

        var studentController = BuildBooksController(harness, "student-1", UserRole.Student, clock);

        // Open PDF inline viewer -> ReadPdf + ViewPdfStream
        var readView = Assert.IsType<ViewResult>(await studentController.ReadPdf(book.Id, pdfRes.Id));
        Assert.Equal("ReadPdf", readView.ViewName);
        var readerVm = Assert.IsType<PdfReaderViewModel>(readView.Model);
        Assert.Contains("days left", readerVm.DaysLeftLabel);

        // First open event published once; second open skips duplicate DigitalResourceFirstOpened
        var firstOpensAfterView = harness.ActivityLogs.All.Count(l => l.Action == nameof(DigitalResourceFirstOpened));
        Assert.Equal(1, firstOpensAfterView);

        var streamResult = Assert.IsType<FileStreamResult>(await studentController.ViewPdfStream(book.Id, pdfRes.Id));
        Assert.Equal("application/pdf", streamResult.ContentType);
        await streamResult.FileStream.DisposeAsync();

        Assert.Contains("no-store", studentController.Response.Headers["Cache-Control"].ToString());
        Assert.Equal("nosniff", studentController.Response.Headers["X-Content-Type-Options"].ToString());
        Assert.Equal("SAMEORIGIN", studentController.Response.Headers["X-Frame-Options"].ToString());
        Assert.StartsWith("inline;", studentController.Response.Headers["Content-Disposition"].ToString());

        // Second ViewPdfStream must NOT emit a duplicate DigitalResourceFirstOpened event
        var secondStream = Assert.IsType<FileStreamResult>(await studentController.ViewPdfStream(book.Id, pdfRes.Id));
        await secondStream.FileStream.DisposeAsync();
        Assert.Equal(1, harness.ActivityLogs.All.Count(l => l.Action == nameof(DigitalResourceFirstOpened)));

        // Non-PDF (DOCX) downloads during active loan with headers and logs its first open
        var docxController = BuildBooksController(harness, "student-1", UserRole.Student, clock);
        var downloadResult = Assert.IsType<FileStreamResult>(await docxController.DownloadResource(book.Id, docxRes.Id));
        Assert.Contains("no-store", docxController.Response.Headers["Cache-Control"].ToString());
        Assert.Equal("nosniff", docxController.Response.Headers["X-Content-Type-Options"].ToString());
        await downloadResult.FileStream.DisposeAsync();
        Assert.Equal(2, harness.ActivityLogs.All.Count(l => l.Action == nameof(DigitalResourceFirstOpened)));
    }

    [Fact]
    public async Task BorrowToRead_BlocksAfterDueDate_AfterReturn_AndForOtherStudents_WhileStaffCanAlwaysOpen()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        var book = await SeedBookAsync(harness);

        var pdfRes = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Course PDF",
            CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n"), "course.pdf", "application/pdf"),
            true,
            "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;

        var docxRes = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Workbook DOCX",
            CreateFormFile(BuildMinimalOpenXmlBytes("word/document.xml"), "work.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document"),
            true,
            "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;

        var loan = (await harness.BorrowService.RequestBorrowAsync("student-1", book.Id, clock.GetUtcNow().UtcDateTime)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(loan.Id, "lib-1", clock.GetUtcNow().UtcDateTime)).Succeeded);

        // Another student cannot open
        var otherStudentController = BuildBooksController(harness, "student-2", UserRole.Student, clock);
        var otherPdf = Assert.IsType<ViewResult>(await otherStudentController.ReadPdf(book.Id, pdfRes.Id));
        Assert.Equal("AccessEnded", otherPdf.ViewName);
        Assert.Equal(StatusCodes.Status403Forbidden, otherStudentController.Response.StatusCode);
        var otherStream = Assert.IsType<ObjectResult>(await otherStudentController.ViewPdfStream(book.Id, pdfRes.Id));
        Assert.Equal(StatusCodes.Status403Forbidden, otherStream.StatusCode);
        var otherDownload = Assert.IsType<RedirectToActionResult>(await otherStudentController.DownloadResource(book.Id, docxRes.Id));
        Assert.Equal(nameof(BooksController.Details), otherDownload.ActionName);

        // Advance past 14-day due date -> student-1 sees Access Ended
        clock.AdvanceDays(15);
        var overdueController = BuildBooksController(harness, "student-1", UserRole.Student, clock);
        var expiredView = Assert.IsType<ViewResult>(await overdueController.ReadPdf(book.Id, pdfRes.Id));
        Assert.Equal("AccessEnded", expiredView.ViewName);
        var expiredModel = Assert.IsType<AccessEndedViewModel>(expiredView.Model);
        Assert.True(expiredModel.IsAccessEnded);
        Assert.Contains("access has ended", expiredModel.Message, StringComparison.OrdinalIgnoreCase);

        var expiredDownload = Assert.IsType<ViewResult>(await overdueController.DownloadResource(book.Id, docxRes.Id));
        Assert.Equal("AccessEnded", expiredDownload.ViewName);
        Assert.Equal(StatusCodes.Status403Forbidden, overdueController.Response.StatusCode);

        // Librarian can STILL always open even when overdue/returned
        var librarianController = BuildBooksController(harness, "lib-1", UserRole.Librarian, clock);
        var staffRead = Assert.IsType<ViewResult>(await librarianController.ReadPdf(book.Id, pdfRes.Id));
        Assert.Equal("ReadPdf", staffRead.ViewName);

        // Return book on a fresh loan -> after return, student access ends immediately even before due date
        clock.SetUtc(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        var book2 = await SeedBookAsync(harness, "978-0000000992");
        var pdf2 = (await harness.ResourceService.AddFileAsync(
            book2.Id,
            "Guide 2",
            CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n"), "g2.pdf", "application/pdf"),
            true,
            "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;
        var loan2 = (await harness.BorrowService.RequestBorrowAsync("student-1", book2.Id, clock.GetUtcNow().UtcDateTime)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(loan2.Id, "lib-1", clock.GetUtcNow().UtcDateTime)).Succeeded);
        clock.AdvanceDays(2);
        Assert.True((await harness.ReturnService.ReturnBookAsync(loan2.Id, "lib-1")).Succeeded);

        var returnedController = BuildBooksController(harness, "student-1", UserRole.Student, clock);
        var afterReturnView = Assert.IsType<ViewResult>(await returnedController.ReadPdf(book2.Id, pdf2.Id));
        Assert.Equal("AccessEnded", afterReturnView.ViewName);
        var afterReturnModel = Assert.IsType<AccessEndedViewModel>(afterReturnView.Model);
        Assert.True(afterReturnModel.IsAccessEnded);
        Assert.Contains("returned", afterReturnModel.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NotLoggedIn_RequiresAuthenticationAcrossDigitalResourceEndpoints()
    {
        var controllerAuth = typeof(BooksController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(controllerAuth);
        Assert.Null(controllerAuth!.Roles);

        foreach (var action in new[] { nameof(BooksController.ReadPdf), nameof(BooksController.ViewPdfStream), nameof(BooksController.DownloadResource), nameof(BooksController.OpenResourceLink) })
        {
            var m = typeof(BooksController).GetMethod(action);
            Assert.NotNull(m);
            Assert.Null(m!.GetCustomAttribute<AllowAnonymousAttribute>());
        }
    }

    [Fact]
    public async Task MyBooks_ShowsOnlyCurrentLoansWithOpenAndDaysLeft_WhileReturnedStaysInHistoryFinesAndReports()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);

        var activeBook = await SeedBookAsync(harness, "978-0000000801");
        var returnedBook = await SeedBookAsync(harness, "978-0000000802");

        var pdfRes = (await harness.ResourceService.AddFileAsync(
            activeBook.Id,
            "Active Book PDF",
            CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n"), "active.pdf", "application/pdf"),
            true,
            "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;

        var loanActive = (await harness.BorrowService.RequestBorrowAsync("student-1", activeBook.Id, clock.GetUtcNow().UtcDateTime)).Data!;
        var loanReturned = (await harness.BorrowService.RequestBorrowAsync("student-1", returnedBook.Id, clock.GetUtcNow().UtcDateTime)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(loanActive.Id, "lib-1", clock.GetUtcNow().UtcDateTime)).Succeeded);
        Assert.True((await harness.BorrowService.ApproveRequestAsync(loanReturned.Id, "lib-1", clock.GetUtcNow().UtcDateTime)).Succeeded);

        // Return loanReturned after due date -> creates fine, leaves BorrowRequest intact
        clock.AdvanceDays(16);
        var returnRes = await harness.ReturnService.ReturnBookAsync(loanReturned.Id, "lib-1");
        Assert.True(returnRes.Succeeded);
        Assert.NotNull(returnRes.Data!.CreatedFine);

        var borrowingsController = new BorrowingsController(
            harness.BorrowService,
            harness.ReturnService,
            new StubWebHostEnvironment(),
            harness.ResourceService,
            clock)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, "student-1"), new Claim(ClaimTypes.Role, nameof(UserRole.Student))],
                        "Test"))
                }
            },
            TempData = new TempDataDictionary(new DefaultHttpContext(), new StubTempDataProvider())
        };

        var myBooksResult = Assert.IsType<ViewResult>(await borrowingsController.MyBooks());
        var myBooksVm = Assert.IsType<MyBooksViewModel>(myBooksResult.Model);

        // Only active current loan appears in MyBooks.Items; returned book is excluded
        var currentRow = Assert.Single(myBooksVm.Items);
        Assert.Equal(activeBook.Id, currentRow.BookId);
        Assert.Equal("2 day(s) past due", currentRow.DaysLeftLabel);
        var openAction = Assert.Single(currentRow.OpenResources);
        Assert.Equal(pdfRes.Id, openAction.ResourceId);
        Assert.True(openAction.IsPdf);
        Assert.DoesNotContain(myBooksVm.Items, i => i.BookId == returnedBook.Id);

        // Returned book + fine remain intact in Borrowing History, Fines, and Reports
        var history = await harness.ReportService.GetBorrowingHistoryAsync(
            currentUserId: "student-1",
            isStaff: false,
            fromDate: null,
            toDate: null,
            statusFilter: null,
            query: null,
            page: 1,
            pageSize: 20);
        Assert.Equal(2, history.Results.TotalCount);
        Assert.Contains(history.Results.Items, r => r.BookId == returnedBook.Id && r.Status == BorrowStatus.Returned);
        Assert.NotEmpty(myBooksVm.Fines);

        var borrowReport = await harness.ReportService.GetReportAsync(ReportTab.Borrowing, null, null, null);
        Assert.Equal(2, borrowReport.BorrowingRows.Count);
    }

    private static BooksController BuildBooksController(Harness harness, string userId, UserRole role, TimeProvider clock)
        => new(harness.BookService, new StubCoverImageService(), harness.ResourceService, timeProvider: clock)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext
                {
                    User = new ClaimsPrincipal(new ClaimsIdentity(
                        [new Claim(ClaimTypes.NameIdentifier, userId), new Claim(ClaimTypes.Role, role.ToString())],
                        "Test"))
                }
            },
            TempData = new TempDataDictionary(new DefaultHttpContext(), new StubTempDataProvider())
        };

    private static async Task<Book> SeedBookAsync(Harness harness, string isbn = "978-0000000991")
    {
        var result = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("System Architecture", "Author", isbn, "Software Engineering", "Architecture guide book.", 2024, "Floor 2", 4),
            "lib-1");
        return result.Data!;
    }

    private static byte[] BuildMinimalOpenXmlBytes(string primaryPartPath)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var ct = zip.CreateEntry("[Content_Types].xml");
            using (var w = new StreamWriter(ct.Open())) w.Write("<Types/>");
            var part = zip.CreateEntry(primaryPartPath);
            using (var w = new StreamWriter(part.Open())) w.Write("<root/>");
        }
        return ms.ToArray();
    }

    private static IFormFile CreateFormFile(byte[] content, string fileName, string contentType)
        => new FormFile(new MemoryStream(content), 0, content.Length, "resourceFile", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };

    private static Harness CreateHarness(MutableTimeProvider clock)
    {
        var services = new ServiceCollection();
        var userRepo = new InMemoryUserRepository();
        userRepo.Seed(new User { Id = "student-1", FullName = "Student One", Email = "s1@lib.local", Role = UserRole.Student, IsActive = true });
        userRepo.Seed(new User { Id = "student-2", FullName = "Student Two", Email = "s2@lib.local", Role = UserRole.Student, IsActive = true });

        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var fineRepo = new InMemoryFineRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var fileStorage = new InMemoryDigitalFileStorage();

        services.AddSingleton<IActivityLogRepository>(activityRepo);
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileUploaded>, DigitalFileUploadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileDownloaded>, DigitalFileDownloadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalResourceFirstOpened>, DigitalResourceFirstOpenedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalResourceRemoved>, DigitalResourceRemovedActivityLogHandler>();
        services.AddSingleton(new DomainEventTelemetry());
        services.AddLogging();

        var provider = services.BuildServiceProvider();
        var publisher = provider.GetRequiredService<IEventPublisher>();

        var bookService = new BookService(bookRepo, borrowRepo, activityRepo, publisher, NullLogger<BookService>.Instance);
        var resourceService = new DigitalResourceService(bookRepo, resourceRepo, fileStorage, publisher, NullLogger<DigitalResourceService>.Instance, borrowRepo, clock);
        var borrowService = new BorrowService(borrowRepo, bookRepo, userRepo, fineRepo, activityRepo, publisher, NullLogger<BorrowService>.Instance, clock, Options.Create(new FineSettings()));
        var returnService = new ReturnAndFineService(borrowRepo, bookRepo, userRepo, fineRepo, activityRepo, publisher, clock, Options.Create(new FineSettings()), NullLogger<ReturnAndFineService>.Instance);
        var reportService = new DashboardAndReportService(borrowRepo, bookRepo, userRepo, fineRepo, clock, Options.Create(new FineSettings()));

        return new Harness(bookService, resourceService, borrowService, returnService, reportService, activityRepo);
    }

    private sealed record Harness(
        BookService BookService,
        DigitalResourceService ResourceService,
        BorrowService BorrowService,
        ReturnAndFineService ReturnService,
        DashboardAndReportService ReportService,
        InMemoryActivityLogRepository ActivityLogs);

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utc;
        public MutableTimeProvider(DateTime initialUtc) { _utc = new DateTimeOffset(initialUtc, TimeSpan.Zero); }
        public override DateTimeOffset GetUtcNow() => _utc;
        public void AdvanceDays(int days) => _utc = _utc.AddDays(days);
        public void SetUtc(DateTime utc) => _utc = new DateTimeOffset(utc, TimeSpan.Zero);
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _users = new(StringComparer.Ordinal);
        public void Seed(User u) => _users[u.Id] = u;
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_users.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default)
            => Task.FromResult(_users.Values.FirstOrDefault(u => u.Email == normalizedEmail));
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_users.Values.ToList());
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_users.Values.Where(u => u.Role == role).ToList());
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_users.Values.ToList());
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _users[user.Id] = user; return Task.FromResult(user); }
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) { _users[user.Id] = user; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_users.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_users.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.FirstOrDefault(b => b.Isbn == Book.NormalizeIsbn(isbn)));
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<Book>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(true); }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies <= 0) return Task.FromResult(false);
            b.DecrementAvailableCopies();
            return Task.FromResult(true);
        }
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies + b.HeldCopies >= b.TotalCopies) return Task.FromResult(false);
            b.IncrementAvailableCopies();
            return Task.FromResult(true);
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.UserId == userId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.BookId == bookId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == status).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)_items.Values.Count(r => r.UserId == userId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved));
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.BookId == bookId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved));
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.IsOverdueAt(asOfUtc)));
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(request); }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(true); }
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
            r.Status = BorrowRequestStatus.Approved;
            r.BorrowDateUtc = borrowDateUtc;
            r.DueDateUtc = dueDateUtc;
            r.ReviewedByUserId = reviewerUserId;
            r.ReviewedAtUtc = reviewedAtUtc;
            return Task.FromResult(true);
        }
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved) return Task.FromResult(false);
            r.Status = BorrowRequestStatus.Returned;
            r.ReturnDateUtc = returnDateUtc;
            r.ReturnedByUserId = librarianUserId;
            return Task.FromResult(true);
        }
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRecordResourceFirstOpenAsync(string borrowRequestId, string resourceId, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(borrowRequestId, out var r) || r.OpenedDigitalResourceIds.Contains(resourceId, StringComparer.Ordinal))
            {
                return Task.FromResult(false);
            }
            r.OpenedDigitalResourceIds.Add(resourceId);
            return Task.FromResult(true);
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
    }

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _items = new(StringComparer.Ordinal);
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.ToList());
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId).ToList());
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId && !f.IsSettled).ToList());
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(f => f.BorrowRequestId == borrowRequestId));
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.Any(f => f.UserId == userId && !f.IsSettled));
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(fine); }
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(true); }
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryDigitalResourceRepository : IDigitalResourceRepository
    {
        private readonly Dictionary<string, DigitalResource> _items = new(StringComparer.Ordinal);
        public Task<DigitalResource?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<DigitalResource>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<DigitalResource>>(_items.Values.Where(r => r.BookId == bookId).ToList());
        public Task<DigitalResource> CreateAsync(DigitalResource resource, CancellationToken cancellationToken = default) { _items[resource.Id] = resource; return Task.FromResult(resource); }
        public Task<bool> UpdateAsync(DigitalResource resource, CancellationToken cancellationToken = default) { _items[resource.Id] = resource; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
    }

    private sealed class InMemoryDigitalFileStorage : IDigitalFileStorage
    {
        private readonly Dictionary<string, byte[]> _blobs = new(StringComparer.Ordinal);
        public async Task<string> UploadAsync(string safeFileName, Stream content, string bookId, string contentType, string uploadedByUserId, CancellationToken cancellationToken = default)
        {
            var id = ObjectId.GenerateNewId().ToString();
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            _blobs[id] = ms.ToArray();
            return id;
        }
        public Task<Stream?> OpenDownloadStreamAsync(string gridFsFileId, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream?>(_blobs.TryGetValue(gridFsFileId, out var bytes) ? new MemoryStream(bytes, writable: false) : null);
        public Task DeleteAsync(string gridFsFileId, CancellationToken cancellationToken = default) { _blobs.Remove(gridFsFileId); return Task.CompletedTask; }
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        public List<ActivityLog> All { get; } = [];
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(All.FirstOrDefault(l => l.Id == id));
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>(All.TakeLast(limit).ToList());
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<ActivityLog>(All, All.Count, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { All.Add(log); return Task.FromResult(log); }
    }

    private sealed class StubCoverImageService : ICoverImageService
    {
        public Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default) => Task.FromResult(ServiceResult<string>.Success(ICoverImageService.DefaultCoverPath));
        public string ResolveEffectiveCoverPath(string? existingPath) => string.IsNullOrWhiteSpace(existingPath) ? ICoverImageService.DefaultCoverPath : existingPath;
        public void DeleteCoverIfUploaded(string? coverImagePath) { }
    }

    private sealed class StubWebHostEnvironment : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Development";
        public string ApplicationName { get; set; } = "LibraryManagementSystem.Web";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
