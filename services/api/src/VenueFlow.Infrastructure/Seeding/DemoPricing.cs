using VenueFlow.Domain.Pricing;

namespace VenueFlow.Infrastructure.Seeding;

/// <summary>
/// Prices for the demo venues, so discovery and quotes work right after
/// <c>seed</c>. Riverside prices in EUR with a percentage plus fixed service
/// fee; Harbor prices in COP with a percentage fee only. The tax lines are
/// demo values, not real tax rates.
/// </summary>
public static class DemoPricing
{
    /// <summary>New pricing on every call, keyed by venue id.</summary>
    public static IReadOnlyDictionary<Guid, VenuePricing> Build()
    {
        var weekdays = new[] { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday };

        var riverside = VenuePricing.Empty(DemoVenues.RiversideStudioId);
        riverside.Replace(
            new VenuePricingInput(
                "EUR",
                ServiceFeeBasisPoints: 800,
                ServiceFeeFixedMinor: 50,
                TaxLabel: "VAT (demo)",
                TaxRateBasisPoints: 2_100,
                Rules:
                [
                    new PriceRuleInput("Workshop Hall evenings", DemoSchedules.WorkshopHallId, weekdays, new TimeOnly(16, 0), new TimeOnly(18, 0), 1_450),
                    new PriceRuleInput("Workshop Hall weekdays", DemoSchedules.WorkshopHallId, weekdays, null, null, 1_200),
                    new PriceRuleInput("Workshop Hall Saturday", DemoSchedules.WorkshopHallId, [DayOfWeek.Saturday], null, null, 1_500),
                    new PriceRuleInput("Quiet Room", DemoSchedules.QuietRoomId, [], null, null, 950),
                ]),
            RoomIds(DemoSchedules.WorkshopHallId, DemoSchedules.QuietRoomId),
            Guid.CreateVersion7);

        var harbor = VenuePricing.Empty(DemoVenues.HarborLoftId);
        harbor.Replace(
            new VenuePricingInput(
                "COP",
                ServiceFeeBasisPoints: 500,
                ServiceFeeFixedMinor: 0,
                TaxLabel: "IVA (demo)",
                TaxRateBasisPoints: 1_900,
                Rules:
                [
                    new PriceRuleInput("Main Loft Saturday", DemoSchedules.MainLoftId, [DayOfWeek.Saturday], null, null, 3_000_000),
                    new PriceRuleInput("Main Loft", DemoSchedules.MainLoftId, [], null, null, 2_500_000),
                    new PriceRuleInput("Meeting Pod", DemoSchedules.MeetingPodId, [], null, null, 4_500_000),
                ]),
            RoomIds(DemoSchedules.MainLoftId, DemoSchedules.MeetingPodId),
            Guid.CreateVersion7);

        return new Dictionary<Guid, VenuePricing>
        {
            [riverside.VenueId] = riverside,
            [harbor.VenueId] = harbor,
        };
    }

    private static HashSet<Guid> RoomIds(params Guid[] ids) => [.. ids];
}
