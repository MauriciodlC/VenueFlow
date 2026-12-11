using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Concurrency;

/// <summary>
/// The waitlist against real PostgreSQL: joins retried from two tabs, a
/// cancellation racing ordinary holds for the seats it frees, and accept and
/// decline racing on the same offer. The slot row lock is what keeps the queue
/// and the seat count consistent.
/// </summary>
public sealed class WaitlistConcurrencyTests(PostgresBookingFactory factory) : IClassFixture<PostgresBookingFactory>
{
    private const int Seats = 8;
    private const int Waiting = 6;
    private const int Racers = 20;

    [PostgresFact]
    public async Task A_cancellation_racing_new_holds_gives_the_queue_its_seats_first_and_never_oversells()
    {
        var start = DemoDates.Utc("Europe/Madrid", DemoDates.Next(DayOfWeek.Tuesday), new TimeOnly(14, 0));
        var guests = await Task.WhenAll(Enumerable.Range(0, 1 + Waiting + Racers).Select(SignInAsync));
        try
        {
            var full = await CancellationSteps.BookAsync(guests[0], start, Seats, "wl-race-full");

            // Six guests join, each from two tabs with the same key: six entries.
            var waitlisters = guests.Skip(1).Take(Waiting).ToArray();
            var joinQuotes = await Task.WhenAll(waitlisters.Select(guest => QuoteAsync(guest, start)));
            var joins = await AllAtOnceAsync(Waiting * 2, index => SendAsync(waitlisters[index / 2], "/api/waitlist", new { quoteId = joinQuotes[index / 2].Id }, $"wl-race-join-{index / 2}"));
            for (var guest = 0; guest < Waiting; guest++)
            {
                var pair = joins.Skip(guest * 2).Take(2).ToArray();
                Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], pair.Select(result => result.Status).Order());
                Assert.Single(pair.Select(result => result.Read<WaitlistEntryResponse>().Id).Distinct());
            }

            // The owner cancels while twenty other guests try to hold a seat each.
            var racers = guests.Skip(1 + Waiting).ToArray();
            var racerQuotes = await Task.WhenAll(racers.Select(guest => QuoteAsync(guest, start)));
            var results = await AllAtOnceAsync(Racers + 1, index => index == Racers
                ? SendAsync(guests[0], $"/api/bookings/{full.Id}/cancel", new { }, null)
                : SendAsync(racers[index], "/api/holds", new { quoteId = racerQuotes[index].Id }, $"wl-race-hold-{index:D2}"));

            Assert.Equal(HttpStatusCode.Created, results[Racers].Status);
            // Holds that reach the slot lock before the cancellation find it sold out;
            // after it, the queue already has its six seats. Either way at most two win.
            var holds = results.Take(Racers).ToArray();
            var won = holds.Count(result => result.Status == HttpStatusCode.Created);
            Assert.InRange(won, 0, Seats - Waiting);
            Assert.All(
                holds.Where(result => result.Status != HttpStatusCode.Created),
                result => Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (result.Status, result.Code)));

            var entries = await Task.WhenAll(waitlisters.Select(guest => guest.GetFromJsonAsync<List<WaitlistEntryResponse>>("/api/waitlist")));
            var offers = entries.Select(list => Assert.Single(list!).Offer!).ToArray();
            Assert.All(offers, offer => Assert.Equal("pending", offer.Status));

            // Each offered guest accepts from two tabs and declines from a third, all at once.
            var decisions = await AllAtOnceAsync(Waiting * 3, index =>
            {
                var guest = index / 3;
                return index % 3 == 2
                    ? SendAsync(waitlisters[guest], $"/api/waitlist-offers/{offers[guest].Id}/decline", new { }, null)
                    : SendAsync(waitlisters[guest], $"/api/waitlist-offers/{offers[guest].Id}/accept", new { }, $"wl-race-accept-{guest}");
            });

            var booked = 0;
            for (var guest = 0; guest < Waiting; guest++)
            {
                var accepts = decisions.Skip(guest * 3).Take(2).ToArray();
                var decline = decisions[(guest * 3) + 2];
                if (decline.Status == HttpStatusCode.OK)
                {
                    // The decline went first: both accepts were refused.
                    Assert.All(accepts, result => Assert.Equal((HttpStatusCode.Conflict, "waitlist_offer_declined"), (result.Status, result.Code)));
                }
                else
                {
                    Assert.Equal((HttpStatusCode.Conflict, "waitlist_offer_accepted"), (decline.Status, decline.Code));
                    Assert.Equal([HttpStatusCode.OK, HttpStatusCode.Created], accepts.Select(result => result.Status).Order());
                    Assert.Single(accepts.Select(result => result.Read<BookingResponse>().Id).Distinct());
                    booked++;
                }
            }

            await using var scope = factory.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var slot = await db.InventorySlots.SingleAsync(item => item.RoomId == CancellationSteps.QuietRoom && item.StartUtc == start);
            var now = DateTimeOffset.UtcNow;
            var held = await db.Holds.Where(item => item.SlotId == slot.Id && item.Status == HoldStatus.Active && item.ExpiresAtUtc > now).SumAsync(item => item.Quantity);
            var seated = await db.Bookings.Where(item => item.SlotId == slot.Id && BookingLifecycle.HoldsCapacity.Contains(item.Status)).SumAsync(item => item.Quantity);
            Assert.Equal(booked, await db.WaitlistOffers.CountAsync(item => item.SlotId == slot.Id && item.Status == WaitlistOfferStatus.Accepted));
            Assert.Equal(Waiting - booked, await db.WaitlistEntries.CountAsync(item => item.SlotId == slot.Id && item.Status == WaitlistEntryStatus.Declined));
            Assert.Equal(booked, await db.Holds.CountAsync(item => item.SlotId == slot.Id && item.Status == HoldStatus.Confirmed && item.IdempotencyKey.StartsWith("waitlist-offer:")));
            Assert.True(held + seated <= Seats, $"{held} held + {seated} booked > {Seats}");
            Assert.Equal(won + booked, held + seated);
        }
        finally
        {
            foreach (var guest in guests)
            {
                guest.Dispose();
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

    private static async Task<QuoteResponse> QuoteAsync(HttpClient client, DateTimeOffset start)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/quotes",
            new { venueId = CancellationSteps.Riverside, roomId = CancellationSteps.QuietRoom, startUtc = start, partySize = 1 });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<QuoteResponse>())!;
    }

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

    private static async Task<Result> SendAsync(HttpClient client, string path, object body, string? key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null)
        {
            request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        }

        using var response = await client.SendAsync(request);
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
