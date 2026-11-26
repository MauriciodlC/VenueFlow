using VenueFlow.Domain;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Domain;

public sealed class VenuePricingTests
{
    private static readonly Guid VenueId = Guid.Parse("00000000-0000-0000-0000-0000000000c1");
    private static readonly Guid RoomA = Guid.Parse("00000000-0000-0000-0000-0000000000c2");
    private static readonly Guid RoomB = Guid.Parse("00000000-0000-0000-0000-0000000000c3");
    private static readonly HashSet<Guid> Rooms = [RoomA, RoomB];

    [Fact]
    public void New_pricing_is_unsaved_and_prices_nothing()
    {
        var pricing = VenuePricing.Empty(VenueId);

        Assert.Equal((0, "EUR", 0), (pricing.Revision, pricing.Currency, pricing.Rules.Count));
        Assert.Null(pricing.FindRule(RoomA, DayOfWeek.Monday, new TimeOnly(9, 0), 60));
    }

    [Fact]
    public void Saving_normalises_the_currency_keeps_rule_order_and_bumps_the_revision()
    {
        var pricing = VenuePricing.Empty(VenueId);

        pricing.Replace(Input("usd", Rule("B first", RoomB), Rule("Everyone")), Rooms, Guid.NewGuid);

        Assert.Equal(("USD", 1), (pricing.Currency, pricing.Revision));
        Assert.Equal(new[] { ("B first", 0), ("Everyone", 1) }, pricing.Rules.Select(rule => (rule.Label, rule.Position)));
        Assert.Equal("B first", pricing.FindRule(RoomB, DayOfWeek.Monday, new TimeOnly(9, 0), 60)!.Label);
        Assert.Equal("Everyone", pricing.FindRule(RoomA, DayOfWeek.Monday, new TimeOnly(9, 0), 60)!.Label);
    }

    [Fact]
    public void Listing_all_seven_weekdays_is_the_same_as_listing_none()
    {
        var pricing = VenuePricing.Empty(VenueId);

        pricing.Replace(Input("EUR", Rule("All", weekdays: Enum.GetValues<DayOfWeek>())), Rooms, Guid.NewGuid);

        var rule = Assert.Single(pricing.Rules);
        Assert.Equal(0, rule.WeekdayMask);
        Assert.Empty(rule.Weekdays);
    }

    [Fact]
    public void Weekday_and_window_rules_only_match_slots_fully_inside_them()
    {
        var pricing = VenuePricing.Empty(VenueId);
        pricing.Replace(Input("EUR", Rule("Morning", weekdays: [DayOfWeek.Monday, DayOfWeek.Friday], start: new TimeOnly(8, 0), end: new TimeOnly(12, 0))), Rooms, Guid.NewGuid);

        Assert.NotNull(pricing.FindRule(RoomA, DayOfWeek.Friday, new TimeOnly(11, 0), 60));
        Assert.Null(pricing.FindRule(RoomA, DayOfWeek.Friday, new TimeOnly(11, 30), 60));
        Assert.Null(pricing.FindRule(RoomA, DayOfWeek.Tuesday, new TimeOnly(9, 0), 60));
        Assert.Null(pricing.FindRule(RoomA, DayOfWeek.Monday, new TimeOnly(7, 0), 60));
        Assert.Equal(new[] { DayOfWeek.Monday, DayOfWeek.Friday }, pricing.Rules[0].Weekdays);
    }

    public static TheoryData<VenuePricingInput, string> InvalidInputs => new()
    {
        { Input("XYZ", Rule("A")), "currency_unsupported" },
        { Input("EUR", Rule("A")) with { ServiceFeeBasisPoints = 3_001 }, "service_fee_invalid" },
        { Input("EUR", Rule("A")) with { ServiceFeeBasisPoints = -1 }, "service_fee_invalid" },
        { Input("EUR", Rule("A")) with { ServiceFeeFixedMinor = -5 }, "service_fee_invalid" },
        { Input("EUR", Rule("A")) with { TaxRateBasisPoints = 5_001 }, "tax_rate_invalid" },
        { Input("EUR", Rule("A")) with { TaxLabel = "  " }, "tax_label_required" },
        { Input("EUR", Rule(" ")), "price_rule_label_required" },
        { Input("EUR", Rule("A", room: Guid.Parse("00000000-0000-0000-0000-0000000000ff"))), "room_not_found" },
        { Input("EUR", Rule("A", start: new TimeOnly(9, 0))), "price_window_incomplete" },
        { Input("EUR", Rule("A", start: new TimeOnly(12, 0), end: new TimeOnly(9, 0))), "price_window_invalid" },
        { Input("EUR", Rule("A", start: new TimeOnly(9, 2), end: new TimeOnly(12, 0))), "price_window_off_grid" },
        { Input("EUR", Rule("A", rate: -1)), "hourly_rate_invalid" },
        { Input("EUR", Rule("A", rate: PriceRule.MaxHourlyRateMinor + 1)), "hourly_rate_invalid" },
        { Input("EUR", Rule("A", weekdays: [DayOfWeek.Monday, DayOfWeek.Monday])), "weekday_duplicate" },
        { Input("EUR", Rule("A", weekdays: [(DayOfWeek)9])), "weekday_invalid" },
        { Input("EUR", [.. Enumerable.Range(0, VenuePricing.MaxRules + 1).Select(index => Rule($"R{index}"))]), "too_many_price_rules" },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void Invalid_pricing_is_refused_and_nothing_changes(VenuePricingInput input, string code)
    {
        var pricing = VenuePricing.Empty(VenueId);
        pricing.Replace(Input("EUR", Rule("Kept", rate: 700)), Rooms, Guid.NewGuid);

        var error = Assert.Throws<DomainException>(() => pricing.Replace(input, Rooms, Guid.NewGuid));

        Assert.Equal(code, error.Code);
        Assert.Equal((1, "EUR"), (pricing.Revision, pricing.Currency));
        Assert.Equal(("Kept", 700L), (pricing.Rules.Single().Label, pricing.Rules.Single().HourlyRateMinor));
    }

    [Fact]
    public void Demo_pricing_covers_every_demo_room_on_every_scheduled_slot()
    {
        var pricing = DemoPricing.Build();
        var schedules = DemoSchedules.Build();
        var rooms = new Dictionary<Guid, Guid>
        {
            [DemoSchedules.WorkshopHallId] = DemoVenues.RiversideStudioId,
            [DemoSchedules.QuietRoomId] = DemoVenues.RiversideStudioId,
            [DemoSchedules.MainLoftId] = DemoVenues.HarborLoftId,
            [DemoSchedules.MeetingPodId] = DemoVenues.HarborLoftId,
        };

        foreach (var (roomId, venueId) in rooms)
        {
            foreach (var rule in schedules[roomId].Rules)
            {
                foreach (var start in rule.SlotStarts())
                {
                    Assert.NotNull(pricing[venueId].FindRule(roomId, rule.Weekday, start, rule.SlotMinutes));
                }
            }
        }

        Assert.Equal(("EUR", "COP"), (pricing[DemoVenues.RiversideStudioId].Currency, pricing[DemoVenues.HarborLoftId].Currency));
    }

    [Fact]
    public void A_quote_snapshot_freezes_the_price_and_expires_after_fifteen_minutes()
    {
        var pricing = DemoPricing.Build()[DemoVenues.RiversideStudioId];
        var quote = PriceCalculator.Quote(pricing, DemoSchedules.WorkshopHallId, DayOfWeek.Tuesday, new TimeOnly(9, 0), 60, 3);
        var slot = new SlotCandidate(
            Guid.NewGuid(),
            new DateOnly(2027, 2, 2),
            new TimeOnly(9, 0),
            new TimeOnly(10, 0),
            new DateTimeOffset(2027, 2, 2, 8, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 2, 2, 9, 0, 0, TimeSpan.Zero),
            TimeSpan.FromHours(1),
            24,
            false);
        var now = new DateTimeOffset(2027, 1, 20, 10, 0, 0, TimeSpan.FromHours(1));

        var snapshot = QuoteSnapshot.Capture(Guid.NewGuid(), DemoAccounts.GuestId, DemoVenues.RiversideStudioId, DemoSchedules.WorkshopHallId, "Europe/Madrid", slot, quote, now);

        Assert.Equal(quote, snapshot.ToQuote());
        Assert.Equal(TimeSpan.Zero, snapshot.CreatedAtUtc.Offset);
        Assert.Equal(now + QuoteSnapshot.ValidFor, snapshot.ExpiresAtUtc);
        Assert.False(snapshot.IsExpired(now.AddMinutes(14)));
        Assert.True(snapshot.IsExpired(now.AddMinutes(15)));
        Assert.Equal(new DateOnly(2027, 2, 2), snapshot.LocalDate);
    }

    [Fact]
    public void Quote_times_are_kept_to_the_microsecond_postgresql_stores()
    {
        var quote = PriceCalculator.Quote(DemoPricing.Build()[DemoVenues.RiversideStudioId], DemoSchedules.QuietRoomId, DayOfWeek.Monday, new TimeOnly(9, 0), 30, 1);
        var slot = new SlotCandidate(Guid.NewGuid(), new DateOnly(2027, 2, 1), new TimeOnly(9, 0), new TimeOnly(9, 30), new DateTimeOffset(2027, 2, 1, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 2, 1, 8, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(1), 8, false);
        var now = new DateTimeOffset(2027, 1, 20, 9, 0, 0, TimeSpan.Zero).AddTicks(1_234_567);

        var snapshot = QuoteSnapshot.Capture(Guid.NewGuid(), DemoAccounts.GuestId, DemoVenues.RiversideStudioId, DemoSchedules.QuietRoomId, "Europe/Madrid", slot, quote, now);

        Assert.Equal(now.AddTicks(-7), snapshot.CreatedAtUtc);
        Assert.Equal(0, snapshot.ExpiresAtUtc.Ticks % TimeSpan.TicksPerMicrosecond);
    }

    [Fact]
    public void A_quote_whose_lines_do_not_add_up_cannot_be_captured()
    {
        var quote = PriceCalculator.Quote(DemoPricing.Build()[DemoVenues.RiversideStudioId], DemoSchedules.QuietRoomId, DayOfWeek.Monday, new TimeOnly(9, 0), 30, 1) with { TotalMinor = 1 };
        var slot = new SlotCandidate(Guid.NewGuid(), new DateOnly(2027, 2, 1), new TimeOnly(9, 0), new TimeOnly(9, 30), new DateTimeOffset(2027, 2, 1, 8, 0, 0, TimeSpan.Zero), new DateTimeOffset(2027, 2, 1, 8, 30, 0, TimeSpan.Zero), TimeSpan.FromHours(1), 8, false);

        var error = Assert.Throws<DomainException>(() => QuoteSnapshot.Capture(Guid.NewGuid(), DemoAccounts.GuestId, DemoVenues.RiversideStudioId, DemoSchedules.QuietRoomId, "Europe/Madrid", slot, quote, DateTimeOffset.UtcNow));

        Assert.Equal("quote_inconsistent", error.Code);
    }

    private static VenuePricingInput Input(string currency, params PriceRuleInput[] rules) =>
        new(currency, 500, 25, "VAT (demo)", 2_100, rules);

    private static PriceRuleInput Rule(
        string label,
        Guid? room = null,
        DayOfWeek[]? weekdays = null,
        TimeOnly? start = null,
        TimeOnly? end = null,
        long rate = 1_000) =>
        new(label, room, weekdays ?? [], start, end, rate);
}
