namespace VenueFlow.Domain.Bookings;

public enum BookingStatus
{
    Confirmed,
    CheckedIn,
    Completed,
    Cancelled,
    NoShow,
    RefundPending,
    Refunded,
}

/// <summary>
/// The booking lifecycle from <c>docs/domain/capacity-invariants.md</c>:
/// <c>confirmed → checked_in → completed</c>, <c>confirmed → cancelled | no_show</c>,
/// <c>cancelled → refund_pending → refunded</c>. Everything else is refused.
/// </summary>
public static class BookingLifecycle
{
    private static readonly Dictionary<BookingStatus, BookingStatus[]> Next = new()
    {
        [BookingStatus.Confirmed] = [BookingStatus.CheckedIn, BookingStatus.Cancelled, BookingStatus.NoShow],
        [BookingStatus.CheckedIn] = [BookingStatus.Completed],
        [BookingStatus.Cancelled] = [BookingStatus.RefundPending],
        [BookingStatus.RefundPending] = [BookingStatus.Refunded],
        [BookingStatus.Completed] = [],
        [BookingStatus.NoShow] = [],
        [BookingStatus.Refunded] = [],
    };

    /// <summary>
    /// Statuses whose seats stay taken. A no-show still used the slot; a
    /// cancelled booking (and its refund) gives the seats back.
    /// </summary>
    public static readonly IReadOnlyList<BookingStatus> HoldsCapacity =
        [BookingStatus.Confirmed, BookingStatus.CheckedIn, BookingStatus.Completed, BookingStatus.NoShow];

    public static bool CanMove(BookingStatus from, BookingStatus to) =>
        Next.TryGetValue(from, out var allowed) && allowed.Contains(to);

    public static IReadOnlyList<BookingStatus> AllowedFrom(BookingStatus from) =>
        Next.TryGetValue(from, out var allowed) ? allowed : [];

    /// <summary>The wire and documentation name, e.g. <c>checked_in</c>.</summary>
    public static string WireName(BookingStatus status) => status switch
    {
        BookingStatus.Confirmed => "confirmed",
        BookingStatus.CheckedIn => "checked_in",
        BookingStatus.Completed => "completed",
        BookingStatus.Cancelled => "cancelled",
        BookingStatus.NoShow => "no_show",
        BookingStatus.RefundPending => "refund_pending",
        BookingStatus.Refunded => "refunded",
        _ => throw new ArgumentOutOfRangeException(nameof(status), status, "Unknown booking status."),
    };
}
