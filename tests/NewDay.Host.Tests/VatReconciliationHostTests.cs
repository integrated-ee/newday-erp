using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests;

/// <summary>
/// Posts the entry GJ-1 of docs/specs/standard-reports.md: an amount on the output VAT account that no document carries.
/// <c>journal.post</c> refuses a tax account (<c>journal.control-account</c>), so a test module posts it.
/// </summary>
[ContractName("vatreconciliationtest.post")]
public sealed record PostVatRounding(Guid CommandId, DateOnly PostingDate, string DocumentNo, decimal Amount) : Command(CommandId);

[ContractName("vatreconciliationtest.posted")]
public sealed record VatRoundingPosted(string DocumentNo) : Event;

public sealed record VatRoundingState(string DocumentNo);

public sealed class VatRoundingModule : IModule
{
    private const string Category = "vatreconciliationtest.entry";

    private static readonly Currency Eur = new("EUR", 2);

    public string Name => "vatreconciliationtest";

    public void Register(IModuleBuilder builder) => builder
        .Event<VatRoundingPosted>()
        .Projection<VatRoundingState>(Category, (_, e) => e is VatRoundingPosted p ? new VatRoundingState(p.DocumentNo) : null)
        .Handle<PostVatRounding>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new VatRoundingPosted(c.DocumentNo))
            .AndPost(new JournalEntry(
                c.PostingDate,
                [
                    new JournalLine("4100", new Money(c.Amount, Eur), Dimensions.None),
                    new JournalLine(EstonianAccounts.VatPayable, new Money(-c.Amount, Eur), Dimensions.None),
                ],
                c.DocumentNo,
                "Rounding")));
}

/// <summary>
/// One host and database for the tests that only read: the spec's VAT-data in the dev tenant's demo company (monthly KMD
/// from November 2026, SI-11, PI-11, GJ-1, November filed by hand, SI-12), and the accountant with and without
/// <c>reporting.read</c>. Needs Docker.
/// </summary>
public sealed class VatReconciliationHost : IAsyncLifetime
{
    internal const string ReaderScopes = AccountantScopes + " reporting.read";

    private static readonly DateOnly November = new(2026, 11, 1);

    private readonly Postgres _postgres = new();
    private string? _database;
    private IdentityTestHost? _host;
    private FixtureToken? _reader;
    private FixtureToken? _noRead;
    private FixtureToken? _admin;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    /// <summary>The database, to start another host over the same books with other module options.</summary>
    internal string Database => _database ?? throw new InvalidOperationException("The fixture has not started.");

    /// <summary>accountant@dev with <c>reporting.read</c>.</summary>
    public string Reader => (_reader ?? throw new InvalidOperationException("The fixture has not signed in.")).Value;

    /// <summary>accountant@dev without <c>reporting.read</c>.</summary>
    public string NoRead => (_noRead ?? throw new InvalidOperationException("The fixture has not signed in.")).Value;

    /// <summary>admin@dev, with a role in every company of the tenant, and <c>reporting.read</c>.</summary>
    public string Admin => (_admin ?? throw new InvalidOperationException("The fixture has not signed in.")).Value;

    internal static IModule[] Modules(TaxReturnsModule taxReturns) => [.. SalesModules(), new PurchasingModule(), taxReturns, new VatRoundingModule()];

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _database = await _postgres.CreateDatabaseAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(_database, modules: Modules(new TaxReturnsModule()));
        await SeedAsync(KernelOf(_host));
        _reader = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, ReaderScopes);
        _noRead = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, AccountantScopes);
        _admin = await FixtureToken.SignInAsync(_host, DevTenant.Admin, "openid reporting.read");
    }

    private static async Task SeedAsync(PostgresKernel kernel)
    {
        Guid acme = new("00000000-0000-4000-8000-00000000c0c1"), beta = new("00000000-0000-4000-8000-00000000c0b2"), tarnija = new("00000000-0000-4000-8000-00000000c0f1");
        static Guid Id() => Guid.NewGuid();
        await GivenAsync(kernel, Demo, CompanyPlan(Demo, "Näidis OÜ", "12345678"));
        await GivenAsync(
            kernel,
            Demo,
            Customer(acme, "Acme OÜ", "10000001"),
            Customer(beta, "Beta AS", "10000003"),
            new CreateVendor(Id(), tarnija, "Tarnija AS", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic));
        await ByPersonAsync(kernel, new SetTaxFirstPeriod(Id(), "KMD", November));
        await GivenAsync(
            kernel,
            Demo,
            new NewInvoice(Id(), acme, new DateOnly(2026, 11, 10), [Line(1m, 1000.00m)]),
            new PostPurchaseInvoice(
                Id(), tarnija, "T-11", new DateOnly(2026, 11, 12), new DateOnly(2026, 11, 12),
                [new PurchaseLine("Services", 1m, 500.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]),
            new PostVatRounding(Id(), new DateOnly(2026, 11, 30), "GJ-1", 10.00m));
        await ByPersonAsync(kernel, new FileTaxReturn(Id(), "KMD", November, "manual"));
        await GivenAsync(kernel, Demo, new NewInvoice(Id(), beta, new DateOnly(2026, 12, 5), [Line(1m, 2000.00m)]));
    }

    /// <summary>Runs a command that only a person signed in now may run (setting the first period, filing).</summary>
    internal static async Task ByPersonAsync(PostgresKernel kernel, Command command)
    {
        var context = TestContexts.SignedInNow with { Tenant = new TenantId(DevTenant.TenantId), Company = new CompanyId(Demo) };
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>
/// SR66 of docs/specs/standard-reports.md (#95), with SR64's cap and SR65's refusals, on the real host with the PostgreSQL
/// kernel and the token service: <c>GET /vat/reconciliation/{returnCode}?from&amp;to</c> and the MCP tool
/// <c>get_vat_reconciliation</c> answer the same. Needs Docker.
/// </summary>
public sealed class VatReconciliationHostTests(VatReconciliationHost books) : IClassFixture<VatReconciliationHost>
{
    private const string Tool = "get_vat_reconciliation";

    private const string Sr60Path = "/vat/reconciliation/KMD?from=2026-11-01&to=2026-12-31";

    /// <summary>SR60's whole answer but the labels, which the period page gives.</summary>
    private const string Sr60 = """
        {
          "returnCode": "KMD", "from": "2026-11-01", "to": "2026-12-31",
          "periods": [
            { "start": "2026-11-01", "end": "2026-11-30", "status": "filed", "next": "none", "checks": [
              { "code": "output-vat", "declared": 240.00, "filed": 240.00, "booked": 240.00, "ledger": 250.00, "boxDifference": 0.00, "ledgerDifference": 10.00, "allowance": 0.01, "reconciles": false },
              { "code": "input-vat", "declared": 120.00, "filed": 120.00, "booked": 120.00, "ledger": 120.00, "boxDifference": 0.00, "ledgerDifference": 0.00, "allowance": 0.01, "reconciles": true } ] },
            { "start": "2026-12-01", "end": "2026-12-31", "status": "open", "next": "file", "checks": [
              { "code": "output-vat", "declared": 480.00, "filed": null, "booked": 480.00, "ledger": 480.00, "boxDifference": 0.00, "ledgerDifference": 0.00, "allowance": 0.01, "reconciles": true },
              { "code": "input-vat", "declared": 0.00, "filed": null, "booked": 0.00, "ledger": 0.00, "boxDifference": 0.00, "ledgerDifference": 0.00, "allowance": 0.00, "reconciles": true } ] } ],
          "totals": [
            { "code": "output-vat", "declared": 720.00, "filed": 240.00, "booked": 720.00, "ledger": 730.00 },
            { "code": "input-vat", "declared": 120.00, "filed": 120.00, "booked": 120.00, "ledger": 120.00 } ],
          "accounts": [
            { "code": "output-vat", "accounts": ["2410", "2411"], "sign": -1, "opening": 0.00, "movement": 730.00, "settlements": -240.00, "closing": 490.00, "ledger": 730.00, "taxDateDifference": 0.00 },
            { "code": "input-vat", "accounts": ["1310"], "sign": 1, "opening": 0.00, "movement": 120.00, "settlements": -120.00, "closing": 0.00, "ledger": 120.00, "taxDateDifference": 0.00 } ],
          "reconciles": false,
          "warnings": []
        }
        """;

    private static JsonObject Arguments(string returnCode, string from, string to) => new() { ["returnCode"] = returnCode, ["from"] = from, ["to"] = to };

    private async Task<string> AgentTokenAsync(string scopes) => (await books.Host.SignInMcpAsync(DevTenant.Accountant, scopes)).RequireAccessToken();

    /// <summary>The answer without its labels, after checking that they are the period page's.</summary>
    private async Task<JsonObject> WithoutLabelsAsync(JsonNode answer)
    {
        var page = Obj(await OkAsync(books.Host, "/vat/periods/KMD/2026-11-01", books.Reader, DemoId));
        var pageChecks = Arr(Obj(page["preview"])["reconciliation"]);
        var report = Obj(answer.DeepClone());
        AssertSame(page["returnLabels"], report["returnLabels"], "returnLabels");
        report.Remove("returnLabels");
        foreach (var period in Arr(report["periods"]).Select(Obj))
        {
            foreach (var (check, i) in Arr(period["checks"]).Select((c, i) => (Obj(c), i)))
            {
                AssertSame(Obj(pageChecks[i])["labels"], check["labels"], $"labels of {Str(check["code"])}");
                check.Remove("labels");
            }
        }

        return report;
    }

    private static void AssertSame(JsonNode? expected, JsonNode? actual, string what) =>
        Assert.True(expected is not null && JsonNode.DeepEquals(expected, actual), $"{what}:\nexpected {expected?.ToJsonString()}\nactual   {actual?.ToJsonString()}");

    [Fact]
    public async Task SR66_the_route_and_the_tool_answer_the_same_two_months()
    {
        // [SCENARIO] SR66.
        using var rest = await GetAsync(books.Host, Sr60Path, books.Reader, DemoId);
        await using var mcp = await McpAgentSession.ConnectAsync(books.Host, await AgentTokenAsync(VatReconciliationHost.ReaderScopes));

        var tool = await McpAgentSession.CallAsync(mcp, Tool, Arguments("KMD", "2026-11-01", "2026-12-31"));

        await McpAgentSession.AssertSameAsRestAsync(rest, tool, Tool);
        AssertSame(JsonNode.Parse(Sr60), await WithoutLabelsAsync(McpAgentSession.Structured(tool)), "SR60");
    }

    [Fact]
    public async Task SR66_without_reporting_read_the_route_is_403_and_the_agent_has_no_such_tool()
    {
        // [SCENARIO] SR66: the agent with the scope sees a read-only tool; without it the tool is not listed, and a call by
        // name is refused like the route, before its arguments are read.
        await using var reader = await McpAgentSession.ConnectAsync(books.Host, await AgentTokenAsync(VatReconciliationHost.ReaderScopes));
        await using var other = await McpAgentSession.ConnectAsync(books.Host, await AgentTokenAsync(AccountantScopes));

        var listed = Assert.Single((await reader.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools, t => t.Name == Tool);
        Assert.True(listed.Annotations?.ReadOnlyHint, "It only reads.");
        Assert.DoesNotContain(Tool, await McpAgentSession.ToolNamesAsync(other));

        var refused = await RefusedAsync(books.Host, Sr60Path, books.NoRead, DemoId, HttpStatusCode.Forbidden);
        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.ReportingRead), (refused.Code, refused.Rule));

        foreach (var arguments in new[] { Arguments("KMD", "2026-11-01", "2026-12-31"), new JsonObject { ["from"] = "not a date" } })
        {
            using var rest = await GetAsync(books.Host, Sr60Path, books.NoRead, DemoId);
            await McpAgentSession.AssertSameRefusalAsync(rest, await McpAgentSession.CallAsync(other, Tool, arguments), Tool);
        }
    }

    /// <summary>A refusal as its status and typed errors, e.g. <c>403 auth.missing-scope (, reporting.read)</c>.</summary>
    private static async Task<string> RefusalAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Ct);
        var errors = body.Length == 0
            ? "without a body"
            : string.Join("; ", Arr(Obj(JsonNode.Parse(body))["errors"]).Select(Obj).Select(e => $"{Str(e["code"])} ({Str(e["field"])}, {Str(e["rule"])})"));
        return $"{(int)response.StatusCode} {errors}";
    }

    [Fact]
    public async Task Access_is_refused_exactly_as_on_the_period_page()
    {
        // Section 3, "Reads": 401 without a token, 403 without the scope or in a company the caller has no role in, 404 for
        // a company that does not exist (admin@dev may read every company of the tenant).
        var elsewhere = new Guid("0d000000-0000-4000-8000-0000000095f1").ToString("D");
        foreach (var (token, company, refusal) in new (string?, string, string)[]
        {
            (null, DemoId, "401 "),
            (books.NoRead, DemoId, "403 " + AccessErrorCodes.MissingScope),
            (books.Reader, elsewhere, "403 " + AccessErrorCodes.NotPermitted),
            (books.Admin, elsewhere, "404 " + FinanceErrors.CompanyNotFound),
        })
        {
            using var page = await GetAsync(books.Host, "/vat/periods/KMD/2026-11-01", token, company);
            using var range = await GetAsync(books.Host, Sr60Path, token, company);

            var expected = await RefusalAsync(page);
            Assert.StartsWith(refusal, expected, StringComparison.Ordinal);
            Assert.Equal(expected, await RefusalAsync(range));
        }
    }

    [Theory]
    [InlineData("KMDX", "2026-11-01", "2026-12-31", HttpStatusCode.NotFound, "vat.return-unknown", "returnCode", null)]
    [InlineData("KMD", "2026-12-31", "2026-11-01", HttpStatusCode.BadRequest, "vat.reconciliation-range-invalid", "from", null)]
    [InlineData("KMD", "1899-12-31", "2026-12-31", HttpStatusCode.BadRequest, "vat.reconciliation-range-invalid", "from", null)]
    [InlineData("KMD", "2026-11-01", "2028-11-30", HttpStatusCode.BadRequest, "vat.reconciliation-range-too-long", "to", "24")]
    public async Task SR65_an_unknown_return_is_404_and_a_range_that_is_not_valid_or_too_long_is_400_on_both_surfaces(
        string returnCode, string from, string to, HttpStatusCode status, string code, string field, string? max)
    {
        // [SCENARIO] SR65.
        using var rest = await GetAsync(books.Host, $"/vat/reconciliation/{returnCode}?from={from}&to={to}", books.Reader, DemoId);
        await using var mcp = await McpAgentSession.ConnectAsync(books.Host, await AgentTokenAsync(VatReconciliationHost.ReaderScopes));

        var error = await ErrorAsync(rest, status);

        Assert.Equal((code, field, max), (error.Code, error.Field, error.Args?.GetValueOrDefault("max")));
        await McpAgentSession.AssertSameRefusalAsync(rest, await McpAgentSession.CallAsync(mcp, Tool, Arguments(returnCode, from, to)), Tool);
    }

    [Theory]
    [InlineData("to=2026-12-31", "from")]
    [InlineData("from=2026-11-01", "to")]
    [InlineData("from=2026-11-31&to=2026-12-31", "from")]
    [InlineData("from=2026-11-01&to=31.12.2026", "to")]
    public async Task A_date_that_is_missing_or_not_a_date_is_a_typed_400_on_that_parameter(string query, string field)
    {
        // Section 3: refusals are typed 400 errors, as on the report routes. The spec names no code for this one, so only
        // the status and the field are checked.
        var error = await RefusedAsync(books.Host, "/vat/reconciliation/KMD?" + query, books.Reader, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal(field, error.Field);
        Assert.False(string.IsNullOrWhiteSpace(error.Code), "The refusal needs a code.");
    }

    [Fact]
    public async Task SR64_a_host_whose_module_caps_the_ledger_scan_at_one_line_answers_null_for_the_ledger_figures()
    {
        // [SCENARIO] SR64: "the cap set to 1 line on the test host" is the module's option. Unknown is null on the wire,
        // never 0 and never left out.
        await using var capped = await IdentityTestHost.StartOnDatabaseAsync(
            books.Database, modules: VatReconciliationHost.Modules(new TaxReturnsModule(new TaxReturnReadOptions { MaxLedgerLines = 1 })));
        var token = (await capped.SignInWebAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes)).RequireAccessToken();

        var answer = await WithoutLabelsAsync(await OkAsync(capped, Sr60Path, token, DemoId));

        var warning = Obj(Assert.Single(Arr(answer["warnings"])));
        Assert.Equal(("vat.reconciliation-unavailable", "reconciliation", "ledger-readable"), (Str(warning["code"]), Str(warning["field"]), Str(warning["rule"])));

        // Every check reconciles without the ledger. The report's own flag stays false: nobody looked at the ledger (SRE9).
        var expected = Obj(JsonNode.Parse(Sr60));
        foreach (var check in Arr(expected["periods"]).SelectMany(p => Arr(Obj(p)["checks"])).Select(Obj))
        {
            (check["ledger"], check["ledgerDifference"], check["reconciles"]) = (null, null, true);
        }

        foreach (var total in Arr(expected["totals"]).Select(Obj))
        {
            total["ledger"] = null;
        }

        foreach (var accounts in Arr(expected["accounts"]).Select(Obj))
        {
            (accounts["movement"], accounts["settlements"], accounts["ledger"], accounts["taxDateDifference"]) = (null, null, null, null);
        }

        answer["warnings"] = new JsonArray();
        AssertSame(expected, answer, "SR64");
    }
}

/// <summary>
/// SR116 of docs/specs/standard-reports.md for the new route: on the shipped host (no database) it is mapped from its
/// agent-readable declaration, so the tool runs the route's own handler, and it needs no entry on the allow-list.
/// </summary>
public sealed class VatReconciliationRouteTests
{
    [Fact]
    public async Task SR116_the_shipped_route_is_mapped_from_its_declaration_and_has_no_allow_list_entry()
    {
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], [.. global::NewDay.Server.Distribution.Modules()]);
        builder.WebHost.UseTestServer();
        await using var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);

        var route = Assert.Single(McpParityTests.RoutesOf(app), r => r.RoutePattern.RawText == "/vat/reconciliation/{returnCode}");

        var contract = route.Metadata.GetMetadata<EndpointContract>();
        Assert.True(contract is not null, "The route must carry its declaration.");
        Assert.Equal(("GET", "get_vat_reconciliation", NewDayScopes.ReportingRead, true), (contract.Method, contract.OperationId, contract.Operation, contract.AgentReadable));
        Assert.True(route.Metadata.GetMetadata<ContractRouteMarker>() is not null, "The route must be mapped with MapContract.");
        Assert.DoesNotContain(McpParity.AllowList, e => e.Path.StartsWith("/vat/reconciliation", StringComparison.OrdinalIgnoreCase));
    }
}
