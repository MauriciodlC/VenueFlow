using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using VenueFlow.Domain.Policies;

namespace VenueFlow.Infrastructure.Policies;

/// <summary>
/// Deterministic stand-in embedding model (<c>mock-hash-v1</c>, 256 numbers):
/// each <see cref="PolicyTerms">term</see> is hashed to a slot and a sign,
/// weighted 1 + ln(count), and the vector is scaled to length 1. Texts sharing
/// words point the same way; it knows no synonyms. No network, no cost.
/// </summary>
public sealed class MockHashEmbeddingGenerator : IEmbeddingGenerator<string, Embedding<float>>
{
    public const string ModelId = "mock-hash-v1";

    public const int Dimensions = 256;

    public static float[] Embed(string text)
    {
        var vector = new float[Dimensions];
        foreach (var group in PolicyTerms.Of(text).GroupBy(term => term, StringComparer.Ordinal))
        {
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(group.Key));
            var slot = (int)(BitConverter.ToUInt32(hash, 0) % Dimensions);
            var sign = (hash[4] & 1) == 0 ? 1f : -1f;
            vector[slot] += sign * (1f + MathF.Log(group.Count()));
        }

        var norm = MathF.Sqrt(vector.Sum(value => value * value));
        if (norm > 0)
        {
            for (var index = 0; index < vector.Length; index++)
            {
                vector[index] /= norm;
            }
        }

        return vector;
    }

    public Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(
        IEnumerable<string> values,
        EmbeddingGenerationOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(values);
        cancellationToken.ThrowIfCancellationRequested();
        var embeddings = values.Select(value => new Embedding<float>(Embed(value)) { ModelId = ModelId });
        return Task.FromResult(new GeneratedEmbeddings<Embedding<float>>(embeddings));
    }

    public object? GetService(Type serviceType, object? serviceKey = null) =>
        serviceKey is null && serviceType.IsInstanceOfType(this) ? this : null;

    public void Dispose()
    {
    }
}

/// <summary>
/// Embeds policy passages and questions with the configured model, recorded on
/// every vector as <see cref="Model"/>. A failing or slow provider never blocks
/// publishing or answering: the caller gets null and falls back to keywords.
/// Logs carry the outcome and timing only, never the text.
/// </summary>
public sealed class PolicyEmbedder(
    IEmbeddingGenerator<string, Embedding<float>> generator,
    PolicyEmbedderSettings settings,
    ILogger<PolicyEmbedder> logger)
{
    public string Model => settings.Model;

    public async Task<IReadOnlyList<float[]>?> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(texts);
        if (texts.Count == 0)
        {
            return [];
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(settings.TimeoutSeconds));
        var started = Stopwatch.GetTimestamp();
        try
        {
            var generated = await generator.GenerateAsync(texts, cancellationToken: timeout.Token);
            var vectors = generated.Select(embedding => embedding.Vector.ToArray()).ToList();
            if (vectors.Count != texts.Count
                || vectors.Any(vector => vector.Length is 0 or > PolicyChunkEmbedding.MaxDimensions || vector.Any(value => !float.IsFinite(value))))
            {
                Log("invalid_vectors", started, texts.Count);
                return null;
            }

            Log("embedded", started, texts.Count);
            return vectors;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log("timeout", started, texts.Count);
            return null;
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Policy embedding provider failed with {ErrorType}.", error.GetType().Name);
            Log("provider_error", started, texts.Count);
            return null;
        }
    }

    private void Log(string outcome, long started, int count) =>
        logger.LogInformation(
            "Policy embeddings {Outcome} for {Count} text(s) with {Model} in {ElapsedMs} ms.",
            outcome,
            count,
            settings.Model,
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds);
}

/// <summary>The model name stored with each vector and how long one call may take.</summary>
public sealed record PolicyEmbedderSettings(string Model, int TimeoutSeconds);
