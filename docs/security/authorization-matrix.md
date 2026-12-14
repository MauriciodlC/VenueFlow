# Authorization matrix

Who may call each API route, and which records a caller can reach once the
role check has passed. `AuthorizationAuditTests` keeps the route table below
equal to the endpoints the API actually maps (method, route, access), and
calls every route as each of the five callers to check the answers.

## Roles and callers

| Caller | How it is identified |
|---|---|
| signed out | no session cookie, or one the API no longer accepts |
| guest | session of a `Guest` account — the only role that quotes, holds, books and joins waitlists |
| host | session of a `Host` account — manages its own venues |
| admin | session of an `Admin` account — reads the operations status ([monitoring](../ops/monitoring.md)) |
| staff | sessions exist, but no route is reserved for them yet; they reach only `public` and `signed-in` routes |

Access values in the table:

- `public` — anyone, also signed out (`AllowAnonymous()`).
- `signed-in` — any account.
- `guest` / `host` / `admin` — that role only (policies in `Auth/AuthPolicies.cs`).

## Rules

1. **Deny by default.** The authorization fallback policy requires a signed-in
   user, so a route added without its own declaration is never public by
   accident, and an unknown path answers 401 to a signed-out caller (404 once
   signed in). The audit also fails when a route relies on the fallback: every
   route must state its access.
2. **Middleware refusals carry no code.** A caller with the wrong role gets
   401 (signed out) or 403 (signed in) from the authorization middleware before
   the endpoint runs. A 401/403 with a problem `code` (for example
   `invalid_credentials` from sign-in) comes from the endpoint itself.
3. **Ownership answers 404, never 403.** Records of another account are
   reported exactly like ids that do not exist, so ids cannot be probed. The
   owner is always the session's account id; ids in bodies or query strings
   never choose the owner.
4. **Sessions are re-checked on every request.** The cookie records the
   account id and the role it was issued for. Each request reads the account
   back (one primary-key lookup); if the account is gone or now has another
   role, the cookie is cleared and the request continues signed out (401 on
   protected routes). Before this check a removed account kept its access for
   up to 8 hours (sliding expiry), and a changed role kept the old one.

## Routes

<!-- routes:start -->
| Method | Route | Access | Records reachable |
|---|---|---|---|
| GET | `/api/admin/operations/status` | admin | counts only, no records |
| POST | `/api/auth/login` | public | — |
| POST | `/api/auth/logout` | public | — |
| GET | `/api/auth/me` | signed-in | the session's own account |
| GET | `/api/bookings` | guest | only the caller's bookings |
| POST | `/api/bookings/confirm` | guest | hold of the caller, else 404 |
| GET | `/api/bookings/{bookingId}` | guest | booking of the caller, else 404 `booking_not_found` |
| POST | `/api/bookings/{bookingId}/cancel` | guest | booking of the caller, else 404 `booking_not_found` |
| GET | `/api/bookings/{bookingId}/cancellation` | guest | booking of the caller, else 404 `booking_not_found` |
| GET | `/api/bookings/{bookingId}/cancellation-preview` | guest | booking of the caller, else 404 `booking_not_found` |
| GET | `/api/bookings/{bookingId}/history` | guest | booking of the caller, else 404 `booking_not_found` |
| POST | `/api/holds` | guest | quote of the caller, else 404 |
| GET | `/api/holds/{holdId}` | guest | hold of the caller, else 404 |
| POST | `/api/host/bookings/{bookingId}/check-in` | host | booking at a venue the caller owns, else 404 |
| GET | `/api/host/venues` | host | lists/creates only the caller's venues |
| POST | `/api/host/venues` | host | lists/creates only the caller's venues |
| GET | `/api/host/venues/{id}` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| PUT | `/api/host/venues/{id}` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{id}/preview` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| POST | `/api/host/venues/{id}/submit` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/bookings` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/policies` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/policies/{kind}` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| PUT | `/api/host/venues/{venueId}/policies/{kind}` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/policies/{kind}/versions` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/policies/{kind}/versions/{version}` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/pricing` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| PUT | `/api/host/venues/{venueId}/pricing` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/rooms` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/rooms/{roomId}/schedule` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| PUT | `/api/host/venues/{venueId}/rooms/{roomId}/schedule` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/host/venues/{venueId}/rooms/{roomId}/slots` | host | venue owned by the caller, else 404 `venue_not_found` (rooms: room of that venue, else 404 `room_not_found`) |
| GET | `/api/info` | public | — |
| POST | `/api/quotes` | guest | saved for the caller |
| POST | `/api/quotes/preview` | public | — |
| GET | `/api/quotes/{quoteId}` | guest | quote of the caller, else 404 `quote_not_found` |
| POST | `/api/search/parse-intent` | public | — |
| GET | `/api/venues` | public | — |
| GET | `/api/venues/cities` | public | — |
| GET | `/api/venues/{venueId}` | public | published venues only, else 404 |
| GET | `/api/venues/{venueId}/availability` | public | published venues only, else 404 |
| GET | `/api/venues/{venueId}/policies` | public | published venues only, else 404 |
| POST | `/api/venues/{venueId}/policy-questions` | public | published venues only, else 404 |
| GET | `/api/waitlist` | guest | only the caller's entries; joins from the caller's quote |
| POST | `/api/waitlist` | guest | only the caller's entries; joins from the caller's quote |
| POST | `/api/waitlist-offers/{offerId}/accept` | guest | offer on the caller's entry, else 404 |
| POST | `/api/waitlist-offers/{offerId}/decline` | guest | offer on the caller's entry, else 404 |
| GET | `/api/waitlist/{entryId}` | guest | entry of the caller, else 404 |
| ANY | `/health/live` | public | any HTTP method |
| ANY | `/health/ready` | public | any HTTP method |
| GET | `/openapi/{documentName}.json` | public | Development only |
<!-- routes:end -->

## What the audit checks

`services/api/tests/VenueFlow.Tests/Api/AuthorizationAuditTests.cs`:

- every mapped route declares `public`, `signed-in`, `guest`, `host` or `admin`;
- this table equals the mapped routes;
- each route (route values filled with unknown ids, an empty JSON body) is
  called signed out and as guest, host, staff and admin: callers outside the
  declared access get a code-less 401/403, callers inside it never do;
- a second guest gets 404 for the first guest's quote, hold, booking,
  cancellation preview, cancellation, history and cancel, cannot see the
  booking in their list, and the booking stays confirmed; another host gets
  404 for the venue, its bookings board, pricing, rooms, policies and check-in;
- a session ends when its account is removed or its role changes.

Waitlist entries and offers of another guest are covered in
`WaitlistEndpointTests`; cross-host venue edits in
`VenueAccessAndTransitionTests`, `RoomScheduleEndpointTests`,
`HostPricingEndpointTests` and `PolicyEndpointTests`.

Hostile input on every route and a 50-client attack on one slot are covered in
[input-and-attack-tests.md](input-and-attack-tests.md).
