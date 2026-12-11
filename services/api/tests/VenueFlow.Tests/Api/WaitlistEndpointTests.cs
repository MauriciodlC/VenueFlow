using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Bookings;
using VenueFlow.Domain.Messaging;
using VenueFlow.Domain.Waitlist;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Operations;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Tests.Api;

/// <summary>Shared steps for the waitlist tests on the Quiet Room at Riverside (8 seats).</summary>
internal static class WaitlistSteps
{
    /// <summary>Adds a guest account with the demo password and returns its email.</summary>
    public static async Task<string> AddGuestAsync(BookingApiFactory factory, string name)
    {
        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var email = $"{name.ToLowerInvariant().Replace(' ', '.')}-{Guid.NewGuid():N}@example.test";
        var guest = UserAccount.Create(Guid.NewGuid(), email, name, UserRole.Guest);
        scope.ServiceProvider.GetRequiredService<AccountPasswords>().Set(guest, SeededApiFactory.DemoPassword);
        db.Users.Add(guest);
        await db.SaveChangesAsync();
        return email;
    }

    public static async Task<QuoteResponse> QuoteAsync(HttpClient client, DateTimeOffset start, int party)
    {
        using var quoted = await client.PostAsJsonAsync(
            "/api/quotes",
            new { venueId = CancellationSteps.Riverside, roomId = CancellationSteps.QuietRoom, startUtc = start, partySize = party });
        Assert.Equal(HttpStatusCode.Created, quoted.StatusCode);
        return (await quoted.Content.ReadFromJsonAsync<QuoteResponse>())!;
    }

    public static Task<HttpResponseMessage> JoinAsync(HttpClient client, Guid? quoteId, string key) =>
        PostAsync(client, "/api/waitlist", new { quoteId }, key);

    /// <summary>Quotes the party and joins the slot's waitlist; asserts it was created.</summary>
    public static async Task<WaitlistEntryResponse> QueueAsync(HttpClient client, DateTimeOffset start, int party, string key)
    {
        var quote = await QuoteAsync(client, start, party);
        using var joined = await JoinAsync(client, quote.Id, key);
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        return (await joined.Content.ReadFromJsonAsync<WaitlistEntryResponse>())!;
    }

    public static async Task<WaitlistEntryResponse> EntryAsync(HttpClient client, Guid entryId) =>
        (await client.GetFromJsonAsync<WaitlistEntryResponse>($"/api/waitlist/{entryId}"))!;

    public static Task<HttpResponseMessage> AcceptAsync(HttpClient client, Guid offerId, string key) =>
        PostAsync(client, $"/api/waitlist-offers/{offerId}/accept", new { }, key);

    public static Task<HttpResponseMessage> DeclineAsync(HttpClient client, Guid offerId) =>
        client.PostAsJsonAsync($"/api/waitlist-offers/{offerId}/decline", new { });

    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object body, string key)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation(IdempotencyKeys.HeaderName, key);
        return await client.SendAsync(request);
    }
}

/// <summary>
/// Joining, offers made by cancellations and declines, accepting and the queue
/// order (in-memory database: the rules, not the row locks). Every test uses
/// its own slot 9+ days out.
/// </summary>
public sealed class WaitlistEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    [Fact]
    public async Task A_sold_out_slot_queues_guests_and_a_cancellation_offers_the_freed_seats_as_real_holds()
    {
        using var owner = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        using var third = await factory.SignedInClientAsync(await WaitlistSteps.AddGuestAsync(factory, "Tara Third"));
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Tuesday, 11, 0, minDaysAhead: 9);
        var full = await CancellationSteps.BookAsync(owner, start, 8, "wait-full");

        // Availability lists the slot as sold out (waitlist-able) instead of dropping it.
        var availability = await second.GetFromJsonAsync<VenueAvailabilityResponse>(
            $"/api/venues/{CancellationSteps.Riverside}/availability?date={DemoDates.Iso(date)}&guests=2");
        var room = Assert.Single(availability!.Rooms, item => item.RoomId == CancellationSteps.QuietRoom);
        Assert.DoesNotContain(room.Slots, slot => slot.StartUtc == start);
        Assert.Equal(0, Assert.Single(room.SoldOutSlots, slot => slot.StartUtc == start).SeatsLeft);

        // Sold out: the hold fails, the waitlist takes the same quote.
        var quote = await WaitlistSteps.QuoteAsync(second, start, 2);
        using (var hold = await WaitlistSteps.PostAsync(second, "/api/holds", new { quoteId = quote.Id }, "wait-second-hold"))
        {
            Assert.Equal((HttpStatusCode.Conflict, "inventory_unavailable"), (hold.StatusCode, await hold.ProblemCodeAsync()));
        }

        using var joined = await WaitlistSteps.JoinAsync(second, quote.Id, "wait-second-join");
        using var replayed = await WaitlistSteps.JoinAsync(second, quote.Id, "wait-second-join");
        using var twice = await WaitlistSteps.JoinAsync(second, quote.Id, "wait-second-again");
        var entry = (await joined.Content.ReadFromJsonAsync<WaitlistEntryResponse>())!;
        Assert.Equal(HttpStatusCode.Created, joined.StatusCode);
        Assert.Equal(
            ("waiting", (int?)1, 2, start, start.AddMinutes(30), "Europe/Madrid", (WaitlistOfferResponse?)null),
            (entry.Status, entry.Position, entry.PartySize, entry.SlotStartUtc, entry.SlotEndUtc, entry.TimeZoneId, entry.Offer));
        Assert.Equal(HttpStatusCode.OK, replayed.StatusCode);
        Assert.Equal("true", Assert.Single(replayed.Headers.GetValues("Idempotent-Replayed")));
        Assert.Equal(entry.Id, (await replayed.Content.ReadFromJsonAsync<WaitlistEntryResponse>())!.Id);
        Assert.Equal((HttpStatusCode.Conflict, "waitlist_already_joined"), (twice.StatusCode, await twice.ProblemCodeAsync()));

        var thirdEntry = await WaitlistSteps.QueueAsync(third, start, 3, "wait-third-join");
        Assert.Equal((int?)2, thirdEntry.Position);
        Assert.Contains(await second.GetFromJsonAsync<List<WaitlistEntryResponse>>("/api/waitlist") ?? [], item => item.Id == entry.Id);
        using (var foreign = await owner.GetAsync($"/api/waitlist/{entry.Id}"))
        {
            Assert.Equal((HttpStatusCode.NotFound, "waitlist_entry_not_found"), (foreign.StatusCode, await foreign.ProblemCodeAsync()));
        }

        // The cancellation hands 2 + 3 seats to the queue in the same step; 3 stay on sale.
        using (var cancelled = await CancellationSteps.CancelAsync(owner, full.Id))
        {
            Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        }

        entry = await WaitlistSteps.EntryAsync(second, entry.Id);
        thirdEntry = await WaitlistSteps.EntryAsync(third, thirdEntry.Id);
        Assert.Equal(("offered", (int?)null, "pending"), (entry.Status, entry.Position, entry.Offer?.Status));
        Assert.Equal(("offered", "pending"), (thirdEntry.Status, thirdEntry.Offer?.Status));
        var offer = entry.Offer!;
        Assert.Equal(offer.CreatedAtUtc + WaitlistOffer.OfferFor, offer.ExpiresAtUtc);
        Assert.Equal(3, await CancellationSteps.SeatsLeftAsync(owner, date, start));

        // The offer's hold can only be used through the offer, and only by its guest.
        using (var direct = await WaitlistSteps.PostAsync(second, "/api/bookings/confirm", new { holdId = offer.HoldId }, "wait-direct-confirm"))
        {
            Assert.Equal((HttpStatusCode.Conflict, "hold_is_waitlist_offer"), (direct.StatusCode, await direct.ProblemCodeAsync()));
        }

        using (var stolen = await WaitlistSteps.AcceptAsync(owner, offer.Id, "wait-stolen-accept"))
        {
            Assert.Equal((HttpStatusCode.NotFound, "waitlist_offer_not_found"), (stolen.StatusCode, await stolen.ProblemCodeAsync()));
        }

        using var accepted = await WaitlistSteps.AcceptAsync(second, offer.Id, "wait-second-accept");
        using var acceptedAgain = await WaitlistSteps.AcceptAsync(second, offer.Id, "wait-second-accept");
        using var otherKey = await WaitlistSteps.AcceptAsync(second, offer.Id, "wait-second-accept-2");
        var booking = (await accepted.Content.ReadFromJsonAsync<BookingResponse>())!;
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        Assert.Equal(("confirmed", 2, offer.HoldId, quote.Id, quote.Price.TotalMinor), (booking.Status, booking.Quantity, booking.HoldId, booking.Quote.Id, booking.TotalMinor));
        Assert.Equal(HttpStatusCode.OK, acceptedAgain.StatusCode);
        Assert.Equal(booking.Id, (await acceptedAgain.Content.ReadFromJsonAsync<BookingResponse>())!.Id);
        Assert.Equal((HttpStatusCode.Conflict, "waitlist_offer_accepted"), (otherKey.StatusCode, await otherKey.ProblemCodeAsync()));
        entry = await WaitlistSteps.EntryAsync(second, entry.Id);
        Assert.Equal(("booked", "accepted", (Guid?)booking.Id), (entry.Status, entry.Offer!.Status, entry.Offer.BookingId));

        // Declining gives the seats back (nobody else is waiting) and repeats harmlessly.
        using var declined = await WaitlistSteps.DeclineAsync(third, thirdEntry.Offer!.Id);
        using var declinedAgain = await WaitlistSteps.DeclineAsync(third, thirdEntry.Offer.Id);
        using var acceptDeclined = await WaitlistSteps.AcceptAsync(third, thirdEntry.Offer.Id, "wait-third-accept");
        var afterDecline = (await declined.Content.ReadFromJsonAsync<WaitlistEntryResponse>())!;
        Assert.Equal((HttpStatusCode.OK, "declined", "declined"), (declined.StatusCode, afterDecline.Status, afterDecline.Offer!.Status));
        Assert.Equal((HttpStatusCode.OK, "true"), (declinedAgain.StatusCode, Assert.Single(declinedAgain.Headers.GetValues("Idempotent-Replayed"))));
        Assert.Equal((HttpStatusCode.Conflict, "waitlist_offer_declined"), (acceptDeclined.StatusCode, await acceptDeclined.ProblemCodeAsync()));
        Assert.Equal(6, await CancellationSteps.SeatsLeftAsync(owner, date, start));

        using var scope = factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var made = await db.OutboxEvents.Where(item => item.Type == OutboxEvent.WaitlistOfferMade).ToListAsync();
        var payload = JsonDocument.Parse(Assert.Single(made, item => item.AggregateId == offer.Id).Payload).RootElement;
        Assert.Equal((entry.Id, 2), (payload.GetProperty("entryId").GetGuid(), payload.GetProperty("quantity").GetInt32()));
        Assert.Contains(made, item => item.AggregateId == thirdEntry.Offer.Id);
        Assert.Equal(HoldStatus.Released, (await db.Holds.SingleAsync(item => item.Id == thirdEntry.Offer.HoldId)).Status);
    }

    [Fact]
    public async Task Only_a_party_that_no_longer_fits_can_join()
    {
        using var guest = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        var (_, start) = CancellationSteps.Slot(DayOfWeek.Wednesday, 15, 0, minDaysAhead: 9);
        await CancellationSteps.BookAsync(guest, start, 6, "wait-fits");

        var fits = await WaitlistSteps.QuoteAsync(second, start, 2);
        var tooMany = await WaitlistSteps.QuoteAsync(second, start, 3);
        using var refused = await WaitlistSteps.JoinAsync(second, fits.Id, "wait-fits-join");
        using var joined = await WaitlistSteps.JoinAsync(second, tooMany.Id, "wait-fits-join-3");
        using var reused = await WaitlistSteps.JoinAsync(second, fits.Id, "wait-fits-join-3");
        using var noKey = await second.PostAsJsonAsync("/api/waitlist", new { quoteId = tooMany.Id });
        using var foreignQuote = await WaitlistSteps.JoinAsync(guest, tooMany.Id, "wait-foreign-quote");

        Assert.Equal((HttpStatusCode.Conflict, "seats_available"), (refused.StatusCode, await refused.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.Created, (string?)null), (joined.StatusCode, joined.IsSuccessStatusCode ? null : await joined.Content.ReadAsStringAsync()));
        Assert.Equal((HttpStatusCode.Conflict, "idempotency_key_reused"), (reused.StatusCode, await reused.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.BadRequest, "idempotency_key_required"), (noKey.StatusCode, await noKey.ProblemCodeAsync()));
        Assert.Equal((HttpStatusCode.NotFound, "quote_not_found"), (foreignQuote.StatusCode, await foreignQuote.ProblemCodeAsync()));
    }

    [Fact]
    public async Task The_queue_is_first_come_first_served_and_a_large_party_at_the_front_is_not_overtaken()
    {
        using var owner = await factory.SignedInClientAsync(CancellationSteps.Guest);
        using var first = await factory.SignedInClientAsync(await WaitlistSteps.AddGuestAsync(factory, "Fay First"));
        using var next = await factory.SignedInClientAsync(await WaitlistSteps.AddGuestAsync(factory, "Ned Next"));
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Thursday, 9, 0, minDaysAhead: 9);
        var small = await CancellationSteps.BookAsync(owner, start, 3, "wait-fifo-small");
        var large = await CancellationSteps.BookAsync(owner, start, 5, "wait-fifo-large");
        var front = await WaitlistSteps.QueueAsync(first, start, 4, "wait-fifo-first");
        var behind = await WaitlistSteps.QueueAsync(next, start, 2, "wait-fifo-next");

        // Three seats free: the front party of four doesn't fit, so nobody behind it is offered either.
        using (var cancelled = await CancellationSteps.CancelAsync(owner, small.Id))
        {
            Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        }

        Assert.Equal(("waiting", (int?)1), ((await WaitlistSteps.EntryAsync(first, front.Id)).Status, (await WaitlistSteps.EntryAsync(first, front.Id)).Position));
        Assert.Equal(("waiting", (int?)2), ((await WaitlistSteps.EntryAsync(next, behind.Id)).Status, (await WaitlistSteps.EntryAsync(next, behind.Id)).Position));
        Assert.Equal(3, await CancellationSteps.SeatsLeftAsync(owner, date, start));

        using (var cancelled = await CancellationSteps.CancelAsync(owner, large.Id))
        {
            Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        }

        Assert.Equal("offered", (await WaitlistSteps.EntryAsync(first, front.Id)).Status);
        Assert.Equal("offered", (await WaitlistSteps.EntryAsync(next, behind.Id)).Status);
        Assert.Equal(2, await CancellationSteps.SeatsLeftAsync(owner, date, start));
    }
}

/// <summary>Offers running out, with the test clock moved forward (own fixture: the clock affects every request).</summary>
public sealed class WaitlistExpiryEndpointTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    [Fact]
    public async Task An_unanswered_offer_lapses_and_the_sweep_offers_the_seats_to_the_next_entry()
    {
        var firstEmail = await WaitlistSteps.AddGuestAsync(factory, "Lia Late");
        var nextEmail = await WaitlistSteps.AddGuestAsync(factory, "Max Next");
        var owner = await factory.SignedInClientAsync(CancellationSteps.Guest);
        var first = await factory.SignedInClientAsync(firstEmail);
        var next = await factory.SignedInClientAsync(nextEmail);
        var (date, start) = CancellationSteps.Slot(DayOfWeek.Friday, 10, 0, minDaysAhead: 9);
        var full = await CancellationSteps.BookAsync(owner, start, 8, "wait-expiry-full");
        var late = await WaitlistSteps.QueueAsync(first, start, 6, "wait-expiry-first");
        var waiting = await WaitlistSteps.QueueAsync(next, start, 6, "wait-expiry-next");
        using (var cancelled = await CancellationSteps.CancelAsync(owner, full.Id))
        {
            Assert.Equal(HttpStatusCode.Created, cancelled.StatusCode);
        }

        var offer = (await WaitlistSteps.EntryAsync(first, late.Id)).Offer!;
        Assert.Equal(("waiting", (int?)1), ((await WaitlistSteps.EntryAsync(next, waiting.Id)).Status, (await WaitlistSteps.EntryAsync(next, waiting.Id)).Position));
        owner.Dispose();
        first.Dispose();
        next.Dispose();

        // Past the offer's expiry the seats are free again and the offer reads as expired at once.
        factory.Clock.Advance(offer.ExpiresAtUtc - factory.Clock.GetUtcNow());
        first = await factory.SignedInClientAsync(firstEmail);
        next = await factory.SignedInClientAsync(nextEmail);
        var lapsed = await WaitlistSteps.EntryAsync(first, late.Id);
        Assert.Equal(("lapsed", "expired"), (lapsed.Status, lapsed.Offer!.Status));
        using (var tooLate = await WaitlistSteps.AcceptAsync(first, offer.Id, "wait-expiry-accept"))
        {
            Assert.Equal((HttpStatusCode.Conflict, "waitlist_offer_expired"), (tooLate.StatusCode, await tooLate.ProblemCodeAsync()));
        }

        var pass = await factory.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None);
        Assert.Equal(1, pass.WaitlistOffersMade);
        var promoted = await WaitlistSteps.EntryAsync(next, waiting.Id);
        Assert.Equal(("offered", "pending"), (promoted.Status, promoted.Offer!.Status));
        Assert.Equal(2, await CancellationSteps.SeatsLeftAsync(next, date, start));

        // A second pass changes nothing; the lapsed entry is closed for good.
        Assert.Equal(0, (await factory.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None)).WaitlistOffersMade);
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            var entry = await db.WaitlistEntries.SingleAsync(item => item.Id == late.Id);
            var stored = await db.WaitlistOffers.SingleAsync(item => item.Id == offer.Id);
            Assert.Equal((WaitlistEntryStatus.Lapsed, WaitlistOfferStatus.Expired), (entry.Status, stored.Status));
            Assert.Equal(HoldStatus.Expired, (await db.Holds.SingleAsync(item => item.Id == offer.HoldId)).Status);
        }

        first.Dispose();
        next.Dispose();
    }
}
