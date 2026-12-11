using Microsoft.EntityFrameworkCore;
using Npgsql;
using VenueFlow.Domain;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Policies;

/// <summary>Outcome of <see cref="PolicyPublisher.PublishAsync"/>.</summary>
public sealed record PolicyPublishResult(VenuePolicy Policy, VenuePolicyVersion Version, bool Created, int EmbeddedChunks);

/// <summary>
/// Publishes a policy version for a venue the caller already owns: the version,
/// its passages and their vectors are written in one save. The vectors are
/// computed first (outside any transaction); if the embedding model is down the
/// version is still published and retrieval uses keywords for it. Two racing
/// saves on the same base version: the policy's version column is a
/// concurrency token and versions are unique per policy, so one wins and the
/// other gets <c>stale_version</c>.
/// </summary>
public sealed class PolicyPublisher(VenueFlowDbContext db, PolicyEmbedder embedder, TimeProvider clock)
{
    public async Task<PolicyPublishResult> PublishAsync(
        Guid venueId,
        string kind,
        int baseVersion,
        string? title,
        string? body,
        Guid authorId,
        CancellationToken cancellationToken)
    {
        PolicyKinds.Require(kind);
        var now = clock.GetUtcNow();
        var policy = await db.VenuePolicies
            .SingleOrDefaultAsync(item => item.VenueId == venueId && item.Kind == kind, cancellationToken);
        var isNew = policy is null;
        policy ??= VenuePolicy.Create(Guid.CreateVersion7(), venueId, kind, now);

        var version = policy.Publish(baseVersion, title, body, authorId, now, Guid.CreateVersion7);
        if (version is null)
        {
            var current = await db.VenuePolicyVersions
                .AsNoTracking()
                .Include(item => item.Chunks)
                .SingleAsync(item => item.PolicyId == policy.Id && item.Version == policy.CurrentVersion, cancellationToken);
            return new PolicyPublishResult(policy, current, Created: false, EmbeddedChunks: 0);
        }

        var chunks = version.Chunks;
        var vectors = await embedder.EmbedAsync(chunks.Select(EmbeddingText).ToList(), cancellationToken);
        if (isNew)
        {
            db.VenuePolicies.Add(policy);
        }

        db.VenuePolicyVersions.Add(version);
        if (vectors is not null)
        {
            db.PolicyChunkEmbeddings.AddRange(chunks.Select((chunk, index) =>
                PolicyChunkEmbedding.Create(chunk, embedder.Model, vectors[index], now)));
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException
            || error.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            throw new DomainException(
                "stale_version",
                "Someone published this policy while you were editing. Reload it and apply your edits again.");
        }

        return new PolicyPublishResult(policy, version, Created: true, vectors is null ? 0 : chunks.Count);
    }

    /// <summary>What gets embedded for a passage: its heading (when any) and text.</summary>
    public static string EmbeddingText(VenuePolicyChunk chunk) =>
        chunk.Heading is { Length: > 0 } heading ? $"{heading}\n{chunk.Text}" : chunk.Text;
}
