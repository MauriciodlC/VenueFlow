namespace VenueFlow.Domain.Inventory;

/// <summary>
/// A slot that holds and bookings can point at. Candidates from
/// <see cref="ScheduleExpander"/> become rows here when capacity is first
/// claimed, so the table only grows with real demand. One row per room and
/// start instant; <see cref="Version"/> increases on every change and is the
/// concurrency token the hold transaction checks (capacity invariant 1).
/// </summary>
public sealed class InventorySlot
{
    private InventorySlot()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid RoomId { get; private set; }

    public DateTimeOffset StartUtc { get; private set; }

    public DateTimeOffset EndUtc { get; private set; }

    /// <summary>Seats on sale: room capacity or an exception's limit, refreshed from the schedule on each hold.</summary>
    public int TotalCapacity { get; private set; }

    public int Version { get; private set; }

    /// <summary>
    /// Seats on sale now, from the schedule's current candidate for this slot
    /// (a capacity-limit exception added later lowers it). Holds and bookings
    /// already made are not touched; they keep their seats.
    /// </summary>
    public void MatchSchedule(SlotCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (candidate.StartUtc != StartUtc || candidate.EndUtc != EndUtc)
        {
            throw new DomainException("slot_interval_changed", "The schedule no longer offers this slot with the same times.");
        }

        if (candidate.Capacity < 1)
        {
            throw new DomainException("slot_capacity_invalid", "A slot needs at least one seat.");
        }

        TotalCapacity = candidate.Capacity;
    }

    /// <summary>Seats left after <paramref name="reserved"/> seats held or booked; never negative.</summary>
    public int SeatsLeft(int reserved) => Math.Max(0, TotalCapacity - reserved);

    /// <summary>
    /// Bumps <see cref="Version"/>. Every transaction that claims or releases
    /// seats calls this, so the slot row is always written and a writer that
    /// skipped the row lock fails its concurrency check instead of overselling.
    /// </summary>
    public void RecordChange() => Version++;

    public static InventorySlot FromCandidate(Guid id, Guid roomId, SlotCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        if (id == Guid.Empty || roomId == Guid.Empty)
        {
            throw new DomainException("slot_id_required", "A slot needs an id and a room.");
        }

        if (candidate.StartUtc.Offset != TimeSpan.Zero || candidate.EndUtc.Offset != TimeSpan.Zero)
        {
            throw new DomainException("slot_not_utc", "Slot instants are stored in UTC.");
        }

        if (candidate.EndUtc <= candidate.StartUtc)
        {
            throw new DomainException("slot_interval_invalid", "A slot must end after it starts.");
        }

        if (candidate.Capacity < 1)
        {
            throw new DomainException("slot_capacity_invalid", "A slot needs at least one seat.");
        }

        return new InventorySlot
        {
            Id = id,
            RoomId = roomId,
            StartUtc = candidate.StartUtc,
            EndUtc = candidate.EndUtc,
            TotalCapacity = candidate.Capacity,
            Version = 1,
        };
    }
}
