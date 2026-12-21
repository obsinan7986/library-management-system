namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Persisted states for a borrow request. Overdue is calculated rather than stored.
/// </summary>
public enum BorrowRequestStatus
{
    Pending,
    Approved,
    Rejected,
    Returned,
    Cancelled
}
