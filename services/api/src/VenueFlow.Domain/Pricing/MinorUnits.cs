namespace VenueFlow.Domain.Pricing;

/// <summary>
/// Integer arithmetic on amounts in minor units. Nothing here uses floating
/// point or <see cref="decimal"/> rounding modes, so the same inputs give the
/// same cents on every machine. The one rounding rule is <b>half up</b> on
/// non-negative amounts: a remainder of exactly one half rounds to the larger
/// minor unit (0.5 cent → 1 cent). Overflow throws instead of wrapping.
/// </summary>
public static class MinorUnits
{
    /// <summary>One percent is 100 basis points; 10 000 basis points is the whole amount.</summary>
    public const long BasisPointsPerWhole = 10_000;

    /// <summary><paramref name="numerator"/> / <paramref name="denominator"/>, rounded half up.</summary>
    public static long DivideRoundHalfUp(long numerator, long denominator)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(numerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(denominator);

        var quotient = Math.DivRem(numerator, denominator, out var remainder);

        // remainder / denominator >= 1/2, written without halving an odd denominator.
        return remainder >= denominator - remainder ? checked(quotient + 1) : quotient;
    }

    /// <summary>The share of <paramref name="amount"/> given in basis points, rounded half up.</summary>
    public static long ApplyBasisPoints(long amount, int basisPoints)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(basisPoints);
        return DivideRoundHalfUp(checked(amount * basisPoints), BasisPointsPerWhole);
    }
}
