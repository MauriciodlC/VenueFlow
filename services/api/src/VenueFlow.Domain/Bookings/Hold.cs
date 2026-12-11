using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Domain.Bookings;

/// <summary>
/// A temporary claim on seats in one slot, made from a saved quote. The seats
/// count against the slot until the hold is confirmed or its server-side
/// expiry passes; nothing on the client can extend it. Expiry is judged from
/// <see cref="ExpiresAtUtc"/> at the moment of each check, so a hold that ran
/// out stops counting even before anything marks it <see cref="HoldStatus.Expired"/>.
/// </summary>
public sealed class Hold
{
    /// <summary>How long a guest has to confirm before the seats go back on sale.</summary>
    public static readonly TimeSpan HoldFor = TimeSpan.FromMinutes(10);

    private Hold()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid GuestId { get; private set; }

    public Guid SlotId { get; private set; }

    public Guid QuoteId { get; private set; }

    /// <summary>Seats claimed: the quote's party size.</summary>
    public int Quantity { get; private set; }

    public HoldStatus Status { get; private set; }

    /// <summary>The key the hold was created with; a retry with it returns this hold.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    /// <summary>When the hold was confirmed or marked expired.</summary>
    public DateTimeOffset? ClosedAtUtc { get; private set; }

    /// <summary>True while the hold still claims its seats.</summary>
    public bool IsActiveAt(DateTimeOffset now) => Status == HoldStatus.Active && now < ExpiresAtUtc;

    /// <summary>The status a guest should see now: an active hold past its expiry is expired.</summary>
    public HoldStatus StatusAt(DateTimeOffset now) =>
        Status == HoldStatus.Active && now >= ExpiresAtUtc ? HoldStatus.Expired : Status;

    /// <summary>
    /// Holds the quote's seats in <paramref name="slot"/>. The caller has locked the
    /// slot and checked there are enough seats left; this checks the quote is the
    /// guest's, still valid and for this exact slot. The hold never outlives the
    /// slot's start.
    /// </summary>
    public static Hold Place(Guid id, Guid guestId, InventorySlot slot, QuoteSnapshot quote, string idempotencyKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(quote);
        if (id == Guid.Empty || guestId == Guid.Empty)
        {
            throw new DomainException("hold_reference_required", "A hold needs an id and a guest.");
        }

        if (quote.GuestId != guestId)
        {
            // Another guest's quote is reported exactly like a missing one.
            throw new DomainException("quote_not_found", "No quote with that id.");
        }

        if (quote.IsExpired(now))
        {
            throw new DomainException("quote_expired", "This quote has expired. Ask for a fresh price before holding the slot.");
        }

        if (quote.RoomId != slot.RoomId || quote.SlotStartUtc != slot.StartUtc || quote.SlotEndUtc != slot.EndUtc)
        {
            throw new DomainException("hold_slot_mismatch", "The quote is for a different slot.");
        }

        if (slot.StartUtc <= now)
        {
            throw new DomainException("slot_in_past", "That slot has already started.");
        }

        var created = TrimToMicroseconds(now);
        var expires = created + HoldFor;
        return new Hold
        {
            Id = id,
            GuestId = guestId,
            SlotId = slot.Id,
            QuoteId = quote.Id,
            Quantity = quote.PartySize,
            Status = HoldStatus.Active,
            IdempotencyKey = IdempotencyKeys.Require(idempotencyKey),
            CreatedAtUtc = created,
            ExpiresAtUtc = expires < slot.StartUtc ? expires : slot.StartUtc,
        };
    }

    /// <summary>
    /// Holds the seats of a waitlist offer for <paramref name="holdFor"/> (capped at
    /// the slot's start). Unlike <see cref="Place"/> the quote may have expired: the
    /// guest keeps the price they were quoted when they joined the waitlist. The
    /// caller has locked the slot and checked the seats are free.
    /// </summary>
    public static Hold PlaceForOffer(Guid id, Guid offerId, InventorySlot slot, QuoteSnapshot quote, TimeSpan holdFor, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(quote);
        if (id == Guid.Empty || offerId == Guid.Empty)
        {
            throw new DomainException("hold_reference_required", "A hold needs an id and an offer.");
        }

        if (holdFor <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(holdFor), "An offer hold needs a positive duration.");
        }

        if (quote.RoomId != slot.RoomId || quote.SlotStartUtc != slot.StartUtc || quote.SlotEndUtc != slot.EndUtc)
        {
            throw new DomainException("hold_slot_mismatch", "The quote is for a different slot.");
        }

        var created = TrimToMicroseconds(now);
        if (slot.StartUtc <= created)
        {
            throw new DomainException("slot_in_past", "That slot has already started.");
        }

        var expires = created + holdFor;
        return new Hold
        {
            Id = id,
            GuestId = quote.GuestId,
            SlotId = slot.Id,
            QuoteId = quote.Id,
            Quantity = quote.PartySize,
            Status = HoldStatus.Active,
            IdempotencyKey = OfferKey(offerId),
            CreatedAtUtc = created,
            ExpiresAtUtc = expires < slot.StartUtc ? expires : slot.StartUtc,
        };
    }

    /// <summary>The hold key of a waitlist offer: one hold per offer, never sent by a client.</summary>
    public static string OfferKey(Guid offerId) => $"waitlist-offer:{offerId:N}";

    /// <summary>Gives an active hold's seats back early. Returns false (and changes nothing) for any other hold.</summary>
    public bool Release(DateTimeOffset now)
    {
        if (!IsActiveAt(now))
        {
            return false;
        }

        Status = HoldStatus.Released;
        ClosedAtUtc = TrimToMicroseconds(now);
        return true;
    }

    /// <summary>Marks the hold as turned into a booking. Only an active, unexpired hold can be confirmed.</summary>
    public void Confirm(DateTimeOffset now)
    {
        switch (StatusAt(now))
        {
            case HoldStatus.Active:
                Status = HoldStatus.Confirmed;
                ClosedAtUtc = TrimToMicroseconds(now);
                return;
            case HoldStatus.Expired:
                throw new DomainException("hold_expired", "This hold has expired and its seats were released. Start again from a fresh quote.");
            default:
                throw new DomainException("hold_already_confirmed", "This hold has already been confirmed.");
        }
    }

    /// <summary>Records that an active hold ran out. Returns false (and changes nothing) for any other hold.</summary>
    public bool MarkExpired(DateTimeOffset now)
    {
        if (Status != HoldStatus.Active || now < ExpiresAtUtc)
        {
            return false;
        }

        Status = HoldStatus.Expired;
        ClosedAtUtc = TrimToMicroseconds(now);
        return true;
    }

    // PostgreSQL keeps microseconds; trimming means the values returned at
    // creation are exactly the ones read back later.
    private static DateTimeOffset TrimToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}
