using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>Shared steps for the cancellation tests: book a Quiet Room slot at Riverside and read things back.</summary>
internal static class CancellationSteps
{
    public const string Guest = "guest@example.test";
    public const string Madrid = "Europe/Madrid";
    public static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    public static readonly Guid QuietRoom = DemoSchedules.QuietRoomId;

    public static (DateOnly Date, DateTimeOffset Start) Slot(DayOfWeek day, int hour, int minute, int minDaysAhead)
    {
        var date = DemoDates.Next(day, minDaysAhead);
        return (date, DemoDates.Utc(Madrid, date, new TimeOnly(hour, minute)));
    }

    public static async Task<BookingResponse> BookAsync(HttpClient client, DateTimeOffset start, int party, string keyPrefix)
    {
        using var quoted = await client.PostAsJsonAsync("/api/quotes", new { venueId = Riverside, roomId = QuietRoom, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, quoted.StatusCode);
        var quote = await quoted.Content.ReadFromJsonAsync<QuoteResponse>();

        using var held = await PostAsync(client, "/api/holds", new { quoteId = quote!.Id }, $"{keyPrefix}-hold");
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        var hold = await held.Content.ReadFromJsonAsync<HoldResponse>();

        using var confirmed = await PostAsync(client, "/api/bookings/confirm", new { holdId = hold!.Id }, $"{keyPrefix}-confirm");
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        return (await confirmed.Content.ReadFromJsonAsync<BookingResponse>())!;
    }

    public static Task<HttpResponseMessage> CancelAsync(HttpClient client, Guid bookingId, long? expectedRefundMinor = null) =>
        client.PostAsJsonAsync($"/api/bookings/{bookingId}/cancel", new { expectedRefundMinor });

    public static async Task<CancellationPreviewResponse> PreviewAsync(HttpClient client, Guid bookingId) =>
        (await client.GetFromJsonAsync<CancellationPreviewResponse>($"/api/bookings/{bookingId}/cancellation-preview"))!;

    public static async Task<int?> SeatsLeftAsync(HttpClient client, DateOnly date, DateTimeOffset start)
    {
        var availability = await client.GetFromJsonAsync<VenueAvailabilityResponse>(
            $"/api/venues/{Riverside}/availability?date={DemoDates.Iso(date)}&guests=1");
        var room = Assert.Single(availability!.Rooms, item => item.RoomId == QuietRoom);
        return room.Slots.SingleOrDefault(slot => slot.StartUtc == start)?.SeatsLeft;
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        return await client.SendAsync(request);
    }
}

/// <summary>
/// Cancelling bookings far enough ahead for a full refund (in-memory database:
/// the rules, not the row locks). Every test books its own slot 9+ days out.
/// </summary>
public sealed class CancellationEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    [Fact]
    public async Task Cancelling_early_refunds_everything_frees_the_seats_and_is_recorded_once()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Monday, 10, 0, minDaysAhead: 9);
        var booking = await CancellationSteps.BookAsync(guest, start, 3, "cancel-early");
        Assert.Equal(5, await CancellationSteps.SeatsLeftAsync(guest, date, start));

        var preview = await CancellationSteps.PreviewAsync(guest, booking.Id);
        Assert.Equal((true, (string?)null, "confirmed", start), (preview.Cancellable, preview.RefusalCode, preview.BookingStatus, preview.SlotStartUtc));
        Assert.Equal(
            new CancellationTermsResponse("standard-v1", "full_refund", preview.Terms!.NoticeMinutes, 10_000, booking.Currency, booking.TotalMinor, booking.TotalMinor, 0),
            preview.Terms);
        Assert.Equal(
            new[]
            {
                new CancellationWindowResponse("full_refund", 7 * 24 * 60, 10_000, start.AddDays(-7)),
                new CancellationWindowResponse("half_refund", 48 * 60, 5_000, start.AddHours(-48)),
                new CancellationWindowResponse("no_refund", 0, 0, start),
            },
            preview.Windows);

        using var cancelled = await CancellationSteps.CancelAsync(guest, booking.Id, expectedRefundMinor: booking.TotalMinor);
        using var repeated = await CancellationSteps.CancelAsync(guest, booking.Id);

        var cancellation = await cancelled.Content.ReadFromJsonAsync<CancellationResponse>();
        var replay = await repeated.Content.ReadFromJsonAsync<CancellationResponse>();
        Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        Assert.Equal($"/api/bookings/{booking.Id}/cancellation", cancelled.Headers.Location!.OriginalString);
        Assert.Equal(("refund_pending", "pending", booking.TotalMinor, 0L), (cancellation!.BookingStatus, cancellation.RefundStatus, cancellation.Terms.RefundMinor, cancellation.Terms.FeeMinor));
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.Equal("true", Assert.Single(repeated.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(cancellation, replay);
        Assert.Equal(cancellation, await guest.GetFromJsonAsync<CancellationResponse>($"/api/bookings/{booking.Id}/cancellation"));
        Assert.Equal("refund_pending", (await guest.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"))!.Status);
        Assert.Equal(8, await CancellationSteps.SeatsLeftAsync(guest, date, start));

        var after = await CancellationSteps.PreviewAsync(guest, booking.Id);
        Assert.Equal((false, "booking_already_cancelled", (CancellationTermsResponse?)null), (after.Cancellable, after.RefusalCode, after.Terms));

        var history = await guest.GetFromJsonAsync<List<BookingStatusChangeResponse>>($"/api/bookings/{booking.Id}/history");
        Assert.Equal(
            new (int, string?, string, string, bool)[]
            {
                (1, null, "confirmed", "guest_confirmed", true),
                (2, "confirmed", "cancelled", "guest_cancelled", true),
                (3, "cancelled", "refund_pending", "refund_requested", true),
            },
            history!.Select(change => (change.Version, change.FromStatus, change.ToStatus, change.Reason, change.ByGuest)));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        Assert.Equal(1, await db.BookingCancellations.CountAsync(item => item.BookingId == booking.Id));
        var refund = Assert.Single(await db.RefundLedgerEntries.Where(item => item.BookingId == booking.Id).ToListAsync());
        Assert.Equal((RefundLedgerEntryKind.RefundDue, booking.TotalMinor, booking.Currency), (refund.Kind, refund.AmountMinor, refund.Currency));
        var cancelledEvent = Assert.Single(await db.OutboxEvents.Where(item => item.AggregateId == booking.Id && item.Type == OutboxEvent.BookingCancelled).ToListAsync());
        var payload = JsonDocument.Parse(cancelledEvent.Payload).RootElement;
        Assert.Equal((booking.TotalMinor, "full_refund", "refund_pending"), (payload.GetProperty("refundMinor").GetInt64(), payload.GetProperty("windowCode").GetString(), payload.GetProperty("status").GetString()));
        Assert.False(payload.TryGetProperty("email", out _));
    }

    [Fact]
    public async Task A_stale_expected_refund_changes_nothing()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Tuesday, 10, 0, minDaysAhead: 9);
        var booking = await CancellationSteps.BookAsync(guest, start, 2, "cancel-stale");

        using var stale = await CancellationSteps.CancelAsync(guest, booking.Id, expectedRefundMinor: booking.TotalMinor / 2);
        using var negative = await CancellationSteps.CancelAsync(guest, booking.Id, expectedRefundMinor: -1);

        Assert.Equal((HttpStatusCode.Conflict, "cancellation_terms_changed"), (stale.StatusCode, await stale.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.UnprocessableEntity, "expected_refund_invalid"), (negative.StatusCode, await negative.ProblemCodeAsync()));
        Assert.Equal("confirmed", (await guest.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"))!.Status);
        Assert.Single((await guest.GetFromJsonAsync<List<BookingStatusChangeResponse>>($"/api/bookings/{booking.Id}/history"))!);
        Assert.Equal(6, await CancellationSteps.SeatsLeftAsync(guest, date, start));
        using var none = await guest.GetAsync($"/api/bookings/{booking.Id}/cancellation");
        Assert.Equal((HttpStatusCode.NotFound, "cancellation_not_found"), (none.StatusCode, await none.ProblemCodeAsync()));
    }

    [Fact]
    public async Task Only_the_guest_who_booked_can_see_or_cancel_it()
    {
        using var owner = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using var other = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        using var host = await factory.SignedInClientAsync("host@example.test");
        using var anonymous = factory.CreateClient();
        var (_, start) = CancellationSteps.Slot(DayOfWeek.Wednesday, 10, 0, minDaysAhead: 9);
        var booking = await CancellationSteps.BookAsync(owner, start, 1, "cancel-privacy");

        foreach (var path in new[] { "cancellation-preview", "cancellation", "history" })
        {
            using var foreign = await other.GetAsync($"/api/bookings/{booking.Id}/{path}");
            Assert.Equal((HttpStatusCode.NotFound, "booking_not_found"), (foreign.StatusCode, await foreign.ProblemCodeAsync()));
        }

        using var foreignCancel = await CancellationSteps.CancelAsync(other, booking.Id);
        using var unknownCancel = await CancellationSteps.CancelAsync(owner, Guid.NewGuid());
        using var hostCancel = await CancellationSteps.CancelAsync(host, booking.Id);
        using var anonymousCancel = await CancellationSteps.CancelAsync(anonymous, booking.Id);

        Assert.Equal((HttpStatusCode.NotFound, "booking_not_found"), (foreignCancel.StatusCode, await foreignCancel.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "booking_not_found"), (unknownCancel.StatusCode, await unknownCancel.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, hostCancel.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousCancel.StatusCode);
        Assert.Equal("confirmed", (await owner.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"))!.Status);
    }

    [Fact]
    public async Task A_body_is_optional()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (_, start) = CancellationSteps.Slot(DayOfWeek.Thursday, 10, 0, minDaysAhead: 9);
        var booking = await CancellationSteps.BookAsync(guest, start, 1, "cancel-no-body");

        using var response = await guest.PostAsync($"/api/bookings/{booking.Id}/cancel", content: null);

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }
}

/// <summary>
/// The refund windows through the API with the test clock moved forward. One
/// test in its own fixture, because moving the clock affects every request.
/// </summary>
public sealed class CancellationWindowEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    [Fact]
    public async Task The_refund_shrinks_as_each_window_closes_and_stops_at_the_start()
    {
        var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var (_, start) = CancellationSteps.Slot(DayOfWeek.Friday, 10, 0, minDaysAhead: 9);
        var half = await CancellationSteps.BookAsync(guest, start, 3, "window-half");
        var late = await CancellationSteps.BookAsync(guest, start, 1, "window-late");
        var started = await CancellationSteps.BookAsync(guest, start, 1, "window-started");

        // One minute after the full-refund window closed.
        guest = await MoveClockToAsync(guest, start.AddDays(-7).AddMinutes(1));
        var halfPreview = await CancellationSteps.PreviewAsync(guest, half.Id);
        var expectedHalf = (half.TotalMinor + 1) / 2;
        Assert.Equal(("half_refund", expectedHalf, half.TotalMinor - expectedHalf), (halfPreview.Terms!.WindowCode, halfPreview.Terms.RefundMinor, halfPreview.Terms.FeeMinor));
        using var halfCancel = await CancellationSteps.CancelAsync(guest, half.Id, halfPreview.Terms.RefundMinor);
        Assert.Equal(HttpStatusCode.Created, halfCancel.StatusCode);

        // A guest who saw the half refund but cancels after the 48-hour edge is told the terms changed.
        var latePreview = await CancellationSteps.PreviewAsync(guest, late.Id);
        guest = await MoveClockToAsync(guest, start.AddHours(-48).AddSeconds(1));
        using var stale = await CancellationSteps.CancelAsync(guest, late.Id, latePreview.Terms!.RefundMinor);
        Assert.Equal((HttpStatusCode.Conflict, "cancellation_terms_changed"), (stale.StatusCode, await stale.ProblemCodeAsync()));
        using var lateCancel = await CancellationSteps.CancelAsync(guest, late.Id, 0);
        var lateCancellation = await lateCancel.Content.ReadFromJsonAsync<CancellationResponse>();
        Assert.Equal(
            (HttpStatusCode.Created, "cancelled", "none", "no_refund", 0L, late.TotalMinor),
            (lateCancel.StatusCode, lateCancellation!.BookingStatus, lateCancellation.RefundStatus, lateCancellation.Terms.WindowCode, lateCancellation.Terms.RefundMinor, lateCancellation.Terms.FeeMinor));

        guest = await MoveClockToAsync(guest, start);
        var startedPreview = await CancellationSteps.PreviewAsync(guest, started.Id);
        using var tooLate = await CancellationSteps.CancelAsync(guest, started.Id);
        Assert.Equal((false, "booking_already_started"), (startedPreview.Cancellable, startedPreview.RefusalCode));
        Assert.Equal((HttpStatusCode.Conflict, "booking_already_started"), (tooLate.StatusCode, await tooLate.ProblemCodeAsync()));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        Assert.Empty(await db.RefundLedgerEntries.Where(item => item.BookingId == late.Id).ToListAsync());
        Assert.Equal(expectedHalf, (await db.RefundLedgerEntries.SingleAsync(item => item.BookingId == half.Id)).AmountMinor);
        guest.Dispose();
    }

    // Sessions expire on the same clock, so sign in again after moving it.
    private async Task<HttpClient> MoveClockToAsync(HttpClient previous, DateTimeOffset instant)
    {
        previous.Dispose();
        factory.Clock.Advance(instant - factory.Clock.GetUtcNow());
        return await factory.SignedInClientAsync(CancellationSteps.Guest);
    }
}
