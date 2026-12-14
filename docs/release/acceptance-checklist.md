# Release acceptance checklist

Release: `1.0.0-rc.1` · API contract: `v1` (frozen, see [api-freeze.md](api-freeze.md)) · Reviewed 2026-12-14

This is the list the v1.0.0 tag is judged against: the v1 exit criteria and the
reliability and security scenarios from the project plan. Each row names the
files that prove it. `Partial` and `Not yet` rows say what is missing — they are
the work left before `1.0.0`, not claims.

`Release/ReleaseChecklistTests.cs` keeps this table honest: every evidence path
must exist, a `#Name` suffix must appear in that file, `Met` rows need evidence,
and every other row needs a gap.

Tests under `services/api/tests/VenueFlow.Tests/Concurrency/` run against a real
PostgreSQL only when `VENUEFLOW_TEST_POSTGRES` is set (the CI `api-postgres`
job sets it); without it they are skipped.

<!-- checklist:start -->
| Id | Requirement | Status | Evidence | Gap |
|---|---|---|---|---|
| E1 | Two host venues with overlapping availability | Partial | `services/api/tests/VenueFlow.Tests/Seeding/DemoVenuesTests.cs#Build_returns_the_two_demo_venues_with_their_fixed_ids`, `services/api/tests/VenueFlow.Tests/Seeding/DemoSchedulesTests.cs#Demo_rooms_offer_slots_in_a_normal_week`, `services/api/tests/VenueFlow.Tests/Api/CatalogSearchTests.cs` | Both default demo venues belong to one host; a second host's venues only come with `seed --catalog`, and no test asserts that two hosts offer the same hour. |
| E2 | One limited-capacity workshop | Partial | `services/api/tests/VenueFlow.Tests/Domain/RoomScheduleTests.cs`, `services/api/tests/VenueFlow.Tests/Api/WaitlistEndpointTests.cs#A_sold_out_slot_queues_guests_and_a_cancellation_offers_the_freed_seats_as_real_holds` | Capacity limits and sell-outs work, but the demo seed has no named small-capacity workshop slot for the tour. |
| E3 | Evidence of 50 concurrent booking requests | Met | `services/api/tests/VenueFlow.Tests/Concurrency/BookingConcurrencyTests.cs#Fifty_guests_racing_for_eight_seats_get_eight_holds_and_retried_confirms_book_each_once`, `services/api/tests/VenueFlow.Tests/Concurrency/BookingAttackTests.cs`, `docs/security/input-and-attack-tests.md` | — |
| E4 | AI intent parser with editable filters | Met | `services/api/tests/VenueFlow.Tests/Api/SearchIntentEndpointTests.cs`, `services/api/tests/VenueFlow.Tests/Api/SearchIntentAbuseTests.cs`, `apps/web/src/views/__tests__/SearchView.spec.ts`, `docs/ai/search-intent.md` | — |
| E5 | Deterministic quote, hold, confirm and cancel | Met | `services/api/tests/VenueFlow.Tests/Api/QuoteEndpointTests.cs`, `services/api/tests/VenueFlow.Tests/Api/HoldAndConfirmEndpointTests.cs`, `services/api/tests/VenueFlow.Tests/Api/CancellationEndpointTests.cs`, `docs/booking/holds-and-confirmation.md`, `docs/booking/cancellation-and-refunds.md` | — |
| E6 | Waitlist with expiring offers | Met | `services/api/tests/VenueFlow.Tests/Api/WaitlistEndpointTests.cs#An_unanswered_offer_lapses_and_the_sweep_offers_the_seats_to_the_next_entry`, `services/api/tests/VenueFlow.Tests/Concurrency/WaitlistConcurrencyTests.cs`, `docs/booking/waitlist.md` | — |
| E7 | Cited policy assistant | Met | `services/api/tests/VenueFlow.Tests/Api/PolicyEndpointTests.cs`, `services/api/tests/VenueFlow.Tests/Api/PolicyTrustBoundaryTests.cs`, `docs/policies/policy-assistant.md` | — |
| E8 | Role separation | Met | `services/api/tests/VenueFlow.Tests/Api/AuthorizationAuditTests.cs`, `docs/security/authorization-matrix.md` | — |
| E9 | Published OpenAPI contract | Met | `docs/release/openapi-v1.json`, `docs/release/api-freeze.md`, `services/api/tests/VenueFlow.Tests/Release/ApiContractFreezeTests.cs` | — |
| E10 | Docker Compose environment | Partial | `infra/compose/compose.yaml`, `Dockerfile`, `scripts/dev.sh` | The images and Compose stack have not been built or started outside CI; the steps were replayed by hand without Docker. |
| E11 | Staging deployment | Partial | `infra/terraform/staging`, `scripts/staging_smoke.py`, `docs/ops/staging.md` | Terraform is tested on mocked providers and the smoke script passed against a local staging-like stack; nothing has been applied to a real account. |
| E12 | Screenshots and a 3-minute video | Not yet | — | No screenshots or video recorded. |
| E13 | Payment demo without collecting cards | Not yet | `docs/booking/holds-and-confirmation.md` | Bookings confirm without any payment step; only the payment-failure design is written. |
| R1 | Concurrency: 50 attempts on one seat → exactly one confirmation | Partial | `services/api/tests/VenueFlow.Tests/Concurrency/BookingConcurrencyTests.cs#Fifty_confirms_of_one_hold_with_different_keys_book_it_once_and_reject_the_rest`, `services/api/tests/VenueFlow.Tests/Concurrency/BookingConcurrencyTests.cs#Fifty_guests_racing_for_eight_seats_get_eight_holds_and_retried_confirms_book_each_once` | The 50-guest race uses an 8-seat slot; there is no race over a single-seat slot from 50 different guests. |
| R2 | Expired and abandoned holds release inventory; sweep replay is safe | Met | `services/api/tests/VenueFlow.Tests/Api/OperationsTests.cs#The_sweep_marks_only_holds_whose_time_ran_out_and_leaves_their_seats_free`, `services/api/tests/VenueFlow.Tests/Concurrency/OperationsConcurrencyTests.cs#Sweeps_racing_each_other_and_confirmations_expire_each_stale_hold_once` | — |
| R3 | Idempotency: retried confirm makes one booking and one outbox event | Met | `services/api/tests/VenueFlow.Tests/Concurrency/BookingConcurrencyTests.cs#Fifty_retries_with_one_key_make_one_hold_and_one_booking`, `services/api/tests/VenueFlow.Tests/Api/OperationsTests.cs#A_confirmed_booking_is_published_once_with_its_event_id` | — |
| R4 | Pricing: quotes survive host edits; wrong currency and negative amounts refused | Met | `services/api/tests/VenueFlow.Tests/Api/PricingAbuseTests.cs#A_currency_switch_never_rewrites_saved_quotes_and_stale_requests_are_refused`, `services/api/tests/VenueFlow.Tests/Api/PricingAbuseTests.cs#Negative_or_oversized_prices_are_refused_and_nothing_is_saved`, `docs/pricing/pricing-assumptions.md` | — |
| R5 | Timezone: spring-forward gap and fall-back repeat | Met | `services/api/tests/VenueFlow.Tests/Domain/ScheduleExpanderTests.cs#Spring_forward_skips_nonexistent_starts_and_keeps_slots_that_end_at_the_change`, `services/api/tests/VenueFlow.Tests/Domain/ScheduleExpanderTests.cs#Fall_back_resolves_the_repeated_hour_to_its_first_occurrence`, `docs/inventory/time-handling.md` | — |
| R6 | Access: host A cannot see or change host B's inventory or bookings | Met | `services/api/tests/VenueFlow.Tests/Api/VenueAccessAndTransitionTests.cs`, `services/api/tests/VenueFlow.Tests/Api/HostBookingEndpointTests.cs#Other_hosts_guests_and_strangers_cannot_see_the_board_or_check_in`, `services/api/tests/VenueFlow.Tests/Api/AuthorizationAuditTests.cs` | — |
| R7 | AI: hallucinated slots, altered prices and injected policy text never affect a booking | Met | `services/api/tests/VenueFlow.Tests/Api/SearchIntentAbuseTests.cs#Ids_slots_prices_and_availability_from_the_model_are_refused_and_change_nothing`, `services/api/tests/VenueFlow.Tests/Api/SearchIntentAbuseTests.cs#The_quote_price_does_not_move_after_a_price_prompt`, `services/api/tests/VenueFlow.Tests/Api/PolicyTrustBoundaryTests.cs` | — |
| R8 | Waitlist: one offer per freed seat; expiry promotes the next entry | Met | `services/api/tests/VenueFlow.Tests/Api/WaitlistEndpointTests.cs#The_queue_is_first_come_first_served_and_a_large_party_at_the_front_is_not_overtaken`, `services/api/tests/VenueFlow.Tests/Concurrency/WaitlistConcurrencyTests.cs` | — |
| R9 | Accessibility: keyboard booking, accessible date/time choices, clear price disclosure | Partial | `apps/web/src/venues/__tests__/accessibilityLabels.spec.ts`, `docs/hosts/onboarding.md` | Labels are tested for the host wizard only; no keyboard-only run through the guest booking flow and no automated accessibility audit. |
| R10 | Recovery: crash between commit and notify; outbox replays with one effect | Partial | `services/api/tests/VenueFlow.Tests/Concurrency/OperationsConcurrencyTests.cs#Four_relays_at_once_deliver_every_event_exactly_once`, `services/api/tests/VenueFlow.Tests/Api/OperationsTests.cs#A_failing_delivery_is_retried_after_the_backoff_and_succeeds_later`, `services/api/tests/VenueFlow.Tests/Api/MonitoringTests.cs#Stranded_holds_a_stuck_relay_and_parked_events_raise_alerts_until_the_worker_deals_with_them`, `docs/ops/monitoring.md` | Delivery is at least once with stable event ids, and stranded holds, overdue offers, outbox backlog and parked events now raise operations alerts with a runbook; no rehearsed database restore yet. |
| B1 | Checkout P95 below 700 ms at a declared local load | Not yet | — | Not measured. |
| B2 | Zero overbooking | Met | `services/api/tests/VenueFlow.Tests/Concurrency/BookingAttackTests.cs`, `docs/domain/capacity-invariants.md` | — |
| B3 | Cancellation recovery within a documented interval | Not yet | `docs/booking/cancellation-and-refunds.md` | No measured interval; refunds stay simulated and are never settled. |
<!-- checklist:end -->

## Release mechanics

- The version lives in `services/api/src/VenueFlow.Api/VenueFlow.Api.csproj`
  (`<Version>`) and `apps/web/package.json`; `/api/info` reports it with the
  contract name. `CHANGELOG.md` must have a section with the same version.
- Before tagging `1.0.0`: turn every `Partial`/`Not yet` row into `Met`, or move
  it to the v1.1 backlog in this file with a reason; set both versions to
  `1.0.0`; run the full test suite with `VENUEFLOW_TEST_POSTGRES`; tag from a
  clean clone.
