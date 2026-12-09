using VenueFlow.Domain.Pricing;

namespace VenueFlow.Domain.Bookings;

/// <summary>
/// One refund window: a cancellation made at least <see cref="MinimumNotice"/>
/// before the slot starts gets <see cref="RefundBasisPoints"/> of the booking
/// total back (10 000 = all of it).
/// </summary>
public sealed record CancellationWindow(string Code, TimeSpan MinimumNotice, int RefundBasisPoints);

/// <summary>
/// What a cancellation made at one instant is worth under a policy. Refund and
/// fee always add up to the booking total; both are in the booking's minor units.
/// </summary>
public sealed record CancellationTerms(
    string PolicyVersion,
    CancellationWindow Window,
    TimeSpan Notice,
    long TotalMinor,
    long RefundMinor,
    long FeeMinor)
{
    /// <summary>Notice in whole minutes, rounded down (what is stored and shown).</summary>
    public int NoticeMinutes => (int)Math.Min(int.MaxValue, Notice.Ticks / TimeSpan.TicksPerMinute);
}

/// <summary>
/// Refund windows measured as exact elapsed time between the cancellation and
/// the slot's start (UTC instants, so clock changes at the venue never stretch
/// or shrink a window). Windows are ordered from the longest notice to zero; a
/// window's minimum notice is inclusive. Refunds never grow as the slot gets
/// closer. Nothing can be cancelled once the slot has started.
/// </summary>
public sealed class CancellationPolicy
{
    public const int VersionMaxLength = 32;

    public const int WindowCodeMaxLength = 32;

    public CancellationPolicy(string version, IReadOnlyList<CancellationWindow> windows)
    {
        ArgumentNullException.ThrowIfNull(windows);
        if (string.IsNullOrWhiteSpace(version) || version.Length > VersionMaxLength)
        {
            throw Invalid("A cancellation policy needs a version of at most 32 characters.");
        }

        if (windows.Count == 0 || windows[^1].MinimumNotice != TimeSpan.Zero)
        {
            throw Invalid("The last refund window must start at zero notice.");
        }

        for (var i = 0; i < windows.Count; i++)
        {
            var window = windows[i];
            if (string.IsNullOrWhiteSpace(window.Code) || window.Code.Length > WindowCodeMaxLength)
            {
                throw Invalid("Every refund window needs a code of at most 32 characters.");
            }

            if (window.RefundBasisPoints is < 0 or > (int)MinorUnits.BasisPointsPerWhole)
            {
                throw Invalid("Refunds are between 0 and 10000 basis points.");
            }

            if (i > 0 && (window.MinimumNotice >= windows[i - 1].MinimumNotice || window.RefundBasisPoints > windows[i - 1].RefundBasisPoints))
            {
                throw Invalid("Refund windows go from the longest notice to the shortest, and refunds never grow closer to the start.");
            }
        }

        if (windows.Select(window => window.Code).Distinct(StringComparer.Ordinal).Count() != windows.Count)
        {
            throw Invalid("Refund window codes must be unique.");
        }

        Version = version;
        Windows = windows;
    }

    /// <summary>
    /// The demo policy every venue uses until hosts can choose their own:
    /// a full refund up to 7 days before the start, half up to 48 hours before,
    /// nothing after that.
    /// </summary>
    public static CancellationPolicy Standard { get; } = new(
        "standard-v1",
        [
            new CancellationWindow("full_refund", TimeSpan.FromDays(7), 10_000),
            new CancellationWindow("half_refund", TimeSpan.FromHours(48), 5_000),
            new CancellationWindow("no_refund", TimeSpan.Zero, 0),
        ]);

    public string Version { get; }

    public IReadOnlyList<CancellationWindow> Windows { get; }

    /// <summary>
    /// The terms for cancelling a booking of <paramref name="totalMinor"/> at
    /// <paramref name="now"/>. Fails with <c>booking_already_started</c> from the
    /// slot's start onwards. The refund is rounded half up; the fee is the rest.
    /// </summary>
    public CancellationTerms Evaluate(long totalMinor, DateTimeOffset slotStartUtc, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalMinor);
        var notice = slotStartUtc - now;
        if (notice <= TimeSpan.Zero)
        {
            throw new DomainException("booking_already_started", "This booking's slot has already started, so it can no longer be cancelled.");
        }

        var window = Windows.First(candidate => notice >= candidate.MinimumNotice);
        var refund = MinorUnits.ApplyBasisPoints(totalMinor, window.RefundBasisPoints);
        return new CancellationTerms(Version, window, notice, totalMinor, refund, totalMinor - refund);
    }

    private static DomainException Invalid(string message) => new("cancellation_policy_invalid", message);
}
