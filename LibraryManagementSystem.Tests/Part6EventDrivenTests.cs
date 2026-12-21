using System.Reflection;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Events.Handlers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class Part6EventDrivenTests
{
    [Fact]
    public async Task PublishAsync_InvokesAllRegisteredHandlers_AndRaisesCSharpEventDelegate()
    {
        var services = new ServiceCollection();
        var logRepo = new InMemoryActivityLogRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var telemetry = new DomainEventTelemetry();

        DomainEventSnapshot? delegateSnapshot = null;
        telemetry.EventPublished += (_, args) => delegateSnapshot = args.Snapshot;

        services.AddSingleton(telemetry);
        services.AddSingleton<IActivityLogRepository>(logRepo);
        services.AddSingleton<INotificationRepository>(notifRepo);
        services.AddSingleton<IBorrowRequestRepository>(new InMemoryBorrowRequestRepository());
        services.AddSingleton<IBookRepository>(new InMemoryBookRepository());
        services.AddSingleton<INotificationRealtimePublisher, NoOpRealtimePublisher>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ILogger<NotificationService>>(NullLogger<NotificationService>.Instance);
        services.AddScoped<INotificationService, NotificationService>();
        services.AddSingleton<ILogger<InProcessEventPublisher>>(NullLogger<InProcessEventPublisher>.Instance);
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredActivityLogHandler>();
        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredWelcomeNotificationHandler>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();

        var evt = new StudentRegistered("user-1", "Maya Patel", "maya@campus.edu", "Computer Science");
        await publisher.PublishAsync(evt);

        Assert.Single(logRepo.Items);
        Assert.Equal(nameof(StudentRegistered), logRepo.Items[0].Action);
        Assert.Single(notifRepo.Items);
        Assert.Equal("user-1", notifRepo.Items[0].UserId);

        Assert.NotNull(delegateSnapshot);
        Assert.Equal(nameof(StudentRegistered), delegateSnapshot!.EventName);
        Assert.Equal(2, delegateSnapshot.HandlerCount);
        Assert.Equal(0, delegateSnapshot.FailureCount);
        Assert.Equal(1, telemetry.TotalEventsPublished);
    }

    [Fact]
    public async Task PublishAsync_WhenOneHandlerFails_LogsErrorAndRunsRemainingHandlers()
    {
        var services = new ServiceCollection();
        var logRepo = new InMemoryActivityLogRepository();
        var telemetry = new DomainEventTelemetry();
        var logger = new RecordingLogger<InProcessEventPublisher>();

        services.AddSingleton(telemetry);
        services.AddSingleton<IActivityLogRepository>(logRepo);
        services.AddSingleton<ILogger<InProcessEventPublisher>>(logger);
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();
        services.AddScoped<IEventHandler<BookAdded>, FailingBookAddedHandler>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();

        using var provider = services.BuildServiceProvider();
        using var scope = provider.CreateScope();
        var publisher = scope.ServiceProvider.GetRequiredService<IEventPublisher>();

        var evt = new BookAdded("book-1", "Clean Code", "Robert Martin", "978-0132350884", 4, "admin-1");

        // Must NOT throw even though FailingBookAddedHandler throws.
        await publisher.PublishAsync(evt);

        Assert.Single(logRepo.Items);
        Assert.Equal(nameof(BookAdded), logRepo.Items[0].Action);
        Assert.Equal(1, telemetry.TotalHandlerFailures);
        Assert.Contains(logger.Entries, e => e.LogLevel == LogLevel.Error && e.Message.Contains("FailingBookAddedHandler"));
    }

    [Fact]
    public async Task Services_PublishEventsOnlyAfterSave_AndDoNotUndoMainActionOnHandlerFailure()
    {
        var userRepo = new InMemoryUserRepository();
        var bookRepo = new InMemoryBookRepository();
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var logRepo = new InMemoryActivityLogRepository();
        var notifRepo = new InMemoryNotificationRepository();
        var telemetry = new DomainEventTelemetry();

        await userRepo.CreateAsync(new User
        {
            Id = "lib-1",
            FullName = "Elena Vance",
            Email = "librarian@library.local",
            Role = UserRole.Librarian,
            IsActive = true
        });

        var services = new ServiceCollection();
        services.AddSingleton(telemetry);
        services.AddSingleton<IUserRepository>(userRepo);
        services.AddSingleton<IActivityLogRepository>(logRepo);
        services.AddSingleton<INotificationRepository>(notifRepo);
        services.AddSingleton<IBorrowRequestRepository>(borrowRepo);
        services.AddSingleton<IBookRepository>(bookRepo);
        services.AddSingleton<INotificationRealtimePublisher, NoOpRealtimePublisher>();
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ILogger<NotificationService>>(NullLogger<NotificationService>.Instance);
        services.AddScoped<INotificationService, NotificationService>();
        services.AddSingleton<ILogger<InProcessEventPublisher>>(NullLogger<InProcessEventPublisher>.Instance);
        services.AddScoped<IEventPublisher, InProcessEventPublisher>();

        // Register a failing handler alongside real ActivityLog & Notification handlers.
        services.AddScoped<IEventHandler<StudentRegistered>, FailingStudentRegisteredHandler>();
        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredActivityLogHandler>();
        services.AddScoped<IEventHandler<StudentRegistered>, StudentRegisteredWelcomeNotificationHandler>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedActivityLogHandler>();
        services.AddScoped<IEventHandler<BookAdded>, BookAddedStaffNotificationHandler>();

        using var provider = services.BuildServiceProvider();
        var publisher = provider.GetRequiredService<IEventPublisher>();

        var authService = new AuthService(
            userRepo,
            logRepo,
            new PasswordHasher<User>(),
            publisher,
            NullLogger<AuthService>.Instance);

        var bookService = new BookService(
            bookRepo,
            borrowRepo,
            logRepo,
            publisher,
            NullLogger<BookService>.Instance);

        // 1. Register student succeeds even with FailingStudentRegisteredHandler throwing.
        var regResult = await authService.RegisterStudentAsync("Maya Patel", "maya@campus.edu", "CS", "StrongPass!123");
        Assert.True(regResult.Succeeded);
        Assert.NotNull(await userRepo.GetByEmailAsync("maya@campus.edu"));
        Assert.Contains(logRepo.Items, l => l.Action == nameof(StudentRegistered));
        Assert.Contains(notifRepo.Items, n => n.UserId == regResult.Data!.Id);

        // 2. Duplicate registration fails and must NOT publish a second StudentRegistered event.
        var publishedBeforeDuplicate = telemetry.TotalEventsPublished;
        var dupReg = await authService.RegisterStudentAsync("Maya Two", "maya@campus.edu", "CS", "StrongPass!123");
        Assert.False(dupReg.Succeeded);
        Assert.Equal(publishedBeforeDuplicate, telemetry.TotalEventsPublished);

        // 3. Create book publishes BookAdded (writes ActivityLog + notifies Librarian).
        var bookResult = await bookService.CreateBookAsync(
            new BookUpsertInput("Designing Data-Intensive Applications", "Martin Kleppmann", "978-1449373320", "Systems", "Distributed systems guide.", 2017, "B4", 5),
            "lib-1");
        Assert.True(bookResult.Succeeded);
        Assert.Contains(logRepo.Items, l => l.Action == nameof(BookAdded));
        Assert.Contains(notifRepo.Items, n => n.UserId == "lib-1" && n.Title == "New Book Added to Catalog");

        // 4. Duplicate ISBN fails and must NOT publish BookAdded.
        var publishedBeforeDupBook = telemetry.TotalEventsPublished;
        var dupBook = await bookService.CreateBookAsync(
            new BookUpsertInput("Duplicate", "Someone", "978-1449373320", "Systems", "Duplicate ISBN.", 2020, "B5", 2),
            "lib-1");
        Assert.False(dupBook.Succeeded);
        Assert.Equal(publishedBeforeDupBook, telemetry.TotalEventsPublished);
    }

    [Fact]
    public async Task ActivityLogsController_IsAdminProtected_AndReturnsPagedLogs()
    {
        var authAttr = typeof(ActivityLogsController).GetCustomAttribute<AuthorizeAttribute>();
        Assert.NotNull(authAttr);
        Assert.Equal(nameof(UserRole.Admin), authAttr!.Roles);

        var logRepo = new InMemoryActivityLogRepository();
        for (var i = 1; i <= 20; i++)
        {
            await logRepo.CreateAsync(new ActivityLog
            {
                Action = i % 2 == 0 ? nameof(BookAdded) : nameof(StudentRegistered),
                EntityType = i % 2 == 0 ? nameof(Book) : nameof(User),
                Details = $"Entry {i}",
                TimestampUtc = DateTime.UtcNow.AddMinutes(-i)
            });
        }

        var controller = new ActivityLogsController(logRepo, new DomainEventTelemetry());
        var result = Assert.IsType<ViewResult>(await controller.Index(page: 2));
        var model = Assert.IsType<ActivityLogListViewModel>(result.Model);

        Assert.Equal(2, model.Page);
        Assert.Equal(2, model.TotalPages);
        Assert.Equal(20, model.TotalCount);
        Assert.Equal(5, model.Logs.Count);
    }

    private sealed class FailingBookAddedHandler : IEventHandler<BookAdded>
    {
        public Task HandleAsync(BookAdded domainEvent, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("Simulated notification service failure.");
    }

    private sealed class FailingStudentRegisteredHandler : IEventHandler<StudentRegistered>
    {
        public Task HandleAsync(StudentRegistered domainEvent, CancellationToken cancellationToken = default)
            => throw new TimeoutException("Simulated email welcome failure.");
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel LogLevel, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            Entries.Add((logLevel, formatter(state, exception)));
        }
    }

    private sealed class InMemoryActivityLogRepository : IActivityLogRepository
    {
        public List<ActivityLog> Items { get; } = [];

        public Task<ActivityLog?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(Items.FirstOrDefault(l => l.Id == id));

        public Task<IReadOnlyList<ActivityLog>> GetRecentAsync(int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityLog>>(Items.OrderByDescending(l => l.TimestampUtc).Take(limit).ToList());

        public Task<PagedResult<ActivityLog>> GetPagedAsync(string? action = null, string? entityType = null, int page = 1, int pageSize = 15, CancellationToken cancellationToken = default)
        {
            IEnumerable<ActivityLog> query = Items;
            if (!string.IsNullOrWhiteSpace(action)) query = query.Where(l => l.Action == action);
            if (!string.IsNullOrWhiteSpace(entityType)) query = query.Where(l => l.EntityType == entityType);

            var ordered = query.OrderByDescending(l => l.TimestampUtc).ToList();
            var slice = ordered.Skip((page - 1) * pageSize).Take(pageSize).ToList();
            return Task.FromResult(new PagedResult<ActivityLog>(slice, ordered.Count, page, pageSize));
        }

        public Task<IReadOnlyList<string>> GetDistinctActionsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Items.Select(l => l.Action).Distinct().OrderBy(a => a).ToList());

        public Task<IReadOnlyList<string>> GetDistinctEntityTypesAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>(Items.Select(l => l.EntityType).Distinct().OrderBy(e => e).ToList());

        public Task<IReadOnlyList<ActivityLog>> GetByActorUserIdAsync(string actorUserId, int limit = 50, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityLog>>(Items.Where(l => l.ActorUserId == actorUserId).ToList());

        public Task<IReadOnlyList<ActivityLog>> GetByEntityAsync(string entityType, string entityId, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<ActivityLog>>(Items.Where(l => l.EntityType == entityType && l.EntityId == entityId).ToList());

        public Task<ActivityLog> CreateAsync(ActivityLog log, CancellationToken cancellationToken = default)
        {
            Items.Add(log);
            return Task.FromResult(log);
        }
    }

    private sealed class NoOpRealtimePublisher : INotificationRealtimePublisher
    {
        public Task PushNotificationAsync(string userId, Notification notification, long unreadCount, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private sealed class InMemoryNotificationRepository : INotificationRepository
    {
        public List<Notification> Items { get; } = [];

        public Task<Notification?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(Items.FirstOrDefault(n => n.Id == id));

        public Task<IReadOnlyList<Notification>> GetByUserIdAsync(string userId, int limit = 50, bool unreadOnly = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Notification>>(Items.Where(n => n.UserId == userId && (!unreadOnly || !n.IsRead)).ToList());

        public Task<long> GetUnreadCountByUserIdAsync(string userId, CancellationToken cancellationToken = default)
            => Task.FromResult((long)Items.Count(n => n.UserId == userId && !n.IsRead));

        public Task<Notification> CreateAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            Items.Add(notification);
            return Task.FromResult(notification);
        }

        public Task<Notification?> CreateIfNotExistsAsync(Notification notification, CancellationToken cancellationToken = default)
        {
            if (!string.IsNullOrWhiteSpace(notification.DeduplicationKey) && Items.Any(n => n.DeduplicationKey == notification.DeduplicationKey))
            {
                return Task.FromResult<Notification?>(null);
            }
            Items.Add(notification);
            return Task.FromResult<Notification?>(notification);
        }

        public Task<bool> MarkAsReadAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkAsReadForUserAsync(string id, string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> MarkAllAsReadForUserAsync(string userId, DateTime readAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(0L);
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly List<User> _items = [];

        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(u => u.Id == id));

        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default)
        {
            var normalized = User.NormalizeEmail(email);
            return Task.FromResult(_items.FirstOrDefault(u => u.Email == normalized));
        }

        public Task<IReadOnlyList<User>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.ToList());

        public Task<IReadOnlyList<User>> GetByRoleAsync(UserRole role, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.Where(u => u.Role == role).ToList());

        public Task<IReadOnlyList<User>> SearchAsync(string? query = null, UserRole? role = null, bool? isActive = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<User>>(_items.ToList());

        public Task<User> CreateAsync(User user, CancellationToken cancellationToken = default)
        {
            user.Email = User.NormalizeEmail(user.Email);
            _items.Add(user);
            return Task.FromResult(user);
        }

        public Task<bool> UpdateAsync(User user, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly List<Book> _items = [];

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
            => Task.FromResult(_items.FirstOrDefault(b => b.Id == id));

        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default)
        {
            var normalized = Book.NormalizeIsbn(isbn);
            return Task.FromResult(_items.FirstOrDefault(b => b.Isbn == normalized));
        }

        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.ToList());

        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<Book>>(_items.ToList());

        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default)
            => Task.FromResult(new PagedResult<Book>(_items.ToList(), _items.Count, page, pageSize));

        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<string>>([]);

        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default)
        {
            book.Isbn = Book.NormalizeIsbn(book.Isbn);
            book.SetCopies(book.TotalCopies, book.AvailableCopies);
            _items.Add(book);
            return Task.FromResult(book);
        }

        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_items.Count);
    }

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<BorrowRequest?>(null);
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(request);
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
