using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using VenueFlow.Domain.Search;

namespace VenueFlow.Infrastructure.Search;

/// <summary>
/// Deterministic stand-in for a language model (<c>Ai:Provider=mock</c>): reads
/// English and Spanish keywords from the guest sentence and answers with
/// schema-shaped JSON, the same way a hosted model is asked to. Same input,
/// same answer; no network, no cost. It only knows the cities it is given in the
/// allowed-values message.
/// </summary>
public sealed partial class MockIntentChatClient : IChatClient
{
    public const string ModelId = "mock-intent-v1";

    private static readonly (string Keyword, string[] Words)[] DateWords =
    [
        ("day_after_tomorrow", ["day after tomorrow", "pasado manana"]),
        ("tomorrow", ["tomorrow", "manana"]),
        ("today", ["today", "tonight", "hoy"]),
        ("weekend", ["weekend", "fin de semana"]),
        ("monday", ["monday", "lunes"]),
        ("tuesday", ["tuesday", "martes"]),
        ("wednesday", ["wednesday", "miercoles"]),
        ("thursday", ["thursday", "jueves"]),
        ("friday", ["friday", "viernes"]),
        ("saturday", ["saturday", "sabado"]),
        ("sunday", ["sunday", "domingo"]),
    ];

    private static readonly (string Code, string[] Words)[] UnresolvedWords =
    [
        ("location_vague", ["near", "downtown", "neighbourhood", "neighborhood", "city centre", "city center", "cerca", "barrio", "centro"]),
        ("price_not_supported", ["budget", "cheap", "under", "less than", "max price", "eur", "usd", "cop", "presupuesto", "barato", "menos de"]),
        ("accessibility_not_supported", ["wheelchair", "step-free", "step free", "accessible", "accessibility", "ramp", "elevator", "lift", "silla de ruedas", "accesible", "rampa", "ascensor"]),
        ("time_of_day_not_supported", ["morning", "afternoon", "evening", "night", "noon", "por la manana", "tarde", "noche", "mediodia"]),
        ("venue_type_not_supported", ["studio", "workshop", "coworking", "meeting room", "office", "loft", "auditorium", "estudio", "taller", "sala", "oficina"]),
        ("amenity_not_supported", ["projector", "wifi", "wi-fi", "whiteboard", "kitchen", "parking", "screen", "proyector", "tablero", "cocina", "parqueadero"]),
    ];

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();

        var list = messages.ToList();
        var query = list.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
        var allowed = ReadAllowedValues(list);
        var intent = Extract(query, allowed.KnownCities);
        var json = JsonSerializer.Serialize(intent, JsonSerializerOptions.Web);

        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, json))
        {
            ModelId = ModelId,
            Usage = new UsageDetails { InputTokenCount = 0, OutputTokenCount = 0 },
        });
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }

    /// <summary>The keyword reading, exposed for tests and the evaluation set.</summary>
    public static ModelSearchIntent Extract(string query, IReadOnlyCollection<string> knownCities)
    {
        var text = " " + Fold(query) + " ";

        string? city = knownCities
            .OrderByDescending(known => known.Length)
            .FirstOrDefault(known => ContainsWords(text, Fold(known)));

        int? guests = null;
        var party = GuestsPattern().Match(text);
        if (party.Success && int.TryParse(party.Groups["n"].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var count))
        {
            guests = count;
        }

        string? date = null;
        var iso = IsoDatePattern().Match(text);
        if (iso.Success)
        {
            date = iso.Value;
        }
        else
        {
            // "por la mañana" is a time of day, not tomorrow.
            var dateText = text.Replace(" por la manana ", " ", StringComparison.Ordinal);
            date = DateWords.FirstOrDefault(entry => entry.Words.Any(word => ContainsWords(dateText, word))).Keyword;
        }

        var unresolved = UnresolvedWords
            .Where(entry => entry.Words.Any(word => ContainsWords(text, word)))
            .Select(entry => entry.Code)
            .ToList();
        if (CurrencySignPattern().IsMatch(query) && !unresolved.Contains("price_not_supported"))
        {
            unresolved.Add("price_not_supported");
        }

        if (ClockTimePattern().IsMatch(text) && !unresolved.Contains("time_of_day_not_supported"))
        {
            unresolved.Add("time_of_day_not_supported");
        }

        return new ModelSearchIntent(
            city,
            guests,
            date,
            unresolved.Take(SearchIntentSchema.MaxUnresolved).ToList());
    }

    private static SearchIntentPrompt.AllowedValues ReadAllowedValues(IEnumerable<ChatMessage> messages)
    {
        var text = messages
            .Where(message => message.Role == ChatRole.System)
            .Select(message => message.Text)
            .FirstOrDefault(content => content.StartsWith(SearchIntentPrompt.AllowedValuesPrefix, StringComparison.Ordinal));
        if (text is null)
        {
            return new([], SearchIntentSchema.DateKeywords, []);
        }

        return JsonSerializer.Deserialize<SearchIntentPrompt.AllowedValues>(
                   text[SearchIntentPrompt.AllowedValuesPrefix.Length..],
                   JsonSerializerOptions.Web)
               ?? new([], SearchIntentSchema.DateKeywords, []);
    }

    private static bool ContainsWords(string paddedText, string words)
    {
        var index = paddedText.IndexOf(words, StringComparison.Ordinal);
        while (index >= 0)
        {
            var before = paddedText[index - 1];
            var afterIndex = index + words.Length;
            var after = afterIndex < paddedText.Length ? paddedText[afterIndex] : ' ';
            if (!char.IsLetterOrDigit(before) && !char.IsLetterOrDigit(after))
            {
                return true;
            }

            index = paddedText.IndexOf(words, index + 1, StringComparison.Ordinal);
        }

        return false;
    }

    private static string Fold(string value)
    {
        var decomposed = value.ToLowerInvariant().Normalize(NormalizationForm.FormD);
        var builder = new StringBuilder(decomposed.Length);
        foreach (var character in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            builder.Append(char.IsWhiteSpace(character) ? ' ' : character);
        }

        return builder.ToString().Normalize(NormalizationForm.FormC);
    }

    [GeneratedRegex(@"(?:\b(?<n>\d{1,7})\s*(?:people|persons|person|guests|guest|attendees|participants|pax|personas|persona|invitados|asistentes)\b)|(?:\b(?:for|para)\s+(?<n>\d{1,7})\b(?![-:/]|\s*(?:am|pm)\b))", RegexOptions.CultureInvariant)]
    private static partial Regex GuestsPattern();

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex IsoDatePattern();

    [GeneratedRegex(@"[€$£]", RegexOptions.CultureInvariant)]
    private static partial Regex CurrencySignPattern();

    [GeneratedRegex(@"\b\d{1,2}(?::\d{2})?\s*(?:am|pm)\b|\b\d{1,2}:\d{2}\b", RegexOptions.CultureInvariant)]
    private static partial Regex ClockTimePattern();
}
