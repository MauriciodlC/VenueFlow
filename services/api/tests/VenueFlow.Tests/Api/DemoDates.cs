namespace VenueFlow.Tests.Api;

/// <summary>
/// Dates for tests that read live availability. Slots that already started
/// are never offered, so these always look a few days ahead and skip the
/// dates the demo schedules close or limit (8 Dec, 24-25 Dec).
/// </summary>
internal static class DemoDates
{
    public static DateOnly Next(DayOfWeek weekday, int minDaysAhead = 2)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(minDaysAhead);
        while (date.DayOfWeek != weekday || IsDemoException(date))
        {
            date = date.AddDays(1);
        }

        return date;
    }

    /// <summary>The most recent <paramref name="weekday"/> at least two days ago.</summary>
    public static DateOnly Previous(DayOfWeek weekday)
    {
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-2);
        while (date.DayOfWeek != weekday)
        {
            date = date.AddDays(-1);
        }

        return date;
    }

    /// <summary>The UTC instant of a local wall-clock time at the venue.</summary>
    public static DateTimeOffset Utc(string timeZoneId, DateOnly date, TimeOnly time)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(timeZoneId);
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    private static bool IsDemoException(DateOnly date) =>
        (date.Month, date.Day) is (12, 8) or (12, 24) or (12, 25);
}
