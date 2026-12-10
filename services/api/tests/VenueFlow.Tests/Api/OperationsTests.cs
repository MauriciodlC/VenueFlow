using System.Collections.Concurrent;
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

namespace VenueFlow.Tests.Api;

/// <summary>A publisher the tests script: it fails for listed event ids and records what it was given.</summary>
public sealed class ScriptedPublisher : IOutboxPublisher
{
    public ConcurrentQueue<OutboxMessage> Delivered { get; } = new();

    public ConcurrentDictionary<Guid, Exception> FailFor { get; } = new();

    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    public async Task PublishAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        if (Delay > TimeSpan.Zero)
        {
            await Task.Delay(Delay, cancellationToken);
        }

        if (FailFor.TryGetValue(message.Id, out var error))
        {
            throw error;
        }

        Delivered.Enqueue(message);
    }
}

/// <summary>
/// The hold sweep and the outbox relay on the in-memory demo seed with a test
/// clock (rules and outcomes; row locking is covered by the PostgreSQL tests).
/// </summary>
public sealed class OperationsTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    private const string Guest = "guest@example.test";
    private const string Madrid = "Europe/Madrid";

    [Fact]
    public async Task The_sweep_marks_only_holds_whose_time_ran_out_and_leaves_their_seats_free()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Wednesday), new TimeOnly(8, 0));
        var stale = await HoldAsync(guest, start, 3, "ops-sweep-1");
        factory.Clock.Advance(TimeSpan.FromMinutes(6));
        var fresh = await HoldAsync(guest, start, 2, "ops-sweep-2");
        factory.Clock.Advance(TimeSpan.FromMinutes(5));

        var marked = await InScopeAsync(services => services.GetRequiredService<HoldExpirySweeper>().SweepBatchAsync(CancellationToken.None));
        var again = await InScopeAsync(services => services.GetRequiredService<HoldExpirySweeper>().SweepBatchAsync(CancellationToken.None));

        Assert.True(marked >= 1);
        Assert.Equal(0, again);
        var holds = await InScopeAsync(services => services.GetRequiredService<VenueFlowDbContext>().Holds
            .Where(hold => hold.Id == stale.Id || hold.Id == fresh.Id)
            .ToDictionaryAsync(hold => hold.Id));
        Assert.Equal(HoldStatus.Expired, holds[stale.Id].Status);
        Assert.Equal(factory.Clock.GetUtcNow(), holds[stale.Id].ClosedAtUtc!.Value, TimeSpan.FromMilliseconds(1));
        Assert.Equal(HoldStatus.Active, holds[fresh.Id].Status);

        // The fresh hold can still be confirmed; the swept one reads as expired, as before.
        using var confirmed = await ConfirmAsync(guest, fresh.Id, "ops-sweep-3");
        using var late = await ConfirmAsync(guest, stale.Id, "ops-sweep-4");
        Assert.Equal(HttpStatusCode.Created, confirmed.StatusCode);
        Assert.Equal((HttpStatusCode.Conflict, "hold_expired"), (late.StatusCode, await late.ProblemCodeAsync()));
    }

    [Fact]
    public async Task A_confirmed_booking_is_published_once_with_its_event_id()
    {
        using var guest = await factory.SignedInClientAsync(Guest);
        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Wednesday), new TimeOnly(9, 0));
        var hold = await HoldAsync(guest, start, 2, "ops-publish-1");
        using var confirmed = await ConfirmAsync(guest, hold.Id, "ops-publish-2");
        var booking = (await confirmed.Content.ReadFromJsonAsync<BookingResponse>())!;
        var publisher = new ScriptedPublisher();

        await RelayUntilQuietAsync(publisher);
        await RelayUntilQuietAsync(publisher);

        var message = Assert.Single(publisher.Delivered, item => item.AggregateId == booking.Id);
        Assert.Equal((OutboxEvent.BookingConfirmed, "booking", 1), (message.Type, message.AggregateType, message.Attempt));
        var stored = await EventAsync(message.Id);
        Assert.Equal((1, (string?)null, (DateTimeOffset?)null), (stored.Attempts, stored.LastErrorCode, stored.FailedAtUtc));
        Assert.NotNull(stored.DispatchedAtUtc);
    }

    [Fact]
    public async Task A_failing_delivery_is_retried_after_the_backoff_and_succeeds_later()
    {
        var item = await AddEventAsync();
        var publisher = new ScriptedPublisher();
        publisher.FailFor[item] = new OutboxPublishException("smtp_unavailable", "mail relay down");

        await RelayUntilQuietAsync(publisher);
        var afterFirst = await EventAsync(item);
        Assert.Equal((1, "smtp_unavailable"), (afterFirst.Attempts, afterFirst.LastErrorCode));
        Assert.Equal(factory.Clock.GetUtcNow() + TimeSpan.FromSeconds(5), afterFirst.NextAttemptAtUtc, TimeSpan.FromMilliseconds(1));

        // Not due yet: nothing happens.
        factory.Clock.Advance(TimeSpan.FromSeconds(4));
        await RelayUntilQuietAsync(publisher);
        Assert.Equal(1, (await EventAsync(item)).Attempts);

        publisher.FailFor.Clear();
        factory.Clock.Advance(TimeSpan.FromSeconds(1));
        await RelayUntilQuietAsync(publisher);

        var delivered = await EventAsync(item);
        Assert.Equal((2, (string?)null), (delivered.Attempts, delivered.LastErrorCode));
        Assert.NotNull(delivered.DispatchedAtUtc);
        Assert.Equal(2, Assert.Single(publisher.Delivered, message => message.Id == item).Attempt);
    }

    [Fact]
    public async Task Unknown_errors_and_timeouts_are_stored_as_codes_and_the_event_is_parked_after_the_last_attempt()
    {
        var crashing = await AddEventAsync();
        var healthy = await AddEventAsync();
        var publisher = new ScriptedPublisher();
        publisher.FailFor[crashing] = new InvalidOperationException("guest@example.test rejected");
        var policy = new OperationsOptions { OutboxMaxAttempts = 2, PublishTimeoutSeconds = 1 };

        await RelayUntilQuietAsync(publisher, policy);
        factory.Clock.Advance(TimeSpan.FromSeconds(5));
        await RelayUntilQuietAsync(publisher, policy);

        var parked = await EventAsync(crashing);
        Assert.Equal((2, "publish_failed"), (parked.Attempts, parked.LastErrorCode));
        Assert.NotNull(parked.FailedAtUtc);
        Assert.Null(parked.DispatchedAtUtc);
        Assert.DoesNotContain(publisher.Delivered, message => message.Id == crashing);

        // A parked event is never picked up again.
        factory.Clock.Advance(TimeSpan.FromHours(1));
        publisher.FailFor.Clear();
        await RelayUntilQuietAsync(publisher, policy);
        Assert.Equal(2, (await EventAsync(crashing)).Attempts);
        Assert.Contains(publisher.Delivered, message => message.Id == healthy);

        // A publisher that hangs past the timeout counts as publish_timeout.
        var hanging = await AddEventAsync();
        var stuck = new ScriptedPublisher { Delay = TimeSpan.FromSeconds(30) };
        await RelayUntilQuietAsync(stuck, policy);
        Assert.Equal((1, "publish_timeout"), ((await EventAsync(hanging)).Attempts, (await EventAsync(hanging)).LastErrorCode));
    }

    [Fact]
    public async Task One_pass_through_the_registered_services_sweeps_and_publishes()
    {
        await AddEventAsync();

        var result = await factory.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None);

        Assert.True(result.OutboxDispatched >= 1);
        Assert.Equal(0, result.OutboxFailed);
        var pending = await InScopeAsync(services => services.GetRequiredService<VenueFlowDbContext>().OutboxEvents
            .CountAsync(item => item.DispatchedAtUtc == null && item.FailedAtUtc == null));
        Assert.Equal(0, pending);
    }

    private async Task RelayUntilQuietAsync(IOutboxPublisher publisher, OperationsOptions? options = null)
    {
        for (var batch = 0; batch < 20; batch++)
        {
            var result = await InScopeAsync(services =>
            {
                var relay = ActivatorUtilities.CreateInstance<OutboxRelay>(services, publisher, options ?? services.GetRequiredService<OperationsOptions>());
                return relay.RelayBatchAsync(CancellationToken.None);
            });
            if (result.Claimed == 0)
            {
                return;
            }
        }
    }

    private async Task<Guid> AddEventAsync()
    {
        var id = Guid.NewGuid();
        await InScopeAsync(async services =>
        {
            var db = services.GetRequiredService<VenueFlowDbContext>();
            db.OutboxEvents.Add(OutboxEvent.Create(id, "test.ops", "test", Guid.NewGuid(), "{}", factory.Clock.GetUtcNow()));
            return await db.SaveChangesAsync();
        });
        return id;
    }

    private Task<OutboxEvent> EventAsync(Guid id) =>
        InScopeAsync(services => services.GetRequiredService<VenueFlowDbContext>().OutboxEvents.AsNoTracking().SingleAsync(item => item.Id == id));

    private async Task<T> InScopeAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider);
    }

    private static async Task<HoldResponse> HoldAsync(HttpClient client, DateTimeOffset start, int party, string key)
    {
        using var quoted = await client.PostAsJsonAsync("/api/quotes", new { venueId = DemoVenues.RiversideStudioId, roomId = DemoSchedules.QuietRoomId, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, quoted.StatusCode);
        var quote = (await quoted.Content.ReadFromJsonAsync<QuoteResponse>())!;
        using var held = await SendAsync(client, "/api/holds", new { quoteId = quote.Id }, key);
        Assert.Equal(HttpStatusCode.Created, held.StatusCode);
        return (await held.Content.ReadFromJsonAsync<HoldResponse>())!;
    }

    private static Task<HttpResponseMessage> ConfirmAsync(HttpClient client, Guid holdId, string key) =>
        SendAsync(client, "/api/bookings/confirm", new { holdId }, key);

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        return await client.SendAsync(request);
    }
}
