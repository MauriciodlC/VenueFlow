# Changelog

All notable changes to VenueFlow. Versions follow [Semantic Versioning](https://semver.org/);
the HTTP contract is versioned separately (see [docs/release/api-freeze.md](docs/release/api-freeze.md)).

## [Unreleased]

### Operations

- `GET /api/admin/operations/status` (admins only): counts of active and
  stranded holds, waitlist offers, pending/due/retrying/parked outbox events, and
  alerts `stranded_holds`, `overdue_waitlist_offers`, `outbox_backlog`,
  `outbox_parked` with thresholds in the `Monitoring` settings. Additive to the
  v1 contract.
- Meter `VenueFlow`: confirmation duration by outcome, operations pass duration,
  expired holds, waitlist offers and outbox deliveries by result.
- `scripts/staging_smoke.py` reads the operations status as the demo admin
  (`--require-ops-ok`, `--admin`).
- [docs/ops/monitoring.md](docs/ops/monitoring.md): alerts, actions, settings and metrics.

## [1.0.0-rc.1] - 2026-12-14

First release candidate. The v1 HTTP contract is frozen; what is still missing
before `1.0.0` is listed in [docs/release/acceptance-checklist.md](docs/release/acceptance-checklist.md).

### API contract

- v1 frozen in `docs/release/openapi-v1.json`; additive changes only from here on.
- `/api/info` now reports `apiContract` (`"v1"`) and the full release version
  including any pre-release suffix (it used to drop it).

### Hosts and inventory

- Host accounts, venue drafts with review/publication, and owner-scoped host routes.
- Room schedules: weekly opening rules, closures and capacity limits, expanded into
  slots in the venue's IANA time zone (clock changes skip or resolve slots instead
  of shifting them).
- Host pricing (hourly rules, fees, demo tax) and a bookings board with check-in.

### Guests and booking

- Search by city, date and party size; venue pages with available slots.
- Server-side quotes kept as 15-minute snapshots.
- Holds (10 minutes) and idempotent confirmation under a slot row lock; booking
  history and confirmation codes.
- Cancellation with windowed refunds (simulated ledger, never settled).
- Waitlists for sold-out slots with expiring offers backed by real holds.

### AI features

- Search intent parser: a sentence becomes editable filters only; the model never
  states availability, ids or prices (mock provider by default).
- Policy assistant: answers only from the venue's own current policies, with
  checked citations, or says it can't answer.

### Operations and security

- Hold-expiry sweep, waitlist sweep and outbox relay with retries (`ops-once`, worker).
- Staging configuration checks, container images, Terraform for staging and a smoke script.
- Deny-by-default authorization with a route matrix kept equal to the code; sessions
  re-checked against the account on every request.
- Input scan over every route and 50-guest booking attack tests; development error
  pages no longer echo exception details or input; `nosniff` on every response.

### Known gaps

See the `Partial` and `Not yet` rows of the acceptance checklist: no payment step,
no measured checkout latency, no screenshots/video, staging never applied to a real
account, no restore rehearsal.
