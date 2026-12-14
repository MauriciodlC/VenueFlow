# Monitoring

What to watch on a running VenueFlow (staging or the demo) and what to do when
something is wrong. Two sources:

- **`GET /api/admin/operations/status`** (admin session) — what the background
  work has left undone, read from the database.
- **Metrics** on the .NET meter `VenueFlow` — counts and durations recorded by
  the API and the worker process.

Neither carries ids, names, e-mail addresses or amounts: counts, durations and
short codes only.

## Operations status

```bash
curl -s -b cookies.txt https://<origin>/api/admin/operations/status
```

```json
{
  "status": "alert",
  "checkedAtUtc": "2026-12-14T21:29:23.64+00:00",
  "activeHolds": 0,
  "strandedHolds": 0,
  "pendingWaitlistOffers": 0,
  "overdueWaitlistOffers": 0,
  "outboxPending": 2,
  "outboxDue": 1,
  "outboxRetrying": 0,
  "outboxParked": 1,
  "oldestDueOutboxSeconds": 1203,
  "alerts": [
    { "code": "outbox_backlog", "count": 1, "message": "Outbox events due for more than 300 s: …" },
    { "code": "outbox_parked", "count": 1, "message": "Outbox events parked after their last delivery attempt: …" }
  ]
}
```

(Recorded on embedded PostgreSQL 17 with one outbox event 20 minutes overdue and
one parked event.)

- Admins only: signed out → 401, any other role → 403. `Cache-Control: no-store`.
- It answers **200 whenever the database answers**; the alert is in `status`.
  So "no answer / 5xx" means the API or database is down, and `"alert"` means the
  API is fine but the background work is not. `/health/ready` stays the probe for
  the first case.
- Read-only. It never expires a hold or relays an event itself, so polling it
  can't race the worker.
- `staging_smoke.py` signs in as the demo admin after the guest walk and prints
  the alerts; `--require-ops-ok` makes any alert a failure.

### Alerts and what to do

| Code | Raised when | Usual cause | Action |
|---|---|---|---|
| `stranded_holds` | an `active` hold is more than `SweepGraceSeconds` past its expiry | the operations worker is not running | Seats are **not** lost: availability ignores a hold from its expiry instant on. Start the worker (or run `dotnet VenueFlow.Api.dll ops-once`); the next pass marks them `expired`. |
| `overdue_waitlist_offers` | a `pending` waitlist offer is more than `SweepGraceSeconds` past its expiry | same | The next guest in line is waiting for those seats. Start the worker or run `ops-once`; the pass lapses the offers and offers the seats on. |
| `outbox_backlog` | an outbox event has been due for more than `OutboxBacklogSeconds` | the worker is down, or the receiver is slow | Check the worker log for `Operations pass failed with …`. Bookings are already committed; delivery resumes on the next pass and receivers de-duplicate on the event id. |
| `outbox_parked` | an event failed its last allowed attempt (`OutboxMaxAttempts`, default 8) | the receiver refused it every time | Needs a person: read `last_error_code` in `outbox_events`, fix the receiver, then set `failed_at_utc = NULL, next_attempt_at_utc = now()` on that row so the relay tries again. Parked events never retry on their own. |

The counts without an alert are for context: `activeHolds` and
`pendingWaitlistOffers` are live ones, `outboxRetrying` are due-or-waiting events
that already failed at least once.

### Settings

Section `Monitoring` (environment `Monitoring__…`); values outside 10–86,400 s
stop the API at startup.

| Setting | Default | Meaning |
|---|---|---|
| `SweepGraceSeconds` | 120 | How long past expiry a hold or offer may stay unswept. The worker runs every 5 s by default, so 120 s is many missed passes. |
| `OutboxBacklogSeconds` | 300 | How long the oldest due event may wait. The relay's own retry delays (5 s doubling to 10 min) only push `next_attempt_at_utc` forward, so a retrying event is not "due" while it waits. |

## Metrics

Meter `VenueFlow` (`Infrastructure/Operations/VenueFlowMetrics.cs`). The
operations pass records from whichever process runs it — the API with
`Operations:IntervalSeconds` > 0, the `worker` command, or `ops-once`.

| Instrument | Type | Unit | Tags | Alert on |
|---|---|---|---|---|
| `venueflow.bookings.confirm.duration` | histogram | s | `outcome` = `created` / `replayed` / `refused` | P95 of `created` above 0.7 s (release benchmark B1) |
| `venueflow.operations.pass.duration` | histogram | s | `result` = `ok` / `failed` | any `failed` for more than a few minutes; no `ok` at all for 5 minutes (worker gone) |
| `venueflow.holds.expired` | counter | {hold} | — | context only |
| `venueflow.waitlist.offers_made` | counter | {offer} | — | context only |
| `venueflow.outbox.deliveries` | counter | {event} | `result` = `dispatched` / `retrying` / `parked` | any `parked` |

The service does not ship an exporter yet: the instruments are there for
`dotnet-counters monitor --counters VenueFlow -n VenueFlow.Api` on the host, or
for an OpenTelemetry exporter added at deployment. AI spending is limited by the
daily budget and the per-user rate limits in [../ai/search-intent.md](../ai/search-intent.md),
not by a metric.

## Tests

`services/api/tests/VenueFlow.Tests/Api/MonitoringTests.cs`:

- a fresh system is `ok`; a hold left 13 minutes and an unrelayed event raise
  `stranded_holds` and `outbox_backlog`; after a pass both clear, while an
  event that failed its only attempt stays as `outbox_parked`; the answer holds
  no ids or e-mail addresses;
- only admins read it (401 signed out, 403 for guest, host and staff);
- a created, a replayed and a refused confirmation and one pass are recorded
  under their outcome codes, and no other tag keys are used;
- out-of-range thresholds stop the startup.

`AuthorizationAuditTests` probes the route with every caller like all the
others. The same queries were checked against PostgreSQL 17 through a published
build (the example above) and the staging smoke test passed 27 checks through the
local TLS edge on 2026-12-14.
