namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Configuration for the read-only Microsoft.Extensions.AI student assistant.
/// Keep AiAssistant:ApiKey in .NET User Secrets, never in appsettings.json or code.
/// </summary>
public sealed class AiAssistantSettings
{
    public const string SectionName = "AiAssistant";

    public bool Enabled { get; set; } = true;

    /// <summary>
    /// AI provider name (e.g., "Gemini" or "Disabled").
    /// </summary>
    public string Provider { get; set; } = "Gemini";

    public string Model { get; set; } = "gemini-3.5-flash-lite";

    /// <summary>
    /// Loaded from User Secrets (AiAssistant:ApiKey).
    /// </summary>
    public string? ApiKey { get; set; }

    public int MaxMessageLength { get; set; } = 400;

    public int MaxRequestsPerMinute { get; set; } = 10;
}
