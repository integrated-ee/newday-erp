using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec chart-of-accounts on the real host with identity and the PostgreSQL kernel: the chart of accounts list
/// and the account record with balances from the ledger (one grouped read per page, A3), the account's journal
/// lines, names on posted lines that a later rename does not change (A14), the two account lookups (A17, A18) and
/// who may change an account (A11). One seeded database for the class; no test writes. Needs Docker.
/// </summary>
public sealed class ChartOfAccountsReadSurfaceTests(SeededChartOfAccountsHost fixture) : IClassFixture<SeededChartOfAccountsHost>
{
    private Task<JsonNode> AccountantGetAsync(string path) => OkAsync(fixture.Host, path, fixture.Accountant, DemoId);

    [Fact]
    public async Task A1_A2_the_accountant_sees_the_chart_by_number_with_names_flags_and_ledger_balances()
    {
        var rows = await AccountantGetAsync("/queries/" + FinanceReadNames.AccountList + "?limit=500");

        var numbers = Column(rows, "no");
        Assert.Equal(numbers.Order(StringComparer.Ordinal).ToArray(), numbers);
        Assert.Contains("4800", numbers);
        var receivables = Find(rows, "no", "1200");
        Assert.Equal(("1200", SeededChartOfAccountsHost.Renamed, "asset"), (Str(receivables["id"]), Str(receivables["name"]), Str(receivables["category"])));
        Assert.False(receivables["directPosting"]!.GetValue<bool>());
        Assert.True(Find(rows, "no", "1210")["blocked"]!.GetValue<bool>());
        Assert.Equal(434.00m, Dec(receivables["balance"]));
        Assert.Equal(-350.00m, Dec(Find(rows, "no", "3000")["balance"]));
        Assert.Equal(-84.00m, Dec(Find(rows, "no", "2410")["balance"]));
        Assert.Equal(0m, Dec(Find(rows, "no", "1000")["balance"]));
    }

    [Fact]
    public async Task A6_A8_A20_on_postgres_list_record_journal_lines_and_explain_agree_for_every_account_with_lines()
    {
        var rows = Arr(await AccountantGetAsync("/queries/" + FinanceReadNames.AccountList + "?limit=500"));

        foreach (var no in new[] { "1200", "3000", "2410", "1000" })
        {
            var listed = Dec(Find(rows, "no", no)["balance"]);
            var record = Obj(Obj(await AccountantGetAsync("/records/" + FinanceReadNames.Account + "/" + no))["values"]);
            var lines = await AllJournalLinesAsync(no);
            var explained = Dec(Obj(await ExplainAsync(new JsonObject { ["kind"] = "balance", ["account"] = no }))["amount"]);

            Assert.Equal(listed, Dec(record["balance"]));
            Assert.Equal(listed, lines.Sum(l => Dec(l["debit"]) - Dec(l["credit"])));
            Assert.Equal(listed, explained);
        }
    }

    [Fact]
    public async Task A8_the_receivables_account_lists_its_invoice_line()
    {
        var lines = await AllJournalLinesAsync("1200");

        var line = Assert.Single(lines);
        Assert.Equal(("SI-1", "2026-11-05"), (Str(line["documentNo"]), Str(line["postingDate"])));
        Assert.Equal((434.00m, 0m), (Dec(line["debit"]), Dec(line["credit"])));
    }

    [Fact]
    public async Task A14_the_posted_invoice_still_names_receivables_as_it_was_named_when_it_was_posted()
    {
        var document = Obj(await ExplainAsync(new JsonObject { ["kind"] = "document", ["documentNo"] = "SI-1" }));
        var record = Obj(Obj(await AccountantGetAsync("/records/" + FinanceReadNames.Account + "/1200"))["values"]);

        var lines = Arr(Obj(Arr(document["entries"]).Single())["lines"]).Select(Obj).ToArray();
        Assert.Equal(
            [("1200", "Nõuded ostjate vastu"), ("3000", "Müügitulu"), ("2410", "Käibemaks")],
            lines.Select(l => (Str(l["account"]), Str(l["accountName"]))).ToArray());
        Assert.Equal(SeededChartOfAccountsHost.Renamed, Str(record["name"]));
    }

    [Fact]
    public async Task A17_A18_the_account_lookup_offers_every_account_and_the_posting_account_lookup_only_those_a_line_may_post_to()
    {
        var accounts = await AccountantGetAsync("/lookup/" + FinanceReadNames.Account + "?limit=100");
        var posting = await AccountantGetAsync("/lookup/" + FinanceReadNames.PostingAccount + "?limit=100");
        var byName = await AccountantGetAsync("/lookup/" + FinanceReadNames.Account + "?q=müügi");

        Assert.Superset(new HashSet<string?>(["1200", "1210", "2100", "3000"]), Column(accounts, "id").ToHashSet());
        Assert.Equal(SeededChartOfAccountsHost.Renamed, Str(Find(accounts, "id", "1200")["detail"]));
        var postingIds = Column(posting, "id");
        Assert.DoesNotContain("1200", postingIds);
        Assert.DoesNotContain("2100", postingIds);
        Assert.DoesNotContain("1210", postingIds);
        Assert.Contains("4100", postingIds);
        Assert.Equal(["3000"], Column(byName, "id"));
    }

    [Fact]
    public async Task A11_the_accountant_is_refused_changing_an_account_naming_setup_admin_and_the_admin_may()
    {
        using var accountant = await CommandAsync("/commands/account.update", fixture.Accountant, new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1000", ["name"] = "Raha" });
        var error = await ErrorAsync(accountant, HttpStatusCode.Forbidden);
        using var admin = await CommandAsync("/commands/account.create/simulate", fixture.Admin, new JsonObject { ["commandId"] = Guid.NewGuid(), ["no"] = "1010", ["name"] = "Väikekassa", ["category"] = "asset" });
        var simulated = Obj(JsonNode.Parse(await admin.Content.ReadAsStringAsync(Ct)));
        var commands = Arr(Obj(await OkAsync(fixture.Host, ContractEndpoints.ContractsPath, fixture.Admin))["commands"]).Select(Obj).ToArray();

        Assert.Equal((AccessErrorCodes.MissingScope, NewDayScopes.SetupAdmin), (error.Code, error.Rule));
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
        Assert.True(simulated["succeeded"]!.GetValue<bool>(), simulated.ToJsonString());
        foreach (var name in new[] { "account.create", "account.update" })
        {
            Assert.Equal([NewDayScopes.SetupAdmin], Arr(commands.Single(c => Str(c["name"]) == name)["scopes"]).Select(Str).ToArray());
        }
    }

    [Fact]
    public async Task A15_on_postgres_a_plan_that_renames_an_account_and_then_posts_names_it_with_the_new_name_in_the_result_and_the_ledger()
    {
        // [SCENARIO] A15 on PostgreSQL: the rename and the posting commit in one transaction, so the posting's events
        // come after the rename's in the log. A company of its own, so the shared demo company is not written.
        var kernel = KernelOf(fixture.Host);
        var company = Guid.NewGuid();
        var customer = Guid.NewGuid();
        await GivenAsync(kernel, company, EstonianDemoCompany.Plan(company, 2026));
        await GivenAsync(kernel, company, Customer(customer, "Lõuna Puit OÜ", "10000002"));
        var plan = new CommandPlan(Guid.NewGuid(), [new UpdateAccount(Guid.NewGuid(), "3000", Name: "Teenuste müük"), V1Invoice(customer)]);

        var simulated = await kernel.SimulateAsync(Seed(company), plan, Ct);
        var executed = await kernel.ExecuteAsync(Seed(company), plan, Ct);
        var explained = await new ExplainService(kernel.Catalog, kernel).ExplainAsync(Seed(company), new ExplainRequest(new DocumentTarget("SI-1")), Ct);

        Assert.True(executed.Committed, KernelJson.Canonical(executed.Errors));
        Assert.Equal("Teenuste müük", simulated.Steps[1].AccountNames["3000"]);
        Assert.Equal("Teenuste müük", executed.Steps[1].AccountNames["3000"]);
        Assert.NotNull(explained);
        var lines = Assert.Single(explained.Entries).Lines;
        Assert.Equal("Teenuste müük", lines.Single(l => l.Line.Account == "3000").AccountName);
        Assert.Equal("Nõuded ostjate vastu", lines.Single(l => l.Line.Account == "1200").AccountName);
    }

    private async Task<JsonObject[]> AllJournalLinesAsync(string account)
    {
        var lines = new List<JsonObject>();
        string? after = null;
        for (var page = 0; page < 100; page++)
        {
            var path = $"/queries/{FinanceReadNames.AccountJournalLines}?account={account}&limit=2" + (after is null ? "" : "&after=" + Uri.EscapeDataString(after));
            using var response = await GetAsync(fixture.Host, path, fixture.Accountant, DemoId);
            lines.AddRange(Arr(await OkBodyAsync(response, path)).Select(Obj));
            after = response.Headers.TryGetValues("X-Next-After", out var next) ? next.Single() : null;
            if (after is null)
            {
                return [.. lines];
            }
        }

        throw new InvalidOperationException("The journal lines never ended their paging.");
    }

    private async Task<JsonNode> ExplainAsync(JsonObject target)
    {
        using var response = await CommandAsync(ContractEndpoints.ExplainPath, fixture.Accountant, new JsonObject { ["target"] = target });
        return await OkBodyAsync(response, "POST /explain");
    }

    private async Task<HttpResponseMessage> CommandAsync(string path, string token, JsonObject body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        return await fixture.Host.Client.SendAsync(request, Ct);
    }
}

/// <summary>
/// The demo company (Estonian pack, 2026 open), customer C, SI-1 = spec V1 (434.00) posted on 5 Nov, then 1200 renamed
/// to <see cref="Renamed"/> and 1210 blocked, both after the posting.
/// </summary>
public sealed class SeededChartOfAccountsHost : IAsyncLifetime
{
    public const string Renamed = "Ostjate nõuded";

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000a0c1");

    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    public string Accountant => _accountant?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _accountant;

    public string Admin => _admin?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _admin;

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(await _postgres.CreateDatabaseAsync(), modules: SalesModules());
        var kernel = KernelOf(_host);

        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(kernel, Demo, Customer(CustomerC, "Põhja Puit OÜ", "10000001"));
        await GivenAsync(kernel, Demo, V1Invoice(CustomerC));
        await GivenAsync(kernel, Demo, new UpdateAccount(Guid.NewGuid(), "1200", Name: Renamed), new UpdateAccount(Guid.NewGuid(), "1210", Blocked: true));

        _accountant = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, AccountantScopes);
        _admin = await FixtureToken.SignInAsync(_host, DevTenant.Admin, AdminScopes);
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
