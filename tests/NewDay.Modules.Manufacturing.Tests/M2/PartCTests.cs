using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Costing part C, revaluations that follow the cost (section 8): MF82, MF83, MF111, MF113. The rows' revaluations come
/// from M3's landed cost; here a late consumption of SW 10 (1.00) on MO-2 after both outputs revalues MP-5's layer by
/// round(1.00 × 4 / 10) = +0.40 and MP-6's by +0.60, within K's BOM V2 tolerance of 10% (choice C12). MF112 needs a
/// landed cost on a purchased layer and is M3. MF84 and MF114 are properties (M2PropertyTests).
/// </summary>
public sealed class PartCTests
{
    private sealed record KRun(ManufacturingHarness H, string Order, long Mp5, long Mp6);

    private static KRun GkRun(params Command[] more)
    {
        var h = NewHarness([.. KTolerances(10m), .. more]);
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        h.Run(Output(order, Nov(3), 4m));
        var v5 = StockVersion(h.Kernel, K, Plant);
        h.Run(Output(order, Nov(4), 6m));
        var v6 = StockVersion(h.Kernel, K, Plant);
        return new KRun(h, order, v5, v6);
    }

    /// <summary>The late cost: SW 10 more on MO-2, +1.00 shared, +0.40 for MP-5 and +0.60 for MP-6.</summary>
    private static void Revalue(KRun run, DateOnly date) => run.H.Run(Consume(run.Order, date, Comp(1, 10m)));

    private static string ShipK(ManufacturingHarness h, decimal quantity, DateOnly date, string location = Plant)
    {
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, date, location, [new SalesOrderLineInput(K, quantity, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        return No(h.Run(new PostSalesShipment(Id(), so, date, [new SalesShipmentLineInput(1, quantity)])), "SH");
    }

    [Fact]
    public void MF82_a_revaluation_of_a_layer_taken_by_a_transfer_follows_it_to_the_other_location_and_on_to_COGS()
    {
        // [SCENARIO] MF82 (choice C12: MP-5's layer for L1, PLANT for MAIN)
        var run = GkRun();
        var h = run.H;
        h.Run(new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(K, 4m)]));
        var shopLayer = StockVersion(h.Kernel, K, Shop);
        ShipK(h, 2m, Nov(6), Shop);
        var plantBefore = StockBalance(h.Kernel, FinishedGoods, K, Plant);
        var shopBefore = StockBalance(h.Kernel, FinishedGoods, K, Shop);
        var after = LastSequence(h.Kernel);

        Revalue(run, Nov(10));

        var mp5 = Layer(h.Kernel, K, Plant, run.Mp5)!;
        Assert.Equal((0m, 0.40m - 1.00m, 0m), (mp5.QuantityLeft, mp5.Revaluation, mp5.RevaluationLeft));
        var shop = Layer(h.Kernel, K, Shop, shopLayer)!;
        Assert.Equal((0.40m, 0.20m), (shop.Revaluation, shop.RevaluationLeft));
        Assert.Equal(Sorted([L(Cogs, 0.20m, party: Customer(C1))]), CaNetSince(h.Kernel, after, Cogs));
        Assert.Equal(0.60m, StockBalance(h.Kernel, FinishedGoods, K, Plant) - plantBefore);
        Assert.Equal(0.20m, StockBalance(h.Kernel, FinishedGoods, K, Shop) - shopBefore);
        var forwarded = CaEntries(h.Kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == FinishedGoods).ToArray();
        Assert.Contains(forwarded, l => l.Amount.Amount == 0.40m && l.Stock == new StockRef(K, Shop));
        Assert.Contains(forwarded, l => l.Amount.Amount == -0.40m && l.Stock == new StockRef(K, Plant));
    }

    [Fact]
    public void MF83_a_share_forwarded_to_a_reversed_shipment_comes_back_and_COGS_nets_to_zero()
    {
        // [SCENARIO] MF83
        var run = GkRun();
        var h = run.H;
        var shipment = ShipK(h, 4m, Nov(4));
        h.Run(new ReverseSalesShipment(Id(), shipment, Nov(6)));
        var follower = StockVersion(h.Kernel, K, Plant);
        var before = StockBalance(h.Kernel, FinishedGoods, K, Plant);
        var after = LastSequence(h.Kernel);

        // The follower's layer already has the share that was there when the shipment was costed (costing.md, #911, point 4).
        var revaluation = Layer(h.Kernel, K, Plant, follower)!.Revaluation;

        Revalue(run, Nov(10));

        Assert.Empty(CaNetSince(h.Kernel, after, Cogs));
        Assert.Contains(CaEntries(h.Kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines), l => l.Account == Cogs && l.Amount.Amount == 0.40m);
        Assert.Equal(0.40m, Layer(h.Kernel, K, Plant, follower)!.Revaluation - revaluation);
        Assert.Equal(1.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant) - before);
        Assert.Equal(0m, Balance(h.Kernel, Cogs, Customer(C1)));
    }

    [Fact]
    public void MF111_a_share_forwarded_to_a_partly_returned_shipment_splits_between_the_return_layer_and_COGS()
    {
        // [SCENARIO] MF111
        var run = GkRun();
        var h = run.H;
        var shipment = ShipK(h, 4m, Nov(4));
        h.Run(new PostSalesReturnReceipt(Id(), C1, Nov(6), [new SalesReturnReceiptLineInput(shipment, 1, 1m)]));
        var returned = StockVersion(h.Kernel, K, Plant);
        var after = LastSequence(h.Kernel);

        // The return's layer already has its part of the share the shipment was costed with (costing.md, #911, point 4).
        var revaluation = Layer(h.Kernel, K, Plant, returned)!.Revaluation;

        Revalue(run, Nov(10));

        Assert.Equal(Sorted([L(Cogs, 0.30m, party: Customer(C1))]), CaNetSince(h.Kernel, after, Cogs));
        var returnLayer = Layer(h.Kernel, K, Plant, returned)!;
        Assert.Equal(0.10m, returnLayer.Revaluation - revaluation);
        var lines = CaEntries(h.Kernel).Where(e => e.Sequence > after).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == FinishedGoods).Select(l => l.Amount.Amount).ToArray();
        Assert.Contains(-0.40m, lines);
        Assert.Contains(0.10m, lines);
    }

    [Fact]
    public void MF113_the_close_blocks_on_the_inboxs_earliest_unapplied_notice_date_not_the_next_notice()
    {
        // [SCENARIO] MF113 (construction: choice C13)
        var h = NewHarness([.. MTolerances(), new PostStockTransfer(Id(), Nov(2), Plant, Shop, [new StockTransferLine(R, 5m, Lot: "L-R2")])]);
        var docs = GV(h, throughStep: 5);
        h.StopCosting();
        h.Run(Consume(docs.Order, Nov(28), new ProductionConsumptionLine(1m, ItemNo: R, LocationCode: Shop, Lot: "L-R2")));
        GV(h, throughStep: 6, docs: docs, fromStep: 6);
        h.Run(Consume(docs.Order, Dec(10), new ProductionConsumptionLine(1m, ItemNo: R, LocationCode: Plant, Lot: "L-R1")));
        h.StopProduction();
        h.Run(new AdjustCost(Id(), R, Plant));
        h.Run(new AdjustCost(Id(), R, Shop));

        var target = InventoryM2Streams.ProductionTarget(docs.Order);
        var inbox = h.Kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, target))!;
        Assert.Equal(2L, inbox.Counter - inbox.Applied);
        Assert.Equal(Dec(10), h.Kernel.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, inbox.Applied + 1))!.Date);
        Assert.Equal(Nov(28), h.Kernel.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, inbox.Applied + 2))!.Date);
        Assert.Equal(Nov(28), inbox.PendingMinDate);

        var result = h.Refuse(new ClosePeriod(Id(), Nov1));

        Assert.Equal(PeriodErrorCodes.CloseBlocked, result.Errors[0].Code);
        var blocker = Assert.Single(result.Errors, e => e.Code == "production.cost-pending");
        Assert.Equal((docs.Order, "2026-11-28"), (Arg(blocker, "order"), Arg(blocker, "date")));
    }
}
