using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>docs/specs/orders.md §11 Read models and explain, O1 rows: OR190–OR192, OR196–OR198.</summary>
public sealed class ReadModelTests
{
    // --- OR190 --------------------------------------------------------------------------------------------------------

    private static InMemoryKernel Or190Kernel() => NewKernel([
        .. GPr(),
        Or50(),
        CreatePo(V1, Nov(2), Main, PoLine(P, 1m, 4.00m)),
        CreatePoIn(Usd, V2, Nov(3), Shop, PoLine(W, 10m, 3.00m)),
        Issue("PO-3")]);

    [Fact]
    public async Task OR190_the_order_list_is_newest_first_with_totals_receipt_and_invoice_status_and_filters()
    {
        var kernel = Or190Kernel();

        var rows = await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList);
        Assert.Equal(new[] { "PO-3", "PO-2", "PO-1" }, rows.Select(r => r.No));
        var po1 = rows.Single(r => r.No == "PO-1");
        Assert.Equal((165.00m, FulfilmentStatus.Full, FulfilmentStatus.Partial, PurchaseOrderStatus.Issued, false),
            (po1.NetTotal, po1.ReceiptStatus, po1.InvoiceStatus, po1.Status, po1.ChangedSinceIssue));
        var po3 = rows.Single(r => r.No == "PO-3");
        Assert.Equal((V2, Usd, 30.00m, FulfilmentStatus.None, FulfilmentStatus.None), (po3.VendorId, po3.Currency, po3.NetTotal, po3.ReceiptStatus, po3.InvoiceStatus));

        var issuedV1 = await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList, Filter(("status", "issued"), ("vendorId", V1.ToString("D"))));
        Assert.Equal(new[] { "PO-1" }, issuedV1.Select(r => r.No));

        var widgets = await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList, Filter(("itemNo", W)));
        Assert.Equal(new[] { "PO-3", "PO-1" }, widgets.Select(r => r.No));

        // operations-web.md (#504) decision 5: the order date range is the orderDate range (orderDateFrom / orderDateTo), not from / to.
        var dated = await Assert.Single(kernel.Catalog.Queries, q => q.Name == OrderReadNames.PurchaseOrderList).Read(
            Scope(kernel),
            new QueryRequest(new Dictionary<string, string>(), null, 50) { Ranges = new Dictionary<string, QueryRange> { ["orderDate"] = new(Nov(2), Nov(2)) } },
            Ct);
        Assert.Equal(new[] { "PO-2" }, dated.Rows.Cast<PurchaseOrderListRow>().Select(r => r.No));
    }

    [Fact]
    public async Task OR190_paging_has_a_next_cursor_and_no_repeats()
    {
        var kernel = Or190Kernel();

        var first = await Page(kernel, OrderReadNames.PurchaseOrderList, null, null, 2);
        Assert.Equal(2, first.Rows.Count);
        Assert.NotNull(first.Next);
        var second = await Page(kernel, OrderReadNames.PurchaseOrderList, null, first.Next, 2);
        Assert.Null(second.Next);

        var all = first.Rows.Concat(second.Rows).Cast<PurchaseOrderListRow>().Select(r => r.No).ToArray();
        Assert.Equal(new[] { "PO-3", "PO-2", "PO-1" }, all);

        // Every page within the O(page) bound.
        Assert.Equal(3, (await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList, limit: 1)).Count);
    }

    // --- OR191 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR191_open_order_lines_list_what_is_left_to_receive_on_issued_orders()
    {
        var kernel = NewKernel([.. GPo(), Or30(), CreatePo(V1, Nov(1), Main, PoLine(W, 5m, 1m))]);

        var rows = await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines, Filter(("vendorId", V1.ToString("D"))));

        Assert.Equal(new[] { ("PO-1", 1, W, Main, 4m), ("PO-1", 2, W, Shop, 4m) },
            rows.Select(r => (r.OrderNo, r.LineNo, r.ItemNo, r.LocationCode, r.Outstanding)).OrderBy(r => r.LineNo));
        Assert.Single(await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines, Filter(("locationCode", Shop))));
        Assert.Empty(await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines, Filter(("vendorId", V2.ToString("D")))));

        Run(kernel, Or31());
        Assert.Empty(await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines, Filter(("vendorId", V1.ToString("D")))));
    }

    [Fact]
    public async Task OR191_open_order_lines_are_sorted_by_expected_date()
    {
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Main, PoLine(W, 1m, 1m, expectedDate: Nov(20)), PoLine(W, 1m, 1m, expectedDate: Nov(10))),
            Issue("PO-1"));

        var rows = await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines);
        Assert.Equal(new[] { 2, 1 }, rows.Select(r => r.LineNo));

        Assert.Equal(new[] { 2 }, (await All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines, Filter(("expectedTo", "2026-11-15")))).Select(r => r.LineNo));
    }

    // --- OR192 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR192_received_not_invoiced_totals_equal_minus_GRNI_per_vendor_and_overall()
    {
        var kernel = NewKernel([.. GPr(), Or50(), UsdOrder(), Issue("PO-2"), Receive("PO-2", Nov(10), RcLine(1, 10m))]);

        var rows = await NotInvoiced(kernel);
        Assert.Equal(
            new[] { ("GR-2", 1, 4m, 50.00m), ("GR-2", 2, 4m, 40.00m), ("GR-3", 1, 10m, 27.00m) },
            rows.Select(r => (r.ReceiptNo, r.ReceiptLineNo, r.Quantity, r.Value)).OrderBy(r => r.ReceiptNo).ThenBy(r => r.ReceiptLineNo));

        var v1 = await NotInvoiced(kernel, Filter(("vendorId", V1.ToString("D"))));
        Assert.Equal(90.00m, v1.Sum(r => r.Value));
        Assert.Equal(-90.00m, Balance(kernel, Grni, Party(V1)));
        var v2 = await NotInvoiced(kernel, Filter(("vendorId", V2.ToString("D"))));
        Assert.Equal(27.00m, v2.Sum(r => r.Value));
        Assert.Equal(-27.00m, Balance(kernel, Grni, Party(V2)));
        Assert.Equal((Usd, 3.000000m), (Assert.Single(v2).Currency, Assert.Single(v2).UnitPrice));
        Assert.Equal(-117.00m, Balance(kernel, Grni));
        Assert.Equal(117.00m, rows.Sum(r => r.Value));

        Assert.Equal(2, (await NotInvoiced(kernel, Filter(("receiptNo", "GR-2")))).Count);
        Assert.Equal(new[] { "GR-3" }, (await NotInvoiced(kernel, Filter(("orderNo", "PO-2")))).Select(r => r.ReceiptNo));
    }

    // --- OR196 --------------------------------------------------------------------------------------------------------

    private static async Task<ExplainedLine> ExplainLine(InMemoryKernel kernel, PostedEntry entry, Func<JournalLine, bool> which)
    {
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => which(x.l)).i;
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(Assert.Single(explanation.Entries).Lines);
    }

    private static string Fact(ExplainedLine line, string code)
    {
        var fact = Assert.Single(line.Facts, f => f.Code == code);
        Assert.False(string.IsNullOrWhiteSpace(fact.Label), $"Fact {code} needs a label.");
        return fact.Value;
    }

    [Fact]
    public async Task OR196_explain_names_the_receipt_order_vendor_C_D_the_share_and_the_agent()
    {
        var kernel = NewKernel(GPr());
        Run(kernel, Or50(), TestContexts.AgentForUser);

        // PI-1's GRNI line.
        var grniEntry = Entries(kernel, "PI-1").Single(e => e.Entry.Lines.Any(l => l.Account == Grni));
        var grni = await ExplainLine(kernel, grniEntry, l => l.Account == Grni);
        Assert.Equal(Party(V1), grni.Line.Party);
        Assert.Equal(("GR-1", 1m, "PO-1"), (Fact(grni, OrderLineFacts.Receipt), Dec(Fact(grni, OrderLineFacts.ReceiptLine)), Fact(grni, OrderLineFacts.Order)));
        Assert.Equal((75.00m, 3.00m), (Dec(Fact(grni, OrderLineFacts.Cleared)), Dec(Fact(grni, OrderLineFacts.Difference))));
        var trace = (await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(grniEntry.Sequence)), Ct))!.Entries.Single().Command;
        Assert.Equal((TestContexts.AgentForUser.Actor, TestContexts.AgentForUser.OnBehalfOf), (trace.Actor, trace.OnBehalfOf));

        // The price difference's inventory line.
        var stockEntry = Entries(kernel, "PI-1").Single(e => e.Entry.Lines.Any(l => l.Account == InventoryAccount));
        var stock = await ExplainLine(kernel, stockEntry, l => l.Account == InventoryAccount);
        Assert.Equal(("PI-1", "GR-1", 1m), (Fact(stock, OrderLineFacts.Invoice), Fact(stock, OrderLineFacts.Receipt), Dec(Fact(stock, OrderLineFacts.ReceiptLine))));
        Assert.Equal((10m, 6m, 3.00m), (Dec(Fact(stock, OrderLineFacts.OnHand)), Dec(Fact(stock, OrderLineFacts.MatchedQuantity)), Dec(Fact(stock, OrderLineFacts.Share))));

        // GR-1's GRNI line: the receipt of PO-1 line 1, W 6 × 12.50.
        var receipt = await ExplainLine(kernel, Assert.Single(Entries(kernel, "GR-1")), l => l.Account == Grni);
        Assert.Equal(("GR-1", "PO-1", 1m), (Fact(receipt, OrderLineFacts.Receipt), Fact(receipt, OrderLineFacts.Order), Dec(Fact(receipt, OrderLineFacts.OrderLine))));
        Assert.Equal((6m, 12.50m), (Dec(Fact(receipt, OrderLineFacts.Quantity)), Dec(Fact(receipt, OrderLineFacts.UnitPrice))));
    }

    // --- OR197 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR197_the_stock_ledger_shows_the_order_documents_kind_and_number_newest_first()
    {
        var kernel = NewKernel([.. GPr(), Or50()]);

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("itemNo", W), ("locationCode", Main)));

        Assert.Equal(new[] { ("PI-1", StockMovementKind.PriceDifference, 0m, 3.00m), ("GR-2", StockMovementKind.PurchaseReceipt, 4m, 50.00m), ("GR-1", StockMovementKind.PurchaseReceipt, 6m, 75.00m) },
            rows.Select(r => (r.DocumentNo, r.Kind, r.Quantity, r.Value)));
    }

    // --- OR198 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR198_a_page_of_received_not_invoiced_reads_O_page_states()
    {
        // 400 receipts of one unit each: a page that read every receipt would exceed the bound (4 × 51 + 20 = 224).
        const int receipts = 400;
        var kernel = NewKernel(CreatePo(V1, Nov(1), Shop, PoLine(W, receipts, 1.00m)), Issue("PO-1"));
        for (var i = 0; i < receipts; i++)
        {
            Run(kernel, Receive("PO-1", Nov(2), RcLine(1, 1m)));
        }

        var page = await Page(kernel, OrderReadNames.ReceivedNotInvoiced, Filter(("vendorId", V1.ToString("D"))), null, 50);
        Assert.Equal(50, page.Rows.Count);
        Assert.NotNull(page.Next);

        var all = await NotInvoiced(kernel, Filter(("vendorId", V1.ToString("D"))));
        Assert.Equal(receipts, all.Count);
        Assert.Equal(receipts, all.Select(r => r.ReceiptNo).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(-(decimal)receipts, Balance(kernel, Grni));
    }

    [Fact]
    public async Task OR198_the_other_order_lists_read_O_page_states()
    {
        var kernel = NewKernel(CreatePo(V1, Nov(1), Shop, PoLine(W, 120m, 1.00m)), Issue("PO-1"));
        for (var i = 0; i < 120; i++)
        {
            Run(kernel, Receive("PO-1", Nov(2), RcLine(1, 1m)));
            Run(kernel, CreatePo(V1, Nov(2), Shop, PoLine(W, 1m, 1.00m)));
        }

        Assert.Equal(121, (await All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList, limit: 20)).Count);
        Assert.Equal(120, (await All<PurchaseReceiptListRow>(kernel, OrderReadNames.ReceiptList, limit: 20)).Count);
    }
}
