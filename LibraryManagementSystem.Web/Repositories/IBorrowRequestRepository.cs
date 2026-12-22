using LibraryManagementSystem.Web.Models;

namespace LibraryManagementSystem.Web.Repositories;

public interface IBorrowRequestRepository
{
    Task<BorrowRequest?> GetByIdAsync(string id, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetByUserIdAsync(string userId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetByBookIdAsync(string bookId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetByStatusAsync(BorrowRequestStatus status, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetOverdueAsync(DateTime? asOfUtc = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedOverdueAsync(DateTime asOfUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<BorrowRequest>> GetUnnotifiedDueSoonAsync(DateTime nowUtc, DateTime dueBeforeUtc, CancellationToken cancellationToken = default);
    Task<bool> HasActiveLoansAsync(string bookId, CancellationToken cancellationToken = default);
    Task<long> CountPendingOrApprovedByUserAsync(string userId, CancellationToken cancellationToken = default);
    Task<bool> HasPendingOrApprovedForBookAsync(string userId, string bookId, CancellationToken cancellationToken = default);
    Task<bool> HasOverdueByUserAsync(string userId, DateTime asOfUtc, CancellationToken cancellationToken = default);
    Task<BorrowRequest> CreateAsync(BorrowRequest request, CancellationToken cancellationToken = default);
    Task<bool> UpdateAsync(BorrowRequest request, CancellationToken cancellationToken = default);
    Task<bool> TryApprovePendingAsync(
        string requestId,
        string reviewerUserId,
        DateTime borrowDateUtc,
        DateTime dueDateUtc,
        DateTime reviewedAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryRejectPendingAsync(
        string requestId,
        string reviewerUserId,
        string reason,
        DateTime reviewedAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryCancelPendingAsync(
        string requestId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryReturnApprovedAsync(
        string requestId,
        string librarianUserId,
        DateTime returnDateUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryRequestReturnAsync(
        string requestId,
        string studentUserId,
        DateTime returnRequestedAtUtc,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryCancelReturnRequestAsync(
        string requestId,
        string studentUserId,
        DateTime cancelledAtUtc,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryReturnDigitalAsync(
        string requestId,
        string studentUserId,
        DateTime returnDateUtc,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryConfirmReturnRequestedAsync(
        string requestId,
        string librarianUserId,
        DateTime confirmedAtUtc,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryMarkOverdueNotifiedAsync(
        string requestId,
        DateTime notifiedAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryMarkDueSoonNotifiedAsync(
        string requestId,
        DateTime notifiedAtUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TrySetDueDateForDevelopmentAsync(
        string requestId,
        DateTime dueDateUtc,
        CancellationToken cancellationToken = default);
    Task<bool> TryExtendDueDateAsync(
        string requestId,
        DateTime expectedDueDateUtc,
        DateTime newDueDateUtc,
        string reason,
        string librarianUserId,
        DateTime extendedAtUtc,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> TryRecordResourceFirstOpenAsync(
        string borrowRequestId,
        string resourceId,
        CancellationToken cancellationToken = default) => Task.FromResult(false);
    Task<bool> DeleteAsync(string id, CancellationToken cancellationToken = default);
}
