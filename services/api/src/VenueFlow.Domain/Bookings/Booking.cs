using System.Security.Cryptography;
using VenueFlow.Domain.Pricing;

namespace VenueFlow.Domain.Bookings;

/// <summary>
/// A confirmed reservation, made from exactly one active hold. It keeps the
/// quote it was confirmed with (and copies its currency and total), so later
/// price changes never touch it. Status changes follow <see cref="BookingLifecycle"/>.
/// </summary>
public sealed class Booking
{
    public const int ConfirmationCodeLength = 12;

    // Crockford base32 without I, L, O, U: easy to read out at a front desk.
    private const string CodeAlphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

    private Booking()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid GuestId { get; private set; }

    public Guid HoldId { get; private set; }

    public Guid QuoteId { get; private set; }

    public Guid SlotId { get; private set; }

    public int Quantity { get; private set; }

    public BookingStatus Status { get; private set; }

    /// <summary>Short code shown to the guest, e.g. <c>VF-7K2M-Q9TD</c>.</summary>
    public string ConfirmationCode { get; private set; } = string.Empty;

    /// <summary>The key the booking was confirmed with; a retry with it returns this booking.</summary>
    public string IdempotencyKey { get; private set; } = string.Empty;

    public string Currency { get; private set; } = string.Empty;

    public long TotalMinor { get; private set; }

    public DateTimeOffset ConfirmedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    /// <summary>Concurrency token: increases with every status change.</summary>
    public int Version { get; private set; }

    /// <summary>
    /// Confirms <paramref name="hold"/> (which must be active and unexpired) and
    /// returns the booking. <paramref name="quote"/> must be the hold's own quote.
    /// </summary>
    public static Booking Confirm(Guid id, Hold hold, QuoteSnapshot quote, string confirmationCode, string idempotencyKey, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(hold);
        ArgumentNullException.ThrowIfNull(quote);
        if (id == Guid.Empty)
        {
            throw new DomainException("booking_id_required", "A booking needs an id.");
        }

        if (quote.Id != hold.QuoteId || quote.GuestId != hold.GuestId)
        {
            throw new DomainException("booking_quote_mismatch", "A booking must use the quote its hold was made with.");
        }

        if (!IsConfirmationCode(confirmationCode))
        {
            throw new DomainException("confirmation_code_invalid", "Confirmation codes look like VF-XXXX-XXXX.");
        }

        var key = IdempotencyKeys.Require(idempotencyKey);
        hold.Confirm(now);
        var at = hold.ClosedAtUtc!.Value;
        return new Booking
        {
            Id = id,
            GuestId = hold.GuestId,
            HoldId = hold.Id,
            QuoteId = quote.Id,
            SlotId = hold.SlotId,
            Quantity = hold.Quantity,
            Status = BookingStatus.Confirmed,
            ConfirmationCode = confirmationCode,
            IdempotencyKey = key,
            Currency = quote.Currency,
            TotalMinor = quote.TotalMinor,
            ConfirmedAtUtc = at,
            UpdatedAtUtc = at,
            Version = 1,
        };
    }

    /// <summary>
    /// Moves the booking along its lifecycle and returns the audit row for the
    /// move; any other move fails with <c>booking_transition_invalid</c>.
    /// </summary>
    public BookingStatusChange MoveTo(BookingStatus next, DateTimeOffset now, Guid? actorId = null, string reason = BookingStatusChange.SystemChange)
    {
        if (!BookingLifecycle.CanMove(Status, next))
        {
            throw new DomainException(
                "booking_transition_invalid",
                $"A {BookingLifecycle.WireName(Status)} booking cannot become {BookingLifecycle.WireName(next)}.");
        }

        var from = Status;
        Status = next;
        UpdatedAtUtc = now.ToUniversalTime();
        Version++;
        return BookingStatusChange.Create(Id, Version, from, next, actorId, reason, UpdatedAtUtc);
    }

    /// <summary>
    /// Cancels a confirmed booking under <paramref name="policy"/>. The seats go
    /// back on sale (a cancelled booking no longer holds capacity). When the
    /// policy refunds anything the booking moves on to <c>refund_pending</c> and
    /// a <see cref="RefundLedgerEntryKind.RefundDue"/> entry is written.
    /// </summary>
    public CancellationResult Cancel(Guid cancellationId, Guid actorId, DateTimeOffset slotStartUtc, CancellationPolicy policy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(policy);
        switch (Status)
        {
            case BookingStatus.Confirmed:
                break;
            case BookingStatus.Cancelled or BookingStatus.RefundPending or BookingStatus.Refunded:
                throw new DomainException("booking_already_cancelled", "This booking has already been cancelled.");
            default:
                throw new DomainException(
                    "booking_not_cancellable",
                    $"A {BookingLifecycle.WireName(Status)} booking can no longer be cancelled.");
        }

        var terms = policy.Evaluate(TotalMinor, slotStartUtc, now);
        var at = TrimToMicroseconds(now);
        var changes = new List<BookingStatusChange> { MoveTo(BookingStatus.Cancelled, at, actorId, BookingStatusChange.GuestCancelled) };
        var cancellation = BookingCancellation.Record(cancellationId, this, terms, actorId, at);
        RefundLedgerEntry? refund = null;
        if (terms.RefundMinor > 0)
        {
            changes.Add(MoveTo(BookingStatus.RefundPending, at, actorId, BookingStatusChange.RefundRequested));
            refund = RefundLedgerEntry.Due(Guid.CreateVersion7(), cancellation);
        }

        return new CancellationResult(cancellation, refund, changes);
    }

    /// <summary>How long before the slot starts a host can check guests in.</summary>
    public static readonly TimeSpan CheckInOpensBefore = TimeSpan.FromMinutes(30);

    /// <summary>The first instant a booking for a slot starting at <paramref name="slotStartUtc"/> can be checked in.</summary>
    public static DateTimeOffset CheckInOpensAt(DateTimeOffset slotStartUtc) => slotStartUtc - CheckInOpensBefore;

    /// <summary>
    /// Marks the guests as arrived. Only a confirmed booking can be checked in,
    /// from <see cref="CheckInOpensBefore"/> before the slot starts until it ends
    /// (the end is exclusive). A booking that is already checked in fails with
    /// <c>booking_already_checked_in</c> so callers can answer with the first check-in.
    /// </summary>
    public BookingStatusChange CheckIn(Guid hostId, DateTimeOffset slotStartUtc, DateTimeOffset slotEndUtc, DateTimeOffset now)
    {
        if (hostId == Guid.Empty)
        {
            throw new DomainException("booking_actor_required", "A check-in needs the host who made it.");
        }

        switch (Status)
        {
            case BookingStatus.Confirmed:
                break;
            case BookingStatus.CheckedIn:
                throw new DomainException("booking_already_checked_in", "These guests are already checked in.");
            default:
                throw new DomainException(
                    "booking_not_checkable",
                    $"A {BookingLifecycle.WireName(Status)} booking cannot be checked in.");
        }

        if (now < CheckInOpensAt(slotStartUtc))
        {
            throw new DomainException(
                "check_in_not_open",
                $"Check-in opens {CheckInOpensBefore.TotalMinutes:0} minutes before the booking starts.");
        }

        if (now >= slotEndUtc)
        {
            throw new DomainException("check_in_closed", "This booking has already ended, so it can no longer be checked in.");
        }

        return MoveTo(BookingStatus.CheckedIn, TrimToMicroseconds(now), hostId, BookingStatusChange.HostCheckedIn);
    }

    public bool HoldsCapacity => BookingLifecycle.HoldsCapacity.Contains(Status);

    /// <summary>A new random code (40 bits of entropy). Uniqueness is enforced by the database.</summary>
    public static string NewConfirmationCode()
    {
        Span<char> chars = stackalloc char[8];
        for (var i = 0; i < chars.Length; i++)
        {
            chars[i] = CodeAlphabet[RandomNumberGenerator.GetInt32(CodeAlphabet.Length)];
        }

        return $"VF-{chars[..4]}-{chars[4..]}";
    }

    public static bool IsConfirmationCode(string? code)
    {
        if (code is not { Length: ConfirmationCodeLength } || !code.StartsWith("VF-", StringComparison.Ordinal) || code[7] != '-')
        {
            return false;
        }

        for (var i = 3; i < code.Length; i++)
        {
            if (i != 7 && !CodeAlphabet.Contains(code[i], StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static DateTimeOffset TrimToMicroseconds(DateTimeOffset value)
    {
        var utc = value.ToUniversalTime();
        return utc.AddTicks(-(utc.Ticks % TimeSpan.TicksPerMicrosecond));
    }
}

/// <summary>What a cancellation wrote: the record, the refund owed (if any) and the audit rows.</summary>
public sealed record CancellationResult(
    BookingCancellation Cancellation,
    RefundLedgerEntry? Refund,
    IReadOnlyList<BookingStatusChange> Changes);
