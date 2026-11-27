using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Bookings;

namespace VenueFlow.Api.Bookings;

/// <summary>
/// Hold the seats of a saved quote. The slot, party size and price all come
/// from the quote; the body cannot change them. Send an <c>Idempotency-Key</c>
/// header: retrying with the same key returns the same hold.
/// </summary>
public sealed record CreateHoldRequest(Guid QuoteId);

/// <summary>
/// A hold as the guest sees it. <c>status</c> is <c>active</c>, <c>confirmed</c>
/// or <c>expired</c>; an active hold past <c>expiresAtUtc</c> is reported as
/// expired. <c>serverNowUtc</c> lets a countdown follow the server's clock
/// rather than the device's.
/// </summary>
public sealed record HoldResponse(
    Guid Id,
    string Status,
    int Quantity,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset ExpiresAtUtc,
    DateTimeOffset ServerNowUtc,
    Guid? BookingId,
    QuoteResponse Quote);

/// <summary>Confirm an active hold. Send an <c>Idempotency-Key</c> header: retrying with it returns the same booking.</summary>
public sealed record ConfirmBookingRequest(Guid HoldId);

/// <summary>A booking with the price it was confirmed at (the quote never changes afterwards).</summary>
public sealed record BookingResponse(
    Guid Id,
    string ConfirmationCode,
    string Status,
    Guid HoldId,
    int Quantity,
    string Currency,
    long TotalMinor,
    DateTimeOffset ConfirmedAtUtc,
    QuoteResponse Quote);

internal static class BookingWire
{
    public static string StatusName(Hold hold, DateTimeOffset now) => hold.StatusAt(now) switch
    {
        HoldStatus.Active => "active",
        HoldStatus.Confirmed => "confirmed",
        _ => "expired",
    };

    public static HoldResponse ToResponse(Hold hold, QuoteResponse quote, Guid? bookingId, DateTimeOffset now) =>
        new(hold.Id, StatusName(hold, now), hold.Quantity, hold.CreatedAtUtc, hold.ExpiresAtUtc, now, bookingId, quote);

    public static BookingResponse ToResponse(Booking booking, QuoteResponse quote) =>
        new(
            booking.Id,
            booking.ConfirmationCode,
            BookingLifecycle.WireName(booking.Status),
            booking.HoldId,
            booking.Quantity,
            booking.Currency,
            booking.TotalMinor,
            booking.ConfirmedAtUtc,
            quote);
}
