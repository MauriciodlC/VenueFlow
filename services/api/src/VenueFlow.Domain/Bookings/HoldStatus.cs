namespace VenueFlow.Domain.Bookings;

public enum HoldStatus
{
    /// <summary>Counts against the slot's capacity until <see cref="Hold.ExpiresAtUtc"/>.</summary>
    Active,

    /// <summary>Turned into a booking; the booking now carries the seats.</summary>
    Confirmed,

    /// <summary>Ran out of time before it was confirmed; its seats are free again.</summary>
    Expired,

    /// <summary>Given back before its expiry (a declined waitlist offer); its seats are free again.</summary>
    Released,
}
