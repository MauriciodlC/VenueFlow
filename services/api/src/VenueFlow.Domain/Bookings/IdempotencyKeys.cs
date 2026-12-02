namespace VenueFlow.Domain.Bookings;

/// <summary>
/// Client-chosen keys that make a retried hold or confirm request return the
/// first result instead of acting twice. A key is scoped to the guest who
/// sent it and is bound to the request it first arrived with.
/// </summary>
public static class IdempotencyKeys
{
    public const string HeaderName = "Idempotency-Key";

    public const int MinLength = 8;

    public const int MaxLength = 128;

    /// <summary>Trims and checks a key: 8–128 characters of letters, digits, <c>. _ : -</c>.</summary>
    public static string Require(string? raw)
    {
        var key = raw?.Trim() ?? string.Empty;
        if (key.Length == 0)
        {
            throw new DomainException("idempotency_key_required", $"Send an {HeaderName} header so a retry cannot act twice.");
        }

        if (key.Length is < MinLength or > MaxLength || !key.All(IsAllowed))
        {
            throw new DomainException(
                "idempotency_key_invalid",
                $"{HeaderName} must be {MinLength}–{MaxLength} characters of letters, digits, '.', '_', ':' or '-'.");
        }

        return key;
    }

    private static bool IsAllowed(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or ':' or '-';
}
