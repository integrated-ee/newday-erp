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
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec purchases P53 and #60's done-when end to end, on the real host with identity and the PostgreSQL kernel:
/// Claude, connected over MCP as the accountant's agent principal (scopes vendor.write and purchase.post), simulates
/// vendor V's invoice and gets the journal lines and the PI number preview with nothing written; and the same agent
/// cannot confirm a vendor's bank account change, while the accountant signed in to the web app (a person) can. The
/// actor kind comes from the authenticated session, never from the request. Needs Docker.
/// </summary>
public sealed class PurchaseMcpTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantAgentScopes = "openid vendor.write purchase.post";

    private const string AccountantWebScopes = "openid customer.write sales.post vendor.write purchase.post";

    private const string IbanA = "EE382200221020145685";

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        new CompanyId(DevTenant.DemoCompanyId),
        new Actor("seed", ActorKind.System));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>"Vendor V's invoice of 100.00 at 24% to 4100" as the agent would send it.</summary>
    private static JsonObject InvoiceInput(Guid commandId) => new()
    {
        ["commandId"] = commandId,
        ["vendorId"] = VendorV,
        ["vendorInvoiceNo"] = "A-2001",
        ["documentDate"] = "2026-11-03",
        ["postingDate"] = "2026-11-05",
        ["lines"] = new JsonArray(new JsonObject
        {
            ["description"] = "Office supplies",
            ["quantity"] = 1,
            ["unitPrice"] = 100,
            ["account"] = "4100",
            ["taxCategory"] = "STANDARD",
        }),
    };

    [Fact]
    public async Task P53_simulate_over_mcp_returns_the_purchase_invoice_lines_and_PI_1_and_writes_nothing()
    {
        // [SCENARIO] P53: 100.00 to 4100, 24.00 input VAT on 1310, 124.00 owed to vendor V on 2100, previewed as PI-1;
        // a simulation commits nothing and draws no number.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var token = await host.SignInMcpAsync(DevTenant.Accountant, AccountantAgentScopes);
            await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());
            var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToArray();
            Assert.Contains("purchase_post_invoice", tools);
            Assert.Contains("vendor_create", tools);

            var call = await CallAsync(mcp, MetaTools.Simulate, new JsonObject
            {
                ["steps"] = new JsonArray(new JsonObject { ["command"] = "purchase.post-invoice", ["input"] = InvoiceInput(Guid.NewGuid()) }),
            });

            Assert.False(call.IsError == true, $"simulate must succeed; got {Text(call)}");
            var preview = Result(call);
            Assert.Equal(ExecutionMode.Simulate, preview.Mode);
            Assert.False(preview.Committed, "A simulation never commits.");
            var step = Assert.Single(preview.Steps);
            var entry = Assert.Single(step.JournalEntries);
            Assert.Equal(
                new[] { ("2100", -124.00m), ("4100", 100.00m), ("1310", 24.00m) },
                entry.Lines.Select(l => (l.Account, l.Amount)).ToArray());
            Assert.Equal("PI-1", entry.DocumentNo);
            Assert.Equal("PI-1", Assert.Single(step.Numbers).Value);

            Assert.Empty(await kernel.ReadJournalAsync(Ct));
            Assert.Equal(0L, await kernel.LastSequenceAsync(new CompanyId(DevTenant.DemoCompanyId), PurchaseNumberSeries.Invoice, Ct));
        }
    }

    [Fact]
    public async Task P13_the_mcp_agent_cannot_confirm_a_bank_account_change_but_the_signed_in_accountant_can()
    {
        // [SCENARIO] #60 done-when on the real surface: an agent read "our IBAN changed" and may propose it, but its
        // confirmation is refused with vendor.bank-account-change-needs-person and nothing is saved - even though the
        // agent acts for the accountant. The accountant confirming in the web app (a person) makes it take effect.
        var (host, kernel) = await StartSeededAsync(bankAccounts: [new VendorBankAccount(IbanA)]);
        await using (host)
        {
            var agent = await host.SignInMcpAsync(DevTenant.Accountant, AccountantAgentScopes);
            await using var mcp = await ConnectMcpAsync(host, agent.RequireAccessToken());

            var refused = await CallAsync(mcp, "vendor_confirm_bank_account_change", new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["vendorId"] = VendorV,
                ["expectedVersion"] = 1,
            });

            var body = Structured(refused);
            Assert.True(refused.IsError == true, $"The agent's confirmation must be refused; got {Text(refused)}");
            Assert.NotEqual(true, body["committed"]?.GetValue<bool>());
            Assert.Contains(PurchaseErrors.VendorBankAccountChangeNeedsPerson, ErrorCodes(body));
            var unchanged = await VendorAsync(kernel);
            Assert.Equal(1L, unchanged.Version);
            Assert.Empty(unchanged.BankAccounts);
            Assert.Equal(IbanA, Assert.Single(unchanged.PendingBankAccounts!).Iban);

            // #215 (spec bank B84, B98): another person put the callback phone on file and called the vendor back; the
            // accountant, just signed in on the web, confirms. The token's auth_time reaches the command context as
            // SignedInAt; without it the kernel would refuse the step-up command with kernel.recent-sign-in-required.
            var caller = new CommandContext(
                new TenantId(DevTenant.TenantId),
                new CompanyId(DevTenant.DemoCompanyId),
                new Actor("another-person", ActorKind.Person),
                SignedInAt: DateTimeOffset.UtcNow);
            foreach (var command in new Command[]
            {
                new SetVendorCallbackPhone(Guid.NewGuid(), VendorV, "+372 5555 0101"),
                new RecordVendorBankAccountCallback(Guid.NewGuid(), VendorV, 1, "+37255550101", DateTimeOffset.UtcNow, CallbackOutcome.Confirmed),
            })
            {
                var given = await kernel.ExecuteAsync(caller, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, "Test setup: " + KernelJson.Canonical(given.Errors));
            }

            var person = (await host.SignInWebAsync(DevTenant.Accountant, AccountantWebScopes)).RequireAccessToken();
            var confirmed = await ReadSurface.PostCommandAsync(
                host,
                person,
                "vendor.confirm-bank-account-change",
                new JsonObject { ["commandId"] = Guid.NewGuid(), ["vendorId"] = VendorV, ["expectedVersion"] = 1 },
                DevTenant.DemoCompanyId.ToString("D"));

            Assert.True(confirmed.Committed);
            var vendor = await VendorAsync(kernel);
            Assert.Equal(2L, vendor.Version);
            Assert.Equal(IbanA, Assert.Single(vendor.BankAccounts).Iban);
            Assert.Null(vendor.PendingBankAccounts);
        }
    }

    private static async Task<VendorState> VendorAsync(PostgresKernel kernel)
    {
        var versions = await kernel.ReadRecordVersionsAsync(new TenantId(DevTenant.TenantId), PurchaseStreams.Vendor(new CompanyId(DevTenant.DemoCompanyId), VendorV), Ct);
        return Assert.IsType<VendorState>(versions.OrderBy(v => v.Version).Last().State);
    }

    /// <summary>The host on a fresh database with the demo company (current pack applied, 2026 open) and vendor V (DOMESTIC, 14 days).</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartSeededAsync(IReadOnlyList<VendorBankAccount>? bankAccounts = null)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            var vendor = await kernel.ExecuteAsync(
                Seed,
                CommandPlan.Of(new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", bankAccounts, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)),
                Ct);
            Assert.True(vendor.Committed && vendor.Succeeded, "Test setup: vendor V must be created; got " + KernelJson.Canonical(vendor.Errors));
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

    private static JsonObject Structured(CallToolResult result) =>
        JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
        ?? throw new InvalidOperationException($"The tool result has no structured content: {Text(result)}");

    private static List<string> ErrorCodes(JsonObject body) =>
        (body["errors"] as JsonArray ?? []).Select(e => e?["code"]?.GetValue<string>() ?? "").ToList();

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));
}
