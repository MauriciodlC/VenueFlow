using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Messaging;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Inventory;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Bookings;

/// <summary>The hold a request produced, and whether it was an idempotent replay.</summary>
public sealed record HoldOutcome(Hold Hold, bool Replayed);

/// <summary>The booking a confirm request produced, and whether it was an idempotent replay.</summary>
public sealed record BookingOutcome(Booking Booking, bool Replayed);

/// <summary>A booking's cancellation, and whether an earlier request had already made it.</summary>
public sealed record CancellationOutcome(Booking Booking, BookingCancellation Cancellation, bool Replayed);

/// <summary>A checked-in booking, when it was checked in, and whether an earlier request had already done it.</summary>
public sealed record CheckInOutcome(Booking Booking, DateTimeOffset CheckedInAtUtc, bool Replayed);

/// <summary>
/// The only code that claims seats. Both writes follow the protocol in
/// <c>docs/booking/holds-and-confirmation.md</c>:
/// <list type="number">
/// <item>Everything that needs no lock (quote, venue, schedule) is read first.</item>
/// <item>One transaction locks the slot row (<c>SELECT … FOR UPDATE</c>), then the
/// hold row when confirming — always slot before hold.</item>
/// <item>Idempotency keys and capacity are checked while those locks are held,
/// the write bumps the slot's version, and the transaction commits.</item>
/// </list>
/// Errors are <see cref="DomainException"/>s with stable codes; codes ending in
/// <c>_not_found</c> mean the caller may not know the resource exists.
/// </summary>
public sealed partial class BookingCoordinator(VenueFlowDbContext db, TimeProvider clock)
{
    private static readonly JsonSerializerOptions PayloadJson = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// Holds the seats of the guest's saved quote. A retry with the same key
    /// returns the first hold (even after it expired); the same key with another
    /// quote fails with <c>idempotency_key_reused</c>.
    /// </summary>
    public async Task<HoldOutcome> PlaceHoldAsync(Guid guestId, Guid quoteId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var key = IdempotencyKeys.Require(idempotencyKey);
        if (await FindHoldReplayAsync(guestId, key, quoteId, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var quote = await db.QuoteSnapshots.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == quoteId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("quote_not_found", "No quote with that id.");
        if (quote.IsExpired(clock.GetUtcNow()))
        {
            throw new DomainException("quote_expired", "This quote has expired. Ask for a fresh price before holding the slot.");
        }

        var candidate = await CurrentCandidateAsync(quote, cancellationToken);

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    var slot = await LockSlotAsync(quote.RoomId, candidate, cancellationToken);

                    // A racing request with the same key may have committed while we waited for the lock.
                    if (await FindHoldReplayAsync(guestId, key, quoteId, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var now = clock.GetUtcNow();
                    await ExpireStaleHoldsAsync(slot.Id, now, cancellationToken);
                    slot.MatchSchedule(candidate);
                    var reserved = await OfferedSlots.ReservedAsync(db, slot.Id, now, cancellationToken);
                    if (reserved + quote.PartySize > slot.TotalCapacity)
                    {
                        throw new DomainException(
                            "inventory_unavailable",
                            $"Only {slot.SeatsLeft(reserved)} of {slot.TotalCapacity} seats are left in this slot; the quote is for {quote.PartySize}.");
                    }

                    var hold = Hold.Place(Guid.CreateVersion7(), guestId, slot, quote, key, now);
                    db.Holds.Add(hold);
                    slot.RecordChange();
                    await db.SaveChangesAsync(cancellationToken);
                    return new HoldOutcome(hold, Replayed: false);
                },
                cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_holds_guest_id_idempotency_key"))
        {
            // Same key, different slot, committed first: answer as a retry would.
            db.ChangeTracker.Clear();
            return await FindHoldReplayAsync(guestId, key, quoteId, cancellationToken)
                ?? throw new InvalidOperationException("Hold idempotency key conflicted but no hold was found.", error);
        }
    }

    /// <summary>
    /// Turns an active hold into a booking and records <c>booking.confirmed</c> in
    /// the outbox, in one transaction. A retry with the same key returns the same
    /// booking; the same key for another hold fails with <c>idempotency_key_reused</c>.
    /// </summary>
    public async Task<BookingOutcome> ConfirmAsync(Guid guestId, Guid holdId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var key = IdempotencyKeys.Require(idempotencyKey);
        if (await FindBookingReplayAsync(guestId, key, holdId, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var seen = await db.Holds.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == holdId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("hold_not_found", "No hold with that id.");
        if (await db.WaitlistOffers.AnyAsync(offer => offer.HoldId == holdId, cancellationToken))
        {
            // Its seats belong to a waitlist offer, which must change in the same step.
            throw new DomainException("hold_is_waitlist_offer", "This hold belongs to a waitlist offer. Accept the offer instead.");
        }

        var quote = await db.QuoteSnapshots.AsNoTracking().SingleAsync(item => item.Id == seen.QuoteId, cancellationToken);

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    // Lock order: slot, then hold (the same order PlaceHoldAsync uses for the slot).
                    var slot = await LockSlotByIdAsync(seen.SlotId, cancellationToken);
                    var hold = await LockHoldAsync(holdId, cancellationToken);

                    if (await FindBookingReplayAsync(guestId, key, holdId, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var now = clock.GetUtcNow();
                    var booking = Booking.Confirm(Guid.CreateVersion7(), hold, quote, Booking.NewConfirmationCode(), key, now);
                    db.Bookings.Add(booking);
                    db.BookingStatusChanges.Add(BookingStatusChange.ForConfirmation(booking));
                    db.OutboxEvents.Add(BookingConfirmedEvent(booking, quote, now));
                    slot.RecordChange();
                    await db.SaveChangesAsync(cancellationToken);
                    return new BookingOutcome(booking, Replayed: false);
                },
                cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_bookings_guest_id_idempotency_key"))
        {
            db.ChangeTracker.Clear();
            return await FindBookingReplayAsync(guestId, key, holdId, cancellationToken)
                ?? throw new InvalidOperationException("Booking idempotency key conflicted but no booking was found.", error);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_bookings_hold_id"))
        {
            throw new DomainException("hold_already_confirmed", "This hold has already been confirmed.");
        }
    }

    /// <summary>
    /// Cancels one of the guest's bookings under <paramref name="policy"/> in one
    /// transaction (lock order: slot, then booking): the cancellation record, the
    /// status changes, the refund owed and <c>booking.cancelled</c> in the outbox.
    /// The seats are back on sale when it commits. Cancelling an already
    /// cancelled booking returns the first cancellation. When
    /// <paramref name="expectedRefundMinor"/> is given and the refund has changed
    /// since the guest saw it, nothing is written (<c>cancellation_terms_changed</c>).
    /// </summary>
    public async Task<CancellationOutcome> CancelAsync(
        Guid guestId,
        Guid bookingId,
        long? expectedRefundMinor,
        CancellationPolicy policy,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(policy);
        var seen = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == bookingId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("booking_not_found", "No booking with that id.");
        if (await FindCancellationReplayAsync(seen.Id, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    var slot = await LockSlotByIdAsync(seen.SlotId, cancellationToken);
                    var booking = await LockBookingAsync(bookingId, cancellationToken);
                    if (await FindCancellationReplayAsync(booking.Id, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var now = clock.GetUtcNow();
                    if (expectedRefundMinor is { } expected && booking.Status == BookingStatus.Confirmed)
                    {
                        var terms = policy.Evaluate(booking.TotalMinor, slot.StartUtc, now);
                        if (terms.RefundMinor != expected)
                        {
                            throw new DomainException(
                                "cancellation_terms_changed",
                                "The refund for cancelling this booking has changed since you last looked. Check the new amount before cancelling.");
                        }
                    }

                    var result = booking.Cancel(Guid.CreateVersion7(), guestId, slot.StartUtc, policy, now);
                    var cancellation = result.Cancellation;
                    db.BookingCancellations.Add(cancellation);
                    db.BookingStatusChanges.AddRange(result.Changes);
                    if (result.Refund is { } refund)
                    {
                        db.RefundLedgerEntries.Add(refund);
                    }

                    db.OutboxEvents.Add(OutboxEvent.Create(
                        Guid.CreateVersion7(),
                        OutboxEvent.BookingCancelled,
                        "booking",
                        booking.Id,
                        JsonSerializer.Serialize(
                            new
                            {
                                bookingId = booking.Id,
                                cancellationId = cancellation.Id,
                                confirmationCode = booking.ConfirmationCode,
                                guestId = booking.GuestId,
                                slotId = booking.SlotId,
                                slotStartUtc = slot.StartUtc,
                                quantity = booking.Quantity,
                                status = BookingLifecycle.WireName(booking.Status),
                                policyVersion = cancellation.PolicyVersion,
                                windowCode = cancellation.WindowCode,
                                currency = cancellation.Currency,
                                totalMinor = cancellation.TotalMinor,
                                refundMinor = cancellation.RefundMinor,
                                feeMinor = cancellation.FeeMinor,
                            },
                            PayloadJson),
                        cancellation.CancelledAtUtc));
                    slot.RecordChange();
                    await db.SaveChangesAsync(cancellationToken);

                    // The freed seats go to the waitlist before anyone else can hold them.
                    await PromoteWaitlistAsync(slot, now, cancellationToken);
                    return new CancellationOutcome(booking, cancellation, Replayed: false);
                },
                cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_booking_cancellations_booking_id"))
        {
            db.ChangeTracker.Clear();
            return await FindCancellationReplayAsync(bookingId, cancellationToken)
                ?? throw new InvalidOperationException("Cancellation conflicted but none was found.", error);
        }
    }

    /// <summary>
    /// Checks in a booking at one of <paramref name="hostId"/>'s venues. Another
    /// host's booking is <c>booking_not_found</c>. The booking row is locked, so
    /// two front-desk devices checking in the same guests write one audit row
    /// and one <c>booking.checked_in</c> event; the second gets the first check-in
    /// back. Check-in does not change capacity, so the slot row is not locked.
    /// </summary>
    public async Task<CheckInOutcome> CheckInAsync(Guid hostId, Guid bookingId, CancellationToken cancellationToken)
    {
        var seen = await (
                from booking in db.Bookings.AsNoTracking()
                join slot in db.InventorySlots on booking.SlotId equals slot.Id
                join room in db.Rooms on slot.RoomId equals room.Id
                join venue in db.Venues on room.VenueId equals venue.Id
                where booking.Id == bookingId && venue.HostId == hostId
                select new { booking.Id, slot.StartUtc, slot.EndUtc })
            .SingleOrDefaultAsync(cancellationToken)
            ?? throw new DomainException("booking_not_found", "No booking with that id.");
        if (await FindCheckInReplayAsync(seen.Id, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    var booking = await LockBookingAsync(bookingId, cancellationToken);
                    if (booking.Status != BookingStatus.Confirmed
                        && await FindCheckInReplayAsync(booking.Id, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var change = booking.CheckIn(hostId, seen.StartUtc, seen.EndUtc, clock.GetUtcNow());
                    db.BookingStatusChanges.Add(change);
                    db.OutboxEvents.Add(OutboxEvent.Create(
                        Guid.CreateVersion7(),
                        OutboxEvent.BookingCheckedIn,
                        "booking",
                        booking.Id,
                        JsonSerializer.Serialize(
                            new
                            {
                                bookingId = booking.Id,
                                slotId = booking.SlotId,
                                slotStartUtc = seen.StartUtc,
                                quantity = booking.Quantity,
                                checkedInBy = hostId,
                                version = booking.Version,
                            },
                            PayloadJson),
                        change.OccurredAtUtc));
                    await db.SaveChangesAsync(cancellationToken);
                    return new CheckInOutcome(booking, change.OccurredAtUtc, Replayed: false);
                },
                cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_booking_status_changes_booking_id_version"))
        {
            db.ChangeTracker.Clear();
            return await FindCheckInReplayAsync(bookingId, cancellationToken)
                ?? throw new InvalidOperationException("Check-in conflicted but none was found.", error);
        }
    }

    private static OutboxEvent BookingConfirmedEvent(Booking booking, QuoteSnapshot quote, DateTimeOffset now) =>
        OutboxEvent.Create(
            Guid.CreateVersion7(),
            OutboxEvent.BookingConfirmed,
            "booking",
            booking.Id,
            JsonSerializer.Serialize(
                new
                {
                    bookingId = booking.Id,
                    confirmationCode = booking.ConfirmationCode,
                    guestId = booking.GuestId,
                    holdId = booking.HoldId,
                    quoteId = booking.QuoteId,
                    venueId = quote.VenueId,
                    roomId = quote.RoomId,
                    slotStartUtc = quote.SlotStartUtc,
                    slotEndUtc = quote.SlotEndUtc,
                    quantity = booking.Quantity,
                    currency = booking.Currency,
                    totalMinor = booking.TotalMinor,
                },
                PayloadJson),
            now);

    /// <summary>The earlier check-in of a booking, if it has one (later statuses such as completed keep it).</summary>
    private async Task<CheckInOutcome?> FindCheckInReplayAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        var checkedInAt = await db.BookingStatusChanges.AsNoTracking()
            .Where(item => item.BookingId == bookingId && item.ToStatus == BookingStatus.CheckedIn)
            .Select(item => (DateTimeOffset?)item.OccurredAtUtc)
            .SingleOrDefaultAsync(cancellationToken);
        if (checkedInAt is null)
        {
            return null;
        }

        var booking = await db.Bookings.AsNoTracking().SingleAsync(item => item.Id == bookingId, cancellationToken);
        return new CheckInOutcome(booking, checkedInAt.Value, Replayed: true);
    }

    private async Task<CancellationOutcome?> FindCancellationReplayAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        var existing = await db.BookingCancellations.AsNoTracking()
            .SingleOrDefaultAsync(item => item.BookingId == bookingId, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        var booking = await db.Bookings.AsNoTracking().SingleAsync(item => item.Id == bookingId, cancellationToken);
        return new CancellationOutcome(booking, existing, Replayed: true);
    }

    private async Task<HoldOutcome?> FindHoldReplayAsync(Guid guestId, string key, Guid quoteId, CancellationToken cancellationToken)
    {
        var existing = await db.Holds.AsNoTracking()
            .SingleOrDefaultAsync(hold => hold.GuestId == guestId && hold.IdempotencyKey == key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.QuoteId == quoteId
            ? new HoldOutcome(existing, Replayed: true)
            : throw new DomainException("idempotency_key_reused", "This Idempotency-Key was already used for a different quote.");
    }

    private async Task<BookingOutcome?> FindBookingReplayAsync(Guid guestId, string key, Guid holdId, CancellationToken cancellationToken)
    {
        var existing = await db.Bookings.AsNoTracking()
            .SingleOrDefaultAsync(booking => booking.GuestId == guestId && booking.IdempotencyKey == key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.HoldId == holdId
            ? new BookingOutcome(existing, Replayed: true)
            : throw new DomainException("idempotency_key_reused", "This Idempotency-Key was already used for a different hold.");
    }

    /// <summary>
    /// The schedule's current slot for the quote. The listing must still be
    /// published and the slot still offered with the same times; otherwise
    /// the seats are not for sale and the hold fails like a sold-out slot.
    /// </summary>
    private async Task<SlotCandidate> CurrentCandidateAsync(QuoteSnapshot quote, CancellationToken cancellationToken)
    {
        var venue = await db.Venues.AsNoTracking()
            .Include(item => item.Rooms)
            .SingleOrDefaultAsync(item => item.Id == quote.VenueId && item.Status == VenueStatus.Published, cancellationToken);
        var room = venue?.Rooms.SingleOrDefault(item => item.Id == quote.RoomId);
        if (venue is null || room is null)
        {
            throw new DomainException("inventory_unavailable", "This listing is no longer available.");
        }

        if (quote.SlotStartUtc <= clock.GetUtcNow())
        {
            throw new DomainException("slot_in_past", "That slot has already started.");
        }

        var candidate = await OfferedSlots.FindAsync(db, venue, room, quote.SlotStartUtc, cancellationToken);
        if (candidate is null || candidate.EndUtc != quote.SlotEndUtc)
        {
            throw new DomainException("inventory_unavailable", "The host no longer offers this slot.");
        }

        return candidate;
    }

    /// <summary>Creates the slot row on first use, then locks it for the rest of the transaction.</summary>
    private async Task<InventorySlot> LockSlotAsync(Guid roomId, SlotCandidate candidate, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            // In-memory tests: no locks; the version token still guards writes.
            var found = await db.InventorySlots.SingleOrDefaultAsync(
                slot => slot.RoomId == roomId && slot.StartUtc == candidate.StartUtc,
                cancellationToken);
            if (found is not null)
            {
                return found;
            }

            var created = InventorySlot.FromCandidate(Guid.CreateVersion7(), roomId, candidate);
            db.InventorySlots.Add(created);
            await db.SaveChangesAsync(cancellationToken);
            return created;
        }

        // Two first holds on the same slot both try to insert; one wins and the
        // other does nothing, so there is never more than one row per slot.
        var id = Guid.CreateVersion7();
        await db.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO inventory_slots (id, room_id, start_utc, end_utc, total_capacity, version)
            VALUES ({id}, {roomId}, {candidate.StartUtc}, {candidate.EndUtc}, {candidate.Capacity}, 1)
            ON CONFLICT (room_id, start_utc) DO NOTHING
            """,
            cancellationToken);

        var locked = await db.InventorySlots
            .FromSql($"SELECT * FROM inventory_slots WHERE room_id = {roomId} AND start_utc = {candidate.StartUtc} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Single();
    }

    private async Task<InventorySlot> LockSlotByIdAsync(Guid slotId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await db.InventorySlots.SingleAsync(slot => slot.Id == slotId, cancellationToken);
        }

        var locked = await db.InventorySlots
            .FromSql($"SELECT * FROM inventory_slots WHERE id = {slotId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Single();
    }

    private async Task<Hold> LockHoldAsync(Guid holdId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await db.Holds.SingleAsync(hold => hold.Id == holdId, cancellationToken);
        }

        var locked = await db.Holds
            .FromSql($"SELECT * FROM holds WHERE id = {holdId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Single();
    }

    private async Task<Booking> LockBookingAsync(Guid bookingId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await db.Bookings.SingleAsync(booking => booking.Id == bookingId, cancellationToken);
        }

        var locked = await db.Bookings
            .FromSql($"SELECT * FROM bookings WHERE id = {bookingId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Single();
    }

    /// <summary>
    /// Marks this slot's run-out holds expired while its row is locked. They
    /// already stopped counting at their expiry instant; this only makes the
    /// stored status say so.
    /// </summary>
    private async Task ExpireStaleHoldsAsync(Guid slotId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var stale = await db.Holds
            .Where(hold => hold.SlotId == slotId && hold.Status == HoldStatus.Active && hold.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken);
        foreach (var hold in stale)
        {
            hold.MarkExpired(now);
        }
    }

    private async Task<T> InTransactionAsync<T>(Func<Task<T>> work, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await work();
        }

        var strategy = db.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            var result = await work();
            await transaction.CommitAsync(cancellationToken);
            return result;
        });
    }

    private static bool IsUniqueViolation(DbUpdateException error, string constraint) =>
        error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } postgres
        && string.Equals(postgres.ConstraintName, constraint, StringComparison.Ordinal);
}
