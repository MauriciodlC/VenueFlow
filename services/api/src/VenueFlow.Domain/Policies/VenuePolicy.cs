using System.Security.Cryptography;
using System.Text;

namespace VenueFlow.Domain.Policies;

/// <summary>
/// One policy document of a venue (for example its cancellation policy). The
/// text lives in append-only <see cref="VenuePolicyVersion"/>s; this row only
/// points at the current one. <see cref="CurrentVersion"/> is the concurrency
/// token: a host saves against the version they read, so two editors can never
/// silently overwrite each other, and answers cite the version they used.
/// </summary>
public sealed class VenuePolicy
{
    private VenuePolicy()
    {
        // Used by EF Core.
    }

    public Guid Id { get; private set; }

    public Guid VenueId { get; private set; }

    /// <summary>See <see cref="PolicyKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>0 before the first published version.</summary>
    public int CurrentVersion { get; private set; }

    /// <summary>SHA-256 of the current version's title and body; identical saves are not new versions.</summary>
    public string? CurrentContentSha256 { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public static VenuePolicy Create(Guid id, Guid venueId, string kind, DateTimeOffset now)
    {
        if (id == Guid.Empty || venueId == Guid.Empty)
        {
            throw new DomainException("policy_reference_required", "A policy needs an id and a venue.");
        }

        return new VenuePolicy
        {
            Id = id,
            VenueId = venueId,
            Kind = PolicyKinds.Require(kind),
            CurrentVersion = 0,
            CreatedAtUtc = now.ToUniversalTime(),
            UpdatedAtUtc = now.ToUniversalTime(),
        };
    }

    /// <summary>
    /// Publishes a new version written on top of <paramref name="baseVersion"/>.
    /// Returns null when the normalized title and body equal the current version
    /// (nothing is written). Everything is checked before anything changes.
    /// </summary>
    public VenuePolicyVersion? Publish(
        int baseVersion,
        string? title,
        string? body,
        Guid authorId,
        DateTimeOffset now,
        Func<Guid> newId)
    {
        ArgumentNullException.ThrowIfNull(newId);
        if (authorId == Guid.Empty)
        {
            throw new DomainException("policy_author_required", "A policy version needs an author.");
        }

        if (baseVersion != CurrentVersion)
        {
            throw new DomainException(
                "stale_version",
                $"The policy is at version {CurrentVersion}, not {baseVersion}. Reload it and apply your edits again.");
        }

        var normalizedTitle = Text.Required(title, VenuePolicyVersion.TitleMaxLength, "title");
        var normalizedBody = PolicyChunker.Normalize(body ?? string.Empty);
        if (normalizedBody.Length == 0)
        {
            throw new DomainException("body_required", "body is required.");
        }

        if (normalizedBody.Length > VenuePolicyVersion.BodyMaxLength)
        {
            throw new DomainException("body_too_long", $"body must be at most {VenuePolicyVersion.BodyMaxLength} characters.");
        }

        var contentSha256 = ContentHash(normalizedTitle, normalizedBody);
        if (CurrentVersion > 0 && string.Equals(contentSha256, CurrentContentSha256, StringComparison.Ordinal))
        {
            return null;
        }

        var drafts = PolicyChunker.Chunk(normalizedBody);
        var version = VenuePolicyVersion.Create(
            newId(),
            this,
            CurrentVersion + 1,
            normalizedTitle,
            normalizedBody,
            contentSha256,
            authorId,
            now,
            drafts,
            newId);

        CurrentVersion = version.Version;
        CurrentContentSha256 = contentSha256;
        UpdatedAtUtc = now.ToUniversalTime();
        return version;
    }

    /// <summary>Lower-case hex SHA-256 of <c>title + "\n" + body</c> (both already normalized).</summary>
    public static string ContentHash(string title, string body) => Sha256Hex($"{title}\n{body}");

    internal static string Sha256Hex(string value) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
