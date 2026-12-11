using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>
/// Cancellations and declines hand their seats to the waitlist in their own
/// transaction. Seats freed by time — an offer or an ordinary hold running
/// out — have no request to do that, so this sweep settles every upcoming slot
/// that has an overdue offer or someone waiting: one transaction per slot,
/// through <see cref="BookingCoordinator.PromoteWaitlistAsync(Guid, CancellationToken)"/>
/// and its slot lock, so it follows the same rules as the request path.
/// </summary>
public sealed class WaitlistSweeper(VenueFlowDbContext db, IServiceScopeFactory scopes, TimeProvider clock)
{
    /// <summary>Slots settled per pass, soonest first.</summary>
    public const int MaxSlotsPerPass = 200;

    /// <summary>Settles due slots; returns how many offers were made.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        var now = clock.GetUtcNow();
        var overdue = db.WaitlistOffers
            .Where(offer => offer.Status == WaitlistOfferStatus.Pending && offer.ExpiresAtUtc <= now)
            .Select(offer => offer.SlotId);
        var waiting = db.WaitlistEntries
            .Where(entry => entry.Status == WaitlistEntryStatus.Waiting)
            .Select(entry => entry.SlotId);
        // Overdue offers are closed even on slots that already started, so nothing stays pending.
        var slotIds = await db.InventorySlots.AsNoTracking()
            .Where(slot => overdue.Contains(slot.Id) || (slot.StartUtc > now && waiting.Contains(slot.Id)))
            .OrderBy(slot => slot.StartUtc)
            .ThenBy(slot => slot.Id)
            .Select(slot => slot.Id)
            .Take(MaxSlotsPerPass)
            .ToListAsync(cancellationToken);

        var made = 0;
        foreach (var slotId in slotIds)
        {
            // A fresh context per slot keeps one slot's failure from poisoning the next.
            await using var scope = scopes.CreateAsyncScope();
            made += await scope.ServiceProvider.GetRequiredService<BookingCoordinator>().PromoteWaitlistAsync(slotId, cancellationToken);
        }

        return made;
    }
}
