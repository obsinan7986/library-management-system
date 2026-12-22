using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Services;

public sealed record BorrowRequestSummary(
    string Id,
    string BookId,
    string BookTitle,
    string BookAuthor,
    string BookIsbn,
    int BookAvailableCopies,
    int BookTotalCopies,
    string StudentId,
    string StudentName,
    string StudentEmail,
    BorrowRequestStatus Status,
    bool IsOverdue,
    int DaysLateEat,
    decimal AccruedOverdueAmountKes,
    DateTime RequestDateUtc,
    DateTime? BorrowDateUtc,
    DateTime? DueDateUtc,
    DateTime? ReturnDateUtc,
    string? RejectionReason,
    DateTime? CancelledAtUtc,
    int ExtensionCount = 0,
    string? ExtensionReason = null,
    DateTime? ExtendedAtUtc = null,
    bool HasUnpaidFine = false,
    string? ReservationId = null,
    bool IsDigitalLoan = false,
    DateTime? ReturnRequestedAtUtc = null);

public interface IBorrowService
{
    public const int MaxActiveOrPendingRequests = 3;
    public const int LoanDurationDays = 14;

    Task<ServiceResult<BorrowRequest>> RequestBorrowAsync(
        string studentUserId,
        string bookId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> CancelRequestAsync(
        string requestId,
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult<BorrowRequest>> ApproveRequestAsync(
        string requestId,
        string librarianUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<ServiceResult> RejectRequestAsync(
        string requestId,
        string librarianUserId,
        string reason,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BorrowRequestSummary>> GetStudentBorrowingsAsync(
        string studentUserId,
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<BorrowRequestSummary>> GetPendingRequestsAsync(
        DateTime? utcNow = null,
        CancellationToken cancellationToken = default);
}
