namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Configuration for late-return fine calculation (rate per East Africa Time calendar day).
/// </summary>
public sealed class FineSettings
{
    public const string SectionName = "FineSettings";

    public decimal DailyRateKes { get; set; } = 20m;

    public string Currency { get; set; } = "KES";
}
