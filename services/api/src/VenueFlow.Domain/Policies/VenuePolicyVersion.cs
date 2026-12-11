namespace VenueFlow.Domain.Policies;

/// <summary>
/// An immutable published text of a venue policy (the database refuses updates
/// and deletes). Its <see cref="Chunks"/> are fixed with it, so a citation that
/// names a version and an offset always points at the same words.
/// </summary>
public sealed class VenuePolicyVersion
{
    public const int TitleMaxLength = 120;

    public const int BodyMaxLength = 20_000;

    private readonly List<VenuePolicyChunk> _chunks = [];

    private VenuePolicyVersion()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid PolicyId { get; private set; }

    /// <summary>Copied from the policy so every retrieval query can filter by venue first.</summary>
    public Guid VenueId { get; private set; }

    public string Kind { get; private set; } = string.Empty;

    /// <summary>1, 2, 3… per policy, without gaps.</summary>
    public int Version { get; private set; }

    public string Title { get; private set; } = string.Empty;

    /// <summary>Normalized by <see cref="PolicyChunker.Normalize"/>; chunk offsets refer to this text.</summary>
    public string Body { get; private set; } = string.Empty;

    public string ContentSha256 { get; private set; } = string.Empty;

    public string ChunkerVersion { get; private set; } = string.Empty;

    public Guid CreatedByUserId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public IReadOnlyList<VenuePolicyChunk> Chunks => _chunks.OrderBy(chunk => chunk.Ordinal).ToList();

    internal static VenuePolicyVersion Create(
        Guid id,
        VenuePolicy policy,
        int version,
        string title,
        string body,
        string contentSha256,
        Guid authorId,
        DateTimeOffset now,
        IReadOnlyList<PolicyChunkDraft> drafts,
        Func<Guid> newId)
    {
        var created = new VenuePolicyVersion
        {
            Id = id,
            PolicyId = policy.Id,
            VenueId = policy.VenueId,
            Kind = policy.Kind,
            Version = version,
            Title = title,
            Body = body,
            ContentSha256 = contentSha256,
            ChunkerVersion = PolicyChunker.Version,
            CreatedByUserId = authorId,
            CreatedAtUtc = now.ToUniversalTime(),
        };

        foreach (var draft in drafts)
        {
            created._chunks.Add(VenuePolicyChunk.Create(newId(), created, draft));
        }

        return created;
    }
}
