using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §2 "BOMs, routings and the production graph (M1)": MF10–MF16, and the cycle detection the
/// M1 row promises ("the production graph (per-item rows; cycles detected, not refused)", decision 24, 36): average items
/// may form a cycle, FIFO and specific items are refused (<c>bom.cycle-method</c>), standard items cut every loop. The
/// "version used on a date" (MF11, MF14) is observed through the roll-up, because production orders are M2; MF14's order
/// is deferred to M2.
/// </summary>
public sealed class BomRoutingTests
{
    private static InMemoryKernel WithoutBoms(params Command[] more) => BooksKernel([.. Setups(), .. WorkCenters(), .. OverheadRules(), .. more]);

    private static BomState? BomOf(InMemoryKernel kernel, string item) => kernel.State<BomState>(ManufacturingStreams.Bom(Company, item));

    private static RoutingState? RoutingOf(InMemoryKernel kernel, string item) => kernel.State<RoutingState>(ManufacturingStreams.Routing(Company, item));

    private static ProductionGraphItemRow? Graph(InMemoryKernel kernel, string item) => kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, item));

    private static Command[] Versions(string version, DateOnly effective, decimal board = 4.00m) =>
        [CostVersion(version, effective), Set(version, B, board), Set(version, Sw, 0.10m), Set(version, R, 7.60m)];

    // --- MF10 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF10_a_BOM_version_is_saved_as_a_draft_then_certified_where_used_lists_it_and_the_graph_gains_its_edges()
    {
        var kernel = WithoutBoms();

        var saved = RunSimulated(kernel, Bom(T, V1Code, Oct(1), Line(B, 4m), Line(Sw, 16m), Line(R, 0.5m)));
        var savedEvent = Assert.Single(Emitted<BomVersionSaved>(saved));
        Assert.Equal((T, V1Code, Oct(1), BomKind.Standard), (savedEvent.ItemNo, savedEvent.VersionCode, savedEvent.ValidFrom, savedEvent.Kind));
        var draft = Assert.Single(BomOf(kernel, T)!.Versions);
        Assert.Equal(VersionStatus.Draft, draft.Status);
        Assert.Equal(new[] { Line(B, 4m), Line(Sw, 16m), Line(R, 0.5m) }, draft.Lines);

        // A draft is not used: no where-used entry, no graph edge.
        Assert.Empty(await All<BomWhereUsedRow>(kernel, ManufacturingReadNames.BomWhereUsed, Filter(("componentItemNo", B))));
        Assert.True(Graph(kernel, T) is null || Graph(kernel, T)!.MadeFrom.Count == 0, "A draft BOM adds no graph edge.");

        var certified = RunSimulated(kernel, Certify(T, V1Code));
        Assert.Equal(TestContexts.Default.Actor.Id, Assert.Single(Emitted<BomVersionCertified>(certified)).CertifiedBy);
        var version = Assert.Single(BomOf(kernel, T)!.Versions);
        Assert.Equal((VersionStatus.Certified, TestContexts.Default.Actor.Id), (version.Status, version.CertifiedBy));

        var used = Assert.Single(await All<BomWhereUsedRow>(kernel, ManufacturingReadNames.BomWhereUsed, Filter(("componentItemNo", B))));
        Assert.Equal((B, T, V1Code, 4m), (used.ComponentItemNo, used.ItemNo, used.VersionCode, used.QuantityPer));
        Assert.Empty(await All<BomWhereUsedRow>(kernel, ManufacturingReadNames.BomWhereUsed, Filter(("componentItemNo", Nut))));

        var table = Graph(kernel, T);
        Assert.NotNull(table);
        Assert.Equal(new[] { B, R, Sw }, table.MadeFrom);
        Assert.Empty(table.UsedIn);
        Assert.Null(table.Cycle);
        foreach (var component in new[] { B, Sw, R })
        {
            var row = Graph(kernel, component);
            Assert.NotNull(row);
            Assert.Equal(new[] { T }, row.UsedIn);
            Assert.Null(row.Cycle);
        }
    }

    [Fact]
    public void MF10_certify_refuses_an_unknown_version_and_a_blocked_component()
    {
        var kernel = WithoutBoms();
        Error(Refuse(kernel, Certify(T, "NOPE")), "bom.not-found");

        Run(kernel, Bom(T, V1Code, Oct(1), Line(B, 4m), Line(Sw, 16m)));
        Run(kernel, new UpdateItem(Id(), Sw, Blocked: true));
        Error(Refuse(kernel, Certify(T, V1Code)), "item.blocked", "lines[1].componentItemNo");
        Assert.Equal(VersionStatus.Draft, Assert.Single(BomOf(kernel, T)!.Versions).Status);
    }

    // --- MF11 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF11_a_certified_version_is_immutable_and_the_version_used_on_a_date_is_the_latest_certified_on_or_before_it()
    {
        var kernel = MasterKernel([.. Versions("C-30N", Nov(30)), .. Versions("C-1D", Dec(1))]);

        Error(Refuse(kernel, Bom(T, V1Code, Oct(1), Line(B, 5m), Line(Sw, 16m), Line(R, 0.5m))), "bom.version-certified", "versionCode");

        Run(kernel, Bom(T, "V2", Dec(1), Line(B, 5m), Line(Sw, 16m), Line(R, 0.5m)));
        RunSimulated(kernel, Certify(T, "V2"));
        Assert.Equal(new[] { (V1Code, VersionStatus.Certified), ("V2", VersionStatus.Certified) }, BomOf(kernel, T)!.Versions.Select(v => (v.VersionCode, v.Status)));

        // On 30 Nov the version used is V1 (B 4: 16.00 + 1.60 + 3.80), on 1 Dec V2 (B 5: 20.00 + 1.60 + 3.80).
        Run(kernel, RollUp("C-30N", T));
        Run(kernel, RollUp("C-1D", T));
        Assert.Equal(21.400000m, Entry(kernel, T, "C-30N").Elements.Material);
        Assert.Equal(4m, Entry(kernel, T, "C-30N").Sheet!.Components.Single(c => c.ItemNo == B).QuantityPer);
        Assert.Equal(25.400000m, Entry(kernel, T, "C-1D").Elements.Material);
        Assert.Equal(5m, Entry(kernel, T, "C-1D").Sheet!.Components.Single(c => c.ItemNo == B).QuantityPer);
    }

    [Fact]
    public void MF11_a_draft_may_be_replaced_until_it_is_certified()
    {
        var kernel = MasterKernel();

        Run(kernel, Bom(T, "V2", Dec(1), Line(B, 5m)));
        Run(kernel, Bom(T, "V2", Dec(1), Line(B, 6m), Line(Sw, 16m)));

        var v2 = Assert.Single(BomOf(kernel, T)!.Versions, v => v.VersionCode == "V2");
        Assert.Equal((VersionStatus.Draft, 2), (v2.Status, v2.Lines.Count));
        Assert.Equal(6m, v2.Lines[0].QuantityPer);
    }

    // --- MF12 -------------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string> Mf12Cases() => new()
    {
        { "quantity-0", "bom.quantity-invalid", "lines[0].quantityPer" },
        { "quantity-7-decimals", "bom.quantity-invalid", "lines[0].quantityPer" },
        { "scrap-101", "bom.scrap-invalid", "lines[0].scrapPercent" },
        { "unknown-component", "item.not-found", "lines[0].componentItemNo" },
        { "primary-output", "bom.primary-output", "outputs[0].itemNo" },
        { "returned-component", "bom.returned-component-invalid", "outputs[1].returnsComponent" },
    };

    private static SaveBomVersion Mf12Command(string variant) => variant switch
    {
        "quantity-0" => Bom(T, "V9", Dec(1), Line(B, 0m)),
        "quantity-7-decimals" => Bom(T, "V9", Dec(1), Line(B, 1.0000001m)),
        "scrap-101" => Bom(T, "V9", Dec(1), Line(B, 4m, scrap: 101m)),
        "unknown-component" => Bom(T, "V9", Dec(1), Line("NO-SUCH-ITEM", 4m)),
        "primary-output" => new SaveBomVersion(Id(), K, "CP1", Dec(1), [Line(Sw, 10m)], BomKind.CoProduct, [new BomOutput(T, 1m), new BomOutput(K, 1m)]),
        "returned-component" => new SaveBomVersion(Id(), K, "CP1", Dec(1), [Line(Sw, 10m)], BomKind.CoProduct, [new BomOutput(K, 1m), new BomOutput(Steel, 0.1m, BomOutputRole.Returned, ReturnsComponent: Nut)]),
        _ => throw new ArgumentOutOfRangeException(nameof(variant), variant, null),
    };

    [Theory]
    [MemberData(nameof(Mf12Cases))]
    public void MF12_invalid_BOM_versions_are_refused_with_the_field(string variant, string code, string field)
    {
        var kernel = MasterKernel();

        Error(Refuse(kernel, Mf12Command(variant)), code, field);
    }

    [Fact]
    public void MF12_a_valid_co_product_BOM_with_a_returned_output_of_one_of_its_inputs_is_saved()
    {
        var kernel = MasterKernel();

        Run(kernel, new SaveBomVersion(Id(), K, "CP1", Dec(1), [Line(Sw, 10m), Line(Steel, 1m)], BomKind.CoProduct,
            [new BomOutput(K, 1m), new BomOutput(Steel, 0.1m, BomOutputRole.Returned, ReturnsComponent: Steel)]));

        var version = Assert.Single(BomOf(kernel, K)!.Versions, v => v.VersionCode == "CP1");
        Assert.Equal((BomKind.CoProduct, VersionStatus.Draft, 2), (version.Kind, version.Status, version.Outputs.Count));
    }

    // --- MF13 and the cycles of the production graph -----------------------------------------------------------------------

    [Fact]
    public void MF13_a_BOM_of_a_standard_item_made_from_another_standard_item_that_contains_it_forms_no_cycle()
    {
        var kernel = MasterKernel();

        Run(kernel, Bom(B, V1Code, Oct(1), Line(T, 1m)));
        RunSimulated(kernel, Certify(B, V1Code));

        var board = Graph(kernel, B)!;
        var table = Graph(kernel, T)!;
        Assert.Equal(new[] { T }, board.MadeFrom);
        Assert.Contains(T, board.UsedIn);
        Assert.Contains(B, table.MadeFrom);
        Assert.Contains(B, table.UsedIn);
        Assert.Null(board.Cycle);
        Assert.Null(table.Cycle);
    }

    private const string Aa = "AA";
    private const string Bb = "BB";
    private const string Cc = "CC";

    private static InMemoryKernel WithAverageItems(params Command[] more) => MasterKernel(
    [
        Item(Aa, "Solvent", "L", Goods, CostingMethod.Average),
        Item(Bb, "Spent solvent", "L", Goods, CostingMethod.Average),
        Item(Cc, "Blend", "L", Goods, CostingMethod.Average),
        .. more,
    ]);

    [Fact]
    public void Cycle_of_average_items_is_detected_not_refused_keyed_by_its_lowest_item_and_dated_by_the_edge_that_closed_it()
    {
        var kernel = WithAverageItems(Bom(Bb, V1Code, Oct(1), Line(Aa, 1m)), Certify(Bb, V1Code));
        Assert.Null(Graph(kernel, Aa)!.Cycle);

        Run(kernel, Bom(Aa, V1Code, Nov(15), Line(Bb, 0.5m)));
        RunSimulated(kernel, Certify(Aa, V1Code));

        var expected = new ProductionCycle(Aa, [Aa, Bb], Nov(15));
        Assert.Equal(Json(expected), Json(Graph(kernel, Aa)!.Cycle));
        Assert.Equal(Json(expected), Json(Graph(kernel, Bb)!.Cycle));
        Assert.Null(Graph(kernel, Cc)?.Cycle);
    }

    [Fact]
    public void Cycle_an_item_made_from_itself_is_a_cycle_of_one()
    {
        var kernel = WithAverageItems(Bom(Aa, V1Code, Oct(1), Line(Aa, 0.1m), Line(Sw, 1m)));

        Run(kernel, Certify(Aa, V1Code));

        Assert.Equal(Json(new ProductionCycle(Aa, [Aa], Oct(1))), Json(Graph(kernel, Aa)!.Cycle));
        Assert.Null(Graph(kernel, Sw)!.Cycle);
    }

    [Fact]
    public void Cycle_a_standard_item_cuts_the_loop_through_it()
    {
        // AA ← BOARD ← AA: BOARD is standard, so its value is a constant and no cycle forms (decision 40).
        var kernel = WithAverageItems(Bom(Aa, V1Code, Oct(1), Line(B, 1m)), Certify(Aa, V1Code), Bom(B, V1Code, Oct(1), Line(Aa, 2m)));

        Run(kernel, Certify(B, V1Code));

        Assert.Null(Graph(kernel, Aa)!.Cycle);
        Assert.Null(Graph(kernel, B)!.Cycle);
    }

    [Fact]
    public void Cycle_a_FIFO_item_is_refused_bom_cycle_method_with_the_item_and_the_path()
    {
        // KIT (FIFO) is made from SCREW; a BOM of SCREW from KIT would put KIT into a cycle.
        var kernel = MasterKernel(Bom(Sw, V1Code, Oct(1), Line(K, 0.1m)));

        var error = Error(Refuse(kernel, Certify(Sw, V1Code)), "bom.cycle-method", "lines[0].componentItemNo");
        Assert.Equal(K, Arg(error, "item"));
        var path = Arg(error, "path");
        Assert.Contains(K, path, StringComparison.Ordinal);
        Assert.Contains(Sw, path, StringComparison.Ordinal);
        Assert.Null(Graph(kernel, Sw)!.Cycle);
        Assert.DoesNotContain(K, Graph(kernel, Sw)!.MadeFrom);
    }

    [Fact]
    public void Cycle_a_member_cannot_be_changed_to_FIFO_or_specific()
    {
        var kernel = WithAverageItems(Bom(Bb, V1Code, Oct(1), Line(Aa, 1m)), Certify(Bb, V1Code), Bom(Aa, V1Code, Oct(1), Line(Bb, 0.5m)), Certify(Aa, V1Code));

        var error = Error(Refuse(kernel, new UpdateItem(Id(), Bb, CostingMethod: CostingMethod.Fifo)), "item.cycle-method", "costingMethod");
        Assert.Equal(Aa, Arg(error, "cycle"));
        Run(kernel, new UpdateItem(Id(), Cc, CostingMethod: CostingMethod.Fifo));
    }

    // --- MF14 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF14_a_closed_version_is_no_longer_used_and_a_draft_never_is()
    {
        var kernel = MasterKernel([.. Versions("C-2D", Dec(2)), Bom(T, "V2", Dec(1), Line(B, 5m), Line(Sw, 16m), Line(R, 0.5m)), Certify(T, "V2")]);

        var closed = RunSimulated(kernel, new CloseBomVersion(Id(), T, "V2"));
        Assert.Single(Emitted<BomVersionClosed>(closed));
        Assert.Equal(VersionStatus.Closed, Assert.Single(BomOf(kernel, T)!.Versions, v => v.VersionCode == "V2").Status);

        // A draft V3 from 1 Dec is not used either: on 2 Dec the roll-up takes V1 (B 4).
        Run(kernel, Bom(T, "V3", Dec(1), Line(B, 7m), Line(Sw, 16m), Line(R, 0.5m)));
        Run(kernel, RollUp("C-2D", T));
        Assert.Equal(21.400000m, Entry(kernel, T, "C-2D").Elements.Material);
    }

    // --- MF15 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF15_a_routing_version_is_saved_and_certified_and_invalid_operations_are_refused()
    {
        var kernel = WithoutBoms();

        RunSimulated(kernel, TableRouting());
        var certified = RunSimulated(kernel, CertifyRouting(T, V1Code));
        Assert.Single(Emitted<RoutingVersionCertified>(certified));
        var version = Assert.Single(RoutingOf(kernel, T)!.Versions);
        Assert.Equal((VersionStatus.Certified, 10m, 2), (version.Status, version.StandardLotSize, version.Operations.Count));
        Assert.Equal(new RoutingOperation(10, Cnc, "Machining", SetupHours: 1.0m, RunHours: 0.2m), version.Operations[0]);

        Error(Refuse(kernel, Routing(T, "V2", Dec(1), 1m, new RoutingOperation(10, SubPaint, RunHours: 1m))), "routing.hours-not-used", "operations[0]");
        Error(Refuse(kernel, Routing(T, "V2", Dec(1), 1m, new RoutingOperation(10, Cnc, RunHours: 1m, SubcontractPrice: 5m))), "routing.subcontract-price-not-used", "operations[0]");
        Error(Refuse(kernel, Routing(T, "V2", Dec(1), 1m, new RoutingOperation(10, Cnc, RunHours: 1m), new RoutingOperation(10, Assy, RunHours: 1m))), "routing.operation-duplicate", "operations[1].operationNo");
        Error(Refuse(kernel, Routing(T, V1Code, Oct(1), 10m, new RoutingOperation(10, Cnc, RunHours: 1m))), "routing.version-certified", "versionCode");
    }

    [Fact]
    public void MF15_a_subcontract_operation_needs_its_price_only_and_a_routing_is_optional()
    {
        var kernel = WithoutBoms(Bom(K, V1Code, Oct(1), Line(Sw, 10m), Line(R, 0.5m)), Certify(K, V1Code));

        Run(kernel, Routing(Tp, V1Code, Oct(1), 1m, new RoutingOperation(10, SubPaint, "Painting", SubcontractPrice: 12.00m)));
        Run(kernel, CertifyRouting(Tp, V1Code));
        Assert.Equal(12.00m, Assert.Single(Assert.Single(RoutingOf(kernel, Tp)!.Versions).Operations).SubcontractPrice);

        // K has no routing: its roll-up has no operations and no conversion cost.
        Run(kernel, CostVersion("C-K", Nov(1)));
        Run(kernel, Set("C-K", Sw, 0.10m));
        Run(kernel, Set("C-K", R, 7.60m));
        Run(kernel, RollUp("C-K", K));
        var entry = Entry(kernel, K, "C-K");
        Assert.Equal(new CostElements(Material: 4.800000m), entry.Elements);
        Assert.Empty(entry.Sheet!.Operations);
    }

    // --- MF16 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task MF16_the_BOM_and_routing_records_show_the_versions_with_status_valid_from_lines_and_who_certified_them()
    {
        var kernel = MasterKernel(Bom(T, "V2", Dec(1), Line(B, 5m)));

        var bom = await View<BomView>(kernel, ManufacturingReadNames.Bom, T);
        Assert.Equal(T, bom.ItemNo);
        Assert.Equal(
            new[] { (V1Code, VersionStatus.Certified, Oct(1), 3, (string?)TestContexts.Default.Actor.Id), ("V2", VersionStatus.Draft, Dec(1), 1, null) },
            bom.Versions.Select(v => (v.VersionCode, v.Status, v.ValidFrom, v.Lines.Count, v.CertifiedBy)));

        var routing = await View<RoutingView>(kernel, ManufacturingReadNames.Routing, T);
        var v1 = Assert.Single(routing.Versions);
        Assert.Equal((V1Code, VersionStatus.Certified, Oct(1), 10m, 2, (string?)TestContexts.Default.Actor.Id), (v1.VersionCode, v1.Status, v1.ValidFrom, v1.StandardLotSize, v1.Operations.Count, v1.CertifiedBy));
    }
}
