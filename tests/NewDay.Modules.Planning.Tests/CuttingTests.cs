using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md §6 "Cutting (P2)", MRP51–MRP60 and MRP63–MRP66: lot classes, candidates per class with their cost
/// per unit, first-fit decreasing, cut batching and joining, incoming and purchased material as virtual coils, the
/// cheapest suitable material and vendor, end pieces, the areas, yield and scrap, mixed-width patterns supplying other
/// scope items (decision 10), and the pattern checked on each proposal's start date.
/// </summary>
public sealed class CuttingTests
{
    private static readonly string[] Mrp51Scope = [$"{Blank} 1", $"{Coil1000} 2", $"{Coil1250} 2", $"{Coil2000} 2", $"{Door} 0"];

    private static string[] Mrp51Rows(GPlanDocs d) =>
    [
        $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
        $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
        $"{Blank} planned-component P-1/1 2026-12-12 4: proposed P-2 1, proposed P-3 3 => proposed",
        $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
        $"{Coil1000} planned-component P-2/1 2026-12-08 6: stock K-23 6 => covered",
        $"{Coil2000} planned-component P-3/1 2026-12-11 6: stock K-21 6 => covered",
    ];

    private static string[] Mrp51Proposals(GPlanDocs d) =>
    [
        $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
        $"P-2 production {Blank} B q=2 batches=2 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 1]",
        $"P-3 production {Blank} A q=4 batches=2 excess=1 start 2026-12-11 due 2026-12-12 for [P-1/1 3]",
    ];

    private static void AssertMrp51(Plan plan, GPlanDocs d)
    {
        Assert.Equal(Mrp51Scope, plan.Scope.Order(StringComparer.Ordinal));
        Assert.Equal(Mrp51Rows(d), plan.AllRows);
        Assert.Equal(Mrp51Proposals(d), plan.AllProposals);

        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-23 remnant b=2 used=6 left=1 end"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=6 item=6 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=96 byProducts=0 operations=6 total=102 unit=51", CostText(p2));
        Assert.Empty(ExcessPieces(p2));

        var p3 = plan.Proposal("P-3");
        Assert.Equal(["K-21 opened b=2 used=6 left=27"], Cuts(p3).Select(CutLeftText));
        Assert.Equal(["in=12 item=12 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p3).Select(AreaText));
        Assert.Equal("material=192 byProducts=0 operations=6 total=198 unit=49.5", CostText(p3));

        Assert.Equal(["stock lot K-23 6 remnant"], ClassParts(plan.Row(Coil1000, "P-2/1")));
        Assert.Equal(["stock lot K-21 6 opened"], ClassParts(plan.Row(Coil2000, "P-3/1")));
    }

    // ==== MRP51 ============================================================================================================

    [Fact]
    public async Task MRP51_G_PATTERNS_cut_MO_1s_blank_from_remnant_K_23_and_the_rest_from_opened_K_21()
    {
        // [SCENARIO] MRP51
        var (k, d) = GPlanCut();

        var plan = await CutPlanAsync(k, Door);

        Assert.Empty(plan.Warnings);
        AssertMrp51(plan, d);
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "source") == "K-25");
    }

    [Fact]
    public async Task MRP51_the_two_queries_carry_the_cut_columns_and_the_lot_classes()
    {
        // [SCENARIO] MRP51 through planning.requirements and planning.proposals: the same rows, cuts and classes as the plan.
        var (k, d) = GPlanCut();

        var (rows, _) = await QueryAllAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf));
        var (proposals, _) = await QueryAllAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf));

        Assert.Equal(Mrp51Rows(d), rows.Select(RowText));
        Assert.Equal(Mrp51Proposals(d), proposals.Select(ProposalText));
        Assert.Equal(["K-23 remnant b=2 used=6 left=1 end"], Cuts(proposals[1]).Select(CutLeftText));
        Assert.Equal("material=192 byProducts=0 operations=6 total=198 unit=49.5", CostText(proposals[2]));
        Assert.Equal(["stock lot K-21 6 opened"], ClassParts(rows[5]));
    }

    [Fact]
    public async Task MRP51_a_cut_names_its_lot_in_the_structured_source_members_too()
    {
        // Erratum PE23: a cut carries its source as text (the lot, ORDER/LINE or the proposal id) and as the members lot,
        // orderNo and lineNo, proposalId, the way a coverage part names its source.
        var (k, _) = GPlanCut();

        var plan = await CutPlanAsync(k, Door);

        var cut = Assert.Single(Cuts(plan.Proposal("P-2")));
        Assert.Equal(("K-23", null, null, null), (Opt(cut, "lot"), Opt(cut, "orderNo"), NumOpt(cut, "lineNo"), Opt(cut, "proposalId")));
    }

    [Fact]
    public async Task MRP51_MO_2s_firm_demand_takes_its_reserved_K_22_in_phase_1_and_the_classes_order_only_the_cut_step()
    {
        // [SCENARIO] MRP51 (decision 6): the lot classes order only the cut step's candidates. MO-2/1 is firm demand of
        // COIL-1000 and keeps its reservation of K-22 (a new coil); the cut step's remnant K-23 is not taken for it.
        var (k, d) = GPlanCut(new GPlanOptions { Mo2LotReservation = false });

        var plan = await CutPlanAsync(k, Door);

        // Without production.reserve, MO-2's 6 reserved for no lot come from the first lot in P1 lot order (K-22 < K-23).
        Assert.Equal($"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered", RowText(plan.Row(Coil1000, $"{d.Mo2}/1")));
        Assert.Equal(Mrp51Proposals(d), plan.AllProposals);
    }

    [Fact]
    public async Task MRP51_P2_does_not_change_a_P1_result_when_every_pattern_is_blocked()
    {
        // Increments: a P1 given never declares a cut pattern, so P2 cannot change a P1 result. An item whose patterns are
        // all blocked is no cut item: the plan is MRP10's exactly, scope included.
        var (k, d) = GPlan(more:
        [
            .. GPatterns().Cast<SetCutPattern>().Select(p => p with { Blocked = true }),
        ]);

        var plan = await PlanAsync(k, Door);

        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
        Assert.All(plan.Proposals, p => Assert.Empty(Cuts(p)));
    }

    [Fact]
    public async Task MRP51_a_pattern_of_an_item_outside_the_scope_changes_neither_the_plan_nor_the_basis()
    {
        // O(scope) and "a P1 given never declares a cut pattern": MRP56's BLANK-S and its pattern are outside DOOR's scope.
        var (bare, _) = GPlan();
        var (withPattern, _) = GPlan();
        var area = new BomAllocation(AllocationMethod.Physical);
        foreach (var command in new Command[]
        {
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            Pattern(BlankS, "S1", (BlankS, 1000m, 1)),
        })
        {
            Run(withPattern, command);
        }

        var before = await PlanAsync(bare, Door);
        var after = await PlanAsync(withPattern, Door);

        Assert.Equal(before.Whole(), after.Whole());
        Assert.Equal(before.Basis, after.Basis);
    }

    // ==== MRP52, MRP53 =====================================================================================================

    [Fact]
    public async Task MRP52_44_blanks_go_through_the_classes_remnant_opened_new_then_incoming_PO_2_late()
    {
        // [SCENARIO] MRP52
        var (k, d) = GPlanCut(new GPlanOptions { So1Quantity = 50m });

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=44 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 44]",
            $"P-2 production {Blank} B q=10 batches=10 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 9]",
            $"P-3 production {Blank} A q=22 batches=11 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 22]",
            $"P-4 production {Blank} C q=8 batches=8 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 8]",
            $"P-5 production {Blank} B q=5 batches=5 excess=0 start 2026-12-16 due 2026-12-17 late for [P-1/1 5]",
        ], plan.AllProposals);

        // P-2 B: K-23 2 (its first batch for MO-1/1, the second for P-1/1) and new K-22 8 (24 m available after MO-2's 6).
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-23 remnant b=2 used=6", "K-22 new b=8 used=24"], Cuts(p2).Select(CutText));
        Assert.Equal("K-23 remnant b=2 used=6 left=1 end", CutLeftText(Cuts(p2)[0]));
        Assert.Equal("material=480 byProducts=0 operations=30 total=510 unit=51", CostText(p2));

        var p3 = plan.Proposal("P-3");
        // K-21 is used up: 0 m left, no end piece (erratum PE31: endPiece null, not false).
        Assert.Equal(["K-21 opened b=11 used=33 left=0"], Cuts(p3).Select(CutLeftText));
        Assert.True(EndPieceIsNull(Cuts(p3)[0]), Cuts(p3)[0].ToJsonString());
        Assert.Equal("material=1056 byProducts=0 operations=33 total=1089 unit=49.5", CostText(p3));

        // P-4 C: K-24 8 batches, BLANK 8 and STRIP 24 m (a by-product: other area, never supply).
        var p4 = plan.Proposal("P-4");
        Assert.Equal(["K-24 new b=8 used=24"], Cuts(p4).Select(CutText));
        Assert.Equal(["in=30 item=24 other=6 scrap=0 yield=80% scrap=0%"], Cuts(p4).Select(AreaText));
        Assert.Equal("material=480 byProducts=48 operations=24 total=456 unit=57", CostText(p4));
        Assert.Empty(ExcessPieces(p4));

        // P-5 B: incoming PO-2 (one virtual coil of 30 m, nominalLength 30), 5 batches, starting on its arrival, late.
        var p5 = plan.Proposal("P-5");
        Assert.Equal([$"{d.Po2}/1 incoming b=5 used=15 left=15"], Cuts(p5).Select(CutLeftText));
        Assert.Equal("material=247.5 byProducts=0 operations=15 total=262.5 unit=52.5", CostText(p5));

        var p11 = plan.Row(Blank, "P-1/1");
        Assert.Equal(["P-2 9", "P-3 22", "P-4 8", "P-5 5"], ProposedBy(p11));
        Assert.Equal("late", Txt(p11, "status"));
        Assert.True(Arr(p11, "coverage").Single(p => Opt(p, "proposalId") == "P-5").GetBool("late"));
        Assert.False(Arr(p11, "coverage").Where(p => Opt(p, "proposalId") == "P-3").Single().GetBool("late"));

        Assert.Equal($"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed", RowText(plan.Row(Blank, $"{d.Mo1}/1")));
        Assert.Equal(["stock lot K-22 24 new", "stock lot K-23 6 remnant"], ClassParts(plan.Row(Coil1000, "P-2/1")).Order(StringComparer.Ordinal));
        Assert.Equal($"{Coil1000} planned-component P-5/1 2026-12-16 15: incoming {d.Po2}/1 2026-12-16 15 => covered", RowText(plan.Row(Coil1000, "P-5/1")));
        Assert.Equal([$"incoming order {d.Po2}/1 15 incoming"], ClassParts(plan.Row(Coil1000, "P-5/1")));
        Assert.Equal($"{Coil1250} planned-component P-4/1 2026-12-11 24: stock K-24 24 => covered", RowText(plan.Row(Coil1250, "P-4/1")));
        Assert.Equal(["stock lot K-24 24 new"], ClassParts(plan.Row(Coil1250, "P-4/1")));
        Assert.Equal($"{Coil2000} planned-component P-3/1 2026-12-11 33: stock K-21 33 => covered", RowText(plan.Row(Coil2000, "P-3/1")));
    }

    [Fact]
    public async Task MRP53_70_doors_buy_COIL_1000_from_V1_the_earliest_arrival_and_the_purchase_joins_P_5()
    {
        // [SCENARIO] MRP53
        var (k, d) = GPlanCut(new GPlanOptions { So1Quantity = 70m });

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=64 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 64]",
            $"P-2 production {Blank} B q=10 batches=10 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 9]",
            $"P-3 production {Blank} A q=22 batches=11 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 22]",
            $"P-4 production {Blank} C q=8 batches=8 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 8]",
            $"P-5 production {Blank} B q=25 batches=25 excess=0 start 2026-12-16 due 2026-12-17 late for [P-1/1 25]",
            $"P-6 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=15 order 2026-12-07 due 2026-12-14 late for [P-5/1 45]",
        ], plan.AllProposals);

        // P-6's two virtual coils of 30 m: 10 batches from coil 1 and 5 from coil 2 (one cut per source, batches summed).
        var p5 = plan.Proposal("P-5");
        Assert.Equal([$"{d.Po2}/1 incoming b=10 used=30", "P-6 purchase b=15 used=45 left=15"], Cuts(p5).Select(c => Txt(c, "class") == "purchase" ? CutLeftText(c) : CutText(c)));
        Assert.Equal("material=1237.5 byProducts=0 operations=75 total=1312.5 unit=52.5", CostText(p5));
        Assert.Equal("P-6", Opt(Cuts(p5)[1], "proposalId"));
        Assert.Equal((d.Po2, 1m), (Opt(Cuts(p5)[0], "orderNo"), NumOpt(Cuts(p5)[0], "lineNo")));

        var p51 = plan.Row(Coil1000, "P-5/1");
        Assert.Equal((75m, 30m, 45m, "proposed"), (Num(p51, "quantity"), Num(p51, "incoming"), Num(p51, "proposed"), Txt(p51, "status")));
        Assert.Equal([$"incoming order {d.Po2}/1 30 incoming", "proposed proposal P-6 45 purchase"], ClassParts(p51).Order(StringComparer.Ordinal));
        Assert.Equal(["P-2 9", "P-3 22", "P-4 8", "P-5 25"], ProposedBy(plan.Row(Blank, "P-1/1")));

        // The material of a cut proposal is already covered: phase 2 of COIL-1000 does not net P-5/1 again (no other proposal).
        Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == Coil1000);
    }

    // ==== MRP54, MRP55: the cheapest suitable material and vendor ==========================================================

    private static (InMemoryKernel Kernel, string So) NoStock(DateOnly requested)
    {
        var k = BaseKernel([.. GPlanParameters(), .. GSourcing(), .. GPatterns()]);
        return (k, ReleasedSale(k, Blank, 10m, requested));
    }

    [Fact]
    public async Task MRP54_with_every_pair_on_time_the_cheapest_cost_per_blank_wins_COIL_1000_from_V2()
    {
        // [SCENARIO] MRP54: per BLANK, COIL-1000 V2 48.000000 < COIL-2000 V1 51 < COIL-1000 V1 52.5 < COIL-1250 V2 54.
        var (k, so) = NoStock(new DateOnly(2027, 1, 11));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=0 order 2026-12-20 due 2027-01-10 for [P-2/1 30]",
            $"P-2 production {Blank} B q=10 batches=10 excess=0 start 2027-01-10 due 2027-01-11 for [{so}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["P-1 purchase b=10 used=30 left=0"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=30 item=30 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=450 byProducts=0 operations=30 total=480 unit=48", CostText(p2));
        Assert.Equal(
        [
            $"{Blank} sales-line {so}/1 2027-01-11 10: proposed P-2 10 => proposed",
            $"{Coil1000} planned-component P-2/1 2027-01-10 30: proposed P-1 30 => proposed",
        ], plan.AllRows);
        Assert.Equal(["proposed proposal P-1 30 purchase"], ClassParts(plan.Row(Coil1000, "P-2/1")));
        Assert.DoesNotContain(plan.WarningsByCode(), w => w.StartsWith("planning.rate-missing", StringComparison.Ordinal) || w.StartsWith("planning.no-sourcing", StringComparison.Ordinal));
    }

    [Fact]
    public async Task MRP55_a_need_on_28_Dec_rules_out_V2s_late_coil_and_buys_60_m_of_COIL_2000_from_V1()
    {
        // [SCENARIO] MRP55
        var (k, so) = NoStock(Dec(28));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=60 excess=45 order 2026-12-13 due 2026-12-27 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2026-12-27 due 2026-12-28 for [{so}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["P-1 purchase b=5 used=15 left=45"], Cuts(p2).Select(CutLeftText));
        Assert.Equal("material=495 byProducts=0 operations=15 total=510 unit=51", CostText(p2));
    }

    [Fact]
    public async Task MRP55_edge_with_no_pair_on_time_the_earliest_arrival_wins_whatever_its_cost()
    {
        // MRP53's rule on MRP54's givens: needed on 10 Dec (start 9 Dec), no pair arrives in time; COIL-1000 V1 arrives first
        // (14 Dec), so the cut starts on 14 Dec and is due 15 Dec, late, although COIL-1000 V2 is cheaper per blank.
        var (k, so) = NoStock(Dec(10));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=30 excess=0 order 2026-12-07 due 2026-12-14 late for [P-2/1 30]",
            $"P-2 production {Blank} B q=10 batches=10 excess=0 start 2026-12-14 due 2026-12-15 late for [{so}/1 10]",
        ], plan.AllProposals);
        Assert.Equal("late", Txt(plan.Row(Blank, $"{so}/1"), "status"));
    }

    // ==== MRP56, MRP57: first-fit decreasing and the tie-breaks =============================================================

    [Fact]
    public async Task MRP56_the_item_with_the_longer_piece_is_planned_first_and_gets_the_remnant()
    {
        // [SCENARIO] MRP56
        var k = Mrp56Kernel();
        var so6 = ReleasedSale(k, Blank, 2m, Dec(14));
        var so7 = ReleasedSale(k, BlankS, 1m, Dec(14));

        var plan = await CutPlanAsync(k, $"{Blank},{BlankS}");

        Assert.Contains($"{Blank} 0", plan.Scope);
        Assert.Contains($"{BlankS} 0", plan.Scope);
        Assert.Equal(
        [
            $"P-1 production {Blank} B q=2 batches=2 excess=0 start 2026-12-13 due 2026-12-14 for [{so6}/1 2]",
            $"P-2 production {BlankS} S1 q=1 batches=1 excess=0 start 2026-12-13 due 2026-12-14 for [{so7}/1 1]",
        ], plan.AllProposals);

        // K-23 keeps 1 m, below the shortest ℓ of any pattern of COIL-1000 (2.1 m): an end piece.
        Assert.Equal(["K-23 remnant b=2 used=6 left=1 end"], Cuts(plan.Proposal("P-1")).Select(CutLeftText));
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-22 new b=1 used=2.1 left=27.9"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=2.1 item=2.1 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=33.6 byProducts=0 operations=3 total=36.6 unit=36.6", CostText(p2));
        Assert.Equal(
        [
            $"{Blank} sales-line {so6}/1 2026-12-14 2: proposed P-1 2 => proposed",
            $"{BlankS} sales-line {so7}/1 2026-12-14 1: proposed P-2 1 => proposed",
            $"{Coil1000} planned-component P-1/1 2026-12-13 6: stock K-23 6 => covered",
            $"{Coil1000} planned-component P-2/1 2026-12-13 2.1: stock K-22 2.1 => covered",
        ], plan.AllRows);
    }

    [Fact]
    public async Task MRP57_two_remnants_at_equal_cost_the_shorter_available_length_goes_first()
    {
        // [SCENARIO] MRP57: K-26 (5 m) before K-23 (7 m); each gives 1 batch, in candidate order.
        var k = Mrp56Kernel(CoilIn(Coil1000, "K-26", 1000m, 5m, 16.00m, Dec(3)));
        var so6 = ReleasedSale(k, Blank, 2m, Dec(14));

        var plan = await CutPlanAsync(k, $"{Blank},{BlankS}");

        Assert.Equal([$"P-1 production {Blank} B q=2 batches=2 excess=0 start 2026-12-13 due 2026-12-14 for [{so6}/1 2]"], plan.AllProposals);
        Assert.Equal(["K-26 remnant b=1 used=3 left=2 end", "K-23 remnant b=1 used=3 left=4"], Cuts(plan.Proposal("P-1")).Select(CutLeftText));
        Assert.Equal(["stock lot K-23 3 remnant", "stock lot K-26 3 remnant"], ClassParts(plan.Row(Coil1000, "P-1/1")).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task MRP57_equal_cost_and_length_the_coil_key_decides_and_K_26_is_not_cut()
    {
        // [SCENARIO] MRP57: K-26 also 7 m: cost and length tie, so the coil key decides; K-23's 2 batches cover both blanks.
        var k = Mrp56Kernel(CoilIn(Coil1000, "K-26", 1000m, 7m, 16.00m, Dec(3)));
        ReleasedSale(k, Blank, 2m, Dec(14));

        var plan = await CutPlanAsync(k, $"{Blank},{BlankS}");

        Assert.Equal(["K-23 remnant b=2 used=6 left=1 end"], Cuts(plan.Proposal("P-1")).Select(CutLeftText));
        Assert.DoesNotContain(plan.Rows.SelectMany(r => Arr(r, "coverage")), p => Opt(p, "lot") == "K-26");
    }

    // ==== MRP58, MRP59, MRP60 ==============================================================================================

    [Fact]
    public async Task MRP58_a_wider_remnant_shows_its_width_scrap_and_a_yield_below_100()
    {
        // [SCENARIO] MRP58: K-23 corrected to 1010 mm: input 6.060 m², BLANK 6.000, width scrap 0.060; yield 99.01, scrap 0.99.
        var (k, d) = GPlanCut(more: new CorrectLotAttributes(Id(), Coil1000, "K-23", Coil(1010m, 30m, 471m)));

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(Mrp51Rows(d), plan.AllRows);
        Assert.Equal(Mrp51Proposals(d), plan.AllProposals);
        var cut = Assert.Single(Cuts(plan.Proposal("P-2")));
        Assert.Equal("K-23 remnant b=2 used=6 left=1 end", CutLeftText(cut));
        Assert.Equal("in=6.06 item=6 other=0 scrap=0.06 yield=99.01% scrap=0.99%", AreaText(cut));
        Assert.Equal(["stock lot K-23 6 remnant"], ClassParts(plan.Row(Coil1000, "P-2/1")));
    }

    [Fact]
    public async Task MRP59_with_pattern_B_blocked_the_remnant_has_no_fitting_pattern_and_opened_K_21_serves_both()
    {
        // [SCENARIO] MRP59: the rows and proposals of DOOR, BLANK and COIL-2000 are MRP10's, now as a cut from K-21.
        var (k, d) = GPlanCut(more: Pattern(Blank, "B", (Blank, 1000m, 1)) with { Blocked = true });

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(Mrp10Rows(d), plan.AllRows.Where(r => !r.StartsWith(Coil1000, StringComparison.Ordinal) && !r.StartsWith(Coil1250, StringComparison.Ordinal)));
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
        Assert.Equal(["K-21 opened b=3 used=9 left=24"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
        Assert.Equal(["stock lot K-21 9 opened"], ClassParts(plan.Row(Coil2000, "P-2/1")));

        // Erratum PE31: a blocked pattern gives no graph edge, but BOM alternative B still uses COIL-1000, so the scope
        // keeps it (and COIL-1250): MRP51's scope.
        Assert.Equal(Mrp51Scope, plan.Scope.Order(StringComparer.Ordinal));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "source") == "K-23");
    }

    [Fact]
    public async Task MRP60_the_proposals_page_by_two_and_the_cursor_carries_the_basis()
    {
        // [SCENARIO] MRP60: P-1, P-2; then P-3. A receipt of COIL-1000 between the pages changes the basis (MRP46).
        var (k, _) = GPlanCut();

        var page1 = await PageAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf), limit: 2);
        Assert.Equal(["P-1", "P-2"], page1.Rows.Select(WireJson).Select(p => Txt(p, "id")));
        Assert.NotNull(page1.Next);
        var page2 = await PageAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf), page1.Next, limit: 2);
        Assert.Equal(["P-3"], page2.Rows.Select(WireJson).Select(p => Txt(p, "id")));
        Assert.Null(page2.Next);
        Assert.Equal(["K-21 opened b=2 used=6 left=27"], Cuts(WireJson(page2.Rows[0])).Select(CutLeftText));

        Run(k, CoilIn(Coil1000, "K-29", 1000m, 30m, 16.00m, Dec(4)));
        var refused = await QueryRefusedAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf), page1.Next);
        Assert.Equal((PlanningErrors.PlanChanged, "after"), (refused.Code, refused.Field));
    }

    // ==== MRP63–MRP65: mixed-width patterns (decision 10) ===================================================================

    [Fact]
    public async Task MRP63_a_mixed_width_cut_of_BLANK_supplies_BLANK_9_from_its_due_date()
    {
        // [SCENARIO] MRP63
        var (k, blankSo, blank9So) = GMix();

        var plan = await CutPlanAsync(k, $"{Blank},{Blank9}");

        Assert.Equal([$"{Blank} 0", $"{Blank9} 0", $"{Coil1000} 1", $"{Coil2000} 1"], plan.Scope.Order(StringComparer.Ordinal));
        Assert.Equal([$"P-1 production {Blank} M q=4 batches=4 excess=0 start 2026-12-13 due 2026-12-14 for [{blankSo}/1 4]"], plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal(["K-31 new b=4 used=12 left=18"], Cuts(p1).Select(CutLeftText));
        Assert.Equal(["in=24 item=12 other=10.8 scrap=1.2 yield=50% scrap=5%"], Cuts(p1).Select(AreaText));
        Assert.Equal("material=384 byProducts=0 operations=12 total=396 unit=99", CostText(p1));
        Assert.Equal([$"{Blank9} 1"], ExcessPieces(p1));
        Assert.Equal(
        [
            $"{Blank} sales-line {blankSo}/1 2026-12-14 4: proposed P-1 4 => proposed",
            $"{Blank9} sales-line {blank9So}/1 2026-12-15 3: proposed P-1 3 => proposed",
            $"{Coil2000} planned-component P-1/1 2026-12-13 12: stock K-31 12 => covered",
        ], plan.AllRows);
    }

    [Fact]
    public async Task MRP64_BLANK_9_takes_all_four_pieces_and_cuts_the_other_two_from_K_32()
    {
        // [SCENARIO] MRP64
        var (k, blankSo, blank9So) = GMix(blank9Quantity: 6m);

        var plan = await CutPlanAsync(k, $"{Blank},{Blank9}");

        Assert.Equal(
        [
            $"P-1 production {Blank} M q=4 batches=4 excess=0 start 2026-12-13 due 2026-12-14 for [{blankSo}/1 4]",
            $"P-2 production {Blank9} N q=2 batches=2 excess=0 start 2026-12-14 due 2026-12-15 for [{blank9So}/1 2]",
        ], plan.AllProposals);
        Assert.Empty(ExcessPieces(plan.Proposal("P-1")));
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-32 new b=2 used=6 left=24"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=6 item=5.4 other=0 scrap=0.6 yield=90% scrap=10%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=96 byProducts=0 operations=6 total=102 unit=51", CostText(p2));
        Assert.Equal($"{Blank9} sales-line {blank9So}/1 2026-12-15 6: proposed P-1 4, proposed P-2 2 => proposed", RowText(plan.Row(Blank9, $"{blank9So}/1")));
        Assert.Equal($"{Coil1000} planned-component P-2/1 2026-12-14 6: stock K-32 6 => covered", RowText(plan.Row(Coil1000, "P-2/1")));
    }

    [Fact]
    public async Task MRP64_pieces_due_after_the_need_are_too_late_and_stay_excess_pieces()
    {
        // [SCENARIO] MRP64, BLANK-9 requested 13 Dec: P-1's pieces (due 14 Dec) are too late; P-2 covers all 6.
        var (k, _, blank9So) = GMix(blank9Quantity: 6m, blank9Requested: Dec(13));

        var plan = await CutPlanAsync(k, $"{Blank},{Blank9}");

        Assert.Equal([$"{Blank9} 4"], ExcessPieces(plan.Proposal("P-1")));
        Assert.Equal($"P-2 production {Blank9} N q=6 batches=6 excess=0 start 2026-12-12 due 2026-12-13 for [{blank9So}/1 6]", plan.AllProposals[1]);
        Assert.Equal(["K-32 new b=6 used=18 left=12"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
        Assert.Equal($"{Blank9} sales-line {blank9So}/1 2026-12-13 6: proposed P-2 6 => proposed", RowText(plan.Row(Blank9, $"{blank9So}/1")));
    }

    [Fact]
    public async Task MRP65_pieces_of_an_item_outside_the_scope_are_no_supply()
    {
        // [SCENARIO] MRP65, "pieces of an item outside the scope": reading BLANK alone, BLANK-9 is not in the scope (only
        // inputs are followed); P-1 is cut as in MRP63 and no BLANK-9 row exists.
        var (k, blankSo, _) = GMix();

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal([$"{Blank} 0", $"{Coil2000} 1"], plan.Scope.Where(s => !s.StartsWith(Coil1000, StringComparison.Ordinal)).Order(StringComparer.Ordinal));
        Assert.DoesNotContain(plan.Rows, r => Txt(r, "itemNo") == Blank9);
        Assert.Equal([$"P-1 production {Blank} M q=4 batches=4 excess=0 start 2026-12-13 due 2026-12-14 for [{blankSo}/1 4]"], plan.AllProposals);

        // Erratum PE31: the 4 BLANK-9 pieces (1 per batch × 4) are made and nothing in the read takes them, so they are
        // excess pieces, even though BLANK-9 is outside the scope (decision 10: never supply).
        Assert.Equal([$"{Blank9} 4"], ExcessPieces(plan.Proposal("P-1")));
    }

    [Fact]
    public async Task MRP65_a_by_product_STRIP_is_never_supply_STRIP_gets_its_own_proposal()
    {
        // [SCENARIO] MRP65: MRP52's P-4 (C) still makes STRIP 24 m, but STRIP's sales line takes nothing from it.
        var (k, _) = GPlanCut(new GPlanOptions { So1Quantity = 50m });
        var so8 = ReleasedSale(k, Strip, 10m, Dec(20));

        var plan = await CutPlanAsync(k, $"{Door},{Strip}");

        var stripRow = plan.Row(Strip, $"{so8}/1");
        var blankProposals = plan.Proposals.Where(p => Txt(p, "itemNo") == Blank).Select(p => Txt(p, "id")).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(Arr(stripRow, "coverage"), p => blankProposals.Contains(Opt(p, "proposalId") ?? ""));
        var stripProposal = Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == Strip);
        Assert.Equal(("purchase", 10m), (Txt(stripProposal, "kind"), Num(stripProposal, "quantity")));
        Assert.Equal([$"{Txt(stripProposal, "id")} 10"], ProposedBy(stripRow));

        // The BLANK proposals are MRP52's (their ids shift: STRIP, level 0, is planned before BLANK).
        Assert.Equal(
            ["A q=22 batches=11", "B q=10 batches=10", "B q=5 batches=5", "C q=8 batches=8"],
            plan.Proposals.Where(p => Txt(p, "itemNo") == Blank).Select(p => $"{Opt(p, "alternative")} q={N(Num(p, "quantity"))} batches={N(NumOpt(p, "batches") ?? 0m)}").Order(StringComparer.Ordinal));
        var c = plan.Proposals.Single(p => Txt(p, "itemNo") == Blank && Opt(p, "alternative") == "C");
        Assert.Equal(["in=30 item=24 other=6 scrap=0 yield=80% scrap=0%"], Cuts(c).Select(AreaText));
        Assert.Empty(ExcessPieces(c));
    }

    // ==== MRP66: the pattern is checked on each proposal's start date ======================================================

    private static Command[] BlankBV2() =>
    [
        CoBom(Blank, "V2", Dec(11), [Line(Coil1250, 3m)], [new BomOutput(Blank, 1m, Weight: 3.0m)], new BomAllocation(AllocationMethod.Physical), alternative: "B"),
        Certify(Blank, "V2").WithAlternative("B"),
    ];

    [Fact]
    public async Task MRP66_a_BOM_version_from_11_Dec_does_not_touch_a_joined_proposal_that_started_on_8_Dec()
    {
        // [SCENARIO] MRP66 as given: the result is MRP51's, with no warning. P-1/1's batch from K-23 joins P-2 (start 8 Dec,
        // V1), and a joined proposal keeps its start.
        var (k, d) = GPlanCut(more: BlankBV2());

        var plan = await CutPlanAsync(k, Door);

        Assert.Empty(plan.Warnings);
        AssertMrp51(plan, d);
    }

    [Fact]
    public async Task MRP66_without_a_window_the_remnant_would_start_a_proposal_on_V2_and_is_passed_over_with_one_warning()
    {
        // [SCENARIO] MRP66 with BLANK batchWindowDays 0.
        var (k, d) = GPlanCut(more: [.. BlankBV2(), GPlanParameter(Blank, p => p with { BatchWindowDays = 0 })]);

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(["planning.pattern-mismatch {alternative=B, item=BLANK, version=V2}"], plan.WarningsByCode());
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
            $"P-2 production {Blank} B q=1 batches=1 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1]",
            $"P-3 production {Blank} A q=4 batches=2 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 4]",
        ], plan.AllProposals);
        Assert.Equal(["K-23 remnant b=1 used=3 left=4"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
        Assert.Equal(["in=3 item=3 other=0 scrap=0 yield=100% scrap=0%"], Cuts(plan.Proposal("P-2")).Select(AreaText));
        Assert.Equal("material=48 byProducts=0 operations=3 total=51 unit=51", CostText(plan.Proposal("P-2")));
        Assert.Equal(["K-21 opened b=2 used=6 left=27"], Cuts(plan.Proposal("P-3")).Select(CutLeftText));
        Assert.Equal("material=192 byProducts=0 operations=6 total=198 unit=49.5", CostText(plan.Proposal("P-3")));
        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
            $"{Blank} planned-component P-1/1 2026-12-12 4: proposed P-3 4 => proposed",
            $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} planned-component P-2/1 2026-12-08 3: stock K-23 3 => covered",
            $"{Coil2000} planned-component P-3/1 2026-12-11 6: stock K-21 6 => covered",
        ], plan.AllRows);
    }

    // ==== edges the spec implies ==========================================================================================

    [Fact]
    public async Task Edge_incoming_material_splits_into_virtual_coils_of_nominal_length_and_no_batch_spans_two()
    {
        // Lot classes, class 4: an open purchase line of 52.5 m of COIL-1000 is two virtual coils, 30 m and 22.5 m (the last
        // one shorter). With ℓ 2.1 they give 14 + 10 = 24 batches, not ⌊52.5 ÷ 2.1⌋ = 25: a batch never spans two coils. The
        // 25th BLANK-S comes from a purchase of COIL-1000 (V1, on time for 19 Dec), which joins the same cut proposal.
        var k = BaseKernel(
        [
            .. GPlanParameters(),
            .. GSourcing(),
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], new BomAllocation(AllocationMethod.Physical), alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "S1", (BlankS, 1000m, 1)),
        ]);
        var po = No(Run(k, Po(V1, Dec(3), Plant, PoLine(Coil1000, 52.5m, 16.00m) with { ExpectedDate = Dec(10) })), "PO");
        Run(k, IssuePo(po));
        var so = ReleasedSale(k, BlankS, 25m, Dec(20));

        var plan = await CutPlanAsync(k, BlankS);

        var cutProposal = Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == BlankS);
        Assert.Equal((25m, 25m), (Num(cutProposal, "quantity"), NumOpt(cutProposal, "batches") ?? 0m));
        Assert.Equal([$"{po}/1 incoming b=24 used=50.4", $"{Txt(plan.Proposals.Single(p => Txt(p, "kind") == "purchase"), "id")} purchase b=1 used=2.1"], Cuts(cutProposal).Select(CutText));
        var purchase = Assert.Single(plan.Proposals, p => Txt(p, "kind") == "purchase");
        Assert.Equal((Coil1000, V1Name, 30m), (Txt(purchase, "itemNo"), Opt(purchase, "vendorName"), Num(purchase, "quantity")));
        Assert.Equal($"{BlankS} sales-line {so}/1 2026-12-20 25: proposed {Txt(cutProposal, "id")} 25 => proposed", RowText(plan.Row(BlankS, $"{so}/1")));
    }

    [Fact]
    public async Task Edge_a_late_receipt_of_the_cut_item_itself_is_a_class_4_candidate_before_any_purchase()
    {
        // Cutting: "phase 2's step 2 takes only its leftover stock and on-time receipts. Its late receipts become class 4
        // candidates (a receipt of the item itself fits with no width or length test)". DOOR 4 on 20 Dec needs BLANK 4 on
        // 18 Dec; a draft BLANK order (B, 2 batches) due 19 Dec is late for it and is taken before a purchase. The other 2
        // are cut from a purchase of COIL-1000 from V1 (on time for the cut's start, 17 Dec; cheapest of the on-time pairs).
        var k = BaseKernel([.. GPlanParameters(), .. GSourcing(), .. GPatterns()]);
        var mo = OrderNo(Run(k, CoOrder(Blank, 2m, Dec(16), "B") with { DueDate = Dec(19) }));
        var so = ReleasedSale(k, Door, 4m, Dec(20));

        var plan = await CutPlanAsync(k, Door);

        var blank = plan.Row(Blank, "P-1/1");
        Assert.Equal($"{Blank} planned-component P-1/1 2026-12-18 4: incoming {mo}/1 2026-12-19 2 late, proposed {ProposedBy(blank).Single().Split(' ')[0]} 2 => late", RowText(blank));
        // Erratum PE31: the part from the item's own late receipt shows class incoming.
        var lateOrder = Assert.Single(Arr(blank, "coverage"), p => Txt(p, "source") == "incoming");
        Assert.Equal(("incoming", true), (Opt(lateOrder, "class"), lateOrder.GetBool("late")));
        var cut = plan.Proposal(ProposedBy(blank).Single().Split(' ')[0]);
        Assert.Equal(($"{Blank}", "B", 2m), (Txt(cut, "itemNo"), Opt(cut, "alternative"), Num(cut, "quantity")));
        var source = Assert.Single(Cuts(cut));
        Assert.Equal("purchase", Txt(source, "class"));
        var purchase = plan.Proposal(Opt(source, "proposalId")!);
        Assert.Equal((Coil1000, V1Name, "2026-12-10", "2026-12-17"), (Txt(purchase, "itemNo"), Opt(purchase, "vendorName"), Opt(purchase, "orderDate"), Txt(purchase, "dueDate")));
        Assert.Equal($"P-1 production {Door} 1 q=4 excess=0 start 2026-12-18 due 2026-12-20 for [{so}/1 4]", plan.AllProposals[0]);
    }

    [Fact]
    public async Task Edge_PE31e_with_no_usable_sourcing_the_cut_draws_on_a_vendorless_purchase_of_the_first_alternatives_input()
    {
        // Erratum PE31(e) (orchestrator ruling, 5 Dec 2026): with no usable sourcing the cut step follows P1. The input of
        // the cut item's first alternative in alternative code order gets a purchase proposal with no vendor, sized to
        // batches × ℓ, warning planning.no-sourcing; it becomes class 5 virtual coils and the cut proposal draws on them,
        // so the requirement is covered. Material cost is unknown: materialCost, totalCost and costPerUnit are empty.
        // BLANK-S has two alternatives: S1 (its default, COIL-1000 2.1 m) and A2 (COIL-1250 2.5 m). "A2" < "S1", so the
        // purchase is of COIL-1250, not the default's COIL-1000. No stock, no orders, no sourcing at all.
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
        [
            .. GPlanParameters(),
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1250, 2.5m)], [new BomOutput(BlankS, 1m, Weight: 2.5m)], area, alternative: "A2"),
            Certify(BlankS, V1Code).WithAlternative("A2"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "S1", (BlankS, 1000m, 1)),
            Pattern(BlankS, "A2", (BlankS, 1000m, 1)),
        ]);
        var so = ReleasedSale(k, BlankS, 5m, new DateOnly(2027, 1, 20));

        var plan = await CutPlanAsync(k, BlankS);

        // The purchase is created first (lower id), with no vendor, sized to 5 batches × 2.5 m = 12.5 m, then in whole coils
        // (PE32 minor 2): one coil of COIL-1250's nominalLength 24.
        Assert.Equal(2, plan.Proposals.Length);
        var purchase = plan.Proposal("P-1");
        Assert.Equal(("purchase", Coil1250, 24m, null), (Txt(purchase, "kind"), Txt(purchase, "itemNo"), Num(purchase, "quantity"), Opt(purchase, "vendorName")));
        // Only COIL-1250 has a purchase, so only it warns no-sourcing. BLANK (the givens' certified BOM, outside the scope)
        // uses both coils, so the read also warns partial-scope for each (rule of Partial scope, PE9).
        Assert.Equal(
        [
            $"planning.no-sourcing {{item={Coil1250}}}",
            $"planning.partial-scope {{item={Coil1000}, usedBy={Blank}}}",
            $"planning.partial-scope {{item={Coil1250}, usedBy={Blank}}}",
        ], plan.WarningsByCode());

        // The cut proposal is alternative A2 and draws on the purchase as class 5 virtual coils: every cut proposal has cuts.
        var cut = plan.Proposal("P-2");
        Assert.Equal(("production", BlankS, "A2", 5m, 5m), (Txt(cut, "kind"), Txt(cut, "itemNo"), Opt(cut, "alternative"), Num(cut, "quantity"), NumOpt(cut, "batches") ?? 0m));
        Assert.Equal(["P-1 purchase b=5 used=12.5"], Cuts(cut).Select(CutText));
        Assert.Equal("P-1", Opt(Cuts(cut)[0], "proposalId"));

        // Dates follow P1's vendorless purchase: the material is due on the cut's start s = 20 Jan − 1, and the cut is due a
        // lead time later.
        Assert.Equal(("2027-01-19", "2027-01-20"), (Txt(cut, "startDate"), Txt(cut, "dueDate")));
        // The vendorless purchase is dated as in P1, with COIL-1250's leadTimeDays 10: ordered 9 Jan, due 19 Jan (PE31(e)).
        Assert.Equal(("2027-01-09", "2027-01-19"), (Opt(purchase, "orderDate"), Txt(purchase, "dueDate")));

        // Material cost unknown: the cost members are empty (null or absent), as on P1's vendorless purchase.
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null), (NumOpt(cut, "materialCost"), NumOpt(cut, "totalCost"), NumOpt(cut, "costPerUnit")));

        // The requirement is covered by the cut proposal; COIL-1250's planned component is covered by the purchase.
        Assert.Equal($"{BlankS} sales-line {so}/1 2027-01-20 5: proposed P-2 5 => proposed", RowText(plan.Row(BlankS, $"{so}/1")));
        Assert.Equal(["proposed proposal P-1 12.5 purchase"], ClassParts(plan.Row(Coil1250, "P-2/1")));
        Assert.DoesNotContain(plan.Rows, r => Txt(r, "itemNo") == Coil1000);
    }

    [Fact]
    public async Task Edge_lot_classes_K_22_with_6_m_reserved_is_still_new_and_a_narrow_long_coil_is_a_remnant()
    {
        // G-PATTERNS' class list (decision 8): K-22 has 30 of its 30 m on hand (6 reserved for MO-2) and is new (erratum
        // PE25: the class is by the quantity on hand, the fit and batches by what is available); K-25 (1000 mm wide, 12 m,
        // a COIL-2000 lot) is a remnant by width but no pattern of COIL-2000 fits it.
        var (k, _) = GPlanCut(new GPlanOptions { So1Quantity = 50m });

        var plan = await CutPlanAsync(k, Door);

        Assert.Contains("stock lot K-22 24 new", ClassParts(plan.Row(Coil1000, "P-2/1")));
        Assert.DoesNotContain(plan.Rows.SelectMany(r => Arr(r, "coverage")), p => Opt(p, "lot") == "K-25");
    }

    [Fact]
    public async Task Edge_a_plan_with_patterns_reads_nothing_outside_its_scope()
    {
        // O(scope) (MRP44) with P2's states: lots of a coil no scope item uses and a pattern of an item outside the scope add
        // no state read to MRP51's plan.
        var (bare, _) = GPlanCut();
        var (crowded, _) = GPlanCut();
        var area = new BomAllocation(AllocationMethod.Physical);
        Run(crowded, Item("COIL-500", "Steel coil 500 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true));
        Run(crowded, Item("SLAT", "Slat", "PCS", Products, CostingMethod.Fifo));
        Run(crowded, CoBom("SLAT", V1Code, Oct(1), [Line("COIL-500", 1m)], [new BomOutput("SLAT", 1m, Weight: 1m)], area));
        Run(crowded, Certify("SLAT", V1Code));
        Run(crowded, Pattern("SLAT", "1", ("SLAT", 100m, 5)));
        for (var i = 0; i < 20; i++)
        {
            Run(crowded, CoilIn("COIL-500", $"K5-{i:00}", 500m, 20m, 8.00m));
        }

        var bareStore = new CountingStateStore(bare);
        var bareplan = await CutPlanAsync(bare, Door, store: bareStore);
        var crowdedStore = new CountingStateStore(crowded);
        var crowdedPlan = await CutPlanAsync(crowded, Door, store: crowdedStore);

        Assert.Equal(bareplan.CutWhole(), crowdedPlan.CutWhole());
        Assert.Equal(bareStore.StatesRead, crowdedStore.StatesRead);
        Assert.Equal(bareplan.Basis, crowdedPlan.Basis);
    }

    [Fact]
    public async Task Edge_a_new_pattern_version_changes_the_basis()
    {
        // The basis covers the pattern states (Result): blocking C, which the plan does not even choose, gives a new basis.
        var (k, _) = GPlanCut();
        var before = await CutPlanAsync(k, Door);

        Run(k, Pattern(Blank, "C", (Blank, 1000m, 1), (Strip, 250m, 1)) with { Blocked = true });
        var after = await CutPlanAsync(k, Door);

        Assert.NotEqual(before.Basis, after.Basis);
        Assert.Equal(before.Whole(), after.Whole());
    }
}

internal static class CutJson
{
    public static bool GetBool(this JsonObject node, string member) => Bool(node, member);
}
