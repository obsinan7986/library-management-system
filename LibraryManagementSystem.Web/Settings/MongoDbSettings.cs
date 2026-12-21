namespace LibraryManagementSystem.Web.Settings;

/// <summary>
/// Strongly-typed configuration settings for connecting to MongoDB Atlas.
/// ConnectionString must be stored in .NET User Secrets (or environment variables), never in appsettings.json.
/// </summary>
public sealed class MongoDbSettings
{
    public const string SectionName = "MongoDbSettings";

    public string ConnectionString { get; set; } = string.Empty;

    public string DatabaseName { get; set; } = "library_db";
}
