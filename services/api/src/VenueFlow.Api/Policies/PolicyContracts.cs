namespace VenueFlow.Api.Policies;

/// <summary>Publish a new version on top of <c>BaseVersion</c> (0 before the first one).</summary>
public sealed record PublishPolicyRequest(int? BaseVersion, string? Title, string? Body);

public sealed record PolicyChunkResponse(int Ordinal, string? Heading, int Start, int Length);

public sealed record PolicyVersionResponse(
    string Kind,
    int Version,
    string Title,
    string Body,
    string ContentSha256,
    string ChunkerVersion,
    DateTimeOffset CreatedAtUtc,
    IReadOnlyList<PolicyChunkResponse> Chunks);

/// <summary>A host's save: <c>Created</c> false when the text equals the current version.</summary>
public sealed record PublishPolicyResponse(
    bool Created,
    PolicyVersionResponse Policy,
    string EmbeddingModel,
    int EmbeddedChunks);

public sealed record PolicySummaryResponse(string Kind, int CurrentVersion, string Title, DateTimeOffset UpdatedAtUtc);

public sealed record PolicyListResponse(IReadOnlyList<PolicySummaryResponse> Items, IReadOnlyList<string> Kinds);

public sealed record PolicyVersionSummaryResponse(int Version, string Title, string ContentSha256, DateTimeOffset CreatedAtUtc, int Chunks);

public sealed record PolicyQuestionRequest(string? Question);

/// <summary>One retrieved passage, numbered as the answer cites it.</summary>
public sealed record PolicySourceResponse(
    int SourceId,
    string Kind,
    string PolicyTitle,
    int Version,
    string? Heading,
    string Excerpt,
    int Start,
    int Length,
    IReadOnlyList<string> MatchedTerms,
    double KeywordScore,
    double? Similarity,
    bool Cited);

public sealed record PolicyRetrievalResponse(string Method, string EmbeddingModel, bool UsedVectors, int Candidates);

public sealed record PolicyAnswerModelResponse(string Provider, string Model, string PromptVersion, string PromptHash);

/// <summary>
/// <c>Status</c> <c>answered</c> (an answer whose every sentence cites the
/// sources below) or <c>no_answer</c> with a <c>Reason</c>; sources are listed
/// either way. Answers come from published policy text only and never change a booking.
/// </summary>
public sealed record PolicyQuestionResponse(
    string Schema,
    string Status,
    string? Reason,
    string? Answer,
    IReadOnlyList<int> Citations,
    IReadOnlyList<PolicySourceResponse> Sources,
    PolicyRetrievalResponse Retrieval,
    PolicyAnswerModelResponse? Model);
