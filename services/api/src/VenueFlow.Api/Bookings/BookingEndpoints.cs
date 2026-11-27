using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Http;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Bookings;

/// <summary>
/// Holds and confirmations for signed-in guests. Seats are claimed only here,
/// through <see cref="BookingCoordinator"/>; search and quotes never reserve
/// anything. First attempts answer 201, idempotent replays 200 with
/// <c>Idempotent-Replayed: true</c>. Other guests' holds and bookings are 404.
/// </summary>
internal static class BookingEndpoints
{
    public const string ReplayedHeader = "Idempotent-Replayed";

    public static void MapBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var holds = app.MapGroup("/api/holds").WithTags("Bookings").RequireAuthorization(AuthPolicies.Guest);

        holds.MapPost("/", CreateHoldAsync)
            .WithName("CreateHold")
            .WithSummary($"Hold a saved quote's seats for {Hold.HoldFor.TotalMinutes:0} minutes (Idempotency-Key header required)")
            .Produces<HoldResponse>(StatusCodes.Status201Created)
            .Produces<HoldResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        holds.MapGet("/{holdId:guid}", GetHoldAsync)
            .WithName("GetHold")
            .WithSummary("One of the signed-in guest's holds, with the server's current time")
            .Produces<HoldResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        var bookings = app.MapGroup("/api/bookings").WithTags("Bookings").RequireAuthorization(AuthPolicies.Guest);

        bookings.MapPost("/confirm", ConfirmAsync)
            .WithName("ConfirmBooking")
            .WithSummary("Confirm an active hold (Idempotency-Key header required)")
            .Produces<BookingResponse>(StatusCodes.Status201Created)
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        bookings.MapGet("/{bookingId:guid}", GetBookingAsync)
            .WithName("GetBooking")
            .WithSummary("One of the signed-in guest's bookings")
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> CreateHoldAsync(
        CreateHoldRequest request,
        HttpContext http,
        BookingCoordinator coordinator,
        VenueFlowDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } guestId)
        {
            return Results.Unauthorized();
        }

        HoldOutcome outcome;
        try
        {
            outcome = await coordinator.PlaceHoldAsync(guestId, request.QuoteId, IdempotencyKey(http), cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = await HoldResponseAsync(db, outcome.Hold, clock.GetUtcNow(), cancellationToken);
        if (outcome.Replayed)
        {
            http.Response.Headers[ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/holds/{outcome.Hold.Id}", response);
    }

    private static async Task<IResult> GetHoldAsync(Guid holdId, HttpContext http, VenueFlowDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var hold = await db.Holds.AsNoTracking().SingleOrDefaultAsync(item => item.Id == holdId && item.GuestId == guestId, cancellationToken);
        return hold is null
            ? ApiProblems.NotFound("hold")
            : Results.Ok(await HoldResponseAsync(db, hold, clock.GetUtcNow(), cancellationToken));
    }

    private static async Task<IResult> ConfirmAsync(
        ConfirmBookingRequest request,
        HttpContext http,
        BookingCoordinator coordinator,
        VenueFlowDbContext db,
        CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } guestId)
        {
            return Results.Unauthorized();
        }

        BookingOutcome outcome;
        try
        {
            outcome = await coordinator.ConfirmAsync(guestId, request.HoldId, IdempotencyKey(http), cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = BookingWire.ToResponse(outcome.Booking, await QuoteAsync(db, outcome.Booking.QuoteId, cancellationToken));
        if (outcome.Replayed)
        {
            http.Response.Headers[ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/bookings/{outcome.Booking.Id}", response);
    }

    private static async Task<IResult> GetBookingAsync(Guid bookingId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == bookingId && item.GuestId == guestId, cancellationToken);
        return booking is null
            ? ApiProblems.NotFound("booking")
            : Results.Ok(BookingWire.ToResponse(booking, await QuoteAsync(db, booking.QuoteId, cancellationToken)));
    }

    private static string IdempotencyKey(HttpContext http) =>
        http.Request.Headers.TryGetValue(IdempotencyKeys.HeaderName, out var values) && values.Count == 1
            ? values[0] ?? string.Empty
            : string.Empty;

    private static async Task<HoldResponse> HoldResponseAsync(VenueFlowDbContext db, Hold hold, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var bookingId = hold.Status == HoldStatus.Confirmed
            ? await db.Bookings.AsNoTracking().Where(item => item.HoldId == hold.Id).Select(item => (Guid?)item.Id).SingleOrDefaultAsync(cancellationToken)
            : null;
        return BookingWire.ToResponse(hold, await QuoteAsync(db, hold.QuoteId, cancellationToken), bookingId, now);
    }

    private static async Task<QuoteResponse> QuoteAsync(VenueFlowDbContext db, Guid quoteId, CancellationToken cancellationToken)
    {
        var found = await (
                from quote in db.QuoteSnapshots.AsNoTracking()
                join venue in db.Venues on quote.VenueId equals venue.Id
                join room in db.Rooms on quote.RoomId equals room.Id
                where quote.Id == quoteId
                select new { Quote = quote, VenueName = venue.Name, RoomName = room.Name })
            .SingleAsync(cancellationToken);
        return PricingWire.ToResponse(found.Quote, found.VenueName, found.RoomName);
    }
}
