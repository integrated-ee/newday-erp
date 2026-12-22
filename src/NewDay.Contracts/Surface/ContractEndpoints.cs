using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ModelContextProtocol.Protocol;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Registers and maps the generated surfaces: REST command and plan endpoints with OpenAPI, the UI
/// metadata, and the MCP server. Every route is generated from the <see cref="ContractSet"/>; nothing
/// here names a command.
/// </summary>
public static partial class ContractEndpoints
{
    /// <summary>The MCP endpoint (Streamable HTTP).</summary>
    public const string McpPath = "/mcp";

    /// <summary>The OpenAPI 3.1 document.</summary>
    public const string OpenApiPath = "/openapi/v1.json";

    /// <summary>The UI metadata.</summary>
    public const string ContractsPath = "/contracts";

    /// <summary>
    /// The OpenAPI 3.1 document of the caller's company: the public one plus the company's custom fields (spec
    /// <c>docs/specs/slice-4/custom-fields.md</c> CF52). Authenticated, unlike <see cref="OpenApiPath"/>, which never
    /// shows a company's fields.
    /// </summary>
    public const string CompanyOpenApiPath = "/contracts/openapi.json";

    /// <summary>Explain a number: <c>POST</c> with the kernel's <see cref="Kernel.ExplainRequest"/>, answers <see cref="ExplanationResponse"/>.</summary>
    public const string ExplainPath = "/explain";

    /// <summary>A record's history: <c>GET /history/{category}/{key}?includeFreeText=true</c>, answers <see cref="HistoryResponse"/>.</summary>
    public const string HistoryPath = "/history/{category}/{key}";

    /// <summary>
    /// Generates the contracts of <paramref name="catalog"/> (at startup, so a module whose records cannot
    /// become contracts stops the server) and registers them, the development stand-ins for identity,
    /// explain and the company's custom fields overlay (each replaced by a later registration), and the MCP server.
    /// </summary>
    /// <param name="services">The services.</param>
    /// <param name="catalog">The installed modules.</param>
    /// <exception cref="ContractGenerationException">The contracts cannot be generated.</exception>
    public static IServiceCollection AddNewDayContracts(this IServiceCollection services, ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(catalog);
        var contracts = ContractSet.Generate(catalog);

        // With identity, the UI metadata names the scope each command needs, from the same catalog that authorizes it (#221).
        // A server that takes no demo data does not offer the demo source kind either (docs/specs/demo-data.md 1.3).
        services.AddSingleton(provider =>
        {
            var served = DemoSources.Allowed(provider) ? contracts : contracts.WithoutSourceKind(DemoSources.Kind);
            return provider.GetService<ICommandAccess>() is { } access ? served.WithCommandScopes(access.RequiredScope, access.ScopeLabels) : served;
        });
        services.TryAddSingleton(catalog);
        services.AddHttpContextAccessor();
        services.TryAddSingleton<ICallerContext, DevelopmentCallerContext>();
        services.TryAddSingleton<ICommandAccessPolicy, AllowAllCommandAccess>();
        services.TryAddSingleton<IReadAccessPolicy, AllowAllReadAccess>();
        services.TryAddSingleton<ICompanyAccess, AllCompaniesInDevelopment>();
        services.TryAddSingleton<ISearchTypeAccess, AllSearchTypesReadable>();
        services.TryAddSingleton<ITenantContractOverlay, CustomFieldContractOverlay>();
        services.TryAddSingleton<IPrincipalDirectory, DevelopmentPrincipalDirectory>();

        services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation { Name = "newday", Title = "New Day ERP", Version = contracts.Version };
                options.ServerInstructions = McpHandlers.Instructions;
            })
            .WithHttpTransport(options => options.Stateless = true)
            .WithListToolsHandler(McpHandlers.ListToolsAsync)
            .WithCallToolHandler(McpHandlers.CallToolAsync);
        return services;
    }

    /// <summary>
    /// Maps <c>POST /commands/{name}</c>, <c>POST /commands/{name}/simulate</c>, <c>POST /simulate</c>,
    /// <c>POST /explain</c>, <c>GET /history/{category}/{key}</c>,
    /// <c>POST /plans</c>, <c>GET /contracts</c>, <c>GET /contracts/openapi.json</c> (the company's) and the MCP endpoint in a group, and the public
    /// <c>GET /openapi/v1.json</c> outside it. Returns the group, so identity can add <c>RequireAuthorization()</c>.
    /// </summary>
    /// <param name="endpoints">The route builder.</param>
    /// <param name="mcp">
    /// Configures the MCP endpoint alone, e.g. the host's request size limit and large-request gate (spec mcp-parity
    /// decision 5). Required, so a host cannot leave its MCP endpoint without one by omission.
    /// </param>
    public static RouteGroupBuilder MapNewDayContracts(this IEndpointRouteBuilder endpoints, Action<IEndpointConventionBuilder> mcp)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentNullException.ThrowIfNull(mcp);
        var group = endpoints.MapGroup("");
        group.MapPost("/commands/{name}", (string name, HttpContext http) => CommandAsync(http, name, ExecutionMode.Execute))
            .WithName("execute_command");
        group.MapPost("/commands/{name}/simulate", (string name, HttpContext http) => CommandAsync(http, name, ExecutionMode.Simulate))
            .WithName("simulate_command");
        // Cast to Delegate: a lambda taking only HttpContext would bind as a RequestDelegate and drop its result.
        group.MapPost("/simulate", (Delegate)((HttpContext http) => PlanAsync(http, ExecutionMode.Simulate)))
            .WithName("simulate_plan");
        group.MapPost("/plans", (Delegate)((HttpContext http) => PlanAsync(http, ExecutionMode.Execute)))
            .WithName("execute_plan");
        group.MapGet(ContractsPath, (Delegate)UiMetadataAsync)
            .WithName("get_contracts");
        group.MapGet(CompanyOpenApiPath, (Delegate)CompanyOpenApiAsync)
            .WithName("get_company_openapi");
        ExplainEndpoints.Map(group);
        ReadEndpoints.Map(group);
        var mcpEndpoint = group.MapMcp(McpPath);
        mcp(mcpEndpoint);

        // Outside the group: the API description stays public when identity protects the group.
        endpoints.MapGet(OpenApiPath, (ContractSet contracts) => Results.Text(contracts.ToOpenApi().ToJsonString(), "application/json"))
            .WithName("get_openapi");
        return group;
    }

    private static async Task<IResult> CommandAsync(HttpContext http, string name, ExecutionMode mode)
    {
        var cancellationToken = http.RequestAborted;
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return Unauthenticated();
        }

        // Only JSON bodies: a cross-site form or text/plain POST needs no preflight, so it must not run a command.
        if (!http.Request.HasJsonContentType())
        {
            return UnsupportedMediaType();
        }

        // A body that is not JSON is reported after the name and access checks, like any payload problem.
        using var body = await BodyAsync(http).ConfigureAwait(false);
        return Write(await CommandGateway.RunCommandAsync(http.RequestServices, caller, name, body?.RootElement, mode, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<IResult> PlanAsync(HttpContext http, ExecutionMode mode)
    {
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return Unauthenticated();
        }

        // Only JSON bodies: a cross-site form or text/plain POST needs no preflight, so it must not run a command.
        if (!http.Request.HasJsonContentType())
        {
            return UnsupportedMediaType();
        }

        using var body = await BodyAsync(http).ConfigureAwait(false);
        if (body is null)
        {
            return Write(GatewayOutcome.Refused(HttpStatus.BadRequest, CommandGateway.Invalid("The body is not valid JSON.", null, "json")));
        }

        return Write(await CommandGateway.RunPlanAsync(http.RequestServices, caller, body.RootElement, mode, http.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> UiMetadataAsync(HttpContext http)
    {
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return Unauthenticated();
        }

        var contracts = await CommandGateway.ContractsForAsync(http.RequestServices, caller, http.RequestAborted).ConfigureAwait(false);
        var metadata = contracts.ToUiMetadata();
        if (!caller.SeesUntrustedText)
        {
            ForRedactedReader(metadata);
        }

        // The running kernel's plan limit, never a copied number (docs/specs/operations-web.md OW58, OW59).
        var maxSteps = (http.RequestServices.GetService(typeof(IKernel)) as IPlanLimits)?.MaxSteps ?? CommandPlan.DefaultMaxSteps;
        metadata["limits"] = new System.Text.Json.Nodes.JsonObject { ["planMaxSteps"] = maxSteps };
        return Results.Text(metadata.ToJsonString(), "application/json");
    }

    private static async Task<IResult> CompanyOpenApiAsync(HttpContext http)
    {
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return Unauthenticated();
        }

        var contracts = await CommandGateway.ContractsForAsync(http.RequestServices, caller, http.RequestAborted).ConfigureAwait(false);
        return Results.Text(contracts.ToOpenApi().ToJsonString(), "application/json");
    }

    /// <summary>
    /// For a read route the host maps beside the generated surface (e.g. a module's file downloads): the caller,
    /// after the same authentication and read access check as <c>GET /records/...</c>, or the refusal to answer.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <returns>The caller and null, or null and the refusal (401, 400 without a company, 403).</returns>
    public static async ValueTask<(Caller? Caller, IResult? Refusal)> ReadCallerAsync(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return (null, Unauthenticated());
        }

        return ExplainEndpoints.ReadRefusal(http, caller) is { } refusal ? (null, refusal) : (caller, null);
    }

    /// <summary>
    /// What a read route the host maps beside the generated surface reads (e.g. a module's reports): the caller's tenant
    /// and company over the server's kernel, as <c>GET /records/...</c> reads it, with today in the company's time zone
    /// (spec company-time-zone Z18) and collation (list-usability-2 section 7); null when no kernel is configured or the
    /// company's collation could not be read.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="caller">The caller from <see cref="ReadCallerAsync"/>.</param>
    public static Task<ReadScope?> ReadScopeOfAsync(HttpContext http, Caller caller)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(caller);
        return ReadEndpoints.ScopeOfAsync(http.RequestServices, caller, caller.Context.Company, http.RequestAborted);
    }

    /// <summary>A refusal in the surface's error shape (<see cref="ErrorResponse"/>).</summary>
    /// <param name="status">The HTTP status.</param>
    /// <param name="error">The error.</param>
    /// <remarks>An error that quotes an outside file (<see cref="UntrustedErrors.QuotesOutsideText"/>) shows a reader that does not see untrusted text <see cref="OutsideTextHiddenMessage"/> instead (spec agent-redaction decision 8).</remarks>
    public static IResult Refusal(int status, TypedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error.QuotesOutside ? new OutsideTextRefusal(status, error) : ExplainEndpoints.Refused(status, error);
    }

    /// <summary>
    /// The HTTP status of a route operation's refusal, on REST and for its MCP read tool alike (spec generated-module-routes
    /// GR10): 400 when the policy refuses for want of a company (<c>auth.company-required</c>), otherwise 403.
    /// </summary>
    /// <param name="refused">The policy's refusal.</param>
    public static int OperationRefusalStatus(TypedError refused)
    {
        ArgumentNullException.ThrowIfNull(refused);
        return refused.Code == AccessErrorCodes.CompanyRequired ? StatusCodes.Status400BadRequest : StatusCodes.Status403Forbidden;
    }

    /// <summary>
    /// For a route that declares a route operation (<see cref="EndpointContract.Operation"/>, spec
    /// <c>docs/specs/generated-module-routes.md</c> GR9, GR10): null when the caller may use it, otherwise the refusal to
    /// answer instead of running the handler: 401 without a caller, otherwise exactly the policy's error with
    /// <see cref="OperationRefusalStatus"/> (400 without a company, 403 otherwise).
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="operation">The route operation, e.g. <c>reporting.read</c>.</param>
    public static async ValueTask<IResult?> OperationRefusalAsync(HttpContext http, string operation)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (await CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return Unauthenticated();
        }

        // An MCP tool call checked this operation for its caller before reading the arguments (GR32): once per call.
        if (http.Items.TryGetValue(ContractRouteMarker.CheckedOperationKey, out var checkedOperation)
            && string.Equals(checkedOperation as string, operation, StringComparison.Ordinal))
        {
            return null;
        }

        // As for a read: no company named is the request's fault (400), every other refusal is 403.
        return http.RequestServices.GetRequiredService<ICommandAccessPolicy>().CheckOperation(caller, operation) is { } refused
            ? Refusal(OperationRefusalStatus(refused), refused)
            : null;
    }

    /// <summary>
    /// The key under which a tool call that runs a route's handler (<see cref="RouteToolCalls"/>) leaves the caller it
    /// resolved for the MCP surface, so the route sees that caller instead of resolving one for REST.
    /// </summary>
    internal static readonly object ResolvedCallerKey = new();

    internal static async ValueTask<Caller?> CallerAsync(HttpContext http)
    {
        if (http.Items.TryGetValue(ResolvedCallerKey, out var resolved) && resolved is Caller caller)
        {
            return caller;
        }

        // The surface is stamped here, never by a caller context and never from the request (spec agent-redaction decision 1).
        var rest = await http.RequestServices.GetRequiredService<ICallerContext>().ResolveAsync(http, ApiSurface.Rest, http.RequestAborted).ConfigureAwait(false);
        return rest is null ? null : rest with { Surface = ApiSurface.Rest };
    }

    /// <summary>
    /// How command and plan bodies are parsed: a member named twice makes the body invalid (400), so the gateway's checks
    /// and the readers after them can never see different members of the same name (review of #406, M1).
    /// </summary>
    internal static readonly JsonDocumentOptions BodyOptions = new() { AllowDuplicateProperties = false };

    private static async Task<JsonDocument?> BodyAsync(HttpContext http)
    {
        try
        {
            return await JsonDocument.ParseAsync(http.Request.Body, BodyOptions, http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    internal static IResult UnsupportedMediaType() =>
        Write(GatewayOutcome.Refused(HttpStatus.UnsupportedMediaType, new TypedError(
            ContractErrorCodes.UnsupportedMediaType, "Send the body as JSON with Content-Type: application/json.", rule: "json-content-type")));

    internal static IResult Unauthenticated() =>
        Write(GatewayOutcome.Refused(HttpStatus.Unauthorized, new TypedError(
            ContractErrorCodes.Unauthenticated, "Sign in first: this call needs an authenticated caller.", rule: "authenticated")));

    private static IResult Write(GatewayOutcome outcome) =>
        Results.Json(outcome.Body, ContractJson.Options, contentType: null, statusCode: outcome.Status);
}
