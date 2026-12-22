using ModelContextProtocol.Client;

namespace NewDay.Host.Tests;

/// <summary>The options every MCP test client of this project connects with (#394).</summary>
internal static class McpTestOptions
{
    /// <summary>
    /// No separate server/discover probe timeout. The SDK opens a connection with server/discover (protocol revision
    /// 2026-07-28) and by default gives up on it after 5 s, taking the server for one that needs the older initialize
    /// handshake. Our server answers server/discover, but a cold host under a loaded test run can take longer than that,
    /// and the SDK's fallback then connected on the older revision or failed the connection ("Streamable HTTP POST
    /// response completed without a reply to request with ID: 1", or "The MCP-Protocol-Version header value
    /// '2026-07-28' does not match body params.protocolVersion value '2025-11-25'"). Without the probe timeout the client
    /// waits for the answer, within the SDK's initialization timeout (60 s). NewDay.Contracts.Tests' McpTestClientTests
    /// shows it with a host that holds its first answer past the probe.
    /// </summary>
    public static McpClientOptions Client() => new() { DiscoverProbeTimeout = Timeout.InfiniteTimeSpan };
}
