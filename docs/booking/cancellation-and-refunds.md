# Cancellation and the demo refund ledger

A guest can cancel a confirmed booking until its slot starts. The refund is worked out on the server from the booking's stored total and the cancellation policy; the client never sends an amount. VenueFlow takes no card details, so a refund is only an entry in a sandbox ledger.

## Policy `standard-v1`

Every venue uses this policy for now (hosts cannot choose their own yet).

| Window | Cancel at least … before the start | Refund | Fee kept |
|---|---|---|---|
| `full_refund` | 7 days | 100 % | 0 |
| `half_refund` | 48 hours | 50 % | the rest |
| `no_refund` | anything before the start | 0 | the whole total |

- Notice is the exact time between the cancellation and the slot's start, measured on UTC instants. A clock change at the venue does not move a window edge.
- A window's minimum notice is inclusive: exactly 7 days before the start still gets the full refund.
- From the slot's start onwards the booking cannot be cancelled (`409 booking_already_started`).
- The refund is `total × basis points / 10 000`, rounded **half up** to a whole minor unit (the same rule as quotes, see `docs/pricing/pricing-assumptions.md`). The fee is `total − refund`, so the two always add up to the total. Example: a 10.01 EUR booking cancelled in the `half_refund` window refunds 5.01 EUR and keeps 5.00 EUR.

## Statuses

Cancelling moves `confirmed → cancelled`. When the refund is more than zero the booking moves on to `refund_pending` in the same transaction and a `RefundDue` ledger entry is written; the sandbox will later settle it (`refund_pending → refunded`, `RefundSettled` entry). A `no_refund` cancellation stays `cancelled`. Cancelled, refund-pending and refunded bookings no longer hold seats, so the seats are back on sale as soon as the cancellation commits.

## API (guest only; other guests' bookings are 404)

| Method | Path | Result |
|---|---|---|
| `GET` | `/api/bookings/{id}/cancellation-preview` | `cancellable`, `refusalCode`, the `terms` cancelling now would give, and every window with its `cancelByUtc` |
| `POST` | `/api/bookings/{id}/cancel` | `201` with the cancellation; repeating it returns the same cancellation with `200` and `Idempotent-Replayed: true` |
| `GET` | `/api/bookings/{id}/cancellation` | The stored cancellation, or `404 cancellation_not_found` |
| `GET` | `/api/bookings/{id}/history` | Every audited status change, oldest first |

The cancel body is optional. Send `{"expectedRefundMinor": <refundMinor from the preview>}` so that a window closing between the preview and the click is reported as `409 cancellation_terms_changed` instead of silently refunding less. Other refusals: `409 booking_already_started`, `409 booking_not_cancellable` (checked in, completed, no-show).

## Transaction and storage

`BookingCoordinator.CancelAsync` locks the slot row, then the booking row (the same slot-first order as holds and confirmations), re-checks whether the booking was already cancelled, evaluates the policy at the server's clock and writes, in one transaction:

| Table | Row |
|---|---|
| `booking_cancellations` | One per booking (`ux_booking_cancellations_booking_id`): policy version, window, notice in minutes, basis points, total, refund, fee (`CHECK refund + fee = total`) |
| `booking_status_changes` | One per booking version (`ux_booking_status_changes_booking_id_version`): from/to status, actor, reason code. Confirmations write version 1; older bookings were backfilled by the migration |
| `refund_ledger_entries` | `RefundDue` when the refund is above zero; at most one entry of each kind per booking (`ux_refund_ledger_entries_booking_id_kind`), amounts above zero |
| `outbox_events` | `booking.cancelled` with ids and amounts only |

The three new tables are append-only: a trigger refuses `UPDATE` and `DELETE`. Concurrent cancels of one booking wait on the row lock; the first one writes, the others return its cancellation (covered by `BookingConcurrencyTests` against PostgreSQL with 50 simultaneous requests).
