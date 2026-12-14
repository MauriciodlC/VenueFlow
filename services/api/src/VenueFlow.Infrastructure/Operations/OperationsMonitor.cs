using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>
/// Alert thresholds for <see cref="OperationsMonitor"/> (configuration section
/// <c>Monitoring</c>). The defaults allow a few missed worker passes before
/// anything is reported.
/// </summary>
public sealed class MonitoringOptions
{
    /// <summary>How long past its expiry an active hold or pending offer may stay unswept.</summary>
    public int SweepGraceSeconds { get; set; } = 120;

    /// <summary>How long the oldest due outbox event may wait before it counts as a backlog.</summary>
    public int OutboxBacklogSeconds { get; set; } = 300;

    /// <summary>Throws when the settings can't work, so a bad deployment fails at startup.</summary>
    public void Validate()
    {
        if (SweepGraceSeconds is < 10 or > 86_400 || OutboxBacklogSeconds is < 10 or > 86_400)
        {
            throw new InvalidOperationException("Monitoring:SweepGraceSeconds and Monitoring:OutboxBacklogSeconds must be 10-86400.");
        }
    }
}

/// <summary>One condition an operator has to look at; <c>Code</c> is stable, <c>Count</c> how many records it concerns.</summary>
public sealed record OperationsAlert(string Code, int Count, string Message);

/// <summary>The background work's state at <c>CheckedAtUtc</c>: counts only, no ids or guest data.</summary>
public sealed record OperationsSnapshot(
    DateTimeOffset CheckedAtUtc,
    int ActiveHolds,
    int StrandedHolds,
    int PendingWaitlistOffers,
    int OverdueWaitlistOffers,
    int OutboxPending,
    int OutboxDue,
    int OutboxRetrying,
    int OutboxParked,
    int? OldestDueOutboxSeconds,
    IReadOnlyList<OperationsAlert> Alerts)
{
    public string Status => Alerts.Count == 0 ? "ok" : "alert";
}

/// <summary>
/// Reads what the operations worker should have dealt with and reports what it
/// has not: holds and waitlist offers left active past their expiry (the sweep
/// is not running), outbox events waiting too long (the relay is not running or
/// the receiver is down) and parked events (need a person). Read-only: it never
/// fixes anything itself, so calling it can't race the worker.
/// </summary>
public sealed class OperationsMonitor(VenueFlowDbContext db, TimeProvider clock, MonitoringOptions options)
{
    public const string StrandedHolds = "stranded_holds";
    public const string OverdueWaitlistOffers = "overdue_waitlist_offers";
    public const string OutboxBacklog = "outbox_backlog";
    public const string OutboxParked = "outbox_parked";

    public async Task<OperationsSnapshot> CheckAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var sweepCutoff = now - TimeSpan.FromSeconds(options.SweepGraceSeconds);

        var activeHolds = await db.Holds.CountAsync(hold => hold.Status == HoldStatus.Active && hold.ExpiresAtUtc > now, cancellationToken);
        var strandedHolds = await db.Holds.CountAsync(hold => hold.Status == HoldStatus.Active && hold.ExpiresAtUtc <= sweepCutoff, cancellationToken);
        var pendingOffers = await db.WaitlistOffers.CountAsync(offer => offer.Status == WaitlistOfferStatus.Pending && offer.ExpiresAtUtc > now, cancellationToken);
        var overdueOffers = await db.WaitlistOffers.CountAsync(offer => offer.Status == WaitlistOfferStatus.Pending && offer.ExpiresAtUtc <= sweepCutoff, cancellationToken);

        var pending = db.OutboxEvents.Where(item => item.DispatchedAtUtc == null && item.FailedAtUtc == null);
        var outboxPending = await pending.CountAsync(cancellationToken);
        var outboxDue = await pending.CountAsync(item => item.NextAttemptAtUtc <= now, cancellationToken);
        var outboxRetrying = await pending.CountAsync(item => item.Attempts > 0, cancellationToken);
        var oldestDue = await pending
            .Where(item => item.NextAttemptAtUtc <= now)
            .MinAsync(item => (DateTimeOffset?)item.NextAttemptAtUtc, cancellationToken);
        var outboxParked = await db.OutboxEvents.CountAsync(item => item.FailedAtUtc != null, cancellationToken);
        int? oldestDueSeconds = oldestDue is { } since ? (int)Math.Floor((now - since).TotalSeconds) : null;

        var backlog = oldestDueSeconds is { } waited && waited >= options.OutboxBacklogSeconds
            ? await pending.CountAsync(item => item.NextAttemptAtUtc <= now - TimeSpan.FromSeconds(options.OutboxBacklogSeconds), cancellationToken)
            : 0;

        var alerts = new List<OperationsAlert>();
        if (strandedHolds > 0)
        {
            alerts.Add(new(StrandedHolds, strandedHolds, $"Active holds more than {options.SweepGraceSeconds} s past their expiry: the hold sweep is not running."));
        }

        if (overdueOffers > 0)
        {
            alerts.Add(new(OverdueWaitlistOffers, overdueOffers, $"Pending waitlist offers more than {options.SweepGraceSeconds} s past their expiry: the waitlist sweep is not running."));
        }

        if (backlog > 0)
        {
            alerts.Add(new(OutboxBacklog, backlog, $"Outbox events due for more than {options.OutboxBacklogSeconds} s: the relay is not running or cannot keep up."));
        }

        if (outboxParked > 0)
        {
            alerts.Add(new(OutboxParked, outboxParked, "Outbox events parked after their last delivery attempt: they need a person."));
        }

        return new OperationsSnapshot(
            now,
            activeHolds,
            strandedHolds,
            pendingOffers,
            overdueOffers,
            outboxPending,
            outboxDue,
            outboxRetrying,
            outboxParked,
            oldestDueSeconds,
            alerts);
    }
}
