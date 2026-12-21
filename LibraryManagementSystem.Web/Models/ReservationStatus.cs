namespace LibraryManagementSystem.Web.Models;

/// <summary>
/// Persisted lifecycle states for a book reservation.
/// </summary>
public enum ReservationStatus
{
    Waiting,
    Ready,
    Fulfilled,
    Cancelled,
    Expired
}
