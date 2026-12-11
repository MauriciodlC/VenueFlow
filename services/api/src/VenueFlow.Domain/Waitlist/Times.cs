namespace VenueFlow.Domain.Waitlist;

internal static class Times
{
    // PostgreSQL keeps microseconds; trimming means the values returned at
    // creation are exactly the ones read back later.
    public static DateTimeOffset TrimToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
