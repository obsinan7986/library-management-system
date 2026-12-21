using System.Text;

namespace LibraryManagementSystem.Web.Helpers;

/// <summary>
/// Generates RFC 4180 CSV exports while neutralizing spreadsheet formula injection.
/// </summary>
public static class CsvExportHelper
{
    private static readonly char[] FormulaTriggerPrefixes = ['=', '+', '-', '@', '\t', '\r'];

    public static string SanitizeCell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        if (IsFormulaStart(value[0]))
        {
            return "'" + value;
        }

        var trimmedStart = value.TrimStart();
        if (trimmedStart.Length > 0 && IsFormulaStart(trimmedStart[0]))
        {
            return "'" + value;
        }

        return value;
    }

    public static string FormatCell(string? value)
    {
        var sanitized = SanitizeCell(value);
        if (sanitized.IndexOfAny([',', '"', '\r', '\n']) >= 0)
        {
            return $"\"{sanitized.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return sanitized;
    }

    public static byte[] BuildCsvBytes(IReadOnlyList<string> headers, IEnumerable<IReadOnlyList<string?>> rows)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(",", headers.Select(FormatCell)));

        foreach (var row in rows)
        {
            sb.AppendLine(string.Join(",", row.Select(FormatCell)));
        }

        var preamble = Encoding.UTF8.GetPreamble();
        var body = Encoding.UTF8.GetBytes(sb.ToString());
        var result = new byte[preamble.Length + body.Length];
        Buffer.BlockCopy(preamble, 0, result, 0, preamble.Length);
        Buffer.BlockCopy(body, 0, result, preamble.Length, body.Length);
        return result;
    }

    private static bool IsFormulaStart(char ch) => FormulaTriggerPrefixes.Contains(ch);
}
