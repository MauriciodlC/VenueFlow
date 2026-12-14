using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Concurrency;

/// <summary>
/// Fifty signed-in clients attacking one 8-seat slot on real PostgreSQL. In
/// each burst the owners act on their own records while everyone else, at the
/// same moment, tries to confirm, replay, read or cancel those records with
/// their own sessions (and the owners' idempotency keys). Owners must get
/// exactly their own outcome, attackers nothing, and the slot is never sold
/// past its capacity, counting waitlist offers.
/// </summary>
public sealed class BookingAttackTests(PostgresBookingFactory factory) : IClassFixture<PostgresBookingFactory>
{
    private const int Seats = 8;
    private const int Clients = PostgresBookingFactory.GuestCount;

    [PostgresFact]
    public async Task Fifty_clients_mixing_holds_foreign_confirms_key_replays_and_cancels_never_oversell_or_cross_accounts()
    {
        // Nine or more days out, so cancellations owe a refund (and free the seats).
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Thursday, minDaysAhead: 9), new TimeOnly(16, 0));
        var clients = await Task.WhenAll(Enumerable.Range(0, Clients).Select(SignInAsync));
        try
        {
            // Parties of 1, 2 and 3 seats; everyone holds at once.
            var parties = Enumerable.Range(0, Clients).Select(index => 1 + (index % 3)).ToArray();
            var quotes = await Task.WhenAll(clients.Select((client, index) => QuoteAsync(client, start, parties[index])));
            var holds = await AllAtOnceAsync(Clients, index => SendAsync(clients[index], "/api/holds", new { quoteId = quotes[index].Id }, $"attack-hold-{index:D2}"));

            var owners = Enumerable.Range(0, Clients).Where(index => holds[index].Status == HttpStatusCode.Created).ToArray();
            var losers = Enumerable.Range(0, Clients).Except(owners).ToArray();
            Assert.NotEmpty(owners);
            Assert.InRange(owners.Sum(index => parties[index]), 1, Seats);
            Assert.All(losers, index => Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (holds[index].Status, holds[index].Code)));
            var heldIds = owners.ToDictionary(index => index, index => holds[index].Read<HoldResponse>().Id);

            // Burst 2: each owner confirms. Three attackers per owner, at the same
            // moment: confirm the owner's hold with the owner's key, replay the
            // owner's hold key on their own quote, read the owner's hold. The
            // losers also try to join the waitlist.
            var attackers = new Func<int, int>(slot => losers[slot % losers.Length]);
            var burst = new List<Func<Task<(string Kind, int Owner, int Caller, Result Result)>>>();
            for (var slot = 0; slot < owners.Length; slot++)
            {
                var owner = owners[slot];
                var holdId = heldIds[owner];
                var a = attackers(slot * 3);
                var b = attackers((slot * 3) + 1);
                var c = attackers((slot * 3) + 2);
                burst.Add(async () => ("confirm", owner, owner, await SendAsync(clients[owner], "/api/bookings/confirm", new { holdId }, $"attack-confirm-{owner:D2}")));
                burst.Add(async () => ("foreign-confirm", owner, a, await SendAsync(clients[a], "/api/bookings/confirm", new { holdId }, $"attack-confirm-{owner:D2}")));
                burst.Add(async () => ("foreign-hold-key", owner, b, await SendAsync(clients[b], "/api/holds", new { quoteId = quotes[b].Id }, $"attack-hold-{owner:D2}")));
                burst.Add(async () => ("foreign-read", owner, c, await GetAsync(clients[c], $"/api/holds/{holdId}")));
            }

            foreach (var loser in losers)
            {
                burst.Add(async () => ("join", -1, loser, await SendAsync(clients[loser], "/api/waitlist", new { quoteId = quotes[loser].Id }, $"attack-join-{loser:D2}")));
            }

            var second = await AllAtOnceAsync(burst.Count, index => burst[index]());
            var bookings = new Dictionary<int, BookingResponse>();
            foreach (var (kind, owner, caller, result) in second)
            {
                switch (kind)
                {
                    case "confirm":
                        Assert.Equal(HttpStatusCode.Created, result.Status);
                        bookings[owner] = result.Read<BookingResponse>();
                        break;
                    case "foreign-confirm":
                    case "foreign-read":
                        Assert.Equal((kind, HttpStatusCode.NotFound), (kind, result.Status));
                        break;
                    case "foreign-hold-key":
                        // The key belongs to another account: no replay of their hold, just a full slot.
                        Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (result.Status, result.Code));
                        Assert.DoesNotContain(heldIds[owner].ToString(), result.Body, StringComparison.OrdinalIgnoreCase);
                        break;
                    case "join":
                        Assert.True(
                            result.Status == HttpStatusCode.Created || (result.Status, result.Code) == (HttpStatusCode.Conflict, "seats_available"),
                            $"join by {caller}: {(int)result.Status} {result.Code}");
                        break;
                }

            }

            Assert.All(second.Where(item => item.Kind.StartsWith("foreign", StringComparison.Ordinal)), item =>
                Assert.All(bookings.Values, booking => Assert.DoesNotContain(booking.ConfirmationCode, item.Result.Body, StringComparison.Ordinal)));

            // Burst 3: owners cancel while attackers cancel, read and preview the
            // same bookings; the cancellations hand the seats to the waitlist.
            var third = await AllAtOnceAsync(owners.Length * 4, index =>
            {
                var owner = owners[index / 4];
                var booking = bookings[owner];
                var attacker = attackers(index);
                return (index % 4) switch
                {
                    0 => SendAsync(clients[owner], $"/api/bookings/{booking.Id}/cancel", new { }, null),
                    1 => SendAsync(clients[attacker], $"/api/bookings/{booking.Id}/cancel", new { }, null),
                    2 => GetAsync(clients[attacker], $"/api/bookings/{booking.Id}"),
                    _ => GetAsync(clients[attacker], $"/api/bookings/{booking.Id}/cancellation-preview"),
                };
            });
            for (var index = 0; index < third.Length; index++)
            {
                var expected = index % 4 == 0 ? HttpStatusCode.Created : HttpStatusCode.NotFound;
                Assert.Equal((index, expected), (index, third[index].Status));
                if (index % 4 != 0)
                {
                    Assert.Equal("booking_not_found", third[index].Code);
                }
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var slotRow = await db.InventorySlots.SingleAsync(item => item.RoomId == DemoSchedules.QuietRoomId && item.StartUtc == start);
            var stored = await db.Bookings.Where(item => item.SlotId == slotRow.Id).ToListAsync();
            var storedHolds = await db.Holds.Where(item => item.SlotId == slotRow.Id).ToListAsync();
            var quoteOwners = await db.QuoteSnapshots
                .Where(item => storedHolds.Select(hold => hold.QuoteId).Contains(item.Id))
                .ToDictionaryAsync(item => item.Id, item => item.GuestId);

            // One booking per owner, each on its owner's hold, all cancelled.
            Assert.Equal(owners.Length, stored.Count);
            Assert.All(stored, booking =>
            {
                var hold = storedHolds.Single(item => item.Id == booking.HoldId);
                Assert.Equal(hold.GuestId, booking.GuestId);
                Assert.Equal(BookingStatus.RefundPending, booking.Status);
            });

            // Every hold (ordinary or waitlist offer) belongs to whoever saved its quote.
            Assert.All(storedHolds, hold => Assert.Equal((Guid?)quoteOwners[hold.QuoteId], (Guid?)hold.GuestId));

            // Seats taken now: live bookings plus active holds (offers included), never past capacity.
            var live = stored.Where(item => item.Status is BookingStatus.Confirmed or BookingStatus.CheckedIn).Sum(item => item.Quantity)
                + storedHolds.Where(item => item.Status == HoldStatus.Active).Sum(item => item.Quantity);
            Assert.InRange(live, 0, slotRow.TotalCapacity);
            Assert.Equal(Seats, slotRow.TotalCapacity);
            Assert.Equal(owners.Length, await db.BookingCancellations.CountAsync(item => stored.Select(booking => booking.Id).Contains(item.BookingId)));
        }
        finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }
    }

    private async Task<HttpClient> SignInAsync(int index)
    {
        var client = factory.CreateClient();
        using var response = await client.LoginAsync(PostgresBookingFactory.GuestEmail(index));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<QuoteResponse> QuoteAsync(HttpClient client, DateTimeOffset start, int party)
    {
        using var response = await client.PostAsJsonAsync("/api/quotes", new { venueId = DemoVenues.RiversideStudioId, roomId = DemoSchedules.QuietRoomId, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!;
    }

    private static async Task<T[]> AllAtOnceAsync<T>(int count, Func<int, Task<T>> send)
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

    private static async Task<Result> SendAsync(HttpClient client, string path, object body, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        }

        using var response = await client.SendAsync(request);
        return await ResultAsync(response);
    }

    private static async Task<Result> GetAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return await ResultAsync(response);
    }

    private static async Task<Result> ResultAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        string? code = null;
        if (!response.IsSuccessStatusCode && text.Length > 0)
        {
            using var problem = JsonDocument.Parse(text);
            code = problem.RootElement.TryGetProperty("code", out var value) ? value.GetString() : null;
        }

        return new Result(response.StatusCode, code, text);
    }

    private sealed record Result(HttpStatusCode Status, string? Code, string Body)
    {
        public T Read<T>() => JsonSerializer.Deserialize<T>(Body, new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
    }
}
