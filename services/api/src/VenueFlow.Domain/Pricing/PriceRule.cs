using VenueFlow.Domain.Inventory;

namespace VenueFlow.Domain.Pricing;

/// <summary>
/// A per-guest hourly rate that applies to some rooms, weekdays and local
/// hours of a venue. Rules are kept in the order the host listed them; the
/// first rule that matches a slot prices it (see <see cref="VenuePricing.FindRule"/>).
/// </summary>
public sealed class PriceRule
{
    public const int LabelMaxLength = 60;

    /// <summary>10 000 000 minor units per guest-hour (100 000.00 in a two-digit currency).</summary>
    public const long MaxHourlyRateMinor = 10_000_000;

    /// <summary>Every weekday bit set: Sunday (bit 0) to Saturday (bit 6).</summary>
    public const int AllWeekdaysMask = 0b111_1111;

    private PriceRule()
    {
        // Used by EF Core.
    }

    internal PriceRule(Guid id, Guid venueId, int position, PriceRuleInput input, IReadOnlySet<Guid> venueRoomIds)
    {
        ArgumentNullException.ThrowIfNull(input);
        Id = id;
        VenueId = venueId;
        Position = position;
        Label = Text.Required(input.Label, LabelMaxLength, "price_rule_label");
        RoomId = input.RoomId;
        WeekdayMask = ToMask(input.Weekdays);
        StartLocal = input.StartLocal;
        EndLocal = input.EndLocal;
        HourlyRateMinor = input.HourlyRateMinor;

        if (RoomId is { } roomId && !venueRoomIds.Contains(roomId))
        {
            throw new DomainException("room_not_found", $"Room '{roomId}' does not belong to this venue.");
        }

        if (StartLocal is null != EndLocal is null)
        {
            throw new DomainException("price_window_incomplete", "Give both a start and an end time, or neither for the whole day.");
        }

        if (StartLocal is { } start && EndLocal is { } end)
        {
            if (!OpeningRule.OnGrid(start) || !OpeningRule.OnGrid(end))
            {
                throw new DomainException("price_window_off_grid", $"Price windows must be on a {OpeningRule.MinuteStep}-minute step.");
            }

            if (end <= start)
            {
                throw new DomainException("price_window_invalid", "A price window must end after it starts on the same day.");
            }
        }

        if (HourlyRateMinor is < 0 or > MaxHourlyRateMinor)
        {
            throw new DomainException("hourly_rate_invalid", $"The hourly rate must be between 0 and {MaxHourlyRateMinor} minor units.");
        }
    }

    public Guid Id { get; private set; }

    public Guid VenueId { get; private set; }

    /// <summary>0-based order within the venue; lower positions are tried first.</summary>
    public int Position { get; private set; }

    public string Label { get; private set; } = string.Empty;

    /// <summary>The room the rule is limited to; null for every room.</summary>
    public Guid? RoomId { get; private set; }

    /// <summary>Bit <c>1 &lt;&lt; (int)DayOfWeek</c> per weekday; 0 means every day.</summary>
    public int WeekdayMask { get; private set; }

    public TimeOnly? StartLocal { get; private set; }

    public TimeOnly? EndLocal { get; private set; }

    /// <summary>Price per guest per hour in minor units.</summary>
    public long HourlyRateMinor { get; private set; }

    public IReadOnlyList<DayOfWeek> Weekdays =>
        WeekdayMask == 0
            ? []
            : Enum.GetValues<DayOfWeek>().Where(day => (WeekdayMask & (1 << (int)day)) != 0).ToList();

    /// <summary>
    /// True when the rule covers a slot of <paramref name="roomId"/> starting at
    /// local <paramref name="start"/> on <paramref name="weekday"/>. With a
    /// window, the whole slot must sit inside it, so a slot is never priced by
    /// a window it only partly overlaps.
    /// </summary>
    public bool Matches(Guid roomId, DayOfWeek weekday, TimeOnly start, int slotMinutes)
    {
        if (RoomId is { } only && only != roomId)
        {
            return false;
        }

        if (WeekdayMask != 0 && (WeekdayMask & (1 << (int)weekday)) == 0)
        {
            return false;
        }

        if (StartLocal is not { } windowStart || EndLocal is not { } windowEnd)
        {
            return true;
        }

        var slotStart = start.ToTimeSpan();
        var slotEnd = slotStart + TimeSpan.FromMinutes(slotMinutes);
        return slotStart >= windowStart.ToTimeSpan() && slotEnd <= windowEnd.ToTimeSpan();
    }

    private static int ToMask(IReadOnlyList<DayOfWeek>? weekdays)
    {
        var mask = 0;
        foreach (var day in weekdays ?? [])
        {
            if (!Enum.IsDefined(day))
            {
                throw new DomainException("weekday_invalid", "Weekday must be one of monday to sunday.");
            }

            var bit = 1 << (int)day;
            if ((mask & bit) != 0)
            {
                throw new DomainException("weekday_duplicate", $"{day} is listed twice in one price rule.");
            }

            mask |= bit;
        }

        // Listing all seven days means the same as listing none.
        return mask == AllWeekdaysMask ? 0 : mask;
    }
}
