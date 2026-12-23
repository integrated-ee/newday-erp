using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The JSON settings of every public surface (REST, MCP, UI metadata). They are the kernel's
/// <see cref="KernelJson.InputOptions"/>, strict where a caller's input enters: numbers must be JSON
/// numbers (<c>"100"</c> is refused), member names match exactly, duplicate members are refused, enums must be names. The JSON
/// Schemas are exported from these same options and commands are read with them, so what the schema
/// says and what the reader accepts cannot drift apart.
/// </summary>
public static class ContractJson
{
    /// <summary>The options; read-only.</summary>
    public static JsonSerializerOptions Options => KernelJson.InputOptions;
}
