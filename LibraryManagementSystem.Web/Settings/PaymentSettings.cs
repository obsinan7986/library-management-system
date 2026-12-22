namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Configuration settings selecting the payment provider for paid digital downloads.
/// </summary>
public sealed class PaymentSettings
{
    public const string SectionName = "PaymentSettings";

    public string Provider { get; set; } = "Fake";

    public string Currency { get; set; } = "KES";
}
