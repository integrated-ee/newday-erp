using System.Globalization;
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
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/slice-2/payments.md §6 Y78 (#277, ADR 0044): Y74 on the host (its own database, the demo company): C's
/// SI-1 of 124.00 USD at 0.92, 124.00 USD received on 20 Nov at 0.95 applying SI-1, with the realised gains account set
/// to the bank account 1020, so the payment entry and the exchange entry both have a line on 1020 and the bank and the
/// party control account. The MCP <c>explain</c> tool (<c>kind: line</c>) and <c>POST /explain</c>, as the same
/// accountant, on both 1020 lines: the same facts in the same order on both surfaces, each entry carrying its
/// <c>kind</c>, the payment line without <c>settlement.*</c> facts and the exchange line without <c>payment.*</c> facts
/// (API/MCP parity as E35). Real host with identity on the PostgreSQL kernel. Needs Docker.
/// </summary>
public sealed class PaymentEntryKindExplainSurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantScopes = "openid customer.write sales.post";

    private const string Usd = "USD";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly CompanyId Company = new(DevTenant.DemoCompanyId);

    private static readonly string DemoCompany = DevTenant.DemoCompanyId.ToString("D");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        Company,
        new Actor("seed", ActorKind.System));

    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Y78_mcp_and_rest_explain_both_1020_lines_of_Y74_with_the_same_facts_and_each_entry_carries_its_kind()
    {
        // [SCENARIO] Y78: "Both surfaces return Y74's facts in the same order, with equal code, label, value and source on
        // every fact. Each ExplainedEntryOutcome carries its kind. The payment line has no settlement.* fact and the
        // exchange line has no payment.* fact."
        var host = await StartY74Async();
        await using (host)
        {
            await using var mcp = await ConnectAgentAsync(host);
            var rest = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();

            // The entries of PR-1, told apart by their receivables line (the payment's −117.80, the exchange's +3.72), not by kind.
            var document = await McpExplainAsync(mcp, new JsonObject { ["kind"] = "document", ["documentNo"] = "PR-1" });
            var entries = Arr(document["entries"]).Select(Obj).ToArray();
            var payment = Assert.Single(entries, e => HasLine(e, EstonianAccounts.Receivables, -117.80m));
            var exchange = Assert.Single(entries, e => HasLine(e, EstonianAccounts.Receivables, 3.72m));
            var paymentBank = (Seq(payment), IndexOf(payment, EstonianAccounts.Bank, 117.80m));
            var exchangeBank = (Seq(exchange), IndexOf(exchange, EstonianAccounts.Bank, -3.72m));

            // The document target already carries each entry's kind.
            Assert.Equal("payments.payment", KindOf(payment));
            Assert.Equal("payments.exchange-difference", KindOf(exchange));

            foreach (var (target, kind) in new[] { (paymentBank, "payments.payment"), (exchangeBank, "payments.exchange-difference") })
            {
                var overMcp = await McpExplainAsync(mcp, LineTarget(target.Item1, target.Item2));
                var overRest = await RestExplainAsync(host, rest, LineTarget(target.Item1, target.Item2));

                Assert.Equal(kind, KindOf(Obj(Assert.Single(Arr(overMcp["entries"])))));
                Assert.Equal(kind, KindOf(Obj(Assert.Single(Arr(overRest["entries"])))));
                var mcpLine = Line(overMcp);
                var restLine = Line(overRest);
                Assert.Equal((Str(mcpLine["account"]), Num(mcpLine["amount"])), (Str(restLine["account"]), Num(restLine["amount"])));
                Assert.Equal(Facts(mcpLine), Facts(restLine));
                Assert.All(Facts(mcpLine), f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"{f.Code} must have a label"));
            }

            var paymentLine = Line(await McpExplainAsync(mcp, LineTarget(paymentBank.Item1, paymentBank.Item2)));
            var exchangeLine = Line(await McpExplainAsync(mcp, LineTarget(exchangeBank.Item1, exchangeBank.Item2)));
            Assert.Equal((EstonianAccounts.Bank, 117.80m), (Str(paymentLine["account"]), Num(paymentLine["amount"])));
            Assert.Equal((EstonianAccounts.Bank, -3.72m), (Str(exchangeLine["account"]), Num(exchangeLine["amount"])));

            // Y74's facts: the payment's on its line, the settlement's on the exchange line, never the other family.
            var paymentFacts = Facts(paymentLine);
            var exchangeFacts = Facts(exchangeLine);
            Assert.Contains(paymentFacts, f => f.Code == PaymentLineFacts.No && f.Value == "PR-1");
            Assert.DoesNotContain(paymentFacts, f => f.Code.StartsWith("settlement.", StringComparison.Ordinal));
            Assert.Contains(exchangeFacts, f => f.Code == SettlementFacts.Id);
            Assert.Contains(exchangeFacts, f => f.Code == SettlementFacts.Item && f.Value.Contains("SI-1", StringComparison.Ordinal));
            Assert.DoesNotContain(exchangeFacts, f => f.Code.StartsWith("payment.", StringComparison.Ordinal));
        }
    }

    /// <summary>A fact as both wires carry it.</summary>
    private sealed record WireFact(string Code, string Label, string Value, string? Source);

    private static bool HasLine(JsonObject entry, string account, decimal amount) =>
        Arr(entry["lines"]).Select(Obj).Any(l => Str(l["account"]) == account && Num(l["amount"]) == amount);

    private static int IndexOf(JsonObject entry, string account, decimal amount) =>
        (int)Num(Assert.Single(Arr(entry["lines"]).Select(Obj), l => Str(l["account"]) == account && Num(l["amount"]) == amount)["index"]);

    private static long Seq(JsonObject entry) => (long)Num(entry["sequence"]);

    /// <summary>The entry's <c>kind</c> on the wire; fails when the field is missing or not a string.</summary>
    private static string? KindOf(JsonObject entry)
    {
        Assert.True(entry.ContainsKey("kind"), $"The explained entry must carry kind; got {entry.ToJsonString()}");
        return entry["kind"]?.GetValue<string>();
    }

    private static JsonObject LineTarget(long sequence, int line) => new() { ["kind"] = "line", ["sequence"] = sequence, ["line"] = line };

    /// <summary>The single line of a line explanation.</summary>
    private static JsonObject Line(JsonObject explanation)
    {
        Assert.Equal("line", Str(Obj(explanation["target"])["kind"]));
        return Obj(Assert.Single(Arr(Obj(Assert.Single(Arr(explanation["entries"])))["lines"])));
    }

    private static WireFact[] Facts(JsonObject line) =>
        [.. Arr(line["facts"]).Select(Obj).Select(f => new WireFact(Str(f["code"]), Str(f["label"]), Str(f["value"]), f["source"]?.GetValue<string>()))];

    private static async Task ExecuteAsync(IdentityTestHost host, Command command)
    {
        var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
        var result = await kernel.ExecuteAsync(Seed, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
    }

    /// <summary>
    /// The host on a fresh database with the demo company (pack applied, 2026 open), customer C (Acme OÜ, DOMESTIC, 14
    /// days), USD at 0.92 from 1 Nov and 0.95 from 20 Nov, the realised gains account 1020, SI-1 (1 × 100.00 USD + VAT on
    /// 5 Nov) and Y74's payment: 124.00 USD from C on 20 Nov into 1020 applying SI-1.
    /// </summary>
    private async Task<IdentityTestHost> StartY74Async()
    {
        IModule[] modules = [new FinanceModule(), new SalesModule(), new PaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: modules);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            await ExecuteAsync(host, new NewDay.Modules.Sales.CreateCustomer(
                Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn",
                VatTreatment: PartyVatTreatment.Domestic));
            await ExecuteAsync(host, new CreateCurrency(Guid.NewGuid(), Usd, "US dollar", 2));
            await ExecuteAsync(host, new SetExchangeRate(Guid.NewGuid(), Usd, Nov1, 0.92m));
            await ExecuteAsync(host, new SetExchangeRate(Guid.NewGuid(), Usd, Nov20, 0.95m));
            await ExecuteAsync(host, new SetPaymentSetup(Guid.NewGuid(), RealizedGainsAccount: EstonianAccounts.Bank));
            await ExecuteAsync(host, new NewDay.Modules.Sales.PostSalesInvoice(
                Guid.NewGuid(),
                CustomerC,
                Nov5,
                [new SalesLine("Consulting", 1m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)],
                Currency: Usd));
            await ExecuteAsync(host, new RecordReceivedPayment(Guid.NewGuid(), CustomerC, Nov20, EstonianAccounts.Bank, 124.00m, Usd, null, [new PaymentApplication("SI-1")]));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Calls the MCP explain tool; fails unless it answers.</summary>
    private static async Task<JsonObject> McpExplainAsync(McpClient mcp, JsonObject input)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in input)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        var result = await mcp.CallToolAsync(McpToolSchema.ExplainTool, args, null, null, Ct);
        Assert.False(result.IsError == true, $"explain {input.ToJsonString()} must answer; got {string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text))}");
        return Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
    }

    /// <summary>POST /explain as a person of the demo company; fails unless 200.</summary>
    private static async Task<JsonObject> RestExplainAsync(IdentityTestHost host, string accessToken, JsonObject target)
    {
        var body = new JsonObject { ["target"] = target.DeepClone() };
        using var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.ExplainPath)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoCompany);
        using var response = await host.Client.SendAsync(request, Ct);
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /explain {body.ToJsonString()} must answer 200; got {response.StatusCode}: {text}");
        return Obj(JsonNode.Parse(text));
    }

    /// <summary>Signs the accountant's MCP agent in and connects an MCP client with its token.</summary>
    private static async Task<McpClient> ConnectAgentAsync(IdentityTestHost host)
    {
        var token = (await host.SignInMcpAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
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

    private static JsonObject Obj(JsonNode? node) => Assert.IsType<JsonObject>(node);

    private static JsonArray Arr(JsonNode? node) => Assert.IsType<JsonArray>(node);

    private static string Str(JsonNode? node)
    {
        Assert.NotNull(node);
        return node.GetValue<string>();
    }

    private static decimal Num(JsonNode? node)
    {
        Assert.NotNull(node);
        return decimal.Parse(node.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture);
    }
}
