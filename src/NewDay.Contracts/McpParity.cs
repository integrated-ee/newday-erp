using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>Where an <see cref="McpParityEntry"/>'s route is mapped (spec docs/specs/mcp-parity.md decision 1).</summary>
public enum McpParityHost
{
    /// <summary>Every host maps it.</summary>
    Always,

    /// <summary>Only a host with identity (a database) maps it.</summary>
    IdentityHost,

    /// <summary>Only Development and Testing map it.</summary>
    Development,
}

/// <summary>A REST route with no MCP counterpart, and why (spec docs/specs/mcp-parity.md decision 9).</summary>
/// <param name="Method">The HTTP method, upper case.</param>
/// <param name="Path">The route template as mapped.</param>
/// <param name="MappedIn">Where the route is mapped.</param>
/// <param name="Reason">Why it has no MCP counterpart; never empty.</param>
public sealed record McpParityEntry(string Method, string Path, McpParityHost MappedIn, string Reason);

/// <summary>What is wrong with a route or an allow-list entry (spec docs/specs/mcp-parity.md MP60–MP65).</summary>
public enum McpParityProblemKind
{
    /// <summary>A route with no MCP counterpart and no allow-list entry.</summary>
    NoCounterpart,

    /// <summary>An allow-list entry that matches no route in a host where it should be mapped.</summary>
    Stale,

    /// <summary>An allow-list entry without a reason.</summary>
    ReasonMissing,

    /// <summary>A tool route not mapped with <c>MapContract</c>.</summary>
    Unchecked,
}

/// <summary>One parity problem.</summary>
/// <param name="Kind">What is wrong.</param>
/// <param name="Method">The HTTP method, upper case.</param>
/// <param name="Path">The route template as mapped.</param>
/// <param name="Message">What to do about it.</param>
public sealed record McpParityProblem(McpParityProblemKind Kind, string Method, string Path, string Message);

/// <summary>
/// Every REST route has an MCP counterpart or a reason on the allow-list (spec docs/specs/mcp-parity.md decisions 1
/// and 9). A route is covered when it is a command route (<c>/commands/{name}</c>, <c>/commands/{name}/simulate</c>,
/// <c>/simulate</c>, <c>/plans</c>: the command tools, <c>simulate</c> and <c>execute_plan</c>), the fixed tool route
/// <c>POST /explain</c>, a generic read route of <see cref="ReadRoutes"/> mapped with <c>MapRead</c> (its generic read
/// tool), a declared endpoint mapped with <c>MapContract</c> whose contract is a tool, or an entry of
/// <see cref="AllowList"/>. A route with no HTTP-method metadata (the health checks) is matched by its path alone and
/// reported with the method <c>*</c>.
/// </summary>
public static class McpParity
{
    /// <summary>The method of a route that has no HTTP-method metadata: it answers every method.</summary>
    public const string AnyMethod = "*";

    /// <summary>The problem message of a route with no MCP counterpart (spec MP61).</summary>
    public const string NoCounterpartMessage =
        "no MCP counterpart; declare it AgentReadable or AgentWritable, or add it to McpParity.AllowList with a reason";

    /// <summary>The routes whose MCP counterparts are the command tools, simulate, execute_plan and explain.</summary>
    private static readonly (string Method, string Path)[] ToolRoutes =
    [
        ("POST", "/commands/{name}"),
        ("POST", "/commands/{name}/simulate"),
        ("POST", "/simulate"),
        ("POST", "/plans"),
        ("POST", "/explain"),
    ];

    private const string OAuth = "OAuth and sign-in protocol route: how a client gets a token, not something a signed-in caller does.";
    private const string FakeEntra = "The local stand-in for Entra ID: Development and Testing only, not served in Production.";

    /// <summary>The routes with no MCP counterpart, each with its reason (spec mcp-parity decision 9).</summary>
    public static IReadOnlyList<McpParityEntry> AllowList { get; } =
    [
        new("GET", "/", McpParityHost.Always, "Service description for humans; no tenant data."),
        new("GET", "/health", McpParityHost.Always, "Health check (MapDefaultEndpoints); no tenant data."),
        new("GET", "/alive", McpParityHost.Always, "Liveness check (MapDefaultEndpoints); no tenant data."),
        new("GET", "/openapi/v1.json", McpParityHost.Always, "The REST description. MCP's description of itself is tools/list."),
        new("GET", "/contracts/openapi.json", McpParityHost.Always, "The company's REST description. MCP's description of itself is tools/list."),
        new("GET", "/contracts", McpParityHost.Always,
            "UI metadata. Its command part is tools/list (with schemas and descriptions); its read part is the fixed tool describe_read. Listed here once, because no single tool returns the whole document."),
        new("GET", "/views", McpParityHost.Always, "Screen layouts of the web app; no data. An agent reads data with query and get_record."),
        new("GET", "/me/commands", McpParityHost.Always,
            "The commands and route operations the caller may use; for MCP that is tools/list, filtered by the same checks (U60)."),
        new("GET", "/inbox/{itemId}/content", McpParityHost.Always,
            "Untrusted content: always refused to MCP callers (agent-redaction decision 9)."),
        new("GET", "/documents/logo", McpParityHost.Always,
            "Untrusted content: always refused to MCP callers (agent-redaction decision 9)."),
        new("GET", "/documents/logo/approvals/{approvalId}", McpParityHost.Always,
            "Untrusted content: always refused to MCP callers (agent-redaction decision 9)."),
        new("POST", "/documents/logo", McpParityHost.Always,
            "Person-only by rule: the logo printed on documents is seller data."),
        new("POST", "/mcp", McpParityHost.Always, "The MCP endpoint itself."),

        new("GET", "/connect/authorize", McpParityHost.IdentityHost, OAuth),
        new("POST", "/connect/authorize", McpParityHost.IdentityHost, OAuth),
        new("POST", "/connect/token", McpParityHost.IdentityHost, OAuth),
        new("GET", "/connect/endsession", McpParityHost.IdentityHost, OAuth),
        new("POST", "/connect/endsession", McpParityHost.IdentityHost, OAuth),
        new("GET", "/.well-known/oauth-protected-resource", McpParityHost.IdentityHost, OAuth),
        new("GET", "/.well-known/oauth-protected-resource/{**resource}", McpParityHost.IdentityHost, OAuth),
        new("GET", "/account/sign-in", McpParityHost.IdentityHost, OAuth),
        new("POST", "/account/sign-in", McpParityHost.IdentityHost, OAuth),
        new("GET", "/api/identity/me", McpParityHost.IdentityHost,
            "Who the token's caller is, for the sign-in flow of the web app; an agent knows its caller from its token and tools/list."),
        new("POST", "/api/identity/invitations/{invitationId}/link", McpParityHost.IdentityHost,
            "Person-only by rule (InvitationLinkEndpoint refuses non-persons); a link to sign in is not an agent's to issue."),

        new("GET", "/_fake-entra/{directory}/v2.0/.well-known/openid-configuration", McpParityHost.Development, FakeEntra),
        new("GET", "/_fake-entra/organizations/discovery/v2.0/keys", McpParityHost.Development, FakeEntra),
        new("GET", "/_fake-entra/organizations/oauth2/v2.0/authorize", McpParityHost.Development, FakeEntra),
        new("POST", "/_fake-entra/organizations/oauth2/v2.0/authorize", McpParityHost.Development, FakeEntra),
        new("POST", "/_fake-entra/organizations/oauth2/v2.0/token", McpParityHost.Development, FakeEntra),
    ];

    /// <summary>Checks <paramref name="routes"/> against <see cref="AllowList"/>; entries are stale-checked only when their host is in <paramref name="hosts"/>.</summary>
    /// <param name="routes">The route endpoints of a built host.</param>
    /// <param name="contracts">The host's contracts.</param>
    /// <param name="hosts">The kinds of host the routes come from.</param>
    public static IReadOnlyList<McpParityProblem> Check(IEnumerable<RouteEndpoint> routes, ContractSet contracts, IReadOnlyCollection<McpParityHost> hosts) =>
        Check(routes, contracts, AllowList, hosts);

    /// <summary>Checks <paramref name="routes"/> against <paramref name="allowList"/>.</summary>
    /// <param name="routes">The route endpoints of a built host.</param>
    /// <param name="contracts">The host's contracts.</param>
    /// <param name="allowList">The allow-list to check with.</param>
    /// <param name="hosts">The kinds of host the routes come from.</param>
    public static IReadOnlyList<McpParityProblem> Check(IEnumerable<RouteEndpoint> routes, ContractSet contracts, IReadOnlyList<McpParityEntry> allowList, IReadOnlyCollection<McpParityHost> hosts)
    {
        ArgumentNullException.ThrowIfNull(routes);
        ArgumentNullException.ThrowIfNull(contracts);
        ArgumentNullException.ThrowIfNull(allowList);
        ArgumentNullException.ThrowIfNull(hosts);
        var tools = contracts.EndpointTools.Select(t => t.Contract).ToArray();
        var served = new List<(string Method, string Path)>();
        var problems = new List<McpParityProblem>();
        foreach (var route in routes)
        {
            var path = route.RoutePattern.RawText ?? "";
            var methods = route.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods is { Count: > 0 } declared
                ? declared.Select(m => m.ToUpperInvariant()).Distinct(StringComparer.Ordinal).ToArray()
                : [AnyMethod];
            var contract = route.Metadata.GetMetadata<EndpointContract>();
            foreach (var method in methods)
            {
                served.Add((method, path));
                if (ToolRoutes.Any(t => t.Method == method && SamePath(t.Path, path)))
                {
                    continue;
                }

                // A generic read route mapped from its declaration with MapRead (decision 3): its tool is the generic read.
                if (route.Metadata.GetMetadata<ReadRoute>() is { } read && ReadRoutes.All.Contains(read)
                    && string.Equals(read.Method, method, StringComparison.Ordinal) && SamePath(read.Path, path))
                {
                    continue;
                }

                // The route's contract must be the tool's declaration (operation id, method, path, operation and command),
                // so a look-alike contract that checks less cannot pass as the tool's route.
                if (contract is not null && tools.Any(t => SameEndpoint(t, contract))
                    && string.Equals(contract.Method, method, StringComparison.Ordinal) && SamePath(contract.Path, path))
                {
                    if (route.Metadata.GetMetadata<ContractRouteMarker>() is null)
                    {
                        problems.Add(new McpParityProblem(McpParityProblemKind.Unchecked, method, path,
                            "a tool route must be mapped with MapContract, which checks its operation or command before the handler (GR30); it is not served as a tool"));
                    }

                    continue;
                }

                if (!allowList.Any(e => Matches(e, method, path)))
                {
                    problems.Add(new McpParityProblem(McpParityProblemKind.NoCounterpart, method, path, NoCounterpartMessage));
                }
            }
        }

        foreach (var entry in allowList)
        {
            if (string.IsNullOrWhiteSpace(entry.Reason))
            {
                problems.Add(new McpParityProblem(McpParityProblemKind.ReasonMissing, entry.Method, entry.Path,
                    "an allow-list entry needs a reason a reviewer accepts"));
            }
            else if (hosts.Contains(entry.MappedIn) && !served.Any(r => Matches(entry, r.Method, r.Path)))
            {
                problems.Add(new McpParityProblem(McpParityProblemKind.Stale, entry.Method, entry.Path,
                    $"no route matches this allow-list entry in a host where it is mapped ({entry.MappedIn}); remove it or correct it"));
            }
        }

        return problems;
    }

    /// <summary>
    /// True when two contracts declare the same endpoint: the same operation id, method, path, route operation and
    /// command.
    /// </summary>
    /// <param name="a">One contract.</param>
    /// <param name="b">The other.</param>
    public static bool SameEndpoint(EndpointContract a, EndpointContract b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        return string.Equals(a.OperationId, b.OperationId, StringComparison.Ordinal)
            && string.Equals(a.Method, b.Method, StringComparison.Ordinal)
            && string.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase)
            && string.Equals(a.Operation, b.Operation, StringComparison.Ordinal)
            && string.Equals(a.Command, b.Command, StringComparison.Ordinal);
    }

    /// <summary>True when <paramref name="entry"/> covers the route: the same path, and the same method or a route of any method.</summary>
    private static bool Matches(McpParityEntry entry, string method, string path) =>
        (method == AnyMethod || string.Equals(entry.Method, method, StringComparison.OrdinalIgnoreCase)) && SamePath(entry.Path, path);

    /// <summary>Route templates match case-insensitively and with or without a trailing slash.</summary>
    private static bool SamePath(string a, string b) =>
        string.Equals(Trimmed(a), Trimmed(b), StringComparison.OrdinalIgnoreCase);

    private static string Trimmed(string path) => path.Length > 1 ? path.TrimEnd('/') : path;
}
