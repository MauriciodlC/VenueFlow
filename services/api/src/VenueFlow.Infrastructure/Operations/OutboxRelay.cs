using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>What one relay batch did.</summary>
public sealed record OutboxRelayResult(int Claimed, int Dispatched, int Retrying, int Failed);

/// <summary>
/// Moves due outbox events to the <see cref="IOutboxPublisher"/>.
/// <list type="number">
/// <item>One transaction claims up to a batch of due events, earliest
/// <c>next_attempt_at_utc</c> first, with <c>FOR UPDATE SKIP LOCKED</c>: a second
/// relay (another API instance) skips them and takes the next ones, so the same
/// event is never delivered by two relays at once.</item>
/// <item>Each event is published with a timeout. Success stamps
/// <c>dispatched_at_utc</c>; a failure stores a short error code and the next
/// attempt time (doubling delay), or parks the event as failed after the last
/// allowed attempt.</item>
/// <item>The outcomes commit together. A crash before the commit leaves the
/// events due, so they are delivered again: delivery is at least once and
/// receivers de-duplicate on the event id.</item>
/// </list>
/// </summary>
public sealed partial class OutboxRelay(
    VenueFlowDbContext db,
    IOutboxPublisher publisher,
    TimeProvider clock,
    OperationsOptions options,
    ILogger<OutboxRelay> logger)
{
    public async Task<OutboxRelayResult> RelayBatchAsync(CancellationToken cancellationToken)
    {
        var policy = options.RetryPolicy();
        if (!db.Database.IsRelational())
        {
            // In-memory tests: no transactions or row locks.
            return await DeliverAsync(await DueAsync(clock.GetUtcNow(), cancellationToken), policy, cancellationToken);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = clock.GetUtcNow();
            var claimed = await db.OutboxEvents
                .FromSql(
                    $"""
                    SELECT * FROM outbox_events
                    WHERE dispatched_at_utc IS NULL AND failed_at_utc IS NULL AND next_attempt_at_utc <= {now}
                    ORDER BY next_attempt_at_utc, id
                    LIMIT {options.OutboxBatchSize}
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(cancellationToken);
            var result = await DeliverAsync(claimed, policy, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    private async Task<List<OutboxEvent>> DueAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var pending = await db.OutboxEvents
            .Where(item => item.DispatchedAtUtc == null && item.FailedAtUtc == null)
            .ToListAsync(cancellationToken);
        return pending
            .Where(item => item.IsDueAt(now))
            .OrderBy(item => item.NextAttemptAtUtc)
            .ThenBy(item => item.Id)
            .Take(options.OutboxBatchSize)
            .ToList();
    }

    private async Task<OutboxRelayResult> DeliverAsync(List<OutboxEvent> claimed, OutboxRetryPolicy policy, CancellationToken cancellationToken)
    {
        int dispatched = 0, retrying = 0, failed = 0;
        foreach (var item in claimed)
        {
            var error = await PublishAsync(item, cancellationToken);
            if (error is null)
            {
                item.MarkDispatched(clock.GetUtcNow());
                dispatched++;
                continue;
            }

            if (item.RecordFailure(clock.GetUtcNow(), error, policy))
            {
                failed++;
                Parked(logger, item.Type, item.Id, item.Attempts, error);
            }
            else
            {
                retrying++;
                WillRetry(logger, item.Type, item.Id, item.Attempts, error, item.NextAttemptAtUtc);
            }
        }

        if (claimed.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return new OutboxRelayResult(claimed.Count, dispatched, retrying, failed);
    }

    /// <summary>Publishes one event; returns null on success or a short error code.</summary>
    private async Task<string?> PublishAsync(OutboxEvent item, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.PublishTimeoutSeconds));
        var message = new OutboxMessage(item.Id, item.Type, item.AggregateType, item.AggregateId, item.Payload, item.OccurredAtUtc, item.Attempts + 1);
        try
        {
            await publisher.PublishAsync(message, timeout.Token);
            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return "publish_timeout";
        }
        catch (OutboxPublishException error)
        {
            return string.IsNullOrWhiteSpace(error.Code) || error.Code.Length > OutboxEvent.ErrorCodeMaxLength
                ? "publish_failed"
                : error.Code;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // Only the exception type is logged: messages can carry addresses or payload fragments.
            UnexpectedError(logger, item.Type, item.Id, error.GetType().FullName ?? "unknown");
            return "publish_failed";
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Outbox event {Type} {EventId} failed attempt {Attempt} ({ErrorCode}); next attempt at {NextAttemptAtUtc:O}.")]
    private static partial void WillRetry(ILogger logger, string type, Guid eventId, int attempt, string errorCode, DateTimeOffset nextAttemptAtUtc);

    [LoggerMessage(Level = LogLevel.Error, Message = "Outbox event {Type} {EventId} parked as failed after {Attempt} attempts ({ErrorCode}).")]
    private static partial void Parked(ILogger logger, string type, Guid eventId, int attempt, string errorCode);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Publishing outbox event {Type} {EventId} threw {ExceptionType}.")]
    private static partial void UnexpectedError(ILogger logger, string type, Guid eventId, string exceptionType);
}
