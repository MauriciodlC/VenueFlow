# Cancellation, refunds and check-in

This page is the policy a guest and a host can rely on: when a booking can be cancelled and what comes back, when guests can be checked in, and what the demo does **not** do (it is a sandbox: no money moves).

A guest can cancel a confirmed booking until its slot starts. The refund is worked out on the server from the booking's stored total and the cancellation policy; the client never sends an amount. VenueFlow takes no card details, so a refund is only an entry in a sandbox ledger.

## Policy `standard-v1`

Every venue uses this policy for now (hosts cannot choose their own yet).

| Window | Cancel at least … before the start | Refund | Fee kept |
|---|---|---|---|
| `full_refund` | 7 days | 100 % | 0 |
| `half_refund` | 48 hours | 50 % | the rest |
| `no_refund` | anything before the start | 0 % | the whole total |

- Notice is the exact time between the cancellation and the slot's start, measured on UTC instants. A clock change at the venue does not move a window edge.
- A window's minimum notice is inclusive: exactly 7 days before the start still gets the full refund.
- From the slot's start onwards the booking cannot be cancelled (`409 booking_already_started`).
- The refund is `total × basis points / 10 000`, rounded **half up** to a whole minor unit (the same rule as quotes, see `docs/pricing/pricing-assumptions.md`). The fee is `total − refund`, so the two always add up to the total.
- The booking's stored total (the quote it was confirmed with) is what gets split. A later price change at the venue never changes a refund.

### Worked examples

Each row is recomputed by `CancellationDocTests` with `CancellationPolicy.Standard`, so the table cannot drift from the code.

| Total | Cancelled this long before the start | Window | Refund | Fee kept |
|---|---|---|---|---|
| 100.00 EUR | 10 d | `full_refund` | 100.00 EUR | 0.00 EUR |
| 100.00 EUR | 7 d | `full_refund` | 100.00 EUR | 0.00 EUR |
| 100.00 EUR | 6 d 23 h 59 min | `half_refund` | 50.00 EUR | 50.00 EUR |
| 10.01 EUR | 48 h | `half_refund` | 5.01 EUR | 5.00 EUR |
| 10.01 EUR | 47 h 59 min | `no_refund` | 0.00 EUR | 10.01 EUR |
| 1,001 JPY | 3 d | `half_refund` | 501 JPY | 500 JPY |
| 0.01 MXN | 2 d | `half_refund` | 0.01 MXN | 0.00 MXN |
| 125,000.00 COP | 1 min | `no_refund` | 0.00 COP | 125,000.00 COP |

Half a minor unit always goes to the guest (10.01 EUR → 5.01 EUR back; a 0.01 MXN booking is refunded in full in the half window).

### Clock changes

Windows are measured in elapsed time, not on the venue's wall clock. A slot at 12:00 in Madrid on Sunday 28 March 2027 (the day clocks go forward) starts at 10:00 UTC. Cancelling at 12:00 Madrid time on Friday 26 March (11:00 UTC) looks like "48 hours before" on the wall clock, but only 47 hours have to pass, so it falls in `no_refund`. The preview's `cancelByUtc` for each window is the exact last instant, and the web client shows it on the venue's clock, so the guest sees the real deadline (Friday 26 March, 11:00 Madrid time) before deciding.

## Statuses

The allowed moves come from `BookingLifecycle` (`docs/domain/capacity-invariants.md` has the full diagram). The cancellation, refund and check-in moves that exist today:

| From | To | Who | Audit reason |
|---|---|---|---|
| `confirmed` | `cancelled` | the guest | `guest_cancelled` |
| `cancelled` | `refund_pending` | the same request, when a refund is owed | `refund_requested` |
| `refund_pending` | `refunded` | the refund sandbox (not built, see below) | — |
| `confirmed` | `checked_in` | the venue's host | `host_checked_in` |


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

## Check-in

The venue's host marks a party as arrived from the board at `/host/venues/{id}/bookings`.

- Only a `confirmed` booking can be checked in. Cancelled (including refund pending or refunded), completed and no-show bookings answer `409 booking_not_checkable`.
- Check-in opens **30 minutes** before the slot starts (`Booking.CheckInOpensBefore`) and stays open until the slot ends; the end is exclusive. Earlier is `409 check_in_not_open`, from the end onwards `409 check_in_closed`. Both edges are UTC instants, like the refund windows.
- A booking is checked in once. Pressing the button again (or from a second device) returns the first check-in with `200` and `Idempotent-Replayed: true`; the audit trail and the `booking.checked_in` outbox event are written only once. Concurrent check-ins wait on the booking row lock (20 at once on PostgreSQL → one check-in).
- After check-in the booking can no longer be cancelled (`409 booking_not_cancellable`), so a guest can't take a refund for a visit that already began.
- Checking in does not change the seats: a checked-in booking keeps its seats exactly like a confirmed one.

### Host board (host only; another host's venue or booking is 404)

| Method | Path | Result |
|---|---|---|
| `GET` | `/api/host/venues/{venueId}/bookings?from=YYYY-MM-DD&days=N` | Reservations for venue-local dates `from` … `from + days − 1` (default: today at the venue, 7 days; `days` 1–31, else `422 days_out_of_range`). Times on the venue's clock with the UTC offset, summary counts, `canCheckIn` and `checkInRefusal` per row. Guests appear by display name only — no email address |
| `POST` | `/api/host/bookings/{bookingId}/check-in` | `201` with the check-in; repeats `200` + `Idempotent-Replayed: true` |

The board's `canCheckIn` is computed with the server's clock at the moment of the request; the button can still be refused if the page sat open past the end of the slot, and the board then reloads.

## Sandbox-only limitations

VenueFlow is a demo marketplace. These are deliberate limits, not hidden behaviour:

- **No payment is taken and no money is returned.** No card or bank details are collected anywhere. A "refund" is a `RefundDue` row in `refund_ledger_entries` and the booking's `refund_pending` status; nothing is sent to a bank or payment provider.
- **Refunds are never settled yet.** Nothing writes `RefundSettled` or moves a booking to `refunded`; the sandbox settlement worker that will do it is not built. The guest's cancellation shows the refund as `pending` until then.
- **One fixed policy.** Every venue uses `standard-v1`; hosts cannot pick or edit a policy, and the policy is not stored per venue. A cancellation does store the policy version it was evaluated with, so changing the policy later won't rewrite past cancellations.
- **Hosts cannot cancel.** Only the guest who made a booking can cancel it. A host who must close a booked slot has no resolution workflow yet (closures on the calendar don't touch existing bookings).
- **No automatic completion or no-show.** `checked_in → completed` and `confirmed → no_show` are allowed by the lifecycle but nothing performs them; a booking that was never checked in stays `confirmed` after its slot ends and simply can't be cancelled or checked in any more.
- **Outbox events only reach a log.** `booking.cancelled` and `booking.checked_in` are relayed from `outbox_events` by the background worker (see `holds-and-confirmation.md`), but the only publisher writes a log line, so no email, calendar update or waitlist offer follows a cancellation yet. The freed seats are on sale immediately anyway, because availability is read from bookings, not from events.
- **No late-cancellation retries.** All cancellation work happens in the request's transaction; there is no background worker to retry, so a failed request is retried by the guest (the cancel call is idempotent).
- **Display only for times.** The countdowns and "can cancel" buttons in the web client use the device clock only to hide buttons; the API's clock decides every window.
