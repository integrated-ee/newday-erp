using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13c, during the period (MF211): provisional values of cycle outputs, the index rows, the refusal
/// <c>production.provisional-cost-missing</c>, the last settled unit cost as the next provisional value, a <c>returned</c>
/// output outside any cycle (decision 62), and the average case of the M2 review's M4 (erratum E15, MF271's stand-in).
/// </summary>
public sealed class CycleProvisionalTests
{
    [Fact]
    public async Task MF211_cycle_outputs_post_at_provisional_values_and_the_cycle_is_not_run()
    {
        // [SCENARIO] MF211 (every G-CYC command simulated first: simulate equals execute and writes nothing).
        var h = CycHarness();
        var docs = Cyc(h, new CycRun(Simulate: true));
        var k = h.Kernel;

        AssertNetOn(k, docs.Gr50, [InventoryAccount], L(InventoryAccount, 200.00m, Solvent, Plant));
        Assert.Equal(-200.00m, Balance(k, Grni, Vendor(V1)));

        // MO-50: consumption 200.00, time 150.00; SPENT returned 80 × (200.00 ÷ 100) = 160.00; COATING 350.00 − 160.00.
        Assert.Equal(200.00m, ConsumedValue(k, docs.Mo50, Solvent));
        Assert.Equal(350.00m, CostOf(k, docs.Mo50)!.Charged);
        Assert.Equal(160.00m, OutputValue(k, docs.Mo50, Spent));
        Assert.Equal(190.00m, OutputValue(k, docs.Mo50, Coating));
        Assert.Equal(0.00m, WipOf(k, docs.Mo50));

        // MO-51: SPENT 160.00 + REC 30.00; SOLVENT 80 × 2.00 (the BOM's provisional, nothing settled yet); WIP keeps 30.00.
        Assert.Equal(160.00m, ConsumedValue(k, docs.Mo51, Spent));
        Assert.Equal(160.00m, OutputValue(k, docs.Mo51, Solvent));
        Assert.Equal(30.00m, WipOf(k, docs.Mo51));

        // MO-52: SOLVENT 160.00 (the pool 80 / 160.00), COAT 120.00; SPENT 64 × (160.00 ÷ 80) = 128.00; COATING 152.00.
        Assert.Equal(160.00m, ConsumedValue(k, docs.Mo52, Solvent));
        Assert.Equal(128.00m, OutputValue(k, docs.Mo52, Spent));
        Assert.Equal(152.00m, OutputValue(k, docs.Mo52, Coating));
        Assert.Equal(0.00m, WipOf(k, docs.Mo52));

        // SH-50 from MO-50's layer at 19.00; the applied labour of the three orders.
        Assert.Equal(38.00m, Cogs1(k));
        Assert.Equal(-300.00m, Balance(k, AppliedLabour));
        Assert.Equal((0m, 0.00m), (Position(k, Solvent, Plant).Quantity, Inv(k, Solvent)));
        Assert.Equal((64m, 128.00m), (Position(k, Spent, Plant).Quantity, Inv(k, Spent)));
        Assert.Equal(190.00m + 152.00m - 38.00m, Inv(k, Coating));
        InventoryEqualsTheLayers(k, Coating, Plant, FinishedGoods);

        // The index rows: keyed by the member item (decision 80).
        Assert.NotNull(CycleOrderOf(k, Solvent, Dec26, docs.Mo50));
        Assert.NotNull(CycleOrderOf(k, Spent, Dec26, docs.Mo50));
        Assert.NotNull(CycleOrderOf(k, Spent, Dec26, docs.Mo51));
        Assert.NotNull(CycleOrderOf(k, Solvent, Dec26, docs.Mo51));
        Assert.NotNull(CycleOrderOf(k, Solvent, Dec26, docs.Mo52));
        Assert.NotNull(CycleOrderOf(k, Spent, Dec26, docs.Mo52));
        Assert.Null(CycleOf(k, Solvent, Dec26));

        var row = Assert.Single(await Cycles(k, Dec26));
        Assert.Equal((Solvent, CycleStatus.NotRun, (CycleBasis?)null), (row.CycleKey, row.Status, row.Basis));
        Assert.Contains(Solvent, row.Members, StringComparison.Ordinal);
        Assert.Contains(Spent, row.Members, StringComparison.Ordinal);
        EveryEntryBalances(k);
    }

    [Fact]
    public void A_cycle_output_without_a_settled_or_provisional_unit_cost_is_refused()
    {
        // "else refused production.provisional-cost-missing (lines[i], args item)".
        var h = CycHarness(new CycGivens(SolventProvisional: null));
        Cyc(h, new CycRun(ThroughStep: 2));
        var mo51 = OrderNo(h.Run(CreateOrder(Solvent, 80m, Dec(3))));
        h.Run(Release(mo51, Dec(3)));
        h.Run(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));

        var error = Error(h.Refuse(Output(mo51, Dec(5), 80m, lot: "S-2")), "production.provisional-cost-missing", "lines[0]");

        Assert.Equal(Solvent, Arg(error, "item"));
        Assert.Equal("bom.save-version", error.Suggestion?.Command);
    }

    [Fact]
    public void After_a_settled_period_a_cycle_output_takes_the_streams_last_settled_unit_cost()
    {
        // "any other cycle output at q × the receiving stream's last settled unit cost (the latest settled period before
        // the posting date), else the BOM output line's provisionalUnitCost": December settles at 23/10, so a January
        // recovery of 10 l is valued 10 × 2.30 = 23.00, not 10 × 2.00.
        var h = CycHarness();
        Cyc(h);
        h.Run(Settle(Solvent, Dec26));
        var before = Inv(h.Kernel, Solvent);

        var mo53 = OrderNo(h.Run(CreateOrder(Solvent, 10m, Jan(4))));
        h.Run(Release(mo53, Jan(4)));
        h.Run(Consume(mo53, Jan(4), Comp(1, 10m, lot: "SP-2")));
        h.Run(Output(mo53, Jan(5), 10m, lot: "S-5"));

        Assert.Equal(23.00m, OutputValue(h.Kernel, mo53, Solvent));
        Assert.Equal(before + 23.00m, Inv(h.Kernel, Solvent));
    }

    [Fact]
    public void A_returned_output_outside_any_cycle_is_valued_at_posting_and_fixed_like_a_by_product()
    {
        // Decision 62: without BOM SOLVENT there is no cycle; SPENT (average) is returned at 80 × 2.00 and stays there when a
        // rule-2 charge of 18.00 on GR-50 reaches MO-50 later: the change goes to the order's other output, COATING.
        var h = CycHarness(new CycGivens(WithSolventBom: false), LateCostRule(2, Nov(1)));
        var docs = Cyc(h, new CycRun(ThroughStep: 2));
        Assert.Null(GraphRow(h.Kernel, Spent)!.Cycle);
        Assert.Equal((160.00m, 190.00m), (OutputValue(h.Kernel, docs.Mo50, Spent), OutputValue(h.Kernel, docs.Mo50, Coating)));

        h.Run(ChargeInvoice(V4, "V4-50", Dec(20), docs.Gr50, 1, 18.00m));

        Assert.Equal(160.00m, OutputValue(h.Kernel, docs.Mo50, Spent));
        Assert.Equal(208.00m, OutputValue(h.Kernel, docs.Mo50, Coating));
        Assert.Equal((160.00m, 208.00m), (Inv(h.Kernel, Spent), Inv(h.Kernel, Coating)));
        Assert.Equal(0.00m, Balance(h.Kernel, PriceDifference, Vendor(V4)));
        Assert.Equal(0.00m, WipOf(h.Kernel, docs.Mo50));
        EveryEntryBalances(h.Kernel);
    }

    [Fact]
    public async Task E15_reversing_an_average_returned_output_after_its_stream_moved_on_leaves_the_difference_in_the_orders_WIP()
    {
        // [SCENARIO] Erratum E15, MF271's average case ("tested in M3b, when cycle and returned outputs arrive"). SPENT is an
        // untracked average returned output outside any cycle: 80 at 160.00 (3 Dec); receipt 40 × 1.00 (4 Dec); issue of 100
        // (5 Dec); receipt 60 × 1.50 (6 Dec); then MO-50's output posting is reversed (7 Dec) from a stream whose pool no
        // longer holds the returned units' value.
        var h = CycHarness(new CycGivens(WithSolventBom: false, SpentTracked: false));
        var docs = Cyc(h, new CycRun(ThroughStep: 1));
        var mo50 = OrderNo(h.Run(CoOrder(Coating, 10m, Dec(1))));
        h.Run(Release(mo50, Dec(1)));
        h.Run(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        h.Run(Time(mo50, Dec(2), Op(10, 5m)));
        var output = PostingNo(h.Run(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m))));
        Assert.Equal(160.00m, OutputValue(h.Kernel, mo50, Spent));
        h.Run(StockIn(Dec(4), Plant, RLine(Spent, 40m, 1.00m)));
        h.Run(StockOut(Dec(5), Plant, ILine(Spent, 100m)));
        h.Run(StockIn(Dec(6), Plant, RLine(Spent, 60m, 1.50m)));
        var adjustmentBefore = Balance(h.Kernel, Adjustment);

        h.Run(ReversePosting(output, Dec(7)));

        var k = h.Kernel;
        // Ruling (erratum E63, as MF271): the reversal takes the 80 units out at what the stream holds for them, 123.33
        // (120 at 200.00, 100 out at 166.67, 60 in at 90.00), not at the posted 160.00; the difference 36.67 belongs to
        // the order: its WIP is 350.00 − 36.67 = 313.33 (charged 200.00 + 150.00, both outputs reversed), nothing on 4000.
        Assert.Equal(313.33m, WipOf(k, mo50));
        Assert.Equal(adjustmentBefore, Balance(k, Adjustment)); // the setup's own receipts and issue use 4000
        Assert.All(PrimaryLines(k).Where(l => l.Account == Wip), l => Assert.Equal(ProductionRef(mo50), l.CostObject));
        Assert.Equal(Balance(k, Wip), WipOf(k, mo50));
        var row = Assert.Single(await All<WipReconciliationRow>(k, ProductionReadNames.WipReconciliation, limit: 200), r => r.OrderNo == mo50);
        Assert.Equal(WipOf(k, mo50), row.LedgerWip);
        Assert.Equal(row.Charged - row.Attributed, row.LedgerWip);
        Assert.Equal(0m, row.Difference);
        Assert.Equal(0m, Position(k, Spent, Plant).Quantity);
        Assert.Equal(0.00m, Inv(k, Spent));
        Assert.Equal(0.00m, CostStateOf(k, Spent, Plant)!.PoolValue);
        Assert.Equal(0.00m, Inv(k, Coating));
        EveryEntryBalances(k);
        _ = docs;
    }
}
