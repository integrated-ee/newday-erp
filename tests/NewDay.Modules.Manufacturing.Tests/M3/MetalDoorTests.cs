using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 13b, the metal door case (M3): MF250–MF256 on G-DOOR. BLANK has three BOM alternatives (A: COIL-2000 → 2
/// blanks, B: COIL-1000 → 1, C: COIL-1250 → 1 and a 250 mm strip), all co-product BOMs per batch with physical
/// allocation by area. MF253's trace rows are M5 (erratum E28): here the hops are checked on the orders' genealogy.
/// </summary>
public sealed class MetalDoorTests
{
    private static readonly string[] Doors81 = ["D-1", "D-2", "D-3", "D-4", "D-5", "D-6"];

    private static readonly string[] Doors82 = ["D-7", "D-8", "D-9", "D-10", "D-11", "D-12", "D-13", "D-14"];

    private static ReservationState? ReservationOf(InMemoryKernel kernel, string item, string order, int line = 1) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, item, Plant, order, line));

    private static StockLotState? LotOf(InMemoryKernel kernel, string item, string lot) =>
        kernel.State<StockLotState>(InventoryStreams.Lot(Company, item, lot));

    private sealed class DoorRun
    {
        public string Mo80 { get; set; } = "";

        public string Mo81 { get; set; } = "";

        public string Mo82 { get; set; } = "";

        public ExecutionResult? Consumption { get; set; }

        public ExecutionResult? Time { get; set; }

        public ExecutionResult? Output { get; set; }
    }

    /// <summary>MF250's commands, then MF251 (step 2) and MF252 (step 3).</summary>
    private static DoorRun Run(ManufacturingHarness h, int throughStep)
    {
        var d = new DoorRun();
        d.Mo81 = OrderNo(h.RunSimulated(CreateOrder(M3Data.Door, 6m, Dec(2))));
        h.RunSimulated(Release(d.Mo81, Dec(2)));
        d.Mo82 = OrderNo(h.Run(CreateOrder(M3Data.Door, 8m, Dec(2))));
        h.Run(Release(d.Mo82, Dec(2)));
        d.Mo80 = OrderNo(h.RunSimulated(CoOrder(Blank, 7m, Dec(2), alternative: "A")));
        h.Run(Release(d.Mo80, Dec(2)));
        h.RunSimulated(new ReserveProductionMaterial(Id(), d.Mo80, 1, 21m, Lot: "K-1"));
        if (throughStep < 2)
        {
            return d;
        }

        d.Consumption = h.RunSimulated(Consume(d.Mo80, Dec(3), Comp(1, 21m, lot: "K-1")));
        d.Time = h.RunSimulated(Time(d.Mo80, Dec(3), Op(10, 0.7m)));
        d.Output = h.RunSimulated(OutputLines(d.Mo80, Dec(3), OutLine(1, 14m, "BL-1")));
        if (throughStep < 3)
        {
            return d;
        }

        h.Run(new ReserveProductionMaterial(Id(), d.Mo81, 1, 6m, Lot: "BL-1"));
        h.Run(new ReserveProductionMaterial(Id(), d.Mo82, 1, 8m, Lot: "BL-1"));
        h.Run(Consume(d.Mo81, Dec(4), Comp(1, 6m, lot: "BL-1")));
        h.Run(Time(d.Mo81, Dec(4), Op(10, 6m)));
        h.Run(OutputSerial(d.Mo81, Dec(4), Doors81));
        h.Run(Consume(d.Mo82, Dec(4), Comp(1, 8m, lot: "BL-1")));
        h.Run(Time(d.Mo82, Dec(4), Op(10, 8m)));
        h.Run(OutputSerial(d.Mo82, Dec(4), Doors82));
        return d;
    }

    [Fact]
    public async Task MF250_doors_wait_for_blanks_and_the_blank_order_reserves_its_coil()
    {
        // [SCENARIO] MF250
        var h = DoorHarness();
        var d = Run(h, throughStep: 1);

        var mo81 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo81);
        var mo82 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo82);
        Assert.Equal((0m, 6m), (Assert.Single(mo81.Components).Reserved, Assert.Single(mo81.Components).Shortage));
        Assert.Equal((0m, 8m), (Assert.Single(mo82.Components).Reserved, Assert.Single(mo82.Components).Shortage));

        var mo80 = Order(h.Kernel, d.Mo80)!;
        var coil = Assert.Single(mo80.Components);
        Assert.Equal((Coil2000, 21m), (coil.ItemNo, coil.ExpectedQuantity));
        var blank = Assert.Single(mo80.Outputs);
        Assert.Equal((Blank, 14m, BomOutputRole.CoProduct), (blank.ItemNo, blank.PlannedQuantity, blank.Role));

        var lots = await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil2000), ("widthMin", "2000"), ("lengthMin", "21")));
        Assert.Equal(new[] { "K-1" }, lots.Select(l => l.Lot).ToArray());

        var reservation = ReservationOf(h.Kernel, Coil2000, d.Mo80)!;
        Assert.Equal(21m, reservation.Quantity);
        Assert.Equal(new (string?, decimal)[] { ("K-1", 21m) }, reservation.Lots.Select(l => (l.Lot, l.Quantity)).ToArray());
    }

    [Fact]
    public void MF251_the_blank_order_cuts_14_blanks_from_one_coil()
    {
        // [SCENARIO] MF251
        var h = DoorHarness();
        var d = Run(h, throughStep: 2);

        Assert.Equal(new[] { L(InventoryAccount, -672.00m, Coil2000, Plant) }, NetOf(d.Consumption!, InventoryAccount));
        Assert.Equal(672.00m, Round2(1920.00m * 21m / 60m));
        Assert.Equal(39m, LotOf(h.Kernel, Coil2000, "K-1")!.Quantity);
        Assert.Equal(0m, ReservationOf(h.Kernel, Coil2000, d.Mo80)?.Quantity ?? 0m);
        Assert.Equal(21.00m, NetOf(d.Time!, Wip).Sum(l => l.Amount));

        Assert.Equal(Sorted([L(FinishedGoods, 693.00m, Blank, Plant), L(Wip, -693.00m)]), NetOf(d.Output!));
        Assert.Equal(693.00m, LineOf(h.Kernel, d.Mo80, Blank).Attributed.Total);
        Assert.Equal((14m, 693.00m), Position(h.Kernel, Blank, Plant));
        Assert.Equal(49.50m, Position(h.Kernel, Blank, Plant).Value / 14m);
        Assert.Equal(0m, WipOf(h.Kernel, d.Mo80));
    }

    [Fact]
    public void MF252_each_door_costs_its_share_of_the_lot_plus_assembly()
    {
        // [SCENARIO] MF252
        var h = DoorHarness();
        var d = Run(h, throughStep: 3);

        Assert.All(Doors81, s => Assert.Equal(81.50m, OutputLine(h.Kernel, d.Mo81, s).Attributed.Total));
        Assert.All(Doors82, s => Assert.Equal(81.50m, OutputLine(h.Kernel, d.Mo82, s).Attributed.Total));
        Assert.Equal(297.00m + 192.00m, CostOf(h.Kernel, d.Mo81)!.Charged);
        Assert.Equal(396.00m + 256.00m, CostOf(h.Kernel, d.Mo82)!.Charged);
        Assert.Equal((0m, 0m), Position(h.Kernel, Blank, Plant));
        Assert.Equal((14m, 1141.00m), Position(h.Kernel, M3Data.Door, Plant));
        Assert.Equal((0m, 0m), (ReservationOf(h.Kernel, Blank, d.Mo81)?.Quantity ?? 0m, ReservationOf(h.Kernel, Blank, d.Mo82)?.Quantity ?? 0m));
        Assert.Equal((0m, 0m), (WipOf(h.Kernel, d.Mo81), WipOf(h.Kernel, d.Mo82)));
    }

    [Fact]
    public async Task MF253_the_orders_genealogy_links_each_door_back_to_its_coil()
    {
        // [SCENARIO] MF253 (erratum E28: the order-level genealogy; lot.trace is M5)
        var h = DoorHarness();
        var d = Run(h, throughStep: 3);

        var mo80 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo80);
        Assert.Equal(new[] { new ProductionGenealogyEntry(Coil2000, "K-1", null, 21m) }, mo80.Inputs.ToArray());
        Assert.Equal(new[] { new ProductionGenealogyEntry(Blank, "BL-1", null, 14m) }, mo80.Produced.ToArray());

        var mo81 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo81);
        Assert.Equal(new[] { new ProductionGenealogyEntry(Blank, "BL-1", null, 6m) }, mo81.Inputs.ToArray());
        Assert.Equal(Doors81.Order(StringComparer.Ordinal), mo81.Produced.Select(o => o.Serial!).Order(StringComparer.Ordinal));
        Assert.All(mo81.Produced, o => Assert.Equal(M3Data.Door, o.ItemNo));

        var mo82 = await View<ProductionOrderView>(h.Kernel, ProductionReadNames.Order, d.Mo82);
        Assert.Equal(new[] { new ProductionGenealogyEntry(Blank, "BL-1", null, 8m) }, mo82.Inputs.ToArray());
        Assert.Equal(Doors82.Order(StringComparer.Ordinal), mo82.Produced.Select(o => o.Serial!).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void MF254_a_remnant_strip_is_a_by_product_lot_with_its_own_dimensions()
    {
        // [SCENARIO] MF254
        var h = DoorHarness();
        var order = OrderNo(h.RunSimulated(CoOrder(Blank, 4m, Dec(2), alternative: "C")));
        h.Run(Release(order, Dec(2)));
        Assert.Equal(new[] { (Blank, 4m), (Strip, 12m) }, Order(h.Kernel, order)!.Outputs.Select(o => (o.ItemNo, o.PlannedQuantity)).ToArray());

        var consumption = h.Run(Consume(order, Dec(3), Comp(1, 12m, lot: "K-3")));
        var time = h.Run(Time(order, Dec(3), Op(10, 0.4m)));
        var output = h.RunSimulated(OutputLines(order, Dec(3), OutLine(1, 4m, "BL-2"), OutLine(2, 12m, "ST-1", new LotAttributes(Width: 250m, Length: 12m))));

        Assert.Equal(-240.00m, NetOf(consumption, InventoryAccount).Sum(l => l.Amount));
        Assert.Equal(12.00m, NetOf(time, Wip).Sum(l => l.Amount));
        Assert.Equal(Sorted([L(FinishedGoods, 228.00m, Blank, Plant), L(InventoryAccount, 24.00m, Strip, Plant), L(Wip, -252.00m)]), NetOf(output));
        Assert.Equal(57.00m, Position(h.Kernel, Blank, Plant).Value / 4m);
        var strip = LotOf(h.Kernel, Strip, "ST-1")!;
        Assert.Equal(12m, strip.Quantity);
        Assert.Equal((250m, 12m), (strip.Attributes!.Width, strip.Attributes.Length));
        Assert.Equal((12m, 24.00m), Position(h.Kernel, Strip, Plant));
        Assert.Equal(0m, WipOf(h.Kernel, order));
    }

    [Fact]
    public void MF254_as_scrap_the_blanks_carry_the_whole_joint_cost()
    {
        // [SCENARIO] MF254, "As scrap (fixed value 0): BL-2 252.00"
        var h = DoorHarness(stripFixedValue: 0m);
        var order = OrderNo(h.Run(CoOrder(Blank, 4m, Dec(2), alternative: "C")));
        h.Run(Release(order, Dec(2)));
        h.Run(Consume(order, Dec(3), Comp(1, 12m, lot: "K-3")));
        h.Run(Time(order, Dec(3), Op(10, 0.4m)));

        var output = h.Run(OutputLines(order, Dec(3), OutLine(1, 4m, "BL-2"), OutLine(2, 12m, "ST-1", new LotAttributes(Width: 250m, Length: 12m))));

        Assert.Equal(Sorted([L(FinishedGoods, 252.00m, Blank, Plant), L(Wip, -252.00m)]), NetOf(output));
        Assert.Equal((12m, 0m), Position(h.Kernel, Strip, Plant));
    }

    [Fact]
    public void MF255_a_co_product_strip_shares_the_joint_cost_by_area()
    {
        // [SCENARIO] MF255: BLANK 4 × 3.0 = 12 m², STRIP 12 × 0.25 = 3 m².
        var h = DoorHarness(stripRole: BomOutputRole.CoProduct);
        var order = OrderNo(h.Run(CoOrder(Blank, 4m, Dec(2), alternative: "C")));
        h.Run(Release(order, Dec(2)));
        h.Run(Consume(order, Dec(3), Comp(1, 12m, lot: "K-3")));
        h.Run(Time(order, Dec(3), Op(10, 0.4m)));

        var output = h.RunSimulated(OutputLines(order, Dec(3), OutLine(1, 4m, "BL-2"), OutLine(2, 12m, "ST-1", new LotAttributes(Width: 250m, Length: 12m))));

        Assert.Equal((201.60m, 50.40m), (LineOf(h.Kernel, order, Blank).Attributed.Total, LineOf(h.Kernel, order, Strip).Attributed.Total));
        Assert.Equal(Sorted([L(FinishedGoods, 201.60m, Blank, Plant), L(InventoryAccount, 50.40m, Strip, Plant), L(Wip, -252.00m)]), NetOf(output));
        Assert.Equal(0m, WipOf(h.Kernel, order));
    }

    [Fact]
    public async Task MF256_alternative_B_finds_its_coil_by_length_and_costs_its_blanks()
    {
        // [SCENARIO] MF256
        var h = DoorHarness();
        var order = OrderNo(h.RunSimulated(CoOrder(Blank, 2m, Dec(2), alternative: "B")));
        h.Run(Release(order, Dec(2)));
        var coil = Assert.Single(Order(h.Kernel, order)!.Components);
        Assert.Equal((Coil1000, 6m), (coil.ItemNo, coil.ExpectedQuantity));

        var lots = await All<StockLotRow>(h.Kernel, InventoryM2ReadNames.Lots, F(("itemNo", Coil1000), ("lengthMin", "6")));
        Assert.Equal(new[] { "K-2" }, lots.Select(l => l.Lot).ToArray());

        var consumption = h.Run(Consume(order, Dec(3), Comp(1, 6m, lot: "K-2")));
        var time = h.Run(Time(order, Dec(3), Op(10, 0.2m)));
        h.Run(OutputLines(order, Dec(3), OutLine(1, 2m, "BL-3")));

        Assert.Equal(-96.00m, NetOf(consumption, InventoryAccount).Sum(l => l.Amount));
        Assert.Equal(6.00m, NetOf(time, Wip).Sum(l => l.Amount));
        Assert.Equal(102.00m, LineOf(h.Kernel, order, Blank).Attributed.Total);
        Assert.Equal(24m, LotOf(h.Kernel, Coil1000, "K-2")!.Quantity);
        Assert.Equal(2m, LotOf(h.Kernel, Coil1000, "K-4")!.Quantity);
    }

    [Fact]
    public void An_order_without_an_alternative_takes_the_items_default()
    {
        // BLANK's defaultBomAlternative is A (erratum E25): 1 batch plans COIL-2000 3 m and 2 blanks.
        var h = DoorHarness();

        var order = OrderNo(h.RunSimulated(CoOrder(Blank, 1m, Dec(2))));

        var state = Order(h.Kernel, order)!;
        Assert.Equal((Coil2000, 3m), (Assert.Single(state.Components).ItemNo, state.Components[0].ExpectedQuantity));
        Assert.Equal(2m, Assert.Single(state.Outputs).PlannedQuantity);
    }

    [Fact]
    public void An_unknown_alternative_has_no_BOM()
    {
        var h = DoorHarness();

        var error = Error(h.Refuse(CoOrder(Blank, 1m, Dec(2), alternative: "Z")), "production.bom-missing");

        Assert.Equal("bomAlternative", error.Field);
    }

    [Fact]
    public void Each_alternative_certifies_and_closes_its_own_version()
    {
        // Erratum E25: version V1 exists in A, B and C; closing C's leaves A and B certified.
        var h = DoorHarness();

        h.RunSimulated(new CloseBomVersion(Id(), Blank, V1Code).WithAlternative("C"));

        Assert.Contains(h.Refuse(CoOrder(Blank, 1m, Dec(2), alternative: "C")).Errors, e => e.Code == "production.bom-missing");
        h.Run(CoOrder(Blank, 1m, Dec(2), alternative: "A"));
        h.Run(CoOrder(Blank, 1m, Dec(2), alternative: "B"));
    }
}
