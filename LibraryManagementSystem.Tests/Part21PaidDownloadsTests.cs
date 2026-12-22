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

public class Part21PaidDownloadsTests
{
    [Fact]
    public async Task PaidDownload_PurchaseFlow_UnlocksDownloadAnytime_EmitsPaymentCompleted_AndUpdatesMyPurchases()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);
        var book = await SeedBookAsync(harness);
        var paidPdf = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Algorithm Workbook",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 350m)).Data!;

        // 1. Before purchase: BooksController.Details flags paid item as locked; DownloadResource denies download.
        var studentBooksCtrl = BuildBooksController(harness, "student-1", UserRole.Student, clock);
        var detailsBefore = Assert.IsType<ViewResult>(await studentBooksCtrl.Details(book.Id));
        var detailsBeforeVm = Assert.IsType<BookDetailsViewModel>(detailsBefore.Model);
        var resVmBefore = Assert.Single(detailsBeforeVm.DigitalResources);
        Assert.False(resVmBefore.CanUserOpen);
        Assert.False(resVmBefore.IsPurchasedByUser);
        Assert.Equal(350m, resVmBefore.PriceKes);

        var downloadBefore = await studentBooksCtrl.DownloadResource(book.Id, paidPdf.Id);
        Assert.IsType<RedirectToActionResult>(downloadBefore);
        Assert.NotNull(studentBooksCtrl.TempData["BookError"]);

        // 2. Start checkout via FakePaymentProvider -> redirects to Simulate page
        var purchasesCtrl = BuildPurchasesController(harness, "student-1", UserRole.Student);
        var checkoutAction = Assert.IsType<RedirectToActionResult>(await purchasesCtrl.Checkout(book.Id, paidPdf.Id));
        Assert.Equal("Simulate", checkoutAction.ActionName);
        Assert.Equal("Purchases", checkoutAction.ControllerName);

        var pending = Assert.Single(await harness.PurchaseRepo.GetByUserIdAsync("student-1"));
        Assert.Equal(PurchaseStatus.Pending, pending.Status);
        Assert.Equal(350m, pending.AmountKes);
        Assert.Equal("Fake", pending.Provider);
        Assert.StartsWith("PAY-", pending.Reference);

        // Verify Simulate GET renders checkout summary for owner
        var simView = Assert.IsType<ViewResult>(await purchasesCtrl.Simulate(pending.Id));
        var simVm = Assert.IsType<FakeCheckoutViewModel>(simView.Model);
        Assert.Equal(pending.Reference, simVm.Reference);
        Assert.Equal(350m, simVm.AmountKes);

        // 3. Complete payment with simulated success -> Paid + PaymentCompleted event + notification + log
        clock.AdvanceMinutes(5);
        var completeAction = Assert.IsType<RedirectToActionResult>(await purchasesCtrl.SimulateResult(pending.Id, "success"));
        Assert.Equal(nameof(PurchasesController.MyPurchases), completeAction.ActionName);

        var savedPaid = (await harness.PurchaseRepo.GetByIdAsync(pending.Id))!;
        Assert.Equal(PurchaseStatus.Paid, savedPaid.Status);
        Assert.NotNull(savedPaid.CompletedAtUtc);

        Assert.Single(harness.ActivityLogs.All, l => l.Action == nameof(PaymentCompleted) && l.EntityId == pending.Id);
        var notifs = await harness.NotificationRepo.GetByUserIdAsync("student-1");
        var paymentNotif = Assert.Single(notifs, n => n.Title == "Download Unlocked");
        Assert.Equal("/Purchases/MyPurchases", paymentNotif.LinkUrl);

        // 4. Download unlocked immediately and persists later ("any time")
        clock.AdvanceDays(30);
        var detailsAfter = Assert.IsType<ViewResult>(await studentBooksCtrl.Details(book.Id));
        var resVmAfter = Assert.Single(Assert.IsType<BookDetailsViewModel>(detailsAfter.Model).DigitalResources);
        Assert.True(resVmAfter.CanUserOpen);
        Assert.True(resVmAfter.IsPurchasedByUser);

        var dl1 = Assert.IsType<FileStreamResult>(await studentBooksCtrl.DownloadResource(book.Id, paidPdf.Id));
        await dl1.FileStream.DisposeAsync();
        var dl2 = Assert.IsType<FileStreamResult>(await studentBooksCtrl.DownloadResource(book.Id, paidPdf.Id));
        await dl2.FileStream.DisposeAsync();

        // 5. MyPurchases page shows unlocked count and amount
        var myPurchasesView = Assert.IsType<ViewResult>(await purchasesCtrl.MyPurchases());
        var myPurchasesVm = Assert.IsType<MyPurchasesViewModel>(myPurchasesView.Model);
        Assert.Equal(1, myPurchasesVm.PaidCount);
        Assert.Equal(350m, myPurchasesVm.TotalSpentKes);
        Assert.Single(myPurchasesVm.Items);
        Assert.Equal(PurchaseStatus.Paid, myPurchasesVm.Items[0].Status);
    }

    [Fact]
    public async Task PaidDownload_DuplicatePurchaseAndConcurrentDoubleCharge_Prevented()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);
        var book = await SeedBookAsync(harness);
        var paidPdf = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Reference Manual",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 200m)).Data!;

        // 1. Concurrent StartCheckout clicks reuse / yield one pending record
        var c1 = await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidPdf.Id);
        var c2 = await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidPdf.Id);
        Assert.True(c1.Succeeded);
        Assert.True(c2.Succeeded);
        Assert.Equal(c1.Data!.Purchase.Id, c2.Data!.Purchase.Id);

        // Cross-student attempt cannot complete or read student-1's checkout
        Assert.False((await harness.PurchaseService.GetPendingCheckoutForUserAsync(c1.Data.Purchase.Id, "student-2")).Succeeded);
        Assert.False((await harness.PurchaseService.CompletePaymentAsync(c1.Data.Purchase.Id, "student-2", true)).Succeeded);

        // 2. Concurrent double-submit of SimulateResult on the same pending checkout pays exactly once
        var parallelCompletes = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => harness.PurchaseService.CompletePaymentAsync(c1.Data.Purchase.Id, "student-1", true)));
        Assert.Equal(1, parallelCompletes.Count(r => r.Succeeded));
        Assert.Equal(5, parallelCompletes.Count(r => !r.Succeeded));
        Assert.Single(harness.ActivityLogs.All, l => l.Action == nameof(PaymentCompleted));

        // 3. Subsequent StartCheckout after Paid fails without creating a second charge
        var duplicateCheckout = await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidPdf.Id);
        Assert.False(duplicateCheckout.Succeeded);
        Assert.Contains("already purchased", duplicateCheckout.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 4. Even if two separate pending purchases existed before payment, partial-unique check allows only one Paid
        var extraPending = new Purchase
        {
            UserId = "student-1",
            BookId = book.Id,
            ResourceId = paidPdf.Id,
            ResourceTitle = paidPdf.Title,
            BookTitle = book.Title,
            AmountKes = 200m,
            Currency = "KES",
            Status = PurchaseStatus.Pending,
            Reference = "PAY-EXTRA-001",
            Provider = "Fake"
        };
        await harness.PurchaseRepo.CreateAsync(extraPending);
        var extraComplete = await harness.PurchaseService.CompletePaymentAsync(extraPending.Id, "student-1", true);
        Assert.False(extraComplete.Succeeded);
        Assert.Single(await harness.PurchaseRepo.GetPaidByUserIdAsync("student-1"));
    }

    [Fact]
    public async Task PaidDownload_FailedPayment_KeepsDownloadBlocked_SkipsEvent_AndAllowsRetry()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);
        var book = await SeedBookAsync(harness);
        var paidPdf = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Systems Guide",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 450m)).Data!;

        var firstCheckout = (await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidPdf.Id)).Data!.Purchase;
        var failedResult = await harness.PurchaseService.CompletePaymentAsync(firstCheckout.Id, "student-1", paymentSucceeded: false);
        Assert.True(failedResult.Succeeded);
        Assert.Equal(PurchaseStatus.Failed, failedResult.Data!.Status);

        // No PaymentCompleted event or notification on failure; download still denied
        Assert.DoesNotContain(harness.ActivityLogs.All, l => l.Action == nameof(PaymentCompleted));
        Assert.Empty(await harness.NotificationRepo.GetByUserIdAsync("student-1"));
        Assert.False((await harness.ResourceService.AuthorizeOpenAsync(book.Id, paidPdf.Id, isStaff: false, "student-1")).Allowed);

        // Student can retry and succeed cleanly
        clock.AdvanceMinutes(3);
        var retryCheckout = (await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidPdf.Id)).Data!.Purchase;
        Assert.NotEqual(firstCheckout.Id, retryCheckout.Id);
        var retryPaid = await harness.PurchaseService.CompletePaymentAsync(retryCheckout.Id, "student-1", paymentSucceeded: true);
        Assert.True(retryPaid.Succeeded);
        Assert.Equal(PurchaseStatus.Paid, retryPaid.Data!.Status);
        Assert.True((await harness.ResourceService.AuthorizeOpenAsync(book.Id, paidPdf.Id, isStaff: false, "student-1")).Allowed);
    }

    [Fact]
    public async Task AccessRules_OtherStudentsDenied_StaffAlwaysAllowed_AndAdminSalesReportsWork()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 10, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);
        var book = await SeedBookAsync(harness);
        var paidDoc = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Research Paper",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.Paid,
            priceKes: 500m)).Data!;

        // Security attribute check: PurchasesController & BooksController require authenticated users
        Assert.NotNull(typeof(PurchasesController).GetCustomAttributes(typeof(AuthorizeAttribute), true).FirstOrDefault());
        Assert.NotNull(typeof(BooksController).GetCustomAttributes(typeof(AuthorizeAttribute), true).FirstOrDefault());
        Assert.False((await harness.ResourceService.AuthorizeOpenAsync(book.Id, paidDoc.Id, isStaff: false, actingUserId: "")).Allowed);

        // student-1 buys paidDoc; student-2 does not
        var checkout = (await harness.PurchaseService.StartCheckoutAsync("student-1", book.Id, paidDoc.Id)).Data!.Purchase;
        Assert.True((await harness.PurchaseService.CompletePaymentAsync(checkout.Id, "student-1", paymentSucceeded: true)).Succeeded);

        // student-2 has no paid purchase -> denied
        var student2BooksCtrl = BuildBooksController(harness, "student-2", UserRole.Student, clock);
        var student2Attempt = await student2BooksCtrl.DownloadResource(book.Id, paidDoc.Id);
        Assert.IsType<RedirectToActionResult>(student2Attempt);
        Assert.NotNull(student2BooksCtrl.TempData["BookError"]);

        // Librarian and Admin can always download Paid resources without buying
        var libBooksCtrl = BuildBooksController(harness, "lib-1", UserRole.Librarian, clock);
        var libDownload = Assert.IsType<FileStreamResult>(await libBooksCtrl.DownloadResource(book.Id, paidDoc.Id));
        await libDownload.FileStream.DisposeAsync();

        var adminBooksCtrl = BuildBooksController(harness, "admin-1", UserRole.Admin, clock);
        var adminDownload = Assert.IsType<FileStreamResult>(await adminBooksCtrl.DownloadResource(book.Id, paidDoc.Id));
        await adminDownload.FileStream.DisposeAsync();

        // Admin reports show total sales; Librarian cannot view Sales report tab
        var dashboardAndReports = new DashboardAndReportService(
            harness.BorrowRepo,
            harness.BookRepo,
            harness.UserRepo,
            harness.FineRepo,
            clock,
            Options.Create(new FineSettings { Currency = "KES", DailyRateKes = 20m }),
            new StubCoverImageService(),
            harness.PurchaseRepo);

        var adminReportsCtrl = BuildReportsController(dashboardAndReports, "admin-1", UserRole.Admin);
        var salesView = Assert.IsType<ViewResult>(await adminReportsCtrl.Index(ReportTab.Sales));
        var salesVm = Assert.IsType<ReportsPageViewModel>(salesView.Model);
        Assert.True(salesVm.IsAdmin);
        Assert.Equal(500m, salesVm.TotalDigitalSalesKes);
        Assert.Equal(1, salesVm.TotalPaidPurchasesCount);
        Assert.Single(salesVm.SalesRows);

        var libReportsCtrl = BuildReportsController(dashboardAndReports, "lib-1", UserRole.Librarian);
        Assert.IsType<ForbidResult>(await libReportsCtrl.Index(ReportTab.Sales));
        Assert.IsType<ForbidResult>(await libReportsCtrl.ExportCsv(ReportTab.Sales));

        var csvFile = Assert.IsType<FileContentResult>(await adminReportsCtrl.ExportCsv(ReportTab.Sales));
        var csvText = Encoding.UTF8.GetString(csvFile.FileContents);
        Assert.Contains("500.00", csvText);
        Assert.Contains(checkout.Reference, csvText);
    }

    private static TestHarness CreateHarness(MutableTimeProvider clock)
    {
        var userRepo = new InMemoryUserRepository();
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var fineRepo = new InMemoryFineRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var purchaseRepo = new InMemoryPurchaseRepository();
        var storage = new InMemoryDigitalFileStorage();
        var activityLogs = new InMemoryActivityLogRepository();

        var notificationService = new NotificationService(
            notifRepo,
            borrowRepo,
            bookRepo,
            activityLogs,
            new NoOpRealtimePublisher(),
            clock,
            NullLogger<NotificationService>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton<IActivityLogRepository>(activityLogs);
        services.AddSingleton<INotificationService>(notificationService);
        services.AddScoped<IEventHandler<PaymentCompleted>, PaymentCompletedActivityLogHandler>();
        services.AddScoped<IEventHandler<PaymentCompleted>, PaymentCompletedNotificationHandler>();
        var sp = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(sp, new DomainEventTelemetry(), NullLogger<InProcessEventPublisher>.Instance);
        var paymentSettings = Options.Create(new PaymentSettings { Provider = "Fake", Currency = "KES" });

        var resourceService = new DigitalResourceService(
            bookRepo,
            resourceRepo,
            storage,
            publisher,
            NullLogger<DigitalResourceService>.Instance,
            borrowRepo,
            clock,
            purchaseRepo);

        var purchaseService = new PurchaseService(
            purchaseRepo,
            bookRepo,
            resourceRepo,
            userRepo,
            new FakePaymentProvider(),
            publisher,
            clock,
            paymentSettings,
            NullLogger<PurchaseService>.Instance);

        return new TestHarness(
            userRepo,
            bookRepo,
            borrowRepo,
            fineRepo,
            notifRepo,
            resourceRepo,
            purchaseRepo,
            activityLogs,
            resourceService,
            purchaseService);
    }

    private static async Task SeedUsersAsync(TestHarness h)
    {
        await h.UserRepo.CreateAsync(new User { Id = "student-1", FullName = "Amina Noor", Email = "amina@campus.edu", Role = UserRole.Student, IsActive = true });
        await h.UserRepo.CreateAsync(new User { Id = "student-2", FullName = "Brian Kip", Email = "brian@campus.edu", Role = UserRole.Student, IsActive = true });
        await h.UserRepo.CreateAsync(new User { Id = "lib-1", FullName = "Head Librarian", Email = "lib@library.local", Role = UserRole.Librarian, IsActive = true });
        await h.UserRepo.CreateAsync(new User { Id = "admin-1", FullName = "System Admin", Email = "admin@library.local", Role = UserRole.Admin, IsActive = true });
    }

    private static Task<Book> SeedBookAsync(TestHarness h)
    {
        return h.BookRepo.CreateAsync(new Book
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = "Algorithms & Data Structures",
            Author = "S. Dasgupta",
            Isbn = "9780000099991",
            Category = "Computer Science",
            TotalCopies = 2,
            AvailableCopies = 2
        });
    }

    private static IFormFile CreatePdfFile()
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7\n%Paid Content");
        var ms = new MemoryStream(bytes);
        return new FormFile(ms, 0, bytes.Length, "file", "workbook.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
    }

    private static BooksController BuildBooksController(TestHarness h, string userId, UserRole role, TimeProvider clock)
    {
        var bookService = new BookService(h.BookRepo, h.BorrowRepo, h.ActivityLogs, new NoOpEventPublisher(), NullLogger<BookService>.Instance);
        var controller = new BooksController(
            bookService,
            new StubCoverImageService(),
            h.ResourceService,
            timeProvider: clock,
            purchaseService: h.PurchaseService);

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

    private static PurchasesController BuildPurchasesController(TestHarness h, string userId, UserRole role)
    {
        var controller = new PurchasesController(
            h.PurchaseService,
            Options.Create(new PaymentSettings { Provider = "Fake", Currency = "KES" }));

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

    private static ReportsController BuildReportsController(IDashboardAndReportService service, string userId, UserRole role)
    {
        var controller = new ReportsController(service);
        controller.ControllerContext = new ControllerContext
        {
            HttpContext = new DefaultHttpContext
            {
                User = new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new Claim(ClaimTypes.NameIdentifier, userId),
                    new Claim(ClaimTypes.Role, role.ToString())
                ], "TestAuth"))
            }
        };
        return controller;
    }

    private sealed record TestHarness(
        InMemoryUserRepository UserRepo,
        InMemoryBookRepository BookRepo,
        InMemoryBorrowRequestRepository BorrowRepo,
        InMemoryFineRepository FineRepo,
        InMemoryNotificationRepository NotificationRepo,
        InMemoryDigitalResourceRepository ResourceRepo,
        InMemoryPurchaseRepository PurchaseRepo,
        InMemoryActivityLogRepository ActivityLogs,
        DigitalResourceService ResourceService,
        PurchaseService PurchaseService);

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public MutableTimeProvider(DateTime initialUtc) => _utcNow = new DateTimeOffset(DateTime.SpecifyKind(initialUtc, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void AdvanceMinutes(int minutes) => _utcNow = _utcNow.AddMinutes(minutes);
        public void AdvanceDays(int days) => _utcNow = _utcNow.AddDays(days);
    }

    private sealed class NoOpEventPublisher : IEventPublisher
    {
        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default) where TEvent : IDomainEvent
            => Task.CompletedTask;
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class InMemoryPurchaseRepository : IPurchaseRepository
    {
        private readonly Dictionary<string, Purchase> _items = new(StringComparer.Ordinal);
        private readonly object _gate = new();

        public Task<Purchase?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id));
        }

        public Task<Purchase?> GetByReferenceAsync(string reference, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult(_items.Values.FirstOrDefault(p => p.Reference == reference));
        }

        public Task<IReadOnlyList<Purchase>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Purchase>>(_items.Values.OrderByDescending(p => p.CreatedAtUtc).ToList());
        }

        public Task<IReadOnlyList<Purchase>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Purchase>>(_items.Values.Where(p => p.UserId == userId).OrderByDescending(p => p.CreatedAtUtc).ToList());
        }

        public Task<IReadOnlyList<Purchase>> GetPaidByUserIdAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Purchase>>(_items.Values.Where(p => p.UserId == userId && p.Status == PurchaseStatus.Paid).ToList());
        }

        public Task<bool> HasPaidPurchaseAsync(string userId, string resourceId, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult(_items.Values.Any(p => p.UserId == userId && p.ResourceId == resourceId && p.Status == PurchaseStatus.Paid));
        }

        public Task<Purchase?> GetLatestPendingAsync(string userId, string resourceId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(_items.Values
                    .Where(p => p.UserId == userId && p.ResourceId == resourceId && p.Status == PurchaseStatus.Pending)
                    .OrderByDescending(p => p.CreatedAtUtc)
                    .FirstOrDefault());
            }
        }

        public Task<Purchase> CreateAsync(Purchase purchase, CancellationToken cancellationToken = default)
        {
            lock (_gate) { _items[purchase.Id] = purchase; return Task.FromResult(purchase); }
        }

        public Task<bool> TryMarkPaidAsync(string purchaseId, string userId, DateTime completedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(purchaseId, out var p) || p.UserId != userId || p.Status != PurchaseStatus.Pending)
                {
                    return Task.FromResult(false);
                }
                if (_items.Values.Any(other => other.Id != p.Id && other.UserId == p.UserId && other.ResourceId == p.ResourceId && other.Status == PurchaseStatus.Paid))
                {
                    return Task.FromResult(false);
                }
                p.Status = PurchaseStatus.Paid;
                p.FailureReason = null;
                p.CompletedAtUtc = completedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryMarkFailedAsync(string purchaseId, string userId, string? failureReason, DateTime completedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(purchaseId, out var p) || p.UserId != userId || p.Status != PurchaseStatus.Pending)
                {
                    return Task.FromResult(false);
                }
                p.Status = PurchaseStatus.Failed;
                p.FailureReason = failureReason;
                p.CompletedAtUtc = completedAtUtc;
                return Task.FromResult(true);
            }
        }
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _users = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_users.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string normalizedEmail, CancellationToken cancellationToken = default) => Task.FromResult(_users.Values.FirstOrDefault(u => u.Email == normalizedEmail));
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_users.Values.ToList());
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_users.Values.Where(u => u.Role == role).ToList());
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_users.Values.ToList());
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _users[user.Id] = user; return Task.FromResult(user); }
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) { _users[user.Id] = user; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_users.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_users.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(b => b.Isbn == isbn));
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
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

    private sealed class InMemoryFineRepository : IFineRepository
    {
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(fine);
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        private readonly List<Notification> _items = [];
        private readonly object _gate = new();
        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.FirstOrDefault(n => n.Id == id));
        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
        {
            lock (_gate) return Task.FromResult<IReadOnlyList<Notification>>(_items.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).Take(limit).ToList());
        }
        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count(n => n.UserId == userId && !n.IsRead));
        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default) { lock (_gate) _items.Add(notification); return Task.FromResult(notification); }
        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!string.IsNullOrEmpty(notification.DeduplicationKey) && _items.Any(n => n.DeduplicationKey == notification.DeduplicationKey))
                {
                    return Task.FromResult<Notification?>(null);
                }
                _items.Add(notification);
                return Task.FromResult<Notification?>(notification);
            }
        }
        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(0L);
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
        private readonly object _gate = new();
        public List<ActivityLog> All { get; } = [];
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(All.FirstOrDefault(l => l.Id == id));
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>(All.TakeLast(limit).ToList());
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<ActivityLog>(All, All.Count, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { lock (_gate) All.Add(log); return Task.FromResult(log); }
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
