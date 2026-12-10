using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec purchases P54, P56 and P58 on the read surface the web app uses (ADR 0008), on the real host with identity
/// and the PostgreSQL kernel: the vendor record and list with what the company owes each vendor, the purchase invoice
/// and credit memo records, the purchase invoice list and the lookups the purchase forms pick from. One seeded
/// database for the class; no test writes. Needs Docker.
/// </summary>
public sealed class PurchaseReadSurfaceTests(SeededPurchaseReadHost fixture) : IClassFixture<SeededPurchaseReadHost>
{
    private static readonly string VendorVId = SeededPurchaseReadHost.VendorV.ToString("D");
    private static readonly string VendorWId = SeededPurchaseReadHost.VendorW.ToString("D");

    private Task<JsonNode> AccountantGetAsync(string path) => OkAsync(fixture.Host, path, fixture.Accountant, DemoId);

    [Fact]
    public async Task P56_the_vendor_record_shows_its_card_what_the_company_owes_and_the_bank_accounts_apart_from_the_pending_change()
    {
        // [SCENARIO] P56 / open question 13: the balance is what the company owes the vendor, as a positive amount
        // (minus the ledger balance on 2100): PI-1's 421.60. W's only invoice was credited, so the company owes it 0.00.
        // V was created with an IBAN that no person confirmed: nothing in effect, the IBAN pending.
        var v = Obj(await AccountantGetAsync("/records/vendor/" + VendorVId));
        var values = Obj(v["values"]);
        var w = Obj(Obj(await AccountantGetAsync("/records/vendor/" + VendorWId))["values"]);

        Assert.Equal(VendorVId, Str(v["id"]));
        Assert.Equal(PurchaseStreams.Vendor(new(Demo), SeededPurchaseReadHost.VendorV).ToString(), Str(v["stream"]));
        Assert.Equal(1L, v["version"]!.GetValue<long>());
        Assert.Equal("Kontoritarbed OÜ", Str(values["name"]));
        Assert.Equal("10000002", Str(values["registrationNumber"]));
        Assert.Equal("EE100000002", Str(values["vatNumber"]));
        Assert.Equal("DOMESTIC", Str(values["postingGroup"]));
        Assert.Equal(14, values["paymentTermsDays"]!.GetValue<int>());
        Assert.Equal(421.60m, Dec(values["balance"]));
        Assert.Empty(Arr(values["bankAccounts"]));
        Assert.Equal([SeededPurchaseReadHost.IbanA], Column(values["pendingBankAccounts"], "iban"));
        Assert.Equal(0m, Dec(w["balance"]));
    }

    [Fact]
    public async Task P54_the_vendor_list_is_sorted_by_name_with_what_the_company_owes_each_vendor()
    {
        var rows = await AccountantGetAsync("/queries/" + PurchaseReadNames.VendorList);

        Assert.Equal(["Cloudware Ltd", "Kontoritarbed OÜ"], Column(rows, "name"));
        Assert.Equal([VendorWId, VendorVId], Column(rows, "id"));
        Assert.Equal([0m, 421.60m], Arr(rows).Select(r => Dec(Obj(r)["balance"])).ToArray());
        Assert.Equal(["EU", "DOMESTIC"], Column(rows, "postingGroup"));
    }

    [Fact]
    public async Task P58_a_posted_purchase_invoice_reads_back_with_its_vendor_its_vendors_number_its_amounts_and_lines()
    {
        // [SCENARIO] P58 / P21 read back: PI-1 of vendor V, the vendor's A-1001 dated 3 Nov, due 17 Nov, 340.00 + 81.60.
        var record = Obj(await AccountantGetAsync("/records/" + PurchaseReadNames.Invoice + "/PI-1"));
        var values = Obj(record["values"]);

        Assert.Equal("PI-1", Str(record["id"]));
        Assert.Equal(PurchaseStreams.Invoice(new(Demo), "PI-1").ToString(), Str(record["stream"]));
        Assert.Equal("PI-1", Str(values["number"]));
        Assert.Equal("posted", Str(values["status"]));
        Assert.Null(values["creditMemoNo"]);
        Assert.Equal(VendorVId, Str(Obj(values["vendor"])["id"]));
        Assert.Equal("Kontoritarbed OÜ", Str(Obj(values["vendor"])["label"]));
        Assert.Equal("A-1001", Str(values["vendorInvoiceNo"]));
        Assert.Equal("2026-11-03", Str(values["documentDate"]));
        Assert.Equal("2026-11-05", Str(values["postingDate"]));
        Assert.Equal("2026-11-17", Str(values["dueDate"]));
        Assert.Equal("EUR", Str(values["currency"]));
        Assert.Equal("340.00", Raw(values["net"]));
        Assert.Equal("81.60", Raw(values["tax"]));
        Assert.Equal("421.60", Raw(values["total"]));

        var lines = Arr(values["lines"]);
        Assert.Equal(["Paper", "Courier"], Column(lines, "description"));
        Assert.Equal(["4000", "4100"], Column(lines, "account"));
        Assert.Equal([300.00m, 40.00m], lines.Select(l => Dec(Obj(l)["amount"])).ToArray());
    }

    [Fact]
    public async Task P58_a_credited_purchase_invoice_shows_its_credit_memo_and_the_credit_memo_links_back()
    {
        var invoice = Obj(Obj(await AccountantGetAsync("/records/" + PurchaseReadNames.Invoice + "/PI-2"))["values"]);
        var memo = Obj(Obj(await AccountantGetAsync("/records/" + PurchaseReadNames.CreditMemo + "/PC-1"))["values"]);

        Assert.Equal(("credited", "PC-1"), (Str(invoice["status"]), Str(invoice["creditMemoNo"])));
        Assert.Equal("PC-1", Str(memo["number"]));
        Assert.Equal("PI-2", Str(Obj(memo["invoice"])["id"]));
        Assert.Equal(VendorWId, Str(Obj(memo["vendor"])["id"]));
        Assert.Equal("200.00", Raw(memo["total"]));
    }

    [Fact]
    public async Task P54_the_purchase_invoice_list_shows_both_invoices_and_filters_by_vendor()
    {
        var all = await AccountantGetAsync("/queries/" + PurchaseReadNames.InvoiceList);
        var ofV = await AccountantGetAsync("/queries/" + PurchaseReadNames.InvoiceList + "?vendorId=" + VendorVId);

        // slice-1-hardening H12: document lists are newest first; both are posted on 5 Nov, so the higher number leads.
        Assert.Equal(["PI-2", "PI-1"], Column(all, "number"));
        var pi1 = Find(all, "number", "PI-1");
        Assert.Equal((VendorVId, "Kontoritarbed OÜ", "A-1001", "posted"), (Str(pi1["vendorId"]), Str(pi1["vendorName"]), Str(pi1["vendorInvoiceNo"]), Str(pi1["status"])));
        Assert.Equal("421.60", Raw(pi1["total"]));
        Assert.Equal("credited", Str(Find(all, "number", "PI-2")["status"]));
        Assert.Equal(["PI-1"], Column(ofV, "number"));
    }

    [Fact]
    public async Task P55_P57_the_purchase_lookups_offer_vendor_groups_and_only_accounts_a_line_may_post_to()
    {
        // [SCENARIO] P55: the vendor form picks a vendor posting group. P57 / P36: the line's account picker offers the
        // expense accounts and never a control account (2100 payables, 1200 receivables), which a line may not name.
        var groups = Arr(await AccountantGetAsync("/lookup/" + PurchaseReadNames.VendorPostingGroup));
        var accounts = await AccountantGetAsync("/lookup/" + FinanceReadNames.PostingAccount + "?limit=100");
        var vendors = await AccountantGetAsync("/lookup/" + PurchaseReadNames.Vendor + "?q=kontor");

        Assert.Equal(["DOMESTIC", "EU", "FOREIGN"], groups.Select(g => Str(Obj(g)["id"])).Order(StringComparer.Ordinal).ToArray());
        Assert.All(groups, g => Assert.False(string.IsNullOrWhiteSpace(Str(Obj(g)["detail"]))));
        var accountIds = Column(accounts, "id");
        Assert.Contains("4000", accountIds);
        Assert.Contains("4100", accountIds);
        Assert.DoesNotContain("2100", accountIds);
        Assert.DoesNotContain("1200", accountIds);
        Assert.Equal("Mitmesugused tegevuskulud", Str(Find(accounts, "id", "4100")["detail"]));
        Assert.Equal([VendorVId], Column(vendors, "id"));
    }
}

/// <summary>
/// One host and database for the purchase read tests: the demo company (current Estonian pack, 2026 open), vendor V
/// (DOMESTIC, 14 days, an unconfirmed IBAN) and vendor W (EU, 30 days); PI-1 is spec P21 for V (421.60), PI-2 spec P27
/// for W (200.00, reverse charge), credited in full by PC-1 on 20 Nov.
/// </summary>
public sealed class SeededPurchaseReadHost : IAsyncLifetime
{
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");
    public static readonly Guid VendorW = new("00000000-0000-4000-8000-00000000f0f2");

    public const string IbanA = "EE382200221020145685";

    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    /// <summary>accountant@dev with the Slice 1 web scopes: reading needs a role in the company, not a command scope.</summary>
    public string Accountant => _accountant?.Value ?? throw new InvalidOperationException("The fixture has not signed in.");

    private FixtureToken? _accountant;

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _host = await IdentityTestHost.StartOnDatabaseAsync(
            await _postgres.CreateDatabaseAsync(),
            modules: [new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()]);
        var kernel = KernelOf(_host);

        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            new CreateVendor(Guid.NewGuid(), VendorV, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10000002", "EE100000002", "Pärnu mnt 10, Tallinn", [new VendorBankAccount(IbanA)], VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            new CreateVendor(Guid.NewGuid(), VendorW, "Cloudware Ltd", EstonianPostingGroups.EuropeanUnion, 30, null, "IE6388047V", "1 Dock Road, Dublin", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Eu));
        await GivenAsync(
            kernel,
            Demo,
            new PostPurchaseInvoice(
                Guid.NewGuid(), VendorV, "A-1001", new DateOnly(2026, 11, 3), Nov5,
                [
                    new PurchaseLine("Paper", 2m, 150.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard),
                    new PurchaseLine("Courier", 1m, 40.00m, "4100", EstonianTaxCategories.Standard),
                ]),
            new PostPurchaseInvoice(
                Guid.NewGuid(), VendorW, "IE-77", new DateOnly(2026, 11, 2), Nov5,
                [new PurchaseLine("Hosting", 1m, 200.00m, "4100", EstonianTaxCategories.ReverseChargePurchase)]),
            new PostPurchaseCreditMemo(Guid.NewGuid(), "PI-2", new DateOnly(2026, 11, 20)));

        _accountant = await FixtureToken.SignInAsync(_host, DevTenant.Accountant, AccountantScopes);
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
