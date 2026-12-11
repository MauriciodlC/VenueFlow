using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Http;
using VenueFlow.Api.Inventory;
using VenueFlow.Domain;
using VenueFlow.Domain.Search;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Search;

namespace VenueFlow.Api.Search;

/// <summary>
/// <c>POST /api/search/parse-intent</c>: a guest sentence becomes suggested
/// search filters for the guest to review. It reads only the list of cities
/// with published venues, never inventory, prices or holds, and booking routes
/// never depend on it, so a model outage only disables the suggestion.
/// </summary>
internal static class SearchIntentEndpoints
{
    public const string RateLimitPolicy = "search-intent";

    public static void AddSearchIntentRateLimit(this IServiceCollection services, SearchIntentOptions options)
    {
        services.AddRateLimiter(limiter =>
        {
            limiter.AddPolicy(RateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    PartitionKey(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = options.PermitPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            // Policy questions get their own counter with the same allowance.
            limiter.AddPolicy(Policies.PolicyEndpoints.RateLimitPolicy, context =>
                RateLimitPartition.GetFixedWindowLimiter(
                    PartitionKey(context),
                    _ => new FixedWindowRateLimiterOptions
                    {
                        PermitLimit = options.PermitPerMinute,
                        Window = TimeSpan.FromMinutes(1),
                        QueueLimit = 0,
                    }));
            limiter.OnRejected = async (rejected, cancellationToken) =>
            {
                var response = rejected.HttpContext.Response;
                var isPolicyQuestion = rejected.HttpContext.Request.Path.Value?.EndsWith("/policy-questions", StringComparison.Ordinal) == true;
                if (rejected.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
                {
                    response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
                }

                await (isPolicyQuestion
                        ? ApiProblems.Problem(
                            StatusCodes.Status429TooManyRequests,
                            "policy_question_quota_exceeded",
                            "Too many policy questions in a minute. Read the policies below or try again shortly.")
                        : ApiProblems.Problem(
                            StatusCodes.Status429TooManyRequests,
                            "intent_quota_exceeded",
                            "Too many filter suggestions in a minute. Use the filter form or try again shortly."))
                    .ExecuteAsync(rejected.HttpContext);
            };
        });
    }

    public static void MapSearchIntentEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapPost("/api/search/parse-intent", ParseAsync)
            .WithTags("Discovery")
            .AllowAnonymous()
            .RequireRateLimiting(RateLimitPolicy)
            .WithName("ParseSearchIntent")
            .WithSummary("Suggested, editable search filters from a guest sentence; never availability, prices or bookings")
            .Produces<ParseIntentResponse>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status429TooManyRequests)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> ParseAsync(
        ParseIntentRequest? request,
        VenueFlowDbContext db,
        SearchIntentParser parser,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        string query;
        TimeZoneInfo zone;
        try
        {
            query = RequireQuery(request?.Query);
            zone = RequireTimeZone(request?.TimeZone);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        if (!parser.Enabled)
        {
            return Unavailable();
        }

        var cities = DiscoveryEndpoints.DistinctCities(await DiscoveryEndpoints.PublishedVenues(db)
            .Where(venue => venue.City != null)
            .Select(venue => venue.City!)
            .ToListAsync(cancellationToken));

        var now = clock.GetUtcNow();
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        var latest = DateOnly.FromDateTime(now.UtcDateTime).AddDays(DiscoveryEndpoints.MaxDaysAhead);

        ParsedSearchIntent parsed;
        try
        {
            parsed = await parser.ParseAsync(query, cities, today, latest, zone.Id, cancellationToken);
        }
        catch (SearchIntentUnavailableException)
        {
            return Unavailable();
        }
        catch (DomainException error) when (error.Code == "model_output_invalid")
        {
            return ApiProblems.Problem(
                StatusCodes.Status502BadGateway,
                error.Code,
                "The suggestion couldn't be used. Use the filter form instead.");
        }

        var result = parsed.Result;
        return Results.Ok(new ParseIntentResponse(
            SearchIntentSchema.Version,
            new IntentFiltersResponse(
                result.Filters.City,
                result.Filters.Date is { } date ? ScheduleWire.FormatDate(date) : null,
                result.Filters.Guests),
            result.Unresolved.Select(note => new IntentNoteResponse(note.Field, note.Code, note.Message)).ToList(),
            result.DateResolution is { } resolution
                ? new IntentDateResolutionResponse(
                    resolution.Input,
                    ScheduleWire.FormatDate(resolution.Value),
                    ScheduleWire.FormatDate(resolution.Today),
                    resolution.TimeZoneId,
                    resolution.Rule)
                : null,
            VerifiedAvailability: false,
            new IntentModelResponse(parsed.Provider, parsed.Model, parsed.PromptVersion, parsed.PromptHash)));
    }

    private static IResult Unavailable() =>
        ApiProblems.Problem(
            StatusCodes.Status503ServiceUnavailable,
            "intent_unavailable",
            "Filter suggestions are unavailable right now. Use the filter form.");

    private static string RequireQuery(string? value)
    {
        var query = value?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            throw new DomainException("query_required", "Describe what you are looking for.");
        }

        return query.Length > SearchIntentSchema.MaxQueryLength
            ? throw new DomainException("query_too_long", $"Keep the description to {SearchIntentSchema.MaxQueryLength} characters.")
            : query;
    }

    private static TimeZoneInfo RequireTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || !TimeZoneInfo.TryFindSystemTimeZoneById(value.Trim(), out var zone)
            || !zone.HasIanaId)
        {
            throw new DomainException("time_zone_invalid", "timeZone must be an IANA timezone such as Europe/Madrid.");
        }

        return zone;
    }

    private static string PartitionKey(HttpContext context) =>
        context.User.UserId() is { } userId
            ? $"user:{userId:N}"
            : $"ip:{context.Connection.RemoteIpAddress?.ToString() ?? "unknown"}";
}
