using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Bookings;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>
/// Marks active holds whose time ran out as <see cref="HoldStatus.Expired"/>.
/// Availability already ignores them from their expiry instant on; the sweep
/// makes the stored status say so, so reports and the hold index stay small.
/// Each batch locks only hold rows (<c>FOR UPDATE SKIP LOCKED</c>), never a
/// slot: a confirmation that already holds the slot and hold locks is skipped
/// and finishes first, and one that comes after the sweep reads the hold as
/// expired, exactly as it would without the sweep.
/// </summary>
public sealed class HoldExpirySweeper(VenueFlowDbContext db, TimeProvider clock, OperationsOptions options)
{
    /// <summary>Expires one batch; returns how many holds were marked.</summary>
    public async Task<int> SweepBatchAsync(CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            var now = clock.GetUtcNow();
            var stale = await db.Holds
                .Where(hold => hold.Status == HoldStatus.Active && hold.ExpiresAtUtc <= now)
                .OrderBy(hold => hold.ExpiresAtUtc)
                .Take(options.HoldBatchSize)
                .ToListAsync(cancellationToken);
            return await MarkAsync(stale, now, cancellationToken);
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var now = clock.GetUtcNow();
            var stale = await db.Holds
                .FromSql(
                    $"""
                    SELECT * FROM holds
                    WHERE status = 'Active' AND expires_at_utc <= {now}
                    ORDER BY expires_at_utc, id
                    LIMIT {options.HoldBatchSize}
                    FOR UPDATE SKIP LOCKED
                    """)
                .ToListAsync(cancellationToken);
            var marked = await MarkAsync(stale, now, cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return marked;
        });
    }

    private async Task<int> MarkAsync(List<Hold> stale, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var marked = stale.Count(hold => hold.MarkExpired(now));
        if (marked > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return marked;
    }
}
