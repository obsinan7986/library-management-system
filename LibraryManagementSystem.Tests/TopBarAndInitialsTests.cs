using LibraryManagementSystem.Web.Helpers;

namespace LibraryManagementSystem.Tests;

public class TopBarAndInitialsTests
{
    [Theory]
    [InlineData("abdusebur yusuf", "AY")]
    [InlineData("  abdusebur   yusuf  ", "AY")]
    [InlineData("Obsa Tesfaye", "OT")]
    [InlineData("John Ronald Reuel Tolkien", "JT")]
    [InlineData("Admin", "A")]
    [InlineData("   librarian   ", "L")]
    [InlineData("", "U")]
    [InlineData("     ", "U")]
    [InlineData(null, "U")]
    public void GetInitials_HandlesNamesSpacesAndEmptyValuesSafely(string? fullName, string expected)
    {
        var result = NameInitialsHelper.GetInitials(fullName);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void TopBarAndSiteJs_KeepThemeButtonIconOnly_AndProfileAccessible()
    {
        var root = FindSolutionRoot();
        var topBar = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "_TopBar.cshtml"));
        var sidebarDefault = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "Views", "Shared", "Components", "Sidebar", "Default.cshtml"));
        var siteJs = File.ReadAllText(Path.Combine(root, "LibraryManagementSystem.Web", "wwwroot", "js", "site.js"));

        Assert.Contains("NameInitialsHelper.GetInitials", topBar);
        Assert.Contains("class=\"lms-user-avatar\"", topBar);
        Assert.Contains("visually-hidden", topBar);
        Assert.Contains("My Profile", topBar);
        Assert.DoesNotContain("lms-role-badge", topBar);
        Assert.Contains("title=\"@profileLabel\"", topBar);
        Assert.Contains("aria-label=\"@profileLabel\"", topBar);
        Assert.Contains("lms-sidebar-user-role", sidebarDefault);
        Assert.Contains("data-theme-toggle", topBar);
        Assert.Contains("aria-label=\"Switch to dark mode\"", topBar);
        Assert.DoesNotContain("data-theme-label", topBar);
        Assert.DoesNotContain("Dark Mode", topBar);

        Assert.DoesNotContain("data-theme-label", siteJs);
        Assert.DoesNotContain("Dark Mode", siteJs);
        Assert.DoesNotContain("Light Mode", siteJs);
        Assert.Contains("Switch to light mode", siteJs);
        Assert.Contains("Switch to dark mode", siteJs);
    }

    private static string FindSolutionRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "LibraryManagementSystem.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new DirectoryNotFoundException("Could not locate LibraryManagementSystem.slnx.");
    }
}
