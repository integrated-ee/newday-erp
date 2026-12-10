using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md §3 "Standard cost: method, set and roll-up (M1)": MF25–MF32, with the roll-up rules of
/// "The roll-up of one item" (scrap, crew size, overhead scopes, the active standard as a component's cost, each element
/// rounded once with round6) and the version-active rule. Every expected number is computed here from the spec's formula,
/// independently of the implementation.
/// </summary>
public sealed class StandardCostTests
{
    // --- MF25 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF25_an_item_may_be_standard_and_a_specific_item_needs_tracking()
    {
        var kernel = BooksKernel();

        RunSimulated(kernel, Item("PLANK", "Plank", "PCS", Goods, CostingMethod.Standard));
        Assert.Equal(CostingMethod.Standard, kernel.State<ItemState>(InventoryStreams.Item(Company, "PLANK"))!.CostingMethod);

        Error(Refuse(kernel, Item("GADGET", "Gadget", "PCS", Goods, CostingMethod.Specific)), "item.specific-needs-tracking", "costingMethod");

        Run(kernel, Item("GADGET-S", "Gadget", "PCS", Goods, CostingMethod.Specific, ItemTracking.Serial));
        Run(kernel, Item("GADGET-L", "Gadget", "PCS", Goods, CostingMethod.Specific, ItemTracking.Lot));
        Assert.Equal(CostingMethod.Specific, kernel.State<ItemState>(InventoryStreams.Item(Company, "GADGET-L"))!.CostingMethod);
    }

    // --- MF26 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF26_a_posting_of_a_standard_item_without_an_active_standard_is_refused()
    {
        var kernel = MasterKernel();

        var error = Error(Refuse(kernel, StockIn(Nov(2), Plant, RLine(B, 10m, 4.00m))), "item.standard-cost-missing", "lines[0].itemNo");
        Assert.Equal("standard-cost.activate", error.Suggestion?.Command);

        // A purchase receipt too.
        Run(kernel, Po(V1, Nov(1), Plant, PoLine(B, 10m, 4.00m)));
        Run(kernel, IssuePo("PO-1"));
        Error(Refuse(kernel, Receive("PO-1", Nov(2), RcLine(1, 10m))), "item.standard-cost-missing");
    }

    [Fact]
    public void MF26_a_group_with_a_standard_item_needs_the_PPV_and_revaluation_accounts()
    {
        const string parts = "PARTS";
        var kernel = MasterKernel(
            new CreateProductPostingGroup(Id(), parts, "Parts"),
            new CreateAccount(Id(), "1540", "Varud (osad)", AccountCategory.Asset, DirectPosting: false),
            new SetInventoryPostingSetup(Id(), parts, "1540", Adjustment),
            Item("PLANK", "Plank", "PCS", parts, CostingMethod.Standard),
            CostVersion("C-1", Nov(1)),
            Set("C-1", "PLANK", 2.00m),
            Activate("PLANK", "C-1", Nov(1)));

        var error = Error(Refuse(kernel, StockIn(Nov(2), Plant, RLine("PLANK", 10m, 2.00m))), "inventory.standard-accounts-missing", "lines[0].itemNo");
        Assert.Equal(parts, Arg(error, "productGroup"));
        Assert.Equal("inventory.set-posting-setup", error.Suggestion?.Command);

        Run(kernel, new SetInventoryPostingSetup(Id(), parts, "1540", Adjustment, Ppv, Revaluation));
        Run(kernel, StockIn(Nov(2), Plant, RLine("PLANK", 10m, 2.00m)));
        Assert.Equal((10m, 20.00m), Position(kernel, "PLANK", Plant));
    }

    // --- MF27 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF27_a_cost_version_is_a_record_and_set_entries_are_kept_per_item_also_as_planned_costs_of_items_that_are_not_standard()
    {
        var kernel = MasterKernel();

        RunSimulated(kernel, CostVersion(Std2026, Nov(1), "Standards 2026"));
        var stream = StandardCostStreams.CostVersion(Company, Std2026);
        Assert.Equal(Company.Value.ToString("D") + ":STD-2026", stream.Key);
        Assert.Equal(new CostVersionState(Std2026, "Standards 2026", Nov(1)), kernel.State<CostVersionState>(stream));

        var set = RunSimulated(kernel, Set(Std2026, B, 4.00m));
        var setEvent = Assert.Single(Emitted<StandardCostSet>(set));
        Assert.Equal((B, Std2026, 4.000000m), (setEvent.ItemNo, setEvent.VersionCode, setEvent.Elements.Material));
        Run(kernel, Set(Std2026, Sw, 0.10m));
        Run(kernel, Set(Std2026, R, 7.60m));

        var board = Entry(kernel, B, Std2026);
        Assert.Equal((StandardCostSource.Set, 4.000000m, 4.000000m), (board.Source, board.Elements.Material, board.Elements.Total));
        Assert.Null(board.Sheet);
        Assert.Null(Standard(kernel, B)!.ActiveVersion);
        Assert.Equal(0.100000m, Entry(kernel, Sw, Std2026).Elements.Total);
        Assert.Equal(7.600000m, Entry(kernel, R, Std2026).Elements.Total);
    }

    [Fact]
    public void MF27_a_version_code_is_unique_and_an_entry_needs_an_existing_version_and_item()
    {
        var kernel = MasterKernel(CostVersion(Std2026, Nov(1)));

        Assert.NotEmpty(Refuse(kernel, CostVersion(Std2026, Dec(1))).Errors);
        Assert.NotEmpty(Refuse(kernel, Set("NO-SUCH-VERSION", B, 4.00m)).Errors);
        Error(Refuse(kernel, Set(Std2026, "NO-SUCH-ITEM", 4.00m)), "item.not-found");
    }

    // --- MF28 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF28_the_roll_up_computes_components_first_each_element_once_and_stores_single_level_rolled_up_and_the_cost_sheet()
    {
        var kernel = MasterKernel(Std2026Set());

        var result = RunSimulated(kernel, RollUp(Std2026, Tp));

        // T first, then TP.
        Assert.Equal(new[] { T, Tp }, Emitted<StandardCostRolledUp>(result).Select(e => e.ItemNo));

        // The spec's numbers, recomputed: material Σ q × (1 + scrap) × c; hours h = setup / lot + run; rates on 1 Nov.
        var material = Round6((4m * 4.00m) + (16m * 0.10m) + (0.5m * 7.60m));
        var hCnc = (1.0m / 10m) + 0.2m;
        var hAssy = 0.5m;
        var labour = Round6((hCnc * 1m * 30.00m) + (hAssy * 1m * 30.00m));
        var machine = Round6((hCnc * 50.00m) + (hAssy * 0m));
        var overhead = Round6(hCnc * 20.00m);
        var materialOverhead = Round6(material * 5m / 100m);
        Assert.Equal((21.400000m, 1.070000m, 24.000000m, 15.000000m, 6.000000m), (material, materialOverhead, labour, machine, overhead));

        var table = Entry(kernel, T, Std2026);
        Assert.Equal(StandardCostSource.RollUp, table.Source);
        Assert.Equal(new CostElements(material, materialOverhead, labour, machine, overhead, 0m), table.Elements);
        Assert.Equal(67.470000m, table.Elements.Total);
        Assert.Equal(table.Elements, table.RolledUp); // its components are purchased: their whole cost is material at both levels
        Assert.NotNull(table.Sheet);
        Assert.Equal(
            new[] { new CostSheetComponent(B, 4m, 4.00m), new CostSheetComponent(Sw, 16m, 0.10m), new CostSheetComponent(R, 0.5m, 7.60m) },
            table.Sheet.Components);
        Assert.Equal(
            new[] { (10, Cnc, 0.3m, 1m, 30.00m, 50.00m, 20.00m), (20, Assy, 0.5m, 1m, 30.00m, 0m, 0m) },
            table.Sheet.Operations.Select(o => (o.OperationNo, o.WorkCenterCode, o.Hours, o.CrewSize, o.LabourRate, o.MachineRate, o.OverheadRate)));

        var painted = Entry(kernel, Tp, Std2026);
        Assert.Equal(new CostElements(Material: 67.470000m, Subcontracting: 12.000000m), painted.Elements);
        Assert.Equal(79.470000m, painted.Elements.Total);
        Assert.Equal(new CostElements(21.400000m, 1.070000m, 24.000000m, 15.000000m, 6.000000m, 12.000000m), painted.RolledUp);
        Assert.Equal(79.470000m, painted.RolledUp.Total);
        Assert.Equal(new[] { new CostSheetComponent(T, 1m, 67.47m) }, painted.Sheet!.Components);
        var paint = Assert.Single(painted.Sheet.Operations);
        Assert.Equal((10, SubPaint, (decimal?)12.00m), (paint.OperationNo, paint.WorkCenterCode, paint.SubcontractPrice));

        // The events carry the same entries.
        var tEvent = Emitted<StandardCostRolledUp>(result).Single(e => e.ItemNo == T);
        Assert.Equal((table.Elements, table.RolledUp, false), (tEvent.Elements, tEvent.RolledUp, tEvent.Unchanged));
    }

    [Fact]
    public void MF28_MS_rolls_steel_and_the_controllers_planned_cost_and_14_fitting_hours()
    {
        var kernel = MasterKernel(Std2026Set());

        Run(kernel, RollUp(Std2026, Ms));

        Assert.Equal(new CostElements(Material: 400.000000m, Labour: 420.000000m), Entry(kernel, Ms, Std2026).Elements);
        Assert.Equal(820.000000m, Entry(kernel, Ms, Std2026).Elements.Total);
    }

    [Fact]
    public void MF28_scrap_and_crew_size_enter_the_standard()
    {
        // T V2 from 1 Nov: B 4 with 2.5% scrap; routing V2 from 1 Nov with ASSY crew 2.
        var kernel = MasterKernel(
        [
            .. Std2026Set(),
            Bom(T, "V2", Nov(1), Line(B, 4m, scrap: 2.5m), Line(Sw, 16m), Line(R, 0.5m)), Certify(T, "V2"),
            Routing(T, "V2", Nov(1), 10m, new RoutingOperation(10, Cnc, SetupHours: 1.0m, RunHours: 0.2m), new RoutingOperation(20, Assy, RunHours: 0.5m, CrewSize: 2m)),
            CertifyRouting(T, "V2"),
        ]);

        Run(kernel, RollUp(Std2026, T));

        var material = Round6((4m * (1m + (2.5m / 100m)) * 4.00m) + (16m * 0.10m) + (0.5m * 7.60m));
        var labour = Round6((0.3m * 1m * 30.00m) + (0.5m * 2m * 30.00m));
        Assert.Equal((21.800000m, 39.000000m), (material, labour));
        var entry = Entry(kernel, T, Std2026);
        Assert.Equal(new CostElements(material, Round6(material * 0.05m), labour, 15.000000m, 6.000000m), entry.Elements);
        Assert.Equal(4.1m, entry.Sheet!.Components.Single(c => c.ItemNo == B).QuantityPer);
        Assert.Equal(2m, entry.Sheet.Operations.Single(o => o.OperationNo == 20).CrewSize);
    }

    [Fact]
    public void MF28_per_unit_and_group_scoped_rules_apply_to_the_items_of_the_primary_outputs_group_only()
    {
        // PU-PROD: 1.50 per unit for the PRODUCTS group: T and TP get it, at their own level.
        var kernel = MasterKernel(
        [
            .. Std2026Set(),
            new SetOverheadRule(Id(), "PU-PROD", Oct(1), OverheadBasis.PerUnit, 1.50m, OverheadAbsorption, Scope: new OverheadRuleScope(ProductGroup: Products)),
        ]);

        Run(kernel, RollUp(Std2026, Tp));

        var table = Entry(kernel, T, Std2026);
        Assert.Equal(6.000000m + 1.500000m, table.Elements.ManufacturingOverhead);
        Assert.Equal(68.970000m, table.Elements.Total);
        var painted = Entry(kernel, Tp, Std2026);
        Assert.Equal(new CostElements(Material: 68.970000m, ManufacturingOverhead: 1.500000m, Subcontracting: 12.000000m), painted.Elements);
        Assert.Equal(7.500000m + 1.500000m, painted.RolledUp.ManufacturingOverhead);
        Assert.Equal(painted.Elements.Total, painted.RolledUp.Total);

        // MOH-T (scope item TABLE) does not apply to TP: TP's own material overhead is 0.
        Assert.Equal(0m, painted.Elements.MaterialOverhead);
    }

    [Fact]
    public void MF28_a_component_without_an_entry_in_the_version_takes_its_active_standard()
    {
        // STD-2027 has SW and R but no B; B's active standard (STD-2026) is 4.00.
        var kernel = NewKernel(CostVersion(Std2027, Dec(1)), Set(Std2027, Sw, 0.10m), Set(Std2027, R, 7.60m));

        Run(kernel, RollUp(Std2027, T));

        var entry = Entry(kernel, T, Std2027);
        Assert.Equal(21.400000m, entry.Elements.Material);
        Assert.Equal(4.00m, entry.Sheet!.Components.Single(c => c.ItemNo == B).UnitCost);
        Assert.Equal(25.000000m, entry.Elements.Labour); // ASSY is 32.00 on 1 Dec: 9.00 + 16.00
    }

    [Fact]
    public void MF28_an_entry_set_by_hand_is_used_as_it_is_and_not_rolled()
    {
        var kernel = MasterKernel([.. Std2026Set(), Set(Std2026, T, new CostElements(Material: 50.00m, Labour: 10.00m))]);

        var result = Run(kernel, RollUp(Std2026, Tp));

        Assert.DoesNotContain(Emitted<StandardCostRolledUp>(result), e => e.ItemNo == T);
        Assert.Equal(StandardCostSource.Set, Entry(kernel, T, Std2026).Source);
        Assert.Equal(new CostElements(Material: 60.000000m, Subcontracting: 12.000000m), Entry(kernel, Tp, Std2026).Elements);
        Assert.Equal(new CostElements(Material: 50.000000m, Labour: 10.000000m, Subcontracting: 12.000000m), Entry(kernel, Tp, Std2026).RolledUp);
    }

    // --- MF29 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF29_a_component_without_a_cost_refuses_the_roll_up_and_nothing_is_written()
    {
        var kernel = MasterKernel(CostVersion(Std2026, Nov(1)), Set(Std2026, B, 4.00m), Set(Std2026, R, 7.60m));

        var error = Error(Refuse(kernel, RollUp(Std2026, T)), "standard-cost.component-cost-missing", "itemNos");
        Assert.Equal((Sw, Std2026), (Arg(error, "item"), Arg(error, "version")));
        Assert.Equal("standard-cost.set", error.Suggestion?.Command);
        Assert.DoesNotContain(Standard(kernel, T)?.Entries ?? [], e => e.VersionCode == Std2026);
    }

    [Fact]
    public void MF29_at_most_500_items_per_roll_up()
    {
        var kernel = MasterKernel(Std2026Set());

        Error(Refuse(kernel, RollUp(Std2026, [.. Enumerable.Range(1, 501).Select(i => $"ITEM-{i}")])), "standard-cost.too-many-items", "itemNos");
    }

    // --- MF30 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF30_with_a_lot_size_of_3_each_element_is_rounded_once_with_round6()
    {
        var kernel = MasterKernel(
        [
            .. Std2026Set(),
            Routing(T, "V2", Nov(1), 3m, new RoutingOperation(10, Cnc, SetupHours: 1.0m, RunHours: 0.2m), new RoutingOperation(20, Assy, RunHours: 0.5m)),
            CertifyRouting(T, "V2"),
        ]);

        Run(kernel, RollUp(Std2026, T));

        var h = (1.0m / 3m) + 0.2m; // 0.5333…
        var labour = Round6((h * 30.00m) + (0.5m * 30.00m));
        var machine = Round6(h * 50.00m);
        var overhead = Round6(h * 20.00m);
        Assert.Equal((31.000000m, 26.666667m, 10.666667m), (labour, machine, overhead));
        // A per-step rounding (h to 6 decimals first) would give 30.999990 / 26.666650 / 10.666660: the test tells them apart.
        Assert.NotEqual(labour, Round6((Round6(h) * 30.00m) + 15.00m));

        var entry = Entry(kernel, T, Std2026);
        Assert.Equal(new CostElements(21.400000m, 1.070000m, labour, machine, overhead), entry.Elements);
        Assert.Equal(90.803334m, entry.Elements.Total);
    }

    // --- MF31 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF31_rolling_up_again_with_nothing_changed_gives_the_same_entries_marked_unchanged_and_an_active_entry_cannot_be_set()
    {
        var kernel = MasterKernel([.. Std2026Set(), RollUp(Std2026, Tp)]);
        var before = Json(Standard(kernel, T));

        var again = Run(kernel, RollUp(Std2026, T));

        var rolled = Assert.Single(Emitted<StandardCostRolledUp>(again));
        Assert.Equal((T, true), (rolled.ItemNo, rolled.Unchanged));
        Assert.Equal(before, Json(Standard(kernel, T)));

        Run(kernel, Activate(T, Std2026, Nov(1)));
        Error(Refuse(kernel, Set(Std2026, T, 70.00m)), "standard-cost.version-active", "versionCode");
        Assert.Equal("standard-cost.create-version", Error(Refuse(kernel, Set(Std2026, T, 70.00m)), "standard-cost.version-active").Suggestion?.Command);

        // An unchanged roll-up of the active version is still allowed; a changed one is not.
        Assert.True(Assert.Single(Emitted<StandardCostRolledUp>(Run(kernel, RollUp(Std2026, T)))).Unchanged);
        Run(kernel, new SetOverheadRule(Id(), OhCnc, Oct(15), OverheadBasis.WorkCenterHour, 25.00m, OverheadAbsorption, WorkCenterCode: Cnc));
        Error(Refuse(kernel, RollUp(Std2026, T)), "standard-cost.version-active");
        Assert.Equal(6.000000m, Entry(kernel, T, Std2026).Elements.ManufacturingOverhead);
    }

    // --- MF32 -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void MF32_the_roll_up_simulates_its_entries_and_writes_nothing()
    {
        var kernel = MasterKernel(Std2026Set());
        var before = Footprint(kernel);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(RollUp(Std2026, Tp)));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(before, Footprint(kernel));
        Assert.Null(Standard(kernel, T));
        Assert.Null(Standard(kernel, Tp));
        var entries = Emitted<StandardCostRolledUp>(simulated);
        Assert.Equal(new[] { (T, 67.470000m), (Tp, 79.470000m) }, entries.Select(e => (e.ItemNo, e.Elements.Total)));
    }
}
