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

    /// <summary>Moves the booking along its lifecycle; any other move fails with <c>booking_transition_invalid</c>.</summary>
    public void MoveTo(BookingStatus next, DateTimeOffset now)
    {
        if (!BookingLifecycle.CanMove(Status, next))
        {
            throw new DomainException(
                "booking_transition_invalid",
                $"A {BookingLifecycle.WireName(Status)} booking cannot become {BookingLifecycle.WireName(next)}.");
        }

        Status = next;
        UpdatedAtUtc = now.ToUniversalTime();
        Version++;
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
}
