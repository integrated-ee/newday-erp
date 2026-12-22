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
using NewDay.Kernel.Postgres;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md on the real host with identity, the shipped sales modules and the
/// PostgreSQL kernel: PV9 and PV10 (sources must exist in the caller's company), PV27 (the accountant's MCP agent needs a
/// reason, and the reason reaches the audit), PV50 (the admin's <c>period.reopen</c> over REST needs a reason) and PV70
/// (the activity log lists the agent's command with its reason and sources, for whom it acted, and the record it
/// changed). Each test has its own database. Needs Docker.
/// </summary>
public sealed class ProvenanceHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000003680c1");

    private static readonly Guid CustomerD = new("00000000-0000-4000-8000-0000003680d1");

    private static readonly DateOnly October = new(2026, 10, 1);

    /// <summary>A second company of the dev tenant (the admin's tenant-wide role covers it; the accountant has none).</summary>
    private static readonly Guid Aurora = new("0d000000-0000-4000-8000-0000000368e2");

    /// <summary>The demo company with customer C; Aurora AS with customer D (another company of the tenant).</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(CustomerC, "Põhja Puit OÜ", "10003681"));
            await GivenAsync(kernel, Aurora, CompanyPlan(Aurora, "Aurora AS", "10003689"));
            await GivenAsync(kernel, Aurora, Customer(CustomerD, "Delta AS", "10003682"));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static JsonObject NewCustomer(Guid commandId, Guid customerId, JsonObject? provenance = null)
    {
        var input = new JsonObject
        {
            ["commandId"] = commandId,
            ["customerId"] = customerId,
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

    private static JsonObject Provenance(string reason, params (string Kind, string Id)[] sources) => new()
    {
        ["reason"] = reason,
        ["sources"] = new JsonArray([.. sources.Select(s => (JsonNode)new JsonObject { ["kind"] = s.Kind, ["id"] = s.Id })]),
    };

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

    /// <summary>The typed errors of a tool result: a command result's or an error response's <c>errors</c>.</summary>
    private static TypedError[] Errors(CallToolResult result)
    {
        var node = JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject;
        Assert.True(node is not null, "The tool result must carry structured content: " + Text(result));
        return JsonSerializer.Deserialize<TypedError[]>(node["errors"], ContractJson.Options) ?? [];
    }

    private static async Task<HttpResponseMessage> PostAsync(IdentityTestHost host, string path, JsonObject body, string token, string company)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        return await host.Client.SendAsync(request, Ct);
    }

    [Fact]
    public async Task PV27_the_accountants_agent_is_refused_without_a_reason_and_with_one_the_audit_keeps_it()
    {
        // [SCENARIO] PV27: decision 1 end to end over MCP. Nothing is created by the refused call.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, token);
        var refusedId = Guid.NewGuid();
        var committedId = Guid.NewGuid();

        var refused = await CallAsync(mcp, "customer_create", NewCustomer(refusedId, Guid.NewGuid()));
        var committed = await CallAsync(mcp, "customer_create", NewCustomer(committedId, Guid.NewGuid(), Provenance("New customer from the signed contract")));

        Assert.True(refused.IsError, "Without a reason the agent's command is refused.");
        var error = Assert.Single(Errors(refused));
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "agent-reason"), (error.Code, error.Field, error.Rule));
        Assert.Empty(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [refusedId], Ct));
        Assert.False(committed.IsError ?? false, Text(committed));
        var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [committedId], Ct));
        Assert.Equal("New customer from the signed contract", audit.Provenance.Reason);
        Assert.Equal((ActorKind.Agent, DevTenant.AccountantPersonId.ToString("D")), (audit.Actor.Kind, audit.OnBehalfOf?.Id));
        Assert.False(audit.Provenance.Vouched);
    }

    [Fact]
    public async Task PV9_PV10_sources_must_exist_in_the_callers_company_in_execute_and_simulate()
    {
        // [SCENARIO] PV9, PV10: C (this company) is accepted; D (another company) and a random id are refused alike, so
        // a source never reveals what another company holds; the same source twice is refused.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, token);
        var accepted = Guid.NewGuid();

        var ok = await CallAsync(mcp, "customer_create", NewCustomer(accepted, Guid.NewGuid(), Provenance("Same group as C", ("customer", CustomerC.ToString("D")))));
        Assert.False(ok.IsError ?? false, Text(ok));
        Assert.Equal(
            [new SourceReference("customer", CustomerC.ToString("D"))],
            Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [accepted], Ct)).Provenance.Sources);

        foreach (var other in new[] { CustomerD, Guid.NewGuid() })
        {
            var input = NewCustomer(Guid.NewGuid(), Guid.NewGuid(), Provenance("Same group", ("customer", other.ToString("D"))));
            var executed = await CallAsync(mcp, "customer_create", input);
            var simulated = await CallAsync(mcp, MetaTools.Simulate, new JsonObject
            {
                ["steps"] = new JsonArray(new JsonObject { ["command"] = "customer.create", ["input"] = NewCustomer(Guid.NewGuid(), Guid.NewGuid()) }),
                ["provenance"] = Provenance("Same group", ("customer", other.ToString("D"))),
            });

            foreach (var result in new[] { executed, simulated })
            {
                Assert.True(result.IsError, "An unknown source is refused.");
                var error = Assert.Single(Errors(result));
                Assert.Equal(("provenance.unknown-source", "provenance.sources[0].id"), (error.Code, error.Field));
                Assert.DoesNotContain("Delta", error.Message, StringComparison.Ordinal);
            }
        }

        var twice = await CallAsync(mcp, "customer_create", NewCustomer(Guid.NewGuid(), Guid.NewGuid(), Provenance("Twice", ("customer", CustomerC.ToString("D")), ("customer", CustomerC.ToString("D")))));
        var duplicate = Assert.Single(Errors(twice));
        Assert.Equal(("provenance.duplicate-source", "provenance.sources[1]"), (duplicate.Code, duplicate.Field));
    }

    [Fact]
    public async Task PV50_the_admin_reopening_a_period_over_rest_must_give_a_reason()
    {
        // [SCENARIO] PV50: period.reopen is [RequiresReason]; the refusal is a 422 command result naming the field.
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        await GivenAsync(kernel, Demo, new ClosePeriod(Guid.NewGuid(), October));
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var reopenId = Guid.NewGuid();

        using var refused = await PostAsync(host, "/commands/period.reopen", new JsonObject { ["commandId"] = Guid.NewGuid(), ["start"] = "2026-10-01" }, admin, DemoId);
        using var committed = await PostAsync(
            host,
            "/commands/period.reopen",
            new JsonObject { ["commandId"] = reopenId, ["start"] = "2026-10-01", ["provenance"] = new JsonObject { ["reason"] = "Late supplier invoice for October" } },
            admin,
            DemoId);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.StatusCode);
        var result = JsonSerializer.Deserialize<CommandResult>(await refused.Content.ReadAsStringAsync(Ct), ContractJson.Options)!;
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "requires-reason"), (error.Code, error.Field, error.Rule));
        Assert.Equal(HttpStatusCode.OK, committed.StatusCode);
        Assert.Equal("Late supplier invoice for October", Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [reopenId], Ct)).Provenance.Reason);
    }

    [Fact]
    public async Task PV70_the_activity_log_shows_the_agents_command_for_the_accountant_with_reason_sources_and_record()
    {
        // [SCENARIO] PV70 on PostgreSQL: a person reads the agent's row with its reason and sources; the record column
        // names the customer it created; the seed's rows are the system's.
        var (host, kernel) = await StartAsync();
        await using var __ = host;

        // The newest row of the log must be the agent's. The number series index writes in Demo after StartAsync created it,
        // on a slow runner seconds later (#956), so it has run before the agent's command.
        await NumberSeriesIndexWait.IndexedAsync(kernel, new TenantId(DevTenant.TenantId), Demo, Aurora);
        var agentToken = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectMcpAsync(host, agentToken);
        var created = Guid.NewGuid();
        var commandId = Guid.NewGuid();
        var call = await CallAsync(mcp, "customer_create", NewCustomer(commandId, created, Provenance("New customer from the signed contract", ("customer", CustomerC.ToString("D")))));
        Assert.False(call.IsError ?? false, Text(call));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

        var agentRows = Arr(await OkAsync(host, "/queries/activity.list?actorKind=agent", accountant, DemoId));
        var all = Arr(await OkAsync(host, "/queries/activity.list?limit=500", accountant, DemoId));

        var row = Obj(Assert.Single(agentRows));
        Assert.Equal(commandId.ToString("D"), Str(row["id"]));
        Assert.Equal("customer.create", Str(row["command"]));
        Assert.Equal(DevTenant.McpAgentId.ToString("D"), Str(row["actorId"]));
        Assert.Equal(DevTenant.AccountantPersonId.ToString("D"), Str(row["onBehalfOfId"]));
        Assert.Equal("New customer from the signed contract", Str(row["reason"]));
        // Sources are objects {kind, id, label} (agent-redaction decision 6); the web renders "{kind}:{id} ({label})".
        var source = Obj(Assert.Single(Arr(row["sources"])));
        Assert.Equal(("customer", CustomerC.ToString("D")), (Str(source["kind"]), Str(source["id"])));
        Assert.Equal("customer/" + created.ToString("D"), Str(row["record"]));
        Assert.Equal(commandId.ToString("D"), Str(Obj(all[0])["id"]));
        // The seed's own rows: the number series index's row is the system's too, and is always there now (#956).
        Assert.Contains(all, r => Str(Obj(r)["actorKind"]) == "system" && Str(Obj(r)["actorId"]) == "seed");
        Assert.DoesNotContain(all, r => Str(Obj(r)["record"]) == "customer/" + CustomerD.ToString("D"));
    }

    [Fact]
    public async Task PV97_an_agents_statement_upload_needs_its_own_reason_and_the_audit_keeps_it()
    {
        // [SCENARIO] PV97 (review): the canned "Bank statement upload" no longer satisfies the agent rule.
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: BankDownloadTests.Modules());
        var kernel = KernelOf(host);
        await BankDownloadTests.SeedWithFileAsync(kernel);
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, "openid payment.post")).RequireAccessToken();
        var before = (await kernel.FindActivityAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new ActivityQuery { CommandName = "bank-statement.import" }, 50, null, Ct)).Entries.Count;

        using (var refused = await UploadStatementAsync(host, agent, "LHV-PV97-1", reason: null))
        {
            var error = await ErrorAsync(refused, HttpStatusCode.BadRequest);
            Assert.Equal((KernelErrorCodes.ReasonRequired, "reason", "agent-reason"), (error.Code, error.Field, error.Rule));
        }

        Assert.Equal(before, (await kernel.FindActivityAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new ActivityQuery { CommandName = "bank-statement.import" }, 50, null, Ct)).Entries.Count);

        using (var imported = await UploadStatementAsync(host, agent, "LHV-PV97-2", reason: "Statement from the bank portal"))
        {
            var body = await imported.Content.ReadAsStringAsync(Ct);
            Assert.True(imported.StatusCode == HttpStatusCode.OK, body);
        }

        var import = (await kernel.FindActivityAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new ActivityQuery { CommandName = "bank-statement.import", ActorKind = ActorKind.Agent }, 50, null, Ct)).Entries;
        var audit = Assert.Single(import).Audit;
        Assert.Equal("Statement from the bank portal", audit.Provenance.Reason);
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == "file");
    }

    private static async Task<HttpResponseMessage> UploadStatementAsync(IdentityTestHost host, string token, string statementId, string? reason)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(Encoding.UTF8.GetBytes(Camt(statementId)));
        part.Headers.ContentType = new MediaTypeHeaderValue("application/xml");
        content.Add(part, "file", "statement.xml");
        if (reason is not null)
        {
            content.Add(new StringContent(reason), "reason");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, "/bank/statements") { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await host.Client.SendAsync(request, Ct);
    }

    /// <summary>A camt.053 statement of the seeded LHV account with one entry.</summary>
    private static string Camt(string statementId) =>
        $$"""
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-{{statementId}}</MsgId><CreDtTm>2026-11-21T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>{{statementId}}</Id>
              <FrToDt><FrDtTm>2026-11-21T00:00:00</FrDtTm><ToDtTm>2026-11-21T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-21</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-21</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-21</Dt></BookgDt><AcctSvcrRef>{{statementId}}-F1</AcctSvcrRef>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """;
}
