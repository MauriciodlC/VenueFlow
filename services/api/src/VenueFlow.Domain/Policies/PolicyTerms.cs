using System.Text;

namespace VenueFlow.Domain.Policies;

/// <summary>
/// Search terms of a question or passage (rules <see cref="Version"/>):
/// lower-case without accents, split on anything that isn't a letter or digit,
/// common English and Spanish function words (and "venue", which every policy is about) dropped, a plural <c>s</c> /
/// <c>ies</c> folded. Used by keyword retrieval, the mock embedder and the mock
/// answer writer, so they all agree on what "the same word" means.
/// </summary>
public static class PolicyTerms
{
    public const string Version = "policy-terms.v1";

    private static readonly HashSet<string> StopWords = new(StringComparer.Ordinal)
    {
        "a", "an", "and", "are", "as", "at", "be", "by", "can", "do", "does", "for", "from", "has", "have",
        "how", "i", "if", "in", "into", "is", "it", "its", "me", "my", "of", "on", "or", "our", "so", "that",
        "the", "their", "them", "there", "this", "to", "up", "us", "was", "we", "what", "when", "where",
        "which", "who", "why", "will", "with", "you", "your", "any", "all", "am", "than", "then",
        "el", "la", "los", "las", "de", "del", "y", "en", "un", "una", "que", "se", "por", "con", "para",
        "es", "al", "lo", "como", "mas", "pero", "sus", "su",
        "venue", "place", "please", "lugar",
    };

    /// <summary>Terms in order of appearance (duplicates kept).</summary>
    public static IReadOnlyList<string> Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var folded = Text.FoldForComparison(text);
        var terms = new List<string>();
        var current = new StringBuilder();
        foreach (var character in folded)
        {
            if (char.IsLetterOrDigit(character))
            {
                current.Append(character);
                continue;
            }

            Take(current, terms);
        }

        Take(current, terms);
        return terms;
    }

    /// <summary>Distinct terms.</summary>
    public static IReadOnlySet<string> SetOf(string text) => Of(text).ToHashSet(StringComparer.Ordinal);

    private static void Take(StringBuilder current, List<string> terms)
    {
        if (current.Length == 0)
        {
            return;
        }

        var word = current.ToString();
        current.Clear();
        if (StopWords.Contains(word) || (word.Length < 2 && !char.IsDigit(word[0])))
        {
            return;
        }

        terms.Add(Stem(word));
    }

    private static string Stem(string word)
    {
        if (word.All(char.IsDigit))
        {
            return word;
        }

        if (word.Length > 4 && word.EndsWith("ies", StringComparison.Ordinal))
        {
            return word[..^3] + "y";
        }

        if (word.Length > 3 && word.EndsWith('s') && !word.EndsWith("ss", StringComparison.Ordinal))
        {
            return word[..^1];
        }

        return word;
    }
}
