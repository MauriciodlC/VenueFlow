using System.Globalization;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Tests.Domain;

/// <summary>
/// Keeps <c>docs/booking/cancellation-and-refunds.md</c> honest: the policy
/// table, every worked example, the clock-change example, the status table and
/// the check-in window are recomputed from the domain and must appear in the
/// page exactly.
/// </summary>
public sealed class CancellationDocTests
{
    private static readonly Lazy<string> Doc = new(() => File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "booking", "cancellation-and-refunds.md")));

    private static readonly DateTimeOffset SlotStart = new(2027, 6, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_policy_table_lists_every_window_of_the_standard_policy()
    {
        var policy = CancellationPolicy.Standard;
        Assert.Contains($"## Policy `{policy.Version}`", Doc.Value, StringComparison.Ordinal);
        foreach (var window in policy.Windows)
        {
            var notice = window.MinimumNotice switch
            {
                { Ticks: 0 } => "anything before the start",
                { Ticks: var ticks } when ticks % TimeSpan.TicksPerDay == 0 && ticks >= TimeSpan.TicksPerDay * 3 => $"{window.MinimumNotice.TotalDays:0} days",
                _ => $"{window.MinimumNotice.TotalHours:0} hours",
            };
            var refund = (window.RefundBasisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture) + " %";
            var fee = window.RefundBasisPoints switch
            {
                10_000 => "0",
                0 => "the whole total",
                _ => "the rest",
            };

            Assert.Contains($"| `{window.Code}` | {notice} | {refund} | {fee} |", Doc.Value, StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(10_000L, "EUR", 10 * 24 * 60, "10 d")]
    [InlineData(10_000L, "EUR", 7 * 24 * 60, "7 d")]
    [InlineData(10_000L, "EUR", (7 * 24 * 60) - 1, "6 d 23 h 59 min")]
    [InlineData(1_001L, "EUR", 48 * 60, "48 h")]
    [InlineData(1_001L, "EUR", (48 * 60) - 1, "47 h 59 min")]
    [InlineData(1_001L, "JPY", 3 * 24 * 60, "3 d")]
    [InlineData(1L, "MXN", 2 * 24 * 60, "2 d")]
    [InlineData(12_500_000L, "COP", 1, "1 min")]
    public void Each_worked_example_matches_the_policy(long totalMinor, string currency, int noticeMinutes, string noticeText)
    {
        var terms = CancellationPolicy.Standard.Evaluate(totalMinor, SlotStart, SlotStart.AddMinutes(-noticeMinutes));

        var row = string.Join(
            " | ",
            Money(totalMinor, currency),
            noticeText,
            $"`{terms.Window.Code}`",
            Money(terms.RefundMinor, currency),
            Money(terms.FeeMinor, currency));

        Assert.Contains($"| {row} |", Doc.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_clock_change_example_falls_in_the_window_the_doc_names()
    {
        var madrid = TimeZoneInfo.FindSystemTimeZoneById("Europe/Madrid");
        var start = new DateTimeOffset(2027, 3, 28, 12, 0, 0, madrid.GetUtcOffset(new DateTime(2027, 3, 28, 12, 0, 0, DateTimeKind.Unspecified)));
        var cancelledAt = new DateTimeOffset(2027, 3, 26, 12, 0, 0, madrid.GetUtcOffset(new DateTime(2027, 3, 26, 12, 0, 0, DateTimeKind.Unspecified)));

        Assert.Equal(new DateTimeOffset(2027, 3, 28, 10, 0, 0, TimeSpan.Zero), start.ToUniversalTime());
        Assert.Equal(new DateTimeOffset(2027, 3, 26, 11, 0, 0, TimeSpan.Zero), cancelledAt.ToUniversalTime());
        Assert.Equal(TimeSpan.FromHours(47), start - cancelledAt);
        Assert.Equal("no_refund", CancellationPolicy.Standard.Evaluate(10_000, start, cancelledAt).Window.Code);

        var halfRefundDeadline = start - CancellationPolicy.Standard.Windows.Single(window => window.Code == "half_refund").MinimumNotice;
        Assert.Equal(new DateTimeOffset(2027, 3, 26, 11, 0, 0, TimeSpan.FromHours(1)), TimeZoneInfo.ConvertTime(halfRefundDeadline, madrid));
        Assert.Contains("(Friday 26 March, 11:00 Madrid time)", Doc.Value, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(BookingStatus.Confirmed, BookingStatus.Cancelled, BookingStatusChange.GuestCancelled)]
    [InlineData(BookingStatus.Cancelled, BookingStatus.RefundPending, BookingStatusChange.RefundRequested)]
    [InlineData(BookingStatus.RefundPending, BookingStatus.Refunded, null)]
    [InlineData(BookingStatus.Confirmed, BookingStatus.CheckedIn, BookingStatusChange.HostCheckedIn)]
    public void The_status_table_only_lists_moves_the_lifecycle_allows(BookingStatus from, BookingStatus to, string? reason)
    {
        Assert.True(BookingLifecycle.CanMove(from, to));
        var prefix = $"| `{BookingLifecycle.WireName(from)}` | `{BookingLifecycle.WireName(to)}` |";
        var line = Doc.Value.Split('\n').Single(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        Assert.EndsWith(reason is null ? "| — |" : $"| `{reason}` |", line.TrimEnd(), StringComparison.Ordinal);
    }

    [Fact]
    public void The_check_in_window_in_the_doc_matches_the_domain()
    {
        Assert.Contains($"Check-in opens **{Booking.CheckInOpensBefore.TotalMinutes:0} minutes** before the slot starts", Doc.Value, StringComparison.Ordinal);

        var booking = CancellationPolicyTests.ConfirmedBooking(10_000);
        var end = SlotStart.AddHours(1);
        Assert.Equal("check_in_not_open", Assert.Throws<DomainException>(() => booking.CheckIn(Guid.NewGuid(), SlotStart, end, Booking.CheckInOpensAt(SlotStart).AddTicks(-10))).Code);
        Assert.Equal("check_in_closed", Assert.Throws<DomainException>(() => booking.CheckIn(Guid.NewGuid(), SlotStart, end, end)).Code);
        booking.CheckIn(Guid.NewGuid(), SlotStart, end, Booking.CheckInOpensAt(SlotStart));
        Assert.Equal(BookingStatus.CheckedIn, booking.Status);
        Assert.Equal("booking_not_cancellable", Assert.Throws<DomainException>(() => booking.Cancel(Guid.NewGuid(), Guid.NewGuid(), SlotStart, CancellationPolicy.Standard, SlotStart.AddMinutes(-10))).Code);
    }

    private static string Money(long minor, string currency)
    {
        var exponent = Currencies.Exponent(currency);
        var value = minor / (decimal)Math.Pow(10, exponent);
        return $"{value.ToString($"N{exponent}", CultureInfo.InvariantCulture)} {currency}";
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "booking")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository's docs/booking folder.");
    }
}
