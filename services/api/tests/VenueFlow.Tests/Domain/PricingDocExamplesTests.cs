using System.Globalization;
using System.Text.Json;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Domain;

/// <summary>
/// Keeps <c>docs/pricing/pricing-assumptions.md</c> honest: every fee example
/// row and the JSON snapshot are recomputed with <see cref="PriceCalculator"/>
/// from the seeded pricing and must appear in the page exactly.
/// </summary>
public sealed class PricingDocExamplesTests
{
    private static readonly Lazy<string> Doc = new(() => File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "pricing", "pricing-assumptions.md")));

    public static TheoryData<string, string, string, int, DayOfWeek, int, int> Examples() => new()
    {
        { "Riverside Makers Studio, Workshop Hall", "weekday 09:00, 60 min", "riverside:hall", 3, DayOfWeek.Tuesday, 9 * 60, 60 },
        { "Riverside Makers Studio, Workshop Hall", "weekday 16:00, 60 min", "riverside:hall", 1, DayOfWeek.Thursday, 16 * 60, 60 },
        { "Riverside Makers Studio, Quiet Room", "weekday 08:30, 30 min", "riverside:quiet", 3, DayOfWeek.Monday, (8 * 60) + 30, 30 },
        { "Harbor Coworking Loft, Main Loft", "weekday 10:00, 120 min", "harbor:loft", 2, DayOfWeek.Monday, 10 * 60, 120 },
        { "Nakameguro Tatami Room", "Saturday 10:00, 30 min", "Nakameguro Tatami Room", 3, DayOfWeek.Saturday, 10 * 60, 30 },
        { "Midtown Boardroom", "weekday 09:00, 60 min", "Midtown Boardroom", 5, DayOfWeek.Wednesday, 9 * 60, 60 },
        { "Condesa Meeting Rooms, Sala 1", "Sunday 08:00, 30 min", "Condesa Meeting Rooms", 1, DayOfWeek.Sunday, 8 * 60, 30 },
        { "Queens Community Room", "weekday 08:00, 30 min", "Queens Community Room", 10, DayOfWeek.Friday, 8 * 60, 30 },
    };

    [Theory]
    [MemberData(nameof(Examples))]
    public void Each_fee_example_in_the_doc_matches_the_calculator(
        string example,
        string slot,
        string source,
        int guests,
        DayOfWeek weekday,
        int startMinute,
        int minutes)
    {
        var (pricing, roomId) = Resolve(source);
        var quote = PriceCalculator.Quote(pricing, roomId, weekday, TimeOnly.FromTimeSpan(TimeSpan.FromMinutes(startMinute)), minutes, guests);

        var row = string.Join(
            " | ",
            example,
            slot,
            guests.ToString(CultureInfo.InvariantCulture),
            Money(quote.HourlyRateMinor, quote.Currency),
            Money(quote.SubtotalMinor, quote.Currency),
            $"{Money(quote.ServiceFeeMinor, quote.Currency)} ({Percent(quote.ServiceFeeBasisPoints)}{(quote.ServiceFeeFixedMinor > 0 ? $" + {Amount(quote.ServiceFeeFixedMinor, quote.Currency)}" : string.Empty)})",
            $"{Money(quote.TaxMinor, quote.Currency)} ({quote.TaxLabel.Replace(" (demo)", string.Empty, StringComparison.Ordinal)} {Percent(quote.TaxRateBasisPoints)})",
            Money(quote.TotalMinor, quote.Currency));

        Assert.Contains($"| {row} |", Doc.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_json_snapshot_is_the_first_examples_breakdown()
    {
        var (pricing, roomId) = Resolve("riverside:hall");
        var quote = PriceCalculator.Quote(pricing, roomId, DayOfWeek.Tuesday, new TimeOnly(9, 0), 60, 3);
        var breakdown = new PriceBreakdownResponse(
            quote.Currency,
            quote.CurrencyExponent,
            quote.PriceRuleLabel,
            quote.HourlyRateMinor,
            quote.SlotMinutes,
            quote.PartySize,
            quote.SubtotalMinor,
            quote.ServiceFeeBasisPoints,
            quote.ServiceFeeFixedMinor,
            quote.ServiceFeeMinor,
            quote.TaxLabel,
            quote.TaxRateBasisPoints,
            quote.TaxMinor,
            quote.TotalMinor,
            quote.PricingRevision);

        var json = JsonSerializer.Serialize(breakdown, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });

        Assert.Contains($"```json\n{json.ReplaceLineEndings("\n")}\n```", Doc.Value.ReplaceLineEndings("\n"), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(50L, 2_100, 11L)]
    [InlineData(10L, 2_100, 2L)]
    [InlineData(22_600L, 888, 2_007L)]
    public void The_rounding_examples_in_the_doc_hold(long amount, int basisPoints, long expected) =>
        Assert.Equal(expected, MinorUnits.ApplyBasisPoints(amount, basisPoints));

    private static (VenuePricing Pricing, Guid RoomId) Resolve(string source)
    {
        var demo = DemoPricing.Build();
        switch (source)
        {
            case "riverside:hall":
                return (demo[DemoVenues.RiversideStudioId], DemoSchedules.WorkshopHallId);
            case "riverside:quiet":
                return (demo[DemoVenues.RiversideStudioId], DemoSchedules.QuietRoomId);
            case "harbor:loft":
                return (demo[DemoVenues.HarborLoftId], DemoSchedules.MainLoftId);
        }

        var venue = DemoCatalog.Definitions.Single(item => item.Name == source);
        return (DemoCatalog.BuildPricing()[venue.Id], venue.Rooms[0].Id);
    }

    private static string Money(long minor, string currency) => $"{Amount(minor, currency)} {currency}";

    private static string Amount(long minor, string currency)
    {
        var exponent = Currencies.Exponent(currency);
        var value = minor / (decimal)Math.Pow(10, exponent);
        return value.ToString($"N{exponent}", CultureInfo.InvariantCulture);
    }

    private static string Percent(int basisPoints) =>
        (basisPoints / 100m).ToString("0.##", CultureInfo.InvariantCulture) + "%";

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "pricing")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository's docs/pricing folder.");
    }
}
