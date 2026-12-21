using LibraryManagementSystem.Web.Settings;
using Microsoft.Extensions.Configuration;

namespace LibraryManagementSystem.Tests;

public class MongoDbSettingsTests
{
    [Fact]
    public void Defaults_UseLibraryDbAndEmptyConnectionString()
    {
        var settings = new MongoDbSettings();

        Assert.Equal("MongoDbSettings", MongoDbSettings.SectionName);
        Assert.Equal("library_db", settings.DatabaseName);
        Assert.Equal(string.Empty, settings.ConnectionString);
    }

    [Fact]
    public void ConfigurationBinding_PopulatesConnectionStringAndDatabaseName()
    {
        var configData = new Dictionary<string, string?>
        {
            ["MongoDbSettings:ConnectionString"] = "mongodb+srv://user:pass@cluster.example.mongodb.net/?retryWrites=true&w=majority",
            ["MongoDbSettings:DatabaseName"] = "library_db"
        };

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(configData)
            .Build();

        var settings = new MongoDbSettings();
        configuration.GetSection(MongoDbSettings.SectionName).Bind(settings);

        Assert.Equal("mongodb+srv://user:pass@cluster.example.mongodb.net/?retryWrites=true&w=majority", settings.ConnectionString);
        Assert.Equal("library_db", settings.DatabaseName);
    }

    [Fact]
    public void AppSettingsJson_DoesNotContainConnectionString()
    {
        var appSettingsPath = Path.Combine(
            AppContext.BaseDirectory,
            "..", "..", "..", "..",
            "LibraryManagementSystem.Web",
            "appsettings.json");

        var fullPath = Path.GetFullPath(appSettingsPath);
        Assert.True(File.Exists(fullPath), $"Expected appsettings.json at {fullPath}");

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(fullPath, optional: false)
            .Build();

        var section = configuration.GetSection(MongoDbSettings.SectionName);
        Assert.Equal("library_db", section["DatabaseName"]);
        Assert.Null(section["ConnectionString"]);
    }
}
