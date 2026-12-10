using System.Text.Json;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The JSON settings of every public surface (REST, MCP, UI metadata). They are the kernel's
/// <see cref="KernelJson.Options"/> made strict where a caller's input enters: numbers must be JSON
/// numbers (<c>"100"</c> is refused), member names match exactly, duplicate members are refused, enums must be names. The JSON
/// Schemas are exported from these same options and commands are read with them, so what the schema
/// says and what the reader accepts cannot drift apart.
/// </summary>
public static class ContractJson
{
    /// <summary>The options; read-only.</summary>
    public static JsonSerializerOptions Options { get; } = Create();

    private static JsonSerializerOptions Create()
    {
        var options = new JsonSerializerOptions(KernelJson.Options)
        {
            NumberHandling = JsonNumberHandling.Strict,
            AllowDuplicateProperties = false,

            // The web defaults match member names case-insensitively; a schema names them exactly.
            PropertyNameCaseInsensitive = false,
        };

        // Earlier converters win: enums are kebab-case names only, never their integer values.
        options.Converters.Insert(0, new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
