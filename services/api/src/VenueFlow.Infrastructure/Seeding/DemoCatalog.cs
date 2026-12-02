using System.Globalization;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Domain.Accounts;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Domain.Venues;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Infrastructure.Seeding;

/// <summary>How a catalog room opens; see <see cref="DemoCatalog"/>.</summary>
public enum CatalogHours
{
    /// <summary>Monday-Friday 09:00-18:00, 60-minute slots.</summary>
    Weekdays,

    /// <summary>Saturday and Sunday 10:00-16:00, 120-minute slots.</summary>
    Weekend,

    /// <summary>Every day 08:00-20:00, 30-minute slots.</summary>
    Daily,

    /// <summary>Monday-Saturday 17:00-22:00, 60-minute slots.</summary>
    Evenings,
}

public sealed record CatalogRoom(Guid Id, string Name, int Capacity, CatalogHours Hours);

/// <summary>A catalog venue's pricing: one rate for every room, plus a weekend rate when set.</summary>
public sealed record CatalogPricing(
    long HourlyRateMinor,
    long? WeekendRateMinor,
    int ServiceFeeBasisPoints,
    long ServiceFeeFixedMinor,
    string TaxLabel,
    int TaxRateBasisPoints);

/// <summary>One catalog venue as data, so tests can compute the expected search results from it.</summary>
public sealed record CatalogVenue(
    Guid Id,
    string Name,
    string City,
    string TimeZoneId,
    string Currency,
    VenueStatus Status,
    IReadOnlyList<CatalogRoom> Rooms,
    CatalogPricing? Pricing);

/// <summary>
/// Thirty synthetic venue variants for discovery and quote testing, seeded with
/// <c>seed --catalog</c> (<c>scripts/dev.sh setup</c> does this). They cover
/// eight cities, six currencies (JPY has no minor digits), timezones with and
/// without daylight saving, party sizes from 3 to 200, weekday/weekend/evening
/// hours, a free room, a published venue without prices, two listings in review
/// and two drafts (neither may ever show up for guests), a city typed in lower
/// case and a name starting with a lower-case letter. They belong to their own
/// host account, so the two original demo venues are unaffected.
/// </summary>
public static class DemoCatalog
{
    public const int VenueCount = 30;

    public static readonly Guid HostId = Guid.Parse("5e0a1d7c-3b2f-4a8e-9c61-0d4f7b2a9a06");

    public const string HostEmail = "catalog-host@example.test";

    private static readonly DayOfWeek[] Weekdays =
        [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static readonly DayOfWeek[] WeekendDays = [DayOfWeek.Saturday, DayOfWeek.Sunday];

    /// <summary>The catalog definition, in seed order. Ids are fixed.</summary>
    public static IReadOnlyList<CatalogVenue> Definitions { get; } = BuildDefinitions();

    public static UserAccount BuildHost() => UserAccount.Create(HostId, HostEmail, "Carla Catalog", UserRole.Host);

    /// <summary>The opening rules a room with these hours gets.</summary>
    public static IReadOnlyList<OpeningRuleInput> OpeningRules(CatalogHours hours) => hours switch
    {
        CatalogHours.Weekdays => Weekly(Weekdays, 9, 18, 60),
        CatalogHours.Weekend => Weekly(WeekendDays, 10, 16, 120),
        CatalogHours.Daily => Weekly([.. Weekdays, .. WeekendDays], 8, 20, 30),
        CatalogHours.Evenings => Weekly([.. Weekdays, DayOfWeek.Saturday], 17, 22, 60),
        _ => throw new ArgumentOutOfRangeException(nameof(hours), hours, null),
    };

    /// <summary>New venue aggregates on every call, built through the domain factories.</summary>
    public static IReadOnlyList<Venue> BuildVenues() => Definitions.Select(BuildVenue).ToList();

    /// <summary>New schedules on every call, keyed by room id.</summary>
    public static IReadOnlyDictionary<Guid, RoomSchedule> BuildSchedules() =>
        Definitions
            .SelectMany(venue => venue.Rooms)
            .ToDictionary(
                room => room.Id,
                room =>
                {
                    var schedule = RoomSchedule.Empty(room.Id);
                    schedule.Replace(OpeningRules(room.Hours), [], Guid.CreateVersion7);
                    return schedule;
                });

    /// <summary>New pricing on every call for the venues that have prices, keyed by venue id.</summary>
    public static IReadOnlyDictionary<Guid, VenuePricing> BuildPricing() =>
        Definitions
            .Where(venue => venue.Pricing is not null)
            .ToDictionary(venue => venue.Id, BuildPricing);

    /// <summary>
    /// Adds the catalog host and whichever catalog venues are missing, each with
    /// its schedules and pricing. Venues already present are left alone, so the
    /// seed can run any number of times. Returns the number of venues added.
    /// </summary>
    public static async Task<int> SeedAsync(
        VenueFlowDbContext db,
        AccountPasswords passwords,
        string? demoPassword,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        ArgumentNullException.ThrowIfNull(passwords);

        if (!await db.Users.AnyAsync(account => account.Id == HostId, cancellationToken))
        {
            if (string.IsNullOrWhiteSpace(demoPassword))
            {
                throw new InvalidOperationException(
                    "Demo:Password is not set. scripts/dev.sh setup generates one in infra/compose/.env (DEMO_PASSWORD).");
            }

            var host = BuildHost();
            passwords.Set(host, demoPassword);
            db.Users.Add(host);
        }

        var ids = Definitions.Select(venue => venue.Id).ToList();
        var existing = await db.Venues
            .Where(venue => ids.Contains(venue.Id))
            .Select(venue => venue.Id)
            .ToListAsync(cancellationToken);
        var missing = DemoSeeder.SelectMissing(BuildVenues(), existing);

        var schedules = BuildSchedules();
        var pricing = BuildPricing();
        foreach (var venue in missing)
        {
            db.Venues.Add(venue);
            db.RoomSchedules.AddRange(venue.Rooms.Select(room => schedules[room.Id]));
            if (pricing.TryGetValue(venue.Id, out var venuePricing))
            {
                db.VenuePricing.Add(venuePricing);
            }
        }

        if (db.ChangeTracker.HasChanges())
        {
            await db.SaveChangesAsync(cancellationToken);
        }

        return missing.Count;
    }

    private static Venue BuildVenue(CatalogVenue definition)
    {
        var venue = Venue.Create(definition.Id, HostId, definition.Name, definition.TimeZoneId);
        venue.UpdateDetails(
            definition.Name,
            definition.TimeZoneId,
            $"Synthetic catalog venue in {definition.City.Trim()} with {definition.Rooms.Count} bookable room(s).",
            definition.City,
            $"{definition.Name} street 1 (synthetic address)",
            definition.Rooms.Max(room => room.Capacity) >= 50
                ? "Step-free entrance and an accessible toilet."
                : null);
        foreach (var room in definition.Rooms)
        {
            venue.AddRoom(room.Id, room.Name, room.Capacity);
        }

        if (definition.Status is VenueStatus.InReview or VenueStatus.Published)
        {
            venue.SubmitForReview();
        }

        if (definition.Status is VenueStatus.Published)
        {
            venue.Approve();
        }

        return venue;
    }

    private static VenuePricing BuildPricing(CatalogVenue definition)
    {
        var prices = definition.Pricing!;
        var rules = new List<PriceRuleInput>();
        if (prices.WeekendRateMinor is { } weekend)
        {
            rules.Add(new PriceRuleInput("Weekend rate", null, WeekendDays, null, null, weekend));
        }

        rules.Add(new PriceRuleInput("Standard rate", null, [], null, null, prices.HourlyRateMinor));

        var pricing = VenuePricing.Empty(definition.Id);
        pricing.Replace(
            new VenuePricingInput(
                definition.Currency,
                prices.ServiceFeeBasisPoints,
                prices.ServiceFeeFixedMinor,
                prices.TaxLabel,
                prices.TaxRateBasisPoints,
                rules),
            definition.Rooms.Select(room => room.Id).ToHashSet(),
            Guid.CreateVersion7);
        return pricing;
    }

    private static List<OpeningRuleInput> Weekly(IEnumerable<DayOfWeek> days, int startHour, int endHour, int slotMinutes) =>
        days.Select(day => new OpeningRuleInput(day, new TimeOnly(startHour, 0), new TimeOnly(endHour, 0), slotMinutes)).ToList();

    private static List<CatalogVenue> BuildDefinitions()
    {
        const string Madrid = "Europe/Madrid";
        const string Bogota = "America/Bogota";
        const string Lisbon = "Europe/Lisbon";
        const string London = "Europe/London";
        const string MexicoCity = "America/Mexico_City";
        const string Tokyo = "Asia/Tokyo";
        const string NewYork = "America/New_York";

        var vat21 = (Label: "VAT (demo)", Bps: 2_100);
        var iva19 = (Label: "IVA (demo)", Bps: 1_900);
        var iva23 = (Label: "IVA (demo)", Bps: 2_300);
        var vat20 = (Label: "VAT (demo)", Bps: 2_000);
        var iva16 = (Label: "IVA (demo)", Bps: 1_600);
        var jct10 = (Label: "Consumption tax (demo)", Bps: 1_000);
        var nyc = (Label: "Sales tax (demo)", Bps: 888);

        var venues = new List<CatalogVenue>();
        var number = 0;

        void Add(
            string name,
            string city,
            string zone,
            string currency,
            VenueStatus status,
            (string Name, int Capacity, CatalogHours Hours)[] rooms,
            (long Rate, long? Weekend, int FeeBps, long FeeFixed, (string Label, int Bps) Tax)? pricing)
        {
            number++;
            var venueId = CatalogId(number, 0);
            venues.Add(new CatalogVenue(
                venueId,
                name,
                city,
                zone,
                currency,
                status,
                rooms.Select((room, index) => new CatalogRoom(CatalogId(number, index + 1), room.Name, room.Capacity, room.Hours)).ToList(),
                pricing is { } price
                    ? new CatalogPricing(price.Rate, price.Weekend, price.FeeBps, price.FeeFixed, price.Tax.Label, price.Tax.Bps)
                    : null));
        }

        const VenueStatus Published = VenueStatus.Published;

        Add("Alameda Workshop Rooms", "Madrid", Madrid, "EUR", Published, [("Bench Room", 16, CatalogHours.Weekdays), ("Studio B", 6, CatalogHours.Daily)], (1_100, null, 700, 0, vat21));
        Add("Atocha Meeting House", "Madrid", Madrid, "EUR", Published, [("Board Room", 12, CatalogHours.Weekdays)], (1_600, null, 800, 50, vat21));
        Add("la Fábrica Coworking", "madrid", Madrid, "EUR", Published, [("Nave", 60, CatalogHours.Daily)], (800, 1_000, 500, 0, vat21));
        Add("Retiro Garden Pavilion", "Madrid", Madrid, "EUR", Published, [("Pavilion", 120, CatalogHours.Weekend)], (2_200, null, 1_000, 100, vat21));
        Add("Chamberí Loft", "Madrid", Madrid, "EUR", VenueStatus.InReview, [("Loft", 20, CatalogHours.Weekdays)], (1_300, null, 800, 0, vat21));
        Add("Lavapiés Print Shop", "Madrid", Madrid, "EUR", VenueStatus.Draft, [("Press Room", 10, CatalogHours.Weekdays)], (900, null, 800, 0, vat21));
        Add("Candelaria Studio", "Bogota", Bogota, "COP", Published, [("Sala Grande", 30, CatalogHours.Weekdays)], (2_000_000, null, 500, 0, iva19));
        Add("Chapinero Hub", "Bogota", Bogota, "COP", Published, [("Pod 1", 4, CatalogHours.Daily), ("Pod 2", 4, CatalogHours.Daily)], (3_500_000, 4_000_000, 600, 0, iva19));
        Add("Usaquén Terrace", "Bogota", Bogota, "COP", Published, [("Terrace", 80, CatalogHours.Evenings)], (2_800_000, null, 500, 0, iva19));
        Add("Teusaquillo Classroom", "Bogota", Bogota, "COP", Published, [("Classroom", 35, CatalogHours.Weekdays)], null);
        Add("Poblado Makers Lab", "Medellin", Bogota, "COP", Published, [("Lab", 25, CatalogHours.Weekdays), ("Quiet Corner", 3, CatalogHours.Daily)], (2_200_000, null, 500, 0, iva19));
        Add("Laureles Event Hall", "Medellin", Bogota, "COP", Published, [("Hall", 200, CatalogHours.Weekend)], (1_500_000, null, 400, 0, iva19));
        Add("Alfama Atelier", "Lisbon", Lisbon, "EUR", Published, [("Atelier", 14, CatalogHours.Weekdays)], (1_000, null, 800, 50, iva23));
        Add("Belém River Rooms", "Lisbon", Lisbon, "EUR", Published, [("River Room", 40, CatalogHours.Daily), ("Pier Room", 10, CatalogHours.Daily)], (1_250, 1_500, 800, 50, iva23));
        Add("LX Factory Bay", "Lisbon", Lisbon, "EUR", Published, [("Bay", 70, CatalogHours.Evenings)], (900, null, 500, 0, iva23));
        Add("Shoreditch Studio", "London", London, "GBP", Published, [("Studio", 18, CatalogHours.Weekdays)], (1_800, null, 1_000, 0, vat20));
        Add("Southbank Rehearsal Rooms", "London", London, "GBP", Published, [("Room A", 30, CatalogHours.Daily), ("Room B", 8, CatalogHours.Daily)], (1_500, 1_750, 1_000, 0, vat20));
        Add("Camden Loft", "London", London, "GBP", Published, [("Loft", 50, CatalogHours.Evenings)], (2_000, null, 1_200, 150, vat20));
        Add("Hackney Workshop", "London", London, "GBP", VenueStatus.InReview, [("Workshop", 12, CatalogHours.Weekdays)], (1_400, null, 1_000, 0, vat20));
        Add("Roma Norte Taller", "Mexico City", MexicoCity, "MXN", Published, [("Taller", 20, CatalogHours.Weekdays)], (25_000, null, 800, 0, iva16));
        Add("Coyoacán Courtyard", "Mexico City", MexicoCity, "MXN", Published, [("Courtyard", 90, CatalogHours.Weekend)], (18_000, null, 800, 0, iva16));
        Add("Condesa Meeting Rooms", "Mexico City", MexicoCity, "MXN", Published, [("Sala 1", 8, CatalogHours.Daily), ("Sala 2", 8, CatalogHours.Daily)], (30_000, 35_000, 900, 500, iva16));
        Add("Shibuya Creative Space", "Tokyo", Tokyo, "JPY", Published, [("Main Floor", 40, CatalogHours.Weekdays)], (2_500, null, 1_000, 0, jct10));
        Add("Nakameguro Tatami Room", "Tokyo", Tokyo, "JPY", Published, [("Tatami Room", 10, CatalogHours.Daily)], (3_000, 3_600, 1_000, 0, jct10));
        Add("Asakusa Hall", "Tokyo", Tokyo, "JPY", Published, [("Hall", 150, CatalogHours.Weekend)], (1_800, null, 800, 0, jct10));
        Add("Brooklyn Workshop Loft", "New York", NewYork, "USD", Published, [("Loft", 45, CatalogHours.Weekdays)], (2_400, null, 1_000, 0, nyc));
        Add("Midtown Boardroom", "New York", NewYork, "USD", Published, [("Boardroom", 16, CatalogHours.Weekdays)], (4_000, null, 1_200, 200, nyc));
        Add("Harlem Rehearsal Space", "New York", NewYork, "USD", Published, [("Space", 25, CatalogHours.Evenings)], (2_000, 2_500, 1_000, 0, nyc));
        Add("Queens Community Room", "New York", NewYork, "USD", Published, [("Community Room", 60, CatalogHours.Daily)], (0, null, 0, 0, (Label: "Sales tax (demo)", Bps: 0)));
        Add("Tribeca Gallery", "New York", NewYork, "USD", VenueStatus.Draft, [("Gallery", 100, CatalogHours.Weekend)], null);

        return venues;
    }

    /// <summary>Venue n is <c>…9c62-00nn00000000</c>; its room r is <c>…9c62-00nn000000rr</c>.</summary>
    private static Guid CatalogId(int venue, int room) =>
        Guid.Parse(string.Create(CultureInfo.InvariantCulture, $"5e0a1d7c-3b2f-4a8e-9c62-{venue:D4}{room:D8}"));
}
