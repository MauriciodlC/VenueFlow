using VenueFlow.Domain;
using VenueFlow.Domain.Policies;

namespace VenueFlow.Tests.Domain;

public sealed class PolicyCitationsTests
{
    private static readonly Dictionary<int, string> Sources = new()
    {
        [1] = "Cancel 7 days or more before the start and the booking is refunded in full.",
        [2] = "Cancel at least 48 hours before the start and half of the total is refunded.",
    };

    [Theory]
    [InlineData("You get a full refund if you cancel 7 days ahead [1].")]
    [InlineData("You get a full refund if you cancel 7 days ahead [1]. Half is refunded from 48 hours [2].")]
    [InlineData("Full refund 7 days ahead [1] and half from 48 hours [2].")]
    [InlineData("Refunds depend on notice [1][2].")]
    [InlineData("Refunds depend on notice [1] [2].")]
    [InlineData("Refunds need 7 days, i.e. a week of notice [1].")]
    public void Cited_answers_pass(string answer)
    {
        var check = PolicyCitations.Check(answer, Sources);

        Assert.True(check.Valid, check.Problem);
        Assert.NotEmpty(check.CitedSourceIds);
    }

    [Theory]
    [InlineData("", "empty_answer")]
    [InlineData("You get a full refund.", "uncited_sentence")]
    [InlineData("Full refund 7 days ahead [1]. Pets are welcome.", "uncited_sentence")]
    [InlineData("Full refund [3].", "unknown_source")]
    [InlineData("Full refund [source 1].", "malformed_citation")]
    [InlineData("Full refund [^1].", "malformed_citation")]
    [InlineData("Full refund 14 days ahead [1].", "unsupported_number")]
    [InlineData("Half is refunded from 48 hours [1].", "unsupported_number")]
    [InlineData("See https://example.test/refunds [1].", "markup_or_link")]
    [InlineData("<b>Full refund</b> [1].", "markup_or_link")]
    public void Unsupported_answers_are_refused(string answer, string problem)
    {
        var check = PolicyCitations.Check(answer, Sources);

        Assert.False(check.Valid);
        Assert.Equal(problem, check.Problem);
    }

    [Fact]
    public void Long_answers_and_too_many_sentences_are_refused()
    {
        Assert.Equal("answer_too_long", PolicyCitations.Check(new string('a', PolicyAnswerSchema.MaxAnswerLength + 1) + " [1].", Sources).Problem);
        var many = string.Join(" ", Enumerable.Repeat("Refunds need notice [1].", PolicyAnswerSchema.MaxSentences + 1));
        Assert.Equal("too_many_sentences", PolicyCitations.Check(many, Sources).Problem);
    }

    [Theory]
    [InlineData("""{"answer":"Yes [1].","noAnswer":false}""", "Yes [1].", false)]
    [InlineData("""{"noAnswer":true,"answer":""}""", "", true)]
    public void The_reader_takes_exactly_answer_and_noAnswer(string json, string answer, bool noAnswer)
    {
        Assert.Equal(new ModelPolicyAnswer(answer, noAnswer), ModelPolicyAnswerReader.Read(json));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"answer":"Yes [1]."}""")]
    [InlineData("""{"answer":"Yes [1].","noAnswer":"false"}""")]
    [InlineData("""{"answer":"Yes [1].","noAnswer":false,"refundPercent":100}""")]
    [InlineData("""{"answer":"Yes [1].","noAnswer":false,"answer":"Free [2]."}""")]
    public void The_reader_refuses_other_shapes(string json)
    {
        var error = Assert.Throws<DomainException>(() => ModelPolicyAnswerReader.Read(json));
        Assert.Equal("model_output_invalid", error.Code);
    }
}
