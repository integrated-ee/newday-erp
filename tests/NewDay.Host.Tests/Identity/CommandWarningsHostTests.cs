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
/// Spec <c>docs/specs/command-warnings.md</c> sections 5 and 6 on the real host with identity, the shipped sales modules
/// and the PostgreSQL kernel: a duplicate over REST and MCP carries the stored warnings (CW50–CW52), the activity log
/// lists them with <c>hasWarnings</c> for a person and an agent alike (CW44, CW53) and pages with the filter (CW45), the
/// history of the warned record shows them (CW46) and explain of a later posting without warnings shows none (CW47).
/// Each test has its own database. Needs Docker.
/// </summary>
public sealed class CommandWarningsHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post";

    private const string Registration = "10003241";

    /// <summary>C's VAT number as <see cref="ReadSurface.Customer"/> builds it.</summary>
    private const string VatOfC = "EE1" + Registration;

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000003240c1");

    private static readonly Guid CustomerD = new("00000000-0000-4000-8000-0000003240d1");

    private static readonly Guid CustomerE = new("00000000-0000-4000-8000-0000003240e1");

    /// <summary>The command id the pre-change cursor below names (see <see cref="CursorBeforeThisChange"/>).</summary>
    private static readonly Guid CursorCommand = new("00000000-0000-4000-8000-000000032445");

    /// <summary>
    /// An unfiltered activity cursor made by the kernel before this change (main at e009514,
    /// <c>ActivityLog.Cursor(company 0d000000-…-0000000000c1, ActivityQuery.All, 00000000-…-000000032445)</c>): decision 7
    /// keeps it valid.
    /// </summary>
    private const string CursorBeforeThisChange =
        "YTF8MGQwMDAwMDAwMDAwNDAwMDgwMDAwMDAwMDAwMDAwYzF8NmJiYzhhZDczYjJiMTE4OXwwMDAwMDAwMDAwMDA0MDAwODAwMDAwMDAwMDAzMjQ0NQ";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    /// <summary>The demo company with customer C (its VAT number <see cref="VatOfC"/>).</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: SalesModules());
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, Demo, global::NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, Customer(CustomerC, "Acme OÜ", Registration));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>D: "Saare Kala OÜ" with C's VAT number and no registration number.</summary>
    private static JsonObject D(Guid commandId, Guid? customerId = null) => new()
    {
        ["commandId"] = commandId,
        ["customerId"] = customerId ?? CustomerD,
        ["name"] = "Saare Kala OÜ",
        ["postingGroup"] = "DOMESTIC",
        ["vatTreatment"] = "domestic",
        ["vatNumber"] = VatOfC,
    };

    private static string Wire(IEnumerable<TypedError> warnings) => JsonSerializer.Serialize(warnings.ToArray(), ContractJson.Options);

    private static string Wire(JsonNode? warnings) => JsonSerializer.Serialize(JsonSerializer.Deserialize<TypedError[]>(Arr(warnings), ContractJson.Options), ContractJson.Options);

    private static async Task<string> NumberOfAsync(IdentityTestHost host, string token, Guid customer) =>
        Str(Obj(Obj(await OkAsync(host, "/records/customer/" + customer.ToString("D"), token, DemoId))["values"])["number"])!;

    /// <summary>The duplicate-VAT warning of section 5, naming C by number and id only.</summary>
    private static void AssertNamesC(TypedError warning, string numberOfC)
    {
        Assert.Equal(("customer.duplicate-vat-number", "vatNumber", "unique-vat-number"), (warning.Code, warning.Field, warning.Rule));
        Assert.Equal((numberOfC, CustomerC.ToString("D")), (warning.Args!["number"], warning.Args["customerId"]));
        Assert.Contains(numberOfC, warning.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Acme", warning.Message, StringComparison.Ordinal);
    }

    private static async Task<(HttpStatusCode Status, string Body)> PostRawAsync(IdentityTestHost host, string path, JsonObject body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static CommandResult Result(string body) => JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!;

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

    private static JsonObject Structured(CallToolResult result) =>
        Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));

    private static async Task<(JsonArray Rows, string? Next)> ActivityPageAsync(IdentityTestHost host, string token, string query)
    {
        var path = "/queries/activity.list" + query;
        using var response = await GetAsync(host, path, token, DemoId);
        var next = response.Headers.TryGetValues("X-Next-After", out var values) ? values.Single() : null;
        return (Arr(await OkBodyAsync(response, path)), next);
    }

    // --- CW50, CW51 REST ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CW50_CW51_REST_simulate_execute_and_the_duplicate_carry_the_same_warning()
    {
        // [SCENARIO] CW50, CW51
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var numberOfC = await NumberOfAsync(host, accountant, CustomerC);
        var commandId = Guid.NewGuid();

        var simulated = await PostRawAsync(host, "/commands/customer.create/simulate", D(commandId), accountant);
        var first = await PostRawAsync(host, "/commands/customer.create", D(commandId), accountant);
        var second = await PostRawAsync(host, "/commands/customer.create", D(commandId), accountant);

        Assert.True(simulated.Status == HttpStatusCode.OK, simulated.Body);
        Assert.True(first.Status == HttpStatusCode.OK, first.Body);
        Assert.True(second.Status == HttpStatusCode.OK, second.Body);
        var (sim, one, two) = (Result(simulated.Body), Result(first.Body), Result(second.Body));
        Assert.False(sim.Committed);
        Assert.Equal((true, false), (one.Committed, one.Duplicate));
        Assert.Equal((true, true), (two.Committed, two.Duplicate));
        AssertNamesC(Assert.Single(one.Warnings), numberOfC);
        Assert.Equal(Wire(one.Warnings), Wire(Assert.Single(one.Steps).Warnings));
        Assert.Equal(Wire(one.Warnings), Wire(two.Warnings));
        Assert.Equal(Wire(one.Warnings), Wire(Assert.Single(two.Steps).Warnings));
        Assert.Equal(Wire(one.Warnings), Wire(sim.Warnings));
        Assert.Equal(Wire(one.Warnings), Wire(Assert.Single(await kernel.FindAuditAsync(Tenant, [commandId], Ct)).Warnings));
    }

    // --- CW52, CW53 MCP and the activity log ----------------------------------------------------------------------------

    [Fact]
    public async Task CW52_CW53_the_agents_call_and_its_retry_carry_the_warning_and_the_person_sees_it_in_the_activity_log()
    {
        // [SCENARIO] CW52, CW53
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var numberOfC = await NumberOfAsync(host, accountant, CustomerC);
        await using var mcp = await ConnectMcpAsync(host, agent);
        var commandId = Guid.NewGuid();

        var first = await CallAsync(mcp, "customer_create", Because(D(commandId), "Customer from the signed contract"));
        var second = await CallAsync(mcp, "customer_create", Because(D(commandId), "Customer from the signed contract"));

        Assert.False(first.IsError ?? false, Text(first));
        Assert.False(second.IsError ?? false, Text(second));
        var (one, two) = (Structured(first), Structured(second));
        Assert.Equal((false, true), (one["duplicate"]!.GetValue<bool>(), two["duplicate"]!.GetValue<bool>()));
        var warning = Assert.Single(JsonSerializer.Deserialize<TypedError[]>(Arr(one["warnings"]), ContractJson.Options)!);
        AssertNamesC(warning, numberOfC);
        Assert.Equal(Wire(one["warnings"]), Wire(two["warnings"]));
        foreach (var text in new[] { Text(first), Text(second) })
        {
            Assert.Contains("customer.duplicate-vat-number", text, StringComparison.Ordinal);
            Assert.Contains(warning.Message, text, StringComparison.Ordinal);
        }

        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [commandId], Ct));
        Assert.Equal(ActorKind.Agent, audit.Actor.Kind);
        Assert.Equal(Wire(one["warnings"]), Wire(audit.Warnings));

        // CW53: the person reads the agent's row.
        var (rows, _) = await ActivityPageAsync(host, accountant, "?limit=500");
        var row = Obj(Assert.Single(rows, r => Str(Obj(r)["id"]) == commandId.ToString("D")));
        Assert.Equal("agent", Str(row["actorKind"]));
        Assert.True(row["hasWarnings"]!.GetValue<bool>());
        Assert.Equal(Wire(one["warnings"]), Wire(row["warnings"]));
        Assert.Equal("Customer from the signed contract", Str(row["reason"]));
    }

    // --- CW44, CW45 the filter and paging -------------------------------------------------------------------------------

    [Fact]
    public async Task CW44_hasWarnings_lists_Ds_create_for_a_person_and_an_agent_alike_and_false_lists_Cs_not_Ds()
    {
        // [SCENARIO] CW44
        var (host, _) = await StartAsync();
        await using var __ = host;
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        var create = await PostCommandAsync(host, accountant, "customer.create", D(Guid.NewGuid()), DemoId);
        var dId = create.Steps[0].CommandId.ToString("D");

        var asPerson = (await ActivityPageAsync(host, accountant, "?hasWarnings=true&limit=500")).Rows;
        var asAgent = (await ActivityPageAsync(host, agent, "?hasWarnings=true&limit=500")).Rows;
        var without = (await ActivityPageAsync(host, accountant, "?hasWarnings=false&limit=500")).Rows;

        var row = Obj(Assert.Single(asPerson));
        Assert.Equal((dId, "customer.create"), (Str(row["id"]), Str(row["command"])));
        Assert.True(row["hasWarnings"]!.GetValue<bool>());
        Assert.Equal(Wire(create.Warnings), Wire(row["warnings"]));
        // Decision 6: warnings reach every reader alike. Reasons and source labels stay with people (design rule 7), so
        // the rows are compared on what decision 6 covers, not whole.
        static string WarningView(JsonArray rows) => string.Join("\n", rows.Select(r => Obj(r)).Select(r =>
            $"{Str(r["id"])}|{Str(r["command"])}|{r["hasWarnings"]!.GetValue<bool>()}|{Wire(r["warnings"])}"));
        Assert.Single(asAgent);
        Assert.Equal(WarningView(asPerson), WarningView(asAgent));
        Assert.DoesNotContain(without, r => Str(Obj(r)["id"]) == dId);
        var cRow = Obj(Assert.Single(without, r => Str(Obj(r)["record"]) == "customer/" + CustomerC.ToString("D")));
        Assert.False(cRow["hasWarnings"]!.GetValue<bool>());
        Assert.Empty(Arr(cRow["warnings"]));
        Assert.All(without, r => Assert.False(Obj(r)["hasWarnings"]!.GetValue<bool>()));
    }

    [Fact]
    public async Task CW45_a_filtered_cursor_is_refused_without_the_filter_and_a_cursor_made_before_this_change_continues()
    {
        // [SCENARIO] CW45: two warned creates (D and E), so the filtered page of one has a next cursor.
        var (host, _) = await StartAsync();
        await using var __ = host;
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        await PostCommandAsync(host, accountant, "customer.create", D(CursorCommand), DemoId);
        await PostCommandAsync(host, accountant, "customer.create", D(Guid.NewGuid(), CustomerE), DemoId);

        var (page, next) = await ActivityPageAsync(host, accountant, "?hasWarnings=true&limit=1");
        Assert.Single(page);
        Assert.NotNull(next);

        var refused = await RefusedAsync(host, "/queries/activity.list?limit=1&after=" + Uri.EscapeDataString(next!), accountant, DemoId, HttpStatusCode.BadRequest);
        Assert.Equal("query.invalid-paging", refused.Code);

        var (continued, _) = await ActivityPageAsync(host, accountant, "?limit=500&after=" + Uri.EscapeDataString(CursorBeforeThisChange));
        var (all, _) = await ActivityPageAsync(host, accountant, "?limit=500");
        var ids = all.Select(r => Str(Obj(r)["id"])).ToArray();
        var afterCursor = ids.SkipWhile(id => id != CursorCommand.ToString("D")).Skip(1).ToArray();
        Assert.NotEmpty(afterCursor);
        Assert.Equal(afterCursor, continued.Select(r => Str(Obj(r)["id"])).ToArray());
    }

    // --- CW46, CW47 history and explain ---------------------------------------------------------------------------------

    [Fact]
    public async Task CW46_CW47_Ds_history_shows_the_warning_and_explaining_its_invoice_shows_none()
    {
        // [SCENARIO] CW46, CW47
        var (host, kernel) = await StartAsync();
        await using var _ = host;
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var create = await PostCommandAsync(host, accountant, "customer.create", D(Guid.NewGuid()), DemoId);
        var invoice = await kernel.ExecuteAsync(Seed(Demo), CommandPlan.Of(V1Invoice(CustomerD)), Ct);
        Assert.True(invoice.Committed, KernelJson.Canonical(invoice.Errors));
        Assert.Empty(invoice.Warnings);
        var invoiceNo = Assert.Single(invoice.Numbers).Value;

        // The history path is the record's stream key (it includes the company), as SliceOneHardeningTests reads it.
        var recordOfD = Obj(await OkAsync(host, "/records/customer/" + CustomerD.ToString("D"), accountant, DemoId));
        var changes = Arr(Obj(await OkAsync(host, "/history/" + Str(recordOfD["stream"]), accountant, DemoId))["changes"]);

        var change = Obj(Assert.Single(changes));
        Assert.Equal(Wire(create.Warnings), Wire(change["warnings"]));
        Assert.Single(Arr(change["warnings"]));

        using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.ExplainPath)
        {
            Content = new StringContent(new JsonObject { ["target"] = new JsonObject { ["kind"] = "document", ["documentNo"] = invoiceNo } }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accountant);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        var explanation = Obj(await OkBodyAsync(response, "POST /explain"));

        var entries = Arr(explanation["entries"]);
        Assert.NotEmpty(entries);
        Assert.All(entries, e =>
        {
            var command = Obj(Obj(e)["command"]);
            Assert.Equal("sales.post-invoice", Str(command["command"]));
            Assert.Empty(Arr(command["warnings"]));
        });
    }
}
