using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The product changes of the demo data generator, D1 part 2 (docs/specs/demo-data.md 1.3, 1.5, 10; ADR 0035 items 6–7):
/// the rule <c>DemoData.Allowed</c> and its answer <c>demoDataAllowed</c> in <c>GET /system/modules</c>; the <c>demo</c>
/// source kind and the gateway's 403 <c>demo.not-allowed</c> before any other check (DD5, DD76); the dev agent client
/// <c>newday-demo-data</c> per environment, its idempotent seed and its ceiling (DD73). Needs Docker.
/// </summary>
public sealed class DemoDataHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid customer.write sales.post setup.admin identity.admin ledger.post vat.file";

    private static TenantId Tenant => new(DevTenant.TenantId);

    // ---- DemoData.Allowed and demoDataAllowed ------------------------------------------------------------------

    [Theory]
    [InlineData("Development", null, null, true)]
    [InlineData("Testing", null, null, true)]
    [InlineData("Development", "false", null, false)]
    [InlineData("Testing", "false", null, false)]
    [InlineData("Staging", null, null, false)]
    [InlineData("Staging", null, "true", true)]
    [InlineData("Staging", null, "false", false)]
    [InlineData("Production", null, null, false)]
    [InlineData("Production", null, "true", false)]
    [InlineData("Demo", null, "true", false)]
    public void DemoData_Allowed_is_the_seed_s_rule(string environment, string? seedDevTenant, string? seedDemoData, bool expected)
    {
        // Section 1.3: Development and Testing while the dev tenant is seeded; Staging only with Seed:DemoData=true; never elsewhere.
        var settings = new Dictionary<string, string?>();
        if (seedDevTenant is not null)
        {
            settings["Identity:SeedDevTenant"] = seedDevTenant;
        }

        if (seedDemoData is not null)
        {
            settings["Seed:DemoData"] = seedDemoData;
        }

        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var host = new Microsoft.Extensions.Hosting.Internal.HostingEnvironment { EnvironmentName = environment };

        Assert.Equal(expected, DemoData.Allowed(host, configuration));
    }

    [Fact]
    public async Task System_modules_answers_demoDataAllowed_from_the_shared_rule()
    {
        // Section 10 (1): the Testing host answers true; the same host whose shared allowance is false answers false.
        // The distribution's modules include SystemModule, which answers GET /system/modules.
        await using var yes = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        Assert.True(await DemoDataAllowedAsync(yes));
        Assert.True(Assert.IsType<DemoDataAllowance>(yes.App.Services.GetRequiredService<DemoDataAllowance>()).Allowed);

        await using var no = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()], services: s => s.AddSingleton(new DemoDataAllowance(false)));
        Assert.False(await DemoDataAllowedAsync(no));
    }

    [Theory]
    [InlineData("Staging", false)]
    [InlineData("Staging", true)]
    public async Task A_Staging_host_registers_the_allowance_the_rule_gives_it(string environment, bool seedDemoData)
    {
        await using var host = await EntraHost.StartAsync(postgres, null, extraArgs: [.. TestKeys.A.ToArgs(), $"--Seed:DemoData={seedDemoData}"], environment: environment);
        Assert.Equal(seedDemoData, host.App.Services.GetRequiredService<DemoDataAllowance>().Allowed);
    }

    private static async Task<bool> DemoDataAllowedAsync(IdentityTestHost host)
    {
        var token = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        // System reads name a company (auth.company-required otherwise).
        using var response = await GetAsync(host, "/system/modules", token, DemoId);
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET /system/modules: {response.StatusCode} {body}");
        var value = JsonNode.Parse(body)?["demoDataAllowed"];
        Assert.True(value is not null, "GET /system/modules does not answer demoDataAllowed: " + body);
        return value.GetValue<bool>();
    }

    // ---- DD5, DD76: the demo source kind and the gateway's 403 -------------------------------------------------

    private static JsonObject DemoProvenance(string id = "projects-company@1/bank", bool withUnknownSource = false)
    {
        var sources = new JsonArray(new JsonObject { ["kind"] = "demo", ["id"] = id });
        if (withUnknownSource)
        {
            sources.Add(new JsonObject { ["kind"] = "customer", ["id"] = Guid.NewGuid().ToString("D") });
        }

        return new JsonObject { ["reason"] = "Bank statement of 14 Mar 2025", ["sources"] = sources };
    }

    private static JsonObject NewCustomer(Guid commandId) => new()
    {
        ["commandId"] = commandId,
        ["customerId"] = Guid.NewGuid(),
        ["name"] = "Saare Kala OÜ",
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
    };

    [Fact]
    public async Task DD5_a_request_with_a_demo_source_is_refused_403_on_every_route_before_any_other_check()
    {
        // [SCENARIO] DD5: a host that does not allow demo data. The token lacks customer.write and the provenance names a
        // source that does not exist, so a gateway that checked access or provenance first would answer with their codes.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules(), services: s => s.AddSingleton(new DemoDataAllowance(false)));
        var token = (await host.SignInWebAsync(DevTenant.Accountant, "openid")).RequireAccessToken();
        var ids = new List<Guid>();

        foreach (var path in new[] { "/commands/customer.create", "/commands/customer.create/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            var body = NewCustomer(id);
            body["provenance"] = DemoProvenance(withUnknownSource: true);
            await AssertDemoNotAllowedAsync(await host.PostCommandAsync(path, token, DemoId, body.ToJsonString()), path);
        }

        foreach (var path in new[] { "/plans", "/simulate" })
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            var plan = new JsonObject
            {
                ["steps"] = new JsonArray(new JsonObject { ["command"] = "customer.create", ["input"] = NewCustomer(id) }),
                ["provenance"] = DemoProvenance(withUnknownSource: true),
            };
            await AssertDemoNotAllowedAsync(await host.PostCommandAsync(path, token, DemoId, plan.ToJsonString()), path);
        }

        // MCP: the tool customer_create, as an error result with the same code.
        var mcpToken = (await host.SignInMcpAsync(DevTenant.Accountant, "openid customer.write")).RequireAccessToken();
        await using (var mcp = await ConnectMcpAsync(host, mcpToken))
        {
            var id = Guid.NewGuid();
            ids.Add(id);
            var args = NewCustomer(id);
            args["provenance"] = DemoProvenance();
            var text = await CallToolTextAsync(mcp, "customer_create", args);
            Assert.Contains("demo.not-allowed", text, StringComparison.Ordinal);
        }

        Assert.Empty(await History(host).FindAuditAsync(Tenant, ids, Ct));

        // Control: the same request without the demo source is not refused for it (it fails on the token's scope instead).
        var control = NewCustomer(Guid.NewGuid());
        control["provenance"] = new JsonObject { ["reason"] = "A customer" };
        using var controlResponse = await host.PostCommandAsync("/commands/customer.create", token, DemoId, control.ToJsonString());
        Assert.DoesNotContain("demo.not-allowed", await controlResponse.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    [Fact]
    public async Task DD76_a_tenant_level_company_create_with_the_manifest_is_refused_where_demo_data_is_not_allowed_and_commits_where_it_is()
    {
        // [SCENARIO] DD76.
        const string manifest = "projects-company@1/setup?manifest&seed=1";
        JsonObject Plan(Guid commandId, Guid company) => new()
        {
            ["steps"] = new JsonArray(new JsonObject
            {
                ["command"] = "company.create",
                ["input"] = new JsonObject
                {
                    ["commandId"] = commandId,
                    ["companyId"] = company,
                    ["name"] = "Demo Test OÜ",
                    ["registrationNo"] = "19900010",
                    ["baseCurrency"] = "EUR",
                    ["country"] = "EE",
                    ["fiscalYearStart"] = "2026-01-01",
                },
            }),
            ["provenance"] = DemoProvenance(manifest),
        };

        await using (var refused = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), services: s => s.AddSingleton(new DemoDataAllowance(false))))
        {
            var owner = (await refused.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
            var id = Guid.NewGuid();
            await AssertDemoNotAllowedAsync(await refused.PostCommandAsync("/plans", owner, body: Plan(id, Guid.NewGuid()).ToJsonString()), "/plans");
            Assert.Empty(await History(refused).FindAuditAsync(Tenant, [id], Ct));
        }

        await using var allowed = await IdentityTestHost.StartAsync(postgres);
        var admin = (await allowed.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();
        var company = Guid.NewGuid();
        using var response = await allowed.PostCommandAsync("/plans", admin, body: Plan(commandId, company).ToJsonString());
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"The plan must commit on a host that allows demo data; got {response.StatusCode}: {text}");
        var audit = Assert.Single(await History(allowed).FindAuditAsync(Tenant, [commandId], Ct));
        Assert.Equal(new CompanyId(company), audit.Company);
        var source = Assert.Single(audit.Provenance.Sources);
        Assert.Equal(("demo", manifest), (source.Kind, source.Id));
    }

    [Fact]
    public async Task A_demo_source_id_longer_than_200_characters_is_refused_and_nothing_commits()
    {
        // 1.3: the demo kind's id is at most 200 characters.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var id = Guid.NewGuid();
        var plan = new JsonObject
        {
            ["steps"] = new JsonArray(new JsonObject
            {
                ["command"] = "company.create",
                ["input"] = new JsonObject
                {
                    ["commandId"] = id, ["companyId"] = Guid.NewGuid(), ["name"] = "Pikk OÜ", ["registrationNo"] = "19900010",
                    ["baseCurrency"] = "EUR", ["country"] = "EE", ["fiscalYearStart"] = "2026-01-01",
                },
            }),
            ["provenance"] = DemoProvenance("projects-company@1/setup?manifest&" + new string('x', 200)),
        };

        using var response = await host.PostCommandAsync("/plans", admin, body: plan.ToJsonString());

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        Assert.Empty(await History(host).FindAuditAsync(Tenant, [id], Ct));
    }

    private static async Task AssertDemoNotAllowedAsync(HttpResponseMessage response, string what)
    {
        using (response)
        {
            var error = await ReadGatewayErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.True(error.Code == "demo.not-allowed", $"{what}: expected demo.not-allowed, got {error.Code} ({error.Rule})");
        }
    }

    /// <summary>
    /// The first error of a gateway answer (<c>/commands/{name}</c>, <c>/simulate</c>, <c>/plans</c>), which is an
    /// <see cref="ErrorResponse"/> <c>{"errors":[...]}</c>, not a bare <see cref="TypedError"/>.
    /// </summary>
    private static async Task<(string Code, string? Rule)> ReadGatewayErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"Expected {expected}; got {response.StatusCode}: {body}");
        var errors = JsonNode.Parse(body)?["errors"] as JsonArray;
        Assert.True(errors is { Count: > 0 }, $"Expected an ErrorResponse with errors; got {body}");
        var first = errors![0]!;
        return (first["code"]?.GetValue<string>() ?? string.Empty, first["rule"]?.GetValue<string>());
    }

    private static IKernelHistory History(IdentityTestHost host) => Assert.IsAssignableFrom<IKernelHistory>(host.App.Services.GetRequiredService<IKernel>());

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
    }

    /// <summary>The tool's answer as text: an error result's content, or a protocol error's message.</summary>
    private static async Task<string> CallToolTextAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        try
        {
            var result = await mcp.CallToolAsync(tool, args, null, null, Ct);
            Assert.True(result.IsError ?? false, "The tool must answer with an error result.");
            return string.Join("\n", result.Content.OfType<TextContentBlock>().Select(b => b.Text)) + JsonSerializer.Serialize(result.StructuredContent);
        }
        catch (McpException e)
        {
            return e.Message;
        }
    }

    // ---- DD73: the dev agent client newday-demo-data -----------------------------------------------------------

    [Fact]
    public async Task DD73_in_Testing_the_client_and_its_principal_exist_owned_by_the_accountant_and_a_second_seed_adds_nothing()
    {
        // [SCENARIO] DD73, Testing host; then the seed runs again (a restart on the same database).
        var database = await postgres.CreateDatabaseAsync();
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(database))
        {
            await AssertDemoClientAsync(first.App.Services, exists: true);
        }

        var audits = await CountAsync(database, "SELECT count(*) FROM audit_record");
        await using var second = await IdentityTestHost.StartOnDatabaseAsync(database);
        await AssertDemoClientAsync(second.App.Services, exists: true);
        Assert.Equal(audits, await CountAsync(database, "SELECT count(*) FROM audit_record"));
    }

    [Fact]
    public async Task DD73_in_Development_the_client_exists()
    {
        await using var host = await EntraHost.StartAsync(postgres, null, environment: "Development");
        await AssertDemoClientAsync(host.App.Services, exists: true);
    }

    [Fact]
    public async Task DD73_in_Staging_with_Seed_DemoData_the_client_does_not_exist()
    {
        await using var host = await EntraHost.StartAsync(postgres, null, extraArgs: [.. TestKeys.A.ToArgs(), "--Seed:DemoData=true"], environment: "Staging");
        await AssertDemoClientAsync(host.App.Services, exists: false);
    }

    [Fact]
    public async Task DD73_in_Production_the_client_does_not_exist()
    {
        using var entra = new FakeEntra();
        await using var host = await EntraHost.StartAsync(
            postgres, entra, extraArgs: [.. TestKeys.A.ToArgs(), "--Identity:WebRedirectUris:0=https://app.example.test/signin-callback"], environment: "Production");
        await AssertDemoClientAsync(host.App.Services, exists: false);
    }

    [Fact]
    public async Task DD73_the_client_s_ceiling_refuses_journal_post_and_vat_file_return()
    {
        // Its ceiling is the agent's commands of 1.4: a person-only or setup command is refused even with the scope.
        // The distribution's modules install journal.post (Ledger) and vat.file-return (TaxReturns), so the refusal is
        // the access check and not contract.unknown-command.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: [.. global::NewDay.Server.Distribution.Modules()]);
        // The scopes of the three commands as the catalog names them, so a refusal can only be the ceiling.
        var scopes = string.Join(' ', new[] { "journal.post", "vat.file-return", "customer.create" }.Select(c => ScopeCatalog.Default.ScopeFor(c) ?? throw new InvalidOperationException("No scope for " + c)).Distinct());
        var request = new AuthorizeRequest(DevTenant.DemoDataClientId, IdentityTestHost.NewMcpRedirect(), "openid " + scopes);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(host.Client), request, DevTenant.Accountant, consent: "accept");
        var tokens = await OAuthFlow.RedeemCodeAsync(host.Client, request, outcome.Code ?? throw new InvalidOperationException(outcome.ToString()));
        var token = tokens.RequireAccessToken();
        Assert.Equal(DevTenant.DemoDataAgentId.ToString("D"), (await host.MeAsync(token)).Subject);

        // Spec 3.8 E16: journal.post is refused by the ceiling (the token may hold ledger.post); vat.file-return by the
        // scope check, because the token never holds a scope accountant@dev cannot hold, and vat.file is one of those.
        foreach (var (command, expected) in new[] { ("journal.post", AccessErrorCodes.NotPermitted), ("vat.file-return", AccessErrorCodes.MissingScope) })
        {
            var body = new JsonObject { ["commandId"] = Guid.NewGuid(), ["provenance"] = new JsonObject { ["reason"] = "Ceiling test" } };
            using var response = await host.PostCommandAsync("/commands/" + command, token, DemoId, body.ToJsonString());
            var error = await ReadGatewayErrorAsync(response, HttpStatusCode.Forbidden);
            Assert.True(error.Code == expected, $"{command}: expected {expected}, got {error.Code} (token scopes: {tokens.Scope})");
        }

        Assert.Contains(ScopeCatalog.Default.ScopeFor("journal.post")!, tokens.Scopes);
        Assert.DoesNotContain(ScopeCatalog.Default.ScopeFor("vat.file-return")!, tokens.Scopes);

        var allowed = NewCustomer(Guid.NewGuid());
        allowed["provenance"] = new JsonObject { ["reason"] = "Ceiling test" };
        using var customer = await host.PostCommandAsync("/commands/customer.create", token, DemoId, allowed.ToJsonString());
        Assert.DoesNotContain(AccessErrorCodes.NotPermitted, await customer.Content.ReadAsStringAsync(Ct), StringComparison.Ordinal);
    }

    private static async Task AssertDemoClientAsync(IServiceProvider services, bool exists)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var clients = await db.Clients.Where(c => c.ClientId == DevTenant.DemoDataClientId).ToListAsync(Ct);
        var agents = await db.AgentPrincipals.Where(a => a.Id == DevTenant.DemoDataAgentId || a.ClientId == DevTenant.DemoDataClientId).ToListAsync(Ct);
        if (!exists)
        {
            Assert.Empty(clients);
            Assert.Empty(agents);
            return;
        }

        Assert.Single(clients);
        var agent = Assert.Single(agents);
        Assert.Equal(DevTenant.DemoDataAgentId, agent.Id);
        Assert.Equal(DevTenant.DemoDataClientId, agent.ClientId);
        Assert.Equal(DevTenant.AccountantPersonId, agent.OwnerPersonId);
        Assert.Equal(DevTenant.TenantId, agent.TenantId);
        Assert.True(agent.Active);
        Assert.DoesNotContain("journal.post", agent.Commands);
        Assert.Contains("bank-statement.import", agent.Commands);
        Assert.Contains("project-entry.record-time", agent.Commands);
    }

    private static async Task<long> CountAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return (long)(await command.ExecuteScalarAsync(Ct))!;
    }
}

/// <summary>DD74's naming half: the agent rows are shown as <c>newday-demo-data</c>, an AI agent, on behalf of the accountant.</summary>
public sealed class DemoAgentNameTests(SeededReadHost fixture) : IClassFixture<SeededReadHost>
{
    [Fact]
    public async Task DD74_the_demo_agent_is_named_by_its_client_and_acts_for_accountant_dev()
    {
        var path = ReadPaths.Principal.Replace("{id}", DevTenant.DemoDataAgentId.ToString("D"), StringComparison.Ordinal);
        var agent = Obj(await OkAsync(fixture.Host, path, fixture.Accountant, DemoId));

        Assert.Equal((DevTenant.DemoDataAgentId.ToString("D"), "agent", "newday-demo-data"), (Str(agent["id"]), Str(agent["kind"]), Str(agent["name"])));
        var owner = Obj(agent["onBehalfOf"]);
        Assert.Equal((DevTenant.AccountantPersonId.ToString("D"), "person", "accountant@dev"), (Str(owner["id"]), Str(owner["kind"]), Str(owner["email"])));
    }
}
