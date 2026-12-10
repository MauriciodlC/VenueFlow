using VenueFlow.Domain.Messaging;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>
/// Settings for the background operations worker (configuration section <c>Operations</c>):
/// the hold-expiry sweep and the outbox relay. Both run in the API process on a timer;
/// several API instances can run them at once because every batch is claimed with
/// <c>FOR UPDATE SKIP LOCKED</c>.
/// </summary>
public sealed class OperationsOptions
{
    /// <summary>Seconds between passes; 0 turns the worker off (the <c>ops-once</c> command still works).</summary>
    public int IntervalSeconds { get; set; } = 5;

    /// <summary>Expired holds marked per transaction.</summary>
    public int HoldBatchSize { get; set; } = 200;

    /// <summary>Outbox events claimed and delivered per transaction.</summary>
    public int OutboxBatchSize { get; set; } = 50;

    /// <summary>Outbox batches per pass, so one busy pass can't starve the hold sweep.</summary>
    public int MaxOutboxBatchesPerPass { get; set; } = 20;

    /// <summary>Deliveries per event before it is parked as failed.</summary>
    public int OutboxMaxAttempts { get; set; } = OutboxRetryPolicy.Default.MaxAttempts;

    public int OutboxBaseDelaySeconds { get; set; } = (int)OutboxRetryPolicy.Default.BaseDelay.TotalSeconds;

    public int OutboxMaxDelaySeconds { get; set; } = (int)OutboxRetryPolicy.Default.MaxDelay.TotalSeconds;

    /// <summary>How long one delivery may take before it counts as a failure (<c>publish_timeout</c>).</summary>
    public int PublishTimeoutSeconds { get; set; } = 10;

    public OutboxRetryPolicy RetryPolicy() =>
        new(OutboxMaxAttempts, TimeSpan.FromSeconds(OutboxBaseDelaySeconds), TimeSpan.FromSeconds(OutboxMaxDelaySeconds));

    /// <summary>Throws when the settings can't work, so a bad deployment fails at startup.</summary>
    public void Validate()
    {
        if (IntervalSeconds is < 0 or > 3600)
        {
            throw new InvalidOperationException("Operations:IntervalSeconds must be 0-3600.");
        }

        if (HoldBatchSize is < 1 or > 10_000 || OutboxBatchSize is < 1 or > 1_000 || MaxOutboxBatchesPerPass is < 1 or > 1_000)
        {
            throw new InvalidOperationException("Operations:HoldBatchSize must be 1-10000, OutboxBatchSize 1-1000 and MaxOutboxBatchesPerPass 1-1000.");
        }

        if (PublishTimeoutSeconds is < 1 or > 300)
        {
            throw new InvalidOperationException("Operations:PublishTimeoutSeconds must be 1-300.");
        }

        try
        {
            _ = RetryPolicy();
        }
        catch (ArgumentOutOfRangeException error)
        {
            throw new InvalidOperationException(
                $"Operations:OutboxMaxAttempts must be 1-{OutboxRetryPolicy.MaxAttemptsLimit} and 0 < OutboxBaseDelaySeconds <= OutboxMaxDelaySeconds.",
                error);
        }
    }
}
