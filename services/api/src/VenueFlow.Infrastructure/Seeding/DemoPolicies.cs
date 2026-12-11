using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Policies;

namespace VenueFlow.Infrastructure.Seeding;

/// <summary>
/// Version 1 of a few policies for each demo venue (synthetic text), published
/// through the domain like a host's save and embedded with the deterministic
/// mock model. A venue policy that already exists is left alone, so a host's
/// later versions survive reseeding.
/// </summary>
public static class DemoPolicies
{
    public static readonly DateTimeOffset PublishedAt = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    public static string EmbeddingModel => $"{MockHashEmbeddingGenerator.ModelId}@{MockHashEmbeddingGenerator.Dimensions}";

    public static IReadOnlyList<(Guid VenueId, string Kind, string Title, string Body)> Texts { get; } =
    [
        (DemoVenues.RiversideStudioId, PolicyKinds.Cancellation, "Cancellation and refunds",
            """
            ## Refunds
            Cancel 7 days or more before the start and the booking is refunded in full.
            Cancel at least 48 hours before the start and half of the total is refunded.
            Later cancellations and no-shows are not refunded.

            ## How to cancel
            Cancel from My bookings. The refund preview shows the amount before you confirm.
            """),
        (DemoVenues.RiversideStudioId, PolicyKinds.HouseRules, "House rules",
            """
            ## Noise and hours
            Music must stay at conversation level after 20:00 because neighbours live above the studio.
            Bookings end on time; the next group may be waiting.

            ## Materials
            Paint, resin and glue are welcome on the workshop benches. Cover the benches with the sheets provided.
            Open flames, candles and smoke machines are not allowed anywhere in the studio.

            ## Pets
            Assistance dogs are welcome. Other pets are not allowed because of the workshop tools.
            """),
        (DemoVenues.RiversideStudioId, PolicyKinds.Accessibility, "Accessibility",
            """
            The street entrance is step-free and the doors are 90 cm wide.
            An accessible toilet is on the same floor as both rooms.
            The Quiet Room has adjustable lighting for guests sensitive to bright light.
            """),
        (DemoVenues.HarborLoftId, PolicyKinds.Cancellation, "Cancellation and refunds",
            """
            ## Refunds
            Cancel 7 days or more before the start for a full refund.
            Cancel at least 48 hours before the start for a refund of half the total.
            Cancellations closer to the start are not refunded.
            """),
        (DemoVenues.HarborLoftId, PolicyKinds.ArrivalAndParking, "Arrival and parking",
            """
            ## Arrival
            Reception on the ground floor checks guests in from 30 minutes before the booking starts.
            Take the lift to the third floor.

            ## Parking
            The building has no guest parking. A public car park is two blocks away on Calle 9.
            Bicycles can be left in the locked rack next to reception.
            """),
        (DemoVenues.HarborLoftId, PolicyKinds.FoodAndDrink, "Food and drink",
            """
            Guests may bring their own food and soft drinks.
            Alcohol needs written approval from the host at least 3 days before the event.
            The shared kitchen has a fridge and a coffee machine; leave it as you found it.
            """),
    ];

    /// <summary>Publishes the texts whose venue exists and has no policy of that kind yet. Returns how many.</summary>
    public static async Task<int> SeedAsync(VenueFlowDbContext db, Guid authorId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var venueIds = Texts.Select(text => text.VenueId).Distinct().ToList();
        var storedVenues = await db.Venues.Where(venue => venueIds.Contains(venue.Id)).Select(venue => venue.Id).ToListAsync(cancellationToken);
        var existing = await db.VenuePolicies
            .Where(policy => venueIds.Contains(policy.VenueId))
            .Select(policy => new { policy.VenueId, policy.Kind })
            .ToListAsync(cancellationToken);

        var added = 0;
        foreach (var (venueId, kind, title, body) in Texts)
        {
            if (!storedVenues.Contains(venueId) || existing.Any(item => item.VenueId == venueId && item.Kind == kind))
            {
                continue;
            }

            var policy = VenuePolicy.Create(Guid.CreateVersion7(), venueId, kind, PublishedAt);
            var version = policy.Publish(0, title, body, authorId, PublishedAt, Guid.CreateVersion7)!;
            db.VenuePolicies.Add(policy);
            db.VenuePolicyVersions.Add(version);
            db.PolicyChunkEmbeddings.AddRange(version.Chunks.Select(chunk => PolicyChunkEmbedding.Create(
                chunk,
                EmbeddingModel,
                MockHashEmbeddingGenerator.Embed(PolicyPublisher.EmbeddingText(chunk)),
                PublishedAt)));
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return added;
    }
}
