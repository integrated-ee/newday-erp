using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The late-cost rule (section 8, decision 64; I-M5): MF117, MF118, MF134 (erratum E22), MF138, the sold-out receipt under
/// rule 2 (erratum E29) and MF279 (erratum E30). October is closed in the givens (M1's books close it); no setting means
/// rule 1.
/// </summary>
public sealed class LateCostRuleTests
{
    private static ItemState ItemOf(InMemoryKernel kernel, string item) => kernel.State<ItemState>(InventoryStreams.Item(Company, item))!;

    /// <summary>G-STOCK's GR-2 (R lot L-R1, 10 × 8.00): the first movement of R/PLANT.</summary>
    private static string Gr2(ManufacturingHarness h) => Movement(h.Kernel, R, Plant, 1)!.DocumentNo;

    /// <summary>G-STOCK's GR-3 (R lot L-R2, 10 × 9.00): the second movement of R/PLANT.</summary>
    private static string Gr3(ManufacturingHarness h) => Movement(h.Kernel, R, Plant, 2)!.DocumentNo;

    private static ProductionVariancePendingRow? PendingOf(InMemoryKernel kernel, string order) =>
        kernel.State<ProductionVariancePendingRow>(ProductionStreams.VariancePending(Company, order));

    private static StockMovementRow PriceDifferenceRow(InMemoryKernel kernel, string item, string location, string invoice) =>
        Assert.Single(
            Enumerable.Range(1, (int)StockVersion(kernel, item, location)).Select(v => Movement(kernel, item, location, v)!),
            m => m.DocumentNo == invoice && (m.Kind == StockMovementKind.PriceDifference || m.Kind == M3PendingMembers.LandedCost));

    private static decimal MaterialCostVariance(InMemoryKernel kernel, string order) =>
        CostOf(kernel, order)!.Outputs.Where(o => !o.Reversed).Sum(o => Variance(o, VarianceType.MaterialCost));

    // --- MF118 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF118_a_rule_version_starts_after_the_last_closed_period_and_the_latest_late_cost_row()
    {
        // [SCENARIO] MF118
        var h = NewHarness();
        Assert.Null(LateCostRuleOf(h.Kernel));

        var past = Error(h.Refuse(LateCostRule(2, Oct(1))), "inventory.late-cost-rule-past", "validFrom");
        Assert.Equal("2026-10-31", Arg(past, "date"));

        var first = h.RunSimulated(LateCostRule(2, Nov(1)));
        var set = Assert.Single(Emitted<LateCostRuleSet>(first));
        Assert.Equal((2, Nov(1)), (set.Rule, set.ValidFrom));
        Assert.Equal(new[] { new LateCostRuleVersion(Nov(1), 2) }, LateCostRuleOf(h.Kernel)!.Versions.ToArray());
        Assert.Empty(first.JournalEntries);

        // MF138's PI-2, dated 20 Nov, records rule 2.
        var pi2 = No(h.Run(MatchInvoice(V1, "R-2", Nov(20), Gr2(h), 1, 10m, 8.50m)), PiSeries);
        Assert.Equal(2, PriceDifferenceRow(h.Kernel, R, Plant, pi2).RuleOf());

        var behind = Error(h.Refuse(LateCostRule(1, Nov(15))), "inventory.late-cost-rule-past", "validFrom");
        Assert.Equal("2026-11-20", Arg(behind, "date"));

        h.RunSimulated(LateCostRule(1, Nov(21)));
        Assert.Equal(new[] { new LateCostRuleVersion(Nov(1), 2), new LateCostRuleVersion(Nov(21), 1) }, LateCostRuleOf(h.Kernel)!.Versions.ToArray());

        // Rows dated 1–20 Nov keep rule 2; a later row takes rule 1.
        Assert.Equal(2, PriceDifferenceRow(h.Kernel, R, Plant, pi2).RuleOf());
        var pi3 = No(h.Run(MatchInvoice(V1, "R-3", Nov(25), Gr3(h), 1, 10m, 9.50m)), PiSeries);
        Assert.Equal(1, PriceDifferenceRow(h.Kernel, R, Plant, pi3).RuleOf() ?? 1);
        Assert.Equal(2, PriceDifferenceRow(h.Kernel, R, Plant, pi2).RuleOf());
    }

    [Fact]
    public void MF118_the_rule_needs_a_reason_and_is_one_or_two()
    {
        var h = NewHarness();

        Assert.Contains(h.Refuse(LateCostRule(2, Nov(1)), NoReason).Errors, e => e.Code == "kernel.reason-required");
        Assert.Contains(h.Refuse(LateCostRule(3, Nov(1))).Errors, e => e.Field == "rule");
        Assert.Null(LateCostRuleOf(h.Kernel));
    }

    [Fact]
    public void MF118_a_closed_month_also_holds_the_rule_back()
    {
        // "after the last closed period": with November closed, a version from 1 Nov is refused at 30 Nov.
        var h = NewHarness();
        h.Run(new ClosePeriod(Id(), Nov1));

        var error = Error(h.Refuse(LateCostRule(2, Nov(15))), "inventory.late-cost-rule-past", "validFrom");

        Assert.Equal("2026-11-30", Arg(error, "date"));
        h.Run(LateCostRule(2, Dec(1)));
    }

    // --- MF138 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF138_under_rule_2_the_late_difference_follows_the_consumed_half_into_the_standard_order()
    {
        // [SCENARIO] MF138
        var reference = NewHarness(LateCostRule(2, Nov(1)));
        var referenceDocs = GMo1(reference);
        var h = NewHarness(LateCostRule(2, Nov(1)));
        var docs = GMo1(h);
        var before = LastSequence(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);

        var invoice = h.RunSimulated(MatchInvoice(V1, "R-2", Nov(20), Gr2(h), 1, 10m, 8.50m));

        // I5: R/PLANT holds 15 ≥ 10, so the whole 5.00 goes to stock on the invoice.
        Assert.Equal(new[] { L(InventoryAccount, 5.00m, R, Plant) }, NetOf(invoice, InventoryAccount));
        Assert.Equal(2, PriceDifferenceRow(h.Kernel, R, Plant, No(invoice, PiSeries)).RuleOf());
        // The worker: MO-1 took 5 of L-R1's 10, so 2.50 leaves 1500 for MO-1's WIP; the layer keeps 2.50.
        Assert.Equal(Sorted([L(InventoryAccount, -2.50m, R, Plant), L(Wip, 2.50m)]), CaNetSince(h.Kernel, before, InventoryAccount, Wip));
        Assert.Equal(2.50m, ByOrder(h.Kernel, Wip, docs.Order) - ByOrder(reference.Kernel, Wip, referenceDocs.Order));
        var layer = Layer(h.Kernel, R, Plant, 1)!;
        Assert.Equal((5.00m, 2.50m), (layer.Revaluation, layer.RevaluationLeft));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);
        Assert.All(CaEntries(h.Kernel).Where(e => e.Sequence > before), e => Assert.Equal(Nov(20), e.Entry.PostingDate));
        InventoryEqualsTheLayers(h.Kernel, R, Plant, InventoryAccount);

        // MO-1 is standard: the 2.50 is a material cost variance, posted by November's settlement.
        Assert.Equal(2.50m, MaterialCostVariance(h.Kernel, docs.Order) - MaterialCostVariance(reference.Kernel, referenceDocs.Order));
        reference.Run(SettleVariances(referenceDocs.Order, Nov1));
        h.Run(SettleVariances(docs.Order, Nov1));
        Assert.Equal(2.50m, Balance(h.Kernel, MaterialCost) - Balance(reference.Kernel, MaterialCost));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));
    }

    [Fact]
    public void MF138_under_rule_1_the_consumed_half_stays_on_4020()
    {
        // The rule-1 side of decision 64 for a FIFO layer: orders I5 and costing C2 unchanged (no forwarding to takes).
        var h = NewHarness();
        var docs = GMo1(h);
        var before = LastSequence(h.Kernel);
        var wip = ByOrder(h.Kernel, Wip, docs.Order);

        var invoice = h.Run(MatchInvoice(V1, "R-2", Nov(20), Gr2(h), 1, 10m, 8.50m));

        Assert.Equal(1, PriceDifferenceRow(h.Kernel, R, Plant, No(invoice, PiSeries)).RuleOf() ?? 1);
        Assert.Equal(wip, ByOrder(h.Kernel, Wip, docs.Order));
        Assert.Empty(CaNetSince(h.Kernel, before, Wip));
    }

    // --- MF117 ------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF117_a_late_difference_into_a_closed_order_is_settled_at_once_and_the_next_close_commits()
    {
        // [SCENARIO] MF117 (amended by #598, decision 93, MF294): the worker settles December as soon as it has applied the
        // notice; the entry, its amount and its date are those of the former hand settlement.
        var h = NewHarness(LateCostRule(2, Nov(1)));
        var docs = GMo1(h);
        h.Run(SettleVariances(docs.Order, Nov1));
        h.Run(CloseOrder(docs.Order, Nov(30)));
        Assert.False(PendingOf(h.Kernel, docs.Order)?.Pending ?? false);
        var before = LastSequence(h.Kernel);
        h.StopProduction();

        var invoice = h.Run(MatchInvoice(V1, "R-2", Dec(5), Gr2(h), 1, 10m, 8.50m));

        Assert.Equal(new[] { L(InventoryAccount, 5.00m, R, Plant) }, NetOf(invoice, InventoryAccount));
        // The order's own adjust-cost has not run, so nothing is pending and nothing is settled yet.
        Assert.False(PendingOf(h.Kernel, docs.Order)?.Pending ?? false);
        Assert.DoesNotContain(h.Kernel.Log, e => e.Event is ProductionVariancesSettled s && s.OrderNo == docs.Order && s.Period == Dec1);
        var log = h.Kernel.Log.Count;

        // The production worker applies the notice to the closed order then settles
        // December at once.
        h.StartProduction();

        var run = Assert.Single(h.Kernel.Log.Skip(log), e => e.Event is ProductionCostApplied p && p.OrderNo == docs.Order && p.FromNotice is not null);
        Assert.True(h.Kernel.Log.ToList().IndexOf(run) < h.Kernel.Log.ToList().FindIndex(e => e.Event is ProductionVariancesSettled s && s.OrderNo == docs.Order && s.Period == Dec1), "The settlement follows the notice run.");
        var settlement = Assert.Single(h.Kernel.Log.Skip(log), e => e.Event is ProductionVariancesSettled s && s.OrderNo == docs.Order && s.Period == Dec1);
        Assert.Equal(ProductionCostingWorker.Actor, Assert.Single(h.Kernel.Audit, a => a.CommandId == settlement.CommandId).Actor);
        // The notice: 1520 +2.50 (MO-1), 1500 −2.50 dated 5 Dec; the settlement: 4052 +2.50, 1520 −2.50 (MO-1) dated 31 Dec.
        var notice = CaEntries(h.Kernel).Where(e => e.Sequence > before && e.CommandId != settlement.CommandId).ToArray();
        Assert.All(notice, e => Assert.Equal(Dec(5), e.Entry.PostingDate));
        Assert.Equal(2.50m, notice.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip && l.CostObject == ProductionRef(docs.Order)).Sum(l => l.Amount.Amount));
        Assert.Equal(new[] { L(InventoryAccount, -2.50m, R, Plant) }, CaNetSince(h.Kernel, before, InventoryAccount));
        Assert.Equal(new[] { L(MaterialCost, 2.50m) }, CaNetSince(h.Kernel, before, MaterialCost));
        Assert.Empty(CaNetSince(h.Kernel, before, Wip));
        var settled = h.Kernel.Journal.Where(e => e.CommandId == settlement.CommandId).ToArray();
        Assert.NotEmpty(settled);
        Assert.All(settled, e => Assert.Equal(Dec(31), e.Entry.PostingDate));
        Assert.Equal(-2.50m, settled.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip).Sum(l => l.Amount.Amount));
        Assert.All(settled.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Wip), l => Assert.Equal(ProductionRef(docs.Order), l.CostObject));
        Assert.False(PendingOf(h.Kernel, docs.Order)?.Pending ?? false);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Order));

        // No production.variance-unsettled: both closes commit, and settling December by hand has nothing left.
        Assert.Contains(h.Refuse(SettleVariances(docs.Order, Dec1)).Errors, e => e.Code == "production.cost-up-to-date");
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Nov1))));
        Assert.Single(Emitted<PeriodClosed>(h.Run(new ClosePeriod(Id(), Dec1))));
    }

    // --- MF134 ------------------------------------------------------------------------------------------------------------

    private sealed record Mf134Run(ManufacturingHarness H, string Receipt, string Order, long Output24, long Output36);

    /// <summary>
    /// MF134 as erratum E22 reads it: SW/SHOP empty; 1 Dec GR-30 from V1 SW 1,000 × 0.10 at SHOP; a K order of 60 at PLANT
    /// released 1 Dec consumes SW 600 from SHOP on 2 Dec and outputs 24 on 3 Dec and 36 on 4 Dec.
    /// </summary>
    private static Mf134Run Mf134Givens(bool rule2)
    {
        var h = rule2 ? NewHarness(LateCostRule(2, Nov(1)), CreateV4()) : NewHarness(CreateV4());
        Assert.Equal((0m, 0m), Position(h.Kernel, Sw, Shop));
        var po = No(h.Run(Po(V1, Dec(1), Shop, PoLine(Sw, 1000m, 0.10m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Dec(1), RcLine(1, 1000m))), "GR");
        var order = OrderNo(h.Run(CreateOrder(K, 60m, Dec(1))));
        h.Run(Release(order, Dec(1)));
        h.Run(Consume(order, Dec(2), new ProductionConsumptionLine(600m, ComponentLineNo: 1, LocationCode: Shop)));
        h.Run(Output(order, Dec(3), 24m));
        var v24 = StockVersion(h.Kernel, K, Plant);
        h.Run(Output(order, Dec(4), 36m));
        var v36 = StockVersion(h.Kernel, K, Plant);
        return new Mf134Run(h, receipt, order, v24, v36);
    }

    [Fact]
    public void MF134_under_rule_2_an_average_receipt_forwards_the_consumed_share_of_a_charge()
    {
        // [SCENARIO] MF134 (erratum E22)
        var run = Mf134Givens(rule2: true);
        var h = run.H;
        var before = LastSequence(h.Kernel);
        var fg = StockBalance(h.Kernel, FinishedGoods, K, Plant);

        var invoice = h.RunSimulated(ChargeInvoice(V4, "V4-30", Dec(5), run.Receipt, 1, 50.00m));

        // The provisional on-hand share round(50.00 × 400 / 1,000) = 20.00 into SW/SHOP's pool.
        Assert.Equal(new[] { L(InventoryAccount, 20.00m, Sw, Shop) }, NetOf(invoice, InventoryAccount));
        Assert.Equal(30.00m, NetOf(invoice, PriceDifference).Sum(l => l.Amount));
        Assert.Equal(2, PriceDifferenceRow(h.Kernel, Sw, Shop, No(invoice, PiSeries)).RuleOf());
        // The worker: the virtual layer's take is MO-2's 600, share 30.00, through WIP to the outputs (+12.00, +18.00).
        Assert.Equal(-30.00m, CaAmountsSince(h.Kernel, before, PriceDifference).Sum());
        Assert.Equal(new[] { 12.00m, 18.00m }, new[] { Layer(h.Kernel, K, Plant, run.Output24)!.Revaluation, Layer(h.Kernel, K, Plant, run.Output36)!.Revaluation });
        Assert.Equal(30.00m, StockBalance(h.Kernel, FinishedGoods, K, Plant) - fg);
        Assert.Equal(0m, WipOf(h.Kernel, run.Order));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        // The pool keeps 20.00.
        Assert.Equal((400m, 60.00m), Position(h.Kernel, Sw, Shop));
        Assert.Equal(60.00m, CostStateOf(h.Kernel, Sw, Shop)!.PoolValue);
        Assert.Equal(60.00m, StockBalance(h.Kernel, InventoryAccount, Sw, Shop));
        InventoryEqualsTheLayers(h.Kernel, K, Plant, FinishedGoods);
    }

    [Fact]
    public void MF134_under_rule_1_the_consumed_share_stays_on_4020()
    {
        // [SCENARIO] MF134, "Under rule 1 (rows before M3) the 30.00 stayed on 4020".
        var run = Mf134Givens(rule2: false);
        var h = run.H;
        var fg = StockBalance(h.Kernel, FinishedGoods, K, Plant);

        h.Run(ChargeInvoice(V4, "V4-30", Dec(5), run.Receipt, 1, 50.00m));

        Assert.Equal(30.00m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal((400m, 60.00m), Position(h.Kernel, Sw, Shop));
        Assert.Equal(fg, StockBalance(h.Kernel, FinishedGoods, K, Plant));
        Assert.Equal(new[] { 0m, 0m }, new[] { Layer(h.Kernel, K, Plant, run.Output24)!.Revaluation, Layer(h.Kernel, K, Plant, run.Output36)!.Revaluation });
    }

    // --- erratum E29: a sold-out receipt under rule 2 ------------------------------------------------------------------------

    private static (ManufacturingHarness H, string Receipt) GlueSoldOut(bool rule2)
    {
        Command[] glue = [Item(Glue, "Glue", "KG", Goods, CostingMethod.Average)];
        var h = rule2 ? NewHarness([LateCostRule(2, Nov(1)), .. glue]) : NewHarness(glue);
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Glue, 10m, 1.00m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Dec(1), RcLine(1, 10m))), "GR");
        ShipLot(h, C1, Glue, 10m, null, Dec(3));
        Assert.Equal((0m, 0m), Position(h.Kernel, Glue, Plant));
        return (h, receipt);
    }

    [Fact]
    public void E29_under_rule_2_a_difference_on_a_sold_out_receipt_goes_to_COGS()
    {
        var (h, receipt) = GlueSoldOut(rule2: true);
        var cogs = Cogs1(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);

        var invoice = h.RunSimulated(MatchInvoice(V1, "G-1", Dec(5), receipt, 1, 10m, 1.50m));

        var row = PriceDifferenceRow(h.Kernel, Glue, Plant, No(invoice, PiSeries));
        Assert.Equal((StockMovementKind.PriceDifference, 2), (row.Kind, row.RuleOf()));
        Assert.Equal(0m, row.Lines.Sum(l => l.Value));
        Assert.Empty(NetOf(invoice, InventoryAccount));
        Assert.Equal(5.00m, Cogs1(h.Kernel) - cogs);
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);
        Assert.Equal((0m, 0m), Position(h.Kernel, Glue, Plant));
    }

    [Fact]
    public void E29_under_rule_1_a_difference_on_a_sold_out_receipt_stays_on_4020()
    {
        var (h, receipt) = GlueSoldOut(rule2: false);
        var cogs = Cogs1(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);
        var version = StockVersion(h.Kernel, Glue, Plant);

        var invoice = h.Run(MatchInvoice(V1, "G-1", Dec(5), receipt, 1, 10m, 1.50m));

        Assert.DoesNotContain(Emitted<StockMovementPosted>(invoice), m => m.Kind == StockMovementKind.PriceDifference);
        Assert.Equal(version, StockVersion(h.Kernel, Glue, Plant));
        Assert.Equal(0m, Cogs1(h.Kernel) - cogs);
        Assert.Equal(5.00m, Balance(h.Kernel, PriceDifference) - difference);
    }

    // --- MF279 (erratum E30) -------------------------------------------------------------------------------------------------

    [Fact]
    public void MF279_a_share_forwarded_to_a_sold_out_average_destination_is_its_residue_at_the_method_change()
    {
        // [SCENARIO] MF279 (erratum E30)
        var h = NewHarness(LateCostRule(2, Nov(1)), Item(Glue, "Glue", "KG", Goods, CostingMethod.Average));
        var po = No(h.Run(Po(V1, Dec(1), Plant, PoLine(Glue, 10m, 1.00m))), "PO");
        h.Run(IssuePo(po));
        var receipt = No(h.Run(Receive(po, Dec(1), RcLine(1, 10m))), "GR");
        h.Run(new PostStockTransfer(Id(), Dec(2), Plant, Shop, [new StockTransferLine(Glue, 6m)]));
        var cogsBefore = Cogs1(h.Kernel);
        ShipLot(h, C1, Glue, 6m, null, Dec(3), Shop);
        Assert.Equal(6.00m, Cogs1(h.Kernel) - cogsBefore);
        var cogs = Cogs1(h.Kernel);
        var difference = Balance(h.Kernel, PriceDifference);
        var before = LastSequence(h.Kernel);

        var invoice = h.RunSimulated(MatchInvoice(V1, "G-1", Dec(5), receipt, 1, 10m, 1.50m));

        Assert.Equal(new[] { L(InventoryAccount, 2.00m, Glue, Plant) }, NetOf(invoice, InventoryAccount));
        Assert.Equal(new[] { L(InventoryAccount, 3.00m, Glue, Shop) }, CaNetSince(h.Kernel, before, InventoryAccount));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference) - difference);
        Assert.Equal(cogs, Cogs1(h.Kernel));
        Assert.Equal((4m, 6.00m), Position(h.Kernel, Glue, Plant));
        // The residue lives in SHOP's pool and on 1500, not in the stock stream (cost.adjust never writes stock; erratum E34).
        Assert.Equal((0m, 3.00m), (CostStateOf(h.Kernel, Glue, Shop)!.PoolQuantity, CostStateOf(h.Kernel, Glue, Shop)!.PoolValue));
        Assert.Equal(3.00m, StockBalance(h.Kernel, InventoryAccount, Glue, Shop));
        Assert.Equal(0m, Position(h.Kernel, Glue, Shop).Quantity);

        var change = h.RunSimulated(new ChangeCostingMethod(Id(), Glue, Dec(10), CostingMethod.Fifo, OpeningValueBasis.Carrying, null));

        Assert.Equal(new[] { L(InventoryAccount, -3.00m, Glue, Shop) }, NetOf(change, InventoryAccount));
        Assert.Equal(3.00m, NetOf(change, Adjustment).Sum(l => l.Amount));
        var changed = Assert.Single(Emitted<CostingMethodChanged>(change));
        Assert.Equal(3.00m, Assert.Single(changed.Streams, s => s.LocationCode == Shop).Residue);
        var plant = Assert.Single(changed.Streams, s => s.LocationCode == Plant);
        Assert.Equal(0m, plant.Residue);
        var layer = Layer(h.Kernel, Glue, Plant, plant.Version)!;
        Assert.Equal((4m, 6.00m), (layer.QuantityIn, layer.BaseIn));
        Assert.Equal(0m, StockBalance(h.Kernel, InventoryAccount, Glue, Shop));

        var reversed = h.RunSimulated(new ReverseCostingMethodChange(Id(), Glue, Dec(10)));

        Assert.Equal(new[] { L(InventoryAccount, 3.00m, Glue, Shop) }, NetOf(reversed, InventoryAccount));
        Assert.Equal(-3.00m, NetOf(reversed, Adjustment).Sum(l => l.Amount));
        Assert.Equal(CostingMethod.Average, ItemOf(h.Kernel, Glue).CostingMethod);
        Assert.Equal(3.00m, StockBalance(h.Kernel, InventoryAccount, Glue, Shop));
        Assert.Equal((0m, 3.00m), (CostStateOf(h.Kernel, Glue, Shop)!.PoolQuantity, CostStateOf(h.Kernel, Glue, Shop)!.PoolValue));
        Assert.Equal((4m, 6.00m), Position(h.Kernel, Glue, Plant));
    }
}
