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
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E34-E36 (#241): the revenue / receivables facts of a sales invoice and
/// the expense / payables facts of a purchase invoice reach an agent over the MCP <c>explain</c> tool and an outside
/// app over <c>POST /explain</c>, with the English labels of <see cref="PostingLineFacts"/>, a source on every fact,
/// and identically on both surfaces. Real host with identity on the PostgreSQL kernel. Needs Docker.
/// </summary>
public sealed class PostingLineExplainSurfaceTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AccountantScopes = "openid customer.write sales.post";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    private static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    private static readonly CompanyId Company = new(DevTenant.DemoCompanyId);

    private static readonly string DemoCompany = DevTenant.DemoCompanyId.ToString("D");

    private static readonly CommandContext Seed = new(
        new TenantId(DevTenant.TenantId),
        Company,
        new Actor("seed", ActorKind.System));

    private static readonly DateOnly Nov3 = new(2026, 11, 3);

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    /// <summary>
    /// The party snapshot fact codes, in their order (party-snapshot S13). E34 names no English labels for them (only for
    /// the posting facts), so only their codes, a label and a source are checked here.
    /// </summary>
    private static readonly string[] PartyFacts =
    [
        PartySnapshotFacts.Name,
        PartySnapshotFacts.RegistrationNumber,
        PartySnapshotFacts.VatNumber,
        PartySnapshotFacts.Address,
        PartySnapshotFacts.Version,
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Si2Stream => SalesStreams.Invoice(Company, "SI-2").ToString();

    private static string Pi1Stream => PurchaseStreams.Invoice(Company, "PI-1").ToString();

    private static string SetupRow(string productGroup) =>
        FinanceStreams.GeneralPostingSetup(Company, EstonianPostingGroups.Domestic, productGroup).ToString();

    /// <summary>E34: SI-2's revenue line, every fact in order, as the agent must get it.</summary>
    private static WireFact[] ExpectedSi2Revenue =>
    [
        new WireFact(PostingLineFacts.SourceLine, "Document line", "300.00", Si2Stream),
        new WireFact(PostingLineFacts.SourceLine, "Document line", "50.00", Si2Stream),
        new WireFact(PostingLineFacts.SourceLine, "Document line", "21.00", Si2Stream),
        new WireFact(PostingLineFacts.Setup, "Posting setup", "DOMESTIC × SERVICES", SetupRow(EstonianPostingGroups.Services)),
        new WireFact(PostingLineFacts.Setup, "Posting setup", "DOMESTIC × GOODS", SetupRow(EstonianPostingGroups.Goods)),
    ];

    /// <summary>E34: SI-2's receivables line after the party snapshot.</summary>
    private static WireFact[] ExpectedSi2ReceivablesPosting =>
    [
        new WireFact(PostingLineFacts.PartyGroup, "Posting group", EstonianPostingGroups.Domestic, FinanceStreams.CustomerPostingGroup(Company, EstonianPostingGroups.Domestic).ToString()),
        new WireFact(PostingLineFacts.DueDate, "Due date", "2026-11-19", Si2Stream),
        new WireFact(PostingLineFacts.PaymentTerms, "Payment terms (days)", "14", Si2Stream),
    ];

    /// <summary>E36: PI-1's 4000 line: one document line (2 × 150.00), no setup row.</summary>
    private static WireFact[] ExpectedPi1Expense =>
    [
        new WireFact(PostingLineFacts.SourceLine, "Document line", "300.00", Pi1Stream),
    ];

    /// <summary>E36: PI-1's payables line after the party snapshot (dated 3 Nov + 14 days).</summary>
    private static WireFact[] ExpectedPi1PayablesPosting =>
    [
        new WireFact(PostingLineFacts.PartyGroup, "Posting group", EstonianPostingGroups.Domestic, FinanceStreams.VendorPostingGroup(Company, EstonianPostingGroups.Domestic).ToString()),
        new WireFact(PostingLineFacts.DueDate, "Due date", "2026-11-17", Pi1Stream),
        new WireFact(PostingLineFacts.PaymentTerms, "Payment terms (days)", "14", Pi1Stream),
    ];

    [Fact]
    public async Task E34_the_agent_explains_SI_2s_revenue_and_receivables_lines_over_mcp_with_labels_and_sources()
    {
        // [SCENARIO] E34: SI-1 (another invoice) is posted first, so SI-2's facts must name SI-2's own stream, not
        // the first invoice's. 3000 (credit 371.00) cites the three document lines and the two setup rows that
        // chose it; 1200 (debit 456.89) cites the party snapshot, then DOMESTIC, 2026-11-19 and 14 days.
        var host = await StartSeededAsync(withPurchasing: false);
        await using (host)
        {
            await PostSalesInvoicesAsync(host);
            await using var mcp = await ConnectAgentAsync(host);
            var (sequence, revenueIndex, receivablesIndex) = await LinesOfAsync(mcp, "SI-2", EstonianAccounts.Revenue, EstonianAccounts.Receivables);

            var revenue = Line(await McpExplainAsync(mcp, LineTarget(sequence, revenueIndex)));
            var receivables = Line(await McpExplainAsync(mcp, LineTarget(sequence, receivablesIndex)));

            Assert.Equal((EstonianAccounts.Revenue, -371.00m), (Str(revenue["account"]), Num(revenue["amount"])));
            Assert.Equal(ExpectedSi2Revenue, Facts(revenue));

            Assert.Equal((EstonianAccounts.Receivables, 456.89m), (Str(receivables["account"]), Num(receivables["amount"])));
            AssertPartyThen(Facts(receivables), "Acme OÜ", Si2Stream, ExpectedSi2ReceivablesPosting);
        }
    }

    [Fact]
    public async Task E35_rest_explain_answers_the_same_facts_as_mcp_for_SI_2s_revenue_and_receivables_lines()
    {
        // [SCENARIO] E35: the same accountant over REST (POST /explain) gets, on the same two lines, the same facts in
        // the same order as their agent over MCP: equal code, label, value and source on every fact. REST is also
        // checked against the spec, so two equally wrong surfaces do not pass.
        var host = await StartSeededAsync(withPurchasing: false);
        await using (host)
        {
            await PostSalesInvoicesAsync(host);
            await using var mcp = await ConnectAgentAsync(host);
            var rest = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
            var (sequence, revenueIndex, receivablesIndex) = await LinesOfAsync(mcp, "SI-2", EstonianAccounts.Revenue, EstonianAccounts.Receivables);

            foreach (var index in new[] { revenueIndex, receivablesIndex })
            {
                var overMcp = Line(await McpExplainAsync(mcp, LineTarget(sequence, index)));
                var overRest = Line(await RestExplainAsync(host, rest, LineTarget(sequence, index)));

                Assert.Equal((Str(overMcp["account"]), Num(overMcp["amount"])), (Str(overRest["account"]), Num(overRest["amount"])));
                Assert.Equal(Facts(overMcp), Facts(overRest));
            }

            var revenueOverRest = Line(await RestExplainAsync(host, rest, LineTarget(sequence, revenueIndex)));
            Assert.Equal(ExpectedSi2Revenue, Facts(revenueOverRest));
            var receivablesOverRest = Line(await RestExplainAsync(host, rest, LineTarget(sequence, receivablesIndex)));
            AssertPartyThen(Facts(receivablesOverRest), "Acme OÜ", Si2Stream, ExpectedSi2ReceivablesPosting);
        }
    }

    [Fact]
    public async Task E36_mcp_and_rest_explain_PI_1s_expense_and_payables_lines_with_the_same_facts()
    {
        // [SCENARIO] E36: PI-1 from V (A-1001 dated 3 Nov, posted 5 Nov; 2 × 150.00 to 4000 and 1 × 40.00 to 4100).
        // 4000 (debit 300.00) cites its one document line and no setup row (the account was chosen on the line);
        // 2100 (credit 421.60) cites the party snapshot, then the vendor posting group DOMESTIC, 2026-11-17 and 14
        // days. MCP and REST answer the same facts.
        var host = await StartSeededAsync(withPurchasing: true);
        await using (host)
        {
            await ExecuteAsync(host, new PostPurchaseInvoice(
                Guid.NewGuid(),
                VendorV,
                "A-1001",
                Nov3,
                Nov5,
                [
                    new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
                    new PurchaseLine("Courier", 1m, 40.00m, "4100", EstonianTaxCategories.Standard),
                ]));
            await using var mcp = await ConnectAgentAsync(host);
            var rest = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
            var (sequence, expenseIndex, payablesIndex) = await LinesOfAsync(mcp, "PI-1", EstonianAccounts.Purchases, EstonianAccounts.Payables);

            var expense = Line(await McpExplainAsync(mcp, LineTarget(sequence, expenseIndex)));
            var payables = Line(await McpExplainAsync(mcp, LineTarget(sequence, payablesIndex)));

            Assert.Equal((EstonianAccounts.Purchases, 300.00m), (Str(expense["account"]), Num(expense["amount"])));
            Assert.Equal(ExpectedPi1Expense, Facts(expense));
            Assert.DoesNotContain(Facts(expense), f => f.Code == PostingLineFacts.Setup);

            Assert.Equal((EstonianAccounts.Payables, -421.60m), (Str(payables["account"]), Num(payables["amount"])));
            AssertPartyThen(Facts(payables), "Kontoritarbed OÜ", Pi1Stream, ExpectedPi1PayablesPosting);

            var expenseOverRest = Line(await RestExplainAsync(host, rest, LineTarget(sequence, expenseIndex)));
            var payablesOverRest = Line(await RestExplainAsync(host, rest, LineTarget(sequence, payablesIndex)));
            Assert.Equal(Facts(expense), Facts(expenseOverRest));
            Assert.Equal(Facts(payables), Facts(payablesOverRest));
        }
    }

    /// <summary>A fact as both wires carry it.</summary>
    private sealed record WireFact(string Code, string Label, string Value, string? Source);

    /// <summary>
    /// The party snapshot facts first (codes in S13 order, the party's name as posted, each with a label and sourced to the posted document),
    /// then exactly <paramref name="posting"/>; nothing else on the line.
    /// </summary>
    private static void AssertPartyThen(WireFact[] facts, string partyName, string documentStream, WireFact[] posting)
    {
        Assert.Equal(PartyFacts.Length + posting.Length, facts.Length);
        Assert.Equal(PartyFacts, facts.Take(PartyFacts.Length).Select(f => f.Code).ToArray());
        Assert.Equal(partyName, facts[0].Value);
        Assert.All(facts.Take(PartyFacts.Length), f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(f.Label), $"{f.Code} must have a label");
            Assert.Equal(documentStream, f.Source); // the snapshot as posted on the document, not today's customer
        });
        Assert.Equal(posting, facts.Skip(PartyFacts.Length).ToArray());
    }

    /// <summary>Spec SI-1 (V1) and then SI-2 (the QA invoice), both to C on 5 Nov.</summary>
    private static async Task PostSalesInvoicesAsync(IdentityTestHost host)
    {
        await ExecuteAsync(host, new NewDay.Modules.Sales.PostSalesInvoice(
            Guid.NewGuid(),
            CustomerC,
            Nov5,
            [
                new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard),
                new SalesLine("Travel", 1m, 50.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard),
            ]));
        await ExecuteAsync(host, new NewDay.Modules.Sales.PostSalesInvoice(
            Guid.NewGuid(),
            CustomerC,
            Nov5,
            [
                new SalesLine("Consulting", 3m, 100.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard),
                new SalesLine("Boxes", 1m, 50.00m, EstonianPostingGroups.Goods, EstonianTaxCategories.Standard),
                new SalesLine("Book", 1m, 21.00m, EstonianPostingGroups.Goods, EstonianTaxCategories.Reduced9),
            ]));
    }

    /// <summary>The one entry of <paramref name="documentNo"/> over MCP, and the indexes of its lines on two accounts.</summary>
    private static async Task<(long Sequence, int First, int Second)> LinesOfAsync(McpClient mcp, string documentNo, string first, string second)
    {
        var document = await McpExplainAsync(mcp, new JsonObject { ["kind"] = "document", ["documentNo"] = documentNo });
        var entry = Obj(Assert.Single(Arr(document["entries"])));
        Assert.Equal(documentNo, Str(entry["documentNo"]));
        var lines = Arr(entry["lines"]).Select(Obj).ToArray();
        int IndexOf(string account) => (int)Num(Assert.Single(lines, l => Str(l["account"]) == account)["index"]);
        return ((long)Num(entry["sequence"]), IndexOf(first), IndexOf(second));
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
    /// The host on a fresh database with the demo company (pack applied, 2026 open), customer C (Acme OÜ, DOMESTIC,
    /// 14 days) and, with purchasing, vendor V (Kontoritarbed OÜ, DOMESTIC, 14 days).
    /// </summary>
    private async Task<IdentityTestHost> StartSeededAsync(bool withPurchasing)
    {
        IModule[] modules = withPurchasing
            ? [new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]
            : [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: modules);
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            var demo = await kernel.ExecuteAsync(Seed, EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), Ct);
            Assert.True(demo.Committed && demo.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(demo.Errors));
            await ExecuteAsync(host, new NewDay.Modules.Sales.CreateCustomer(
                Guid.NewGuid(), CustomerC, "Acme OÜ", EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn",
                VatTreatment: PartyVatTreatment.Domestic));
            if (withPurchasing)
            {
                await ExecuteAsync(host, new CreateVendor(
                    Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn",
                    VatTreatment: PartyVatTreatment.Domestic));
            }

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
