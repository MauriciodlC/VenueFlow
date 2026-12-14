using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>
/// The service's own instruments (meter <see cref="MeterName"/>). They carry
/// counts, durations and short outcome codes only — never ids, names or
/// amounts — so any exporter can collect them. docs/ops/monitoring.md lists
/// each instrument and what to alert on.
/// </summary>
public static class VenueFlowMetrics
{
    public const string MeterName = "VenueFlow";

    private static readonly Meter Meter = new(MeterName, "1.0.0");

    public static readonly Counter<long> HoldsExpired =
        Meter.CreateCounter<long>("venueflow.holds.expired", "{hold}", "Holds marked expired by the sweep.");

    public static readonly Counter<long> WaitlistOffersMade =
        Meter.CreateCounter<long>("venueflow.waitlist.offers_made", "{offer}", "Waitlist offers made by the sweep.");

    public static readonly Counter<long> OutboxDelivered =
        Meter.CreateCounter<long>("venueflow.outbox.deliveries", "{event}", "Outbox delivery attempts by result (dispatched, retrying, parked).");

    public static readonly Histogram<double> OperationsPassDuration =
        Meter.CreateHistogram<double>("venueflow.operations.pass.duration", "s", "Duration of one operations pass, by result (ok, failed).");

    public static readonly Histogram<double> BookingConfirmDuration =
        Meter.CreateHistogram<double>("venueflow.bookings.confirm.duration", "s", "Duration of POST /api/bookings/confirm, by outcome (created, replayed, refused).");

    /// <summary>Records what one finished pass did and how long it took.</summary>
    public static void RecordPass(OperationsPassResult result, TimeSpan duration)
    {
        ArgumentNullException.ThrowIfNull(result);
        Add(HoldsExpired, result.HoldsExpired);
        Add(WaitlistOffersMade, result.WaitlistOffersMade);
        Add(OutboxDelivered, result.OutboxDispatched, new("result", "dispatched"));
        Add(OutboxDelivered, result.OutboxRetrying, new("result", "retrying"));
        Add(OutboxDelivered, result.OutboxFailed, new("result", "parked"));
        OperationsPassDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("result", "ok"));
    }

    /// <summary>Records a pass that threw (database down, for example).</summary>
    public static void RecordFailedPass(TimeSpan duration) =>
        OperationsPassDuration.Record(duration.TotalSeconds, new KeyValuePair<string, object?>("result", "failed"));

    /// <summary>Records one confirmation request; <paramref name="outcome"/> is created, replayed or refused.</summary>
    public static void RecordConfirm(string outcome, long startTimestamp) =>
        BookingConfirmDuration.Record(
            Stopwatch.GetElapsedTime(startTimestamp).TotalSeconds,
            new KeyValuePair<string, object?>("outcome", outcome));

    private static void Add(Counter<long> counter, int value, KeyValuePair<string, object?> tag = default)
    {
        if (value <= 0)
        {
            return;
        }

        if (tag.Key is null)
        {
            counter.Add(value);
        }
        else
        {
            counter.Add(value, tag);
        }
    }
}
