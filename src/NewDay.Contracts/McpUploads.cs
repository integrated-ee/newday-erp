namespace NewDay.Contracts;

/// <summary>
/// The limits of a file sent to an MCP upload tool (spec docs/specs/mcp-parity.md decision 5, approved by Villem on
/// 5 Dec 2026): at most 10 MiB of file, so <c>content</c> (standard base64 with padding) is at most 4·⌈10 485 760/3⌉
/// characters.
/// </summary>
public static class McpUploads
{
    /// <summary>The largest decoded file over MCP, in bytes (10 MiB); a larger one goes through REST.</summary>
    public const long MaxFileBytes = 10_485_760;

    /// <summary>The <c>maxLength</c> of the tools' <c>content</c> argument: 4·⌈<see cref="MaxFileBytes"/>/3⌉.</summary>
    public const int MaxContentLength = 13_981_016;
}
