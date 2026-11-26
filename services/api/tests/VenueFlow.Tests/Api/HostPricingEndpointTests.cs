using System.Net;
using System.Net.Http.Json;
using VenueFlow.Api.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

public sealed class HostPricingEndpointTests(SeededApiFactory factory) : IClassFixture<SeededApiFactory>
{
    private const string Host = "host@example.test";

    [Fact]
    public async Task The_seeded_pricing_is_returned_in_rule_order_with_its_etag()
    {
        using var host = await factory.SignedInClientAsync(Host);

        using var response = await host.GetAsync(PricingPath(DemoVenues.RiversideStudioId));
        var pricing = await response.Content.ReadFromJsonAsync<VenuePricingResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("\"1\"", response.Headers.ETag!.ToString());
        Assert.Equal(("EUR", 2, 800, 50L, "VAT (demo)", 2_100, 1), (pricing!.Currency, pricing.CurrencyExponent, pricing.ServiceFeeBasisPoints, pricing.ServiceFeeFixedMinor, pricing.TaxLabel, pricing.TaxRateBasisPoints, pricing.Revision));
        Assert.Equal(
            new[] { "Workshop Hall evenings", "Workshop Hall weekdays", "Workshop Hall Saturday", "Quiet Room" },
            pricing.Rules.Select(rule => rule.Label));
        var evening = pricing.Rules[0];
        Assert.Equal((0, (Guid?)DemoSchedules.WorkshopHallId, "16:00", "18:00", 1_450L), (evening.Position, evening.RoomId, evening.StartLocal, evening.EndLocal, evening.HourlyRateMinor));
        Assert.Equal(new[] { "monday", "tuesday", "wednesday", "thursday", "friday" }, evening.Weekdays);
        Assert.Empty(pricing.Rules[3].Weekdays);
        Assert.Contains("JPY", pricing.SupportedCurrencies);
    }

    [Fact]
    public async Task A_new_venue_starts_unpriced_at_revision_zero_and_the_first_save_creates_pricing()
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, _) = await host.CreateCompleteDraftAsync("Pricing newcomer");
        var roomId = (await host.ReadVenueAsync(venueId)).Venue.Rooms.Single().Id;

        using var empty = await host.GetAsync(PricingPath(venueId));
        Assert.Equal("\"0\"", empty.Headers.ETag!.ToString());
        Assert.Empty((await empty.Content.ReadFromJsonAsync<VenuePricingResponse>())!.Rules);

        using var saved = await host.PutPricingAsync(venueId, Body("gbp", new { label = "Main room", roomId, weekdays = new[] { "saturday", "sunday" }, startLocal = "10:00", endLocal = "14:00", hourlyRateMinor = 2_000 }), "\"0\"");
        var pricing = await saved.Content.ReadFromJsonAsync<VenuePricingResponse>();

        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        Assert.Equal("\"1\"", saved.Headers.ETag!.ToString());
        Assert.Equal(("GBP", 1), (pricing!.Currency, pricing.Revision));
        var rule = Assert.Single(pricing.Rules);
        Assert.Equal(new[] { "saturday", "sunday" }, rule.Weekdays);
        Assert.Equal(("10:00", "14:00", 2_000L), (rule.StartLocal, rule.EndLocal, rule.HourlyRateMinor));
    }

    [Fact]
    public async Task Saving_again_replaces_every_rule_and_needs_the_latest_etag()
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, _) = await host.CreateCompleteDraftAsync("Pricing reorder");

        using var first = await host.PutPricingAsync(venueId, Body("EUR", Rule("A", 1_000), Rule("B", 2_000)), "\"0\"");
        using var missing = await host.PutPricingAsync(venueId, Body("EUR", Rule("C", 3_000)), null);
        using var stale = await host.PutPricingAsync(venueId, Body("EUR", Rule("C", 3_000)), "\"0\"");
        using var second = await host.PutPricingAsync(venueId, Body("EUR", Rule("B", 2_500), Rule("C", 3_000), Rule("A", 900)), "\"1\"");
        var pricing = await host.GetFromJsonAsync<VenuePricingResponse>(PricingPath(venueId));

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal((HttpStatusCode.PreconditionRequired, "if_match_required"), (missing.StatusCode, await missing.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.PreconditionFailed, "revision_mismatch"), (stale.StatusCode, await stale.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(2, pricing!.Revision);
        Assert.Equal(new[] { ("B", 0, 2_500L), ("C", 1, 3_000L), ("A", 2, 900L) }, pricing.Rules.Select(rule => (rule.Label, rule.Position, rule.HourlyRateMinor)));
    }

    [Theory]
    [InlineData("XYZ", 500, "currency_unsupported")]
    [InlineData("EUR", 3_001, "service_fee_invalid")]
    public async Task Invalid_pricing_is_rejected_and_not_saved(string currency, int fee, string code)
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, _) = await host.CreateCompleteDraftAsync($"Invalid pricing {code}");

        using var response = await host.PutPricingAsync(
            venueId,
            new { currency, serviceFeeBasisPoints = fee, serviceFeeFixedMinor = 0, taxLabel = "Tax (demo)", taxRateBasisPoints = 0, rules = Array.Empty<object>() },
            "\"0\"");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, code), (response.StatusCode, await response.ProblemCodeAsync()));
        Assert.Equal(0, (await host.GetFromJsonAsync<VenuePricingResponse>(PricingPath(venueId)))!.Revision);
    }

    [Fact]
    public async Task Rules_can_only_name_rooms_of_the_same_venue()
    {
        using var host = await factory.SignedInClientAsync(Host);
        var (venueId, _) = await host.CreateCompleteDraftAsync("Foreign room pricing");

        using var response = await host.PutPricingAsync(
            venueId,
            Body("EUR", new { label = "Stolen", roomId = DemoSchedules.MainLoftId, weekdays = Array.Empty<string>(), hourlyRateMinor = 100 }),
            "\"0\"");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, "room_not_found"), (response.StatusCode, await response.ProblemCodeAsync()));
    }

    [Fact]
    public async Task Another_hosts_venue_is_not_found_and_non_hosts_are_refused()
    {
        using var other = await factory.SignedInClientAsync("other-host@example.test");
        using var guest = await factory.SignedInClientAsync("guest@example.test");
        using var anonymous = factory.CreateClient();
        var path = PricingPath(DemoVenues.HarborLoftId);

        using var otherRead = await other.GetAsync(path);
        using var otherWrite = await other.PutPricingAsync(DemoVenues.HarborLoftId, Body("EUR", Rule("Hijack", 1)), "*");
        using var guestRead = await guest.GetAsync(path);
        using var signedOut = await anonymous.GetAsync(path);

        Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (otherRead.StatusCode, await otherRead.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.NotFound, otherWrite.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, guestRead.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);

        using var owner = await factory.SignedInClientAsync(Host);
        Assert.Equal(1, (await owner.GetFromJsonAsync<VenuePricingResponse>(path))!.Revision);
    }

    private static string PricingPath(Guid venueId) => $"/api/host/venues/{venueId}/pricing";

    private static object Rule(string label, long rate) =>
        new { label, roomId = (Guid?)null, weekdays = Array.Empty<string>(), hourlyRateMinor = rate };

    private static object Body(string currency, params object[] rules) =>
        new { currency, serviceFeeBasisPoints = 500, serviceFeeFixedMinor = 0, taxLabel = "VAT (demo)", taxRateBasisPoints = 2_000, rules };
}

internal static class PricingClientExtensions
{
    public static async Task<HttpResponseMessage> PutPricingAsync(this HttpClient client, Guid venueId, object body, string? ifMatch)
    {
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/host/venues/{venueId}/pricing") { Content = JsonContent.Create(body) };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }
}
