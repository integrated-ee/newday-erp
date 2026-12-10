using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Manufacturing;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// docs/specs/planning-extensions.md <i>C1: <c>planning.draft-order-join</c></i> (#610): the built-in rule and its check
/// (pure), and PX110–PX114 on the C1 givens with G-RULES' <c>toy.join-any</c>, <c>toy.join-never</c>, <c>toy.join-out</c>
/// and the test-only recorder <c>toy.record-join</c> (answers the built-in's result). Also the rule-session forms of
/// MRP90b ("asked and answers none"), MRP95/MRP101/MRP103 ("not asked"). PX109 is in NewDay.Contracts.Tests.
/// </summary>
public sealed class DraftOrderJoinRuleTests
{
    private const string JoinSlot = PlanningRules.DraftOrderJoinSlot;
    private const string LotSlot = PlanningRules.LotSizeSlot;
    private const string RuleResultInvalid = "kernel.rule-result-invalid";

    private static readonly CompanyId Co = new(new Guid("00000000-0000-4000-8000-000000000c01"));

    private static IModule[] Toys(PlanningRuleSpy spy) => [new PlanningRuleToys(spy)];

    private static Task<Plan> RuleReadAsync(InMemoryKernel kernel, string items) => ReadAsync(kernel, items, RuleScope(kernel));

    private static IReadOnlyList<(DraftOrderJoinRequest Request, DraftOrderJoin Previous, DraftOrderJoin? Result)> Joins(PlanningRuleSpy spy, string provider = PlanningRuleToys.RecordJoin) =>
        spy.Of<DraftOrderJoinRequest, DraftOrderJoin>(provider);

    // ==== the slot =========================================================================================================

    [Fact]
    public void The_slot_has_the_spec_name_is_chained_and_its_records_carry_their_contract_names()
    {
        Assert.Equal("planning.draft-order-join", PlanningRules.DraftOrderJoinSlot);
        Assert.Equal(JoinSlot, PlanningRules.DraftOrderJoins.Name);
        Assert.Equal(SlotMode.Chained, PlanningRules.DraftOrderJoins.Mode);
        Assert.Equal("planning.draft-order-join-request", ContractNameAttribute.Of(typeof(DraftOrderJoinRequest)));
        Assert.Equal("planning.draft-order-join-result", ContractNameAttribute.Of(typeof(DraftOrderJoin)));
        Assert.True(typeof(DraftOrderJoinRequest).IsSealed && typeof(DraftOrderJoin).IsSealed && typeof(DraftOrderCandidate).IsSealed);
        Assert.True(typeof(IRuleRequest).IsAssignableFrom(typeof(DraftOrderJoinRequest)));
    }

    // ==== the built-in rule and the check (pure) ============================================================================

    private static DraftOrderCandidate Cand(string order, int day, int? line = null, decimal quantity = 4m) =>
        new(order, line, 1, Dec(day - 1), Dec(day), quantity);

    private static DraftOrderJoinRequest Request(bool join, int window, int neededOn, params DraftOrderCandidate[] candidates) =>
        new(Co, Plant, Door, ProposalKind.Production, AsOf, Dec(neededOn), 4m, window, join, null, null, candidates);

    private static int? BuiltIn(DraftOrderJoinRequest request) => PlanningRules.DraftOrderJoins.Initial(request).Candidate;

    [Fact]
    public void Built_in_answers_null_when_the_item_does_not_opt_in_even_with_a_candidate_in_the_window()
    {
        Assert.Null(BuiltIn(Request(join: false, window: 5, neededOn: 14, Cand("MO-1", 10))));
        Assert.Null(BuiltIn(Request(join: false, window: 90, neededOn: 14, Cand("MO-1", 14))));
    }

    [Fact]
    public void Built_in_takes_the_last_candidate_whose_due_date_is_in_the_window_both_ends_included()
    {
        // NeededOn − BatchWindowDays ≤ DueDate ≤ NeededOn; candidates are given in canonical order.
        Assert.Equal(0, BuiltIn(Request(true, 5, 14, Cand("MO-1", 10))));
        Assert.Equal(0, BuiltIn(Request(true, 4, 14, Cand("MO-1", 10))));
        Assert.Null(BuiltIn(Request(true, 3, 14, Cand("MO-1", 10))));
        Assert.Equal(0, BuiltIn(Request(true, 0, 14, Cand("MO-1", 14))));
        Assert.Equal(1, BuiltIn(Request(true, 7, 20, Cand("PO-2", 16, 1), Cand("PO-5", 18, 1))));
        Assert.Equal(1, BuiltIn(Request(true, 7, 20, Cand("PO-2", 12, 1), Cand("PO-5", 18, 1), Cand("PO-6", 21, 1))));
        Assert.Equal(0, BuiltIn(Request(true, 7, 20, Cand("PO-2", 13, 1), Cand("PO-5", 21, 1))));
    }

    [Fact]
    public void Built_in_never_joins_a_draft_due_after_the_need_nor_one_before_the_window()
    {
        Assert.Null(BuiltIn(Request(true, 5, 14, Cand("MO-1", 15))));
        Assert.Null(BuiltIn(Request(true, 5, 14, Cand("MO-1", 8), Cand("MO-2", 15))));
        Assert.Null(BuiltIn(Request(true, 5, 14)));
    }

    [Fact]
    public void The_check_accepts_null_and_every_index_and_refuses_anything_else_with_the_spec_text()
    {
        var request = Request(true, 5, 14, Cand("MO-1", 10), Cand("MO-2", 11));

        Assert.Null(PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(null)));
        Assert.Null(PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(0)));
        Assert.Null(PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(1)));
        Assert.Equal("The choice must be one of the 2 candidates.", PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(2)));
        Assert.Equal("The choice must be one of the 2 candidates.", PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(-1)));
        Assert.Equal("The choice must be one of the 2 candidates.", PlanningRules.DraftOrderJoins.Check(request, new DraftOrderJoin(int.MaxValue)));
    }

    // ==== PX110 ==========================================================================================================

    [Fact]
    public async Task PX110_the_draft_order_request_for_SO_1_names_MO_1_the_built_in_answers_0_and_the_lot_size_request_carries_the_change()
    {
        // [SCENARIO] PX110: recorders bound to both slots (they answer the built-in's result, so the plan is MRP90's).
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);
        Bind(w.Kernel, LotSlot, "toy.record-lots");

        var plan = await RuleReadAsync(w.Kernel, Door);

        var (request, previous, result) = Assert.Single(Joins(spy));
        Assert.Equal(
            (Company, Plant, Door, ProposalKind.Production, AsOf, Dec(14), 4m, 5, true, (Guid?)null, (string?)null),
            (request.Company, request.LocationCode, request.ItemNo, request.Kind, request.AsOf, request.NeededOn, request.Quantity, request.BatchWindowDays, request.JoinDraftOrders, request.VendorId, request.Currency));
        Assert.Equal([new DraftOrderCandidate(w.Docs.Mo1, null, w.Mo1Version, Dec(9), Dec(10), 4m)], request.Candidates);
        Assert.Equal(new DraftOrderJoin(0), previous);
        Assert.Equal(new DraftOrderJoin(0), result);

        var lots = spy.Of<LotSizeRequest, LotSize>("toy.record-lots");
        var p1 = Assert.Single(lots, l => l.Request.ProposalId == "P-1").Request;
        Assert.Equal((Door, w.Docs.Mo1, (decimal?)4m, 8m), (p1.ItemNo, p1.ChangesOrder, p1.QuantityBefore, p1.Served));
        Assert.All(lots.Where(l => l.Request.ProposalId != "P-1"), l => Assert.Equal(((string?)null, (decimal?)null), (l.Request.ChangesOrder, l.Request.QuantityBefore)));
        Assert.Equal(w.Docs.Mo1, Opt(plan.Proposal("P-1"), "changesOrder"));
    }

    [Fact]
    public async Task PX110_the_purchase_request_of_MRP94_carries_the_chosen_vendor_and_currency_and_the_line()
    {
        // PX110's purchase form on MRP94: VendorId and Currency are the chosen sourcing's (V1, EUR); Quantity is what the
        // requirement still needs (19); the candidate is PO-2 line 1 (order date 3 Dec, due 16 Dec, 30).
        var spy = new PlanningRuleSpy();
        var w = DraftPo(extraModules: Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);

        await RuleReadAsync(w.Kernel, Coil1000);

        var (request, previous, _) = Assert.Single(Joins(spy));
        Assert.Equal(
            (Coil1000, ProposalKind.Purchase, Dec(20), 19m, 7, true, (Guid?)V1, (string?)"EUR"),
            (request.ItemNo, request.Kind, request.NeededOn, request.Quantity, request.BatchWindowDays, request.JoinDraftOrders, request.VendorId, request.Currency));
        Assert.Equal([new DraftOrderCandidate(w.Docs.Po2, 1, w.Po2Version, Dec(3), Dec(16), 30m)], request.Candidates);
        Assert.Equal(new DraftOrderJoin(0), previous);
    }

    [Fact]
    public async Task PX110_MRP102s_candidates_come_in_canonical_order_and_the_built_in_answers_the_last()
    {
        var spy = new PlanningRuleSpy();
        var w = DraftPo(extraModules: Toys(spy));
        var po5 = ByAcceptance(w.Kernel, "S0Q", Proposals.ProposalKit.Purchase("P-1", Coil1000, V1, 10m, Dec(4), Dec(18), 16.50m, "EUR"));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);

        await RuleReadAsync(w.Kernel, Coil1000);

        var (request, previous, _) = Assert.Single(Joins(spy));
        Assert.Equal([$"{w.Docs.Po2}/1 2026-12-16", $"{po5}/1 2026-12-18"], request.Candidates.Select(c => $"{c.OrderNo}/{c.LineNo} {Iso(c.DueDate)}"));
        Assert.Equal(9m, request.Quantity);
        Assert.Equal(new DraftOrderJoin(1), previous);
    }

    // ==== PX111 ==========================================================================================================

    [Fact]
    public async Task PX111_join_any_joins_MO_1_although_the_item_does_not_opt_in_and_the_basis_has_the_binding()
    {
        // [SCENARIO] PX111
        var spy = new PlanningRuleSpy();
        var w = DraftMo(p => p with { JoinDraftOrders = false }, Toys(spy));
        var unbound = await RuleReadAsync(w.Kernel, Door);
        Assert.Equal("-", ChangeText(unbound.Proposal("P-1")));

        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinAny);
        var plan = await RuleReadAsync(w.Kernel, Door);

        Assert.Equal(
            $"P-1 production {Door} 1 q=8 excess=0 start 2026-12-09 due 2026-12-10 for [{w.Docs.So1}/1 4] | {w.Docs.Mo1} v={w.Mo1Version} before=4",
            WithChanges(plan)[0]);
        Assert.Equal(1, spy[PlanningRuleToys.JoinAny]);
        Assert.False(Assert.Single(Joins(spy, PlanningRuleToys.JoinAny)).Request.JoinDraftOrders);
        Assert.NotEqual(unbound.Basis, plan.Basis);
    }

    // ==== PX112 ==========================================================================================================

    [Fact]
    public async Task PX112_join_never_gives_MRP90bs_plan()
    {
        // [SCENARIO] PX112
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinNever);

        var plan = await RuleReadAsync(w.Kernel, Door);

        Assert.Equal(DraftOrderJoinTests.NewDoorRows(w.Docs), plan.AllRows);
        Assert.Equal(DraftOrderJoinTests.NewDoorP1(w.Docs), WithChanges(plan)[0]);
        Assert.Equal(1, spy[PlanningRuleToys.JoinNever]);
    }

    // ==== PX113 ==========================================================================================================

    [Fact]
    public async Task PX113_join_out_refuses_the_read_rule_result_invalid()
    {
        // [SCENARIO] PX113
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinOut);

        var error = await RuleRefusedAsync(w.Kernel, Door);

        AssertRuleRefusal(error, RuleResultInvalid, JoinSlot, PlanningRuleToys.JoinOut);
        Assert.Equal("The choice must be one of the 1 candidates.", ArgOf(error, "problem"));
    }

    // ==== PX114 ==========================================================================================================

    [Fact]
    public async Task PX114_with_PO_2_issued_join_any_is_not_asked_and_P_1_is_a_new_purchase()
    {
        // [SCENARIO] PX114 (and MRP95: "the rule is not asked").
        var spy = new PlanningRuleSpy();
        var w = DraftPo(po2Issued: true, extraModules: Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinAny);

        var plan = await RuleReadAsync(w.Kernel, Coil1000);

        Assert.Equal(0, spy[PlanningRuleToys.JoinAny]);
        Assert.Equal([DraftOrderJoinTests.NewPurchaseP1(w)], WithChanges(plan));
    }

    // ==== asked, and not asked ==============================================================================================

    [Fact]
    public async Task MRP90b_the_rule_is_asked_for_SO_1_and_the_built_in_answers_none()
    {
        // [SCENARIO] MRP90b: "the draft-order rule is asked and answers none".
        var spy = new PlanningRuleSpy();
        var w = DraftMo(p => p with { JoinDraftOrders = false }, Toys(spy));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);

        var plan = await RuleReadAsync(w.Kernel, Door);

        var (request, previous, _) = Assert.Single(Joins(spy));
        Assert.False(request.JoinDraftOrders);
        Assert.Single(request.Candidates);
        Assert.Equal(new DraftOrderJoin(null), previous);
        Assert.Equal(DraftOrderJoinTests.NewDoorP1(w.Docs), WithChanges(plan)[0]);
    }

    [Fact]
    public async Task MRP101_a_draft_with_batches_is_no_candidate_so_the_rule_is_never_asked()
    {
        // [SCENARIO] MRP101: "the rule is not asked for BLANK".
        var spy = new PlanningRuleSpy();
        var (k, _) = Build(Made.AsGPlan, Made.AsGPlan, po2Issued: true, p => p.ItemNo == Blank ? p with { JoinDraftOrders = true, BatchWindowDays = 3 } : p, Toys(spy));
        ByAcceptance(k, "S0M", Proposals.ProposalKit.Production("P-1", Blank, "A", Dec(9), Dec(9), batches: 1m));
        Bind(k, JoinSlot, PlanningRuleToys.RecordJoin);

        await RuleReadAsync(k, Door);

        Assert.Empty(Joins(spy));
    }

    [Fact]
    public async Task MRP103_G_PLANs_hand_made_drafts_never_qualify_so_the_rule_is_never_asked()
    {
        // [SCENARIO] MRP103: "the draft-order rule is asked only where a qualifying draft order exists". MO-1 and PO-2 drafts
        // made by hand (MRP21, MRP24), SO-3 COIL-1000 80 on 20 Dec, and both items opted in.
        var spy = new PlanningRuleSpy();
        var (k, _) = GPlan(
            WithToys(spy, new GPlanOptions { Mo1Released = false, Po2Issued = false }),
            GPlanParameter(Door, p => p with { JoinDraftOrders = true, BatchWindowDays = 5 }),
            GPlanParameter(Coil1000, p => p with { JoinDraftOrders = true, BatchWindowDays = 7 }));
        ReleasedSale(k, Coil1000, 80m, Dec(20));
        Bind(k, JoinSlot, PlanningRuleToys.RecordJoin);

        await RuleReadAsync(k, Door);
        await RuleReadAsync(k, Coil1000);

        Assert.Empty(Joins(spy));
    }

    [Fact]
    public async Task An_order_already_changed_by_a_change_proposal_of_the_read_is_no_candidate_again()
    {
        // Step 2b: "the qualifying draft orders that no change proposal of this read already changes". SO-2 DOOR 3 on 20 Dec
        // does not join P-1 in step 2 (due 10 Dec < 20 − 5); MO-1 is already changed by P-1, so there is no candidate and
        // join-any is asked once only (for SO-1/1); SO-2/1 gets a new proposal.
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        var so2 = ReleasedSale(w.Kernel, Door, 3m, Dec(20));
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinAny);

        var plan = await RuleReadAsync(w.Kernel, Door);

        Assert.Equal(1, spy[PlanningRuleToys.JoinAny]);
        Assert.Single(plan.Proposals, p => Opt(p, "changesOrder") == w.Docs.Mo1);
        var p2 = Assert.Single(plan.Proposals, p => Txt(p, "itemNo") == Door && Txt(p, "id") != "P-1");
        Assert.Equal("-", ChangeText(p2));
        Assert.Contains($"{so2}/1 3", ProposalText(p2), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Join_any_may_join_a_draft_due_after_the_need_and_the_change_proposal_keeps_the_orders_dates_and_is_late()
    {
        // Model (C1): "A draft order due after d is never joined by the built-in …; a provider may." "Its change proposal
        // keeps the order's dates"; "The change proposal's late is due > the date of the first requirement it serves".
        // G-DRAFT-MO and SO-x DOOR 7 requested 9 Dec: phase 1 gives it stock 2 and MO-1 4 (late), net 1 on 9 Dec; MO-1 is
        // due 10 Dec, after the need. The built-in answers none (a new proposal); join-any changes MO-1, late.
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        var sox = ReleasedSale(w.Kernel, Door, 7m, Dec(9));
        var builtIn = await RuleReadAsync(w.Kernel, Door);
        Assert.All(builtIn.Proposals, p => Assert.Equal("-", ChangeText(p)));

        Bind(w.Kernel, JoinSlot, PlanningRuleToys.JoinAny);
        var plan = await RuleReadAsync(w.Kernel, Door);

        var p1 = plan.Proposal("P-1");
        Assert.Equal((w.Docs.Mo1, "2026-12-09", "2026-12-10", true), (Opt(p1, "changesOrder"), Opt(p1, "startDate"), Txt(p1, "dueDate"), Bool(p1, "late")));
        Assert.StartsWith($"{sox}/1 1", Arr(p1, "pegging").Select(g => $"{Opt(g, "document")} {N(Num(g, "quantity"))}").First(), StringComparison.Ordinal);
        Assert.Contains("proposed P-1 1 late", RowText(plan.Row(Door, $"{sox}/1")), StringComparison.Ordinal);
    }

    // ==== MRP105 / C1-3: a hand-made draft that carries a planning-like sourceRef ==========================================

    [Fact]
    public async Task MRP105_edge_a_hand_made_PO_whose_sourceRef_is_the_accepted_sets_number_is_no_candidate_and_cannot_be_changed()
    {
        // C1-3: a draft qualifies only when it was created by an acceptance; a person writing the set's number into the
        // sourceRef of purchase.create-order makes no candidate. G-DRAFT-PO, then a hand PO V1 COIL-1000 10 × 16.50 due 16 Dec
        // (inside SO-3's window, like PO-2) with sourceRef = S0P's number. The recorder sees PO-2/1 only.
        var spy = new PlanningRuleSpy();
        var w = DraftPo(extraModules: Toys(spy));
        var setNo = Proposals.ProposalKit.LogOf<ProposalsSaved>(w.Kernel).Single(e => e.SetId == SetPo).No;
        var hand = Assert.Single(
            Run(w.Kernel, Po(V1, Dec(3), Plant, PoLine(Coil1000, 10m, 16.50m) with { ExpectedDate = Dec(16) }) with { SourceRef = setNo }).Numbers,
            n => n.Series == "PO").Value;
        Assert.Equal(setNo, PurchaseOrder(w.Kernel, hand).SourceRef);
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);

        var plan = await RuleReadAsync(w.Kernel, Coil1000);

        var (request, _, _) = Assert.Single(Joins(spy));
        Assert.Equal([$"{w.Docs.Po2}/1"], request.Candidates.Select(c => $"{c.OrderNo}/{c.LineNo}"));
        Assert.DoesNotContain(plan.Proposals, p => Opt(p, "changesOrder") == hand);
        Assert.Contains(plan.Proposals, p => Opt(p, "changesOrder") == w.Docs.Po2);

        var naming = Proposals.ProposalKit.Purchase("P-1", Coil1000, V1, 20m, Dec(3), Dec(16), 16.50m, "EUR")
            with { ChangesOrder = hand, ChangesLine = 1, OrderVersion = PurchaseVersion(w.Kernel, hand), QuantityBefore = 10m };
        var result = Proposals.ProposalKit.Refused(w.Kernel, Proposals.ProposalKit.Save([naming], "S9"), Proposals.ProposalKit.G);
        Assert.Equal(hand, Proposals.ProposalKit.ArgText(Proposals.ProposalKit.ErrorOn(result, "planning.order-not-found", "proposals[0].changesOrder"), "order"));
    }

    [Fact]
    public async Task MRP105_edge_a_hand_made_MO_whose_sourceRef_names_the_accepted_proposal_is_no_candidate_and_cannot_be_changed()
    {
        // The production form: G-DRAFT-MO, then a hand MO DOOR 1 start 9 Dec due 10 Dec (inside SO-1's window, like MO-1) with
        // sourceRef "{S0's number}/P-1", as an acceptance would write it. The recorder sees MO-1 only; MO-1 is changed
        // 4 → 7 (SO-1 10 − stock 2 − the hand MO 1 = 7 served by MO-1); a save naming the hand MO is refused order-not-found.
        var spy = new PlanningRuleSpy();
        var w = DraftMo(extraModules: Toys(spy));
        var setNo = Proposals.ProposalKit.LogOf<ProposalsSaved>(w.Kernel).Single(e => e.SetId == SetMo).No;
        var hand = Assert.Single(
            Run(w.Kernel, new CreateProductionOrder(Id(), Door, Plant, Dec(9), 1m, DueDate: Dec(10)) with { SourceRef = $"{setNo}/P-1" }).Numbers,
            n => n.Series == MoSeries).Value;
        Bind(w.Kernel, JoinSlot, PlanningRuleToys.RecordJoin);

        var plan = await RuleReadAsync(w.Kernel, Door);

        var (request, _, _) = Assert.Single(Joins(spy));
        Assert.Equal([w.Docs.Mo1], request.Candidates.Select(c => c.OrderNo));
        Assert.DoesNotContain(plan.Proposals, p => Opt(p, "changesOrder") == hand);
        var p1 = plan.Proposal("P-1");
        Assert.Equal((w.Docs.Mo1, 4m, 7m), (Opt(p1, "changesOrder"), NumOpt(p1, "quantityBefore") ?? 0m, Num(p1, "quantity")));

        var naming = Proposals.ProposalKit.Production("P-1", Door, "1", Dec(9), Dec(10), quantity: 2m)
            with { ChangesOrder = hand, OrderVersion = ProductionVersion(w.Kernel, hand), QuantityBefore = 1m };
        var result = Proposals.ProposalKit.Refused(w.Kernel, Proposals.ProposalKit.Save([naming], "S9"), Proposals.ProposalKit.G);
        Assert.Equal(hand, Proposals.ProposalKit.ArgText(Proposals.ProposalKit.ErrorOn(result, "planning.order-not-found", "proposals[0].changesOrder"), "order"));
    }
}
