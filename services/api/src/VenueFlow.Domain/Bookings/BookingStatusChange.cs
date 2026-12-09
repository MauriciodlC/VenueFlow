namespace VenueFlow.Domain.Bookings;

/// <summary>
/// One row of a booking's audit trail: the status it moved to, the version that
/// move produced, who caused it (null for the system) and why. Rows are only
/// ever added; the database refuses updates and deletes.
/// </summary>
public sealed class BookingStatusChange
{
    public const int ReasonMaxLength = 32;

    public const string GuestConfirmed = "guest_confirmed";

    public const string GuestCancelled = "guest_cancelled";

    public const string RefundRequested = "refund_requested";

    public const string HostCheckedIn = "host_checked_in";

    public const string SystemChange = "system";

    private BookingStatusChange()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid BookingId { get; private set; }

    /// <summary>The booking's version after this change (1 for the confirmation).</summary>
    public int Version { get; private set; }

    /// <summary>Null for the confirmation, which has no earlier booking status.</summary>
    public BookingStatus? FromStatus { get; private set; }

    public BookingStatus ToStatus { get; private set; }

    public Guid? ActorId { get; private set; }

    public string Reason { get; private set; } = string.Empty;

    public DateTimeOffset OccurredAtUtc { get; private set; }

    /// <summary>The first row for a booking that was just confirmed.</summary>
    public static BookingStatusChange ForConfirmation(Booking booking)
    {
        ArgumentNullException.ThrowIfNull(booking);
        return Create(booking.Id, booking.Version, null, booking.Status, booking.GuestId, GuestConfirmed, booking.ConfirmedAtUtc);
    }

    internal static BookingStatusChange Create(
        Guid bookingId,
        int version,
        BookingStatus? from,
        BookingStatus to,
        Guid? actorId,
        string reason,
        DateTimeOffset occurredAt)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > ReasonMaxLength)
        {
            throw new DomainException("booking_change_reason_invalid", "A status change needs a short reason code.");
        }

        return new BookingStatusChange
        {
            Id = Guid.CreateVersion7(),
            BookingId = bookingId,
            Version = version,
            FromStatus = from,
            ToStatus = to,
            ActorId = actorId,
            Reason = reason,
            OccurredAtUtc = occurredAt.ToUniversalTime(),
        };
    }
}
