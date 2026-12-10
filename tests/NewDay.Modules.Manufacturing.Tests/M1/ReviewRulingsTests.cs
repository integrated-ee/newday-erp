using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The orchestrator's rulings on the M1 code review (R1–R8; R9 is in <see cref="StandardValuationWideTests"/>), each tied
/// to docs/specs/manufacturing.md §2 "The production graph" and MF12/MF13. Codes the spec does not name were picked by
/// the ruling: <c>manufacturing.restore-not-allowed</c> (R4), <c>item.standard-in-graph</c> (R6),
/// <c>standard-cost.rollup-loop</c> (R7), <c>overhead-rule.version-past</c> (R8).
/// </summary>
public sealed class ReviewRulingsTests
{
    private static ProductionGraphItemRow? Graph(InMemoryKernel kernel, string item) =>
        kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, item));

    private static StreamId[] GraphReads(ExecutionResult result) =>
        [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).Where(s => s.Category == ManufacturingStreams.GraphItemCategory).Distinct()];

    private static string GraphSnapshot(InMemoryKernel kernel) =>
        Json(kernel.Streams().Keys
            .Where(s => s.Category == ManufacturingStreams.GraphItemCategory)
            .OrderBy(s => s.ToString(), StringComparer.Ordinal)
            .Select(s => new { stream = s.ToString(), row = kernel.State<ProductionGraphItemRow>(s) }));

    private static CreateItem Avg(string no) => Item(no, "Item " + no, "PCS", Goods, CostingMethod.Average);

    private static CreateItem Fifo(string no) => Item(no, "Item " + no, "PCS", Goods, CostingMethod.Fifo);

    // --- R1: the graph walk is O(items reachable), and only when an edge is new ---------------------------------------------

    /// <summary>The graph rows read by certifying P's BOM (P ← C) when C is already used in <paramref name="whereUsed"/> unrelated items.</summary>
    private static StreamId[] CertifyReadsWithWhereUsed(int whereUsed)
    {
        var items = Enumerable.Range(1, whereUsed).Select(i => $"U{i:D3}").ToArray();
        Command[] given =
        [
            Avg("C"), Avg("P"), .. items.Select(Avg),
            .. items.SelectMany(u => new Command[] { Bom(u, V1Code, Oct(1), Line("C", 1m)), Certify(u, V1Code) }),
            Bom("P", V1Code, Oct(1), Line("C", 2m)),
        ];
        var kernel = MasterKernel(given);
        Assert.Equal(whereUsed, Graph(kernel, "C")!.UsedIn.Count);

        var reads = GraphReads(Run(kernel, Certify("P", V1Code)));

        Assert.Equal(new[] { "C" }, Graph(kernel, "P")!.MadeFrom);
        return reads;
    }

    [Fact]
    public void R1_certifying_a_BOM_reads_the_same_graph_rows_however_many_unrelated_items_use_its_component()
    {
        var few = CertifyReadsWithWhereUsed(3);
        var many = CertifyReadsWithWhereUsed(40);

        Assert.Equal(few.Length, many.Length);
        Assert.True(many.Count(s => s.Key.Contains(":U", StringComparison.Ordinal)) <= 1, "The where-used items of C are not reachable from the new edge: " + string.Join(", ", many.Select(s => s.ToString())));
    }

    [Fact]
    public void R1_certifying_a_version_that_adds_no_new_edge_reads_no_graph_row_but_the_items_own()
    {
        var kernel = MasterKernel(Avg("C"), Avg("D"), Avg("P"), Bom("P", V1Code, Oct(1), Line("C", 1m), Line("D", 1m)), Certify("P", V1Code), Bom("P", "V2", Nov(1), Line("C", 3m)));

        var reads = GraphReads(Run(kernel, Certify("P", "V2")));

        Assert.All(reads, s => Assert.Equal(ManufacturingStreams.GraphItem(Company, "P"), s));
    }

    // --- R2: edges are append-only ("ever created") ---------------------------------------------------------------------------

    [Fact]
    public void R2_closing_a_BOM_version_changes_nothing_in_the_graph()
    {
        var kernel = MasterKernel(Bom(T, "V2", Dec(1), Line(B, 5m)), Certify(T, "V2"));
        var before = GraphSnapshot(kernel);
        Assert.Equal(new[] { B, R, Sw }, Graph(kernel, T)!.MadeFrom);

        Run(kernel, new CloseBomVersion(Id(), T, V1Code));
        Run(kernel, new CloseBomVersion(Id(), T, "V2"));

        Assert.Equal(before, GraphSnapshot(kernel));
    }

    [Fact]
    public void R2_a_cycle_formed_by_a_version_that_is_later_closed_or_superseded_stays_a_cycle()
    {
        var kernel = MasterKernel(
            Avg("AA"), Avg("BB"), Avg("CC"),
            Bom("BB", V1Code, Oct(1), Line("AA", 1m)), Certify("BB", V1Code),
            Bom("AA", V1Code, Oct(1), Line("BB", 0.5m)), Certify("AA", V1Code));
        var cycle = Json(new ProductionCycle("AA", ["AA", "BB"], Oct(1)));
        Assert.Equal(cycle, Json(Graph(kernel, "AA")!.Cycle));

        Run(kernel, Bom("AA", "V2", Nov(1), Line("CC", 1m)));
        Run(kernel, Certify("AA", "V2"));
        Run(kernel, new CloseBomVersion(Id(), "AA", V1Code));

        Assert.Equal(cycle, Json(Graph(kernel, "AA")!.Cycle));
        Assert.Equal(cycle, Json(Graph(kernel, "BB")!.Cycle));
        Assert.Equal(new[] { "BB", "CC" }, Graph(kernel, "AA")!.MadeFrom);
    }

    // --- R3: co-product edges ---------------------------------------------------------------------------------------------------

    private static SaveBomVersion CoProductBom(string item, BomLine[] inputs, params BomOutput[] outputs) =>
        new(Id(), item, V1Code, Oct(1), inputs, BomKind.CoProduct, outputs);

    [Fact]
    public void R3_every_input_makes_an_edge_to_every_co_product_so_a_FIFO_co_product_cannot_be_closed_into_a_cycle()
    {
        var kernel = MasterKernel(
            Avg("A"), Avg("X"), Fifo("Y"),
            CoProductBom("X", [Line("A", 10m)], new BomOutput("X", 6m, Weight: 1m), new BomOutput("Y", 4m, Weight: 1m)));

        Run(kernel, Certify("X", V1Code));

        Assert.Equal(new[] { "A" }, Graph(kernel, "X")?.MadeFrom ?? []);
        Assert.Equal(new[] { "A" }, Graph(kernel, "Y")?.MadeFrom ?? []);
        Assert.Equal(new[] { "X", "Y" }, Graph(kernel, "A")?.UsedIn ?? []);

        Run(kernel, Bom("A", V1Code, Oct(1), Line("Y", 0.1m)));
        var error = Error(Refuse(kernel, Certify("A", V1Code)), "bom.cycle-method", "lines[0].componentItemNo");
        Assert.Equal("Y", Arg(error, "item"));
    }

    [Fact]
    public void R3_a_by_product_gets_no_edge_so_its_loop_is_no_cycle()
    {
        var kernel = MasterKernel(
            Avg("A"), Avg("X"), Fifo("Z"),
            CoProductBom("X", [Line("A", 10m)], new BomOutput("X", 6m, Weight: 1m), new BomOutput("Z", 1m, BomOutputRole.ByProduct, FixedValue: 0m)),
            Certify("X", V1Code),
            Bom("A", V1Code, Oct(1), Line("Z", 0.1m)));

        Run(kernel, Certify("A", V1Code));

        Assert.Empty(Graph(kernel, "Z")?.MadeFrom ?? []);
        Assert.DoesNotContain("Z", Graph(kernel, "A")?.UsedIn ?? []);
        Assert.Null(Graph(kernel, "A")?.Cycle);
    }

    [Fact]
    public void R3_only_the_returned_component_makes_an_edge_to_a_returned_output()
    {
        var kernel = MasterKernel(
            Avg("A"), Avg("A2"), Avg("X"), Avg("RT"),
            CoProductBom("X", [Line("A", 10m), Line("A2", 1m)], new BomOutput("X", 6m, Weight: 1m), new BomOutput("RT", 2m, BomOutputRole.Returned, ReturnsComponent: "A")));

        Run(kernel, Certify("X", V1Code));

        Assert.Equal(new[] { "A", "A2" }, Graph(kernel, "X")?.MadeFrom ?? []);
        Assert.Equal(new[] { "A" }, Graph(kernel, "RT")?.MadeFrom ?? []);
        Assert.Equal(new[] { "X" }, Graph(kernel, "A2")?.UsedIn ?? []);
    }

    // --- R4: record.restore-version is refused where versions are append-only or derived ------------------------------------

    private static void AssertRestoreRefused(InMemoryKernel kernel, StreamId stream)
    {
        var result = Refuse(kernel, new RestoreRecordVersion(Id(), stream.ToString(), 1));
        var error = Error(result, "manufacturing.restore-not-allowed", "record");
        Assert.Equal(stream.Category, Arg(error, "category"));
    }

    [Fact]
    public void R4_a_production_graph_row_cannot_be_restored()
    {
        var kernel = MasterKernel(Bom(K, "V2", Nov(1), Line(B, 1m)), Certify(K, "V2"));
        Assert.Contains(K, Graph(kernel, B)!.UsedIn);

        AssertRestoreRefused(kernel, ManufacturingStreams.GraphItem(Company, B));
    }

    [Fact]
    public void R4_a_where_used_row_cannot_be_restored()
    {
        var kernel = MasterKernel();
        var row = kernel.Streams().Keys.First(s => s.Category == ManufacturingStreams.WhereUsedCategory);

        AssertRestoreRefused(kernel, row);
    }

    [Fact]
    public void R4_a_manufacturing_posting_setup_cannot_be_restored()
    {
        // GOODS has versions from the pack (v17) and the givens; one more makes sure there is an earlier one to go back to.
        var kernel = MasterKernel(MfgSetup(Goods) with { MaterialUsageVarianceAccount = MaterialCost });
        Assert.True(kernel.Load(ManufacturingStreams.PostingSetup(Company, Goods)).Version >= 2);

        AssertRestoreRefused(kernel, ManufacturingStreams.PostingSetup(Company, Goods));
    }

    [Fact]
    public void R4_a_work_center_cannot_be_restored_because_its_rate_versions_are_append_only()
    {
        var kernel = MasterKernel(new UpdateWorkCenter(Id(), Cnc, Rates: [Rate(Oct(1), 30.00m, 50.00m), Rate(Dec(1), 33.00m, 50.00m)]));
        Assert.Equal(2L, kernel.Load(ManufacturingStreams.WorkCenter(Company, Cnc)).Version);

        AssertRestoreRefused(kernel, ManufacturingStreams.WorkCenter(Company, Cnc));
        Assert.Equal(2, kernel.State<WorkCenterState>(ManufacturingStreams.WorkCenter(Company, Cnc))!.Rates.Count);
    }

    // --- R5: bom.cycle-method arguments are deterministic -----------------------------------------------------------------------

    private static TypedError CycleRefusal(bool kbFirst)
    {
        var kernel = MasterKernel(Fifo("KA"), Fifo("KB"), Bom("KA", V1Code, Oct(1), Line("KB", 1m)), Bom("KB", V1Code, Oct(1), Line("KA", 1m)));
        var (first, second) = kbFirst ? ("KB", "KA") : ("KA", "KB");
        Run(kernel, Certify(first, V1Code));
        return Error(Refuse(kernel, Certify(second, V1Code)), "bom.cycle-method", "lines[0].componentItemNo");
    }

    [Fact]
    public void R5_with_two_FIFO_members_the_item_is_the_lowest_and_the_path_is_in_ordinal_order_whichever_edge_closes_the_loop()
    {
        var one = CycleRefusal(kbFirst: true);
        var other = CycleRefusal(kbFirst: false);

        Assert.Equal("KA", Arg(one, "item"));
        Assert.Equal("KA", Arg(other, "item"));
        Assert.Equal(Arg(one, "path"), Arg(other, "path"));
        var path = Arg(one, "path");
        Assert.Contains("KA", path, StringComparison.Ordinal);
        Assert.Contains("KB", path, StringComparison.Ordinal);
        Assert.True(path.IndexOf("KA", StringComparison.Ordinal) < path.IndexOf("KB", StringComparison.Ordinal), path);
    }

    // --- R6: a standard item in the graph keeps its method -----------------------------------------------------------------------

    [Fact]
    public void R6_an_item_with_production_graph_edges_cannot_leave_standard()
    {
        var kernel = MasterKernel();
        Assert.NotEmpty(Graph(kernel, B)!.UsedIn);

        Error(Refuse(kernel, new UpdateItem(Id(), B, CostingMethod: CostingMethod.Average)), "item.standard-in-graph", "costingMethod");
        Error(Refuse(kernel, new UpdateItem(Id(), T, CostingMethod: CostingMethod.Average)), "item.standard-in-graph", "costingMethod");

        // NUT is standard but in no BOM: it may change while it has not moved.
        Run(kernel, new UpdateItem(Id(), Nut, CostingMethod: CostingMethod.Average));
    }

    // --- R7: a roll-up that meets a loop of standard items --------------------------------------------------------------------

    [Fact]
    public void R7_a_roll_up_through_a_loop_of_made_standard_items_is_refused_and_a_hand_set_entry_cuts_the_loop()
    {
        // MF13's T ↔ B: both standard, so the graph has no cycle (MF13); but rolling T needs B's roll-up, which needs T.
        Command[] loop = [Bom(B, V1Code, Oct(1), Line(T, 0.25m)), Certify(B, V1Code), CostVersion("LOOP", Nov(1)), Set("LOOP", Sw, 0.10m), Set("LOOP", R, 7.60m)];
        var kernel = MasterKernel(loop);
        Assert.Null(Graph(kernel, T)!.Cycle);

        var error = Error(Refuse(kernel, RollUp("LOOP", T)), "standard-cost.rollup-loop", "itemNos");
        var path = Arg(error, "path");
        Assert.Contains(T, path, StringComparison.Ordinal);
        Assert.Contains(B, path, StringComparison.Ordinal);

        // B set by hand in the version is used as it is and not rolled: the loop is cut and T rolls to 67.47 (MF28).
        Run(kernel, Set("LOOP", B, 4.00m));
        Run(kernel, RollUp("LOOP", T));
        Assert.Equal(67.470000m, Entry(kernel, T, "LOOP").Elements.Total);
    }

    // --- R8: overhead rule versions follow the work-center rule (MF2) ---------------------------------------------------------

    [Fact]
    public void R8_an_overhead_rule_version_must_be_after_every_stored_one_and_a_stored_one_cannot_change()
    {
        var kernel = MasterKernel(new SetOverheadRule(Id(), OhCnc, Dec(1), OverheadBasis.WorkCenterHour, 25.00m, OverheadAbsorption, WorkCenterCode: Cnc));
        var stream = ManufacturingStreams.OverheadRule(Company, OhCnc);
        var version = kernel.Load(stream).Version;

        Error(Refuse(kernel, new SetOverheadRule(Id(), OhCnc, Nov(1), OverheadBasis.WorkCenterHour, 22.00m, OverheadAbsorption, WorkCenterCode: Cnc)), "overhead-rule.version-past", "validFrom");
        Error(Refuse(kernel, new SetOverheadRule(Id(), OhCnc, Dec(1), OverheadBasis.WorkCenterHour, 26.00m, OverheadAbsorption, WorkCenterCode: Cnc)), "overhead-rule.version-past", "validFrom");
        Error(Refuse(kernel, new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 19.00m, OverheadAbsorption, WorkCenterCode: Cnc)), "overhead-rule.version-past", "validFrom");

        Assert.Equal(version, kernel.Load(stream).Version);
        Assert.Equal(new[] { (Oct(1), 20.00m), (Dec(1), 25.00m) }, kernel.State<OverheadRuleState>(stream)!.Versions.Select(v => (v.ValidFrom, v.Rate)));
        Run(kernel, new SetOverheadRule(Id(), OhCnc, Dec(2), OverheadBasis.WorkCenterHour, 26.00m, OverheadAbsorption, WorkCenterCode: Cnc));
    }

    // --- R6b: record.restore-version cannot change an item's costing method -----------------------------------------------------

    [Fact]
    public void R6b_restoring_an_item_version_with_another_costing_method_is_refused_and_the_item_stays_standard()
    {
        // X is FIFO in record version 1 and standard in version 2; A <- X and X <- A are certified while X is standard (MF13).
        var kernel = MasterKernel(
            Fifo("X"), Avg("A"),
            new UpdateItem(Id(), "X", CostingMethod: CostingMethod.Standard),
            Bom("A", V1Code, Oct(1), Line("X", 1m)), Certify("A", V1Code),
            Bom("X", V1Code, Oct(1), Line("A", 1m)), Certify("X", V1Code));
        var item = InventoryStreams.Item(Company, "X");
        Assert.Equal(CostingMethod.Fifo, ((ItemState)kernel.RecordVersions.Single(v => v.Record == item && v.Version == 1).State).CostingMethod);
        var version = kernel.Load(item).Version;

        var result = Refuse(kernel, new RestoreRecordVersion(Id(), item.ToString(), 1));
        Error(result, "item.restore-costing-method", "record");

        Assert.Equal(CostingMethod.Standard, kernel.State<ItemState>(item)!.CostingMethod);
        Assert.Equal(version, kernel.Load(item).Version);
        Assert.Equal(new[] { "X" }, Graph(kernel, "A")?.MadeFrom ?? []);
    }

    [Fact]
    public void R6b_restoring_an_item_version_with_the_same_costing_method_still_commits()
    {
        var kernel = MasterKernel(Avg("Y"), new UpdateItem(Id(), "Y", Description: "Widget, blue"));
        var item = InventoryStreams.Item(Company, "Y");
        Assert.Equal("Widget, blue", kernel.State<ItemState>(item)!.Description);

        Run(kernel, new RestoreRecordVersion(Id(), item.ToString(), 1));

        var state = kernel.State<ItemState>(item)!;
        Assert.Equal("Item Y", state.Description);
        Assert.Equal(CostingMethod.Average, state.CostingMethod);
    }

    // --- R4b: an overhead rule record cannot be restored (its versions are append-only, R8) ------------------------------------

    [Fact]
    public void R4b_an_overhead_rule_cannot_be_restored_and_both_versions_remain()
    {
        var jan = new DateOnly(2027, 1, 1);
        var mar = new DateOnly(2027, 3, 1);
        var kernel = MasterKernel(
            new SetOverheadRule(Id(), "OH-Q", jan, OverheadBasis.WorkCenterHour, 10.00m, OverheadAbsorption, WorkCenterCode: Cnc),
            new SetOverheadRule(Id(), "OH-Q", mar, OverheadBasis.WorkCenterHour, 12.00m, OverheadAbsorption, WorkCenterCode: Cnc));
        var stream = ManufacturingStreams.OverheadRule(Company, "OH-Q");
        Assert.Equal(2L, kernel.Load(stream).Version);
        Assert.Equal(new[] { jan }, ((OverheadRuleState)kernel.RecordVersions.Single(v => v.Record == stream && v.Version == 1).State).Versions.Select(v => v.ValidFrom));

        AssertRestoreRefused(kernel, stream);

        Assert.Equal(2L, kernel.Load(stream).Version);
        Assert.Equal(new[] { (jan, 10.00m), (mar, 12.00m) }, kernel.State<OverheadRuleState>(stream)!.Versions.Select(v => (v.ValidFrom, v.Rate)));
    }

    // --- R8b: re-sending a stored overhead rule version unchanged is a no-op ----------------------------------------------------

    private static SetOverheadRule GivenOhCnc() =>
        new(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc);

    private static void AssertResendIsNoOp(InMemoryKernel kernel)
    {
        var stream = ManufacturingStreams.OverheadRule(Company, OhCnc);
        var version = kernel.Load(stream).Version;
        var before = kernel.State<OverheadRuleState>(stream)!.Versions.ToArray();

        var result = Run(kernel, GivenOhCnc());

        Assert.Empty(result.Events);
        Assert.Equal(version, kernel.Load(stream).Version);
        Assert.Equal(before, kernel.State<OverheadRuleState>(stream)!.Versions);
    }

    [Fact]
    public void R8b_re_sending_a_stored_overhead_rule_version_unchanged_does_nothing()
    {
        AssertResendIsNoOp(MasterKernel());
    }

    [Fact]
    public void R8b_re_sending_a_stored_overhead_rule_version_unchanged_does_nothing_after_its_work_center_was_blocked()
    {
        AssertResendIsNoOp(MasterKernel(new UpdateWorkCenter(Id(), Cnc, Blocked: true)));
    }

    [Fact]
    public void R8b_re_sending_a_stored_overhead_rule_version_unchanged_does_nothing_after_its_absorption_account_was_blocked()
    {
        AssertResendIsNoOp(MasterKernel(new NewDay.Modules.Finance.UpdateAccount(Id(), OverheadAbsorption, Blocked: true)));
    }
}
