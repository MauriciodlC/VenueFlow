namespace VenueFlow.Domain.Pricing;

/// <summary>
/// One price rule as the host enters it. <paramref name="RoomId"/> null means
/// every room; an empty <paramref name="Weekdays"/> list means every day; both
/// times null means the whole opening day. The rate is per guest per hour, in
/// minor units of the venue's currency.
/// </summary>
public sealed record PriceRuleInput(
    string Label,
    Guid? RoomId,
    IReadOnlyList<DayOfWeek> Weekdays,
    TimeOnly? StartLocal,
    TimeOnly? EndLocal,
    long HourlyRateMinor);

/// <summary>
/// The whole pricing setup of a venue. The service fee is a percentage (basis
/// points) of the subtotal plus a fixed amount per booking. The demo tax is a
/// percentage of subtotal plus fee; it is illustrative and not tax advice.
/// </summary>
public sealed record VenuePricingInput(
    string Currency,
    int ServiceFeeBasisPoints,
    long ServiceFeeFixedMinor,
    string TaxLabel,
    int TaxRateBasisPoints,
    IReadOnlyList<PriceRuleInput> Rules);
