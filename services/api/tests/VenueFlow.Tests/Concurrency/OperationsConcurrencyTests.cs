using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Operations;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Concurrency;

/// <summary>
/// Several relays and sweeps running at the same moment against real
/// PostgreSQL (as several API instances would): <c>FOR UPDATE SKIP LOCKED</c>
/// must hand every event and every expired hold to exactly one of them.
/// </summary>
public sealed class OperationsConcurrencyTests(PostgresBookingFactory factory) : IClassFixture<PostgresBookingFactory>
{
    private const string Madrid = "Europe/Madrid";

    [PostgresFact]
    public async Task Four_relays_at_once_deliver_every_event_exactly_once()
    {
        var ids = Enumerable.Range(0, 40).Select(_ => Guid.NewGuid()).ToArray();
        var poisoned = ids[7];
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var occurred = DateTimeOffset.UtcNow.AddSeconds(-1);
            db.OutboxEvents.AddRange(ids.Select(id => OutboxEvent.Create(id, "test.relay", "test", Guid.NewGuid(), """{"n":1}""", occurred)));
            await db.SaveChangesAsync();
        }

        var publisher = new ScriptedPublisher { Delay = TimeSpan.FromMilliseconds(15) };
        publisher.FailFor[poisoned] = new OutboxPublishException("smtp_rejected", "rejected");
        var options = new OperationsOptions { OutboxBatchSize = 5, OutboxMaxAttempts = 1 };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var relays = Enumerable.Range(0, 4).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            var claimed = 0;
            while (true)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var relay = ActivatorUtilities.CreateInstance<OutboxRelay>(scope.ServiceProvider, publisher, options);
                var result = await relay.RelayBatchAsync(CancellationToken.None);
                if (result.Claimed == 0)
                {
                    return claimed;
                }

                claimed += result.Claimed;
            }
        })).ToArray();
        gate.SetResult();
        var claimedPerRelay = await Task.WhenAll(relays);

        Assert.Equal(ids.Length, claimedPerRelay.Sum());
        Assert.True(claimedPerRelay.Count(count => count > 0) > 1, "the batches should have been spread over the relays");
        var delivered = publisher.Delivered.Where(message => ids.Contains(message.Id)).ToList();
        Assert.Equal(ids.Length - 1, delivered.Count);
        Assert.Equal(ids.Length - 1, delivered.Select(message => message.Id).Distinct().Count());

        await using var check = factory.Services.CreateAsyncScope();
        var stored = await check.ServiceProvider.GetRequiredService<VenueFlowDbContext>().OutboxEvents
            .AsNoTracking()
            .Where(item => ids.Contains(item.Id))
            .ToDictionaryAsync(item => item.Id);
        Assert.All(ids.Where(id => id != poisoned), id => Assert.Equal((1, true), (stored[id].Attempts, stored[id].DispatchedAtUtc.HasValue)));
        Assert.Equal((1, "smtp_rejected", true, false), (stored[poisoned].Attempts, stored[poisoned].LastErrorCode, stored[poisoned].FailedAtUtc.HasValue, stored[poisoned].DispatchedAtUtc.HasValue));
    }

    [PostgresFact]
    public async Task Sweeps_racing_each_other_and_confirmations_expire_each_stale_hold_once()
    {
        // Stale and live holds sit in different slots, so a confirmation (which also
        // tidies its own slot's run-out holds) never marks one the sweeps should count.
        var day = DemoDates.Next(DayOfWeek.Thursday);
        var staleSlot = DemoDates.Utc(Madrid, day, new TimeOnly(11, 0));
        var liveSlot = DemoDates.Utc(Madrid, day, new TimeOnly(11, 30));
        var guests = await Task.WhenAll(Enumerable.Range(0, 6).Select(SignInAsync));
        var holds = new HoldResponse[guests.Length];
        for (var index = 0; index < guests.Length; index++)
        {
            holds[index] = await HoldAsync(guests[index], index % 2 == 0 ? staleSlot : liveSlot, $"ops-race-hold-{index}");
        }

        // Half of the holds ran out (moved into the past in the database; the API clock is real).
        var stale = holds.Where((_, index) => index % 2 == 0).Select(hold => hold.Id).ToArray();
        var live = holds.Where((_, index) => index % 2 == 1).ToArray();
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            await db.Database.ExecuteSqlAsync(
                $"UPDATE holds SET created_at_utc = created_at_utc - interval '20 minutes', expires_at_utc = created_at_utc - interval '10 minutes' WHERE id = ANY({stale})");
        }

        var options = new OperationsOptions { HoldBatchSize = 1 };
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sweeps = Enumerable.Range(0, 3).Select(_ => Task.Run(async () =>
        {
            await gate.Task;
            var marked = 0;
            while (true)
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var sweeper = ActivatorUtilities.CreateInstance<HoldExpirySweeper>(scope.ServiceProvider, options);
                var batch = await sweeper.SweepBatchAsync(CancellationToken.None);
                if (batch == 0)
                {
                    return marked;
                }

                marked += batch;
            }
        })).ToArray();
        var confirms = live.Select((hold, index) => Task.Run(async () =>
        {
            await gate.Task;
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/bookings/confirm") { Content = JsonContent.Create(new { holdId = hold.Id }) };
            request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, $"ops-race-confirm-{index}");
            using var response = await guests[(index * 2) + 1].SendAsync(request);
            return response.StatusCode;
        })).ToArray();
        gate.SetResult();

        Assert.Equal(stale.Length, (await Task.WhenAll(sweeps)).Sum());
        Assert.All(await Task.WhenAll(confirms), status => Assert.Equal(HttpStatusCode.Created, status));

        await using var check = factory.Services.CreateAsyncScope();
        var db2 = check.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var ids = holds.Select(hold => hold.Id).ToArray();
        var stored = await db2.Holds.AsNoTracking().Where(hold => ids.Contains(hold.Id)).ToDictionaryAsync(hold => hold.Id);
        Assert.All(stale, id => Assert.Equal(HoldStatus.Expired, stored[id].Status));
        Assert.All(live, hold => Assert.Equal(HoldStatus.Confirmed, stored[hold.Id].Status));
        Assert.Equal(live.Length, await db2.Bookings.CountAsync(booking => ids.Contains(booking.HoldId)));

        foreach (var guest in guests)
        {
            guest.Dispose();
        }
    }

    private async Task<HttpClient> SignInAsync(int index)
    {
        var client = factory.CreateClient();
        using var response = await client.LoginAsync(PostgresBookingFactory.GuestEmail(index));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return client;
    }

    private static async Task<HoldResponse> HoldAsync(HttpClient client, DateTimeOffset start, string key)
    {
        using var quoted = await client.PostAsJsonAsync("/api/quotes", new { venueId = DemoVenues.RiversideStudioId, roomId = DemoSchedules.QuietRoomId, startUtc = start, partySize = 1 });
        Assert.Equal(HttpStatusCode.Created, quoted.StatusCode);
        var quote = (await quoted.Content.ReadFromJsonAsync<QuoteResponse>())!;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/holds") { Content = JsonContent.Create(new { quoteId = quote.Id }) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        using var held = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        return (await held.Content.ReadFromJsonAsync<HoldResponse>())!;
    }
}
