namespace VenueFlow.Domain.Messaging;

/// <summary>
/// How often and how patiently the outbox relay retries a failed delivery.
/// The delay doubles from <see cref="BaseDelay"/> after each failure and never
/// exceeds <see cref="MaxDelay"/>; after <see cref="MaxAttempts"/> deliveries
/// the event is parked as failed for an operator to look at.
/// </summary>
public sealed record OutboxRetryPolicy
{
    public const int MaxAttemptsLimit = 50;

    public OutboxRetryPolicy(int maxAttempts, TimeSpan baseDelay, TimeSpan maxDelay)
    {
        if (maxAttempts is < 1 or > MaxAttemptsLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), $"Between 1 and {MaxAttemptsLimit} attempts.");
        }

        if (baseDelay <= TimeSpan.Zero || maxDelay < baseDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(baseDelay), "The base delay must be positive and not above the maximum delay.");
        }

        MaxAttempts = maxAttempts;
        BaseDelay = baseDelay;
        MaxDelay = maxDelay;
    }

    /// <summary>8 attempts, 5 s doubling up to 10 minutes: about 10.5 minutes from the first failure to giving up.</summary>
    public static OutboxRetryPolicy Default { get; } = new(8, TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(10));

    public int MaxAttempts { get; }

    public TimeSpan BaseDelay { get; }

    public TimeSpan MaxDelay { get; }

    /// <summary>The wait before the next try after <paramref name="failedAttempts"/> failed deliveries (1 or more).</summary>
    public TimeSpan DelayAfter(int failedAttempts)
    {
        if (failedAttempts < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(failedAttempts), "At least one failed attempt.");
        }

        // 2^(n-1) overflows long before the cap matters; stop doubling once past it.
        var delay = BaseDelay;
        for (var attempt = 1; attempt < failedAttempts && delay < MaxDelay; attempt++)
        {
            delay += delay;
        }

        return delay < MaxDelay ? delay : MaxDelay;
    }
}
