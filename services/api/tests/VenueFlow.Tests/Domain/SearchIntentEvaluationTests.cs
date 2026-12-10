using System.Globalization;
using System.Text.Json;
using VenueFlow.Domain.Search;
using VenueFlow.Infrastructure.Search;

namespace VenueFlow.Tests.Domain;

/// <summary>
/// Scores the configured default reader (the deterministic mock) against 100
/// hand-labelled synthetic sentences in <c>Fixtures/search-intent-eval.json</c>
/// and keeps the results table in <c>docs/ai/search-intent.md</c> equal to the
/// run. A change to the mock (or a new reader) that moves a number must update
/// the page in the same commit. The doc's code and keyword tables are checked
/// against the schema too.
/// </summary>
public sealed class SearchIntentEvaluationTests
{
    private static readonly Lazy<string> Doc = new(() =>
        File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "ai", "search-intent.md")));

    private static readonly Lazy<EvaluationSet> Set = new(() =>
        JsonSerializer.Deserialize<EvaluationSet>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "search-intent-eval.json")),
            JsonSerializerOptions.Web)!);

    [Fact]
    public void The_set_has_100_distinct_well_formed_cases()
    {
        var cases = Set.Value.Cases;

        Assert.Equal(100, cases.Count);
        Assert.Equal(cases.Count, cases.Select(@case => @case.Id).Distinct().Count());
        Assert.Equal(cases.Count, cases.Select(@case => @case.Query).Distinct().Count());
        Assert.All(cases, @case =>
        {
            Assert.InRange(@case.Query.Length, 1, SearchIntentSchema.MaxQueryLength);
            Assert.True(@case.City is null || Set.Value.KnownCities.Contains(@case.City), @case.Id);
            Assert.True(
                @case.Date is null
                || SearchIntentSchema.DateKeywords.Contains(@case.Date)
                || DateOnly.TryParseExact(@case.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _),
                @case.Id);
            Assert.All(@case.Unresolved, code => Assert.True(SearchIntentSchema.UnresolvedCodes.ContainsKey(code), $"{@case.Id}: {code}"));
        });
    }

    [Fact]
    public void Every_mock_answer_passes_the_strict_reader()
    {
        foreach (var @case in Set.Value.Cases)
        {
            var answer = JsonSerializer.Serialize(MockIntentChatClient.Extract(@case.Query, Set.Value.KnownCities), JsonSerializerOptions.Web);

            ModelSearchIntentReader.Read(answer);
        }
    }

    [Fact]
    public void The_recorded_scores_match_a_fresh_run()
    {
        var score = Score();

        Assert.Contains($"Reader `{MockIntentChatClient.ModelId}`, {score.Total} cases.", Doc.Value, StringComparison.Ordinal);
        foreach (var row in score.Rows())
        {
            Assert.Contains(row, Doc.Value, StringComparison.Ordinal);
        }

        Assert.Contains(score.MissedIds(), Doc.Value, StringComparison.Ordinal);
    }

    [Fact]
    public void The_doc_lists_every_unresolved_code_with_its_message_and_every_date_keyword()
    {
        foreach (var (code, message) in SearchIntentSchema.UnresolvedCodes)
        {
            Assert.Contains($"| `{code}` | {message} |", Doc.Value, StringComparison.Ordinal);
        }

        foreach (var keyword in SearchIntentSchema.DateKeywords)
        {
            Assert.Contains($"`{keyword}`", Doc.Value, StringComparison.Ordinal);
        }

        Assert.Contains($"`{SearchIntentSchema.Version}`", Doc.Value, StringComparison.Ordinal);
        Assert.Contains($"`{SearchIntentPrompt.Version}`", Doc.Value, StringComparison.Ordinal);
    }

    private static Scorecard Score()
    {
        var card = new Scorecard();
        foreach (var @case in Set.Value.Cases)
        {
            var answer = MockIntentChatClient.Extract(@case.Query, Set.Value.KnownCities);
            var expected = @case.Unresolved.ToHashSet(StringComparer.Ordinal);
            var actual = (answer.Unresolved ?? []).ToHashSet(StringComparer.Ordinal);

            var city = answer.City == @case.City;
            var guests = answer.Guests == @case.Guests;
            var date = answer.Date == @case.Date;
            var notes = expected.SetEquals(actual);

            card.Total++;
            card.City += city ? 1 : 0;
            card.Guests += guests ? 1 : 0;
            card.Date += date ? 1 : 0;
            card.Notes += notes ? 1 : 0;
            card.TruePositives += actual.Count(expected.Contains);
            card.FalsePositives += actual.Count(code => !expected.Contains(code));
            card.FalseNegatives += expected.Count(code => !actual.Contains(code));
            if (city && guests && date && notes)
            {
                card.AllFields++;
            }
            else
            {
                card.Missed.Add(@case.Id);
            }
        }

        return card;
    }

    private sealed class Scorecard
    {
        public int Total { get; set; }

        public int City { get; set; }

        public int Guests { get; set; }

        public int Date { get; set; }

        public int Notes { get; set; }

        public int AllFields { get; set; }

        public int TruePositives { get; set; }

        public int FalsePositives { get; set; }

        public int FalseNegatives { get; set; }

        public List<string> Missed { get; } = [];

        public IEnumerable<string> Rows()
        {
            yield return Row("City", City);
            yield return Row("Guests", Guests);
            yield return Row("Date", Date);
            yield return Row("Unresolved codes (exact set)", Notes);
            yield return Row("All four fields", AllFields);
            yield return $"| Unresolved codes, precision | {TruePositives} / {TruePositives + FalsePositives} | {Percent(TruePositives, TruePositives + FalsePositives)} |";
            yield return $"| Unresolved codes, recall | {TruePositives} / {TruePositives + FalseNegatives} | {Percent(TruePositives, TruePositives + FalseNegatives)} |";
        }

        public string MissedIds() => "Cases with at least one wrong field: " + string.Join(", ", Missed) + ".";

        private string Row(string field, int correct) => $"| {field} | {correct} / {Total} | {Percent(correct, Total)} |";

        private static string Percent(int part, int whole) =>
            (100m * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + " %";
    }

    private sealed record EvaluationSet(string Description, IReadOnlyList<string> KnownCities, IReadOnlyList<EvaluationCase> Cases);

    private sealed record EvaluationCase(string Id, string Query, string? City, int? Guests, string? Date, IReadOnlyList<string> Unresolved);

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "ai")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository's docs/ai folder.");
    }
}
