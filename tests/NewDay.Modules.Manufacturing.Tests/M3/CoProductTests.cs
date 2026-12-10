using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13, co-products, by-products and multi-stage (M3): MF120–MF122, MF127–MF129, MF131–MF133, MF136, and the
/// allocation details the Model gives (the price list valid on the release date, the order's allocation override).
/// The landed-cost hops (MF123–MF126, MF135, MF137) are in LandedCostTests, standard co-products (MF130) in
/// StandardCoProductTests, the late-cost rule (MF117, MF118, MF134, MF138, MF279) in LateCostRuleTests.
/// </summary>
public sealed class CoProductTests
{
    private static CostElements ML(decimal material, decimal labour) => new(Material: material, Labour: labour);

    [Fact]
    public void MF120_the_batch_shares_the_joint_cost_by_sales_value_total_first_then_by_element()
    {
        // [SCENARIO] MF120: every G-TIMBER command is simulated first and must equal its execution (design rule 3).
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 2, new TimberRun(Simulate: true));
        var output = docs.Output20Result!;

        // The order took the sales-value weights from the price list valid on its release date (2 Nov).
        var order = Order(h.Kernel, docs.Mo20)!;
        Assert.Equal(GradePrices, order.Outputs.Where(o => o.Role == BomOutputRole.CoProduct).Select(o => o.Weight).ToArray());
        var bark = Assert.Single(order.Outputs, o => o.ItemNo == Bark);
        Assert.Equal((BomOutputRole.ByProduct, (decimal?)20.00m), (bark.Role, bark.FixedValue));

        // Entry MP: the grades at their shares, BARK at its fixed value, WIP credited with the whole 3,215.00.
        Assert.Equal(
            Sorted([
                L(FinishedGoods, 720.00m, GradeA, Plant), L(FinishedGoods, 810.00m, GradeB, Plant), L(FinishedGoods, 720.00m, GradeC, Plant),
                L(FinishedGoods, 675.00m, GradeD, Plant), L(FinishedGoods, 270.00m, GradeE, Plant), L(InventoryAccount, 20.00m, Bark, Plant),
                L(Wip, -3215.00m),
            ]),
            NetOf(output));
        Assert.All(output.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip), l => Assert.Equal(ProductionRef(docs.Mo20), l.CostObject));
        Assert.Equal((1.0m, 20.00m), Position(h.Kernel, Bark, Plant));

        // Split by element, total first: material 2,980.00 (3,000.00 − BARK 20.00) and labour 215.00 (SORT 5 h × 43.00).
        Assert.Equal(ML(671.55m, 48.45m), LineOf(h.Kernel, docs.Mo20, GradeA).Attributed);
        Assert.Equal(ML(755.49m, 54.51m), LineOf(h.Kernel, docs.Mo20, GradeB).Attributed);
        Assert.Equal(ML(671.55m, 48.45m), LineOf(h.Kernel, docs.Mo20, GradeC).Attributed);
        Assert.Equal(ML(629.58m, 45.42m), LineOf(h.Kernel, docs.Mo20, GradeD).Attributed);
        Assert.Equal(ML(251.83m, 18.17m), LineOf(h.Kernel, docs.Mo20, GradeE).Attributed);

        // Provisional equals actual: the workers post nothing for the order, and its WIP is 0.
        Assert.DoesNotContain(CaEntries(h.Kernel).SelectMany(e => e.Entry.Lines), l => l.CostObject == ProductionRef(docs.Mo20));
        Assert.All(Grades, g => Assert.Equal(LineOf(h.Kernel, docs.Mo20, g).Posted, LineOf(h.Kernel, docs.Mo20, g).Recognised));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
        Assert.Equal(3215.00m, CostOf(h.Kernel, docs.Mo20)!.Charged);
    }

    [Fact]
    public void MF121_stage_two_consumes_stage_ones_output_at_its_cost()
    {
        // [SCENARIO] MF121
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 3);

        Assert.Equal(900.00m, OutputLine(h.Kernel, docs.Mo21!).Attributed.Total);
        Assert.Equal((2.5m, 900.00m), Position(h.Kernel, Pb, Plant));
        Assert.Equal(900.00m, StockBalance(h.Kernel, FinishedGoods, Pb, Plant));
        Assert.Equal(0m, StockBalance(h.Kernel, FinishedGoods, GradeB, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo21!));
    }

    [Fact]
    public void MF122_COGS_of_each_shipment_is_its_units_cost()
    {
        // [SCENARIO] MF122
        var h = TimberHarness();
        var docs = Timber(h);

        Assert.Equal(720.00m, Net(h.Kernel, docs.ShipA!.Invoice, Cogs).Sum(l => l.Amount));
        Assert.Equal(360.00m, Net(h.Kernel, docs.ShipPb!.Invoice, Cogs).Sum(l => l.Amount));
        Assert.Equal(270.00m, Net(h.Kernel, docs.ShipD!.Invoice, Cogs).Sum(l => l.Amount));
        Assert.Equal(990.00m, Balance(h.Kernel, Cogs, Customer(C1)));
        Assert.Equal(360.00m, Balance(h.Kernel, Cogs, Customer(C2)));
        Assert.Equal(405.00m, StockBalance(h.Kernel, FinishedGoods, GradeD, Plant));
        Assert.Equal(540.00m, StockBalance(h.Kernel, FinishedGoods, Pb, Plant));
    }

    [Fact]
    public void MF127_a_wrong_input_lot_is_corrected_by_reversal_and_the_shipped_grade_follows_to_COGS()
    {
        // [SCENARIO] MF127
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 2, new TimberRun(WithM2: true));
        ShipLot(h, C1, GradeA, 2.0m, "A-1", Nov(12));
        Assert.Equal(720.00m, Balance(h.Kernel, Cogs, Customer(C1)));

        h.Run(ReversePosting(docs.Consumption20, Nov(13)));
        h.Run(Consume(docs.Mo20, Nov(13), Comp(1, 10m, lot: "M-2")));

        // Joint 2,800.00 + 215.00 − 20.00 = 2,995.00 (material 2,780.00, labour 215.00).
        Assert.Equal(ML(626.48m, 48.45m), LineOf(h.Kernel, docs.Mo20, GradeA).Attributed);
        Assert.Equal(ML(704.79m, 54.51m), LineOf(h.Kernel, docs.Mo20, GradeB).Attributed);
        Assert.Equal(ML(626.47m, 48.45m), LineOf(h.Kernel, docs.Mo20, GradeC).Attributed);
        Assert.Equal(ML(587.33m, 45.42m), LineOf(h.Kernel, docs.Mo20, GradeD).Attributed);
        Assert.Equal(ML(234.93m, 18.17m), LineOf(h.Kernel, docs.Mo20, GradeE).Attributed);
        // A was sold: its −45.07 reaches COGS.
        Assert.Equal(674.93m, Balance(h.Kernel, Cogs, Customer(C1)));
        Assert.Equal(-45.07m, CaEntries(h.Kernel).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == Cogs).Sum(l => l.Amount.Amount));
        // M-1 is back in stock at 3,000.00; M-2 is consumed.
        Assert.Equal(10m, h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Mix, "M-1"))!.Quantity);
        Assert.Equal(0m, h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Mix, "M-2"))!.Quantity);
        Assert.Equal(3000.00m, StockBalance(h.Kernel, InventoryAccount, Mix, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
        Assert.Equal(2995.00m + 20.00m, CostOf(h.Kernel, docs.Mo20)!.Charged);
    }

    [Fact]
    public void MF128_an_output_partly_sold_cannot_be_reversed()
    {
        // [SCENARIO] MF128
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 2);
        ShipLot(h, C1, GradeA, 2.0m, "A-1", Nov(12));

        var error = Error(h.Refuse(ReversePosting(docs.Output20, Nov(13))), "stock.insufficient", "documentNo");

        Assert.Equal("A-1", Arg(error, "lot"));
    }

    [Fact]
    public void MF129_scrap_at_fixed_value_zero_leaves_the_whole_joint_cost_to_the_co_products()
    {
        // [SCENARIO] MF129
        var h = TimberHarness(new TimberBom(BarkValue: 0m));
        var docs = Timber(h, throughStep: 2);

        Assert.Equal((1.0m, 0m), Position(h.Kernel, Bark, Plant));
        Assert.Equal(0m, StockBalance(h.Kernel, InventoryAccount, Bark, Plant));
        Assert.Equal(new[] { 724.51m, 815.07m, 724.50m, 679.23m, 271.69m }, GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(3215.00m, GradeTotals(h.Kernel, docs.Mo20).Sum());
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
    }

    [Fact]
    public void MF131_physical_allocation_by_volume()
    {
        // [SCENARIO] MF131: weights 1 per m³ give 2, 3, 4, 5, 6 (Σ 20).
        var h = TimberHarness(new TimberBom(Allocation: TimberAllocation.Physical));
        var docs = Timber(h, throughStep: 2);

        Assert.Equal(new[] { 319.50m, 479.25m, 639.00m, 798.75m, 958.50m }, GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(new[] { 1m, 1m, 1m, 1m, 1m }, Order(h.Kernel, docs.Mo20)!.Outputs.Where(o => o.Role == BomOutputRole.CoProduct).Select(o => o.Weight).ToArray());
    }

    [Fact]
    public void Ratio_allocation_uses_the_fixed_weights()
    {
        // Model "ratio: the fixed weight": weights 5, 4, 3, 2, 1 per m³ give 10, 12, 12, 10, 6 (Σ 50).
        var h = TimberHarness(new TimberBom(Allocation: TimberAllocation.Ratio, Weights: [5m, 4m, 3m, 2m, 1m]));
        var docs = Timber(h, throughStep: 2);

        Assert.Equal(Cumulative(3195.00m, [10m, 12m, 12m, 10m, 6m]), GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(new[] { 639.00m, 766.80m, 766.80m, 639.00m, 383.40m }, GradeTotals(h.Kernel, docs.Mo20));
    }

    [Fact]
    public void The_order_takes_the_price_list_version_valid_on_its_release_date()
    {
        // Model: "sales-value: the price per unit from the BOM's price list valid on the release date". A version from
        // 3 Nov raises A to 600; an order released 2 Nov keeps 400, one released 3 Nov takes 600.
        var h = TimberHarness(new TimberBom(PriceListFrom3Nov: true));
        var early = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(early, Nov(2)));
        var late = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(late, Nov(3)));

        Assert.Equal(400m, Order(h.Kernel, early)!.Outputs.Single(o => o.ItemNo == GradeA).Weight);
        Assert.Equal(600m, Order(h.Kernel, late)!.Outputs.Single(o => o.ItemNo == GradeA).Weight);
    }

    [Fact]
    public void The_orders_allocation_overrides_the_BOMs()
    {
        // production.create-order's `allocation` (erratum E24): physical with weight 1 per m³ on a sales-value BOM gives
        // MF131's shares.
        var h = TimberHarness();
        Timber(h, throughStep: 1);
        var allocation = new BomAllocation(AllocationMethod.Physical, Weights: [.. Grades.Select(g => new BomWeight(g, 1m))]);
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2)).WithAllocation(allocation)));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1")));
        h.Run(Time(order, Nov(4), Op(10, 5m)));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(2, 3.0m, "B-1"), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));

        Assert.Equal(new[] { 319.50m, 479.25m, 639.00m, 798.75m, 958.50m }, GradeTotals(h.Kernel, order));
    }

    [Fact]
    public void A_co_product_order_plans_per_batch_times_batches()
    {
        // Model "Co-product BOMs per batch": 3 batches plan MIX 30, A 6.0 … E 18.0 and BARK 3.0; SORT 15 h.
        var h = TimberHarness();

        var order = OrderNo(h.RunSimulated(CoOrder(GradeA, 3m, Nov(2))));

        var state = Order(h.Kernel, order)!;
        Assert.Equal(30m, Assert.Single(state.Components).ExpectedQuantity);
        Assert.Equal(15m, Assert.Single(state.Operations).ExpectedHours);
        Assert.Equal(new[] { 6.0m, 9.0m, 12.0m, 15.0m, 18.0m, 3.0m }, state.Outputs.Select(o => o.PlannedQuantity).ToArray());
        Assert.Equal(new[] { GradeA, GradeB, GradeC, GradeD, GradeE, Bark }, state.Outputs.Select(o => o.ItemNo).ToArray());
    }

    [Fact]
    public void MF132_the_production_graph_keeps_the_multi_stage_chain_acyclic()
    {
        // [SCENARIO] MF132: grades and PB are specific, so neither a BOM nor a consumption may close GRADE-B → PB → GRADE-B.
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 3);
        h.Run(Bom(GradeB, V1Code, Nov(1), Line(Pb, 1m)));

        var bom = Error(h.Refuse(Certify(GradeB, V1Code)), "bom.cycle-method", "lines[0].componentItemNo");
        Assert.Equal(GradeB, Arg(bom, "item"));
        var path = Arg(bom, "path");
        Assert.Contains(Pb, path, StringComparison.Ordinal);
        Assert.StartsWith(GradeB, path, StringComparison.Ordinal);
        Assert.EndsWith(GradeB, path, StringComparison.Ordinal);

        var consumption = Error(h.Refuse(Consume(docs.Mo20, Nov(11), Unplanned(Pb, 1m, lot: "PB-1"))), "production.cycle-method");
        Assert.Contains(Arg(consumption, "item"), new[] { GradeB, Pb });
        Assert.Contains(Pb, Arg(consumption, "path"), StringComparison.Ordinal);
        Assert.Contains(GradeB, Arg(consumption, "path"), StringComparison.Ordinal);
    }

    [Fact]
    public async Task MF133_a_by_product_worth_more_than_the_joint_cost_leaves_negative_material_and_a_warning()
    {
        // [SCENARIO] MF133: BARK at 40.00 per t; the joint cost is MIX 0.1 of M-1 = round(3,000.00 × 0.1 / 10) = 30.00.
        var h = TimberHarness(new TimberBom(BarkValue: 40.00m));
        var docs = Timber(h, throughStep: 2, new TimberRun(MixQuantity: 0.1m, SortHours: 0m));

        var cost = CostOf(h.Kernel, docs.Mo20)!;
        Assert.Equal(30.00m, cost.Charged);
        Assert.Equal(-10.00m, cost.SharedPool.Material);
        // −10.00 by sales value, cumulatively: −2.25, −2.54, −2.25, −2.11, −0.85; all of it material.
        Assert.Equal(new[] { -2.25m, -2.54m, -2.25m, -2.11m, -0.85m }, Grades.Select(g => LineOf(h.Kernel, docs.Mo20, g).Attributed.Material).ToArray());
        Assert.All(Grades, g => Assert.Equal(0m, LineOf(h.Kernel, docs.Mo20, g).Attributed.Labour));
        Assert.Equal(40.00m, StockBalance(h.Kernel, InventoryAccount, Bark, Plant));
        Assert.Equal(-10.00m, Grades.Sum(g => StockBalance(h.Kernel, FinishedGoods, g, Plant)));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));

        var view = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, docs.Mo20);
        Assert.Contains(view.Warnings, w => w.Code == "production.byproduct-exceeds-joint");
    }

    [Fact]
    public async Task A_by_product_within_the_joint_cost_gives_no_warning()
    {
        // The warning of MF133 is not raised by an ordinary by-product (G-TIMBER, BARK 20.00 of 3,215.00).
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 2);

        var view = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, docs.Mo20);
        Assert.DoesNotContain(view.Warnings, w => w.Code == "production.byproduct-exceeds-joint");
    }

    [Fact]
    public void MF136_a_co_product_line_may_output_more_than_planned()
    {
        // [SCENARIO] MF136: A 2.3 (weight 920, Σ 3,670); W_rem floors at 0, so D = S_n and E takes the rest.
        var h = TimberHarness();
        var docs = Timber(h, throughStep: 2, new TimberRun(AOutput: 2.3m));

        Assert.DoesNotContain(docs.Output20Result!.Errors, e => e.Code == "production.over-output");
        Assert.Equal(new[] { 800.93m, 783.51m, 696.46m, 652.93m, 261.17m }, GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(Cumulative(3195.00m, [920m, 900m, 800m, 750m, 300m]), GradeTotals(h.Kernel, docs.Mo20));
        Assert.Equal(2.3m, Order(h.Kernel, docs.Mo20)!.Outputs.Single(o => o.ItemNo == GradeA).OutputQuantity);
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo20));
    }

    [Fact]
    public void Shares_settle_when_the_co_products_come_out_in_separate_postings()
    {
        // The Model's cumulative rule over (version, line) order: A and B first, the rest a day later. The first posting's
        // provisional values count the unfinished planned weight; once all is output the shares are MF120's to the cent.
        var h = TimberHarness();
        Timber(h, throughStep: 1);
        var order = OrderNo(h.Run(CoOrder(GradeA, 1m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(3), Comp(1, 10m, lot: "M-1")));
        h.Run(Time(order, Nov(4), Op(10, 5m)));
        h.Run(OutputLines(order, Nov(5), OutLine(1, 2.0m, "A-1"), OutLine(2, 3.0m, "B-1")));
        // After the first posting: D = S_n + W_rem = 1,700 + 1,850 (C, D, E planned) = 3,550; BARK not yet credited.
        Assert.Equal(new[] { Round2(3215.00m * 800m / 3550m), Round2(3215.00m * 1700m / 3550m) - Round2(3215.00m * 800m / 3550m) },
            new[] { LineOf(h.Kernel, order, GradeA).Attributed.Total, LineOf(h.Kernel, order, GradeB).Attributed.Total });

        h.Run(OutputLines(order, Nov(6), OutLine(3, 4.0m, "C-1"), OutLine(4, 5.0m, "D-1"), OutLine(5, 6.0m, "E-1"), OutLine(6, 1.0m)));

        Assert.Equal(new[] { 720.00m, 810.00m, 720.00m, 675.00m, 270.00m }, GradeTotals(h.Kernel, order));
        Assert.Equal(0m, WipOf(h.Kernel, order));
        InventoryEqualsTheLayers(h.Kernel, GradeA, Plant, FinishedGoods);
        InventoryEqualsTheLayers(h.Kernel, GradeB, Plant, FinishedGoods);
    }

    [Fact]
    public void Replay_rebuilds_the_co_product_and_multi_stage_state()
    {
        // Invariant "Replay" over G-TIMBER.
        var h = TimberHarness();
        Timber(h);

        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }
}
