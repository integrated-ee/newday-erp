using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// docs/specs/planning-extensions.md X3, "Derived values": the expected rows of PX48–PX57 were derived by hand and must be
/// checked against the planner's actual output (MRP10/51/54/55/57/71). These tests do that on today's planner, with the
/// cut slot unbound. A bound provider's effect is reproduced with a given whose unbound plan must be the same: a blocked
/// sourcing for a provider that picks another vendor or declines, a blocked pattern or a narrowed lot for a provider that
/// puts another coil first, a sourcing and coil length that make the built-in sizing equal to <c>toy.exact</c>'s answer.
/// They pass before and after X3; a failure here is an erratum of the spec's derived values, not of the implementation.
/// The values that today's tests already pin (MRP51–MRP57, MRP66) are cited, not repeated.
/// </summary>
public sealed class CutRuleDerivationTests
{
    private static readonly DateOnly Jan10 = new(2027, 1, 10);
    private static readonly DateOnly Jan11 = new(2027, 1, 11);

    /// <summary>MRP54's givens (no stock or orders, G-PATTERNS) with <paramref name="sourcing"/> in place of G-SOURCING.</summary>
    private static (InMemoryKernel Kernel, string So) NoStock(DateOnly requested, Command[] sourcing, params Command[] more)
    {
        var k = BaseKernel([.. GPlanParameters(), .. sourcing, .. GPatterns(), .. more]);
        return (k, ReleasedSale(k, Blank, 10m, requested));
    }

    private static Command[] SourcingWithout(params (string Item, Guid Vendor)[] blocked) =>
        [.. GSourcing().Cast<SetSourcing>().Select(s => blocked.Contains((s.ItemNo, s.VendorId)) ? s with { Blocked = true } : s)];

    // ==== PX48 ================================================================================================================

    [Fact]
    public async Task PX48_derived_K_23_keeps_4_m_after_MO_1s_one_batch_when_P_1_1_is_asked()
    {
        // PX48: "The second request (P-1/1, 12 Dec, Remaining 4) has K-23 at 4 m". MRP51: MO-1/1's 1 is one B batch of 3 m
        // from K-23 (7 m), and P-1/1's 4 is still uncovered when the cut step reaches it (P-2 has no excess: B makes 1).
        // MRP51's whole plan is CuttingTests.MRP51_*; its order of classes, MRP52's (K-23, K-21, K-22 before K-24, PO-2 on
        // 16 Dec) gives the built-in answer [2, 0, 1, 4, 3].
        var (k, d) = GPlanCut(more: GPlanParameter(Blank, p => p with { BatchWindowDays = 0 }));

        var plan = await CutPlanAsync(k, Door);

        // Without the window P-1/1 cannot join P-2, so what K-23 gives each requirement shows: MO-1/1 1 batch, then P-1/1
        // only 1 batch of 3 m (it has 4 m, not 7 and not 6), then K-21 on A for the rest.
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
            $"P-2 production {Blank} B q=1 batches=1 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1]",
            $"P-3 production {Blank} B q=1 batches=1 excess=0 start 2026-12-11 due 2026-12-12 for [P-1/1 1]",
            $"P-4 production {Blank} A q=4 batches=2 excess=1 start 2026-12-11 due 2026-12-12 for [P-1/1 3]",
        ], plan.AllProposals);
        Assert.Equal(["K-23 remnant b=1 used=3"], Cuts(plan.Proposal("P-2")).Select(CutText));
        Assert.Equal(["K-23 remnant b=1 used=3"], Cuts(plan.Proposal("P-3")).Select(CutText));
        Assert.Equal(["K-21 opened b=2 used=6 left=27"], Cuts(plan.Proposal("P-4")).Select(CutLeftText));
    }

    // ==== PX49, PX52: the cost per BLANK of each pair, and A first once COIL-1000 V2 is out ======================================

    [Fact]
    public async Task PX49_PX52_derived_with_COIL_1000_V2_out_COIL_2000_V1_wins_at_51_and_buys_60_m_ordered_27_Dec()
    {
        // PX49 (A's cut cost per unit 51.000000) and PX52 (toy.prefer-v1 takes B's V2 out; A then wins at 51 < 52.5 < 54).
        var (k, so) = NoStock(Jan11, SourcingWithout((Coil1000, V2)));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=60 excess=45 order 2026-12-27 due 2027-01-10 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2027-01-10 due 2027-01-11 for [{so}/1 10]",
        ], plan.AllProposals);
        Assert.Equal("material=495 byProducts=0 operations=15 total=510 unit=51", CostText(plan.Proposal("P-2")));
        Assert.Equal(["P-1 purchase b=5 used=15 left=45"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
    }

    [Fact]
    public async Task PX49_derived_COIL_1000_V1_costs_52_5_per_BLANK()
    {
        // PX49: B's Cut.CostPerUnit for V1 is 52.500000 (16.50 × 3 + 3.00).
        var (k, _) = NoStock(Jan11, SourcingWithout((Coil1000, V2), (Coil2000, V1)));

        var plan = await CutPlanAsync(k, Blank);

        var cut = Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == Blank);
        Assert.Equal("B", Opt(cut, "alternative"));
        Assert.Equal("material=495 byProducts=0 operations=30 total=525 unit=52.5", CostText(cut));
        Assert.Equal($"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=30 excess=0 order 2027-01-03 due 2027-01-10 for [P-2/1 30]", plan.AllProposals[0]);
    }

    [Fact]
    public async Task PX49_derived_COIL_1250_V2_costs_54_per_BLANK()
    {
        // PX49: C's Cut.CostPerUnit is 54.000000 (19.000000 × 3 − 6.00 + 3.00).
        var (k, _) = NoStock(Jan11, SourcingWithout((Coil1000, V2), (Coil2000, V1), (Coil1000, V1)));

        var plan = await CutPlanAsync(k, Blank);

        var cut = Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == Blank);
        Assert.Equal("C", Opt(cut, "alternative"));
        Assert.Equal(54m, Num(cut, "costPerUnit"));
        Assert.Equal($"P-1 purchase {Coil1250} {V2Name} 20.52 USD q=48 excess=18 order 2026-12-31 due 2027-01-10 for [P-2/1 30]", plan.AllProposals[0]);
    }

    [Fact]
    public async Task PX49_derived_MRP54_buys_30_m_of_COIL_1000_from_V2_the_lot_size_is_30()
    {
        // PX49's lot-size ask: Served 30 (10 batches × 3), CoilLength 30, minimum and multiple 30, built-in 30.
        var (k, _) = NoStock(Jan11, GSourcing());

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal($"P-1 purchase {Coil1000} {V2Name} 16.2 USD q=30 excess=0 order 2026-12-20 due 2027-01-10 for [P-2/1 30]", plan.AllProposals[0]);
        Assert.Equal(48m, Num(plan.Proposal("P-2"), "costPerUnit"));
    }

    // ==== PX50 ===================================================================================================================

    [Fact]
    public async Task PX50_derived_K_21_first_gives_P_2_A_with_3_batches_from_K_21_as_MRP71s_P_2()
    {
        // PX50 (toy.cut-cheapest puts K-21 first in both asks). Pattern B blocked takes the two cheaper-class B candidates
        // away the same way (K-22, K-23 and PO-2 are B only; K-24 C costs 57.00 > 49.50): MRP59's plan.
        var (k, d) = GPlanCut(more: GPatterns().Cast<SetCutPattern>().Where(p => p.Alternative == "B").Select(p => p with { CommandId = Id(), Blocked = true }).ToArray());

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
        Assert.Equal(Mrp10Rows(d).Where(r => r.StartsWith(Blank + " ", StringComparison.Ordinal)), plan.RowsOf(Blank));
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-21 opened b=3 used=9 left=24"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=18 item=18 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=288 byProducts=0 operations=9 total=297 unit=49.5", CostText(p2));
        Assert.Equal(["stock lot K-21 9 opened"], ClassParts(plan.Row(Coil2000, "P-2/1")));
        Assert.Equal($"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-21 9 => covered", RowText(plan.Row(Coil2000, "P-2/1")));
    }

    // ==== PX53, PX53b ============================================================================================================

    [Fact]
    public async Task PX53_derived_with_no_usable_sourcing_the_vendorless_purchase_is_60_m_of_COIL_2000_ordered_27_Dec()
    {
        // PX53 (every ask declines) and PX53b (A has no usable version, B and C decline): no offer is left, so the vendorless
        // purchase of PE31(e) for A, the first alternative whose purchased input fits. With every sourcing blocked the
        // unbound plan takes the same path.
        var (k, so) = NoStock(Jan11, SourcingWithout((Coil1000, V1), (Coil1000, V2), (Coil2000, V1), (Coil1250, V2)));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} no-vendor - q=60 excess=45 order 2026-12-27 due 2027-01-10 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2027-01-10 due 2027-01-11 for [{so}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null), (NumOpt(p2, "materialCost"), NumOpt(p2, "totalCost"), NumOpt(p2, "costPerUnit")));
        Assert.Contains($"planning.no-sourcing {{item={Coil2000}}}", plan.WarningsByCode());
    }

    // ==== PX54, PX55 =============================================================================================================

    [Fact]
    public async Task PX54_derived_an_exact_15_m_purchase_is_one_virtual_coil_and_P_2s_cut_leaves_0_m()
    {
        // PX54: toy.exact answers Served 15 (5 batches × 3 m; MRP55's pegging P-2/1 15). With no coil length, minimum or
        // multiple, the built-in sizing is batches × ℓ = 15 too, one virtual coil: the plan PX54 expects.
        var (k, so) = NoStock(Dec(28), [.. SourcingWithout().Cast<SetSourcing>().Select(s => s.ItemNo == Coil2000 ? s with { MinimumQuantity = 0m, OrderMultiple = 0m } : s)],
            GPlanParameter(Coil2000, p => p with { NominalLength = null }));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=15 excess=0 order 2026-12-13 due 2026-12-27 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2026-12-27 due 2026-12-28 for [{so}/1 10]",
        ], plan.AllProposals);
        Assert.Equal(["P-1 purchase b=5 used=15 left=0"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
    }

    // ==== PX57 ===================================================================================================================

    [Fact]
    public async Task PX57_derived_K_22_first_gives_P_2_B_with_5_batches_from_K_22_and_9_m_left()
    {
        // PX57 (toy.cut-preferred-coil puts K-22 first in both asks). K-23 narrowed to 900 mm and patterns A and C blocked
        // leave K-22 the first fitting candidate in both asks (PO-2 is incoming), so the unbound plan is PX57's.
        var (k, d) = GPlanCut(more:
        [
            new CorrectLotAttributes(Id(), Coil1000, "K-23", Coil(900m, 30m, 471m)),
            .. GPatterns().Cast<SetCutPattern>().Where(p => p.Alternative != "B").Select(p => p with { CommandId = Id(), Blocked = true }),
        ]);

        var plan = await CutPlanAsync(k, Door);

        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]",
            $"P-2 production {Blank} B q=5 batches=5 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 4]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-22 new b=5 used=15 left=9"], Cuts(p2).Select(CutLeftText));
        Assert.Equal("material=240 byProducts=0 operations=15 total=255 unit=51", CostText(p2));
        Assert.Equal($"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered", RowText(plan.Row(Coil1000, $"{d.Mo2}/1")));
        Assert.Equal($"{Coil1000} planned-component P-2/1 2026-12-08 15: stock K-22 15 => covered", RowText(plan.Row(Coil1000, "P-2/1")));
        Assert.Equal(["stock lot K-22 15 new"], ClassParts(plan.Row(Coil1000, "P-2/1")));
    }
}
