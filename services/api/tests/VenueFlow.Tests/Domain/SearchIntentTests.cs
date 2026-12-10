using VenueFlow.Domain;
using VenueFlow.Domain.Search;

namespace VenueFlow.Tests.Domain;

public sealed class SearchIntentTests
{
    // Thursday.
    private static readonly DateOnly Today = new(2026, 12, 10);
    private static readonly DateOnly Latest = Today.AddDays(365);
    private static readonly string[] Cities = ["Bogota", "Madrid"];

    private static SearchIntentResult Resolve(ModelSearchIntent intent) =>
        SearchIntentResolver.Resolve(intent, Cities, Today, Latest, "Europe/Madrid");

    [Theory]
    [InlineData("today", "2026-12-10")]
    [InlineData("tomorrow", "2026-12-11")]
    [InlineData("day_after_tomorrow", "2026-12-12")]
    [InlineData("thursday", "2026-12-10")]
    [InlineData("friday", "2026-12-11")]
    [InlineData("wednesday", "2026-12-16")]
    [InlineData("saturday", "2026-12-12")]
    [InlineData("weekend", "2026-12-12")]
    public void Date_keywords_resolve_from_today_in_the_guests_timezone(string keyword, string expected)
    {
        var result = Resolve(new(null, null, keyword, null));

        Assert.Equal(DateOnly.Parse(expected), result.Filters.Date);
        Assert.Equal(keyword, result.DateResolution!.Input);
        Assert.Equal((Today, "Europe/Madrid"), (result.DateResolution.Today, result.DateResolution.TimeZoneId));
        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void Weekend_asked_on_a_sunday_is_that_sunday()
    {
        var sunday = new DateOnly(2026, 12, 13);

        var date = SearchIntentResolver.ResolveDate("weekend", sunday, out var rule);

        Assert.Equal(sunday, date);
        Assert.Contains("Sunday", rule);
    }

    [Fact]
    public void A_calendar_date_has_no_resolution_note()
    {
        var result = Resolve(new(null, null, "2027-01-16", null));

        Assert.Equal(new DateOnly(2027, 1, 16), result.Filters.Date);
        Assert.Null(result.DateResolution);
    }

    [Theory]
    [InlineData("2026-02-30", "date_invalid")]
    [InlineData("16/01/2027", "date_invalid")]
    [InlineData("next saturday", "date_invalid")]
    [InlineData("Saturday", "date_invalid")]
    [InlineData("1", "date_invalid")]
    [InlineData("2026-12-09", "date_in_past")]
    [InlineData("2027-12-11", "date_too_far")]
    public void Unusable_dates_are_left_open_with_a_note(string input, string code)
    {
        var result = Resolve(new(null, null, input, null));

        Assert.Null(result.Filters.Date);
        Assert.Null(result.DateResolution);
        Assert.Equal(("date", code), (result.Unresolved.Single().Field, result.Unresolved.Single().Code));
    }

    [Theory]
    [InlineData("madrid", "Madrid")]
    [InlineData(" BOGOTÁ ", "Bogota")]
    public void Known_cities_match_ignoring_case_and_accents_and_use_the_listed_spelling(string input, string expected)
    {
        Assert.Equal(expected, Resolve(new(input, null, null, null)).Filters.City);
    }

    [Fact]
    public void Unknown_cities_are_dropped_not_invented()
    {
        var result = Resolve(new("Atlantis", 4, null, null));

        Assert.Null(result.Filters.City);
        Assert.Equal(4, result.Filters.Guests);
        Assert.Equal("city_unknown", result.Unresolved.Single().Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(1001)]
    public void Party_sizes_outside_1_to_1000_are_left_open(int guests)
    {
        var result = Resolve(new(null, guests, null, null));

        Assert.Null(result.Filters.Guests);
        Assert.Equal("guests_out_of_range", result.Unresolved.Single().Code);
    }

    [Fact]
    public void Unresolved_codes_get_fixed_messages_and_fields_once_each()
    {
        var result = Resolve(new(null, null, null, ["price_not_supported", "accessibility_not_supported", "price_not_supported"]));

        Assert.Equal(
            new[] { ("price", "price_not_supported"), ("accessibility", "accessibility_not_supported") },
            result.Unresolved.Select(note => (note.Field, note.Code)));
        Assert.All(result.Unresolved, note => Assert.Equal(SearchIntentSchema.UnresolvedCodes[note.Code], note.Message));
    }

    [Fact]
    public void Date_ambiguous_is_dropped_when_a_date_was_resolved()
    {
        var result = Resolve(new(null, null, "friday", ["date_ambiguous"]));

        Assert.Empty(result.Unresolved);
    }

    [Fact]
    public void The_reader_accepts_exactly_the_schema()
    {
        var intent = ModelSearchIntentReader.Read("""{"city":"Madrid","guests":12,"date":"saturday","unresolved":["price_not_supported"]}""");

        Assert.Equal(("Madrid", 12, "saturday"), (intent.City, intent.Guests, intent.Date));
        Assert.Equal(["price_not_supported"], intent.Unresolved!);
        Assert.Null(ModelSearchIntentReader.Read("""{"city":null,"guests":null,"date":null,"unresolved":[]}""").City);
    }

    [Theory]
    [InlineData("")]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("```json\n{\"city\":null}\n```")]
    [InlineData("""{"city":"Madrid","slotId":"8b1d"}""")]
    [InlineData("""{"city":"Madrid","priceMinor":100}""")]
    [InlineData("""{"guests":"12"}""")]
    [InlineData("""{"guests":12.5}""")]
    [InlineData("""{"unresolved":["Venue X has free slots at 3pm"]}""")]
    [InlineData("""{"unresolved":[null]}""")]
    [InlineData("""{"unresolved":["other","other","other","other","other","other","other"]}""")]
    [InlineData("""{"City":"Madrid"}""")]
    [InlineData("""{"city":"Madrid",}""")]
    public void The_reader_refuses_anything_else(string text)
    {
        var error = Assert.Throws<DomainException>(() => ModelSearchIntentReader.Read(text));

        Assert.Equal("model_output_invalid", error.Code);
    }
}
