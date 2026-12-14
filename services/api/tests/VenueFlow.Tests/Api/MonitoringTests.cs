using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Net;
using System.Net.Http.Json;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Operations;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Infrastructure.Operations;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>
/// The operations status endpoint and the service's metrics: a stuck sweep or
/// relay shows up as an alert, a working pass clears it, and the instruments
/// record passes and confirmations without ids.
/// </summary>
public sealed class MonitoringTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    private const string StatusPath = "/api/admin/operations/status";
    private const string Madrid = "Europe/Madrid";

    [Fact]
    public async Task Stranded_holds_a_stuck_relay_and_parked_events_raise_alerts_until_the_worker_deals_with_them()
    {
        using var admin = await factory.SignedInClientAsync("admin@example.test");
        using var guest = await factory.SignedInClientAsync("guest@example.test");

        var quiet = await StatusAsync(admin);
        Assert.Equal(("ok", 0, 0, 0), (quiet.Status, quiet.StrandedHolds, quiet.OutboxParked, quiet.Alerts.Count));

        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Thursday), new TimeOnly(8, 0));
        var hold = await HoldAsync(guest, start, 2, "monitor-hold-1");
        var stuck = await AddEventAsync();
        var held = await StatusAsync(admin);
        Assert.Equal(("ok", 1), (held.Status, held.ActiveHolds));

        // Ten minutes of hold time plus the 2-minute grace, and nobody swept or relayed.
        factory.Clock.Advance(TimeSpan.FromMinutes(13));
        var alerting = await StatusAsync(admin);
        Assert.Equal("alert", alerting.Status);
        Assert.Equal((0, 1), (alerting.ActiveHolds, alerting.StrandedHolds));
        Assert.True(alerting.OldestDueOutboxSeconds >= 13 * 60);
        Assert.Equal(
            [OperationsMonitor.StrandedHolds, OperationsMonitor.OutboxBacklog],
            alerting.Alerts.Select(alert => alert.Code).ToArray());

        // An event that fails its only attempt is parked and stays an alert after the pass.
        var publisher = new ScriptedPublisher();
        publisher.FailFor[stuck] = new OutboxPublishException("smtp_unavailable", "relay down");
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var options = new OperationsOptions { OutboxMaxAttempts = 1 };
            var relay = ActivatorUtilities.CreateInstance<OutboxRelay>(scope.ServiceProvider, publisher, options);
            await relay.RelayBatchAsync(CancellationToken.None);
        }

        await factory.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None);

        using var response = await admin.GetAsync(StatusPath);
        var body = await response.Content.ReadAsStringAsync();
        var after = (await response.Content.ReadFromJsonAsync<OperationsStatusResponse>())!;
        Assert.Equal("no-store", response.Headers.CacheControl?.ToString());
        Assert.Equal(("alert", 0, 0, 1), (after.Status, after.StrandedHolds, after.OutboxDue, after.OutboxParked));
        var parked = Assert.Single(after.Alerts);
        Assert.Equal((OperationsMonitor.OutboxParked, 1), (parked.Code, parked.Count));

        // Counts only: no ids or accounts in the answer.
        Assert.DoesNotContain(hold.Id.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(stuck.ToString(), body, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("@example.test", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Only_admins_read_the_operations_status()
    {
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(StatusPath)).StatusCode);
        foreach (var role in new[] { "guest", "host", "staff" })
        {
            using var client = await factory.SignedInClientAsync($"{role}@example.test");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(StatusPath)).StatusCode);
        }
    }

    [Fact]
    public async Task Passes_and_confirmations_are_recorded_by_outcome_without_ids()
    {
        var measurements = new ConcurrentBag<(string Instrument, double Value, Dictionary<string, object?> Tags)>();
        using var listener = new MeterListener();
        listener.InstrumentPublished = (instrument, meter) =>
        {
            if (instrument.Meter.Name == VenueFlowMetrics.MeterName)
            {
                meter.EnableMeasurementEvents(instrument);
            }
        };
        listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, ToDictionary(tags))));
        listener.SetMeasurementEventCallback<double>((instrument, value, tags, _) =>
            measurements.Add((instrument.Name, value, ToDictionary(tags))));
        listener.Start();

        using var guest = await factory.SignedInClientAsync("guest@example.test");
        var start = DemoDates.Utc(Madrid, DemoDates.Next(DayOfWeek.Thursday), new TimeOnly(10, 0));
        var hold = await HoldAsync(guest, start, 1, "monitor-metrics-1");
        using (var created = await SendAsync(guest, "/api/bookings/confirm", new { holdId = hold.Id }, "monitor-metrics-2"))
        using (var replayed = await SendAsync(guest, "/api/bookings/confirm", new { holdId = hold.Id }, "monitor-metrics-2"))
        using (var refused = await SendAsync(guest, "/api/bookings/confirm", new { holdId = Guid.NewGuid() }, "monitor-metrics-3"))
        {
            Assert.Equal(
                (HttpStatusCode.Created, HttpStatusCode.OK, HttpStatusCode.NotFound),
                (created.StatusCode, replayed.StatusCode, refused.StatusCode));
        }

        await factory.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None);
        listener.RecordObservableInstruments();

        var confirms = measurements.Where(item => item.Instrument == "venueflow.bookings.confirm.duration").ToList();
        foreach (var outcome in new[] { "created", "replayed", "refused" })
        {
            Assert.Contains(confirms, item => Equals(item.Tags.GetValueOrDefault("outcome"), outcome) && item.Value >= 0);
        }

        Assert.Contains(measurements, item => item.Instrument == "venueflow.outbox.deliveries"
            && Equals(item.Tags.GetValueOrDefault("result"), "dispatched") && item.Value >= 1);
        Assert.Contains(measurements, item => item.Instrument == "venueflow.operations.pass.duration"
            && Equals(item.Tags.GetValueOrDefault("result"), "ok"));

        // Tags are outcome codes only.
        Assert.All(measurements, item => Assert.All(item.Tags.Keys, key => Assert.Contains(key, new[] { "outcome", "result" })));
    }

    [Theory]
    [InlineData(9, 300)]
    [InlineData(120, 86_401)]
    public void Monitoring_thresholds_outside_their_range_stop_the_startup(int grace, int backlog)
    {
        var options = new MonitoringOptions { SweepGraceSeconds = grace, OutboxBacklogSeconds = backlog };
        Assert.Throws<InvalidOperationException>(options.Validate);
    }

    private static Dictionary<string, object?> ToDictionary(ReadOnlySpan<KeyValuePair<string, object?>> tags)
    {
        var result = new Dictionary<string, object?>();
        foreach (var tag in tags)
        {
            result[tag.Key] = tag.Value;
        }

        return result;
    }

    private static async Task<OperationsStatusResponse> StatusAsync(HttpClient admin)
    {
        using var response = await admin.GetAsync(StatusPath);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<OperationsStatusResponse>())!;
    }

    private async Task<Guid> AddEventAsync()
    {
        var id = Guid.NewGuid();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        db.OutboxEvents.Add(OutboxEvent.Create(id, "test.monitor", "test", Guid.NewGuid(), "{}", factory.Clock.GetUtcNow()));
        await db.SaveChangesAsync();
        return id;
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

    private static async Task<HttpResponseMessage> SendAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        return await client.SendAsync(request);
    }
}
