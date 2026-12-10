# Holds and confirmation

How VenueFlow claims seats without overselling, and how retries stay safe. The rules this design must keep are in [Capacity invariants](../domain/capacity-invariants.md); the numbers below (invariant 1, 5, …) refer to that page.

All of it lives in one class, `BookingCoordinator` (`services/api/src/VenueFlow.Infrastructure/Bookings/`). Search, quotes and the availability read model never write to these tables (invariant 4).

## Tables

| Table | One row per | Key rules |
|---|---|---|
| `inventory_slots` | room + start instant, created the first time someone holds it | unique `(room_id, start_utc)`; `version` bumped by every hold and confirm |
| `holds` | hold request | unique `(guest_id, idempotency_key)`; `status` `Active` / `Confirmed` / `Expired`; `closed_at_utc` set exactly when it is no longer `Active` |
| `bookings` | confirmed hold | unique `hold_id`, unique `(guest_id, idempotency_key)`, unique `confirmation_code`; copies the quote's `currency` and `total_minor` |
| `outbox_events` | domain event | unique `(type, aggregate_id)`; `payload` is `jsonb` with ids and amounts only |

Every foreign key is `ON DELETE RESTRICT`: a slot, quote or guest with holds or bookings cannot disappear.

## Seats in a slot

```
reserved = Σ quantity of holds  WHERE status = 'Active' AND expires_at_utc > now
         + Σ quantity of bookings WHERE status IN (Confirmed, CheckedIn, Completed, NoShow)
```

A hold claims `quantity` = its quote's party size. A booking takes over its hold's seats, so the sum stays the same when a hold is confirmed. Cancelled and refunded bookings give their seats back. The seats on sale (`total_capacity`) come from the room's schedule at the moment of each hold, so a capacity limit the host added later applies to new holds. Holds and bookings already made keep their seats.

Public availability (`GET /api/venues/{id}/availability`) shows `seatsLeft = capacity − reserved` and leaves out slots with fewer seats than the party. That is a display only: a slot shown there can still fail with `409 inventory_unavailable`.

## Placing a hold — `POST /api/holds`

Outside any transaction:

1. Validate the `Idempotency-Key` header (8–128 characters: letters, digits, `. _ : -`).
2. If this guest already used the key, replay that hold (`200`), or answer `409 idempotency_key_reused` if it was for another quote.
3. Load the guest's quote (`404 quote_not_found` for anyone else's); `409 quote_expired` after its 15 minutes.
4. Check that the listing is still published and that the schedule still offers exactly that slot (same start and end). If not, `409 inventory_unavailable`.

Then one transaction:

5. `INSERT … ON CONFLICT (room_id, start_utc) DO NOTHING` creates the slot row if this is the first hold, then `SELECT … FOR UPDATE` locks it. Every writer for the slot queues here.
6. Check the key again. A racing retry may have committed while we waited.
7. Mark this slot's run-out `Active` holds `Expired`. They already stopped counting at their expiry time; this only updates the stored status.
8. Refresh `total_capacity` from the schedule, compute `reserved`, and refuse with `409 inventory_unavailable` if `reserved + party > total_capacity` (invariant 1).
9. Insert the hold with `expires_at_utc = now + 10 min`, capped at the slot's start. Bump the slot's `version` and commit.

## Confirming — `POST /api/bookings/confirm`

Outside any transaction: validate the key, replay a booking already made with it (`200`, or `409 idempotency_key_reused` for another hold), and load the guest's hold (`404 hold_not_found` otherwise) and its quote.

Then one transaction:

1. Lock the hold's slot row, then the hold row (`SELECT … FOR UPDATE`, in that order).
2. Check the key again (racing retry).
3. The hold must be `Active` and not past `expires_at_utc`, judged with the server clock inside the transaction (invariant 5): `409 hold_expired` or `409 hold_already_confirmed`.
4. Insert the booking (status `confirmed`, a random `VF-XXXX-XXXX` code, the quote's currency and total), set the hold to `Confirmed`, and insert a `booking.confirmed` outbox event. Bump the slot's `version` and commit.

The booking, the hold change and the event commit together or not at all. A crash before the commit leaves the hold active and nothing else.

## Lock order (invariant 11)

| Transaction | Locks, in order |
|---|---|
| Place hold | slot row |
| Confirm | slot row → hold row |
| Later (cancel, waitlist offer) | must follow the same order: slots by ascending id, then holds, then bookings |

No transaction takes a hold lock before a slot lock, so the two above cannot deadlock. Nothing slow runs while the locks are held: no model calls and no network calls other than the database. The quote, venue and schedule are all read before the transaction starts.

The `version` bump is a second line of defence. Any code path that changed a slot's claims without taking the row lock would fail EF Core's concurrency check instead of overselling.

## Idempotency rules (invariant 6)

| Request | Key scope | Same key, same target | Same key, different target |
|---|---|---|---|
| `POST /api/holds` | guest | `200`, the first hold (even if it has expired since), header `Idempotent-Replayed: true` | `409 idempotency_key_reused` |
| `POST /api/bookings/confirm` | guest | `200`, the same booking and code, `Idempotent-Replayed: true` | `409 idempotency_key_reused` |

A hold can be confirmed once. A second confirm with a *new* key returns `409 hold_already_confirmed`, and the unique `hold_id` index backs this up. If two requests with the same key slip past the first check at the same moment, the lock serialises them and the second one replays. When the two use different slots, the unique index rejects the second insert, and the coordinator answers with the first request's result.

Clients should create one key per user intent ("hold this quote", "confirm this hold") and reuse it on every retry of that intent, including after a timeout.

## Sequence

```mermaid
sequenceDiagram
    actor G as Guest (browser tab)
    participant W as Vue app
    participant A as API
    participant D as PostgreSQL
    G->>W: Save quote, "Hold seats"
    W->>A: POST /api/holds (Idempotency-Key: hold-…)
    A->>D: BEGIN; upsert slot row; SELECT … FOR UPDATE
    A->>D: count reserved seats, INSERT hold, bump version; COMMIT
    A-->>W: 201 hold (expiresAtUtc, serverNowUtc)
    W->>G: /bookings/review/:holdId with countdown
    G->>W: "Confirm booking"
    W->>A: POST /api/bookings/confirm (Idempotency-Key: confirm-…)
    A->>D: BEGIN; lock slot row → hold row
    A->>D: INSERT booking + outbox event, hold → Confirmed; COMMIT
    A-->>W: 201 booking (confirmationCode)
    W->>G: /bookings/:bookingId
```

## Errors

| Status | Code | When |
|---|---|---|
| 400 | `idempotency_key_required`, `idempotency_key_invalid` | header missing or malformed |
| 401 / 403 | — | signed out / not a guest |
| 404 | `quote_not_found`, `hold_not_found`, `booking_not_found` | missing, or another guest's (the two look the same) |
| 409 | `inventory_unavailable` | not enough seats, listing unpublished, or the slot is no longer offered |
| 409 | `quote_expired`, `hold_expired`, `hold_already_confirmed`, `idempotency_key_reused` | see above |
| 422 | `slot_in_past` | the slot has already started |

## The web client

- **One key per intent and tab.** `apps/web/src/booking/intentKeys.ts` creates the key on the first attempt ("hold this quote", "confirm this hold") and keeps it in `sessionStorage`. A retry after a timeout or a reload sends the same key and gets the first result back. A second tab has its own storage, so its key differs and the API answers `409 hold_already_confirmed`; the review page then links to the booking that exists.
- **The countdown follows the server.** Hold responses carry `serverNowUtc`. `holdClock.ts` measures the gap to the device clock once per response and counts down on server time. At zero the page asks the API again instead of deciding by itself, and confirming after that gets `409 hold_expired` anyway.
- **Screen readers** hear the time left once a minute, then every 15 seconds in the last minute, not every second.
- A network failure on confirm says the booking may not be confirmed yet and that trying again cannot book twice.

## Payment failures (design, not built)

The demo takes no payment. When a payment provider is added, the order stays the same: hold → payment → confirm.

1. Create the payment intent with the hold id as the provider's idempotency key, outside any database transaction, and only while the hold is active. The hold's expiry is not extended for a slow payment.
2. Confirm only after the provider reports success. Confirm runs exactly as above, so a payment that succeeds after the hold ran out ends in `409 hold_expired`, and the payment is refunded automatically (an outbox event drives the refund, never a call made inside the booking transaction).
3. A declined or failed payment changes nothing in the database: the hold stays active until it expires, and the guest may retry with the same intent.
4. If the provider's answer is unknown (timeout), the client retries with the same confirm key; the provider's webhook is the source of truth and is recorded idempotently by payment id.

## Outbox

`booking.confirmed` carries `bookingId`, `confirmationCode`, `guestId`, `holdId`, `quoteId`, `venueId`, `roomId`, `slotStartUtc`, `slotEndUtc`, `quantity`, `currency` and `totalMinor`. It has no email address, name or free text. The unique `(type, aggregate_id)` index means a booking can never have two confirmation events. Consumers should still de-duplicate on the event `id`, because delivery is at least once (below).

## Background work: hold sweep and outbox relay

`OperationsWorker` runs one pass every `Operations:IntervalSeconds` (default 5; `0` turns the timer off) inside the API process. `dotnet run -- ops-once` runs a single pass against the configured database and exits (exit code 1 if an event was parked in that pass). A failing pass (database down) is logged with its exception type and retried on the next tick; it never stops the API.

**Hold sweep.** Each batch (`Operations:HoldBatchSize`, default 200) claims `Active` holds with `expires_at_utc <= now`, earliest first, through the partial index `ix_holds_active_expires_at_utc`, with `SELECT … FOR UPDATE SKIP LOCKED`, marks them `Expired` and commits. It locks hold rows only, never a slot, so it cannot deadlock with confirm (which locks slot → hold): a confirm that holds the hold lock is skipped, and a confirm that comes after the sweep sees `hold_expired`, as it would without the sweep. The sweep changes no availability: a hold stops counting at its expiry instant whatever its stored status (step 7 still tidies a slot's holds lazily).

**Outbox relay.** Each batch (`Operations:OutboxBatchSize`, default 50) claims due events — not dispatched, not failed, `next_attempt_at_utc <= now`, earliest first via `ix_outbox_events_pending` — with `FOR UPDATE SKIP LOCKED`, hands each to the publisher with a timeout (`Operations:PublishTimeoutSeconds`, default 10) and commits the outcomes together:

| Outcome | Stored |
|---|---|
| Published | `dispatched_at_utc`, `attempts + 1`, `last_error_code` cleared |
| Failed, attempts left | `attempts + 1`, `last_error_code` (`publish_timeout`, `publish_failed` or the publisher's own code), `next_attempt_at_utc = now + delay` |
| Failed on the last attempt | `failed_at_utc` (parked; never picked up again) |

The delay doubles from `Operations:OutboxBaseDelaySeconds` (5) up to `Operations:OutboxMaxDelaySeconds` (600): 5, 10, 20, 40, 80, 160, 320 s, so with the default `Operations:OutboxMaxAttempts` (8) an event is parked about 10.5 minutes after its first failure. Only the code is stored and only the exception type is logged; payloads, messages and addresses never reach a log line. Check constraints keep the columns consistent (`dispatched_at_utc` and `failed_at_utc` never both set, a parked event has an error code, no time before `occurred_at_utc`).

Several API instances can run the relay at once: `SKIP LOCKED` gives each batch to one relay only (four relays over 40 events deliver each exactly once in `OperationsConcurrencyTests`). Delivery is still **at least once**: a crash after the publisher accepted an event but before the commit leaves it due, so it is delivered again. The publisher today is `LoggingOutboxPublisher` (one log line per event, type and ids only); notification delivery replaces it behind `IOutboxPublisher`.

Events stored before this migration get `next_attempt_at_utc = occurred_at_utc`, so undelivered ones go out on the first pass.

## Not built yet

- Releasing a hold early. Cancellation and the refund ledger are described in `cancellation-and-refunds.md`.
- Payments (see above).

## Tests on PostgreSQL

`tests/VenueFlow.Tests/Concurrency` runs against a real server when `VENUEFLOW_TEST_POSTGRES` holds a connection string for a role that may create databases (each run migrates a fresh database); without it the tests are skipped. They send 50 requests at once: 50 guests racing for one slot, 50 retries with one key, and 50 confirms of one hold with different keys. CI runs them in the `api-postgres` job.
