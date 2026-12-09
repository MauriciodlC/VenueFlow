using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// The board and the check-in window through the API with the test clock moved
/// forward. One test in its own fixture, because moving the clock affects every request.
/// </summary>
public sealed class HostCheckInWindowEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    private const string Host = HostBookingEndpointTests.Host;

    [Fact]
    public async Task The_board_lists_a_venues_bookings_and_check_in_follows_the_window()
    {
        var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Monday, 10, 0, minDaysAhead: 9);
        var arriving = await CancellationSteps.BookAsync(guest, start, 3, "board-arriving");
        var cancelled = await CancellationSteps.BookAsync(guest, start, 2, "board-cancelled");
        var missed = await CancellationSteps.BookAsync(guest, start, 1, "board-missed");
        using (var cancel = await CancellationSteps.CancelAsync(guest, cancelled.Id))
        {
            Assert.Equal(HttpStatusCode.Created, cancel.StatusCode);
        }

        guest.Dispose();
        var host = await factory.SignedInClientAsync(Host);
        var board = await BoardAsync(host, date);
        Assert.Equal((DemoVenues.RiversideStudioId, "Europe/Madrid", DemoDates.Iso(date), DemoDates.Iso(date)), (board.VenueId, board.TimeZoneId, board.From, board.To));
        Assert.Equal(new HostBookingSummaryResponse(3, 4, 2, 0, 1), board.Summary);
        var row = Assert.Single(board.Bookings, item => item.BookingId == arriving.Id);
        Assert.Equal(
            ("Gina Guest", 3, "10:00", "10:30", "confirmed", false, "check_in_not_open", start.AddMinutes(-30), (DateTimeOffset?)null),
            (row.GuestName, row.PartySize, row.LocalStart, row.LocalEnd, row.Status, row.CanCheckIn, row.CheckInRefusal, row.CheckInOpensAtUtc, row.CheckedInAtUtc));
        var gone = Assert.Single(board.Bookings, item => item.BookingId == cancelled.Id);
        Assert.Equal(("refund_pending", false, "booking_not_checkable"), (gone.Status, gone.CanCheckIn, gone.CheckInRefusal));
        Assert.DoesNotContain("guest@example.test", JsonSerializer.Serialize(board), StringComparison.OrdinalIgnoreCase);

        using (var early = await CheckInAsync(host, arriving.Id))
        {
            Assert.Equal((HttpStatusCode.Conflict, "check_in_not_open"), (early.StatusCode, await early.ProblemCodeAsync()));
        }

        // Thirty minutes before the start the desk can check the party in, once.
        host = await MoveClockToAsync(host, start.AddMinutes(-30), Host);
        using var first = await CheckInAsync(host, arriving.Id);
        using var again = await CheckInAsync(host, arriving.Id);
        using var refused = await CheckInAsync(host, cancelled.Id);
        var checkedIn = await first.Content.ReadFromJsonAsync<HostCheckInResponse>();
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal(("checked_in", 2, start.AddMinutes(-30)), (checkedIn!.Status, checkedIn.Version, checkedIn.CheckedInAtUtc));
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("true", Assert.Single(again.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(checkedIn, await again.Content.ReadFromJsonAsync<HostCheckInResponse>());
        Assert.Equal((HttpStatusCode.Conflict, "booking_not_checkable"), (refused.StatusCode, await refused.ProblemCodeAsync()));

        board = await BoardAsync(host, date);
        Assert.Equal(new HostBookingSummaryResponse(3, 4, 1, 1, 1), board.Summary);
        row = Assert.Single(board.Bookings, item => item.BookingId == arriving.Id);
        Assert.Equal(("checked_in", false, (string?)null, (DateTimeOffset?)start.AddMinutes(-30)), (row.Status, row.CanCheckIn, row.CheckInRefusal, row.CheckedInAtUtc));

        // A checked-in booking can no longer be cancelled by the guest.
        guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using (var lateCancel = await CancellationSteps.CancelAsync(guest, arriving.Id))
        {
            Assert.Equal((HttpStatusCode.Conflict, "booking_not_cancellable"), (lateCancel.StatusCode, await lateCancel.ProblemCodeAsync()));
        }

        var history = await guest.GetFromJsonAsync<List<BookingStatusChangeResponse>>($"/api/bookings/{arriving.Id}/history");
        Assert.Equal(
            new (string?, string, string, bool)[] { (null, "confirmed", "guest_confirmed", true), ("confirmed", "checked_in", "host_checked_in", false) },
            history!.Select(change => (change.FromStatus, change.ToStatus, change.Reason, change.ByGuest)));
        guest.Dispose();

        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var checkInEvent = Assert.Single(await db.OutboxEvents.Where(item => item.AggregateId == arriving.Id && item.Type == OutboxEvent.BookingCheckedIn).ToListAsync());
            Assert.Equal(DemoAccounts.HostId, JsonDocument.Parse(checkInEvent.Payload).RootElement.GetProperty("checkedInBy").GetGuid());
            Assert.Single(await db.BookingStatusChanges.Where(item => item.BookingId == arriving.Id && item.ToStatus == BookingStatus.CheckedIn).ToListAsync());
        }

        // Once the slot has ended, a party that never arrived can no longer be checked in.
        host = await MoveClockToAsync(host, start.AddHours(1), Host);
        using (var closed = await CheckInAsync(host, missed.Id))
        {
            Assert.Equal((HttpStatusCode.Conflict, "check_in_closed"), (closed.StatusCode, await closed.ProblemCodeAsync()));
        }

        host.Dispose();
    }

    private static Task<HostBookingBoardResponse> BoardAsync(HttpClient host, DateOnly date) => HostBookingEndpointTests.BoardAsync(host, date);

    private static Task<HttpResponseMessage> CheckInAsync(HttpClient client, Guid bookingId) => HostBookingEndpointTests.CheckInAsync(client, bookingId);

    // Sessions expire on the same clock, so sign in again after moving it.
    private async Task<HttpClient> MoveClockToAsync(HttpClient previous, DateTimeOffset instant, string email)
    {
        previous.Dispose();
        factory.Clock.Advance(instant - factory.Clock.GetUtcNow());
        return await factory.SignedInClientAsync(email);
    }
}

/// <summary>Who may see the host booking board and check in, its range rules, and the guest's own booking list.</summary>
public sealed class HostBookingEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    internal const string Host = "host@example.test";
    private const string OtherHost = "other-host@example.test";

    [Fact]
    public async Task Other_hosts_guests_and_strangers_cannot_see_the_board_or_check_in()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Wednesday, 12, 0, minDaysAhead: 9);
        var booking = await CancellationSteps.BookAsync(guest, start, 1, "board-privacy");
        using var other = await factory.SignedInClientAsync(OtherHost);
        using var anonymous = factory.CreateClient();
        var path = $"/api/host/venues/{DemoVenues.RiversideStudioId}/bookings?from={DemoDates.Iso(date)}";

        using var foreignBoard = await other.GetAsync(path);
        using var unknownBoard = await other.GetAsync($"/api/host/venues/{Guid.NewGuid()}/bookings");
        using var foreignCheckIn = await CheckInAsync(other, booking.Id);
        using var guestBoard = await guest.GetAsync(path);
        using var guestCheckIn = await CheckInAsync(guest, booking.Id);
        using var anonymousBoard = await anonymous.GetAsync(path);
        using var anonymousCheckIn = await CheckInAsync(anonymous, booking.Id);

        Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (foreignBoard.StatusCode, await foreignBoard.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "venue_not_found"), (unknownBoard.StatusCode, await unknownBoard.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "booking_not_found"), (foreignCheckIn.StatusCode, await foreignCheckIn.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, guestBoard.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, guestCheckIn.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousBoard.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousCheckIn.StatusCode);
        Assert.Equal("confirmed", (await guest.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"))!.Status);
    }

    [Theory]
    [InlineData("from=2026-13-01", "from_invalid")]
    [InlineData("days=0", "days_out_of_range")]
    [InlineData("days=32", "days_out_of_range")]
    public async Task Bad_ranges_are_refused(string query, string code)
    {
        using var host = await factory.SignedInClientAsync(Host);

        using var response = await host.GetAsync($"/api/host/venues/{DemoVenues.RiversideStudioId}/bookings?{query}");

        Assert.Equal((HttpStatusCode.UnprocessableEntity, code), (response.StatusCode, await response.ProblemCodeAsync()));
    }

    [Fact]
    public async Task Guests_list_their_own_upcoming_bookings_soonest_first()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        var (_, later) = CancellationSteps.Slot(DayOfWeek.Monday, 15, 0, minDaysAhead: 9);
        var (_, sooner) = CancellationSteps.Slot(DayOfWeek.Monday, 15, 0, minDaysAhead: 2);
        var laterBooking = await CancellationSteps.BookAsync(guest, later, 1, "list-later");
        var soonerBooking = await CancellationSteps.BookAsync(guest, sooner, 2, "list-sooner");
        var foreign = await CancellationSteps.BookAsync(second, sooner, 1, "list-foreign");

        var upcoming = (await guest.GetFromJsonAsync<List<GuestBookingSummaryResponse>>("/api/bookings"))!;
        using var bad = await guest.GetAsync("/api/bookings?when=someday");

        var mine = upcoming.Where(item => item.Id == laterBooking.Id || item.Id == soonerBooking.Id).ToList();
        Assert.Equal(new[] { soonerBooking.Id, laterBooking.Id }, mine.Select(item => item.Id));
        Assert.Equal(
            ("Riverside Makers Studio", "Europe/Madrid", sooner, 2, soonerBooking.TotalMinor, "confirmed"),
            (mine[0].VenueName, mine[0].TimeZoneId, mine[0].SlotStartUtc, mine[0].Quantity, mine[0].TotalMinor, mine[0].Status));
        Assert.DoesNotContain(upcoming, item => item.Id == foreign.Id);
        Assert.Equal(upcoming.OrderBy(item => item.SlotStartUtc).Select(item => item.Id), upcoming.Select(item => item.Id));
        Assert.DoesNotContain((await guest.GetFromJsonAsync<List<GuestBookingSummaryResponse>>("/api/bookings?when=past"))!, item => item.Id == soonerBooking.Id);
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "when_invalid"), (bad.StatusCode, await bad.ProblemCodeAsync()));
    }

    internal static async Task<HostBookingBoardResponse> BoardAsync(HttpClient host, DateOnly date) =>
        (await host.GetFromJsonAsync<HostBookingBoardResponse>($"/api/host/venues/{DemoVenues.RiversideStudioId}/bookings?from={DemoDates.Iso(date)}&days=1"))!;

    internal static Task<HttpResponseMessage> CheckInAsync(HttpClient client, Guid bookingId) =>
        client.PostAsync($"/api/host/bookings/{bookingId}/check-in", content: null);
}
