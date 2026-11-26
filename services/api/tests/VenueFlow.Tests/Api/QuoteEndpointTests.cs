using System.Net;
using System.Net.Http.Json;
using VenueFlow.Api.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// Quotes on the demo seed. Riverside (EUR): Workshop Hall 12.00 per guest-hour
/// on weekdays, 14.50 from 16:00; fee 8% + 0.50; VAT (demo) 21%.
/// </summary>
public sealed class QuoteEndpointTests(SeededApiFactory factory) : IClassFixture<SeededApiFactory>
{
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid Hall = DemoSchedules.WorkshopHallId;

    [Fact]
    public async Task A_preview_prices_an_offered_slot_from_stored_pricing()
    {
        using var client = factory.CreateClient();
        var tuesday = DemoDates.Next(DayOfWeek.Tuesday);
        var start = DemoDates.Utc("Europe/Madrid", tuesday, new TimeOnly(9, 0));

        using var response = await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, startUtc = start, partySize = 3 });
        var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(quote!.Id);
        Assert.Null(quote.ExpiresAtUtc);
        Assert.Equal(("Riverside Makers Studio", "Workshop Hall"), (quote.VenueName, quote.RoomName));
        Assert.Equal((DemoDates.Iso(tuesday), "09:00", "10:00", start, "Europe/Madrid"), (quote.Slot.LocalDate, quote.Slot.LocalStart, quote.Slot.LocalEnd, quote.Slot.StartUtc, quote.Slot.TimeZoneId));
        var price = quote.Price;
        Assert.Equal(("EUR", 2, "Workshop Hall weekdays", 1_200L, 60, 3), (price.Currency, price.CurrencyExponent, price.RuleLabel, price.HourlyRateMinor, price.SlotMinutes, price.PartySize));
        Assert.Equal((3_600L, 338L, 827L, 4_765L), (price.SubtotalMinor, price.ServiceFeeMinor, price.TaxMinor, price.TotalMinor));
        Assert.Equal(("VAT (demo)", 2_100, 800, 50L), (price.TaxLabel, price.TaxRateBasisPoints, price.ServiceFeeBasisPoints, price.ServiceFeeFixedMinor));
    }

    [Fact]
    public async Task Evening_slots_use_the_evening_rule()
    {
        using var client = factory.CreateClient();
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Thursday), new TimeOnly(16, 0));

        var quote = await (await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, startUtc = start, partySize = 1 }))
            .Content.ReadFromJsonAsync<QuoteResponse>();

        Assert.Equal(("Workshop Hall evenings", 1_450L), (quote!.Price.RuleLabel, quote.Price.HourlyRateMinor));
    }

    [Fact]
    public async Task Only_slot_starts_the_schedule_offers_can_be_quoted()
    {
        using var client = factory.CreateClient();
        var tuesday = DemoDates.Next(DayOfWeek.Tuesday);

        using var offGrid = await Preview(client, Riverside, Hall, DemoDates.Utc("Europe/Madrid", tuesday, new TimeOnly(9, 30)), 1);
        using var closedDay = await Preview(client, Riverside, Hall, DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Sunday), new TimeOnly(10, 0)), 1);
        using var afterHours = await Preview(client, Riverside, Hall, DemoDates.Utc("Europe/Madrid", tuesday, new TimeOnly(18, 0)), 1);

        foreach (var response in new[] { offGrid, closedDay, afterHours })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal("slot_not_offered", await response.ProblemCodeAsync());
        }
    }

    [Fact]
    public async Task Parties_larger_than_the_slot_and_past_slots_are_refused()
    {
        using var client = factory.CreateClient();

        using var tooMany = await Preview(client, Riverside, DemoSchedules.QuietRoomId, DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Monday), new TimeOnly(9, 0)), 9);
        using var past = await Preview(client, Riverside, Hall, DemoDates.Utc("Europe/Madrid", DemoDates.Previous(DayOfWeek.Tuesday), new TimeOnly(9, 0)), 1);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooMany.StatusCode);
        Assert.Equal("party_too_large", await tooMany.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, past.StatusCode);
        Assert.Equal("slot_in_past", await past.ProblemCodeAsync());
    }

    [Fact]
    public async Task Missing_start_and_bad_party_sizes_are_rejected()
    {
        using var client = factory.CreateClient();

        using var noStart = await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = Riverside, roomId = Hall, partySize = 1 });
        using var noParty = await Preview(client, Riverside, Hall, DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Tuesday), new TimeOnly(9, 0)), 0);

        Assert.Equal("start_utc_required", await noStart.ProblemCodeAsync());
        Assert.Equal("party_size_invalid", await noParty.ProblemCodeAsync());
    }

    [Fact]
    public async Task Unpublished_venues_and_rooms_of_other_venues_are_not_found()
    {
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (draftId, _) = await host.CreateCompleteDraftAsync("Quote draft");
        var draftRoom = (await host.ReadVenueAsync(draftId)).Venue.Rooms.Single().Id;
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Tuesday), new TimeOnly(9, 0));
        using var client = factory.CreateClient();

        using var draft = await Preview(client, draftId, draftRoom, start, 1);
        using var foreignRoom = await Preview(client, Riverside, DemoSchedules.MainLoftId, start, 1);

        Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (draft.StatusCode, await draft.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "room_not_found"), (foreignRoom.StatusCode, await foreignRoom.ProblemCodeAsync()));
    }

    [Fact]
    public async Task Saving_a_quote_needs_a_signed_in_guest()
    {
        var body = QuoteBody(DemoDates.Next(DayOfWeek.Wednesday));
        using var anonymous = factory.CreateClient();
        using var host = await factory.SignedInClientAsync("host@example.test");

        using var signedOut = await anonymous.PostAsJsonAsync("/api/quotes", body);
        using var asHost = await host.PostAsJsonAsync("/api/quotes", body);

        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, asHost.StatusCode);
    }

    [Fact]
    public async Task A_saved_quote_matches_the_preview_and_can_be_read_back_unchanged()
    {
        using var guest = await factory.SignedInClientAsync("guest@example.test");
        var body = QuoteBody(DemoDates.Next(DayOfWeek.Wednesday));
        var preview = await (await guest.PostAsJsonAsync("/api/quotes/preview", body)).Content.ReadFromJsonAsync<QuoteResponse>();

        using var created = await guest.PostAsJsonAsync("/api/quotes", body);
        var quote = await created.Content.ReadFromJsonAsync<QuoteResponse>();
        var reread = await guest.GetFromJsonAsync<QuoteResponse>(created.Headers.Location!.ToString());

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal($"/api/quotes/{quote!.Id}", created.Headers.Location!.ToString());
        Assert.Equal(preview!.Price, quote.Price);
        Assert.Equal(preview.Slot, quote.Slot);
        Assert.Equal(quote.CreatedAtUtc!.Value.AddMinutes(15), quote.ExpiresAtUtc);
        Assert.Equal(quote, reread);
    }

    [Fact]
    public async Task Other_users_cannot_read_a_guests_quote()
    {
        using var guest = await factory.SignedInClientAsync("guest@example.test");
        using var created = await guest.PostAsJsonAsync("/api/quotes", QuoteBody(DemoDates.Next(DayOfWeek.Friday)));
        var path = created.Headers.Location!.ToString();
        using var host = await factory.SignedInClientAsync("host@example.test");
        using var anonymous = factory.CreateClient();

        using var unknown = await guest.GetAsync($"/api/quotes/{Guid.NewGuid()}");
        using var asHost = await host.GetAsync(path);
        using var signedOut = await anonymous.GetAsync(path);

        Assert.Equal((HttpStatusCode.NotFound, "quote_not_found"), (unknown.StatusCode, await unknown.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, asHost.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    private static object QuoteBody(DateOnly date) =>
        new { venueId = Riverside, roomId = Hall, startUtc = DemoDates.Utc("Europe/Madrid", date, new TimeOnly(10, 0)), partySize = 2 };

    private static Task<HttpResponseMessage> Preview(HttpClient client, Guid venueId, Guid roomId, DateTimeOffset start, int partySize) =>
        client.PostAsJsonAsync("/api/quotes/preview", new { venueId, roomId, startUtc = start, partySize });
}
