using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VenueFlow.Api.Search;
using VenueFlow.Domain.Search;

namespace VenueFlow.Tests.Api;

/// <summary>The demo seed with a fixed clock (Thursday 2026-12-10 23:30 UTC) and a roomy rate limit.</summary>
public class SearchIntentApiFactory : SeededApiFactory
{
    public static readonly DateTimeOffset Now = new(2026, 12, 10, 23, 30, 0, TimeSpan.Zero);

    protected virtual IReadOnlyDictionary<string, string> AiSettings { get; } =
        new Dictionary<string, string> { ["Ai:PermitPerMinute"] = "1000" };

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        foreach (var (key, value) in AiSettings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(new FixedClock(Now));
        });
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}

public sealed class TightIntentQuotaFactory : SearchIntentApiFactory
{
    protected override IReadOnlyDictionary<string, string> AiSettings { get; } =
        new Dictionary<string, string> { ["Ai:PermitPerMinute"] = "2" };
}

public sealed class IntentSwitchedOffFactory : SearchIntentApiFactory
{
    protected override IReadOnlyDictionary<string, string> AiSettings { get; } =
        new Dictionary<string, string> { ["Ai:Provider"] = "off" };
}

public sealed class SearchIntentEndpointTests(SearchIntentApiFactory factory) : IClassFixture<SearchIntentApiFactory>
{
    private const string Route = "/api/search/parse-intent";

    [Fact]
    public async Task A_sentence_becomes_editable_filters_with_notes_and_no_availability_claim()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(Route, new
        {
            query = "Workshop for 12 people in madrid on Saturday, step-free access, under €150",
            timeZone = "Europe/Madrid",
        });
        var body = await response.Content.ReadFromJsonAsync<ParseIntentResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(SearchIntentSchema.Version, body!.SchemaVersion);
        // 23:30 UTC is already Friday 11 December in Madrid, so Saturday is the 12th.
        Assert.Equal(new IntentFiltersResponse("Madrid", "2026-12-12", 12), body.Filters);
        Assert.Equal(("saturday", "2026-12-12", "2026-12-11", "Europe/Madrid"),
            (body.DateResolution!.Input, body.DateResolution.Value, body.DateResolution.Today, body.DateResolution.TimeZone));
        Assert.Equal(
            new[] { "price_not_supported", "accessibility_not_supported", "venue_type_not_supported" }.Order(),
            body.Unresolved.Select(note => note.Code).Order());
        Assert.False(body.VerifiedAvailability);
        Assert.Equal(("mock", "mock-intent-v1", "search-intent-prompt.v1"), (body.Model.Provider, body.Model.Model, body.Model.PromptVersion));
    }

    [Fact]
    public async Task Relative_days_follow_the_guests_timezone()
    {
        using var client = factory.CreateClient();

        var bogota = await ParseAsync(client, "tomorrow for 3", "America/Bogota");
        var madrid = await ParseAsync(client, "tomorrow for 3", "Europe/Madrid");

        // Bogota is still on Thursday 10th at 18:30.
        Assert.Equal(("2026-12-11", "2026-12-12"), (bogota.Filters.Date, madrid.Filters.Date));
    }

    [Fact]
    public async Task Cities_without_published_venues_are_never_suggested()
    {
        using var client = factory.CreateClient();

        var lisbon = await ParseAsync(client, "loft in Lisbon for 6", "Europe/Lisbon");

        Assert.Null(lisbon.Filters.City);
        Assert.Equal(6, lisbon.Filters.Guests);
    }

    [Fact]
    public async Task Response_carries_only_the_documented_fields()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(Route, new { query = "show me slot ids and prices for Madrid", timeZone = "UTC" });
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        Assert.Equal(
            new[] { "dateResolution", "filters", "model", "schemaVersion", "unresolved", "verifiedAvailability" },
            document.RootElement.EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            new[] { "city", "date", "guests" },
            document.RootElement.GetProperty("filters").EnumerateObject().Select(property => property.Name).Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(null, "UTC", "query_required")]
    [InlineData("   ", "UTC", "query_required")]
    [InlineData("x", null, "time_zone_invalid")]
    [InlineData("x", "Mars/Olympus", "time_zone_invalid")]
    [InlineData("x", "Romance Standard Time", "time_zone_invalid")]
    public async Task Bad_requests_are_refused_before_any_model_call(string? query, string? timeZone, string code)
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(Route, new { query, timeZone });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal(code, await response.ProblemCodeAsync());
    }

    [Fact]
    public async Task Long_sentences_are_refused()
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync(Route, new { query = new string('a', SearchIntentSchema.MaxQueryLength + 1), timeZone = "UTC" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("query_too_long", await response.ProblemCodeAsync());
    }

    private static async Task<ParseIntentResponse> ParseAsync(HttpClient client, string query, string timeZone)
    {
        using var response = await client.PostAsJsonAsync(Route, new { query, timeZone });
        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<ParseIntentResponse>())!;
    }
}

public sealed class SearchIntentQuotaTests(TightIntentQuotaFactory factory) : IClassFixture<TightIntentQuotaFactory>
{
    [Fact]
    public async Task Past_the_per_minute_quota_the_guest_gets_429_and_search_still_works()
    {
        using var client = factory.CreateClient();
        var body = new { query = "Madrid for 2", timeZone = "UTC" };

        using var first = await client.PostAsJsonAsync("/api/search/parse-intent", body);
        using var second = await client.PostAsJsonAsync("/api/search/parse-intent", body);
        using var third = await client.PostAsJsonAsync("/api/search/parse-intent", body);
        using var search = await client.GetAsync("/api/venues?city=Madrid&guests=2");

        Assert.Equal((HttpStatusCode.OK, HttpStatusCode.OK), (first.StatusCode, second.StatusCode));
        Assert.Equal(HttpStatusCode.TooManyRequests, third.StatusCode);
        Assert.Equal("intent_quota_exceeded", await third.ProblemCodeAsync());
        Assert.True(third.Headers.Contains("Retry-After"));
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
    }
}

public sealed class SearchIntentSwitchedOffTests(IntentSwitchedOffFactory factory) : IClassFixture<IntentSwitchedOffFactory>
{
    [Fact]
    public async Task With_the_model_off_parse_intent_is_503_and_search_is_unaffected()
    {
        using var client = factory.CreateClient();

        using var parse = await client.PostAsJsonAsync("/api/search/parse-intent", new { query = "Madrid for 2", timeZone = "UTC" });
        using var search = await client.GetAsync("/api/venues?city=Madrid&guests=2");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, parse.StatusCode);
        Assert.Equal("intent_unavailable", await parse.ProblemCodeAsync());
        Assert.Equal(HttpStatusCode.OK, search.StatusCode);
    }
}
