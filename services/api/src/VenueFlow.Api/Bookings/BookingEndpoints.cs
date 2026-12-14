using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Http;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Pricing;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Operations;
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

    public const int MaxListed = 100;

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

        bookings.MapGet("/", ListAsync)
            .WithName("ListMyBookings")
            .WithSummary($"The signed-in guest's bookings: when=upcoming (default; not yet ended, soonest first) or when=past (newest first); at most {MaxListed}")
            .Produces<IReadOnlyList<GuestBookingSummaryResponse>>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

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

        bookings.MapGet("/{bookingId:guid}/cancellation-preview", PreviewCancellationAsync)
            .WithName("PreviewBookingCancellation")
            .WithSummary("The refund and fee cancelling now would give, with the policy's windows")
            .Produces<CancellationPreviewResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        bookings.MapPost("/{bookingId:guid}/cancel", CancelAsync)
            .WithName("CancelBooking")
            .WithSummary("Cancel a confirmed booking under the cancellation policy; repeating it returns the first cancellation")
            .Produces<CancellationResponse>(StatusCodes.Status201Created)
            .Produces<CancellationResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        bookings.MapGet("/{bookingId:guid}/cancellation", GetCancellationAsync)
            .WithName("GetBookingCancellation")
            .WithSummary("The stored cancellation of one of the guest's bookings")
            .Produces<CancellationResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        bookings.MapGet("/{bookingId:guid}/history", GetHistoryAsync)
            .WithName("GetBookingHistory")
            .WithSummary("The booking's audited status changes, oldest first")
            .Produces<IReadOnlyList<BookingStatusChangeResponse>>()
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

        var started = Stopwatch.GetTimestamp();
        BookingOutcome outcome;
        try
        {
            outcome = await coordinator.ConfirmAsync(guestId, request.HoldId, IdempotencyKey(http), cancellationToken);
        }
        catch (DomainException error)
        {
            VenueFlowMetrics.RecordConfirm("refused", started);
            return ApiProblems.FromDomain(error);
        }

        VenueFlowMetrics.RecordConfirm(outcome.Replayed ? "replayed" : "created", started);

        var response = BookingWire.ToResponse(outcome.Booking, await QuoteAsync(db, outcome.Booking.QuoteId, cancellationToken));
        if (outcome.Replayed)
        {
            http.Response.Headers[ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/bookings/{outcome.Booking.Id}", response);
    }

    private static async Task<IResult> ListAsync(string? when, HttpContext http, VenueFlowDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var past = (when ?? "upcoming").Trim().ToLowerInvariant() switch
        {
            "upcoming" => false,
            "past" => true,
            _ => (bool?)null,
        };
        if (past is null)
        {
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, "when_invalid", "when must be upcoming or past.");
        }

        var now = clock.GetUtcNow();
        var rows =
            from booking in db.Bookings.AsNoTracking()
            join slot in db.InventorySlots on booking.SlotId equals slot.Id
            join room in db.Rooms on slot.RoomId equals room.Id
            join venue in db.Venues on room.VenueId equals venue.Id
            where booking.GuestId == guestId && (past.Value ? slot.EndUtc <= now : slot.EndUtc > now)
            select new { Booking = booking, slot.StartUtc, slot.EndUtc, VenueId = venue.Id, VenueName = venue.Name, venue.TimeZoneId, RoomName = room.Name };
        var ordered = past.Value
            ? rows.OrderByDescending(row => row.StartUtc).ThenBy(row => row.Booking.Id)
            : rows.OrderBy(row => row.StartUtc).ThenBy(row => row.Booking.Id);
        var found = await ordered.Take(MaxListed).ToListAsync(cancellationToken);
        return Results.Ok(found
            .Select(row => new GuestBookingSummaryResponse(
                row.Booking.Id,
                row.Booking.ConfirmationCode,
                BookingLifecycle.WireName(row.Booking.Status),
                row.VenueId,
                row.VenueName,
                row.RoomName,
                row.TimeZoneId,
                row.StartUtc,
                row.EndUtc,
                row.Booking.Quantity,
                row.Booking.Currency,
                Currencies.Exponent(row.Booking.Currency),
                row.Booking.TotalMinor,
                row.Booking.ConfirmedAtUtc))
            .ToList());
    }

    private static async Task<IResult> GetBookingAsync(Guid bookingId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == bookingId && item.GuestId == guestId, cancellationToken);
        return booking is null
            ? ApiProblems.NotFound("booking")
            : Results.Ok(BookingWire.ToResponse(booking, await QuoteAsync(db, booking.QuoteId, cancellationToken)));
    }

    private static async Task<IResult> PreviewCancellationAsync(
        Guid bookingId,
        HttpContext http,
        VenueFlowDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var found = await (
                from item in db.Bookings.AsNoTracking()
                join slot in db.InventorySlots on item.SlotId equals slot.Id
                where item.Id == bookingId && item.GuestId == guestId
                select new { Booking = item, slot.StartUtc })
            .SingleOrDefaultAsync(cancellationToken);
        if (found is null)
        {
            return ApiProblems.NotFound("booking");
        }

        var policy = CancellationPolicy.Standard;
        var now = clock.GetUtcNow();
        var booking = found.Booking;
        CancellationTermsResponse? terms = null;
        string? refusal = booking.Status switch
        {
            BookingStatus.Confirmed => null,
            BookingStatus.Cancelled or BookingStatus.RefundPending or BookingStatus.Refunded => "booking_already_cancelled",
            _ => "booking_not_cancellable",
        };
        if (refusal is null)
        {
            try
            {
                terms = BookingWire.ToResponse(policy.Evaluate(booking.TotalMinor, found.StartUtc, now), booking.Currency);
            }
            catch (DomainException error)
            {
                refusal = error.Code;
            }
        }

        return Results.Ok(new CancellationPreviewResponse(
            booking.Id,
            BookingLifecycle.WireName(booking.Status),
            found.StartUtc,
            now,
            refusal is null,
            refusal,
            terms,
            BookingWire.Windows(policy, found.StartUtc)));
    }

    private static async Task<IResult> CancelAsync(
        Guid bookingId,
        CancelBookingRequest? request,
        HttpContext http,
        BookingCoordinator coordinator,
        CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } guestId)
        {
            return Results.Unauthorized();
        }

        if (request?.ExpectedRefundMinor is < 0)
        {
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, "expected_refund_invalid", "expectedRefundMinor cannot be negative.");
        }

        CancellationOutcome outcome;
        try
        {
            outcome = await coordinator.CancelAsync(guestId, bookingId, request?.ExpectedRefundMinor, CancellationPolicy.Standard, cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = BookingWire.ToResponse(outcome.Cancellation, outcome.Booking);
        if (outcome.Replayed)
        {
            http.Response.Headers[ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/bookings/{bookingId}/cancellation", response);
    }

    private static async Task<IResult> GetCancellationAsync(Guid bookingId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var booking = await db.Bookings.AsNoTracking().SingleOrDefaultAsync(item => item.Id == bookingId && item.GuestId == guestId, cancellationToken);
        if (booking is null)
        {
            return ApiProblems.NotFound("booking");
        }

        var cancellation = await db.BookingCancellations.AsNoTracking().SingleOrDefaultAsync(item => item.BookingId == bookingId, cancellationToken);
        return cancellation is null
            ? ApiProblems.NotFound("cancellation")
            : Results.Ok(BookingWire.ToResponse(cancellation, booking));
    }

    private static async Task<IResult> GetHistoryAsync(Guid bookingId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } guestId)
        {
            return Results.Unauthorized();
        }

        if (!await db.Bookings.AnyAsync(item => item.Id == bookingId && item.GuestId == guestId, cancellationToken))
        {
            return ApiProblems.NotFound("booking");
        }

        var changes = await db.BookingStatusChanges.AsNoTracking()
            .Where(item => item.BookingId == bookingId)
            .OrderBy(item => item.Version)
            .ToListAsync(cancellationToken);
        return Results.Ok(changes.Select(change => BookingWire.ToResponse(change, guestId)).ToList());
    }

    internal static string IdempotencyKey(HttpContext http) =>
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

    internal static async Task<QuoteResponse> QuoteAsync(VenueFlowDbContext db, Guid quoteId, CancellationToken cancellationToken)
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
