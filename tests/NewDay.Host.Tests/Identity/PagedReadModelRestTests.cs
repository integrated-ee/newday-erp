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
/// docs/specs/paged-read-models.md L50-L53 (#256, #251) over REST on the real host with identity and the PostgreSQL
/// kernel: a customer's open items by due date, paged with X-Next-After and changed at once by a payment; the customer
/// lookup by word start; a vendor's purchase invoices newest first; a forged cursor. Each test has its own database.
/// Needs Docker.
/// </summary>
public sealed class PagedReadModelRestTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Saeveski = new("00000000-0000-4000-8000-0000000256c1");
    private static readonly Guid Aknad = new("00000000-0000-4000-8000-0000000256c2");
    private static readonly Guid Vendor = new("00000000-0000-4000-8000-0000000256f1");
    private static readonly DateOnly Nov3 = new(2026, 11, 3);
    private static readonly DateOnly Nov4 = new(2026, 11, 4);

    private static IModule[] Modules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    /// <summary>
    /// The demo company; customers "Kõrve Saeveski OÜ" (SI-1 due 19 Nov, SI-2 due 12 Nov, SI-3 due 26 Nov, 124.00 each)
    /// and "Aknad ja Uksed AS"; vendor V with invoices A-1, A-2, A-3 posted 3, 4 and 5 Nov.
    /// </summary>
    private async Task<(IdentityTestHost Host, string Token)> StartAsync()
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: Modules());
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(Saeveski, "Kõrve Saeveski OÜ", "10002561"),
            Customer(Aknad, "Aknad ja Uksed AS", "10002562"),
            new NewInvoice(Guid.NewGuid(), Saeveski, Nov5, [Line(1m, 100m)]),
            new NewInvoice(Guid.NewGuid(), Saeveski, Nov5, [Line(1m, 100m)], DueDate: new DateOnly(2026, 11, 12)),
            new NewInvoice(Guid.NewGuid(), Saeveski, Nov5, [Line(1m, 100m)], DueDate: new DateOnly(2026, 11, 26)),
            new CreateVendor(Guid.NewGuid(), Vendor, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10002563", "EE100002563", "Pärnu mnt 10, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            Bill("A-1", Nov3),
            Bill("A-2", Nov4),
            Bill("A-3", Nov5));
        var token = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        return (host, token);
    }

    private static PostPurchaseInvoice Bill(string vendorNo, DateOnly date) =>
        new(Guid.NewGuid(), Vendor, vendorNo, date, date, [new PurchaseLine("Paper", 1m, 10m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]);

    /// <summary>Each page of a list through X-Next-After.</summary>
    private static async Task<List<JsonArray>> PagesAsync(IdentityTestHost host, string token, string path)
    {
        var pages = new List<JsonArray>();
        string? after = null;
        for (var guard = 0; guard < 20; guard++)
        {
            var url = after is null ? path : path + "&after=" + Uri.EscapeDataString(after);
            using var response = await GetAsync(host, url, token, DemoId);
            pages.Add(Arr(await OkBodyAsync(response, url)));
            if (!response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next))
            {
                return pages;
            }

            after = Assert.Single(next);
        }

        throw new InvalidOperationException(path + " did not end within 20 pages.");
    }

    [Fact]
    public async Task L50_a_customers_open_items_page_by_due_date_and_a_payment_removes_the_paid_one_at_once()
    {
        // [SCENARIO] L50: SI-2 (due 12 Nov), SI-1 (19 Nov) on page 1 of 2, SI-3 (26 Nov) on page 2; PR-1 pays SI-2 in
        // full and the very next read lists SI-1 and SI-3 only (the paid invoice and the fully applied payment leave
        // in the payment's commit).
        var (host, token) = await StartAsync();
        await using var _ = host;
        var path = "/queries/" + PaymentReadNames.OpenItemList + "?partyId=" + Saeveski.ToString("D") + "&limit=2";

        var before = await PagesAsync(host, token, path);
        await GivenAsync(KernelOf(host), Demo, new RecordReceivedPayment(Guid.NewGuid(), Saeveski, new DateOnly(2026, 11, 10), EstonianAccounts.Bank, 124.00m, null, null, [new PaymentApplication("SI-2", null)]));
        var after = await PagesAsync(host, token, path);

        Assert.Equal([2, 1], before.Select(p => p.Count).ToArray());
        Assert.Equal(["SI-2", "SI-1", "SI-3"], before.SelectMany(p => Column(p, "number")).ToArray());
        Assert.Equal(["SI-1", "SI-3"], after.SelectMany(p => Column(p, "number")).ToArray());
        Assert.Equal([124.00m, 124.00m], after.SelectMany(p => p).Select(r => Dec(Obj(r)["remaining"])).ToArray());
    }

    [Fact]
    public async Task L51_the_customer_lookup_matches_the_start_of_a_name_word_only()
    {
        var (host, token) = await StartAsync();
        await using var _ = host;

        var saev = Arr(await OkAsync(host, "/lookup/customer?q=saev", token, DemoId));
        var inside = Arr(await OkAsync(host, "/lookup/customer?q=eveski", token, DemoId));
        var aknad = Arr(await OkAsync(host, "/lookup/customer?q=UKSED", token, DemoId));

        Assert.Equal([Saeveski.ToString("D")], Column(saev, "id"));
        Assert.Empty(inside);
        Assert.Equal([Aknad.ToString("D")], Column(aknad, "id"));
    }

    [Fact]
    public async Task L52_a_vendors_purchase_invoices_page_newest_first()
    {
        var (host, token) = await StartAsync();
        await using var _ = host;

        var pages = await PagesAsync(host, token, "/queries/" + PurchaseReadNames.InvoiceList + "?vendorId=" + Vendor.ToString("D") + "&limit=2");

        Assert.Equal([2, 1], pages.Select(p => p.Count).ToArray());
        Assert.Equal(["A-3", "A-2", "A-1"], pages.SelectMany(p => Column(p, "vendorInvoiceNo")).ToArray());
    }

    [Fact]
    public async Task L53_a_forged_cursor_is_400_query_invalid_paging()
    {
        var (host, token) = await StartAsync();
        await using var _ = host;

        using var response = await GetAsync(host, "/queries/" + SalesReadNames.InvoiceList + "?after=garbage", token, DemoId);

        var error = await ErrorAsync(response, HttpStatusCode.BadRequest);
        Assert.Equal("query.invalid-paging", error.Code);
    }
}
