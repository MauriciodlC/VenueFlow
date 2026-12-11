namespace VenueFlow.Domain.Policies;

/// <summary>
/// A retrievable passage of one policy version: an exact slice of its body
/// (<see cref="Start"/> and <see cref="Length"/> in UTF-16 code units, the same
/// unit JavaScript strings use) plus the heading it sits under. Immutable.
/// </summary>
public sealed class VenuePolicyChunk
{
    public const int HeadingMaxLength = 120;

    private VenuePolicyChunk()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid VersionId { get; private set; }

    /// <summary>Copied from the version: the retrieval filter.</summary>
    public Guid VenueId { get; private set; }

    public int Ordinal { get; private set; }

    public string? Heading { get; private set; }

    public string Text { get; private set; } = string.Empty;

    public int Start { get; private set; }

    public int Length { get; private set; }

    /// <summary>SHA-256 of <see cref="Text"/>; embeddings record the hash they were made from.</summary>
    public string TextSha256 { get; private set; } = string.Empty;

    internal static VenuePolicyChunk Create(Guid id, VenuePolicyVersion version, PolicyChunkDraft draft) =>
        new()
        {
            Id = id,
            VersionId = version.Id,
            VenueId = version.VenueId,
            Ordinal = draft.Ordinal,
            Heading = draft.Heading,
            Text = draft.Text,
            Start = draft.Start,
            Length = draft.Text.Length,
            TextSha256 = VenuePolicy.Sha256Hex(draft.Text),
        };
}
