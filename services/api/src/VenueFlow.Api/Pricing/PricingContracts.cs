using VenueFlow.Api.Inventory;
using VenueFlow.Domain;
using VenueFlow.Domain.Inventory;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Api.Pricing;

/// <summary>
/// A price rule. Weekdays are "monday" … "sunday" (empty = every day); times
/// are local "HH:mm" (both empty = whole day); <c>roomId</c> null = every room.
/// The rate is per guest per hour in minor units (1250 = 12.50 EUR).
/// </summary>
public sealed record PriceRuleRequest(
    string? Label,
    Guid? RoomId,
    IReadOnlyList<string>? Weekdays,
    string? StartLocal,
    string? EndLocal,
    long HourlyRateMinor);

/// <summary>Full replacement of a venue's pricing. Rules are tried in the order given.</summary>
public sealed record UpdateVenuePricingRequest(
    string? Currency,
    int ServiceFeeBasisPoints,
    long ServiceFeeFixedMinor,
    string? TaxLabel,
    int TaxRateBasisPoints,
    IReadOnlyList<PriceRuleRequest>? Rules);

public sealed record PriceRuleResponse(
    Guid Id,
    int Position,
    string Label,
    Guid? RoomId,
    IReadOnlyList<string> Weekdays,
    string? StartLocal,
    string? EndLocal,
    long HourlyRateMinor);

public sealed record VenuePricingResponse(
    Guid VenueId,
    string Currency,
    int CurrencyExponent,
    int ServiceFeeBasisPoints,
    long ServiceFeeFixedMinor,
    string TaxLabel,
    int TaxRateBasisPoints,
    int Revision,
    IReadOnlyList<PriceRuleResponse> Rules,
    IReadOnlyList<string> SupportedCurrencies);

/// <summary>
/// The slot and party to price. There is deliberately no price field: amounts
/// always come from the venue's stored pricing, and any other fields in the
/// body are ignored. <c>currency</c> is optional: the currency the guest was
/// shown. When it is given and the venue now prices in another currency the
/// request fails with 409 <c>currency_mismatch</c> instead of quietly
/// returning amounts in a currency the guest did not expect.
/// </summary>
public sealed record QuoteRequest(Guid VenueId, Guid RoomId, DateTimeOffset? StartUtc, int PartySize, string? Currency = null);

/// <summary>Every amount is in minor units of <c>currency</c>; divide by 10^<c>currencyExponent</c> to display.</summary>
public sealed record PriceBreakdownResponse(
    string Currency,
    int CurrencyExponent,
    string RuleLabel,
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

public sealed record QuoteSlotResponse(
    string LocalDate,
    string LocalStart,
    string LocalEnd,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string UtcOffset,
    string TimeZoneId);

/// <summary>
/// A priced slot. Previews have no <c>id</c> or expiry; a saved quote
/// (signed-in guests) has both and does not change afterwards.
/// </summary>
public sealed record QuoteResponse(
    Guid? Id,
    Guid VenueId,
    Guid RoomId,
    string VenueName,
    string RoomName,
    QuoteSlotResponse Slot,
    PriceBreakdownResponse Price,
    DateTimeOffset? CreatedAtUtc,
    DateTimeOffset? ExpiresAtUtc);

internal static class PricingWire
{
    public static VenuePricingInput ToInput(UpdateVenuePricingRequest request) =>
        new(
            request.Currency ?? string.Empty,
            request.ServiceFeeBasisPoints,
            request.ServiceFeeFixedMinor,
            request.TaxLabel ?? string.Empty,
            request.TaxRateBasisPoints,
            (request.Rules ?? []).Select(ToInput).ToList());

    public static VenuePricingResponse ToResponse(VenuePricing pricing) =>
        new(
            pricing.VenueId,
            pricing.Currency,
            Currencies.Exponent(pricing.Currency),
            pricing.ServiceFeeBasisPoints,
            pricing.ServiceFeeFixedMinor,
            pricing.TaxLabel,
            pricing.TaxRateBasisPoints,
            pricing.Revision,
            pricing.Rules
                .Select(rule => new PriceRuleResponse(
                    rule.Id,
                    rule.Position,
                    rule.Label,
                    rule.RoomId,
                    rule.Weekdays
                        .OrderBy(ScheduleWire.WeekdayOrder)
                        .Select(ScheduleWire.FormatWeekday)
                        .ToList(),
                    rule.StartLocal is { } start ? ScheduleWire.FormatTime(start) : null,
                    rule.EndLocal is { } end ? ScheduleWire.FormatTime(end) : null,
                    rule.HourlyRateMinor))
                .ToList(),
            Currencies.Supported.Order(StringComparer.Ordinal).ToList());

    public static PriceBreakdownResponse ToResponse(PriceQuote quote) =>
        new(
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

    public static QuoteSlotResponse ToResponse(SlotCandidate slot, string timeZoneId) =>
        new(
            ScheduleWire.FormatDate(slot.LocalDate),
            ScheduleWire.FormatTime(slot.LocalStart),
            ScheduleWire.FormatTime(slot.LocalEnd),
            slot.StartUtc,
            slot.EndUtc,
            ScheduleWire.FormatOffset(slot.UtcOffset),
            timeZoneId);

    public static QuoteResponse ToResponse(QuoteSnapshot snapshot, string venueName, string roomName) =>
        new(
            snapshot.Id,
            snapshot.VenueId,
            snapshot.RoomId,
            venueName,
            roomName,
            new QuoteSlotResponse(
                ScheduleWire.FormatDate(snapshot.LocalDate),
                ScheduleWire.FormatTime(snapshot.LocalStart),
                ScheduleWire.FormatTime(snapshot.LocalEnd),
                snapshot.SlotStartUtc,
                snapshot.SlotEndUtc,
                ScheduleWire.FormatOffset(TimeZoneInfo.FindSystemTimeZoneById(snapshot.TimeZoneId).GetUtcOffset(snapshot.SlotStartUtc)),
                snapshot.TimeZoneId),
            ToResponse(snapshot.ToQuote()),
            snapshot.CreatedAtUtc,
            snapshot.ExpiresAtUtc);

    private static PriceRuleInput ToInput(PriceRuleRequest rule) =>
        new(
            rule.Label ?? string.Empty,
            rule.RoomId,
            (rule.Weekdays ?? []).Select(ScheduleWire.ParseWeekday).ToList(),
            ScheduleWire.ParseOptionalTime(rule.StartLocal, "start_local"),
            ScheduleWire.ParseOptionalTime(rule.EndLocal, "end_local"),
            rule.HourlyRateMinor);
}

/// <summary>Raised for quote input the domain has no opinion on (missing start time).</summary>
internal static class QuoteInput
{
    public static DateTimeOffset RequireStart(DateTimeOffset? startUtc) =>
        startUtc ?? throw new DomainException("start_utc_required", "startUtc is required, e.g. 2026-03-02T08:00:00Z.");
}
