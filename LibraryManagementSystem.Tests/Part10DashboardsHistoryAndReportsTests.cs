using System.Security.Claims;
using System.Text;
using LibraryManagementSystem.Web.Controllers;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Services;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Tests;

public class Part10DashboardsHistoryAndReportsTests
{
    [Fact]
    public async Task StudentDashboard_ReturnsRealLoansDueDatesPendingRequestsAndUnpaidFines()
    {
        var utcNow = new DateTime(2026, 12, 16, 10, 0, 0, DateTimeKind.Utc);
        var (service, users, books, requests, fines) = CreateService(utcNow);

        var student = new User { Id = "stu-1", FullName = "Amina Otieno", Email = "amina@uni.ac.ke", Role = UserRole.Student };
        var otherStudent = new User { Id = "stu-2", FullName = "Brian Kip", Email = "brian@uni.ac.ke", Role = UserRole.Student };
        await users.CreateAsync(student);
        await users.CreateAsync(otherStudent);

        var book1 = new Book { Id = "bk-1", Title = "Clean Architecture", Author = "Robert C. Martin", Isbn = "978-0134494166", TotalCopies = 4, AvailableCopies = 2 };
        var book2 = new Book { Id = "bk-2", Title = "MongoDB Essentials", Author = "Jane Doe", Isbn = "978-1111111111", TotalCopies = 3, AvailableCopies = 3 };
        await books.CreateAsync(book1);
        await books.CreateAsync(book2);

        // Student's active loan (due Dec 20 UTC = Dec 20 EAT)
        var loan = new BorrowRequest
        {
            Id = "req-1",
            BookId = book1.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Approved,
            RequestDateUtc = utcNow.AddDays(-5),
            BorrowDateUtc = utcNow.AddDays(-4),
            DueDateUtc = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc)
        };
        // Student's pending request
        var pending = new BorrowRequest
        {
            Id = "req-2",
            BookId = book2.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Pending,
            RequestDateUtc = utcNow.AddHours(-2)
        };
        // Returned historical loan with unpaid fine
        var returned = new BorrowRequest
        {
            Id = "req-3",
            BookId = book1.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Returned,
            RequestDateUtc = utcNow.AddDays(-20),
            BorrowDateUtc = utcNow.AddDays(-19),
            DueDateUtc = utcNow.AddDays(-10),
            ReturnDateUtc = utcNow.AddDays(-7)
        };
        // Other student's records must NOT bleed into Amina's dashboard
        var otherLoan = new BorrowRequest
        {
            Id = "req-other",
            BookId = book2.Id,
            UserId = otherStudent.Id,
            Status = BorrowRequestStatus.Approved,
            RequestDateUtc = utcNow.AddDays(-3),
            BorrowDateUtc = utcNow.AddDays(-2),
            DueDateUtc = utcNow.AddDays(-1)
        };

        await requests.CreateAsync(loan);
        await requests.CreateAsync(pending);
        await requests.CreateAsync(returned);
        await requests.CreateAsync(otherLoan);

        await fines.CreateAsync(new Fine
        {
            Id = "fine-1",
            BorrowRequestId = returned.Id,
            UserId = student.Id,
            Amount = 60m,
            Reason = "Returned 3 days late",
            IsPaid = false,
            IssuedAtUtc = utcNow.AddDays(-7)
        });
        await fines.CreateAsync(new Fine
        {
            Id = "fine-paid",
            BorrowRequestId = returned.Id,
            UserId = student.Id,
            Amount = 20m,
            Reason = "Old settled fine",
            IsPaid = true,
            IssuedAtUtc = utcNow.AddDays(-30)
        });

        var vm = await service.GetStudentDashboardAsync(student.Id);

        Assert.Equal("Amina Otieno", vm.StudentName);
        Assert.Single(vm.CurrentLoans);
        Assert.Single(vm.PendingRequests);
        Assert.Single(vm.UnpaidFines);
        Assert.Equal(60m, vm.TotalUnpaidFinesKes);
        Assert.Equal("1", vm.Stats.First(s => s.Title == "Current Loans").Value);
        Assert.Equal("1", vm.Stats.First(s => s.Title == "Pending Requests").Value);
        Assert.Equal("KES 60.00", vm.Stats.First(s => s.Title == "Unpaid Fines").Value);
        Assert.Equal("Dec 20, 2026", vm.Stats.First(s => s.Title == "Next Due Date").Value);
    }

    [Fact]
    public async Task LibrarianDashboard_CountsPendingActiveOverdueAndTodaysReturnsInEastAfricaTime()
    {
        // 2026-12-16 01:30 EAT is 2026-12-15 22:30 UTC!
        var utcNow = new DateTime(2026, 12, 15, 22, 30, 0, DateTimeKind.Utc);
        var (service, users, books, requests, _) = CreateService(utcNow);

        var student = new User { Id = "stu-1", FullName = "Amina", Email = "amina@uni.ac.ke" };
        var book = new Book { Id = "bk-1", Title = "Systems Design", Author = "Alex Xu", Isbn = "978-1", TotalCopies = 5, AvailableCopies = 3 };
        await users.CreateAsync(student);
        await books.CreateAsync(book);

        // Pending
        await requests.CreateAsync(new BorrowRequest { Id = "r1", BookId = book.Id, UserId = student.Id, Status = BorrowRequestStatus.Pending, RequestDateUtc = utcNow.AddHours(-1) });
        // Active on-time
        await requests.CreateAsync(new BorrowRequest { Id = "r2", BookId = book.Id, UserId = student.Id, Status = BorrowRequestStatus.Approved, BorrowDateUtc = utcNow.AddDays(-2), DueDateUtc = utcNow.AddDays(5) });
        // Active overdue
        await requests.CreateAsync(new BorrowRequest { Id = "r3", BookId = book.Id, UserId = student.Id, Status = BorrowRequestStatus.Approved, BorrowDateUtc = utcNow.AddDays(-16), DueDateUtc = utcNow.AddDays(-2) });
        // Returned TODAY in EAT (2026-12-15 21:15 UTC == 2026-12-16 00:15 EAT)
        await requests.CreateAsync(new BorrowRequest
        {
            Id = "r4",
            BookId = book.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Returned,
            BorrowDateUtc = utcNow.AddDays(-6),
            DueDateUtc = utcNow.AddDays(1),
            ReturnDateUtc = new DateTime(2026, 12, 15, 21, 15, 0, DateTimeKind.Utc)
        });
        // Returned YESTERDAY in EAT (2026-12-15 20:55 UTC == 2026-12-15 23:55 EAT)
        await requests.CreateAsync(new BorrowRequest
        {
            Id = "r5",
            BookId = book.Id,
            UserId = student.Id,
            Status = BorrowRequestStatus.Returned,
            BorrowDateUtc = utcNow.AddDays(-8),
            DueDateUtc = utcNow.AddDays(-1),
            ReturnDateUtc = new DateTime(2026, 12, 15, 20, 55, 0, DateTimeKind.Utc)
        });

        var vm = await service.GetLibrarianDashboardAsync();

        Assert.Equal("1", vm.Stats.First(s => s.Title == "Pending Requests").Value);
        Assert.Equal("2", vm.Stats.First(s => s.Title == "Active Loans").Value);
        Assert.Equal("1", vm.Stats.First(s => s.Title == "Overdue Loans").Value);
        Assert.Equal("1", vm.Stats.First(s => s.Title == "Today's Returns").Value);
        Assert.Single(vm.TodaysReturns);
        Assert.Equal("r4", vm.TodaysReturns[0].Id);
    }

    [Fact]
    public async Task AdminDashboard_ComputesTotalsMonthlyChartAndMostBorrowedBooks()
    {
        var utcNow = new DateTime(2026, 12, 16, 9, 0, 0, DateTimeKind.Utc);
        var (service, users, books, requests, fines) = CreateService(utcNow);

        await users.CreateAsync(new User { Id = "u1", FullName = "Admin", Role = UserRole.Admin, IsActive = true });
        await users.CreateAsync(new User { Id = "u2", FullName = "Student A", Role = UserRole.Student, IsActive = true });
        await users.CreateAsync(new User { Id = "u3", FullName = "Student B", Role = UserRole.Student, IsActive = false });

        await books.CreateAsync(new Book { Id = "b1", Title = "Popular Book", Author = "A1", TotalCopies = 4, AvailableCopies = 2 });
        await books.CreateAsync(new Book { Id = "b2", Title = "Second Book", Author = "A2", TotalCopies = 2, AvailableCopies = 2 });
        await books.CreateAsync(new Book { Id = "b3", Title = "Archived Book", Author = "A3", TotalCopies = 1, AvailableCopies = 1, IsArchived = true });

        // 2 borrows of b1 in Dec 2026 EAT, 1 borrow of b2 in Nov 2026 EAT, plus 1 rejected request (excluded from loan totals)
        await requests.CreateAsync(new BorrowRequest { Id = "l1", BookId = "b1", UserId = "u2", Status = BorrowRequestStatus.Approved, BorrowDateUtc = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), DueDateUtc = utcNow.AddDays(5) });
        await requests.CreateAsync(new BorrowRequest { Id = "l2", BookId = "b1", UserId = "u3", Status = BorrowRequestStatus.Returned, BorrowDateUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), ReturnDateUtc = utcNow.AddDays(-2) });
        await requests.CreateAsync(new BorrowRequest { Id = "l3", BookId = "b2", UserId = "u2", Status = BorrowRequestStatus.Returned, BorrowDateUtc = new DateTime(2026, 11, 15, 10, 0, 0, DateTimeKind.Utc), ReturnDateUtc = new DateTime(2026, 11, 25, 10, 0, 0, DateTimeKind.Utc) });
        await requests.CreateAsync(new BorrowRequest { Id = "l4", BookId = "b2", UserId = "u2", Status = BorrowRequestStatus.Rejected, RequestDateUtc = utcNow });

        await fines.CreateAsync(new Fine { Id = "f1", BorrowRequestId = "l2", UserId = "u3", Amount = 40m, IsPaid = false, IssuedAtUtc = utcNow.AddDays(-2) });
        await fines.CreateAsync(new Fine { Id = "f2", BorrowRequestId = "l3", UserId = "u2", Amount = 60m, IsPaid = true, IssuedAtUtc = utcNow.AddDays(-20) });

        var vm = await service.GetAdminDashboardAsync();

        Assert.Equal("3", vm.Stats.First(s => s.Title == "Total Users").Value);
        Assert.Equal("2", vm.Stats.First(s => s.Title == "Total Books").Value);
        Assert.Equal("3", vm.Stats.First(s => s.Title == "Total Loans").Value);
        Assert.Equal("KES 100.00", vm.Stats.First(s => s.Title == "Total Fines").Value);

        Assert.Equal(6, vm.MonthlyBorrowingLabels.Count);
        Assert.Equal("Nov 2026", vm.MonthlyBorrowingLabels[4]);
        Assert.Equal(1, vm.MonthlyBorrowingCounts[4]);
        Assert.Equal("Dec 2026", vm.MonthlyBorrowingLabels[5]);
        Assert.Equal(2, vm.MonthlyBorrowingCounts[5]);

        Assert.Equal(2, vm.MostBorrowedBooks.Count);
        Assert.Equal("Popular Book", vm.MostBorrowedBooks[0].Title);
        Assert.Equal(2, vm.MostBorrowedBooks[0].BorrowCount);
    }

    [Fact]
    public async Task BorrowingHistory_EnforcesStudentOwnershipAndEatDateAndStatusFilters()
    {
        var utcNow = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var (service, users, books, requests, _) = CreateService(utcNow);

        await users.CreateAsync(new User { Id = "stu-1", FullName = "Alice", Email = "alice@uni.ac.ke" });
        await users.CreateAsync(new User { Id = "stu-2", FullName = "Bob", Email = "bob@uni.ac.ke" });
        await books.CreateAsync(new Book { Id = "bk-1", Title = "C# in Depth", Author = "Jon Skeet", Isbn = "978-1" });

        // 2026-12-10 22:00 UTC is 2026-12-11 01:00 EAT
        await requests.CreateAsync(new BorrowRequest
        {
            Id = "s1-dec11",
            BookId = "bk-1",
            UserId = "stu-1",
            Status = BorrowRequestStatus.Approved,
            RequestDateUtc = new DateTime(2026, 12, 10, 22, 0, 0, DateTimeKind.Utc),
            BorrowDateUtc = new DateTime(2026, 12, 10, 22, 5, 0, DateTimeKind.Utc),
            DueDateUtc = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc) // Overdue as of Dec 16
        });
        await requests.CreateAsync(new BorrowRequest
        {
            Id = "s1-dec15",
            BookId = "bk-1",
            UserId = "stu-1",
            Status = BorrowRequestStatus.Returned,
            RequestDateUtc = new DateTime(2026, 12, 15, 9, 0, 0, DateTimeKind.Utc),
            ReturnDateUtc = new DateTime(2026, 12, 15, 16, 0, 0, DateTimeKind.Utc)
        });
        await requests.CreateAsync(new BorrowRequest
        {
            Id = "s2-dec11",
            BookId = "bk-1",
            UserId = "stu-2",
            Status = BorrowRequestStatus.Approved,
            RequestDateUtc = new DateTime(2026, 12, 10, 22, 0, 0, DateTimeKind.Utc),
            DueDateUtc = new DateTime(2026, 12, 24, 12, 0, 0, DateTimeKind.Utc)
        });

        // Student view: sees ONLY stu-1 records even without filter
        var studentPage = await service.GetBorrowingHistoryAsync(
            "stu-1",
            isStaff: false,
            fromDate: new DateOnly(2026, 12, 11),
            toDate: new DateOnly(2026, 12, 11),
            statusFilter: "Overdue",
            query: null);

        Assert.Single(studentPage.Results.Items);
        Assert.Equal("s1-dec11", studentPage.Results.Items[0].Id);
        Assert.False(studentPage.IsStaffView);

        // Staff view: sees both stu-1 and stu-2 on Dec 11 EAT when status=All
        var staffPage = await service.GetBorrowingHistoryAsync(
            "lib-1",
            isStaff: true,
            fromDate: new DateOnly(2026, 12, 11),
            toDate: new DateOnly(2026, 12, 11),
            statusFilter: "All",
            query: null);

        Assert.Equal(2, staffPage.Results.TotalCount);
        Assert.True(staffPage.IsStaffView);
    }

    [Fact]
    public async Task Reports_DateFiltersAndCsvFormulaInjectionProtection_WorkCorrectly()
    {
        var utcNow = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
        var (service, users, books, requests, fines) = CreateService(utcNow);

        await users.CreateAsync(new User { Id = "stu-1", FullName = "=cmd|' /C calc'!A0", Email = "evil@uni.ac.ke" });
        await books.CreateAsync(new Book { Id = "bk-1", Title = "+SUM(1,2)", Author = "@Author", Isbn = "-1234" });

        await requests.CreateAsync(new BorrowRequest
        {
            Id = "req-1",
            BookId = "bk-1",
            UserId = "stu-1",
            Status = BorrowRequestStatus.Approved,
            RequestDateUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            BorrowDateUtc = new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc),
            DueDateUtc = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc) // 2 days late in EAT
        });

        await fines.CreateAsync(new Fine
        {
            Id = "fine-1",
            BorrowRequestId = "req-1",
            UserId = "stu-1",
            Amount = 80m,
            Reason = "\t=IMPORTXML(...)",
            IsPaid = false,
            IssuedAtUtc = new DateTime(2026, 12, 15, 10, 0, 0, DateTimeKind.Utc)
        });

        var overdueReport = await service.GetReportAsync(
            ReportTab.Overdue,
            new DateOnly(2026, 12, 14),
            new DateOnly(2026, 12, 14),
            statusFilter: null);

        Assert.Single(overdueReport.OverdueRows);
        Assert.Equal(2, overdueReport.OverdueRows[0].DaysLate);
        Assert.Equal(40m, overdueReport.OverdueRows[0].AccruedFineKes);

        var (csvBytes, fileName) = await service.ExportReportCsvAsync(
            ReportTab.Fines,
            new DateOnly(2026, 12, 15),
            new DateOnly(2026, 12, 15),
            statusFilter: "Unpaid");

        var csvText = Encoding.UTF8.GetString(csvBytes);
        Assert.EndsWith(".csv", fileName, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'=cmd|' /C calc'!A0", csvText);
        Assert.Contains("'+SUM(1,2)", csvText);
        Assert.Contains("'\t=IMPORTXML(...)", csvText);

        Assert.Equal("'=1+1", CsvExportHelper.SanitizeCell("=1+1"));
        Assert.Equal("'+1+1", CsvExportHelper.SanitizeCell("+1+1"));
        Assert.Equal("'-1+1", CsvExportHelper.SanitizeCell("-1+1"));
        Assert.Equal("'@SUM", CsvExportHelper.SanitizeCell("@SUM"));
        Assert.Equal("'\tcmd", CsvExportHelper.SanitizeCell("\tcmd"));
        Assert.Equal("'\rcmd", CsvExportHelper.SanitizeCell("\rcmd"));
        Assert.Equal("'  =1+1", CsvExportHelper.SanitizeCell("  =1+1"));
    }

    [Fact]
    public async Task AccessRules_ReportsRestrictedToStaffAndHistoryRequiresAuth()
    {
        var reportsAuthorize = typeof(ReportsController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .OfType<AuthorizeAttribute>()
            .FirstOrDefault();

        Assert.NotNull(reportsAuthorize);
        Assert.Equal("Librarian,Admin", reportsAuthorize.Roles);

        var historyAuthorize = typeof(HistoryController)
            .GetCustomAttributes(typeof(AuthorizeAttribute), inherit: true)
            .OfType<AuthorizeAttribute>()
            .FirstOrDefault();

        Assert.NotNull(historyAuthorize);
        Assert.Null(historyAuthorize.Roles);

        // HistoryController returns Challenge if ClaimTypes.NameIdentifier is absent
        var (service, _, _, _, _) = CreateService(DateTime.UtcNow);
        var historyController = new HistoryController(service)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext { User = new ClaimsPrincipal(new ClaimsIdentity()) }
            }
        };

        var result = await historyController.Index();
        Assert.IsType<ChallengeResult>(result);
    }

    private static (
        DashboardAndReportService Service,
        InMemoryUserRepository Users,
        InMemoryBookRepository Books,
        InMemoryBorrowRequestRepository Requests,
        InMemoryFineRepository Fines) CreateService(DateTime utcNow)
    {
        var users = new InMemoryUserRepository();
        var books = new InMemoryBookRepository();
        var requests = new InMemoryBorrowRequestRepository();
        var fines = new InMemoryFineRepository();

        var service = new DashboardAndReportService(
            requests,
            books,
            users,
            fines,
            new FixedTimeProvider(utcNow),
            Options.Create(new FineSettings { DailyRateKes = 20m, Currency = "KES" }));

        return (service, users, books, requests, fines);
    }

    private sealed class FixedTimeProvider(DateTime utcNow) : TimeProvider
    {
        private readonly DateTimeOffset _now = new(DateTime.SpecifyKind(utcNow, DateTimeKind.Utc));
        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class InMemoryUserRepository : IUserRepository
    {
        private readonly Dictionary<string, User> _items = new(StringComparer.Ordinal);
        public Task<User?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<User?> GetByEmailAsync(string email, CancellationToken cancellationToken = default) => Task.FromResult(_items.Values.FirstOrDefault(u => u.Email == email));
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
        public Task<Book?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<Book?> GetByIsbnAsync(string isbn, CancellationToken cancellationToken = default) => Task.FromResult<Book?>(null);
        public Task<IReadOnlyList<Book>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Book>>(_items.Values.ToList());
        public Task<IReadOnlyList<Book>> SearchAsync(string? query = null, string? category = null, bool? onlyAvailable = null, CancellationToken cancellationToken = default) => GetAllAsync(cancellationToken);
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
        private readonly Dictionary<string, BorrowRequest> _items = new(StringComparer.Ordinal);
        public Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.GetValueOrDefault(id));
        public Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.UserId == userId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.BookId == bookId).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>(_items.Values.Where(r => r.Status == status).ToList());
        public Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<BorrowRequest>>([]);
        public Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default) => Task.FromResult(0L);
        public Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(request); }
        public Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default) { _items[request.Id] = request; return Task.FromResult(true); }
        public Task<bool> TryApprovePendingAsync(string requestId, string reviewerUserId, DateTime borrowDateUtc, DateTime dueDateUtc, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryRejectPendingAsync(string requestId, string reviewerUserId, string reason, DateTime reviewedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryCancelPendingAsync(string requestId, string studentUserId, DateTime cancelledAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryReturnApprovedAsync(string requestId, string librarianUserId, DateTime returnDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkOverdueNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryMarkDueSoonNotifiedAsync(string requestId, DateTime notifiedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TrySetDueDateForDevelopmentAsync(string requestId, DateTime dueDateUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default) => Task.FromResult(_items.Remove(id));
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
        public Task<bool> TryMarkPaidAsync(string fineId, string librarianUserId, DateTime paidAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
        public Task<bool> TryWaiveAsync(string fineId, string adminUserId, string reason, DateTime waivedAtUtc, CancellationToken cancellationToken = default) => Task.FromResult(false);
    }
}
