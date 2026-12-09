namespace VenueFlow.Domain.Bookings;

public enum RefundLedgerEntryKind
{
    /// <summary>The policy owes the guest this amount; nothing has been paid out yet.</summary>
    RefundDue,

    /// <summary>The sandbox marked the refund as paid out (no real money moves).</summary>
    RefundSettled,
}

/// <summary>
/// The demo refund ledger. VenueFlow never takes card details, so a refund is
/// only a pair of entries: <see cref="RefundLedgerEntryKind.RefundDue"/> when a
/// cancellation earns one, and <see cref="RefundLedgerEntryKind.RefundSettled"/>
/// when the sandbox settles it. One entry of each kind per booking; entries are
/// never changed or removed.
/// </summary>
public sealed class RefundLedgerEntry
{
    private RefundLedgerEntry()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid BookingId { get; private set; }

    public Guid CancellationId { get; private set; }

    public RefundLedgerEntryKind Kind { get; private set; }

    public string Currency { get; private set; } = string.Empty;

    public long AmountMinor { get; private set; }

    public DateTimeOffset RecordedAtUtc { get; private set; }

    internal static RefundLedgerEntry Due(Guid id, BookingCancellation cancellation) =>
        new()
        {
            Id = id,
            BookingId = cancellation.BookingId,
            CancellationId = cancellation.Id,
            Kind = RefundLedgerEntryKind.RefundDue,
            Currency = cancellation.Currency,
            AmountMinor = cancellation.RefundMinor,
            RecordedAtUtc = cancellation.CancelledAtUtc,
        };
}
