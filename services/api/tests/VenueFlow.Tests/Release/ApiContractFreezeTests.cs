using System.Net.Http.Json;
using System.Text.Json.Nodes;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Release;

/// <summary>
/// The v1 HTTP contract is frozen in <c>docs/release/openapi-v1.json</c>.
/// The document the API serves must equal it byte for byte (after sorting
/// keys). A failure lists what would break existing clients separately from
/// additions; additions are accepted by regenerating the snapshot with
/// <c>VENUEFLOW_UPDATE_API_SNAPSHOT=1</c> and noting them in CHANGELOG.md.
/// Breaking changes are refused even then — they belong to a v2 contract.
/// </summary>
public sealed class ApiContractFreezeTests : IClassFixture<ApiFactory>
{
    private const string UpdateVariable = "VENUEFLOW_UPDATE_API_SNAPSHOT";

    private readonly ApiFactory factory;

    public ApiContractFreezeTests(ApiFactory factory) => this.factory = factory;

    [Fact]
    public async Task The_served_openapi_document_equals_the_frozen_v1_contract()
    {
        var live = await ServedDocument();
        var snapshotPath = RepositoryFiles.PathOf("docs", "release", "openapi-v1.json");
        var frozen = File.Exists(snapshotPath) ? RepositoryFiles.Read("docs", "release", "openapi-v1.json") : "{}";

        if (string.Equals(frozen, live, StringComparison.Ordinal))
        {
            return;
        }

        var diff = OpenApiContract.Compare(frozen, live);
        if (diff.Breaking.Count == 0 && Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            await File.WriteAllTextAsync(snapshotPath, live);
            return;
        }

        var lines = new List<string> { "The API no longer matches docs/release/openapi-v1.json." };
        if (diff.Breaking.Count > 0)
        {
            lines.Add("Breaking for v1 clients (not allowed while v1 is frozen):");
            lines.AddRange(diff.Breaking.Select(item => "  - " + item));
        }

        if (diff.Additions.Count > 0)
        {
            lines.Add($"Additions (rerun with {UpdateVariable}=1 and list them in CHANGELOG.md):");
            lines.AddRange(diff.Additions.Select(item => "  + " + item));
        }

        if (diff.IsEmpty)
        {
            lines.Add($"Only wording or ordering changed (summaries, descriptions, tags); rerun with {UpdateVariable}=1.");
        }

        Assert.Fail(string.Join('\n', lines));
    }

    [Fact]
    public void The_frozen_contract_describes_every_route_the_authorization_matrix_lists()
    {
        var frozen = JsonNode.Parse(RepositoryFiles.Read("docs", "release", "openapi-v1.json"))!;
        var documented = frozen["paths"]!.AsObject()
            .SelectMany(path => path.Value!.AsObject().Select(operation => $"{operation.Key.ToUpperInvariant()} {path.Key}"))
            .ToHashSet(StringComparer.Ordinal);

        var missing = AuthorizationMatrixDoc.Rows()
            .Where(row => row.Route.StartsWith("/api/", StringComparison.Ordinal))
            .Select(row => $"{row.Method} {row.Route}")
            .Where(route => !documented.Contains(route))
            .ToList();

        Assert.True(missing.Count == 0, "Routes missing from the frozen contract: " + string.Join(", ", missing));
    }

    [Fact]
    public async Task The_service_reports_the_contract_and_release_it_was_built_as()
    {
        using var client = factory.CreateClient();
        var info = await client.GetFromJsonAsync<ServiceInfo>("/api/info");

        Assert.NotNull(info);
        Assert.Equal("v1", info.ApiContract);
        Assert.Contains($"## [{info.Version}]", RepositoryFiles.Read("CHANGELOG.md"), StringComparison.Ordinal);
        Assert.Contains($"Release: `{info.Version}`", RepositoryFiles.Read("docs", "release", "acceptance-checklist.md"), StringComparison.Ordinal);
    }

    private async Task<string> ServedDocument()
    {
        using var client = factory.CreateClient();
        var text = await client.GetStringAsync(new Uri("/openapi/v1.json", UriKind.Relative));
        return OpenApiContract.Canonicalize(text);
    }
}
