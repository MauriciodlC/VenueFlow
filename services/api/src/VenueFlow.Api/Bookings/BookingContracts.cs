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
/// A hold as the guest sees it. <c>status</c> is <c>active</c>, <c>confirmed</c>,
/// <c>expired</c> or <c>released</c> (a declined waitlist offer's hold); an active hold past <c>expiresAtUtc</c> is reported as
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
        HoldStatus.Released => "released",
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

    public static CancellationTermsResponse ToResponse(CancellationTerms terms, string currency) =>
        new(
            terms.PolicyVersion,
            terms.Window.Code,
            terms.NoticeMinutes,
            terms.Window.RefundBasisPoints,
            currency,
            terms.TotalMinor,
            terms.RefundMinor,
            terms.FeeMinor);

    public static CancellationResponse ToResponse(BookingCancellation cancellation, Booking booking) =>
        new(
            cancellation.Id,
            cancellation.BookingId,
            BookingLifecycle.WireName(booking.Status),
            cancellation.CancelledAtUtc,
            cancellation.RefundMinor == 0 ? "none" : booking.Status == BookingStatus.Refunded ? "settled" : "pending",
            new CancellationTermsResponse(
                cancellation.PolicyVersion,
                cancellation.WindowCode,
                cancellation.NoticeMinutes,
                cancellation.RefundBasisPoints,
                cancellation.Currency,
                cancellation.TotalMinor,
                cancellation.RefundMinor,
                cancellation.FeeMinor));

    public static IReadOnlyList<CancellationWindowResponse> Windows(CancellationPolicy policy, DateTimeOffset slotStartUtc) =>
        [.. policy.Windows.Select(window => new CancellationWindowResponse(
            window.Code,
            (int)window.MinimumNotice.TotalMinutes,
            window.RefundBasisPoints,
            slotStartUtc - window.MinimumNotice))];

    public static BookingStatusChangeResponse ToResponse(BookingStatusChange change, Guid guestId) =>
        new(
            change.Version,
            change.FromStatus is { } from ? BookingLifecycle.WireName(from) : null,
            BookingLifecycle.WireName(change.ToStatus),
            change.Reason,
            change.ActorId == guestId,
            change.OccurredAtUtc);
}

/// <summary>
/// Cancel a booking. Optionally send the <c>refundMinor</c> the guest was shown
/// as <c>expectedRefundMinor</c>: if a refund window closed in the meantime the
/// request fails with <c>cancellation_terms_changed</c> and nothing changes.
/// </summary>
public sealed record CancelBookingRequest(long? ExpectedRefundMinor);

/// <summary>One refund window: cancel at least <c>minimumNoticeMinutes</c> before the start (by <c>cancelByUtc</c>) to get <c>refundBasisPoints</c> back.</summary>
public sealed record CancellationWindowResponse(string Code, int MinimumNoticeMinutes, int RefundBasisPoints, DateTimeOffset CancelByUtc);

/// <summary>The refund and fee for a cancellation, in the booking's currency and minor units. They add up to the total.</summary>
public sealed record CancellationTermsResponse(
    string PolicyVersion,
    string WindowCode,
    int NoticeMinutes,
    int RefundBasisPoints,
    string Currency,
    long TotalMinor,
    long RefundMinor,
    long FeeMinor);

/// <summary>
/// What cancelling now would do, shown before the guest decides. When
/// <c>cancellable</c> is false, <c>refusalCode</c> says why and <c>terms</c> is null.
/// </summary>
public sealed record CancellationPreviewResponse(
    Guid BookingId,
    string BookingStatus,
    DateTimeOffset SlotStartUtc,
    DateTimeOffset ServerNowUtc,
    bool Cancellable,
    string? RefusalCode,
    CancellationTermsResponse? Terms,
    IReadOnlyList<CancellationWindowResponse> Windows);

/// <summary>
/// A stored cancellation. <c>refundStatus</c> is <c>none</c> (nothing owed),
/// <c>pending</c> (owed, not yet settled by the sandbox) or <c>settled</c>.
/// </summary>
public sealed record CancellationResponse(
    Guid Id,
    Guid BookingId,
    string BookingStatus,
    DateTimeOffset CancelledAtUtc,
    string RefundStatus,
    CancellationTermsResponse Terms);

/// <summary>One audited status change; <c>fromStatus</c> is null for the confirmation.</summary>
public sealed record BookingStatusChangeResponse(int Version, string? FromStatus, string ToStatus, string Reason, bool ByGuest, DateTimeOffset OccurredAtUtc);
