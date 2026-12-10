using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>5100 extra vendors, 6000 invoices of V on 30 dates, 2 invoices of W (one credited); seeded once, in memory.</summary>
public sealed class ManyPurchaseDocuments
{
    public const int Invoices = 6000;

    public const int ExtraVendors = 5100;

    public static readonly DateOnly Oct1 = new(2026, 10, 1);

    public ManyPurchaseDocuments()
    {
        Kernel = NewKernel(null, NewVendor(), NewVendorW());
        Given(Kernel, TestContexts.Default, [.. Enumerable.Range(0, ExtraVendors).Select(i => (Command)NewVendor(ExtraVendorId(i), name: FormattableString.Invariant($"vendor {i:D4}")))]);
        for (var i = 0; i < Invoices; i++)
        {
            Run(Kernel, TestContexts.Default, new PostPurchaseInvoice(Id(), VendorV, "A-" + i.ToString(CultureInfo.InvariantCulture), Oct1.AddDays(i % 30), Oct1.AddDays(i % 30), [Line(1m, 10m)]));
        }

        Run(Kernel, TestContexts.Default, new PostPurchaseInvoice(Id(), VendorW, "W-1", Nov3, Nov3, [Line(1m, 50m)]));
        Run(Kernel, TestContexts.Default, new PostPurchaseInvoice(Id(), VendorW, "W-2", Nov5, Nov5, [Line(1m, 60m)]));
    }

    public InMemoryKernel Kernel { get; }

    /// <summary>
    /// The id of extra vendor <paramref name="i"/>: "vendor 5000".."vendor 5099" get the lowest ids, so they lead the
    /// "VEN" options a name search opens (ADR 0024 consequence 2: a name prefix, then id); within each group ids run
    /// in reverse order of the names, so id order is never name order.
    /// </summary>
    public static Guid ExtraVendorId(int i) =>
        Guid.Parse(FormattableString.Invariant($"{(i is >= 5000 and < 5100 ? 0 : 1):x8}-0000-0000-0000-{ExtraVendors - i:x12}"));
}

/// <summary>
/// docs/specs/paged-read-models.md L20-L24 for purchasing (#256): the vendor list and the purchase document lists past
/// the old 5000 cap, every page O(page), newest first, a vendor's documents from its own partition.
/// </summary>
public sealed class PagedPurchaseListTests(ManyPurchaseDocuments data) : IClassFixture<ManyPurchaseDocuments>
{
    private static int Number(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    [Fact]
    public async Task L23_the_purchase_invoice_list_pages_through_6002_invoices_once_each_newest_first()
    {
        // [SCENARIO] L23, L20, L21: 6002 invoices (V's 6000 and W's 2) in pages of 500, each page O(page); posting date
        // descending, then number descending in number order; every invoice once.
        var rows = await PagedReadProbe.AllAsync<PurchaseInvoiceListRow>(data.Kernel, PurchaseReadNames.InvoiceList, null, QueryDefinition.MaxLimit, Ct);

        Assert.Equal(ManyPurchaseDocuments.Invoices + 2, rows.Count);
        Assert.Equal(rows.Count, rows.Select(r => r.Number).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(rows.OrderByDescending(r => r.PostingDate).ThenByDescending(r => Number(r.Number)).Select(r => r.Number), rows.Select(r => r.Number));
        Assert.Equal("W-2", rows[0].VendorInvoiceNo);
    }

    [Fact]
    public async Task L22_one_vendors_invoices_are_read_from_its_partition()
    {
        // [SCENARIO] L22: W's 2 invoices among 6002, newest first, without reading V's.
        var rows = await PagedReadProbe.AllAsync<PurchaseInvoiceListRow>(data.Kernel, PurchaseReadNames.InvoiceList, new Dictionary<string, string> { ["vendorId"] = VendorW.ToString("D") }, QueryDefinition.DefaultLimit, Ct);

        Assert.Equal(["W-2", "W-1"], rows.Select(r => r.VendorInvoiceNo));
    }

    [Fact]
    public async Task L20_L21_the_vendor_list_pages_through_5102_vendors_by_name_ignoring_case()
    {
        // [SCENARIO] L20, L21 with ADR 0024 consequence 2: a vendor's name is personal data, so the list sorts by the
        // name's 3-letter prefix ignoring case, then by id - not by the whole name. Every vendor once, each page O(page).
        var rows = await PagedReadProbe.AllAsync<VendorListRow>(data.Kernel, PurchaseReadNames.VendorList, null, QueryDefinition.MaxLimit, Ct);

        Assert.Equal(ManyPurchaseDocuments.ExtraVendors + 2, rows.Count);
        Assert.Equal(
            rows.OrderBy(r => r.Name.Trim().ToUpperInvariant()[..3], StringComparer.Ordinal).ThenBy(r => r.Id, StringComparer.Ordinal).Select(r => r.Id),
            rows.Select(r => r.Id));
        Assert.Equal(rows.Count, rows.Select(r => r.Id).Distinct(StringComparer.Ordinal).Count());
        var extra = rows.Where(r => r.Name.StartsWith("vendor ", StringComparison.Ordinal)).ToArray();
        Assert.Equal(
            Enumerable.Range(0, ManyPurchaseDocuments.ExtraVendors).Select(ManyPurchaseDocuments.ExtraVendorId).Select(id => id.ToString("D")).Order(StringComparer.Ordinal),
            extra.Select(r => r.Id));
        Assert.Equal(("vendor 5099", "vendor 5000", "vendor 4999"), (extra[0].Name, extra[99].Name, extra[100].Name)); // by id, though "vendor 0000" leads by whole name
    }

    [Fact]
    public async Task L24_the_vendor_and_purchase_invoice_lookups_search_by_prefix_reading_only_the_options()
    {
        // [SCENARIO] L24: "vendor 50" (any case) finds the 100 vendors "vendor 5000".."vendor 5099" but returns at most
        // limit; the invoice lookup finds W's invoices among 6002 by number prefix. ADR 0024 consequence 2: a vendor's
        // name is personal data, so the vendor search opens the options of the name's 3-letter prefix ("VEN": 5100
        // vendors, by id) and filters them in memory, reading at most 20 pages (spec personal-data open question 12
        // (d)) instead of O(limit); the invoice lookup (document numbers, not personal) still reads O(limit).
        var (vendors, vendorRead) = await PagedReadProbe.LookupAsync(data.Kernel, PurchaseReadNames.Vendor, "VENDOR 50", LookupDefinition.DefaultLimit, Ct);
        var lastNumber = (await PagedReadProbe.AllAsync<PurchaseInvoiceListRow>(data.Kernel, PurchaseReadNames.InvoiceList, new Dictionary<string, string> { ["vendorId"] = VendorW.ToString("D") }, 10, Ct))[0].Number;
        var (invoices, invoiceRead) = await PagedReadProbe.LookupAsync(data.Kernel, PurchaseReadNames.Invoice, lastNumber, LookupDefinition.DefaultLimit, Ct);

        Assert.Equal(LookupDefinition.DefaultLimit, vendors.Count);
        Assert.All(vendors, o => Assert.StartsWith("vendor 50", o.Label, StringComparison.Ordinal));
        Assert.Contains(invoices, o => o.Id == lastNumber);
        Assert.All(invoices, o => Assert.StartsWith(lastNumber, o.Id, StringComparison.OrdinalIgnoreCase));
        Assert.True(vendorRead <= 20 * PagedReadProbe.Bound(LookupDefinition.DefaultLimit), $"vendor lookup read {vendorRead} states");
        Assert.True(invoiceRead <= PagedReadProbe.Bound(LookupDefinition.DefaultLimit), $"invoice lookup read {invoiceRead} states");
    }

    [Fact]
    public async Task L22_the_credit_memo_list_by_invoice_reads_only_its_partition()
    {
        // [SCENARIO] L22, L25: a credit memo of W's newest invoice is listed under that invoice at once.
        var kernel = NewKernel(null, NewVendor(), NewVendorW(), new PostPurchaseInvoice(Id(), VendorW, "W-1", Nov3, Nov3, [Line(1m, 50m)]));
        var invoice = (await PagedReadProbe.AllAsync<PurchaseInvoiceListRow>(kernel, PurchaseReadNames.InvoiceList, null, 10, Ct)).Single().Number;

        Run(kernel, TestContexts.Default, CreditMemo(invoice, Nov5, "WC-1"));

        var memos = await PagedReadProbe.AllAsync<PurchaseCreditMemoListRow>(kernel, PurchaseReadNames.CreditMemoList, new Dictionary<string, string> { ["invoiceNo"] = invoice }, 10, Ct);
        var invoices = await PagedReadProbe.AllAsync<PurchaseInvoiceListRow>(kernel, PurchaseReadNames.InvoiceList, new Dictionary<string, string> { ["vendorId"] = VendorW.ToString("D") }, 10, Ct);
        Assert.Equal([("WC-1", VendorW.ToString("D"))], memos.Select(m => (m.VendorCreditMemoNo, m.VendorId)));
        Assert.Equal("credited", Assert.Single(invoices).Status);
    }
}
