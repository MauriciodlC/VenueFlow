namespace VenueFlow.Domain.Waitlist;

public enum WaitlistEntryStatus
{
    /// <summary>In the queue for its slot, ordered by <see cref="WaitlistEntry.JoinedAtUtc"/>.</summary>
    Waiting,

    /// <summary>Has one pending offer that holds the party's seats.</summary>
    Offered,

    /// <summary>The guest accepted the offer; the entry ended in a booking.</summary>
    Booked,

    /// <summary>The guest declined the offer.</summary>
    Declined,

    /// <summary>The offer ran out before the guest answered.</summary>
    Lapsed,
}
