namespace VenueFlow.Domain.Pricing;

/// <summary>
/// How a venue's slots are priced: one currency, an ordered list of per-guest
/// hourly <see cref="PriceRule"/>s, a service fee and a demo tax. The host
/// replaces it as a whole, and <see cref="Revision"/> guards each save like a
/// venue's or schedule's revision. Every quote records the revision it used.
/// </summary>
public sealed class VenuePricing
{
    public const int MaxRules = 50;
    public const int MaxServiceFeeBasisPoints = 3_000;
    public const long MaxServiceFeeFixedMinor = 1_000_000;
    public const int MaxTaxRateBasisPoints = 5_000;
    public const int TaxLabelMaxLength = 40;
    public const string DefaultCurrency = "EUR";
    public const string DefaultTaxLabel = "Tax (demo)";

    private readonly List<PriceRule> _rules = [];

    private VenuePricing()
    {
        // Used by EF Core.
    }

    /// <summary>The venue this pricing belongs to; also its key.</summary>
    public Guid VenueId { get; private set; }

    /// <summary>ISO 4217 code; see <see cref="Currencies"/>.</summary>
    public string Currency { get; private set; } = DefaultCurrency;

    public int ServiceFeeBasisPoints { get; private set; }

    public long ServiceFeeFixedMinor { get; private set; }

    /// <summary>What the receipt calls the tax line, e.g. "VAT (demo)".</summary>
    public string TaxLabel { get; private set; } = DefaultTaxLabel;

    public int TaxRateBasisPoints { get; private set; }

    /// <summary>0 for pricing that has never been saved.</summary>
    public int Revision { get; private set; }

    /// <summary>Rules in the order they are tried.</summary>
    public IReadOnlyList<PriceRule> Rules => _rules.OrderBy(rule => rule.Position).ToList();

    /// <summary>Unsaved pricing with no rules: nothing at the venue can be quoted yet.</summary>
    public static VenuePricing Empty(Guid venueId)
    {
        if (venueId == Guid.Empty)
        {
            throw new DomainException("venue_id_required", "Pricing needs a venue.");
        }

        return new VenuePricing { VenueId = venueId, Revision = 0 };
    }

    /// <summary>
    /// Replaces the whole setup. Everything is checked first; if anything is
    /// invalid the pricing stays exactly as it was.
    /// </summary>
    public void Replace(VenuePricingInput input, IReadOnlySet<Guid> venueRoomIds, Func<Guid> newId)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(venueRoomIds);
        ArgumentNullException.ThrowIfNull(newId);

        var currency = Currencies.Require(input.Currency);
        if (input.ServiceFeeBasisPoints is < 0 or > MaxServiceFeeBasisPoints)
        {
            throw new DomainException("service_fee_invalid", $"The service fee must be 0-{MaxServiceFeeBasisPoints} basis points (0-30%).");
        }

        if (input.ServiceFeeFixedMinor is < 0 or > MaxServiceFeeFixedMinor)
        {
            throw new DomainException("service_fee_invalid", $"The fixed service fee must be 0-{MaxServiceFeeFixedMinor} minor units.");
        }

        if (input.TaxRateBasisPoints is < 0 or > MaxTaxRateBasisPoints)
        {
            throw new DomainException("tax_rate_invalid", $"The demo tax rate must be 0-{MaxTaxRateBasisPoints} basis points (0-50%).");
        }

        var taxLabel = Text.Required(input.TaxLabel, TaxLabelMaxLength, "tax_label");
        var rules = input.Rules ?? [];
        if (rules.Count > MaxRules)
        {
            throw new DomainException("too_many_price_rules", $"A venue can have at most {MaxRules} price rules.");
        }

        var newRules = rules.Select((rule, position) => new PriceRule(newId(), VenueId, position, rule, venueRoomIds)).ToList();

        Currency = currency;
        ServiceFeeBasisPoints = input.ServiceFeeBasisPoints;
        ServiceFeeFixedMinor = input.ServiceFeeFixedMinor;
        TaxLabel = taxLabel;
        TaxRateBasisPoints = input.TaxRateBasisPoints;
        _rules.Clear();
        _rules.AddRange(newRules);
        Revision++;
    }

    /// <summary>The first rule, in position order, that covers the slot; null when none does.</summary>
    public PriceRule? FindRule(Guid roomId, DayOfWeek weekday, TimeOnly localStart, int slotMinutes) =>
        _rules.OrderBy(rule => rule.Position).FirstOrDefault(rule => rule.Matches(roomId, weekday, localStart, slotMinutes));
}
