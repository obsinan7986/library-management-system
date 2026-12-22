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

public class Part20StudentReturnFlowTests
{
    [Fact]
    public async Task DigitalLoan_StudentReturn_CompletesInstantly_EndsAccess_AndNotifiesBoth()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);

        var book = await SeedBookAsync(harness, totalCopies: 0, availableCopies: 0);
        var pdfRes = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Digital Textbook",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;

        var reqResult = await harness.BorrowService.RequestBorrowAsync("student-1", book.Id);
        Assert.True(reqResult.Succeeded);
        Assert.True(reqResult.Data!.IsDigitalLoan);

        var approveResult = await harness.BorrowService.ApproveRequestAsync(reqResult.Data.Id, "lib-1");
        Assert.True(approveResult.Succeeded);
        Assert.Equal(0, book.AvailableCopies);

        // Before return: student has BorrowToRead access and sees the loan on My Books
        var beforeOpen = await harness.ResourceService.AuthorizeOpenAsync(book.Id, pdfRes.Id, isStaff: false, "student-1");
        Assert.True(beforeOpen.Allowed);

        var studentController = BuildBorrowingsController(harness, "student-1", UserRole.Student, clock);
        var myBooksBefore = Assert.IsType<ViewResult>(await studentController.MyBooks());
        var myBooksBeforeVm = Assert.IsType<MyBooksViewModel>(myBooksBefore.Model);
        Assert.Single(myBooksBeforeVm.Items);
        Assert.True(myBooksBeforeVm.Items[0].CanRequestReturn);
        Assert.True(myBooksBeforeVm.Items[0].IsDigitalLoan);

        // Student clicks Return -> instant Returned for digital loan
        clock.AdvanceDays(2);
        var returnOutcome = await harness.ReturnAndFineService.RequestStudentReturnAsync(reqResult.Data.Id, "student-1");
        Assert.True(returnOutcome.Succeeded);
        Assert.True(returnOutcome.Data!.ReturnedImmediately);
        Assert.Null(returnOutcome.Data.CreatedFine);
        Assert.Equal(BorrowRequestStatus.Returned, returnOutcome.Data.BorrowRequest.Status);
        Assert.NotNull(returnOutcome.Data.BorrowRequest.ReturnDateUtc);
        Assert.Equal(0, book.AvailableCopies);
        Assert.Equal(0, book.TotalCopies);

        // BorrowToRead access ends immediately and returned book disappears from My Books
        var afterOpen = await harness.ResourceService.AuthorizeOpenAsync(book.Id, pdfRes.Id, isStaff: false, "student-1");
        Assert.False(afterOpen.Allowed);
        Assert.True(afterOpen.IsAccessEnded);

        var myBooksAfter = Assert.IsType<ViewResult>(await studentController.MyBooks());
        var myBooksAfterVm = Assert.IsType<MyBooksViewModel>(myBooksAfter.Model);
        Assert.Empty(myBooksAfterVm.Items);

        // BookReturned emitted (not ReturnRequested), notifying BOTH student and active librarian
        Assert.DoesNotContain(harness.ActivityLogs.All, a => a.Action == nameof(ReturnRequested));
        Assert.Contains(harness.ActivityLogs.All, a => a.Action == nameof(BookReturned));

        var studentNotifs = await harness.NotificationRepo.GetByUserIdAsync("student-1");
        var libNotifs = await harness.NotificationRepo.GetByUserIdAsync("lib-1");
        Assert.Contains(studentNotifs, n => n.Title == "Book Return Confirmed");
        Assert.Contains(libNotifs, n => n.Title == "Book Return Completed");
    }

    [Fact]
    public async Task PhysicalLoan_RequestCancelAndLibrarianConfirm_HandlesCopiesReservationQueueAndNotifications()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);

        var book = await SeedBookAsync(harness, totalCopies: 1, availableCopies: 1);
        var pdfRes = (await harness.ResourceService.AddFileAsync(
            book.Id,
            "Companion Guide",
            CreatePdfFile(),
            rightsConfirmed: true,
            actingUserId: "lib-1",
            DigitalResourceAccessType.BorrowToRead)).Data!;

        var req = (await harness.BorrowService.RequestBorrowAsync("student-1", book.Id)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(req.Id, "lib-1")).Succeeded);
        Assert.Equal(0, book.AvailableCopies);

        // Student presses Return -> ReturnRequested, copies do NOT go up yet, reservation queue NOT allocated yet
        clock.AdvanceDays(2);
        var requestReturnResult = await harness.ReturnAndFineService.RequestStudentReturnAsync(req.Id, "student-1");
        Assert.True(requestReturnResult.Succeeded);
        Assert.False(requestReturnResult.Data!.ReturnedImmediately);
        Assert.Equal(BorrowRequestStatus.ReturnRequested, requestReturnResult.Data.BorrowRequest.Status);
        Assert.Equal(0, book.AvailableCopies);
        Assert.Equal(0, harness.ReservationSpy.AllocateCalls);
        Assert.Contains(harness.ActivityLogs.All, l => l.Action == nameof(ReturnRequested));
        Assert.DoesNotContain(harness.ActivityLogs.All, l => l.Action == nameof(BookReturned));

        // Both student and librarian notified of ReturnRequested
        Assert.Contains(await harness.NotificationRepo.GetByUserIdAsync("student-1"), n => n.Title == "Return Request Submitted");
        Assert.Contains(await harness.NotificationRepo.GetByUserIdAsync("lib-1"), n => n.Title == "Book Return Requested");

        // Digital companion access paused while return requested
        var accessWhilePendingReturn = await harness.ResourceService.AuthorizeOpenAsync(book.Id, pdfRes.Id, isStaff: false, "student-1");
        Assert.False(accessWhilePendingReturn.Allowed);

        // Librarian sees it on ReturnRequests page
        var libController = BuildBorrowingsController(harness, "lib-1", UserRole.Librarian, clock);
        var returnRequestsView = Assert.IsType<ViewResult>(await libController.ReturnRequests());
        var returnRequestsVm = Assert.IsType<ReturnRequestsViewModel>(returnRequestsView.Model);
        Assert.Single(returnRequestsVm.Items);
        Assert.Equal(BorrowStatus.ReturnRequested, returnRequestsVm.Items[0].DisplayStatus);

        // Student cancels the pending return request -> back to Approved, access restored
        clock.AdvanceHours(2);
        var cancelResult = await harness.ReturnAndFineService.CancelStudentReturnRequestAsync(req.Id, "student-1");
        Assert.True(cancelResult.Succeeded);
        var reloadedAfterCancel = (await harness.BorrowRepo.GetByIdAsync(req.Id))!;
        Assert.Equal(BorrowRequestStatus.Approved, reloadedAfterCancel.Status);
        Assert.Null(reloadedAfterCancel.ReturnRequestedAtUtc);
        Assert.True((await harness.ResourceService.AuthorizeOpenAsync(book.Id, pdfRes.Id, isStaff: false, "student-1")).Allowed);

        // Student submits return request again, then librarian confirms physical receipt
        clock.AdvanceHours(4);
        Assert.True((await harness.ReturnAndFineService.RequestStudentReturnAsync(req.Id, "student-1")).Succeeded);

        clock.AdvanceHours(3);
        var confirmResult = await harness.ReturnAndFineService.ConfirmReturnRequestAsync(req.Id, "lib-1");
        Assert.True(confirmResult.Succeeded);
        Assert.Equal(BorrowRequestStatus.Returned, confirmResult.Data!.BorrowRequest.Status);
        Assert.Equal(1, book.AvailableCopies);
        Assert.Equal(1, harness.ReservationSpy.AllocateCalls);
        Assert.Contains(harness.ActivityLogs.All, l => l.Action == nameof(BookReturned));

        // After confirmation, student can no longer cancel the return request
        var lateCancel = await harness.ReturnAndFineService.CancelStudentReturnRequestAsync(req.Id, "student-1");
        Assert.False(lateCancel.Succeeded);

        // Both student and active librarian notified of BookReturned
        Assert.Contains(await harness.NotificationRepo.GetByUserIdAsync("student-1"), n => n.Title == "Book Return Confirmed");
        Assert.Contains(await harness.NotificationRepo.GetByUserIdAsync("lib-1"), n => n.Title == "Book Return Completed");
    }

    [Fact]
    public async Task PhysicalReturn_FineUsesStudentReturnPressDate_NotLibrarianConfirmationDate()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);

        // Case A: Late loan — due Dec 15, student presses Return on Dec 17 (2 days late EAT = KES 40),
        // librarian confirms 5 days later on Dec 22 (would be 7 days / KES 140 if calculated wrong).
        var bookLate = await SeedBookAsync(harness, totalCopies: 2, availableCopies: 2, isbn: "9780000000101");
        var lateReq = (await harness.BorrowService.RequestBorrowAsync("student-1", bookLate.Id)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(lateReq.Id, "lib-1")).Succeeded);

        // Jump to Dec 17 (DueDateUtc is Dec 15 -> 2 days late in EAT)
        clock.AdvanceDays(16);
        var studentReturn = await harness.ReturnAndFineService.RequestStudentReturnAsync(lateReq.Id, "student-1");
        Assert.True(studentReturn.Succeeded);

        // Librarian confirms receipt 5 days later on Dec 22
        clock.AdvanceDays(5);
        var confirmLate = await harness.ReturnAndFineService.ConfirmReturnRequestAsync(lateReq.Id, "lib-1");
        Assert.True(confirmLate.Succeeded);
        Assert.Equal(2, confirmLate.Data!.DaysLateEat);
        Assert.NotNull(confirmLate.Data.CreatedFine);
        Assert.Equal(40m, confirmLate.Data.CreatedFine!.Amount);

        // Case B: On-time loan (using student-2, who has no unpaid fine) — student presses Return before due date, librarian confirms after due date -> 0 fine.
        var bookOnTime = await SeedBookAsync(harness, totalCopies: 2, availableCopies: 2, isbn: "9780000000102");
        var onTimeReq = (await harness.BorrowService.RequestBorrowAsync("student-2", bookOnTime.Id)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(onTimeReq.Id, "lib-1")).Succeeded);

        clock.AdvanceDays(10); // Day 10 of 14 -> on time
        Assert.True((await harness.ReturnAndFineService.RequestStudentReturnAsync(onTimeReq.Id, "student-2")).Succeeded);

        clock.AdvanceDays(10); // Past due date when librarian confirms
        var confirmOnTime = await harness.ReturnAndFineService.ConfirmReturnRequestAsync(onTimeReq.Id, "lib-1");
        Assert.True(confirmOnTime.Succeeded);
        Assert.Equal(0, confirmOnTime.Data!.DaysLateEat);
        Assert.Null(confirmOnTime.Data.CreatedFine);
    }

    [Fact]
    public async Task DoubleReturn_ConcurrentClicksAndCrossStudentAttempts_PreventedAtomically()
    {
        var clock = new MutableTimeProvider(new DateTime(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc));
        var harness = CreateHarness(clock);
        await SeedUsersAsync(harness);

        // 1. Digital loan concurrent double-click
        var digitalBook = await SeedBookAsync(harness, totalCopies: 0, availableCopies: 0, isbn: "9780000000201");
        await harness.ResourceService.AddFileAsync(
            digitalBook.Id, "Ebook", CreatePdfFile(), true, "lib-1", DigitalResourceAccessType.BorrowToRead);
        var dReq = (await harness.BorrowService.RequestBorrowAsync("student-1", digitalBook.Id)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(dReq.Id, "lib-1")).Succeeded);

        clock.AdvanceDays(16); // 2 days late so a fine would be created at most once
        var digitalAttempts = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => harness.ReturnAndFineService.RequestStudentReturnAsync(dReq.Id, "student-1")));
        Assert.Equal(1, digitalAttempts.Count(r => r.Succeeded));
        Assert.Equal(5, digitalAttempts.Count(r => !r.Succeeded));
        Assert.Single(await harness.FineRepo.GetByUserIdAsync("student-1"));
        Assert.Equal(1, harness.ActivityLogs.All.Count(l => l.Action == nameof(BookReturned) && l.EntityId == dReq.Id));

        // 2. Physical loan concurrent return request & cross-student rejection (using student-2 cleanly)
        var physicalBook = await SeedBookAsync(harness, totalCopies: 1, availableCopies: 1, isbn: "9780000000202");
        var pReq = (await harness.BorrowService.RequestBorrowAsync("student-2", physicalBook.Id)).Data!;
        Assert.True((await harness.BorrowService.ApproveRequestAsync(pReq.Id, "lib-1")).Succeeded);

        var unauthorizedStudentReturn = await harness.ReturnAndFineService.RequestStudentReturnAsync(pReq.Id, "student-1");
        Assert.False(unauthorizedStudentReturn.Succeeded);

        var requestClicks = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => harness.ReturnAndFineService.RequestStudentReturnAsync(pReq.Id, "student-2")));
        Assert.Equal(1, requestClicks.Count(r => r.Succeeded));
        Assert.Equal(1, harness.ActivityLogs.All.Count(l => l.Action == nameof(ReturnRequested) && l.EntityId == pReq.Id));

        var unauthorizedCancel = await harness.ReturnAndFineService.CancelStudentReturnRequestAsync(pReq.Id, "student-1");
        Assert.False(unauthorizedCancel.Succeeded);

        // 3. Librarian concurrent double confirmation
        var confirmClicks = await Task.WhenAll(
            Enumerable.Range(0, 6).Select(_ => harness.ReturnAndFineService.ConfirmReturnRequestAsync(pReq.Id, "lib-1")));
        Assert.Equal(1, confirmClicks.Count(r => r.Succeeded));
        Assert.Equal(1, physicalBook.AvailableCopies);
        Assert.Equal(1, harness.ActivityLogs.All.Count(l => l.Action == nameof(BookReturned) && l.EntityId == pReq.Id));
    }

    private static TestHarness CreateHarness(MutableTimeProvider clock)
    {
        var userRepo = new InMemoryUserRepository();
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var fineRepo = new InMemoryFineRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var resourceRepo = new InMemoryDigitalResourceRepository();
        var storage = new InMemoryDigitalFileStorage();
        var activityLogs = new InMemoryActivityLogRepository();
        var reservationSpy = new SpyReservationService(bookRepo);
        var fineSettings = Options.Create(new FineSettings { Currency = "KES", DailyRateKes = 20m });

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
        services.AddSingleton<IUserRepository>(userRepo);
        services.AddSingleton<INotificationService>(notificationService);
        services.AddScoped<IEventHandler<ReturnRequested>, ReturnRequestedActivityLogHandler>();
        services.AddScoped<IEventHandler<ReturnRequested>, ReturnRequestedNotificationHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookReturned>, BookReturnedNotificationHandler>();
        services.AddScoped<IEventHandler<FineCreated>, FineCreatedActivityLogHandler>();
        services.AddScoped<IEventHandler<FineCreated>, FineCreatedNotificationHandler>();
        services.AddScoped<IEventHandler<BookRequested>, BookRequestedActivityLogHandler>();
        services.AddScoped<IEventHandler<RequestApproved>, RequestApprovedActivityLogHandler>();
        var sp = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(sp, new DomainEventTelemetry(), NullLogger<InProcessEventPublisher>.Instance);

        var borrowService = new BorrowService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            activityLogs,
            publisher,
            NullLogger<BorrowService>.Instance,
            clock,
            fineSettings,
            reservationService: reservationSpy,
            digitalResourceRepository: resourceRepo);

        var returnAndFineService = new ReturnAndFineService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            activityLogs,
            publisher,
            clock,
            fineSettings,
            NullLogger<ReturnAndFineService>.Instance,
            reservationService: reservationSpy);

        var resourceService = new DigitalResourceService(
            bookRepo,
            resourceRepo,
            storage,
            publisher,
            NullLogger<DigitalResourceService>.Instance,
            borrowRepo,
            clock);

        return new TestHarness(
            userRepo,
            bookRepo,
            borrowRepo,
            fineRepo,
            notifRepo,
            activityLogs,
            reservationSpy,
            borrowService,
            returnAndFineService,
            resourceService);
    }

    private static async Task SeedUsersAsync(TestHarness h)
    {
        await h.UserRepo.CreateAsync(new User { Id = "student-1", FullName = "Amina Noor", Email = "amina@campus.edu", Role = UserRole.Student, IsActive = true });
        await h.UserRepo.CreateAsync(new User { Id = "student-2", FullName = "Brian Otieno", Email = "brian@campus.edu", Role = UserRole.Student, IsActive = true });
        await h.UserRepo.CreateAsync(new User { Id = "lib-1", FullName = "Head Librarian", Email = "lib@library.local", Role = UserRole.Librarian, IsActive = true });
    }

    private static Task<Book> SeedBookAsync(TestHarness h, int totalCopies, int availableCopies, string isbn = "9780000000001")
    {
        var book = new Book
        {
            Id = ObjectId.GenerateNewId().ToString(),
            Title = $"Distributed Systems ({isbn[^4..]})",
            Author = "A. Author",
            Isbn = isbn,
            Category = "Computer Science",
            TotalCopies = totalCopies,
            AvailableCopies = availableCopies
        };
        return h.BookRepo.CreateAsync(book);
    }

    private static IFormFile CreatePdfFile()
    {
        var bytes = Encoding.ASCII.GetBytes("%PDF-1.7\n%Sample");
        var ms = new MemoryStream(bytes);
        return new FormFile(ms, 0, bytes.Length, "file", "ebook.pdf")
        {
            Headers = new HeaderDictionary(),
            ContentType = "application/pdf"
        };
    }

    private static BorrowingsController BuildBorrowingsController(TestHarness h, string userId, UserRole role, TimeProvider clock)
    {
        var controller = new BorrowingsController(
            h.BorrowService,
            h.ReturnAndFineService,
            new StubWebHostEnvironment(),
            timeProvider: clock);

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

    private sealed record TestHarness(
        InMemoryUserRepository UserRepo,
        InMemoryBookRepository BookRepo,
        InMemoryBorrowRequestRepository BorrowRepo,
        InMemoryFineRepository FineRepo,
        InMemoryNotificationRepository NotificationRepo,
        InMemoryActivityLogRepository ActivityLogs,
        SpyReservationService ReservationSpy,
        BorrowService BorrowService,
        ReturnAndFineService ReturnAndFineService,
        DigitalResourceService ResourceService);

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public MutableTimeProvider(DateTime initialUtc) => _utcNow = new DateTimeOffset(DateTime.SpecifyKind(initialUtc, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void AdvanceDays(int days) => _utcNow = _utcNow.AddDays(days);
        public void AdvanceHours(int hours) => _utcNow = _utcNow.AddHours(hours);
    }

    private sealed class SpyReservationService : IReservationService
    {
        private readonly IBookRepository _books;
        public int AllocateCalls { get; private set; }
        public SpyReservationService(IBookRepository books) => _books = books;

        public async Task<bool> TryAllocateReturnedCopyAsync(string bookId, DateTime utcNow, CancellationToken cancellationToken = default)
        {
            AllocateCalls++;
            await _books.TryIncrementAvailableCopiesAsync(bookId, cancellationToken);
            return true;
        }

        public Task<ServiceResult<Reservation>> CreateReservationAsync(string studentUserId, string bookId, DateTime? utcNow = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ServiceResult> CancelReservationAsync(string reservationId, string studentUserId, DateTime? utcNow = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<ServiceResult<BorrowRequest>> FulfillReservationAsync(string reservationId, string studentUserId, DateTime? utcNow = null, CancellationToken cancellationToken = default) => throw new NotImplementedException();
        public Task<int> PromoteWaitingFromHeldCopiesAsync(string bookId, int heldSlotsAdded, DateTime utcNow, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<Reservation?> PromoteNextWaitingOrReleaseHeldCopyAsync(string bookId, DateTime utcNow, CancellationToken cancellationToken = default) => Task.FromResult<Reservation?>(null);
        public Task<int> ProcessExpiredReservationsAsync(DateTime? utcNow = null, CancellationToken cancellationToken = default) => Task.FromResult(0);
        public Task<IReadOnlyList<ReservationSummary>> GetStudentReservationsAsync(string studentUserId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<ReservationSummary>>([]);
        public Task<StudentBookReservationState> GetStudentBookReservationStateAsync(string studentUserId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(new StudentBookReservationState(null, null, 0));
        public Task<IReadOnlyList<BookQueueOverview>> GetQueueOverviewsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BookQueueOverview>>([]);
        public Task<BookQueueDetails?> GetBookQueueAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<BookQueueDetails?>(null);
        public Task<IReadOnlyDictionary<string, int>> GetWaitingCountsByBookIdsAsync(IEnumerable<string> bookIds, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, int>>(new Dictionary<string, int>());
        public Task<IReadOnlyDictionary<string, Reservation>> GetActiveByStudentGroupedByBookAsync(string studentUserId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyDictionary<string, Reservation>>(new Dictionary<string, Reservation>());
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _users = new(StringComparer.Ordinal);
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
        private readonly object _gate = new();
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
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies <= 0) return Task.FromResult(false);
                b.DecrementAvailableCopies();
                return Task.FromResult(true);
            }
        }
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(bookId, out var b) || b.AvailableCopies + b.HeldCopies >= b.TotalCopies) return Task.FromResult(false);
                b.IncrementAvailableCopies();
                return Task.FromResult(true);
            }
        }
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        private readonly object _gate = new();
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
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.Any(r => r.BookId == bookId && r.Status is BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested));
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)_items.Values.Count(r => r.UserId == userId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested));
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.BookId == bookId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved or BorrowRequestStatus.ReturnRequested));
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.IsOverdueAt(asOfUtc)));
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(request); }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(true); }

        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Pending) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Approved;
                r.BorrowDateUtc = borrowDateUtc;
                r.DueDateUtc = dueDateUtc;
                r.ReviewedByUserId = reviewerUserId;
                r.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);

        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved) return Task.FromResult(false);
                r.Status = BorrowRequestStatus.Returned;
                r.ReturnDateUtc = returnDateUtc;
                r.ReturnedByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryRequestReturnAsync(string requestId, string studentUserId, DateTime returnRequestedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.UserId != studentUserId || r.Status != BorrowRequestStatus.Approved)
                {
                    return Task.FromResult(false);
                }
                r.Status = BorrowRequestStatus.ReturnRequested;
                r.ReturnRequestedAtUtc = returnRequestedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryCancelReturnRequestAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.UserId != studentUserId || r.Status != BorrowRequestStatus.ReturnRequested)
                {
                    return Task.FromResult(false);
                }
                r.Status = BorrowRequestStatus.Approved;
                r.ReturnRequestedAtUtc = null;
                r.ReturnCancelledAtUtc = cancelledAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryReturnDigitalAsync(string requestId, string studentUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.UserId != studentUserId || r.Status != BorrowRequestStatus.Approved)
                {
                    return Task.FromResult(false);
                }
                r.Status = BorrowRequestStatus.Returned;
                r.ReturnRequestedAtUtc = returnDateUtc;
                r.ReturnDateUtc = returnDateUtc;
                r.ReturnedByUserId = studentUserId;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryConfirmReturnRequestedAsync(string requestId, string librarianUserId, DateTime confirmedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.ReturnRequested)
                {
                    return Task.FromResult(false);
                }
                r.Status = BorrowRequestStatus.Returned;
                r.ReturnDateUtc = confirmedAtUtc;
                r.ReturnedByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
    }

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _items = new(StringComparer.Ordinal);
        private readonly object _gate = new();
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.ToList());
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId).ToList());
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_items.Values.Where(f => f.UserId == userId && !f.IsSettled).ToList());
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(_items.Values.FirstOrDefault(f => f.BorrowRequestId == borrowRequestId));
            }
        }
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.Any(f => f.UserId == userId && !f.IsSettled));
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                _items[fine.Id] = fine;
                return Task.FromResult(fine);
            }
        }
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) { _items[fine.Id] = fine; return Task.FromResult(true); }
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
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<Notification>>(_items.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).Take(limit).ToList());
            }
        }
        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count(n => n.UserId == userId && !n.IsRead));
        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default) { lock (_gate) _items.Add(notification); return Task.FromResult(notification); }
        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (_items.Any(n => n.DeduplicationKey == notification.DeduplicationKey && !string.IsNullOrEmpty(notification.DeduplicationKey)))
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
