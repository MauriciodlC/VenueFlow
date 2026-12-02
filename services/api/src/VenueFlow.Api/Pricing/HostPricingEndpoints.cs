using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Http;
using VenueFlow.Domain;
using VenueFlow.Domain.Pricing;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Pricing;

/// <summary>
/// A venue's price list for the host who owns it. Another host's venue
/// answers 404 <c>venue_not_found</c>. Like schedules, pricing can change in
/// any listing status; quotes already issued keep the price they were given.
/// </summary>
internal static class HostPricingEndpoints
{
    public static void MapHostPricingEndpoints(this IEndpointRouteBuilder app)
    {
        var pricing = app.MapGroup("/api/host/venues/{venueId:guid}/pricing")
            .WithTags("Host pricing")
            .RequireAuthorization(AuthPolicies.Host);

        pricing.MapGet("/", GetAsync)
            .WithName("GetVenuePricing")
            .WithSummary("Currency, ordered price rules, service fee and demo tax, with an ETag")
            .Produces<VenuePricingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        pricing.MapPut("/", PutAsync)
            .WithName("ReplaceVenuePricing")
            .WithSummary("Replace the venue's pricing; requires If-Match (\"0\" before the first save)")
            .Produces<VenuePricingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status428PreconditionRequired);
    }

    private static async Task<IResult> GetAsync(Guid venueId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var pricing = await LoadAsync(db, venueId, cancellationToken, tracking: false) ?? VenuePricing.Empty(venueId);
        Revisions.SetETag(http.Response, pricing.Revision);
        return Results.Ok(PricingWire.ToResponse(pricing));
    }

    private static async Task<IResult> PutAsync(
        Guid venueId,
        UpdateVenuePricingRequest request,
        HttpContext http,
        VenueFlowDbContext db,
        CancellationToken cancellationToken)
    {
        if (!await OwnsVenueAsync(db, http, venueId, cancellationToken))
        {
            return ApiProblems.NotFound("venue");
        }

        var existing = await LoadAsync(db, venueId, cancellationToken, tracking: true);
        var pricing = existing ?? VenuePricing.Empty(venueId);
        if (Revisions.CheckIfMatch(http.Request, pricing.Revision) is { } precondition)
        {
            return precondition;
        }

        var roomIds = await db.Rooms
            .Where(room => room.VenueId == venueId)
            .Select(room => room.Id)
            .ToListAsync(cancellationToken);

        try
        {
            pricing.Replace(PricingWire.ToInput(request), roomIds.ToHashSet(), Guid.CreateVersion7);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        // Old rule rows are orphans now and get deleted; EF orders those deletes
        // before the inserts that reuse their (venue, position) keys.
        if (existing is null)
        {
            db.VenuePricing.Add(pricing);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException error) when (error is DbUpdateConcurrencyException || existing is null)
        {
            return ApiProblems.Problem(
                StatusCodes.Status412PreconditionFailed,
                "revision_mismatch",
                "The pricing changed while you were saving. Reload and apply your edits again.");
        }

        Revisions.SetETag(http.Response, pricing.Revision);
        return Results.Ok(PricingWire.ToResponse(pricing));
    }

    private static async Task<VenuePricing?> LoadAsync(VenueFlowDbContext db, Guid venueId, CancellationToken cancellationToken, bool tracking)
    {
        var query = db.VenuePricing.Include(pricing => pricing.Rules).Where(pricing => pricing.VenueId == venueId);
        return await (tracking ? query : query.AsNoTracking()).SingleOrDefaultAsync(cancellationToken);
    }

    private static async Task<bool> OwnsVenueAsync(VenueFlowDbContext db, HttpContext http, Guid venueId, CancellationToken cancellationToken) =>
        http.User.UserId() is { } hostId
        && await db.Venues.AnyAsync(venue => venue.Id == venueId && venue.HostId == hostId, cancellationToken);
}
