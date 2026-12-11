using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using VenueFlow.Domain.Policies;

namespace VenueFlow.Infrastructure.Policies;

/// <summary>
/// Deterministic stand-in for the answer model (<c>Ai:Provider=mock</c>): from
/// each of the two best sources it copies the one sentence sharing the most
/// words with the question and cites it. It never paraphrases, so its answers
/// are only as good as the passages; with no shared words it says it can't
/// answer. Same input, same output; no network.
/// </summary>
public sealed partial class MockPolicyChatClient : IChatClient
{
    public const string ModelId = "mock-policy-extractive-v1";

    private const int MaxSentenceLength = 280;

    public Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(messages);
        cancellationToken.ThrowIfCancellationRequested();

        var list = messages.ToList();
        var question = list.LastOrDefault(message => message.Role == ChatRole.User)?.Text ?? string.Empty;
        var sourcesText = list
            .Where(message => message.Role == ChatRole.System)
            .Select(message => message.Text)
            .FirstOrDefault(text => text.StartsWith(PolicyAnswerPrompt.SourcesPrefix, StringComparison.Ordinal));
        var sources = sourcesText is null
            ? []
            : JsonSerializer.Deserialize<List<PolicyAnswerPrompt.PromptSource>>(
                sourcesText[PolicyAnswerPrompt.SourcesPrefix.Length..],
                JsonSerializerOptions.Web) ?? [];

        var answer = Compose(question, sources);
        var json = JsonSerializer.Serialize(new { answer, noAnswer = answer.Length == 0 });
        return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, json))
        {
            ModelId = ModelId,
            Usage = new UsageDetails { InputTokenCount = 0, OutputTokenCount = 0 },
        });
    }

    /// <summary>The extractive answer; empty when no source sentence shares a word with the question.</summary>
    public static string Compose(string question, IReadOnlyList<PolicyAnswerPrompt.PromptSource> sources)
    {
        var questionTerms = PolicyTerms.SetOf(question);
        var picked = new List<string>();
        foreach (var source in sources)
        {
            var best = Sentences(source.Text)
                .Select(sentence => (sentence, overlap: PolicyTerms.SetOf(sentence).Count(questionTerms.Contains)))
                .Where(item => item.overlap > 0)
                .OrderByDescending(item => item.overlap)
                .Select(item => item.sentence)
                .FirstOrDefault();
            if (best is not null && !picked.Any(sentence => sentence.StartsWith(best, StringComparison.Ordinal)))
            {
                picked.Add($"{best} [{source.Id}].");
            }

            if (picked.Count == 2)
            {
                break;
            }
        }

        return string.Join(" ", picked);
    }

    // Plain sentences of a passage: list markers dropped, no brackets, links or markup,
    // trailing full stop removed (the marker goes before it).
    private static IEnumerable<string> Sentences(string text)
    {
        foreach (var raw in text.Split('\n').SelectMany(line => SentenceEnd().Split(line)))
        {
            var sentence = ListMarker().Replace(raw.Trim(), string.Empty).Trim().TrimEnd('.', '!', '?', ';', ':').Trim();
            if (sentence.Length is 0 or > MaxSentenceLength
                || sentence.IndexOfAny(['[', ']', '<', '>']) >= 0
                || sentence.Contains("://", StringComparison.Ordinal))
            {
                continue;
            }

            yield return sentence;
        }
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

    // Same sentence boundary as the citation check: punctuation, space, new sentence start.
    [GeneratedRegex(@"(?<=[.!?])\s+(?=[\p{Lu}\d¿¡""(])")]
    private static partial Regex SentenceEnd();

    [GeneratedRegex(@"^(?:[-*•]\s+|\d+[.)]\s+)+")]
    private static partial Regex ListMarker();
}
