namespace VenueFlow.Tests.Release;

/// <summary>The rules that decide which contract changes break v1 clients.</summary>
public sealed class OpenApiContractTests
{
    private const string Baseline = """
        {
          "openapi": "3.0.1",
          "servers": [{ "url": "http://localhost/" }],
          "paths": {
            "/api/things/{id}": {
              "get": {
                "operationId": "GetThing",
                "parameters": [
                  { "name": "id", "in": "path", "required": true, "schema": { "type": "string", "format": "uuid" } },
                  { "name": "view", "in": "query", "schema": { "type": "string" } }
                ],
                "responses": {
                  "200": { "description": "OK", "content": { "application/json": { "schema": { "$ref": "#/components/schemas/Thing" } } } },
                  "404": { "description": "Not Found" }
                }
              }
            },
            "/api/things": {
              "post": {
                "operationId": "CreateThing",
                "requestBody": { "required": true, "content": { "application/json": { "schema": { "$ref": "#/components/schemas/CreateThing" } } } },
                "responses": { "201": { "description": "Created" } }
              }
            }
          },
          "components": {
            "schemas": {
              "Thing": {
                "type": "object",
                "required": ["id", "name"],
                "properties": {
                  "id": { "type": "string", "format": "uuid" },
                  "name": { "type": "string" },
                  "note": { "type": "string", "nullable": true }
                }
              },
              "CreateThing": {
                "type": "object",
                "required": ["name"],
                "properties": { "name": { "type": "string" }, "note": { "type": "string", "nullable": true } }
              }
            }
          }
        }
        """;

    [Fact]
    public void Canonical_text_ignores_key_order_and_the_server_address()
    {
        const string reordered = """{ "paths": {}, "servers": [{ "url": "http://elsewhere/" }], "openapi": "3.0.1", "components": { "schemas": {} } }""";
        const string original = """{ "openapi": "3.0.1", "components": { "schemas": {} }, "paths": {} }""";

        Assert.Equal(OpenApiContract.Canonicalize(original), OpenApiContract.Canonicalize(reordered));
        Assert.DoesNotContain("servers", OpenApiContract.Canonicalize(reordered), StringComparison.Ordinal);
        Assert.EndsWith("}\n", OpenApiContract.Canonicalize(original), StringComparison.Ordinal);
    }

    [Fact]
    public void An_identical_document_has_no_differences()
    {
        Assert.True(OpenApiContract.Compare(Baseline, Baseline).IsEmpty);
    }

    [Fact]
    public void New_operations_responses_optional_parameters_schemas_and_properties_are_additions()
    {
        var live = Baseline
            .Replace("\"/api/things\": {", "\"/api/other\": { \"get\": { \"operationId\": \"Other\", \"responses\": { \"200\": { \"description\": \"OK\" } } } },\n\"/api/things\": {", StringComparison.Ordinal)
            .Replace("\"404\": { \"description\": \"Not Found\" }", "\"404\": { \"description\": \"Not Found\" }, \"410\": { \"description\": \"Gone\" }", StringComparison.Ordinal)
            .Replace("{ \"name\": \"view\", \"in\": \"query\", \"schema\": { \"type\": \"string\" } }", "{ \"name\": \"view\", \"in\": \"query\", \"schema\": { \"type\": \"string\" } }, { \"name\": \"lang\", \"in\": \"query\", \"schema\": { \"type\": \"string\" } }", StringComparison.Ordinal)
            .Replace("\"id\": { \"type\": \"string\", \"format\": \"uuid\" },", "\"tags\": { \"type\": \"array\", \"items\": { \"type\": \"string\" } }, \"id\": { \"type\": \"string\", \"format\": \"uuid\" },", StringComparison.Ordinal)
            .Replace("\"CreateThing\": {", "\"Extra\": { \"type\": \"object\" },\n\"CreateThing\": {", StringComparison.Ordinal);

        var diff = OpenApiContract.Compare(Baseline, live);

        Assert.Empty(diff.Breaking);
        Assert.Equal(
            [
                "GET /api/other: operation added",
                "GET /api/things/{id}: optional parameter query:lang added",
                "GET /api/things/{id}: response 410 added",
                "schema Extra: added",
                "schema Thing: property tags added",
            ],
            diff.Additions);
    }

    [Theory]
    [InlineData("\"operationId\": \"CreateThing\",", "\"operationId\": \"CreateThing\", \"parameters\": [{ \"name\": \"Idempotency-Key\", \"in\": \"header\", \"required\": true, \"schema\": { \"type\": \"string\" } }],", "POST /api/things: required parameter header:Idempotency-Key added")]
    [InlineData("\"/api/things/{id}\": {", "\"/api/thing/{id}\": {", "GET /api/things/{id}: operation removed")]
    [InlineData("\"operationId\": \"GetThing\"", "\"operationId\": \"FetchThing\"", "GET /api/things/{id}: operationId GetThing → FetchThing")]
    [InlineData("\"404\": { \"description\": \"Not Found\" }", "\"400\": { \"description\": \"Bad Request\" }", "GET /api/things/{id}: response 404 removed")]
    [InlineData("{ \"name\": \"view\", \"in\": \"query\", \"schema\": { \"type\": \"string\" } }", "{ \"name\": \"view\", \"in\": \"query\", \"required\": true, \"schema\": { \"type\": \"string\" } }", "GET /api/things/{id}: parameter query:view became required")]
    [InlineData("\"format\": \"uuid\" } },", "\"format\": \"int32\" } },", "GET /api/things/{id}: parameter path:id type string(uuid) → string(int32)")]
    [InlineData("\"name\": { \"type\": \"string\" },", "\"name\": { \"type\": \"string\", \"nullable\": true },", "schema Thing: property name type string → string?")]
    [InlineData("\"required\": [\"id\", \"name\"]", "\"required\": [\"id\"]", "schema Thing: property name no longer always present")]
    [InlineData("\"required\": [\"name\"]", "\"required\": [\"name\", \"note\"]", "schema CreateThing: property note became required")]
    [InlineData("\"schema\": { \"$ref\": \"#/components/schemas/Thing\" }", "\"schema\": { \"type\": \"string\" }", "GET /api/things/{id}: response 200 body application/json #/components/schemas/Thing → application/json string")]
    public void Changes_that_could_stop_an_existing_client_are_breaking(string find, string replace, string expected)
    {
        Assert.Contains(find, Baseline, StringComparison.Ordinal);

        var diff = OpenApiContract.Compare(Baseline, Baseline.Replace(find, replace, StringComparison.Ordinal));

        Assert.Contains(expected, diff.Breaking);
    }

    [Fact]
    public void Removing_a_property_or_a_schema_is_breaking()
    {
        var withoutId = Baseline.Replace("\"id\": { \"type\": \"string\", \"format\": \"uuid\" },", string.Empty, StringComparison.Ordinal);
        Assert.Contains("schema Thing: property id removed", OpenApiContract.Compare(Baseline, withoutId).Breaking);

        var renamed = Baseline.Replace("\"CreateThing\": {", "\"NewThing\": {", StringComparison.Ordinal);
        var diff = OpenApiContract.Compare(Baseline, renamed);
        Assert.Contains("schema CreateThing: removed", diff.Breaking);
        Assert.Contains("schema NewThing: added", diff.Additions);
    }
}
