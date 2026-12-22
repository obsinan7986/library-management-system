using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public sealed record ReturnOutcome(
    BorrowRequest BorrowRequest,
    Fine? CreatedFine,
    int DaysLateEat);

public sealed record StudentReturnOutcome(
    BorrowRequest BorrowRequest,
    bool ReturnedImmediately,
    Fine? CreatedFine,
    int DaysLateEat);

public sealed record FineSummary(
    string Id,
    string BorrowRequestId,
    string BookTitle,
    string StudentId,
    string StudentName,
    string StudentEmail,
    decimal Amount,
    string Currency,
    string Reason,
    bool IsPaid,
    bool IsWaived,
    bool IsSettled,
    DateTime IssuedAtUtc,
    DateTime? PaidAtUtc,
    DateTime? WaivedAtUtc,
    string? WaiveReason);

public interface IReturnAndFineService
{
    public const int MaxExtensionDays = 7;
    public const int MaxExtensionsPerLoan = 1;

    Task<IReadOnlyList<BorrowRequestSummary>> SearchActiveLoansAsync(
        string? query = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<ReturnOutcome>> ReturnBookAsync(
        string requestId,
        string librarianUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<StudentReturnOutcome>> RequestStudentReturnAsync(
        string requestId,
        string studentUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> CancelStudentReturnRequestAsync(
        string requestId,
        string studentUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BorrowRequestSummary>> SearchReturnRequestsAsync(
        string? query = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<ReturnOutcome>> ConfirmReturnRequestAsync(
        string requestId,
        string librarianUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<BorrowRequest>> ExtendDueDateAsync(
        string requestId,
        int extensionDays,
        string reason,
        string librarianUserId,
        CancellationToken cancellationToken = default);

    Task<int> ProcessOverdueLoansAsync(CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FineSummary>> GetStudentFinesAsync(
        string studentUserId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<FineSummary>> GetFinesAsync(
        string? statusFilter = null,
        string? query = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> MarkFinePaidAsync(
        string fineId,
        string librarianUserId,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> WaiveFineAsync(
        string fineId,
        string adminUserId,
        string reason,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> MakeLoanOverdueForDevelopmentAsync(
        string requestId,
        int daysPastDue = 3,
        CancellationToken cancellationToken = default);
}
