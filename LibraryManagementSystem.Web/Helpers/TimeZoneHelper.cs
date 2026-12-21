namespace LibraryManagementSystem.Web.Helpers;

/// <summary>
/// Converts UTC timestamps stored in MongoDB to East Africa Time (EAT, UTC+03:00) for display.
/// </summary>
public static class TimeZoneHelper
{
    public static TimeZoneInfo EastAfricaTimeZone { get; } = ResolveEastAfricaTimeZone();

    public static DateTime ToEastAfricaTime(DateTime utcDateTime)
    {
        var utc = utcDateTime.Kind == DateTimeKind.Utc
            ? utcDateTime
            : DateTime.SpecifyKind(utcDateTime, DateTimeKind.Utc);

        return TimeZoneInfo.ConvertTimeFromUtc(utc, EastAfricaTimeZone);
    }

    public static DateOnly ToEastAfricaDate(DateTime utcDateTime)
    {
        return DateOnly.FromDateTime(ToEastAfricaTime(utcDateTime));
    }

    public static DateTime ConvertEatDateStartToUtc(DateOnly eatDate)
    {
        var eatMidnight = eatDate.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return TimeZoneInfo.ConvertTimeToUtc(eatMidnight, EastAfricaTimeZone);
    }

    public static DateTime ConvertEatDateEndExclusiveToUtc(DateOnly eatDate)
    {
        return ConvertEatDateStartToUtc(eatDate.AddDays(1));
    }

    public static string FormatEastAfrica(DateTime? utcDateTime, string format = "MMM dd, yyyy HH:mm")
    {
        return utcDateTime.HasValue
            ? $"{ToEastAfricaTime(utcDateTime.Value).ToString(format)} EAT"
            : "—";
    }

    /// <summary>
    /// Counts late days by East Africa Time calendar date (0 if returned on or before the due date in EAT).
    /// </summary>
    public static int CalculateDaysLateEat(DateTime? dueDateUtc, DateTime asOfUtc)
    {
        if (!dueDateUtc.HasValue)
        {
            return 0;
        }

        var dueEatDate = DateOnly.FromDateTime(ToEastAfricaTime(dueDateUtc.Value));
        var asOfEatDate = DateOnly.FromDateTime(ToEastAfricaTime(asOfUtc));
        var diff = asOfEatDate.DayNumber - dueEatDate.DayNumber;
        return diff > 0 ? diff : 0;
    }

    private static TimeZoneInfo ResolveEastAfricaTimeZone()
    {
        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById("Africa/Nairobi");
        }
        catch (TimeZoneNotFoundException)
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("E. Africa Standard Time");
            }
            catch (TimeZoneNotFoundException)
            {
                return TimeZoneInfo.CreateCustomTimeZone(
                    "EAT",
                    TimeSpan.FromHours(3),
                    "East Africa Time",
                    "East Africa Time");
            }
        }
    }
}
