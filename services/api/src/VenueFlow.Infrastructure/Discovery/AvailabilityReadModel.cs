using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Discovery;

/// <summary>A slot a guest could book right now, with the rule that prices it.</summary>
/// <param name="SeatsLeft">Seats still on sale. Equal to the slot capacity until holds and bookings exist.</param>
public sealed record AvailableSlot(SlotCandidate Slot, int SeatsLeft, PriceRule Rule);

public sealed record RoomAvailability(Room Room, IReadOnlyList<AvailableSlot> Slots);

/// <summary>One published venue's bookable, priced slots on one local date.</summary>
public sealed record VenueAvailability(Venue Venue, VenuePricing? Pricing, IReadOnlyList<RoomAvailability> Rooms)
{
    public int SlotCount => Rooms.Sum(room => room.Slots.Count);
}

/// <summary>
/// What guests can book: published venues' schedules expanded for one local
/// date (in each venue's own timezone) and filtered to slots that
/// <list type="bullet">
/// <item>start in the future,</item>
/// <item>still have at least <c>guests</c> seats, and</item>
/// <item>have a price (a matching rule in the venue's pricing).</item>
/// </list>
/// It is computed from the stored schedules and pricing on each read, so it
/// can never disagree with them; nothing is cached. Holds and bookings will
/// subtract from <see cref="AvailableSlot.SeatsLeft"/> once they exist.
/// </summary>
public sealed class AvailabilityReadModel(VenueFlowDbContext db, TimeProvider clock)
{
    public async Task<IReadOnlyList<VenueAvailability>> ForDateAsync(
        IReadOnlyCollection<Venue> venues,
        DateOnly date,
        int guests,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(venues);
        ArgumentOutOfRangeException.ThrowIfLessThan(guests, 1);
        if (venues.Count == 0)
        {
            return [];
        }

        var venueIds = venues.Select(venue => venue.Id).ToList();
        var roomIds = venues.SelectMany(venue => venue.Rooms).Select(room => room.Id).ToList();

        var pricing = await db.VenuePricing
            .AsNoTracking()
            .Include(item => item.Rules)
            .Where(item => venueIds.Contains(item.VenueId))
            .ToDictionaryAsync(item => item.VenueId, cancellationToken);

        var schedules = await db.RoomSchedules
            .AsNoTracking()
            .Include(schedule => schedule.Rules)
            .Include(schedule => schedule.Exceptions)
            .Where(schedule => roomIds.Contains(schedule.RoomId))
            .ToDictionaryAsync(schedule => schedule.RoomId, cancellationToken);

        var now = clock.GetUtcNow();
        return venues
            .Select(venue => Build(venue, pricing.GetValueOrDefault(venue.Id), schedules, date, guests, now))
            .ToList();
    }

    public async Task<VenueAvailability> ForVenueAsync(Venue venue, DateOnly date, int guests, CancellationToken cancellationToken) =>
        (await ForDateAsync([venue], date, guests, cancellationToken))[0];

    private static VenueAvailability Build(
        Venue venue,
        VenuePricing? pricing,
        IReadOnlyDictionary<Guid, RoomSchedule> schedules,
        DateOnly date,
        int guests,
        DateTimeOffset now)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(venue.TimeZoneId);
        var rooms = venue.Rooms
            .OrderBy(room => room.Name, StringComparer.OrdinalIgnoreCase)
            .Select(room =>
            {
                if (pricing is null || room.Capacity < guests || !schedules.TryGetValue(room.Id, out var schedule))
                {
                    return new RoomAvailability(room, []);
                }

                var expansion = ScheduleExpander.Expand(zone, schedule.Rules, schedule.Exceptions, room.Capacity, date, date);
                var slots = new List<AvailableSlot>();
                foreach (var slot in expansion.Slots)
                {
                    if (slot.StartUtc <= now || slot.Capacity < guests)
                    {
                        continue;
                    }

                    var minutes = (int)(slot.EndUtc - slot.StartUtc).TotalMinutes;
                    if (pricing.FindRule(room.Id, slot.LocalDate.DayOfWeek, slot.LocalStart, minutes) is { } rule)
                    {
                        slots.Add(new AvailableSlot(slot, slot.Capacity, rule));
                    }
                }

                return new RoomAvailability(room, slots);
            })
            .ToList();

        return new VenueAvailability(venue, pricing, rooms);
    }
}
