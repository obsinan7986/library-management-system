using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Data;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Hubs;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;

namespace LibraryManagementSystem.Tests;

public class Part12SecurityAndIntegrationTests
{
    [Fact]
    public void FineIndex_DefinesUniqueIndexOnBorrowRequestId()
    {
        var indexes = MongoDbIndexInitializer.BuildFineIndexes();
        var borrowReqIndex = indexes.FirstOrDefault(i => i.Options?.Name == "ux_fines_borrow_request");

        Assert.NotNull(borrowReqIndex);
        Assert.True(borrowReqIndex.Options?.Unique);
    }

    [Fact]
    public async Task SecurityAudit_ControllersHubRateLimitsAndDevHelper_AreEnforced()
    {
        // Hub requires authentication
        Assert.NotNull(typeof(NotificationHub).GetCustomAttributes(typeof(AuthorizeAttribute), true).FirstOrDefault());

        // Role protections on sensitive controllers
        AssertRole<ActivityLogsController>(nameof(UserRole.Admin));
        AssertRole<UsersController>(nameof(UserRole.Admin));
        AssertRole<AssistantController>(nameof(UserRole.Student));
        AssertRole<ReportsController>($"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}");
        AssertRole<FinesController>($"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}");

        var waiveAttr = typeof(FinesController).GetMethod(nameof(FinesController.Waive))!
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .OfType<AuthorizeAttribute>()
            .FirstOrDefault();
        Assert.NotNull(waiveAttr);
        Assert.Equal(nameof(UserRole.Admin), waiveAttr.Roles);

        // Login and Register POST have auth-post rate limiting + anti-forgery
        var loginPost = typeof(AccountController).GetMethods()
            .Single(m => m.Name == nameof(AccountController.Login) && m.GetCustomAttributes(typeof(HttpPostAttribute), true).Any());
        Assert.Equal("auth-post", loginPost.GetCustomAttributes(typeof(EnableRateLimitingAttribute), true).OfType<EnableRateLimitingAttribute>().Single().PolicyName);
        Assert.NotEmpty(loginPost.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), true));

        var registerPost = typeof(AccountController).GetMethods()
            .Single(m => m.Name == nameof(AccountController.Register) && m.GetCustomAttributes(typeof(HttpPostAttribute), true).Any());
        Assert.Equal("auth-post", registerPost.GetCustomAttributes(typeof(EnableRateLimitingAttribute), true).OfType<EnableRateLimitingAttribute>().Single().PolicyName);
        Assert.NotEmpty(registerPost.GetCustomAttributes(typeof(ValidateAntiForgeryTokenAttribute), true));

        // SimulateOverdue must return 404 NotFound outside Development
        using var provider = BuildServiceProvider(new MutableTimeProvider(DateTime.UtcNow));
        var borrowingsController = new BorrowingsController(
            provider.GetRequiredService<IBorrowService>(),
            provider.GetRequiredService<IReturnAndFineService>(),
            new FakeWebHostEnvironment("Production"));

        var result = await borrowingsController.SimulateOverdue(ObjectId.GenerateNewId().ToString());
        Assert.IsType<NotFoundResult>(result);
    }

    [Fact]
    public async Task IdorChecks_UsersCannotCancelOrModifyAnotherUsersRecords()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        using var provider = BuildServiceProvider(clock);

        var auth = provider.GetRequiredService<IAuthService>();
        var userMgmt = provider.GetRequiredService<IUserManagementService>();
        var bookSvc = provider.GetRequiredService<IBookService>();
        var borrowSvc = provider.GetRequiredService<IBorrowService>();
        var notifSvc = provider.GetRequiredService<INotificationService>();
        var dashboardSvc = provider.GetRequiredService<IDashboardAndReportService>();

        var studentA = (await auth.RegisterStudentAsync("Student A", "studenta@uni.ac.ke", "CS", "StrongPass1!")).Data!;
        var studentB = (await auth.RegisterStudentAsync("Student B", "studentb@uni.ac.ke", "CS", "StrongPass1!")).Data!;
        var librarian = (await userMgmt.CreateLibrarianAsync("Lib One", "lib@uni.ac.ke", "Library", "StrongPass1!", "admin-1")).Data!;

        var book = (await bookSvc.CreateBookAsync(
            new BookUpsertInput("Domain Modeling", "Scott Wlaschin", "978-1680502541", "Software", "Book", 2018, "A1", 2),
            librarian.Id)).Data!;

        var request = (await borrowSvc.RequestBorrowAsync(studentA.Id, book.Id)).Data!;

        // Student B cannot cancel Student A's request
        var cancelAttempt = await borrowSvc.CancelRequestAsync(request.Id, studentB.Id);
        Assert.False(cancelAttempt.Succeeded);

        // Student B cannot mark or open Student A's notification
        var aNotifs = await notifSvc.GetForUserAsync(studentA.Id);
        Assert.NotEmpty(aNotifs);
        Assert.False(await notifSvc.MarkAsReadAsync(aNotifs[0].Id, studentB.Id));
        Assert.Null(await notifSvc.OpenAndMarkReadAsync(aNotifs[0].Id, studentB.Id));

        // Student B cannot view Student A's borrowing history
        var historyB = await dashboardSvc.GetBorrowingHistoryAsync(studentB.Id, isStaff: false, null, null, null, null);
        Assert.Equal(0, historyB.Results.TotalCount);
    }

    [Fact]
    public async Task FullFlowIntegration_RegisterRequestApproveOverdueReturnFinePayment_WorksEndToEnd()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        using var provider = BuildServiceProvider(clock);

        var connString = Environment.GetEnvironmentVariable("LMS_TEST_MONGODB_CONNECTION_STRING");
        if (!string.IsNullOrWhiteSpace(connString))
        {
            await RunFullFlowAgainstSeparateTestMongoDatabaseAsync(connString, clock);
            return;
        }

        await ExecuteFullFlowAsync(provider, clock);
    }

    private static async Task RunFullFlowAgainstSeparateTestMongoDatabaseAsync(string connectionString, MutableTimeProvider clock)
    {
        var testDbName = $"library_db_test_{Guid.NewGuid():N}";
        Assert.False(string.Equals(testDbName, "library_db", StringComparison.OrdinalIgnoreCase));

        var mongoClient = new MongoClient(connectionString);
        try
        {
            using var provider = BuildServiceProvider(clock, mongoClient, testDbName);
            await provider.GetRequiredService<MongoDbIndexInitializer>().EnsureIndexesAsync();
            await ExecuteFullFlowAsync(provider, clock);
        }
        finally
        {
            await mongoClient.DropDatabaseAsync(testDbName);
        }
    }

    private static async Task ExecuteFullFlowAsync(ServiceProvider provider, MutableTimeProvider clock)
    {
        var auth = provider.GetRequiredService<IAuthService>();
        var userMgmt = provider.GetRequiredService<IUserManagementService>();
        var bookSvc = provider.GetRequiredService<IBookService>();
        var borrowSvc = provider.GetRequiredService<IBorrowService>();
        var returnFineSvc = provider.GetRequiredService<IReturnAndFineService>();
        var notifSvc = provider.GetRequiredService<INotificationService>();
        var fineRepo = provider.GetRequiredService<IFineRepository>();

        // 1. Register student and verify sign-in
        var regResult = await auth.RegisterStudentAsync("Zara Mwangi", "zara@uni.ac.ke", "Engineering", "SecurePass123!");
        Assert.True(regResult.Succeeded);
        var student = regResult.Data!;
        Assert.Equal(UserRole.Student, student.Role);
        Assert.NotEqual("SecurePass123!", student.PasswordHash);

        var loginResult = await auth.AuthenticateAsync("zara@uni.ac.ke", "SecurePass123!", clock.GetUtcNow().UtcDateTime);
        Assert.True(loginResult.Succeeded);

        // Create librarian and 1-copy book
        var libResult = await userMgmt.CreateLibrarianAsync("Grace Wanjiku", "grace@uni.ac.ke", "Circulation", "SecurePass123!", ObjectId.GenerateNewId().ToString());
        Assert.True(libResult.Succeeded);
        var librarian = libResult.Data!;

        var book1Result = await bookSvc.CreateBookAsync(
            new BookUpsertInput("Distributed Systems", "Tanenbaum", "978-0132143011", "Systems", "Core text", 2023, "CS-01", 1),
            librarian.Id);
        Assert.True(book1Result.Succeeded);
        var book1 = book1Result.Data!;

        var book2 = (await bookSvc.CreateBookAsync(
            new BookUpsertInput("Operating Systems", "Arpaci-Dusseau", "978-1985086593", "Systems", "OSTEP", 2020, "CS-02", 2),
            librarian.Id)).Data!;

        // 2. Request
        var reqResult = await borrowSvc.RequestBorrowAsync(student.Id, book1.Id);
        Assert.True(reqResult.Succeeded);
        var borrowReq = reqResult.Data!;

        // Verify librarian was notified of new borrow request
        var libNotifs = await notifSvc.GetForUserAsync(librarian.Id);
        Assert.Contains(libNotifs, n => n.LinkUrl == "/Borrowings/Pending"
            && n.DeduplicationKey is not null
            && n.DeduplicationKey.StartsWith("BookRequested:", StringComparison.Ordinal));

        // 3. Approve (last-copy atomic decrement)
        var approveResult = await borrowSvc.ApproveRequestAsync(borrowReq.Id, librarian.Id);
        Assert.True(approveResult.Succeeded);
        Assert.Equal(0, (await bookSvc.GetByIdAsync(book1.Id))!.AvailableCopies);

        // 4. Overdue after 17 days (due at +14 days => 3 days late)
        clock.Advance(TimeSpan.FromDays(17));
        var overdueProcessed = await returnFineSvc.ProcessOverdueLoansAsync();
        Assert.Equal(1, overdueProcessed);

        // Second overdue scan must not emit duplicate BookOverdue notifications
        Assert.Equal(0, await returnFineSvc.ProcessOverdueLoansAsync());

        // Overdue student cannot place a new borrow request
        var blockedWhileOverdue = await borrowSvc.RequestBorrowAsync(student.Id, book2.Id);
        Assert.False(blockedWhileOverdue.Succeeded);

        // 5. Return & Fine creation (3 * KES 20 = KES 60)
        var returnResult = await returnFineSvc.ReturnBookAsync(borrowReq.Id, librarian.Id);
        Assert.True(returnResult.Succeeded);
        Assert.Equal(3, returnResult.Data!.DaysLateEat);
        Assert.NotNull(returnResult.Data.CreatedFine);
        Assert.Equal(60m, returnResult.Data.CreatedFine!.Amount);
        Assert.Equal(1, (await bookSvc.GetByIdAsync(book1.Id))!.AvailableCopies);

        // Double return must fail cleanly without creating another fine or incrementing copies > TotalCopies
        var doubleReturn = await returnFineSvc.ReturnBookAsync(borrowReq.Id, librarian.Id);
        Assert.False(doubleReturn.Succeeded);
        Assert.Equal(1, (await bookSvc.GetByIdAsync(book1.Id))!.AvailableCopies);
        Assert.Single(await fineRepo.GetByUserIdAsync(student.Id));

        // Unpaid fine still blocks new borrow requests
        var blockedByFine = await borrowSvc.RequestBorrowAsync(student.Id, book2.Id);
        Assert.False(blockedByFine.Succeeded);

        // 6. Payment settles the fine and unblocks borrowing
        var payResult = await returnFineSvc.MarkFinePaidAsync(returnResult.Data.CreatedFine.Id, librarian.Id);
        Assert.True(payResult.Succeeded);
        Assert.True((await fineRepo.GetByIdAsync(returnResult.Data.CreatedFine.Id))!.IsPaid);
        Assert.False(await fineRepo.HasUnpaidByUserAsync(student.Id));

        var unblockedBorrow = await borrowSvc.RequestBorrowAsync(student.Id, book2.Id);
        Assert.True(unblockedBorrow.Succeeded);
    }

    private static void AssertRole<TController>(string expectedRoles)
    {
        var attr = typeof(TController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), true)
            .OfType<AuthorizeAttribute>()
            .FirstOrDefault();

        Assert.NotNull(attr);
        Assert.Equal(expectedRoles, attr.Roles);
    }

    private static ServiceProvider BuildServiceProvider(
        MutableTimeProvider clock,
        IMongoClient? mongoClient = null,
        string? testDatabaseName = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<TimeProvider>(clock);
        services.AddSingleton(Options.Create(new FineSettings { DailyRateKes = 20m, Currency = "KES" }));
        services.AddScoped<IPasswordHasher<User>, PasswordHasher<User>>();
        services.AddSingleton<DomainEventTelemetry>();
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddSingleton<INotificationRealtimePublisher, NoOpRealtimePublisher>();

        if (mongoClient is not null && !string.IsNullOrWhiteSpace(testDatabaseName))
        {
            services.AddSingleton(mongoClient);
            services.AddSingleton(Options.Create(new MongoDbSettings { ConnectionString = "mongodb://test", DatabaseName = testDatabaseName }));
            services.AddSingleton<MongoDbContext>();
            services.AddSingleton<MongoDbIndexInitializer>();
            services.AddScoped<IUserRepository, UserRepository>();
            services.AddScoped<IBookRepository, BookRepository>();
            services.AddScoped<IBorrowRequestRepository, BorrowRequestRepository>();
            services.AddScoped<IFineRepository, FineRepository>();
            services.AddScoped<INotificationRepository, NotificationRepository>();
            services.AddScoped<IActivityLogRepository, ActivityLogRepository>();
        }
        else
        {
            services.AddSingleton<IUserRepository, InMemoryUserRepository>();
            services.AddSingleton<IBookRepository, InMemoryBookRepository>();
            services.AddSingleton<IBorrowRequestRepository, InMemoryBorrowRequestRepository>();
            services.AddSingleton<IFineRepository, InMemoryFineRepository>();
            services.AddSingleton<INotificationRepository, InMemoryNotificationRepository>();
            services.AddSingleton<IActivityLogRepository, InMemoryActivityLogRepository>();
        }

        services.AddScoped<IAuthService, AuthService>();
        services.AddScoped<IUserManagementService, UserManagementService>();
        services.AddScoped<IBookService, BookService>();
        services.AddScoped<IBorrowService, BorrowService>();
        services.AddScoped<IReturnAndFineService, ReturnAndFineService>();
        services.AddScoped<INotificationService, NotificationService>();
        services.AddScoped<IDashboardAndReportService, DashboardAndReportService>();

        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredActivityLogHandler>();
        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredWelcomeNotificationHandler>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedStaffNotificationHandler>();
        services.AddScoped<IEventHandler<BookRequested>, BookRequestedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookRequested>, BookRequestedLibrarianNotificationHandler>();
        services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedActivityLogHandler>();
        services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedNotificationHandler>();
        services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedActivityLogHandler>();
        services.AddScoped<IEventHandler<RequestRejected>, RequestRejectedNotificationHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedNotificationHandler>();
        services.AddScoped<IEventHandler<BookOverdue>, BookOverdueActivityLogHandler>();
        services.AddScoped<IEventHandler<BookOverdue>, BookOverdueNotificationHandler>();
        services.AddScoped<IEventHandler<FineCreated>, FineCreatedActivityLogHandler>();
        services.AddScoped<IEventHandler<FineCreated>, FineCreatedNotificationHandler>();

        return services.BuildServiceProvider();
    }

    private sealed class MutableTimeProvider(DateTime initialUtc) : TimeProvider
    {
        private DateTimeOffset _now = new(DateTime.SpecifyKind(initialUtc, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class FakeWebHostEnvironment(string environmentName) : IWebHostEnvironment
    {
        public string EnvironmentName { get; set; } = environmentName;
        public string ApplicationName { get; set; } = "LibraryManagementSystem.Web";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _items = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(u => u.Email == User.NormalizeEmail(email)));
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_items.Values.ToList());
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_items.Values.Where(u => u.Role == role).ToList());
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(user); }
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) { _items[user.Id] = user; return Task.FromResult(true); }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id)); }
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.FirstOrDefault(b => b.Isbn == isbn)); }
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList()); }
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, page, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { lock (_gate) { _items[book.Id] = book; return Task.FromResult(book); } }
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) { lock (_gate) { _items[book.Id] = book; return Task.FromResult(true); } }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.IsArchived || b.AvailableCopies <= 0) return Task.FromResult(false);
                b.AvailableCopies--;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies >= b.TotalCopies) return Task.FromResult(false);
                b.AvailableCopies++;
                return Task.FromResult(true);
            }
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Remove(id)); }
        public Task<long> CountAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult((long)_items.Count); }
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.GetValueOrDefault(id)); }
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.UserId == userId).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.BookId == bookId).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == status).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) { var c = asOfUtc ?? DateTime.UtcNow; lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.IsOverdueAt(c)).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.IsOverdueAt(asOfUtc) && r.OverdueNotifiedAtUtc is null).ToList()); }
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == BorrowRequestStatus.Approved && r.DueDateUtc > nowUtc && r.DueDateUtc <= dueBeforeUtc && r.DueSoonNotifiedAtUtc is null).ToList()); }
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.BookId == bookId && r.Status == BorrowRequestStatus.Approved)); }
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult((long)_items.Values.Count(r => r.UserId == userId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved)); }
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.BookId == bookId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved)); }
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.IsOverdueAt(asOfUtc))); }
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { lock (_gate) { _items[request.Id] = request; return Task.FromResult(request); } }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { lock (_gate) { _items[request.Id] = request; return Task.FromResult(true); } }
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Approved; r.BorrowDateUtc = borrowDateUtc; r.DueDateUtc = dueDateUtc; r.ReviewedByUserId = reviewerUserId; r.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Rejected; r.RejectionReason = reason; r.ReviewedByUserId = reviewerUserId; r.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.UserId != studentUserId || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Cancelled; r.CancelledAtUtc = cancelledAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Returned; r.ReturnDateUtc = returnDateUtc; r.ReturnedByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved || r.OverdueNotifiedAtUtc.HasValue) return Task.FromResult(false);
                r.OverdueNotifiedAtUtc = notifiedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved || r.DueSoonNotifiedAtUtc.HasValue) return Task.FromResult(false);
                r.DueSoonNotifiedAtUtc = notifiedAtUtc;
                return Task.FromResult(true);
            }
        }
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) { lock (_gate) return Task.FromResult(_items.Remove(id)); }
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
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(fineId, out var f) || f.IsSettled) return Task.FromResult(false);
            f.IsPaid = true; f.PaidByUserId = librarianUserId; f.PaidAtUtc = paidAtUtc;
            return Task.FromResult(true);
        }
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        private readonly Dictionary<string, Notification> _items = new(StringComparer.Ordinal);
        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Notification>>(_items.Values.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).Take(limit).ToList());
        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)_items.Values.Count(n => n.UserId == userId && !n.IsRead));
        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default) { _items[notification.Id] = notification; return Task.FromResult(notification); }
        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey)
                && _items.Values.Any(n => n.UserId == notification.UserId && n.DeduplicationKey == notification.DeduplicationKey))
            {
                return Task.FromResult<Notification?>(null);
            }
            _items[notification.Id] = notification;
            return Task.FromResult<Notification?>(notification);
        }
        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(id, out var n) || n.UserId != userId || n.IsRead) return Task.FromResult(false);
            n.IsRead = true; n.ReadAtUtc = readAtUtc;
            return Task.FromResult(true);
        }
        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(0L);
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        private readonly List<ActivityLog> _items = [];
        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.FirstOrDefault(l => l.Id == id));
        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>(_items.Take(limit).ToList());
        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<ActivityLog>(_items, _items.Count, page, pageSize));
        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>(_items.Where(l => l.ActorUserId == actorUserId).ToList());
        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ActivityLog>>([]);
        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default) { _items.Add(log); return Task.FromResult(log); }
    }
}
