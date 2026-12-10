using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// docs/specs/slice-4/list-usability.md LU37 (#245): search, sort, status and posting date filters on the purchase lists,
/// in memory. Vendors Kontoritarbed OÜ (V) and Cloudware Ltd (W); PI-1 V A-1001 on 2 Nov, PI-2 W IE-77 on 3 Nov, PI-3 V
/// A-1002 on 4 Nov, PI-4 W IE-78 on 6 Nov; PI-3 credited by PC-1 (vendor credit memo KR-9) on 10 Nov.
/// </summary>
public sealed class ListUsabilityPurchaseTests
{
    private static InMemoryKernel Kernel() => NewKernel(
        null,
        NewVendor(),
        NewVendorW(),
        new PostPurchaseInvoice(Id(), VendorV, "A-1001", Day("2026-11-02"), Day("2026-11-02"), [Line(1m, 10m)]),
        new PostPurchaseInvoice(Id(), VendorW, "IE-77", Day("2026-11-03"), Day("2026-11-03"), [Line(1m, 20m)]),
        new PostPurchaseInvoice(Id(), VendorV, "A-1002", Day("2026-11-04"), Day("2026-11-04"), [Line(1m, 30m)]),
        new PostPurchaseInvoice(Id(), VendorW, "IE-78", Day("2026-11-06"), Day("2026-11-06"), [Line(1m, 40m)]),
        CreditMemo("PI-3", Day("2026-11-10"), "KR-9"));

    private static QueryRequest Request(
        string? q = null,
        string? sort = null,
        IReadOnlyDictionary<string, string>? filters = null,
        (DateOnly? From, DateOnly? To)? postingDate = null,
        int limit = 2) =>
        new(filters ?? new Dictionary<string, string>(), null, limit)
        {
            Search = q,
            Sort = sort is null ? null : new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')),
            Ranges = postingDate is { } r ? new Dictionary<string, QueryRange> { ["postingDate"] = new(r.From, r.To) } : new Dictionary<string, QueryRange>(),
        };

    private static async Task<List<TRow>> All<TRow>(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var definition = Assert.Single(kernel.Catalog.Queries, x => x.Name == query);
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());
        var rows = new List<TRow>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = await definition.Read(scope, request, Ct);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    private static async Task<string[]> Invoices(InMemoryKernel kernel, QueryRequest request) =>
        [.. (await All<PurchaseInvoiceListRow>(kernel, PurchaseReadNames.InvoiceList, request)).Select(r => r.Number)];

    [Fact]
    public async Task LU37_the_purchase_invoice_list_searches_vendor_names_and_vendor_invoice_numbers()
    {
        var kernel = Kernel();

        Assert.Equal(["PI-4", "PI-2"], await Invoices(kernel, Request(q: "cloud")));
        Assert.Equal(["PI-3"], await Invoices(kernel, Request(q: "a-1002")));
        Assert.Equal(["PI-4", "PI-2"], await Invoices(kernel, Request(q: "ie-7")));
        Assert.Equal(["PI-1"], await Invoices(kernel, Request(q: "pi-1")));
        Assert.Empty(await Invoices(kernel, Request(q: "loud")));
    }

    [Fact]
    public async Task LU37_the_purchase_invoice_list_filters_status_and_posting_dates_and_sorts_by_vendor()
    {
        var kernel = Kernel();

        Assert.Equal(["PI-3"], await Invoices(kernel, Request(filters: new Dictionary<string, string> { ["status"] = "credited" })));
        Assert.Equal(["PI-4", "PI-2", "PI-1"], await Invoices(kernel, Request(filters: new Dictionary<string, string> { ["status"] = "posted" })));
        Assert.Equal(["PI-3", "PI-2"], await Invoices(kernel, Request(postingDate: (Day("2026-11-03"), Day("2026-11-04")))));
        Assert.Equal(["PI-2", "PI-4", "PI-1", "PI-3"], await Invoices(kernel, Request(sort: "vendorName")));
        Assert.Equal(["PI-3", "PI-1", "PI-4", "PI-2"], await Invoices(kernel, Request(sort: "-vendorName")));
        Assert.Equal(["PI-1", "PI-2", "PI-3", "PI-4"], await Invoices(kernel, Request(sort: "postingDate")));
    }

    [Fact]
    public async Task LU37_the_vendor_list_searches_and_sorts_by_name()
    {
        var kernel = Kernel();

        var cloud = await All<VendorListRow>(kernel, PurchaseReadNames.VendorList, Request(q: "CLOUD"));
        var byReg = await All<VendorListRow>(kernel, PurchaseReadNames.VendorList, Request(q: VendorVReg));
        var descending = await All<VendorListRow>(kernel, PurchaseReadNames.VendorList, Request(sort: "-name", limit: 1));

        Assert.Equal([VendorWName], cloud.Select(v => v.Name));
        Assert.Equal([VendorVName], byReg.Select(v => v.Name));
        Assert.Equal([VendorVName, VendorWName], descending.Select(v => v.Name));
    }

    [Fact]
    public async Task LU37_the_purchase_credit_memo_list_searches_the_invoice_and_the_vendors_credit_memo_number()
    {
        var kernel = Kernel();

        var byInvoice = await All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(q: "pi-3"));
        var byVendorNo = await All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(q: "kr-9"));
        var none = await All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(q: "pi-1"));
        var later = await All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(postingDate: (Day("2026-11-11"), null)));
        var onTheDay = await All<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, Request(postingDate: (Day("2026-11-10"), Day("2026-11-10"))));

        Assert.Equal(["PI-3"], byInvoice.Select(r => r.InvoiceNo));
        Assert.Equal(["PI-3"], byVendorNo.Select(r => r.InvoiceNo));
        Assert.Empty(none);
        Assert.Empty(later);
        Assert.Equal(["PI-3"], onTheDay.Select(r => r.InvoiceNo));
    }
}
