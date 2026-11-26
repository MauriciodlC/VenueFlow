using System.Net;
using System.Net.Http.Json;
using VenueFlow.Api.Discovery;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// Guest discovery on the demo seed: two published venues (Harbor Coworking
/// Loft in Bogota, COP; Riverside Makers Studio in Madrid, EUR). Drafts made
/// by hosts in these tests must never show up.
/// </summary>
public sealed class DiscoveryEndpointTests(SeededApiFactory factory) : IClassFixture<SeededApiFactory>
{
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid Harbor = DemoVenues.HarborLoftId;

    [Fact]
    public async Task Anyone_can_list_published_venues_in_name_order_with_a_from_price()
    {
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues");

        Assert.Equal(new[] { Harbor, Riverside }, result!.Items.Select(item => item.Id));
        Assert.Equal((1, 12, 2, 1, 1), (result.Page, result.PageSize, result.TotalItems, result.TotalPages, result.Guests));
        var riverside = result.Items[1];
        Assert.Equal(("Madrid", "Europe/Madrid", 2, 24), (riverside.City, riverside.TimeZoneId, riverside.RoomCount, riverside.MaxRoomCapacity));
        Assert.Equal(("EUR", 2, 950L), (riverside.Currency, riverside.CurrencyExponent, riverside.FromHourlyRateMinor));
        Assert.Null(riverside.AvailableSlotCount);
        Assert.Equal(("COP", 2_500_000L), (result.Items[0].Currency, result.Items[0].FromHourlyRateMinor));
    }

    [Fact]
    public async Task Drafts_are_never_listed_or_readable_by_guests()
    {
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (draftId, _) = await host.CreateCompleteDraftAsync("Unlisted Madrid draft");
        using var anonymous = factory.CreateClient();

        var listed = await anonymous.GetFromJsonAsync<VenueSearchResponse>("/api/venues?city=Madrid");
        using var detail = await anonymous.GetAsync($"/api/venues/{draftId}");
        using var availability = await anonymous.GetAsync($"/api/venues/{draftId}/availability");
        using var ownerDetail = await host.GetAsync($"/api/venues/{draftId}");

        Assert.DoesNotContain(listed!.Items, item => item.Id == draftId);
        Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        Assert.Equal("venue_not_found", await detail.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.NotFound, availability.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, ownerDetail.StatusCode);
    }

    [Theory]
    [InlineData("madrid", new[] { "Riverside Makers Studio" })]
    [InlineData(" BOGOTA ", new[] { "Harbor Coworking Loft" })]
    [InlineData("Lisbon", new string[0])]
    public async Task City_filter_ignores_case_and_surrounding_spaces(string city, string[] expected)
    {
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?city={Uri.EscapeDataString(city)}");

        Assert.Equal(expected, result!.Items.Select(item => item.Name));
        Assert.Equal(city.Trim(), result.City);
    }

    [Theory]
    [InlineData(8, 2)]
    [InlineData(9, 2)]
    [InlineData(25, 1)]
    [InlineData(40, 1)]
    [InlineData(41, 0)]
    public async Task Party_size_keeps_only_venues_with_a_room_that_fits(int guests, int expected)
    {
        using var client = factory.CreateClient();

        var result = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?guests={guests}");

        Assert.Equal(expected, result!.TotalItems);
    }

    [Fact]
    public async Task The_from_price_only_counts_rooms_that_fit_the_party()
    {
        using var client = factory.CreateClient();

        // Quiet Room (9.50/h, 8 seats) is too small for 10, so Riverside starts at 12.00.
        var result = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?city=Madrid&guests=10");

        Assert.Equal(1_200L, Assert.Single(result!.Items).FromHourlyRateMinor);
    }

    [Fact]
    public async Task A_date_search_counts_bookable_priced_slots_in_each_venue_timezone()
    {
        using var client = factory.CreateClient();
        var tuesday = DemoDates.Next(DayOfWeek.Tuesday);

        var result = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?date={DemoDates.Iso(tuesday)}");

        // Harbor: Main Loft 08-20 in 2 h slots (6) + Meeting Pod 09-17 hourly (8).
        // Riverside: Workshop Hall 09-18 hourly (9) + Quiet Room 08-20 half-hourly (24).
        Assert.Equal(DemoDates.Iso(tuesday), result!.Date);
        Assert.Equal(new[] { (Harbor, (int?)14), (Riverside, (int?)33) }, result.Items.Select(item => (item.Id, item.AvailableSlotCount)));
        Assert.Equal(950L, result.Items[1].FromHourlyRateMinor);
    }

    [Fact]
    public async Task A_date_search_drops_venues_without_slots_that_day()
    {
        using var client = factory.CreateClient();
        var saturday = DemoDates.Next(DayOfWeek.Saturday);
        var sunday = DemoDates.Next(DayOfWeek.Sunday);

        var onSaturday = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?date={DemoDates.Iso(saturday)}&guests=10");
        var onSunday = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?date={DemoDates.Iso(sunday)}");

        // Saturday: Workshop Hall 10-14 in 2 h slots at the Saturday rate; Main Loft all day.
        Assert.Equal(
            new[] { (Harbor, (int?)6, (long?)3_000_000), (Riverside, (int?)2, (long?)1_500) },
            onSaturday!.Items.Select(item => (item.Id, item.AvailableSlotCount, item.FromHourlyRateMinor)));
        Assert.Empty(onSunday!.Items);
        Assert.Equal((0, 0), (onSunday.TotalItems, onSunday.TotalPages));
    }

    [Fact]
    public async Task Results_are_paginated_with_stable_order()
    {
        using var client = factory.CreateClient();
        var tuesday = DemoDates.Iso(DemoDates.Next(DayOfWeek.Tuesday));

        var first = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?pageSize=1");
        var second = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?pageSize=1&page=2");
        var beyond = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?pageSize=1&page=3");
        var datedSecond = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?pageSize=1&page=2&date={tuesday}");

        Assert.Equal((Harbor, 2, 2), (Assert.Single(first!.Items).Id, first.TotalItems, first.TotalPages));
        Assert.Equal(Riverside, Assert.Single(second!.Items).Id);
        Assert.Empty(beyond!.Items);
        Assert.Equal((Riverside, 2), (Assert.Single(datedSecond!.Items).Id, datedSecond.TotalPages));
    }

    [Theory]
    [InlineData("guests=0", "party_size_invalid")]
    [InlineData("guests=1001", "party_size_invalid")]
    [InlineData("page=0", "page_invalid")]
    [InlineData("pageSize=51", "page_invalid")]
    [InlineData("date=2026-13-01", "date_invalid")]
    [InlineData("date=1999-01-01", "date_out_of_range")]
    [InlineData("date=2999-01-01", "date_out_of_range")]
    public async Task Invalid_search_parameters_are_rejected_with_a_code(string query, string code)
    {
        using var client = factory.CreateClient();

        using var response = await client.GetAsync($"/api/venues?{query}");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Cities_lists_only_cities_with_published_venues()
    {
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (draft, etag) = await host.CreateDraftAsync("Lisbon draft");
        var body = new
        {
            name = "Lisbon draft",
            timeZoneId = "Europe/Lisbon",
            description = "Draft only.",
            city = "Lisbon",
            addressLine = "Rua Falsa 1 (synthetic)",
            accessibilityNotes = (string?)null,
            rooms = new[] { new { id = (Guid?)null, name = "Room", capacity = 4 } },
        };
        using var saved = await host.PutDraftAsync(draft.Id, body, etag);
        Assert.Equal(HttpStatusCode.OK, saved.StatusCode);
        using var client = factory.CreateClient();

        var cities = await client.GetFromJsonAsync<List<string>>("/api/venues/cities");

        Assert.Equal(new[] { "Bogota", "Madrid" }, cities!);
    }

    [Fact]
    public async Task Venue_detail_shows_rooms_and_currency()
    {
        using var client = factory.CreateClient();

        var venue = await client.GetFromJsonAsync<VenueDetailResponse>($"/api/venues/{Riverside}");

        Assert.Equal(("Riverside Makers Studio", "Europe/Madrid", "EUR", 2), (venue!.Name, venue.TimeZoneId, venue.Currency, venue.CurrencyExponent));
        Assert.Equal(
            new[] { new PublicRoomResponse(DemoSchedules.QuietRoomId, "Quiet Room", 8), new PublicRoomResponse(DemoSchedules.WorkshopHallId, "Workshop Hall", 24) },
            venue.Rooms);
    }

    [Fact]
    public async Task Availability_lists_priced_slots_per_room_for_the_party()
    {
        using var client = factory.CreateClient();
        var tuesday = DemoDates.Next(DayOfWeek.Tuesday);

        var availability = await client.GetFromJsonAsync<VenueAvailabilityResponse>($"/api/venues/{Riverside}/availability?date={DemoDates.Iso(tuesday)}&guests=10");

        Assert.Equal(("Europe/Madrid", DemoDates.Iso(tuesday), 10, "EUR"), (availability!.TimeZoneId, availability.Date, availability.Guests, availability.Currency));
        var quiet = Assert.Single(availability.Rooms, room => room.RoomId == DemoSchedules.QuietRoomId);
        Assert.Empty(quiet.Slots);
        var hall = Assert.Single(availability.Rooms, room => room.RoomId == DemoSchedules.WorkshopHallId);
        Assert.Equal(9, hall.Slots.Count);
        Assert.Equal(("09:00", "10:00", 24, "Workshop Hall weekdays", 1_200L), (hall.Slots[0].LocalStart, hall.Slots[0].LocalEnd, hall.Slots[0].SeatsLeft, hall.Slots[0].PriceLabel, hall.Slots[0].HourlyRateMinor));
        Assert.Equal(("16:00", "Workshop Hall evenings", 1_450L), (hall.Slots[7].LocalStart, hall.Slots[7].PriceLabel, hall.Slots[7].HourlyRateMinor));
        Assert.Equal(DemoDates.Utc("Europe/Madrid", tuesday, new TimeOnly(9, 0)), hall.Slots[0].StartUtc);
    }

    [Fact]
    public async Task Past_dates_offer_no_slots()
    {
        using var client = factory.CreateClient();
        var yesterday = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);

        var availability = await client.GetFromJsonAsync<VenueAvailabilityResponse>($"/api/venues/{Harbor}/availability?date={DemoDates.Iso(yesterday)}");

        Assert.All(availability!.Rooms, room => Assert.Empty(room.Slots));
    }
}
