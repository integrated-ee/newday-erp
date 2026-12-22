using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Identity behind the generated surfaces: REST (<c>/commands</c>, <c>/plans</c>, <c>/contracts</c>) and MCP
/// (<c>/mcp</c>, official C# SDK client) take the caller from the bearer token and refuse with the same
/// decision as <see cref="ICommandAccess"/>. Spec I3, I4 and the identity part of M3 end to end. Needs Docker.
/// </summary>
public sealed class ContractSurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post setup.admin";
    private const string EveryScope = "openid customer.write sales.post setup.admin identity.admin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task I4_over_mcp_the_agent_lists_only_the_tools_its_scopes_allow_plus_simulate_and_explain()
    {
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
        await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

        var tools = (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name).ToList();

        // Not company_create: setup.admin is beyond the accountant, so the agent acting for them cannot have it.
        // mcp-parity decision 10 (#578 increment 2): the generic reads and describe_read follow, since the accountant reads its company.
        Assert.Equal(["customer_create", "sales_post_invoice", MetaTools.Simulate, MetaTools.Explain, "execute_plan", .. McpAgentSession.GenericReads], tools);
    }

    [Fact]
    public async Task M3_over_mcp_a_command_runs_as_the_agent_acting_for_the_accountant_in_their_one_company()
    {
        // [SCENARIO] The audit records both: the agent did it, for this person. The accountant's roles name exactly
        // one company, so the agent needs no company header.
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
        await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

        var result = await CallAsync(mcp, "customer_create", new JsonObject { ["commandId"] = Guid.NewGuid(), ["name"] = "Acme" });

        Assert.False(result.IsError == true, $"customer_create must execute; got {Text(result)}");
        var (mode, context) = Assert.Single(kernel.Calls);
        Assert.Equal(ExecutionMode.Execute, mode);
        Assert.Equal(new TenantId(DevTenant.TenantId), context.Tenant);
        Assert.Equal(new CompanyId(DevTenant.DemoCompanyId), context.Company);
        Assert.Equal(new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), context.Actor);
        Assert.Equal(new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person), context.OnBehalfOf);
    }

    [Fact]
    public async Task I4_over_mcp_calling_a_hidden_tool_by_name_is_refused_missing_scope_and_nothing_runs()
    {
        // [SCENARIO] Hiding company_create is not the protection; the per-call check is.
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes);
        await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

        var result = await CallAsync(mcp, "company_create", new JsonObject { ["commandId"] = Guid.NewGuid(), ["name"] = "Shadow Ltd" });

        Assert.True(result.IsError == true, $"company_create must be refused; got {Text(result)}");
        Assert.Contains(AccessErrorCodes.MissingScope, ErrorCodes(Structured(result)));
        Assert.Empty(kernel.Calls);
    }

    [Theory]
    [InlineData("/mcp", "mcp")]
    [InlineData("/commands/customer.create", "commands")]
    public async Task Without_a_token_the_surfaces_answer_401_pointing_to_the_protected_resource_metadata(string path, string resource)
    {
        // [SCENARIO] RFC 9728 / MCP authorization: the 401 tells a client like Claude where to find our token service,
        // so it can start the OAuth flow by itself.
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);

        using var response = await PostJsonAsync(host, path, path == "/mcp" ? InitializeRequest : """{"commandId":"6a8f2c47-0d6b-4c8b-9a51-7f0f6a1d2b3c","name":"Acme"}""", accessToken: null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var challenge = string.Join(", ", response.Headers.WwwAuthenticate.Select(h => h.ToString()));
        Assert.StartsWith("Bearer", challenge, StringComparison.OrdinalIgnoreCase);
        Assert.Contains($"resource_metadata=\"http://localhost/.well-known/oauth-protected-resource/{resource}\"", challenge, StringComparison.Ordinal);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task Without_a_token_the_contract_list_is_refused_but_the_openapi_document_is_public()
    {
        // [SCENARIO] The OpenAPI document describes the API to anyone who wants to integrate; the tenant's
        // contracts (with custom fields) and every command need a token.
        await using var host = await StartAsync(RecordingKernel.Create());

        using (var contracts = await host.GetAsync(ContractEndpoints.ContractsPath, accessToken: null))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, contracts.StatusCode);
        }

        using var openApi = await host.GetAsync(ContractEndpoints.OpenApiPath, accessToken: null);
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        Assert.NotNull(JsonNode.Parse(await openApi.Content.ReadAsStringAsync(Ct))?["paths"]);
    }

    [Fact]
    public async Task I3_over_rest_the_accountant_is_refused_company_create_naming_the_setup_scope()
    {
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Accountant, EveryScope);

        using var response = await PostJsonAsync(host, "/commands/company.create", Payload("Shadow Ltd"), token.RequireAccessToken());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var error = await SingleErrorAsync(response);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task I3_over_rest_the_admin_creates_a_company_as_a_tenant_level_command()
    {
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Admin, EveryScope);

        using var response = await PostJsonAsync(host, "/commands/company.create", Payload("New Co"), token.RequireAccessToken());

        await ExpectExecutedAsync(response);
        var (mode, context) = Assert.Single(kernel.Calls);
        Assert.Equal(ExecutionMode.Execute, mode);
        Assert.Equal(new TenantId(DevTenant.TenantId), context.Tenant);
        Assert.Equal(new CompanyId(Guid.Empty), context.Company);
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), context.Actor);
        Assert.Null(context.OnBehalfOf);
    }

    [Fact]
    public async Task Over_rest_a_company_level_command_needs_a_company_when_the_roles_do_not_name_exactly_one()
    {
        // [SCENARIO] The admin's role is tenant-wide, so no single company can be assumed; guessing one would post
        // into books the person did not choose.
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Admin, EveryScope);

        using var response = await PostJsonAsync(host, "/commands/customer.create", Payload("Acme"), token.RequireAccessToken());

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(AccessErrorCodes.CompanyRequired, (await SingleErrorAsync(response)).Code);
        Assert.Empty(kernel.Calls);
    }

    [Fact]
    public async Task Over_rest_the_company_comes_from_the_X_Company_Id_header()
    {
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Admin, EveryScope);

        using var response = await PostJsonAsync(
            host, "/commands/customer.create", Payload("Acme"), token.RequireAccessToken(), company: DevTenant.DemoCompanyId.ToString("D"));

        await ExpectExecutedAsync(response);
        var (_, context) = Assert.Single(kernel.Calls);
        Assert.Equal(new CompanyId(DevTenant.DemoCompanyId), context.Company);
        Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), context.Actor);
    }

    [Fact]
    public async Task Over_rest_a_person_whose_roles_name_one_company_works_there_without_a_header()
    {
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await PostJsonAsync(host, "/commands/customer.create", Payload("Acme"), token.RequireAccessToken());

        await ExpectExecutedAsync(response);
        var (_, context) = Assert.Single(kernel.Calls);
        Assert.Equal(new CompanyId(DevTenant.DemoCompanyId), context.Company);
    }

    [Fact]
    public async Task Over_rest_a_company_header_naming_a_company_without_a_role_is_refused()
    {
        // [SCENARIO] The header chooses among the caller's companies; it cannot open another one.
        var kernel = RecordingKernel.Create();
        await using var host = await StartAsync(kernel);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write");

        using var response = await PostJsonAsync(
            host, "/commands/customer.create", Payload("Acme"), token.RequireAccessToken(), company: Guid.NewGuid().ToString("D"));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(AccessErrorCodes.NotPermitted, (await SingleErrorAsync(response)).Code);
        Assert.Empty(kernel.Calls);
    }

    private const string InitializeRequest =
        """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"test","version":"1.0"}}}""";

    private Task<IdentityTestHost> StartAsync(RecordingKernel kernel) => StartWithAsync(postgres, kernel);

    private static async Task<IdentityTestHost> StartWithAsync(Postgres postgres, RecordingKernel kernel) =>
        await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: RecordingKernel.Modules, kernel: kernel);

    private static string Payload(string name) =>
        new JsonObject { ["commandId"] = Guid.NewGuid(), ["name"] = name }.ToJsonString();

    private static async Task<HttpResponseMessage> PostJsonAsync(IdentityTestHost host, string path, string json, string? accessToken, string? company = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await host.Client.SendAsync(request, Ct);
    }

    private static async Task ExpectExecutedAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"The command must execute (200); got {response.StatusCode}: {body}");
        var result = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.True(result.Succeeded && result.Committed, $"The command must commit; got {body}");
    }

    private static async Task<TypedError> SingleErrorAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        var errors = JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options)
            ?? throw new InvalidOperationException($"Expected an ErrorResponse; got {response.StatusCode}: {body}");
        return Assert.Single(errors.Errors);
    }

    /// <summary>A real MCP client (official SDK, Streamable HTTP) on the TestServer, sending the bearer token on every request.</summary>
    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        // The MCP caller is an agent, and an agent always gives a reason (#368); explain takes none.
        if (tool != "explain" && !arguments.ContainsKey("provenance"))
        {
            arguments = ReadSurface.Because((JsonObject)arguments.DeepClone());
        }

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new InvalidOperationException($"The tool result has no structured content: {Text(result)}");

    private static List<string> ErrorCodes(JsonObject body) =>
        (body["errors"] as JsonArray ?? []).Select(e => e?["code"]?.GetValue<string>() ?? "").ToList();

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
}
