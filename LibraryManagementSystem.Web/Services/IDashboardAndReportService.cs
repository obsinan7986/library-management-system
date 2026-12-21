using LibraryManagementSystem.Web.ViewModels;

namespace LibraryManagementSystem.Web.Services;

public interface IDashboardAndReportService
{
    Task<StudentDashboardViewModel> GetStudentDashboardAsync(
        string studentUserId,
        CancellationToken cancellationToken = default);

    Task<LibrarianDashboardViewModel> GetLibrarianDashboardAsync(
        CancellationToken cancellationToken = default);

    Task<AdminDashboardViewModel> GetAdminDashboardAsync(
        CancellationToken cancellationToken = default);

    Task<BorrowingHistoryPageViewModel> GetBorrowingHistoryAsync(
        string currentUserId,
        bool isStaff,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        string? query,
        int page = 1,
        int pageSize = 10,
        CancellationToken cancellationToken = default);

    Task<ReportsPageViewModel> GetReportAsync(
        ReportTab tab,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        CancellationToken cancellationToken = default);

    Task<(byte[] Content, string FileName)> ExportReportCsvAsync(
        ReportTab tab,
        DateOnly? fromDate,
        DateOnly? toDate,
        string? statusFilter,
        CancellationToken cancellationToken = default);
}
