using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Issue #201 (kernel hardening), orchestrator decision 2, on the real host with identity, the shipped sales modules
/// and the PostgreSQL kernel, where a source id is looked up in the database: a NUL in a source id is refused with a
/// typed 400 and no kernel call, for every source kind the host offers, never a 500 from a lookup or the commit. Pinned:
/// <c>contract.invalid-payload</c> at <c>provenance.sources[i].id</c>, the code the spec gives a malformed id (one over
/// 200 characters), decided from the id's form before any lookup, so it is the same for a checked kind (today a
/// <c>customer</c> answers <c>provenance.unknown-source</c>) and for the <c>demo</c> kind, which is exempt from the
/// existence check (docs/specs/demo-data.md) and today lets the NUL through to the commit. A label (never accepted
/// from a surface, PV8) with a NUL stays <c>contract.invalid-payload</c> at its field; a NUL in the reason is <c>provenance.invalid-reason</c> (<c>plain-text</c>, PV7). Over REST and MCP, in
/// execute and simulate. Each test has its own database. Needs Docker.
/// </summary>
public sealed class ProvenanceNulHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000002010c1");

    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(CustomerC, "Põhja Puit OÜ", "10003681"));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static JsonObject NewCustomer(Guid commandId, JsonObject? provenance = null)
    {
        var input = new JsonObject
        {
            ["commandId"] = commandId,
            ["customerId"] = Guid.NewGuid(),
            ["name"] = "Saare Kala OÜ",
            ["postingGroup"] = "DOMESTIC",
            ["vatTreatment"] = "domestic",
        };
        if (provenance is not null)
        {
            input["provenance"] = provenance;
        }

        return input;
    }

    private static JsonObject Provenance(string reason, string sourceId, string? label = null)
    {
        var source = new JsonObject { ["kind"] = "customer", ["id"] = sourceId };
        if (label is not null)
        {
            source["label"] = label;
        }

        return new JsonObject { ["reason"] = reason, ["sources"] = new JsonArray(source) };
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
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
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    /// <summary>The single typed error of a refused tool call.</summary>
    private static TypedError RefusedTool(CallToolResult result)
    {
        Assert.True(result.IsError, "The call must be refused: " + Text(result));
        var node = JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject;
        Assert.True(node is not null, "The refusal must carry structured content: " + Text(result));
        return Assert.Single(JsonSerializer.Deserialize<TypedError[]>(node["errors"], ContractJson.Options) ?? []);
    }

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string path, JsonObject body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    private static JsonObject SimulatePlan(JsonObject provenance) => new()
    {
        ["steps"] = new JsonArray(new JsonObject { ["command"] = "customer.create", ["input"] = NewCustomer(Guid.NewGuid()) }),
        ["provenance"] = provenance,
    };

    /// <summary>The ids with a NUL: inside a real customer's id, alone, in front.</summary>
    public static TheoryData<string> NulIds => new()
    {
        CustomerC.ToString("D") + "\0",
        "\0",
        "\0" + CustomerC.ToString("D"),
    };

    [Theory]
    [MemberData(nameof(NulIds))]
    public async Task A_NUL_in_a_source_id_over_mcp_is_a_typed_refusal_in_the_tool_and_the_simulate_tool(string id)
    {
        // [SCENARIO] #201 decision 2: the agent's tool call and its simulation; no audit, no kernel commit.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, token);
        var commandId = Guid.NewGuid();

        var executed = await CallAsync(mcp, "customer_create", NewCustomer(commandId, Provenance("Same group as C", id)));
        var simulated = await CallAsync(mcp, MetaTools.Simulate, SimulatePlan(Provenance("Same group as C", id)));

        foreach (var result in new[] { executed, simulated })
        {
            var error = RefusedTool(result);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[0].id"), (error.Code, error.Field));
        }

        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
    }

    [Theory]
    [MemberData(nameof(NulIds))]
    public async Task A_NUL_in_a_source_id_over_rest_is_a_typed_400_never_a_500(string id)
    {
        // [SCENARIO] #201 decision 2: a person on REST, execute and simulate.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();

        using var executed = await PostAsync(host, "/commands/customer.create", NewCustomer(commandId, Provenance("Same group as C", id)), token);
        using var simulated = await PostAsync(host, "/commands/customer.create/simulate", NewCustomer(Guid.NewGuid(), Provenance("Same group as C", id)), token);

        foreach (var response in new[] { executed, simulated })
        {
            var error = await ErrorAsync(response, HttpStatusCode.BadRequest);
            Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[0].id"), (error.Code, error.Field));
        }

        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
    }

    [Fact]
    public async Task A_NUL_in_the_second_source_id_names_that_source()
    {
        // [SCENARIO] #201 decision 2: the field names the source that holds the NUL, not the first one.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();
        var provenance = new JsonObject
        {
            ["reason"] = "Same group as C",
            ["sources"] = new JsonArray(
                new JsonObject { ["kind"] = "customer", ["id"] = CustomerC.ToString("D") },
                new JsonObject { ["kind"] = "customer", ["id"] = "c\0" }),
        };

        using var response = await PostAsync(host, "/commands/customer.create", NewCustomer(commandId, provenance), token);

        var error = await ErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[1].id"), (error.Code, error.Field));
        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
    }

    [Fact]
    public async Task A_NUL_in_a_source_id_of_every_offered_kind_is_a_typed_400_never_a_500()
    {
        // [SCENARIO] #201 decision 2, every kind: a kind whose read looks a text id up in PostgreSQL would answer a raw
        // database error (500) if the NUL reached the lookup. Simulate checks sources like execute (PV10).
        var (host, _) = await StartAsync();
        await using var __ = host;
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var kinds = ProvenanceEnvelope.Kinds(host.App.Services.GetRequiredService<ModuleCatalog>());
        Assert.Contains("customer", kinds);
        var answers = new List<string>();

        foreach (var kind in kinds)
        {
            var provenance = new JsonObject
            {
                ["reason"] = "Checking " + kind,
                ["sources"] = new JsonArray(new JsonObject { ["kind"] = kind, ["id"] = "x\0" }),
            };
            using var response = await PostAsync(host, "/commands/customer.create/simulate", NewCustomer(Guid.NewGuid(), provenance), token);
            var body = await response.Content.ReadAsStringAsync(Ct);
            var error = response.StatusCode == HttpStatusCode.BadRequest
                ? JsonSerializer.Deserialize<ErrorResponse>(body, ContractJson.Options)?.Errors?.SingleOrDefault()
                : null;
            if (error is null || (error.Code, error.Field) != (ContractErrorCodes.InvalidPayload, "provenance.sources[0].id"))
            {
                answers.Add($"{kind}: {(int)response.StatusCode} {body}");
            }
        }

        Assert.True(answers.Count == 0, "Every kind must answer 400 contract.invalid-payload at provenance.sources[0].id:" + Environment.NewLine + string.Join(Environment.NewLine, answers));
    }

    [Fact]
    public async Task A_NUL_in_a_demo_source_id_is_refused_before_the_commit_over_rest_and_mcp()
    {
        // [SCENARIO] #201 decision 2: the demo kind skips the existence check (demo-data 1.6), so only a check of the
        // id's form keeps the NUL from the audit insert, where PostgreSQL refuses it with a raw error.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var person = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, agent);
        var restId = Guid.NewGuid();
        var mcpId = Guid.NewGuid();
        JsonObject Demo(string id) => new()
        {
            ["reason"] = "Demo customer",
            ["sources"] = new JsonArray(new JsonObject { ["kind"] = "demo", ["id"] = id }),
        };

        using var rest = await PostAsync(host, "/commands/customer.create", NewCustomer(restId, Demo("projects-company@1/crm\0")), person);
        var tool = await CallAsync(mcp, "customer_create", NewCustomer(mcpId, Demo("projects-company@1/\0crm")));

        var restError = await ErrorAsync(rest, HttpStatusCode.BadRequest);
        var toolError = RefusedTool(tool);
        foreach (var error in new[] { restError, toolError })
        {
            Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[0].id"), (error.Code, error.Field));
        }

        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [restId, mcpId], Ct));
    }

    [Fact]
    public async Task A_label_with_a_NUL_stays_refused_as_a_label_over_rest()
    {
        // [SCENARIO] #201 decision 2 / PV8: a caller never sends a label; with a NUL in it the answer is the same typed
        // 400 at the label, not a 500.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();

        using var response = await PostAsync(host, "/commands/customer.create", NewCustomer(commandId, Provenance("Same group as C", CustomerC.ToString("D"), "invoice\0.pdf")), token);

        var error = await ErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal((ContractErrorCodes.InvalidPayload, "provenance.sources[0].label"), (error.Code, error.Field));
        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
    }

    [Fact]
    public async Task A_NUL_in_the_reason_is_invalid_reason_over_rest_and_mcp_on_the_real_host()
    {
        // [SCENARIO] #201 decision 2 / PV7 end to end on PostgreSQL: REST execute as a person, the MCP tool as an agent.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var person = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, agent);
        var restId = Guid.NewGuid();
        var mcpId = Guid.NewGuid();

        using var rest = await PostAsync(host, "/commands/customer.create", NewCustomer(restId, new JsonObject { ["reason"] = "New customer\0" }), person);
        var tool = await CallAsync(mcp, "customer_create", NewCustomer(mcpId, new JsonObject { ["reason"] = "New\0customer" }));

        var restError = await ErrorAsync(rest, HttpStatusCode.BadRequest);
        var toolError = RefusedTool(tool);
        foreach (var error in new[] { restError, toolError })
        {
            Assert.Equal((ProvenanceErrorCodes.InvalidReason, "provenance.reason", "plain-text"), (error.Code, error.Field, error.Rule));
        }

        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [restId, mcpId], Ct));
    }
}
