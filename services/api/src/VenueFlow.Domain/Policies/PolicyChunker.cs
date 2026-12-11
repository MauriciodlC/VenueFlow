using System.Text;

namespace VenueFlow.Domain.Policies;

/// <summary>A passage before it is stored: an exact slice of the normalized body.</summary>
public sealed record PolicyChunkDraft(int Ordinal, string? Heading, int Start, string Text);

/// <summary>
/// Splits a policy body into passages for retrieval (rules
/// <see cref="Version"/>). Lines starting with <c>#</c>, <c>##</c> or <c>###</c>
/// are headings: they start a new passage and are carried as its heading.
/// Paragraphs (separated by blank lines) under one heading are packed together
/// up to <see cref="MaxChunkLength"/> characters; a longer paragraph is cut at
/// the last sentence end, else the last space, else exactly at the limit
/// (never inside a surrogate pair). Each passage is an exact slice of the body,
/// so its offsets can highlight it in the original text.
/// </summary>
public static class PolicyChunker
{
    public const string Version = "policy-chunker.v1";

    public const int MaxChunkLength = 700;

    public const int MaxChunks = 200;

    /// <summary>LF line ends, NFC, no trailing spaces, at most one blank line in a row, trimmed.</summary>
    public static string Normalize(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n')
            .Normalize(NormalizationForm.FormC)
            .Split('\n');
        var builder = new StringBuilder(body.Length);
        var blank = 0;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            if (line.Length == 0)
            {
                blank++;
                continue;
            }

            if (builder.Length > 0)
            {
                builder.Append(blank > 0 ? "\n\n" : "\n");
            }

            builder.Append(line);
            blank = 0;
        }

        return builder.ToString().Trim();
    }

    /// <summary>Passages of an already <see cref="Normalize">normalized</see> body, in order.</summary>
    public static IReadOnlyList<PolicyChunkDraft> Chunk(string body)
    {
        ArgumentNullException.ThrowIfNull(body);
        var chunks = new List<PolicyChunkDraft>();
        string? heading = null;
        int? packStart = null;
        var packEnd = 0;

        void Flush()
        {
            if (packStart is { } start)
            {
                Add(chunks, heading, body, start, packEnd);
            }

            packStart = null;
        }

        var position = 0;
        while (position < body.Length)
        {
            var lineEnd = body.IndexOf('\n', position);
            if (lineEnd < 0)
            {
                lineEnd = body.Length;
            }

            var line = body[position..lineEnd];
            if (HeadingText(line) is { } text)
            {
                Flush();
                heading = text.Length > VenuePolicyChunk.HeadingMaxLength ? text[..VenuePolicyChunk.HeadingMaxLength].TrimEnd() : text;
                position = lineEnd + 1;
                continue;
            }

            if (line.Length == 0)
            {
                position = lineEnd + 1;
                continue;
            }

            // A paragraph runs until a blank line, a heading or the end.
            var paragraphStart = position;
            var paragraphEnd = lineEnd;
            var next = lineEnd + 1;
            while (next < body.Length)
            {
                var end = body.IndexOf('\n', next);
                if (end < 0)
                {
                    end = body.Length;
                }

                var candidate = body[next..end];
                if (candidate.Length == 0 || HeadingText(candidate) is not null)
                {
                    break;
                }

                paragraphEnd = end;
                next = end + 1;
            }

            if (paragraphEnd - paragraphStart > MaxChunkLength)
            {
                Flush();
                foreach (var (start, end) in SplitLong(body, paragraphStart, paragraphEnd))
                {
                    Add(chunks, heading, body, start, end);
                }
            }
            else if (packStart is { } current && paragraphEnd - current <= MaxChunkLength)
            {
                packEnd = paragraphEnd;
            }
            else
            {
                Flush();
                packStart = paragraphStart;
                packEnd = paragraphEnd;
            }

            position = paragraphEnd + 1;
        }

        Flush();
        if (chunks.Count > MaxChunks)
        {
            throw new DomainException("body_too_many_passages", $"The policy splits into more than {MaxChunks} passages. Shorten it.");
        }

        if (chunks.Count == 0)
        {
            throw new DomainException("body_required", "The policy needs some text under its headings.");
        }

        return chunks;
    }

    private static void Add(List<PolicyChunkDraft> chunks, string? heading, string body, int start, int end) =>
        chunks.Add(new PolicyChunkDraft(chunks.Count, heading, start, body[start..end]));

    private static string? HeadingText(string line)
    {
        var hashes = 0;
        while (hashes < line.Length && line[hashes] == '#')
        {
            hashes++;
        }

        if (hashes is < 1 or > 3 || hashes >= line.Length || line[hashes] != ' ')
        {
            return null;
        }

        var text = line[(hashes + 1)..].Trim();
        return text.Length == 0 ? null : text;
    }

    private static IEnumerable<(int Start, int End)> SplitLong(string body, int start, int end)
    {
        while (end - start > MaxChunkLength)
        {
            var limit = start + MaxChunkLength;
            var cut = LastBreak(body, start, limit);
            yield return (start, cut);
            start = cut;
            while (start < end && char.IsWhiteSpace(body[start]))
            {
                start++;
            }
        }

        if (start < end)
        {
            yield return (start, end);
        }
    }

    // The end (exclusive) of the piece that starts at `start` and may not pass `limit`.
    private static int LastBreak(string body, int start, int limit)
    {
        var minimum = start + (MaxChunkLength / 2);
        for (var index = limit - 1; index > minimum; index--)
        {
            if (body[index - 1] is '.' or '!' or '?' && char.IsWhiteSpace(body[index]))
            {
                return index;
            }
        }

        for (var index = limit - 1; index > minimum; index--)
        {
            if (char.IsWhiteSpace(body[index]))
            {
                return index;
            }
        }

        return char.IsHighSurrogate(body[limit - 1]) ? limit - 1 : limit;
    }
}
