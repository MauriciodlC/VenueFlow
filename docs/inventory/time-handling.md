# Time handling: local schedules, UTC slots

Venues are booked by people standing in the venue's city, so schedules are written in the venue's **local wall-clock time** and stored with the venue's **IANA timezone** (`Europe/Madrid`, `America/Bogota`, never a fixed offset like `+01:00`). Instants that must be compared or ordered (slot starts and ends, later holds and bookings) are stored in **UTC**.

| Data | Stored as | Example |
|---|---|---|
| Venue timezone | IANA id | `Europe/Madrid` |
| Weekly opening rule | weekday + local `HH:mm` start/end + slot minutes | `sunday 00:00–05:00, 60` |
| Closure / capacity limit | local date, optional local `HH:mm` window | `2026-12-24 14:00–18:00, capacity 10` |
| Slot | local date/start/end **and** `start_utc`/`end_utc` + UTC offset | `2026-03-29 03:00–04:00`, `01:00Z–02:00Z`, `+02:00` |

The API never uses the server's timezone, and the Vue calendar never uses the browser's: it shows the venue-local fields the API returns, groups slots by their venue-local date, and computes "today" and clock changes with the venue's zone (`apps/web/src/inventory/calendar.ts`). A host in Bogota editing a Madrid venue sees Madrid times.

## Recurrence policy

`ScheduleExpander` (`services/api/src/VenueFlow.Domain/Inventory/ScheduleExpander.cs`) turns rules into slots for a range of local dates (at most 62 days per request):

1. Each rule produces back-to-back slots from its start; a remainder shorter than one slot is not offered. A window never crosses midnight; a late opening is two rules.
2. **Spring forward:** a start time that does not exist is skipped with reason `nonexistent_local_time`. Slots are not moved to the next valid time, so a host never sells a time they did not publish.
3. **Fall back:** a start time that happens twice means its **first occurrence** (the earlier instant). The second pass of the repeated hour is not sold.
4. A slot keeps one UTC offset from start to end, so it lasts exactly its length. A slot the change would cut through is skipped (`dst_transition_within_slot`); ending exactly at the change is fine.
5. A **closure** removes every slot it overlaps (`closed`). A **capacity limit** lowers the seats of every slot it overlaps; the lowest limit wins, and a closure beats a limit.

Because every slot sits inside one offset period, slots that do not overlap on the wall clock never overlap in UTC either.

## Sample calendars

A room open Sundays 00:00–05:00 in hour slots, in `Europe/Madrid`:

**Sunday 29 March 2026** (clocks go forward at 02:00, UTC+01:00 → UTC+02:00)

| Local | Offset | UTC | Offered |
|---|---|---|---|
| 00:00–01:00 | +01:00 | 23:00Z (Sat)–00:00Z | yes |
| 01:00–02:00 | +01:00 | 00:00Z–01:00Z | yes, ends exactly at the change |
| 02:00–03:00 | — | — | no: `nonexistent_local_time` |
| 03:00–04:00 | +02:00 | 01:00Z–02:00Z | yes |
| 04:00–05:00 | +02:00 | 02:00Z–03:00Z | yes |

**Sunday 25 October 2026** (clocks go back at 03:00, UTC+02:00 → UTC+01:00)

| Local | Offset | UTC | Offered |
|---|---|---|---|
| 00:00–01:00 | +02:00 | 22:00Z (Sat)–23:00Z | yes |
| 01:00–02:00 | +02:00 | 23:00Z–00:00Z | yes |
| 02:00–03:00 | +02:00 | 00:00Z–01:00Z | yes, first occurrence |
| 02:00–03:00 (again) | +01:00 | 01:00Z–02:00Z | no: the repeat is not sold |
| 03:00–04:00 | +01:00 | 02:00Z–03:00Z | yes |
| 04:00–05:00 | +01:00 | 03:00Z–04:00Z | yes |

**Harbor Loft, `America/Bogota`** (demo seed, Main Loft Mon–Sat 08:00–20:00 in 2-hour slots): always UTC−05:00. On Sunday 1 November 2026, when New York falls back, nothing changes in Bogota; Saturday 31 October starts at 08:00 local = 13:00Z.

## In the host calendar

`/host/venues/{id}/calendar` (linked from the host workspace and the venue page) shows one room for one Monday–Sunday week:

- a note naming the venue's timezone and its offset that week;
- a notice on a clock-change day ("Clocks go forward on Sun 29 Mar (UTC+01:00 → UTC+02:00)…"), and the UTC offset next to each slot on that day;
- skipped slots in grey with the reason, so a host can see why 02:00 is missing;
- closures and capacity limits on their dates, plus a form to add one (date, whole day or a local window, seats on sale) and a button to remove each. Every change replaces the room's schedule with `If-Match`; if someone else saved first, the page says so and offers to reload.

Tests: `ScheduleExpanderTests` (domain, Madrid/New York/Kolkata/Bogota), `RoomScheduleEndpointTests` (API, both Madrid changes and the Bogota fixed offset), `apps/web/src/inventory/__tests__/calendar.spec.ts` and `RoomCalendarView.spec.ts` (Vitest), `apps/web/e2e/host-calendar.spec.ts` (Playwright on the running stack).
