using VenueFlow.Domain.Inventory;

namespace VenueFlow.Domain.Pricing;

/// <summary>
/// A price shown to a signed-in guest, frozen with everything it was computed
/// from (rule, rates, fee, tax, pricing revision). Snapshots are never
/// updated: a later price change makes a new quote, and a booking will point
/// at the snapshot the guest accepted rather than re-pricing it.
/// </summary>
public sealed class QuoteSnapshot
{
    /// <summary>How long a guest can act on a quote before asking for a fresh one.</summary>
    public static readonly TimeSpan ValidFor = TimeSpan.FromMinutes(15);

    private QuoteSnapshot()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid GuestId { get; private set; }

    public Guid VenueId { get; private set; }

    public Guid RoomId { get; private set; }

    public DateTimeOffset SlotStartUtc { get; private set; }

    public DateTimeOffset SlotEndUtc { get; private set; }

    public DateOnly LocalDate { get; private set; }

    public TimeOnly LocalStart { get; private set; }

    public TimeOnly LocalEnd { get; private set; }

    public string TimeZoneId { get; private set; } = string.Empty;

    public int PartySize { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public Guid PriceRuleId { get; private set; }

    public string PriceRuleLabel { get; private set; } = string.Empty;

    public long HourlyRateMinor { get; private set; }

    public int SlotMinutes { get; private set; }

    public long SubtotalMinor { get; private set; }

    public int ServiceFeeBasisPoints { get; private set; }

    public long ServiceFeeFixedMinor { get; private set; }

    public long ServiceFeeMinor { get; private set; }

    public string TaxLabel { get; private set; } = string.Empty;

    public int TaxRateBasisPoints { get; private set; }

    public long TaxMinor { get; private set; }

    public long TotalMinor { get; private set; }

    public int PricingRevision { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public bool IsExpired(DateTimeOffset now) => now >= ExpiresAtUtc;

    public static QuoteSnapshot Capture(
        Guid id,
        Guid guestId,
        Guid venueId,
        Guid roomId,
        string timeZoneId,
        SlotCandidate slot,
        PriceQuote quote,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(slot);
        ArgumentNullException.ThrowIfNull(quote);
        if (id == Guid.Empty || guestId == Guid.Empty || venueId == Guid.Empty || roomId == Guid.Empty)
        {
            throw new DomainException("quote_reference_required", "A quote needs an id, a guest, a venue and a room.");
        }

        if (checked(quote.SubtotalMinor + quote.ServiceFeeMinor + quote.TaxMinor) != quote.TotalMinor)
        {
            throw new DomainException("quote_inconsistent", "Quote lines do not add up to the total.");
        }

        // PostgreSQL keeps microseconds; trimming here means the quote returned at
        // creation is exactly the one read back later.
        var utc = now.ToUniversalTime();
        var created = utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
        return new QuoteSnapshot
        {
            Id = id,
            GuestId = guestId,
            VenueId = venueId,
            RoomId = roomId,
            SlotStartUtc = slot.StartUtc,
            SlotEndUtc = slot.EndUtc,
            LocalDate = slot.LocalDate,
            LocalStart = slot.LocalStart,
            LocalEnd = slot.LocalEnd,
            TimeZoneId = timeZoneId,
            PartySize = quote.PartySize,
            Currency = quote.Currency,
            PriceRuleId = quote.PriceRuleId,
            PriceRuleLabel = quote.PriceRuleLabel,
            HourlyRateMinor = quote.HourlyRateMinor,
            SlotMinutes = quote.SlotMinutes,
            SubtotalMinor = quote.SubtotalMinor,
            ServiceFeeBasisPoints = quote.ServiceFeeBasisPoints,
            ServiceFeeFixedMinor = quote.ServiceFeeFixedMinor,
            ServiceFeeMinor = quote.ServiceFeeMinor,
            TaxLabel = quote.TaxLabel,
            TaxRateBasisPoints = quote.TaxRateBasisPoints,
            TaxMinor = quote.TaxMinor,
            TotalMinor = quote.TotalMinor,
            PricingRevision = quote.PricingRevision,
            CreatedAtUtc = created,
            ExpiresAtUtc = created + ValidFor,
        };
    }

    /// <summary>The frozen price, in the same shape the calculator returns.</summary>
    public PriceQuote ToQuote() =>
        new(
            Currency,
            Currencies.Exponent(Currency),
            PriceRuleId,
            PriceRuleLabel,
            HourlyRateMinor,
            SlotMinutes,
            PartySize,
            SubtotalMinor,
            ServiceFeeBasisPoints,
            ServiceFeeFixedMinor,
            ServiceFeeMinor,
            TaxLabel,
            TaxRateBasisPoints,
            TaxMinor,
            TotalMinor,
            PricingRevision);
}
