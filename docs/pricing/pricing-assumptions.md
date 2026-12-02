# Pricing assumptions and fee examples

How VenueFlow turns a slot into a price, what a guest sees, and which shortcuts the demo takes. The calculator is `services/api/src/VenueFlow.Domain/Pricing/PriceCalculator.cs`; the examples below are checked against it by `PricingDocExamplesTests`, so a change in the maths fails a test until this page is updated.

## Assumptions

1. **One currency per venue.** A venue prices every room in one ISO 4217 currency from a fixed list (COP, EUR, GBP, JPY, MXN, USD). Unknown codes are rejected, never guessed. Search results, availability and quotes all carry the currency and its exponent.
2. **Integers only.** Every amount is a whole number of minor units (cents, centavos; yen have none). The exponent is only used for display: `4765` EUR (exponent 2) is €47.65, `5400` JPY (exponent 0) is ¥5,400. There are no floating-point amounts anywhere: not in the database, the API or the web app.
3. **Per guest, per hour.** A rule's rate is per guest per hour. A slot costs `rate × minutes × guests ÷ 60`, divided once at the end, so a 30-minute slot is exactly half an hour's rate.
4. **First matching rule wins.** Rules are tried in the order the host lists them. A rule can be limited to a room, to weekdays and to a local time window; it only matches if it covers the whole slot. A slot no rule covers has no price and is not offered to guests.
5. **Fee, then tax, each rounded once.** The service fee is a percentage of the subtotal (in basis points, max 30%) plus an optional fixed amount. The demo tax is a percentage (max 50%) of subtotal + fee. Each line is rounded **half up** once; the total is the sum of the rounded lines, so the receipt always adds up.
6. **Demo tax only.** The tax line has a host-chosen label like "VAT (demo)". It is not tax advice and real tax rules (exemptions, per-region rates, tax-inclusive prices) are out of scope.
7. **The server prices; the client never does.** A quote request names a venue, room, start instant and party size. Amounts, rule ids, revisions, quote ids or expiry times sent by a client are ignored. The slot must be one the room's schedule actually offers, in the future, with enough seats.
8. **Only published venues are priced for guests.** Drafts and listings in review answer `404 venue_not_found` in search, detail, availability and quotes, also to their own host.
9. **Saved quotes are frozen.** A signed-in guest's saved quote copies every input (rule, rate, fee, tax, currency, pricing revision) and is valid for 15 minutes. Later price or currency changes never rewrite it; the guest gets a new quote with the new price.
10. **Currency changes are reported, not hidden.** A quote request may include the `currency` the guest was shown. If the venue now prices in another currency, the request fails with `409 currency_mismatch` and the web app shows the new price instead of saving one the guest never saw.

## Fee examples

The amounts a guest sees on the venue page. Rates are per guest per hour; "fee" is the service fee; every line is rounded half up.

| Example | Slot | Guests | Rate | Subtotal | Fee | Tax (demo) | Total |
|---|---|---|---|---|---|---|---|
| Riverside Makers Studio, Workshop Hall | weekday 09:00, 60 min | 3 | 12.00 EUR | 36.00 EUR | 3.38 EUR (8% + 0.50) | 8.27 EUR (VAT 21%) | 47.65 EUR |
| Riverside Makers Studio, Workshop Hall | weekday 16:00, 60 min | 1 | 14.50 EUR | 14.50 EUR | 1.66 EUR (8% + 0.50) | 3.39 EUR (VAT 21%) | 19.55 EUR |
| Riverside Makers Studio, Quiet Room | weekday 08:30, 30 min | 3 | 9.50 EUR | 14.25 EUR | 1.64 EUR (8% + 0.50) | 3.34 EUR (VAT 21%) | 19.23 EUR |
| Harbor Coworking Loft, Main Loft | weekday 10:00, 120 min | 2 | 25,000.00 COP | 100,000.00 COP | 5,000.00 COP (5%) | 19,950.00 COP (IVA 19%) | 124,950.00 COP |
| Nakameguro Tatami Room | Saturday 10:00, 30 min | 3 | 3,600 JPY | 5,400 JPY | 540 JPY (10%) | 594 JPY (Consumption tax 10%) | 6,534 JPY |
| Midtown Boardroom | weekday 09:00, 60 min | 5 | 40.00 USD | 200.00 USD | 26.00 USD (12% + 2.00) | 20.07 USD (Sales tax 8.88%) | 246.07 USD |
| Condesa Meeting Rooms, Sala 1 | Sunday 08:00, 30 min | 1 | 350.00 MXN | 175.00 MXN | 20.75 MXN (9% + 5.00) | 31.32 MXN (IVA 16%) | 227.07 MXN |
| Queens Community Room | weekday 08:00, 30 min | 10 | 0.00 USD | 0.00 USD | 0.00 USD (0%) | 0.00 USD (Sales tax 0%) | 0.00 USD |

The first four use the demo venues; the rest come from the 30-venue catalog (`seed --catalog`, see [Getting started](../setup/getting-started.md#catalog)).

Rounding, worked through for the Midtown row: 8.88% of 226.00 USD is 20.0688 USD, which rounds to 20.07. Half up means exactly half a minor unit goes up: 21% of 0.50 EUR is 0.105 EUR, which becomes 0.11 EUR; 21% of 0.10 EUR is 0.021 EUR, which becomes 0.02 EUR.

## Snapshot: price breakdown

The `price` object of `POST /api/quotes/preview` for the first example (Workshop Hall, weekday 09:00, 3 guests). Saved quotes (`POST /api/quotes`) return the same object, plus an `id`, `createdAtUtc` and `expiresAtUtc` (15 minutes later) on the quote.

```json
{
  "currency": "EUR",
  "currencyExponent": 2,
  "ruleLabel": "Workshop Hall weekdays",
  "hourlyRateMinor": 1200,
  "slotMinutes": 60,
  "partySize": 3,
  "subtotalMinor": 3600,
  "serviceFeeBasisPoints": 800,
  "serviceFeeFixedMinor": 50,
  "serviceFeeMinor": 338,
  "taxLabel": "VAT (demo)",
  "taxRateBasisPoints": 2100,
  "taxMinor": 827,
  "totalMinor": 4765,
  "pricingRevision": 1
}
```

## What is refused

| Attempt | Result |
|---|---|
| Sending `totalMinor`, `hourlyRateMinor`, `price`, `id`, `expiresAtUtc` or a guest id in a quote request | ignored: the response is the server's own price and id |
| Quoting a draft or a listing in review | `404 venue_not_found` (also for the owning host) |
| Quoting a room of another venue | `404 room_not_found` |
| A start time the schedule does not offer, one in the past, or a party larger than the slot | `422 slot_not_offered` / `slot_in_past` / `party_too_large` |
| A `currency` that is not the venue's current one (including unknown codes) | `409 currency_mismatch` |
| A host saving a negative or oversized rate, fee or tax | `422 hourly_rate_invalid` / `service_fee_invalid` / `tax_rate_invalid`; nothing is saved |
| A host pricing a room of another venue, or another host's venue | `422 room_not_found` / `404 venue_not_found` |

`PricingAbuseTests`, `QuoteEndpointTests` and `HostPricingEndpointTests` cover each row.
