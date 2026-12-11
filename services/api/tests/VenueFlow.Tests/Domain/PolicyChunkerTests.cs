using VenueFlow.Domain;
using VenueFlow.Domain.Policies;

namespace VenueFlow.Tests.Domain;

public sealed class PolicyChunkerTests
{
    [Fact]
    public void Normalize_unifies_line_ends_trailing_spaces_and_blank_runs()
    {
        var body = "  # Title  \r\n\r\n\r\n\r\nFirst line   \rSecond line\n\n\n";

        Assert.Equal("# Title\n\nFirst line\nSecond line", PolicyChunker.Normalize(body));
    }

    [Fact]
    public void Headings_start_passages_and_are_carried_but_not_included()
    {
        var body = PolicyChunker.Normalize("Intro paragraph.\n\n## Refunds\nFull refund 7 days ahead.\n\nHalf refund 48 hours ahead.\n\n### Pets\nAssistance dogs only.");

        var chunks = PolicyChunker.Chunk(body);

        Assert.Collection(
            chunks,
            chunk => Assert.Equal((null, "Intro paragraph."), (chunk.Heading, chunk.Text)),
            chunk => Assert.Equal(("Refunds", "Full refund 7 days ahead.\n\nHalf refund 48 hours ahead."), (chunk.Heading, chunk.Text)),
            chunk => Assert.Equal(("Pets", "Assistance dogs only."), (chunk.Heading, chunk.Text)));
        Assert.Equal([0, 1, 2], chunks.Select(chunk => chunk.Ordinal));
    }

    [Fact]
    public void Every_passage_is_an_exact_slice_of_the_body()
    {
        var paragraphs = Enumerable.Range(1, 12).Select(index => $"Rule {index}: " + string.Join(' ', Enumerable.Repeat("words", 20)) + ".");
        var body = PolicyChunker.Normalize("# Rules\n" + string.Join("\n\n", paragraphs));

        var chunks = PolicyChunker.Chunk(body);

        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk =>
        {
            Assert.Equal(chunk.Text, body.Substring(chunk.Start, chunk.Text.Length));
            Assert.InRange(chunk.Text.Length, 1, PolicyChunker.MaxChunkLength);
        });
    }

    [Fact]
    public void Long_paragraphs_are_cut_at_sentence_ends_then_spaces()
    {
        var sentence = "Guests keep the studio tidy and return the benches to the wall afterwards. ";
        var body = PolicyChunker.Normalize(string.Concat(Enumerable.Repeat(sentence, 25)));

        var chunks = PolicyChunker.Chunk(body);

        Assert.True(chunks.Count >= 3);
        Assert.All(chunks.SkipLast(1), chunk => Assert.EndsWith(".", chunk.Text, StringComparison.Ordinal));
        Assert.Equal(body.Replace(" ", string.Empty, StringComparison.Ordinal), string.Concat(chunks.Select(chunk => chunk.Text)).Replace(" ", string.Empty, StringComparison.Ordinal));
    }

    [Fact]
    public void A_hard_cut_never_splits_a_surrogate_pair()
    {
        var body = new string('a', PolicyChunker.MaxChunkLength - 1) + "😀" + new string('b', 50);

        var chunks = PolicyChunker.Chunk(body);

        Assert.All(chunks, chunk => Assert.False(char.IsHighSurrogate(chunk.Text[^1])));
        Assert.Equal(body, string.Concat(chunks.Select(chunk => chunk.Text)));
    }

    [Fact]
    public void A_body_with_only_headings_is_refused()
    {
        var error = Assert.Throws<DomainException>(() => PolicyChunker.Chunk("# One\n## Two"));
        Assert.Equal("body_required", error.Code);
    }

    [Fact]
    public void Terms_fold_accents_case_plurals_and_drop_function_words()
    {
        Assert.Equal(["cancel", "refund", "48", "hour", "policy"], PolicyTerms.Of("Can I CANCEL? Refunds, 48 hours — the policies of the venue"));
        Assert.Equal(["mascota", "permitida"], PolicyTerms.Of("¿Mascotas permitidas en el lugar?"));
    }
}
