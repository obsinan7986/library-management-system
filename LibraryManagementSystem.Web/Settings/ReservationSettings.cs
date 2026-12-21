namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Configuration governing reservation queue limits, hold durations, and expiry checks.
/// </summary>
public sealed class ReservationSettings
{
    public const string SectionName = "ReservationSettings";

    public int HoldDurationHours { get; set; } = 48;

    public int MaxActiveReservations { get; set; } = 3;

    public int ExpiryCheckIntervalMinutes { get; set; } = 5;
}
