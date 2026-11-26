using System.Collections.Frozen;

namespace VenueFlow.Domain.Pricing;

/// <summary>
/// The ISO 4217 currencies a venue can price in, with the number of minor-unit
/// digits each uses (EUR 2: 1250 = 12.50; JPY 0: 1250 = 1,250). All amounts
/// are stored and calculated as whole minor units; the exponent is only needed
/// to display them.
/// </summary>
public static class Currencies
{
    private static readonly FrozenDictionary<string, int> Exponents = new Dictionary<string, int>(StringComparer.Ordinal)
    {
        ["COP"] = 2,
        ["EUR"] = 2,
        ["GBP"] = 2,
        ["JPY"] = 0,
        ["MXN"] = 2,
        ["USD"] = 2,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    public static IReadOnlyCollection<string> Supported => Exponents.Keys;

    /// <summary>Upper-cases and checks the code; unknown codes are rejected rather than guessed.</summary>
    public static string Require(string? code)
    {
        var normalized = code?.Trim().ToUpperInvariant() ?? string.Empty;
        if (!Exponents.ContainsKey(normalized))
        {
            throw new DomainException(
                "currency_unsupported",
                $"'{normalized}' is not a supported currency ({string.Join(", ", Exponents.Keys.Order(StringComparer.Ordinal))}).");
        }

        return normalized;
    }

    public static int Exponent(string code) =>
        Exponents.TryGetValue(code, out var exponent)
            ? exponent
            : throw new DomainException("currency_unsupported", $"'{code}' is not a supported currency.");
}
