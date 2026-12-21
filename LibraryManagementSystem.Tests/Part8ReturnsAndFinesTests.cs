using System.Reflection;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Tests;

public class Part8ReturnsAndFinesTests
{
    [Fact]
    public async Task ReturnBook_OnTime_RestoresCopyWithoutFine_AndPublishesBookReturnedOnly()
    {
        var start = new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero); // 12:00 EAT
        var harness = CreateHarness(start);
        var loan = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc: start.UtcDateTime.AddDays(14));

        // Returned 5 days before due date.
        harness.Clock.Advance(TimeSpan.FromDays(9));

        var outcome = await harness.Service.ReturnBookAsync(loan.Id, "lib-1");

        Assert.True(outcome.Succeeded);
        Assert.Equal(0, outcome.Data!.DaysLateEat);
        Assert.Null(outcome.Data.CreatedFine);
        Assert.Equal(BorrowRequestStatus.Returned, outcome.Data.BorrowRequest.Status);
        Assert.Equal(3, (await harness.BookRepo.GetByIdAsync("b1"))!.AvailableCopies);
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookReturned>());
        Assert.Empty(harness.Publisher.PublishedEvents.OfType<FineCreated>());
    }

    [Fact]
    public async Task ReturnBook_OnDueDateInEat_ChargesZeroFineEvenAfterDueHourSameEatCalendarDay()
    {
        // Due at 2026-12-10 08:00 UTC (11:00 EAT).
        var dueUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        // Returned at 2026-12-10 20:30 UTC (23:30 EAT) — still Dec 10 in EAT!
        var returnTime = new DateTimeOffset(2026, 12, 10, 20, 30, 0, TimeSpan.Zero);

        var harness = CreateHarness(returnTime);
        var loan = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);

        var outcome = await harness.Service.ReturnBookAsync(loan.Id, "lib-1");

        Assert.True(outcome.Succeeded);
        Assert.Equal(0, outcome.Data!.DaysLateEat);
        Assert.Null(outcome.Data.CreatedFine);
        Assert.Empty(await harness.FineRepo.GetAllAsync());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookReturned>());
        Assert.Empty(harness.Publisher.PublishedEvents.OfType<FineCreated>());
    }

    [Fact]
    public async Task ReturnBook_OneDayLateInEat_ChargesKes20_AndPublishesBookReturnedAndFineCreated()
    {
        // Due 2026-12-10 08:00 UTC (2026-12-10 11:00 EAT).
        var dueUtc = new DateTime(2026, 12, 10, 8, 0, 0, DateTimeKind.Utc);
        // Returned 2026-12-10 21:30 UTC -> 2026-12-11 00:30 EAT (next calendar date in EAT = 1 day late!).
        var returnTime = new DateTimeOffset(2026, 12, 10, 21, 30, 0, TimeSpan.Zero);

        var harness = CreateHarness(returnTime);
        var loan = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);

        var outcome = await harness.Service.ReturnBookAsync(loan.Id, "lib-1");

        Assert.True(outcome.Succeeded);
        Assert.Equal(1, outcome.Data!.DaysLateEat);
        Assert.NotNull(outcome.Data.CreatedFine);
        Assert.Equal(20m, outcome.Data.CreatedFine!.Amount);
        Assert.Equal("KES", outcome.Data.CreatedFine.Currency);
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookReturned>());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<FineCreated>());
    }

    [Fact]
    public async Task ReturnBook_ManyDaysLate_ChargesDailyRatePerEatDay()
    {
        // Due 2026-12-01 10:00 UTC (13:00 EAT). Returned 2026-12-08 06:00 UTC (09:00 EAT) -> 7 EAT calendar days late.
        var dueUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);
        var returnTime = new DateTimeOffset(2026, 12, 8, 6, 0, 0, TimeSpan.Zero);

        var harness = CreateHarness(returnTime);
        var loan = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);

        var outcome = await harness.Service.ReturnBookAsync(loan.Id, "lib-1");

        Assert.True(outcome.Succeeded);
        Assert.Equal(7, outcome.Data!.DaysLateEat);
        Assert.Equal(140m, outcome.Data.CreatedFine!.Amount);
    }

    [Fact]
    public async Task ReturnBook_DoubleReturn_PreventsDuplicateCopyIncrementAndDuplicateFines()
    {
        var dueUtc = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var returnTime = new DateTimeOffset(2026, 12, 13, 10, 0, 0, TimeSpan.Zero); // 3 days late

        var harness = CreateHarness(returnTime);
        var loan = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);

        var results = await Task.WhenAll(
            harness.Service.ReturnBookAsync(loan.Id, "lib-1"),
            harness.Service.ReturnBookAsync(loan.Id, "lib-2"));

        Assert.Equal(1, results.Count(r => r.Succeeded));
        Assert.Equal(1, results.Count(r => !r.Succeeded));
        Assert.Equal(3, (await harness.BookRepo.GetByIdAsync("b1"))!.AvailableCopies);
        Assert.Single(await harness.FineRepo.GetAllAsync());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookReturned>());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<FineCreated>());
    }

    [Fact]
    public async Task ProcessOverdueLoans_PublishesBookOverdueOncePerLoanAcrossRepeatedChecks()
    {
        var start = new DateTimeOffset(2026, 12, 10, 10, 0, 0, TimeSpan.Zero);
        var harness = CreateHarness(start);
        var dueUtc = start.UtcDateTime.AddHours(2);
        await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);

        // Before due date: 0 overdue notifications.
        Assert.Equal(0, await harness.Service.ProcessOverdueLoansAsync());
        Assert.Empty(harness.Publisher.PublishedEvents.OfType<BookOverdue>());

        // Advance clock past due date: first check publishes BookOverdue once.
        harness.Clock.Advance(TimeSpan.FromHours(3));
        Assert.Equal(1, await harness.Service.ProcessOverdueLoansAsync());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookOverdue>());

        // Repeated hourly checks must NOT republish BookOverdue for the same loan.
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await harness.Service.ProcessOverdueLoansAsync());
        harness.Clock.Advance(TimeSpan.FromHours(1));
        Assert.Equal(0, await harness.Service.ProcessOverdueLoansAsync());
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookOverdue>());
    }

    [Fact]
    public async Task Fines_MarkPaidAndAdminWaive_SettleFineAndRequireAdminAndReason()
    {
        var dueUtc = new DateTime(2026, 12, 10, 10, 0, 0, DateTimeKind.Utc);
        var returnTime = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero); // 2 days late -> KES 40
        var harness = CreateHarness(returnTime);

        var loan1 = await harness.CreateActiveLoanAsync("s1", "b1", dueUtc);
        var loan2 = await harness.CreateActiveLoanAsync("s2", "b2", dueUtc);

        var f1 = (await harness.Service.ReturnBookAsync(loan1.Id, "lib-1")).Data!.CreatedFine!;
        var f2 = (await harness.Service.ReturnBookAsync(loan2.Id, "lib-1")).Data!.CreatedFine!;

        Assert.True(await harness.FineRepo.HasUnpaidByUserAsync("s1"));
        Assert.True((await harness.Service.MarkFinePaidAsync(f1.Id, "lib-1")).Succeeded);
        Assert.False(await harness.FineRepo.HasUnpaidByUserAsync("s1"));

        // Waiving requires a non-empty reason.
        Assert.False((await harness.Service.WaiveFineAsync(f2.Id, "admin-1", "  ")).Succeeded);
        Assert.True((await harness.Service.WaiveFineAsync(f2.Id, "admin-1", "Verified medical emergency.")).Succeeded);
        Assert.False(await harness.FineRepo.HasUnpaidByUserAsync("s2"));

        // Role check: only Admin can call FinesController.Waive.
        var waiveAuth = typeof(FinesController).GetMethod(nameof(FinesController.Waive))!.GetCustomAttribute<AuthorizeAttribute>();
        Assert.Equal(nameof(UserRole.Admin), waiveAuth?.Roles);
    }

    [Fact]
    public async Task SimulateOverdue_ReturnsNotFoundOutsideDevelopment()
    {
        var harness = CreateHarness(DateTimeOffset.UtcNow);
        var borrowService = new BorrowService(
            harness.BorrowRepo,
            harness.BookRepo,
            harness.UserRepo,
            harness.FineRepo,
            harness.LogRepo,
            harness.Publisher,
            NullLogger<BorrowService>.Instance,
            harness.Clock);

        var prodEnv = new StubEnvironment("Production");
        var controller = new BorrowingsController(borrowService, harness.Service, prodEnv);

        var result = await controller.SimulateOverdue("any-id");
        Assert.IsType<NotFoundResult>(result);
    }

    private static TestHarness CreateHarness(DateTimeOffset initialUtc)
    {
        var clock = new FakeTimeProvider(initialUtc);
        var borrowRepo = new InMemoryBorrowRequestRepository();
        var bookRepo = new InMemoryBookRepository();
        var userRepo = new InMemoryUserRepository();
        var fineRepo = new InMemoryFineRepository();
        var logRepo = new InMemoryActivityLogRepository();
        var publisher = new RecordingEventPublisher();

        var service = new ReturnAndFineService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            logRepo,
            publisher,
            clock,
            Options.Create(new FineSettings { DailyRateKes = 20m, Currency = "KES" }),
            NullLogger<ReturnAndFineService>.Instance);

        return new TestHarness(service, clock, borrowRepo, bookRepo, userRepo, fineRepo, logRepo, publisher);
    }

    private sealed class FakeTimeProvider : TimeProvider
    {
        private DateTimeOffset _utcNow;
        public FakeTimeProvider(DateTimeOffset utcNow) => _utcNow = utcNow.ToUniversalTime();
        public override DateTimeOffset GetUtcNow() => _utcNow;
        public void Advance(TimeSpan delta) => _utcNow = _utcNow.Add(delta);
    }

    private sealed class StubEnvironment : IWebHostEnvironment
    {
        public StubEnvironment(string environmentName) => EnvironmentName = environmentName;
        public string EnvironmentName { get; set; }
        public string ApplicationName { get; set; } = "LibraryManagementSystem.Web";
        public string WebRootPath { get; set; } = string.Empty;
        public IFileProvider WebRootFileProvider { get; set; } = new NullFileProvider();
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class TestHarness
    {
        public ReturnAndFineService Service { get; }
        public FakeTimeProvider Clock { get; }
        public InMemoryBorrowRequestRepository BorrowRepo { get; }
        public InMemoryBookRepository BookRepo { get; }
        public InMemoryUserRepository UserRepo { get; }
        public InMemoryFineRepository FineRepo { get; }
        public InMemoryActivityLogRepository LogRepo { get; }
        public RecordingEventPublisher Publisher { get; }

        public TestHarness(
            ReturnAndFineService service,
            FakeTimeProvider clock,
            InMemoryBorrowRequestRepository borrowRepo,
            InMemoryBookRepository bookRepo,
            InMemoryUserRepository userRepo,
            InMemoryFineRepository fineRepo,
            InMemoryActivityLogRepository logRepo,
            RecordingEventPublisher publisher)
        {
            Service = service;
            Clock = clock;
            BorrowRepo = borrowRepo;
            BookRepo = bookRepo;
            UserRepo = userRepo;
            FineRepo = fineRepo;
            LogRepo = logRepo;
            Publisher = publisher;
        }

        public async Task<BorrowRequest> CreateActiveLoanAsync(string studentId, string bookId, DateTime dueUtc)
        {
            await UserRepo.CreateAsync(new User { Id = studentId, FullName = $"Student {studentId}", Email = $"{studentId}@campus.edu", Role = UserRole.Student });
            var book = new Book { Id = bookId, Title = $"Book {bookId}", Author = "Author", Isbn = $"978-{bookId}" };
            book.SetCopies(3, 2);
            await BookRepo.CreateAsync(book);

            var req = new BorrowRequest
            {
                Id = $"req-{studentId}-{bookId}",
                UserId = studentId,
                BookId = bookId,
                Status = BorrowRequestStatus.Approved,
                RequestDateUtc = dueUtc.AddDays(-14),
                BorrowDateUtc = dueUtc.AddDays(-14),
                DueDateUtc = dueUtc
            };
            return await BorrowRepo.CreateAsync(req);
        }
    }

    private sealed class RecordingEventPublisher : IEventPublisher
    {
        public List<IDomainEvent> PublishedEvents { get; } = [];
        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default) where TEvent : IDomainEvent
        {
            lock (PublishedEvents) { PublishedEvents.Add(domainEvent); }
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryBookRepository : IBookRepository
    {
        private readonly Dictionary<string, Book> _books = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult(_books.GetValueOrDefault(id)); }
        }

        public Task<Book> CreateAsync(Book book, CancellationToken cancellationToken = default)
        {
            lock (_gate) { _books[book.Id] = book; return Task.FromResult(book); }
        }

        public Task<bool> TryIncrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_books.TryGetValue(bookId, out var book) || book.AvailableCopies >= book.TotalCopies)
                {
                    return Task.FromResult(false);
                }

                book.IncrementAvailableCopies();
                return Task.FromResult(true);
            }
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

    private sealed class InMemoryBorrowRequestRepository : IBorrowRequestRepository
    {
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult(_items.GetValueOrDefault(id)); }
        }

        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default)
        {
            lock (_gate) { _items[request.Id] = request; return Task.FromResult(request); }
        }

        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values
                    .Where(r => r.Status == BorrowRequestStatus.Approved && r.DueDateUtc.HasValue && r.DueDateUtc.Value < asOfUtc && r.OverdueNotifiedAtUtc is null)
                    .ToList());
            }
        }

        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var req) || req.Status != BorrowRequestStatus.Approved)
                {
                    return Task.FromResult(false);
                }

                req.Status = BorrowRequestStatus.Returned;
                req.ReturnDateUtc = returnDateUtc;
                req.ReturnedByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var req) || req.Status != BorrowRequestStatus.Approved || req.OverdueNotifiedAtUtc.HasValue)
                {
                    return Task.FromResult(false);
                }

                req.OverdueNotifiedAtUtc = notifiedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList()); }
        }

        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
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

    private sealed class InMemoryFineRepository : IFineRepository
    {
        private readonly Dictionary<string, Fine> _fines = new(StringComparer.Ordinal);
        private readonly Lock _gate = new();

        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default)
        {
            lock (_gate) { _fines[fine.Id] = fine; return Task.FromResult(fine); }
        }

        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult(_fines.GetValueOrDefault(id)); }
        }

        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult<IReadOnlyList<Fine>>(_fines.Values.ToList()); }
        }

        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult(_fines.Values.FirstOrDefault(f => f.BorrowRequestId == borrowRequestId)); }
        }

        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate) { return Task.FromResult(_fines.Values.Any(f => f.UserId == userId && !f.IsPaid && !f.IsWaived)); }
        }

        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_fines.TryGetValue(fineId, out var fine) || fine.IsPaid || fine.IsWaived) return Task.FromResult(false);
                fine.IsPaid = true;
                fine.PaidAtUtc = paidAtUtc;
                fine.PaidByUserId = librarianUserId;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_fines.TryGetValue(fineId, out var fine) || fine.IsPaid || fine.IsWaived) return Task.FromResult(false);
                fine.IsWaived = true;
                fine.WaiveReason = reason;
                fine.WaivedAtUtc = waivedAtUtc;
                fine.WaivedByUserId = adminUserId;
                return Task.FromResult(true);
            }
        }

        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(true);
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
