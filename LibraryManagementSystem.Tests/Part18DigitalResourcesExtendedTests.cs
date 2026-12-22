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
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MongoDB.Bson;

namespace LibraryManagementSystem.Tests;

public class Part18DigitalResourcesExtendedTests
{
    [Fact]
    public async Task AddFile_AcceptsDocAndDocxSignatures_UsesRandomGridFsFileName_AndRecordsUploadEvent()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        var docBytes = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x11, 0x22 };
        var docFile = CreateFormFile(docBytes, "Syllabus Draft.doc", "application/msword");
        var docResult = await harness.ResourceService.AddFileAsync(
            book.Id,
            "Course Syllabus",
            docFile,
            rightsConfirmed: true,
            actingUserId: "lib-1");

        Assert.True(docResult.Succeeded);
        Assert.Equal(".doc", docResult.Data!.DetectedExtension);
        Assert.Equal("Syllabus-Draft.doc", docResult.Data.SafeFileName);
        Assert.False(string.IsNullOrWhiteSpace(docResult.Data.StoredFileName));
        Assert.NotEqual(docResult.Data.SafeFileName, docResult.Data.StoredFileName);
        Assert.EndsWith(".doc", docResult.Data.StoredFileName);
        Assert.Equal(docResult.Data.StoredFileName, harness.FileStorage.GetStoredFileName(docResult.Data.GridFsFileId!));

        var docxBytes = BuildMinimalOpenXmlBytes("word/document.xml");
        var docxFile = CreateFormFile(docxBytes, "Lab Guide.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        var docxResult = await harness.ResourceService.AddFileAsync(
            book.Id,
            "Lab Workbook",
            docxFile,
            rightsConfirmed: true,
            actingUserId: "admin-1",
            accessType: DigitalResourceAccessType.Paid,
            priceKes: 450m);

        Assert.True(docxResult.Succeeded);
        Assert.Equal(".docx", docxResult.Data!.DetectedExtension);
        Assert.EndsWith(".docx", docxResult.Data.StoredFileName);
        Assert.NotEqual(docResult.Data.StoredFileName, docxResult.Data.StoredFileName);
        Assert.Equal(DigitalResourceAccessType.Paid, docxResult.Data.AccessType);
        Assert.Equal(450.00m, docxResult.Data.PriceKes);

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Equal(2, logs.Count(l => l.Action == nameof(DigitalFileUploaded)));
    }

    [Fact]
    public async Task AddFile_RejectsSpoofedDocDocxAndCrossTypeOpenXml_AndOversizedFiles()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        var spoofedDoc = CreateFormFile(Encoding.UTF8.GetBytes("<script>alert(1)</script>"), "fake.doc", "application/msword");
        Assert.False((await harness.ResourceService.AddFileAsync(book.Id, "Fake DOC", spoofedDoc, true, "lib-1")).Succeeded);

        // PPTX renamed to .docx must fail word/ OOXML signature check
        var pptxDisguisedAsDocx = CreateFormFile(BuildMinimalOpenXmlBytes("ppt/presentation.xml"), "renamed.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        Assert.False((await harness.ResourceService.AddFileAsync(book.Id, "Renamed PPTX", pptxDisguisedAsDocx, true, "lib-1")).Succeeded);

        // File exceeding 20 MB rejected
        var tooLarge = new OversizedFormFile(
            [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1],
            IDigitalResourceService.MaxFileSizeBytes + 1,
            "giant.doc",
            "application/msword");
        var sizeResult = await harness.ResourceService.AddFileAsync(book.Id, "Giant DOC", tooLarge, true, "lib-1");
        Assert.False(sizeResult.Succeeded);
        Assert.Contains("20 MB", sizeResult.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(harness.FileStorage.Files);
    }

    [Fact]
    public async Task AccessTypesAndPricing_EnforcePaidKesPrice_AndDefaultToBorrowToRead()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        // Default is BorrowToRead with null PriceKes even if stale price provided
        var pdf = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n"), "notes.pdf", "application/pdf");
        var borrowDefault = await harness.ResourceService.AddFileAsync(book.Id, "Borrow Notes", pdf, true, "lib-1");
        Assert.True(borrowDefault.Succeeded);
        Assert.Equal(DigitalResourceAccessType.BorrowToRead, borrowDefault.Data!.AccessType);
        Assert.Null(borrowDefault.Data.PriceKes);

        // Free link ignores any price passed
        var freeLink = await harness.ResourceService.AddLinkAsync(
            book.Id,
            "Open Reference",
            "https://library.example.edu/open",
            "lib-1",
            DigitalResourceAccessType.Free,
            priceKes: 99m);
        Assert.True(freeLink.Succeeded);
        Assert.Equal(DigitalResourceAccessType.Free, freeLink.Data!.AccessType);
        Assert.Null(freeLink.Data.PriceKes);

        // Paid without positive price fails
        var missingPriceLink = await harness.ResourceService.AddLinkAsync(
            book.Id,
            "Paid Courseware",
            "https://publisher.example.com/paid",
            "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 0m);
        Assert.False(missingPriceLink.Succeeded);
        Assert.Contains("KES", missingPriceLink.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        var paidLink = await harness.ResourceService.AddLinkAsync(
            book.Id,
            "Paid Courseware",
            "https://publisher.example.com/paid",
            "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 1250.50m);
        Assert.True(paidLink.Succeeded);
        Assert.Equal(DigitalResourceAccessType.Paid, paidLink.Data!.AccessType);
        Assert.Equal(1250.50m, paidLink.Data.PriceKes);
    }

    [Fact]
    public async Task DetailsViewModelAndRoleProtection_HideDirectFileAddresses_AndSecureLinks()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LibraryManagementSystem.slnx")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var detailsRazor = File.ReadAllText(Path.Combine(dir!.FullName, "LibraryManagementSystem.Web", "Views", "Books", "Details.cshtml"));
        Assert.Contains("rel=\"noopener noreferrer\"", detailsRazor);
        Assert.DoesNotContain("GridFsFileId", detailsRazor);
        Assert.DoesNotContain("StoredFileName", detailsRazor);

        var vmProps = typeof(DigitalResourceViewModel).GetProperties().Select(p => p.Name).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain("GridFsFileId", vmProps);
        Assert.DoesNotContain("StoredFileName", vmProps);

        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);
        var docx = CreateFormFile(BuildMinimalOpenXmlBytes("word/document.xml"), "reading.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document");
        var upload = await harness.ResourceService.AddFileAsync(book.Id, "Reading Guide", docx, true, "lib-1", DigitalResourceAccessType.Free);
        Assert.True(upload.Succeeded);

        var controller = new BooksController(harness.BookService, new StubCoverImageService(), harness.ResourceService)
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

        var details = Assert.IsType<ViewResult>(await controller.Details(book.Id));
        var vm = Assert.IsType<BookDetailsViewModel>(details.Model);
        var item = Assert.Single(vm.DigitalResources);
        Assert.Equal("DOCX", item.ExtensionLabel);
        Assert.Equal("Free", item.AccessLabel);

        var download = Assert.IsType<FileStreamResult>(await controller.DownloadResource(book.Id, item.Id));
        Assert.Equal("application/vnd.openxmlformats-officedocument.wordprocessingml.document", download.ContentType);
        await download.FileStream.DisposeAsync();

        // Remove logs event
        Assert.True((await harness.ResourceService.RemoveResourceAsync(book.Id, item.Id, "admin-1")).Succeeded);
        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Contains(logs, l => l.Action == nameof(DigitalResourceRemoved));

        // Verify staff-only attributes
        var expectedRoles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}";
        foreach (var action in new[] { nameof(BooksController.UploadResourceFile), nameof(BooksController.ReplaceResourceFile), nameof(BooksController.AddResourceLink), nameof(BooksController.RemoveResource) })
        {
            var m = typeof(BooksController).GetMethod(action);
            var auth = m?.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(auth);
            Assert.Equal(expectedRoles, auth!.Roles);
            Assert.NotNull(m?.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }
    }

    private static async Task<Book> SeedBookAsync(Harness harness)
    {
        var result = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("Distributed Systems", "Author Name", "978-0000000901", "Distributed Systems", "Distributed systems textbook.", 2024, "Floor 2", 3),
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

    private static Harness CreateHarness()
    {
        var services = new ServiceCollection();
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new NoOpBorrowRequestRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var fileStorage = new InMemoryDigitalFileStorage();

        services.AddSingleton<IActivityLogRepository>(activityRepo);
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileUploaded>, DigitalFileUploadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileDownloaded>, DigitalFileDownloadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalLinkAdded>, DigitalLinkAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalResourceRemoved>, DigitalResourceRemovedActivityLogHandler>();
        services.AddSingleton(new DomainEventTelemetry());
        services.AddLogging();

        var provider = services.BuildServiceProvider();
        var publisher = provider.GetRequiredService<IEventPublisher>();

        var bookService = new BookService(bookRepo, borrowRepo, activityRepo, publisher, NullLogger<BookService>.Instance);
        var resourceService = new DigitalResourceService(bookRepo, resourceRepo, fileStorage, publisher, NullLogger<DigitalResourceService>.Instance);

        return new Harness(bookService, resourceService, fileStorage, activityRepo);
    }

    private sealed record Harness(BookService BookService, DigitalResourceService ResourceService, InMemoryDigitalFileStorage FileStorage, InMemoryActivityLogRepository ActivityLogs);

    private sealed class InMemoryDigitalFileStorage : IDigitalFileStorage
    {
        public Dictionary<string, (string FileName, byte[] Bytes)> Files { get; } = new(StringComparer.Ordinal);

        public async Task<string> UploadAsync(string safeFileName, Stream content, string bookId, string contentType, string uploadedByUserId, CancellationToken cancellationToken = default)
        {
            var id = ObjectId.GenerateNewId().ToString();
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            Files[id] = (safeFileName, ms.ToArray());
            return id;
        }

        public string? GetStoredFileName(string id) => Files.TryGetValue(id, out var entry) ? entry.FileName : null;

        public Task<Stream?> OpenDownloadStreamAsync(string gridFsFileId, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream?>(Files.TryGetValue(gridFsFileId, out var entry) ? new MemoryStream(entry.Bytes, writable: false) : null);

        public Task DeleteAsync(string gridFsFileId, CancellationToken cancellationToken = default)
        {
            Files.Remove(gridFsFileId);
            return Task.CompletedTask;
        }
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
        private readonly List<ActivityLog> _logs = [];
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_logs.FirstOrDefault(l => l.Id == id));
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityLog>>(_logs.OrderByDescending(l => l.TimestampUtc).Take(limit).ToList());
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<ActivityLog>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { _logs.Add(log); return Task.FromResult(log); }
    }

    private sealed class OversizedFormFile : IFormFile
    {
        private readonly byte[] _header;
        public OversizedFormFile(byte[] header, long length, string fileName, string contentType) { _header = header; Length = length; FileName = fileName; ContentType = contentType; }
        public string ContentType { get; }
        public string ContentDisposition => string.Empty;
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length { get; }
        public string Name => "resourceFile";
        public string FileName { get; }
        public void CopyTo(Stream target) => OpenReadStream().CopyTo(target);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => OpenReadStream().CopyToAsync(target, cancellationToken);
        public Stream OpenReadStream() => new MemoryStream(_header);
    }

    private sealed class StubCoverImageService : ICoverImageService
    {
        public Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default) => Task.FromResult(ServiceResult<string>.Success(ICoverImageService.DefaultCoverPath));
        public string ResolveEffectiveCoverPath(string? existingPath) => string.IsNullOrWhiteSpace(existingPath) ? ICoverImageService.DefaultCoverPath : existingPath;
        public void DeleteCoverIfUploaded(string? coverImagePath) { }
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
