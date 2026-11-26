using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// Search and quotes on the 30-venue catalog plus the two demo venues. Every
/// expectation is computed from <see cref="DemoCatalog.Definitions"/> (the
/// "oracle"), so a filter that drops or adds a venue shows up as a diff
/// against the data the venues were built from.
/// </summary>
public sealed class CatalogSearchTests(CatalogApiFactory factory) : IClassFixture<CatalogApiFactory>
{
    private sealed record Expected(Guid Id, string Name, string City, int MaxCapacity, CatalogVenue? Catalog);

    /// <summary>Published venues guests can find: the two demo venues and the published catalog ones.</summary>
    private static readonly IReadOnlyList<Expected> Published =
    [
        new(DemoVenues.RiversideStudioId, "Riverside Makers Studio", "Madrid", 24, null),
        new(DemoVenues.HarborLoftId, "Harbor Coworking Loft", "Bogota", 40, null),
        .. DemoCatalog.Definitions
            .Where(venue => venue.Status == VenueStatus.Published)
            .Select(venue => new Expected(venue.Id, venue.Name, venue.City, venue.Rooms.Max(room => room.Capacity), venue)),
    ];

    [Fact]
    public async Task The_catalog_has_thirty_variants_and_seeding_again_adds_nothing()
    {
        var definitions = DemoCatalog.Definitions;
        Assert.Equal(DemoCatalog.VenueCount, definitions.Count);
        Assert.Equal(26, definitions.Count(venue => venue.Status == VenueStatus.Published));
        Assert.Equal(2, definitions.Count(venue => venue.Status == VenueStatus.InReview));
        Assert.Equal(2, definitions.Count(venue => venue.Status == VenueStatus.Draft));
        Assert.Equal(definitions.Count, definitions.Select(venue => venue.Id).Distinct().Count());
        Assert.Equal(definitions.Count, definitions.Select(venue => venue.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(6, definitions.Select(venue => venue.Currency).Distinct().Count());
        Assert.All(definitions.Select(venue => venue.Currency), currency => Assert.Contains(currency, Currencies.Supported));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var added = await DemoCatalog.SeedAsync(db, scope.ServiceProvider.GetRequiredService<AccountPasswords>(), SeededApiFactory.DemoPassword);

        Assert.Equal(0, added);
        Assert.Equal(DemoCatalog.VenueCount, db.Venues.Count(venue => venue.HostId == DemoCatalog.HostId));
        var roomIds = definitions.SelectMany(venue => venue.Rooms).Select(room => room.Id).ToList();
        Assert.Equal(roomIds.Count, db.RoomSchedules.Count(schedule => roomIds.Contains(schedule.RoomId)));
        Assert.Equal(definitions.Count(venue => venue.Pricing is not null), db.VenuePricing.Count(item => definitions.Select(venue => venue.Id).ToList().Contains(item.VenueId)));
    }

    [Theory]
    [InlineData(null, 1)]
    [InlineData(null, 10)]
    [InlineData(null, 50)]
    [InlineData(null, 150)]
    [InlineData(null, 201)]
    [InlineData("MADRID", 1)]
    [InlineData(" madrid ", 20)]
    [InlineData("Lisbon", 15)]
    [InlineData("mexico city", 9)]
    [InlineData("Medellin", 26)]
    [InlineData("Bogota", 5)]
    [InlineData("Tokyo", 100)]
    [InlineData("Nowhere", 1)]
    public async Task City_and_party_filters_match_the_catalog_in_case_insensitive_name_order(string? city, int guests)
    {
        using var client = factory.CreateClient();
        var expected = Published
            .Where(venue => city is null || string.Equals(venue.City, city.Trim(), StringComparison.OrdinalIgnoreCase))
            .Where(venue => venue.MaxCapacity >= guests)
            .OrderBy(venue => venue.Name.ToLowerInvariant(), StringComparer.Ordinal)
            .ThenBy(venue => venue.Name, StringComparer.Ordinal)
            .Select(venue => venue.Name)
            .ToList();

        var names = new List<string>();
        VenueSearchResponse? page = null;
        var number = 1;
        do
        {
            var query = $"/api/venues?guests={guests}&pageSize=7&page={number}" + (city is null ? string.Empty : $"&city={Uri.EscapeDataString(city)}");
            page = await client.GetFromJsonAsync<VenueSearchResponse>(query);
            names.AddRange(page!.Items.Select(item => item.Name));
            Assert.Equal(expected.Count, page.TotalItems);
            Assert.True(page.Items.Count <= 7);
            number++;
        }
        while (number <= page.TotalPages);

        Assert.Equal(expected, names);
        Assert.Equal((expected.Count + 6) / 7, page.TotalPages);
    }

    [Fact]
    public async Task Cities_are_listed_once_whatever_their_case()
    {
        using var client = factory.CreateClient();

        var cities = await client.GetFromJsonAsync<List<string>>("/api/venues/cities");

        Assert.Equal(new[] { "Bogota", "Lisbon", "London", "Madrid", "Medellin", "Mexico City", "New York", "Tokyo" }, cities);
    }

    [Fact]
    public async Task Venues_in_review_and_drafts_never_appear()
    {
        using var client = factory.CreateClient();
        var hidden = DemoCatalog.Definitions.Where(venue => venue.Status != VenueStatus.Published).ToList();

        var all = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?pageSize=50");

        Assert.Equal(Published.Count, all!.TotalItems);
        foreach (var venue in hidden)
        {
            Assert.DoesNotContain(all.Items, item => item.Id == venue.Id);
            using var detail = await client.GetAsync($"/api/venues/{venue.Id}");
            Assert.Equal(HttpStatusCode.NotFound, detail.StatusCode);
        }
    }

    [Fact]
    public async Task From_prices_and_currencies_come_from_each_venues_own_pricing()
    {
        using var client = factory.CreateClient();

        var all = await client.GetFromJsonAsync<VenueSearchResponse>("/api/venues?pageSize=50");

        foreach (var expected in Published.Where(venue => venue.Catalog is not null))
        {
            var item = Assert.Single(all!.Items, item => item.Id == expected.Id);
            var pricing = expected.Catalog!.Pricing;
            if (pricing is null)
            {
                Assert.Equal((null, null, null), (item.Currency, item.CurrencyExponent, item.FromHourlyRateMinor));
                continue;
            }

            var lowest = Math.Min(pricing.HourlyRateMinor, pricing.WeekendRateMinor ?? long.MaxValue);
            Assert.Equal((expected.Catalog.Currency, (int?)Currencies.Exponent(expected.Catalog.Currency), (long?)lowest), (item.Currency, item.CurrencyExponent, item.FromHourlyRateMinor));
        }
    }

    [Theory]
    [InlineData(DayOfWeek.Saturday, 1)]
    [InlineData(DayOfWeek.Saturday, 30)]
    [InlineData(DayOfWeek.Sunday, 100)]
    [InlineData(DayOfWeek.Tuesday, 1)]
    [InlineData(DayOfWeek.Tuesday, 12)]
    [InlineData(DayOfWeek.Wednesday, 45)]
    public async Task A_date_search_lists_exactly_the_venues_with_priced_slots_for_the_party(DayOfWeek weekday, int guests)
    {
        using var client = factory.CreateClient();
        var date = DemoDates.Next(weekday);
        var expected = Published
            .Where(venue => venue.Catalog is { Pricing: not null })
            .Select(venue => (venue, Slots: venue.Catalog!.Rooms.Where(room => room.Capacity >= guests).Sum(room => SlotsOn(room.Hours, weekday))))
            .Where(item => item.Slots > 0)
            .ToDictionary(item => item.venue.Id, item => (item.venue, item.Slots));

        var result = await client.GetFromJsonAsync<VenueSearchResponse>($"/api/venues?date={DemoDates.Iso(date)}&guests={guests}&pageSize=50");
        var catalogItems = result!.Items.Where(item => DemoCatalog.Definitions.Any(venue => venue.Id == item.Id)).ToList();

        Assert.Equal(expected.Keys.Order(), catalogItems.Select(item => item.Id).Order());
        foreach (var item in catalogItems)
        {
            var (venue, slots) = expected[item.Id];
            var pricing = venue.Catalog!.Pricing!;
            var weekend = weekday is DayOfWeek.Saturday or DayOfWeek.Sunday;
            Assert.Equal(slots, item.AvailableSlotCount);
            Assert.Equal(weekend && pricing.WeekendRateMinor is { } rate ? rate : pricing.HourlyRateMinor, item.FromHourlyRateMinor);
        }
    }

    [Fact]
    public async Task Every_priced_catalog_venue_quotes_its_first_slot_in_its_own_currency()
    {
        using var client = factory.CreateClient();
        var date = DemoDates.Next(DayOfWeek.Saturday);
        var priced = Published.Where(venue => venue.Catalog is { Pricing: not null }).Select(venue => venue.Catalog!).ToList();
        var quoted = 0;

        foreach (var venue in priced)
        {
            var availability = await client.GetFromJsonAsync<VenueAvailabilityResponse>($"/api/venues/{venue.Id}/availability?date={DemoDates.Iso(date)}&guests=2");
            var room = availability!.Rooms.FirstOrDefault(item => item.Slots.Count > 0);
            if (room is null)
            {
                continue;
            }

            var slot = room.Slots[0];
            using var response = await client.PostAsJsonAsync("/api/quotes/preview", new { venueId = venue.Id, roomId = room.RoomId, startUtc = slot.StartUtc, partySize = 2, currency = venue.Currency });
            var quote = await response.Content.ReadFromJsonAsync<QuoteResponse>();
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);

            var price = quote!.Price;
            var pricing = venue.Pricing!;
            var rate = pricing.WeekendRateMinor ?? pricing.HourlyRateMinor;
            var subtotal = MinorUnits.DivideRoundHalfUp(rate * price.SlotMinutes * 2, 60);
            var fee = MinorUnits.ApplyBasisPoints(subtotal, pricing.ServiceFeeBasisPoints) + pricing.ServiceFeeFixedMinor;
            var tax = MinorUnits.ApplyBasisPoints(subtotal + fee, pricing.TaxRateBasisPoints);

            Assert.Equal((venue.Currency, Currencies.Exponent(venue.Currency), rate), (price.Currency, price.CurrencyExponent, price.HourlyRateMinor));
            Assert.Equal((slot.HourlyRateMinor, slot.LocalStart), (price.HourlyRateMinor, quote.Slot.LocalStart));
            Assert.Equal((subtotal, fee, tax, subtotal + fee + tax), (price.SubtotalMinor, price.ServiceFeeMinor, price.TaxMinor, price.TotalMinor));
            Assert.Equal(venue.TimeZoneId, quote.Slot.TimeZoneId);
            quoted++;
        }

        // Saturday opens Weekend, Daily and Evenings rooms; only weekday-only venues sit out.
        Assert.Equal(priced.Count(venue => venue.Rooms.Any(room => SlotsOn(room.Hours, DayOfWeek.Saturday) > 0 && room.Capacity >= 2)), quoted);
    }

    private static int SlotsOn(CatalogHours hours, DayOfWeek day) =>
        DemoCatalog.OpeningRules(hours)
            .Where(rule => rule.Weekday == day)
            .Sum(rule => (int)((rule.EndLocal - rule.StartLocal).TotalMinutes / rule.SlotMinutes));
}
