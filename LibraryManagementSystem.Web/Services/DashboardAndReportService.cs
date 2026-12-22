using System.Globalization;
using LibraryManagementSystem.Web.Helpers;
using LibraryManagementSystem.Web.Models;
using LibraryManagementSystem.Web.Repositories;
using LibraryManagementSystem.Web.Settings;
using LibraryManagementSystem.Web.ViewModels;
using Microsoft.Extensions.Options;

namespace LibraryManagementSystem.Web.Services;

public sealed class DashboardAndReportService : IDashboardAndReportService
{
    private readonly IBorrowRequestRepository _borrowRequestRepository;
    private readonly IBookRepository _bookRepository;
    private readonly IUserRepository _userRepository;
    private readonly IFineRepository _fineRepository;
    private readonly TimeProvider _timeProvider;
    private readonly FineSettings _fineSettings;
    private readonly ICoverImageService? _coverImageService;
    private readonly IPurchaseRepository? _purchaseRepository;

    public DashboardAndReportService(
        IBorrowRequestRepository borrowRequestRepository,
        IBookRepository bookRepository,
        IUserRepository userRepository,
        IFineRepository fineRepository,
        TimeProvider timeProvider,
        IOptions<FineSettings> fineSettings,
        ICoverImageService? coverImageService = null,
        IPurchaseRepository? purchaseRepository = null)
    {
        _borrowRequestRepository = borrowRequestRepository;
        _bookRepository = bookRepository;
        _userRepository = userRepository;
        _fineRepository = fineRepository;
        _timeProvider = timeProvider;
        _fineSettings = fineSettings.Value;
        _coverImageService = coverImageService;
        _purchaseRepository = purchaseRepository;
    }

    public async Task<StudentDashboardViewModel> GetStudentDashboardAsync(
        string studentUserId,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var studentTask = _userRepository.GetByIdAsync(studentUserId, cancellationToken);
        var requestsTask = _borrowRequestRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        var finesTask = _fineRepository.GetByUserIdAsync(studentUserId, cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);

        await Task.WhenAll(studentTask, requestsTask, finesTask, booksTask);

        var student = await studentTask;
        var requests = await requestsTask;
        var fines = await finesTask;
        var books = await booksTask;

        var bookLookup = books.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var requestLookup = requests.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var userLookup = student is not null
            ? new Dictionary<string, User>(StringComparer.Ordinal) { [student.Id] = student }
            : new Dictionary<string, User>(StringComparer.Ordinal);

        var currentLoans = requests
            .Where(r => r.Status == BorrowRequestStatus.Approved)
            .OrderBy(r => r.DueDateUtc ?? DateTime.MaxValue)
            .Select(r => MapHistoryRow(r, bookLookup, userLookup, utcNow))
            .ToList();

        var pendingRequests = requests
            .Where(r => r.Status == BorrowRequestStatus.Pending)
            .OrderByDescending(r => r.RequestDateUtc)
            .Select(r => MapHistoryRow(r, bookLookup, userLookup, utcNow))
            .ToList();

        var unpaidFines = fines
            .Where(f => !f.IsSettled)
            .OrderByDescending(f => f.IssuedAtUtc)
            .Select(f =>
            {
                var bookTitle = requestLookup.TryGetValue(f.BorrowRequestId, out var req)
                    && bookLookup.TryGetValue(req.BookId, out var book)
                    ? book.Title
                    : "Borrowed Book";

                return new StudentFineSummaryRowViewModel
                {
                    FineId = f.Id,
                    BookTitle = bookTitle,
                    Amount = f.Amount,
                    Currency = f.Currency,
                    Reason = f.Reason,
                    IssuedAtEat = TimeZoneHelper.FormatEastAfrica(f.IssuedAtUtc, "MMM dd, yyyy")
                };
            })
            .ToList();

        var unpaidFineTotal = unpaidFines.Sum(f => f.Amount);
        var overdueLoans = currentLoans.Where(l => l.Status == BorrowStatus.Overdue).ToList();
        var liveOverdueEstimate = overdueLoans.Sum(l => l.EstimatedFineKes);

        var earliestDueUtc = requests
            .Where(r => r.Status == BorrowRequestStatus.Approved && r.DueDateUtc.HasValue)
            .OrderBy(r => r.DueDateUtc!.Value)
            .Select(r => r.DueDateUtc)
            .FirstOrDefault();

        var nextDueText = earliestDueUtc.HasValue
            ? TimeZoneHelper.ToEastAfricaTime(earliestDueUtc.Value).ToString("MMM dd, yyyy", CultureInfo.InvariantCulture)
            : "None";

        var notice = BuildStudentNotice(overdueLoans.Count, unpaidFines.Count, unpaidFineTotal, liveOverdueEstimate, currentLoans.Count, pendingRequests.Count, earliestDueUtc);

        var tableRows = requests
            .Where(r => r.Status is BorrowRequestStatus.Approved or BorrowRequestStatus.Pending)
            .OrderBy(r => r.Status == BorrowRequestStatus.Approved ? 0 : 1)
            .ThenBy(r => r.DueDateUtc ?? r.RequestDateUtc)
            .Select(r => MapTableRow(r, bookLookup, userLookup, utcNow))
            .ToList();

        var activeBookIds = requests
            .Where(r => r.Status is BorrowRequestStatus.Pending or BorrowRequestStatus.Approved)
            .Select(r => r.BookId)
            .ToHashSet(StringComparer.Ordinal);

        var recommended = books
            .Where(b => !b.IsArchived && b.AvailableCopies > 0 && !activeBookIds.Contains(b.Id))
            .OrderByDescending(b => b.AvailableCopies)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .Take(3)
            .Select(MapBookCard)
            .ToList();

        return new StudentDashboardViewModel
        {
            StudentName = student?.FullName ?? "Student",
            Notice = notice,
            Stats =
            [
                new StatCardViewModel
                {
                    Title = "Current Loans",
                    Value = currentLoans.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = overdueLoans.Count > 0 ? $"{overdueLoans.Count} overdue now" : "Active checkouts",
                    Tone = overdueLoans.Count > 0 ? "danger" : "primary",
                    IconName = "book"
                },
                new StatCardViewModel
                {
                    Title = "Pending Requests",
                    Value = pendingRequests.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = "Awaiting librarian review",
                    Tone = "warning",
                    IconName = "clock"
                },
                new StatCardViewModel
                {
                    Title = "Unpaid Fines",
                    Value = $"{_fineSettings.Currency} {unpaidFineTotal:N2}",
                    Subtitle = liveOverdueEstimate > 0
                        ? $"+ {_fineSettings.Currency} {liveOverdueEstimate:N2} accruing overdue"
                        : $"{unpaidFines.Count} unpaid fine(s)",
                    Tone = unpaidFineTotal > 0 || liveOverdueEstimate > 0 ? "danger" : "success",
                    IconName = "alert"
                },
                new StatCardViewModel
                {
                    Title = "Next Due Date",
                    Value = nextDueText,
                    Subtitle = earliestDueUtc.HasValue ? "East Africa Time (EAT)" : "No active due dates",
                    Tone = earliestDueUtc.HasValue ? "info" : "success",
                    IconName = "check"
                }
            ],
            LoansTable = new BorrowTableViewModel
            {
                Title = "Active Loans & Pending Requests",
                Subtitle = "Live circulation status with due dates in East Africa Time",
                ShowBorrowerColumn = false,
                ShowActionButtons = false,
                Records = tableRows
            },
            CurrentLoans = currentLoans,
            PendingRequests = pendingRequests,
            UnpaidFines = unpaidFines,
            TotalUnpaidFinesKes = unpaidFineTotal,
            RecommendedBooks = recommended
        };
    }

    public async Task<LibrarianDashboardViewModel> GetLibrarianDashboardAsync(
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var todayEat = TimeZoneHelper.ToEastAfricaDate(utcNow);

        var requestsTask = _borrowRequestRepository.GetAllAsync(cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);
        var usersTask = _userRepository.GetAllAsync(cancellationToken);

        await Task.WhenAll(requestsTask, booksTask, usersTask);

        var requests = await requestsTask;
        var books = await booksTask;
        var users = await usersTask;

        var bookLookup = books.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var userLookup = users.ToDictionary(u => u.Id, StringComparer.Ordinal);

        var pending = requests
            .Where(r => r.Status == BorrowRequestStatus.Pending)
            .OrderBy(r => r.RequestDateUtc)
            .ToList();

        var activeLoans = requests
            .Where(r => r.Status == BorrowRequestStatus.Approved)
            .OrderBy(r => r.DueDateUtc ?? DateTime.MaxValue)
            .ToList();

        var overdueLoans = activeLoans
            .Where(r => r.IsOverdueAt(utcNow))
            .ToList();

        var todaysReturns = requests
            .Where(r => r.Status == BorrowRequestStatus.Returned
                && r.ReturnDateUtc.HasValue
                && TimeZoneHelper.ToEastAfricaDate(r.ReturnDateUtc.Value) == todayEat)
            .OrderByDescending(r => r.ReturnDateUtc)
            .ToList();

        var notice = overdueLoans.Count > 0 || pending.Count > 0
            ? new AlertBannerViewModel
            {
                Tone = overdueLoans.Count > 0 ? "warning" : "info",
                Title = "Circulation Desk Summary",
                Message = $"{pending.Count} pending request(s) awaiting review and {overdueLoans.Count} overdue loan(s) requiring follow-up."
            }
            : new AlertBannerViewModel
            {
                Tone = "success",
                Title = "Circulation Desk Clear",
                Message = "There are no pending borrow requests or overdue loans at the moment."
            };

        return new LibrarianDashboardViewModel
        {
            Notice = notice,
            TodayEatLabel = todayEat.ToString("MMM dd, yyyy", CultureInfo.InvariantCulture) + " EAT",
            Stats =
            [
                new StatCardViewModel
                {
                    Title = "Pending Requests",
                    Value = pending.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = "Waiting for approval",
                    Tone = pending.Count > 0 ? "warning" : "success",
                    IconName = "clock"
                },
                new StatCardViewModel
                {
                    Title = "Active Loans",
                    Value = activeLoans.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = "Currently checked out",
                    Tone = "primary",
                    IconName = "book"
                },
                new StatCardViewModel
                {
                    Title = "Overdue Loans",
                    Value = overdueLoans.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = "Past due date (EAT)",
                    Tone = overdueLoans.Count > 0 ? "danger" : "success",
                    IconName = "alert"
                },
                new StatCardViewModel
                {
                    Title = "Today's Returns",
                    Value = todaysReturns.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"Returned on {todayEat:MMM dd} EAT",
                    Tone = "success",
                    IconName = "check"
                }
            ],
            PendingApprovalsTable = new BorrowTableViewModel
            {
                Title = "Pending Borrow Requests",
                Subtitle = "Oldest requests listed first for timely review",
                ShowBorrowerColumn = true,
                ShowActionButtons = false,
                Records = pending.Take(8).Select(r => MapTableRow(r, bookLookup, userLookup, utcNow)).ToList()
            },
            CirculationWatchTable = new BorrowTableViewModel
            {
                Title = "Active & Overdue Loans",
                Subtitle = "Overdue items appear first, sorted by due date",
                ShowBorrowerColumn = true,
                ShowActionButtons = false,
                Records = activeLoans
                    .OrderByDescending(r => r.IsOverdueAt(utcNow))
                    .ThenBy(r => r.DueDateUtc ?? DateTime.MaxValue)
                    .Take(8)
                    .Select(r => MapTableRow(r, bookLookup, userLookup, utcNow))
                    .ToList()
            },
            TodaysReturns = todaysReturns.Select(r => MapHistoryRow(r, bookLookup, userLookup, utcNow)).ToList()
        };
    }

    public async Task<AdminDashboardViewModel> GetAdminDashboardAsync(
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var currentEatMonthStart = new DateOnly(
            TimeZoneHelper.ToEastAfricaTime(utcNow).Year,
            TimeZoneHelper.ToEastAfricaTime(utcNow).Month,
            1);

        var usersTask = _userRepository.GetAllAsync(cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);
        var requestsTask = _borrowRequestRepository.GetAllAsync(cancellationToken);
        var finesTask = _fineRepository.GetAllAsync(cancellationToken);

        await Task.WhenAll(usersTask, booksTask, requestsTask, finesTask);

        var users = await usersTask;
        var books = await booksTask;
        var requests = await requestsTask;
        var fines = await finesTask;

        var bookLookup = books.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var userLookup = users.ToDictionary(u => u.Id, StringComparer.Ordinal);

        var activeUsersCount = users.Count(u => u.IsActive);
        var activeCatalogBooks = books.Where(b => !b.IsArchived).ToList();
        var totalCopies = activeCatalogBooks.Sum(b => b.TotalCopies);
        var availableCopies = activeCatalogBooks.Sum(b => b.AvailableCopies);

        var completedOrActiveLoans = requests
            .Where(r => r.Status is BorrowRequestStatus.Approved or BorrowRequestStatus.Returned)
            .ToList();
        var activeLoansCount = requests.Count(r => r.Status == BorrowRequestStatus.Approved);
        var overdueCount = requests.Count(r => r.IsOverdueAt(utcNow));

        var totalFinesAmount = fines.Sum(f => f.Amount);
        var unpaidFinesAmount = fines.Where(f => !f.IsSettled).Sum(f => f.Amount);

        // Monthly borrowing counts for last 6 calendar months in EAT
        var monthBuckets = Enumerable.Range(0, 6)
            .Select(offset => currentEatMonthStart.AddMonths(-5 + offset))
            .ToList();

        var monthlyLabels = new List<string>(6);
        var monthlyCounts = new List<int>(6);

        foreach (var bucket in monthBuckets)
        {
            monthlyLabels.Add(bucket.ToString("MMM yyyy", CultureInfo.InvariantCulture));
            var count = completedOrActiveLoans.Count(r =>
            {
                var dateUtc = r.BorrowDateUtc ?? r.RequestDateUtc;
                var eat = TimeZoneHelper.ToEastAfricaTime(dateUtc);
                return eat.Year == bucket.Year && eat.Month == bucket.Month;
            });
            monthlyCounts.Add(count);
        }

        // Most borrowed books (top 5 by Approved/Returned borrow count)
        var mostBorrowedBooks = completedOrActiveLoans
            .GroupBy(r => r.BookId, StringComparer.Ordinal)
            .Select(g =>
            {
                var hasBook = bookLookup.TryGetValue(g.Key, out var book);
                return new TopBorrowedBookViewModel
                {
                    BookId = g.Key,
                    Title = hasBook ? book!.Title : "Unknown Book",
                    Author = hasBook ? book!.Author : "Unknown Author",
                    BorrowCount = g.Count()
                };
            })
            .OrderByDescending(b => b.BorrowCount)
            .ThenBy(b => b.Title, StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToList();

        var overdueUserIds = requests
            .Where(r => r.IsOverdueAt(utcNow))
            .Select(r => r.UserId)
            .ToHashSet(StringComparer.Ordinal);

        var directoryUsers = users
            .OrderByDescending(u => u.CreatedAtUtc)
            .Take(8)
            .Select(u => new SampleUserViewModel
            {
                Name = u.FullName,
                Email = u.Email,
                Role = u.Role.ToString(),
                Department = string.IsNullOrWhiteSpace(u.Department) ? "General" : u.Department,
                AccountState = !u.IsActive
                    ? "Deactivated"
                    : overdueUserIds.Contains(u.Id)
                        ? "Overdue Loan"
                        : "Active"
            })
            .ToList();

        return new AdminDashboardViewModel
        {
            Notice = new AlertBannerViewModel
            {
                Tone = overdueCount > 0 || unpaidFinesAmount > 0 ? "warning" : "info",
                Title = "System Overview",
                Message = $"{activeUsersCount} active accounts, {activeLoansCount} active loan(s), {overdueCount} overdue, and {_fineSettings.Currency} {unpaidFinesAmount:N2} in unpaid fines."
            },
            Stats =
            [
                new StatCardViewModel
                {
                    Title = "Total Users",
                    Value = users.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"{activeUsersCount} active accounts",
                    Tone = "primary",
                    IconName = "users"
                },
                new StatCardViewModel
                {
                    Title = "Total Books",
                    Value = activeCatalogBooks.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"{totalCopies} copies ({availableCopies} available)",
                    Tone = "info",
                    IconName = "book"
                },
                new StatCardViewModel
                {
                    Title = "Total Loans",
                    Value = completedOrActiveLoans.Count.ToString(CultureInfo.InvariantCulture),
                    Subtitle = $"{activeLoansCount} active, {overdueCount} overdue",
                    Tone = overdueCount > 0 ? "warning" : "success",
                    IconName = "check"
                },
                new StatCardViewModel
                {
                    Title = "Total Fines",
                    Value = $"{_fineSettings.Currency} {totalFinesAmount:N2}",
                    Subtitle = $"{fines.Count} fines ({_fineSettings.Currency} {unpaidFinesAmount:N2} unpaid)",
                    Tone = unpaidFinesAmount > 0 ? "danger" : "success",
                    IconName = "alert"
                }
            ],
            MonthlyBorrowingLabels = monthlyLabels,
            MonthlyBorrowingCounts = monthlyCounts,
            MostBorrowedBooks = mostBorrowedBooks,
            Users = directoryUsers,
            AuditEventsTable = new BorrowTableViewModel
            {
                Title = "Recent Circulation Activity",
                Subtitle = "Latest real borrow requests across the library",
                ShowBorrowerColumn = true,
                ShowActionButtons = false,
                Records = requests
                    .OrderByDescending(r => r.RequestDateUtc)
                    .Take(6)
                    .Select(r => MapTableRow(r, bookLookup, userLookup, utcNow))
                    .ToList()
            }
        };
    }

    public async Task<BorrowingHistoryPageViewModel> GetBorrowingHistoryAsync(
        string currentUserId,
        bool isStaff,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        string? query,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;
        var normalizedPage = Math.Max(1, page);
        var normalizedPageSize = Math.Clamp(pageSize, 5, 50);

        var requestsTask = isStaff
            ? _borrowRequestRepository.GetAllAsync(cancellationToken)
            : _borrowRequestRepository.GetByUserIdAsync(currentUserId, cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);
        var usersTask = isStaff
            ? _userRepository.GetAllAsync(cancellationToken)
            : GetSingleUserListAsync(currentUserId, cancellationToken);

        await Task.WhenAll(requestsTask, booksTask, usersTask);

        var requests = await requestsTask;
        var books = await booksTask;
        var users = await usersTask;

        var bookLookup = books.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var userLookup = users.ToDictionary(u => u.Id, StringComparer.Ordinal);

        IEnumerable<BorrowRequest> filtered = isStaff
            ? requests
            : requests.Where(r => string.Equals(r.UserId, currentUserId, StringComparison.Ordinal));

        if (fromDate.HasValue)
        {
            var fromUtc = TimeZoneHelper.ConvertEatDateStartToUtc(fromDate.Value);
            filtered = filtered.Where(r => r.RequestDateUtc >= fromUtc);
        }

        if (toDate.HasValue)
        {
            var toExclusiveUtc = TimeZoneHelper.ConvertEatDateEndExclusiveToUtc(toDate.Value);
            filtered = filtered.Where(r => r.RequestDateUtc < toExclusiveUtc);
        }

        filtered = ApplyBorrowStatusFilter(filtered, statusFilter, utcNow);

        var rows = filtered
            .OrderByDescending(r => r.RequestDateUtc)
            .Select(r => MapHistoryRow(r, bookLookup, userLookup, utcNow));

        if (!string.IsNullOrWhiteSpace(query))
        {
            var q = query.Trim();
            rows = rows.Where(row =>
                row.BookTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.BookAuthor.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.BookIsbn.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (isStaff && (
                    row.BorrowerName.Contains(q, StringComparison.OrdinalIgnoreCase)
                    || row.BorrowerEmail.Contains(q, StringComparison.OrdinalIgnoreCase))));
        }

        var allMatching = rows.ToList();
        var totalCount = allMatching.Count;
        var pagedItems = allMatching
            .Skip((normalizedPage - 1) * normalizedPageSize)
            .Take(normalizedPageSize)
            .ToList();

        return new BorrowingHistoryPageViewModel
        {
            IsStaffView = isStaff,
            Query = query,
            Status = statusFilter,
            FromDate = fromDate,
            ToDate = toDate,
            Results = new PagedResult<BorrowingHistoryRowViewModel>(pagedItems, totalCount, normalizedPage, normalizedPageSize)
        };
    }

    public async Task<ReportsPageViewModel> GetReportAsync(
        ReportTab tab,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        CancellationToken cancellationToken = default)
    {
        var utcNow = _timeProvider.GetUtcNow().UtcDateTime;

        var requestsTask = _borrowRequestRepository.GetAllAsync(cancellationToken);
        var booksTask = _bookRepository.GetAllAsync(cancellationToken);
        var usersTask = _userRepository.GetAllAsync(cancellationToken);
        var finesTask = _fineRepository.GetAllAsync(cancellationToken);
        var purchasesTask = _purchaseRepository is not null
            ? _purchaseRepository.GetAllAsync(cancellationToken)
            : Task.FromResult<IReadOnlyList<Purchase>>(Array.Empty<Purchase>());

        await Task.WhenAll(requestsTask, booksTask, usersTask, finesTask, purchasesTask);

        var requests = await requestsTask;
        var books = await booksTask;
        var users = await usersTask;
        var fines = await finesTask;
        var purchases = await purchasesTask;

        var bookLookup = books.ToDictionary(b => b.Id, StringComparer.Ordinal);
        var userLookup = users.ToDictionary(u => u.Id, StringComparer.Ordinal);
        var requestLookup = requests.ToDictionary(r => r.Id, StringComparer.Ordinal);
        var allPaidPurchases = purchases.Where(p => p.Status == PurchaseStatus.Paid).ToList();

        var vm = new ReportsPageViewModel
        {
            ActiveTab = tab,
            TotalDigitalSalesKes = allPaidPurchases.Sum(p => p.AmountKes),
            TotalPaidPurchasesCount = allPaidPurchases.Count,
            FromDate = fromDate,
            ToDate = toDate,
            StatusFilter = statusFilter,
            GeneratedAtEat = TimeZoneHelper.FormatEastAfrica(utcNow, "MMM dd, yyyy HH:mm")
        };

        switch (tab)
        {
            case ReportTab.Borrowing:
            {
                IEnumerable<BorrowRequest> query = requests;
                if (fromDate.HasValue)
                {
                    var fromUtc = TimeZoneHelper.ConvertEatDateStartToUtc(fromDate.Value);
                    query = query.Where(r => r.RequestDateUtc >= fromUtc);
                }

                if (toDate.HasValue)
                {
                    var toExclusiveUtc = TimeZoneHelper.ConvertEatDateEndExclusiveToUtc(toDate.Value);
                    query = query.Where(r => r.RequestDateUtc < toExclusiveUtc);
                }

                query = ApplyBorrowStatusFilter(query, statusFilter, utcNow);

                var rows = query
                    .OrderByDescending(r => r.RequestDateUtc)
                    .Select(r => MapHistoryRow(r, bookLookup, userLookup, utcNow))
                    .ToList();

                vm.BorrowingRows = rows;
                vm.SummaryCards =
                [
                    new StatCardViewModel { Title = "Total Records", Value = rows.Count.ToString(CultureInfo.InvariantCulture), Subtitle = "Matching date/status filters", Tone = "primary", IconName = "book" },
                    new StatCardViewModel { Title = "Active Loans", Value = rows.Count(r => r.Status == BorrowStatus.Approved).ToString(CultureInfo.InvariantCulture), Subtitle = "On-time checkouts", Tone = "info", IconName = "clock" },
                    new StatCardViewModel { Title = "Returned", Value = rows.Count(r => r.Status == BorrowStatus.Returned).ToString(CultureInfo.InvariantCulture), Subtitle = "Completed loans", Tone = "success", IconName = "check" },
                    new StatCardViewModel { Title = "Overdue", Value = rows.Count(r => r.Status == BorrowStatus.Overdue).ToString(CultureInfo.InvariantCulture), Subtitle = "Past due date (EAT)", Tone = "danger", IconName = "alert" }
                ];
                break;
            }

            case ReportTab.Overdue:
            {
                IEnumerable<BorrowRequest> query = requests.Where(r => r.IsOverdueAt(utcNow));
                if (fromDate.HasValue)
                {
                    var fromUtc = TimeZoneHelper.ConvertEatDateStartToUtc(fromDate.Value);
                    query = query.Where(r => r.DueDateUtc.HasValue && r.DueDateUtc.Value >= fromUtc);
                }

                if (toDate.HasValue)
                {
                    var toExclusiveUtc = TimeZoneHelper.ConvertEatDateEndExclusiveToUtc(toDate.Value);
                    query = query.Where(r => r.DueDateUtc.HasValue && r.DueDateUtc.Value < toExclusiveUtc);
                }

                var rows = query
                    .Select(r =>
                    {
                        bookLookup.TryGetValue(r.BookId, out var book);
                        userLookup.TryGetValue(r.UserId, out var user);
                        var daysLate = TimeZoneHelper.CalculateDaysLateEat(r.DueDateUtc, utcNow);
                        return new OverdueReportRowViewModel
                        {
                            BorrowRequestId = r.Id,
                            BookId = r.BookId,
                            BookTitle = book?.Title ?? "Unknown Book",
                            BookIsbn = book?.Isbn ?? "—",
                            BorrowerName = user?.FullName ?? "Unknown User",
                            BorrowerEmail = user?.Email ?? "—",
                            BorrowDateEat = TimeZoneHelper.FormatEastAfrica(r.BorrowDateUtc, "MMM dd, yyyy"),
                            DueDateEat = TimeZoneHelper.FormatEastAfrica(r.DueDateUtc, "MMM dd, yyyy"),
                            DaysLate = daysLate,
                            AccruedFineKes = daysLate * _fineSettings.DailyRateKes
                        };
                    })
                    .OrderByDescending(r => r.DaysLate)
                    .ThenBy(r => r.BookTitle, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                var totalAccrued = rows.Sum(r => r.AccruedFineKes);
                var totalDays = rows.Sum(r => r.DaysLate);

                vm.OverdueRows = rows;
                vm.SummaryCards =
                [
                    new StatCardViewModel { Title = "Overdue Loans", Value = rows.Count.ToString(CultureInfo.InvariantCulture), Subtitle = "Past due date in EAT", Tone = rows.Count > 0 ? "danger" : "success", IconName = "alert" },
                    new StatCardViewModel { Title = "Total Days Late", Value = totalDays.ToString(CultureInfo.InvariantCulture), Subtitle = "Combined overdue days", Tone = "warning", IconName = "clock" },
                    new StatCardViewModel { Title = "Accrued Fines", Value = $"{_fineSettings.Currency} {totalAccrued:N2}", Subtitle = $"At {_fineSettings.Currency} {_fineSettings.DailyRateKes:N0}/day", Tone = "danger", IconName = "alert" },
                    new StatCardViewModel { Title = "Affected Students", Value = rows.Select(r => r.BorrowerEmail).Distinct(StringComparer.OrdinalIgnoreCase).Count().ToString(CultureInfo.InvariantCulture), Subtitle = "Unique borrowers", Tone = "info", IconName = "users" }
                ];
                break;
            }

            case ReportTab.Fines:
            {
                IEnumerable<Fine> query = fines;
                if (fromDate.HasValue)
                {
                    var fromUtc = TimeZoneHelper.ConvertEatDateStartToUtc(fromDate.Value);
                    query = query.Where(f => f.IssuedAtUtc >= fromUtc);
                }

                if (toDate.HasValue)
                {
                    var toExclusiveUtc = TimeZoneHelper.ConvertEatDateEndExclusiveToUtc(toDate.Value);
                    query = query.Where(f => f.IssuedAtUtc < toExclusiveUtc);
                }

                if (!string.IsNullOrWhiteSpace(statusFilter) && !string.Equals(statusFilter, "All", StringComparison.OrdinalIgnoreCase))
                {
                    query = statusFilter.Trim().ToLowerInvariant() switch
                    {
                        "unpaid" => query.Where(f => !f.IsSettled),
                        "paid" => query.Where(f => f.IsPaid),
                        "waived" => query.Where(f => f.IsWaived),
                        _ => query
                    };
                }

                var rows = query
                    .OrderByDescending(f => f.IssuedAtUtc)
                    .Select(f =>
                    {
                        userLookup.TryGetValue(f.UserId, out var user);
                        var bookTitle = requestLookup.TryGetValue(f.BorrowRequestId, out var req)
                            && bookLookup.TryGetValue(req.BookId, out var book)
                            ? book.Title
                            : "Unknown Book";

                        var statusText = f.IsPaid ? "Paid" : f.IsWaived ? "Waived" : "Unpaid";
                        var settledAt = f.PaidAtUtc ?? f.WaivedAtUtc;

                        return new FineReportRowViewModel
                        {
                            FineId = f.Id,
                            BorrowRequestId = f.BorrowRequestId,
                            BookTitle = bookTitle,
                            BorrowerName = user?.FullName ?? "Unknown User",
                            BorrowerEmail = user?.Email ?? "—",
                            Amount = f.Amount,
                            Currency = f.Currency,
                            Status = statusText,
                            Reason = f.IsWaived && !string.IsNullOrWhiteSpace(f.WaiveReason)
                                ? $"{f.Reason} (Waived: {f.WaiveReason})"
                                : f.Reason,
                            IssuedAtEat = TimeZoneHelper.FormatEastAfrica(f.IssuedAtUtc, "MMM dd, yyyy HH:mm"),
                            SettledAtEat = TimeZoneHelper.FormatEastAfrica(settledAt, "MMM dd, yyyy HH:mm")
                        };
                    })
                    .ToList();

                var issuedTotal = rows.Sum(r => r.Amount);
                var paidTotal = rows.Where(r => r.Status == "Paid").Sum(r => r.Amount);
                var unpaidTotal = rows.Where(r => r.Status == "Unpaid").Sum(r => r.Amount);

                vm.FineRows = rows;
                vm.SummaryCards =
                [
                    new StatCardViewModel { Title = "Matching Fines", Value = rows.Count.ToString(CultureInfo.InvariantCulture), Subtitle = "In selected period", Tone = "primary", IconName = "book" },
                    new StatCardViewModel { Title = "Total Issued", Value = $"{_fineSettings.Currency} {issuedTotal:N2}", Subtitle = "Combined fine value", Tone = "info", IconName = "clock" },
                    new StatCardViewModel { Title = "Collected", Value = $"{_fineSettings.Currency} {paidTotal:N2}", Subtitle = "Paid at library desk", Tone = "success", IconName = "check" },
                    new StatCardViewModel { Title = "Outstanding", Value = $"{_fineSettings.Currency} {unpaidTotal:N2}", Subtitle = "Awaiting settlement", Tone = unpaidTotal > 0 ? "danger" : "success", IconName = "alert" }
                ];
                break;
            }

            case ReportTab.Sales:
            {
                IEnumerable<Purchase> query = purchases;
                if (fromDate.HasValue)
                {
                    var fromUtc = TimeZoneHelper.ConvertEatDateStartToUtc(fromDate.Value);
                    query = query.Where(p => (p.CompletedAtUtc ?? p.CreatedAtUtc) >= fromUtc);
                }

                if (toDate.HasValue)
                {
                    var toExclusiveUtc = TimeZoneHelper.ConvertEatDateEndExclusiveToUtc(toDate.Value);
                    query = query.Where(p => (p.CompletedAtUtc ?? p.CreatedAtUtc) < toExclusiveUtc);
                }

                if (!string.IsNullOrWhiteSpace(statusFilter) && !string.Equals(statusFilter, "All", StringComparison.OrdinalIgnoreCase))
                {
                    query = statusFilter.Trim().ToLowerInvariant() switch
                    {
                        "paid" => query.Where(p => p.Status == PurchaseStatus.Paid),
                        "pending" => query.Where(p => p.Status == PurchaseStatus.Pending),
                        "failed" => query.Where(p => p.Status == PurchaseStatus.Failed),
                        _ => query
                    };
                }

                var rows = query
                    .OrderByDescending(p => p.CompletedAtUtc ?? p.CreatedAtUtc)
                    .Select(p =>
                    {
                        userLookup.TryGetValue(p.UserId, out var user);
                        bookLookup.TryGetValue(p.BookId, out var book);
                        var dateUtc = p.CompletedAtUtc ?? p.CreatedAtUtc;

                        return new SalesReportRowViewModel
                        {
                            PurchaseId = p.Id,
                            Reference = p.Reference,
                            BookTitle = !string.IsNullOrWhiteSpace(book?.Title) ? book.Title : p.BookTitle,
                            ResourceTitle = p.ResourceTitle,
                            BuyerName = user?.FullName ?? "Unknown User",
                            BuyerEmail = user?.Email ?? "—",
                            AmountKes = p.AmountKes,
                            Currency = p.Currency,
                            Status = p.Status.ToString(),
                            Provider = p.Provider,
                            DateEat = TimeZoneHelper.FormatEastAfrica(dateUtc, "MMM dd, yyyy HH:mm")
                        };
                    })
                    .ToList();

                var paidRows = rows.Where(r => r.Status == nameof(PurchaseStatus.Paid)).ToList();
                var totalSales = paidRows.Sum(r => r.AmountKes);
                var uniqueBuyers = paidRows.Select(r => r.BuyerEmail).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                var failedOrPending = rows.Count(r => r.Status != nameof(PurchaseStatus.Paid));

                vm.SalesRows = rows;
                vm.SummaryCards =
                [
                    new StatCardViewModel { Title = "Total Digital Sales", Value = $"KES {totalSales:N2}", Subtitle = "Completed paid downloads", Tone = "success", IconName = "check" },
                    new StatCardViewModel { Title = "Paid Purchases", Value = paidRows.Count.ToString(CultureInfo.InvariantCulture), Subtitle = "Unlocked resources", Tone = "primary", IconName = "book" },
                    new StatCardViewModel { Title = "Unique Buyers", Value = uniqueBuyers.ToString(CultureInfo.InvariantCulture), Subtitle = "Distinct members", Tone = "info", IconName = "users" },
                    new StatCardViewModel { Title = "Pending / Failed", Value = failedOrPending.ToString(CultureInfo.InvariantCulture), Subtitle = "Unpaid checkout attempts", Tone = failedOrPending > 0 ? "warning" : "success", IconName = "clock" }
                ];
                break;
            }
        }

        return vm;
    }

    public async Task<(byte[] Content, string FileName)> ExportReportCsvAsync(
        ReportTab tab,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        CancellationToken cancellationToken = default)
    {
        var report = await GetReportAsync(tab, fromDate, toDate, statusFilter, cancellationToken);
        var stampEat = TimeZoneHelper.ToEastAfricaTime(_timeProvider.GetUtcNow().UtcDateTime).ToString("yyyyMMdd-HHmm", CultureInfo.InvariantCulture);

        return tab switch
        {
            ReportTab.Borrowing => (
                CsvExportHelper.BuildCsvBytes(
                    ["Request ID", "Book Title", "Author", "ISBN", "Borrower Name", "Borrower Email", "Status", "Requested (EAT)", "Borrowed (EAT)", "Due Date (EAT)", "Returned (EAT)"],
                    report.BorrowingRows.Select(r => new[]
                    {
                        r.Id, r.BookTitle, r.BookAuthor, r.BookIsbn, r.BorrowerName, r.BorrowerEmail,
                        r.Status.ToString(), r.RequestDateEat, r.BorrowDateEat, r.DueDateEat, r.ReturnDateEat
                    })),
                $"borrowing-report-{stampEat}.csv"),

            ReportTab.Overdue => (
                CsvExportHelper.BuildCsvBytes(
                    ["Borrow Request ID", "Book Title", "ISBN", "Borrower Name", "Borrower Email", "Borrowed (EAT)", "Due Date (EAT)", "Days Late", $"Accrued Fine ({_fineSettings.Currency})"],
                    report.OverdueRows.Select(r => new[]
                    {
                        r.BorrowRequestId, r.BookTitle, r.BookIsbn, r.BorrowerName, r.BorrowerEmail,
                        r.BorrowDateEat, r.DueDateEat, r.DaysLate.ToString(CultureInfo.InvariantCulture),
                        r.AccruedFineKes.ToString("F2", CultureInfo.InvariantCulture)
                    })),
                $"overdue-report-{stampEat}.csv"),

            ReportTab.Fines => (
                CsvExportHelper.BuildCsvBytes(
                    ["Fine ID", "Book Title", "Borrower Name", "Borrower Email", "Amount", "Currency", "Status", "Reason", "Issued (EAT)", "Settled (EAT)"],
                    report.FineRows.Select(r => new[]
                    {
                        r.FineId, r.BookTitle, r.BorrowerName, r.BorrowerEmail,
                        r.Amount.ToString("F2", CultureInfo.InvariantCulture), r.Currency,
                        r.Status, r.Reason, r.IssuedAtEat, r.SettledAtEat
                    })),
                $"fines-report-{stampEat}.csv"),

            ReportTab.Sales => (
                CsvExportHelper.BuildCsvBytes(
                    ["Reference", "Book Title", "Resource", "Buyer Name", "Buyer Email", "Amount", "Currency", "Status", "Provider", "Date (EAT)"],
                    report.SalesRows.Select(r => new[]
                    {
                        r.Reference, r.BookTitle, r.ResourceTitle, r.BuyerName, r.BuyerEmail,
                        r.AmountKes.ToString("F2", CultureInfo.InvariantCulture), r.Currency,
                        r.Status, r.Provider, r.DateEat
                    })),
                $"digital-sales-report-{stampEat}.csv"),

            _ => throw new ArgumentOutOfRangeException(nameof(tab))
        };
    }

    private async Task<IReadOnlyList<User>> GetSingleUserListAsync(string userId, CancellationToken cancellationToken)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        return user is null ? [] : [user];
    }

    private static IEnumerable<BorrowRequest> ApplyBorrowStatusFilter(
        IEnumerable<BorrowRequest> source,
        string? statusFilter,
        DateTime utcNow)
    {
        if (string.IsNullOrWhiteSpace(statusFilter) || string.Equals(statusFilter, "All", StringComparison.OrdinalIgnoreCase))
        {
            return source;
        }

        return statusFilter.Trim().ToLowerInvariant() switch
        {
            "pending" => source.Where(r => r.Status == BorrowRequestStatus.Pending),
            "approved" => source.Where(r => r.Status == BorrowRequestStatus.Approved && !r.IsOverdueAt(utcNow)),
            "returnrequested" => source.Where(r => r.Status == BorrowRequestStatus.ReturnRequested),
            "overdue" => source.Where(r => r.IsOverdueAt(utcNow)),
            "returned" => source.Where(r => r.Status == BorrowRequestStatus.Returned),
            "rejected" => source.Where(r => r.Status == BorrowRequestStatus.Rejected),
            "cancelled" => source.Where(r => r.Status == BorrowRequestStatus.Cancelled),
            _ => source
        };
    }

    private AlertBannerViewModel BuildStudentNotice(
        int overdueCount,
        int unpaidFinesCount,
        decimal unpaidFineTotal,
        decimal liveOverdueEstimate,
        int activeLoansCount,
        int pendingCount,
        DateTime? earliestDueUtc)
    {
        if (overdueCount > 0 || unpaidFinesCount > 0)
        {
            return new AlertBannerViewModel
            {
                Tone = "danger",
                Title = "Action Needed on Loans or Fines",
                Message = $"You have {overdueCount} overdue loan(s) (est. {_fineSettings.Currency} {liveOverdueEstimate:N2}) and {unpaidFinesCount} unpaid fine(s) totaling {_fineSettings.Currency} {unpaidFineTotal:N2}."
            };
        }

        if (activeLoansCount > 0 && earliestDueUtc.HasValue)
        {
            return new AlertBannerViewModel
            {
                Tone = "info",
                Title = "Borrowing Status Good",
                Message = $"You have {activeLoansCount} active loan(s) and {pendingCount} pending request(s). Next return is due {TimeZoneHelper.FormatEastAfrica(earliestDueUtc, "MMM dd, yyyy")}."
            };
        }

        return new AlertBannerViewModel
        {
            Tone = "success",
            Title = "Ready to Borrow",
            Message = pendingCount > 0
                ? $"You have {pendingCount} pending request(s) awaiting librarian approval."
                : "You have no active loans or unpaid fines. Browse the catalog to borrow your next book."
        };
    }

    private BorrowingHistoryRowViewModel MapHistoryRow(
        BorrowRequest request,
        IReadOnlyDictionary<string, Book> books,
        IReadOnlyDictionary<string, User> users,
        DateTime utcNow)
    {
        books.TryGetValue(request.BookId, out var book);
        users.TryGetValue(request.UserId, out var user);

        var displayStatus = MapBorrowStatus(request, utcNow);
        var returnEffectiveUtc = request.ReturnRequestedAtUtc ?? request.ReturnDateUtc;
        var daysLate = request.IsOverdueAt(utcNow)
            ? TimeZoneHelper.CalculateDaysLateEat(request.DueDateUtc, utcNow)
            : (request.Status == BorrowRequestStatus.Returned || request.Status == BorrowRequestStatus.ReturnRequested) && returnEffectiveUtc.HasValue
                ? TimeZoneHelper.CalculateDaysLateEat(request.DueDateUtc, returnEffectiveUtc.Value)
                : 0;

        return new BorrowingHistoryRowViewModel
        {
            Id = request.Id,
            BookId = request.BookId,
            BookTitle = book?.Title ?? "Unknown Book",
            BookAuthor = book?.Author ?? "Unknown Author",
            BookIsbn = book?.Isbn ?? "—",
            BorrowerUserId = request.UserId,
            BorrowerName = user?.FullName ?? "Unknown User",
            BorrowerEmail = user?.Email ?? "—",
            Status = displayStatus,
            RequestDateEat = TimeZoneHelper.FormatEastAfrica(request.RequestDateUtc, "MMM dd, yyyy HH:mm"),
            BorrowDateEat = TimeZoneHelper.FormatEastAfrica(request.BorrowDateUtc, "MMM dd, yyyy"),
            DueDateEat = TimeZoneHelper.FormatEastAfrica(request.DueDateUtc, "MMM dd, yyyy"),
            ReturnDateEat = TimeZoneHelper.FormatEastAfrica(request.ReturnDateUtc, "MMM dd, yyyy HH:mm"),
            DaysLate = daysLate,
            EstimatedFineKes = daysLate * _fineSettings.DailyRateKes,
            RejectionReason = request.RejectionReason
        };
    }

    private static BorrowRecordViewModel MapTableRow(
        BorrowRequest request,
        IReadOnlyDictionary<string, Book> books,
        IReadOnlyDictionary<string, User> users,
        DateTime utcNow)
    {
        books.TryGetValue(request.BookId, out var book);
        users.TryGetValue(request.UserId, out var user);

        var requestedEatDate = TimeZoneHelper.ToEastAfricaDate(request.RequestDateUtc);
        DateOnly? dueEatDate = request.DueDateUtc.HasValue
            ? TimeZoneHelper.ToEastAfricaDate(request.DueDateUtc.Value)
            : null;

        return new BorrowRecordViewModel
        {
            Id = request.Id.Length > 8 ? request.Id[^8..] : request.Id,
            BookId = request.BookId,
            BookTitle = book?.Title ?? "Unknown Book",
            BookAuthor = book?.Author ?? "Unknown Author",
            BorrowerName = user?.FullName ?? "Unknown User",
            BorrowerRole = user?.Role.ToString() ?? "Student",
            RequestedDate = requestedEatDate,
            DueDate = dueEatDate,
            Status = MapBorrowStatus(request, utcNow)
        };
    }

    private static BorrowStatus MapBorrowStatus(BorrowRequest request, DateTime utcNow)
    {
        if (request.IsOverdueAt(utcNow))
        {
            return BorrowStatus.Overdue;
        }

        return request.Status switch
        {
            BorrowRequestStatus.Pending => BorrowStatus.Pending,
            BorrowRequestStatus.Approved => BorrowStatus.Approved,
            BorrowRequestStatus.ReturnRequested => BorrowStatus.ReturnRequested,
            BorrowRequestStatus.Rejected => BorrowStatus.Rejected,
            BorrowRequestStatus.Returned => BorrowStatus.Returned,
            BorrowRequestStatus.Cancelled => BorrowStatus.Cancelled,
            _ => BorrowStatus.Pending
        };
    }

    private BookCardViewModel MapBookCard(Book book)
    {
        var cover = _coverImageService is not null
            ? _coverImageService.ResolveEffectiveCoverPath(book.CoverImagePath)
            : (string.IsNullOrWhiteSpace(book.CoverImagePath) ? ICoverImageService.DefaultCoverPath : book.CoverImagePath);

        return new BookCardViewModel
        {
            Id = book.Id,
            Title = book.Title,
            Author = book.Author,
            Category = book.Category,
            Isbn = book.Isbn,
            PublishedYear = book.PublishedYear,
            TotalCopies = book.TotalCopies,
            AvailableCopies = book.AvailableCopies,
            ShelfLocation = book.ShelfLocation,
            Summary = book.Summary,
            CoverImagePath = cover,
            FallbackCoverPath = ICoverImageService.DefaultCoverPath,
            IsArchived = book.IsArchived
        };
    }
}
