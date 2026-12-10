using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Consumption, time and output postings (section 7): MF57–MF66.</summary>
public sealed class ConsumptionTimeOutputTests
{
    private static (ManufacturingHarness H, string Order) Released(params Command[] more)
    {
        var h = NewHarness(more);
        var no = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(no, Nov(2)));
        return (h, no);
    }

    [Fact]
    public void MF57_consumption_posts_WIP_by_element_against_inventory_at_the_stock_rules()
    {
        // [SCENARIO] MF57
        var (h, no) = Released();
        h.StopCosting();

        var result = h.RunSimulated(Consume(no, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));

        var mp = PostingNo(result);
        Assert.Equal(
            Sorted([L(Wip, 237.83m), L(InventoryAccount, -168.00m, B, Plant), L(InventoryAccount, -16.00m, Sw, Plant), L(InventoryAccount, -42.50m, R, Plant), L(OverheadAbsorption, -11.33m)]),
            NetOf(result));
        // WIP by element: material 226.50 and material overhead round(5% × 226.50) = 11.33, each with MO-1's reference.
        var wipLines = result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == Wip).ToArray();
        Assert.Equal(new[] { 11.33m, 226.50m }, wipLines.Select(l => l.Amount.Amount).Order().ToArray());
        Assert.All(wipLines, l => Assert.Equal(ProductionRef(no), l.CostObject));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(3), e.PostingDate));

        var posted = Assert.Single(Emitted<ProductionPosted>(result));
        Assert.Equal((mp, no, ProductionPostingKind.Consumption, Nov(3)), (posted.DocumentNo, posted.OrderNo, posted.Kind, posted.PostingDate));
        Assert.Equal(new[] { 168.00m, 16.00m, 42.50m }, posted.Lines.Select(l => l.Value.Material).ToArray());

        foreach (var item in new[] { B, Sw, R })
        {
            var movement = Movement(h.Kernel, item, Plant, StockVersion(h.Kernel, item, Plant))!;
            Assert.Equal(StockMovementKind.Consumption, movement.Kind);
            Assert.Equal(mp, movement.DocumentNo);
            Assert.All(movement.Lines, l => Assert.Equal(ProductionRef(no), l.CostObject));
        }

        Assert.Equal(42m, Order(h.Kernel, no)!.Components.Single(c => c.LineNo == 1).ConsumedQuantity);
        Assert.Equal((58m, 232.00m), Position(h.Kernel, B, Plant));
    }

    [Fact]
    public void MF58_the_workers_cost_the_resin_lot_at_40_and_the_production_stream_charges_it()
    {
        // [SCENARIO] MF58
        var (h, no) = Released();
        var after = LastSequence(h.Kernel);

        h.Run(Consume(no, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));

        Assert.Equal(Sorted([L(InventoryAccount, 2.50m, R, Plant), L(Wip, -2.50m)]), CaNetSince(h.Kernel, after));
        var ca = Assert.Single(CaEntries(h.Kernel), e => e.Sequence > after && e.Entry.Lines.Any(l => l.Account == Wip));
        Assert.Equal(Nov(3), ca.Entry.PostingDate);
        Assert.Contains(ca.Entry.Lines, l => l.Account == Wip && l.Amount.Amount == -2.50m && l.CostObject == ProductionRef(no));

        var cost = CostOf(h.Kernel, no)!;
        Assert.Equal(235.33m, cost.Charged);
        Assert.Equal(224.00m, cost.SharedPool.Material);
        Assert.Equal(11.33m, cost.SharedPool.MaterialOverhead);
        Assert.Empty(cost.Outputs);
        Assert.Equal(235.33m, WipOf(h.Kernel, no));
    }

    [Fact]
    public void MF59_output_item_unplanned_component_and_missing_lot()
    {
        // [SCENARIO] MF59
        var (h, no) = Released(StockIn(Nov(1), Plant, RLine(W, 10m, 12.50m)), StockIn(Nov(1), Plant, RLine(T, 1m, null, lot: "T-0")));

        var own = Error(h.Refuse(Consume(no, Nov(3), Unplanned(T, 1m, lot: "T-0"))), "production.component-is-output");
        Assert.Equal("lines[0].itemNo", own.Field);

        var result = h.RunSimulated(Consume(no, Nov(3), Unplanned(W, 1m)));
        var line = Assert.Single(Order(h.Kernel, no)!.Components, c => c.ItemNo == W);
        Assert.Equal((0m, 1m, true), (line.ExpectedQuantity, line.ConsumedQuantity, line.Unplanned));
        Assert.Contains(result.JournalEntries.SelectMany(e => e.Lines), l => l.Account == InventoryAccount && l.Amount.Amount == -12.50m && l.Stock == new StockRef(W, Plant));
        var graph = h.Kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, T))!;
        Assert.Contains(W, graph.MadeFrom);

        Assert.Equal("stock.lot-required", Assert.Single(h.Refuse(Consume(no, Nov(3), Comp(3, 1m))).Errors).Code);
    }

    [Fact]
    public void MF60_consuming_a_standard_item_made_from_the_output_posts_at_its_standard_and_forms_no_cycle()
    {
        // [SCENARIO] MF60
        var (h, no) = Released(StockIn(Nov(1), Plant, RLine(Tp, 1m, null, lot: "TP-1")));

        var result = h.RunSimulated(Consume(no, Nov(3), Unplanned(Tp, 1m, lot: "TP-1")));

        // Exactly the row's entry: MOH-T's material percent is not charged on an unplanned component (choice C3).
        Assert.Equal(Sorted([L(Wip, 79.47m), L(FinishedGoods, -79.47m, Tp, Plant)]), NetOf(result));
        var wip = Assert.Single(result.JournalEntries.SelectMany(e => e.Lines), l => l.Ledger is null && l.Account == Wip);
        Assert.Equal(ProductionRef(no), wip.CostObject);
        var graph = h.Kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, T))!;
        Assert.Contains(Tp, graph.MadeFrom);
        Assert.Contains(Tp, graph.UsedIn);
        Assert.Null(graph.Cycle);
    }

    [Fact]
    public void MF61_time_posts_labour_machine_and_overhead_at_the_rates_of_the_posting_date()
    {
        // [SCENARIO] MF61
        var (h, no) = Released();
        h.Run(Consume(no, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));

        var result = h.RunSimulated(Time(no, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));

        Assert.Equal(
            Sorted([L(Wip, 526.00m), L(AppliedLabour, -281.00m), L(AppliedMachine, -175.00m), L(OverheadAbsorption, -70.00m)]),
            NetOf(result));
        Assert.Equal(new[] { 70.00m, 175.00m, 281.00m }, WipLines(result));
        var posted = Assert.Single(Emitted<ProductionPosted>(result));
        Assert.Equal(ProductionPostingKind.Time, posted.Kind);
        var cnc = Assert.Single(posted.Lines, l => l.OperationNo == 10);
        Assert.Equal((105.00m, 175.00m, 70.00m, 3.5m), (cnc.Value.Labour, cnc.Value.Machine, cnc.Value.ManufacturingOverhead, cnc.Hours));
        var assy = Assert.Single(posted.Lines, l => l.OperationNo == 20);
        Assert.Equal((176.00m, 0m, 0m), (assy.Value.Labour, assy.Value.Machine, assy.Value.ManufacturingOverhead));
        Assert.Equal(new[] { 3.5m, 5.5m }, Order(h.Kernel, no)!.Operations.Select(o => o.ActualHours).ToArray());
    }

    [Fact]
    public void MF62_time_refusals_unknown_operation_subcontracted_operation_zero_hours()
    {
        // [SCENARIO] MF62
        var (h, no) = Released(StockIn(Nov(1), Plant, RLine(T, 1m, null, lot: "T-0")));
        var tp = OrderNo(h.Run(CreateOrder(Tp, 1m, Nov(2))));
        h.Run(Release(tp, Nov(2)));

        Assert.Equal("production.operation-not-found", Assert.Single(h.Refuse(Time(no, Nov(4), Op(30, 1m))).Errors).Code);
        Assert.Equal("production.operation-is-subcontracted", Assert.Single(h.Refuse(Time(tp, Nov(4), Op(10, 1m))).Errors).Code);
        Assert.Equal("production.hours-invalid", Assert.Single(h.Refuse(Time(no, Nov(4), new ProductionTimeLine(10, 0m, LabourHours: 0m))).Errors).Code);
    }

    [Fact]
    public void MF63_output_of_a_standard_item_credits_WIP_by_the_standard_elements()
    {
        // [SCENARIO] MF63
        var h = NewHarness();
        var docs = GMo1(h, output: false);

        var result = h.RunSimulated(Output(docs.Order, Nov(5), 10m, lot: "T-1"));

        Assert.Equal(Sorted([L(FinishedGoods, 674.70m, T, Plant), L(Wip, -674.70m)]), NetOf(result));
        Assert.Equal(new[] { -240.00m, -214.00m, -150.00m, -60.00m, -10.70m }, WipLines(result));
        var posted = Assert.Single(Emitted<ProductionPosted>(result));
        Assert.Equal(ProductionPostingKind.Output, posted.Kind);
        var line = Assert.Single(posted.Lines);
        Assert.Equal(new CostElements(214.00m, 10.70m, 240.00m, 150.00m, 60.00m), line.Value);
        Assert.Equal("T-1", line.Lot);
        Assert.Equal((10m, 674.70m), Position(h.Kernel, T, Plant));
        Assert.Equal(StockMovementKind.Output, Movement(h.Kernel, T, Plant, StockVersion(h.Kernel, T, Plant))!.Kind);
    }

    [Fact]
    public void MF64_over_output_is_refused_and_the_BOM_versions_tolerance_widens_the_limit()
    {
        // [SCENARIO] MF64
        var h = NewHarness();
        var docs = GMo1(h);

        var over = Error(h.Refuse(Output(docs.Order, Nov(6), 1m, lot: "T-1")), "production.over-output");
        Assert.Equal("lines[0].quantity", over.Field);
        Assert.Equal(("10", "10", "1", "10"), (Arg(over, "planned"), Arg(over, "output"), Arg(over, "requested"), Arg(over, "allowed")));
        Assert.Equal("production.change-order", over.Suggestion?.Command);

        var tolerant = NewHarness(Bom(T, "V2", Nov(1), Line(B, 4m), Line(Sw, 16m), Line(R, 0.5m)).WithOverOutputTolerance(10m), Certify(T, "V2"));
        var order = GMo1(tolerant).Order;
        Assert.Equal(10m, Order(tolerant.Kernel, order)!.OverOutputTolerancePercent);

        tolerant.Run(Output(order, Nov(6), 1m, lot: "T-1"));
        Assert.Equal(11m, Assert.Single(Order(tolerant.Kernel, order)!.Outputs).OutputQuantity);
        var further = Error(tolerant.Refuse(Output(order, Nov(6), 1m, lot: "T-1")), "production.over-output");
        Assert.Equal(("11", "1", "11"), (Arg(further, "output"), Arg(further, "requested"), Arg(further, "allowed")));
    }

    [Fact]
    public void MF65_output_without_a_lot_and_with_a_conflicting_lot_expiry_are_refused()
    {
        // [SCENARIO] MF65
        var h = NewHarness();
        var docs = GMo1(h, output: false);
        h.Run(new PostProductionOutput(Id(), docs.Order, Nov(5), [new ProductionOutputLine(5m, Lot: "T-1", LotExpiry: new DateOnly(2027, 6, 30))]));

        Assert.Equal("stock.lot-required", Assert.Single(h.Refuse(Output(docs.Order, Nov(5), 1m)).Errors).Code);
        Assert.Equal(
            "stock.lot-expiry-conflict",
            Assert.Single(h.Refuse(new PostProductionOutput(Id(), docs.Order, Nov(5), [new ProductionOutputLine(1m, Lot: "T-1", LotExpiry: new DateOnly(2027, 7, 31))])).Errors).Code);
    }

    [Fact]
    public void MF66_a_posting_dated_before_the_orders_last_posting_is_refused_and_writes_nothing()
    {
        // [SCENARIO] MF66
        var h = NewHarness();
        var docs = GMo1(h);

        var error = Error(h.Refuse(Time(docs.Order, Nov(4), Op(20, 1m))), "production.backdated");

        Assert.Equal("postingDate", error.Field);
        Assert.Equal("2026-11-05", Arg(error, "lastDate"));
        Assert.Equal(Nov(5), Order(h.Kernel, docs.Order)!.LastDate);
    }
}
