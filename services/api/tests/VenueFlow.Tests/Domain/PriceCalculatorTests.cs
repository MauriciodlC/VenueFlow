using VenueFlow.Domain;
using VenueFlow.Domain.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Domain;

/// <summary>
/// The calculator works in whole minor units and rounds half up once per
/// line. Expected values are worked out by hand in the comments.
/// </summary>
public sealed class PriceCalculatorTests
{
    private static readonly VenuePricing Riverside = DemoPricing.Build()[DemoVenues.RiversideStudioId];
    private static readonly VenuePricing Harbor = DemoPricing.Build()[DemoVenues.HarborLoftId];

    [Theory]
    [InlineData(5, 2, 3)] // 2.5 -> 3
    [InlineData(4, 2, 2)]
    [InlineData(1, 3, 0)] // 0.33 -> 0
    [InlineData(2, 3, 1)] // 0.67 -> 1
    [InlineData(15, 10, 2)] // 1.5 -> 2
    [InlineData(14, 10, 1)] // 1.4 -> 1
    [InlineData(0, 7, 0)]
    [InlineData(7, 1, 7)]
    public void Division_rounds_half_up(long numerator, long denominator, long expected) =>
        Assert.Equal(expected, MinorUnits.DivideRoundHalfUp(numerator, denominator));

    [Theory]
    [InlineData(1_250, 4, 1)] // 0.5 -> 1
    [InlineData(1_249, 4, 0)] // 0.4996 -> 0
    [InlineData(3_938, 2_100, 827)] // 826.98 -> 827
    [InlineData(10_000, 10_000, 10_000)]
    [InlineData(999, 0, 0)]
    public void Basis_points_round_half_up(long amount, int basisPoints, long expected) =>
        Assert.Equal(expected, MinorUnits.ApplyBasisPoints(amount, basisPoints));

    [Fact]
    public void Negative_inputs_and_overflow_are_refused_instead_of_wrapping()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => MinorUnits.DivideRoundHalfUp(-1, 2));
        Assert.Throws<ArgumentOutOfRangeException>(() => MinorUnits.DivideRoundHalfUp(1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => MinorUnits.ApplyBasisPoints(100, -1));
        Assert.Throws<OverflowException>(() => MinorUnits.ApplyBasisPoints(long.MaxValue / 2, 3));
    }

    [Fact]
    public void Weekday_workshop_hall_for_three_adds_fee_and_tax_on_top()
    {
        var quote = PriceCalculator.Quote(Riverside, DemoSchedules.WorkshopHallId, DayOfWeek.Tuesday, new TimeOnly(9, 0), 60, 3);

        // 12.00 x 1 h x 3 = 36.00; fee 8% = 2.88 + 0.50 = 3.38; VAT 21% of 39.38 = 8.2698 -> 8.27.
        Assert.Equal(("EUR", 2, "Workshop Hall weekdays", 1_200L), (quote.Currency, quote.CurrencyExponent, quote.PriceRuleLabel, quote.HourlyRateMinor));
        Assert.Equal((3_600L, 338L, 827L, 4_765L), (quote.SubtotalMinor, quote.ServiceFeeMinor, quote.TaxMinor, quote.TotalMinor));
        Assert.Equal((800, 50L, "VAT (demo)", 2_100, 1), (quote.ServiceFeeBasisPoints, quote.ServiceFeeFixedMinor, quote.TaxLabel, quote.TaxRateBasisPoints, quote.PricingRevision));
    }

    [Fact]
    public void The_first_matching_rule_in_order_prices_the_slot()
    {
        var evening = PriceCalculator.Quote(Riverside, DemoSchedules.WorkshopHallId, DayOfWeek.Monday, new TimeOnly(16, 0), 60, 1);
        var beforeEvening = PriceCalculator.Quote(Riverside, DemoSchedules.WorkshopHallId, DayOfWeek.Monday, new TimeOnly(15, 0), 60, 1);
        var saturday = PriceCalculator.Quote(Riverside, DemoSchedules.WorkshopHallId, DayOfWeek.Saturday, new TimeOnly(16, 0), 60, 1);

        Assert.Equal(("Workshop Hall evenings", 1_450L), (evening.PriceRuleLabel, evening.HourlyRateMinor));
        Assert.Equal(("Workshop Hall weekdays", 1_200L), (beforeEvening.PriceRuleLabel, beforeEvening.HourlyRateMinor));
        Assert.Equal(("Workshop Hall Saturday", 1_500L), (saturday.PriceRuleLabel, saturday.HourlyRateMinor));
    }

    [Fact]
    public void A_slot_only_partly_inside_a_price_window_does_not_use_it()
    {
        // 15:30-16:30 starts before the 16:00-18:00 evening window.
        var straddling = PriceCalculator.Quote(Riverside, DemoSchedules.WorkshopHallId, DayOfWeek.Monday, new TimeOnly(15, 30), 60, 1);

        Assert.Equal("Workshop Hall weekdays", straddling.PriceRuleLabel);
    }

    [Fact]
    public void Short_slots_are_prorated_with_one_rounding()
    {
        // 9.50 x 0.5 h = 4.75; fee 0.38 + 0.50 = 0.88; VAT 21% of 5.63 = 1.1823 -> 1.18.
        var quote = PriceCalculator.Quote(Riverside, DemoSchedules.QuietRoomId, DayOfWeek.Friday, new TimeOnly(8, 30), 30, 1);

        Assert.Equal((475L, 88L, 118L, 681L), (quote.SubtotalMinor, quote.ServiceFeeMinor, quote.TaxMinor, quote.TotalMinor));
    }

    [Fact]
    public void A_half_minor_unit_in_the_subtotal_rounds_up()
    {
        var pricing = Pricing("EUR", fee: 0, fixedFee: 0, tax: 0, new PriceRuleInput("Odd", null, [], null, null, 1_001));

        // 10.01 x 0.5 h = 5.005 -> 5.01, and 10.01 x 0.25 h x 3 = 7.5075 -> 7.51.
        Assert.Equal(501L, PriceCalculator.Quote(pricing, RoomId, DayOfWeek.Monday, new TimeOnly(10, 0), 30, 1).TotalMinor);
        Assert.Equal(751L, PriceCalculator.Quote(pricing, RoomId, DayOfWeek.Monday, new TimeOnly(10, 0), 15, 3).TotalMinor);
    }

    [Fact]
    public void Rounding_happens_on_the_whole_party_not_per_guest()
    {
        var pricing = Pricing("EUR", fee: 0, fixedFee: 0, tax: 0, new PriceRuleInput("Third", null, [], null, null, 1));

        // 0.01 x 20 min = 0.0033 per guest, which would round to 0 each; 3 guests = 0.01 exactly.
        Assert.Equal(1L, PriceCalculator.Quote(pricing, RoomId, DayOfWeek.Monday, new TimeOnly(10, 0), 20, 3).SubtotalMinor);
    }

    [Fact]
    public void Zero_decimal_currencies_are_whole_units()
    {
        var pricing = Pricing("jpy", fee: 1_000, fixedFee: 100, tax: 1_000, new PriceRuleInput("Room", null, [], null, null, 2_000));

        // 2,000 x 1.5 h = 3,000; fee 300 + 100 = 400; tax 10% of 3,400 = 340.
        var quote = PriceCalculator.Quote(pricing, RoomId, DayOfWeek.Sunday, new TimeOnly(10, 0), 90, 1);

        Assert.Equal(("JPY", 0), (quote.Currency, quote.CurrencyExponent));
        Assert.Equal((3_000L, 400L, 340L, 3_740L), (quote.SubtotalMinor, quote.ServiceFeeMinor, quote.TaxMinor, quote.TotalMinor));
    }

    [Fact]
    public void Large_colombian_peso_amounts_stay_exact()
    {
        // COP 30,000.00 x 2 h x 2 = 120,000.00; fee 5% = 6,000.00; IVA 19% of 126,000.00 = 23,940.00.
        var quote = PriceCalculator.Quote(Harbor, DemoSchedules.MainLoftId, DayOfWeek.Saturday, new TimeOnly(8, 0), 120, 2);

        Assert.Equal(("COP", "Main Loft Saturday"), (quote.Currency, quote.PriceRuleLabel));
        Assert.Equal((12_000_000L, 600_000L, 2_394_000L, 14_994_000L), (quote.SubtotalMinor, quote.ServiceFeeMinor, quote.TaxMinor, quote.TotalMinor));
    }

    [Fact]
    public void The_same_inputs_always_give_the_same_quote()
    {
        var first = PriceCalculator.Quote(Riverside, DemoSchedules.QuietRoomId, DayOfWeek.Wednesday, new TimeOnly(12, 0), 30, 7);
        var second = PriceCalculator.Quote(Riverside, DemoSchedules.QuietRoomId, DayOfWeek.Wednesday, new TimeOnly(12, 0), 30, 7);

        Assert.Equal(first, second);
        Assert.Equal(first.TotalMinor, first.SubtotalMinor + first.ServiceFeeMinor + first.TaxMinor);
    }

    [Fact]
    public void The_largest_valid_quote_does_not_overflow()
    {
        var pricing = Pricing("EUR", VenuePricing.MaxServiceFeeBasisPoints, VenuePricing.MaxServiceFeeFixedMinor, VenuePricing.MaxTaxRateBasisPoints, new PriceRuleInput("Max", null, [], null, null, PriceRule.MaxHourlyRateMinor));

        var quote = PriceCalculator.Quote(pricing, RoomId, DayOfWeek.Monday, new TimeOnly(0, 0), 720, 1_000);

        Assert.Equal(120_000_000_000L, quote.SubtotalMinor);
        Assert.Equal(quote.TotalMinor, quote.SubtotalMinor + quote.ServiceFeeMinor + quote.TaxMinor);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1_001)]
    public void Party_size_outside_room_limits_is_refused(int party)
    {
        var error = Assert.Throws<DomainException>(() => PriceCalculator.Quote(Riverside, DemoSchedules.QuietRoomId, DayOfWeek.Monday, new TimeOnly(9, 0), 30, party));

        Assert.Equal("party_size_invalid", error.Code);
    }

    [Fact]
    public void A_slot_no_rule_covers_has_no_price()
    {
        // Harbor's rules name only its own rooms.
        var error = Assert.Throws<DomainException>(() => PriceCalculator.Quote(Harbor, DemoSchedules.QuietRoomId, DayOfWeek.Monday, new TimeOnly(9, 0), 30, 1));

        Assert.Equal("price_unavailable", error.Code);
    }

    private static readonly Guid RoomId = Guid.Parse("00000000-0000-0000-0000-0000000000a1");

    private static VenuePricing Pricing(string currency, int fee, long fixedFee, int tax, params PriceRuleInput[] rules)
    {
        var pricing = VenuePricing.Empty(Guid.Parse("00000000-0000-0000-0000-0000000000b1"));
        pricing.Replace(new VenuePricingInput(currency, fee, fixedFee, "Tax (demo)", tax, rules), new HashSet<Guid> { RoomId }, Guid.NewGuid);
        return pricing;
    }
}
