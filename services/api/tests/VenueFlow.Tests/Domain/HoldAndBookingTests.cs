using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Tests.Domain;

public sealed class HoldAndBookingTests
{
    private static readonly Guid GuestId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid OtherGuestId = Guid.Parse("00000000-0000-0000-0000-0000000000a2");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly DateTimeOffset Now = new(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SlotStart = new(2027, 3, 3, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_hold_takes_the_quotes_party_size_and_expires_after_ten_minutes()
    {
        var slot = Slot(SlotStart, capacity: 8);
        var quote = Quote(GuestId, SlotStart, party: 3);

        var hold = Hold.Place(Guid.NewGuid(), GuestId, slot, quote, "  key-12345  ", Now);

        Assert.Equal((HoldStatus.Active, 3, slot.Id, quote.Id, "key-12345"), (hold.Status, hold.Quantity, hold.SlotId, hold.QuoteId, hold.IdempotencyKey));
        Assert.Equal(Now + Hold.HoldFor, hold.ExpiresAtUtc);
        Assert.True(hold.IsActiveAt(Now + Hold.HoldFor - TimeSpan.FromTicks(10)));
        Assert.False(hold.IsActiveAt(Now + Hold.HoldFor));
        Assert.Equal(HoldStatus.Expired, hold.StatusAt(Now + Hold.HoldFor));
        Assert.Null(hold.ClosedAtUtc);
    }

    [Fact]
    public void A_hold_never_outlives_the_start_of_its_slot()
    {
        var soon = Now + TimeSpan.FromMinutes(4);
        var hold = Hold.Place(Guid.NewGuid(), GuestId, Slot(soon, 8), Quote(GuestId, soon, 1), "key-12345", Now);

        Assert.Equal(soon, hold.ExpiresAtUtc);
    }

    [Fact]
    public void Holds_refuse_foreign_expired_mismatched_and_past_quotes()
    {
        var slot = Slot(SlotStart, 8);

        Assert.Equal("quote_not_found", Code(() => Hold.Place(Guid.NewGuid(), GuestId, slot, Quote(OtherGuestId, SlotStart, 1), "key-12345", Now)));
        Assert.Equal("quote_expired", Code(() => Hold.Place(Guid.NewGuid(), GuestId, slot, Quote(GuestId, SlotStart, 1), "key-12345", Now + QuoteSnapshot.ValidFor)));
        Assert.Equal("hold_slot_mismatch", Code(() => Hold.Place(Guid.NewGuid(), GuestId, slot, Quote(GuestId, SlotStart.AddHours(1), 1), "key-12345", Now)));
        Assert.Equal("idempotency_key_invalid", Code(() => Hold.Place(Guid.NewGuid(), GuestId, slot, Quote(GuestId, SlotStart, 1), "short", Now)));

        var soon = Now + TimeSpan.FromMinutes(5);
        var stillValid = Quote(GuestId, soon, 1);
        Assert.Equal("slot_in_past", Code(() => Hold.Place(Guid.NewGuid(), GuestId, Slot(soon, 8), stillValid, "key-12345", soon)));
    }

    [Fact]
    public void Confirming_turns_an_active_hold_into_a_booking_with_the_quoted_total()
    {
        var quote = Quote(GuestId, SlotStart, 4);
        var hold = Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), quote, "hold-key-1", Now);
        var at = Now + TimeSpan.FromMinutes(3);

        var booking = Booking.Confirm(Guid.NewGuid(), hold, quote, "VF-7K2M-Q9TD", "confirm-key-1", at);

        Assert.Equal((HoldStatus.Confirmed, (DateTimeOffset?)at), (hold.Status, hold.ClosedAtUtc));
        Assert.Equal((BookingStatus.Confirmed, hold.Id, quote.Id, hold.SlotId, 4), (booking.Status, booking.HoldId, booking.QuoteId, booking.SlotId, booking.Quantity));
        Assert.Equal((quote.Currency, quote.TotalMinor, "confirm-key-1", at, 1), (booking.Currency, booking.TotalMinor, booking.IdempotencyKey, booking.ConfirmedAtUtc, booking.Version));
        Assert.True(booking.HoldsCapacity);
    }

    [Fact]
    public void Expired_and_already_confirmed_holds_cannot_be_confirmed()
    {
        var quote = Quote(GuestId, SlotStart, 1);
        var expired = Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), quote, "hold-key-1", Now);
        var confirmed = Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), quote, "hold-key-2", Now);
        Booking.Confirm(Guid.NewGuid(), confirmed, quote, "VF-0000-0000", "confirm-key-1", Now);

        Assert.Equal("hold_expired", Code(() => Booking.Confirm(Guid.NewGuid(), expired, quote, "VF-0000-0001", "confirm-key-2", Now + Hold.HoldFor)));
        Assert.Equal("hold_already_confirmed", Code(() => Booking.Confirm(Guid.NewGuid(), confirmed, quote, "VF-0000-0002", "confirm-key-3", Now)));
        Assert.Equal(HoldStatus.Active, expired.Status);
    }

    [Fact]
    public void A_booking_must_use_its_holds_quote_and_a_valid_code()
    {
        var quote = Quote(GuestId, SlotStart, 1);
        var hold = Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), quote, "hold-key-1", Now);

        Assert.Equal("booking_quote_mismatch", Code(() => Booking.Confirm(Guid.NewGuid(), hold, Quote(GuestId, SlotStart, 1), "VF-0000-0000", "confirm-key-1", Now)));
        Assert.Equal("confirmation_code_invalid", Code(() => Booking.Confirm(Guid.NewGuid(), hold, quote, "VF-IIII-0000", "confirm-key-1", Now)));
        Assert.Equal(HoldStatus.Active, hold.Status);
    }

    [Fact]
    public void Marking_expired_only_touches_active_holds_past_their_expiry()
    {
        var hold = Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), Quote(GuestId, SlotStart, 1), "hold-key-1", Now);

        Assert.False(hold.MarkExpired(Now + TimeSpan.FromMinutes(9)));
        Assert.True(hold.MarkExpired(Now + Hold.HoldFor));
        Assert.Equal(HoldStatus.Expired, hold.Status);
        Assert.False(hold.MarkExpired(Now + Hold.HoldFor));
    }

    [Fact]
    public void New_confirmation_codes_are_well_formed_and_vary()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => Booking.NewConfirmationCode()).ToList();

        Assert.All(codes, code => Assert.True(Booking.IsConfirmationCode(code), code));
        Assert.All(codes, code => Assert.Matches("^VF-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", code));
        Assert.Equal(codes.Count, codes.Distinct(StringComparer.Ordinal).Count());
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed, BookingStatus.CheckedIn, true)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Cancelled, true)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.NoShow, true)]
    [InlineData(BookingStatus.CheckedIn, BookingStatus.Completed, true)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.RefundPending, true)]
    [InlineData(BookingStatus.RefundPending, BookingStatus.Refunded, true)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Completed, false)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Refunded, false)]
    [InlineData(BookingStatus.CheckedIn, BookingStatus.Cancelled, false)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.Confirmed, false)]
    [InlineData(BookingStatus.Completed, BookingStatus.Cancelled, false)]
    [InlineData(BookingStatus.NoShow, BookingStatus.CheckedIn, false)]
    [InlineData(BookingStatus.Refunded, BookingStatus.RefundPending, false)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Confirmed, false)]
    public void The_booking_lifecycle_allows_only_documented_moves(BookingStatus from, BookingStatus to, bool allowed)
    {
        Assert.Equal(allowed, BookingLifecycle.CanMove(from, to));
    }

    [Fact]
    public void Every_status_has_a_wire_name_and_terminal_statuses_allow_nothing()
    {
        foreach (var status in Enum.GetValues<BookingStatus>())
        {
            Assert.Matches("^[a-z_]+$", BookingLifecycle.WireName(status));
        }

        Assert.Empty(BookingLifecycle.AllowedFrom(BookingStatus.Completed));
        Assert.Empty(BookingLifecycle.AllowedFrom(BookingStatus.NoShow));
        Assert.Empty(BookingLifecycle.AllowedFrom(BookingStatus.Refunded));
        Assert.Equal(
            new[] { BookingStatus.Confirmed, BookingStatus.CheckedIn, BookingStatus.Completed, BookingStatus.NoShow },
            BookingLifecycle.HoldsCapacity);
    }

    [Fact]
    public void Moving_a_booking_bumps_its_version_and_cancelling_releases_its_seats()
    {
        var quote = Quote(GuestId, SlotStart, 2);
        var booking = Booking.Confirm(Guid.NewGuid(), Hold.Place(Guid.NewGuid(), GuestId, Slot(SlotStart, 8), quote, "hold-key-1", Now), quote, "VF-0000-0000", "confirm-key-1", Now);

        booking.MoveTo(BookingStatus.Cancelled, Now.AddHours(1));

        Assert.Equal((BookingStatus.Cancelled, 2, Now.AddHours(1)), (booking.Status, booking.Version, booking.UpdatedAtUtc));
        Assert.False(booking.HoldsCapacity);
        Assert.Equal("booking_transition_invalid", Code(() => booking.MoveTo(BookingStatus.CheckedIn, Now.AddHours(2))));
    }

    [Theory]
    [InlineData("abcdefgh")]
    [InlineData("0b6f1d0e-6a53-4c39-9a0d-0c9f1f6a8b11")]
    [InlineData("checkout:tab-2.retry_1")]
    public void Idempotency_keys_accept_uuids_and_simple_tokens(string key)
    {
        Assert.Equal(key, IdempotencyKeys.Require(key));
    }

    [Theory]
    [InlineData(null, "idempotency_key_required")]
    [InlineData("", "idempotency_key_required")]
    [InlineData("1234567", "idempotency_key_invalid")]
    [InlineData("contains space", "idempotency_key_invalid")]
    [InlineData("ключ-ключ-ключ", "idempotency_key_invalid")]
    public void Idempotency_keys_must_be_present_and_well_formed(string? key, string code)
    {
        Assert.Equal(code, Code(() => IdempotencyKeys.Require(key)));
        Assert.Equal("idempotency_key_invalid", Code(() => IdempotencyKeys.Require(new string('k', IdempotencyKeys.MaxLength + 1))));
    }

    [Fact]
    public void A_slot_follows_the_schedules_current_capacity_and_counts_seats_left()
    {
        var slot = Slot(SlotStart, 8);
        var limited = Candidate(SlotStart, 5);

        slot.MatchSchedule(limited);
        slot.RecordChange();

        Assert.Equal((5, 2, 0, 0), (slot.TotalCapacity, slot.Version, slot.SeatsLeft(5), slot.SeatsLeft(7)));
        Assert.Equal("slot_interval_changed", Code(() => slot.MatchSchedule(Candidate(SlotStart.AddMinutes(30), 5))));
    }

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    private static SlotCandidate Candidate(DateTimeOffset start, int capacity) =>
        new(Guid.NewGuid(), DateOnly.FromDateTime(start.UtcDateTime), TimeOnly.FromDateTime(start.UtcDateTime), TimeOnly.FromDateTime(start.UtcDateTime.AddHours(1)), start, start.AddHours(1), TimeSpan.Zero, capacity, false);

    private static InventorySlot Slot(DateTimeOffset start, int capacity) =>
        InventorySlot.FromCandidate(Guid.NewGuid(), RoomId, Candidate(start, capacity));

    private static QuoteSnapshot Quote(Guid guestId, DateTimeOffset start, int party, DateTimeOffset? createdAt = null)
    {
        var price = new PriceQuote("EUR", 2, Guid.NewGuid(), "Weekdays", 1_000, 60, party, 1_000L * party, 0, 0, 0, "VAT (demo)", 0, 0, 1_000L * party, 1);
        return QuoteSnapshot.Capture(Guid.NewGuid(), guestId, Guid.NewGuid(), RoomId, "UTC", Candidate(start, 8), price, createdAt ?? Now);
    }
}
