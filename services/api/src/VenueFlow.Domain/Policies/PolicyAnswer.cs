using System.Text.Json;
using System.Text.RegularExpressions;

namespace VenueFlow.Domain.Policies;

/// <summary>What the model returned (schema <see cref="PolicyAnswerSchema.Version"/>), before the citation check.</summary>
public sealed record ModelPolicyAnswer(string Answer, bool NoAnswer);

/// <summary>Outcome of <see cref="PolicyCitations.Check"/>.</summary>
public sealed record PolicyAnswerCheck(bool Valid, string? Problem, IReadOnlyList<int> CitedSourceIds)
{
    public static PolicyAnswerCheck Refused(string problem) => new(false, problem, []);
}

public static class PolicyAnswerSchema
{
    public const string Version = "policy-answer-v1";

    public const int MaxAnswerLength = 1_200;

    public const int MaxSentences = 8;

    public const int MaxQuestionLength = 300;
}

/// <summary>
/// Reads the model's JSON strictly: exactly <c>answer</c> (string) and
/// <c>noAnswer</c> (boolean), no other or repeated fields. Anything else is
/// <c>model_output_invalid</c>.
/// </summary>
public static class ModelPolicyAnswerReader
{
    public static ModelPolicyAnswer Read(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 8_000)
        {
            throw Invalid();
        }

        try
        {
            using var document = JsonDocument.Parse(text);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid();
            }

            var seen = new HashSet<string>(StringComparer.Ordinal);
            string? answer = null;
            bool? noAnswer = null;
            foreach (var property in root.EnumerateObject())
            {
                if (!seen.Add(property.Name))
                {
                    throw Invalid();
                }

                switch (property.Name)
                {
                    case "answer" when property.Value.ValueKind == JsonValueKind.String:
                        answer = property.Value.GetString();
                        break;
                    case "noAnswer" when property.Value.ValueKind is JsonValueKind.True or JsonValueKind.False:
                        noAnswer = property.Value.GetBoolean();
                        break;
                    default:
                        throw Invalid();
                }
            }

            return answer is null || noAnswer is null ? throw Invalid() : new ModelPolicyAnswer(answer.Trim(), noAnswer.Value);
        }
        catch (JsonException)
        {
            throw Invalid();
        }
    }

    private static DomainException Invalid() =>
        new("model_output_invalid", "The policy answer did not match the expected format.");
}

/// <summary>
/// The citation check every answer passes before a guest sees it. An answer is
/// shown only when:
/// <list type="bullet">
/// <item>it is non-empty, at most <see cref="PolicyAnswerSchema.MaxAnswerLength"/> characters and <see cref="PolicyAnswerSchema.MaxSentences"/> sentences;</item>
/// <item>every sentence (text up to <c>.</c>, <c>!</c> or <c>?</c> before a capital letter or digit, or up to a marker) ends with a marker <c>[n]</c> (optionally followed by the full stop), and every <c>n</c> is one of the retrieved sources;</item>
/// <item>there are no other square brackets (forged or malformed markers);</item>
/// <item>every number in a sentence appears as a number in one of the sources that sentence cites;</item>
/// <item>it contains no link or markup: no <c>://</c>, <c>www.</c>, <c>mailto:</c>/<c>javascript:</c>,
/// e-mail address, bare domain name or angle bracket;</item>
/// <item>it contains no invisible format or control characters (zero-width, bidirectional overrides),
/// which could hide or reorder text the guest reads;</item>
/// <item>it has no look-alike brackets (full-width or CJK) that could pass for a marker.</item>
/// </list>
/// Otherwise the guest gets the no-answer fallback with the sources to read.
/// </summary>
public static partial class PolicyCitations
{
    public static PolicyAnswerCheck Check(string? answer, IReadOnlyDictionary<int, string> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        var text = answer?.Trim() ?? string.Empty;
        if (text.Length == 0)
        {
            return PolicyAnswerCheck.Refused("empty_answer");
        }

        if (text.Length > PolicyAnswerSchema.MaxAnswerLength)
        {
            return PolicyAnswerCheck.Refused("answer_too_long");
        }

        if (text.Any(character => char.GetUnicodeCategory(character) is System.Globalization.UnicodeCategory.Format
                || (char.IsControl(character) && character != '\n')))
        {
            return PolicyAnswerCheck.Refused("hidden_characters");
        }

        if (text.Contains("://", StringComparison.Ordinal) || text.Contains('<') || text.Contains('>') || LinkLike().IsMatch(text))
        {
            return PolicyAnswerCheck.Refused("markup_or_link");
        }

        // Remove the valid markers; any bracket left over (or a look-alike) is forged or malformed.
        if (Marker().Replace(text, string.Empty).IndexOfAny(['[', ']', '［', '］', '【', '】', '〔', '〕', '⟦', '⟧']) >= 0)
        {
            return PolicyAnswerCheck.Refused("malformed_citation");
        }

        var cited = new SortedSet<int>();
        var sentenceCount = 0;
        foreach (var sentence in SentenceBreak().Split(text).Where(part => part.Length > 0))
        {
            var markers = Marker().Matches(sentence);
            var ids = new List<int>();
            foreach (Match marker in markers)
            {
                var id = int.Parse(marker.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                if (!sources.ContainsKey(id))
                {
                    return PolicyAnswerCheck.Refused("unknown_source");
                }

                ids.Add(id);
            }

            var claims = Marker().Replace(sentence, " ");
            if (claims.Trim().Trim('.', '!', '?', ' ').Length == 0)
            {
                // Only markers (for example the second of "[1] [2]."): nothing new is claimed.
                cited.UnionWith(ids);
                continue;
            }

            if (++sentenceCount > PolicyAnswerSchema.MaxSentences)
            {
                return PolicyAnswerCheck.Refused("too_many_sentences");
            }

            if (!TrailingMarker().IsMatch(sentence))
            {
                return PolicyAnswerCheck.Refused("uncited_sentence");
            }

            var citedNumbers = ids.SelectMany(id => Number().Matches(sources[id]).Select(match => Canonical(match.Value)))
                .ToHashSet(StringComparer.Ordinal);
            if (Number().Matches(claims).Any(match => !citedNumbers.Contains(Canonical(match.Value))))
            {
                return PolicyAnswerCheck.Refused("unsupported_number");
            }

            cited.UnionWith(ids);
        }

        if (cited.Count == 0)
        {
            return PolicyAnswerCheck.Refused("uncited_sentence");
        }

        return new PolicyAnswerCheck(true, null, cited.ToList());
    }

    // "07" and "7" are the same claim; "7,5" and "7.5" too.
    private static string Canonical(string number)
    {
        var unified = number.Replace(',', '.');
        var trimmed = unified.TrimStart('0');
        return trimmed.Length == 0 || trimmed[0] == '.' ? "0" + trimmed : trimmed;
    }

    [GeneratedRegex(@"\[(\d{1,2})\]")]
    private static partial Regex Marker();

    [GeneratedRegex(@"\[\d{1,2}\]\s*[.!?]?$")]
    private static partial Regex TrailingMarker();

    // After terminal punctuation followed by the start of a new sentence (capital
    // letter, digit, opening quote/bracket), or after a marker. "9 a.m. and" stays one sentence.
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[\p{Lu}\d¿¡""(])|(?<=\])\s+(?=\S)")]
    private static partial Regex SentenceBreak();

    // www., a script/mail URI scheme, an e-mail address or a bare domain ("evil.example",
    // "pay.me/now"). Abbreviations such as "a.m." or "e.g." have one letter before the dot and don't match.
    [GeneratedRegex(@"(?i:\bwww\.|\b(?:mailto|javascript|vbscript):)|[\w.+-]+@[\w-]+\.\w|\b[\p{L}\d-]{2,}(?:\.[\p{L}\d-]+)*\.\p{Ll}{2,}\b")]
    private static partial Regex LinkLike();

    [GeneratedRegex(@"\d+(?:[.,]\d+)?")]
    private static partial Regex Number();
}
