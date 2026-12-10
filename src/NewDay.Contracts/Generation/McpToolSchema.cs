using System.Collections.Frozen;
using System.Text.Json.Nodes;

namespace NewDay.Contracts;

/// <summary>
/// Rules for MCP tool definitions that every LLM provider accepts: tool names of <c>[a-z0-9_]</c>
/// (Anthropic and OpenAI refuse dots) and input schemas reduced to a keyword list all of them accept.
/// The full contract (OpenAPI, UI metadata) keeps every keyword; only tool schemas are reduced.
/// </summary>
public static class McpToolSchema
{
    /// <summary>The tool that simulates a plan of commands without writing anything.</summary>
    public const string SimulateTool = "simulate";

    /// <summary>The tool that explains a number: where it came from, by which commands and principals.</summary>
    public const string ExplainTool = "explain";

    /// <summary>The tool that executes a plan of commands atomically, as <c>POST /plans</c> (spec mcp-parity decision 7).</summary>
    public const string ExecutePlanTool = "execute_plan";

    /// <summary>The longest tool name providers accept.</summary>
    public const int MaxToolNameLength = 64;

    /// <summary>
    /// Keywords kept in tool input schemas. <c>multipleOf</c> is left out on purpose: in binary floating
    /// point 0.07 / 0.01 is not an integer, so such validators refuse valid amounts; the kernel enforces
    /// precision itself and answers with a typed error. <c>x-*</c> UI keywords are dropped; labels and
    /// hints survive as <c>title</c> and <c>description</c>.
    /// </summary>
    public static IReadOnlySet<string> AllowedKeywords { get; } = new[]
    {
        "type", "properties", "required", "additionalProperties", "items", "enum", "title",
        "description", "format", "pattern", "minimum", "maximum", "minLength", "maxLength", "maxItems", "default",
    }.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The tool name of a contract: <c>toy.open-account</c> → <c>toy_open_account</c>.</summary>
    /// <param name="contractName">The contract name.</param>
    public static string ToolName(string contractName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contractName);
        return contractName.Replace('.', '_').Replace('-', '_');
    }

    /// <summary>A copy of <paramref name="schema"/> with only <see cref="AllowedKeywords"/>, at every level.</summary>
    /// <param name="schema">A JSON Schema.</param>
    public static JsonObject ProviderSafe(JsonObject schema)
    {
        ArgumentNullException.ThrowIfNull(schema);
        var copy = new JsonObject();
        foreach (var (key, value) in schema)
        {
            if (!AllowedKeywords.Contains(key) || value is null)
            {
                continue;
            }

            copy[key] = key switch
            {
                "properties" when value is JsonObject properties => Properties(properties),
                "items" or "additionalProperties" when value is JsonObject nested => ProviderSafe(nested),
                _ => value.DeepClone(),
            };
        }

        return copy;
    }

    private static JsonObject Properties(JsonObject properties)
    {
        var copy = new JsonObject();
        foreach (var (name, schema) in properties)
        {
            copy[name] = schema is JsonObject o ? ProviderSafe(o) : schema?.DeepClone();
        }

        return copy;
    }
}
