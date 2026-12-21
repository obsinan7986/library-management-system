using System.Security.Claims;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class Part9NotificationsTests
{
    [Fact]
    public async Task EventHandlers_NotifyCorrectRecipientsWithRelatedLinks()
    {
        var harness = CreateHarness();
        await harness.UserRepo.CreateAsync(new User { Id = "lib-active", FullName = "Active Lib", Email = "lib1@library.local", Role = UserRole.Librarian, IsActive = true });
        await harness.UserRepo.CreateAsync(new User { Id = "lib-inactive", FullName = "Inactive Lib", Email = "lib2@library.local", Role = UserRole.Librarian, IsActive = false });
        await harness.UserRepo.CreateAsync(new User { Id = "stud-1", FullName = "Maya Patel", Email = "stud1@campus.edu", Role = UserRole.Student, IsActive = true });

        // 1. BookRequested notifies ONLY active librarians -> /Borrowings/Pending
        var requestedHandler = new BookRequestedLibrarianNotificationHandler(harness.UserRepo, harness.Service);
        await requestedHandler.HandleAsync(new BookRequested("req-1", "book-1", "Clean Code", "stud-1", "Maya Patel"));

        Assert.Single(harness.NotifRepo.Items);
        Assert.Equal("lib-active", harness.NotifRepo.Items[0].UserId);
        Assert.Equal("/Borrowings/Pending", harness.NotifRepo.Items[0].LinkUrl);

        // 2. Approval, rejection, overdue, return, and fine notify the owning student -> /Borrowings/MyBooks
        await new RequestApprovedNotificationHandler(harness.Service).HandleAsync(
            new RequestApproved("req-1", "book-1", "Clean Code", "stud-1", "Maya Patel", "lib-active", DateTime.UtcNow.AddDays(14)));
        await new RequestRejectedNotificationHandler(harness.Service).HandleAsync(
            new RequestRejected("req-2", "book-2", "DDD", "stud-1", "Maya Patel", "lib-active", "Hold for exam"));
        await new BookOverdueNotificationHandler(harness.Service).HandleAsync(
            new BookOverdue("req-1", "book-1", "Clean Code", "stud-1", "Maya Patel", DateTime.UtcNow.AddDays(-1)));
        await new BookReturnedNotificationHandler(harness.Service).HandleAsync(
            new BookReturned("req-1", "book-1", "Clean Code", "stud-1", "Maya Patel", DateTime.UtcNow));
        await new FineCreatedNotificationHandler(harness.Service).HandleAsync(
            new FineCreated("fine-1", "req-1", "stud-1", "Maya Patel", 40m, "2 days late"));

        var studentNotifs = await harness.Service.GetForUserAsync("stud-1");
        Assert.Equal(5, studentNotifs.Count);
        Assert.All(studentNotifs, n => Assert.Equal("/Borrowings/MyBooks", n.LinkUrl));
    }

    [Fact]
    public async Task Notifications_OwnershipEnforced_UsersCannotReadOrModifyOthersNotifications()
    {
        var harness = CreateHarness();
        var nA = (await harness.Service.SendAsync("user-a", "A's Notice", "Private A", "Info", "/Borrowings/MyBooks", "k-a"))!;
        var nB = (await harness.Service.SendAsync("user-b", "B's Notice", "Private B", "Info", "/Borrowings/MyBooks", "k-b"))!;

        // User B trying to open or mark User A's notification fails and leaves nA unread.
        Assert.Null(await harness.Service.OpenAndMarkReadAsync(nA.Id, "user-b"));
        Assert.False(await harness.Service.MarkAsReadAsync(nA.Id, "user-b"));
        Assert.False((await harness.NotifRepo.GetByIdAsync(nA.Id))!.IsRead);

        // Controller enforces the same ownership boundary -> NotFound for cross-user Open/MarkRead.
        var controllerAsB = CreateControllerForUser(harness.Service, "user-b");
        Assert.IsType<NotFoundResult>(await controllerAsB.Open(nA.Id));
        Assert.IsType<NotFoundResult>(await controllerAsB.MarkRead(nA.Id));
        Assert.False((await harness.NotifRepo.GetByIdAsync(nA.Id))!.IsRead);

        // MarkAllAsRead for User B marks only User B's notification read.
        Assert.Equal(1, await harness.Service.MarkAllAsReadAsync("user-b"));
        Assert.True((await harness.NotifRepo.GetByIdAsync(nB.Id))!.IsRead);
        Assert.False((await harness.NotifRepo.GetByIdAsync(nA.Id))!.IsRead);

        // User A opening their own notification marks it read and redirects to LinkUrl.
        var controllerAsA = CreateControllerForUser(harness.Service, "user-a");
        var redirect = Assert.IsType<RedirectResult>(await controllerAsA.Open(nA.Id));
        Assert.Equal("/Borrowings/MyBooks", redirect.Url);
        Assert.True((await harness.NotifRepo.GetByIdAsync(nA.Id))!.IsRead);
    }

    [Fact]
    public async Task Notifications_DeduplicationPreventsDuplicates_AndDueInTwoDaysReminderSendsOnce()
    {
        var start = new DateTimeOffset(2026, 12, 10, 9, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);

        // 1. Duplicate event notification with same deduplication key produces only 1 record.
        var handler = new RequestApprovedNotificationHandler(harness.Service);
        var approvedEvt = new RequestApproved("req-99", "book-1", "Clean Code", "stud-1", "Maya", "lib-1", start.UtcDateTime.AddDays(14));
        await handler.HandleAsync(approvedEvt);
        await handler.HandleAsync(approvedEvt);
        Assert.Single(harness.NotifRepo.Items);

        // 2. Due-in-2-days reminder sends once per loan across repeated checks.
        await harness.BookRepo.CreateAsync(new Book { Id = "book-1", Title = "Clean Code" });
        await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            Id = "loan-1",
            BookId = "book-1",
            UserId = "stud-1",
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = start.UtcDateTime,
            DueDateUtc = start.UtcDateTime.AddDays(5)
        });

        // 5 days remaining -> 0 reminders
        Assert.Equal(0, await harness.Service.ProcessDueSoonRemindersAsync());

        // Advance 3 days -> 2 days remaining -> sends 1 reminder
        harness.Clock.Advance(TimeSpan.FromDays(3));
        Assert.Equal(1, await harness.Service.ProcessDueSoonRemindersAsync());

        // Repeated checks -> 0 additional reminders
        harness.Clock.Advance(TimeSpan.FromHours(6));
        Assert.Equal(0, await harness.Service.ProcessDueSoonRemindersAsync());

        var studentNotifs = await harness.Service.GetForUserAsync("stud-1");
        Assert.Equal(2, studentNotifs.Count); // 1 RequestApproved + 1 Book Due in 2 Days
        Assert.Contains(studentNotifs, n => n.Title == "Book Due in 2 Days");
    }

    [Fact]
    public async Task SendAsync_WhenSignalRFails_PersistsNotificationAndDoesNotThrow()
    {
        var harness = CreateHarness(realtimePublisher: new ThrowingRealtimePublisher());

        var notification = await harness.Service.SendAsync(
            "stud-1",
            "Borrow Request Approved",
            "Your book is ready.",
            "Success",
            "/Borrowings/MyBooks",
            "RequestApproved:req-1:stud-1");

        Assert.NotNull(notification);
        Assert.Single(harness.NotifRepo.Items);
        Assert.Equal(1, await harness.Service.GetUnreadCountAsync("stud-1"));
    }

    private static NotificationsController CreateControllerForUser(INotificationService service, string userId)
    {
        var user = new ClaimsPrincipal(new ClaimsIdentity(
        [
            new Claim(ClaimTypes.NameIdentifier, userId),
            new Claim(ClaimTypes.Role, nameof(UserRole.Student))
        ], "TestAuth"));

        return new NotificationsController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = user }
            },
            Url = new TestUrlHelper()
        };
    }

    private sealed class TestUrlHelper : IUrlHelper
    {
        public ActionContext ActionContext { get; } = new();
        public string? Action(UrlActionContext actionContext) => "/";
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//");
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(UrlRouteContext routeContext) => "/";
    }

    private static TestHarness CreateHarness(
        DateTimeOffset? initialUtc = null,
        INotificationRealtimePublisher? realtimePublisher = null)
    {
        var clock = new FakeTimeProvider(initialUtc ?? DateTimeOffset.UtcNow);
        var notifRepo = new InMemoryNotificationRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var bookRepo = new InMemoryBookRepository();
        var userRepo = new InMemoryUserRepository();
        var logRepo = new InMemoryActivityLogRepository();

        var service = new NotificationService(
            notifRepo,
            borrowRepo,
            bookRepo,
            logRepo,
            realtimePublisher ?? new RecordingRealtimePublisher(),
            clock,
            NullLogger<NotificationService>.Instance);

        return new TestHarness(service, clock, notifRepo, borrowRepo, bookRepo, userRepo);
    }

    private sealed record TestHarness(
        NotificationService Service,
        FakeTimeProvider Clock,
        InMemoryNotificationRepository NotifRepo,
        InMemoryBorrowRequestRepository BorrowRepo,
        InMemoryBookRepository BookRepo,
        InMemoryUserRepository UserRepo);

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class RecordingRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class ThrowingRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated SignalR connection drop.");
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        public List<Notification> Items { get; } = [];

        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(Items.FirstOrDefault(n => n.Id == id));

        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Notification>>(Items
                .Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead))
                .OrderByDescending(n => n.CreatedAtUtc)
                .Take(limit)
                .ToList());

        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)Items.Count(n => n.UserId == userId && !n.IsRead));

        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            Items.Add(notification);
            return Task.FromResult(notification);
        }

        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey) &&
                Items.Any(n => n.DeduplicationKey == notification.DeduplicationKey))
            {
                return Task.FromResult<Notification?>(null);
            }

            Items.Add(notification);
            return Task.FromResult<Notification?>(notification);
        }

        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default)
            => TryMarkAsReadForUserAsync(id, Items.FirstOrDefault(n => n.Id == id)?.UserId ?? "", DateTime.UtcNow, cancellationToken);

        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default)
        {
            var item = Items.FirstOrDefault(n => n.Id == id && n.UserId == userId && !n.IsRead);
            if (item is null) return Task.FromResult(false);
            item.IsRead = true;
            item.ReadAtUtc = readAtUtc;
            return Task.FromResult(true);
        }

        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default)
        {
            var targets = Items.Where(n => n.UserId == userId && !n.IsRead).ToList();
            foreach (var t in targets)
            {
                t.IsRead = true;
                t.ReadAtUtc = readAtUtc;
            }
            return Task.FromResult((long)targets.Count);
        }
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly List<BorrowRequest> _items = [];

        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default)
        {
            _items.Add(request);
            return Task.FromResult(request);
        }

        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Where(r =>
                r.Status == BorrowRequestStatus.Approved &&
                r.DueDateUtc.HasValue &&
                r.DueDateUtc.Value > nowUtc &&
                r.DueDateUtc.Value <= dueBeforeUtc &&
                r.DueSoonNotifiedAtUtc is null).ToList());

        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default)
        {
            var item = _items.FirstOrDefault(r => r.Id == requestId && r.Status == BorrowRequestStatus.Approved && r.DueSoonNotifiedAtUtc is null);
            if (item is null) return Task.FromResult(false);
            item.DueSoonNotifiedAtUtc = notifiedAtUtc;
            return Task.FromResult(true);
        }

        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<BorrowRequest?>(null);
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.ToList());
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
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _books = new(StringComparer.Ordinal);
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_books.GetValueOrDefault(id));
        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default) { _books[book.Id] = book; return Task.FromResult(book); }
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult<Book?>(null);
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, 1, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_books.Count);
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly List<User> _users = [];
        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default) { _users.Add(user); return Task.FromResult(user); }
        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>(_users.Where(u => u.Role == role).ToList());
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult<User?>(null);
        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<User>>([]);
        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_users.Count);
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
