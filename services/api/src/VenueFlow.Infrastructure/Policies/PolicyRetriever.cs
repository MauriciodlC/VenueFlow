using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Policies;

/// <summary>A passage chosen for a question, numbered as the answer cites it.</summary>
public sealed record RetrievedPolicyPassage(
    int SourceId,
    Guid ChunkId,
    Guid VersionId,
    string Kind,
    string PolicyTitle,
    int Version,
    string? Heading,
    string Text,
    int Start,
    int Length,
    IReadOnlyList<string> MatchedTerms,
    double KeywordScore,
    double? Similarity,
    double Score);

/// <summary>What retrieval looked at and chose.</summary>
public sealed record PolicyRetrieval(
    IReadOnlyList<RetrievedPolicyPassage> Passages,
    int Candidates,
    string EmbeddingModel,
    bool UsedVectors);

/// <summary>
/// Finds the passages of one venue's current policy versions that bear on a
/// question (method <see cref="Method"/>). The venue filter is in every query
/// (passages, versions, policies and vectors all carry the venue id, tied
/// together by composite foreign keys), so another venue's text is never even
/// loaded. Candidates are scored by BM25 over <see cref="PolicyTerms"/> and by
/// cosine similarity against the stored vectors of the configured model, then
/// fused by reciprocal rank. A passage counts only if it shares enough words
/// with the question or is similar enough; with none the assistant answers
/// "not covered" without calling a model.
/// <para>
/// Vectors are stored as <c>real[]</c> and compared in the API over at most
/// <see cref="MaxCandidates"/> passages of a single venue; a pgvector column
/// and index only pay off once one venue has far more text than that.
/// </para>
/// </summary>
public sealed class PolicyRetriever(VenueFlowDbContext db, PolicyEmbedder embedder)
{
    public const string Method = "hybrid-bm25-cosine-rrf-v1";

    public const int MaxCandidates = 400;

    public const int TopK = 4;

    public const double MinSimilarity = 0.35;

    private const double K1 = 1.2;
    private const double B = 0.75;
    private const int RrfK = 60;

    public async Task<PolicyRetrieval> RetrieveAsync(Guid venueId, string question, CancellationToken cancellationToken)
    {
        var candidates = await (
                from chunk in db.VenuePolicyChunks
                join version in db.VenuePolicyVersions on chunk.VersionId equals version.Id
                join policy in db.VenuePolicies on version.PolicyId equals policy.Id
                where chunk.VenueId == venueId
                      && version.VenueId == venueId
                      && policy.VenueId == venueId
                      && version.Version == policy.CurrentVersion
                orderby policy.Kind, chunk.Ordinal
                select new Candidate(
                    chunk.Id,
                    version.Id,
                    policy.Kind,
                    version.Title,
                    version.Version,
                    chunk.Heading,
                    chunk.Text,
                    chunk.Start,
                    chunk.Length,
                    chunk.TextSha256))
            .AsNoTracking()
            .Take(MaxCandidates)
            .ToListAsync(cancellationToken);

        var queryTerms = PolicyTerms.SetOf(question);
        if (candidates.Count == 0 || queryTerms.Count == 0)
        {
            return new PolicyRetrieval([], candidates.Count, embedder.Model, UsedVectors: false);
        }

        var similarities = await SimilaritiesAsync(venueId, question, candidates, cancellationToken);
        var documents = candidates
            .Select(candidate => PolicyTerms.Of($"{candidate.Title}\n{candidate.Heading}\n{candidate.Text}"))
            .ToList();
        var averageLength = documents.Average(terms => (double)terms.Count);
        var documentFrequency = queryTerms.ToDictionary(
            term => term,
            term => documents.Count(terms => terms.Contains(term, StringComparer.Ordinal)),
            StringComparer.Ordinal);

        var scored = new List<(Candidate Candidate, IReadOnlyList<string> Matched, double Keyword, double? Similarity)>();
        for (var index = 0; index < candidates.Count; index++)
        {
            var terms = documents[index];
            var counts = terms.GroupBy(term => term, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            var matched = queryTerms.Where(counts.ContainsKey).Order(StringComparer.Ordinal).ToList();
            var keyword = 0.0;
            foreach (var term in matched)
            {
                var df = documentFrequency[term];
                var idf = Math.Log(1 + ((candidates.Count - df + 0.5) / (df + 0.5)));
                var tf = counts[term];
                keyword += idf * (tf * (K1 + 1)) / (tf + (K1 * (1 - B + (B * terms.Count / Math.Max(averageLength, 1)))));
            }

            double? similarity = similarities?.GetValueOrDefault(candidates[index].ChunkId);
            if (IsRelevant(matched.Count, queryTerms.Count, similarity))
            {
                scored.Add((candidates[index], matched, keyword, similarity));
            }
        }

        var keywordRank = Ranks(scored.Select(item => item.Keyword).ToList());
        var vectorRank = Ranks(scored.Select(item => item.Similarity ?? double.MinValue).ToList());
        var passages = scored
            .Select((item, index) => (
                item,
                fused: (1.0 / (RrfK + keywordRank[index])) + (item.Similarity is null ? 0 : 1.0 / (RrfK + vectorRank[index]))))
            .OrderByDescending(entry => entry.fused)
            .ThenBy(entry => entry.item.Candidate.Kind, StringComparer.Ordinal)
            .ThenBy(entry => entry.item.Candidate.Start)
            .Take(TopK)
            .Select((entry, rank) => new RetrievedPolicyPassage(
                rank + 1,
                entry.item.Candidate.ChunkId,
                entry.item.Candidate.VersionId,
                entry.item.Candidate.Kind,
                entry.item.Candidate.Title,
                entry.item.Candidate.Version,
                entry.item.Candidate.Heading,
                entry.item.Candidate.Text,
                entry.item.Candidate.Start,
                entry.item.Candidate.Length,
                entry.item.Matched,
                Math.Round(entry.item.Keyword, 4),
                entry.item.Similarity is { } value ? Math.Round(value, 4) : null,
                Math.Round(entry.fused, 6)))
            .ToList();

        return new PolicyRetrieval(passages, candidates.Count, embedder.Model, UsedVectors: similarities is not null);
    }

    /// <summary>
    /// Enough overlap to be worth showing: one shared word when the question has
    /// one or two, else at least two; or a vector similarity of <see cref="MinSimilarity"/>.
    /// </summary>
    public static bool IsRelevant(int matchedTerms, int queryTerms, double? similarity) =>
        matchedTerms >= (queryTerms <= 2 ? 1 : 2) || similarity >= MinSimilarity;

    public static double Cosine(float[] left, float[] right)
    {
        if (left.Length != right.Length)
        {
            return 0;
        }

        double dot = 0, leftNorm = 0, rightNorm = 0;
        for (var index = 0; index < left.Length; index++)
        {
            dot += left[index] * right[index];
            leftNorm += left[index] * left[index];
            rightNorm += right[index] * right[index];
        }

        return leftNorm == 0 || rightNorm == 0 ? 0 : dot / Math.Sqrt(leftNorm * rightNorm);
    }

    private async Task<Dictionary<Guid, double>?> SimilaritiesAsync(
        Guid venueId,
        string question,
        List<Candidate> candidates,
        CancellationToken cancellationToken)
    {
        var chunkIds = candidates.Select(candidate => candidate.ChunkId).ToList();
        var stored = await db.PolicyChunkEmbeddings
            .AsNoTracking()
            .Where(embedding => embedding.VenueId == venueId && embedding.Model == embedder.Model && chunkIds.Contains(embedding.ChunkId))
            .Select(embedding => new { embedding.ChunkId, embedding.Vector, embedding.TextSha256 })
            .ToListAsync(cancellationToken);
        if (stored.Count == 0)
        {
            return null;
        }

        var query = await embedder.EmbedAsync([question], cancellationToken);
        if (query is null)
        {
            return null;
        }

        // A vector made from different text (should never happen: passages are immutable) is ignored.
        var hashes = candidates.ToDictionary(candidate => candidate.ChunkId, candidate => candidate.TextSha256);
        return stored
            .Where(item => hashes[item.ChunkId] == item.TextSha256)
            .ToDictionary(item => item.ChunkId, item => Cosine(query[0], item.Vector));
    }

    // 1-based rank of each value, highest first; ties share the better rank.
    private static int[] Ranks(IReadOnlyList<double> values) =>
        values.Select(value => 1 + values.Count(other => other > value)).ToArray();

    private sealed record Candidate(
        Guid ChunkId,
        Guid VersionId,
        string Kind,
        string Title,
        int Version,
        string? Heading,
        string Text,
        int Start,
        int Length,
        string TextSha256);
}
