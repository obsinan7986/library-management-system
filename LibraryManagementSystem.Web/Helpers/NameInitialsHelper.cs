namespace LibraryManagementSystem.Web.Helpers;

/// <summary>
/// Builds uppercase avatar initials from user display names safely.
/// </summary>
public static class NameInitialsHelper
{
    public static string GetInitials(string? fullName)
    {
        if (string.IsNullOrWhiteSpace(fullName))
        {
            return "U";
        }

        var parts = fullName.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0)
        {
            return "U";
        }

        if (parts.Length == 1)
        {
            return char.ToUpperInvariant(parts[0][0]).ToString();
        }

        var first = char.ToUpperInvariant(parts[0][0]);
        var last = char.ToUpperInvariant(parts[^1][0]);
        return string.Concat(first, last);
    }
}
