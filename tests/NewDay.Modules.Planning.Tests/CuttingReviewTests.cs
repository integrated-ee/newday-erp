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
/// The #548 review rulings (erratum PE32): M1 a purchase coil shorter than ℓ does not fit and no purchase stays without a
/// cut; M2 ℓ includes the BOM line's scrap; M3 new supply follows the material's replenishment; M4 a virtual coil with no
/// nominal width fits nothing; M5 dropped candidates and pairs warn; and the minors 1, 2, 3, 6, 7 and 11. Every plan is
/// read through <see cref="CuttingKit.CutPlanAsync"/> (conservation and cut consistency). The kernel is BLANK-S on the
/// base givens; BLANK (outside the read) adds partial-scope warnings, which <see cref="Warnings"/> leaves out.
/// </summary>
public sealed class CuttingReviewTests
{
    private const string Slab = "SLAB";
    private static readonly DateOnly Jan20 = new(2027, 1, 20);

    /// <summary>
    /// BLANK-S (production, lead 1, routing CUT 0.1 h) with alternative S1 = <paramref name="line"/> → BLANK-S 1 from
    /// <paramref name="validFrom"/> (default 1 Oct), its pattern S1 BLANK-S 1000 × 1, G-PLAN's parameters (changed by
    /// <paramref name="parameters"/>), then <paramref name="more"/>. No stock, no orders, no sourcing unless given.
    /// </summary>
    private static InMemoryKernel Solo(BomLine line, Command[] more, Func<SetItemPlanningParameters, SetItemPlanningParameters>? parameters = null, DateOnly? validFrom = null)
    {
        var area = new BomAllocation(AllocationMethod.Physical);
        return BaseKernel(
        [
            .. GPlanParameters(parameters),
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, validFrom ?? Oct(1), [line], [new BomOutput(BlankS, 1m, Weight: line.QuantityPer)], area, alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "S1", (BlankS, 1000m, 1)),
            .. more,
        ]);
    }

    private static Func<SetItemPlanningParameters, SetItemPlanningParameters> Coil1000With(Func<SetItemPlanningParameters, SetItemPlanningParameters> change) =>
        p => p.ItemNo == Coil1000 ? change(p) : p;

    /// <summary>The plan's warnings by code, without BLANK's partial-scope warnings (BLANK is outside every read here).</summary>
    private static string[] Warnings(Plan plan) =>
        [.. plan.WarningsByCode().Where(w => !w.StartsWith("planning.partial-scope", StringComparison.Ordinal))];

    private static JsonObject[] ProposalsOf(Plan plan, string item) => [.. plan.Proposals.Where(p => Txt(p, "itemNo") == item)];

    /// <summary>M1: every purchase proposal of a cut input is drawn on by at least one cut.</summary>
    private static void AssertEveryPurchaseIsCut(Plan plan, params string[] inputs)
    {
        var drawn = plan.Proposals.SelectMany(Cuts).Select(c => Opt(c, "proposalId")).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
        foreach (var purchase in plan.Proposals.Where(p => Txt(p, "kind") == "purchase" && inputs.Contains(Txt(p, "itemNo"))))
        {
            Assert.True(drawn.Contains(Txt(purchase, "id")), $"{ProposalText(purchase)} has no cut drawing on it.");
        }
    }

    // ==== M1 ==================================================================================================================

    [Fact]
    public async Task M1_a_purchase_coil_shorter_than_the_piece_length_does_not_fit_and_no_purchase_is_left_without_a_cut()
    {
        // PE32 M1: COIL-1000 nominalLength 2.5 < ℓ 3. A purchased coil of 2.5 m holds no batch of 3 m, so it is no candidate,
        // and no purchase proposal of COIL-1000 stays in the plan with nothing drawing on it.
        var k = Solo(Line(Coil1000, 3m), [.. GSourcing()], Coil1000With(p => p with { NominalLength = 2.5m }));
        ReleasedSale(k, BlankS, 2m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Empty(ProposalsOf(plan, Coil1000));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "class") == "purchase");
        AssertEveryPurchaseIsCut(plan, Coil1000, Coil1250, Coil2000);
    }

    // ==== M2 ==================================================================================================================

    [Fact]
    public async Task M2_the_piece_length_includes_the_BOM_lines_scrap_for_fit_batches_and_the_material_row()
    {
        // PE32 M2: ℓ = round6(3 × (1 + 5/100)) = 3.15. Two batches use 6.3 m, not 6. Remnant K-41 (6.2 m on hand) fits one
        // batch only (6.3 > 6.2; without the scrap it would take both), so the second comes from new coil K-40.
        var k = Solo(Line(Coil1000, 3m, scrap: 5m),
        [
            CoilIn(Coil1000, "K-40", 1000m, 30m, 16.00m),
            CoilIn(Coil1000, "K-41", 1000m, 30m, 16.00m),
            StockOut(Dec(2), Plant, ILine(Coil1000, 23.8m, "K-41")),
        ]);
        var so = ReleasedSale(k, BlankS, 2m, Dec(20));

        var plan = await CutPlanAsync(k, BlankS);

        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        Assert.Equal((2m, 2m), (Num(cut, "quantity"), NumOpt(cut, "batches") ?? 0m));
        Assert.Equal(["K-41 remnant b=1 used=3.15", "K-40 new b=1 used=3.15"], Cuts(cut).Select(CutText));
        // lengthLeft and the end piece use ℓ with scrap: K-41 keeps 3.05 < 3.15, an end piece (it would not be against ℓgeo 3).
        Assert.Equal(["K-41 remnant b=1 used=3.15 left=3.05 end", "K-40 new b=1 used=3.15 left=26.85"], Cuts(cut).Select(CutLeftText));

        // The areas are geometric, on the pattern's ℓgeo 3 without scrap: input 1000 mm × 1 × 3 m = 3 m², not 3.15.
        Assert.Equal(["in=3 item=3 other=0 scrap=0 yield=100% scrap=0%", "in=3 item=3 other=0 scrap=0 yield=100% scrap=0%"], Cuts(cut).Select(AreaText));

        // The material row is 6.3 m, covered by the two lots.
        var material = plan.Row(Coil1000, Txt(cut, "id") + "/1");
        Assert.Equal((6.3m, 6.3m, 0m), (Num(material, "quantity"), Num(material, "stock"), Num(material, "uncovered")));
        Assert.Equal($"{BlankS} sales-line {so}/1 2026-12-20 2: proposed {Txt(cut, "id")} 2 => proposed", RowText(plan.Row(BlankS, $"{so}/1")));
    }

    // ==== M3 ==================================================================================================================

    [Fact]
    public async Task M3_new_supply_of_a_material_with_replenishment_none_is_none_uncovered_and_warned()
    {
        // PE32 M3, none: COIL-1000 is not replenished by planning. With no stock or orders the cut step adds no purchase (its
        // sourcing is ignored); the quantity stays uncovered and the read warns replenishment-none once.
        var k = Solo(Line(Coil1000, 2.1m), [.. GSourcing()], Coil1000With(p => p with { Replenishment = PlanningReplenishment.None }));
        var so = ReleasedSale(k, BlankS, 2m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Empty(ProposalsOf(plan, Coil1000));
        Assert.Contains($"planning.replenishment-none {{item={Coil1000}}}", Warnings(plan));
        Assert.Single(Warnings(plan), w => w.StartsWith("planning.replenishment-none", StringComparison.Ordinal));
        // Ruling: the cut item's requirement stays uncovered (the BLANK-S sales row); no cut proposal is made for it (a cut
        // proposal always has cuts), and COIL-1000 gets no material row for it.
        Assert.Empty(ProposalsOf(plan, BlankS));
        var row = plan.Row(BlankS, $"{so}/1");
        Assert.Equal((2m, "uncovered"), (Num(row, "uncovered"), Txt(row, "status")));
        Assert.DoesNotContain(plan.Rows, r => Txt(r, "itemNo") == Coil1000);
    }

    [Fact]
    public async Task M3_new_supply_of_a_produced_material_is_a_production_proposal_whose_output_is_class_5_virtual_coils()
    {
        // PE32 M3, production: COIL-1000 is produced (BOM: SLAB 1 per m). The cut step's new supply is a P1 production
        // proposal of COIL-1000 (created first, lower id), and the cut draws on its output as class 5 virtual coils.
        var k = Solo(Line(Coil1000, 2.1m),
        [
            Item(Slab, "Steel slab", "M", Goods, CostingMethod.Fifo),
            Bom(Coil1000, V1Code, Oct(1), Line(Slab, 1m)),
            Certify(Coil1000, V1Code),
            Routing(Coil1000, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Slitting", RunHours: 0.01m)),
            CertifyRouting(Coil1000, V1Code),
            Params(Slab, PlanningReplenishment.Purchase, lead: 3),
            .. GSourcing(),
        ], Coil1000With(p => p with { Replenishment = PlanningReplenishment.Production, LeadTimeDays = 2 }));
        var so = ReleasedSale(k, BlankS, 2m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        var coil = Assert.Single(ProposalsOf(plan, Coil1000));
        Assert.Equal("production", Txt(coil, "kind"));
        // Sized in whole coils like a purchase: ⌈2 ÷ ⌊30 / 2.1⌋⌉ × 30 = 30 m (no minimum or multiple on COIL-1000).
        Assert.Equal(30m, Num(coil, "quantity"));
        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        var source = Assert.Single(Cuts(cut));
        Assert.Equal(("purchase", Txt(coil, "id"), 2m, 4.2m), (Txt(source, "class"), Opt(source, "proposalId"), Num(source, "batches"), Num(source, "lengthUsed")));
        Assert.True(int.Parse(Txt(coil, "id")[2..], System.Globalization.CultureInfo.InvariantCulture) < int.Parse(Txt(cut, "id")[2..], System.Globalization.CultureInfo.InvariantCulture), string.Join(" | ", plan.AllProposals));
        Assert.True(string.CompareOrdinal(Txt(coil, "dueDate"), Opt(cut, "startDate")) <= 0, string.Join(" | ", plan.AllProposals));
        Assert.Equal([$"{Txt(coil, "id")} 4.2"], ProposedBy(plan.Row(Coil1000, Txt(cut, "id") + "/1")));
        Assert.DoesNotContain(plan.Proposals, p => Txt(p, "kind") == "purchase" && Txt(p, "itemNo") == Coil1000);
        Assert.Equal($"{BlankS} sales-line {so}/1 2027-01-20 2: proposed {Txt(cut, "id")} 2 => proposed", RowText(plan.Row(BlankS, $"{so}/1")));
    }

    // ==== M4 ==================================================================================================================

    [Fact]
    public async Task M4_a_virtual_coil_without_a_nominal_width_fits_nothing_warns_once_and_orders_nothing_twice()
    {
        // PE32 M4: COIL-1000 has no nominalWidth. The open PO's virtual coils and a purchase's coils have no width, so no
        // pattern fits them; the read warns nominal-width-missing once, and proposes no COIL-1000 purchase on top of the PO.
        var k = Solo(Line(Coil1000, 2.1m), [.. GSourcing()], Coil1000With(p => p with { NominalWidth = null }));
        var po = No(Run(k, Po(V1, Dec(3), Plant, PoLine(Coil1000, 30m, 16.50m) with { ExpectedDate = Dec(10) })), "PO");
        Run(k, IssuePo(po));
        ReleasedSale(k, BlankS, 2m, Dec(20));
        ReleasedSale(k, BlankS, 3m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Equal([$"planning.nominal-width-missing {{item={Coil1000}}}"], Warnings(plan).Where(w => w.StartsWith("planning.nominal-width-missing", StringComparison.Ordinal)));
        Assert.Empty(ProposalsOf(plan, Coil1000));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "source") == $"{po}/1" || Txt(c, "class") is "incoming" or "purchase");
    }

    // ==== M5 ==================================================================================================================

    [Fact]
    public async Task M5_a_candidate_dropped_for_a_missing_BOM_version_warns_no_bom_version_once_per_item_and_date()
    {
        // PE32 M5: BLANK-S's only version is valid from 1 Jan 2027. Two sales lines on 20 Dec need cuts starting 19 Dec, when
        // no version is valid: K-40 is not cut, and the read warns no-bom-version once for (BLANK-S, 19 Dec).
        var k = Solo(Line(Coil1000, 2.1m), [CoilIn(Coil1000, "K-40", 1000m, 30m, 16.00m)], validFrom: new DateOnly(2027, 1, 1));
        ReleasedSale(k, BlankS, 2m, Dec(20));
        ReleasedSale(k, BlankS, 1m, Dec(20));

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Equal([$"planning.no-bom-version {{date=2026-12-19, item={BlankS}}}"], Warnings(plan).Where(w => w.StartsWith("planning.no-bom-version", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "source") == "K-40");
    }

    [Fact]
    public async Task M5_buying_for_an_alternative_whose_pattern_does_not_match_the_version_on_the_start_date_warns_pattern_mismatch()
    {
        // PE32 M5: BLANK-S S1's V2 (from 10 Jan 2027) cuts COIL-1250, not pattern S1's COIL-1000. A need on 20 Jan starts the
        // cut on 19 Jan under V2: the purchase pair (S1, COIL-1000) is dropped and warns pattern-mismatch (version V2) once.
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = Solo(Line(Coil1000, 2.1m),
        [
            .. GSourcing(),
            CoBom(BlankS, "V2", new DateOnly(2027, 1, 10), [Line(Coil1250, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, "V2").WithAlternative("S1"),
        ]);
        ReleasedSale(k, BlankS, 2m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Equal([$"planning.pattern-mismatch {{alternative=S1, item={BlankS}, version=V2}}"], Warnings(plan).Where(w => w.StartsWith("planning.pattern-mismatch", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "class") == "purchase");
        AssertEveryPurchaseIsCut(plan, Coil1000);
    }

    // ==== PE32 (n)-(o): slitting chain, whole coils after a join ===============================================================

    private const string Coil500 = "COIL-500";

    [Fact]
    public async Task PE32n_a_produced_material_that_is_itself_cut_is_no_cut_step_supply_and_warns_cut_chain_unsupported()
    {
        // PE32 (n): COIL-500 is production-replenished and itself a cut item (alternative SL: COIL-2000 1 m → COIL-500 4,
        // pattern SL COIL-500 500 × 4). BLANK-S's pattern takes COIL-500, of which there is no stock. The cut step of
        // BLANK-S makes no production supply of COIL-500: BLANK-S's 2 stay uncovered and the read warns
        // cut-chain-unsupported once. COIL-500's own sales line (25 Jan, after BLANK-S's would-be cut start 19 Jan) is
        // planned by COIL-500's own cut step: a cut proposal of SL from K-50, joined to no non-cut proposal.
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
        [
            .. GPlanParameters(),
            Item(Coil500, "Steel coil 2 mm × 500 mm", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true).WithDefaultBomAlternative("SL"),
            CoBom(Coil500, V1Code, Oct(1), [Line(Coil2000, 1m)], [new BomOutput(Coil500, 4m, Weight: 1m)], area, alternative: "SL"),
            Certify(Coil500, V1Code).WithAlternative("SL"),
            Routing(Coil500, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Slitting", RunHours: 0.01m)),
            CertifyRouting(Coil500, V1Code),
            Params(Coil500, PlanningReplenishment.Production, lead: 1, nominalLength: 30m, nominalWidth: 500m, remnantLength: 10m),
            Pattern(Coil500, "SL", (Coil500, 500m, 4)),
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("S1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil500, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, V1Code).WithAlternative("S1"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "S1", (BlankS, 500m, 1)),
            .. GSourcing(),
            CoilIn(Coil2000, "K-50", 2000m, 30m, 32.00m),
        ]);
        var blankSo = ReleasedSale(k, BlankS, 2m, Jan20);
        var coilSo = ReleasedSale(k, Coil500, 5m, new DateOnly(2027, 1, 25));

        var plan = await CutPlanAsync(k, BlankS);

        // X's part stays uncovered; no proposal of BLANK-S (a cut proposal always has cuts).
        var x = plan.Row(BlankS, $"{blankSo}/1");
        Assert.Equal((2m, "uncovered"), (Num(x, "uncovered"), Txt(x, "status")));
        Assert.Empty(ProposalsOf(plan, BlankS));
        Assert.Equal([$"planning.cut-chain-unsupported {{item={BlankS}, material={Coil500}}}"], Warnings(plan).Where(w => w.StartsWith("planning.cut-chain-unsupported", StringComparison.Ordinal)));

        // C's own demand: one cut proposal of SL, 2 batches (5 ÷ 4 → 2) from K-50, 2 × 1 m, quantity 8, excess 3; no non-cut
        // production of COIL-500 and nothing it joins.
        var c = Assert.Single(ProposalsOf(plan, Coil500));
        Assert.Equal(("production", "SL", 8m, 2m, 3m), (Txt(c, "kind"), Opt(c, "alternative"), Num(c, "quantity"), NumOpt(c, "batches") ?? 0m, Num(c, "excess")));
        var cut = Assert.Single(Cuts(c));
        Assert.Equal(("K-50", 2m, 2m), (Txt(cut, "source"), Num(cut, "batches"), Num(cut, "lengthUsed")));
        Assert.Equal([$"{Txt(c, "id")} 5"], ProposedBy(plan.Row(Coil500, $"{coilSo}/1")));
        Assert.Equal(0m, Num(plan.Row(Coil500, $"{coilSo}/1"), "uncovered"));
    }

    [Fact]
    public async Task PE32o_a_cut_step_purchase_resized_by_a_join_stays_in_whole_coils_200_m_not_110()
    {
        // PE32 (o), the reviewer's example: COIL-1000 nominalLength 100, sourcing with no minimum or multiple. BLANK-S's cut
        // (10 batches × 3 m = 30 m) buys one 100 m coil, due 19 Jan. COIL-1000's own sales line of 80 m on 19 Jan takes the
        // 70 m left and joins the purchase for the other 10: 110 m is resized in whole coils to 200 m.
        var k = Solo(Line(Coil1000, 3m), [Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 0m, 0m)], Coil1000With(p => p with { NominalLength = 100m }));
        ReleasedSale(k, BlankS, 10m, Jan20);
        var coilSo = ReleasedSale(k, Coil1000, 80m, new DateOnly(2027, 1, 19));

        var plan = await CutPlanAsync(k, BlankS);

        var purchase = Assert.Single(ProposalsOf(plan, Coil1000));
        Assert.Equal(("purchase", 200m, "2027-01-19"), (Txt(purchase, "kind"), Num(purchase, "quantity"), Txt(purchase, "dueDate")));
        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        Assert.Equal([$"{Txt(purchase, "id")} purchase b=10 used=30"], Cuts(cut).Select(CutText));
        var row = plan.Row(Coil1000, $"{coilSo}/1");
        Assert.Equal(0m, Num(row, "uncovered"));
        Assert.Equal([$"{Txt(purchase, "id")} 80"], ProposedBy(row));
    }

    // ==== minors ==============================================================================================================

    [Fact]
    public async Task Minor1_when_the_first_alternatives_coil_has_sourcing_but_is_too_narrow_the_next_gets_the_vendorless_purchase()
    {
        // PE32 minor 1: A1 (default; COIL-1000 2.1 m, sourcing V1) and B2 (COIL-1250 2.5 m, no sourcing). COIL-1000's nominal
        // width is now 900 < 1000, so A1's purchase coils are too narrow; B2 gets the no-vendor purchase of COIL-1250, sized
        // in whole coils (2 × 2.5 = 5 m → one coil of 24 m, minor 2).
        var area = new BomAllocation(AllocationMethod.Physical);
        var k = BaseKernel(
        [
            .. GPlanParameters(),
            Item(BlankS, "Short door blank", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot).WithDefaultBomAlternative("A1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 1m, Weight: 2.1m)], area, alternative: "A1"),
            Certify(BlankS, V1Code).WithAlternative("A1"),
            CoBom(BlankS, V1Code, Oct(1), [Line(Coil1250, 2.5m)], [new BomOutput(BlankS, 1m, Weight: 2.5m)], area, alternative: "B2"),
            Certify(BlankS, V1Code).WithAlternative("B2"),
            Routing(BlankS, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(BlankS, V1Code),
            Params(BlankS, PlanningReplenishment.Production, lead: 1),
            Pattern(BlankS, "A1", (BlankS, 1000m, 1)),
            Pattern(BlankS, "B2", (BlankS, 1000m, 1)),
            Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 0m, 0m),
            GPlanParameter(Coil1000, p => p with { NominalWidth = 900m }),
        ]);
        ReleasedSale(k, BlankS, 2m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        Assert.Empty(ProposalsOf(plan, Coil1000));
        var purchase = Assert.Single(ProposalsOf(plan, Coil1250));
        Assert.Equal(("purchase", 24m, (string?)null), (Txt(purchase, "kind"), Num(purchase, "quantity"), Opt(purchase, "vendorName")));
        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        Assert.Equal("B2", Opt(cut, "alternative"));
        Assert.Equal([$"{Txt(purchase, "id")} purchase b=2 used=5"], Cuts(cut).Select(CutText));
        Assert.Contains($"planning.no-sourcing {{item={Coil1250}}}", Warnings(plan));
        Assert.DoesNotContain($"planning.no-sourcing {{item={Coil1000}}}", Warnings(plan));
    }

    [Fact]
    public async Task Minor2_a_purchase_for_cuts_is_sized_in_whole_coils_20_batches_of_2_1_m_buy_60_m_in_one_proposal()
    {
        // PE32 minor 2: ℓ 2.1, nominalLength 30, sourcing with no minimum or multiple. 20 batches need 42 m; a 30 m coil holds
        // 14, so two coils: one purchase of 60 m (not 42), and one cut of 20 batches drawing on it.
        var k = Solo(Line(Coil1000, 2.1m), [Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 0m, 0m)]);
        ReleasedSale(k, BlankS, 20m, Jan20);

        var plan = await CutPlanAsync(k, BlankS);

        var purchase = Assert.Single(ProposalsOf(plan, Coil1000));
        Assert.Equal(("purchase", 60m, V1Name), (Txt(purchase, "kind"), Num(purchase, "quantity"), Opt(purchase, "vendorName")));
        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        Assert.Equal([$"{Txt(purchase, "id")} purchase b=20 used=42"], Cuts(cut).Select(CutText));
        AssertEveryPurchaseIsCut(plan, Coil1000);
    }

    [Fact]
    public async Task Minor3_a_production_receipt_coil_with_no_cost_sorts_after_a_costed_coil_and_leaves_the_cost_members_empty()
    {
        // PE32 minor 3: two class 4 coils of COIL-1000 arrive on 12 Dec: PO-x (16.50 per m) and a draft order of COIL-1000
        // (from SLAB, of which there is no stock: no cost). Same date, so cost decides and the costless coil sorts last.
        // 15 batches of 2.1 m: 14 from the PO's 30 m coil, 1 from the order's. With a cut of unknown cost the proposal's
        // materialCost, totalCost and costPerUnit are empty.
        var k = Solo(Line(Coil1000, 2.1m),
        [
            Item(Slab, "Steel slab", "M", Goods, CostingMethod.Fifo),
            Bom(Coil1000, V1Code, Oct(1), Line(Slab, 1m)),
            Certify(Coil1000, V1Code),
            Routing(Coil1000, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Slitting", RunHours: 0.01m)),
            CertifyRouting(Coil1000, V1Code),
        ]);
        var mo = OrderNo(Run(k, CreateOrder(Coil1000, 30m, Dec(10)) with { DueDate = Dec(12) }));
        var po = No(Run(k, Po(V1, Dec(3), Plant, PoLine(Coil1000, 30m, 16.50m) with { ExpectedDate = Dec(12) })), "PO");
        Run(k, IssuePo(po));
        ReleasedSale(k, BlankS, 15m, Dec(20));

        var plan = await CutPlanAsync(k, BlankS);

        var cut = Assert.Single(ProposalsOf(plan, BlankS));
        var cuts = Cuts(cut);
        Assert.Equal(2, cuts.Length);
        Assert.Equal($"{po}/1 incoming b=14 used=29.4", CutText(cuts[0]));
        Assert.Equal(("incoming", 1m, 2.1m), (Txt(cuts[1], "class"), Num(cuts[1], "batches"), Num(cuts[1], "lengthUsed")));
        Assert.StartsWith(mo, Txt(cuts[1], "source"), StringComparison.Ordinal);
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null), (NumOpt(cut, "materialCost"), NumOpt(cut, "totalCost"), NumOpt(cut, "costPerUnit")));
    }

    [Fact]
    public async Task Minor6_pattern_pieces_of_the_planned_item_other_than_the_BOM_output_per_batch_are_a_mismatch()
    {
        // PE32 minor 6: S1's V2 (from 10 Jan 2027) has the same input but makes BLANK-S 2 per batch; the pattern makes 1. A cut
        // starting 19 Jan (V2) does not match: K-40 is not cut for it and the read warns pattern-mismatch (version V2). The
        // control, a cut starting 19 Dec (V1), cuts K-40.
        var area = new BomAllocation(AllocationMethod.Physical);
        InMemoryKernel Kernel() => Solo(Line(Coil1000, 2.1m),
        [
            CoilIn(Coil1000, "K-40", 1000m, 30m, 16.00m),
            CoBom(BlankS, "V2", new DateOnly(2027, 1, 10), [Line(Coil1000, 2.1m)], [new BomOutput(BlankS, 2m, Weight: 2.1m)], area, alternative: "S1"),
            Certify(BlankS, "V2").WithAlternative("S1"),
        ]);

        var late = Kernel();
        ReleasedSale(late, BlankS, 2m, Jan20);
        var mismatch = await CutPlanAsync(late, BlankS);

        Assert.Equal([$"planning.pattern-mismatch {{alternative=S1, item={BlankS}, version=V2}}"], Warnings(mismatch).Where(w => w.StartsWith("planning.pattern-mismatch", StringComparison.Ordinal)));
        Assert.DoesNotContain(mismatch.Proposals.SelectMany(Cuts), c => Txt(c, "source") == "K-40");

        var early = Kernel();
        ReleasedSale(early, BlankS, 2m, Dec(20));
        var match = await CutPlanAsync(early, BlankS);

        Assert.DoesNotContain(Warnings(match), w => w.StartsWith("planning.pattern-mismatch", StringComparison.Ordinal));
        Assert.Equal(["K-40 new b=2 used=4.2"], Assert.Single(ProposalsOf(match, BlankS)).Let(Cuts).Select(CutText));
    }

    [Theory]
    [InlineData("2.2", "2200000", 3)]
    [InlineData("0.001", "1000000", 0)]
    public async Task Minor7_a_tiny_nominal_length_with_a_large_PO_stays_bounded_and_fast(string nominalLength, string poQuantity, int batchesFromPo)
    {
        // PE32 minor 7: 2,200,000 m in 2.2 m coils is a million virtual coils; 1,000,000 m in 1 mm coils a billion (none fits
        // ℓ 2.1). The read must not enumerate them: it stays well under 10 s and takes 3 batches from the first coils (or none).
        var k = Solo(Line(Coil1000, 2.1m), [], Coil1000With(p => p with { NominalLength = Num(nominalLength) }));
        var po = No(Run(k, Po(V1, Dec(3), Plant, PoLine(Coil1000, Num(poQuantity), 16.50m) with { ExpectedDate = Dec(10) })), "PO");
        Run(k, IssuePo(po));
        ReleasedSale(k, BlankS, 3m, Dec(20));

        // Run off the test thread with a 10 s bound, so an enumerating implementation fails instead of hanging the run.
        var plan = await Task.Run(() => CutPlanAsync(k, BlankS), PlanningKit.Ct).WaitAsync(TimeSpan.FromSeconds(10), PlanningKit.Ct);

        var fromPo = plan.Proposals.SelectMany(Cuts).Where(c => Txt(c, "source") == $"{po}/1").Sum(c => Num(c, "batches"));
        Assert.Equal(batchesFromPo, fromPo);
        if (batchesFromPo > 0)
        {
            Assert.Equal([$"{po}/1 incoming b=3 used=6.3"], Assert.Single(ProposalsOf(plan, BlankS)).Let(Cuts).Select(CutText));
        }
    }

    [Fact]
    public void Minor11_a_pattern_of_an_unknown_alternative_is_refused_bom_alternative_unknown_on_alternative()
    {
        // PE32 minor 11: BLANK has alternatives A, B and C; Z is none of them. A refusal writes nothing.
        var k = BaseKernel();

        Error(Refuse(k, Pattern(Blank, "Z", (Blank, 1000m, 1))), "planning.bom-alternative-unknown", "alternative");

        Assert.Null(k.Load(PatternStream(Blank, "Z")).State);
    }
}

file static class LetExtension
{
    public static TResult Let<T, TResult>(this T value, Func<T, TResult> f) => f(value);
}
