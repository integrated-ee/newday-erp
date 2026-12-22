using System.Net.Http.Headers;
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
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Slice 1 spec M2 and M3 end to end: Claude, connected through MCP as the accountant's agent principal
/// (scopes customer.write and sales.post), simulates and then posts an invoice to customer C for 2 hours
/// of consulting at 80 EUR in the seeded demo company, on the real host with identity and the PostgreSQL
/// kernel. Needs Docker.
/// </summary>
public sealed class SalesMcpTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantAgentScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        new CompanyId(DevTenant.DemoCompanyId),
        new Actor("seed", ActorKind.System));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>"2 hours of consulting at 80 €" as the agent would send it.</summary>
    private static JsonObject InvoiceInput(Guid commandId) => new()
    {
        ["commandId"] = commandId,
        ["customerId"] = CustomerC,
        ["postingDate"] = "2026-11-05",
        ["lines"] = new JsonArray(new JsonObject
        {
            ["description"] = "Consulting",
            ["quantity"] = 2,
            ["unitPrice"] = 80,
            ["productGroup"] = "SERVICES",
            ["taxCategory"] = "STANDARD",
        }),
    };

    [Fact]
    public async Task M2_simulate_over_mcp_returns_the_invoice_lines_and_SI_1_and_writes_nothing()
    {
        // [SCENARIO] M2: 2 x 80.00 = 160.00 revenue, 38.40 VAT, 198.40 receivable, under the previewed number
        // SI-1; a simulation commits nothing and draws no number.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var token = await host.SignInMcpAsync(DevTenant.Accountant, AccountantAgentScopes);
            await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

            var call = await CallAsync(mcp, MetaTools.Simulate, new JsonObject
            {
                ["steps"] = new JsonArray(new JsonObject { ["command"] = "sales.post-invoice", ["input"] = InvoiceInput(Guid.NewGuid()) }),
            });

            Assert.False(call.IsError == true, $"simulate must succeed; got {Text(call)}");
            var preview = Result(call);
            Assert.Equal(ExecutionMode.Simulate, preview.Mode);
            Assert.False(preview.Committed, "A simulation never commits.");
            var step = Assert.Single(preview.Steps);
            var entry = Assert.Single(step.JournalEntries);
            Assert.Equal(
                new[] { ("1200", 198.40m), ("3000", -160.00m), ("2410", -38.40m) },
                entry.Lines.Select(l => (l.Account, l.Amount)).ToArray());
            Assert.Equal("SI-1", entry.DocumentNo);
            Assert.Equal("SI-1", Assert.Single(step.Numbers).Value);

            Assert.Empty(await kernel.ReadJournalAsync(Ct));
            Assert.Equal(0L, await kernel.LastSequenceAsync(new CompanyId(DevTenant.DemoCompanyId), "SI", Ct));
        }
    }

    [Fact]
    public async Task M3_posting_over_mcp_commits_SI_1_and_the_audit_names_the_agent_and_the_accountant_it_acted_for()
    {
        // [SCENARIO] M3: the invoice is posted, and explain shows the command was run by the MCP agent
        // principal on behalf of accountant@dev: who did it and for whom, both on record.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var token = await host.SignInMcpAsync(DevTenant.Accountant, AccountantAgentScopes);
            await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());
            var commandId = Guid.NewGuid();

            var call = await CallAsync(mcp, "sales_post_invoice", InvoiceInput(commandId));

            Assert.False(call.IsError == true, $"sales_post_invoice must execute; got {Text(call)}");
            var committed = Result(call);
            Assert.True(committed.Committed, "Calling the command tool commits.");
            Assert.Equal("SI-1", Assert.Single(Assert.Single(committed.Steps).Numbers).Value);
            Assert.Equal("SI-1", Assert.Single(await kernel.ReadJournalAsync(Ct)).Entry.DocumentNo);

            var explanation = await new ExplainService(kernel.Catalog, kernel).ExplainAsync(Seed, new NewDay.Kernel.ExplainRequest(new DocumentTarget("SI-1")), Ct);
            Assert.NotNull(explanation);
            var trace = Assert.Single(explanation.Entries).Command;
            Assert.Equal(commandId, trace.CommandId);
            Assert.Equal("sales.post-invoice", trace.CommandName);
            Assert.Equal(new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), trace.Actor);
            Assert.Equal(new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person), trace.OnBehalfOf);

            var audit = Assert.Single(await kernel.FindAuditAsync(new TenantId(DevTenant.TenantId), [commandId], Ct));
            Assert.Equal(new CompanyId(DevTenant.DemoCompanyId), audit.Company);
            Assert.Equal(new Actor(DevTenant.McpAgentId.ToString("D"), ActorKind.Agent), audit.Actor);
            Assert.Equal(new Actor(DevTenant.AccountantPersonId.ToString("D"), ActorKind.Person), audit.OnBehalfOf);
        }
    }

    /// <summary>The host on a fresh database with the demo company (pack applied, 2026 open) and customer C (DOMESTIC, 14 days).</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartSeededAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            var customer = await kernel.ExecuteAsync(
                Seed, CommandPlan.Of(new NewDay.Modules.Sales.CreateCustomer(Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)), Ct);
            Assert.True(customer.Committed && customer.Succeeded, "Test setup: customer C must be created; got " + KernelJson.Canonical(customer.Errors));
            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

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

    private static CommandResult Result(CallToolResult result) =>
        JsonSerializer.Deserialize<CommandResult>(JsonSerializer.SerializeToNode(result.StructuredContent), ContractJson.Options)
        ?? throw new InvalidOperationException($"The tool result has no structured content: {Text(result)}");

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
}
