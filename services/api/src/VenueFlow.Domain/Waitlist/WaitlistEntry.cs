using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Domain.Waitlist;

/// <summary>
/// A guest's place in the queue for one sold-out slot. Entries are served
/// first come, first served by <see cref="JoinedAtUtc"/> (then id). A guest
/// has at most one live (waiting or offered) entry per slot. The party size
/// and price come from the quote the guest joined with; an offer keeps that
/// price even after the quote itself has expired.
/// </summary>
public sealed class WaitlistEntry
{
    private WaitlistEntry()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid GuestId { get; private set; }

    public Guid SlotId { get; private set; }

    public Guid QuoteId { get; private set; }

    public int PartySize { get; private set; }

    public WaitlistEntryStatus Status { get; private set; }

    /// <summary>The key the entry was created with; a retry with it returns this entry.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    /// <summary>The entry's place in the queue.</summary>
    public DateTimeOffset JoinedAtUtc { get; private set; }

    /// <summary>When the entry was booked, declined or lapsed.</summary>
    public DateTimeOffset? ClosedAtUtc { get; private set; }

    /// <summary>True while the entry can still get or hold an offer.</summary>
    public bool IsLive => Status is WaitlistEntryStatus.Waiting or WaitlistEntryStatus.Offered;

    /// <summary>
    /// Puts the guest in the queue with their quote. The caller has locked the
    /// slot and checked that the party no longer fits; this checks the quote
    /// is the guest's, still valid and for this exact slot.
    /// </summary>
    public static WaitlistEntry Join(Guid id, Guid guestId, InventorySlot slot, QuoteSnapshot quote, string idempotencyKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(quote);
        if (id == Guid.Empty || guestId == Guid.Empty)
        {
            throw new DomainException("waitlist_reference_required", "A waitlist entry needs an id and a guest.");
        }

        if (quote.GuestId != guestId)
        {
            throw new DomainException("quote_not_found", "No quote with that id.");
        }

        if (quote.IsExpired(now))
        {
            throw new DomainException("quote_expired", "This quote has expired. Ask for a fresh price before joining the waitlist.");
        }

        if (quote.RoomId != slot.RoomId || quote.SlotStartUtc != slot.StartUtc || quote.SlotEndUtc != slot.EndUtc)
        {
            throw new DomainException("hold_slot_mismatch", "The quote is for a different slot.");
        }

        if (slot.StartUtc <= now)
        {
            throw new DomainException("slot_in_past", "That slot has already started.");
        }

        return new WaitlistEntry
        {
            Id = id,
            GuestId = guestId,
            SlotId = slot.Id,
            QuoteId = quote.Id,
            PartySize = quote.PartySize,
            Status = WaitlistEntryStatus.Waiting,
            IdempotencyKey = IdempotencyKeys.Require(idempotencyKey),
            JoinedAtUtc = Times.TrimToMicroseconds(now),
        };
    }

    /// <summary>Waiting → offered, when an offer is made to this entry.</summary>
    public void MarkOffered()
    {
        Require(WaitlistEntryStatus.Waiting);
        Status = WaitlistEntryStatus.Offered;
    }

    /// <summary>Offered → booked.</summary>
    public void MarkBooked(DateTimeOffset now) => Close(WaitlistEntryStatus.Booked, now);

    /// <summary>Offered → declined.</summary>
    public void MarkDeclined(DateTimeOffset now) => Close(WaitlistEntryStatus.Declined, now);

    /// <summary>Offered → lapsed, when the offer ran out.</summary>
    public void MarkLapsed(DateTimeOffset now) => Close(WaitlistEntryStatus.Lapsed, now);

    private void Close(WaitlistEntryStatus next, DateTimeOffset now)
    {
        Require(WaitlistEntryStatus.Offered);
        Status = next;
        ClosedAtUtc = Times.TrimToMicroseconds(now);
    }

    private void Require(WaitlistEntryStatus expected)
    {
        if (Status != expected)
        {
            throw new DomainException("waitlist_transition_invalid", $"A {Status.ToString().ToLowerInvariant()} waitlist entry cannot change that way.");
        }
    }
}
