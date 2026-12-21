using System.Reflection;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Tests;

public class Part15DueDateExtensionTests
{
    [Fact]
    public async Task ExtendDueDate_SucceedsOnceUpToSevenDays_PreservesNullReturnDate_AndRecordsEventNotificationAndActivityLog()
    {
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var originalDue = start.UtcDateTime.AddDays(5);
        var loan = await SeedActiveLoanAsync(harness, originalDue);

        var first = await harness.Service.ExtendDueDateAsync(loan.Id, 5, "Medical appointment", "lib-1");
        Assert.True(first.Succeeded);
        Assert.Equal(originalDue.AddDays(5), first.Data!.DueDateUtc);
        Assert.Equal(1, first.Data.ExtensionCount);
        Assert.Equal("Medical appointment", first.Data.ExtensionReason);
        Assert.Null(first.Data.ReturnDateUtc);

        // Second extension must be rejected (maximum 1 extension per loan)
        var second = await harness.Service.ExtendDueDateAsync(loan.Id, 2, "Another reason", "lib-1");
        Assert.False(second.Succeeded);
        Assert.Contains("maximum", second.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(originalDue.AddDays(5), (await harness.BorrowRepo.GetByIdAsync(loan.Id))!.DueDateUtc);

        // Verify notification and activity log created by DueDateExtended event handlers
        var notifs = await harness.NotifService.GetForUserAsync("stud-1");
        var extNotif = Assert.Single(notifs, n => n.Title == "Loan Due Date Extended");
        Assert.Equal("/Borrowings/MyBooks", extNotif.LinkUrl);
        Assert.Contains("5 day(s)", extNotif.Message);

        var logs = await harness.ActivityRepo.GetRecentAsync(20);
        var extLog = Assert.Single(logs, l => l.Action == nameof(DueDateExtended));
        Assert.Equal("lib-1", extLog.ActorUserId);
        Assert.Contains("Medical appointment", extLog.Details);
    }

    [Fact]
    public async Task ExtendDueDate_RejectsInvalidDaysOrBlankReason()
    {
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var loan = await SeedActiveLoanAsync(harness, start.UtcDateTime.AddDays(5));

        Assert.False((await harness.Service.ExtendDueDateAsync(loan.Id, 0, "Valid reason", "lib-1")).Succeeded);
        Assert.False((await harness.Service.ExtendDueDateAsync(loan.Id, -1, "Valid reason", "lib-1")).Succeeded);
        Assert.False((await harness.Service.ExtendDueDateAsync(loan.Id, 8, "Valid reason", "lib-1")).Succeeded);
        Assert.False((await harness.Service.ExtendDueDateAsync(loan.Id, 7, "   ", "lib-1")).Succeeded);

        var unchanged = await harness.BorrowRepo.GetByIdAsync(loan.Id);
        Assert.Equal(0, unchanged!.ExtensionCount);
        Assert.Equal(start.UtcDateTime.AddDays(5), unchanged.DueDateUtc);
    }

    [Fact]
    public async Task ExtendDueDate_BlocksOverdueLoans_AndStudentsWithUnpaidFines()
    {
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);

        // 1. Overdue loan cannot be extended
        var overdueLoan = await SeedActiveLoanAsync(harness, start.UtcDateTime.AddDays(-1));
        var overdueAttempt = await harness.Service.ExtendDueDateAsync(overdueLoan.Id, 3, "Travel delay", "lib-1");
        Assert.False(overdueAttempt.Succeeded);
        Assert.Contains("Overdue", overdueAttempt.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // 2. Non-overdue loan blocked while student has an unpaid fine
        var onTimeLoan = await SeedActiveLoanAsync(harness, start.UtcDateTime.AddDays(6));
        var unpaidFine = await harness.FineRepo.CreateAsync(new Fine
        {
            BorrowRequestId = "prev-req-1",
            UserId = "stud-1",
            Amount = 40m,
            Reason = "Prior late return",
            IsPaid = false,
            IsWaived = false
        });

        var fineBlocked = await harness.Service.ExtendDueDateAsync(onTimeLoan.Id, 4, "Lab deadline", "lib-1");
        Assert.False(fineBlocked.Succeeded);
        Assert.Contains("unpaid fine", fineBlocked.ErrorMessage!, StringComparison.OrdinalIgnoreCase);

        // Once fine is settled (paid), extension succeeds
        Assert.True((await harness.Service.MarkFinePaidAsync(unpaidFine.Id, "lib-1")).Succeeded);
        var allowed = await harness.Service.ExtendDueDateAsync(onTimeLoan.Id, 4, "Lab deadline", "lib-1");
        Assert.True(allowed.Succeeded);
    }

    [Fact]
    public async Task ExtendDueDate_ResetsDueInTwoDaysReminder_AndSendsNewReminderForNewDate()
    {
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var initialDue = start.UtcDateTime.AddDays(2);
        var loan = await SeedActiveLoanAsync(harness, initialDue);

        // 1. Initial 2-day reminder fires
        Assert.Equal(1, await harness.NotifService.ProcessDueSoonRemindersAsync());
        Assert.NotNull((await harness.BorrowRepo.GetByIdAsync(loan.Id))!.DueSoonNotifiedAtUtc);

        // 2. Extending by 7 days resets DueSoonNotifiedAtUtc to null
        var extended = await harness.Service.ExtendDueDateAsync(loan.Id, 7, "Field research", "lib-1");
        Assert.True(extended.Succeeded);
        var refreshedLoan = await harness.BorrowRepo.GetByIdAsync(loan.Id);
        Assert.Null(refreshedLoan!.DueSoonNotifiedAtUtc);
        Assert.Equal(initialDue.AddDays(7), refreshedLoan.DueDateUtc);

        // 3. Before the new 2-day window (now + 9 days remaining), no reminder fires yet
        Assert.Equal(0, await harness.NotifService.ProcessDueSoonRemindersAsync());

        // 4. Advance 7 days so new due date is 2 days away -> reminder sends cleanly again!
        harness.Clock.Advance(TimeSpan.FromDays(7));
        Assert.Equal(1, await harness.NotifService.ProcessDueSoonRemindersAsync());

        var reminderCount = (await harness.NotifService.GetForUserAsync("stud-1"))
            .Count(n => n.Title == "Book Due in 2 Days");
        Assert.Equal(2, reminderCount);
    }

    [Fact]
    public async Task ExtendDueDate_KeepsAutomaticReturnDate_AndControllerRequiresLibrarianOrAdmin()
    {
        var extendMethod = typeof(BorrowingsController).GetMethod(nameof(BorrowingsController.ExtendDueDate));
        Assert.NotNull(extendMethod);

        var authAttr = extendMethod!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authAttr);
        Assert.Equal($"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}", authAttr!.Roles);
        Assert.NotNull(extendMethod.GetCustomAttribute<ValidateAntiForgeryTokenAttribute>());

        // Verify no editable return date parameter exists on ExtendDueDate action
        var parameterNames = extendMethod.GetParameters().Select(p => p.Name).ToList();
        Assert.DoesNotContain(parameterNames, n => string.Equals(n, "returnDate", StringComparison.OrdinalIgnoreCase)
            || string.Equals(n, "returnDateUtc", StringComparison.OrdinalIgnoreCase));

        // Verify return date stays automatic when book is later returned
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var loan = await SeedActiveLoanAsync(harness, start.UtcDateTime.AddDays(4));

        Assert.True((await harness.Service.ExtendDueDateAsync(loan.Id, 7, "Conference travel", "lib-1")).Succeeded);
        harness.Clock.Advance(TimeSpan.FromDays(8));

        var returned = await harness.Service.ReturnBookAsync(loan.Id, "lib-1");
        Assert.True(returned.Succeeded);
        Assert.Equal(start.UtcDateTime.AddDays(8), returned.Data!.BorrowRequest.ReturnDateUtc);
        Assert.Null(returned.Data.CreatedFine);
    }

    private static async Task<BorrowRequest> SeedActiveLoanAsync(TestHarness harness, DateTime dueDateUtc)
    {
        var book = await harness.BookRepo.CreateAsync(new Book
        {
            Title = "Clean Architecture",
            Author = "Robert Martin",
            Isbn = $"978-{Guid.NewGuid():N}"[..13],
            TotalCopies = 2,
            AvailableCopies = 1
        });

        await harness.UserRepo.CreateAsync(new User
        {
            Id = "stud-1",
            FullName = "Maya Patel",
            Email = "maya@uni.edu",
            Role = UserRole.Student
        });

        return await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            BookId = book.Id,
            UserId = "stud-1",
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = dueDateUtc.AddDays(-14),
            DueDateUtc = dueDateUtc
        });
    }

    private static TestHarness CreateHarness(DateTimeOffset start)
    {
        var clock = new MutableTimeProvider(start);
        var bookRepo = new InMemoryBookRepository();
        var userRepo = new InMemoryUserRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var fineRepo = new InMemoryFineRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var activityRepo = new InMemoryActivityLogRepository();

        var notifService = new NotificationService(
            notifRepo,
            borrowRepo,
            bookRepo,
            activityRepo,
            new NoOpRealtimePublisher(),
            clock,
            NullLogger<NotificationService>.Instance);

        var services = new ServiceCollection();
        services.AddSingleton<IActivityLogRepository>(activityRepo);
        services.AddSingleton<INotificationService>(notifService);
        services.AddScoped<IEventHandler<DueDateExtended>, DueDateExtendedActivityLogHandler>();
        services.AddScoped<IEventHandler<DueDateExtended>, DueDateExtendedNotificationHandler>();
        var telemetry = new DomainEventTelemetry();
        services.AddSingleton(telemetry);
        var provider = services.BuildServiceProvider();

        var publisher = new InProcessEventPublisher(provider, telemetry, NullLogger<InProcessEventPublisher>.Instance);
        var returnFineService = new ReturnAndFineService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            activityRepo,
            publisher,
            clock,
            Options.Create(new FineSettings()),
            NullLogger<ReturnAndFineService>.Instance);

        return new TestHarness(clock, bookRepo, userRepo, borrowRepo, fineRepo, activityRepo, notifService, returnFineService);
    }

    private sealed record TestHarness(
        MutableTimeProvider Clock,
        InMemoryBookRepository BookRepo,
        InMemoryUserRepository UserRepo,
        InMemoryBorrowRequestRepository BorrowRepo,
        InMemoryFineRepository FineRepo,
        InMemoryActivityLogRepository ActivityRepo,
        NotificationService NotifService,
        ReturnAndFineService Service);

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;
        public MutableTimeProvider(DateTimeOffset initial) => _now = initial;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _books = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_books.GetValueOrDefault(id));
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _books[book.Id] = book; return Task.FromResult(book); }
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            if (_books.TryGetValue(bookId, out var b) && b.AvailableCopies < b.TotalCopies) { b.IncrementAvailableCopies(); return Task.FromResult(true); }
            return Task.FromResult(false);
        }
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult<Book?>(null);
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, 1, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_books.Count);
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _users = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_users.GetValueOrDefault(id));
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _users[user.Id] = user; return Task.FromResult(user); }
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_users.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(request); }
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values
                .Where(r => r.Status == BorrowRequestStatus.Approved && r.DueDateUtc.HasValue && r.DueDateUtc.Value > nowUtc && r.DueDateUtc.Value <= dueBeforeUtc && r.DueSoonNotifiedAtUtc is null)
                .ToList());
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved || r.DueSoonNotifiedAtUtc.HasValue) return Task.FromResult(false);
            r.DueSoonNotifiedAtUtc = notifiedAtUtc;
            return Task.FromResult(true);
        }
        public Task<bool> TryExtendDueDateAsync(string requestId, DateTime expectedDueDateUtc, DateTime newDueDateUtc, string reason, string librarianUserId, DateTime extendedAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved || r.DueDateUtc != expectedDueDateUtc || r.ExtensionCount != 0)
            {
                return Task.FromResult(false);
            }
            r.DueDateUtc = newDueDateUtc;
            r.ExtensionCount = 1;
            r.ExtensionReason = reason;
            r.ExtendedByUserId = librarianUserId;
            r.ExtendedAtUtc = extendedAtUtc;
            r.DueSoonNotifiedAtUtc = null;
            return Task.FromResult(true);
        }
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            if (!_items.TryGetValue(requestId, out var r) || r.Status != BorrowRequestStatus.Approved) return Task.FromResult(false);
            r.Status = BorrowRequestStatus.Returned;
            r.ReturnDateUtc = returnDateUtc;
            r.ReturnedByUserId = librarianUserId;
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _fines = new(StringComparer.Ordinal);
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) { _fines[fine.Id] = fine; return Task.FromResult(fine); }
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_fines.GetValueOrDefault(id));
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_fines.Values.Any(f => f.UserId == userId && !f.IsPaid && !f.IsWaived));
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default)
        {
            if (!_fines.TryGetValue(fineId, out var f) || f.IsPaid || f.IsWaived) return Task.FromResult(false);
            f.IsPaid = true; f.PaidAtUtc = paidAtUtc; f.PaidByUserId = librarianUserId;
            return Task.FromResult(true);
        }
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>(_fines.Values.ToList());
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        private readonly List<Notification> _items = [];
        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.FirstOrDefault(n => n.Id == id));
        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Notification>>(_items.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).Take(limit).ToList());
        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)_items.Count(n => n.UserId == userId && !n.IsRead));
        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default) { _items.Add(notification); return Task.FromResult(notification); }
        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey) && _items.Any(n => n.DeduplicationKey == notification.DeduplicationKey))
            {
                return Task.FromResult<Notification?>(null);
            }
            _items.Add(notification);
            return Task.FromResult<Notification?>(notification);
        }
        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(0L);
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
}
