using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Http;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Bookings;

/// <summary>Join the waitlist of a sold-out slot with a saved quote (send an <c>Idempotency-Key</c> header).</summary>
public sealed record JoinWaitlistRequest(Guid QuoteId);

/// <summary>
/// An offer as its guest sees it. <c>status</c> is <c>pending</c>, <c>accepted</c>,
/// <c>declined</c> or <c>expired</c>; a pending offer past <c>expiresAtUtc</c> is
/// reported as expired.
/// </summary>
public sealed record WaitlistOfferResponse(Guid Id, string Status, Guid HoldId, DateTimeOffset CreatedAtUtc, DateTimeOffset ExpiresAtUtc, Guid? BookingId);

/// <summary>
/// A waitlist entry. <c>status</c> is <c>waiting</c>, <c>offered</c>, <c>booked</c>,
/// <c>declined</c> or <c>lapsed</c> (an offer that was never answered).
/// <c>position</c> is 1 for the front of the queue and only set while waiting;
/// <c>offer</c> is the entry's latest offer.
/// </summary>
public sealed record WaitlistEntryResponse(
    Guid Id,
    string Status,
    int? Position,
    int PartySize,
    DateTimeOffset JoinedAtUtc,
    DateTimeOffset? ClosedAtUtc,
    Guid VenueId,
    string VenueName,
    string RoomName,
    string TimeZoneId,
    DateTimeOffset SlotStartUtc,
    DateTimeOffset SlotEndUtc,
    WaitlistOfferResponse? Offer,
    DateTimeOffset ServerNowUtc);

/// <summary>
/// The waitlist for signed-in guests. Joining, accepting and declining go
/// through <see cref="BookingCoordinator"/> under the slot lock; seats are only
/// ever offered as real holds. First attempts answer 201, idempotent replays
/// 200 with <c>Idempotent-Replayed: true</c>. Other guests' entries and offers are 404.
/// </summary>
internal static class WaitlistEndpoints
{
    public static void MapWaitlistEndpoints(this IEndpointRouteBuilder app)
    {
        var waitlist = app.MapGroup("/api/waitlist").WithTags("Waitlist").RequireAuthorization(AuthPolicies.Guest);

        waitlist.MapPost("/", JoinAsync)
            .WithName("JoinWaitlist")
            .WithSummary("Queue for a sold-out slot with a saved quote (Idempotency-Key header required)")
            .Produces<WaitlistEntryResponse>(StatusCodes.Status201Created)
            .Produces<WaitlistEntryResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        waitlist.MapGet("/", ListAsync)
            .WithName("ListMyWaitlistEntries")
            .WithSummary($"The signed-in guest's waitlist entries, newest first; at most {BookingEndpoints.MaxListed}")
            .Produces<IReadOnlyList<WaitlistEntryResponse>>();

        waitlist.MapGet("/{entryId:guid}", GetAsync)
            .WithName("GetWaitlistEntry")
            .WithSummary("One of the guest's waitlist entries with its place in the queue and latest offer")
            .Produces<WaitlistEntryResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        var offers = app.MapGroup("/api/waitlist-offers").WithTags("Waitlist").RequireAuthorization(AuthPolicies.Guest);

        offers.MapPost("/{offerId:guid}/accept", AcceptAsync)
            .WithName("AcceptWaitlistOffer")
            .WithSummary("Turn a pending offer into a booking (Idempotency-Key header required)")
            .Produces<BookingResponse>(StatusCodes.Status201Created)
            .Produces<BookingResponse>()
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        offers.MapPost("/{offerId:guid}/decline", DeclineAsync)
            .WithName("DeclineWaitlistOffer")
            .WithSummary("Turn a pending offer down; the seats go to the next guest. Repeating it returns the entry again")
            .Produces<WaitlistEntryResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> JoinAsync(
        JoinWaitlistRequest request,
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

        WaitlistJoinOutcome outcome;
        try
        {
            outcome = await coordinator.JoinWaitlistAsync(guestId, request.QuoteId, BookingEndpoints.IdempotencyKey(http), cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = (await ResponsesAsync(db, [outcome.Entry], clock.GetUtcNow(), cancellationToken)).Single();
        if (outcome.Replayed)
        {
            http.Response.Headers[BookingEndpoints.ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/waitlist/{outcome.Entry.Id}", response);
    }

    private static async Task<IResult> ListAsync(HttpContext http, VenueFlowDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var entries = await db.WaitlistEntries.AsNoTracking()
            .Where(entry => entry.GuestId == guestId)
            .OrderByDescending(entry => entry.JoinedAtUtc)
            .ThenByDescending(entry => entry.Id)
            .Take(BookingEndpoints.MaxListed)
            .ToListAsync(cancellationToken);
        return Results.Ok(await ResponsesAsync(db, entries, clock.GetUtcNow(), cancellationToken));
    }

    private static async Task<IResult> GetAsync(Guid entryId, HttpContext http, VenueFlowDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var entry = await db.WaitlistEntries.AsNoTracking().SingleOrDefaultAsync(item => item.Id == entryId && item.GuestId == guestId, cancellationToken);
        return entry is null
            ? ApiProblems.NotFound("waitlist_entry")
            : Results.Ok((await ResponsesAsync(db, [entry], clock.GetUtcNow(), cancellationToken)).Single());
    }

    private static async Task<IResult> AcceptAsync(
        Guid offerId,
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
            outcome = await coordinator.AcceptWaitlistOfferAsync(guestId, offerId, BookingEndpoints.IdempotencyKey(http), cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = BookingWire.ToResponse(outcome.Booking, await BookingEndpoints.QuoteAsync(db, outcome.Booking.QuoteId, cancellationToken));
        if (outcome.Replayed)
        {
            http.Response.Headers[BookingEndpoints.ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/bookings/{outcome.Booking.Id}", response);
    }

    private static async Task<IResult> DeclineAsync(
        Guid offerId,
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

        WaitlistDeclineOutcome outcome;
        try
        {
            outcome = await coordinator.DeclineWaitlistOfferAsync(guestId, offerId, cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        db.ChangeTracker.Clear();
        var entry = await db.WaitlistEntries.AsNoTracking().SingleAsync(item => item.Id == outcome.Offer.EntryId, cancellationToken);
        if (outcome.Replayed)
        {
            http.Response.Headers[BookingEndpoints.ReplayedHeader] = "true";
        }

        return Results.Ok((await ResponsesAsync(db, [entry], clock.GetUtcNow(), cancellationToken)).Single());
    }

    /// <summary>Wire names; an offered entry whose offer ran out reads as lapsed before the sweep records it.</summary>
    internal static string EntryStatusName(WaitlistEntry entry, WaitlistOffer? offer, DateTimeOffset now) =>
        entry.Status == WaitlistEntryStatus.Offered && offer?.StatusAt(now) == WaitlistOfferStatus.Expired
            ? "lapsed"
            : entry.Status.ToString().ToLowerInvariant();

    internal static string OfferStatusName(WaitlistOffer offer, DateTimeOffset now) => offer.StatusAt(now).ToString().ToLowerInvariant();

    private static async Task<List<WaitlistEntryResponse>> ResponsesAsync(
        VenueFlowDbContext db,
        IReadOnlyList<WaitlistEntry> entries,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var entryIds = entries.Select(entry => entry.Id).ToList();
        var slotIds = entries.Select(entry => entry.SlotId).Distinct().ToList();
        var slots = await (
                from slot in db.InventorySlots.AsNoTracking()
                join room in db.Rooms on slot.RoomId equals room.Id
                join venue in db.Venues on room.VenueId equals venue.Id
                where slotIds.Contains(slot.Id)
                select new { slot.Id, slot.StartUtc, slot.EndUtc, VenueId = venue.Id, VenueName = venue.Name, venue.TimeZoneId, RoomName = room.Name })
            .ToDictionaryAsync(row => row.Id, cancellationToken);
        var offers = (await db.WaitlistOffers.AsNoTracking()
                .Where(offer => entryIds.Contains(offer.EntryId))
                .ToListAsync(cancellationToken))
            .GroupBy(offer => offer.EntryId)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(offer => offer.CreatedAtUtc).ThenByDescending(offer => offer.Id).First());

        // Places in the queue: waiting entries of the same slots, first come first served.
        var waitingSlotIds = entries.Where(entry => entry.Status == WaitlistEntryStatus.Waiting).Select(entry => entry.SlotId).Distinct().ToList();
        var queues = (await db.WaitlistEntries.AsNoTracking()
                .Where(entry => waitingSlotIds.Contains(entry.SlotId) && entry.Status == WaitlistEntryStatus.Waiting)
                .Select(entry => new { entry.Id, entry.SlotId, entry.JoinedAtUtc })
                .ToListAsync(cancellationToken))
            .GroupBy(entry => entry.SlotId)
            .SelectMany(group => group.OrderBy(entry => entry.JoinedAtUtc).ThenBy(entry => entry.Id).Select((entry, index) => (entry.Id, Position: index + 1)))
            .ToDictionary(item => item.Id, item => item.Position);

        return entries
            .Select(entry =>
            {
                var slot = slots[entry.SlotId];
                var offer = offers.GetValueOrDefault(entry.Id);
                return new WaitlistEntryResponse(
                    entry.Id,
                    EntryStatusName(entry, offer, now),
                    queues.TryGetValue(entry.Id, out var position) ? position : null,
                    entry.PartySize,
                    entry.JoinedAtUtc,
                    entry.ClosedAtUtc,
                    slot.VenueId,
                    slot.VenueName,
                    slot.RoomName,
                    slot.TimeZoneId,
                    slot.StartUtc,
                    slot.EndUtc,
                    offer is null
                        ? null
                        : new WaitlistOfferResponse(offer.Id, OfferStatusName(offer, now), offer.HoldId, offer.CreatedAtUtc, offer.ExpiresAtUtc, offer.BookingId),
                    now);
            })
            .ToList();
    }
}
