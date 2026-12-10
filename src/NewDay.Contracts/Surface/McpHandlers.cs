using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The MCP server's tool handlers (official C# SDK, Streamable HTTP, stateless). Tools are generated
/// from the contracts, filtered by the caller's scopes; calls go through <see cref="CommandGateway"/>,
/// exactly like REST. A command tool executes; <c>simulate</c> never commits; <c>execute_plan</c> commits a plan as
/// <c>POST /plans</c> does. The tool of a generic read route (<see cref="ReadRoutes"/>) or of an agent-readable or
/// agent-writable declared endpoint runs that route's own handler (<see cref="RouteToolCalls"/>, spec mcp-parity decision
/// 4); <c>describe_read</c> answers the caller's UI metadata entry of a query, record or lookup (decision 3).
/// </summary>
internal static class McpHandlers
{
    /// <summary>The server's instructions to the agent.</summary>
    internal const string Instructions =
        "New Day ERP. Every change is a typed command; each command is one tool and calling it executes and commits it. " +
        "Before executing, call 'simulate' with the same command and input to see the events, journal lines and numbers it would produce; nothing is written. " +
        "Every command has a commandId: generate a new UUID per intent and reuse it unchanged to retry, so a retry never commits twice. " +
        "Refusals come back as typed errors with a code, the field, the rule and a suggested next command. Use 'explain' to ask where a number came from. " +
        "Always say why: give provenance.reason (and the records or inputs you used in provenance.sources) with every command and with simulate; a command without a reason is refused. " +
        "A result may carry warnings: the command was accepted (or would be); tell the person each warning's text with the outcome.";

    internal static async ValueTask<ListToolsResult> ListToolsAsync(RequestContext<ListToolsRequestParams> request, CancellationToken cancellationToken)
    {
        var services = Services(request.Services);
        var caller = await CallerAsync(services, cancellationToken).ConfigureAwait(false);
        var contracts = await CommandGateway.ContractsForAsync(services, caller, cancellationToken).ConfigureAwait(false);
        var policy = services.GetRequiredService<ICommandAccessPolicy>();
        var allowed = contracts.Commands.Where(c => policy.Check(caller, c) is null).ToArray();

        // Then the tools of the agent-readable and agent-writable declared endpoints whose route operation or command the
        // caller may use (spec generated-module-routes GR12, GR14; mcp-parity decision 8), decided as GET /me/commands
        // decides it; only those mapped with MapContract (GR30).
        var endpoints = contracts.EndpointTools
            .Where(t => RouteToolCalls.IsServed(services, t) && RouteToolCalls.Permits(policy, caller, contracts, t))
            .Select(t => t.Definition);

        // Then the generic reads and describe_read (mcp-parity decisions 4 and 10): list_companies for every authenticated
        // caller (one with several companies needs it to choose one), the others only when the read check passes for the
        // caller's company, as their routes decide it.
        var readable = services.GetRequiredService<IReadAccessPolicy>().CheckRead(caller) is null;
        var reads = ReadTools.All(contracts).Where(t => readable || t.Name == CompaniesTool);
        return new ListToolsResult { Tools = McpTools.All(allowed, contracts.SourceKinds).Concat(endpoints).Concat(reads).Select(t => t.ToProtocol()).ToList() };
    }

    /// <summary>The generic read that every authenticated caller may use: the companies it may work in.</summary>
    private const string CompaniesTool = "list_companies";

    internal static async ValueTask<CallToolResult> CallToolAsync(RequestContext<CallToolRequestParams> request, CancellationToken cancellationToken)
    {
        var services = Services(request.Services);
        var caller = await CallerAsync(services, cancellationToken).ConfigureAwait(false);
        var name = request.Params?.Name ?? "";
        var input = JsonSerializer.SerializeToElement(
            request.Params?.Arguments ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal),
            ContractJson.Options);

        var arguments = request.Params?.Arguments ?? new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (services.GetRequiredService<ContractSet>().EndpointTools.FirstOrDefault(t => string.Equals(t.Definition.Name, name, StringComparison.Ordinal)) is { } endpoint)
        {
            // A declared endpoint's tool: its own handler answers, after its declared operation or command is checked for this caller.
            return await RouteToolCalls.CallAsync(services, caller, endpoint, arguments, cancellationToken).ConfigureAwait(false);
        }

        if (ReadRoutes.Find(name) is { } read)
        {
            // A generic read: its route answers, with its own read check, paging and redaction (decision 4).
            return await RouteToolCalls.CallReadAsync(services, caller, read, arguments, cancellationToken).ConfigureAwait(false);
        }

        return name switch
        {
            ReadTools.DescribeReadTool => await DescribeReadAsync(services, caller, input, cancellationToken).ConfigureAwait(false),
            McpToolSchema.SimulateTool => ToResult(await CommandGateway.RunPlanAsync(services, caller, input, ExecutionMode.Simulate, cancellationToken).ConfigureAwait(false)),
            McpToolSchema.ExplainTool => await ExplainAsync(services, caller, input, cancellationToken).ConfigureAwait(false),
            McpToolSchema.ExecutePlanTool => ToResult(await CommandGateway.RunPlanAsync(services, caller, input, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false)),
            _ => ToResult(await CommandGateway.RunCommandAsync(services, caller, name, input, ExecutionMode.Execute, cancellationToken).ConfigureAwait(false)),
        };
    }

    /// <summary>
    /// The <c>describe_read</c> tool (spec mcp-parity decision 3): the <c>queries[]</c>, <c>records[]</c> or <c>lookups[]</c>
    /// entry of the caller's <c>GET /contracts</c> document for one name, built by the same code (the caller's contracts,
    /// and for a redacted reader its untrusted columns left out of <c>search</c> and <c>sortable</c>, agent-redaction
    /// decision 7). Behind the read check, like the generic reads; reads only the generated metadata.
    /// </summary>
    private static async Task<CallToolResult> DescribeReadAsync(IServiceProvider services, Caller caller, JsonElement input, CancellationToken cancellationToken)
    {
        if (ReadRefusal(services, caller) is { } refused)
        {
            return refused;
        }

        // Both members are required and not empty: a missing or empty one is refused as such, not looked up (review m7).
        foreach (var member in new[] { "kind", "name" })
        {
            if (input.ValueKind != JsonValueKind.Object
                || !input.TryGetProperty(member, out var given)
                || given.ValueKind == JsonValueKind.Null
                || (given.ValueKind == JsonValueKind.String && string.IsNullOrWhiteSpace(given.GetString())))
            {
                return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(
                    $"{member} is required.", member, "required")));
            }
        }

        DescribeReadInput? request = null;
        try
        {
            request = input.ValueKind == JsonValueKind.Object ? input.Deserialize<DescribeReadInput>(ContractJson.Options) : null;
        }
        catch (JsonException e)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(
                $"The input does not match the describe_read schema: {e.Message}", CommandGateway.FieldOf(e.Path), "schema")));
        }

        if (ReadTools.KindOf(request?.Kind) is not { } kind)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(
                "kind must be one of " + string.Join(", ", ReadTools.Kinds) + ".", "kind", "read-kind")));
        }

        var contracts = await CommandGateway.ContractsForAsync(services, caller, cancellationToken).ConfigureAwait(false);
        var metadata = contracts.ToReadMetadata();
        if (!caller.SeesUntrustedText)
        {
            ContractEndpoints.ForRedactedReader(metadata);
        }

        var (list, key, code) = kind switch
        {
            ReadTarget.Query => ("queries", "name", ContractErrorCodes.QueryNotFound),
            ReadTarget.Record => ("records", "entity", ContractErrorCodes.RecordNotFound),
            _ => ("lookups", "entity", ContractErrorCodes.LookupNotFound),
        };
        var entry = (metadata[list] as System.Text.Json.Nodes.JsonArray ?? [])
            .OfType<System.Text.Json.Nodes.JsonObject>()
            .FirstOrDefault(e => string.Equals((string?)e[key], request!.Name, StringComparison.Ordinal));
        return entry is null
            ? ToResult(GatewayOutcome.Refused(HttpStatus.NotFound, new TypedError(
                code, $"There is no {ReadTools.Kinds[(int)kind - 1]} named '{request!.Name}'.", "name", "read-exists")))
            : ToResult(new GatewayOutcome(HttpStatus.Ok, entry));
    }

    /// <summary>The read check's refusal as a tool result (401, 400 without a company, else 403), or null when the caller may read.</summary>
    private static CallToolResult? ReadRefusal(IServiceProvider services, Caller caller)
    {
        if (services.GetRequiredService<IReadAccessPolicy>().CheckRead(caller) is not { } denied)
        {
            return null;
        }

        var status = denied.Code switch
        {
            AccessErrorCodes.Unauthenticated => HttpStatus.Unauthorized,
            AccessErrorCodes.CompanyRequired => HttpStatus.BadRequest,
            _ => HttpStatus.Forbidden,
        };
        return ToResult(GatewayOutcome.Refused(status, denied));
    }

    /// <summary>
    /// The <c>explain</c> tool: the kernel's explain service, as <c>POST /explain</c>, behind the same read
    /// access check. Agents never get free text from outside: reasons and source labels are always left out.
    /// </summary>
    private static async Task<CallToolResult> ExplainAsync(IServiceProvider services, Caller caller, JsonElement input, CancellationToken cancellationToken)
    {
        if (ReadRefusal(services, caller) is { } refused)
        {
            return refused;
        }

        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty("kind", out var kind) || kind.ValueKind != JsonValueKind.String)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(
                "kind must be one of document, balance, entry or line.", "kind", "required")));
        }

        McpExplainInput? request;
        try
        {
            request = input.Deserialize<McpExplainInput>(ContractJson.Options);
        }
        catch (JsonException e)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(
                $"The input does not match the explain schema: {e.Message}", CommandGateway.FieldOf(e.Path), "schema")));
        }

        if (request is null)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid("Name what to explain.", "kind", "kind-required")));
        }

        var (target, invalid) = ExplainInput.Target(request);
        if (invalid is not null || target is null)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, invalid ?? CommandGateway.Invalid("Name what to explain.", "kind", "kind-required")));
        }
        if (ExplainEndpoints.ExplainServiceOf(services) is not { } service)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.Unavailable, new TypedError(
                ContractErrorCodes.ExplainUnavailable, "Explain is not available on this server: no kernel with a history is configured.", rule: "explain-installed")));
        }

        Explanation? explanation;
        try
        {
            explanation = await service.ExplainAsync(
                caller.Context,
                new NewDay.Kernel.ExplainRequest(target, request.MaxEntries ?? 200, request.After, IncludeFreeText: false),
                cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid(e.Message, "kind", "explain-request")));
        }

        if (explanation is null)
        {
            return ToResult(GatewayOutcome.Refused(HttpStatus.NotFound, new TypedError(
                ContractErrorCodes.ExplainNotFound, "There is no such entry, line or document in this company.", "kind", "target-exists")));
        }

        var stockBalances = await ExplainWire.StockBalancesAsync(service, caller.Context, explanation, cancellationToken).ConfigureAwait(false);
        return ToResult(new GatewayOutcome(HttpStatus.Ok, ExplainWire.From(explanation, freeText: false, stockBalances)));
    }

    private static CallToolResult ToResult(GatewayOutcome outcome)
    {
        var json = JsonSerializer.SerializeToElement(outcome.Body, outcome.Body.GetType(), ContractJson.Options);
        return new CallToolResult
        {
            StructuredContent = json,
            Content = [new TextContentBlock { Text = json.GetRawText() }],
            IsError = outcome.IsError,
        };
    }

    private static IServiceProvider Services(IServiceProvider? services) =>
        services ?? throw new McpException("The MCP request has no service provider.");

    private static async Task<Caller> CallerAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        var http = services.GetRequiredService<IHttpContextAccessor>().HttpContext
            ?? throw new McpException("The MCP request has no HTTP context.");
        var caller = await services.GetRequiredService<ICallerContext>().ResolveAsync(http, ApiSurface.Mcp, cancellationToken).ConfigureAwait(false)
            ?? throw new McpProtocolException("Not signed in: the MCP endpoint needs an authenticated caller.", McpErrorCode.InvalidRequest);

        // Stamped here, never by a caller context: every MCP caller is a redacted reader (spec agent-redaction decision 1).
        return caller with { Surface = ApiSurface.Mcp };
    }
}
