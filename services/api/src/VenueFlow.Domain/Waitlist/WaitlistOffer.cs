using VenueFlow.Domain.Bookings;

namespace VenueFlow.Domain.Waitlist;

/// <summary>
/// The seats freed for one waitlist entry, held by a real <see cref="Hold"/>
/// for <see cref="OfferFor"/> (never past the slot's start). The offer and its
/// hold expire at the same instant, so the seats count against the slot for
/// exactly as long as the offer can be accepted. An entry has at most one
/// pending offer and a hold belongs to at most one offer.
/// </summary>
public sealed class WaitlistOffer
{
    /// <summary>How long a guest has to accept before the seats go to the next entry.</summary>
    public static readonly TimeSpan OfferFor = TimeSpan.FromMinutes(30);

    private WaitlistOffer()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid EntryId { get; private set; }

    public Guid GuestId { get; private set; }

    public Guid SlotId { get; private set; }

    public Guid HoldId { get; private set; }

    public WaitlistOfferStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    /// <summary>The same instant as the hold's expiry.</summary>
    public DateTimeOffset ExpiresAtUtc { get; private set; }

    /// <summary>When the offer was accepted, declined or marked expired.</summary>
    public DateTimeOffset? DecidedAtUtc { get; private set; }

    /// <summary>The booking an accepted offer became.</summary>
    public Guid? BookingId { get; private set; }

    /// <summary>The status a guest should see now: a pending offer past its expiry is expired.</summary>
    public WaitlistOfferStatus StatusAt(DateTimeOffset now) =>
        Status == WaitlistOfferStatus.Pending && now >= ExpiresAtUtc ? WaitlistOfferStatus.Expired : Status;

    /// <summary>Offers <paramref name="hold"/>'s seats to <paramref name="entry"/>, which moves to offered.</summary>
    public static WaitlistOffer Make(Guid id, WaitlistEntry entry, Hold hold)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(hold);
        if (hold.IdempotencyKey != Hold.OfferKey(id) || hold.GuestId != entry.GuestId || hold.SlotId != entry.SlotId
            || hold.QuoteId != entry.QuoteId || hold.Status != HoldStatus.Active)
        {
            throw new DomainException("waitlist_offer_hold_mismatch", "An offer needs an active hold made for it.");
        }

        entry.MarkOffered();
        return new WaitlistOffer
        {
            Id = id,
            EntryId = entry.Id,
            GuestId = entry.GuestId,
            SlotId = entry.SlotId,
            HoldId = hold.Id,
            Status = WaitlistOfferStatus.Pending,
            CreatedAtUtc = hold.CreatedAtUtc,
            ExpiresAtUtc = hold.ExpiresAtUtc,
        };
    }

    /// <summary>Records that the offer became <paramref name="bookingId"/>. The caller confirmed the hold.</summary>
    public void Accept(Guid bookingId, WaitlistEntry entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(entry);
        RequirePending(now);
        Status = WaitlistOfferStatus.Accepted;
        BookingId = bookingId;
        DecidedAtUtc = Times.TrimToMicroseconds(now);
        entry.MarkBooked(now);
    }

    /// <summary>Turns the offer down and gives the hold's seats back.</summary>
    public void Decline(Hold hold, WaitlistEntry entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(entry);
        RequirePending(now);
        hold.Release(now);
        Status = WaitlistOfferStatus.Declined;
        DecidedAtUtc = Times.TrimToMicroseconds(now);
        entry.MarkDeclined(now);
    }

    /// <summary>Records that a pending offer ran out. Returns false (and changes nothing) for any other offer.</summary>
    public bool MarkExpired(Hold hold, WaitlistEntry entry, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(entry);
        if (Status != WaitlistOfferStatus.Pending || now < ExpiresAtUtc)
        {
            return false;
        }

        hold.MarkExpired(now);
        Status = WaitlistOfferStatus.Expired;
        DecidedAtUtc = Times.TrimToMicroseconds(now);
        entry.MarkLapsed(now);
        return true;
    }

    private void RequirePending(DateTimeOffset now)
    {
        switch (StatusAt(now))
        {
            case WaitlistOfferStatus.Pending:
                return;
            case WaitlistOfferStatus.Expired:
                throw new DomainException("waitlist_offer_expired", "This offer has expired and the seats went to the next guest in line.");
            case WaitlistOfferStatus.Accepted:
                throw new DomainException("waitlist_offer_accepted", "This offer has already been accepted.");
            default:
                throw new DomainException("waitlist_offer_declined", "This offer has already been declined.");
        }
    }
}
