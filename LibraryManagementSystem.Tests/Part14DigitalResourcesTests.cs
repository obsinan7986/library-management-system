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

public class Part14DigitalResourcesTests
{
    [Fact]
    public async Task BookEdit_HandlesClearedShelfLocation_AndPersistsUpdatedBookFields()
    {
        var harness = CreateHarness();
        var created = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("Clean Code", "Robert Martin", "978-0132350884", "Software", "Original summary.", 2008, "Floor 1 · A2", 4),
            "lib-1");
        Assert.True(created.Succeeded);
        var bookId = created.Data!.Id;

        var controller = new BooksController(harness.BookService, new StubCoverImageService(), harness.ResourceService)
        {
            ControllerContext = BuildControllerContext("lib-1", UserRole.Librarian),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new StubTempDataProvider())
        };

        var editModel = new BookFormViewModel
        {
            Id = bookId,
            Title = "Clean Code (Revised)",
            Author = "Robert C. Martin",
            Isbn = "978-0132350884",
            Category = "Software Engineering",
            Description = "Updated clean code handbook description.",
            PublicationYear = 2009,
            ShelfLocation = null,
            TotalCopies = 6
        };

        var actionResult = await controller.Edit(bookId, editModel, CancellationToken.None);
        var redirect = Assert.IsType<RedirectToActionResult>(actionResult);
        Assert.Equal(nameof(BooksController.Details), redirect.ActionName);

        var updated = await harness.BookRepository.GetByIdAsync(bookId);
        Assert.NotNull(updated);
        Assert.Equal("Clean Code (Revised)", updated!.Title);
        Assert.Equal(string.Empty, updated.ShelfLocation);
        Assert.Equal(6, updated.TotalCopies);
        Assert.Equal(6, updated.AvailableCopies);
    }

    [Fact]
    public async Task AddFile_AcceptsPdfPptAndPptx_SanitizesFileName_AndRecordsUploadEvents()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        // 1. Valid PDF with dangerous filename traversal characters
        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<<>>\nendobj\n");
        var pdfFile = CreateFormFile(pdfBytes, @"..\..\evil<script>guide.pdf", "application/pdf");
        var pdfResult = await harness.ResourceService.AddFileAsync(book.Id, "Study Guide PDF", pdfFile, rightsConfirmed: true, "lib-1");
        Assert.True(pdfResult.Succeeded);
        Assert.Equal("evilscriptguide.pdf", pdfResult.Data!.SafeFileName);
        Assert.Equal(".pdf", pdfResult.Data.DetectedExtension);
        Assert.True(pdfResult.Data.RightsConfirmed);
        Assert.True(harness.FileStorage.Contains(pdfResult.Data.GridFsFileId!));

        // 2. Valid legacy PPT (OLE2 header)
        var pptBytes = new byte[] { 0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x00, 0x01 };
        var pptFile = CreateFormFile(pptBytes, "week1 slides.ppt", "application/vnd.ms-powerpoint");
        var pptResult = await harness.ResourceService.AddFileAsync(book.Id, "Week 1 Slides", pptFile, rightsConfirmed: true, "lib-1");
        Assert.True(pptResult.Succeeded);
        Assert.Equal("week1-slides.ppt", pptResult.Data!.SafeFileName);

        // 3. Valid OOXML PPTX ZIP container
        var pptxBytes = BuildMinimalPptxBytes();
        var pptxFile = CreateFormFile(pptxBytes, "Chapter 2.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
        var pptxResult = await harness.ResourceService.AddFileAsync(book.Id, "Chapter 2 Presentation", pptxFile, rightsConfirmed: true, "admin-1");
        Assert.True(pptxResult.Succeeded);
        Assert.Equal("Chapter-2.pptx", pptxResult.Data!.SafeFileName);

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Equal(3, logs.Count(l => l.Action == nameof(DigitalFileUploaded)));
    }

    [Fact]
    public async Task AddFile_RejectsSpoofedContent_DisallowedExtensions_AndMissingRightsConfirmation()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        // Spoofed PDF (HTML script payload with .pdf extension)
        var spoofedPdf = CreateFormFile(Encoding.UTF8.GetBytes("<html><script>alert(1)</script></html>"), "malicious.pdf", "application/pdf");
        var spoofPdfResult = await harness.ResourceService.AddFileAsync(book.Id, "Spoof PDF", spoofedPdf, rightsConfirmed: true, "lib-1");
        Assert.False(spoofPdfResult.Succeeded);

        // Spoofed PPT (plain text with .ppt extension)
        var spoofedPpt = CreateFormFile(Encoding.UTF8.GetBytes("Not an OLE2 document"), "fake.ppt", "application/vnd.ms-powerpoint");
        Assert.False((await harness.ResourceService.AddFileAsync(book.Id, "Fake PPT", spoofedPpt, rightsConfirmed: true, "lib-1")).Succeeded);

        // Spoofed PPTX (valid ZIP missing ppt/ entry)
        var randomZip = BuildPlainZipWithoutPpt();
        var fakePptx = CreateFormFile(randomZip, "fake.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
        Assert.False((await harness.ResourceService.AddFileAsync(book.Id, "Fake PPTX", fakePptx, rightsConfirmed: true, "lib-1")).Succeeded);

        // Disallowed extension (.exe)
        var disallowed = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7"), "notes.exe", "application/octet-stream");
        Assert.False((await harness.ResourceService.AddFileAsync(book.Id, "Exe File", disallowed, rightsConfirmed: true, "lib-1")).Succeeded);

        // Valid PDF without rights confirmation must fail
        var validPdf = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\n"), "valid.pdf", "application/pdf");
        var noRights = await harness.ResourceService.AddFileAsync(book.Id, "No Rights", validPdf, rightsConfirmed: false, "lib-1");
        Assert.False(noRights.Succeeded);
        Assert.Contains("right", noRights.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        Assert.Empty(harness.FileStorage.Files);
    }

    [Fact]
    public async Task AddFile_RejectsFilesLargerThan20Mb()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        var oversized = new OverSizedHeaderFormFile(
            header: Encoding.ASCII.GetBytes("%PDF-1.7\n"),
            declaredAndActualLength: IDigitalResourceService.MaxFileSizeBytes + 1,
            fileName: "huge-textbook.pdf",
            contentType: "application/pdf");

        var result = await harness.ResourceService.AddFileAsync(book.Id, "Oversized Book", oversized, rightsConfirmed: true, "lib-1");
        Assert.False(result.Succeeded);
        Assert.Contains("20 MB", result.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(harness.FileStorage.Files);
    }

    [Fact]
    public async Task ReplaceAndRemoveFile_ManageGridFsLifecycle_AndRecordEvents()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        var initialPdf = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.4\nv1"), "manual-v1.pdf", "application/pdf");
        var addResult = await harness.ResourceService.AddFileAsync(book.Id, "Lab Manual", initialPdf, rightsConfirmed: true, "lib-1");
        Assert.True(addResult.Succeeded);
        var resource = addResult.Data!;
        var oldGridFsId = resource.GridFsFileId!;

        // Replace without rights confirmation fails cleanly
        var replacementPptx = CreateFormFile(BuildMinimalPptxBytes(), "manual-v2.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation");
        var missingRightsReplace = await harness.ResourceService.ReplaceFileAsync(book.Id, resource.Id, replacementPptx, rightsConfirmed: false, "lib-1");
        Assert.False(missingRightsReplace.Succeeded);
        Assert.True(harness.FileStorage.Contains(oldGridFsId));

        // Replace with rights confirmation removes old GridFS blob and stores new one
        var replaced = await harness.ResourceService.ReplaceFileAsync(book.Id, resource.Id, replacementPptx, rightsConfirmed: true, "admin-1");
        Assert.True(replaced.Succeeded);
        Assert.False(harness.FileStorage.Contains(oldGridFsId));
        Assert.NotEqual(oldGridFsId, replaced.Data!.GridFsFileId);
        Assert.Equal("manual-v2.pptx", replaced.Data.SafeFileName);

        // Remove resource deletes both metadata and GridFS blob
        var removed = await harness.ResourceService.RemoveResourceAsync(book.Id, resource.Id, "admin-1");
        Assert.True(removed.Succeeded);
        Assert.Empty(harness.FileStorage.Files);
        Assert.Empty(await harness.ResourceService.GetForBookAsync(book.Id));

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Contains(logs, l => l.Action == "DigitalFileReplaced");
        Assert.Contains(logs, l => l.Action == nameof(DigitalResourceRemoved));
    }

    [Fact]
    public async Task AddLink_AcceptsHttpAndHttps_AndRejectsUnsafeSchemes()
    {
        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);

        var okHttps = await harness.ResourceService.AddLinkAsync(book.Id, "Publisher Guide", "https://docs.university.edu/book", "lib-1");
        var okHttp = await harness.ResourceService.AddLinkAsync(book.Id, "Mirror Archive", "http://mirror.university.edu/slides", "lib-1");
        Assert.True(okHttps.Succeeded);
        Assert.True(okHttp.Succeeded);

        Assert.False((await harness.ResourceService.AddLinkAsync(book.Id, "Bad JS", "javascript:alert(1)", "lib-1")).Succeeded);
        Assert.False((await harness.ResourceService.AddLinkAsync(book.Id, "Bad File", "file:///etc/passwd", "lib-1")).Succeeded);
        Assert.False((await harness.ResourceService.AddLinkAsync(book.Id, "Bad FTP", "ftp://files.example.org/test.pdf", "lib-1")).Succeeded);
        Assert.False((await harness.ResourceService.AddLinkAsync(book.Id, "X", "https://valid.example.edu", "lib-1")).Succeeded);

        var links = await harness.ResourceService.GetForBookAsync(book.Id);
        Assert.Equal(2, links.Count);

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Equal(2, logs.Count(l => l.Action == nameof(DigitalLinkAdded)));
    }

    [Fact]
    public async Task DownloadAndControllerAuthorization_EnforceRoles_ArchivedProtection_AndLogDownloads()
    {
        var controllerAuth = typeof(BooksController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(controllerAuth);
        Assert.Null(controllerAuth!.Roles);

        var downloadMethod = typeof(BooksController).GetMethod(nameof(BooksController.DownloadResource));
        Assert.NotNull(downloadMethod);
        Assert.Null(downloadMethod!.GetCustomAttribute<AllowAnonymousAttribute>());

        var expectedStaffRoles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}";
        foreach (var staffAction in new[]
                 {
                     nameof(BooksController.UploadResourceFile),
                     nameof(BooksController.ReplaceResourceFile),
                     nameof(BooksController.AddResourceLink),
                     nameof(BooksController.RemoveResource)
                 })
        {
            var method = typeof(BooksController).GetMethod(staffAction);
            Assert.NotNull(method);
            var attr = method!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(attr);
            Assert.Equal(expectedStaffRoles, attr!.Roles);
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }

        var harness = CreateHarness();
        var book = await SeedBookAsync(harness);
        var pdf = CreateFormFile(Encoding.ASCII.GetBytes("%PDF-1.7\nContent"), "lecture notes.pdf", "application/pdf");
        var upload = await harness.ResourceService.AddFileAsync(book.Id, "Lecture Notes", pdf, rightsConfirmed: true, "lib-1");
        Assert.True(upload.Succeeded);

        var studentController = new BooksController(harness.BookService, new StubCoverImageService(), harness.ResourceService)
        {
            ControllerContext = BuildControllerContext("student-99", UserRole.Student),
            TempData = new TempDataDictionary(new DefaultHttpContext(), new StubTempDataProvider())
        };

        var downloadResult = await studentController.DownloadResource(book.Id, upload.Data!.Id, CancellationToken.None);
        var fileResult = Assert.IsType<FileStreamResult>(downloadResult);
        Assert.Equal("application/pdf", fileResult.ContentType);
        Assert.Equal("lecture-notes.pdf", fileResult.FileDownloadName);
        await fileResult.FileStream.DisposeAsync();

        var logs = await harness.ActivityLogs.GetRecentAsync(20);
        Assert.Contains(logs, l => l.Action == nameof(DigitalFileDownloaded) && l.ActorUserId == "student-99");

        // Archive book -> students cannot download its resources
        Assert.True((await harness.BookService.ArchiveBookAsync(book.Id, "admin-1")).Succeeded);
        var archivedStudentAttempt = await studentController.DownloadResource(book.Id, upload.Data.Id, CancellationToken.None);
        Assert.IsType<RedirectToActionResult>(archivedStudentAttempt);
    }

    private static async Task<Book> SeedBookAsync(TestHarness harness)
    {
        var result = await harness.BookService.CreateBookAsync(
            new BookUpsertInput("Distributed Systems", "Tanenbaum", "978-0132143011", "Systems", "Distributed computing systems reference.", 2022, "A1", 2),
            "admin-1");
        Assert.True(result.Succeeded);
        return result.Data!;
    }

    private static ControllerContext BuildControllerContext(string userId, UserRole role)
    {
        var identity = new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Role, role.ToString())
        ], "Cookies");

        return new ControllerContext
        {
            HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(identity) }
        };
    }

    private static IFormFile CreateFormFile(byte[] bytes, string fileName, string contentType)
    {
        var stream = new MemoryStream(bytes);
        return new FormFile(stream, 0, bytes.Length, "resourceFile", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static byte[] BuildMinimalPptxBytes()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddTextEntry(archive, "[Content_Types].xml", "<Types></Types>");
            AddTextEntry(archive, "ppt/presentation.xml", "<p:presentation></p:presentation>");
        }
        return ms.ToArray();
    }

    private static byte[] BuildPlainZipWithoutPpt()
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            AddTextEntry(archive, "word/document.xml", "<w:document></w:document>");
        }
        return ms.ToArray();
    }

    private static void AddTextEntry(ZipArchive archive, string path, string text)
    {
        var entry = archive.CreateEntry(path);
        using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
        writer.Write(text);
    }

    private static TestHarness CreateHarness()
    {
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var activityRepo = new InMemoryActivityLogRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var storage = new InMemoryDigitalFileStorage();

        var services = new ServiceCollection();
        services.AddSingleton<IActivityLogRepository>(activityRepo);
        services.AddScoped<IEventHandler<DigitalFileUploaded>, DigitalFileUploadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileDownloaded>, DigitalFileDownloadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalLinkAdded>, DigitalLinkAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalResourceRemoved>, DigitalResourceRemovedActivityLogHandler>();
        var telemetry = new DomainEventTelemetry();
        services.AddSingleton(telemetry);
        var provider = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(provider, telemetry, NullLogger<InProcessEventPublisher>.Instance);
        var bookService = new BookService(bookRepo, borrowRepo, activityRepo, publisher, NullLogger<BookService>.Instance);
        var resourceService = new DigitalResourceService(bookRepo, resourceRepo, storage, publisher, NullLogger<DigitalResourceService>.Instance);

        return new TestHarness(bookRepo, activityRepo, storage, bookService, resourceService);
    }

    private sealed record TestHarness(
        InMemoryBookRepository BookRepository,
        InMemoryActivityLogRepository ActivityLogs,
        InMemoryDigitalFileStorage FileStorage,
        BookService BookService,
        DigitalResourceService ResourceService);

    private sealed class OverSizedHeaderFormFile : IFormFile
    {
        private readonly byte[] _header;
        public OverSizedHeaderFormFile(byte[] header, long declaredAndActualLength, string fileName, string contentType)
        {
            _header = header;
            Length = declaredAndActualLength;
            FileName = fileName;
            ContentType = contentType;
        }
        public string ContentType { get; }
        public string ContentDisposition => $"form-data; name=\"resourceFile\"; filename=\"{FileName}\"";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length { get; }
        public string Name => "resourceFile";
        public string FileName { get; }
        public void CopyTo(Stream target) => throw new NotSupportedException();
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Stream OpenReadStream() => new OversizedZeroPaddedStream(_header, Length);
    }

    private sealed class OversizedZeroPaddedStream : Stream
    {
        private readonly byte[] _header;
        private readonly long _length;
        private long _position;
        public OversizedZeroPaddedStream(byte[] header, long length) { _header = header; _length = length; }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _position; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count)
        {
            if (_position >= _length) return 0;
            var toRead = (int)Math.Min(count, _length - _position);
            for (var i = 0; i < toRead; i++)
            {
                buffer[offset + i] = _position < _header.Length ? _header[_position] : (byte)0x20;
                _position++;
            }
            return toRead;
        }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class InMemoryDigitalFileStorage : IDigitalFileStorage
    {
        public Dictionary<string, byte[]> Files { get; } = new(StringComparer.Ordinal);
        public bool Contains(string gridFsFileId) => Files.ContainsKey(gridFsFileId);

        public async Task<string> UploadAsync(string safeFileName, Stream content, string bookId, string contentType, string uploadedByUserId, CancellationToken cancellationToken = default)
        {
            using var ms = new MemoryStream();
            await content.CopyToAsync(ms, cancellationToken);
            var id = ObjectId.GenerateNewId().ToString();
            Files[id] = ms.ToArray();
            return id;
        }

        public Task<Stream?> OpenDownloadStreamAsync(string gridFsFileId, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<Stream?>(Files.TryGetValue(gridFsFileId, out var bytes) ? new MemoryStream(bytes) : null);
        }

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
            => Task.FromResult<IReadOnlyList<DigitalResource>>(_items.Values.Where(r => r.BookId == bookId).OrderByDescending(r => r.CreatedAtUtc).ToList());
        public Task<DigitalResource> CreateAsync(DigitalResource resource, CancellationToken cancellationToken = default) { _items[resource.Id] = resource; return Task.FromResult(resource); }
        public Task<bool> UpdateAsync(DigitalResource resource, CancellationToken cancellationToken = default) { _items[resource.Id] = resource; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _books = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_books.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult(_books.Values.FirstOrDefault(b => b.Isbn == isbn));
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_books.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_books.Values.ToList());
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<Book>(_books.Values.ToList(), _books.Count, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _books[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { _books[book.Id] = book; return Task.FromResult(true); }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_books.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_books.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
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
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>(_logs.TakeLast(limit).ToList());
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<ActivityLog>(_logs, _logs.Count, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { _logs.Add(log); return Task.FromResult(log); }
    }

    private sealed class StubCoverImageService : ICoverImageService
    {
        public Task<ServiceResult<string>> SaveCoverAsync(IFormFile file, CancellationToken cancellationToken = default) => Task.FromResult(ServiceResult<string>.Fail("unused"));
        public void DeleteCoverIfUploaded(string? coverImagePath) { }
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
