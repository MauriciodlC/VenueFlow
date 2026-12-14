using System.Text.Json;
using System.Text.Json.Nodes;

namespace VenueFlow.Tests.Release;

/// <summary>What changed between the frozen contract and the document the API serves now.</summary>
internal sealed record ContractDiff(IReadOnlyList<string> Breaking, IReadOnlyList<string> Additions)
{
    public bool IsEmpty => Breaking.Count == 0 && Additions.Count == 0;
}

/// <summary>
/// Reads and compares OpenAPI documents for the v1 contract freeze
/// (<c>docs/release/api-freeze.md</c>). The rules are deliberately
/// conservative: anything that could stop an existing client from working is
/// breaking, whether the schema is used for requests or responses.
/// </summary>
internal static class OpenApiContract
{
    private static readonly string[] Methods = ["get", "put", "post", "delete", "patch", "head", "options"];

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    /// <summary>
    /// Stable text form: object keys sorted, two-space indentation, a final
    /// newline, and <c>servers</c> dropped (it is the test host's address).
    /// </summary>
    public static string Canonicalize(string json)
    {
        var node = JsonNode.Parse(json) ?? throw new InvalidOperationException("Empty OpenAPI document.");
        if (node is JsonObject root)
        {
            root.Remove("servers");
        }

        return Sorted(node)!.ToJsonString(Indented).Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";
    }

    public static ContractDiff Compare(string frozenJson, string liveJson)
    {
        var frozen = JsonNode.Parse(frozenJson)!.AsObject();
        var live = JsonNode.Parse(liveJson)!.AsObject();
        var breaking = new List<string>();
        var additions = new List<string>();

        CompareOperations(Object(frozen, "paths"), Object(live, "paths"), breaking, additions);
        CompareSchemas(
            Object(Object(frozen, "components"), "schemas"),
            Object(Object(live, "components"), "schemas"),
            breaking,
            additions);

        breaking.Sort(StringComparer.Ordinal);
        additions.Sort(StringComparer.Ordinal);
        return new ContractDiff(breaking, additions);
    }

    private static void CompareOperations(JsonObject frozen, JsonObject live, List<string> breaking, List<string> additions)
    {
        foreach (var (path, frozenItem) in frozen)
        {
            var liveItem = live[path] as JsonObject;
            foreach (var method in Methods)
            {
                if (frozenItem?[method] is not JsonObject frozenOperation)
                {
                    continue;
                }

                var name = $"{method.ToUpperInvariant()} {path}";
                if (liveItem?[method] is not JsonObject liveOperation)
                {
                    breaking.Add($"{name}: operation removed");
                    continue;
                }

                CompareOperation(name, frozenOperation, liveOperation, breaking, additions);
            }
        }

        foreach (var (path, liveItem) in live)
        {
            foreach (var method in Methods)
            {
                if (liveItem?[method] is JsonObject && (frozen[path] as JsonObject)?[method] is null)
                {
                    additions.Add($"{method.ToUpperInvariant()} {path}: operation added");
                }
            }
        }
    }

    private static void CompareOperation(string name, JsonObject frozen, JsonObject live, List<string> breaking, List<string> additions)
    {
        if (Text(frozen["operationId"]) != Text(live["operationId"]))
        {
            breaking.Add($"{name}: operationId {Text(frozen["operationId"])} → {Text(live["operationId"])}");
        }

        var frozenParameters = Parameters(frozen);
        var liveParameters = Parameters(live);
        foreach (var (key, parameter) in frozenParameters)
        {
            if (!liveParameters.TryGetValue(key, out var current))
            {
                breaking.Add($"{name}: parameter {key} removed");
            }
            else if (Shape(parameter["schema"]) != Shape(current["schema"]))
            {
                breaking.Add($"{name}: parameter {key} type {Shape(parameter["schema"])} → {Shape(current["schema"])}");
            }
            else if (!IsTrue(parameter["required"]) && IsTrue(current["required"]))
            {
                breaking.Add($"{name}: parameter {key} became required");
            }
        }

        foreach (var (key, parameter) in liveParameters)
        {
            if (frozenParameters.ContainsKey(key))
            {
                continue;
            }

            if (IsTrue(parameter["required"]))
            {
                breaking.Add($"{name}: required parameter {key} added");
            }
            else
            {
                additions.Add($"{name}: optional parameter {key} added");
            }
        }

        var frozenBody = Text(frozen["requestBody"]?["content"]?["application/json"]?["schema"]);
        var liveBody = Text(live["requestBody"]?["content"]?["application/json"]?["schema"]);
        if (frozenBody != liveBody)
        {
            breaking.Add($"{name}: request body {frozenBody ?? "none"} → {liveBody ?? "none"}");
        }
        else if (!IsTrue(frozen["requestBody"]?["required"]) && IsTrue(live["requestBody"]?["required"]))
        {
            breaking.Add($"{name}: request body became required");
        }

        var frozenResponses = Object(frozen, "responses");
        var liveResponses = Object(live, "responses");
        foreach (var (status, response) in frozenResponses)
        {
            if (liveResponses[status] is not JsonObject current)
            {
                breaking.Add($"{name}: response {status} removed");
                continue;
            }

            var before = ResponseSchemas(response);
            var after = ResponseSchemas(current);
            if (before != after)
            {
                breaking.Add($"{name}: response {status} body {before} → {after}");
            }
        }

        foreach (var (status, _) in liveResponses)
        {
            if (!frozenResponses.ContainsKey(status))
            {
                additions.Add($"{name}: response {status} added");
            }
        }
    }

    private static void CompareSchemas(JsonObject frozen, JsonObject live, List<string> breaking, List<string> additions)
    {
        foreach (var (name, frozenSchema) in frozen)
        {
            if (live[name] is not JsonObject liveSchema)
            {
                breaking.Add($"schema {name}: removed");
                continue;
            }

            if (Shape(frozenSchema) != Shape(liveSchema))
            {
                breaking.Add($"schema {name}: type {Shape(frozenSchema)} → {Shape(liveSchema)}");
            }

            if (Text(frozenSchema?["enum"]) != Text(liveSchema["enum"]))
            {
                breaking.Add($"schema {name}: allowed values changed");
            }

            var frozenProperties = Object(frozenSchema!.AsObject(), "properties");
            var liveProperties = Object(liveSchema, "properties");
            foreach (var (property, value) in frozenProperties)
            {
                if (liveProperties[property] is not JsonNode current)
                {
                    breaking.Add($"schema {name}: property {property} removed");
                }
                else if (Shape(value) != Shape(current))
                {
                    breaking.Add($"schema {name}: property {property} type {Shape(value)} → {Shape(current)}");
                }
            }

            foreach (var (property, _) in liveProperties)
            {
                if (!frozenProperties.ContainsKey(property))
                {
                    additions.Add($"schema {name}: property {property} added");
                }
            }

            var frozenRequired = Names(frozenSchema["required"]);
            foreach (var property in Names(liveSchema["required"]).Except(frozenRequired, StringComparer.Ordinal))
            {
                breaking.Add($"schema {name}: property {property} became required");
            }

            foreach (var property in frozenRequired.Except(Names(liveSchema["required"]), StringComparer.Ordinal))
            {
                breaking.Add($"schema {name}: property {property} no longer always present");
            }
        }

        foreach (var (name, _) in live)
        {
            if (!frozen.ContainsKey(name))
            {
                additions.Add($"schema {name}: added");
            }
        }
    }

    /// <summary>Type, format, nullability, reference and item type: what a client parses.</summary>
    private static string Shape(JsonNode? schema)
    {
        if (schema is not JsonObject value)
        {
            return "none";
        }

        if (Text(value["$ref"]) is { } reference)
        {
            return reference;
        }

        var shape = $"{Text(value["type"]) ?? "any"}";
        if (Text(value["format"]) is { } format)
        {
            shape += $"({format})";
        }

        if (value["items"] is not null)
        {
            shape += $"[{Shape(value["items"])}]";
        }

        if (value["additionalProperties"] is JsonObject map)
        {
            shape += $"{{{Shape(map)}}}";
        }

        return IsTrue(value["nullable"]) ? shape + "?" : shape;
    }

    private static Dictionary<string, JsonObject> Parameters(JsonObject operation) =>
        (operation["parameters"] as JsonArray ?? [])
            .OfType<JsonObject>()
            .ToDictionary(parameter => $"{Text(parameter["in"])}:{Text(parameter["name"])}", StringComparer.Ordinal);

    private static string ResponseSchemas(JsonNode? response)
    {
        var content = response?["content"] as JsonObject;
        if (content is null || content.Count == 0)
        {
            return "empty";
        }

        return string.Join(", ", content
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key} {Shape(pair.Value?["schema"])}"));
    }

    private static string[] Names(JsonNode? array) =>
        (array as JsonArray ?? []).Select(item => item?.GetValue<string>() ?? string.Empty).ToArray();

    private static JsonObject Object(JsonObject? parent, string name) => parent?[name] as JsonObject ?? [];

    private static bool IsTrue(JsonNode? node) => node is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;

    private static string? Text(JsonNode? node) => node switch
    {
        null => null,
        JsonValue value when value.TryGetValue<string>(out var text) => text,
        _ => node.ToJsonString(),
    };

    private static JsonNode? Sorted(JsonNode? node) => node switch
    {
        JsonObject value => new JsonObject(value
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => KeyValuePair.Create(pair.Key, Sorted(pair.Value)))),
        JsonArray value => new JsonArray(value.Select(Sorted).ToArray()),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };
}
