using System.Net;
using System.Net.Http.Json;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// Attempts to get a price the venue never set: amounts smuggled into the
/// request, quotes for listings that are not public, and quotes whose currency
/// changed under the guest. Riverside (EUR) is only read here; the currency
/// switch happens on Harbor (COP), so the tests do not depend on their order.
/// </summary>
public sealed class PricingAbuseTests(SeededApiFactory factory) : IClassFixture<SeededApiFactory>
{
    private const string Guest = "guest@example.test";
    private const string Host = "host@example.test";
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid Hall = DemoSchedules.WorkshopHallId;
    private static readonly Guid Harbor = DemoVenues.HarborLoftId;
    private static readonly Guid MainLoft = DemoSchedules.MainLoftId;

    [Fact]
    public async Task Amounts_ids_and_expiry_in_the_request_body_are_ignored()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Tuesday), new TimeOnly(11, 0));
        var chosenId = Guid.NewGuid();
        var tampered = new
        {
            venueId = Riverside,
            roomId = Hall,
            startUtc = start,
            partySize = 4,
            id = chosenId,
            guestId = DemoAccounts.OtherHostId,
            totalMinor = 1,
            subtotalMinor = 1,
            hourlyRateMinor = 1,
            serviceFeeMinor = -500,
            taxMinor = 0,
            pricingRevision = 99,
            priceRuleId = Guid.NewGuid(),
            price = new { totalMinor = 1, currency = "EUR" },
            expiresAtUtc = DateTimeOffset.UtcNow.AddYears(1),
        };

        var honest = await (await guest.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, startUtc = start, partySize = 4 }))
            .Content.ReadFromJsonAsync<QuoteResponse>();
        using var preview = await guest.PostAsJsonAsync("/api/quotes/preview", tampered);
        using var created = await guest.PostAsJsonAsync("/api/quotes", tampered);
        var saved = await created.Content.ReadFromJsonAsync<QuoteResponse>();
        using var chosen = await guest.GetAsync($"/api/quotes/{chosenId}");

        // 12.00 × 4 guests × 1 h = 48.00; fee 8% + 0.50 = 4.34; VAT 21% of 52.34 = 10.99.
        Assert.Equal((4_800L, 434L, 1_099L, 6_333L), (honest!.Price.SubtotalMinor, honest.Price.ServiceFeeMinor, honest.Price.TaxMinor, honest.Price.TotalMinor));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.Equal(honest.Price, (await preview.Content.ReadFromJsonAsync<QuoteResponse>())!.Price);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(honest.Price, saved!.Price);
        Assert.NotEqual(chosenId, saved.Id);
        Assert.Equal(saved.CreatedAtUtc!.Value + TimeSpan.FromMinutes(15), saved.ExpiresAtUtc);
        Assert.Equal(HttpStatusCode.NotFound, chosen.StatusCode);
        Assert.Equal(saved, await guest.GetFromJsonAsync<QuoteResponse>($"/api/quotes/{saved.Id}"));
    }

    [Theory]
    [InlineData(-1L, 0, 0L, 0, "hourly_rate_invalid")]
    [InlineData(10_000_001L, 0, 0L, 0, "hourly_rate_invalid")]
    [InlineData(1_000L, -1, 0L, 0, "service_fee_invalid")]
    [InlineData(1_000L, 0, -50L, 0, "service_fee_invalid")]
    [InlineData(1_000L, 0, 0L, -2_100, "tax_rate_invalid")]
    [InlineData(1_000L, 0, 0L, 5_001, "tax_rate_invalid")]
    public async Task Negative_or_oversized_prices_are_refused_and_nothing_is_saved(long rate, int feeBps, long feeFixed, int taxBps, string code)
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, _) = await host.CreateCompleteDraftAsync($"Abuse {code} {rate} {feeBps} {feeFixed} {taxBps}");

        using var response = await host.PutPricingAsync(
            venueId,
            new
            {
                currency = "EUR",
                serviceFeeBasisPoints = feeBps,
                serviceFeeFixedMinor = feeFixed,
                taxLabel = "VAT (demo)",
                taxRateBasisPoints = taxBps,
                rules = new[] { new { label = "Discount", roomId = (Guid?)null, weekdays = Array.Empty<string>(), hourlyRateMinor = rate } },
            },
            "\"0\"");
        var pricing = await host.GetFromJsonAsync<VenuePricingResponse>($"/api/host/venues/{venueId}/pricing");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, code), (response.StatusCode, await response.ProblemCodeAsync()));
        Assert.Equal((0, 0), (pricing!.Revision, pricing.Rules.Count));
    }

    [Fact]
    public async Task Listings_in_review_are_invisible_and_unquotable_even_when_priced_and_scheduled()
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, roomId) = await CreatePricedListingInReviewAsync(host);
        using var guest = await factory.SignedInClientAsync(Guest);
        using var anonymous = factory.CreateClient();
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Wednesday), new TimeOnly(10, 0));
        var body = new { venueId, roomId, startUtc = start, partySize = 2 };

        foreach (var client in new[] { anonymous, guest, host })
        {
            var search = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?city=Pending%20Town");
            var dated = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?date={DemoDates.Iso(DemoDates.Next(DayOfWeek.Wednesday))}&pageSize=50");
            var cities = await client.GetFromJsonAsync<List<string>>("/api/venues/cities");
            using var detail = await client.GetAsync($"/api/venues/{venueId}");
            using var availability = await client.GetAsync($"/api/venues/{venueId}/availability?date={DemoDates.Iso(DemoDates.Next(DayOfWeek.Wednesday))}");
            using var preview = await client.PostAsJsonAsync("/api/quotes/preview", body);

            Assert.Empty(search!.Items);
            Assert.DoesNotContain(dated!.Items, item => item.Id == venueId);
            Assert.DoesNotContain("Pending Town", cities!);
            Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (detail.StatusCode, await detail.ProblemCodeAsync()));
            Assert.Equal(HttpStatusCode.NotFound, availability.StatusCode);
            Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (preview.StatusCode, await preview.ProblemCodeAsync()));
        }

        using var save = await guest.PostAsJsonAsync("/api/quotes", body);
        Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (save.StatusCode, await save.ProblemCodeAsync()));
    }

    [Fact]
    public async Task A_currency_switch_never_rewrites_saved_quotes_and_stale_requests_are_refused()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        using var host = await factory.SignedInClientAsync(Host);
        var monday = DemoDates.Next(DayOfWeek.Monday);
        var start = DemoDates.Utc("America/Bogota", monday, new TimeOnly(10, 0));
        var body = new { venueId = Harbor, roomId = MainLoft, startUtc = start, partySize = 2, currency = "cop" };

        using var created = await guest.PostAsJsonAsync("/api/quotes", body);
        var original = await created.Content.ReadFromJsonAsync<QuoteResponse>();
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        // 25,000.00 COP × 2 guests × 2 h = 100,000.00; fee 5% = 5,000.00; IVA 19% = 19,950.00.
        Assert.Equal(("COP", 2, 10_000_000L, 12_495_000L), (original!.Price.Currency, original.Price.CurrencyExponent, original.Price.SubtotalMinor, original.Price.TotalMinor));

        using var switched = await host.PutPricingAsync(
            Harbor,
            new
            {
                currency = "JPY",
                serviceFeeBasisPoints = 1_000,
                serviceFeeFixedMinor = 0,
                taxLabel = "Consumption tax (demo)",
                taxRateBasisPoints = 1_000,
                rules = new[] { new { label = "Flat", roomId = (Guid?)null, weekdays = Array.Empty<string>(), hourlyRateMinor = 1_800L } },
            },
            "\"1\"");
        Assert.Equal(HttpStatusCode.OK, switched.StatusCode);

        using var stalePreview = await guest.PostAsJsonAsync("/api/quotes/preview", body);
        using var staleSave = await guest.PostAsJsonAsync("/api/quotes", body);
        using var unknownCurrency = await guest.PostAsJsonAsync("/api/quotes", body with { currency = "XYZ" });
        var fresh = await (await guest.PostAsJsonAsync("/api/quotes/preview", body with { currency = "JPY" })).Content.ReadFromJsonAsync<QuoteResponse>();
        using var resaved = await guest.PostAsJsonAsync("/api/quotes", body with { currency = " jpy " });
        var reread = await guest.GetFromJsonAsync<QuoteResponse>($"/api/quotes/{original.Id}");

        Assert.Equal((HttpStatusCode.Conflict, "currency_mismatch"), (stalePreview.StatusCode, await stalePreview.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.Conflict, "currency_mismatch"), (staleSave.StatusCode, await staleSave.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.Conflict, "currency_mismatch"), (unknownCurrency.StatusCode, await unknownCurrency.ProblemCodeAsync()));

        // JPY has no minor digits: 1,800 × 2 × 2 = 7,200; fee 720; tax 792.
        Assert.Equal(("JPY", 0, 7_200L, 720L, 792L, 8_712L, 2), (fresh!.Price.Currency, fresh.Price.CurrencyExponent, fresh.Price.SubtotalMinor, fresh.Price.ServiceFeeMinor, fresh.Price.TaxMinor, fresh.Price.TotalMinor, fresh.Price.PricingRevision));
        Assert.Equal(HttpStatusCode.Created, resaved.StatusCode);
        Assert.Equal(fresh.Price, (await resaved.Content.ReadFromJsonAsync<QuoteResponse>())!.Price);

        // The quote saved before the switch keeps its currency, exponent and amounts.
        Assert.Equal(original, reread);

        var detail = await guest.GetFromJsonAsync<VenueDetailResponse>($"/api/venues/{Harbor}");
        Assert.Equal(("JPY", (int?)0), (detail!.Currency, detail.CurrencyExponent));
    }

    [Fact]
    public async Task A_matching_currency_is_accepted_in_any_case()
    {
        using var client = factory.CreateClient();
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Thursday), new TimeOnly(9, 0));

        using var lower = await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, startUtc = start, partySize = 1, currency = "eur" });
        using var none = await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, startUtc = start, partySize = 1, currency = "" });

        Assert.Equal(HttpStatusCode.OK, lower.StatusCode);
        Assert.Equal(HttpStatusCode.OK, none.StatusCode);
    }

    private static async Task<(Guid VenueId, Guid RoomId)> CreatePricedListingInReviewAsync(HttpClient host)
    {
        var (draft, etag) = await host.CreateDraftAsync("Pending Town Studio");
        using var put = await host.PutDraftAsync(
            draft.Id,
            new
            {
                name = "Pending Town Studio",
                timeZoneId = "Europe/Madrid",
                description = "Waiting for review.",
                city = "Pending Town",
                addressLine = "Calle Pendiente 1 (synthetic)",
                accessibilityNotes = (string?)null,
                rooms = new[] { new { id = (Guid?)null, name = "Main room", capacity = 16 } },
            },
            etag);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        var (venue, current) = await host.ReadVenueAsync(draft.Id);
        var roomId = venue.Rooms.Single().Id;

        using var schedule = await host.PutScheduleAsync(
            draft.Id,
            roomId,
            new { rules = new[] { "monday", "tuesday", "wednesday", "thursday", "friday" }.Select(day => new { weekday = day, startLocal = "09:00", endLocal = "17:00", slotMinutes = 60 }) },
            "\"0\"");
        using var pricing = await host.PutPricingAsync(
            draft.Id,
            new
            {
                currency = "EUR",
                serviceFeeBasisPoints = 0,
                serviceFeeFixedMinor = 0,
                taxLabel = "VAT (demo)",
                taxRateBasisPoints = 0,
                rules = new[] { new { label = "Cheap", roomId = (Guid?)null, weekdays = Array.Empty<string>(), hourlyRateMinor = 1L } },
            },
            "\"0\"");
        using var submit = await host.SubmitAsync(draft.Id, current);

        Assert.Equal(HttpStatusCode.OK, schedule.StatusCode);
        Assert.Equal(HttpStatusCode.OK, pricing.StatusCode);
        Assert.Equal(HttpStatusCode.OK, submit.StatusCode);
        Assert.Equal("InReview", (await host.ReadVenueAsync(draft.Id)).Venue.Status);
        return (draft.Id, roomId);
    }
}
