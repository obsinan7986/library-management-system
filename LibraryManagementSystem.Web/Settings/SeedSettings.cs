namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Configuration for development seed credentials. Password must be supplied via .NET User Secrets ('Seed:Password').
/// </summary>
public sealed class SeedSettings
{
    public const string SectionName = "Seed";

    public string Password { get; set; } = string.Empty;
}
