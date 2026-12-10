using System.Collections.Frozen;
using System.Text.Json.Nodes;
using Overlay.Tenancy;

namespace Overlay.Contracts;

/// <summary>
/// MCP tool definitions from the tenant's merged command schemas. Tool input schemas use the
/// JSON Schema subset the design doc requires all LLM providers to accept: UI keywords (x-*) are
/// stripped and labels survive as title/description; tool names use only [a-z0-9_].
/// </summary>
public static class McpTools
{
    /// <summary>
    /// Keywords allowed in tool input schemas. Anything else is dropped. multipleOf is left out:
    /// double-based validators refuse valid amounts (0.07 / 0.01 is not an integer in binary
    /// floating point); the kernel enforces precision and answers with a typed error.
    /// </summary>
    public static FrozenSet<string> AllowedKeywords { get; } = new[]
    {
        "type", "properties", "required", "additionalProperties", "items", "enum", "title",
        "description", "format", "pattern", "minimum", "maximum", "minLength", "maxLength",
        "default",
    }.ToFrozenSet(StringComparer.Ordinal);

    public static string ToolName(string commandName) =>
        commandName.Replace('.', '_').Replace('-', '_');

    public static JsonObject Tool(Type commandType, TenantOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var command = StaticSchemas.Command(commandType);
        return new JsonObject
        {
            ["name"] = ToolName(command.Name),
            ["title"] = command.Name,
            ["description"] = command.Description,
            ["inputSchema"] = ProviderSubset(overlay.CommandSchema(commandType)),
        };
    }

    /// <summary>The <c>tools/list</c> result for a tenant.</summary>
    public static JsonObject ToolsList(TenantOverlay overlay, IEnumerable<Type> commandTypes) => new()
    {
        ["tools"] = new JsonArray(commandTypes.Select(t => (JsonNode)Tool(t, overlay)).ToArray()),
    };

    /// <summary>A copy of a schema with only <see cref="AllowedKeywords"/>.</summary>
    public static JsonObject ProviderSubset(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var copy = new JsonObject();
        foreach (var (key, value) in schema)
        {
            if (!AllowedKeywords.Contains(key) || value is null) continue;
            copy[key] = key switch
            {
                "properties" => MapProperties(value.AsObject()),
                "items" or "additionalProperties" when value is JsonObject o => ProviderSubset(o),
                _ => value.DeepClone(),
            };
        }
        return copy;
    }

    private static JsonObject MapProperties(JsonObject props)
    {
        var copy = new JsonObject();
        foreach (var (name, s) in props) copy[name] = s is JsonObject o ? ProviderSubset(o) : s?.DeepClone();
        return copy;
    }
}

/// <summary>
/// An OpenAPI 3.1 fragment for the tenant's command endpoints. OpenAPI 3.1 schemas are JSON
/// Schema 2020-12, so the merged schemas go in unchanged (x-* keywords are valid extensions and
/// carry the UI metadata). info.version is the tenant schema version, so clients see changes.
/// </summary>
public static class OpenApi
{
    public static JsonObject Document(TenantOverlay overlay, IEnumerable<Type> commandTypes)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        var paths = new JsonObject();
        var schemas = new JsonObject();
        foreach (var t in commandTypes)
        {
            var command = StaticSchemas.Command(t);
            schemas[t.Name] = overlay.CommandSchema(t);
            paths[$"/commands/{command.Name}"] = new JsonObject
            {
                ["post"] = new JsonObject
                {
                    ["operationId"] = McpTools.ToolName(command.Name),
                    ["summary"] = command.Description,
                    ["parameters"] = new JsonArray(new JsonObject
                    {
                        ["name"] = "simulate",
                        ["in"] = "query",
                        ["required"] = false,
                        ["schema"] = new JsonObject { ["type"] = "boolean" },
                    }),
                    ["requestBody"] = new JsonObject
                    {
                        ["required"] = true,
                        ["content"] = new JsonObject
                        {
                            ["application/json"] = new JsonObject
                            {
                                ["schema"] = new JsonObject { ["$ref"] = $"#/components/schemas/{t.Name}" },
                            },
                        },
                    },
                    ["responses"] = new JsonObject
                    {
                        ["202"] = new JsonObject { ["description"] = "Accepted" },
                        ["422"] = new JsonObject
                        {
                            ["description"] = "Refused",
                            ["content"] = new JsonObject
                            {
                                ["application/json"] = new JsonObject
                                {
                                    ["schema"] = new JsonObject
                                    {
                                        ["type"] = "array",
                                        ["items"] = new JsonObject { ["$ref"] = "#/components/schemas/CommandError" },
                                    },
                                },
                            },
                        },
                    },
                },
            };
        }
        schemas["CommandError"] = StaticSchemas.Generate(typeof(CommandError));

        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = $"New Day ERP commands ({overlay.Tenant})",
                ["version"] = overlay.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
            },
            ["paths"] = paths,
            ["components"] = new JsonObject { ["schemas"] = schemas },
        };
    }
}
