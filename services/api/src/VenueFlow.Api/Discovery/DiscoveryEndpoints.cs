using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Http;
using VenueFlow.Api.Inventory;
using VenueFlow.Domain;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Discovery;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Discovery;

/// <summary>
/// Public, read-only discovery for guests. Only <see cref="VenueStatus.Published"/>
/// venues are ever returned; drafts and listings in review answer 404 here even
/// to their own host. Nothing in these routes needs a session.
/// </summary>
internal static class DiscoveryEndpoints
{
    public const int DefaultPageSize = 12;
    public const int MaxPageSize = 50;

    /// <summary>How far ahead a search may look, in days.</summary>
    public const int MaxDaysAhead = 365;

    public static void MapDiscoveryEndpoints(this IEndpointRouteBuilder app)
    {
        var venues = app.MapGroup("/api/venues").WithTags("Discovery").AllowAnonymous();

        venues.MapGet("/", SearchAsync)
            .WithName("SearchVenues")
            .WithSummary("Published venues filtered by city, party size and (optionally) a date with bookable slots; paginated")
            .Produces<VenueSearchResponse>()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        venues.MapGet("/cities", ListCitiesAsync)
            .WithName("ListVenueCities")
            .WithSummary("Cities that have at least one published venue, for the search form")
            .Produces<IReadOnlyList<string>>();

        venues.MapGet("/{venueId:guid}", GetAsync)
            .WithName("GetPublishedVenue")
            .WithSummary("A published venue with its rooms")
            .Produces<VenueDetailResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        venues.MapGet("/{venueId:guid}/availability", GetAvailabilityAsync)
            .WithName("GetVenueAvailability")
            .WithSummary("Bookable, priced slots of a published venue on one local date for a party size")
            .Produces<VenueAvailabilityResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> SearchAsync(
        string? city,
        string? date,
        int? guests,
        int? page,
        int? pageSize,
        VenueFlowDbContext db,
        AvailabilityReadModel availability,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        int party;
        DateOnly? day;
        int pageNumber;
        int size;
        try
        {
            party = RequireGuests(guests);
            day = ScheduleWire.ParseOptionalDate(date, "date");
            if (day is { } value)
            {
                RequireSearchableDate(value, clock);
            }

            pageNumber = page ?? 1;
            size = pageSize ?? DefaultPageSize;
            if (pageNumber < 1 || size is < 1 or > MaxPageSize)
            {
                throw new DomainException("page_invalid", $"page must be 1 or more and pageSize 1-{MaxPageSize}.");
            }
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var cityFilter = string.IsNullOrWhiteSpace(city) ? null : city.Trim();
        var query = PublishedVenues(db).Where(venue => venue.Rooms.Any(room => room.Capacity >= party));
        if (cityFilter is not null)
        {
            var lowered = cityFilter.ToLowerInvariant();
            query = query.Where(venue => venue.City != null && venue.City.ToLower() == lowered);
        }

        // Case-insensitive, so "la Fábrica" sorts with the Ls whatever the
        // database collation is; the id makes paging stable for equal names.
        var ordered = query
            .OrderBy(venue => venue.Name.ToLower())
            .ThenBy(venue => venue.Name)
            .ThenBy(venue => venue.Id);
        int total;
        List<VenueSummaryResponse> items;

        if (day is { } searchDate)
        {
            // Whether a venue has bookable slots depends on its schedule in its own
            // timezone, so the date filter runs on the expanded schedules and the
            // page is cut afterwards.
            var candidates = await ordered.ToListAsync(cancellationToken);
            var open = (await availability.ForDateAsync(candidates, searchDate, party, cancellationToken))
                .Where(result => result.SlotCount > 0)
                .ToList();
            total = open.Count;
            items = open
                .Skip((pageNumber - 1) * size)
                .Take(size)
                .Select(result => Summary(
                    result.Venue,
                    result.Pricing,
                    party,
                    result.Rooms.SelectMany(room => room.Slots).Min(slot => slot.Rule.HourlyRateMinor),
                    result.SlotCount))
                .ToList();
        }
        else
        {
            total = await ordered.CountAsync(cancellationToken);
            var venues = await ordered.Skip((pageNumber - 1) * size).Take(size).ToListAsync(cancellationToken);
            var venueIds = venues.Select(venue => venue.Id).ToList();
            var pricing = await db.VenuePricing
                .AsNoTracking()
                .Include(item => item.Rules)
                .Where(item => venueIds.Contains(item.VenueId))
                .ToDictionaryAsync(item => item.VenueId, cancellationToken);
            items = venues
                .Select(venue =>
                {
                    var venuePricing = pricing.GetValueOrDefault(venue.Id);
                    return Summary(venue, venuePricing, party, LowestRate(venue, venuePricing, party), null);
                })
                .ToList();
        }

        return Results.Ok(new VenueSearchResponse(
            items,
            pageNumber,
            size,
            total,
            (total + size - 1) / size,
            cityFilter,
            day is { } shown ? ScheduleWire.FormatDate(shown) : null,
            party));
    }

    private static async Task<IResult> ListCitiesAsync(VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var cities = await PublishedVenues(db)
            .Where(venue => venue.City != null)
            .Select(venue => venue.City!)
            .ToListAsync(cancellationToken);

        return Results.Ok(DistinctCities(cities));
    }

    private static async Task<IResult> GetAsync(Guid venueId, VenueFlowDbContext db, CancellationToken cancellationToken)
    {
        var venue = await PublishedVenues(db).SingleOrDefaultAsync(item => item.Id == venueId, cancellationToken);
        if (venue is null)
        {
            return ApiProblems.NotFound("venue");
        }

        var currency = await db.VenuePricing
            .Where(item => item.VenueId == venueId)
            .Select(item => item.Currency)
            .SingleOrDefaultAsync(cancellationToken);

        return Results.Ok(new VenueDetailResponse(
            venue.Id,
            venue.Name,
            venue.City,
            venue.AddressLine,
            venue.TimeZoneId,
            venue.Description,
            venue.AccessibilityNotes,
            currency,
            currency is null ? null : Currencies.Exponent(currency),
            venue.Rooms
                .OrderBy(room => room.Name, StringComparer.OrdinalIgnoreCase)
                .Select(room => new PublicRoomResponse(room.Id, room.Name, room.Capacity))
                .ToList()));
    }

    private static async Task<IResult> GetAvailabilityAsync(
        Guid venueId,
        string? date,
        int? guests,
        VenueFlowDbContext db,
        AvailabilityReadModel availability,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var venue = await PublishedVenues(db).SingleOrDefaultAsync(item => item.Id == venueId, cancellationToken);
        if (venue is null)
        {
            return ApiProblems.NotFound("venue");
        }

        int party;
        DateOnly day;
        try
        {
            party = RequireGuests(guests);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(venue.TimeZoneId);
            day = ScheduleWire.ParseOptionalDate(date, "date")
                ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(clock.GetUtcNow(), zone).DateTime);
            RequireSearchableDate(day, clock);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var result = await availability.ForVenueAsync(venue, day, party, cancellationToken);
        return Results.Ok(new VenueAvailabilityResponse(
            venue.Id,
            venue.TimeZoneId,
            ScheduleWire.FormatDate(day),
            party,
            result.Pricing?.Currency,
            result.Pricing is { } pricing ? Currencies.Exponent(pricing.Currency) : null,
            result.Rooms
                .Select(room => new RoomAvailabilityResponse(
                    room.Room.Id,
                    room.Room.Name,
                    room.Room.Capacity,
                    room.Slots
                        .Select(slot => new AvailableSlotResponse(
                            ScheduleWire.FormatTime(slot.Slot.LocalStart),
                            ScheduleWire.FormatTime(slot.Slot.LocalEnd),
                            slot.Slot.StartUtc,
                            slot.Slot.EndUtc,
                            ScheduleWire.FormatOffset(slot.Slot.UtcOffset),
                            slot.SeatsLeft,
                            slot.Rule.Label,
                            slot.Rule.HourlyRateMinor))
                        .ToList()))
                .ToList()));
    }

    /// <summary>
    /// One entry per city as the search filter sees it (case-insensitive), so
    /// "Madrid" and "madrid" are a single option. Each city is shown with the
    /// spelling most venues use (ties: the ordinal-first one).
    /// </summary>
    internal static IReadOnlyList<string> DistinctCities(IEnumerable<string> cities) =>
        cities
            .Select(city => city.Trim())
            .Where(city => city.Length > 0)
            .GroupBy(city => city.ToLowerInvariant(), StringComparer.Ordinal)
            .Select(group => group
                .GroupBy(spelling => spelling, StringComparer.Ordinal)
                .OrderByDescending(spelling => spelling.Count())
                .ThenBy(spelling => spelling.Key, StringComparer.Ordinal)
                .First()
                .Key)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Published venues with their rooms, untracked. The only query guests' routes start from.</summary>
    internal static IQueryable<Venue> PublishedVenues(VenueFlowDbContext db) =>
        db.Venues.AsNoTracking().Include(venue => venue.Rooms).Where(venue => venue.Status == VenueStatus.Published);

    internal static int RequireGuests(int? guests)
    {
        var party = guests ?? 1;
        return party is < 1 or > Room.MaxCapacity
            ? throw new DomainException("party_size_invalid", $"guests must be between 1 and {Room.MaxCapacity}.")
            : party;
    }

    /// <summary>
    /// Dates from yesterday (UTC) on, so every timezone's "today" is allowed,
    /// up to <see cref="MaxDaysAhead"/> days ahead.
    /// </summary>
    private static void RequireSearchableDate(DateOnly date, TimeProvider clock)
    {
        var today = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (date < today.AddDays(-1) || date > today.AddDays(MaxDaysAhead))
        {
            throw new DomainException("date_out_of_range", $"date must be between today and {MaxDaysAhead} days ahead.");
        }
    }

    private static long? LowestRate(Venue venue, VenuePricing? pricing, int party)
    {
        if (pricing is null)
        {
            return null;
        }

        var fitting = venue.Rooms.Where(room => room.Capacity >= party).Select(room => room.Id).ToHashSet();
        var rates = pricing.Rules
            .Where(rule => rule.RoomId is null || fitting.Contains(rule.RoomId.Value))
            .Select(rule => rule.HourlyRateMinor)
            .ToList();
        return rates.Count == 0 ? null : rates.Min();
    }

    private static VenueSummaryResponse Summary(Venue venue, VenuePricing? pricing, int party, long? fromRate, int? slotCount) =>
        new(
            venue.Id,
            venue.Name,
            venue.City,
            venue.TimeZoneId,
            venue.Description,
            venue.AccessibilityNotes,
            venue.Rooms.Count,
            venue.Rooms.Count == 0 ? 0 : venue.Rooms.Max(room => room.Capacity),
            pricing?.Currency,
            pricing is null ? null : Currencies.Exponent(pricing.Currency),
            fromRate,
            slotCount);
}
