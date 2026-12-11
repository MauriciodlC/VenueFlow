namespace VenueFlow.Api.Discovery;

/// <summary>
/// A published venue in search results. <c>fromHourlyRateMinor</c> is the
/// lowest per-guest hourly rate that applies to a room big enough for the
/// party (on the searched date, when there is one); null when nothing is
/// priced. <c>availableSlotCount</c> is only set for searches with a date.
/// </summary>
public sealed record VenueSummaryResponse(
    Guid Id,
    string Name,
    string? City,
    string TimeZoneId,
    string? Description,
    string? AccessibilityNotes,
    int RoomCount,
    int MaxRoomCapacity,
    string? Currency,
    int? CurrencyExponent,
    long? FromHourlyRateMinor,
    int? AvailableSlotCount);

public sealed record VenueSearchResponse(
    IReadOnlyList<VenueSummaryResponse> Items,
    int Page,
    int PageSize,
    int TotalItems,
    int TotalPages,
    string? City,
    string? Date,
    int Guests);

public sealed record PublicRoomResponse(Guid Id, string Name, int Capacity);

public sealed record VenueDetailResponse(
    Guid Id,
    string Name,
    string? City,
    string? AddressLine,
    string TimeZoneId,
    string? Description,
    string? AccessibilityNotes,
    string? Currency,
    int? CurrencyExponent,
    IReadOnlyList<PublicRoomResponse> Rooms);

/// <summary>A bookable slot. Local fields are the venue's wall clock; the rate is per guest per hour.</summary>
public sealed record AvailableSlotResponse(
    string LocalStart,
    string LocalEnd,
    DateTimeOffset StartUtc,
    DateTimeOffset EndUtc,
    string UtcOffset,
    int SeatsLeft,
    string PriceLabel,
    long HourlyRateMinor);

/// <summary>
/// A room's slots for the requested party. <c>soldOutSlots</c> are slots the room
/// could seat the party in but whose seats are held or booked; the guest can
/// join their waitlist with a saved quote.
/// </summary>
public sealed record RoomAvailabilityResponse(
    Guid RoomId,
    string Name,
    int Capacity,
    IReadOnlyList<AvailableSlotResponse> Slots,
    IReadOnlyList<AvailableSlotResponse> SoldOutSlots);

public sealed record VenueAvailabilityResponse(
    Guid VenueId,
    string TimeZoneId,
    string Date,
    int Guests,
    string? Currency,
    int? CurrencyExponent,
    IReadOnlyList<RoomAvailabilityResponse> Rooms);
