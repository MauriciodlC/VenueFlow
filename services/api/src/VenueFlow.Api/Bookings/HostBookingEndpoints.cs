using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Http;
using VenueFlow.Api.Inventory;
using VenueFlow.Domain;
using VenueFlow.Domain.Bookings;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Bookings;

/// <summary>
/// The front desk: a host's reservations per venue and check-in. Every lookup
/// joins through the venue's owner, so another host's venue or booking answers
/// 404 exactly like an unknown id. Guests are shown by display name only.
/// </summary>
internal static class HostBookingEndpoints
{
    public const int DefaultDays = 7;

    public const int MaxDays = 31;

    public static void MapHostBookingEndpoints(this IEndpointRouteBuilder app)
    {
        var host = app.MapGroup("/api/host").WithTags("Host bookings").RequireAuthorization(AuthPolicies.Host);

        host.MapGet("/venues/{venueId:guid}/bookings", BoardAsync)
            .WithName("GetHostBookingBoard")
            .WithSummary($"Reservations at one of the host's venues for local dates from..from+days-1 (default today, {DefaultDays} days, at most {MaxDays})")
            .Produces<HostBookingBoardResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);

        host.MapPost("/bookings/{bookingId:guid}/check-in", CheckInAsync)
            .WithName("CheckInBooking")
            .WithSummary("Mark a confirmed booking's guests as arrived; repeating it returns the first check-in")
            .Produces<HostCheckInResponse>(StatusCodes.Status201Created)
            .Produces<HostCheckInResponse>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    private static async Task<IResult> BoardAsync(
        Guid venueId,
        string? from,
        int? days,
        HttpContext http,
        VenueFlowDbContext db,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var hostId = http.User.UserId();
        var venue = await db.Venues.AsNoTracking()
            .Where(item => item.Id == venueId && item.HostId == hostId)
            .Select(item => new { item.Id, item.Name, item.TimeZoneId })
            .SingleOrDefaultAsync(cancellationToken);
        if (venue is null)
        {
            return ApiProblems.NotFound("venue");
        }

        var zone = TimeZoneInfo.FindSystemTimeZoneById(venue.TimeZoneId);
        var now = clock.GetUtcNow();
        DateOnly first;
        try
        {
            first = ScheduleWire.ParseOptionalDate(from, "from")
                ?? DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var count = days ?? DefaultDays;
        if (count is < 1 or > MaxDays)
        {
            return ApiProblems.Problem(StatusCodes.Status422UnprocessableEntity, "days_out_of_range", $"days must be between 1 and {MaxDays}.");
        }

        var last = first.AddDays(count - 1);

        // Local dates map to UTC differently across clock changes, so read a
        // day's margin either side and keep the rows whose local date fits.
        var lowerUtc = new DateTimeOffset(first.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(-1);
        var upperUtc = new DateTimeOffset(last.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero).AddDays(2);
        var rows = await (
                from booking in db.Bookings.AsNoTracking()
                join slot in db.InventorySlots on booking.SlotId equals slot.Id
                join room in db.Rooms on slot.RoomId equals room.Id
                join guest in db.Users on booking.GuestId equals guest.Id
                where room.VenueId == venue.Id && slot.StartUtc >= lowerUtc && slot.StartUtc < upperUtc
                select new { Booking = booking, slot.StartUtc, slot.EndUtc, room.Id, RoomName = room.Name, GuestName = guest.DisplayName })
            .ToListAsync(cancellationToken);

        var bookingIds = rows.Select(row => row.Booking.Id).ToList();
        var checkIns = await db.BookingStatusChanges.AsNoTracking()
            .Where(item => bookingIds.Contains(item.BookingId) && item.ToStatus == BookingStatus.CheckedIn)
            .Select(item => new { item.BookingId, item.OccurredAtUtc })
            .ToDictionaryAsync(item => item.BookingId, item => item.OccurredAtUtc, cancellationToken);

        var items = rows
            .Select(row => new { Row = row, LocalStart = TimeZoneInfo.ConvertTime(row.StartUtc, zone), LocalEnd = TimeZoneInfo.ConvertTime(row.EndUtc, zone) })
            .Where(item => DateOnly.FromDateTime(item.LocalStart.DateTime) is var date && date >= first && date <= last)
            .OrderBy(item => item.Row.StartUtc)
            .ThenBy(item => item.Row.RoomName, StringComparer.Ordinal)
            .ThenBy(item => item.Row.Booking.ConfirmationCode, StringComparer.Ordinal)
            .Select(item =>
            {
                var booking = item.Row.Booking;
                var refusal = CheckInRefusal(booking.Status, item.Row.StartUtc, item.Row.EndUtc, now);
                return new HostBookingItemResponse(
                    booking.Id,
                    booking.ConfirmationCode,
                    item.Row.GuestName,
                    booking.Quantity,
                    item.Row.Id,
                    item.Row.RoomName,
                    item.Row.StartUtc,
                    item.Row.EndUtc,
                    ScheduleWire.FormatDate(DateOnly.FromDateTime(item.LocalStart.DateTime)),
                    ScheduleWire.FormatTime(TimeOnly.FromDateTime(item.LocalStart.DateTime)),
                    ScheduleWire.FormatTime(TimeOnly.FromDateTime(item.LocalEnd.DateTime)),
                    ScheduleWire.FormatOffset(item.LocalStart.Offset),
                    BookingLifecycle.WireName(booking.Status),
                    booking.Version,
                    Booking.CheckInOpensAt(item.Row.StartUtc),
                    booking.Status == BookingStatus.Confirmed && refusal is null,
                    refusal,
                    checkIns.TryGetValue(booking.Id, out var at) ? at : null);
            })
            .ToList();

        var summary = new HostBookingSummaryResponse(
            items.Count,
            items.Where(item => item.Status is "confirmed" or "checked_in").Sum(item => item.PartySize),
            items.Count(item => item.Status == "confirmed"),
            items.Count(item => item.Status is "checked_in" or "completed"),
            items.Count(item => item.Status is "cancelled" or "refund_pending" or "refunded"));

        return Results.Ok(new HostBookingBoardResponse(
            venue.Id,
            venue.Name,
            venue.TimeZoneId,
            ScheduleWire.FormatDate(first),
            ScheduleWire.FormatDate(last),
            now,
            summary,
            items));
    }

    private static async Task<IResult> CheckInAsync(Guid bookingId, HttpContext http, BookingCoordinator coordinator, CancellationToken cancellationToken)
    {
        if (http.User.UserId() is not { } hostId)
        {
            return Results.Unauthorized();
        }

        CheckInOutcome outcome;
        try
        {
            outcome = await coordinator.CheckInAsync(hostId, bookingId, cancellationToken);
        }
        catch (DomainException error)
        {
            return ApiProblems.FromDomain(error);
        }

        var response = new HostCheckInResponse(
            outcome.Booking.Id,
            BookingLifecycle.WireName(outcome.Booking.Status),
            outcome.Booking.Version,
            outcome.CheckedInAtUtc);
        if (outcome.Replayed)
        {
            http.Response.Headers[BookingEndpoints.ReplayedHeader] = "true";
            return Results.Ok(response);
        }

        return Results.Created($"/api/host/bookings/{bookingId}/check-in", response);
    }

    /// <summary>Why the booking cannot be checked in right now, or null when it can (or already is).</summary>
    private static string? CheckInRefusal(BookingStatus status, DateTimeOffset startUtc, DateTimeOffset endUtc, DateTimeOffset now) => status switch
    {
        BookingStatus.CheckedIn or BookingStatus.Completed => null,
        not BookingStatus.Confirmed => "booking_not_checkable",
        _ when now < Booking.CheckInOpensAt(startUtc) => "check_in_not_open",
        _ when now >= endUtc => "check_in_closed",
        _ => null,
    };
}
