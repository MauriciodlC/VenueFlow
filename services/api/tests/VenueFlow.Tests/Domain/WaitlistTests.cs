using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Waitlist;

namespace VenueFlow.Tests.Domain;

public sealed class WaitlistTests
{
    private static readonly Guid GuestId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid OtherGuestId = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SlotStart = new(2027, 3, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Joining_takes_the_quotes_party_and_needs_the_guests_valid_quote_for_the_slot()
    {
        var slot = Slot(SlotStart);
        var quote = Quote(GuestId, SlotStart, party: 3);

        var entry = WaitlistEntry.Join(Guid.NewGuid(), GuestId, slot, quote, " wait-12345 ", Now);

        Assert.Equal((WaitlistEntryStatus.Waiting, 3, slot.Id, quote.Id, "wait-12345", Now, true), (entry.Status, entry.PartySize, entry.SlotId, entry.QuoteId, entry.IdempotencyKey, entry.JoinedAtUtc, entry.IsLive));
        Assert.Equal("quote_not_found", Code(() => WaitlistEntry.Join(Guid.NewGuid(), OtherGuestId, slot, quote, "wait-12345", Now)));
        Assert.Equal("quote_expired", Code(() => WaitlistEntry.Join(Guid.NewGuid(), GuestId, slot, quote, "wait-12345", Now + QuoteSnapshot.ValidFor)));
        Assert.Equal("hold_slot_mismatch", Code(() => WaitlistEntry.Join(Guid.NewGuid(), GuestId, Slot(SlotStart.AddHours(1)), quote, "wait-12345", Now)));
        Assert.Equal("idempotency_key_required", Code(() => WaitlistEntry.Join(Guid.NewGuid(), GuestId, slot, quote, " ", Now)));
        var soon = Now.AddMinutes(5);
        Assert.Equal("slot_in_past", Code(() => WaitlistEntry.Join(Guid.NewGuid(), GuestId, Slot(soon), Quote(GuestId, soon, 1), "wait-12345", soon)));
    }

    [Fact]
    public void An_offer_holds_the_partys_seats_for_thirty_minutes_at_the_joining_price_even_after_the_quote_expired()
    {
        var slot = Slot(SlotStart);
        var quote = Quote(GuestId, SlotStart, party: 2);
        var entry = WaitlistEntry.Join(Guid.NewGuid(), GuestId, slot, quote, "wait-12345", Now);
        var later = Now.AddHours(5);
        var offerId = Guid.NewGuid();

        var hold = Hold.PlaceForOffer(Guid.NewGuid(), offerId, slot, quote, WaitlistOffer.OfferFor, later);
        var offer = WaitlistOffer.Make(offerId, entry, hold);

        Assert.Equal((GuestId, 2, quote.Id, HoldStatus.Active, Hold.OfferKey(offerId)), (hold.GuestId, hold.Quantity, hold.QuoteId, hold.Status, hold.IdempotencyKey));
        Assert.Equal((WaitlistOfferStatus.Pending, later, later + WaitlistOffer.OfferFor, hold.Id), (offer.Status, offer.CreatedAtUtc, offer.ExpiresAtUtc, offer.HoldId));
        Assert.Equal(hold.ExpiresAtUtc, offer.ExpiresAtUtc);
        Assert.Equal(WaitlistEntryStatus.Offered, entry.Status);
        Assert.Equal(WaitlistOfferStatus.Expired, offer.StatusAt(offer.ExpiresAtUtc));

        // A second offer for the same entry, or a hold made for another offer, is refused.
        var other = Hold.PlaceForOffer(Guid.NewGuid(), Guid.NewGuid(), slot, quote, WaitlistOffer.OfferFor, later);
        Assert.Equal("waitlist_offer_hold_mismatch", Code(() => WaitlistOffer.Make(offerId, entry, other)));
        var again = Guid.NewGuid();
        Assert.Equal("waitlist_transition_invalid", Code(() => WaitlistOffer.Make(again, entry, Hold.PlaceForOffer(Guid.NewGuid(), again, slot, quote, WaitlistOffer.OfferFor, later))));
    }

    [Fact]
    public void An_offer_hold_never_outlives_the_slot_start_and_none_is_made_once_it_started()
    {
        var soon = Now.AddMinutes(10);
        var quote = Quote(GuestId, soon, 1);

        var hold = Hold.PlaceForOffer(Guid.NewGuid(), Guid.NewGuid(), Slot(soon), quote, WaitlistOffer.OfferFor, Now);

        Assert.Equal(soon, hold.ExpiresAtUtc);
        Assert.Equal("slot_in_past", Code(() => Hold.PlaceForOffer(Guid.NewGuid(), Guid.NewGuid(), Slot(soon), quote, WaitlistOffer.OfferFor, soon)));
    }

    [Fact]
    public void Accepting_books_the_entry_and_a_decided_or_expired_offer_cannot_change_again()
    {
        var (entry, offer, _) = Offered();
        var bookingId = Guid.NewGuid();

        offer.Accept(bookingId, entry, Now.AddMinutes(1));

        Assert.Equal((WaitlistOfferStatus.Accepted, (Guid?)bookingId, (DateTimeOffset?)Now.AddMinutes(1)), (offer.Status, offer.BookingId, offer.DecidedAtUtc));
        Assert.Equal((WaitlistEntryStatus.Booked, false), (entry.Status, entry.IsLive));
        Assert.Equal("waitlist_offer_accepted", Code(() => offer.Accept(Guid.NewGuid(), entry, Now.AddMinutes(2))));

        var (late, expired, _) = Offered();
        Assert.Equal("waitlist_offer_expired", Code(() => expired.Accept(Guid.NewGuid(), late, expired.ExpiresAtUtc)));
        Assert.Equal(WaitlistEntryStatus.Offered, late.Status);
    }

    [Fact]
    public void Declining_releases_the_hold_and_closes_the_entry()
    {
        var (entry, offer, hold) = Offered();

        offer.Decline(hold, entry, Now.AddMinutes(3));

        Assert.Equal((WaitlistOfferStatus.Declined, HoldStatus.Released, WaitlistEntryStatus.Declined), (offer.Status, hold.Status, entry.Status));
        Assert.False(hold.IsActiveAt(Now.AddMinutes(3)));
        Assert.Equal(Now.AddMinutes(3), entry.ClosedAtUtc);
        Assert.Equal("waitlist_offer_declined", Code(() => offer.Accept(Guid.NewGuid(), entry, Now.AddMinutes(4))));
        Assert.False(hold.Release(Now.AddMinutes(4)));
    }

    [Fact]
    public void An_offer_that_ran_out_expires_with_its_hold_and_the_entry_lapses()
    {
        var (entry, offer, hold) = Offered();

        Assert.False(offer.MarkExpired(hold, entry, offer.ExpiresAtUtc.AddTicks(-10)));
        Assert.True(offer.MarkExpired(hold, entry, offer.ExpiresAtUtc));
        Assert.False(offer.MarkExpired(hold, entry, offer.ExpiresAtUtc.AddMinutes(1)));

        Assert.Equal((WaitlistOfferStatus.Expired, HoldStatus.Expired, WaitlistEntryStatus.Lapsed), (offer.Status, hold.Status, entry.Status));
    }

    private static (WaitlistEntry Entry, WaitlistOffer Offer, Hold Hold) Offered()
    {
        var slot = Slot(SlotStart);
        var quote = Quote(GuestId, SlotStart, party: 2);
        var entry = WaitlistEntry.Join(Guid.NewGuid(), GuestId, slot, quote, "wait-12345", Now);
        var offerId = Guid.NewGuid();
        var hold = Hold.PlaceForOffer(Guid.NewGuid(), offerId, slot, quote, WaitlistOffer.OfferFor, Now);
        return (entry, WaitlistOffer.Make(offerId, entry, hold), hold);
    }

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    private static SlotCandidate Candidate(DateTimeOffset start, int capacity) =>
        new(Guid.NewGuid(), DateOnly.FromDateTime(start.UtcDateTime), TimeOnly.FromDateTime(start.UtcDateTime), TimeOnly.FromDateTime(start.UtcDateTime.AddHours(1)), start, start.AddHours(1), TimeSpan.Zero, capacity, false);

    private static InventorySlot Slot(DateTimeOffset start) => InventorySlot.FromCandidate(Guid.NewGuid(), RoomId, Candidate(start, 8));

    private static QuoteSnapshot Quote(Guid guestId, DateTimeOffset start, int party)
    {
        var price = new PriceQuote("EUR", 2, Guid.NewGuid(), "Weekdays", 1_000, 60, party, 1_000L * party, 0, 0, 0, "VAT (demo)", 0, 0, 1_000L * party, 1);
        return QuoteSnapshot.Capture(Guid.NewGuid(), guestId, Guid.NewGuid(), RoomId, "UTC", Candidate(start, 8), price, Now);
    }
}
