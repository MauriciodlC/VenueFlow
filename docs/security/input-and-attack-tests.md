# Input scan and booking attack tests

Two suites complement the [authorization audit](authorization-matrix.md).

## OWASP-style input scan

`services/api/tests/VenueFlow.Tests/Api/InputScanTests.cs` reads the mapped
routes from the same route inventory as the audit, so a new route is scanned
without editing the test. Each route is called by a caller it admits (anyone,
the demo guest or the demo host), with route values that reach seeded records
(Riverside Studio, the Quiet Room, `house_rules`) so validation, not the
not-found check, is what answers.

| Attack class | Sent values |
|---|---|
| SQL injection | `' OR '1'='1' --`, `1; DROP TABLE bookings; --`, `" UNION SELECT …` |
| Script / markup | `<script>alert(1)</script>`, `"><img src=x onerror=…>`, `javascript:alert(1)` |
| Path traversal | `../../../../etc/passwd`, `..\..\windows\win.ini` |
| Header splitting | `line\r\nSet-Cookie: injected=1` |
| Template / lookup injection | `{{7*7}}${7*7}<%= 7*7 %>`, `${jndi:ldap://…}`, `%s%s%s%n%x` |
| Hidden characters | NUL, right-to-left override, byte-order mark |
| Out of range | `-99999999999999999999`, `NaN`, a 20,000-character string |

They go into every path segment, a query string with the usual filter names,
every JSON field a route body reads (plus nested `rooms` and schedule
`rules`), the `Idempotency-Key` and `If-Match` headers. Separately, every
POST/PUT gets malformed bodies: truncated JSON, arrays, `null`, 5,000 levels
of nesting, duplicate keys, comments, a 1.1 MB field, `text/plain`, form and
XML (with an external entity).

Every answer must:

- be below 500;
- be JSON or problem JSON when it has a body (exception: the
  Development-only OpenAPI route's plain-text 404);
- carry `X-Content-Type-Options: nosniff`;
- contain no unescaped markup, no exception type, stack trace or `exception`
  member;
- set no cookie the request asked for.

Afterwards the seed is unchanged: Riverside still belongs to its host, no
venue is named after a sent value, no account was created and nothing was
booked. Injected sign-in values never sign anyone in.

What the scan found and fixed:

- In Development, a body or query value that couldn't be bound threw, and the
  developer exception page answered with the exception, its stack trace and
  the parser's message, which quotes the input. Minimal APIs now never throw
  for bad requests (`RouteHandlerOptions.ThrowOnBadRequest = false`): the
  answer is a plain 400 problem in every environment.
- `time_zone_invalid`, `currency_unsupported` and `currency_mismatch` quoted
  the caller's value back in `detail`. They now name only allowed values.
- Responses had no `X-Content-Type-Options`; every response now sends
  `nosniff`.

## Fifty-client booking attack

`services/api/tests/VenueFlow.Tests/Concurrency/BookingAttackTests.cs` runs
against real PostgreSQL (set `VENUEFLOW_TEST_POSTGRES`, as for the other
concurrency tests). Fifty signed-in guests with parties of 1–3 attack the
8-seat Quiet Room slot in three bursts, each released at the same moment:

1. Everyone holds. Winners' seats add up to at most 8; everyone else gets
   `409 inventory_unavailable`.
2. Each winner confirms while three other guests confirm the same hold with
   the owner's idempotency key, replay the owner's hold key on their own quote,
   and read the hold; the losers join the waitlist. Owners get `201`;
   attackers get `404` (or `409 inventory_unavailable` for the key replay,
   which never returns the owner's hold), and no attacker response contains
   another guest's hold id or confirmation code.
3. Each owner cancels while attackers cancel, read and preview the same
   booking: owners `201`, attackers `404 booking_not_found`.

The database then holds one booking per owner on that owner's hold, all
cancelled with a refund pending; every hold (including waitlist offers) belongs
to the guest who saved its quote; live bookings plus active holds never exceed
the slot's capacity.
