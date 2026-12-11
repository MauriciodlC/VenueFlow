using VenueFlow.Domain;
using VenueFlow.Domain.Policies;

namespace VenueFlow.Tests.Domain;

public sealed class VenuePolicyTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 11, 10, 0, 0, TimeSpan.Zero);
    private static readonly Guid Author = Guid.NewGuid();

    [Fact]
    public void Publishing_creates_numbered_immutable_versions_with_hashed_passages()
    {
        var policy = VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), PolicyKinds.HouseRules, Now);

        var first = policy.Publish(0, " House rules ", "## Noise\nQuiet after 20:00.\r\n", Author, Now, Guid.NewGuid)!;
        var second = policy.Publish(1, "House rules", "## Noise\nQuiet after 21:00.", Author, Now.AddDays(1), Guid.NewGuid)!;

        Assert.Equal((1, "House rules", "## Noise\nQuiet after 20:00."), (first.Version, first.Title, first.Body));
        Assert.Equal(2, second.Version);
        Assert.Equal(2, policy.CurrentVersion);
        Assert.Equal(second.ContentSha256, policy.CurrentContentSha256);
        Assert.Equal(PolicyChunker.Version, first.ChunkerVersion);
        var chunk = Assert.Single(first.Chunks);
        Assert.Equal(("Noise", "Quiet after 20:00.", first.VenueId), (chunk.Heading, chunk.Text, chunk.VenueId));
        Assert.Matches("^[0-9a-f]{64}$", chunk.TextSha256);
    }

    [Fact]
    public void Identical_text_is_not_a_new_version()
    {
        var policy = VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), PolicyKinds.Safety, Now);
        policy.Publish(0, "Safety", "Exits are marked.", Author, Now, Guid.NewGuid);

        Assert.Null(policy.Publish(1, "Safety ", "Exits are marked.\n\n", Author, Now.AddHours(1), Guid.NewGuid));
        Assert.Equal(1, policy.CurrentVersion);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void A_save_on_another_version_is_stale(int baseVersion)
    {
        var policy = VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), PolicyKinds.Safety, Now);
        policy.Publish(0, "Safety", "Exits are marked.", Author, Now, Guid.NewGuid);

        var error = Assert.Throws<DomainException>(() => policy.Publish(baseVersion, "Safety", "Changed.", Author, Now, Guid.NewGuid));

        Assert.Equal("stale_version", error.Code);
        Assert.Equal(1, policy.CurrentVersion);
    }

    [Theory]
    [InlineData("", "Body", "title_required")]
    [InlineData("Title", "  \n ", "body_required")]
    [InlineData("Title", "# Only a heading", "body_required")]
    public void Invalid_text_changes_nothing(string title, string body, string code)
    {
        var policy = VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), PolicyKinds.Safety, Now);

        var error = Assert.Throws<DomainException>(() => policy.Publish(0, title, body, Author, Now, Guid.NewGuid));

        Assert.Equal(code, error.Code);
        Assert.Equal(0, policy.CurrentVersion);
    }

    [Fact]
    public void Unknown_kinds_and_oversized_bodies_are_refused()
    {
        Assert.Equal("policy_kind_invalid", Assert.Throws<DomainException>(() => VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), "pricing", Now)).Code);
        var policy = VenuePolicy.Create(Guid.NewGuid(), Guid.NewGuid(), PolicyKinds.Safety, Now);
        Assert.Equal(
            "body_too_long",
            Assert.Throws<DomainException>(() => policy.Publish(0, "Safety", new string('a', VenuePolicyVersion.BodyMaxLength + 1), Author, Now, Guid.NewGuid)).Code);
    }
}
