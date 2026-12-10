using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// "Lot traceability (M5)", the edge list: which movement makes which edge. Every stock movement line with a lot or a
/// serial makes one: in from a purchase receipt, stock receipt, opening receipt, count surplus, sales return or output;
/// out to a shipment, purchase return, issue, count shortage or consumption. Transfers and bin moves keep the lot and
/// make none. One row per (node, direction, target), with the net quantity and the first and last date. The edges are
/// written in the posting's own commit: a simulation writes none, a refused posting none, a retry no second.
/// </summary>
public sealed class TraceEdgeTests
{
    private static string StockNo(ExecutionResult result) => No(result, InventoryNumberSeries.Stock);

    private static StockReceiptLine RLot(string item, decimal quantity, string lot, decimal unitCost = 8.00m) => new(item, quantity, unitCost, Lot: lot);

    [Fact]
    public async Task Stock_receipts_issues_counts_and_opening_receipts_each_make_their_edge_and_a_transfer_none()
    {
        var h = NewHarness();
        var receipt = StockNo(h.RunSimulated(StockIn(Nov(2), Plant, RLot(R, 6m, "L-S1"))));
        var opening = StockNo(h.RunSimulated(new PostStockReceipt(Id(), Nov(2), Plant, [RLot(R, 4m, "L-O1")], Opening: true)));
        var issue = StockNo(h.RunSimulated(StockOut(Nov(3), Plant, ILine(R, 2m, "L-S1"))));
        // Book 4: counted 3 is a shortage of 1; then book 3, counted 5, a surplus of 2.
        var shortage = StockNo(h.RunSimulated(new PostStockCount(Id(), Nov(4), Plant, Nov(4), [Members.Jaan], "Spot count", [new StockCountLine(R, 3m, Lot: "L-S1", ExpectedQuantity: 4m)])));
        var surplus = StockNo(h.RunSimulated(new PostStockCount(Id(), Nov(5), Plant, Nov(5), [Members.Jaan], "Spot count", [new StockCountLine(R, 5m, Lot: "L-S1", ExpectedQuantity: 3m, UnitCost: 8.00m)])));
        h.RunSimulated(new PostStockTransfer(Id(), Nov(6), Plant, Shop, [new StockTransferLine(R, 4m, Lot: "L-S1")]));

        var sources = await TraceAsync(h.Kernel, R, lot: "L-S1", direction: Backward);
        var uses = await TraceAsync(h.Kernel, R, lot: "L-S1", direction: Forward);

        Assert.Equal(
            new[] { $"1 CountSurplus RESIN L-S1 2 doc {surplus}", $"1 StockReceipt RESIN L-S1 6 doc {receipt}" },
            sources.Select(Describe).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { $"1 CountShortage RESIN L-S1 1 doc {shortage}", $"1 Issue RESIN L-S1 2 doc {issue}" },
            uses.Select(Describe).Order(StringComparer.Ordinal).ToArray());
        Assert.All(sources.Concat(uses), r => Assert.Equal((null, null, null), (r.PartyKind, r.PartyId, r.PartyName)));
        Assert.Equal(new[] { $"1 OpeningReceipt RESIN L-O1 4 doc {opening}" }, (await TraceAsync(h.Kernel, R, lot: "L-O1", direction: Backward)).Select(Describe).ToArray());
        var counted = Assert.Single(sources, r => r.Kind == TraceEdgeKind.CountSurplus);
        Assert.Equal((Nov(5), Nov(5)), (counted.FirstDate, counted.LastDate));
    }

    [Fact]
    public async Task Reversing_a_stock_document_lowers_its_edge_to_0_and_hides_it()
    {
        var h = NewHarness();
        h.Run(StockIn(Nov(2), Plant, RLot(R, 6m, "L-S1")));
        var issue = StockNo(h.Run(StockOut(Nov(3), Plant, ILine(R, 2m, "L-S1"))));

        h.RunSimulated(new ReverseStockDocument(Id(), issue, Nov(4)));

        Assert.Empty(await TraceAsync(h.Kernel, R, lot: "L-S1"));
        var row = Assert.Single(await TraceAsync(h.Kernel, R, lot: "L-S1", includeReversed: true));
        Assert.Equal($"1 Issue RESIN L-S1 0 doc {issue} reversed", Describe(row));
        Assert.Equal((Nov(3), Nov(4)), (row.FirstDate, row.LastDate));
    }

    [Fact]
    public async Task A_serial_received_by_a_stock_receipt_is_its_own_node()
    {
        var h = NewHarness();
        var receipt = StockNo(h.Run(StockIn(Nov(2), Plant, new StockReceiptLine(Ctrl, 2m, 200.00m, Serials: ["C-8", "C-9"]))));

        var rows = await TraceAsync(h.Kernel, Ctrl, serial: "C-9", direction: Backward);

        var row = Assert.Single(rows);
        Assert.Equal($"1 StockReceipt CONTROLLER #C-9 1 doc {receipt}", Describe(row));
        Assert.Equal((Ctrl, (string?)null, "C-9"), (row.ItemNo, row.Lot, row.Serial));
    }

    [Fact]
    public async Task Two_consumptions_of_one_lot_into_one_order_are_one_edge_with_the_sum_and_the_first_and_last_date()
    {
        // "one per (node, direction, target)": the row holds the net quantity and the first and last date.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(3, 2m, lot: "L-R1")));
        h.Run(Consume(order, Nov(7), Comp(3, 1.5m, lot: "L-R1"), Comp(1, 4m)));
        h.Run(Consume(order, Nov(8), Comp(1, 6m)));
        h.Run(Output(order, Nov(9), 1m, lot: "T-7"));

        var uses = await TraceAsync(h.Kernel, R, lot: "L-R1", maxDepth: 1);
        var inputs = (await TraceAsync(h.Kernel, T, lot: "T-7", direction: Backward, maxDepth: 2)).Where(r => r.Depth == 2).ToArray();

        var row = Assert.Single(uses);
        Assert.Equal($"1 Consumption RESIN L-R1 3.5 order {order}", Describe(row));
        Assert.Equal((Nov(3), Nov(7)), (row.FirstDate, row.LastDate));
        // Untracked components: one edge per item, summed over the postings.
        Assert.Equal(
            new[] { $"2 Consumption BOARD (untracked) 10 order {order} untracked", $"2 Consumption RESIN L-R1 3.5 order {order}" },
            inputs.Select(Describe).Order(StringComparer.Ordinal).ToArray());
        var board = Assert.Single(inputs, r => r.Untracked);
        Assert.Equal((Nov(7), Nov(8)), (board.FirstDate, board.LastDate));
    }

    [Fact]
    public async Task A_retried_shipment_is_a_duplicate_and_adds_no_quantity_to_its_edge()
    {
        // The kernel harness: "a retry is a duplicate".
        var h = NewHarness();
        GMo1(h);
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(6), Plant, [new SalesOrderLineInput(T, 3m, 100.00m)])), OrderNumberSeries.SalesOrder);
        h.Run(new ReleaseSalesOrder(Id(), so));
        var shipment = Shipment(so, Nov(6), 3m, lot: "T-1");
        var first = No(h.Run(shipment), OrderNumberSeries.Shipment);

        var retry = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(shipment));

        Assert.True(retry.Duplicate, "The retry is a duplicate.");
        Assert.Equal(new[] { $"1 Shipment TABLE T-1 3 doc {first} Klient AS" }, (await TraceAsync(h.Kernel, T, lot: "T-1", maxDepth: 1)).Select(Describe).ToArray());
    }

    [Fact]
    public async Task A_simulated_shipment_writes_no_edge_and_a_refused_one_none_either()
    {
        // Design rule 3 (simulate writes nothing) and "no edge for a refused posting" (MF170) in memory.
        var h = NewHarness();
        GMo1(h);
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(6), Plant, [new SalesOrderLineInput(T, 20m, 100.00m)])), OrderNumberSeries.SalesOrder);
        h.Run(new ReleaseSalesOrder(Id(), so));
        var before = Outline(await TraceAsync(h.Kernel, T, lot: "T-1", includeReversed: true));

        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(Shipment(so, Nov(6), 3m, lot: "T-1")));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(before, Outline(await TraceAsync(h.Kernel, T, lot: "T-1", includeReversed: true)));

        var refused = h.Refuse(Shipment(so, Nov(6), 11m, lot: "T-1"));
        Assert.Contains(refused.Errors, e => e.Code == "stock.insufficient");
        Assert.Equal(before, Outline(await TraceAsync(h.Kernel, T, lot: "T-1", includeReversed: true)));
        Assert.Empty(await TraceAsync(h.Kernel, T, lot: "T-1"));
    }

    [Fact]
    public async Task A_posting_in_a_closed_period_is_refused_and_makes_no_edge()
    {
        var h = NewHarness();
        h.Refuse(StockIn(Oct(20), Plant, RLot(R, 1m, "L-OCT")));

        var refused = await TraceRefusedAsync(h.Kernel, TraceFilters(R, "L-OCT", null, Backward, null, false));

        Assert.Equal("trace.lot-not-found", refused.Code);
    }

    [Fact]
    public async Task A_reseller_without_Manufacturing_traces_a_lot_from_the_vendor_to_the_customer()
    {
        // Decision 2: "a reseller may use … lot trace without manufacturing". Inventory owns the trace.
        var kernel = ClockedKernel(Books(), ModulesWithoutManufacturing());
        var po = No(Run(kernel, Po(V1, Nov(1), Plant, PoLine(R, 10m, 8.00m))), OrderNumberSeries.PurchaseOrder);
        Run(kernel, IssuePo(po));
        var gr = No(Run(kernel, Receive(po, Nov(1), RcLine(1, 10m, "L-X1"))), OrderNumberSeries.PurchaseReceipt);
        var so = No(Run(kernel, new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(R, 4m, 20.00m)])), OrderNumberSeries.SalesOrder);
        Run(kernel, new ReleaseSalesOrder(Id(), so));
        var sh = No(Run(kernel, Shipment(so, Nov(2), 4m, lot: "L-X1")), OrderNumberSeries.Shipment);

        var forward = await TraceAsync(kernel, R, lot: "L-X1");
        var backward = await TraceAsync(kernel, R, lot: "L-X1", direction: Backward);

        Assert.Equal(new[] { $"1 Shipment RESIN L-X1 4 doc {sh} Klient AS" }, forward.Select(Describe).ToArray());
        Assert.Equal(new[] { $"1 PurchaseReceipt RESIN L-X1 10 doc {gr} Tarnija OÜ" }, backward.Select(Describe).ToArray());
        Assert.Equal(PartyOf(Vendor(V1)), PartyOf(backward[0]));
        Assert.Equal(PartyOf(Customer(C1)), PartyOf(forward[0]));
    }
}
