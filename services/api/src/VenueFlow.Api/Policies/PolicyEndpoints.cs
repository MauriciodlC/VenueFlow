using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Http;
using VenueFlow.Api.Search;
using VenueFlow.Domain;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Policies;

namespace VenueFlow.Api.Policies;

/// <summary>
/// Venue policies. Hosts publish versions of their own venues' policies (any
/// listing status; another host's venue is 404). Guests read the current
/// versions of published venues and ask questions answered only from them.
/// </summary>
internal static class PolicyEndpoints
{
    public const string RateLimitPolicy = "policy-questions";

    public static void MapPolicyEndpoints(this IEndpointRouteBuilder app)
    {
        var host = app.MapGroup("/api/host/venues/{venueId:guid}/policies")
            .WithTags("Host policies")
            .RequireAuthorization(AuthPolicies.Host);

        host.MapGet("/", ListForHostAsync)
            .WithName("ListVenuePolicies")
            .WithSummary("The venue's policies with their current version")
            .Produces<PolicyListResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        host.MapGet("/{kind}", GetCurrentForHostAsync)
            .WithName("GetVenuePolicy")
            .WithSummary("Current version of one policy, with its passages")
            .Produces<PolicyVersionResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        host.MapPut("/{kind}", PublishAsync)
            .WithName("PublishVenuePolicy")
            .WithSummary("Publish a new version on top of baseVersion; identical text → 200 created false")
            .Produces<PublishPolicyResponse>(StatusCodes.Status201Created)
            .Produces<PublishPolicyResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        host.MapGet("/{kind}/versions", ListVersionsAsync)
            .WithName("ListVenuePolicyVersions")
            .WithSummary("Every published version of one policy, newest first")
            .Produces<IReadOnlyList<PolicyVersionSummaryResponse>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        host.MapGet("/{kind}/versions/{version:int}", GetVersionAsync)
            .WithName("GetVenuePolicyVersion")
            .WithSummary("One published version with its passages")
            .Produces<PolicyVersionResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        var guest = app.MapGroup("/api/venues/{venueId:guid}")
            .WithTags("Discovery")
            .AllowAnonymous();

        guest.MapGet("/policies", ListPublicAsync)
            .WithName("GetPublishedVenuePolicies")
            .WithSummary("Current policy texts of a published venue")
            .Produces<IReadOnlyList<PolicyVersionResponse>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        guest.MapPost("/policy-questions", AskAsync)
            .RequireRateLimiting(RateLimitPolicy)
            .WithName("AskVenuePolicyQuestion")
            .WithSummary("Answer from the venue's published policies with checked citations, or no_answer with the passages")
            .Produces<PolicyQuestionResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests);
    }

    private static async Task<IResult> ListForHostAsync(Guid venueId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var items = await (
                from policy in db.VenuePolicies
                join version in db.VenuePolicyVersions on new { policy.Id, policy.CurrentVersion } equals new { Id = version.PolicyId, CurrentVersion = version.Version }
                where policy.VenueId == venueId
                orderby policy.Kind
                select new PolicySummaryResponse(policy.Kind, policy.CurrentVersion, version.Title, policy.UpdatedAtUtc))
            .ToListAsync(cancellationToken);
        return Results.Ok(new PolicyListResponse(items, PolicyKinds.All));
    }

    private static async Task<IResult> GetCurrentForHostAsync(
        Guid venueId,
        string kind,
        HttpContext http,
        VenueFlowDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var version = await CurrentVersions(db, venueId).SingleOrDefaultAsync(item => item.Kind == kind, cancellationToken);
        return version is null ? PolicyNotFound() : Results.Ok(ToResponse(version));
    }

    private static async Task<IResult> PublishAsync(
        Guid venueId,
        string kind,
        PublishPolicyRequest? request,
        HttpContext http,
        VenueFlowDbContext db,
        PolicyPublisher publisher,
        PolicyEmbedder embedder,
        CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        if (request?.BaseVersion is not { } baseVersion || baseVersion < 0)
        {
            return ApiProblems.Problem(
                StatusCodes.Status422UnprocessableEntity,
                "base_version_required",
                "Send baseVersion: the version you edited (0 for a new policy).");
        }

        PolicyPublishResult result;
        try
        {
            result = await publisher.PublishAsync(
                venueId,
                kind,
                baseVersion,
                request.Title,
                request.Body,
                http.User.UserId()!.Value,
                cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = new PublishPolicyResponse(result.Created, ToResponse(result.Version), embedder.Model, result.EmbeddedChunks);
        return result.Created
            ? Results.Created($"/api/host/venues/{venueId}/policies/{kind}/versions/{result.Version.Version}", response)
            : Results.Ok(response);
    }

    private static async Task<IResult> ListVersionsAsync(
        Guid venueId,
        string kind,
        HttpContext http,
        VenueFlowDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var versions = await db.VenuePolicyVersions
            .AsNoTracking()
            .Where(version => version.VenueId == venueId && version.Kind == kind)
            .OrderByDescending(version => version.Version)
            .Select(version => new PolicyVersionSummaryResponse(
                version.Version,
                version.Title,
                version.ContentSha256,
                version.CreatedAtUtc,
                version.Chunks.Count))
            .ToListAsync(cancellationToken);
        return versions.Count == 0 ? PolicyNotFound() : Results.Ok(versions);
    }

    private static async Task<IResult> GetVersionAsync(
        Guid venueId,
        string kind,
        int version,
        HttpContext http,
        VenueFlowDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var found = await db.VenuePolicyVersions
            .AsNoTracking()
            .Include(item => item.Chunks)
            .SingleOrDefaultAsync(item => item.VenueId == venueId && item.Kind == kind && item.Version == version, cancellationToken);
        return found is null ? PolicyNotFound() : Results.Ok(ToResponse(found));
    }

    private static async Task<IResult> ListPublicAsync(Guid venueId, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        if (!await DiscoveryEndpoints.PublishedVenues(db).AnyAsync(venue => venue.Id == venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var versions = await CurrentVersions(db, venueId).ToListAsync(cancellationToken);
        return Results.Ok(versions.OrderBy(version => version.Kind, StringComparer.Ordinal).Select(ToResponse).ToList());
    }

    private static async Task<IResult> AskAsync(
        Guid venueId,
        PolicyQuestionRequest? request,
        VenueFlowDbContext db,
        PolicyAssistant assistant,
        CancellationToken cancellationToken)
    {
        if (!await DiscoveryEndpoints.PublishedVenues(db).AnyAsync(venue => venue.Id == venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var question = request?.Question?.Trim() ?? string.Empty;
        if (question.Length == 0)
        {
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, "question_required", "Type a question about the venue's policies.");
        }

        if (question.Length > PolicyAnswerSchema.MaxQuestionLength)
        {
            return ApiProblems.Problem(
                StatusCodes.Status422UnprocessableEntity,
                "question_too_long",
                $"Keep the question to {PolicyAnswerSchema.MaxQuestionLength} characters.");
        }

        var result = await assistant.AskAsync(venueId, question, cancellationToken);
        var cited = result.CitedSourceIds.ToHashSet();
        return Results.Ok(new PolicyQuestionResponse(
            PolicyAnswerSchema.Version,
            result.Answered ? "answered" : "no_answer",
            result.Reason,
            result.Answer,
            result.CitedSourceIds,
            result.Retrieval.Passages.Select(passage => new PolicySourceResponse(
                    passage.SourceId,
                    passage.Kind,
                    passage.PolicyTitle,
                    passage.Version,
                    passage.Heading,
                    passage.Text,
                    passage.Start,
                    passage.Length,
                    passage.MatchedTerms,
                    passage.KeywordScore,
                    passage.Similarity,
                    cited.Contains(passage.SourceId)))
                .ToList(),
            new PolicyRetrievalResponse(
                PolicyRetriever.Method,
                result.Retrieval.EmbeddingModel,
                result.Retrieval.UsedVectors,
                result.Retrieval.Candidates),
            result.Model is { } model
                ? new PolicyAnswerModelResponse(model.Provider, model.Model, model.PromptVersion, model.PromptHash)
                : null));
    }

    private static IQueryable<VenuePolicyVersion> CurrentVersions(VenueFlowDbContext db, Guid venueId) =>
        from version in db.VenuePolicyVersions.AsNoTracking().Include(item => item.Chunks)
        join policy in db.VenuePolicies on version.PolicyId equals policy.Id
        where policy.VenueId == venueId && version.VenueId == venueId && version.Version == policy.CurrentVersion
        select version;

    private static PolicyVersionResponse ToResponse(VenuePolicyVersion version) =>
        new(
            version.Kind,
            version.Version,
            version.Title,
            version.Body,
            version.ContentSha256,
            version.ChunkerVersion,
            version.CreatedAtUtc,
            version.Chunks.Select(chunk => new PolicyChunkResponse(chunk.Ordinal, chunk.Heading, chunk.Start, chunk.Length)).ToList());

    private static IResult PolicyNotFound() =>
        ApiProblems.Problem(StatusCodes.Status404NotFound, "policy_not_found", "This venue has no published policy of that kind.");

    private static async Task<bool> OwnsVenueAsync(VenueFlowDbContext db, HttpContext http, Guid venueId, CancellationToken cancellationToken) =>
        http.User.UserId() is { } hostId
        && await db.Venues.AnyAsync(venue => venue.Id == venueId && venue.HostId == hostId, cancellationToken);
}
