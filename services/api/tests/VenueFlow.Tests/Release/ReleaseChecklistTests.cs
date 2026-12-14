using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace VenueFlow.Tests.Release;

/// <summary>One row of <c>docs/release/acceptance-checklist.md</c>.</summary>
internal sealed record ChecklistRow(string Id, string Requirement, string Status, IReadOnlyList<string> Evidence, string Gap);

/// <summary>
/// Keeps the release checklist honest: evidence must exist, named tests must be
/// in the files they point to, and nothing is marked done without proof or
/// left open without a stated gap.
/// </summary>
public sealed partial class ReleaseChecklistTests
{
    private static readonly string[] Statuses = ["Met", "Partial", "Not yet"];

    [Fact]
    public void Every_row_has_a_known_status_and_a_unique_id()
    {
        var rows = Rows();

        Assert.NotEmpty(rows);
        Assert.All(rows, row => Assert.Contains(row.Status, Statuses));
        Assert.Equal(rows.Count, rows.Select(row => row.Id).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public void Met_rows_have_evidence_and_open_rows_say_what_is_missing()
    {
        foreach (var row in Rows())
        {
            if (row.Status == "Met")
            {
                Assert.True(row.Evidence.Count > 0, $"{row.Id} is Met without evidence");
                Assert.True(row.Gap == "—", $"{row.Id} is Met but still lists a gap");
            }
            else
            {
                Assert.True(row.Gap.Length > 10 && row.Gap != "—", $"{row.Id} is {row.Status} without a gap");
            }
        }
    }

    [Fact]
    public void Every_evidence_path_exists_and_named_tests_are_in_their_files()
    {
        var problems = new List<string>();
        foreach (var row in Rows())
        {
            foreach (var evidence in row.Evidence)
            {
                var parts = evidence.Split('#', 2);
                var path = RepositoryFiles.PathOf(parts[0].Split('/'));
                if (!File.Exists(path) && !Directory.Exists(path))
                {
                    problems.Add($"{row.Id}: {parts[0]} does not exist");
                }
                else if (parts.Length == 2 && !Regex.IsMatch(File.ReadAllText(path), $@"\b{Regex.Escape(parts[1])}\s*\("))
                {
                    problems.Add($"{row.Id}: {parts[1]} is not in {parts[0]}");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join('\n', problems));
    }

    [Fact]
    public void Api_web_changelog_and_checklist_agree_on_the_release_version()
    {
        var project = XDocument.Load(RepositoryFiles.PathOf("services", "api", "src", "VenueFlow.Api", "VenueFlow.Api.csproj"));
        var version = project.Descendants("Version").Single().Value;
        var web = System.Text.Json.JsonDocument.Parse(RepositoryFiles.Read("apps", "web", "package.json"));

        Assert.Equal(version, web.RootElement.GetProperty("version").GetString());
        Assert.Contains($"## [{version}] - ", RepositoryFiles.Read("CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains($"Release: `{version}`", RepositoryFiles.Read("docs", "release", "acceptance-checklist.md"), StringComparison.Ordinal);
    }

    internal static IReadOnlyList<ChecklistRow> Rows()
    {
        var text = RepositoryFiles.Read("docs", "release", "acceptance-checklist.md");
        var start = text.IndexOf("<!-- checklist:start -->", StringComparison.Ordinal);
        var end = text.IndexOf("<!-- checklist:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "checklist markers missing");

        return text[start..end]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('|') && !line.StartsWith("| Id", StringComparison.Ordinal) && !line.StartsWith("|---", StringComparison.Ordinal))
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim()).ToArray())
            .Select(cells => new ChecklistRow(
                cells[0],
                cells[1],
                cells[2],
                BacktickedPath().Matches(cells[3]).Select(match => match.Groups[1].Value).ToList(),
                cells[4]))
            .ToList();
    }

    [GeneratedRegex("`([^`]+)`")]
    private static partial Regex BacktickedPath();
}
