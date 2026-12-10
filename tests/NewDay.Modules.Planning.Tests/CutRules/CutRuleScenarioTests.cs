using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Planning.Tests.Rules;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.CutRules.CutRulesKit;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// docs/specs/planning-extensions.md X3 scenarios PX46–PX63 (PX45 is in NewDay.Contracts.Tests; PX56 is
/// <see cref="CutRuleBuiltInTests"/>; PX64–PX69 are <see cref="CutRuleProposalTests"/>): the cut step asks
/// <c>planning.cut-candidate-order</c> at stages <c>coils</c> and <c>new-supply</c>, asks <c>planning.sourcing-choice</c> per
/// alternative and <c>planning.lot-size</c> for the supply it creates, a bound provider's answer changes the plan as the
/// spec's expected rows say, a refused rule refuses the read with the kernel's typed error, and the binding enters the
/// basis. In memory, the P2 givens with G-RULES; every plan read is checked for conservation and cut consistency.
/// </summary>
public sealed class CutRuleScenarioTests
{
    private static readonly string[] Mrp51ProposalTexts =
    [
        "P-1 production DOOR 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{SO1}/1 4]",
        "P-2 production BLANK B q=2 batches=2 excess=0 start 2026-12-08 due 2026-12-09 for [{MO1}/1 1, P-1/1 1]",
        "P-3 production BLANK A q=4 batches=2 excess=1 start 2026-12-11 due 2026-12-12 for [P-1/1 3]",
    ];

    private static string[] Mrp51Proposals(GPlanDocs d) => [.. Mrp51ProposalTexts.Select(t => t.Replace("{SO1}", d.So1, StringComparison.Ordinal).Replace("{MO1}", d.Mo1, StringComparison.Ordinal))];

    /// <summary>MRP51's plan read without G-RULES and without a rule session: the reference of "identical to MRP51".</summary>
    private static async Task<Plan> Mrp51Reference() => await CutPlanAsync(GPlanCut().Kernel, Door);

    private static async Task<Plan> Mrp54Reference(DateOnly? requested = null) => await CutPlanAsync(Mrp54Plain(requested).Kernel, Blank);

    // ==== §7 Declarations and the default ==================================================================================

    [Fact]
    public void PX46_the_planner_version_is_unchanged()
    {
        // [SCENARIO] PX46: "PlannerVersion is unchanged" (P3's value; X3 changes no unbound plan).
        Assert.Equal("planning-p3", PlanLoader.PlannerVersion);
    }

    [Fact]
    public void PX46_the_six_slots_are_listed_in_declaration_order_with_the_cut_slot_fifth()
    {
        // [SCENARIO] PX46 / PX3-1: the fifth entry of PlanningRules.Slots; PXE1 public names. C1 (#610) appends the sixth.
        Assert.Equal(
            [PlanningRules.SourcingChoiceSlot, PlanningRules.DemandOrderSlot, PlanningRules.SupplyOrderSlot, PlanningRules.LotSizeSlot, CutSlot, PlanningRules.DraftOrderJoinSlot],
            PlanningRules.Slots);
        Assert.Equal(CutSlot, PlanningRules.CutCandidates.Name);
        Assert.Equal(SlotMode.Chained, PlanningRules.CutCandidates.Mode);
    }

    [Fact]
    public async Task PX47_G_RULES_installed_and_unbound_MRP51_is_identical_and_no_provider_runs()
    {
        // [SCENARIO] PX47: rows, proposals, cuts, warnings and basis equal MRP51 read on a kernel without G-RULES.
        var w = Mrp51();
        var reference = await Mrp51Reference();

        var plan = await RuleCutPlanAsync(w.Kernel, Door);

        Assert.Equal(Mrp51Proposals(w.Docs!), plan.AllProposals);
        Assert.Equal(reference.CutWhole(), plan.CutWhole());
        Assert.Equal(reference.Basis, plan.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public async Task PX48_bound_to_record_cuts_MRP51_is_unchanged_and_the_first_coils_request_lists_five_candidates()
    {
        // [SCENARIO] PX48 (derived values checked in CutRuleDerivationTests.PX48_*).
        var w = Mrp51();
        var reference = await Mrp51Reference();
        Bind(w.Kernel, CutSlot, CutRuleToys.RecordCuts);

        var plan = await RuleCutPlanAsync(w.Kernel, Door);

        Assert.Equal(reference.CutWhole(), plan.CutWhole());
        Assert.NotEqual(reference.Basis, plan.Basis);

        var asks = CutAsks(w.Spy, CutRuleToys.RecordCuts);
        Assert.All(asks, a => Assert.Equal(CutStage.Coils, a.Request.Stage));
        var first = asks[0];
        var d = w.Docs!;
        Assert.Equal(
            (Company, Plant, Blank, AsOf, CutStage.Coils, RequirementKind.ProductionComponent, (string?)d.Mo1, 1, Dec(9), 1m),
            (first.Request.Company, first.Request.LocationCode, first.Request.ItemNo, first.Request.AsOf, first.Request.Stage, first.Request.Kind, first.Request.Document, first.Request.LineNo, first.Request.NeededOn, first.Request.Remaining));

        // Five entries in canonical order: alternative, input item, lots before receipts; K-25 (1000 < 2000) is not offered.
        CutCandidateEntry[] expected =
        [
            new(CutSourceKind.Lot, LotClass.Opened, "A", Coil2000, "K-21", null, 0, null, 0, 1, 2000m, 33m, null, Dec(8), 3m, 2m, 32m, 49.5m, 0, null),
            new(CutSourceKind.Lot, LotClass.New, "B", Coil1000, "K-22", null, 0, null, 0, 1, 1000m, 24m, null, Dec(8), 3m, 1m, 16m, 51m, 0, null),
            new(CutSourceKind.Lot, LotClass.Remnant, "B", Coil1000, "K-23", null, 0, null, 0, 1, 1000m, 7m, null, Dec(8), 3m, 1m, 16m, 51m, 1, null),
            new(CutSourceKind.Receipt, LotClass.Incoming, "B", Coil1000, null, d.Po2, 1, null, 0, 1, 1000m, 30m, Dec(16), Dec(16), 3m, 1m, 16.5m, 52.5m, 2, null),
            new(CutSourceKind.Lot, LotClass.New, "C", Coil1250, "K-24", null, 0, null, 0, 1, 1250m, 24m, null, Dec(8), 3m, 1m, 20m, 57m, 0, null),
        ];
        Assert.True(expected.SequenceEqual(first.Request.Candidates), "Expected:\n" + string.Join("\n", expected.Select(EntryText)) + "\nActual:\n" + string.Join("\n", first.Request.Candidates.Select(EntryText)));
        Assert.DoesNotContain(first.Request.Candidates, c => c.Lot == "K-25");

        // The built-in answer: remnant K-23, opened K-21, new K-22 (51.00) before new K-24 (57.00), incoming PO-2.
        Assert.Equal([2, 0, 1, 4, 3], first.Previous.Order);
        Assert.Equal(first.Previous.Order, first.Result!.Order);

        // The second request: P-1/1, 12 Dec, Remaining 4, with K-23 at 4 m after MO-1/1's batch.
        var second = asks[1];
        Assert.Equal((RequirementKind.PlannedComponent, (string?)"P-1", 1, Dec(12), 4m), (second.Request.Kind, second.Request.Document, second.Request.LineNo, second.Request.NeededOn, second.Request.Remaining));
        Assert.Equal(4m, Assert.Single(second.Request.Candidates, c => c.Lot == "K-23").AvailableLength);
        Assert.Equal(2, asks.Count);
    }

    [Fact]
    public async Task PX49_bound_to_recorders_MRP54_asks_sourcing_per_alternative_with_cut_costs_then_one_new_supply_and_one_lot_size()
    {
        // [SCENARIO] PX49 (derived values checked in CutRuleDerivationTests.PX49_*).
        var w = Mrp54();
        var reference = await Mrp54Reference();
        Bind(w.Kernel, SourcingSlot, "toy.record-sourcing");
        Bind(w.Kernel, CutSlot, CutRuleToys.RecordCuts);
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        Assert.Equal(reference.CutWhole(), plan.CutWhole());

        // Sourcing: A, B, C in code order, each with NeededOn 10 Jan 2027 (s = 11 Jan − BLANK's lead 1).
        var sourcing = w.Spy.Of<SourcingChoiceRequest, SourcingChoice>("toy.record-sourcing");
        Assert.Equal([Coil2000, Coil1000, Coil1250], sourcing.Select(a => a.Request.ItemNo));
        Assert.All(sourcing, a => Assert.Equal((Company, Plant, AsOf, Jan10), (a.Request.Company, a.Request.LocationCode, a.Request.AsOf, a.Request.NeededOn)));

        var a = sourcing[0];
        Assert.Equal([new SourcingCandidate(V1, V1Name, Dec(1), "EUR", 33.00m, 14, 60m, 60m, Dec(27), Jan10, true, 33.000000m)], a.Request.Candidates);
        AssertCut(a.Request.Cut, "A", 51.000000m);
        Assert.Equal(0, a.Previous.Candidate);

        var b = sourcing[1];
        Assert.Equal(
        [
            new SourcingCandidate(V1, V1Name, Dec(1), "EUR", 16.50m, 7, 30m, 30m, new DateOnly(2027, 1, 3), Jan10, true, 16.500000m),
            new SourcingCandidate(V2, V2Name, Dec(1), Usd, 16.20m, 21, 30m, 30m, Dec(20), Jan10, true, 15.000000m),
        ],
            b.Request.Candidates);
        AssertCut(b.Request.Cut, "B", 52.500000m, 48.000000m);
        Assert.Equal(1, b.Previous.Candidate);

        var c = sourcing[2];
        Assert.Equal([new SourcingCandidate(V2, V2Name, Dec(1), Usd, 20.52m, 10, 24m, 24m, Dec(31), Jan10, true, 19.000000m)], c.Request.Candidates);
        AssertCut(c.Request.Cut, "C", 54.000000m);

        // Stage coils is never asked (no stock or receipts); one new-supply request.
        var cuts = CutAsks(w.Spy, CutRuleToys.RecordCuts);
        var ask = Assert.Single(cuts);
        Assert.Equal(
            (CutStage.NewSupply, Blank, RequirementKind.SalesLine, (string?)w.So, 1, Jan11, 10m),
            (ask.Request.Stage, ask.Request.ItemNo, ask.Request.Kind, ask.Request.Document, ask.Request.LineNo, ask.Request.NeededOn, ask.Request.Remaining));
        CutCandidateEntry[] offers =
        [
            NewPurchase("A", Coil2000, 2000m, 2m, 33m, 51m, new CutSupplyOffer(V1, V1Name, Dec(1), "EUR", 33.00m, 14, Dec(27), Jan10, true)),
            NewPurchase("B", Coil1000, 1000m, 1m, 15m, 48m, new CutSupplyOffer(V2, V2Name, Dec(1), Usd, 16.20m, 21, Dec(20), Jan10, true)),
            NewPurchase("C", Coil1250, 1250m, 1m, 19m, 54m, new CutSupplyOffer(V2, V2Name, Dec(1), Usd, 20.52m, 10, Dec(31), Jan10, true)),
        ];
        Assert.True(offers.SequenceEqual(ask.Request.Candidates), "Actual:\n" + string.Join("\n", ask.Request.Candidates.Select(EntryText)));
        Assert.Equal([1, 0, 2], ask.Previous.Order);

        // Lot size: one ask, for P-1 at creation; the cut proposal's own size is not asked (PX3-7).
        var lots = w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots");
        var lot = Assert.Single(lots);
        Assert.Equal(
            new LotSizeRequest(Company, Plant, Coil1000, ProposalKind.Purchase, "P-1", V2, null, Dec(20), Jan10, 30m, 30m, 30m, false, null) with { Cut = new CutSupplySize(30m, 3m, 10m, null), SourcingMinimumQuantity = 30m, SourcingOrderMultiple = 30m },
            lot.Request);
        Assert.Equal(new LotSize(30m, null), lot.Previous);
    }

    private static CutCandidateEntry NewPurchase(string alternative, string material, decimal width, decimal n, decimal m, decimal costPerUnit, CutSupplyOffer offer) =>
        new(CutSourceKind.NewPurchase, LotClass.Purchase, alternative, material, null, null, 0, null, 0, 0, width, null, Jan10, Jan10, 3m, n, m, costPerUnit, null, offer);

    private static void AssertCut(SourcingCutNeed? cut, string alternative, params decimal[] costPerUnit)
    {
        Assert.NotNull(cut);
        Assert.Equal((Blank, alternative), (cut.CutItemNo, cut.Alternative));
        Assert.Equal(costPerUnit.Select(x => (decimal?)x), cut.CostPerUnit);
    }

    [Fact]
    public async Task PX49_edge_a_plain_purchase_need_has_no_cut_member()
    {
        // PX3-3: "It is null for a plain purchase need". MRP23's COIL-1000 purchase need (X1 PX24's ask).
        var w = Mrp23();
        Bind(w.Kernel, SourcingSlot, "toy.record-sourcing");
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        await RulePlanAsync(w.Kernel, Coil1000);

        Assert.Null(Assert.Single(w.Spy.Of<SourcingChoiceRequest, SourcingChoice>("toy.record-sourcing")).Request.Cut);
        Assert.Null(Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.record-lots")).Request.Cut);
    }

    // ==== §8 Bound providers ===============================================================================================

    [Fact]
    public async Task PX50_cut_cheapest_cuts_K_21_first_for_both_requirements_and_P_2_is_A_with_3_batches()
    {
        // [SCENARIO] PX50 (derived values checked in CutRuleDerivationTests.PX50_*).
        var w = Mrp51();
        var reference = await Mrp51Reference();
        Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var d = w.Docs!;

        var plan = await RuleCutPlanAsync(w.Kernel, Door);

        var first = CutAsks(w.Spy, CutRuleToys.Cheapest)[0];
        Assert.Equal("K-21", first.Request.Candidates[first.Result!.Order[0]].Lot);

        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
        Assert.Equal(Mrp10Rows(d).Where(r => r.StartsWith(Blank + " ", StringComparison.Ordinal)), plan.RowsOf(Blank));
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["K-21 opened b=3 used=9 left=24"], Cuts(p2).Select(CutLeftText));
        Assert.Equal(["in=18 item=18 other=0 scrap=0 yield=100% scrap=0%"], Cuts(p2).Select(AreaText));
        Assert.Equal("material=288 byProducts=0 operations=9 total=297 unit=49.5", CostText(p2));
        Assert.Equal($"{Coil2000} planned-component P-2/1 2026-12-08 9: stock K-21 9 => covered", RowText(plan.Row(Coil2000, "P-2/1")));
        Assert.Equal(["stock lot K-21 9 opened"], ClassParts(plan.Row(Coil2000, "P-2/1")));
        Assert.DoesNotContain(plan.Proposals.SelectMany(Cuts), c => Txt(c, "source") is "K-23" or "K-22" or "K-24" || Opt(c, "orderNo") is not null);
        Assert.DoesNotContain(plan.Proposals, p => Txt(p, "id") == "P-3");
        Assert.NotEqual(reference.Basis, plan.Basis);
    }

    [Fact]
    public async Task PX51_cut_by_supply_rank_takes_K_23_before_K_26_and_a_bound_supply_order_reaches_the_cut_step()
    {
        // [SCENARIO] PX51 (derived values checked in CutRuleDerivationTests and CuttingTests.MRP57_*).
        var w = Mrp57();
        Bind(w.Kernel, CutSlot, CutRuleToys.BySupplyRank);

        var plan = await RuleCutPlanAsync(w.Kernel, Mrp57Items);

        Assert.Equal([$"P-1 production {Blank} B q=2 batches=2 excess=0 start 2026-12-13 due 2026-12-14 for [{w.So}/1 2]"], plan.AllProposals);
        Assert.Equal(["K-23 remnant b=2 used=6 left=1 end"], Cuts(plan.Proposal("P-1")).Select(CutLeftText));
        Assert.Equal(51m, Num(plan.Proposal("P-1"), "costPerUnit"));
        Assert.DoesNotContain(plan.Rows.SelectMany(r => Arr(r, "coverage")), p => Opt(p, "lot") == "K-26");

        // The ranks it sorted by: COIL-1000's built-in supply order K-22, K-23, K-26 (no expiries: by lot).
        var ask = CutAsks(w.Spy, CutRuleToys.BySupplyRank)[0];
        Assert.Equal(
            ["K-22 0", "K-23 1", "K-26 2"],
            ask.Request.Candidates.Where(c => c.Source == CutSourceKind.Lot && c.Alternative == "B").Select(c => $"{c.Lot} {c.SupplyRank}").Order(StringComparer.Ordinal));

        // Then also bind the supply order to toy.reverse-lots: K-26, K-23, K-22, so the result is MRP57's.
        Bind(w.Kernel, SupplySlot, "toy.reverse-lots");
        w.Spy.Reset();
        var reversed = await RuleCutPlanAsync(w.Kernel, Mrp57Items);

        Assert.Equal(["K-26 remnant b=1 used=3 left=2 end", "K-23 remnant b=1 used=3 left=4"], Cuts(reversed.Proposal("P-1")).Select(CutLeftText));
        var again = CutAsks(w.Spy, CutRuleToys.BySupplyRank)[0];
        Assert.Equal(
            ["K-22 2", "K-23 1", "K-26 0"],
            again.Request.Candidates.Where(c => c.Source == CutSourceKind.Lot && c.Alternative == "B").Select(c => $"{c.Lot} {c.SupplyRank}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task PX51_edge_the_built_in_cut_order_ignores_the_supply_rank_unbound_K_26_shorter_goes_first()
    {
        // PX3-5 ruling: the built-in keeps today's keys; a bound supply order alone does not change the cut (MRP57).
        var w = Mrp57();
        Bind(w.Kernel, SupplySlot, "toy.record-supplies");

        var plan = await RuleCutPlanAsync(w.Kernel, Mrp57Items);

        Assert.Equal(["K-26 remnant b=1 used=3 left=2 end", "K-23 remnant b=1 used=3 left=4"], Cuts(plan.Proposal("P-1")).Select(CutLeftText));
    }

    [Fact]
    public async Task PX52_prefer_v1_buys_COIL_2000_V1_for_A_the_cheapest_offer_left()
    {
        // [SCENARIO] PX52
        var w = Mrp54();
        Bind(w.Kernel, SourcingSlot, CutRuleToys.PreferV1);

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        var asks = w.Spy.Of<SourcingChoiceRequest, SourcingChoice>(CutRuleToys.PreferV1);
        Assert.Equal([$"{Coil2000} 0", $"{Coil1000} 0", $"{Coil1250} 0"], asks.Select(a => $"{a.Request.ItemNo} {a.Result!.Candidate}"));
        Assert.Equal(V1, asks[1].Request.Candidates[0].VendorId);
        Assert.Equal(52.500000m, asks[1].Request.Cut!.CostPerUnit[0]);

        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=60 excess=45 order 2026-12-27 due 2027-01-10 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2027-01-10 due 2027-01-11 for [{w.So}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(["P-1 purchase b=5 used=15 left=45"], Cuts(p2).Select(CutLeftText));
        Assert.Equal("material=495 byProducts=0 operations=15 total=510 unit=51", CostText(p2));
    }

    [Fact]
    public async Task PX53_every_ask_declines_the_vendorless_purchase_is_for_A_and_each_material_warns_sourcing_declined()
    {
        // [SCENARIO] PX53 (derived values checked in CutRuleDerivationTests.PX53_*).
        var w = Mrp54();
        Bind(w.Kernel, SourcingSlot, "toy.decline");

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        Assert.Equal(3, w.Spy["toy.decline"]);
        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} no-vendor - q=60 excess=45 order 2026-12-27 due 2027-01-10 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2027-01-10 due 2027-01-11 for [{w.So}/1 10]",
        ], plan.AllProposals);
        var p2 = plan.Proposal("P-2");
        Assert.Equal(((decimal?)null, (decimal?)null, (decimal?)null), (NumOpt(p2, "materialCost"), NumOpt(p2, "totalCost"), NumOpt(p2, "costPerUnit")));
        Assert.Equal(
        [
            $"planning.cut-sourcing-declined {{cutItem={Blank}, item={Coil1000}, provider=toy.decline}}",
            $"planning.cut-sourcing-declined {{cutItem={Blank}, item={Coil1250}, provider=toy.decline}}",
            $"planning.cut-sourcing-declined {{cutItem={Blank}, item={Coil2000}, provider=toy.decline}}",
        ], plan.WarningsByCode().Where(x => x.StartsWith("planning.cut-sourcing-declined", StringComparison.Ordinal)));
        Assert.All(Arr(plan.Header, "warnings").Where(x => Txt(x, "code") == "planning.cut-sourcing-declined"), x => Assert.Equal("itemNo", Opt(x, "field")));
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.no-sourcing", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.sourcing-declined", StringComparison.Ordinal)); // PXE37
    }

    [Fact]
    public async Task PX53b_A_without_a_usable_version_is_not_asked_and_its_vendorless_purchase_warns_no_sourcing()
    {
        // [SCENARIO] PX53b: COIL-2000's V1 blocked (a blocked version from 2 Dec: a version cannot replace G-SOURCING's of
        // 1 Dec, and every date of the plan is later).
        var w = Mrp54(more: Sourcing(Coil2000, V1, 33.00m, "EUR", 14, 60m, 60m, from: Dec(2), blocked: true));
        Bind(w.Kernel, SourcingSlot, "toy.decline");

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        Assert.Equal([Coil1000, Coil1250], w.Spy.Of<SourcingChoiceRequest, SourcingChoice>("toy.decline").Select(a => a.Request.ItemNo));
        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} no-vendor - q=60 excess=45 order 2026-12-27 due 2027-01-10 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2027-01-10 due 2027-01-11 for [{w.So}/1 10]",
        ], plan.AllProposals);
        Assert.Equal(
        [
            $"planning.cut-sourcing-declined {{cutItem={Blank}, item={Coil1000}, provider=toy.decline}}",
            $"planning.cut-sourcing-declined {{cutItem={Blank}, item={Coil1250}, provider=toy.decline}}",
            $"planning.no-sourcing {{item={Coil2000}}}",
        ], plan.WarningsByCode().Where(x => x.StartsWith("planning.cut-sourcing-declined", StringComparison.Ordinal) || x.StartsWith("planning.no-sourcing", StringComparison.Ordinal)));
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.sourcing-declined", StringComparison.Ordinal)); // PXE37
    }

    [Fact]
    public async Task PX53_edge_the_cut_steps_sourcing_declined_has_its_own_text_naming_the_cut_item()
    {
        // PX3-4: "The company's vendor choice ({provider}) chose none of the vendors for {item}, so {item} is not bought for
        // cutting {cutItem}." Its own code planning.cut-sourcing-declined (PXE37); the read's warnings carry the explainer's text.
        var w = Mrp54();
        Bind(w.Kernel, SourcingSlot, "toy.decline");

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        var warning = Arr(plan.Header, "warnings").First(x => Txt(x, "code") == "planning.cut-sourcing-declined" && x["args"]!["item"]!.GetValue<string>() == Coil1000);
        Assert.Equal(
            $"The company's vendor choice (toy.decline) chose none of the vendors for {Coil1000}, so {Coil1000} is not bought for cutting {Blank}.",
            Opt(warning, "message"));
    }

    [Fact]
    public async Task PX53_edge_unbound_the_cut_step_never_warns_sourcing_declined()
    {
        // PX3-4: "The built-in rule never declines, so neither warning changes unbound" (MRP54 read with a session).
        var w = Mrp54();

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.cut-sourcing-declined", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Warnings, x => x.StartsWith("planning.sourcing-declined", StringComparison.Ordinal));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public async Task PX54_toy_exact_sizes_the_COIL_2000_purchase_to_the_15_m_it_serves_one_virtual_coil()
    {
        // [SCENARIO] PX54 (derived values checked in CutRuleDerivationTests.PX54_*).
        var w = Mrp54(Dec(28));
        Bind(w.Kernel, LotSlot, "toy.exact");

        var plan = await RuleCutPlanAsync(w.Kernel, Blank);

        var ask = Assert.Single(w.Spy.Of<LotSizeRequest, LotSize>("toy.exact"));
        Assert.Equal((Coil2000, 15m), (ask.Request.ItemNo, ask.Request.Served));
        Assert.Equal(new CutSupplySize(60m, 3m, 5m, null), ask.Request.Cut);
        Assert.Equal(
        [
            $"P-1 purchase {Coil2000} {V1Name} 33 EUR q=15 excess=0 order 2026-12-13 due 2026-12-27 for [P-2/1 15]",
            $"P-2 production {Blank} A q=10 batches=5 excess=0 start 2026-12-27 due 2026-12-28 for [{w.So}/1 10]",
        ], plan.AllProposals);
        Assert.Equal(["P-1 purchase b=5 used=15 left=0"], Cuts(plan.Proposal("P-2")).Select(CutLeftText));
    }

    [Fact]
    public async Task PX55_toy_short_on_the_cut_supply_refuses_the_read_must_cover_15()
    {
        // [SCENARIO] PX55
        var w = Mrp54(Dec(28));
        Bind(w.Kernel, LotSlot, "toy.short");

        var error = await RuleRefusedAsync(w.Kernel, Blank);

        AssertRuleRefusal(error, RuleResultInvalid, LotSlot, "toy.short");
        Assert.Equal("The quantity must cover the 15 the proposal serves.", ArgOf(error, "problem"));
        Assert.Equal(new CutSupplySize(60m, 3m, 5m, null), w.Spy.Of<LotSizeRequest, LotSize>("toy.short")[^1].Request.Cut);
    }

    [Fact]
    public async Task PX57_cut_preferred_coil_K_22_cuts_P_2_B_from_K_22_with_one_discovery_one_load_one_real_pass()
    {
        // [SCENARIO] PX57 (derived values checked in CutRuleDerivationTests.PX57_*); PXE15's reading of the passes.
        var w = Mrp51();
        Run(w.Kernel, new SetToyPreferredCoil(Id(), Blank, "K-22"));
        Bind(w.Kernel, CutSlot, CutRuleToys.PreferredCoil);
        var store = new StreamRecordingStore(w.Kernel);
        var d = w.Docs!;

        var plan = await RuleCutPlanAsync(w.Kernel, Door, store);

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

        Assert.Equal(2, w.Spy[CutRuleToys.PreferredCoil]);
        Assert.True(w.Spy.Prefetches(CutRuleToys.PreferredCoil) >= 1, "The provider's prefetch is asked in the discovery pass.");
        Assert.Equal(1, store.Of(CutRuleToys.PreferredCoilCategory).GetValueOrDefault(CutRuleToys.PreferredCoilOf(Company, Blank).ToString()));
    }

    [Fact]
    public async Task PX57_the_preferred_coil_record_is_in_the_basis()
    {
        // [SCENARIO] PX57 "The basis also changes when the record changes" (PXE8: by change).
        var w = Mrp51();
        Run(w.Kernel, new SetToyPreferredCoil(Id(), Blank, "K-22"));
        Bind(w.Kernel, CutSlot, CutRuleToys.PreferredCoil);
        var first = await RuleCutPlanAsync(w.Kernel, Door);

        Run(w.Kernel, new SetToyPreferredCoil(Id(), Blank, "K-22"));
        var second = await RuleCutPlanAsync(w.Kernel, Door);

        Assert.Equal(first.CutWhole(), second.CutWhole());
        Assert.NotEqual(first.Basis, second.Basis);
    }

    // ==== §9 Refusals and uninstalling =====================================================================================

    [Fact]
    public async Task PX58_cut_drop_on_MRP51_refuses_the_read_must_list_each_of_the_5_candidates()
    {
        // [SCENARIO] PX58: never a partial plan; the three plan queries refuse the same way.
        var w = Mrp51();
        Bind(w.Kernel, CutSlot, CutRuleToys.Drop);

        var error = await RuleRefusedAsync(w.Kernel, Door);

        AssertRuleRefusal(error, RuleResultInvalid, CutSlot, CutRuleToys.Drop);
        Assert.Equal("The order must list each of the 5 candidates exactly once.", ArgOf(error, "problem"));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        foreach (var query in new[] { PlanningReadNames.Requirements, PlanningReadNames.Proposals, PlanningReadNames.Plan })
        {
            AssertRuleRefusal(await RulePageRefusedAsync(w.Kernel, query, Filters(Door, AsOf)), RuleResultInvalid, CutSlot, CutRuleToys.Drop);
        }
    }

    [Fact]
    public async Task PX59_cut_drop_on_MRP54_is_refused_at_new_supply_with_3_candidates()
    {
        // [SCENARIO] PX59
        var w = Mrp54();
        Bind(w.Kernel, CutSlot, CutRuleToys.Drop);

        var error = await RuleRefusedAsync(w.Kernel, Blank);

        AssertRuleRefusal(error, RuleResultInvalid, CutSlot, CutRuleToys.Drop);
        Assert.Equal("The order must list each of the 3 candidates exactly once.", ArgOf(error, "problem"));
        Assert.All(CutAsks(w.Spy, CutRuleToys.Drop), a => Assert.Equal(CutStage.NewSupply, a.Request.Stage));
    }

    [Fact]
    public async Task PX60_cut_throws_refuses_the_read_with_provider_failed_and_its_text_is_not_returned()
    {
        // [SCENARIO] PX60
        var w = Mrp51();
        Bind(w.Kernel, CutSlot, CutRuleToys.Throws);

        var error = await RuleRefusedAsync(w.Kernel, Door);

        AssertRuleRefusal(error, RuleProviderFailed, CutSlot, CutRuleToys.Throws);
        Assert.DoesNotContain(CutRuleToys.ThrowSecret, error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(error.Args?.Values ?? [], v => v.Contains(CutRuleToys.ThrowSecret, StringComparison.Ordinal));
    }

    [Fact]
    public async Task PX61_uninstalled_cut_provider_refuses_MRP51_but_not_a_read_that_never_asks_the_slot()
    {
        // [SCENARIO] PX61: PX50, then the catalog rebuilt without toy.planning-rules. MRP23's read (COIL-1000, no cut item)
        // needs MRP23's givens, so they are added to the same kernel before the binding.
        var w = Mrp51(more: GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
        var so3 = ReleasedSale(w.Kernel, Coil1000, 80m, Dec(20));
        var before = await RulePlanAsync(w.Kernel, Coil1000);
        Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var restarted = w.Kernel.Replay(ModuleCatalog.Build(PlanningKit.Modules()));

        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => PlanningReads.PlanAsync(RuleScope(restarted), Request(Door), PlanningKit.Ct));
        AssertRuleRefusal(refused.Error, RuleProviderMissing, CutSlot, CutRuleToys.Cheapest);
        Assert.Equal("rule-binding.set", refused.Error.Suggestion?.Command);

        var coil = await PlanInAsync(RuleScope(restarted), Request(Coil1000));
        Assert.Equal(Mrp23Rows(w.Docs!, so3), coil.AllRows);
        Assert.Equal(Mrp23Proposals(so3), coil.AllProposals);
        Assert.NotEqual(before.Basis, coil.Basis);
    }

    [Fact]
    public async Task PX62_bound_back_to_built_in_the_plan_is_MRP51s_and_the_basis_has_the_binding_at_version_2()
    {
        // [SCENARIO] PX62
        var w = Mrp51();
        var reference = await Mrp51Reference();
        Bind(w.Kernel, CutSlot, CutRuleToys.Cheapest);
        var bound = await RuleCutPlanAsync(w.Kernel, Door);

        Bind(w.Kernel, CutSlot, RuleBindings.BuiltIn);
        w.Spy.Reset();
        var plan = await RuleCutPlanAsync(w.Kernel, Door);

        Assert.Equal(reference.CutWhole(), plan.CutWhole());
        Assert.NotEqual(reference.Basis, plan.Basis);
        Assert.NotEqual(bound.Basis, plan.Basis);
        Assert.Equal(0, w.Spy.AllCalls);
        Assert.Equal(2L, w.Kernel.Load(RuleBindings.RecordOf(Company, CutSlot)).Version);
    }

    [Fact]
    public async Task PX63_a_provider_reading_a_note_per_lot_of_80_lots_exceeds_the_cap_of_72()
    {
        // [SCENARIO] PX63: 80 streams > 64 + 2 × 4.
        var spy = new PlanningRuleSpy();
        Command[] lots = [.. Enumerable.Range(1, 80).Select(i => CoilIn(Coil1000, "L-" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), 1000m, 30m, 16.00m))];
        var k = BaseKernelWith([new PlanningRuleToys(spy)], [.. GPlanParameters(), .. GSourcing(), .. GPatterns(), .. lots]);
        ReleasedSale(k, Blank, 10m, Dec(14));
        Bind(k, CutSlot, CutRuleToys.CoilNotes);

        var error = await RuleRefusedAsync(k, Blank);

        Assert.Equal(RuleReadsExceeded, error.Code);
        Assert.Equal("72", ArgOf(error, "max"));
        Assert.Equal(CutSlot, ArgOf(error, "slot"));
        Assert.Equal(CutRuleToys.CoilNotes, ArgOf(error, "provider"));
    }

    [Fact]
    public async Task PX63_edge_with_60_lots_the_same_provider_stays_within_the_cap_and_answers_the_built_in_order()
    {
        // The cap is about streams, not lots: 60 notes ≤ 72, so the read is not refused and the plan is the unbound one.
        var spy = new PlanningRuleSpy();
        Command[] lots = [.. Enumerable.Range(1, 60).Select(i => CoilIn(Coil1000, "L-" + i.ToString("00", System.Globalization.CultureInfo.InvariantCulture), 1000m, 30m, 16.00m))];
        var k = BaseKernelWith([new PlanningRuleToys(spy)], [.. GPlanParameters(), .. GSourcing(), .. GPatterns(), .. lots]);
        ReleasedSale(k, Blank, 10m, Dec(14));
        var unbound = await RuleCutPlanAsync(k, Blank);
        Bind(k, CutSlot, CutRuleToys.CoilNotes);

        var plan = await RuleCutPlanAsync(k, Blank);

        Assert.Equal(unbound.CutWhole(), plan.CutWhole());
        Assert.True(spy[CutRuleToys.CoilNotes] >= 1);
    }

    // ==== §10 Determinism ==================================================================================================

    [Fact]
    public async Task PX68_two_reads_of_PX50_and_two_of_PX57_are_byte_identical()
    {
        // [SCENARIO] PX68: the whole result, header included, as canonical JSON.
        var px50 = Mrp51();
        Bind(px50.Kernel, CutSlot, CutRuleToys.Cheapest);
        var px57 = Mrp51();
        Run(px57.Kernel, new SetToyPreferredCoil(Id(), Blank, "K-22"));
        Bind(px57.Kernel, CutSlot, CutRuleToys.PreferredCoil);

        Assert.Equal(await RuleCanonicalAsync(px50.Kernel, Door), await RuleCanonicalAsync(px50.Kernel, Door));
        Assert.Equal(await RuleCanonicalAsync(px57.Kernel, Door), await RuleCanonicalAsync(px57.Kernel, Door));
        Assert.NotEqual(await RuleCanonicalAsync(px50.Kernel, Door), await RuleCanonicalAsync(px57.Kernel, Door));
    }
}
