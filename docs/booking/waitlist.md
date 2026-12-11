# Waitlist and offers

A guest whose party no longer fits in a slot can join its waitlist. When seats
come free, the next people in line get **offers**: each offer holds real seats
with a hold, so the seats can't be sold to anyone else while the offer is open.

## Rules

| Rule | How it is enforced |
|---|---|
| Only a party that no longer fits can join; otherwise the guest should hold the seats | `409 seats_available`, checked under the slot lock |
| One live entry (waiting or offered) per guest and slot | Partial unique index `ux_waitlist_entries_live_slot_id_guest_id` → `409 waitlist_already_joined` |
| A retried join with the same `Idempotency-Key` returns the first entry | Unique `(guest_id, idempotency_key)`; another quote with the key → `409 idempotency_key_reused` |
| First come, first served | Queue ordered by `joined_at_utc`, then id |
| A large party at the front is not overtaken | The queue walk stops at the first party that doesn't fit the free seats |
| An offer holds the whole party's seats for 30 minutes, never past the slot start | A `holds` row with key `waitlist-offer:<offer id>`; the offer expires at the same instant |
| One pending offer per entry, one offer per hold | Unique indexes `ux_waitlist_offers_pending_entry_id`, `ux_waitlist_offers_hold_id` |
| The offer keeps the price the guest was quoted when joining | The booking is made from the entry's quote, even if that quote has expired |
| An offer's hold can only be confirmed through the offer | `POST /api/bookings/confirm` → `409 hold_is_waitlist_offer` |
| No offers once the slot has started | Promotion does nothing for started slots |

## When offers are made

Every change runs in one transaction that locks the slot row first, like holds
and bookings, so the seat count and the queue change together.

- **Cancellation:** the cancelled booking's seats go to the queue in the same
  transaction, before any other guest can hold them.
- **Decline:** the offer's hold is released and the next entry is offered at once.
- **Expiry:** an unanswered offer (or an ordinary hold that ran out) frees seats
  with no request to act on it. The operations worker's waitlist sweep settles
  every upcoming slot with an overdue offer or someone waiting: overdue offers
  become `expired` (their entries `lapsed`, their holds `expired`), then free
  seats are offered. Until the sweep runs, an expired offer already reads as
  expired and its seats already count as free.

Each offer writes `waitlist.offer_made` to the outbox (offer, entry, guest,
slot, quantity, expiry) for the notification sender.

## Statuses

| Entry | Meaning |
|---|---|
| `waiting` | In the queue; `position` 1 is the front |
| `offered` | Has a pending offer |
| `booked` | Accepted the offer |
| `declined` | Declined the offer |
| `lapsed` | Did not answer in time |

| Offer | Meaning |
|---|---|
| `pending` | Seats held until `expiresAtUtc` |
| `accepted` | Became a booking (`bookingId`) |
| `declined` | Turned down; the hold shows as `released` |
| `expired` | Not answered in time |

## API

| Method | Path | Notes |
|---|---|---|
| `POST` | `/api/waitlist` | `{ quoteId }` + `Idempotency-Key`; 201, replay 200 with `Idempotent-Replayed: true` |
| `GET` | `/api/waitlist` | The guest's entries, newest first |
| `GET` | `/api/waitlist/{entryId}` | Entry with `position` and latest `offer` |
| `POST` | `/api/waitlist-offers/{offerId}/accept` | `Idempotency-Key`; returns the booking (201, replay 200); `409 waitlist_offer_expired` / `waitlist_offer_declined` / `waitlist_offer_accepted` |
| `POST` | `/api/waitlist-offers/{offerId}/decline` | Returns the entry; repeating it answers 200 with `Idempotent-Replayed: true` |

Other guests' entries and offers answer `404 waitlist_entry_not_found` /
`waitlist_offer_not_found`.
