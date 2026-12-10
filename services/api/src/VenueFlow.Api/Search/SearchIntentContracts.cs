namespace VenueFlow.Api.Search;

/// <summary>A guest sentence and the guest's IANA timezone (relative dates are read in it).</summary>
public sealed record ParseIntentRequest(string? Query, string? TimeZone);

/// <summary>Suggested filters; every one may be null and all of them are the guest's to edit.</summary>
public sealed record IntentFiltersResponse(string? City, string? Date, int? Guests);

public sealed record IntentNoteResponse(string Field, string Code, string Message);

public sealed record IntentDateResolutionResponse(string Input, string Value, string Today, string TimeZone, string Rule);

public sealed record IntentModelResponse(string Provider, string Model, string PromptVersion, string PromptHash);

/// <summary>
/// The parse result. <c>verifiedAvailability</c> is always false: nothing here
/// says a venue has room. The guest runs the normal search with these filters.
/// </summary>
public sealed record ParseIntentResponse(
    string SchemaVersion,
    IntentFiltersResponse Filters,
    IReadOnlyList<IntentNoteResponse> Unresolved,
    IntentDateResolutionResponse? DateResolution,
    bool VerifiedAvailability,
    IntentModelResponse Model);
