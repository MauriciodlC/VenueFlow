using VenueFlow.Domain.Venues;

namespace VenueFlow.Domain.Pricing;

/// <summary>A priced slot, every amount in minor units of <see cref="Currency"/>.</summary>
public sealed record PriceQuote(
    string Currency,
    int CurrencyExponent,
    Guid PriceRuleId,
    string PriceRuleLabel,
    long HourlyRateMinor,
    int SlotMinutes,
    int PartySize,
    long SubtotalMinor,
    int ServiceFeeBasisPoints,
    long ServiceFeeFixedMinor,
    long ServiceFeeMinor,
    string TaxLabel,
    int TaxRateBasisPoints,
    long TaxMinor,
    long TotalMinor,
    int PricingRevision);

/// <summary>
/// Prices one slot for a party from the venue's stored rules. The steps, each
/// in whole minor units and rounded half up (<see cref="MinorUnits"/>):
/// <list type="number">
/// <item>subtotal = hourly rate × slot minutes × party size ÷ 60 (one rounding, not per guest or per hour);</item>
/// <item>service fee = subtotal × fee basis points ÷ 10 000, plus the fixed fee;</item>
/// <item>demo tax = (subtotal + service fee) × tax basis points ÷ 10 000;</item>
/// <item>total = subtotal + service fee + tax, so the lines always add up.</item>
/// </list>
/// Only stored pricing goes in; a price supplied by the client is never an input.
/// </summary>
public static class PriceCalculator
{
    public const int MinutesPerHour = 60;

    public static PriceQuote Quote(VenuePricing pricing, Guid roomId, DayOfWeek localWeekday, TimeOnly localStart, int slotMinutes, int partySize)
    {
        ArgumentNullException.ThrowIfNull(pricing);
        if (slotMinutes < 1)
        {
            throw new DomainException("slot_length_invalid", "A slot must last at least one minute.");
        }

        if (partySize is < 1 or > Room.MaxCapacity)
        {
            throw new DomainException("party_size_invalid", $"Party size must be between 1 and {Room.MaxCapacity}.");
        }

        var rule = pricing.FindRule(roomId, localWeekday, localStart, slotMinutes)
            ?? throw new DomainException("price_unavailable", "This slot has no price yet, so it cannot be quoted.");

        var subtotal = MinorUnits.DivideRoundHalfUp(checked(rule.HourlyRateMinor * slotMinutes * partySize), MinutesPerHour);
        var serviceFee = checked(MinorUnits.ApplyBasisPoints(subtotal, pricing.ServiceFeeBasisPoints) + pricing.ServiceFeeFixedMinor);
        var tax = MinorUnits.ApplyBasisPoints(checked(subtotal + serviceFee), pricing.TaxRateBasisPoints);
        var total = checked(subtotal + serviceFee + tax);

        return new PriceQuote(
            pricing.Currency,
            Currencies.Exponent(pricing.Currency),
            rule.Id,
            rule.Label,
            rule.HourlyRateMinor,
            slotMinutes,
            partySize,
            subtotal,
            pricing.ServiceFeeBasisPoints,
            pricing.ServiceFeeFixedMinor,
            serviceFee,
            pricing.TaxLabel,
            pricing.TaxRateBasisPoints,
            tax,
            total,
            pricing.Revision);
    }
}
