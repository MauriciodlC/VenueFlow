using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Seeding;

/// <summary>Outcome of one seed run.</summary>
public sealed record SeedResult(int AccountsAdded, int AccountsAlreadyPresent, int VenuesAdded, int VenuesAlreadyPresent);

/// <summary>
/// Inserts the demo accounts and venues (with their room schedules, pricing and policies) that are
/// not in the database yet.
/// Running it twice changes nothing; rows that already exist are left as they
/// are (including their passwords), so to start over reset the database
/// (<c>scripts/dev.sh reset</c>) and seed again.
/// </summary>
public static class DemoSeeder
{
    public static async Task<SeedResult> SeedAsync(
        VenueFlowDbContext db,
        AccountPasswords passwords,
        string? demoPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(passwords);

        var accounts = DemoAccounts.Build();
        var accountIds = accounts.Select(account => account.Id).ToList();
        var existingAccounts = await db.Users
            .Where(account => accountIds.Contains(account.Id))
            .Select(account => account.Id)
            .ToListAsync(cancellationToken);
        var newAccounts = accounts.Where(account => !existingAccounts.Contains(account.Id)).ToList();

        if (newAccounts.Count > 0)
        {
            if (string.IsNullOrWhiteSpace(demoPassword))
            {
                throw new InvalidOperationException(
                    "Demo:Password is not set. scripts/dev.sh setup generates one in infra/compose/.env (DEMO_PASSWORD).");
            }

            foreach (var account in newAccounts)
            {
                passwords.Set(account, demoPassword);
            }

            db.Users.AddRange(newAccounts);
        }

        var demo = DemoVenues.Build();
        var ids = demo.Select(venue => venue.Id).ToList();
        var existing = await db.Venues
            .Where(venue => ids.Contains(venue.Id))
            .Select(venue => venue.Id)
            .ToListAsync(cancellationToken);

        var missing = SelectMissing(demo, existing);
        db.Venues.AddRange(missing);

        // Demo rooms without a schedule get the demo one, including rooms seeded
        // before schedules existed. A schedule the host has saved is kept.
        var schedules = DemoSchedules.Build();
        var scheduleRoomIds = schedules.Keys.ToList();
        var storedRooms = await db.Rooms
            .Where(room => scheduleRoomIds.Contains(room.Id))
            .Select(room => room.Id)
            .ToListAsync(cancellationToken);
        var scheduledRooms = await db.RoomSchedules
            .Where(schedule => scheduleRoomIds.Contains(schedule.RoomId))
            .Select(schedule => schedule.RoomId)
            .ToListAsync(cancellationToken);
        var newSchedules = storedRooms
            .Concat(missing.SelectMany(venue => venue.Rooms).Select(room => room.Id))
            .Distinct()
            .Except(scheduledRooms)
            .Where(schedules.ContainsKey)
            .Select(roomId => schedules[roomId])
            .ToList();
        db.RoomSchedules.AddRange(newSchedules);

        // Same for pricing: demo venues without a saved price list get the demo one.
        var pricing = DemoPricing.Build();
        var pricingVenueIds = pricing.Keys.ToList();
        var storedVenues = await db.Venues
            .Where(venue => pricingVenueIds.Contains(venue.Id))
            .Select(venue => venue.Id)
            .ToListAsync(cancellationToken);
        var pricedVenues = await db.VenuePricing
            .Where(item => pricingVenueIds.Contains(item.VenueId))
            .Select(item => item.VenueId)
            .ToListAsync(cancellationToken);
        var newPricing = storedVenues
            .Concat(missing.Select(venue => venue.Id))
            .Distinct()
            .Except(pricedVenues)
            .Where(pricing.ContainsKey)
            .Select(venueId => pricing[venueId])
            .ToList();
        db.VenuePricing.AddRange(newPricing);

        if (newAccounts.Count > 0 || missing.Count > 0 || newSchedules.Count > 0 || newPricing.Count > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        // Demo venues without a policy of a kind get version 1 of the demo text.
        await DemoPolicies.SeedAsync(db, DemoAccounts.HostId, cancellationToken);

        return new SeedResult(
            newAccounts.Count,
            accounts.Count - newAccounts.Count,
            missing.Count,
            demo.Count - missing.Count);
    }

    /// <summary>Returns the venues whose id is not in <paramref name="existingIds"/>, in seed order.</summary>
    public static IReadOnlyList<Venue> SelectMissing(IEnumerable<Venue> demo, IEnumerable<Guid> existingIds)
    {
        ArgumentNullException.ThrowIfNull(demo);
        ArgumentNullException.ThrowIfNull(existingIds);

        var present = existingIds.ToHashSet();
        return demo.Where(venue => !present.Contains(venue.Id)).ToList();
    }
}
