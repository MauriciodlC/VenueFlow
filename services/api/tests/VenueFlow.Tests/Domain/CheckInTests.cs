using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;

namespace VenueFlow.Tests.Domain;

/// <summary>The check-in window (30 minutes before the start until the end, end exclusive) and which bookings can be checked in.</summary>
public sealed class CheckInTests
{
    private static readonly Guid HostId = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly DateTimeOffset SlotStart = new(2027, 3, 20, 9, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset SlotEnd = SlotStart.AddHours(1);

    public static TheoryData<TimeSpan, string?> Instants => new()
    {
        { TimeSpan.FromMinutes(-31), "check_in_not_open" },
        { TimeSpan.FromMinutes(-30) - TimeSpan.FromTicks(10), "check_in_not_open" },
        { TimeSpan.FromMinutes(-30), null },
        { TimeSpan.Zero, null },
        { TimeSpan.FromMinutes(59), null },
        { TimeSpan.FromHours(1) - TimeSpan.FromTicks(10), null },
        { TimeSpan.FromHours(1), "check_in_closed" },
        { TimeSpan.FromHours(3), "check_in_closed" },
    };

    [Theory]
    [MemberData(nameof(Instants))]
    public void The_window_opens_thirty_minutes_early_and_closes_at_the_end(TimeSpan fromStart, string? refusal)
    {
        var booking = CancellationPolicyTests.ConfirmedBooking(10_000);
        var at = SlotStart + fromStart;

        if (refusal is null)
        {
            var change = booking.CheckIn(HostId, SlotStart, SlotEnd, at);
            Assert.Equal(
                (BookingStatus.CheckedIn, 2, (BookingStatus?)BookingStatus.Confirmed, BookingStatus.CheckedIn, (Guid?)HostId, "host_checked_in"),
                (booking.Status, booking.Version, change.FromStatus, change.ToStatus, change.ActorId, change.Reason));
        }
        else
        {
            Assert.Equal(refusal, Assert.Throws<DomainException>(() => booking.CheckIn(HostId, SlotStart, SlotEnd, at)).Code);
            Assert.Equal((BookingStatus.Confirmed, 1), (booking.Status, booking.Version));
        }
    }

    [Fact]
    public void Opening_time_is_thirty_minutes_before_the_start() =>
        Assert.Equal(SlotStart.AddMinutes(-30), Booking.CheckInOpensAt(SlotStart));

    [Fact]
    public void A_second_check_in_is_reported_and_changes_nothing()
    {
        var booking = CancellationPolicyTests.ConfirmedBooking(10_000);
        booking.CheckIn(HostId, SlotStart, SlotEnd, SlotStart);

        var error = Assert.Throws<DomainException>(() => booking.CheckIn(HostId, SlotStart, SlotEnd, SlotStart.AddMinutes(5)));

        Assert.Equal(("booking_already_checked_in", BookingStatus.CheckedIn, 2), (error.Code, booking.Status, booking.Version));
    }

    [Fact]
    public void Cancelled_bookings_cannot_be_checked_in()
    {
        var booking = CancellationPolicyTests.ConfirmedBooking(10_000);
        booking.Cancel(Guid.NewGuid(), Guid.NewGuid(), SlotStart, CancellationPolicy.Standard, SlotStart.AddDays(-10));

        var error = Assert.Throws<DomainException>(() => booking.CheckIn(HostId, SlotStart, SlotEnd, SlotStart));

        Assert.Equal(("booking_not_checkable", BookingStatus.RefundPending), (error.Code, booking.Status));
    }

    [Fact]
    public void A_check_in_needs_a_host() =>
        Assert.Equal(
            "booking_actor_required",
            Assert.Throws<DomainException>(() => CancellationPolicyTests.ConfirmedBooking(100).CheckIn(Guid.Empty, SlotStart, SlotEnd, SlotStart)).Code);
}
