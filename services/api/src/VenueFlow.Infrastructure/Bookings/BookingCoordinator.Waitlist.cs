using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Messaging;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Inventory;

namespace VenueFlow.Infrastructure.Bookings;

/// <summary>A waitlist entry a join request produced, and whether it was an idempotent replay.</summary>
public sealed record WaitlistJoinOutcome(WaitlistEntry Entry, bool Replayed);

/// <summary>A declined offer, and whether an earlier request had already declined it.</summary>
public sealed record WaitlistDeclineOutcome(WaitlistOffer Offer, bool Replayed);

/// <summary>
/// The waitlist side of the coordinator. Every write locks the slot row first,
/// exactly like holds and bookings, so the queue, the offers and the seat count
/// of a slot only ever change one transaction at a time. Offers hold their seats
/// with real <see cref="Hold"/> rows, so the capacity check that guards holds
/// and confirmations counts them too: an offer can never oversell a slot.
/// </summary>
public sealed partial class BookingCoordinator
{
    /// <summary>
    /// Queues the guest for the sold-out slot of their saved quote. Only a party
    /// that no longer fits can join (<c>seats_available</c> otherwise); a guest has
    /// one live entry per slot (<c>waitlist_already_joined</c>). A retry with the
    /// same key returns the first entry; the key with another quote fails with
    /// <c>idempotency_key_reused</c>.
    /// </summary>
    public async Task<WaitlistJoinOutcome> JoinWaitlistAsync(Guid guestId, Guid quoteId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var key = IdempotencyKeys.Require(idempotencyKey);
        if (await FindWaitlistReplayAsync(guestId, key, quoteId, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var quote = await db.QuoteSnapshots.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == quoteId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("quote_not_found", "No quote with that id.");
        if (quote.IsExpired(clock.GetUtcNow()))
        {
            throw new DomainException("quote_expired", "This quote has expired. Ask for a fresh price before joining the waitlist.");
        }

        var candidate = await CurrentCandidateAsync(quote, cancellationToken);

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    var slot = await LockSlotAsync(quote.RoomId, candidate, cancellationToken);
                    if (await FindWaitlistReplayAsync(guestId, key, quoteId, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var now = clock.GetUtcNow();
                    await ExpireStaleHoldsAsync(slot.Id, now, cancellationToken);
                    slot.MatchSchedule(candidate);
                    if (quote.PartySize > slot.TotalCapacity)
                    {
                        throw new DomainException("party_exceeds_capacity", $"This slot never has more than {slot.TotalCapacity} seats.");
                    }

                    var reserved = await OfferedSlots.ReservedAsync(db, slot.Id, now, cancellationToken);
                    if (reserved + quote.PartySize <= slot.TotalCapacity)
                    {
                        throw new DomainException("seats_available", "There are enough seats left for your party. Hold them instead of joining the waitlist.");
                    }

                    if (await db.WaitlistEntries.AnyAsync(
                            entry => entry.SlotId == slot.Id && entry.GuestId == guestId
                                && (entry.Status == WaitlistEntryStatus.Waiting || entry.Status == WaitlistEntryStatus.Offered),
                            cancellationToken))
                    {
                        throw new DomainException("waitlist_already_joined", "You are already on the waitlist for this slot.");
                    }

                    var entry = WaitlistEntry.Join(Guid.CreateVersion7(), guestId, slot, quote, key, now);
                    db.WaitlistEntries.Add(entry);
                    await db.SaveChangesAsync(cancellationToken);
                    return new WaitlistJoinOutcome(entry, Replayed: false);
                },
                cancellationToken);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_waitlist_entries_guest_id_idempotency_key"))
        {
            db.ChangeTracker.Clear();
            return await FindWaitlistReplayAsync(guestId, key, quoteId, cancellationToken)
                ?? throw new InvalidOperationException("Waitlist idempotency key conflicted but no entry was found.", error);
        }
        catch (DbUpdateException error) when (IsUniqueViolation(error, "ux_waitlist_entries_live_slot_id_guest_id"))
        {
            throw new DomainException("waitlist_already_joined", "You are already on the waitlist for this slot.");
        }
    }

    /// <summary>
    /// Accepts one of the guest's pending offers: the offer's hold becomes a
    /// booking (with <c>booking.confirmed</c> in the outbox) and the entry ends
    /// as booked, in one transaction (lock order: slot, offer, hold). A retry
    /// with the same key returns the same booking.
    /// </summary>
    public async Task<BookingOutcome> AcceptWaitlistOfferAsync(Guid guestId, Guid offerId, string idempotencyKey, CancellationToken cancellationToken)
    {
        var key = IdempotencyKeys.Require(idempotencyKey);
        var seen = await db.WaitlistOffers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == offerId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("waitlist_offer_not_found", "No waitlist offer with that id.");
        if (await FindBookingReplayAsync(guestId, key, seen.HoldId, cancellationToken) is { } earlier)
        {
            return earlier;
        }

        var entrySeen = await db.WaitlistEntries.AsNoTracking().SingleAsync(item => item.Id == seen.EntryId, cancellationToken);
        var quote = await db.QuoteSnapshots.AsNoTracking().SingleAsync(item => item.Id == entrySeen.QuoteId, cancellationToken);

        try
        {
            return await InTransactionAsync(
                async () =>
                {
                    var slot = await LockSlotByIdAsync(seen.SlotId, cancellationToken);
                    var offer = await LockOfferAsync(offerId, cancellationToken);
                    var hold = await LockHoldAsync(offer.HoldId, cancellationToken);
                    if (await FindBookingReplayAsync(guestId, key, offer.HoldId, cancellationToken) is { } raced)
                    {
                        return raced;
                    }

                    var now = clock.GetUtcNow();
                    var entry = await db.WaitlistEntries.SingleAsync(item => item.Id == offer.EntryId, cancellationToken);
                    var bookingId = Guid.CreateVersion7();

                    // The offer's checks come first: an expired or decided offer says so,
                    // rather than reporting the state of its hold.
                    offer.Accept(bookingId, entry, now);
                    var booking = Booking.Confirm(bookingId, hold, quote, Booking.NewConfirmationCode(), key, now);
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
            return await FindBookingReplayAsync(guestId, key, seen.HoldId, cancellationToken)
                ?? throw new InvalidOperationException("Booking idempotency key conflicted but no booking was found.", error);
        }
    }

    /// <summary>
    /// Turns down one of the guest's pending offers: its hold is released, the
    /// entry ends as declined and the seats go straight to the next entry in the
    /// queue, in one transaction. Declining a declined offer returns it again.
    /// </summary>
    public async Task<WaitlistDeclineOutcome> DeclineWaitlistOfferAsync(Guid guestId, Guid offerId, CancellationToken cancellationToken)
    {
        var seen = await db.WaitlistOffers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == offerId && item.GuestId == guestId, cancellationToken)
            ?? throw new DomainException("waitlist_offer_not_found", "No waitlist offer with that id.");
        if (seen.Status == WaitlistOfferStatus.Declined)
        {
            return new WaitlistDeclineOutcome(seen, Replayed: true);
        }

        return await InTransactionAsync(
            async () =>
            {
                var slot = await LockSlotByIdAsync(seen.SlotId, cancellationToken);
                var offer = await LockOfferAsync(offerId, cancellationToken);
                if (offer.Status == WaitlistOfferStatus.Declined)
                {
                    return new WaitlistDeclineOutcome(offer, Replayed: true);
                }

                var hold = await LockHoldAsync(offer.HoldId, cancellationToken);
                var entry = await db.WaitlistEntries.SingleAsync(item => item.Id == offer.EntryId, cancellationToken);
                var now = clock.GetUtcNow();
                offer.Decline(hold, entry, now);
                slot.RecordChange();
                await db.SaveChangesAsync(cancellationToken);
                await PromoteWaitlistAsync(slot, now, cancellationToken);
                return new WaitlistDeclineOutcome(offer, Replayed: false);
            },
            cancellationToken);
    }

    /// <summary>
    /// Settles one slot's waitlist under the slot lock: marks offers that ran
    /// out as expired (their entries lapse), then offers free seats to the queue.
    /// Used by the operations sweep for seats freed by expiry rather than by a
    /// cancellation or decline. Returns how many offers were made.
    /// </summary>
    public Task<int> PromoteWaitlistAsync(Guid slotId, CancellationToken cancellationToken) =>
        InTransactionAsync(
            async () =>
            {
                var slot = await LockSlotByIdAsync(slotId, cancellationToken);
                return await PromoteWaitlistAsync(slot, clock.GetUtcNow(), cancellationToken);
            },
            cancellationToken);

    /// <summary>
    /// The queue rule, run with <paramref name="slot"/> locked and earlier changes
    /// saved: lapse expired offers, then walk the waiting entries first come,
    /// first served and give each one an offer hold while its whole party fits.
    /// The walk stops at the first party that doesn't fit, so a large party at
    /// the front is never overtaken by smaller ones behind it. Nothing is offered
    /// once the slot has started. Saves its changes; returns the offers made.
    /// </summary>
    private async Task<int> PromoteWaitlistAsync(InventorySlot slot, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var overdue = await db.WaitlistOffers
            .Where(offer => offer.SlotId == slot.Id && offer.Status == WaitlistOfferStatus.Pending && offer.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken);
        foreach (var offer in overdue)
        {
            var hold = await db.Holds.SingleAsync(item => item.Id == offer.HoldId, cancellationToken);
            var entry = await db.WaitlistEntries.SingleAsync(item => item.Id == offer.EntryId, cancellationToken);
            offer.MarkExpired(hold, entry, now);
        }

        await ExpireStaleHoldsAsync(slot.Id, now, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        if (slot.StartUtc <= now)
        {
            return 0;
        }

        var free = slot.SeatsLeft(await OfferedSlots.ReservedAsync(db, slot.Id, now, cancellationToken));
        var queue = await db.WaitlistEntries
            .Where(entry => entry.SlotId == slot.Id && entry.Status == WaitlistEntryStatus.Waiting)
            .OrderBy(entry => entry.JoinedAtUtc)
            .ThenBy(entry => entry.Id)
            .ToListAsync(cancellationToken);
        var made = 0;
        foreach (var entry in queue)
        {
            if (entry.PartySize > free)
            {
                break;
            }

            var quote = await db.QuoteSnapshots.AsNoTracking().SingleAsync(item => item.Id == entry.QuoteId, cancellationToken);
            var offerId = Guid.CreateVersion7();
            var hold = Hold.PlaceForOffer(Guid.CreateVersion7(), offerId, slot, quote, WaitlistOffer.OfferFor, now);
            var offer = WaitlistOffer.Make(offerId, entry, hold);
            db.Holds.Add(hold);
            db.WaitlistOffers.Add(offer);
            db.OutboxEvents.Add(OutboxEvent.Create(
                Guid.CreateVersion7(),
                OutboxEvent.WaitlistOfferMade,
                "waitlist_offer",
                offer.Id,
                JsonSerializer.Serialize(
                    new
                    {
                        offerId = offer.Id,
                        entryId = entry.Id,
                        guestId = entry.GuestId,
                        slotId = slot.Id,
                        slotStartUtc = slot.StartUtc,
                        quantity = hold.Quantity,
                        expiresAtUtc = offer.ExpiresAtUtc,
                    },
                    PayloadJson),
                offer.CreatedAtUtc));
            free -= entry.PartySize;
            made++;
        }

        if (made > 0 || overdue.Count > 0)
        {
            slot.RecordChange();
        }

        await db.SaveChangesAsync(cancellationToken);
        return made;
    }

    private async Task<WaitlistJoinOutcome?> FindWaitlistReplayAsync(Guid guestId, string key, Guid quoteId, CancellationToken cancellationToken)
    {
        var existing = await db.WaitlistEntries.AsNoTracking()
            .SingleOrDefaultAsync(entry => entry.GuestId == guestId && entry.IdempotencyKey == key, cancellationToken);
        if (existing is null)
        {
            return null;
        }

        return existing.QuoteId == quoteId
            ? new WaitlistJoinOutcome(existing, Replayed: true)
            : throw new DomainException("idempotency_key_reused", "This Idempotency-Key was already used for a different quote.");
    }

    private async Task<WaitlistOffer> LockOfferAsync(Guid offerId, CancellationToken cancellationToken)
    {
        if (!db.Database.IsRelational())
        {
            return await db.WaitlistOffers.SingleAsync(offer => offer.Id == offerId, cancellationToken);
        }

        var locked = await db.WaitlistOffers
            .FromSql($"SELECT * FROM waitlist_offers WHERE id = {offerId} FOR UPDATE")
            .ToListAsync(cancellationToken);
        return locked.Single();
    }
}
