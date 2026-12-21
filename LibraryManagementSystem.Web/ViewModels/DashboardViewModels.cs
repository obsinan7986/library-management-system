namespace LibraryManagementSystem.Web.ViewModels;

public sealed class HomeCategoryViewModel
{
    public string Name { get; set; } = string.Empty;
    public int BookCount { get; set; }
    public int AvailableCopies { get; set; }
}

public sealed class HomeViewModel
{
    public string HeroImageUrl { get; set; } = "/images/hero-library.jpg";

    public string FeaturedBooksImageUrl { get; set; } = "/images/academic-books.jpg";

    public string WhyChooseImageUrl { get; set; } = "/images/students-studying.jpg";

    public string AboutLibraryImageUrl { get; set; } = "/images/library-interior.jpg";

    public bool IsUsingLiveDatabase { get; set; }

    public bool IsStudentAuthenticated { get; set; }

    public bool IsStaffAuthenticated { get; set; }

    public string? CurrentRole { get; set; }

    public string? StudentEligibilityBanner { get; set; }

    public IReadOnlyList<StatCardViewModel> Stats { get; set; } = Array.Empty<StatCardViewModel>();

    public IReadOnlyList<BookCardViewModel> FeaturedBooks { get; set; } = Array.Empty<BookCardViewModel>();

    public IReadOnlyList<BookCardViewModel> RecentlyAddedBooks { get; set; } = Array.Empty<BookCardViewModel>();

    public IReadOnlyList<HomeCategoryViewModel> Categories { get; set; } = Array.Empty<HomeCategoryViewModel>();

    public IReadOnlyList<BorrowingHistoryRowViewModel> MyCurrentBorrowings { get; set; } = Array.Empty<BorrowingHistoryRowViewModel>();

    public IReadOnlyList<BookCardViewModel> RecommendedBooks { get; set; } = Array.Empty<BookCardViewModel>();

    public BorrowTableViewModel RecentActivity { get; set; } = new();
}

public sealed class StudentFineSummaryRowViewModel
{
    public string FineId { get; set; } = string.Empty;
    public string BookTitle { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Currency { get; set; } = "KES";
    public string Reason { get; set; } = string.Empty;
    public string IssuedAtEat { get; set; } = string.Empty;
}

public sealed class StudentDashboardViewModel
{
    public string StudentName { get; set; } = string.Empty;

    public AlertBannerViewModel Notice { get; set; } = new();

    public IReadOnlyList<StatCardViewModel> Stats { get; set; } = Array.Empty<StatCardViewModel>();

    public BorrowTableViewModel LoansTable { get; set; } = new();

    public IReadOnlyList<BorrowingHistoryRowViewModel> CurrentLoans { get; set; } = Array.Empty<BorrowingHistoryRowViewModel>();

    public IReadOnlyList<BorrowingHistoryRowViewModel> PendingRequests { get; set; } = Array.Empty<BorrowingHistoryRowViewModel>();

    public IReadOnlyList<StudentFineSummaryRowViewModel> UnpaidFines { get; set; } = Array.Empty<StudentFineSummaryRowViewModel>();

    public decimal TotalUnpaidFinesKes { get; set; }

    public IReadOnlyList<BookCardViewModel> RecommendedBooks { get; set; } = Array.Empty<BookCardViewModel>();
}

public sealed class LibrarianDashboardViewModel
{
    public AlertBannerViewModel Notice { get; set; } = new();

    public IReadOnlyList<StatCardViewModel> Stats { get; set; } = Array.Empty<StatCardViewModel>();

    public BorrowTableViewModel PendingApprovalsTable { get; set; } = new();

    public BorrowTableViewModel CirculationWatchTable { get; set; } = new();

    public IReadOnlyList<BorrowingHistoryRowViewModel> TodaysReturns { get; set; } = Array.Empty<BorrowingHistoryRowViewModel>();

    public string TodayEatLabel { get; set; } = string.Empty;
}

public sealed class SampleUserViewModel
{
    public string Name { get; set; } = string.Empty;

    public string Email { get; set; } = string.Empty;

    public string Role { get; set; } = string.Empty;

    public string Department { get; set; } = string.Empty;

    public string AccountState { get; set; } = "Active";
}

public sealed class TopBorrowedBookViewModel
{
    public string BookId { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public int BorrowCount { get; set; }
}

public sealed class AdminDashboardViewModel
{
    public AlertBannerViewModel Notice { get; set; } = new();

    public IReadOnlyList<StatCardViewModel> Stats { get; set; } = Array.Empty<StatCardViewModel>();

    public IReadOnlyList<string> MonthlyBorrowingLabels { get; set; } = Array.Empty<string>();

    public IReadOnlyList<int> MonthlyBorrowingCounts { get; set; } = Array.Empty<int>();

    public IReadOnlyList<TopBorrowedBookViewModel> MostBorrowedBooks { get; set; } = Array.Empty<TopBorrowedBookViewModel>();

    public IReadOnlyList<SampleUserViewModel> Users { get; set; } = Array.Empty<SampleUserViewModel>();

    public BorrowTableViewModel AuditEventsTable { get; set; } = new();
}
