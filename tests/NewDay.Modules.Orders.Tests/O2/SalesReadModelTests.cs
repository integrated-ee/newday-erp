using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §8 Availability (OR130, OR131) and §11 Read models and explain, the O2 rows (OR193–OR195), plus the
/// O2 lists of *Read models* (<c>sales.order-list</c>, <c>sales.shipment-list</c>) and the COGS line's explain.
/// </summary>
public sealed class SalesReadModelTests
{
    // --- OR130, OR131 -------------------------------------------------------------------------------------------------

    private static Command[] Or130() => [.. GS(), CreatePo(V1, Nov(1), Main, PoLine(W, 6m, 12.50m)), Issue("PO-1")];

    [Fact]
    public async Task OR130_availability_is_on_hand_minus_sales_orders_and_projected_adds_purchase_orders()
    {
        var kernel = NewSalesKernel(Or130());

        var row = await AvailabilityOf(kernel, W, Main);

        Assert.Equal((W, Main), (row.ItemNo, row.LocationCode));
        Assert.Equal((10m, 8m, 6m, 2m, 8m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));
    }

    [Fact]
    public async Task OR130_drafts_count_on_the_sales_side_only_and_cancelled_closed_and_received_quantities_do_not_count()
    {
        var kernel = NewSalesKernel(Or130());

        // A draft sales order counts; a draft purchase order does not.
        Run(kernel, CreateSo(C2, Nov(3), Main, SoLine(W, 1m, 20.00m)));
        Run(kernel, CreatePo(V1, Nov(1), Main, PoLine(W, 3m, 12.50m)));
        var row = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((10m, 9m, 6m, 1m, 7m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));

        // Cancelled: gone. A receipt of 2 moves it from on order to on hand.
        Run(kernel, CancelSo("SO-2"));
        Run(kernel, Receive("PO-1", Nov(4), RcLine(1, 2m, A02)));
        row = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((12m, 8m, 4m, 4m, 8m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));

        // A partial shipment leaves only the back order; closing the sales order leaves nothing on it.
        Run(kernel, Or103());
        row = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((7m, 3m, 4m, 4m, 8m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));
        Run(kernel, CloseSo("SO-1"));
        Run(kernel, new ClosePurchaseOrder(Id(), "PO-1"));
        row = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((7m, 0m, 0m, 7m, 7m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));
    }

    [Fact]
    public async Task OR130_availability_is_per_item_and_location()
    {
        var kernel = NewSalesKernel([.. Or130(), StockIn(Nov(2), Shop, W, 4m, 10.00m), CreateSo(C1, Nov(3), Shop, SoLine(W, 1m, 20.00m))]);

        var shop = await AvailabilityOf(kernel, W, Shop);
        Assert.Equal((4m, 1m, 0m, 3m, 3m), (shop.OnHand, shop.OnSalesOrders, shop.OnPurchaseOrders, shop.Available, shop.Projected));
        var main = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((10m, 8m, 6m), (main.OnHand, main.OnSalesOrders, main.OnPurchaseOrders));

        var widgets = await Availability(kernel, Filter(("itemNo", W)));
        Assert.Equal(new[] { Main, Shop }, widgets.Select(r => r.LocationCode).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task OR131_availability_reserves_nothing_the_first_shipment_takes_the_stock_and_shortage_shows_negative()
    {
        var kernel = NewSalesKernel([.. Or130(), CreateSo(C2, Nov(3), Main, SoLine(W, 5m, 20.00m)), Release("SO-2")]);
        Assert.Equal(-3m, (await AvailabilityOf(kernel, W, Main)).Available);

        Run(kernel, Ship("SO-2", Nov(5), ShLine(1, 5m, A01)));

        var row = await AvailabilityOf(kernel, W, Main);
        Assert.Equal((5m, 8m, 6m, -3m, 3m), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));

        // SO-1 can no longer ship in full.
        var error = Error(Refuse(kernel, Ship("SO-1", Nov(6), ShLine(1, 8m, A01))), "stock.insufficient", "lines[0].quantity");
        Assert.Equal(5m, NumberArg(error, "available"));
        Run(kernel, Ship("SO-1", Nov(6), ShLine(1, 5m, A01)));
    }

    // --- OR193 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR193_open_order_lines_list_the_back_orders_of_released_orders()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), CreateSo(C1, Nov(3), Main, SoLine(W, 1m, 1m))]);

        var rows = await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines, Filter(("customerId", C1.ToString("D"))));

        var row = Assert.Single(rows);
        Assert.Equal(("SO-1", 1, W, Main, 3m, (DateOnly?)null), (row.OrderNo, row.LineNo, row.ItemNo, row.LocationCode, row.Outstanding, row.RequestedDate));
        Assert.Empty(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines, Filter(("customerId", C2.ToString("D")))));
        Assert.Single(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines, Filter(("itemNo", W))));
        Assert.Empty(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines, Filter(("locationCode", Shop))));

        Run(kernel, Ship("SO-1", Nov(6), ShLine(1, 3m, A01)));
        Assert.Empty(await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines, Filter(("customerId", C1.ToString("D")))));
    }

    [Fact]
    public async Task OR193_open_order_lines_carry_the_requested_date_and_sort_by_it()
    {
        var kernel = NewSalesKernel(
            St1(),
            CreateSo(C1, Nov(3), Main, SoLine(W, 1m, 1m)) with { RequestedDate = Nov(20) },
            Release("SO-1"),
            CreateSo(C2, Nov(3), Main, SoLine(W, 1m, 1m)) with { RequestedDate = Nov(10) },
            Release("SO-2"));

        var rows = await All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines);

        Assert.Equal(new[] { ("SO-2", (DateOnly?)Nov(10)), ("SO-1", (DateOnly?)Nov(20)) }, rows.Select(r => (r.OrderNo, r.RequestedDate)));
    }

    // --- OR194 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR194_shipped_not_invoiced_totals_equal_the_SNI_balance_per_customer_and_overall()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), CreateSo(C2, Nov(3), Main, SoLine(W, 2m, 20.00m)), Release("SO-2"), Ship("SO-2", Nov(5), ShLine(1, 2m, A01))]);

        var rows = await ShippedNotInvoiced(kernel);
        Assert.Equal(
            new[] { (C1, "SH-1", 1, "SO-1", W, 5m, 62.50m), (C2, "SH-2", 1, "SO-2", W, 2m, 25.00m) },
            rows.Select(r => (r.CustomerId, r.ShipmentNo, r.ShipmentLineNo, r.OrderNo, r.ItemNo, r.Quantity, r.Value)).OrderBy(r => r.ShipmentNo));
        var sh1 = rows.Single(r => r.ShipmentNo == "SH-1");
        Assert.Equal((20.000000m, "EUR", Nov(5)), (sh1.UnitPrice, sh1.Currency, sh1.PostingDate));

        foreach (var customer in new[] { C1, C2 })
        {
            var mine = await ShippedNotInvoiced(kernel, Filter(("customerId", customer.ToString("D"))));
            Assert.Equal(Balance(kernel, Sni, CustomerParty(customer)), mine.Sum(r => r.Value));
        }

        Assert.Equal(87.50m, Balance(kernel, Sni));
        Assert.Equal(87.50m, rows.Sum(r => r.Value));
        Assert.Equal(new[] { "SH-2" }, (await ShippedNotInvoiced(kernel, Filter(("shipmentNo", "SH-2")))).Select(r => r.ShipmentNo));
        Assert.Equal(new[] { "SH-1" }, (await ShippedNotInvoiced(kernel, Filter(("orderNo", "SO-1")))).Select(r => r.ShipmentNo));

        Run(kernel, Or120());
        Assert.Equal(new[] { "SH-2" }, (await ShippedNotInvoiced(kernel)).Select(r => r.ShipmentNo));
        Assert.Equal(25.00m, Balance(kernel, Sni));
    }

    [Fact]
    public async Task OR194_a_page_of_shipped_not_invoiced_reads_O_page_states()
    {
        const int shipments = 300;
        var kernel = NewSalesKernel(StockIn(Nov(2), Shop, W, shipments, 1.00m), CreateSo(C1, Nov(3), Shop, SoLine(W, shipments, 2.00m)), Release("SO-1"));
        for (var i = 0; i < shipments; i++)
        {
            Run(kernel, Ship("SO-1", Nov(4), ShLine(1, 1m)));
        }

        var page = await Page(kernel, OrderReadNames.ShippedNotInvoiced, Filter(("customerId", C1.ToString("D"))), null, 50);
        Assert.Equal(50, page.Rows.Count);
        Assert.NotNull(page.Next);

        var all = await ShippedNotInvoiced(kernel, Filter(("customerId", C1.ToString("D"))));
        Assert.Equal(shipments, all.Select(r => r.ShipmentNo).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal((decimal)shipments, Balance(kernel, Sni));
    }

    // --- OR195 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR195_the_sales_order_record_shows_ordered_shipped_returned_invoiced_outstanding_documents_and_versions()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), Or120()]);

        var view = await SalesOrderOf(kernel, "SO-1");

        var line = SoLineOf(view, 1);
        Assert.Equal((8m, 5m, 0m, 5m, 3m), (line.Quantity, line.Shipped, line.Returned, line.Invoiced, line.Outstanding));
        Assert.Equal(new[] { "SH-1" }, view.Shipments);
        Assert.Equal(new[] { "SI-1" }, view.Invoices);
        Assert.Equal(new[] { 1L, 2L }, view.Versions.Select(v => v.Version));
        Assert.Equal(new[] { "sales.create-order", "sales.release-order" }, view.Versions.Select(v => v.Command));
        Assert.Equal((FulfilmentStatus.Partial, OrderInvoiceStatus.Partial), (view.ShipmentStatus, view.InvoiceStatus));
    }

    [Fact]
    public async Task OR195_invoice_status_is_measured_against_ordered_less_closed()
    {
        // #194 O2 decision 5: none, partial or invoiced, against the ordered quantity less the closed quantity.
        var invoicedRest = NewSalesKernel([.. GS()]);
        Assert.Equal(OrderInvoiceStatus.None, (await SalesOrderOf(invoicedRest, "SO-1")).InvoiceStatus);
        Run(invoicedRest, Or103());
        Assert.Equal(OrderInvoiceStatus.None, (await SalesOrderOf(invoicedRest, "SO-1")).InvoiceStatus);
        Run(invoicedRest, Or120());
        Assert.Equal(OrderInvoiceStatus.Partial, (await SalesOrderOf(invoicedRest, "SO-1")).InvoiceStatus);
        Run(invoicedRest, Ship("SO-1", Nov(7), ShLine(1, 3m, A01)));
        Assert.Equal(OrderInvoiceStatus.Partial, (await SalesOrderOf(invoicedRest, "SO-1")).InvoiceStatus);
        Run(invoicedRest, SalesInvoice(C1, Nov(8), FromShipment("SH-2", 1, 3m, 20.00m, SalesDept)));
        Assert.Equal(OrderInvoiceStatus.Invoiced, (await SalesOrderOf(invoicedRest, "SO-1")).InvoiceStatus);
        Assert.Equal(OrderInvoiceStatus.Invoiced, Assert.Single(await All<SalesOrderListRow>(invoicedRest, OrderReadNames.SalesOrderList)).InvoiceStatus);

        // Closing the back order of 3 leaves 8 − 3 = 5 to invoice, all of it invoiced.
        var closedRest = NewSalesKernel([.. GS(), Or103(), Or120()]);
        Run(closedRest, CloseSo("SO-1"));
        Assert.Equal(OrderInvoiceStatus.Invoiced, (await SalesOrderOf(closedRest, "SO-1")).InvoiceStatus);
        Assert.Equal(OrderInvoiceStatus.Invoiced, Assert.Single(await All<SalesOrderListRow>(closedRest, OrderReadNames.SalesOrderList)).InvoiceStatus);

        // Crediting the only invoice leaves nothing invoiced.
        Run(closedRest, SalesCreditMemo("SI-1", Nov(10)));
        Assert.Equal(OrderInvoiceStatus.None, (await SalesOrderOf(closedRest, "SO-1")).InvoiceStatus);
    }

    // --- the lists --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_sales_order_list_is_newest_first_with_shipment_and_invoice_status_and_filters()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), Or120(), CreateSo(C2, Nov(4), Main, SoLine(W, 1m, 20.00m)), CreateSo(C2, Nov(5), Shop, SoLine(P, 1m, 9.00m))]);

        var rows = await All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList);
        Assert.Equal(new[] { "SO-3", "SO-2", "SO-1" }, rows.Select(r => r.No));
        var so1 = rows.Single(r => r.No == "SO-1");
        Assert.Equal((C1, 160.00m, SalesOrderStatus.Released, FulfilmentStatus.Partial, OrderInvoiceStatus.Partial, false),
            (so1.CustomerId, so1.NetTotal, so1.Status, so1.ShipmentStatus, so1.InvoiceStatus, so1.ChangedSinceRelease));
        var so2 = rows.Single(r => r.No == "SO-2");
        Assert.Equal((FulfilmentStatus.None, OrderInvoiceStatus.None), (so2.ShipmentStatus, so2.InvoiceStatus));

        Assert.Equal(new[] { "SO-1" }, (await All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList, Filter(("status", "released")))).Select(r => r.No));
        Assert.Equal(new[] { "SO-3", "SO-2" }, (await All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList, Filter(("customerId", C2.ToString("D"))))).Select(r => r.No));
        Assert.Equal(new[] { "SO-3" }, (await All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList, Filter(("itemNo", P)))).Select(r => r.No));
        // operations-web.md (#504) decision 5: the orderDate range (orderDateFrom / orderDateTo) replaces from / to.
        var dated = await Assert.Single(kernel.Catalog.Queries, q => q.Name == OrderReadNames.SalesOrderList).Read(
            Scope(kernel),
            new QueryRequest(new Dictionary<string, string>(), null, 50) { Ranges = new Dictionary<string, QueryRange> { ["orderDate"] = new(Nov(4), Nov(4)) } },
            Ct);
        Assert.Equal(new[] { "SO-2" }, dated.Rows.Cast<SalesOrderListRow>().Select(r => r.No));

        var first = await Page(kernel, OrderReadNames.SalesOrderList, null, null, 2);
        Assert.NotNull(first.Next);
        var second = await Page(kernel, OrderReadNames.SalesOrderList, null, first.Next, 2);
        Assert.Equal(new[] { "SO-3", "SO-2", "SO-1" }, first.Rows.Concat(second.Rows).Cast<SalesOrderListRow>().Select(r => r.No));
    }

    [Fact]
    public async Task The_shipment_list_and_record_show_the_shipments_their_invoices_and_reversal()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), Or120(), Ship("SO-1", Nov(7), ShLine(1, 1m, A01)), ReverseShipment("SH-2", Nov(8))]);

        var rows = await All<SalesShipmentListRow>(kernel, OrderReadNames.ShipmentList);
        Assert.Equal(new[] { "SH-2", "SH-1" }, rows.Select(r => r.No));

        var sh1 = await ShipmentOf(kernel, "SH-1");
        Assert.Null(sh1.ReversedOn);
        var line = Assert.Single(sh1.Lines);
        Assert.Equal((1, 5m, 62.50m, 0m, 0.00m), (line.LineNo, line.Quantity, line.Value, line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Equal(new[] { "SI-1" }, line.Invoices);
        Assert.Equal(Nov(8), (await ShipmentOf(kernel, "SH-2")).ReversedOn);
    }

    // --- explain: a COGS line names the invoice and the shipment line -------------------------------------------------

    [Fact]
    public async Task A_COGS_line_explains_the_invoice_and_the_shipment_line()
    {
        var kernel = NewSalesKernel([.. GS(), Or103(), Or120()]);
        var entry = Entries(kernel, "SI-1").Single(e => e.Entry.Lines.Any(l => l.Account == Cogs));
        var index = entry.Entry.Lines.Select((l, i) => (l, i)).Single(x => x.l.Account == Cogs).i;

        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(entry.Sequence, index)), Ct);

        Assert.NotNull(explanation);
        var line = Assert.Single(Assert.Single(explanation.Entries).Lines);
        string Fact(string code)
        {
            var fact = Assert.Single(line.Facts, f => f.Code == code);
            Assert.False(string.IsNullOrWhiteSpace(fact.Label), $"Fact {code} needs a label.");
            return fact.Value;
        }

        Assert.Equal(("SI-1", "SH-1", 1m), (Fact(OrderLineFacts.Invoice), Fact(OrderLineFacts.Shipment), Dec(Fact(OrderLineFacts.ShipmentLine))));
    }
}
