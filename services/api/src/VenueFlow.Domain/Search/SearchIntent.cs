using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VenueFlow.Domain.Search;

/// <summary>
/// Search intent schema <see cref="Version"/>: the only shape a language model
/// may hand back when it turns a guest's sentence into search filters. It has
/// no field for venue ids, room ids, slots, prices or availability, so a model
/// cannot assert any of them; free text from the model is never shown either
/// (unresolved items are a closed list of codes with fixed messages).
/// </summary>
public static class SearchIntentSchema
{
    public const string Version = "search-intent-v1";

    /// <summary>Longest guest sentence accepted, in UTF-16 code units.</summary>
    public const int MaxQueryLength = 300;

    /// <summary>Most unresolved codes a model may return.</summary>
    public const int MaxUnresolved = 6;

    public const int MinGuests = 1;
    public const int MaxGuests = 1000;

    /// <summary>Relative date words the model may use instead of a calendar date.</summary>
    public static readonly IReadOnlyList<string> DateKeywords =
    [
        "today", "tomorrow", "day_after_tomorrow", "weekend",
        "monday", "tuesday", "wednesday", "thursday", "friday", "saturday", "sunday",
    ];

    /// <summary>Things a guest may ask for that the search can't filter on (yet), with the message shown for each.</summary>
    public static readonly IReadOnlyDictionary<string, string> UnresolvedCodes = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["location_vague"] = "A neighbourhood or landmark was mentioned; search only filters by city.",
        ["price_not_supported"] = "A budget was mentioned; search doesn't filter by price yet. Compare the prices shown on each venue.",
        ["accessibility_not_supported"] = "An access need was mentioned; search doesn't filter on it. Check each venue's access notes (provided by the host, not verified).",
        ["time_of_day_not_supported"] = "A time of day was mentioned; pick a slot on the venue page.",
        ["venue_type_not_supported"] = "A kind of space was mentioned; search doesn't filter by venue type.",
        ["amenity_not_supported"] = "Equipment or amenities were mentioned; search doesn't filter on them.",
        ["date_ambiguous"] = "The date wasn't clear enough to pick one day.",
        ["other"] = "Part of the request couldn't be turned into a filter.",
    };
}

/// <summary>The model's answer, exactly as schema <see cref="SearchIntentSchema.Version"/> allows.</summary>
public sealed record ModelSearchIntent(string? City, int? Guests, string? Date, IReadOnlyList<string>? Unresolved);

/// <summary>Reads model output strictly: one JSON object, known fields only, right types.</summary>
public static class ModelSearchIntentReader
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        AllowTrailingCommas = false,
        ReadCommentHandling = JsonCommentHandling.Disallow,
        PropertyNameCaseInsensitive = false,
    };

    /// <exception cref="DomainException"><c>model_output_invalid</c> for anything else.</exception>
    public static ModelSearchIntent Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            throw Invalid("empty");
        }

        ModelSearchIntent? intent;
        try
        {
            RefuseDuplicateFields(text);
            intent = JsonSerializer.Deserialize<ModelSearchIntent>(text, Options);
        }
        catch (JsonException)
        {
            throw Invalid("not_schema_json");
        }

        if (intent is null)
        {
            throw Invalid("not_object");
        }

        if (intent.Unresolved is { } codes)
        {
            if (codes.Count > SearchIntentSchema.MaxUnresolved)
            {
                throw Invalid("too_many_unresolved");
            }

            if (codes.Any(code => code is null || !SearchIntentSchema.UnresolvedCodes.ContainsKey(code)))
            {
                throw Invalid("unknown_unresolved_code");
            }
        }

        if (intent.City is { Length: > 100 } || intent.Date is { Length: > 32 })
        {
            throw Invalid("value_too_long");
        }

        return intent;
    }

    /// <summary>
    /// The serializer keeps the last of two equal keys, so <c>{"city":"Madrid","city":"Bogota"}</c>
    /// would pass with whichever value came last; schema JSON never repeats a key.
    /// </summary>
    private static void RefuseDuplicateFields(string text)
    {
        var reader = new Utf8JsonReader(System.Text.Encoding.UTF8.GetBytes(text), new JsonReaderOptions
        {
            CommentHandling = JsonCommentHandling.Disallow,
            AllowTrailingCommas = false,
        });
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 && !seen.Add(reader.GetString()!))
            {
                throw Invalid("duplicate_field");
            }
        }
    }

    private static DomainException Invalid(string reason) =>
        new("model_output_invalid", $"The model's answer did not match {SearchIntentSchema.Version} ({reason}).");
}

/// <summary>Filters a guest can review and edit before searching. Null = not set.</summary>
public sealed record SearchIntentFilters(string? City, DateOnly? Date, int? Guests);

/// <summary>Something the guest asked for that did not become a filter.</summary>
public sealed record SearchIntentNote(string Field, string Code, string Message);

/// <summary>How a relative date word became a calendar date, so the guest can check it.</summary>
public sealed record SearchDateResolution(string Input, DateOnly Value, DateOnly Today, string TimeZoneId, string Rule);

public sealed record SearchIntentResult(
    SearchIntentFilters Filters,
    IReadOnlyList<SearchIntentNote> Unresolved,
    SearchDateResolution? DateResolution);

/// <summary>
/// Turns a <see cref="ModelSearchIntent"/> into filters with fixed rules; the
/// model never decides what a date word means or whether a city exists.
/// <list type="bullet">
/// <item>City: kept only when it equals a city with published venues (case and accents ignored), in that city's spelling.</item>
/// <item>Guests: whole number 1–1000.</item>
/// <item>Date: <c>YYYY-MM-DD</c> or a <see cref="SearchIntentSchema.DateKeywords">keyword</see>, read in the guest's timezone.
/// A weekday is the next such day on or after today (today counts); <c>weekend</c> is the next Saturday on or after today
/// (a Sunday counts as this weekend's Sunday). The date must fall between today and <c>latestDate</c>.</item>
/// </list>
/// Anything dropped becomes an unresolved note instead of an error.
/// </summary>
public static class SearchIntentResolver
{
    public static SearchIntentResult Resolve(
        ModelSearchIntent intent,
        IReadOnlyCollection<string> knownCities,
        DateOnly today,
        DateOnly latestDate,
        string timeZoneId)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(knownCities);

        var notes = new List<SearchIntentNote>();

        string? city = null;
        if (!string.IsNullOrWhiteSpace(intent.City))
        {
            var wanted = Fold(intent.City);
            city = knownCities.FirstOrDefault(known => Fold(known) == wanted);
            if (city is null)
            {
                notes.Add(new("city", "city_unknown", "No published venue is in that city, so the city was left open."));
            }
        }

        int? guests = null;
        if (intent.Guests is { } party)
        {
            if (party is >= SearchIntentSchema.MinGuests and <= SearchIntentSchema.MaxGuests)
            {
                guests = party;
            }
            else
            {
                notes.Add(new(
                    "guests",
                    "guests_out_of_range",
                    $"The party size must be {SearchIntentSchema.MinGuests}–{SearchIntentSchema.MaxGuests} guests, so it was left open."));
            }
        }

        DateOnly? date = null;
        SearchDateResolution? resolution = null;
        if (!string.IsNullOrWhiteSpace(intent.Date))
        {
            var input = intent.Date.Trim();
            var resolved = ResolveDate(input, today, out var rule);
            if (resolved is null)
            {
                notes.Add(new("date", "date_invalid", "The date couldn't be read, so it was left open."));
            }
            else if (resolved < today)
            {
                notes.Add(new("date", "date_in_past", "That date has already passed, so it was left open."));
            }
            else if (resolved > latestDate)
            {
                notes.Add(new("date", "date_too_far", "Search looks at most a year ahead, so the date was left open."));
            }
            else
            {
                date = resolved;
                if (rule is not null)
                {
                    resolution = new(input, resolved.Value, today, timeZoneId, rule);
                }
            }
        }

        foreach (var code in (intent.Unresolved ?? []).Distinct(StringComparer.Ordinal))
        {
            // A model that couldn't place the date while also giving one: the given date wins.
            if (code == "date_ambiguous" && date is not null)
            {
                continue;
            }

            notes.Add(new(FieldOf(code), code, SearchIntentSchema.UnresolvedCodes[code]));
        }

        return new(new(city, date, guests), notes, resolution);
    }

    /// <summary>The calendar date for <paramref name="input"/>; <paramref name="rule"/> is set for keywords only.</summary>
    public static DateOnly? ResolveDate(string input, DateOnly today, out string? rule)
    {
        rule = null;
        if (input.Length == 10
            && DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var exact))
        {
            return exact;
        }

        switch (input)
        {
            case "today":
                rule = "today in your timezone";
                return today;
            case "tomorrow":
                rule = "the day after today in your timezone";
                return today.AddDays(1);
            case "day_after_tomorrow":
                rule = "two days after today in your timezone";
                return today.AddDays(2);
            case "weekend":
                rule = today.DayOfWeek == DayOfWeek.Sunday
                    ? "this weekend: today, since it is Sunday"
                    : "the next Saturday on or after today";
                return today.DayOfWeek == DayOfWeek.Sunday ? today : Next(today, DayOfWeek.Saturday);
        }

        if (!IsWeekdayKeyword(input, out var weekday))
        {
            return null;
        }

        rule = $"the next {CultureInfo.InvariantCulture.TextInfo.ToTitleCase(input)} on or after today (today counts)";
        return Next(today, weekday);
    }

    private static bool IsWeekdayKeyword(string input, out DayOfWeek weekday)
    {
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            if (string.Equals(input, day.ToString().ToLowerInvariant(), StringComparison.Ordinal))
            {
                weekday = day;
                return true;
            }
        }

        weekday = default;
        return false;
    }

    private static DateOnly Next(DateOnly from, DayOfWeek day) =>
        from.AddDays(((int)day - (int)from.DayOfWeek + 7) % 7);

    private static string FieldOf(string code) => code switch
    {
        "location_vague" => "city",
        "date_ambiguous" => "date",
        "price_not_supported" => "price",
        "accessibility_not_supported" => "accessibility",
        "time_of_day_not_supported" => "time",
        "venue_type_not_supported" => "venueType",
        "amenity_not_supported" => "amenities",
        _ => "query",
    };

    private static string Fold(string value) => Text.FoldForComparison(value);
}
