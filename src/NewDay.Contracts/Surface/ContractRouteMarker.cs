namespace NewDay.Contracts;

/// <summary>
/// Endpoint metadata on every route <c>MapContract</c> mapped (spec <c>docs/specs/generated-module-routes.md</c> GR29,
/// GR30): such a route checks its declared route operation (or command, spec mcp-parity decision 8) before its handler
/// runs. A route that carries a declared contract with an operation but not this marker was mapped by hand and checks
/// nothing, so the MCP surface does not serve it as a tool and the drift check reports it.
/// </summary>
public sealed class ContractRouteMarker
{
    private ContractRouteMarker()
    {
    }

    /// <summary>The marker.</summary>
    public static ContractRouteMarker Instance { get; } = new();

    /// <summary>
    /// The key under which a caller that already checked the route operation for this request leaves that operation in
    /// <c>HttpContext.Items</c> (an MCP tool call checks before it reads the arguments), so the route checks it once.
    /// </summary>
    internal static readonly object CheckedOperationKey = new();

    /// <summary>
    /// The key under which a caller that already checked the route's command for this request (spec mcp-parity decision
    /// 8) leaves that command in <c>HttpContext.Items</c>, so the route checks it once.
    /// </summary>
    internal static readonly object CheckedCommandKey = new();
}
