using System.Reflection;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Events;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;

namespace LibraryManagementSystem.Tests;

public class Part7BorrowAndApprovalTests
{
    [Fact]
    public async Task RequestBorrow_SucceedsAndPublishesBookRequested_AndStudentCanCancelPending()
    {
        var harness = CreateHarness();
        var student = await harness.AddStudentAsync("s1", "Maya Patel", "maya@campus.edu");
        var book = await harness.AddBookAsync("b1", "Clean Code", totalCopies: 3, availableCopies: 3);

        var now = new DateTime(2026, 12, 16, 8, 0, 0, DateTimeKind.Utc);
        var requested = await harness.Service.RequestBorrowAsync(student.Id, book.Id, now);

        Assert.True(requested.Succeeded);
        Assert.Equal(BorrowRequestStatus.Pending, requested.Data!.Status);
        Assert.Equal(DateTimeKind.Utc, requested.Data.RequestDateUtc.Kind);
        Assert.Single(harness.Publisher.PublishedEvents.OfType<BookRequested>());

        // Cancel pending request succeeds -> Cancelled status.
        var cancelled = await harness.Service.CancelRequestAsync(requested.Data.Id, student.Id, now.AddMinutes(5));
        Assert.True(cancelled.Succeeded);

        var stored = await harness.BorrowRepo.GetByIdAsync(requested.Data.Id);
        Assert.Equal(BorrowRequestStatus.Cancelled, stored!.Status);

        // Cannot cancel a second time once already Cancelled.
        var cancelAgain = await harness.Service.CancelRequestAsync(requested.Data.Id, student.Id, now.AddMinutes(6));
        Assert.False(cancelAgain.Succeeded);
    }

    [Fact]
    public async Task RequestBorrow_EnforcesMaxThreeActiveOrPending_AndNoDuplicatesForSameBook()
    {
        var harness = CreateHarness();
        var student = await harness.AddStudentAsync("s1", "Maya Patel", "maya@campus.edu");
        var b1 = await harness.AddBookAsync("b1", "Book 1", 2, 2);
        var b2 = await harness.AddBookAsync("b2", "Book 2", 2, 2);
        var b3 = await harness.AddBookAsync("b3", "Book 3", 2, 2);
        var b4 = await harness.AddBookAsync("b4", "Book 4", 2, 2);

        Assert.True((await harness.Service.RequestBorrowAsync(student.Id, b1.Id)).Succeeded);

        // Duplicate request for b1 while Pending must fail.
        var duplicate = await harness.Service.RequestBorrowAsync(student.Id, b1.Id);
        Assert.False(duplicate.Succeeded);

        Assert.True((await harness.Service.RequestBorrowAsync(student.Id, b2.Id)).Succeeded);
        Assert.True((await harness.Service.RequestBorrowAsync(student.Id, b3.Id)).Succeeded);

        // 4th active/pending request must fail.
        var fourth = await harness.Service.RequestBorrowAsync(student.Id, b4.Id);
        Assert.False(fourth.Succeeded);
    }

    [Fact]
    public async Task RequestBorrow_BlocksDeactivatedStudent_OverdueLoan_AndUnpaidFine()
    {
        var harness = CreateHarness();
        var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var book = await harness.AddBookAsync("b1", "DDD", 3, 3);

        // 1. Deactivated student
        var inactiveStudent = await harness.AddStudentAsync("s-inactive", "Inactive", "inactive@campus.edu", isActive: false);
        var inactiveRes = await harness.Service.RequestBorrowAsync(inactiveStudent.Id, book.Id, now);
        Assert.False(inactiveRes.Succeeded);

        // 2. Student with overdue loan
        var overdueStudent = await harness.AddStudentAsync("s-overdue", "Overdue", "overdue@campus.edu");
        var oldBook = await harness.AddBookAsync("b-old", "Old Book", 2, 1);
        await harness.BorrowRepo.CreateAsync(new BorrowRequest
        {
            UserId = overdueStudent.Id,
            BookId = oldBook.Id,
            Status = BorrowRequestStatus.Approved,
            BorrowDateUtc = now.AddDays(-20),
            DueDateUtc = now.AddDays(-6)
        });
        var overdueRes = await harness.Service.RequestBorrowAsync(overdueStudent.Id, book.Id, now);
        Assert.False(overdueRes.Succeeded);

        // 3. Student with unpaid fine
        var finedStudent = await harness.AddStudentAsync("s-fined", "Fined", "fined@campus.edu");
        var fine = await harness.FineRepo.CreateAsync(new Fine
        {
            UserId = finedStudent.Id,
            BorrowRequestId = "br-1",
            Amount = 5.00m,
            Reason = "Late return",
            IsPaid = false
        });
        var finedRes = await harness.Service.RequestBorrowAsync(finedStudent.Id, book.Id, now);
        Assert.False(finedRes.Succeeded);

        // Once fine is paid, request succeeds.
        fine.IsPaid = true;
        await harness.FineRepo.UpdateAsync(fine);
        Assert.True((await harness.Service.RequestBorrowAsync(finedStudent.Id, book.Id, now)).Succeeded);
    }

    [Fact]
    public async Task ApproveAndReject_SetDatesCopiesReason_AndPublishEvents()
    {
        var harness = CreateHarness();
        var s1 = await harness.AddStudentAsync("s1", "Maya", "maya@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Daniel", "daniel@campus.edu");
        var book = await harness.AddBookAsync("b1", "Clean Architecture", 2, 2);

        var now = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var r1 = (await harness.Service.RequestBorrowAsync(s1.Id, book.Id, now)).Data!;
        var r2 = (await harness.Service.RequestBorrowAsync(s2.Id, book.Id, now)).Data!;

        // Approve r1 -> BorrowDateUtc = now, DueDateUtc = now + 14 days, AvailableCopies = 1
        var approveResult = await harness.Service.ApproveRequestAsync(r1.Id, "lib-1", now);
        Assert.True(approveResult.Succeeded);
        Assert.Equal(BorrowRequestStatus.Approved, approveResult.Data!.Status);
        Assert.Equal(now, approveResult.Data.BorrowDateUtc);
        Assert.Equal(now.AddDays(14), approveResult.Data.DueDateUtc);
        Assert.Equal(1, (await harness.BookRepo.GetByIdAsync(book.Id))!.AvailableCopies);
        Assert.Single(harness.Publisher.PublishedEvents.OfType<RequestApproved>());

        // Reject without reason fails
        Assert.False((await harness.Service.RejectRequestAsync(r2.Id, "lib-1", "   ", now)).Succeeded);

        // Reject with reason succeeds and does not touch copies
        var rejectResult = await harness.Service.RejectRequestAsync(r2.Id, "lib-1", "Reference copy held for exam week.", now);
        Assert.True(rejectResult.Succeeded);
        var rejected = await harness.BorrowRepo.GetByIdAsync(r2.Id);
        Assert.Equal(BorrowRequestStatus.Rejected, rejected!.Status);
        Assert.Equal("Reference copy held for exam week.", rejected.RejectionReason);
        Assert.Equal(1, (await harness.BookRepo.GetByIdAsync(book.Id))!.AvailableCopies);
        Assert.Single(harness.Publisher.PublishedEvents.OfType<RequestRejected>());
    }

    [Fact]
    public async Task ConcurrentApprovals_PreventTwoApprovalsTakingLastCopy_AndPreventDoubleProcessing()
    {
        // Case A: 1 copy left, two different students' pending requests approved simultaneously.
        var harness = CreateHarness();
        var s1 = await harness.AddStudentAsync("s1", "Maya", "maya@campus.edu");
        var s2 = await harness.AddStudentAsync("s2", "Daniel", "daniel@campus.edu");
        var lastCopyBook = await harness.AddBookAsync("b-last", "Last Copy Book", totalCopies: 1, availableCopies: 1);

        var req1 = (await harness.Service.RequestBorrowAsync(s1.Id, lastCopyBook.Id)).Data!;
        var req2 = (await harness.Service.RequestBorrowAsync(s2.Id, lastCopyBook.Id)).Data!;

        var results = await Task.WhenAll(
            harness.Service.ApproveRequestAsync(req1.Id, "lib-1"),
            harness.Service.ApproveRequestAsync(req2.Id, "lib-2"));

        Assert.Equal(1, results.Count(r => r.Succeeded));
        Assert.Equal(1, results.Count(r => !r.Succeeded));
        Assert.Equal(0, (await harness.BookRepo.GetByIdAsync(lastCopyBook.Id))!.AvailableCopies);

        // Case B: Same request approved twice concurrently with 5 copies available.
        var multiBook = await harness.AddBookAsync("b-multi", "Multi Copy Book", totalCopies: 5, availableCopies: 5);
        var reqSame = (await harness.Service.RequestBorrowAsync(s1.Id, multiBook.Id)).Data!;

        var doubleApprove = await Task.WhenAll(
            harness.Service.ApproveRequestAsync(reqSame.Id, "lib-1"),
            harness.Service.ApproveRequestAsync(reqSame.Id, "lib-2"));

        Assert.Equal(1, doubleApprove.Count(r => r.Succeeded));
        Assert.Equal(1, doubleApprove.Count(r => !r.Succeeded));
        Assert.Equal(4, (await harness.BookRepo.GetByIdAsync(multiBook.Id))!.AvailableCopies);
    }

    [Fact]
    public void TimeZoneHelper_ConvertsUtcToEastAfricaTime()
    {
        var utc = new DateTime(2026, 12, 16, 10, 30, 0, DateTimeKind.Utc);

        var eat = TimeZoneHelper.ToEastAfricaTime(utc);
        var formatted = TimeZoneHelper.FormatEastAfrica(utc, "yyyy-MM-dd HH:mm");

        Assert.Equal(13, eat.Hour);
        Assert.Equal(30, eat.Minute);
        Assert.Equal("2026-12-16 13:30 EAT", formatted);
    }

    [Fact]
    public void BorrowingsController_ProtectsStudentAndLibrarianActionsByRole()
    {
        foreach (var studentMethod in new[] { nameof(BorrowingsController.MyBooks), nameof(BorrowingsController.RequestBorrow), nameof(BorrowingsController.Cancel) })
        {
            var attr = typeof(BorrowingsController).GetMethod(studentMethod)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.Equal(nameof(UserRole.Student), attr?.Roles);
        }

        var staffRoles = $"{nameof(UserRole.Librarian)},{nameof(UserRole.Admin)}";
        foreach (var staffMethod in new[] { nameof(BorrowingsController.Pending), nameof(BorrowingsController.Approve), nameof(BorrowingsController.Reject) })
        {
            var attr = typeof(BorrowingsController).GetMethod(staffMethod)!.GetCustomAttribute<AuthorizeAttribute>();
            Assert.Equal(staffRoles, attr?.Roles);
        }
    }

    private static TestHarness CreateHarness()
    {
        var borrowRepo = new ConcurrentBorrowRequestRepository();
        var bookRepo = new ConcurrentBookRepository();
        var userRepo = new InMemoryUserRepository();
        var fineRepo = new InMemoryFineRepository();
        var logRepo = new InMemoryActivityLogRepository();
        var publisher = new RecordingEventPublisher();

        var service = new BorrowService(
            borrowRepo,
            bookRepo,
            userRepo,
            fineRepo,
            logRepo,
            publisher,
            NullLogger<BorrowService>.Instance);

        return new TestHarness(service, borrowRepo, bookRepo, userRepo, fineRepo, publisher);
    }

    private sealed class TestHarness
    {
        public BorrowService Service { get; }
        public ConcurrentBorrowRequestRepository BorrowRepo { get; }
        public ConcurrentBookRepository BookRepo { get; }
        public InMemoryUserRepository UserRepo { get; }
        public InMemoryFineRepository FineRepo { get; }
        public RecordingEventPublisher Publisher { get; }

        public TestHarness(
            BorrowService service,
            ConcurrentBorrowRequestRepository borrowRepo,
            ConcurrentBookRepository bookRepo,
            InMemoryUserRepository userRepo,
            InMemoryFineRepository fineRepo,
            RecordingEventPublisher publisher)
        {
            Service = service;
            BorrowRepo = borrowRepo;
            BookRepo = bookRepo;
            UserRepo = userRepo;
            FineRepo = fineRepo;
            Publisher = publisher;
        }

        public Task<User> AddStudentAsync(string id, string name, string email, bool isActive = true)
            => UserRepo.CreateAsync(new User { Id = id, FullName = name, Email = email, Role = UserRole.Student, IsActive = isActive });

        public Task<Book> AddBookAsync(string id, string title, int totalCopies, int availableCopies)
        {
            var book = new Book { Id = id, Title = title, Author = "Author", Isbn = $"978-{id}", Category = "CS" };
            book.SetCopies(totalCopies, availableCopies);
            return BookRepo.CreateAsync(book);
        }
    }

    private sealed class RecordingEventPublisher : IEventPublisher
    {
        public List<IDomainEvent> PublishedEvents { get; } = [];

        public Task PublishAsync<TEvent>(TEvent domainEvent, CancellationToken cancellationToken = default)
            where TEvent : IDomainEvent
        {
            lock (PublishedEvents)
            {
                PublishedEvents.Add(domainEvent);
            }
            return Task.CompletedTask;
        }
    }

    private sealed class ConcurrentBookRepository : IBookRepository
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

        public Task<bool> TryDecrementAvailableCopiesAsync(string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_books.TryGetValue(bookId, out var book) || book.IsArchived || book.AvailableCopies <= 0)
                {
                    return Task.FromResult(false);
                }

                book.DecrementAvailableCopies();
                return Task.FromResult(true);
            }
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

        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult<Book?>(null);
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>([]);
        public Task<PagedResult<Book>> SearchPagedAsync(string? query = null, string? category = null, bool? onlyAvailable = null, bool includeArchived = false, BookSortOption sortBy = BookSortOption.TitleAsc, int page = 1, int pageSize = 9, CancellationToken cancellationToken = default) => Task.FromResult(new PagedResult<Book>([], 0, 1, pageSize));
        public Task<IReadOnlyList<string>> GetCategoriesAsync(bool includeArchived = false, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);
        public Task<bool> UpdateAsync(Book book, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountAsync(CancellationToken cancellationToken = default) => Task.FromResult((long)_books.Count);
    }

    private sealed class ConcurrentBorrowRequestRepository : IBorrowRequestRepository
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

        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult((long)_items.Values.Count(r =>
                    r.UserId == userId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved));
            }
        }

        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(_items.Values.Any(r =>
                    r.UserId == userId && r.BookId == bookId && r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved));
            }
        }

        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                return Task.FromResult(_items.Values.Any(r => r.UserId == userId && r.IsOverdueAt(asOfUtc)));
            }
        }

        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var req) || req.Status != BorrowRequestStatus.Pending)
                {
                    return Task.FromResult(false);
                }

                req.Status = BorrowRequestStatus.Approved;
                req.BorrowDateUtc = borrowDateUtc;
                req.DueDateUtc = dueDateUtc;
                req.ReviewedByUserId = reviewerUserId;
                req.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var req) || req.Status != BorrowRequestStatus.Pending)
                {
                    return Task.FromResult(false);
                }

                req.Status = BorrowRequestStatus.Rejected;
                req.RejectionReason = reason;
                req.ReviewedByUserId = reviewerUserId;
                req.ReviewedAtUtc = reviewedAtUtc;
                return Task.FromResult(true);
            }
        }

        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default)
        {
            lock (_gate)
            {
                if (!_items.TryGetValue(requestId, out var req) || req.UserId != studentUserId || req.Status != BorrowRequestStatus.Pending)
                {
                    return Task.FromResult(false);
                }

                req.Status = BorrowRequestStatus.Cancelled;
                req.CancelledAtUtc = cancelledAtUtc;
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
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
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
        private readonly List<Fine> _fines = [];
        public Task<Fine> CreateAsync(Fine fine, CancellationToken cancellationToken = default) { _fines.Add(fine); return Task.FromResult(fine); }
        public Task<bool> HasUnpaidByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(_fines.Any(f => f.UserId == userId && !f.IsPaid));
        public Task<bool> UpdateAsync(Fine fine, CancellationToken cancellationToken = default) => Task.FromResult(true);
        public Task<Fine?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<IReadOnlyList<Fine>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<IReadOnlyList<Fine>> GetUnpaidByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Fine>>([]);
        public Task<Fine?> GetByBorrowRequestIdAsync(string borrowRequestId, CancellationToken cancellationToken = default) => Task.FromResult<Fine?>(null);
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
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
