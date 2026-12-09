using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Tests.Domain;

public sealed class CancellationPolicyTests
{
    private static readonly Guid GuestId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-0000000000b1");
    private static readonly DateTimeOffset SlotStart = new(2027, 3, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly CancellationPolicy Standard = CancellationPolicy.Standard;

    public static TheoryData<TimeSpan, string, long, long> WindowBoundaries => new()
    {
        // Notice before the start → window, refund, fee on a 10 000-minor total.
        { TimeSpan.FromDays(30), "full_refund", 10_000, 0 },
        { TimeSpan.FromDays(7), "full_refund", 10_000, 0 },
        { TimeSpan.FromDays(7) - TimeSpan.FromTicks(1), "half_refund", 5_000, 5_000 },
        { TimeSpan.FromHours(48), "half_refund", 5_000, 5_000 },
        { TimeSpan.FromHours(48) - TimeSpan.FromTicks(1), "no_refund", 0, 10_000 },
        { TimeSpan.FromMinutes(1), "no_refund", 0, 10_000 },
        { TimeSpan.FromTicks(1), "no_refund", 0, 10_000 },
    };

    [Theory]
    [MemberData(nameof(WindowBoundaries))]
    public void Each_window_starts_exactly_at_its_minimum_notice(TimeSpan notice, string window, long refund, long fee)
    {
        var terms = Standard.Evaluate(10_000, SlotStart, SlotStart - notice);

        Assert.Equal(("standard-v1", window, refund, fee, 10_000L), (terms.PolicyVersion, terms.Window.Code, terms.RefundMinor, terms.FeeMinor, terms.TotalMinor));
        Assert.Equal(notice, terms.Notice);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(60)]
    public void Nothing_can_be_cancelled_once_the_slot_has_started(int minutesAfterStart)
    {
        var error = Assert.Throws<DomainException>(() => Standard.Evaluate(10_000, SlotStart, SlotStart.AddMinutes(minutesAfterStart)));

        Assert.Equal("booking_already_started", error.Code);
    }

    [Theory]
    [InlineData(1_001L, 501L, 500L)]
    [InlineData(999L, 500L, 499L)]
    [InlineData(1L, 1L, 0L)]
    [InlineData(0L, 0L, 0L)]
    [InlineData(123_456_789L, 61_728_395L, 61_728_394L)]
    public void Half_refunds_round_half_up_and_the_fee_takes_the_rest(long total, long refund, long fee)
    {
        var terms = Standard.Evaluate(total, SlotStart, SlotStart - TimeSpan.FromDays(3));

        Assert.Equal((refund, fee), (terms.RefundMinor, terms.FeeMinor));
        Assert.Equal(total, terms.RefundMinor + terms.FeeMinor);
    }

    [Fact]
    public void Notice_is_elapsed_time_so_a_clock_change_at_the_venue_does_not_move_a_window()
    {
        // Madrid springs forward on 28 March 2027: 09:00 local on 29 March is 07:00 UTC,
        // 09:00 local on 27 March is 08:00 UTC. The window edge is 48 real hours before.
        var start = new DateTimeOffset(2027, 3, 29, 7, 0, 0, TimeSpan.Zero);

        Assert.Equal("half_refund", Standard.Evaluate(100, start, new DateTimeOffset(2027, 3, 27, 7, 0, 0, TimeSpan.Zero)).Window.Code);
        Assert.Equal("no_refund", Standard.Evaluate(100, start, new DateTimeOffset(2027, 3, 27, 8, 0, 0, TimeSpan.Zero)).Window.Code);
    }

    [Fact]
    public void Notice_is_stored_in_whole_minutes_rounded_down()
    {
        var terms = Standard.Evaluate(100, SlotStart, SlotStart - TimeSpan.FromMinutes(90) - TimeSpan.FromSeconds(59));

        Assert.Equal(90, terms.NoticeMinutes);
    }

    public static TheoryData<CancellationWindow[]> InvalidWindows => new()
    {
        Array.Empty<CancellationWindow>(),
        new[] { new CancellationWindow("late", TimeSpan.FromHours(1), 0) },
        new[] { new CancellationWindow("early", TimeSpan.FromHours(24), 5_000), new CancellationWindow("late", TimeSpan.Zero, 6_000) },
        new[] { new CancellationWindow("late", TimeSpan.Zero, 0), new CancellationWindow("early", TimeSpan.FromHours(24), 0) },
        new[] { new CancellationWindow("same", TimeSpan.FromHours(24), 0), new CancellationWindow("same", TimeSpan.Zero, 0) },
        new[] { new CancellationWindow("all", TimeSpan.Zero, 10_001) },
        new[] { new CancellationWindow("none", TimeSpan.Zero, -1) },
        new[] { new CancellationWindow(" ", TimeSpan.Zero, 0) },
    };

    [Theory]
    [MemberData(nameof(InvalidWindows))]
    public void Policies_must_end_at_zero_notice_and_never_refund_more_closer_to_the_start(CancellationWindow[] windows)
    {
        var error = Assert.Throws<DomainException>(() => new CancellationPolicy("custom-v1", windows));

        Assert.Equal("cancellation_policy_invalid", error.Code);
    }

    [Fact]
    public void Cancelling_a_refundable_booking_releases_its_seats_and_owes_the_refund()
    {
        var booking = ConfirmedBooking(total: 3_001);
        var at = SlotStart - TimeSpan.FromDays(3);

        var result = booking.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, at);

        Assert.Equal((BookingStatus.RefundPending, 3), (booking.Status, booking.Version));
        Assert.False(booking.HoldsCapacity);
        Assert.Equal(
            ("standard-v1", "half_refund", 4_320, 5_000, "EUR", 3_001L, 1_501L, 1_500L, at),
            (result.Cancellation.PolicyVersion, result.Cancellation.WindowCode, result.Cancellation.NoticeMinutes, result.Cancellation.RefundBasisPoints,
                result.Cancellation.Currency, result.Cancellation.TotalMinor, result.Cancellation.RefundMinor, result.Cancellation.FeeMinor, result.Cancellation.CancelledAtUtc));
        Assert.Equal(
            new (BookingStatus?, BookingStatus, int, string)[]
            {
                (BookingStatus.Confirmed, BookingStatus.Cancelled, 2, BookingStatusChange.GuestCancelled),
                (BookingStatus.Cancelled, BookingStatus.RefundPending, 3, BookingStatusChange.RefundRequested),
            },
            result.Changes.Select(change => (change.FromStatus, change.ToStatus, change.Version, change.Reason)));
        Assert.All(result.Changes, change => Assert.Equal((booking.Id, (Guid?)GuestId, at), (change.BookingId, change.ActorId, change.OccurredAtUtc)));
        var refund = Assert.IsType<RefundLedgerEntry>(result.Refund);
        Assert.Equal(
            (RefundLedgerEntryKind.RefundDue, booking.Id, result.Cancellation.Id, "EUR", 1_501L, at),
            (refund.Kind, refund.BookingId, refund.CancellationId, refund.Currency, refund.AmountMinor, refund.RecordedAtUtc));
    }

    [Fact]
    public void A_late_cancellation_keeps_the_whole_total_and_owes_nothing()
    {
        var booking = ConfirmedBooking(total: 2_000);

        var result = booking.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, SlotStart - TimeSpan.FromHours(3));

        Assert.Equal((BookingStatus.Cancelled, 2), (booking.Status, booking.Version));
        Assert.Equal((0L, 2_000L, "no_refund"), (result.Cancellation.RefundMinor, result.Cancellation.FeeMinor, result.Cancellation.WindowCode));
        Assert.Null(result.Refund);
        Assert.Single(result.Changes);
    }

    [Fact]
    public void Only_confirmed_bookings_before_their_start_can_be_cancelled()
    {
        var cancelled = ConfirmedBooking(total: 100);
        cancelled.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, SlotStart - TimeSpan.FromDays(10));
        var checkedIn = ConfirmedBooking(total: 100);
        checkedIn.MoveTo(BookingStatus.CheckedIn, SlotStart);
        var started = ConfirmedBooking(total: 100);

        Assert.Equal("booking_already_cancelled", Code(() => cancelled.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, SlotStart - TimeSpan.FromDays(9))));
        Assert.Equal("booking_not_cancellable", Code(() => checkedIn.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, SlotStart - TimeSpan.FromDays(9))));
        Assert.Equal("booking_already_started", Code(() => started.Cancel(Guid.NewGuid(), GuestId, SlotStart, Standard, SlotStart)));
        Assert.Equal((BookingStatus.Confirmed, 1), (started.Status, started.Version));
    }

    [Fact]
    public void The_confirmation_is_the_first_audited_change()
    {
        var booking = ConfirmedBooking(total: 100);

        var change = BookingStatusChange.ForConfirmation(booking);

        Assert.Equal(
            (booking.Id, 1, (BookingStatus?)null, BookingStatus.Confirmed, (Guid?)GuestId, BookingStatusChange.GuestConfirmed, booking.ConfirmedAtUtc),
            (change.BookingId, change.Version, change.FromStatus, change.ToStatus, change.ActorId, change.Reason, change.OccurredAtUtc));
    }

    private static string Code(Action action) => Assert.Throws<DomainException>(action).Code;

    internal static Booking ConfirmedBooking(long total)
    {
        var now = SlotStart - TimeSpan.FromDays(20);
        var candidate = new SlotCandidate(
            Guid.NewGuid(),
            DateOnly.FromDateTime(SlotStart.UtcDateTime),
            TimeOnly.FromDateTime(SlotStart.UtcDateTime),
            TimeOnly.FromDateTime(SlotStart.UtcDateTime.AddHours(1)),
            SlotStart,
            SlotStart.AddHours(1),
            TimeSpan.Zero,
            8,
            false);
        var price = new PriceQuote("EUR", 2, Guid.NewGuid(), "Weekdays", total, 60, 1, total, 0, 0, 0, "VAT (demo)", 0, 0, total, 1);
        var quote = QuoteSnapshot.Capture(Guid.NewGuid(), GuestId, Guid.NewGuid(), RoomId, "UTC", candidate, price, now);
        var hold = Hold.Place(Guid.NewGuid(), GuestId, InventorySlot.FromCandidate(Guid.NewGuid(), RoomId, candidate), quote, "hold-key-1", now);
        return Booking.Confirm(Guid.NewGuid(), hold, quote, "VF-0000-0000", "confirm-key-1", now);
    }
}
