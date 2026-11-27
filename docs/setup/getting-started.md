# Getting started

Everything runs locally against synthetic data. Nothing here needs real customer details, cards or API keys.

## Prerequisites

| Tool | Version | Used for |
|---|---|---|
| Docker with the Compose plugin | recent | PostgreSQL 17 (pgvector, btree_gist) and Redis 7.4 |
| .NET SDK | as pinned in `global.json` (9.0) | API, migrations, seed, xUnit tests |
| Node.js + pnpm | Node from `.nvmrc`, pnpm via `corepack enable` | Vue web app |

## One-command setup

```bash
scripts/dev.sh setup
```

This:

1. creates `infra/compose/.env` from `.env.example` with random PostgreSQL and demo-account passwords, if it does not exist yet (the file is git-ignored);
2. starts PostgreSQL and Redis and waits until both are healthy;
3. runs `dotnet run --project services/api/src/VenueFlow.Api -- seed --catalog`, which applies pending EF Core migrations, inserts the demo accounts, venues, room schedules and pricing plus the 30-venue [catalog](#catalog) and exits (without `--catalog` only the two demo venues are seeded).

Running it again is safe: containers that are already up stay up, applied migrations are skipped and existing demo venues are left alone.

Then, in two terminals:

```bash
scripts/dev.sh api   # http://127.0.0.1:5080 — /health/live, /health/ready, /api/info, /openapi/v1.json
scripts/dev.sh web   # http://127.0.0.1:5173 — proxies /api and /health to the API
```

`scripts/dev.sh api` exports `ConnectionStrings__Postgres` and `ConnectionStrings__Redis` from `infra/compose/.env`, so the API always uses the same password as the containers.

To start from scratch, run `scripts/dev.sh reset` (asks before deleting the database volume), then `scripts/dev.sh setup` again.

## Demo data

### Venues

The seed lives in `services/api/src/VenueFlow.Infrastructure/Seeding/DemoVenues.cs`. It builds the venues through the domain factories (`Venue.Create`, `Venue.AddRoom`), so seeded rows obey the same rules as host input: IANA timezone ids only, capacity 1–1000, unique room names per venue.

| Venue | Timezone | Rooms (capacity) |
|---|---|---|
| Riverside Makers Studio | `Europe/Madrid` (observes daylight-saving time) | Workshop Hall (24), Quiet Room (8) |
| Harbor Coworking Loft | `America/Bogota` (UTC−05:00 all year) | Main Loft (40), Meeting Pod (6) |

The two zones are chosen on purpose: one changes offset twice a year and one never does, so schedule and DST work can be demonstrated on real seed rows.

Ids are fixed GUIDs, which makes the seed idempotent and lets tests and demo scripts refer to the same rows. The seeder only inserts venues whose id is missing; it never updates or deletes. When the seed changes, reset the database.

### Room schedules

`DemoSchedules.cs` gives every demo room weekly opening hours in its venue's local time, so the slot listing has data straight after `seed`:

| Room | Opening rules | Exceptions |
|---|---|---|
| Workshop Hall | Mon–Fri 09:00–18:00, 60-minute slots; Sat 10:00–14:00, 120-minute slots | 24 Dec 2026 14:00–18:00 limited to 10 seats; 25 Dec 2026 closed |
| Quiet Room | Mon–Fri 08:00–20:00, 30-minute slots | — |
| Main Loft | Mon–Sat 08:00–20:00, 120-minute slots | 8 Dec 2026 closed |
| Meeting Pod | Mon–Fri 09:00–17:00, 60-minute slots | — |

A demo room without a schedule gets this one on the next `seed`, including databases seeded before schedules existed; a schedule a host has saved is never overwritten.

### Pricing

`DemoPricing.cs` prices every demo slot, so search and quotes work straight after `seed`. Rates are per guest per hour; rules are tried top to bottom and the first one that covers the whole slot wins.

| Venue | Currency | Rules (in order) | Service fee | Demo tax |
|---|---|---|---|---|
| Riverside Makers Studio | EUR | Workshop Hall Mon–Fri 16:00–18:00 €14.50; Workshop Hall Mon–Fri €12.00; Workshop Hall Sat €15.00; Quiet Room €9.50 | 8% + €0.50 | VAT (demo) 21% |
| Harbor Coworking Loft | COP | Main Loft Sat COP 30,000; Main Loft COP 25,000; Meeting Pod COP 45,000 | 5% | IVA (demo) 19% |

Example: Workshop Hall, a weekday 09:00–10:00 slot for 3 guests = €36.00 + €3.38 fee + €8.27 VAT (demo) = €47.65. Every amount is an integer number of minor units, and each line is rounded half up once. The tax lines are demo values, not real tax advice. As with schedules, a demo venue without pricing gets this on the next `seed`; pricing a host has saved is kept. [Pricing assumptions](../pricing/pricing-assumptions.md) lists the rules, more fee examples (also in COP, JPY, USD and MXN) and what the API refuses.

### Catalog

`DemoCatalog.cs` adds 30 synthetic venue variants for search and quote testing (`seed --catalog`; `scripts/dev.sh setup` passes it). They belong to `catalog-host@example.test`, so the demo host's venues are unchanged, and are defined as data, so tests compute the expected search results from the same definitions.

| What varies | Values |
|---|---|
| Cities and zones | Madrid, Lisbon, London (DST in Europe), Bogota and Medellin (UTC−05:00), Mexico City, Tokyo, New York |
| Currencies | EUR, COP, GBP, JPY (no minor digits), MXN, USD |
| Room sizes | 3 to 200 guests, one or two rooms per venue |
| Hours | weekdays 09:00–18:00 (60 min), weekends 10:00–16:00 (120 min), daily 08:00–20:00 (30 min), evenings Mon–Sat 17:00–22:00 (60 min) |
| Pricing | one standard rate, some with a weekend rate; fees with and without a fixed part; a free room (rate 0); one published venue with no prices yet |
| Edge cases | two listings in review and two drafts (never visible to guests), a city typed as `madrid`, a name starting in lower case (`la Fábrica Coworking`) |

With the two demo venues that is 28 published venues in 8 cities. Venue n has the id `5e0a1d7c-3b2f-4a8e-9c62-00nn00000000` and its rooms `…-00nn000000rr`. Like the rest of the seed, venues already present are never changed.

### Accounts

`seed` also creates one account per role from `DemoAccounts.cs`, with fixed ids and `@example.test` addresses that cannot receive mail:

| Email | Role | Notes |
|---|---|---|
| `guest@example.test` | guest | |
| `host@example.test` | host | owns both demo venues |
| `staff@example.test` | staff | |
| `admin@example.test` | admin | |
| `other-host@example.test` | host | owns nothing; used to check one host cannot see another's venues |
| `catalog-host@example.test` | host | owns the 30 catalog venues (only with `seed --catalog`) |

All of them share one password, `DEMO_PASSWORD` in `infra/compose/.env`. `scripts/dev.sh` generates a random one the first time (and appends one to an older `.env` that lacks it); it is passed to the API as `Demo__Password` and only used when an account is created. Passwords are hashed with ASP.NET Core Identity's PBKDF2 hasher; the plain value is never stored or committed. Existing accounts are never changed by the seed, so after changing `DEMO_PASSWORD` run `scripts/dev.sh reset` and `setup` again.

The demo venues are created as drafts, completed, submitted and approved through the domain model, so they start **Published**.

### Upgrading a week-1 database

Migration `HostAccountsAndVenueDrafts` gives every venue an owning host. Week-1 databases only contain the ownerless demo venues, so the migration deletes them; `scripts/dev.sh setup` then recreates them with their owner.

## Signing in

Open http://127.0.0.1:5173/sign-in, pick a demo account (fills in the email) and enter `DEMO_PASSWORD`. The API keeps the session in an HttpOnly, `SameSite=Strict` cookie named `venueflow.session` (8 hours, sliding); the web app never sees the cookie value and asks `GET /api/auth/me` who is signed in.

| Endpoint | Who | What |
|---|---|---|
| `POST /api/auth/login` | anyone | email + password → session cookie; wrong email and wrong password get the same `401 invalid_credentials` |
| `POST /api/auth/logout` | anyone | ends the session |
| `GET /api/auth/me` | signed in | the current user |
| `GET /api/host/venues` | host | the caller's venues, any status |
| `POST /api/host/venues` | host | new draft from a name and IANA timezone → `201` + `ETag` |
| `GET /api/host/venues/{id}` | owner | the draft + `ETag` |
| `PUT /api/host/venues/{id}` | owner | replace details and rooms; needs `If-Match` |
| `GET /api/host/venues/{id}/preview` | owner | the guest view (no street address) + fields still missing |
| `POST /api/host/venues/{id}/submit` | owner | Draft → InReview; needs `If-Match` |
| `GET /api/host/venues/{id}/pricing` | owner | currency, ordered price rules, service fee and demo tax + `ETag` (`"0"` before the first save) |
| `PUT /api/host/venues/{id}/pricing` | owner | replace the whole pricing; needs `If-Match` |
| `GET /api/venues?city=&date=&guests=&page=&pageSize=` | anyone | published venues only, case-insensitive name order, paginated; with `date`, only venues with a bookable, priced slot that day |
| `GET /api/venues/cities` | anyone | cities with a published venue, once each whatever their case |
| `GET /api/venues/{id}` | anyone | a published venue and its rooms (`404` for drafts) |
| `GET /api/venues/{id}/availability?date=&guests=` | anyone | per room, future slots with enough seats and their per-guest hourly rate |
| `POST /api/quotes/preview` | anyone | price breakdown for `venueId`, `roomId`, `startUtc`, `partySize` (optional `currency`: `409 currency_mismatch` if the venue now prices in another one); nothing stored |
| `POST /api/quotes` | guest | the same, saved as an immutable quote snapshot valid for 15 minutes → `201` |
| `GET /api/quotes/{id}` | guest | one of the caller's own quotes (`404` for anyone else's) |
| `POST /api/holds` | guest | hold a saved quote's seats for 10 minutes; body `{ quoteId }`, `Idempotency-Key` header required → `201` (a retry with the same key → `200` + `Idempotent-Replayed: true`); `409 inventory_unavailable` when the seats are gone |
| `GET /api/holds/{id}` | guest | one of the caller's holds: `active` / `confirmed` / `expired`, `expiresAtUtc`, `serverNowUtc`, the quote |
| `POST /api/bookings/confirm` | guest | confirm an active hold; body `{ holdId }`, `Idempotency-Key` header required → `201` with a `VF-XXXX-XXXX` code (same key again → `200`, same booking) |
| `GET /api/bookings/{id}` | guest | one of the caller's bookings and the quote it was confirmed with |

Another host's venue answers `404`, the same as an unknown id. Writes without `If-Match` get `428`; a stale ETag gets `412 revision_mismatch`, so two editors cannot silently overwrite each other. Errors are Problem Details with a stable `code` (e.g. `venue_incomplete`, `venue_not_editable`, `slot_not_offered`, `price_unavailable`). A quote request has no price field: the server prices only slots the room's schedule offers, from the venue's stored rules.

## Tests

```bash
cd services/api && dotnet test VenueFlow.sln          # domain, seed, schema, auth, host-venue, schedule, pricing, discovery, catalog and hold/booking API tests
pnpm install && pnpm test                             # Vue component and unit tests
scripts/dev.sh e2e                                    # Playwright E2E against the running API (needs setup + api)
```

The schema tests (`tests/VenueFlow.Tests/Persistence/SchemaIntegrityTests.cs`) check, without a database, that the EF Core model and the migration snapshot keep the table names, column limits, the unique room-name and email indexes, the capacity, role and status check constraints, the venue → room cascade, the venue → host foreign key and the revision concurrency token. The auth and host-venue API tests run the real endpoints against an EF Core in-memory database holding the demo seed (`tests/VenueFlow.Tests/Api/SeededApiFactory.cs`); database constraints are not enforced there. CI also runs `dotnet ef migrations has-pending-model-changes` so a model change cannot ship without its migration.

`VenueAccessAndTransitionTests` and `VenueStatusTransitionTests` cover the denial paths: another host, non-host roles and signed-out callers on every venue route, room ids from another venue, and every status change the lifecycle does not allow — each one also checks the venue is left unchanged. The Playwright tests in `apps/web/e2e/` drive the real stack in Chromium: create and submit a draft, and try to open or save another host's venue. See [Host onboarding](../hosts/onboarding.md#trying-it-end-to-end) for what they cover; CI runs them in the `e2e` job. `search-quote.spec.ts` pages through the catalog, checks the city, party and date filters against the seed, quotes a yen-priced slot and a free room, saves a quote as the demo guest and opens a listing that is still in review. `CatalogSearchTests` checks the same filters for many more combinations against `DemoCatalog.Definitions`, and `PricingAbuseTests` covers smuggled prices, unpublished venues and currency changes. `host-calendar.spec.ts` checks the host calendar on Madrid's spring-forward and fall-back nights, the Bogota fixed offset, adding and removing closures and capacity limits, and that another host cannot open or save a calendar; see [Time handling](../inventory/time-handling.md).

`HoldAndConfirmEndpointTests` covers holds and confirmations: seats left in search, a second guest refused once the seats are held, expiry releasing seats (with a test clock), same-key retries, malformed keys, one booking and one `booking.confirmed` outbox event per confirmation, the frozen price after a host price change, and other guests' holds and bookings answering `404`. They run on the in-memory database, so they check the rules but not the row locks; see [Holds and confirmation](../booking/holds-and-confirmation.md) for the locking design.

## Manual steps

Running migrations without the seed, e.g. against another database:

```bash
dotnet tool restore
VENUEFLOW_POSTGRES="Host=127.0.0.1;Port=5432;Database=venueflow;Username=venueflow;Password=<password>" \
  dotnet ef database update \
    --project services/api/src/VenueFlow.Infrastructure \
    --startup-project services/api/src/VenueFlow.Api
```

See `infra/compose/README.md` for details on the local services.
