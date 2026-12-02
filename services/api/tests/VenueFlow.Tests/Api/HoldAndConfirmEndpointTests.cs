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

/// <summary>
/// Holds and confirmations on the demo seed (in-memory database, so these
/// cover the rules, not row locking). The Quiet Room at Riverside has 8 seats
/// and 30-minute weekday slots from 08:00; every test uses its own slot.
/// </summary>
public sealed class HoldAndConfirmEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    private const string Guest = "guest@example.test";
    private const string Madrid = "Europe/Madrid";
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid QuietRoom = DemoSchedules.QuietRoomId;

    [Fact]
    public async Task A_hold_claims_the_quotes_seats_for_ten_minutes_and_search_shows_what_is_left()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (date, start) = Slot(DayOfWeek.Monday, 8, 0);
        var quote = await SaveQuoteAsync(guest, start, 5);

        using var created = await HoldAsync(guest, quote.Id!.Value, "hold-claims-seats-1");
        var hold = await created.Content.ReadFromJsonAsync<HoldResponse>();

        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal($"/api/holds/{hold!.Id}", created.Headers.Location!.OriginalString);
        Assert.Equal(("active", 5, (Guid?)null), (hold.Status, hold.Quantity, hold.BookingId));
        Assert.Equal(Hold.HoldFor, hold.ExpiresAtUtc - hold.CreatedAtUtc);
        Assert.Equal(quote, hold.Quote);

        Assert.Equal(3, await SeatsLeftAsync(guest, date, start, guests: 1));
        Assert.Null(await SeatsLeftAsync(guest, date, start, guests: 4));

        var reread = await guest.GetFromJsonAsync<HoldResponse>($"/api/holds/{hold.Id}");
        Assert.Equal(("active", hold.ExpiresAtUtc), (reread!.Status, reread.ExpiresAtUtc));
    }

    [Fact]
    public async Task Seats_held_by_one_guest_are_not_sold_to_another()
    {
        using var first = await factory.SignedInClientAsync(Guest);
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        var (date, start) = Slot(DayOfWeek.Monday, 9, 0);

        using var five = await HoldAsync(first, (await SaveQuoteAsync(first, start, 5)).Id!.Value, "not-sold-twice-1");
        using var four = await HoldAsync(second, (await SaveQuoteAsync(second, start, 4)).Id!.Value, "not-sold-twice-2");
        using var three = await HoldAsync(second, (await SaveQuoteAsync(second, start, 3)).Id!.Value, "not-sold-twice-3");

        Assert.Equal(HttpStatusCode.Created, five.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (four.StatusCode, await four.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.Created, three.StatusCode);
        Assert.Null(await SeatsLeftAsync(first, date, start, guests: 1));
    }

    [Fact]
    public async Task An_expired_hold_frees_its_seats_and_can_no_longer_be_confirmed()
    {
        using var first = await factory.SignedInClientAsync(Guest);
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        var (date, start) = Slot(DayOfWeek.Tuesday, 8, 0);
        var waitingQuote = await SaveQuoteAsync(second, start, 4);

        using var placed = await HoldAsync(first, (await SaveQuoteAsync(first, start, 6)).Id!.Value, "expiry-frees-seats-1");
        var hold = await placed.Content.ReadFromJsonAsync<HoldResponse>();
        using var blocked = await HoldAsync(second, waitingQuote.Id!.Value, "expiry-frees-seats-2");
        Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (blocked.StatusCode, await blocked.ProblemCodeAsync()));

        factory.Clock.Advance(Hold.HoldFor + TimeSpan.FromSeconds(1));

        var expired = await first.GetFromJsonAsync<HoldResponse>($"/api/holds/{hold!.Id}");
        Assert.Equal("expired", expired!.Status);
        Assert.Equal(8, await SeatsLeftAsync(first, date, start, guests: 1));

        using var late = await ConfirmAsync(first, hold.Id, "expiry-frees-seats-3");
        Assert.Equal((HttpStatusCode.Conflict, "hold_expired"), (late.StatusCode, await late.ProblemCodeAsync()));

        // The waiting guest's quote is still valid (15 minutes) and the seats are back on sale.
        using var retried = await HoldAsync(second, waitingQuote.Id!.Value, "expiry-frees-seats-4");
        Assert.Equal(HttpStatusCode.Created, retried.StatusCode);
        Assert.Equal(4, await SeatsLeftAsync(first, date, start, guests: 1));
    }

    [Fact]
    public async Task Retrying_a_hold_with_the_same_key_returns_the_first_hold_and_claims_seats_once()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (date, start) = Slot(DayOfWeek.Tuesday, 9, 0);
        var quote = await SaveQuoteAsync(guest, start, 2);
        var other = await SaveQuoteAsync(guest, start, 1);

        using var firstTry = await HoldAsync(guest, quote.Id!.Value, "hold-retry-key-1");
        using var retry = await HoldAsync(guest, quote.Id!.Value, "hold-retry-key-1");
        using var reused = await HoldAsync(guest, other.Id!.Value, "hold-retry-key-1");

        var original = await firstTry.Content.ReadFromJsonAsync<HoldResponse>();
        var replayed = await retry.Content.ReadFromJsonAsync<HoldResponse>();
        Assert.Equal(HttpStatusCode.Created, firstTry.StatusCode);
        Assert.Equal(HttpStatusCode.OK, retry.StatusCode);
        Assert.Equal("true", Assert.Single(retry.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal((original!.Id, original.ExpiresAtUtc), (replayed!.Id, replayed.ExpiresAtUtc));
        Assert.Equal((HttpStatusCode.Conflict, "idempotency_key_reused"), (reused.StatusCode, await reused.ProblemCodeAsync()));
        Assert.Equal(6, await SeatsLeftAsync(guest, date, start, guests: 1));
    }

    [Theory]
    [InlineData(null, "idempotency_key_required")]
    [InlineData("   ", "idempotency_key_required")]
    [InlineData("short", "idempotency_key_invalid")]
    [InlineData("has spaces in it", "idempotency_key_invalid")]
    public async Task Holds_and_confirmations_need_a_well_formed_idempotency_key(string? key, string code)
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (_, start) = Slot(DayOfWeek.Wednesday, 8, 0);
        var quote = await SaveQuoteAsync(guest, start, 1);

        using var hold = await HoldAsync(guest, quote.Id!.Value, key);
        using var confirm = await ConfirmAsync(guest, Guid.NewGuid(), key);

        Assert.Equal((HttpStatusCode.BadRequest, code), (hold.StatusCode, await hold.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.BadRequest, code), (confirm.StatusCode, await confirm.ProblemCodeAsync()));
    }

    [Fact]
    public async Task Confirming_twice_with_the_same_key_makes_one_booking_and_one_outbox_event()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (date, start) = Slot(DayOfWeek.Wednesday, 9, 0);
        var quote = await SaveQuoteAsync(guest, start, 3);
        var hold = await (await HoldAsync(guest, quote.Id!.Value, "confirm-once-hold")).Content.ReadFromJsonAsync<HoldResponse>();

        using var confirmed = await ConfirmAsync(guest, hold!.Id, "confirm-once-key-1");
        using var retried = await ConfirmAsync(guest, hold.Id, "confirm-once-key-1");
        using var otherKey = await ConfirmAsync(guest, hold.Id, "confirm-once-key-2");

        var booking = await confirmed.Content.ReadFromJsonAsync<BookingResponse>();
        var replay = await retried.Content.ReadFromJsonAsync<BookingResponse>();
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        Assert.Equal($"/api/bookings/{booking!.Id}", confirmed.Headers.Location!.OriginalString);
        Assert.Matches("^VF-[0-9A-HJKMNP-TV-Z]{4}-[0-9A-HJKMNP-TV-Z]{4}$", booking.ConfirmationCode);
        Assert.Equal(("confirmed", hold.Id, 3, quote.Price.Currency, quote.Price.TotalMinor), (booking.Status, booking.HoldId, booking.Quantity, booking.Currency, booking.TotalMinor));
        Assert.Equal(quote, booking.Quote);
        Assert.Equal(HttpStatusCode.OK, retried.StatusCode);
        Assert.Equal("true", Assert.Single(retried.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal((booking.Id, booking.ConfirmationCode, booking.ConfirmedAtUtc), (replay!.Id, replay.ConfirmationCode, replay.ConfirmedAtUtc));
        Assert.Equal((HttpStatusCode.Conflict, "hold_already_confirmed"), (otherKey.StatusCode, await otherKey.ProblemCodeAsync()));

        var holdAfter = await guest.GetFromJsonAsync<HoldResponse>($"/api/holds/{hold.Id}");
        Assert.Equal(("confirmed", (Guid?)booking.Id), (holdAfter!.Status, holdAfter.BookingId));
        Assert.Equal(booking, await guest.GetFromJsonAsync<BookingResponse>($"/api/bookings/{booking.Id}"));

        // The booking keeps the seats after the hold's ten minutes are over.
        factory.Clock.Advance(Hold.HoldFor + TimeSpan.FromMinutes(1));
        Assert.Equal(5, await SeatsLeftAsync(guest, date, start, guests: 1));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var events = await db.OutboxEvents.Where(item => item.AggregateId == booking.Id).ToListAsync();
        var confirmedEvent = Assert.Single(events);
        Assert.Equal((OutboxEvent.BookingConfirmed, "booking", (DateTimeOffset?)null), (confirmedEvent.Type, confirmedEvent.AggregateType, confirmedEvent.DispatchedAtUtc));
        var payload = JsonDocument.Parse(confirmedEvent.Payload).RootElement;
        Assert.Equal(booking.ConfirmationCode, payload.GetProperty("confirmationCode").GetString());
        Assert.Equal(quote.Price.TotalMinor, payload.GetProperty("totalMinor").GetInt64());
        Assert.False(payload.TryGetProperty("email", out _));
        Assert.Equal(1, await db.Bookings.CountAsync(item => item.HoldId == hold.Id));
    }

    [Fact]
    public async Task A_confirm_key_cannot_be_reused_for_another_hold()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (_, start) = Slot(DayOfWeek.Thursday, 8, 0);
        var firstHold = await (await HoldAsync(guest, (await SaveQuoteAsync(guest, start, 1)).Id!.Value, "reuse-confirm-hold-1")).Content.ReadFromJsonAsync<HoldResponse>();
        var secondHold = await (await HoldAsync(guest, (await SaveQuoteAsync(guest, start, 1)).Id!.Value, "reuse-confirm-hold-2")).Content.ReadFromJsonAsync<HoldResponse>();

        using var first = await ConfirmAsync(guest, firstHold!.Id, "reuse-confirm-key");
        using var second = await ConfirmAsync(guest, secondHold!.Id, "reuse-confirm-key");

        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "idempotency_key_reused"), (second.StatusCode, await second.ProblemCodeAsync()));
        Assert.Equal("active", (await guest.GetFromJsonAsync<HoldResponse>($"/api/holds/{secondHold.Id}"))!.Status);
    }

    [Fact]
    public async Task The_booking_keeps_the_quoted_price_when_the_host_changes_prices_during_the_hold()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (_, start) = Slot(DayOfWeek.Thursday, 9, 0);
        var quote = await SaveQuoteAsync(guest, start, 2);
        var hold = await (await HoldAsync(guest, quote.Id!.Value, "frozen-price-hold")).Content.ReadFromJsonAsync<HoldResponse>();

        using var current = await host.GetAsync($"/api/host/venues/{Riverside}/pricing");
        var pricing = await current.Content.ReadFromJsonAsync<VenuePricingResponse>();
        using var raised = await host.PutPricingAsync(
            Riverside,
            new
            {
                currency = pricing!.Currency,
                serviceFeeBasisPoints = 2_000,
                serviceFeeFixedMinor = 500,
                taxLabel = pricing.TaxLabel,
                taxRateBasisPoints = pricing.TaxRateBasisPoints,
                rules = new[] { new { label = "Everything doubled", roomId = (Guid?)null, weekdays = Array.Empty<string>(), hourlyRateMinor = 9_900L } },
            },
            current.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.OK, raised.StatusCode);

        var booking = await (await ConfirmAsync(guest, hold!.Id, "frozen-price-confirm")).Content.ReadFromJsonAsync<BookingResponse>();

        Assert.Equal(quote.Price.TotalMinor, booking!.TotalMinor);
        Assert.Equal(quote.Price, booking.Quote.Price);
    }

    [Fact]
    public async Task Other_guests_cannot_see_hold_or_confirm_what_is_not_theirs()
    {
        using var owner = await factory.SignedInClientAsync(Guest);
        using var other = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        using var host = await factory.SignedInClientAsync("host@example.test");
        using var anonymous = factory.CreateClient();
        var (_, start) = Slot(DayOfWeek.Friday, 8, 0);
        var quote = await SaveQuoteAsync(owner, start, 1);
        var hold = await (await HoldAsync(owner, quote.Id!.Value, "privacy-hold-1")).Content.ReadFromJsonAsync<HoldResponse>();
        var booking = await (await ConfirmAsync(owner, hold!.Id, "privacy-confirm-1")).Content.ReadFromJsonAsync<BookingResponse>();
        var unconfirmed = await (await HoldAsync(owner, (await SaveQuoteAsync(owner, start, 1)).Id!.Value, "privacy-hold-2")).Content.ReadFromJsonAsync<HoldResponse>();

        using var foreignQuote = await HoldAsync(other, quote.Id!.Value, "privacy-hold-3");
        using var foreignHold = await other.GetAsync($"/api/holds/{hold.Id}");
        using var foreignConfirm = await ConfirmAsync(other, unconfirmed!.Id, "privacy-confirm-2");
        using var foreignBooking = await other.GetAsync($"/api/bookings/{booking!.Id}");
        using var hostHold = await HoldAsync(host, quote.Id!.Value, "privacy-hold-4");
        using var anonymousHold = await HoldAsync(anonymous, quote.Id!.Value, "privacy-hold-5");

        Assert.Equal((HttpStatusCode.NotFound, "quote_not_found"), (foreignQuote.StatusCode, await foreignQuote.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "hold_not_found"), (foreignHold.StatusCode, await foreignHold.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "hold_not_found"), (foreignConfirm.StatusCode, await foreignConfirm.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "booking_not_found"), (foreignBooking.StatusCode, await foreignBooking.ProblemCodeAsync()));
        Assert.Equal(HttpStatusCode.Forbidden, hostHold.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousHold.StatusCode);
        Assert.Equal("active", (await owner.GetFromJsonAsync<HoldResponse>($"/api/holds/{unconfirmed.Id}"))!.Status);
    }

    [Fact]
    public async Task An_expired_quote_cannot_be_held()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var (_, start) = Slot(DayOfWeek.Friday, 9, 0);
        var quote = await SaveQuoteAsync(guest, start, 1);

        factory.Clock.Advance(TimeSpan.FromMinutes(16));
        using var response = await HoldAsync(guest, quote.Id!.Value, "expired-quote-hold");

        Assert.Equal((HttpStatusCode.Conflict, "quote_expired"), (response.StatusCode, await response.ProblemCodeAsync()));
    }

    private static (DateOnly Date, DateTimeOffset Start) Slot(DayOfWeek day, int hour, int minute)
    {
        var date = DemoDates.Next(day);
        return (date, DemoDates.Utc(Madrid, date, new TimeOnly(hour, minute)));
    }

    private static async Task<QuoteResponse> SaveQuoteAsync(HttpClient client, DateTimeOffset start, int party)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new { venueId = Riverside, roomId = QuietRoom, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!;
    }

    private static Task<HttpResponseMessage> HoldAsync(HttpClient client, Guid quoteId, string? key) =>
        SendAsync(client, "/api/holds", new { quoteId }, key);

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid holdId, string? key) =>
        SendAsync(client, "/api/bookings/confirm", new { holdId }, key);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, object body, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        }

        return await client.SendAsync(request);
    }

    /// <summary>Seats left in the Quiet Room slot as public search shows them; null when the slot is not listed.</summary>
    private static async Task<int?> SeatsLeftAsync(HttpClient client, DateOnly date, DateTimeOffset start, int guests)
    {
        var availability = await client.GetFromJsonAsync<VenueAvailabilityResponse>(
            $"/api/venues/{Riverside}/availability?date={DemoDates.Iso(date)}&guests={guests}");
        var room = Assert.Single(availability!.Rooms, item => item.RoomId == QuietRoom);
        return room.Slots.SingleOrDefault(slot => slot.StartUtc == start)?.SeatsLeft;
    }
}
