using System.Net;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// docs/specs/ui-polish.md over REST on the real host with identity and the PostgreSQL kernel: the party-scoped open-item
/// picker and the refusal of unknown lookup parameters (U35), the credit memo picker and reason (U11, U13), and the setup
/// lists, among them the number series' last number kept by the PostgreSQL kernel (U42, U44, U46). Each test has its own
/// database. Needs Docker.
/// </summary>
public sealed class UiPolishRestTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid CustomerA = new("00000000-0000-4000-8000-0000000246a1");
    private static readonly Guid CustomerB = new("00000000-0000-4000-8000-0000000246b1");

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>
    /// The demo company; customer A with SI-1 (434.00) and SI-2 (124.00), customer B with SI-3 (124.00), and a payment
    /// PR-1 of 50.00 from A left unapplied. Returns the accountant's and the admin's tokens.
    /// </summary>
    private async Task<(IdentityTestHost Host, string Accountant, string Admin)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(CustomerA, "Põhja Puit OÜ", "10002461"),
            Customer(CustomerB, "Aknad ja Uksed AS", "10002462"),
            V1Invoice(CustomerA),
            new NewInvoice(Guid.NewGuid(), CustomerA, Nov5, [Line(1m, 100m)]),
            new NewInvoice(Guid.NewGuid(), CustomerB, Nov5, [Line(1m, 100m)]),
            new RecordReceivedPayment(Guid.NewGuid(), CustomerA, new DateOnly(2026, 11, 10), EstonianAccounts.Bank, 50.00m));
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        return (host, accountant, admin);
    }

    // ---- U35 the party-scoped picker over REST ---------------------------------------------------------------------

    [Fact]
    public async Task U35_the_open_item_picker_filtered_by_party_offers_only_that_partys_items()
    {
        var (host, token, _) = await StartAsync();
        await using var _ = host;

        var a = Arr(await OkAsync(host, "/lookup/open-item?partyId=" + CustomerA.ToString("D"), token, DemoId));
        var aInvoices = Arr(await OkAsync(host, "/lookup/open-item?q=si&partyId=" + CustomerA.ToString("D"), token, DemoId));
        var ofPayment = Arr(await OkAsync(host, "/lookup/open-item?partyOf=PR-1", token, DemoId));
        var all = Arr(await OkAsync(host, "/lookup/open-item?q=si", token, DemoId));

        Assert.Equal(["PR-1", "SI-1", "SI-2"], Column(a, "id"));
        Assert.Equal(["SI-1", "SI-2"], Column(aInvoices, "id"));
        Assert.Equal(["SI-1", "SI-2"], Column(ofPayment, "id"));
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Column(all, "id"));
    }

    [Theory]
    [InlineData("/lookup/open-item?customerId=x", "customerId")]
    [InlineData("/lookup/customer?q=p&partyId=x", "partyId")]
    public async Task U35_a_lookup_parameter_that_is_not_a_filter_of_the_lookup_is_refused_naming_it(string path, string parameter)
    {
        // [SCENARIO] U35 (open question 7): an agent must never take an unfiltered list for a filtered one.
        var (host, token, _) = await StartAsync();
        await using var _ = host;

        var error = await RefusedAsync(host, path, token, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal((ContractErrorCodes.QueryUnknownFilter, parameter), (error.Code, error.Field));
    }

    // ---- U11, U13 credit memos over REST -------------------------------------------------------------------------------

    [Fact]
    public async Task U11_U13_a_credit_memo_with_a_reason_over_REST_takes_the_invoice_out_of_the_picker_and_shows_the_reason()
    {
        var (host, token, _) = await StartAsync();
        await using var _ = host;

        var before = Arr(await OkAsync(host, "/lookup/sales-invoice", token, DemoId));
        await PostCommandAsync(host, token, "sales.post-credit-memo", new JsonObject
        {
            ["commandId"] = Guid.NewGuid(),
            ["invoiceNo"] = "SI-1",
            ["postingDate"] = "2026-11-12",
            ["reason"] = " Wrong unit price ",
        }, DemoId);
        var after = Arr(await OkAsync(host, "/lookup/sales-invoice", token, DemoId));
        var memo = Obj(Obj(await OkAsync(host, "/records/sales-credit-memo/SC-1", token, DemoId))["values"]);

        Assert.Equal(["SI-1", "SI-2", "SI-3"], Column(before, "id").Order(StringComparer.Ordinal));
        Assert.Equal(["SI-2", "SI-3"], Column(after, "id").Order(StringComparer.Ordinal));
        Assert.Equal("Põhja Puit OÜ · 2026-11-05 · 124.00 EUR", Str(Find(after, "id", "SI-2")["detail"]));
        Assert.Equal(("Wrong unit price", "posted"), (Str(memo["reason"]), Str(memo["status"])));
    }

    // ---- U42, U44, U46 setup lists over REST -----------------------------------------------------------------------------

    [Fact]
    public async Task U42_the_general_posting_setup_shows_why_revenue_went_to_3000()
    {
        var (host, _, admin) = await StartAsync();
        await using var _ = host;

        var rows = Arr(await OkAsync(host, "/queries/" + FinanceReadNames.GeneralPostingSetupList + "?limit=500", admin, DemoId));
        var row = Find(rows, "id", EstonianPostingGroups.Domestic + ":" + EstonianPostingGroups.Services);
        var record = Obj(Obj(await OkAsync(host, "/records/general-posting-setup/DOMESTIC:SERVICES", admin, DemoId))["values"]);

        Assert.Equal(EstonianAccounts.Revenue, Str(row["salesAccount"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(row["salesAccountName"])), "the account's name is shown beside its number.");
        Assert.Equal(Str(row["salesAccount"]), Str(record["salesAccount"]));
    }

    [Fact]
    public async Task U44_the_periods_of_2026_are_listed_latest_first()
    {
        var (host, _, admin) = await StartAsync();
        await using var _ = host;

        var rows = Arr(await OkAsync(host, "/queries/" + FinanceReadNames.AccountingPeriodList, admin, DemoId));

        Assert.Equal(Enumerable.Range(1, 12).Reverse().Select(m => FormattableString.Invariant($"2026-{m:D2}-01")).ToArray(), Column(rows, "id"));
        Assert.All(Column(rows, "status"), s => Assert.Equal("open", s));
    }

    [Fact]
    public async Task U46_on_PostgreSQL_the_number_series_show_the_last_committed_number_and_ignore_a_simulation()
    {
        // [SCENARIO] U46 on the PostgreSQL kernel: the last sequence lives in the kernel's own table, not in the stream.
        var (host, _, admin) = await StartAsync();
        await using var _ = host;
        var simulated = await KernelOf(host).SimulateAsync(Seed(Demo), CommandPlan.Of(new NewInvoice(Guid.NewGuid(), CustomerB, Nov5, [Line(1m, 100m)])), Ct);
        Assert.True(simulated.Succeeded, "the simulation must succeed (and draw SI-4 only as a preview).");

        var rows = Arr(await OkAsync(host, "/queries/" + FinanceReadNames.NumberSeriesList, admin, DemoId));
        var si = Find(rows, "code", "SI");
        var record = Obj(Obj(await OkAsync(host, "/records/number-series/SI", admin, DemoId))["values"]);

        Assert.Equal(("SI-3", "SI-4"), (Str(si["lastNumber"]), Str(si["nextNumber"])));
        Assert.Equal(("SI-3", "SI-4"), (Str(record["lastNumber"]), Str(record["nextNumber"])));
        Assert.Equal(3L, await ((IStateStore)KernelOf(host)).LastNumberAsync(new TenantId(DevTenant.TenantId), new CompanyId(Demo), "SI", Ct));
    }
}
