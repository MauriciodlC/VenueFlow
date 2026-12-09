namespace VenueFlow.Domain.Bookings;

/// <summary>
/// The record of a booking's cancellation: the policy version and window that
/// applied, the notice given and the refund and fee worked out at that moment.
/// A booking has at most one. Nothing here changes after it is written.
/// </summary>
public sealed class BookingCancellation
{
    private BookingCancellation()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid BookingId { get; private set; }

    public Guid CancelledById { get; private set; }

    public string PolicyVersion { get; private set; } = string.Empty;

    public string WindowCode { get; private set; } = string.Empty;

    /// <summary>Whole minutes between the cancellation and the slot's start.</summary>
    public int NoticeMinutes { get; private set; }

    public int RefundBasisPoints { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public long TotalMinor { get; private set; }

    public long RefundMinor { get; private set; }

    public long FeeMinor { get; private set; }

    public DateTimeOffset CancelledAtUtc { get; private set; }

    internal static BookingCancellation Record(Guid id, Booking booking, CancellationTerms terms, Guid cancelledById, DateTimeOffset at) =>
        new()
        {
            Id = id,
            BookingId = booking.Id,
            CancelledById = cancelledById,
            PolicyVersion = terms.PolicyVersion,
            WindowCode = terms.Window.Code,
            NoticeMinutes = terms.NoticeMinutes,
            RefundBasisPoints = terms.Window.RefundBasisPoints,
            Currency = booking.Currency,
            TotalMinor = terms.TotalMinor,
            RefundMinor = terms.RefundMinor,
            FeeMinor = terms.FeeMinor,
            CancelledAtUtc = at,
        };
}
