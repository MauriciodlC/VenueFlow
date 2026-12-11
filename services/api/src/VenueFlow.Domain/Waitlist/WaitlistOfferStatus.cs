namespace VenueFlow.Domain.Waitlist;

public enum WaitlistOfferStatus
{
    /// <summary>Holds the seats until <see cref="WaitlistOffer.ExpiresAtUtc"/>.</summary>
    Pending,

    /// <summary>Turned into a booking.</summary>
    Accepted,

    /// <summary>Turned down; the seats went to the next entry or back on sale.</summary>
    Declined,

    /// <summary>Not answered in time.</summary>
    Expired,
}
