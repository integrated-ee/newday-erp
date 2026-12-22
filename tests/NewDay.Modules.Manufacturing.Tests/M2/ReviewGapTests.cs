using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The gaps the review of PR #509 found (erratum E14): MF268–MF274. The revaluations come from a late consumption of SW 10
/// (1.00) on the K order after both outputs, as in <see cref="PartCTests"/>: +0.40 to MP-5's layer (4 units) and +0.60 to
/// MP-6's (6 units). KIT-BOX (FIFO, actual cost, BOM K 1 and R 0.5) is the stand-in order that consumes K.
/// </summary>
public sealed class ReviewGapTests
{
    private const string KitBox = "KIT-BOX";

    private sealed record KRun(ManufacturingHarness H, string Order, long Mp5, long Mp6);

    private static Command[] KitBoxItem() =>
    [
        Item(KitBox, "Kit box", "PCS", Products, CostingMethod.Fifo),
        Bom(KitBox, V1Code, Oct(1), Line(K, 1m), Line(R, 0.5m)), Certify(KitBox, V1Code),
    ];

    /// <summary>G-K's K run with K's BOM V2 tolerating <paramref name="screwTolerance"/>% more SW, so each revaluation stays normal.</summary>
    private static KRun Gk(decimal screwTolerance, params Command[] more)
    {
        var h = NewHarness([.. KTolerances(screwTolerance), .. more]);
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        h.Run(Output(order, Nov(3), 4m));
        var v5 = StockVersion(h.Kernel, K, Plant);
        h.Run(Output(order, Nov(4), 6m));
        var v6 = StockVersion(h.Kernel, K, Plant);
        return new KRun(h, order, v5, v6);
    }

    /// <summary>The late cost: SW 10 more on the K order, +1.00 shared, +0.40 for MP-5 and +0.60 for MP-6.</summary>
    private static void Revalue(KRun run, DateOnly date) => run.H.Run(Consume(run.Order, date, Comp(1, 10m)));

    private static string Ship(ManufacturingHarness h, string item, decimal quantity, DateOnly date, string location = Plant)
    {
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, date, location, [new SalesOrderLineInput(item, quantity, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));
        return No(h.Run(new PostSalesShipment(Id(), so, date, [new SalesShipmentLineInput(1, quantity)])), "SH");
    }

    /// <summary>Every layer of a stream, by the movement that opened it (line 1: every movement here has one line).</summary>
    private static Dictionary<long, CostLayerState> Layers(InMemoryKernel kernel, string item, string location)
    {
        var layers = new Dictionary<long, CostLayerState>();
        for (var version = 1L; version <= StockVersion(kernel, item, location); version++)
        {
            if (Layer(kernel, item, location, version) is { } layer)
            {
                layers[version] = layer;
            }
        }

        return layers;
    }

    /// <summary>What a stream's layers hold: base left plus R left.</summary>
    private static decimal LayerValue(InMemoryKernel kernel, string item, string location) =>
        Layers(kernel, item, location).Values.Sum(l => l.BaseLeft + l.RevaluationLeft);

    /// <summary>Sends a cost command until it is refused (nothing left), as the worker would; at most ten batches.</summary>
    private static void Drain(ManufacturingHarness h, Func<Command> command)
    {
        for (var i = 0; i < 10; i++)
        {
            if (!h.Execute(command()).Committed)
            {
                return;
            }
        }

        Assert.Fail("The cost command still committed after ten batches.");
    }

    private static CostInboxState Inbox(InMemoryKernel kernel, string order) =>
        kernel.State<CostInboxState>(InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(order)))!;

    private static async Task NoWipDifferenceAsync(ManufacturingHarness h, string order)
    {
        var row = Assert.Single(await All<WipReconciliationRow>(h.Kernel, ProductionReadNames.WipReconciliation, limit: 200), r => r.OrderNo == order);
        Assert.Equal(WipOf(h.Kernel, order), row.LedgerWip);
        Assert.Equal(row.Charged - row.Attributed, row.LedgerWip);
        Assert.Equal(0m, row.Difference);
    }

    [Fact]
    public async Task MF268_a_notice_dated_before_the_next_row_is_applied_first_and_the_period_closes()
    {
        // [SCENARIO] MF268: the inbox holds n1 (15 Nov, a stock forwarding) and then n2 (5 Nov, a consumption costed late);
        // the order's next unprocessed row is the output of 12 Nov; the workers are behind and get every event again.
        var run = Gk(10m, KitBoxItem());
        var h = run.H;
        var box = OrderNo(h.Run(CreateOrder(KitBox, 4m, Nov(5))));
        h.Run(Release(box, Nov(5)));
        h.Run(Consume(box, Nov(5), Comp(1, 4m)));
        h.StopCosting();
        h.Run(Consume(box, Nov(5), Comp(2, 2m, lot: "L-R1")));
        h.StopProduction();
        var row = Assert.Single(Emitted<ProductionPosted>(h.Run(Output(box, Nov(12), 2m)))).MovementVersion;
        Revalue(run, Nov(15));
        // The sources, in the order that puts the forwarding first: the K order, K's stream (forwards to the box's take),
        // then RESIN's stream (costs the 5 Nov consumption).
        Drain(h, () => new AdjustProductionCost(Id(), run.Order));
        Drain(h, () => new AdjustCost(Id(), K, Plant));
        Drain(h, () => new AdjustCost(Id(), R, Plant));

        var inbox = Inbox(h.Kernel, box);
        Assert.Equal(2L, inbox.Counter - inbox.Applied);
        var target = InventoryM2Streams.ProductionTarget(box);
        Assert.Equal(Nov(15), h.Kernel.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, inbox.Applied + 1))!.Date);
        var n2 = inbox.Applied + 2;
        Assert.Equal(Nov(5), h.Kernel.State<CostNoticeState>(InventoryM2Streams.CostNotice(Company, target, n2))!.Date);
        Assert.True(CostOf(h.Kernel, box)!.Position < row, "The 12 Nov output row must still be unprocessed.");

        var mark = h.Kernel.Log.Count;
        h.Redeliver(freshWorkers: true);
        h.Start();

        inbox = Inbox(h.Kernel, box);
        Assert.Equal((inbox.Counter, (DateOnly?)null), (inbox.Applied, inbox.PendingMinDate));
        Assert.True(CostOf(h.Kernel, box)!.Position >= row, "The 12 Nov output row must be processed.");
        var batches = h.Kernel.Log.Skip(mark).Select(e => e.Event).OfType<ProductionCostApplied>().Where(e => e.OrderNo == box).ToList();
        var noticeBatch = batches.FindIndex(b => b.FromNotice <= n2 && n2 <= b.ToNotice);
        var rowBatch = batches.FindIndex(b => b.FromNotice is null && b.FromVersion <= row && row <= b.ToVersion);
        Assert.True(noticeBatch >= 0, "n2 must be applied.");
        Assert.True(rowBatch >= 0, "The 12 Nov row must be processed.");
        Assert.True(noticeBatch < rowBatch, $"n2 (5 Nov) must be applied before the 12 Nov row: notice batch {noticeBatch}, row batch {rowBatch}.");

        var close = h.Execute(new ClosePeriod(Id(), Nov1));
        Assert.DoesNotContain(close.Errors, e => e.Code == "production.cost-pending");
        Assert.Single(Emitted<PeriodClosed>(close));
    }

    [Fact]
    public void MF269_a_revaluation_after_a_transfer_reversal_lands_on_the_follower_and_every_stream_still_foots()
    {
        // [SCENARIO] MF269: transfer K 4 PLANT → SHOP (MP-5's layer); the first revaluation follows it to SHOP (MF82); the
        // transfer is reversed; a second revaluation of MP-5's layer then lands on PLANT's follows line only.
        var run = Gk(20m);
        var h = run.H;
        var transfer = No(h.Run(new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(K, 4m)])), InventoryNumberSeries.Stock);
        var shopLayer = StockVersion(h.Kernel, K, Shop);
        Revalue(run, Nov(10));
        Assert.Equal(0.40m, Layer(h.Kernel, K, Shop, shopLayer)!.Revaluation);

        h.Run(new ReverseStockDocument(Id(), transfer, Nov(11)));
        var follower = StockVersion(h.Kernel, K, Plant);
        var plant = Layers(h.Kernel, K, Plant);
        var shop = Layers(h.Kernel, K, Shop);
        Assert.True(plant.ContainsKey(follower), "The reversal of the transfer-out opens a follows layer at PLANT.");
        var plantBalance = StockBalance(h.Kernel, FinishedGoods, K, Plant);
        var shopBalance = StockBalance(h.Kernel, FinishedGoods, K, Shop);

        Revalue(run, Nov(12));

        var plantAfter = Layers(h.Kernel, K, Plant);
        var shopAfter = Layers(h.Kernel, K, Shop);
        (decimal R, decimal Left) Delta(Dictionary<long, CostLayerState> before, Dictionary<long, CostLayerState> after, long v) =>
            (after[v].Revaluation - before[v].Revaluation, after[v].RevaluationLeft - before[v].RevaluationLeft);

        Assert.Equal((0.40m, 0m), Delta(plant, plantAfter, run.Mp5));
        Assert.Equal((0.60m, 0.60m), Delta(plant, plantAfter, run.Mp6));
        Assert.Equal((0.40m, 0.40m), Delta(plant, plantAfter, follower));
        Assert.All(plant.Keys.Except([run.Mp5, run.Mp6, follower]), v => Assert.Equal((0m, 0m), Delta(plant, plantAfter, v)));
        // SHOP's emptied transfer-in layer may record the change on its way (the ruling constrains A only), but keeps none.
        Assert.All(shop.Keys, v => Assert.Equal(0m, Delta(shop, shopAfter, v).Left));

        Assert.Equal(1.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant) - plantBalance);
        Assert.Equal(0m, StockBalance(h.Kernel, FinishedGoods, K, Shop) - shopBalance);
        Assert.Equal(StockBalance(h.Kernel, FinishedGoods, K, Plant), LayerValue(h.Kernel, K, Plant));
        Assert.Equal(StockBalance(h.Kernel, FinishedGoods, K, Shop), LayerValue(h.Kernel, K, Shop));
        Assert.All(h.Kernel.Journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
    }

    [Fact]
    public async Task MF270_a_revaluation_of_a_layer_taken_by_a_reversed_consumption_nets_out_in_the_order()
    {
        // [SCENARIO] MF270: the box order consumes K 4 (MP-5's layer), the consumption is reversed, it consumes K 4 again
        // (from MP-6) and outputs 4; then MP-5 and MP-6 are revalued.
        var run = Gk(10m, KitBoxItem());
        var h = run.H;
        var box = OrderNo(h.Run(CreateOrder(KitBox, 4m, Nov(5))));
        h.Run(Release(box, Nov(5)));
        var first = PostingNo(h.Run(Consume(box, Nov(5), Comp(1, 4m), Comp(2, 2m, lot: "L-R2"))));
        h.Run(ReversePosting(first, Nov(6)));
        var follower = StockVersion(h.Kernel, K, Plant);
        h.Run(Consume(box, Nov(7), Comp(1, 4m), Comp(2, 2m, lot: "L-R2")));
        h.Run(Output(box, Nov(8), 4m));
        var output = OutputLine(h.Kernel, box).Attributed.Total;
        var boxStock = StockBalance(h.Kernel, FinishedGoods, KitBox, Plant);
        var kStock = StockBalance(h.Kernel, FinishedGoods, K, Plant);

        // The follower's layer already has the share that was there when the consumption was costed (costing.md, #911, point 4).
        var revaluation = Layer(h.Kernel, K, Plant, follower)!.Revaluation;

        Revalue(run, Nov(10));

        // MP-5's +0.40 reaches the reversed take and comes back on the follower; only MP-6's share for 4 of 6,
        // round(0.60 × 4 / 6) = 0.40, belongs to the box.
        Assert.Equal(0.40m, Layer(h.Kernel, K, Plant, follower)!.Revaluation - revaluation);
        Assert.Equal(0.40m, OutputLine(h.Kernel, box).Attributed.Total - output);
        Assert.Equal(0.40m, StockBalance(h.Kernel, FinishedGoods, KitBox, Plant) - boxStock);
        Assert.Equal(0.60m, StockBalance(h.Kernel, FinishedGoods, K, Plant) - kStock);
        Assert.Equal(0m, WipOf(h.Kernel, box));
        await NoWipDifferenceAsync(h, box);
        Assert.Equal(StockBalance(h.Kernel, FinishedGoods, K, Plant), LayerValue(h.Kernel, K, Plant));
    }

    [Fact]
    public async Task MF271_an_output_reversal_whose_fixed_take_differs_from_the_output_keeps_the_difference_in_the_orders_WIP()
    {
        // [SCENARIO] MF271 (FIFO stand-in for the review's average case, which needs M3b's returned or cycle outputs):
        // MP-5 outputs K 4; a receipt of K 4 at 2.00 follows; a shipment of 6 takes MP-5's 4 and 2 of the receipt; a
        // receipt of K 2 at 2.00; then MP-5 is reversed, so its fixed take comes from the receipts, not from its own layer.
        // Ruling: X − V belongs to the order.
        var h = NewHarness(KTolerances(10m));
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        var output = PostingNo(h.Run(Output(order, Nov(3), 4m)));
        h.Run(StockIn(Nov(4), Plant, RLine(K, 4m, 2.00m)));
        Ship(h, K, 6m, Nov(5));
        h.Run(StockIn(Nov(6), Plant, RLine(K, 2m, 2.00m)));

        h.Run(ReversePosting(output, Nov(7)));

        var wipLines = h.Kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip).ToArray();
        Assert.All(wipLines, l => Assert.Equal(ProductionRef(order), l.CostObject));
        Assert.Equal(Balance(h.Kernel, Wip), WipOf(h.Kernel, order));
        await NoWipDifferenceAsync(h, order);
        Assert.Equal(StockBalance(h.Kernel, FinishedGoods, K, Plant), LayerValue(h.Kernel, K, Plant));
        Assert.Equal((0m, 0m), (Position(h.Kernel, K, Plant).Quantity, StockBalance(h.Kernel, FinishedGoods, K, Plant)));
    }

    [Fact]
    public void MF272_a_method_change_waits_for_a_zero_stock_stream_with_cost_pending()
    {
        // [SCENARIO] MF272: SW at SHOP: a receipt of 10 costed, a shipment of 10 posted and not costed.
        var h = NewHarness();
        h.Run(StockIn(Nov(5), Shop, RLine(Sw, 10m, 0.10m)));
        h.StopCosting();
        Ship(h, Sw, 10m, Nov(6), Shop);
        Assert.Equal(0m, Position(h.Kernel, Sw, Shop).Quantity);
        var change = new ChangeCostingMethod(Id(), Sw, Nov(7), CostingMethod.Fifo);

        var pending = Error(h.Refuse(change), "cost.pending");

        Assert.Equal(("itemNo", Sw, Shop), (pending.Field, Arg(pending, "item"), Arg(pending, "location")));
        Assert.Equal(CostingMethod.Average, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, Sw))!.CostingMethod);

        h.StartCosting();
        var changed = Assert.Single(Emitted<CostingMethodChanged>(h.Run(change with { CommandId = Id() })));

        Assert.Equal(CostingMethod.Fifo, h.Kernel.State<ItemState>(InventoryStreams.Item(Company, Sw))!.CostingMethod);
        Assert.Equal(new[] { Plant, Shop }, changed.Streams.Select(s => s.LocationCode).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal((0m, 0m), Position(h.Kernel, Sw, Shop));
    }

    [Fact]
    public void MF273_a_notice_run_on_a_stream_without_an_inbox_is_up_to_date_on_simulate_and_on_commit()
    {
        // [SCENARIO] MF273: RESIN at PLANT has never received a notice.
        var h = NewHarness();
        var command = new AdjustCost(Id(), R, Plant, Sources: new CostNoticeRun(1, 1));

        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var executed = h.Refuse(command);

        Assert.Equal("cost.up-to-date", Assert.Single(simulated.Errors).Code);
        Assert.Equal("cost.up-to-date", Assert.Single(executed.Errors).Code);
    }

    [Fact]
    public async Task MF274_a_cogs_adjustment_flags_a_sale_of_the_previous_period_at_the_boundary()
    {
        // [SCENARIO] MF274: calendar periods (the givens); K 4 shipped on 30 Nov (MP-5) and K 6 on 1 Dec (MP-6); the
        // revaluation is dated 1 Dec.
        var run = Gk(10m);
        var h = run.H;
        var november = Ship(h, K, 4m, Nov(30));
        var december = Ship(h, K, 6m, Dec(1));
        var before = LastSequence(h.Kernel);

        Revalue(run, Dec(1));

        var rows = await All<CogsAdjustmentRow>(h.Kernel, InventoryM2ReadNames.CogsAdjustments, F(("from", "2026-12-01"), ("to", "2026-12-31")));
        Assert.Equal(
            new[] { (november, Nov(30), Dec(1), 0.40m, true), (december, Dec(1), Dec(1), 0.60m, false) },
            rows.OrderBy(r => r.ShipmentDate).Select(r => (r.ShipmentNo, r.ShipmentDate, r.PostingDate, r.Amount, r.EarlierSale)).ToArray());
        // The revaluation's own CA lines (the 1 Dec shipment's part B adjustment is dated 1 Dec too).
        var cogs = CaEntries(h.Kernel).Where(e => e.Sequence > before && e.Entry.PostingDate == Dec(1)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Cogs).ToArray();
        Assert.Equal((0.40m, 0.60m), (cogs.Where(l => l.EarlierSale).Sum(l => l.Amount.Amount), cogs.Where(l => !l.EarlierSale).Sum(l => l.Amount.Amount)));
    }

    // ---- the follow-up review of PR #509 (erratum E21): MF275–MF278 ------------------------------------------------------

    /// <summary>The CA entries a production order's batches posted after <paramref name="after"/>: those with a 1520 line of the order.</summary>
    private static PostedEntry[] ProductionCa(InMemoryKernel kernel, string order, long after) =>
        [.. CaEntries(kernel).Where(e => e.Sequence > after && e.Entry.Lines.Any(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(order)))];

    private static bool CaughtUp(InMemoryKernel kernel, string order, long lastRow) =>
        CostOf(kernel, order) is { } cost && cost.Position >= lastRow && Inbox(kernel, order) is var inbox && (inbox is null || inbox.Applied == inbox.Counter);

    [Fact]
    public async Task MF275_a_price_difference_reaching_a_reversed_consumption_before_the_order_costed_the_reversal_closes_clean()
    {
        // [SCENARIO] MF275 (review N1): receipt 1 Nov, consumption 5 Nov, reversed 6 Nov with the production worker stopped
        // (inventory costs the follows line); then an invoice dated 4 Nov at 9.00 instead of 8.00 revalues the receipt's
        // layer. Ruling: the follower's part is dated max(forwarding date, the follower's posting date) = 6 Nov.
        var h = NewHarness(KTolerances(10m));
        var po = No(h.Run(Po(V1, Nov(1), Plant, PoLine(R, 10m, 8.00m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Nov(1), RcLine(1, 10m, "L-R9"))), "GR");
        var order = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var consumption = PostingNo(h.Run(Consume(order, Nov(5), Comp(2, 5m, lot: "L-R9"))));
        h.StopProduction();
        var reversal = Assert.Single(Emitted<ProductionPostingReversed>(h.Run(ReversePosting(consumption, Nov(6))))).MovementVersion;
        var after = LastSequence(h.Kernel);

        h.Run(new PostPurchaseInvoice(Id(), V1, "R-9", Nov(4), Nov(4), [new PurchaseLine("Resin", 10m, 9.00m, Account: null, ReceiptNo: receipt, ReceiptLineNo: 1)]));
        h.Start();

        Assert.True(CaughtUp(h.Kernel, order, reversal), "The order must cost its reversal row and every notice.");
        Assert.All(CaEntries(h.Kernel).Where(e => e.Sequence > after), e => Assert.True(e.Entry.PostingDate >= Nov(6), $"{e.Entry.DocumentNo} is dated {e.Entry.PostingDate}, before the follower's 6 Nov."));
        // The consumption is reversed and nothing was output: whatever the take got, the reversal gives back.
        Assert.Equal(0m, WipOf(h.Kernel, order));
        await NoWipDifferenceAsync(h, order);
        Assert.Equal(StockBalance(h.Kernel, InventoryAccount, R, Plant), LayerValue(h.Kernel, R, Plant));
        var close = h.Execute(new ClosePeriod(Id(), Nov1));
        Assert.DoesNotContain(close.Errors, e => e.Code == "production.cost-pending");
        Assert.Single(Emitted<PeriodClosed>(close));
    }

    [Fact]
    public void MF276_a_transfer_reversals_follows_line_costed_after_the_revaluation_reads_base_and_R_once()
    {
        // [SCENARIO] MF276 (review N3): as MF269, but the costing worker is stopped from the transfer's reversal (11 Nov)
        // until after the second revaluation (12 Nov); SHOP costs its side by hand first, so the destination forwards
        // while PLANT's follows line is not yet costed.
        var run = Gk(20m);
        var h = run.H;
        var transfer = No(h.Run(new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(K, 4m)])), InventoryNumberSeries.Stock);
        Revalue(run, Nov(10));
        // R so far, part B's RESIN delta included (MF82: MP-5 −0.60).
        var (r5, r6) = (Layer(h.Kernel, K, Plant, run.Mp5)!.Revaluation, Layer(h.Kernel, K, Plant, run.Mp6)!.Revaluation);
        h.StopCosting();
        h.Run(new ReverseStockDocument(Id(), transfer, Nov(11)));
        var follower = StockVersion(h.Kernel, K, Plant);
        Revalue(run, Nov(12));
        Drain(h, () => new AdjustCost(Id(), K, Shop));

        h.StartCosting();

        var mp5 = Layer(h.Kernel, K, Plant, run.Mp5)!;
        var mp6 = Layer(h.Kernel, K, Plant, run.Mp6)!;
        Assert.Equal((0.40m, 0.60m), (mp5.Revaluation - r5, mp6.Revaluation - r6));
        // The follows line holds the transfer-out's actual: MP-5's base and all its R, once.
        var back = Layer(h.Kernel, K, Plant, follower)!;
        Assert.Equal(mp5.BaseIn + mp5.Revaluation, back.BaseLeft + back.RevaluationLeft);
        // Every unit is back at PLANT: its 1530 is the two outputs' base and R, nothing twice.
        Assert.Equal(mp5.BaseIn + mp5.Revaluation + mp6.BaseIn + mp6.Revaluation, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(0m, StockBalance(h.Kernel, FinishedGoods, K, Shop));
        Assert.Equal(StockBalance(h.Kernel, FinishedGoods, K, Plant), LayerValue(h.Kernel, K, Plant));
        Assert.Equal(0m, LayerValue(h.Kernel, K, Shop));
    }

    /// <summary>A K order of 10 consuming SW 100 and R 5 (L-R1) and outputting 10 on <paramref name="date"/>, with the production worker stopped.</summary>
    private static (string Order, long LastRow) LateOrder(ManufacturingHarness h, DateOnly start, DateOnly date)
    {
        var order = OrderNo(h.Run(CreateOrder(K, 10m, start)));
        h.Run(Release(order, start));
        h.StopProduction();
        h.Run(Consume(order, date, Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        var last = Assert.Single(Emitted<ProductionPosted>(h.Run(Output(order, date, 10m)))).MovementVersion;
        return (order, last);
    }

    [Fact]
    public void MF277_a_production_batch_dated_in_a_soft_closed_period_posts_on_the_first_day_it_may()
    {
        // [SCENARIO] MF277 (review N6, as COST21): the order's rows of 30 Nov wait; November is soft-closed allowing only
        // revaluation.post. RESIN's actual 40.00 against the provisional 42.50 reaches the order as a notice.
        var h = NewHarness(KTolerances(10m));
        var (order, last) = LateOrder(h, Nov(2), Nov(30));
        h.Run(new SoftClosePeriod(Id(), Nov1, ["revaluation.post"]));
        var after = LastSequence(h.Kernel);

        h.Start();

        Assert.True(CaughtUp(h.Kernel, order, last), "The order must be costed.");
        var entries = ProductionCa(h.Kernel, order, after);
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(Dec(1), e.Entry.PostingDate));
        Assert.Equal(50.00m, OutputLine(h.Kernel, order).Attributed.Total);
    }

    [Fact]
    public void MF278_with_no_later_period_the_order_stays_pending_and_opening_one_makes_the_worker_cost_it()
    {
        // [SCENARIO] MF278 (review N6, as COST23): the rows are dated 31 Dec 2027, the last period the givens have; it is
        // soft-closed allowing only revaluation.post; then January 2028 is opened.
        var h = NewHarness(KTolerances(10m));
        var lastDay = new DateOnly(2027, 12, 31);
        var (order, last) = LateOrder(h, new DateOnly(2027, 12, 1), lastDay);
        h.Run(new SoftClosePeriod(Id(), new DateOnly(2027, 12, 1), ["revaluation.post"]));
        var after = LastSequence(h.Kernel);

        h.Start();

        Assert.False(CaughtUp(h.Kernel, order, last), "With no period to post in, the order stays pending.");
        Assert.Empty(ProductionCa(h.Kernel, order, after));

        h.Run(new OpenPeriod(Id(), new DateOnly(2028, 1, 1), new DateOnly(2028, 1, 31)));

        Assert.True(CaughtUp(h.Kernel, order, last), "period.opened must wake the worker.");
        var entries = ProductionCa(h.Kernel, order, after);
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(new DateOnly(2028, 1, 1), e.Entry.PostingDate));
        Assert.Equal(50.00m, OutputLine(h.Kernel, order).Attributed.Total);
    }
}
