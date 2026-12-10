using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md decision 23 (#600): a purchase with a chosen sourcing is raised to the larger of the sourcing's
/// and the item's minimum, then up to a whole multiple of the sourcing's multiple, or the item's when the sourcing sets
/// none. MRP37–MRP37f (§4, P1's purchase proposals) and MRP55b (§6, the cut step's purchased material). Production
/// proposals and purchases without a vendor keep the item's parameters.
/// </summary>
public sealed class MinimumsTests
{
    // ==== givens ===========================================================================================================

    /// <summary>
    /// MRP23's given (G-PLAN, COIL-1000 safety stock 40, SO-3 C1 COIL-1000 80 requested 20 Dec) with COIL-1000's
    /// <paramref name="minimum"/> and <paramref name="multiple"/> at PLANT. With <paramref name="v1"/> set, COIL-1000's V1
    /// sourcing has that minimum and multiple instead of G-SOURCING's 30 and 30 (every other sourcing as G-SOURCING).
    /// </summary>
    private static (InMemoryKernel Kernel, GPlanDocs Docs, string So3) Mrp23With(decimal minimum, decimal multiple, (decimal Minimum, decimal Multiple)? v1 = null)
    {
        var parameters = GPlanParameter(Coil1000, p => p with { SafetyStock = 40m, MinimumQuantity = minimum, OrderMultiple = multiple });
        Command[] sourcing = v1 is { } s
            ? [.. GSourcing().Cast<SetSourcing>().Select(x => x.ItemNo == Coil1000 && x.VendorId == V1 ? x with { MinimumQuantity = s.Minimum, OrderMultiple = s.Multiple } : x)]
            : [];
        var (k, d) = GPlan(new GPlanOptions { Sourcing = v1 is null }, [.. sourcing, parameters]);
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(20));
        return (k, d, so3);
    }

    /// <summary>MRP35's given (MRP30 with both COIL-1000 sourcings blocked; SO-3 COIL-1000 80 on 10 Jan 2027) with COIL-1000's minimum and multiple.</summary>
    private static (InMemoryKernel Kernel, string So3) Mrp35With(decimal minimum, decimal multiple)
    {
        var (k, _) = GPlan(
            new GPlanOptions { Sourcing = false },
            Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m, blocked: true),
            Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m, blocked: true),
            GPlanParameter(Coil1000, p => p with { MinimumQuantity = minimum, OrderMultiple = multiple }));
        return (k, ReleasedSale(k, Coil1000, 80m, Jan(10)));
    }

    /// <summary>MRP23's rows: the item's minimum changes P-1's quantity, never what P-1 serves.</summary>
    private static string[] Mrp23Rows(GPlanDocs d, string so3) =>
    [
        $"{Coil1000} safety-stock - 2026-12-07 40: stock K-22 24, stock K-23 7, incoming {d.Po2}/1 2026-12-16 9 late => late",
        $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
        $"{Coil1000} sales-line {so3}/1 2026-12-20 80: incoming {d.Po2}/1 2026-12-16 21, proposed P-1 59 => proposed",
    ];

    private static string Mrp23P1(string so3, decimal quantity) =>
        $"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q={N(quantity)} excess={N(quantity - 59m)} order 2026-12-13 due 2026-12-20 for [{so3}/1 59]";

    // ==== §4 MRP37–MRP37f ==================================================================================================

    [Fact]
    public async Task MRP37_an_item_minimum_above_the_sourcings_raises_the_purchase_to_120()
    {
        // [SCENARIO] MRP37: 59 → max(30, 100) = 100 → V1's multiple 30 → 120, excess 61. Before #600 it was 60.
        var (k, d, so3) = Mrp23With(100m, 0m);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(Mrp23Rows(d, so3), plan.AllRows);
        Assert.Equal([Mrp23P1(so3, 120m)], plan.AllProposals);
        var p1 = plan.Proposal("P-1");
        Assert.Equal((V1.ToString("D"), 120m, 61m), (Opt(p1, "vendorId"), Num(p1, "quantity"), Num(p1, "excess")));
        Assert.False(Bool(p1, "late"));
    }

    [Fact]
    public async Task MRP37_the_proposals_query_answers_P1_with_120()
    {
        // [SCENARIO] MRP37 through planning.proposals?itemNo=COIL-1000…
        var (k, _, so3) = Mrp23With(100m, 0m);
        var plan = await PlanAsync(k, Coil1000);

        var (rows, _) = await QueryAllAsync(k, PlanningReadNames.Proposals, Filters(Coil1000, AsOf));

        var row = Assert.Single(rows);
        Assert.Equal(Mrp23P1(so3, 120m), ProposalText(row));
        Assert.Equal(plan.Basis, Txt(row, "basis"));
    }

    [Fact]
    public async Task MRP37b_a_smaller_item_minimum_leaves_the_sourcings_and_MRP23s_60()
    {
        // [SCENARIO] MRP37b: 59 → max(30, 20) = 30 → 59 → multiple 30 → 60, excess 1.
        var (k, d, so3) = Mrp23With(20m, 0m);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(Mrp23Rows(d, so3), plan.AllRows);
        Assert.Equal([Mrp23P1(so3, 60m)], plan.AllProposals);
    }

    [Fact]
    public async Task MRP37c_the_sourcings_multiple_wins_over_the_items_so_100_becomes_120_not_100_or_125()
    {
        // [SCENARIO] MRP37c: COIL-1000 minimum 100 and multiple 25; V1 sets multiple 30, so 100 → 120.
        var (k, _, so3) = Mrp23With(100m, 25m);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([Mrp23P1(so3, 120m)], plan.AllProposals);
    }

    [Fact]
    public async Task MRP37d_a_sourcing_without_minimum_or_multiple_takes_the_items_minimum_and_multiple()
    {
        // [SCENARIO] MRP37d: V1 minimum 0, multiple 0; COIL-1000 minimum 70, multiple 25: 59 → 70 → 75, excess 16. V1 is
        // still the choice (on time, as MRP23); V2 as given.
        var (k, d, so3) = Mrp23With(70m, 25m, v1: (0m, 0m));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal(Mrp23Rows(d, so3), plan.AllRows);
        Assert.Equal([Mrp23P1(so3, 75m)], plan.AllProposals);
    }

    [Fact]
    public async Task MRP37e_without_a_vendor_the_item_parameters_alone_size_the_purchase()
    {
        // [SCENARIO] MRP37e: both sourcings blocked; COIL-1000 minimum 25, multiple 10: 19 → 25 → 30, as before #600.
        var (k, so3) = Mrp35With(25m, 10m);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=30 excess=11 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
        Assert.Null(Opt(plan.Proposal("P-1"), "vendorId"));
        Assert.Contains($"planning.no-sourcing {{item={Coil1000}}}", plan.WarningsByCode());
    }

    [Fact]
    public async Task MRP37e_edge_a_blocked_sourcings_minimum_and_multiple_never_apply()
    {
        // MRP37e with numbers that tell the sources apart: COIL-1000 minimum 21, multiple 4: 19 → 21 → 24. The blocked
        // sourcings (minimum 30, multiple 30) are not chosen, so neither 30 (their minimum or multiple) nor 32
        // (max(30, 21) to the item's 4) is right.
        var (k, so3) = Mrp35With(21m, 4m);

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"P-1 purchase {Coil1000} no-vendor - q=24 excess=5 order 2027-01-03 due 2027-01-10 for [{so3}/1 19]"], plan.AllProposals);
    }

    [Fact]
    public async Task MRP37f_a_production_proposal_uses_the_items_parameters_only()
    {
        // [SCENARIO] MRP37f: MRP27 (DOOR minimum 10, multiple 5): P-1 DOOR 10, excess 6, unchanged by #600.
        var (k, d) = GPlan(more: GPlanParameter(Door, p => p with { MinimumQuantity = 10m, OrderMultiple = 5m }));

        var plan = await PlanAsync(k, Door);

        Assert.Equal($"P-1 production {Door} 1 q=10 excess=6 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]", plan.AllProposals[0]);
        Assert.Equal(10m, Num(plan.Row(Blank, "P-1/1"), "quantity"));
    }

    /// <summary>
    /// Decision 23 at its edges, on MRP23's given (P-1 V1 serves 59): (V1's minimum, V1's multiple, the item's minimum,
    /// the item's multiple) → quantity. The quantity is raised to max(sourcing minimum, item minimum), then up to a whole
    /// multiple of the sourcing's multiple when it is set, else of the item's.
    /// </summary>
    [Theory]
    [InlineData(30, 30, 100, 0, 120)] // MRP37
    [InlineData(30, 30, 20, 0, 60)] // MRP37b
    [InlineData(30, 30, 100, 25, 120)] // MRP37c
    [InlineData(0, 0, 70, 25, 75)] // MRP37d
    [InlineData(0, 30, 100, 0, 120)] // no sourcing minimum: the item's 100, then V1's 30
    [InlineData(30, 0, 0, 25, 75)] // no sourcing multiple: the item's 25 (59 → 75)
    [InlineData(30, 0, 100, 25, 100)] // the item's minimum and, with no sourcing multiple, the item's multiple
    [InlineData(100, 30, 30, 0, 120)] // the sourcing's minimum is the larger
    [InlineData(100, 0, 70, 0, 100)] // the sourcing's minimum is the larger, nothing rounds it
    [InlineData(60, 0, 60, 0, 60)] // equal minimums
    [InlineData(30, 30, 59, 0, 60)] // the item's minimum equals what P-1 serves
    [InlineData(0, 0, 0, 0, 59)] // nothing set: exactly what P-1 serves
    public async Task MRP37_edge_the_larger_minimum_then_the_sourcings_multiple_else_the_items(int sourcingMinimum, int sourcingMultiple, int itemMinimum, int itemMultiple, int quantity)
    {
        var (k, _, so3) = Mrp23With(itemMinimum, itemMultiple, v1: (sourcingMinimum, sourcingMultiple));

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([Mrp23P1(so3, quantity)], plan.AllProposals);
    }

    [Fact]
    public async Task MRP37_edge_decimal_minimum_and_multiple_are_kept_exactly()
    {
        // Decision 23 with decimals (parameters have 6 decimals): V1 minimum 0, multiple 0.5; COIL-1000 minimum 60.25:
        // 59 → 60.25 → 60.5, excess 1.5. A rounding to whole units or to 2 decimals before the multiple would differ.
        var (k, _, so3) = Mrp23With(60.25m, 0m, v1: (0m, 0.5m));

        var plan = await PlanAsync(k, Coil1000);

        var p1 = plan.Proposal("P-1");
        Assert.Equal((60.5m, 1.5m), (Num(p1, "quantity"), Num(p1, "excess")));
        Assert.Equal([Mrp23P1(so3, 60.5m)], plan.AllProposals);
    }

    // ==== §6 MRP55b ========================================================================================================

    /// <summary>
    /// MRP55's given (MRP54: master data, G-PATTERNS, no stock or orders; SO-5 BLANK 10 requested 28 Dec) with COIL-2000's
    /// <paramref name="minimum"/> and <paramref name="multiple"/> at PLANT and, when <paramref name="v1"/> is set, COIL-2000's V1
    /// sourcing with that minimum and multiple instead of G-SOURCING's 60 and 60.
    /// </summary>
    private static (InMemoryKernel Kernel, string So) Mrp55With(decimal minimum, decimal multiple = 0m, (decimal Minimum, decimal Multiple)? v1 = null)
    {
        var sourcing = GSourcing().Cast<SetSourcing>()
            .Select(s => v1 is { } x && s.ItemNo == Coil2000 && s.VendorId == V1 ? s with { MinimumQuantity = x.Minimum, OrderMultiple = x.Multiple } : s);
        var k = BaseKernel(
        [
            .. GPlanParameters(p => p.ItemNo == Coil2000 ? p with { MinimumQuantity = minimum, OrderMultiple = multiple } : p),
            .. sourcing,
            .. GPatterns(),
        ]);
        return (k, ReleasedSale(k, Blank, 10m, Dec(28)));
    }

    [Fact]
    public async Task MRP55b_the_cut_steps_purchased_material_takes_the_items_larger_minimum_120_m_in_two_coils()
    {
        // [SCENARIO] MRP55b: 15 m → one coil 60 m → max(60, 90) = 90 → V1's multiple 60 → 120 m × 33.00; P-2 as MRP55
        // (BLANK A, 5 batches from P-1's first coil); 105 m of P-1 left (lengthLeft sums a purchase's virtual coils).
        var (k, so) = Mrp55With(90m);

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=120 excess=105 order 2026-12-13 due 2026-12-27 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2026-12-27 due 2026-12-28 for [{so}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["P-1 purchase b=5 used=15 left=105"], Cuts(p2).Select(CutLeftText));
        Assert.Equal("P-1", Opt(Cuts(p2)[0], "proposalId"));
        Assert.Equal("material=495 byProducts=0 operations=15 total=510 unit=51", CostText(p2));
        Assert.Equal(["proposed proposal P-1 15 purchase"], ClassParts(plan.Row(Coil2000, "P-2/1")));
    }

    /// <summary>
    /// MRP55b at its edges: (the item's minimum, the item's multiple, V1's minimum, V1's multiple) → P-1's quantity. The
    /// cut step sizes the purchase to whole coils of 60 m first (15 m → 60), then to the larger minimum, then to a whole
    /// multiple of the sourcing's multiple, else the item's (decision 23, PE32(2)).
    /// </summary>
    [Theory]
    [InlineData(90, 0, 60, 60, 120)] // MRP55b
    [InlineData(130, 0, 60, 60, 180)] // the item's minimum, three coils
    [InlineData(50, 0, 60, 60, 60)] // the item's minimum is below one coil
    [InlineData(100, 0, 150, 0, 150)] // the sourcing's minimum is the larger; nothing rounds it
    [InlineData(150, 0, 100, 0, 150)] // the item's minimum is the larger; nothing rounds it
    [InlineData(90, 25, 0, 0, 100)] // no sourcing minimum or multiple: the item's 90, then the item's 25
    [InlineData(90, 25, 0, 60, 120)] // the sourcing's multiple wins over the item's
    public async Task MRP55b_edge_the_cut_steps_purchase_takes_the_larger_minimum_then_the_sourcings_multiple_else_the_items(int itemMinimum, int itemMultiple, int sourcingMinimum, int sourcingMultiple, int quantity)
    {
        var (k, so) = Mrp55With(itemMinimum, itemMultiple, v1: (sourcingMinimum, sourcingMultiple));

        var plan = await CutPlanAsync(k, Blank);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q={quantity} excess={quantity - 15} order 2026-12-13 due 2026-12-27 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2026-12-27 due 2026-12-28 for [{so}/1 10]",
        ], plan.AllProposals);
    }
}
