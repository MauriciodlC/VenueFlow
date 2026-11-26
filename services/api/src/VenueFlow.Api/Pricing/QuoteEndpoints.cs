using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Http;
using VenueFlow.Domain;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Pricing;

/// <summary>
/// Prices a slot from the venue's stored pricing. Anyone can preview a price;
/// signed-in guests can save a quote, which freezes it for
/// <see cref="QuoteSnapshot.ValidFor"/> and is what a hold will point at.
/// The request names a venue, room, start instant and party size (plus,
/// optionally, the currency the guest expects) — the slot must be one the
/// room's schedule offers, and the price is always computed here.
/// </summary>
internal static class QuoteEndpoints
{
    public static void MapQuoteEndpoints(this IEndpointRouteBuilder app)
    {
        var quotes = app.MapGroup("/api/quotes").WithTags("Quotes");

        quotes.MapPost("/preview", PreviewAsync)
            .AllowAnonymous()
            .WithName("PreviewQuote")
            .WithSummary("Price breakdown for one slot and party size; nothing is stored")
            .Produces<QuoteResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        quotes.MapPost("/", CreateAsync)
            .RequireAuthorization(AuthPolicies.Guest)
            .WithName("CreateQuote")
            .WithSummary("Save a quote snapshot for the signed-in guest")
            .Produces<QuoteResponse>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        quotes.MapGet("/{quoteId:guid}", GetAsync)
            .RequireAuthorization(AuthPolicies.Guest)
            .WithName("GetQuote")
            .WithSummary("One of the signed-in guest's saved quotes, unchanged since it was issued")
            .Produces<QuoteResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> PreviewAsync(QuoteRequest request, VenueFlowDbContext db, TimeProvider clock, CancellationToken cancellationToken)
    {
        var (priced, problem) = await PriceAsync(db, clock, request, cancellationToken);
        return problem ?? Results.Ok(new QuoteResponse(
            null,
            priced!.Venue.Id,
            priced.Room.Id,
            priced.Venue.Name,
            priced.Room.Name,
            PricingWire.ToResponse(priced.Slot, priced.Venue.TimeZoneId),
            PricingWire.ToResponse(priced.Quote),
            null,
            null));
    }

    private static async Task<IResult> CreateAsync(
        QuoteRequest request,
        HttpContext http,
        VenueFlowDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } guestId)
        {
            return Results.Unauthorized();
        }

        var (priced, problem) = await PriceAsync(db, clock, request, cancellationToken);
        if (problem is not null)
        {
            return problem;
        }

        var snapshot = QuoteSnapshot.Capture(
            Guid.CreateVersion7(),
            guestId,
            priced!.Venue.Id,
            priced.Room.Id,
            priced.Venue.TimeZoneId,
            priced.Slot,
            priced.Quote,
            clock.GetUtcNow());
        db.QuoteSnapshots.Add(snapshot);
        await db.SaveChangesAsync(cancellationToken);

        return Results.Created($"/api/quotes/{snapshot.Id}", PricingWire.ToResponse(snapshot, priced.Venue.Name, priced.Room.Name));
    }

    private static async Task<IResult> GetAsync(Guid quoteId, HttpContext http, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var guestId = http.User.UserId();
        var found = await (
                from quote in db.QuoteSnapshots.AsNoTracking()
                join venue in db.Venues on quote.VenueId equals venue.Id
                join room in db.Rooms on quote.RoomId equals room.Id
                where quote.Id == quoteId && quote.GuestId == guestId
                select new { Quote = quote, VenueName = venue.Name, RoomName = room.Name })
            .SingleOrDefaultAsync(cancellationToken);

        // Another guest's quote looks exactly like one that does not exist.
        return found is null
            ? ApiProblems.NotFound("quote")
            : Results.Ok(PricingWire.ToResponse(found.Quote, found.VenueName, found.RoomName));
    }

    private sealed record PricedSlot(Venue Venue, Room Room, SlotCandidate Slot, PriceQuote Quote);

    private static async Task<(PricedSlot? Priced, IResult? Problem)> PriceAsync(
        VenueFlowDbContext db,
        TimeProvider clock,
        QuoteRequest request,
        CancellationToken cancellationToken)
    {
        DateTimeOffset start;
        int party;
        try
        {
            start = QuoteInput.RequireStart(request.StartUtc).ToUniversalTime();
            party = DiscoveryEndpoints.RequireGuests(request.PartySize);
        }
        catch (DomainException error)
        {
            return (null, ApiProblems.FromDomain(error));
        }

        var venue = await DiscoveryEndpoints.PublishedVenues(db).SingleOrDefaultAsync(item => item.Id == request.VenueId, cancellationToken);
        if (venue is null)
        {
            return (null, ApiProblems.NotFound("venue"));
        }

        var room = venue.Rooms.SingleOrDefault(item => item.Id == request.RoomId);
        if (room is null)
        {
            return (null, ApiProblems.NotFound("room"));
        }

        var schedule = await db.RoomSchedules
            .AsNoTracking()
            .Include(item => item.Rules)
            .Include(item => item.Exceptions)
            .SingleOrDefaultAsync(item => item.RoomId == room.Id, cancellationToken);
        var pricing = await db.VenuePricing
            .AsNoTracking()
            .Include(item => item.Rules)
            .SingleOrDefaultAsync(item => item.VenueId == venue.Id, cancellationToken);

        try
        {
            // The slot must be exactly one the schedule offers on the local date the
            // instant falls on; an arbitrary instant is never priced.
            var zone = TimeZoneInfo.FindSystemTimeZoneById(venue.TimeZoneId);
            var localDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(start, zone).DateTime);
            var expansion = ScheduleExpander.Expand(
                zone,
                schedule?.Rules ?? Array.Empty<OpeningRule>(),
                schedule?.Exceptions ?? Array.Empty<ScheduleException>(),
                room.Capacity,
                localDate,
                localDate);
            var slot = expansion.Slots.SingleOrDefault(candidate => candidate.StartUtc == start)
                ?? throw new DomainException("slot_not_offered", "The room's schedule has no slot starting at that time.");

            if (slot.StartUtc <= clock.GetUtcNow())
            {
                throw new DomainException("slot_in_past", "That slot has already started.");
            }

            if (party > slot.Capacity)
            {
                throw new DomainException("party_too_large", $"The slot has {slot.Capacity} seats; the party has {party} guests.");
            }

            if (pricing is null)
            {
                throw new DomainException("price_unavailable", "This venue has no prices yet, so it cannot be quoted.");
            }

            if (!string.IsNullOrWhiteSpace(request.Currency)
                && !string.Equals(request.Currency.Trim(), pricing.Currency, StringComparison.OrdinalIgnoreCase))
            {
                throw new DomainException(
                    "currency_mismatch",
                    $"This venue now prices in {pricing.Currency}, not {request.Currency.Trim().ToUpperInvariant()}. Review the new price before continuing.");
            }

            var quote = PriceCalculator.Quote(
                pricing,
                room.Id,
                slot.LocalDate.DayOfWeek,
                slot.LocalStart,
                (int)(slot.EndUtc - slot.StartUtc).TotalMinutes,
                party);

            return (new PricedSlot(venue, room, slot, quote), null);
        }
        catch (DomainException error)
        {
            return (null, ApiProblems.FromDomain(error));
        }
    }
}
