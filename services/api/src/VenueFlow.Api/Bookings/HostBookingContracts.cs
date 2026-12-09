namespace VenueFlow.Api.Bookings;

/// <summary>
/// A venue's reservations for a run of local dates, as the front desk needs
/// them: who is coming, when (in the venue's time zone), how many, and whether
/// they can be checked in now. Guests appear by display name only.
/// </summary>
public sealed record HostBookingBoardResponse(
    Guid VenueId,
    string VenueName,
    string TimeZoneId,
    string From,
    string To,
    DateTimeOffset ServerNowUtc,
    HostBookingSummaryResponse Summary,
    IReadOnlyList<HostBookingItemResponse> Bookings);

/// <summary>
/// Counts for the board. <c>guestsExpected</c> adds up the party sizes of
/// bookings still going ahead (confirmed or checked in); cancelled bookings
/// (including those with a refund pending or settled) are counted apart.
/// </summary>
public sealed record HostBookingSummaryResponse(int Bookings, int GuestsExpected, int AwaitingCheckIn, int CheckedIn, int Cancelled);

/// <summary>
/// One reservation. <c>localDate</c>/<c>localStart</c>/<c>localEnd</c> and
/// <c>utcOffset</c> are on the venue's clock. <c>canCheckIn</c> is true from
/// <c>checkInOpensAtUtc</c> until the slot ends; otherwise
/// <c>checkInRefusal</c> says why (null once checked in).
/// </summary>
public sealed record HostBookingItemResponse(
    Guid BookingId,
    string ConfirmationCode,
    string GuestName,
    int PartySize,
    Guid RoomId,
    string RoomName,
    DateTimeOffset SlotStartUtc,
    DateTimeOffset SlotEndUtc,
    string LocalDate,
    string LocalStart,
    string LocalEnd,
    string UtcOffset,
    string Status,
    int Version,
    DateTimeOffset CheckInOpensAtUtc,
    bool CanCheckIn,
    string? CheckInRefusal,
    DateTimeOffset? CheckedInAtUtc);

/// <summary>The result of a check-in. Repeating it returns the first check-in with 200 and <c>Idempotent-Replayed: true</c>.</summary>
public sealed record HostCheckInResponse(Guid BookingId, string Status, int Version, DateTimeOffset CheckedInAtUtc);

/// <summary>
/// One of the guest's bookings for the "My bookings" list, with where and when
/// (UTC plus the venue's time zone, so the client can show the venue's clock).
/// </summary>
public sealed record GuestBookingSummaryResponse(
    Guid Id,
    string ConfirmationCode,
    string Status,
    Guid VenueId,
    string VenueName,
    string RoomName,
    string TimeZoneId,
    DateTimeOffset SlotStartUtc,
    DateTimeOffset SlotEndUtc,
    int Quantity,
    string Currency,
    int CurrencyExponent,
    long TotalMinor,
    DateTimeOffset ConfirmedAtUtc);
