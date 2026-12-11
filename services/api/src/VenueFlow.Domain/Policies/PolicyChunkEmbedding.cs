namespace VenueFlow.Domain.Policies;

/// <summary>
/// The vector of one chunk under one embedding model (key: chunk + model).
/// Rows are append-only; switching models adds rows, it never rewrites them.
/// </summary>
public sealed class PolicyChunkEmbedding
{
    public const int ModelMaxLength = 80;

    public const int MaxDimensions = 4096;

    private PolicyChunkEmbedding()
    {
        // Used by EF Core.
    }

    public Guid ChunkId { get; private set; }

    /// <summary>Model and size, e.g. <c>mock-hash-v1@256</c>.</summary>
    public string Model { get; private set; } = string.Empty;

    /// <summary>Copied from the chunk so the vector query filters by venue without a join.</summary>
    public Guid VenueId { get; private set; }

    public int Dimensions { get; private set; }

    public float[] Vector { get; private set; } = [];

    /// <summary>The chunk text hash the vector was computed from.</summary>
    public string TextSha256 { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public static PolicyChunkEmbedding Create(VenuePolicyChunk chunk, string model, float[] vector, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(chunk);
        ArgumentNullException.ThrowIfNull(vector);
        if (string.IsNullOrWhiteSpace(model) || model.Length > ModelMaxLength)
        {
            throw new DomainException("embedding_model_invalid", "An embedding needs a model name of at most 80 characters.");
        }

        if (vector.Length is 0 or > MaxDimensions || vector.Any(value => !float.IsFinite(value)))
        {
            throw new DomainException("embedding_vector_invalid", "An embedding needs 1-4096 finite numbers.");
        }

        return new PolicyChunkEmbedding
        {
            ChunkId = chunk.Id,
            Model = model,
            VenueId = chunk.VenueId,
            Dimensions = vector.Length,
            Vector = vector,
            TextSha256 = chunk.TextSha256,
            CreatedAtUtc = now.ToUniversalTime(),
        };
    }
}
