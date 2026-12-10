using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 3, the production order record: the reshaped <c>production-order</c> view
/// read by wire name (PW20), its hidden flags and the actions they offer by status (PW21, PW22), the hidden line members
/// the posting forms are prefilled from (PW26–PW28, PW30, PW38), <i>Change</i> leaving the lines (PW29, PW30a), the
/// refusals a palette run gets (PW31, PW33), cancel (PW34), close and reopen (PW35), <i>Update cost</i>'s prefill (PW37),
/// and the record invariants (the WIP identity; Σ unit cost actual = Σ <c>costByElement.attributed</c>). Each action is
/// run as the web runs it: the command is built from the action's prefill over the record's values (the web's
/// <c>prefillFor</c>), edited as the person does, simulated, then executed. Permissions are the contract tests'
/// (NewDay.Contracts.Tests ProductionWebContractTests): here the admin may run every command.
/// </summary>
public sealed class OrderRecordTests
{
    private const string Entity = "production-order";

    private static int Int(JsonObject row, string member) => row[member] is JsonValue v ? v.GetValue<int>() : throw new Xunit.Sdk.XunitException($"No integer '{member}': {row.ToJsonString()}");

    // ==== PW20: the record =================================================================================================

    [Fact]
    public async Task PW20_header_of_G_MO1_after_the_workers_today_1_December_November_not_settled()
    {
        // [SCENARIO] PW20 (header)
        var h = NewHarness();
        var docs = GMo1(h);

        var r = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(1));

        Assert.Equal((docs.Order, "released", T, "Table", Plant), (Txt(r, "no"), Txt(r, "status"), Txt(r, "itemNo"), Txt(r, "description"), Txt(r, "locationCode")));
        Assert.Equal((10m, 10m), (NumOpt(r, "quantity"), NumOpt(r, "outputQuantity")));
        Assert.Equal(("2026-11-02", (string?)null), (Txt(r, "startDate"), Opt(r, "dueDate")));
        Assert.Equal(("planned", (decimal?)null), (Txt(r, "sharing"), NumOpt(r, "progress")));
        Assert.Equal((V1Code, V1Code, Std2026, 67.470000m), (Txt(r, "bomVersion"), Opt(r, "routingVersion"), Opt(r, "costVersion"), NumOpt(r, "standardCost")));
        Assert.Equal((761.33m, 674.70m, 86.63m), (Num(r, "charged"), Num(r, "attributed"), Num(r, "wip")));
        Assert.Equal((0.00m, (decimal?)86.63m), (Num(r, "abnormalLoss"), NumOpt(r, "unsettledVariance")));
        Assert.False(Bool(r, "costPending"));
        Assert.Equal("2026-11-01", Opt(r, "variancesUnsettledFrom"));
    }

    [Fact]
    public async Task PW20_components_operations_and_outputs_named_as_the_command_lines()
    {
        // [SCENARIO] PW20 (Components MF175, Operations, Outputs)
        var h = NewHarness();
        var docs = GMo1(h);

        var r = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(1));

        Assert.Equal(
            [
                (1, B, Plant, 40m, 42m, 0m, 0m, 0m, 168.00m, false),
                (2, Sw, Plant, 160m, 160m, 0m, 0m, 0m, 16.00m, false),
                (3, R, Plant, 5m, 5m, 0m, 0m, 0m, 40.00m, false),
            ],
            Arr(r, "components").Select(c => (Int(c, "lineNo"), Txt(c, "itemNo"), Txt(c, "locationCode"), Num(c, "expectedQuantity"), Num(c, "consumedQuantity"), Num(c, "openQuantity"), Num(c, "reserved"), Num(c, "shortage"), Num(c, "value"), Bool(c, "unplanned"))));
        Assert.Equal(
            [(10, Cnc, 3.0m, 3.5m, 1m, (decimal?)null), (20, Assy, 5.0m, 5.5m, 1m, null)],
            Arr(r, "operations").Select(o => (Int(o, "operationNo"), Txt(o, "workCenterCode"), Num(o, "expectedHours"), Num(o, "actualHours"), Num(o, "crewSize"), NumOpt(o, "subcontractPrice"))));
        Assert.Equal(
            [(1, T, "main", 10m, 10m)],
            Arr(r, "outputs").Select(o => (Int(o, "lineNo"), Txt(o, "itemNo"), Txt(o, "role"), Num(o, "plannedQuantity"), Num(o, "outputQuantity"))));
    }

    [Fact]
    public async Task PW20_cost_by_element_variances_by_type_and_the_genealogy()
    {
        // [SCENARIO] PW20 (Cost by element, Variances MF86, Consumed, Produced)
        var h = NewHarness();
        var docs = GMo1(h);

        var r = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(1));

        Assert.Equal(
            [
                ("material", 224.00m, 224.00m, 0.00m), ("material-overhead", 11.33m, 11.33m, 0.00m), ("labour", 281.00m, 281.00m, 0.00m),
                ("machine", 175.00m, 175.00m, 0.00m), ("manufacturing-overhead", 70.00m, 70.00m, 0.00m), ("subcontracting", 0.00m, 0.00m, 0.00m),
            ],
            Arr(r, "costByElement").Select(e => (Txt(e, "element"), Num(e, "charged"), Num(e, "attributed"), Num(e, "remaining"))));
        Assert.Equal(
            [
                ("material-usage", 8.00m, 0m, 8.00m), ("material-cost", 2.00m, 0m, 2.00m), ("labour-rate", 11.00m, 0m, 11.00m),
                ("labour-efficiency", 30.00m, 0m, 30.00m), ("machine-rate", 0.00m, 0m, 0.00m), ("machine-efficiency", 25.00m, 0m, 25.00m),
                ("overhead", 10.63m, 0m, 10.63m), ("subcontracting", 0.00m, 0m, 0.00m),
            ],
            Arr(r, "variances").Select(v => (Txt(v, "type"), Num(v, "amount"), Num(v, "settled"), Num(v, "unsettled"))));
        Assert.Equal(
            [(B, (string?)null, 42m), (Sw, null, 160m), (R, "L-R1", 5m)],
            Arr(r, "inputs").Select(i => (Txt(i, "itemNo"), Opt(i, "lot"), Num(i, "quantity"))));
        Assert.Equal([(T, (string?)"T-1", 10m)], Arr(r, "produced").Select(i => (Txt(i, "itemNo"), Opt(i, "lot"), Num(i, "quantity"))));
        Assert.False(r.ContainsKey("outputsGenealogy"), "OutputsGenealogy is renamed produced (PW20, M9).");
    }

    [Fact]
    public async Task PW20_the_related_lists_unit_costs_postings_and_reservations()
    {
        // [SCENARIO] PW20 (Unit costs, Postings, Reservations)
        var h = NewHarness();
        var docs = GMo1(h);
        var related = RecordOf(h.Kernel, Entity).Related;
        Assert.Equal(
            [("unit-costs", "production.unit-costs", "orderNo"), ("postings", "production.posting-list", "orderNo"), ("reservations", "stock.reservations", "orderNo")],
            related.Select(l => (l.Id, l.Query, l.Filter)));

        var unit = Assert.Single(await RowsAsync(h.Kernel, "production.unit-costs", Dec(1), Request(Filters(("orderNo", docs.Order)))));
        Assert.Equal(
            (docs.Output, "2026-11-05", T, (string?)"T-1", 10m, 761.33m, (decimal?)674.70m, (decimal?)86.63m, true),
            (Txt(unit, "documentNo"), Txt(unit, "postingDate"), Txt(unit, "itemNo"), Opt(unit, "lot"), Num(unit, "quantity"), Num(unit, "attributed"), NumOpt(unit, "standard"), NumOpt(unit, "variance"), Bool(unit, "onHand")));
        Assert.Equal([docs.Output!, docs.Time, docs.Consumption], Col(await RowsAsync(h.Kernel, "production.posting-list", Dec(1), Request(Filters(("orderNo", docs.Order)))), "no"));
        Assert.Empty(await RowsAsync(h.Kernel, "stock.reservations", Dec(1), Request(Filters(("orderNo", docs.Order)))));
    }

    [Fact]
    public async Task PW20_PW51_the_WIP_identity_holds_on_the_record()
    {
        // [SCENARIO] PW20: 0.00 − 0.00 + 86.63 = 86.63 (invariant "On every order record, WIP = Σ remaining − abnormal loss
        // + unsettled variance"). PW51 is the actual-cost case in WipTests.
        var h = NewHarness();
        var docs = GMo1(h);

        var r = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(1));

        AssertWipIdentity(r);
        Assert.Equal(WipOf(h.Kernel, docs.Order), Num(r, "wip"));
    }

    /// <summary>Invariant: wip = Σ costByElement.remaining − abnormalLoss + (unsettledVariance ?? 0), once the workers are caught up.</summary>
    internal static void AssertWipIdentity(JsonObject r)
    {
        var remaining = Arr(r, "costByElement").Sum(e => Num(e, "remaining"));
        Assert.Equal(Num(r, "wip"), remaining - Num(r, "abnormalLoss") + (NumOpt(r, "unsettledVariance") ?? 0m));
        Assert.Equal(Num(r, "charged") - Num(r, "attributed"), Num(r, "wip"));
        if (NumOpt(r, "unsettledVariance") is { } unsettled)
        {
            Assert.Equal(Arr(r, "variances").Sum(v => Num(v, "unsettled")), unsettled);
        }
    }

    // ==== PW21, PW22: hidden flags and actions ==============================================================================

    private static readonly string[] AllActions =
    [
        "Change", "Change lines", "Release", "Cancel order", "Post consumption", "Post time", "Report progress", "Post output",
        "Reserve material", "Release reservation", "Close", "Reopen", "Update cost", "Settle variances",
    ];

    [Fact]
    public void PW21_PW22_the_record_declares_the_fourteen_actions_with_their_en_and_et_labels_commands_and_conditions()
    {
        // [SCENARIO] "The production order record" Actions table: label, command, prefill and condition of each.
        var kernel = NewHarness().Kernel;
        (string En, string Et, string Command, string? When, string? Is, string? WhenPresent, string Prefill)[] table =
        [
            ("Change", "Muuda", "production.change-order", "canChange", "true", null, "orderNo=$self postingDate=$today startDate=startDate dueDate=dueDate"),
            ("Change lines", "Muuda ridu", "production.change-order", "canChange", "true", null, "orderNo=$self postingDate=$today components=components operations=operations"),
            ("Release", "Vabasta", "production.release-order", "status", "draft", null, "orderNo=$self postingDate=$today"),
            ("Cancel order", "Tühista tellimus", "production.cancel-order", "canCancel", "true", null, "orderNo=$self"),
            ("Post consumption", "Konteeri materjalikulu", "production.post-consumption", "status", "released", null, "orderNo=$self postingDate=$today lines=consumptionLines"),
            ("Post time", "Konteeri tööaeg", "production.post-time", "status", "released", null, "orderNo=$self postingDate=$today lines=timeLines"),
            ("Report progress", "Teata valmidusastmest", "production.report-progress", "canReportProgress", "true", null, "orderNo=$self postingDate=$today progress=progressPrefill"),
            ("Post output", "Konteeri toodang", "production.post-output", "status", "released", null, "orderNo=$self postingDate=$today lines=outputLines"),
            ("Reserve material", "Reserveeri materjal", "production.reserve", "status", "released", null, "orderNo=$self"),
            ("Release reservation", "Vabasta reserveering", "production.release-reservation", "hasReservations", "true", null, "orderNo=$self"),
            ("Close", "Sulge", "production.close-order", "status", "released", null, "orderNo=$self postingDate=$today"),
            ("Reopen", "Ava uuesti", "production.reopen-order", "status", "closed", null, "orderNo=$self postingDate=$today"),
            ("Update cost", "Uuenda kulu", "production.adjust-cost", "canUpdateCost", "true", null, "orderNo=$self fromVersion=nextFromVersion sources=nextSources"),
            ("Settle variances", "Arvelda hälbed", "production.settle-variances", null, null, "variancesUnsettledFrom", "orderNo=$self period=variancesUnsettledFrom"),
        ];

        var actions = RecordOf(kernel, Entity).Actions;
        Assert.Equal(table.Select(t => t.En), actions.Select(a => a.Labels?["en"]));
        foreach (var t in table)
        {
            var a = actions.Single(x => x.Labels?["en"] == t.En);
            Assert.Equal((t.Et, t.Command, t.When, t.Is, t.WhenPresent), (a.Labels!["et"], a.Command, a.WhenField, a.WhenEquals, a.WhenPresentField));
            Assert.Equal(t.Prefill, string.Join(' ', a.Prefill.Select(p => $"{p.Key}={p.Value}")));
        }

        Assert.DoesNotContain(actions, a => a.Command == "production.settle-fixed-overhead");
        Assert.DoesNotContain(RecordOf(kernel, Entity).Actions.Single(a => a.Labels?["en"] == "Change").Prefill.Keys, k => k == "quantity");
    }

    [Fact]
    public async Task PW21_G_MO1_released_with_output_offers_what_its_status_allows_and_nothing_else()
    {
        // [SCENARIO] PW21 (as the admin): not Release, Cancel order, Reopen, Report progress (planned sharing), Release
        // reservation (none held), Update cost (nothing pending).
        var h = NewHarness();
        var docs = GMo1(h);

        var r = await RecordAsync(h.Kernel, Entity, docs.Order, Dec(1));

        Assert.Equal(("true", "false", "false", "false", "false"), (Txt(r, "canChange"), Txt(r, "canCancel"), Txt(r, "canReportProgress"), Txt(r, "canUpdateCost"), Txt(r, "hasReservations")));
        Assert.Equal(
            ["Change", "Change lines", "Post consumption", "Post time", "Post output", "Reserve material", "Close", "Settle variances"],
            OfferedLabels(h.Kernel, Entity, r));
    }

    [Fact]
    public async Task PW22_orders_in_every_state_offer_what_their_status_allows()
    {
        // [SCENARIO] PW22. "Released, no postings" is a planned order whose reservations were released, so the postings
        // offered are consumption, time and output and no Release reservation (erratum PW-E3). "Released with postings" is a KIT order (actual cost) in
        // equivalent units with a reservation held and its cost pending (the production costing worker stopped).
        var h = NewHarness();
        var draft = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        var bare = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(bare, Nov(2)));
        foreach (var line in new[] { 1, 2, 3 })
        {
            // A release reserves (PW24); with reservations held the order also offers Release reservation (erratum PW-E3).
            h.Run(new ReleaseProductionReservation(Id(), bare, line));
        }

        var busy = OrderNo(h.Run(CreateOrder(K, 10m, Nov(2), ProductionSharing.EquivalentUnits)));
        h.Run(Release(busy, Nov(2)));
        var closed = GMo1(h).Order;
        h.Run(CloseOrder(closed, Nov(6)));
        var cancelled = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(new CancelProductionOrder(Id(), cancelled));
        h.StopProduction();
        h.Run(Consume(busy, Nov(7), Comp(1, 10m)));

        async Task<string[]> Offered(string order) => OfferedLabels(h.Kernel, Entity, await RecordAsync(h.Kernel, Entity, order, Dec(1)));

        Assert.Equal(["Change", "Change lines", "Release", "Cancel order"], await Offered(draft));
        Assert.Equal(["Change", "Change lines", "Cancel order", "Post consumption", "Post time", "Post output", "Reserve material", "Close"], await Offered(bare));
        Assert.Equal(
            ["Change", "Change lines", "Post consumption", "Post time", "Report progress", "Post output", "Reserve material", "Release reservation", "Close", "Update cost"],
            await Offered(busy));
        // The close settles the variances at once (PW82), so a closed order has none unsettled and offers no Settle
        // variances (orchestrator ruling, erratum PW-E14); PW21 covers Settle variances on a released order.
        Assert.Equal(["Reopen"], await Offered(closed));
        Assert.Empty(await Offered(cancelled));

        var busyRecord = await RecordAsync(h.Kernel, Entity, busy, Dec(1));
        Assert.Equal(("true", "true", "true"), (Txt(busyRecord, "hasReservations"), Txt(busyRecord, "canUpdateCost"), Txt(busyRecord, "canReportProgress")));
        Assert.True(Bool(busyRecord, "costPending"));
    }

    [Fact]
    public async Task PW22_a_cancelled_order_with_a_cost_stream_offers_no_Update_cost()
    {
        // [SCENARIO] "canUpdateCost: costPending and the order is not cancelled"; "No action is offered on a cancelled order".
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.StopProduction();
        h.Run(new CancelProductionOrder(Id(), order));

        var r = await RecordAsync(h.Kernel, Entity, order, Dec(1));

        Assert.Equal(("cancelled", "false"), (Txt(r, "status"), Txt(r, "canUpdateCost")));
        Assert.Empty(OfferedLabels(h.Kernel, Entity, r));
    }

    // ==== PW24: Release ==================================================================================================

    [Fact]
    public async Task PW24_release_of_MO_4_simulates_the_released_event_and_three_reservations_then_executes()
    {
        // [SCENARIO] PW24 (today 25 Nov)
        var g = OrderListTests.BuildGList();
        var h = g.H;
        var record = await RecordAsync(h.Kernel, Entity, "MO-4", Nov(25));
        var release = ActionOf(h.Kernel, Entity, "production.release-order");
        var body = Prefill(release, "MO-4", record, Nov(25));
        Assert.Equal("""{"orderNo":"MO-4","postingDate":"2026-11-25"}""", body.ToJsonString());

        var command = CommandFrom(h.Kernel, "production.release-order", body);
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Single(Emitted<ProductionOrderReleased>(simulated));
        Assert.Equal(
            [(1, B, 40m, 0m), (2, Sw, 160m, 0m), (3, R, 5m, 0m)],
            Emitted<ProductionMaterialReserved>(simulated).Select(e => (e.ComponentLineNo, e.ItemNo, e.Quantity, e.Shortage)));

        h.Run(command);
        var after = await RecordAsync(h.Kernel, Entity, "MO-4", Nov(25));
        Assert.Equal("released", Txt(after, "status"));
        Assert.Equal([(40m, 0m), (160m, 0m), (5m, 0m)], Arr(after, "components").Select(c => (Num(c, "reserved"), Num(c, "shortage"))));
        Assert.Equal(["Change", "Change lines", "Cancel order", "Post consumption", "Post time", "Post output", "Reserve material", "Release reservation", "Close"], OfferedLabels(h.Kernel, Entity, after));
    }

    // ==== PW26–PW28: the posting forms' lines ==============================================================================

    [Fact]
    public async Task PW26_post_consumption_prefills_one_line_per_open_component_without_item_or_lot_and_posts_MF57()
    {
        // [SCENARIO] PW26 (today 3 Nov; the person sets BOARD to 42 and RESIN's lot to L-R1)
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var record = await RecordAsync(h.Kernel, Entity, order, Nov(3));

        Assert.Equal([(1, 40m, Plant, (string?)null), (2, 160m, Plant, null), (3, 5m, Plant, null)], ConsumptionLines(record));
        Assert.All(Arr(record, "consumptionLines"), l => Assert.Null(l["itemNo"]));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.post-consumption"), order, record, Nov(3));
        body["lines"]![0]!["quantity"] = 42;
        body["lines"]![2]!["lot"] = "L-R1";
        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.post-consumption", body));

        Assert.Equal(
            Sorted([L(Wip, 237.83m), L(InventoryAccount, -168.00m, B, Plant), L(InventoryAccount, -16.00m, Sw, Plant), L(InventoryAccount, -42.50m, R, Plant), L(OverheadAbsorption, -11.33m)]),
            NetOf(result));
        var after = await RecordAsync(h.Kernel, Entity, order, Nov(3));
        Assert.Equal([(42m, 0m), (160m, 0m), (5m, 0m)], Arr(after, "components").Select(c => (Num(c, "consumedQuantity"), Num(c, "reserved"))));
        Assert.Equal(PostingNo(result), Col(await RowsAsync(h.Kernel, "production.posting-list", Nov(3), Request(Filters(("orderNo", order)))), "no")[0]);
        Assert.Empty(Arr(after, "consumptionLines"));
    }

    [Fact]
    public async Task PW26_a_line_reserving_exactly_one_lot_prefills_that_lot_and_a_line_with_open_0_is_left_out()
    {
        // [SCENARIO] "consumptionLines": lot = the lot of its reservation when it names exactly one lot; lines whose open
        // quantity is 0 are left out; in line order.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(new ReleaseProductionReservation(Id(), order, 3));
        h.Run(new ReserveProductionMaterial(Id(), order, 3, 5m, Lot: "L-R2"));
        h.Run(Consume(order, Nov(3), Comp(1, 40m)));

        var record = await RecordAsync(h.Kernel, Entity, order, Nov(3));

        Assert.Equal([(2, 160m, Plant, (string?)null), (3, 5m, Plant, "L-R2")], ConsumptionLines(record));
    }

    [Fact]
    public async Task PW27_post_time_prefills_the_remaining_expected_hours_of_internal_operations()
    {
        // [SCENARIO] PW27 (today 4 Nov): lines 10 CNC 3.0 h and 20 ASSY 5.0 h; typed 3.5 and 5.5 → MF61; the operations show it.
        var h = NewHarness();
        var docs = GMo1(h, output: false);
        var fresh = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(fresh, Nov(2)));
        var record = await RecordAsync(h.Kernel, Entity, fresh, Nov(4));
        Assert.Equal([(10, 3.0m), (20, 5.0m)], Arr(record, "timeLines").Select(l => (Int(l, "operationNo"), Num(l, "hours"))));
        Assert.Empty(Arr(await RecordAsync(h.Kernel, Entity, docs.Order, Nov(4)), "timeLines"));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.post-time"), fresh, record, Nov(4));
        body["lines"]![0]!["hours"] = 3.5m;
        body["lines"]![1]!["hours"] = 5.5m;
        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.post-time", body));

        Assert.Equal(Sorted([L(Wip, 526.00m), L(AppliedLabour, -281.00m), L(AppliedMachine, -175.00m), L(OverheadAbsorption, -70.00m)]), NetOf(result));
        Assert.Equal([3.5m, 5.5m], Arr(await RecordAsync(h.Kernel, Entity, fresh, Nov(4)), "operations").Select(o => Num(o, "actualHours")));
    }

    [Fact]
    public async Task PW27_a_subcontracted_operation_is_never_in_timeLines()
    {
        // [SCENARIO] "timeLines: … Subcontracted operations are left out." TABLE-P's routing has the subcontracted painting.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(2))));
        h.Run(Release(order, Nov(2)));

        var record = await RecordAsync(h.Kernel, Entity, order, Nov(2));

        var operations = Arr(record, "operations");
        var subcontracted = operations.Where(o => NumOpt(o, "subcontractPrice") is not null).Select(o => Int(o, "operationNo")).ToArray();
        Assert.NotEmpty(subcontracted);
        var timeLines = record["timeLines"]!.AsArray().Select(l => l!["operationNo"]!.GetValue<int>()).ToArray();
        Assert.DoesNotContain(timeLines, subcontracted.Contains);
    }

    [Fact]
    public async Task PW28_post_output_prefills_the_remaining_planned_quantity_with_lot_empty_and_a_second_output_is_refused_over_output()
    {
        // [SCENARIO] PW28 (today 5 Nov): line 1 TABLE 10, lot empty; typed T-1 → MF63. Then 1 more: production.over-output on
        // lines[0].quantity with args planned 10, output 10, requested 1, allowed 10, next step production.change-order.
        var h = NewHarness();
        var docs = GMo1(h, output: false);
        var record = await RecordAsync(h.Kernel, Entity, docs.Order, Nov(5));
        Assert.Equal([(1, 10m, (string?)null)], Arr(record, "outputLines").Select(l => (Int(l, "outputLineNo"), Num(l, "quantity"), l["lot"]?.GetValue<string>())));
        Assert.All(Arr(record, "outputLines"), l => Assert.True(l["serials"] is null or JsonArray { Count: 0 } && l["lotExpiry"] is null, "lot, serials and lotExpiry are typed by the person"));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.post-output"), docs.Order, record, Nov(5));
        body["lines"]![0]!["lot"] = "T-1";
        var result = h.RunSimulated(CommandFrom(h.Kernel, "production.post-output", body));
        Assert.Equal(Sorted([L(FinishedGoods, 674.70m, T, Plant), L(Wip, -674.70m)]), NetOf(result));

        var again = h.Refuse(new PostProductionOutput(Id(), docs.Order, Nov(5), [new ProductionOutputLine(1m, OutputLineNo: 1, Lot: "T-1")]));
        var error = Error(again, "production.over-output", "lines[0].quantity");
        Assert.Equal(("10", "10", "1", "10"), (Arg(error, "planned"), Arg(error, "output"), Arg(error, "requested"), Arg(error, "allowed")));
        Assert.Equal("production.change-order", error.Suggestion?.Command);
        Assert.Empty(Arr(await RecordAsync(h.Kernel, Entity, docs.Order, Nov(5)), "outputLines"));
    }

    // ==== PW29, PW30, PW30a: Change and Change lines =======================================================================

    [Fact]
    public async Task PW29_Change_leaves_quantity_and_the_lines_out_so_a_new_quantity_rescales_and_a_quantity_below_output_is_refused()
    {
        // [SCENARIO] PW29 (MO-1 released, 4 output, today 6 Nov): Change prefills orderNo, postingDate and the dates only; the
        // command has no components and operations; quantity 12 rescales BOARD 48, SCREW 192, RESIN 6, CNC 3.4 h, ASSY 6.0 h;
        // quantity 3 is refused production.quantity-below-output on quantity (args output 4).
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Output(order, Nov(5), 4m, lot: "T-1"));
        var record = await RecordAsync(h.Kernel, Entity, order, Nov(6));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.change-order", "Change"), order, record, Nov(6));
        Assert.Equal("""{"orderNo":"MO-1","postingDate":"2026-11-06","startDate":"2026-11-02"}""", body.ToJsonString());
        body["quantity"] = 12;
        h.RunSimulated(CommandFrom(h.Kernel, "production.change-order", body));

        var after = await RecordAsync(h.Kernel, Entity, order, Nov(6));
        Assert.Equal([48m, 192m, 6m], Arr(after, "components").Select(c => Num(c, "expectedQuantity")));
        Assert.Equal([3.4m, 6.0m], Arr(after, "operations").Select(o => Num(o, "expectedHours")));

        body["quantity"] = 3;
        var refused = h.Refuse(CommandFrom(h.Kernel, "production.change-order", body));
        Assert.Equal("4", Arg(Error(refused, "production.quantity-below-output", "quantity"), "output"));
    }

    [Fact]
    public async Task PW30_PW30a_Change_lines_copies_components_and_operations_by_name_and_a_later_Change_of_the_due_date_keeps_them()
    {
        // [SCENARIO] PW30: version 2 with SCREW 150; PW30a: Change with due date 30 Nov only holds orderNo, postingDate and
        // dueDate (startDate prefilled too: the spec's "only" is the person's edit; erratum PW-E4) and keeps SCREW 150.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        var record = await RecordAsync(h.Kernel, Entity, order, Nov(6));

        var lines = Prefill(ActionOf(h.Kernel, Entity, "production.change-order", "Change lines"), order, record, Nov(6));
        Assert.Equal(
            """[{"lineNo":1,"itemNo":"BOARD","expectedQuantity":40,"locationCode":"PLANT"},{"lineNo":2,"itemNo":"SCREW","expectedQuantity":160,"locationCode":"PLANT"},{"lineNo":3,"itemNo":"RESIN","expectedQuantity":5,"locationCode":"PLANT"}]""",
            CommandLines(lines["components"], "lineNo", "itemNo", "expectedQuantity", "locationCode"));
        Assert.Equal(
            """[{"operationNo":10,"workCenterCode":"CNC","expectedHours":3.0,"crewSize":1},{"operationNo":20,"workCenterCode":"ASSY","expectedHours":5.0,"crewSize":1}]""",
            CommandLines(lines["operations"], "operationNo", "workCenterCode", "expectedHours", "crewSize"));
        lines["components"]![1]!["expectedQuantity"] = 150;
        h.RunSimulated(CommandFrom(h.Kernel, "production.change-order", lines));
        var v2 = await RecordAsync(h.Kernel, Entity, order, Nov(6));
        Assert.Equal([40m, 150m, 5m], Arr(v2, "components").Select(c => Num(c, "expectedQuantity")));

        var change = Prefill(ActionOf(h.Kernel, Entity, "production.change-order", "Change"), order, v2, Nov(7));
        change["dueDate"] = "2026-11-30";
        var command = (ChangeProductionOrder)CommandFrom(h.Kernel, "production.change-order", change);
        Assert.Null(command.Components);
        Assert.Null(command.Operations);
        Assert.Null(command.Quantity);
        h.RunSimulated(command);

        var v3 = await RecordAsync(h.Kernel, Entity, order, Nov(7));
        Assert.Equal("2026-11-30", Opt(v3, "dueDate"));
        Assert.Equal(Canonical(v2["components"]), Canonical(v3["components"]));
        Assert.Equal(Canonical(v2["operations"]), Canonical(v3["operations"]));
    }

    /// <summary>The members of the record's lines a command line takes (the rest are the record's own), canonical.</summary>
    private static string CommandLines(JsonNode? lines, params string[] members) =>
        new JsonArray([.. lines!.AsArray().Select(l => (JsonNode)new JsonObject(members.Where(m => l![m] is not null).Select(m => KeyValuePair.Create(m, (JsonNode?)l![m]!.DeepClone()))))]).ToJsonString();

    private static string Canonical(JsonNode? node) => node?.ToJsonString() ?? "null";

    private static (int Line, decimal Quantity, string? Location, string? Lot)[] ConsumptionLines(JsonObject record) =>
        [.. Arr(record, "consumptionLines").Select(l => (Int(l, "componentLineNo"), Num(l, "quantity"), l["locationCode"]?.GetValue<string>(), l["lot"]?.GetValue<string>()))];

    // ==== PW31, PW33, PW34: refusals and cancel ============================================================================

    [Fact]
    public async Task PW31_a_consumption_on_a_draft_order_from_the_palette_is_refused_and_the_record_never_offers_it()
    {
        // [SCENARIO] PW31
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));

        var error = Error(h.Refuse(Consume(order, Nov(3), Comp(1, 1m))), "production.order-not-released");

        Assert.Equal(("orderNo", "production.release-order"), (error.Field, error.Suggestion?.Command));
        Assert.DoesNotContain("Post consumption", OfferedLabels(h.Kernel, Entity, await RecordAsync(h.Kernel, Entity, order, Nov(3))));
    }

    [Fact]
    public async Task PW33_PW34_cancel_is_offered_only_before_any_posting_and_a_cancelled_order_offers_nothing_and_lists_as_cancelled()
    {
        // [SCENARIO] PW33: with MP-1 the palette's cancel is refused production.order-has-postings, next step close.
        // PW34: without postings, cancel with a reason; cancelled, nothing offered, listed under ?status=cancelled.
        var h = NewHarness();
        var posted = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(posted, Nov(2)));
        h.Run(Consume(posted, Nov(3), Comp(1, 1m)));
        Assert.DoesNotContain("Cancel order", OfferedLabels(h.Kernel, Entity, await RecordAsync(h.Kernel, Entity, posted, Nov(3))));
        var refused = Error(h.Refuse(new CancelProductionOrder(Id(), posted)), "production.order-has-postings");
        Assert.Equal("production.close-order", refused.Suggestion?.Command);

        var bare = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(bare, Nov(2)));
        var record = await RecordAsync(h.Kernel, Entity, bare, Nov(3));
        var cancel = CommandFrom(h.Kernel, "production.cancel-order", Prefill(ActionOf(h.Kernel, Entity, "production.cancel-order"), bare, record, Nov(3)));
        Assert.Contains(h.Refuse(cancel, NoReason).Errors, e => e.Code == "kernel.reason-required");
        h.RunSimulated(cancel);

        var after = await RecordAsync(h.Kernel, Entity, bare, Nov(3));
        Assert.Equal("cancelled", Txt(after, "status"));
        Assert.Empty(OfferedLabels(h.Kernel, Entity, after));
        Assert.Contains(bare, Col(await RowsAsync(h.Kernel, "production.order-list", Nov(3), Request(Filters(("status", "cancelled")))), "orderNo"));
    }

    // ==== PW35: close and reopen ============================================================================================

    [Fact]
    public async Task PW35_closing_MO_2_offers_only_Reopen_and_its_unit_costs_follow_the_close_and_the_reopen()
    {
        // [SCENARIO] PW35 (G-K before MP-6, MF103/MF104): closed → Reopen only; Unit costs MP-5 actual 50.00; reopened →
        // released and MP-5 back to 20.00.
        var h = NewHarness();
        var k = GK(h, secondOutput: false);
        var record = await RecordAsync(h.Kernel, Entity, k.Order, Nov(6));
        h.RunSimulated(CommandFrom(h.Kernel, "production.close-order", Prefill(ActionOf(h.Kernel, Entity, "production.close-order"), k.Order, record, Nov(6))));

        var closed = await RecordAsync(h.Kernel, Entity, k.Order, Nov(6));
        Assert.Equal(["Reopen"], OfferedLabels(h.Kernel, Entity, closed));
        var unit = Assert.Single(await RowsAsync(h.Kernel, "production.unit-costs", Nov(6), Request(Filters(("orderNo", k.Order)))));
        Assert.Equal((k.Output4, 50.00m), (Txt(unit, "documentNo"), Num(unit, "attributed")));

        h.RunSimulated(CommandFrom(h.Kernel, "production.reopen-order", Prefill(ActionOf(h.Kernel, Entity, "production.reopen-order"), k.Order, closed, Nov(7))));
        Assert.Equal("released", Txt(await RecordAsync(h.Kernel, Entity, k.Order, Nov(7)), "status"));
        Assert.Equal(20.00m, Num(Assert.Single(await RowsAsync(h.Kernel, "production.unit-costs", Nov(7), Request(Filters(("orderNo", k.Order))))), "attributed"));
    }

    // ==== PW37: Update cost ================================================================================================

    [Fact]
    public async Task PW37_Update_cost_prefills_the_workers_next_batch_and_cost_pending_follows_the_read()
    {
        // [SCENARIO] PW37: MO-1 posted with the production costing worker stopped; the form has orderNo and fromVersion (no
        // sources); the preview is the batch's CA entry; after execute costPending follows the read, and is No once nothing
        // is left (after the worker runs the rest).
        var h = NewHarness();
        h.StopProduction();
        var docs = GMo1(h);
        var record = await RecordAsync(h.Kernel, Entity, docs.Order, Nov(6));
        Assert.True(Bool(record, "costPending"));
        Assert.Equal("true", Txt(record, "canUpdateCost"));
        Assert.Null(Opt(record, "nextSources"));
        Assert.NotNull(NumOpt(record, "nextFromVersion"));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.adjust-cost"), docs.Order, record, Nov(6));
        Assert.Equal(["orderNo", "fromVersion"], body.Select(p => p.Key));
        var batch = (AdjustProductionCost)CommandFrom(h.Kernel, "production.adjust-cost", body);
        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(batch));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        h.Run(batch);

        h.StartProduction();
        var caught = await RecordAsync(h.Kernel, Entity, docs.Order, Nov(6));
        Assert.False(Bool(caught, "costPending"));
        Assert.Equal("false", Txt(caught, "canUpdateCost"));
        Assert.Null(NumOpt(caught, "nextFromVersion"));
    }

    // ==== PW38: Report progress =============================================================================================

    [Fact]
    public async Task PW38_Report_progress_prefills_1_before_any_report_then_the_reported_progress()
    {
        // [SCENARIO] PW38: KIT equivalent units, released with postings: progressPrefill 1; after 0.25 the record shows
        // 0.250000 and the next prefill is 0.25.
        var h = NewHarness();
        var k = GK(h, secondOutput: false, sharing: ProductionSharing.EquivalentUnits);
        var record = await RecordAsync(h.Kernel, Entity, k.Order, Nov(6));
        Assert.Equal(1m, NumOpt(record, "progressPrefill"));
        Assert.Null(NumOpt(record, "progress"));

        var body = Prefill(ActionOf(h.Kernel, Entity, "production.report-progress"), k.Order, record, Nov(6));
        Assert.Equal(1m, body["progress"]!.GetValue<decimal>());
        body["progress"] = 0.25m;
        h.RunSimulated(CommandFrom(h.Kernel, "production.report-progress", body));

        var after = await RecordAsync(h.Kernel, Entity, k.Order, Nov(6));
        Assert.Equal((0.250000m, 0.25m), (NumOpt(after, "progress"), NumOpt(after, "progressPrefill")));
        Assert.Null(NumOpt(await RecordAsync(h.Kernel, Entity, GMo1(h).Order, Nov(6)), "progressPrefill"));
    }

    // ==== invariants ========================================================================================================

    [Fact]
    public async Task Invariant_the_unit_costs_actual_sum_to_the_attributed_by_element_and_a_closed_order_to_charged()
    {
        // [SCENARIO] Invariants: Σ actual of an order's unit cost rows = Σ costByElement.attributed; for a closed order caught
        // up, = charged (PW78, MF93). G-K closed after MP-5.
        var h = NewHarness();
        var k = GK(h);
        async Task Check(bool closed)
        {
            var r = await RecordAsync(h.Kernel, Entity, k.Order, Nov(8));
            var units = await RowsAsync(h.Kernel, "production.unit-costs", Nov(8), Request(Filters(("orderNo", k.Order))));
            var attributed = Arr(r, "costByElement").Sum(e => Num(e, "attributed"));
            Assert.Equal(attributed, units.Sum(u => Num(u, "attributed")));
            if (closed)
            {
                Assert.Equal(Num(r, "charged"), units.Sum(u => Num(u, "attributed")));
            }

            AssertWipIdentity(r);
        }

        await Check(closed: false);
        h.Run(CloseOrder(k.Order, Nov(7)));
        await Check(closed: true);
    }

    [Fact]
    public async Task Record_of_another_company_or_a_missing_number_is_null()
    {
        // [SCENARIO] PW5 ("production-order/MO-99 (none)": the record read answers nothing, so the web says "This record does not exist").
        var h = NewHarness();
        GMo1(h);

        Assert.Null(await RecordOrNullAsync(h.Kernel, Entity, "MO-99", Nov(6)));
        Assert.Null(await RecordOrNullAsync(h.Kernel, "production-posting", "MP-99", Nov(6)));
    }
}
