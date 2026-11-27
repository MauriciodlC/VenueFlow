using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Inventory;

/// <summary>Reads of what a room's schedule offers and what is already claimed.</summary>
public static class OfferedSlots
{
    /// <summary>
    /// The schedule's slot that starts exactly at <paramref name="startUtc"/> on
    /// the local date that instant falls on, or null when the room offers none.
    /// </summary>
    public static async Task<SlotCandidate?> FindAsync(
        VenueFlowDbContext db,
        Venue venue,
        Room room,
        DateTimeOffset startUtc,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(venue);
        ArgumentNullException.ThrowIfNull(room);

        var schedule = await db.RoomSchedules
            .AsNoTracking()
            .Include(item => item.Rules)
            .Include(item => item.Exceptions)
            .SingleOrDefaultAsync(item => item.RoomId == room.Id, cancellationToken);
        if (schedule is null)
        {
            return null;
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(venue.TimeZoneId);
        var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(startUtc, zone).DateTime);
        var expansion = ScheduleExpander.Expand(zone, schedule.Rules, schedule.Exceptions, room.Capacity, localDate, localDate);
        return expansion.Slots.SingleOrDefault(candidate => candidate.StartUtc == startUtc);
    }

    /// <summary>
    /// Seats claimed in one slot at <paramref name="now"/>: active holds that have
    /// not expired plus bookings that keep their seats. Call it with the slot row
    /// locked when the answer decides a write.
    /// </summary>
    public static async Task<int> ReservedAsync(VenueFlowDbContext db, Guid slotId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        var held = await db.Holds
            .Where(hold => hold.SlotId == slotId && hold.Status == HoldStatus.Active && hold.ExpiresAtUtc > now)
            .SumAsync(hold => hold.Quantity, cancellationToken);
        var booked = await db.Bookings
            .Where(booking => booking.SlotId == slotId && BookingLifecycle.HoldsCapacity.Contains(booking.Status))
            .SumAsync(booking => booking.Quantity, cancellationToken);
        return held + booked;
    }

    /// <summary>
    /// Seats claimed per (room, slot start) for slots starting in
    /// [<paramref name="fromUtc"/>, <paramref name="toUtc"/>]. Slots nobody has
    /// claimed are absent. For display only: a hold re-checks under a lock.
    /// </summary>
    public static async Task<IReadOnlyDictionary<(Guid RoomId, DateTimeOffset StartUtc), int>> ReservedByRoomAsync(
        VenueFlowDbContext db,
        IReadOnlyCollection<Guid> roomIds,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(roomIds);
        var reserved = new Dictionary<(Guid RoomId, DateTimeOffset StartUtc), int>();
        if (roomIds.Count == 0 || toUtc < fromUtc)
        {
            return reserved;
        }

        var slots = db.InventorySlots.AsNoTracking()
            .Where(slot => roomIds.Contains(slot.RoomId) && slot.StartUtc >= fromUtc && slot.StartUtc <= toUtc);

        var held = await (
                from hold in db.Holds.AsNoTracking()
                join slot in slots on hold.SlotId equals slot.Id
                where hold.Status == HoldStatus.Active && hold.ExpiresAtUtc > now
                group hold by new { slot.RoomId, slot.StartUtc } into claimed
                select new { claimed.Key.RoomId, claimed.Key.StartUtc, Seats = claimed.Sum(hold => hold.Quantity) })
            .ToListAsync(cancellationToken);

        var booked = await (
                from booking in db.Bookings.AsNoTracking()
                join slot in slots on booking.SlotId equals slot.Id
                where BookingLifecycle.HoldsCapacity.Contains(booking.Status)
                group booking by new { slot.RoomId, slot.StartUtc } into claimed
                select new { claimed.Key.RoomId, claimed.Key.StartUtc, Seats = claimed.Sum(booking => booking.Quantity) })
            .ToListAsync(cancellationToken);

        foreach (var row in held.Concat(booked))
        {
            var key = (row.RoomId, row.StartUtc);
            reserved[key] = reserved.GetValueOrDefault(key) + row.Seats;
        }

        return reserved;
    }
}
