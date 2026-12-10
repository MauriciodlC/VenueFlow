using VenueFlow.Domain;
using VenueFlow.Domain.Messaging;

namespace VenueFlow.Tests.Domain;

public sealed class OutboxRetryTests
{
    private static readonly DateTimeOffset Occurred = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void The_default_policy_doubles_from_five_seconds_and_stops_at_ten_minutes()
    {
        var policy = OutboxRetryPolicy.Default;

        var delays = Enumerable.Range(1, 9).Select(policy.DelayAfter).Select(delay => (int)delay.TotalSeconds);

        Assert.Equal([5, 10, 20, 40, 80, 160, 320, 600, 600], delays);
        Assert.Equal(TimeSpan.FromMinutes(10), policy.DelayAfter(int.MaxValue));
        Assert.Equal(8, policy.MaxAttempts);
    }

    [Theory]
    [InlineData(0, 5, 10)]
    [InlineData(51, 5, 10)]
    [InlineData(3, 0, 10)]
    [InlineData(3, 20, 10)]
    public void Unworkable_policies_are_refused(int attempts, int baseSeconds, int maxSeconds) =>
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new OutboxRetryPolicy(attempts, TimeSpan.FromSeconds(baseSeconds), TimeSpan.FromSeconds(maxSeconds)));

    [Fact]
    public void A_new_event_is_due_when_it_happens()
    {
        var item = NewEvent();

        Assert.Equal(Occurred, item.NextAttemptAtUtc);
        Assert.True(item.IsPending);
        Assert.False(item.IsDueAt(Occurred.AddTicks(-10)));
        Assert.True(item.IsDueAt(Occurred));
    }

    [Fact]
    public void Failures_wait_longer_each_time_and_the_last_allowed_attempt_parks_the_event()
    {
        var policy = new OutboxRetryPolicy(3, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(1));
        var item = NewEvent();
        var now = Occurred.AddSeconds(1);

        Assert.False(item.RecordFailure(now, "smtp_unavailable", policy));
        Assert.Equal((1, now.AddSeconds(5), "smtp_unavailable"), (item.Attempts, item.NextAttemptAtUtc, item.LastErrorCode));
        Assert.False(item.IsDueAt(now.AddSeconds(4)));

        now = item.NextAttemptAtUtc;
        Assert.False(item.RecordFailure(now, "publish_timeout", policy));
        Assert.Equal((2, now.AddSeconds(10)), (item.Attempts, item.NextAttemptAtUtc));

        now = item.NextAttemptAtUtc;
        Assert.True(item.RecordFailure(now, "publish_timeout", policy));
        Assert.Equal((3, now, "publish_timeout"), (item.Attempts, item.FailedAtUtc, item.LastErrorCode));
        Assert.False(item.IsPending);
        Assert.False(item.IsDueAt(now.AddDays(1)));

        var again = Assert.Throws<DomainException>(() => item.RecordFailure(now, "x", policy));
        Assert.Equal("outbox_not_pending", again.Code);
        Assert.False(item.MarkDispatched(now));
    }

    [Fact]
    public void A_delivery_after_failures_clears_the_error_and_happens_once()
    {
        var item = NewEvent();
        item.RecordFailure(Occurred, "smtp_unavailable", OutboxRetryPolicy.Default);

        Assert.True(item.MarkDispatched(Occurred.AddSeconds(6)));
        Assert.Equal((2, Occurred.AddSeconds(6), (string?)null), (item.Attempts, item.DispatchedAtUtc, item.LastErrorCode));
        Assert.False(item.IsPending);

        Assert.False(item.MarkDispatched(Occurred.AddSeconds(7)));
        Assert.Equal((2, Occurred.AddSeconds(6)), (item.Attempts, item.DispatchedAtUtc));
        Assert.Throws<DomainException>(() => item.RecordFailure(Occurred.AddSeconds(8), "late", OutboxRetryPolicy.Default));
    }

    [Fact]
    public void A_clock_behind_the_event_never_records_a_moment_before_it()
    {
        var early = NewEvent();
        var failed = NewEvent();

        early.MarkDispatched(Occurred.AddMinutes(-3));
        failed.RecordFailure(Occurred.AddMinutes(-3), "smtp_unavailable", OutboxRetryPolicy.Default);

        Assert.Equal(Occurred, early.DispatchedAtUtc);
        Assert.Equal(Occurred.AddSeconds(5), failed.NextAttemptAtUtc);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a-code-that-is-far-too-long-to-store-because-it-has-more-than-64-chars")]
    public void A_failure_needs_a_short_code(string code)
    {
        var item = NewEvent();

        var refused = Assert.Throws<DomainException>(() => item.RecordFailure(Occurred, code, OutboxRetryPolicy.Default));

        Assert.Equal("outbox_error_code_invalid", refused.Code);
        Assert.Equal(0, item.Attempts);
    }

    private static OutboxEvent NewEvent() =>
        OutboxEvent.Create(Guid.NewGuid(), OutboxEvent.BookingConfirmed, "booking", Guid.NewGuid(), "{}", Occurred);
}
