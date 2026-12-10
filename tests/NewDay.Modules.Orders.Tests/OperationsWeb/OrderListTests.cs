using System.Globalization;
using System.Reflection;
using System.Text.Json;
using NewDay.Contracts;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OperationsWeb.OperationsWebReads;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.OperationsWeb;

/// <summary>
/// docs/specs/operations-web.md (#504) sections 2 and 3 on the Orders module's reads: the order, receipt, shipment and
/// return lists with the party name read at read time (decision 7), search, the order date and posting date ranges, the
/// new vendorId filters, the order posting setup list (OW22), the receipt's and shipment's <c>canInvoice</c> and
/// <c>invoiceLines</c> that the <i>Invoice</i> action prefills (OW33, OW34), the return records and their reversal (OW35–OW37),
/// the <c>sales-return</c> lookup (OW38), the per-read party cache (OW39a), the order documents' <c>documentEntity</c> on
/// the stock ledger (OW19), tenancy (OW90), replay (OW92), simulate (OW93) and the Estonian vendor term (decision 11).
/// Rows are read as JSON by their wire names.
/// </summary>
public sealed class OrderListTests
{
    private static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string G(Guid id) => id.ToString("D");

    /// <summary>A command read from JSON by the generated contract, as REST and MCP read it (m6); fails on any read error.</summary>
    private static Command ReadPrefilled(InMemoryKernel kernel, string command, JsonObject payload)
    {
        payload["commandId"] = Id().ToString("D");
        var contract = ContractSet.Generate(kernel.Catalog).FindCommand(command) ?? throw new Xunit.Sdk.XunitException($"No contract {command}.");
        var read = CommandReader.Read(contract, JsonSerializer.SerializeToElement(payload));
        Assert.True(read.Succeeded, $"{command} must read from the prefill: {Json(read.Errors)}");
        return read.Command!;
    }

    // ---- M1 (review of #512): every ledger row of an order document links to its record --------------------------------

    private static async Task<List<JsonObject>> LedgerAsync(InMemoryKernel kernel, string? itemNo)
    {
        // The grid (unfiltered) and the item's Stock ledger related list (itemNo) read the same query.
        var request = itemNo is null ? Request() : Request(Filters(("itemNo", itemNo)));
        return await RowsAsync(kernel, "stock.ledger", request);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(W)]
    public async Task OW19_M1_the_reversal_rows_of_a_receipt_and_a_shipment_link_to_the_reversed_document(string? itemNo)
    {
        var kernel = NewSalesKernel([.. GPo(), Or30(), .. GS(), Or103(), ReverseShipment("SH-1", Nov(6)), ReverseReceipt("GR-1", Nov(7))]);

        var rows = await LedgerAsync(kernel, itemNo);
        var reversals = rows.Where(r => Txt(r, "kind") == "reversal").ToList();

        Assert.Contains(reversals, r => Opt(r, "documentEntity") == "purchase-receipt" && Txt(r, "documentNo") == "GR-1");
        Assert.Contains(reversals, r => Opt(r, "documentEntity") == "sales-shipment" && Txt(r, "documentNo") == "SH-1");
        Assert.All(reversals, r => Assert.False(string.IsNullOrEmpty(Opt(r, "documentEntity")), "A reversal row links to its document: " + r.ToJsonString()));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(W)]
    public async Task OW19_M1_the_reversal_rows_of_returns_link_to_the_return(string? itemNo)
    {
        var kernel = NewSalesKernel(
        [
            .. GPo(), Receive("PO-1", Nov(2), RcLine(1, 10m, A01)), .. GS(), Or103(),
            ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 2m, A01)),
            ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01)),
            ReverseReturnToVendor("PRT-1", Nov(8)),
            ReverseReturnFromCustomer("SRT-1", Nov(9)),
        ]);

        var rows = await LedgerAsync(kernel, itemNo);

        Assert.Contains(rows, r => Txt(r, "kind") == "reversal" && Opt(r, "documentEntity") == "purchase-return" && Txt(r, "documentNo") == "PRT-1");
        Assert.Contains(rows, r => Txt(r, "kind") == "reversal" && Opt(r, "documentEntity") == "sales-return" && Txt(r, "documentNo") == "SRT-1");
        Assert.Contains(rows, r => Txt(r, "kind") == "purchase-return" && Opt(r, "documentEntity") == "purchase-return" && Txt(r, "documentNo") == "PRT-1");
        Assert.Contains(rows, r => Txt(r, "kind") == "sales-return" && Opt(r, "documentEntity") == "sales-return" && Txt(r, "documentNo") == "SRT-1");
    }

    [Theory]
    [InlineData(null)]
    [InlineData(W)]
    public async Task OW19_M1_a_price_difference_row_links_to_the_invoice_or_credit_memo_that_caused_it(string? itemNo)
    {
        // OR50: PI-1 invoices GR-1 line 1 (6 × 12.50 received) at 13.00 → a price difference on the stock; its credit memo
        // PC-1 takes it back. Each row opens the purchase document that caused it, not the receipt.
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(6))]);

        var differences = (await LedgerAsync(kernel, itemNo)).Where(r => Txt(r, "kind") == "price-difference").ToList();

        Assert.Contains(differences, r => Opt(r, "documentEntity") == "purchase-invoice" && Txt(r, "documentNo") == "PI-1");
        Assert.Contains(differences, r => Opt(r, "documentEntity") == "purchase-credit-memo" && Txt(r, "documentNo") == "PC-1");
        Assert.DoesNotContain(differences, r => Opt(r, "documentEntity") == "purchase-receipt");
    }

    // ---- m4 (review of #512): a ledger cursor is bound to its order, ranges and filters (LU27) ----------------------------

    [Fact]
    public async Task OW19_m4_a_newest_first_ledger_cursor_is_refused_with_another_sort_range_or_filter()
    {
        var kernel = NewSalesKernel([.. GPo(), Or30(), .. GS(), Or103()]);
        var first = Request(limit: 1);
        var page = await PageAsync(kernel, "stock.ledger", first);
        Assert.NotNull(page.Next);
        Assert.Single((await PageAsync(kernel, "stock.ledger", first with { After = page.Next })).Rows);

        foreach (var other in new[]
        {
            Request(sort: "postingDate", limit: 1),
            Request(limit: 1, ranges: ("postingDate", Nov(3), null)),
            Request(Filters(("itemNo", W)), limit: 1),
            Request(Filters(("locationCode", Main)), limit: 1),
        })
        {
            var error = await Xunit.Record.ExceptionAsync(() => PageAsync(kernel, "stock.ledger", other with { After = page.Next }));
            Assert.True(
                error is FormatException || (error is QueryRefusedException refused && refused.Error.Code == "query.invalid-paging"),
                $"A newest-first cursor reused with {Json(new { other.Sort, other.Filters, other.Ranges })} must be refused; got {error?.GetType().Name ?? "rows"}.");
        }
    }

    // ---- OW19: order documents on the stock ledger ----------------------------------------------------------------------

    [Fact]
    public async Task OW19_the_ledger_rows_of_a_purchase_receipt_and_a_shipment_name_their_records()
    {
        // [SCENARIO] OW19: GR-1 (2 Nov here) opens purchase-receipt/GR-1, SH-1 (5 Nov) sales-shipment/SH-1, ST-1 a stock document.
        var kernel = NewSalesKernel([.. GPo(), Or30(), .. GS(), Or103()]);

        var rows = await RowsAsync(kernel, "stock.ledger", Request(Filters(("itemNo", W))));

        Assert.Equal("purchase-receipt", Opt(rows.Single(r => Txt(r, "documentNo") == "GR-1"), "documentEntity"));
        Assert.Equal("sales-shipment", Opt(rows.Single(r => Txt(r, "documentNo") == "SH-1"), "documentEntity"));
        Assert.Equal("stock-document", Opt(rows.Single(r => Txt(r, "documentNo") == "ST-1"), "documentEntity"));

        var from3 = await RowsAsync(kernel, "stock.ledger", Request(Filters(("itemNo", W)), ranges: ("postingDate", Nov(3), null)));
        Assert.Equal(["SH-1"], Col(from3, "documentNo"));
    }

    // ---- OW22: order posting setup ----------------------------------------------------------------------------------------

    [Fact]
    public async Task OW22_the_order_posting_setup_list_shows_GOODS_with_its_four_accounts_in_group_order()
    {
        // [SCENARIO] OW22
        var kernel = NewKernel(new CreateProductPostingGroup(Id(), "PARTS", "Parts"), Setup("PARTS", Grni, Sni, Cogs, OtherExpense));

        var rows = await RowsAsync(kernel, "order-posting-setup.list");

        var groups = Col(rows, "productGroup");
        Assert.Equal(groups.Order(StringComparer.Ordinal), groups);
        Assert.Equal(groups.Distinct(), groups);
        var goods = rows.Single(r => Txt(r, "productGroup") == Goods);
        Assert.Equal((Grni, Sni, Cogs, PriceDifference), (Txt(goods, "grniAccount"), Txt(goods, "shippedNotInvoicedAccount"), Txt(goods, "cogsAccount"), Txt(goods, "priceDifferenceAccount")));
        var parts = rows.Single(r => Txt(r, "productGroup") == "PARTS");
        Assert.Equal(OtherExpense, Txt(parts, "priceDifferenceAccount"));
        Assert.Equal(groups.AsEnumerable().Reverse(), Col(await RowsAsync(kernel, "order-posting-setup.list", Request(sort: "-productGroup")), "productGroup"));

        var record = await RecordAsync(kernel, "order-posting-setup", Goods);
        Assert.Equal(Grni, Txt(record, "grniAccount"));
    }

    // ---- OW30–OW33: purchase orders and receipts ---------------------------------------------------------------------------

    private static InMemoryKernel Ow30Kernel() => NewKernel([.. GPo(), CreatePoIn(Usd, V2, Nov(3), Shop, PoLine(W, 10m, 3.00m))]);

    [Fact]
    public async Task OW30_purchase_orders_newest_first_with_the_vendor_name_and_filters_range_and_search()
    {
        // [SCENARIO] OW30
        var kernel = Ow30Kernel();

        var rows = await RowsAsync(kernel, "purchase.order-list");
        Assert.Equal(
            [("PO-2", V2Name, "draft", "none", "none", Usd), ("PO-1", V1Name, "issued", "none", "none", "EUR")],
            rows.Select(r => (Txt(r, "no"), Txt(r, "vendorName"), Txt(r, "status"), Txt(r, "receiptStatus"), Txt(r, "invoiceStatus"), Txt(r, "currency"))));

        Assert.Equal(["PO-1"], Col(await RowsAsync(kernel, "purchase.order-list", Request(Filters(("vendorId", G(V1))))), "no"));
        Assert.Equal(["PO-2"], Col(await RowsAsync(kernel, "purchase.order-list", Request(Filters(("status", "draft")))), "no"));
        Assert.Equal(["PO-2"], Col(await RowsAsync(kernel, "purchase.order-list", Request(ranges: ("orderDate", Nov(2), null))), "no"));
        Assert.Equal(["PO-1"], Col(await RowsAsync(kernel, "purchase.order-list", Request(ranges: ("orderDate", null, Nov(2)))), "no"));
        Assert.Equal(["PO-2"], Col(await RowsAsync(kernel, "purchase.order-list", Request(q: "supplier"), bounded: false), "no"));
        Assert.Equal(["PO-1"], Col(await RowsAsync(kernel, "purchase.order-list", Request(q: "po-1"), bounded: false), "no"));
        Assert.Equal(["PO-1", "PO-2"], Col(await RowsAsync(kernel, "purchase.order-list", Request(sort: "orderDate")), "no")); // the default is -orderDate (newest first); ascending is its reverse
    }

    [Fact]
    public async Task OW31_a_posted_receipt_is_first_on_the_receipt_list_with_the_vendor_name()
    {
        // [SCENARIO] OW31
        var kernel = Ow30Kernel();
        Run(kernel, Receive("PO-1", Nov(2), RcLine(1, 10m, A01)));

        var first = (await RowsAsync(kernel, "purchase.receipt-list")).First();
        Assert.Equal(("GR-1", "PO-1", V1Name, "2026-11-02"), (Txt(first, "no"), Txt(first, "orderNo"), Txt(first, "vendorName"), Txt(first, "postingDate")));
    }

    /// <summary>OW32/OW33: GR-1 for PO-1 (1 Nov, W 10 × 12.50 at A-01 and W 4 × 10.00 at SHOP); PO-2 of V2 (EUR), GR-2 (3 Nov) reversed on 4 Nov.</summary>
    private static InMemoryKernel Ow32Kernel() => NewKernel(
    [
        .. GPo(),
        Receive("PO-1", Nov(1), RcLine(1, 10m, A01), RcLine(2, 4m)),
        CreatePo(V2, Nov(2), Shop, PoLine(W, 3m, 11.00m)),
        Issue("PO-2"),
        Receive("PO-2", Nov(3), RcLine(1, 3m)),
        ReverseReceipt("GR-2", Nov(4)),
    ]);

    [Fact]
    public async Task OW32_receipts_by_vendor_reversed_order_and_posting_date()
    {
        // [SCENARIO] OW32
        var kernel = Ow32Kernel();

        Assert.Equal(["GR-2", "GR-1"], Col(await RowsAsync(kernel, "purchase.receipt-list"), "no"));
        Assert.Equal(["GR-2"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(Filters(("vendorId", G(V2))))), "no"));
        Assert.Equal(["GR-1"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(Filters(("vendorId", G(V1))))), "no"));
        Assert.Equal(["GR-2"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(Filters(("reversed", "true"))), bounded: false), "no"));
        Assert.Equal(["GR-1"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(Filters(("orderNo", "PO-1")))), "no"));
        Assert.Equal(["GR-2"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(ranges: ("postingDate", Nov(2), null))), "no"));
        Assert.Equal(["GR-2"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(q: "supplier"), bounded: false), "no"));
        Assert.Equal(["GR-1", "GR-2"], Col(await RowsAsync(kernel, "purchase.receipt-list", Request(sort: "postingDate")), "no")); // the reverse of the default -postingDate
    }

    [Fact]
    public async Task OW33_the_receipt_offers_its_not_invoiced_lines_as_invoice_lines_and_stops_once_invoiced()
    {
        // [SCENARIO] OW33: canInvoice and invoiceLines (PurchaseLine-shaped: description, quantity = not invoiced,
        // unitPrice = the order's price, receiptNo, receiptLineNo, no account).
        var kernel = Ow32Kernel();

        var gr1 = await RecordAsync(kernel, "purchase-receipt", "GR-1");
        Assert.True(Bool(gr1, "canInvoice"));
        Assert.Equal(G(V1), Txt(gr1, "vendorId"));
        Assert.Equal("EUR", Txt(gr1, "currency"));
        var lines = gr1.Arr("invoiceLines").Select(l => l!.AsObject()).ToList();
        Assert.Equal(
            [("Widget", 10m, 12.50m, "GR-1", 1m), ("Widget", 4m, 10.00m, "GR-1", 2m)],
            lines.Select(l => (Txt(l, "description"), Num(l, "quantity"), Num(l, "unitPrice"), Txt(l, "receiptNo"), Num(l, "receiptLineNo"))));
        Assert.All(lines, l => Assert.True(!l.ContainsKey("account") || l["account"] is null, "An invoice line of a receipt has no account: " + l.ToJsonString()));

        var gr2 = await RecordAsync(kernel, "purchase-receipt", "GR-2");
        Assert.False(Bool(gr2, "canInvoice"));

        // The person adds the vendor's invoice number; the prefilled lines post as a matched invoice (orders.md OR40).
        // The person adds the vendor's invoice number and document date; vendorId, currency, postingDate and lines are the
        // record's prefill as the web sends it (m6: invoiceLines posted as JSON through the command reader).
        var invoice = ReadPrefilled(kernel, "purchase.post-invoice", new JsonObject
        {
            ["vendorId"] = Txt(gr1, "vendorId"),
            ["currency"] = Txt(gr1, "currency"),
            ["postingDate"] = Iso(Today),
            ["lines"] = gr1.Arr("invoiceLines").DeepClone(),
            ["vendorInvoiceNo"] = "A-500",
            ["documentDate"] = Iso(Today),
        });
        RunSimulated(kernel, invoice);

        var after = await RecordAsync(kernel, "purchase-receipt", "GR-1");
        Assert.False(Bool(after, "canInvoice"));
        Assert.Empty(after.Arr("invoiceLines"));
    }

    [Fact]
    public async Task OW33_a_partly_invoiced_receipt_offers_only_the_rest()
    {
        var kernel = Ow32Kernel();
        Run(kernel, Invoice(V1, "A-499", Nov(5), Matched("GR-1", 1, 6m, 12.50m)));

        var lines = (await RecordAsync(kernel, "purchase-receipt", "GR-1")).Arr("invoiceLines").Select(l => l!.AsObject()).ToList();

        Assert.Equal([(1m, 4m), (2m, 4m)], lines.Select(l => (Num(l, "receiptLineNo"), Num(l, "quantity"))));
    }

    // ---- OW34: sales orders and shipments -------------------------------------------------------------------------------

    private static InMemoryKernel Ow34Kernel() => NewSalesKernel([.. GS(), Or103(), CreateSo(C2, Nov(4), Main, SoLine(W, 1m, 20.00m))]);

    [Fact]
    public async Task OW34_sales_orders_and_shipments_with_the_customer_name()
    {
        // [SCENARIO] OW34
        var kernel = Ow34Kernel();

        Assert.Equal([("SO-2", C2Name, "draft"), ("SO-1", C1Name, "released")], (await RowsAsync(kernel, "sales.order-list")).Select(r => (Txt(r, "no"), Txt(r, "customerName"), Txt(r, "status"))));
        Assert.Equal(["SO-2"], Col(await RowsAsync(kernel, "sales.order-list", Request(Filters(("customerId", G(C2))))), "no"));
        Assert.Equal(["SO-1"], Col(await RowsAsync(kernel, "sales.order-list", Request(q: "klient"), bounded: false), "no"));
        Assert.Equal(["SO-2"], Col(await RowsAsync(kernel, "sales.order-list", Request(ranges: ("orderDate", Nov(4), Nov(4)))), "no"));

        var shipment = Assert.Single(await RowsAsync(kernel, "sales.shipment-list"));
        Assert.Equal(("SH-1", "SO-1", C1Name, "2026-11-05", false), (Txt(shipment, "no"), Txt(shipment, "orderNo"), Txt(shipment, "customerName"), Txt(shipment, "postingDate"), Bool(shipment, "reversed")));
        Assert.Equal(["SH-1"], Col(await RowsAsync(kernel, "sales.shipment-list", Request(Filters(("customerId", G(C1))))), "no"));
        Assert.Empty(await RowsAsync(kernel, "sales.shipment-list", Request(Filters(("customerId", G(C2))))));
        Assert.Empty(await RowsAsync(kernel, "sales.shipment-list", Request(ranges: ("postingDate", Nov(6), null))));
        Assert.Equal(["SH-1"], Col(await RowsAsync(kernel, "sales.shipment-list", Request(q: "klient"), bounded: false), "no"));
    }

    [Fact]
    public async Task OW34_the_shipment_offers_its_not_invoiced_line_and_the_invoice_posts_from_it()
    {
        // [SCENARIO] OW34: sales.post-invoice prefilled with C1, EUR, today and one line Widget 5 × 20.00 SH-1/1.
        var kernel = Ow34Kernel();

        var sh1 = await RecordAsync(kernel, "sales-shipment", "SH-1");
        Assert.True(Bool(sh1, "canInvoice"));
        Assert.Equal((G(C1), "EUR"), (Txt(sh1, "customerId"), Txt(sh1, "currency")));
        var line = Assert.Single(sh1.Arr("invoiceLines"))!.AsObject();
        Assert.Equal(("Widget", 5m, 20.00m, "SH-1", 1m), (Txt(line, "description"), Num(line, "quantity"), Num(line, "unitPrice"), Txt(line, "shipmentNo"), Num(line, "shipmentLineNo")));

        // m6: the prefill as the web sends it, invoiceLines unchanged (productGroup included), through the command reader.
        RunSimulated(kernel, ReadPrefilled(kernel, "sales.post-invoice", new JsonObject
        {
            ["customerId"] = Txt(sh1, "customerId"),
            ["currency"] = Txt(sh1, "currency"),
            ["postingDate"] = Iso(Today),
            ["lines"] = sh1.Arr("invoiceLines").DeepClone(),
        }));

        var after = await RecordAsync(kernel, "sales-shipment", "SH-1");
        Assert.False(Bool(after, "canInvoice"));
        Assert.Empty(after.Arr("invoiceLines"));
    }

    [Fact]
    public async Task OW34_a_reversed_shipment_cannot_be_invoiced()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), ReverseShipment("SH-1", Nov(6))]);

        Assert.False(Bool(await RecordAsync(kernel, "sales-shipment", "SH-1"), "canInvoice"));
        Assert.Equal(["SH-1"], Col(await RowsAsync(kernel, "sales.shipment-list", Request(Filters(("reversed", "true"))), bounded: false), "no"));
    }

    // ---- OW35–OW38: returns ---------------------------------------------------------------------------------------------

    /// <summary>
    /// OW35: GR-1 (PO-1 line 1, W 10 × 12.50 into A-01) invoiced in full; PRT-1 (5 Nov) returns 2 W of it, not credited
    /// (25.00); PRT-2 (6 Nov) returns 1 W and the vendor's credit memo credits it in full.
    /// </summary>
    private static InMemoryKernel Ow35Kernel() => NewSalesKernel(
    [
        .. GPo(),
        Receive("PO-1", Nov(2), RcLine(1, 10m, A01)),
        Invoice(V1, "A-77", Nov(3), Matched("GR-1", 1, 10m, 12.50m)),
        ReturnToVendor(V1, Nov(5), PrtLine("GR-1", 1, 2m, A01)),
        ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 1m, A01)),
        VendorCredit(V1, "CN-9", Nov(7), ForReturn("PRT-2", 1, 1m, 12.50m)),
    ]);

    [Fact]
    public async Task OW35_purchase_returns_newest_first_with_the_not_credited_value()
    {
        // [SCENARIO] OW35
        var kernel = Ow35Kernel();

        var rows = await RowsAsync(kernel, "purchase.return-list");
        Assert.Equal([("PRT-2", V1Name, 0.00m, false), ("PRT-1", V1Name, 25.00m, false)], rows.Select(r => (Txt(r, "no"), Txt(r, "vendorName"), Num(r, "notCreditedValue"), Bool(r, "reversed"))));
        Assert.Equal(["PRT-2", "PRT-1"], Col(await RowsAsync(kernel, "purchase.return-list", Request(Filters(("vendorId", G(V1))))), "no"));
        Assert.Empty(await RowsAsync(kernel, "purchase.return-list", Request(Filters(("vendorId", G(V2))))));
        Assert.Equal(["PRT-1"], Col(await RowsAsync(kernel, "purchase.return-list", Request(ranges: ("postingDate", null, Nov(5)))), "no"));
        Assert.Equal(["PRT-1", "PRT-2"], Col(await RowsAsync(kernel, "purchase.return-list", Request(sort: "postingDate")), "no")); // the reverse of the default -postingDate
        Assert.Equal(["PRT-1"], Col(await RowsAsync(kernel, "purchase.return-list", Request(q: "prt-1"), bounded: false), "no"));

        var prt1 = await RecordAsync(kernel, "purchase-return", "PRT-1");
        Assert.Equal(("PRT-1", G(V1), "2026-11-05", "posted"), (Txt(prt1, "no"), Txt(prt1, "vendor"), Txt(prt1, "postingDate"), Txt(prt1, "status")));
        var line = Assert.Single(prt1.Arr("lines"))!.AsObject();
        Assert.Equal(
            ("GR-1", 1m, W, Main, A01, 2m, 25.00m, 2m, 25.00m),
            (Txt(line, "receiptNo"), Num(line, "receiptLineNo"), Txt(line, "itemNo"), Txt(line, "locationCode"), Txt(line, "bin"), Num(line, "quantity"), Num(line, "value"), Num(line, "notCreditedQuantity"), Num(line, "notCreditedValue")));
    }

    [Fact]
    public async Task OW36_reversing_a_return_marks_it_reversed_and_a_credited_return_is_refused()
    {
        // [SCENARIO] OW36: purchase.reverse-return-shipment {returnShipmentNo: PRT-1, postingDate: today}, simulated and executed.
        var kernel = Ow35Kernel();

        RunSimulated(kernel, ReverseReturnToVendor("PRT-1", Today));

        var prt1 = await RecordAsync(kernel, "purchase-return", "PRT-1");
        Assert.Equal(("reversed", Iso(Today)), (Txt(prt1, "status"), Txt(prt1, "reversedOn")));
        Assert.True(Bool((await RowsAsync(kernel, "purchase.return-list")).Single(r => Txt(r, "no") == "PRT-1"), "reversed"));
        Assert.Equal(["PRT-1"], Col(await RowsAsync(kernel, "purchase.return-list", Request(Filters(("reversed", "true"))), bounded: false), "no"));

        var refused = Refuse(kernel, ReverseReturnToVendor("PRT-2", Today));
        Assert.False(string.IsNullOrWhiteSpace(Error(refused, OrderErrors.ReturnCredited).Message));
        Assert.Equal("posted", Txt(await RecordAsync(kernel, "purchase-return", "PRT-2"), "status"));
    }

    private static InMemoryKernel Ow37Kernel() => NewSalesKernel([.. GS(), Or103(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01))]);

    [Fact]
    public async Task OW37_sales_returns_with_the_not_credited_quantity_and_the_record()
    {
        // [SCENARIO] OW37
        var kernel = Ow37Kernel();

        var row = Assert.Single(await RowsAsync(kernel, "sales.return-list"));
        Assert.Equal(("SRT-1", C1Name, "2026-11-07", 1m, false), (Txt(row, "no"), Txt(row, "customerName"), Txt(row, "postingDate"), Num(row, "notCreditedQuantity"), Bool(row, "reversed")));
        Assert.Equal(["SRT-1"], Col(await RowsAsync(kernel, "sales.return-list", Request(Filters(("customerId", G(C1))))), "no"));
        Assert.Empty(await RowsAsync(kernel, "sales.return-list", Request(Filters(("customerId", G(C2))))));
        Assert.Empty(await RowsAsync(kernel, "sales.return-list", Request(ranges: ("postingDate", Nov(8), null))));

        var srt1 = await RecordAsync(kernel, "sales-return", "SRT-1");
        Assert.Equal((G(C1), "posted"), (Txt(srt1, "customer"), Txt(srt1, "status")));
        var line = Assert.Single(srt1.Arr("lines"))!.AsObject();
        Assert.Equal(("SH-1", 1m, "SO-1", W, 1m, 0m, 1m), (Txt(line, "shipmentNo"), Num(line, "shipmentLineNo"), Txt(line, "orderNo"), Txt(line, "itemNo"), Num(line, "quantity"), Num(line, "creditedQuantity"), Num(line, "notCreditedQuantity")));

        RunSimulated(kernel, ReverseReturnFromCustomer("SRT-1", Today));
        Assert.Equal(("reversed", Iso(Today)), (Txt(await RecordAsync(kernel, "sales-return", "SRT-1"), "status"), Txt(await RecordAsync(kernel, "sales-return", "SRT-1"), "reversedOn")));
        Assert.True(Bool(Assert.Single(await RowsAsync(kernel, "sales.return-list")), "reversed"));
    }

    [Fact]
    public async Task OW38_the_sales_return_lookup_finds_the_return_with_its_date()
    {
        // [SCENARIO] OW38
        var kernel = Ow37Kernel();

        var option = Assert.Single(await LookupAsync(kernel, "sales-return", "srt"));
        Assert.Equal(("SRT-1", "SRT-1"), (option.Id, option.Label));
        Assert.Contains("2026", option.Detail ?? string.Empty, StringComparison.Ordinal);
        Assert.Empty(await LookupAsync(kernel, "sales-return", "zzz"));
    }

    // ---- OW39, OW39a, OW39b: party names ------------------------------------------------------------------------------

    [Fact]
    public async Task OW39_a_renamed_customer_shows_its_new_name_on_every_list_without_a_new_event_on_the_order()
    {
        // [SCENARIO] OW39 (decision 7): the name is read when the page is read.
        var kernel = Ow37Kernel();
        var orderStream = kernel.Log.Count(e => e.Stream == So("SO-1"));
        Run(kernel, new UpdateCustomer(Id(), C1, Name: "Klient AS (uus)"));

        Assert.Equal(orderStream, kernel.Log.Count(e => e.Stream == So("SO-1")));
        Assert.Equal("Klient AS (uus)", Txt(Assert.Single(await RowsAsync(kernel, "sales.order-list")), "customerName"));
        Assert.Equal("Klient AS (uus)", Txt(Assert.Single(await RowsAsync(kernel, "sales.shipment-list")), "customerName"));
        Assert.Equal("Klient AS (uus)", Txt(Assert.Single(await RowsAsync(kernel, "sales.return-list")), "customerName"));
        Assert.Equal(["SO-1"], Col(await RowsAsync(kernel, "sales.order-list", Request(q: "uus"), bounded: false), "no"));

        // The order of the list does not move with the name (no sort key holds a name).
        Assert.Equal("SO-1", Txt(Assert.Single(await RowsAsync(kernel, "sales.order-list", Request(Filters(("customerId", G(C1)))))), "no"));
    }

    [Fact]
    public async Task OW39_a_renamed_vendor_shows_its_new_name()
    {
        var kernel = Ow35Kernel();
        Run(kernel, new NewDay.Modules.Purchasing.UpdateVendor(Id(), V1, Name: "Hankija AS"));

        Assert.All(await RowsAsync(kernel, "purchase.return-list"), r => Assert.Equal("Hankija AS", Txt(r, "vendorName")));
        Assert.All(await RowsAsync(kernel, "purchase.receipt-list"), r => Assert.Equal("Hankija AS", Txt(r, "vendorName")));
        Assert.Equal("Hankija AS", Txt((await RowsAsync(kernel, "purchase.order-list")).Single(r => Txt(r, "no") == "PO-1"), "vendorName"));
    }

    private static readonly Guid Zeta = new("00000000-0000-4000-8000-0000000005e7");

    /// <summary>OW39a at a test size: 1,200 sales orders of 40 customers (round robin) plus 3 of <i>Zeta OÜ</i>, spread over the list.</summary>
    private static InMemoryKernel Ow39aKernel()
    {
        var kernel = NewSalesKernel();
        var customers = Enumerable.Range(1, 38).Select(i => new Guid($"00000000-0000-4000-8000-{i:D12}")).ToList();
        for (var i = 0; i < customers.Count; i++)
        {
            Run(kernel, NewCustomer(customers[i], $"Ostja {i + 1:D2} OÜ", $"2{i + 1:D7}"));
        }

        Run(kernel, NewCustomer(Zeta, "Zeta OÜ", "30000001"));
        customers.AddRange([C1, C2]);
        for (var i = 0; i < 1_200; i++)
        {
            Run(kernel, CreateSo(customers[i % customers.Count], Nov(1 + (i / 60)), Main, SoLine(W, 1m, 20.00m)));
            if (i is 100 or 600 or 1_100)
            {
                Run(kernel, CreateSo(Zeta, Nov(1 + (i / 60)), Main, SoLine(W, 1m, 20.00m)));
            }
        }

        return kernel;
    }

    /// <summary>Pages through with a recording store; per page, the customer streams read.</summary>
    private static async Task<(List<JsonObject> Rows, List<IReadOnlyList<StreamId>> CustomerReadsPerPage)> PagesWithReadsAsync(InMemoryKernel kernel, QueryRequest request, bool bounded)
    {
        var rows = new List<JsonObject>();
        var perPage = new List<IReadOnlyList<StreamId>>();
        var store = new RecordingStateStore(kernel);
        var counting = new CountingStateStore(store);
        var next = request;
        for (var guard = 0; guard < 10_000; guard++)
        {
            store.Reset();
            counting.Reset();
            var page = await PageAsync(kernel, "sales.order-list", next, counting);
            if (bounded)
            {
                Assert.True(counting.StatesRead <= PagedReadProbe.Bound(next.Limit), $"A page of {next.Limit} read {counting.StatesRead} states (bound {PagedReadProbe.Bound(next.Limit)}).");
            }
            else
            {
                Assert.True(store.IndexRows <= ListIndexReads.ScanBudget, $"A scan page read {store.IndexRows} index rows (budget {ListIndexReads.ScanBudget}).");
            }

            perPage.Add([.. store.Reads.Where(s => s.Category == SalesStreams.CustomerCategory)]);
            rows.AddRange(page.Rows.Select(WireJson));
            if (page.Next is null)
            {
                return (rows, perPage);
            }

            next = next with { After = page.Next };
        }

        throw new Xunit.Sdk.XunitException("sales.order-list did not end.");
    }

    [Fact]
    public async Task OW39a_a_page_reads_each_distinct_customer_at_most_once()
    {
        // [SCENARIO] OW39a: a page of 100 reads O(page) with at most one customer read per distinct customer on it (≤ 40).
        var kernel = Ow39aKernel();

        var (rows, perPage) = await PagesWithReadsAsync(kernel, Request(limit: 100), bounded: true);

        Assert.Equal(1_203, rows.Count);
        Assert.Equal(rows.Count, Col(rows, "no").Distinct().Count());
        Assert.All(perPage, reads =>
        {
            Assert.Equal(reads.Distinct().Count(), reads.Count);
            Assert.True(reads.Count <= 41, $"A page read {reads.Count} customers.");
        });
        Assert.All(rows, r => Assert.False(string.IsNullOrEmpty(Txt(r, "customerName"))));
    }

    [Fact]
    public async Task OW39a_a_search_scan_reads_each_customer_once_a_page_and_finds_zetas_three_orders()
    {
        // [SCENARIO] OW39a: ?q=zeta scans at most ScanBudget index rows a page; each customer at most once per page read.
        var kernel = Ow39aKernel();

        var (rows, perPage) = await PagesWithReadsAsync(kernel, Request(q: "zeta", limit: 100), bounded: false);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal("Zeta OÜ", Txt(r, "customerName")));
        Assert.Equal(3, Col(rows, "no").Distinct().Count());
        Assert.All(perPage, reads =>
        {
            Assert.Equal(reads.Distinct().Count(), reads.Count);
            Assert.True(reads.Count <= 41, $"A scan page read {reads.Count} customers.");
        });
    }

    [Fact]
    public async Task OW39b_a_customer_filter_reads_only_that_customers_orders()
    {
        // [SCENARIO] OW39b: 1,200 orders of C1 (test size), 3 of C2; ?customerId=C2 reads O(page).
        var kernel = NewSalesKernel();
        for (var i = 0; i < 1_200; i++)
        {
            Run(kernel, CreateSo(C1, Nov(1 + (i / 60)), Main, SoLine(W, 1m, 20.00m)));
        }

        foreach (var day in new[] { 3, 9, 15 })
        {
            Run(kernel, CreateSo(C2, Nov(day), Main, SoLine(W, 1m, 20.00m)));
        }

        var (rows, perPage) = await PagesWithReadsAsync(kernel, Request(Filters(("customerId", G(C2))), limit: 100), bounded: true);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, r => Assert.Equal(C2Name, Txt(r, "customerName")));
        Assert.Equal(rows.Select(r => Txt(r, "orderDate")).OrderDescending(StringComparer.Ordinal), Col(rows, "orderDate"));
        Assert.All(perPage, reads => Assert.True(reads.Count <= 1));
    }

    // ---- OW90: tenancy -------------------------------------------------------------------------------------------------

    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000504b"));
    private static readonly Guid TeineCustomer = new("00000000-0000-4000-8000-0000000504c1");
    private const string TeineCustomerName = "Teise klient OÜ";

    private static CommandContext InTeine => TestContexts.Default with { Company = Teine };

    /// <summary>Demo OÜ with OW37's SO-1, SH-1 and SRT-1, and OW35's purchases; Teine OÜ with an SO-1, SH-1 and SRT-1 of its own.</summary>
    private static InMemoryKernel TwoCompanies()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01)), .. GPo(), Receive("PO-1", Nov(8), RcLine(1, 10m, A01))]);
        Command[] teine =
        [
            new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            .. Books().Skip(1),
            Setup(Goods, Grni, Sni, Cogs, PriceDifference),
            NewCustomer(TeineCustomer, TeineCustomerName, "20000009"),
            St1(),
            CreateSo(TeineCustomer, Nov(3), Main, SoLine(W, 2m, 30.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(5), ShLine(1, 2m, A01)),
            ReturnFromCustomer(TeineCustomer, Nov(7), SrtLine("SH-1", 1, 1m, A01)),
        ];
        foreach (var command in teine)
        {
            Run(kernel, command, InTeine);
        }

        return kernel;
    }

    [Theory]
    [InlineData("sales.order-list")]
    [InlineData("sales.shipment-list")]
    [InlineData("sales.return-list")]
    [InlineData("purchase.order-list")]
    [InlineData("purchase.receipt-list")]
    [InlineData("purchase.return-list")]
    [InlineData("order-posting-setup.list")]
    public async Task OW90_an_order_list_never_shows_a_row_of_another_company(string query)
    {
        // [SCENARIO] OW90
        var kernel = TwoCompanies();

        var demo = await RowsAsync(kernel, query);
        Assert.DoesNotContain(demo, r => r.ToJsonString().Contains(TeineCustomerName, StringComparison.Ordinal) || r.ToJsonString().Contains(G(TeineCustomer), StringComparison.Ordinal));
        Assert.DoesNotContain(await RowsAsync(kernel, query, Request(q: "teise"), bounded: false), _ => true);
        var teine = await RowsAsync(kernel, query, company: Teine);
        Assert.DoesNotContain(teine, r => r.ToJsonString().Contains(C1Name, StringComparison.Ordinal));
    }

    [Fact]
    public async Task OW90_the_sales_return_lookup_and_records_stay_in_their_company()
    {
        var kernel = TwoCompanies();

        var demoReturn = await RecordAsync(kernel, "sales-return", "SRT-1");
        Assert.Equal(G(C1), Txt(demoReturn, "customer"));
        Assert.Equal(G(TeineCustomer), Txt(await RecordAsync(kernel, "sales-return", "SRT-1", Teine), "customer"));
        Assert.Single(await LookupAsync(kernel, "sales-return", "srt"));
        Assert.Equal([C1Name], Col(await RowsAsync(kernel, "sales.order-list"), "customerName"));
        Assert.Equal([TeineCustomerName], Col(await RowsAsync(kernel, "sales.order-list", company: Teine), "customerName"));
    }

    // ---- OW92, OW93: replay and simulate --------------------------------------------------------------------------------

    private static readonly (string Query, IReadOnlyDictionary<string, string>? Filters)[] OrderLists =
    [
        ("sales.order-list", null), ("sales.order-list", Filters(("customerId", "00000000-0000-4000-8000-0000000000c1"))),
        ("sales.shipment-list", null), ("sales.return-list", null),
        ("purchase.order-list", null), ("purchase.order-list", Filters(("vendorId", "00000000-0000-4000-8000-0000000000a1"))),
        ("purchase.receipt-list", null), ("purchase.return-list", null), ("order-posting-setup.list", null),
    ];

    /// <summary>Steps the property draws: orders of both parties, receipts, shipments, returns, their reversals and renames.</summary>
    private static readonly Gen<Command> StepGen = Gen.OneOf(
        Gen.Int[1, 4].Select(q => (Command)CreatePo(V1, Nov(2), Main, PoLine(W, q, 12.50m))),
        Gen.Int[1, 4].Select(q => (Command)CreatePo(V2, Nov(3), Shop, PoLine(W, q, 11.00m))),
        Gen.Int[1, 4].Select(n => (Command)Issue("PO-" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Select(Gen.Int[1, 4], Gen.Int[5, 9], (n, day) => (Command)Receive("PO-" + n.ToString(CultureInfo.InvariantCulture), Nov(day), RcLine(1, 1m, A01))),
        Gen.Select(Gen.Int[1, 4], Gen.Int[10, 12], (n, day) => (Command)ReverseReceipt("GR-" + n.ToString(CultureInfo.InvariantCulture), Nov(day))),
        Gen.Int[1, 3].Select(q => (Command)CreateSo(C1, Nov(3), Main, SoLine(W, q, 20.00m))),
        Gen.Int[1, 3].Select(q => (Command)CreateSo(C2, Nov(4), Main, SoLine(W, q, 20.00m))),
        Gen.Int[1, 4].Select(n => (Command)Release("SO-" + n.ToString(CultureInfo.InvariantCulture))),
        Gen.Select(Gen.Int[1, 4], Gen.Int[13, 14], (n, day) => (Command)Ship("SO-" + n.ToString(CultureInfo.InvariantCulture), Nov(day), ShLine(1, 1m, A01))),
        Gen.Int[1, 3].Select(n => (Command)ReturnFromCustomer(C1, Nov(15), SrtLine("SH-" + n.ToString(CultureInfo.InvariantCulture), 1, 1m, A01))),
        Gen.Int[1, 3].Select(n => (Command)ReturnToVendor(V1, Nov(16), PrtLine("GR-" + n.ToString(CultureInfo.InvariantCulture), 1, 1m, A01))),
        Gen.Int[1, 2].Select(n => (Command)ReverseReturnToVendor("PRT-" + n.ToString(CultureInfo.InvariantCulture), Nov(17))),
        Gen.Int[0, 3].Select(i => (Command)new UpdateCustomer(Id(), C1, Name: new[] { "Klient AS", "aaa", "Õun OÜ", "Zeta" }[i])),
        Gen.Int[0, 2].Select(i => (Command)new NewDay.Modules.Purchasing.UpdateVendor(Id(), V2, Name: new[] { "Supplier Inc", "Äri OÜ", "b" }[i])));

    [Fact]
    public void OW92_paging_every_order_list_returns_every_row_once_in_order_and_the_replay_pages_the_same()
    {
        // [SCENARIO] OW92 (property, as L26): random documents, returns, reversals and renames; any page size.
        Gen.Select(StepGen.Array[1, 18], Gen.Int[1, 5], (steps, limit) => (steps, limit)).Sample(sample =>
        {
            var kernel = NewSalesKernel(St1());
            foreach (var step in sample.steps)
            {
                _ = kernel.Execute(TestContexts.Default, CommandPlan.Of(step));
            }

            var text = ListsTextAsync(kernel, sample.limit, OrderLists).GetAwaiter().GetResult();
            foreach (var (query, _) in OrderLists)
            {
                var rows = RowsAsync(kernel, query, Request(limit: sample.limit)).GetAwaiter().GetResult();
                var keys = rows.Select(r => r.ContainsKey("no") ? Txt(r, "no") : Txt(r, "productGroup")).ToList();
                Assert.Equal(keys.Distinct().Count(), keys.Count);
            }

            Assert.Equal(text, ListsTextAsync(kernel.Replay(), sample.limit, OrderLists).GetAwaiter().GetResult());
        }, iter: 30);
    }

    [Fact]
    public async Task OW93_simulating_the_spec_actions_writes_no_list_entry()
    {
        // [SCENARIO] OW93 (L2): the Invoice, Reverse and Receive actions simulated; every list and record reads as before.
        var kernel = Ow35Kernel();
        var before = await ListsTextAsync(kernel, 50, OrderLists);
        var prt1 = (await RecordAsync(kernel, "purchase-return", "PRT-1")).ToJsonString();

        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(ReverseReturnToVendor("PRT-1", Today)));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(ReturnToVendor(V1, Today, PrtLine("GR-1", 1, 1m, A01))));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(CreatePo(V2, Today, Main, PoLine(W, 1m, 1m))));
        _ = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new UpdateCustomer(Id(), C1, Name: "Simulated")));

        Assert.Equal(before, await ListsTextAsync(kernel, 50, OrderLists));
        Assert.Equal(prt1, (await RecordAsync(kernel, "purchase-return", "PRT-1")).ToJsonString());
    }

    // ---- Decision 11: the Estonian vendor term -------------------------------------------------------------------------

    [Fact]
    public void Decision11_no_Estonian_Orders_label_or_text_says_tarnija()
    {
        // [SCENARIO] decision 11 (orders.md "Labels" amended): Hankija everywhere; vendor names are data and are not swept.
        var offenders = new List<string>();
        var assembly = typeof(OrdersModule).Assembly;
        foreach (var type in assembly.GetTypes())
        {
            Collect(type, type.FullName ?? type.Name);
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
            {
                Collect(member, $"{type.Name}.{member.Name}");
                if (member is MethodBase method)
                {
                    foreach (var parameter in method.GetParameters())
                    {
                        Collect(parameter, $"{type.Name}.{member.Name}({parameter.Name})");
                    }
                }
            }
        }

        Assert.True(offenders.Count == 0, "Estonian texts that say tarnija (decision 11: hankija; every shipped assembly: NewDay.Contracts.Tests/OperationsWebHankijaTests):\n" + string.Join('\n', offenders));

        void Collect(ICustomAttributeProvider provider, string where)
        {
            foreach (var attribute in provider.GetCustomAttributes(false))
            {
                var (language, text) = attribute switch
                {
                    LabelAttribute l => (l.Language, l.Text),
                    HintAttribute h => (h.Language, h.Text),
                    TextAttribute t => (t.Language, t.Text),
                    NextStepAttribute n => (n.Language, n.Text),
                    _ => (null, null),
                };
                if (language == "et" && text is not null && text.Contains("tarnija", StringComparison.OrdinalIgnoreCase))
                {
                    offenders.Add($"{where}: {text}");
                }
            }
        }
    }

    [Fact]
    public void Decision11_the_vendor_fields_of_the_return_and_order_commands_say_Hankija()
    {
        var vendor = typeof(PostPurchaseReturnShipment).GetConstructors().Single().GetParameters().Single(p => p.Name == "VendorId");
        Assert.Contains(vendor.GetCustomAttributes<LabelAttribute>(), l => l.Language == "et" && l.Text == "Hankija");
        var orderVendor = typeof(CreatePurchaseOrder).GetConstructors().Single().GetParameters().Single(p => p.Name == "VendorId");
        Assert.Contains(orderVendor.GetCustomAttributes<LabelAttribute>(), l => l.Language == "et" && l.Text == "Hankija");
    }
}
