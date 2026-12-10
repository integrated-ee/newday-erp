using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Contracts;

/// <summary>
/// The generated contract files, as checked in under <c>contracts/</c> for the shipped distribution.
/// A test regenerates them on every build and fails when the checked-in files differ, so a contract
/// cannot change without the change showing up in review (scenario M1).
/// </summary>
public static class ContractFiles
{
    /// <summary>The OpenAPI 3.1 document.</summary>
    public const string OpenApi = "openapi.json";

    /// <summary>The MCP tool list.</summary>
    public const string McpTools = "mcp-tools.json";

    /// <summary>The UI metadata.</summary>
    public const string UiMetadata = "ui-metadata.json";

    private static readonly JsonSerializerOptions Indented = new()
    {
        WriteIndented = true,
        IndentSize = 2,
        NewLine = "\n",

        // The files are read by people and diffed in review: keep letters such as 'õ' as they are.
        // They are never embedded in HTML.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    /// <summary>File name → content: indented JSON, <c>\n</c> line endings, one trailing newline. Deterministic.</summary>
    /// <param name="contracts">The contracts.</param>
    public static IReadOnlyDictionary<string, string> Render(ContractSet contracts)
    {
        ArgumentNullException.ThrowIfNull(contracts);
        return new SortedDictionary<string, string>(StringComparer.Ordinal)
        {
            [OpenApi] = Text(contracts.ToOpenApi()),
            [McpTools] = Text(contracts.ToMcpTools()),
            [UiMetadata] = Text(contracts.ToUiMetadata()),
        };
    }

    private static string Text(JsonObject json) => json.ToJsonString(Indented) + "\n";
}
