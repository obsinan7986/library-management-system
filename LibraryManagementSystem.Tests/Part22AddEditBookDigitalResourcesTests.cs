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

public class Part22AddEditBookDigitalResourcesTests
{
    [Fact]
    public async Task CreateBook_DigitalOnly_HidesCopiesAndShelf_AndSavesMultipleFilesAndLinksWithEvents()
    {
        var harness = CreateHarness();
        var controller = BuildBooksController(harness, "lib-1", UserRole.Librarian);

        var pdfBytes = Encoding.ASCII.GetBytes("%PDF-1.7\n%Digital Only Handbook");
        var docxBytes = BuildMinimalOpenXmlBytes("word/document.xml");
        var pptxBytes = BuildMinimalOpenXmlBytes("ppt/presentation.xml");

        var model = new BookFormViewModel
        {
            Title = "Modern Cloud Architecture",
            Author = "A. Njoroge",
            Isbn = "978-0000100001",
            Category = "Software Engineering",
            Description = "Comprehensive cloud architecture and distributed design handbook.",
            PublicationYear = 2026,
            Format = BookFormat.DigitalOnly,
            ShelfLocation = "Should Be Cleared",
            TotalCopies = 5,
            NewDigitalFiles =
            [
                new PendingDigitalFileInputViewModel
                {
                    Title = "Course Package",
                    Files =
                    [
                        CreateFormFile(pdfBytes, "handbook.pdf", "application/pdf"),
                        CreateFormFile(docxBytes, "workbook.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")
                    ],
                    AccessType = DigitalResourceAccessType.BorrowToRead,
                    RightsConfirmed = true
                },
                new PendingDigitalFileInputViewModel
                {
                    Title = "Architecture Slides",
                    Files =
                    [
                        CreateFormFile(pptxBytes, "slides.pptx", "application/vnd.openxmlformats-officedocument.presentationml.presentation")
                    ],
                    AccessType = DigitalResourceAccessType.Paid,
                    PriceKes = 300m,
                    RightsConfirmed = true
                }
            ],
            NewDigitalLinks =
            [
                new PendingDigitalLinkInputViewModel
                {
                    Title = "Companion Docs",
                    Url = "https://docs.example.edu/cloud",
                    AccessType = DigitalResourceAccessType.Free
                },
                new PendingDigitalLinkInputViewModel
                {
                    Title = "Source Repository",
                    Url = "http://repo.example.edu/samples",
                    AccessType = DigitalResourceAccessType.BorrowToRead
                }
            ]
        };

        var result = Assert.IsType<RedirectToActionResult>(await controller.Create(model, CancellationToken.None));
        Assert.Equal(nameof(BooksController.Details), result.ActionName);

        var created = Assert.Single(await harness.BookRepository.GetAllAsync());
        Assert.Equal(BookFormat.DigitalOnly, created.Format);
        Assert.Equal(0, created.TotalCopies);
        Assert.Equal(0, created.AvailableCopies);
        Assert.Equal(string.Empty, created.ShelfLocation);

        var attached = await harness.ResourceRepository.GetByBookIdAsync(created.Id);
        Assert.Equal(5, attached.Count);

        var files = attached.Where(r => r.Kind == DigitalResourceKind.File).ToList();
        Assert.Equal(3, files.Count);
        Assert.All(files, f =>
        {
            Assert.True(f.RightsConfirmed);
            Assert.False(string.IsNullOrWhiteSpace(f.GridFsFileId));
            Assert.NotEqual(f.SafeFileName, f.StoredFileName);
            Assert.True(harness.FileStorage.Contains(f.GridFsFileId!));
        });
        Assert.Contains(files, f => f.AccessType == DigitalResourceAccessType.Paid && f.PriceKes == 300m);

        var links = attached.Where(r => r.Kind == DigitalResourceKind.Link).ToList();
        Assert.Equal(2, links.Count);

        Assert.Equal(3, harness.ActivityLogs.All.Count(l => l.Action == nameof(DigitalFileUploaded)));
        Assert.Equal(2, harness.ActivityLogs.All.Count(l => l.Action == nameof(DigitalLinkAdded)));
    }

    [Fact]
    public async Task CreateBook_RejectsSpoofedSignature_OversizedFile_MissingRights_AndUnsafeLinksWithoutCreatingBook()
    {
        var harness = CreateHarness();
        var controller = BuildBooksController(harness, "admin-1", UserRole.Admin);

        // 1. Spoofed PDF signature
        var badSigModel = BuildPhysicalModel("Bad Sig Book", "978-0000100002");
        badSigModel.NewDigitalFiles =
        [
            new PendingDigitalFileInputViewModel
            {
                Title = "Fake PDF",
                Files = [CreateFormFile(Encoding.ASCII.GetBytes("MZ-NOT-A-PDF"), "evil.pdf", "application/pdf")],
                RightsConfirmed = true
            }
        ];
        Assert.IsType<ViewResult>(await controller.Create(badSigModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(await harness.BookRepository.GetAllAsync());

        // 2. Disallowed extension (.txt)
        controller = BuildBooksController(harness, "admin-1", UserRole.Admin);
        var badExtModel = BuildPhysicalModel("Bad Ext Book", "978-0000100003");
        badExtModel.NewDigitalFiles =
        [
            new PendingDigitalFileInputViewModel
            {
                Title = "Plain Text",
                Files = [CreateFormFile(Encoding.ASCII.GetBytes("hello"), "notes.txt", "text/plain")],
                RightsConfirmed = true
            }
        ];
        Assert.IsType<ViewResult>(await controller.Create(badExtModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(await harness.BookRepository.GetAllAsync());

        // 3. Oversized > 20 MB file
        controller = BuildBooksController(harness, "admin-1", UserRole.Admin);
        var oversizedModel = BuildPhysicalModel("Huge File Book", "978-0000100004");
        oversizedModel.NewDigitalFiles =
        [
            new PendingDigitalFileInputViewModel
            {
                Title = "Too Big PDF",
                Files = [new OversizedFormFile("%PDF-1.7\n"u8.ToArray(), IDigitalResourceService.MaxFileSizeBytes + 1, "huge.pdf", "application/pdf")],
                RightsConfirmed = true
            }
        ];
        Assert.IsType<ViewResult>(await controller.Create(oversizedModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(await harness.BookRepository.GetAllAsync());

        // 4. Rights checkbox unticked
        controller = BuildBooksController(harness, "admin-1", UserRole.Admin);
        var noRightsModel = BuildPhysicalModel("No Rights Book", "978-0000100005");
        noRightsModel.NewDigitalFiles =
        [
            new PendingDigitalFileInputViewModel
            {
                Title = "Unconfirmed Doc",
                Files = [CreateFormFile("%PDF-1.7\n"u8.ToArray(), "doc.pdf", "application/pdf")],
                RightsConfirmed = false
            }
        ];
        Assert.IsType<ViewResult>(await controller.Create(noRightsModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(await harness.BookRepository.GetAllAsync());

        // 5. Invalid link scheme (javascript:)
        controller = BuildBooksController(harness, "admin-1", UserRole.Admin);
        var badLinkModel = BuildPhysicalModel("Bad Link Book", "978-0000100006");
        badLinkModel.NewDigitalLinks =
        [
            new PendingDigitalLinkInputViewModel
            {
                Title = "Unsafe Link",
                Url = "javascript:alert(1)",
                AccessType = DigitalResourceAccessType.Free
            }
        ];
        Assert.IsType<ViewResult>(await controller.Create(badLinkModel, CancellationToken.None));
        Assert.False(controller.ModelState.IsValid);
        Assert.Empty(await harness.BookRepository.GetAllAsync());
    }

    [Fact]
    public async Task EditBook_ListsExistingResources_SupportsReplaceAndRemoveWithReturnToEdit_AndLogsEvents()
    {
        var harness = CreateHarness();
        var book = (await harness.BookService.CreateBookAsync(
            new BookUpsertInput("System Design", "Alex Xu", "978-0000100007", "Software Engineering", "System design primer guide.", 2022, "Floor 2", 3, null, BookFormat.Both),
            "lib-1")).Data!;

        var initialDoc = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Architecture Notes",
            CreateFormFile([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x01], "notes.doc", "application/msword"),
            rightsConfirmed: true,
            actingUserId: "lib-1")).Data!;

        var controller = BuildBooksController(harness, "lib-1", UserRole.Librarian);

        // Edit GET lists existing resources
        var editView = Assert.IsType<ViewResult>(await controller.Edit(book.Id, CancellationToken.None));
        var editVm = Assert.IsType<BookFormViewModel>(editView.Model);
        Assert.Equal(BookFormat.Both, editVm.Format);
        Assert.Single(editVm.ExistingResources);

        var oldGridFsId = initialDoc.GridFsFileId!;

        // Replace resource with returnTo="edit" redirects back to Edit and updates GridFS blob
        var replacementPpt = CreateFormFile([0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1, 0x02], "updated.ppt", "application/vnd.ms-powerpoint");
        var replaceRedirect = Assert.IsType<RedirectToActionResult>(
            await controller.ReplaceResourceFile(book.Id, initialDoc.Id, replacementPpt, rightsConfirmed: true, returnTo: "edit"));
        Assert.Equal(nameof(BooksController.Edit), replaceRedirect.ActionName);

        var replaced = (await harness.ResourceRepository.GetByIdAsync(initialDoc.Id))!;
        var newGridFsId = replaced.GridFsFileId!;
        Assert.Equal(".ppt", replaced.DetectedExtension);
        Assert.NotEqual(oldGridFsId, newGridFsId);
        Assert.False(harness.FileStorage.Contains(oldGridFsId));
        Assert.True(harness.FileStorage.Contains(newGridFsId));

        // Remove resource with returnTo="edit" deletes GridFS blob and emits DigitalResourceRemoved
        var removeRedirect = Assert.IsType<RedirectToActionResult>(
            await controller.RemoveResource(book.Id, replaced.Id, returnTo: "edit"));
        Assert.Equal(nameof(BooksController.Edit), removeRedirect.ActionName);
        Assert.False(harness.FileStorage.Contains(newGridFsId));
        Assert.Single(harness.ActivityLogs.All, l => l.Action == nameof(DigitalResourceRemoved));
    }

    [Fact]
    public void RequestLimits_AndRoleAuthorization_ScopedOnlyToUploadCreateEditActions()
    {
        var controllerType = typeof(BooksController);
        var staffActions = new[]
        {
            controllerType.GetMethod(nameof(BooksController.Create), [typeof(BookFormViewModel), typeof(CancellationToken)])!,
            controllerType.GetMethod(nameof(BooksController.Edit), [typeof(string), typeof(BookFormViewModel), typeof(CancellationToken)])!,
            controllerType.GetMethod(nameof(BooksController.UploadResourceFile))!,
            controllerType.GetMethod(nameof(BooksController.ReplaceResourceFile))!,
            controllerType.GetMethod(nameof(BooksController.AddResourceLink))!,
            controllerType.GetMethod(nameof(BooksController.RemoveResource))!
        };

        foreach (var method in staffActions)
        {
            var auth = method.GetCustomAttribute<AuthorizeAttribute>();
            Assert.NotNull(auth);
            Assert.Contains(nameof(UserRole.Librarian), auth!.Roles!);
            Assert.Contains(nameof(UserRole.Admin), auth.Roles!);
            Assert.NotNull(method.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());
        }

        // RequestSizeLimit raised specifically on Create, Edit, UploadResourceFile, and ReplaceResourceFile
        var uploadMethods = new[]
        {
            staffActions[0], // Create POST
            staffActions[1], // Edit POST
            staffActions[2], // UploadResourceFile
            staffActions[3]  // ReplaceResourceFile
        };

        foreach (var uploadMethod in uploadMethods)
        {
            Assert.NotNull(uploadMethod.GetCustomAttribute<RequestSizeLimitAttribute>());
            Assert.NotNull(uploadMethod.GetCustomAttribute<RequestFormLimitsAttribute>());
        }

        // Other controllers remain under default request size limits (not globally raised)
        var homeIndex = typeof(HomeController).GetMethod(nameof(HomeController.Index))!;
        Assert.Null(homeIndex.GetCustomAttribute<RequestSizeLimitAttribute>());
    }

    private static BookFormViewModel BuildPhysicalModel(string title, string isbn) => new()
    {
        Title = title,
        Author = "Test Author",
        Isbn = isbn,
        Category = "Software Engineering",
        Description = "Valid sample book description for controller validation.",
        PublicationYear = 2025,
        Format = BookFormat.Physical,
        ShelfLocation = "Floor 1 · A1",
        TotalCopies = 2
    };

    private static TestHarness CreateHarness()
    {
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var storage = new InMemoryDigitalFileStorage();
        var logs = new InMemoryActivityLogRepository();

        var services = new ServiceCollection();
        services.AddSingleton<IActivityLogRepository>(logs);
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalFileUploaded>, DigitalFileUploadedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalLinkAdded>, DigitalLinkAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<DigitalResourceRemoved>, DigitalResourceRemovedActivityLogHandler>();
        var sp = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(sp, new DomainEventTelemetry(), NullLogger<InProcessEventPublisher>.Instance);
        var bookService = new BookService(bookRepo, borrowRepo, logs, publisher, NullLogger<BookService>.Instance);
        var resourceService = new DigitalResourceService(bookRepo, resourceRepo, storage, publisher, NullLogger<DigitalResourceService>.Instance);

        return new TestHarness(bookRepo, resourceRepo, storage, logs, bookService, resourceService);
    }

    private static BooksController BuildBooksController(TestHarness h, string userId, UserRole role)
    {
        var controller = new BooksController(h.BookService, new StubCoverImageService(), h.ResourceService);
        var httpContext = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, userId),
                new Claim(ClaimTypes.Role, role.ToString())
            ], "TestAuth"))
        };
        controller.ControllerContext = new ControllerContext { HttpContext = httpContext };
        controller.TempData = new TempDataDictionary(httpContext, new StubTempDataProvider());
        return controller;
    }

    private static IFormFile CreateFormFile(byte[] bytes, string fileName, string contentType)
    {
        var ms = new MemoryStream(bytes);
        return new FormFile(ms, 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType
        };
    }

    private static byte[] BuildMinimalOpenXmlBytes(string entryPath)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            var types = archive.CreateEntry("[Content_Types].xml");
            using (var w = new StreamWriter(types.Open())) w.Write("<Types/>");

            var entry = archive.CreateEntry(entryPath);
            using var ew = new StreamWriter(entry.Open());
            ew.Write("<root/>");
        }
        return ms.ToArray();
    }

    private sealed class OversizedFormFile : IFormFile
    {
        private readonly byte[] _prefix;
        public OversizedFormFile(byte[] prefix, long length, string fileName, string contentType)
        {
            _prefix = prefix;
            Length = length;
            FileName = fileName;
            ContentType = contentType;
        }
        public string ContentType { get; }
        public string ContentDisposition => $"form-data; name=\"file\"; filename=\"{FileName}\"";
        public IHeaderDictionary Headers { get; } = new HeaderDictionary();
        public long Length { get; }
        public string Name => "file";
        public string FileName { get; }
        public Stream OpenReadStream() => new MemoryStream(_prefix, writable: false);
        public void CopyTo(Stream target) => target.Write(_prefix);
        public Task CopyToAsync(Stream target, CancellationToken cancellationToken = default)
            => target.WriteAsync(_prefix, 0, _prefix.Length, cancellationToken);
    }

    private sealed record TestHarness(
        InMemoryBookRepository BookRepository,
        InMemoryDigitalResourceRepository ResourceRepository,
        InMemoryDigitalFileStorage FileStorage,
        InMemoryActivityLogRepository ActivityLogs,
        BookService BookService,
        DigitalResourceService ResourceService);

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(b => b.Isbn == Book.NormalizeIsbn(isbn)));
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(["Software Engineering"]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { _items[book.Id] = book; return Task.FromResult(true); }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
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
        public bool Contains(string gridFsFileId) => _blobs.ContainsKey(gridFsFileId);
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

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }
}
