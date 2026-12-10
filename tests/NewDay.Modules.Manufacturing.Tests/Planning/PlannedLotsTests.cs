using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Planning;

/// <summary>
/// docs/specs/planning.md "Changes to other specs", manufacturing.md (P3), on G-DOOR (GR-80: K-1 COIL-2000 60 m, K-2
/// COIL-1000 30 m, K-3 COIL-1250 24 m, K-4 COIL-1000 2 m): <c>production.create-order</c> gains <c>plannedLots</c>
/// (refused <c>production.planned-lot-invalid</c> on <c>plannedLots[i].lot</c> for a lot of another item, a lot without
/// stock at the location, or planned lots over the line's expected quantity) and <c>sourceRef</c>; release reserves each
/// planned lot up to its available quantity, then the rest without a lot; change keeps, trims (from the last backwards)
/// or drops them; the order record shows both. BLANK's alternatives use 3 m of coil per batch (A: COIL-2000, B: COIL-1000).
/// </summary>
public sealed class PlannedLotsTests
{
    private const string PlannedLotInvalid = "production.planned-lot-invalid";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    private static CreateProductionOrder Planned(string alternative, decimal batches, string? sourceRef, params (int Line, string Lot, decimal Quantity)[] lots) =>
        CoOrder(Blank, batches, Dec(8), alternative) with
        {
            DueDate = Dec(9),
            PlannedLots = lots.Length == 0 ? null : [.. lots.Select(l => new ProductionPlannedLot(l.Line, l.Lot, l.Quantity))],
            SourceRef = sourceRef,
        };

    private static string LotsText(IEnumerable<ProductionPlannedLot> lots) => string.Join(", ", lots.Select(l => $"{l.ComponentLineNo} {l.Lot} {N(l.Quantity)}"));

    private static string N(decimal value) => value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static ReservationState? ReservationOf(InMemoryKernel kernel, string item, string order, int line = 1) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, item, Plant, order, line));

    private static string Reserved(ReservationState? state) =>
        state is null ? "none" : $"{N(state.Quantity)}: " + string.Join(", ", state.Lots.Select(l => $"{l.Lot ?? "-"} {N(l.Quantity)}"));

    [Fact]
    public void MRP73_create_order_keeps_the_planned_lots_and_the_source_in_its_event_and_state()
    {
        // [SCENARIO] MRP73 (Manufacturing part): the follow-up's create-order with plannedLots [1, K-1, 6] and sourceRef.
        var h = DoorHarness();

        var result = h.Run(Planned("A", 2m, "PLN-1/P-3", (1, "K-1", 6m)));

        var created = Assert.Single(Emitted<ProductionOrderCreated>(result));
        Assert.Equal(("1 K-1 6", "PLN-1/P-3"), (LotsText(created.PlannedLots), created.SourceRef));
        var state = Order(h.Kernel, OrderNo(result))!;
        Assert.Equal(("1 K-1 6", "PLN-1/P-3", ProductionOrderStatus.Draft), (LotsText(state.PlannedLots), state.SourceRef, state.Status));
    }

    [Fact]
    public void An_order_without_planned_lots_has_none_and_no_source()
    {
        // [SCENARIO] Changes to other specs: both members are optional; every existing order has none.
        var h = DoorHarness();

        var state = Order(h.Kernel, OrderNo(h.Run(Planned("A", 2m, null))))!;

        Assert.Empty(state.PlannedLots);
        Assert.Null(state.SourceRef);
    }

    public static TheoryData<string, string> InvalidPlannedLots() => new()
    {
        { "other-item", "plannedLots[0].lot" },
        { "no-stock", "plannedLots[0].lot" },
        { "over-expected", "plannedLots[1].lot" },
    };

    [Theory]
    [MemberData(nameof(InvalidPlannedLots))]
    public void Planned_lots_of_another_item_without_stock_or_over_the_expected_quantity_are_planned_lot_invalid(string @case, string field)
    {
        // [SCENARIO] Changes to other specs, manufacturing.md (P3): production.planned-lot-invalid on plannedLots[i].lot.
        var h = DoorHarness();
        h.Run(StockOut(Dec(2), Plant, ILine(Coil1000, 2m, "K-4")));
        var command = @case switch
        {
            "other-item" => Planned("A", 2m, null, (1, "K-2", 6m)),
            "no-stock" => Planned("B", 2m, null, (1, "K-4", 2m)),
            "over-expected" => Planned("A", 2m, null, (1, "K-1", 4m), (1, "K-1", 3m)),
            _ => throw new ArgumentOutOfRangeException(nameof(@case)),
        };

        var error = Error(h.Refuse(command), PlannedLotInvalid, field);

        Assert.Equal("stock.lots", error.Suggestion?.Command);
    }

    [Fact]
    public void Planned_lots_that_add_up_to_exactly_the_expected_quantity_are_valid()
    {
        // [SCENARIO] Changes to other specs: "add up to more than its expected quantity" refuses; equal is fine.
        var h = DoorHarness();

        var state = Order(h.Kernel, OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m)))))!;

        Assert.Equal("1 K-2 7, 1 K-4 2", LotsText(state.PlannedLots));
    }

    [Fact]
    public void MRP76_release_reserves_the_planned_lot_first()
    {
        // [SCENARIO] MRP76 (Manufacturing part): release reserves line 1 from the planned lot.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("A", 2m, null, (1, "K-1", 6m))));

        h.Run(Release(order, Dec(8)));

        Assert.Equal("6: K-1 6", Reserved(ReservationOf(h.Kernel, Coil2000, order)));
    }

    [Fact]
    public void MRP76_release_reserves_up_to_the_planned_lots_available_then_the_rest_without_a_lot()
    {
        // [SCENARIO] MRP76: "K-23 3 and 3 without a lot". Here the line expects 6 m and plans 2 m of K-4; 1 m of K-4 is
        // issued after the order is created, so the release reserves min(2, 1) = 1 m of K-4 and 5 m without a lot.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 2m, null, (1, "K-4", 2m))));
        h.Run(StockOut(Dec(7), Plant, ILine(Coil1000, 1m, "K-4")));

        h.Run(Release(order, Dec(8)));

        Assert.Equal("6: K-4 1, - 5", Reserved(ReservationOf(h.Kernel, Coil1000, order)));
    }

    [Fact]
    public void Release_without_planned_lots_reserves_without_a_lot_as_today()
    {
        // [SCENARIO] Changes to other specs: "then the rest without a lot, as today" — with no planned lots, all of it.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("A", 2m, null)));

        h.Run(Release(order, Dec(8)));

        Assert.Equal("6: - 6", Reserved(ReservationOf(h.Kernel, Coil2000, order)));
    }

    [Fact]
    public void MRP76_change_to_fewer_batches_trims_the_planned_lots_from_the_last_backwards()
    {
        // [SCENARIO] MRP76: line 1 expects 9 m (3 batches of B) with K-2 7 and K-4 2; 2 batches expect 6 m, so K-4 goes
        // and K-2 is cut to 6.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m))));

        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Batches: 2m));

        Assert.Equal("1 K-2 6", LotsText(Order(h.Kernel, order)!.PlannedLots));
    }

    [Fact]
    public void MRP76_a_change_keeping_the_lines_number_and_item_keeps_the_planned_lots()
    {
        // [SCENARIO] Changes to other specs: change-order keeps a line's planned lots when it keeps its number and item.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m))));

        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), DueDate: Dec(10), Components: [new ProductionComponentInput(1, Coil1000, 12m)]));

        Assert.Equal("1 K-2 7, 1 K-4 2", LotsText(Order(h.Kernel, order)!.PlannedLots));
    }

    [Fact]
    public void MRP76_changing_the_lines_item_drops_its_planned_lots()
    {
        // [SCENARIO] MRP76: "Change to alternative A: line 1's item is COIL-2000, so its planned lots are dropped".
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 2m, null, (1, "K-2", 6m))));
        Assert.Equal("1 K-2 6", LotsText(Order(h.Kernel, order)!.PlannedLots));

        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Components: [new ProductionComponentInput(1, Coil2000, 6m)]));

        Assert.Empty(Order(h.Kernel, order)!.PlannedLots);
    }

    [Fact]
    public void MRP76_removing_the_line_drops_its_planned_lots()
    {
        // [SCENARIO] Changes to other specs: "It drops them when the line is removed".
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 2m, null, (1, "K-2", 6m))));
        Assert.Equal("1 K-2 6", LotsText(Order(h.Kernel, order)!.PlannedLots));

        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Components: [new ProductionComponentInput(2, Coil1000, 6m)]));

        Assert.Empty(Order(h.Kernel, order)!.PlannedLots);
    }

    [Fact]
    public async Task The_order_record_shows_sourceRef_and_plannedLots()
    {
        // [SCENARIO] Changes to other specs: "the order record shows sourceRef and plannedLots".
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("A", 2m, "PLN-1/P-3", (1, "K-1", 6m))));
        var read = h.Kernel.Catalog.RecordReads.Single(r => r.Entity == ProductionReadNames.Order);

        var snapshot = await read.Read(Scope(h.Kernel), order, Ct);

        var json = JsonSerializer.SerializeToNode(snapshot!.Values, snapshot.Values.GetType(), Web)!.AsObject();
        Assert.Equal("PLN-1/P-3", json["sourceRef"]?.GetValue<string>());
        var lot = Assert.Single(json["plannedLots"]!.AsArray())!.AsObject();
        Assert.Equal((1, "K-1", 6m), (lot["componentLineNo"]!.GetValue<int>(), lot["lot"]!.GetValue<string>(), lot["quantity"]!.GetValue<decimal>()));
    }

    [Fact]
    public void PE33_a_sourceRef_over_50_characters_is_source_ref_invalid_and_50_is_valid()
    {
        // [SCENARIO] Erratum PE33 (coordinator ruling): the handler refuses production.source-ref-invalid (field sourceRef,
        // rule max-length, arg max 50); the gateway does not check payloads against the schema's maxLength.
        var h = DoorHarness();

        var error = Error(h.Refuse(Planned("A", 2m, new string('P', 51))), "production.source-ref-invalid", "sourceRef");

        Assert.Equal(("max-length", "50"), (error.Rule, Arg(error, "max")));
        Assert.Equal(new string('P', 50), Order(h.Kernel, OrderNo(h.Run(Planned("A", 2m, new string('P', 50)))))!.SourceRef);
    }

    // ==== PE50: the kept planned lots on the change event ==================================================================

    [Fact]
    public void PE50_the_change_event_carries_the_planned_lots_the_order_keeps()
    {
        // [SCENARIO] Erratum PE50 (coordinator ruling): the planned lots kept after a change are carried on
        // ProductionOrderChanged. 3 batches of B with K-2 7 and K-4 2, changed to 2 batches (6 m): K-2 6 is kept.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m))));

        var changed = Assert.Single(Emitted<ProductionOrderChanged>(h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Batches: 2m))));

        Assert.NotNull(changed.PlannedLots);
        Assert.Equal("1 K-2 6", LotsText(changed.PlannedLots));
    }

    [Fact]
    public void PE50_replaying_a_changed_order_gives_the_same_planned_lots()
    {
        // [SCENARIO] Erratum PE50 / invariant "replaying events rebuilds identical state": a trim, a change that keeps the
        // line, and a second trim; the replayed order has the planned lots the live one has.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m))));
        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), DueDate: Dec(10), Components: [new ProductionComponentInput(1, Coil1000, 9m)]));
        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Batches: 2m));
        Assert.Equal("1 K-2 6", LotsText(Order(h.Kernel, order)!.PlannedLots));

        var replayed = h.Kernel.Replay();

        Assert.Equal("1 K-2 6", LotsText(Order(replayed, order)!.PlannedLots));
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public void PE50_change_events_written_before_PE50_fall_back_to_computing_the_planned_lots()
    {
        // [SCENARIO] Erratum PE50: "old events without the member fall back to computing them". The log is folded into a
        // new kernel with every ProductionOrderChanged stripped of PlannedLots (as written before PE50); the order's
        // planned lots are the same as with the member: the trim from the last backwards (K-4 goes, K-2 7 → 6).
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 3m, null, (1, "K-2", 7m), (1, "K-4", 2m))));
        h.Run(new ChangeProductionOrder(Id(), order, Dec(7), Batches: 2m));
        var live = LotsText(Order(h.Kernel, order)!.PlannedLots);
        Assert.Equal("1 K-2 6", live);

        var old = new InMemoryKernel(h.Kernel.Catalog);
        var stripped = 0;
        foreach (var recorded in h.Kernel.Log)
        {
            var e = recorded.Event;
            if (e is ProductionOrderChanged changed)
            {
                e = changed with { PlannedLots = null };
                stripped++;
            }

            old.Seed(recorded.Stream, e);
        }

        Assert.Equal(1, stripped);
        Assert.Equal(live, LotsText(Order(old, order)!.PlannedLots));
    }

    // ==== reopen ===========================================================================================================

    [Fact]
    public void Reopen_reserves_the_planned_lot_first_capped_by_the_lines_open_quantity()
    {
        // [SCENARIO] Changes to other specs: "production.release-order (and reopen-order) reserves each planned lot up to
        // min(planned, that lot's available), then the rest without a lot"; manufacturing.md: reopen "reserves again as
        // release does", i.e. the line's open quantity (expected − consumed). Line 1 expects 6 m with K-2 6 planned;
        // 2 m of K-4 are consumed, so the line's open quantity is 4: reopen reserves K-2 4 and nothing without a lot.
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned("B", 2m, null, (1, "K-2", 6m))));
        h.Run(Release(order, Dec(8)));
        h.Run(Consume(order, Dec(8), Comp(1, 2m, lot: "K-4")));
        h.Run(CloseOrder(order, Dec(9)));
        Assert.True(ReservationOf(h.Kernel, Coil1000, order) is null or { Quantity: 0m }, "The close releases the reservation.");

        h.Run(ReopenOrder(order, Dec(10)));

        Assert.Equal("4: K-2 4", Reserved(ReservationOf(h.Kernel, Coil1000, order)));
    }
}
