using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Bookings;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Concurrency;

/// <summary>
/// Many guests and retries hitting one slot at the same moment, against real
/// PostgreSQL, so the slot row lock, the re-check of the idempotency key after
/// it and the unique indexes are what keep the counts right. The Quiet Room at
/// Riverside has 8 seats in 30-minute weekday slots; each test uses its own slot.
/// </summary>
public sealed class BookingConcurrencyTests(PostgresBookingFactory factory) : IClassFixture<PostgresBookingFactory>
{
    private const string Madrid = "Europe/Madrid";
    private const int QuietRoomSeats = 8;
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid QuietRoom = DemoSchedules.QuietRoomId;

    [PostgresFact]
    public async Task Fifty_guests_racing_for_eight_seats_get_eight_holds_and_retried_confirms_book_each_once()
    {
        var start = SlotStart(DayOfWeek.Monday, new TimeOnly(10, 0));
        var guests = await Task.WhenAll(Enumerable.Range(0, PostgresBookingFactory.GuestCount).Select(SignInAsync));
        try
        {
            var quotes = await Task.WhenAll(guests.Select(guest => SaveQuoteAsync(guest, start, party: 1)));

            var holds = await AllAtOnceAsync(guests.Length, index => PostAsync(guests[index], "/api/holds", new { quoteId = quotes[index].Id }, $"race-hold-{index:D2}"));

            Assert.Equal(QuietRoomSeats, holds.Count(result => result.Status == HttpStatusCode.Created));
            Assert.All(
                holds.Where(result => result.Status != HttpStatusCode.Created),
                result => Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (result.Status, result.Code)));

            // Each winner confirms from two "tabs" at once with the same key, as a client retrying after a timeout would.
            var winners = holds
                .Select((result, index) => (result, index))
                .Where(item => item.result.Status == HttpStatusCode.Created)
                .Select(item => (Guest: guests[item.index], Hold: item.result.Read<HoldResponse>(), Key: $"race-confirm-{item.index:D2}"))
                .ToArray();
            var confirms = await AllAtOnceAsync(winners.Length * 2, index =>
            {
                var winner = winners[index / 2];
                return PostAsync(winner.Guest, "/api/bookings/confirm", new { holdId = winner.Hold.Id }, winner.Key);
            });

            for (var winner = 0; winner < winners.Length; winner++)
            {
                var pair = confirms.Skip(winner * 2).Take(2).ToArray();
                Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], pair.Select(result => result.Status).Order());
                Assert.Single(pair.Select(result => result.Read<BookingResponse>().Id).Distinct());
                Assert.Single(pair, result => result.Replayed);
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var slot = await db.InventorySlots.SingleAsync(item => item.RoomId == QuietRoom && item.StartUtc == start);
            var bookings = await db.Bookings.Where(item => item.SlotId == slot.Id).ToListAsync();
            var bookingIds = bookings.Select(item => item.Id).ToList();

            Assert.Equal(QuietRoomSeats, bookings.Count);
            Assert.Equal(QuietRoomSeats, bookings.Sum(item => item.Quantity));
            Assert.True(bookings.Sum(item => item.Quantity) <= slot.TotalCapacity);
            Assert.Equal(QuietRoomSeats, await db.Holds.CountAsync(item => item.SlotId == slot.Id));
            Assert.Equal(QuietRoomSeats, await db.OutboxEvents.CountAsync(item => bookingIds.Contains(item.AggregateId)));
        }
        finally
        {
            foreach (var guest in guests)
            {
                guest.Dispose();
            }
        }
    }

    [PostgresFact]
    public async Task Fifty_retries_with_one_key_make_one_hold_and_one_booking()
    {
        var start = SlotStart(DayOfWeek.Monday, new TimeOnly(11, 0));
        using var guest = await SignInAsync(0);
        var quote = await SaveQuoteAsync(guest, start, party: 3);

        var holds = await AllAtOnceAsync(50, _ => PostAsync(guest, "/api/holds", new { quoteId = quote.Id }, "retry-one-hold"));

        Assert.Single(holds, result => result.Status == HttpStatusCode.Created);
        Assert.Equal(49, holds.Count(result => result.Status == HttpStatusCode.OK && result.Replayed));
        var holdId = Assert.Single(holds.Select(result => result.Read<HoldResponse>().Id).Distinct());

        var confirms = await AllAtOnceAsync(50, _ => PostAsync(guest, "/api/bookings/confirm", new { holdId }, "retry-one-booking"));

        Assert.Single(confirms, result => result.Status == HttpStatusCode.Created);
        Assert.Equal(49, confirms.Count(result => result.Status == HttpStatusCode.OK && result.Replayed));
        Assert.Single(confirms.Select(result => result.Read<BookingResponse>().ConfirmationCode).Distinct());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var booking = await db.Bookings.SingleAsync(item => item.HoldId == holdId);
        Assert.Equal(1, await db.Holds.CountAsync(item => item.QuoteId == quote.Id));
        Assert.Equal(1, await db.OutboxEvents.CountAsync(item => item.AggregateId == booking.Id));
        Assert.Equal(HoldStatus.Confirmed, (await db.Holds.SingleAsync(item => item.Id == holdId)).Status);
    }

    [PostgresFact]
    public async Task Fifty_confirms_of_one_hold_with_different_keys_book_it_once_and_reject_the_rest()
    {
        var start = SlotStart(DayOfWeek.Monday, new TimeOnly(12, 0));
        using var guest = await SignInAsync(1);
        var quote = await SaveQuoteAsync(guest, start, party: 2);
        var placed = await PostAsync(guest, "/api/holds", new { quoteId = quote.Id }, "tabs-hold");
        var holdId = placed.Read<HoldResponse>().Id;

        // Fifty tabs, each with its own key for "confirm this hold".
        var confirms = await AllAtOnceAsync(50, index => PostAsync(guest, "/api/bookings/confirm", new { holdId }, $"tabs-confirm-{index:D2}"));

        Assert.Single(confirms, result => result.Status == HttpStatusCode.Created);
        Assert.All(
            confirms.Where(result => result.Status != HttpStatusCode.Created),
            result => Assert.Equal((HttpStatusCode.Conflict, "hold_already_confirmed"), (result.Status, result.Code)));

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        Assert.Equal(1, await db.Bookings.CountAsync(item => item.HoldId == holdId));
    }

    [PostgresFact]
    public async Task Fifty_simultaneous_cancels_of_one_booking_cancel_it_once_and_owe_one_refund()
    {
        // Nine or more days out, so the whole total is refunded.
        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Tuesday, minDaysAhead: 9), new TimeOnly(10, 0));
        using var guest = await SignInAsync(2);
        var quote = await SaveQuoteAsync(guest, start, party: 4);
        var holdId = (await PostAsync(guest, "/api/holds", new { quoteId = quote.Id }, "cancel-race-hold")).Read<HoldResponse>().Id;
        var booking = (await PostAsync(guest, "/api/bookings/confirm", new { holdId }, "cancel-race-confirm")).Read<BookingResponse>();

        var cancels = await AllAtOnceAsync(50, _ => PostAsync(guest, $"/api/bookings/{booking.Id}/cancel", new { expectedRefundMinor = booking.TotalMinor }, "unused-key"));

        Assert.Single(cancels, result => result.Status == HttpStatusCode.Created);
        Assert.Equal(49, cancels.Count(result => result.Status == HttpStatusCode.OK && result.Replayed));
        Assert.Single(cancels.Select(result => result.Read<CancellationResponse>().Id).Distinct());

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var stored = await db.Bookings.SingleAsync(item => item.Id == booking.Id);
        Assert.Equal((BookingStatus.RefundPending, 3), (stored.Status, stored.Version));
        Assert.Equal(1, await db.BookingCancellations.CountAsync(item => item.BookingId == booking.Id));
        Assert.Equal(booking.TotalMinor, (await db.RefundLedgerEntries.SingleAsync(item => item.BookingId == booking.Id)).AmountMinor);
        Assert.Equal([1, 2, 3], await db.BookingStatusChanges.Where(item => item.BookingId == booking.Id).OrderBy(item => item.Version).Select(item => item.Version).ToListAsync());
        Assert.Equal(2, await db.OutboxEvents.CountAsync(item => item.AggregateId == booking.Id));

        // The four seats are free again and can be held by the next guest.
        using var next = await SignInAsync(3);
        var nextQuote = await SaveQuoteAsync(next, start, party: QuietRoomSeats);
        Assert.Equal(HttpStatusCode.Created, (await PostAsync(next, "/api/holds", new { quoteId = nextQuote.Id }, "cancel-race-next-hold")).Status);
    }

    [PostgresFact]
    public async Task Twenty_desks_checking_in_one_booking_check_it_in_once()
    {
        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Wednesday, minDaysAhead: 9), new TimeOnly(10, 0));
        using var guest = await SignInAsync(4);
        var quote = await SaveQuoteAsync(guest, start, party: 2);
        var holdId = (await PostAsync(guest, "/api/holds", new { quoteId = quote.Id }, "checkin-race-hold")).Read<HoldResponse>().Id;
        var booking = (await PostAsync(guest, "/api/bookings/confirm", new { holdId }, "checkin-race-confirm")).Read<BookingResponse>();

        // The live API's clock can't move, so each desk is a coordinator with
        // its own connection and a clock ten minutes before the start.
        var desk = new FixedClock(start.AddMinutes(-10));
        var scopes = Enumerable.Range(0, 20).Select(_ => factory.Services.CreateAsyncScope()).ToList();
        try
        {
            using var gate = new SemaphoreSlim(0);
            var attempts = scopes
                .Select(scope => Task.Run(async () =>
                {
                    var coordinator = new BookingCoordinator(scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>(), desk);
                    await gate.WaitAsync();
                    return await coordinator.CheckInAsync(DemoAccounts.HostId, booking.Id, CancellationToken.None);
                }))
                .ToList();
            gate.Release(attempts.Count);
            var outcomes = await Task.WhenAll(attempts);

            Assert.Single(outcomes, outcome => !outcome.Replayed);
            Assert.Single(outcomes.Select(outcome => outcome.CheckedInAtUtc).Distinct());
        }
        finally
        {
            foreach (var scope in scopes)
            {
                await scope.DisposeAsync();
            }
        }

        await using var check = factory.Services.CreateAsyncScope();
        var db = check.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var stored = await db.Bookings.SingleAsync(item => item.Id == booking.Id);
        Assert.Equal((BookingStatus.CheckedIn, 2), (stored.Status, stored.Version));
        Assert.Equal([1, 2], await db.BookingStatusChanges.Where(item => item.BookingId == booking.Id).OrderBy(item => item.Version).Select(item => item.Version).ToListAsync());
        Assert.Equal(1, await db.OutboxEvents.CountAsync(item => item.AggregateId == booking.Id && item.Type == OutboxEvent.BookingCheckedIn));
    }

    private static DateTimeOffset SlotStart(DayOfWeek day, TimeOnly time) =>
        DemoDates.Utc(Madrid, DemoDates.Next(day), time);

    private async Task<HttpClient> SignInAsync(int index)
    {
        var client = factory.CreateClient();
        using var response = await client.LoginAsync(PostgresBookingFactory.GuestEmail(index));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<QuoteResponse> SaveQuoteAsync(HttpClient client, DateTimeOffset start, int party)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new { venueId = Riverside, roomId = QuietRoom, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!;
    }

    /// <summary>Starts every request, then releases them together so they reach the API at the same moment.</summary>
    private static async Task<Result[]> AllAtOnceAsync(int count, Func<int, Task<Result>> send)
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var tasks = Enumerable.Range(0, count)
            .Select(index => Task.Run(async () =>
            {
                await gate.Task;
                return await send(index);
            }))
            .ToArray();
        gate.SetResult();
        return await Task.WhenAll(tasks);
    }

    private static async Task<Result> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        var replayed = response.Headers.TryGetValues("Idempotent-Replayed", out var values) && values.Contains("true");
        string? code = null;
        if (!response.IsSuccessStatusCode && text.Length > 0)
        {
            using var problem = System.Text.Json.JsonDocument.Parse(text);
            code = problem.RootElement.TryGetProperty("code", out var value) ? value.GetString() : null;
        }

        return new Result(response.StatusCode, code, replayed, text);
    }

    private sealed record Result(HttpStatusCode Status, string? Code, bool Replayed, string Body)
    {
        public T Read<T>() => System.Text.Json.JsonSerializer.Deserialize<T>(Body, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
    }
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}
