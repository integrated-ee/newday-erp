using System.Globalization;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md §7, MRP73–MRP78: <c>planning.accept-proposals</c> (a person only) appends the decision to the
/// set and to the location's acceptance stream; <c>AcceptanceReactor</c> adds one <c>production.create-order</c> per
/// accepted production proposal (id order) and one <c>purchase.create-order</c> per vendor group (vendor name, id, currency,
/// order date) to the same plan, with the ids <c>DerivedIds.For(tenant, "planning-accept", …)</c>; the whole plan commits
/// or fails together; a set saved before another acceptance at its location is superseded; discarding a saved set; the
/// created drafts change the next plan, carry the planned lots that release reserves, and are undone by cancelling.
/// </summary>
public sealed class AcceptProposalsTests
{
    /// <summary>The number <paramref name="ahead"/> after <paramref name="no"/> in its series ("MO-2", 1 → "MO-3").</summary>
    private static string After(string no, int ahead)
    {
        var dash = no.LastIndexOf('-');
        return no[..(dash + 1)] + (int.Parse(no[(dash + 1)..], CultureInfo.InvariantCulture) + ahead).ToString(CultureInfo.InvariantCulture);
    }

    private static AcceptProposals AcceptAll(string setId = "S1") => new(Id(), setId);

    private static string[] FollowUpTexts(ExecutionResult result) => [.. result.Steps.Skip(1).Select(StepText)];

    private static string[] Mrp73FollowUps() =>
    [
        ExpectedProduction(ProductionFollowUp("S1", "P-1"), Door, "1", 4m, null, Dec(12), Dec(14), "PLN-1/P-1"),
        ExpectedProduction(ProductionFollowUp("S1", "P-2"), Blank, "B", 0m, 2m, Dec(8), Dec(9), "PLN-1/P-2", (1, "K-23", 6m)),
        ExpectedProduction(ProductionFollowUp("S1", "P-3"), Blank, "A", 0m, 2m, Dec(11), Dec(12), "PLN-1/P-3", (1, "K-21", 6m)),
    ];

    /// <summary>MRP73: MRP70, then P accepts S1; returns the three new order numbers.</summary>
    private static async Task<(InMemoryKernel Kernel, GPlanDocs Docs, string Mo3, string Mo4, string Mo5, ExecutionResult Result)> Mrp73Async()
    {
        var (k, d, _, _) = await Mrp70Async();
        var result = Commit(k, AcceptAll(), P);
        return (k, d, After(d.Mo2, 1), After(d.Mo2, 2), After(d.Mo2, 3), result);
    }

    // ==== MRP73 ============================================================================================================

    [Fact]
    public async Task MRP73_a_person_accepts_S1_and_one_plan_runs_the_root_and_three_production_follow_ups_in_proposal_order()
    {
        // [SCENARIO] MRP73
        var (k, d, _, _) = await Mrp70Async();
        var accept = AcceptAll();

        var (simulated, executed) = SimulateThenExecute(k, accept, P);

        foreach (var result in new[] { simulated, executed })
        {
            Assert.Equal(4, result.Steps.Count);
            Assert.IsType<AcceptProposals>(result.Steps[0].Command);
            Assert.Equal(Mrp73FollowUps(), FollowUpTexts(result));
            Assert.Equal(Mrp73FollowUps().Length, OrderNumbers(result).Length);
        }

        Assert.True(executed.Committed && executed.Succeeded);
        var mo3 = After(d.Mo2, 1);
        Assert.Equal([mo3, After(d.Mo2, 2), After(d.Mo2, 3)], OrderNumbers(executed));

        // The root's events: the decision on the set, and the acceptance at PLANT (version 1).
        var root = executed.Steps[0].Events;
        Assert.Equal(
            [$"{AcceptanceStream()} {nameof(AcceptanceRecorded)}", $"{SetStream("S1")} {nameof(ProposalsAccepted)}"],
            root.Select(e => $"{e.Stream} {e.Event.GetType().Name}").Order(StringComparer.Ordinal));
        var accepted = Assert.Single(EventsOf<ProposalsAccepted>(executed));
        Assert.Equal(("S1", "PLN-1", P.Actor, (string?)null), (accepted.SetId, accepted.No, accepted.AcceptedBy, accepted.Reason));
        Assert.Equal(["P-1", "P-2", "P-3"], accepted.Accepted);
        Assert.Empty(accepted.Declined);
        Assert.Equal(
            [$"{ProductionFollowUp("S1", "P-1"):D} Production P-1", $"{ProductionFollowUp("S1", "P-2"):D} Production P-2", $"{ProductionFollowUp("S1", "P-3"):D} Production P-3"],
            accepted.FollowUps.Select(f => $"{f.CommandId:D} {f.Kind} {string.Join(",", f.ProposalIds)}"));
        Assert.Equal(accepted.FollowUps.Select(f => f.CommandId), executed.Steps.Skip(1).Select(s => s.Command.CommandId));
        var recorded = Assert.Single(EventsOf<AcceptanceRecorded>(executed));
        Assert.Equal(("S1", "PLN-1"), (recorded.SetId, recorded.No));
        Assert.Equal(1L, AcceptanceVersion(k));

        // The orders are drafts with their source and planned lots.
        var orders = OrderNumbers(executed).Select(no => Order(k, no)!).ToArray();
        Assert.All(orders, o => Assert.Equal(ProductionOrderStatus.Draft, o.Status));
        Assert.Equal(["PLN-1/P-1", "PLN-1/P-2", "PLN-1/P-3"], orders.Select(o => o.SourceRef));
        Assert.Equal(["", "1 K-23 6", "1 K-21 6"], orders.Select(o => string.Join(";", o.PlannedLots.Select(l => $"{l.ComponentLineNo} {l.Lot} {N(l.Quantity)}"))));
    }

    [Fact]
    public async Task MRP73_the_set_record_lists_the_created_orders_from_the_read_model_and_a_rebuild_gives_the_same_rows()
    {
        // [SCENARIO] MRP73: created orders keyed by the follow-up ids; the set is accepted; rebuilding the model gives the same.
        var (k, _, mo3, mo4, mo5, _) = await Mrp73Async();
        string[] expected =
        [
            $"{ProductionFollowUp("S1", "P-1"):D} production [P-1] {mo3}",
            $"{ProductionFollowUp("S1", "P-2"):D} production [P-2] {mo4}",
            $"{ProductionFollowUp("S1", "P-3"):D} production [P-3] {mo5}",
        ];
        string[] rows =
        [
            $"S1 Production [P-1] {mo3}",
            $"S1 Production [P-2] {mo4}",
            $"S1 Production [P-3] {mo5}",
        ];
        async Task<string[]> ModelRows() =>
        [
            AcceptedText(await AcceptedOrderAsync(k, ProductionFollowUp("S1", "P-1"))),
            AcceptedText(await AcceptedOrderAsync(k, ProductionFollowUp("S1", "P-2"))),
            AcceptedText(await AcceptedOrderAsync(k, ProductionFollowUp("S1", "P-3"))),
        ];

        Assert.Equal(rows, await ModelRows());
        var record = await SetAsync(k, "S1");
        Assert.Equal("accepted", Txt(record, "status"));
        Assert.Equal(["P-1 accepted", "P-2 accepted", "P-3 accepted"], ProposalStatuses(record));
        Assert.Equal(expected, CreatedOrders(record));

        k.RebuildReadModel(AcceptedOrdersModel);

        Assert.Equal(rows, await ModelRows());
        Assert.Equal(expected, CreatedOrders(await SetAsync(k, "S1")));
    }

    [Fact]
    public async Task MRP73_the_read_model_ignores_order_events_of_other_commands()
    {
        // [SCENARIO] Created orders: "Events of any other command are ignored, so the model holds only acceptance follow-ups".
        var (k, _, _, _, _, _) = await Mrp73Async();
        var other = Id();

        Run(k, new CreateProductionOrder(other, Door, Plant, Dec(20), 1m, DueDate: Dec(21)));

        Assert.Null(await AcceptedOrderAsync(k, other));
    }

    [Fact]
    public async Task MRP73_executing_the_acceptance_again_is_the_kernels_duplicate_of_the_root()
    {
        // [SCENARIO] MRP73: "Executing again is the kernel's duplicate of the root: nothing new".
        var (k, _, _, _) = await Mrp70Async();
        var accept = AcceptAll();
        Commit(k, accept, P);
        var log = k.Log.Count;
        var mo = k.LastSequence(Company, MoSeries);

        var again = k.Execute(P, CommandPlan.Of(accept));

        Assert.True(again.Duplicate);
        Assert.Equal((log, mo, 1L), (k.Log.Count, k.LastSequence(Company, MoSeries), AcceptanceVersion(k)));
    }

    // ==== MRP73b ===========================================================================================================

    [Fact]
    public async Task MRP73b_a_refused_follow_up_refuses_the_whole_acceptance_at_Steps_2_and_P_3s_step_never_runs()
    {
        // [SCENARIO] MRP73b
        var (k, _, _, _) = await Mrp70Async();
        Run(k, new UpdateItem(Id(), Blank, Blocked: true));
        var mo = k.LastSequence(Company, MoSeries);

        var result = Refused(k, AcceptAll(), P);

        Assert.Equal(3, result.Steps.Count);
        Assert.True(result.Steps[0].Succeeded);
        Assert.True(result.Steps[1].Succeeded);
        var step2 = Assert.IsType<CreateProductionOrder>(result.Steps[2].Command);
        Assert.Equal((Blank, "PLN-1/P-2", ProductionFollowUp("S1", "P-2")), (step2.ItemNo, step2.SourceRef, step2.CommandId));
        Assert.Contains(result.Steps[2].Errors, e => e.Code == "item.blocked");
        Assert.Contains(result.Errors, e => e.Code == "item.blocked");

        Assert.Equal("saved", Txt(await SetAsync(k, "S1"), "status"));
        Assert.Equal(0L, AcceptanceVersion(k));
        Assert.Equal(mo, k.LastSequence(Company, MoSeries));
        Assert.Empty(LogOf<ProposalsAccepted>(k));
    }

    // ==== MRP73c ===========================================================================================================

    [Fact]
    public async Task MRP73c_MRP54s_set_gives_the_production_follow_up_then_one_purchase_order_for_the_vendor_group()
    {
        // [SCENARIO] MRP73c
        var (k, _) = Mrp54();
        var (save, rows) = await SaveFromReadAsync(k, "S1", Blank);
        Assert.Equal(["P-1 purchase", "P-2 production"], rows.Select(r => $"{Txt(r, "id")} {Txt(r, "kind")}"));
        Commit(k, save, G);
        var group = PurchaseFollowUp("S1", V2, Usd, Dec(20));

        var result = Commit(k, AcceptAll(), P);

        Assert.Equal(
        [
            ExpectedProduction(ProductionFollowUp("S1", "P-2"), Blank, "B", 0m, 10m, Jan(10), Jan(11), "PLN-1/P-2"),
            ExpectedPurchase(group, V2, Usd, Dec(20), "PLN-1", (Coil1000, 30m, 16.20m, Jan(10))),
        ], FollowUpTexts(result));
        var accepted = Assert.Single(EventsOf<ProposalsAccepted>(result));
        Assert.Equal([$"{ProductionFollowUp("S1", "P-2"):D} Production P-2", $"{group:D} Purchase P-1"], accepted.FollowUps.Select(f => $"{f.CommandId:D} {f.Kind} {string.Join(",", f.ProposalIds)}"));

        // The purchase order is a draft with its source.
        var po = No(result, "PO");
        var state = k.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, po))!;
        Assert.Equal("PLN-1", state.SourceRef);
        Assert.Equal($"S1 Purchase [P-1] {po}", AcceptedText(await AcceptedOrderAsync(k, group)));
    }

    [Fact]
    public void MRP73c_production_comes_first_then_vendor_groups_by_vendor_name_then_currency_and_order_date()
    {
        // [SCENARIO] MRP73c: "SUPPLIER INC" (V2) before "TARNIJA OÜ" (V1); within a vendor, by currency then order date; the
        // lines of a group in proposal id order.
        var (k, _) = Mrp51();
        var due = Jan(10);
        ProposalInput[] proposals =
        [
            Purchase("P-1", Coil1000, V2, 30m, Dec(20), due, 16.20m, Usd),
            Purchase("P-3", Coil2000, V1, 60m, Dec(20), due, 32.00m, "EUR"),
            Purchase("P-4", Coil1250, V2, 24m, Dec(20), due, 20.00m, Usd),
            Production("P-5", Door, "1", Dec(12), Dec(14), quantity: 4m),
            Purchase("P-6", Coil1000, V1, 30m, Dec(21), due, 16.00m, "EUR"),
        ];
        Commit(k, Save(proposals, setId: "S1"), G);

        var result = Commit(k, AcceptAll(), P);

        Assert.Equal(
        [
            ExpectedProduction(ProductionFollowUp("S1", "P-5"), Door, "1", 4m, null, Dec(12), Dec(14), "PLN-1/P-5"),
            ExpectedPurchase(PurchaseFollowUp("S1", V2, Usd, Dec(20)), V2, Usd, Dec(20), "PLN-1", (Coil1000, 30m, 16.20m, due), (Coil1250, 24m, 20.00m, due)),
            ExpectedPurchase(PurchaseFollowUp("S1", V1, "EUR", Dec(20)), V1, "EUR", Dec(20), "PLN-1", (Coil2000, 60m, 32.00m, due)),
            ExpectedPurchase(PurchaseFollowUp("S1", V1, "EUR", Dec(21)), V1, "EUR", Dec(21), "PLN-1", (Coil1000, 30m, 16.00m, due)),
        ], FollowUpTexts(result));
    }

    [Fact]
    public void MRP73c_a_purchase_without_a_price_takes_the_sourcing_price_on_its_order_date()
    {
        // [SCENARIO] Proposal sets: "unitPrice (optional; defaults to the sourcing price on orderDate)". G-SOURCING's V2
        // COIL-1000 is 16.20 USD.
        var (k, _) = Mrp51();
        Commit(k, Save([Purchase("P-1", Coil1000, V2, 30m, Dec(20), Jan(10), currency: Usd)], setId: "S1"), G);

        var result = Commit(k, AcceptAll(), P);

        var po = Assert.IsType<CreatePurchaseOrder>(result.Steps[1].Command);
        Assert.Equal(16.20m, Assert.Single(po.Lines).UnitPrice);
    }

    // ==== MRP74 ============================================================================================================

    [Fact]
    public async Task MRP74a_an_agent_cannot_accept_and_the_set_is_unchanged()
    {
        // [SCENARIO] MRP74 (a)
        var (k, _, _, _) = await Mrp70Async();

        var result = Refused(k, AcceptAll(), G);

        var error = ErrorOn(result, AcceptNeedsPerson, "setId");
        Assert.Equal("person-required", error.Rule);
        Assert.Equal("saved", Txt(await SetAsync(k, "S1"), "status"));
        Assert.Equal(0L, AcceptanceVersion(k));
    }

    [Fact]
    public async Task MRP74b_a_person_accepts_P_1_and_P_3_only_and_P_2_is_declined()
    {
        // [SCENARIO] MRP74 (b)
        var (k, _, _, _) = await Mrp70Async();

        var result = Accept(k, "S1", ["P-1", "P-3"]);

        Assert.Equal(
        [
            ExpectedProduction(ProductionFollowUp("S1", "P-1"), Door, "1", 4m, null, Dec(12), Dec(14), "PLN-1/P-1"),
            ExpectedProduction(ProductionFollowUp("S1", "P-3"), Blank, "A", 0m, 2m, Dec(11), Dec(12), "PLN-1/P-3", (1, "K-21", 6m)),
        ], FollowUpTexts(result));
        var accepted = Assert.Single(EventsOf<ProposalsAccepted>(result));
        Assert.Equal(["P-1", "P-3"], accepted.Accepted);
        Assert.Equal(["P-2"], accepted.Declined);
        var record = await SetAsync(k, "S1");
        Assert.Equal("accepted", Txt(record, "status"));
        Assert.Equal(["P-1 accepted", "P-2 declined", "P-3 accepted"], ProposalStatuses(record));
    }

    [Fact]
    public async Task MRP74c_accepting_an_accepted_set_again_is_set_not_open()
    {
        // [SCENARIO] MRP74 (c)
        var (k, _, _, _) = await Mrp70Async();
        Accept(k, "S1", ["P-1", "P-3"]);

        var error = ErrorOn(Refused(k, AcceptAll(), P), SetNotOpen, "setId");

        Assert.Equal("accepted", ArgText(error, "status"));
    }

    [Fact]
    public async Task MRP74d_discarding_a_saved_set_appends_proposals_discarded_and_an_accepted_set_cannot_be_discarded()
    {
        // [SCENARIO] MRP74 (d)
        var (k, _, _, _) = await Mrp70Async();
        Commit(k, Save([DoorP1()], setId: "S9"), G);
        Accept(k, "S1");

        var discarded = Commit(k, new DiscardProposals(Id(), "S9"), PWithReason("re-plan"));
        var refused = Refused(k, new DiscardProposals(Id(), "S1"), PWithReason("re-plan"));

        var e = Assert.Single(discarded.Events);
        Assert.Equal(SetStream("S9"), e.Stream);
        var ev = Assert.IsType<ProposalsDiscarded>(e.Event);
        Assert.Equal(("S9", "PLN-2", P.Actor), (ev.SetId, ev.No, ev.DiscardedBy));
        Assert.Equal("discarded", Txt(await SetAsync(k, "S9"), "status"));
        Assert.Equal("accepted", ArgText(ErrorOn(refused, SetNotOpen, "setId"), "status"));

        // A discarded set cannot be accepted, and discarding needs a reason.
        Assert.Equal("discarded", ArgText(ErrorOn(Refused(k, AcceptAll("S9"), P), SetNotOpen, "setId"), "status"));
        Commit(k, Save([DoorP1()], setId: "S10"), G);
        Assert.False(k.Execute(TestContexts.WithoutReason(), CommandPlan.Of(new DiscardProposals(Id(), "S10"))).Committed);
    }

    [Fact]
    public void MRP74e_accepting_a_cut_without_the_purchase_it_draws_on_is_proposal_depends()
    {
        // [SCENARIO] MRP74 (e)
        var (k, _) = Mrp51();
        Commit(k, Save([Purchase("P-6", Coil1000, V1, 30m, Dec(7), Dec(17), 16.00m, "EUR"), CutProposal("P-5", "B", Dec(18), Dec(19), PurchaseCut("P-6", 10m))], setId: "S2"), G);

        var error = ErrorOn(Refused(k, new AcceptProposals(Id(), "S2", ["P-5"]), P), ProposalDepends, "proposalIds");

        Assert.Equal("P-6", ArgText(error, "needs"));
        Accept(k, "S2", ["P-5", "P-6"]);
    }

    [Fact]
    public async Task MRP74_an_unknown_set_or_proposal_is_refused()
    {
        // [SCENARIO] MRP74 / Errors: set-not-found (setId), proposal-not-found (proposalIds[i]).
        var (k, _, _, _) = await Mrp70Async();

        ErrorOn(Refused(k, AcceptAll("NO-SUCH"), P), SetNotFound, "setId");
        ErrorOn(Refused(k, new AcceptProposals(Id(), "S1", ["P-1", "P-9"]), P), ProposalNotFound, "proposalIds[1]");
        ErrorOn(Refused(k, new DiscardProposals(Id(), "NO-SUCH"), PWithReason("re-plan")), SetNotFound, "setId");
    }

    [Fact]
    public async Task PE49_an_empty_proposal_list_is_proposals_required_and_supersedes_nothing()
    {
        // [SCENARIO] Erratum PE49 (coordinator ruling): an empty (not null) proposalIds is refused
        // planning.proposals-required on proposalIds; otherwise it would accept nothing and still supersede the other sets.
        var (k, _, _, _) = await Mrp70Async();
        Commit(k, Save([DoorP1()], setId: "S2"), G);

        ErrorOn(Refused(k, new AcceptProposals(Id(), "S1", []), P), ProposalsRequired, "proposalIds");

        Assert.Equal(0L, AcceptanceVersion(k));
        Assert.Equal("saved", Txt(await SetAsync(k, "S1"), "status"));
        Accept(k, "S2");
    }

    [Fact]
    public async Task MRP74_the_reason_is_kept_on_the_acceptance()
    {
        // [SCENARIO] accept-proposals takes reason (optional).
        var (k, _, _, _) = await Mrp70Async();

        var result = Commit(k, new AcceptProposals(Id(), "S1", Reason: "agreed with the shop floor"), P);

        Assert.Equal("agreed with the shop floor", Assert.Single(EventsOf<ProposalsAccepted>(result)).Reason);
    }

    // ==== MRP74b: supersession =============================================================================================

    [Fact]
    public async Task MRP74b_two_sets_from_one_plan_only_the_first_accepted_wins_and_a_set_saved_after_it_can_be_accepted()
    {
        // [SCENARIO] MRP74b. S3 needs demand the accepted orders do not cover (erratum PE34): SO DOOR 5 on 21 Dec.
        var (k, _) = Mrp51();
        var (s1, _) = await SaveFromReadAsync(k, "S1");
        var (s2, _) = await SaveFromReadAsync(k, "S2");
        Commit(k, s1, G);
        Commit(k, s2, G);
        Commit(k, Save([Purchase("P-1", Coil1000, V1, 30m, Dec(7), Dec(17), 16.00m, "EUR")], setId: "ST", location: Store), G);
        Assert.All(LogOf<ProposalsSaved>(k), s => Assert.Equal(0L, s.AcceptanceVersion));

        Accept(k, "S1");
        Assert.Equal(1L, AcceptanceVersion(k));

        var refused = Refused(k, AcceptAll("S2"), P);
        Assert.Equal($"{ProposalsSuperseded} setId {{current=1, savedAt=0}}", ErrorText(ErrorOn(refused, ProposalsSuperseded, "setId")));
        Assert.Equal("saved", Txt(await SetAsync(k, "S2"), "status"));
        Commit(k, new DiscardProposals(Id(), "S2"), PWithReason("re-plan"));

        // Another location is not affected.
        Accept(k, "ST");
        Assert.Equal((1L, 1L), (AcceptanceVersion(k), AcceptanceVersion(k, Store)));

        ReleasedSale(k, Door, 5m, Dec(21));
        var (s3, _) = await SaveFromReadAsync(k, "S3");
        var saved = Assert.Single(EventsOf<ProposalsSaved>(Commit(k, s3, G)));
        Assert.Equal(1L, saved.AcceptanceVersion);
        Accept(k, "S3");
        Assert.Equal(2L, AcceptanceVersion(k));
    }

    [Fact]
    public async Task MRP74b_the_record_of_a_superseded_set_warns_superseded()
    {
        // [SCENARIO] MRP74b / Labels: warning "Superseded by a later acceptance" on the set record (a saved set whose
        // acceptanceVersion is behind the location's).
        var (k, _) = Mrp51();
        var (s1, _) = await SaveFromReadAsync(k, "S1");
        var (s2, _) = await SaveFromReadAsync(k, "S2");
        Commit(k, s1, G);
        Commit(k, s2, G);
        Accept(k, "S1");

        var record = await SetAsync(k, "S2");

        Assert.Contains(RecordWarnings(record), w => w.StartsWith(ProposalsSuperseded + " ", StringComparison.Ordinal));
        Assert.DoesNotContain(RecordWarnings(await SetAsync(k, "S1")), w => w.StartsWith(ProposalsSuperseded, StringComparison.Ordinal));
    }

    // ==== MRP75 ============================================================================================================

    [Fact]
    public async Task MRP75_after_the_acceptance_the_plan_has_no_proposals_and_the_drafts_cover_with_their_planned_lots()
    {
        // [SCENARIO] MRP75
        var (k, d, mo3, mo4, mo5, _) = await Mrp73Async();
        var basisBefore = Assert.Single(LogOf<ProposalsSaved>(k)).Basis;

        var plan = await CutPlanAsync(k, Door);

        Assert.Empty(plan.Proposals);
        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-14 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, incoming {mo3}/1 2026-12-14 4 => covered",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, incoming {mo4}/1 2026-12-09 1 => covered",
            $"{Blank} production-component {mo3}/1 2026-12-12 4: incoming {mo4}/1 2026-12-09 1, incoming {mo5}/1 2026-12-12 3 => covered",
            $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
            $"{Coil1000} production-component {mo4}/1 2026-12-08 6: stock K-23 6 => covered",
            $"{Coil2000} production-component {mo5}/1 2026-12-11 6: stock K-21 6 => covered",
        ], plan.AllRows);
        Assert.True(Bool(Assert.Single(Arr(plan.Row(Coil1000, $"{mo4}/1"), "coverage")), "plannedLot"));
        Assert.True(Bool(Assert.Single(Arr(plan.Row(Coil2000, $"{mo5}/1"), "coverage")), "plannedLot"));
        Assert.False(Bool(Assert.Single(Arr(plan.Row(Coil1000, $"{d.Mo2}/1"), "coverage")), "plannedLot"));
        Assert.NotEqual(basisBefore, plan.Basis);
    }

    // ==== MRP76 ============================================================================================================

    private static ReservationState? ReservationOf(InMemoryKernel kernel, string item, string order, int line = 1) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, item, Plant, order, line));

    private static string LotsText(ReservationState? state) =>
        state is null ? "none" : string.Join(", ", state.Lots.Select(l => $"{l.Lot ?? "-"} {N(l.Quantity)}"));

    [Fact]
    public async Task MRP76_release_reserves_the_planned_lot()
    {
        // [SCENARIO] MRP76: release MO-4 reserves line 1, lot K-23 6.
        var (k, _, _, mo4, _, _) = await Mrp73Async();

        Run(k, Release(mo4, AsOf));

        Assert.Equal("K-23 6", LotsText(ReservationOf(k, Coil1000, mo4)));
    }

    [Fact]
    public async Task MRP76_after_4_m_of_K_23_are_issued_release_reserves_its_3_m_and_3_without_a_lot()
    {
        // [SCENARIO] MRP76: K-23 has 7 m; after issuing 4 m, 3 m are left: K-23 3 and 3 without a lot.
        var (k, _, _, mo4, _, _) = await Mrp73Async();
        Run(k, StockOut(AsOf, Plant, ILine(Coil1000, 4m, "K-23")));

        Run(k, Release(mo4, AsOf));

        var state = ReservationOf(k, Coil1000, mo4)!;
        Assert.Equal(6m, state.Quantity);
        Assert.Equal("K-23 3, - 3", LotsText(state));
    }

    [Fact]
    public async Task MRP76_changing_to_batches_1_trims_the_planned_lots_and_changing_line_1s_item_drops_them()
    {
        // [SCENARIO] MRP76. "Change to alternative A" is a new component list with line 1 = COIL-2000 (erratum PE36:
        // production.change-order has no bomAlternative).
        var (k, _, _, mo4, _, _) = await Mrp73Async();

        Run(k, new ChangeProductionOrder(Id(), mo4, AsOf, Batches: 1m));
        Assert.Equal(3m, Order(k, mo4)!.Components.Single(c => c.LineNo == 1).ExpectedQuantity);
        Assert.Equal(["1 K-23 3"], Order(k, mo4)!.PlannedLots.Select(l => $"{l.ComponentLineNo} {l.Lot} {N(l.Quantity)}"));

        Run(k, new ChangeProductionOrder(Id(), mo4, AsOf, Components: [new ProductionComponentInput(1, Coil2000, 3m)]));
        Assert.Empty(Order(k, mo4)!.PlannedLots);
    }

    [Fact]
    public async Task MRP76_a_higher_quantity_keeps_the_planned_lots_as_they_are()
    {
        // [SCENARIO] Changes to other specs: change-order "keeps a component line's planned lots when the new list keeps the
        // line's number and item"; it trims only when the expected quantity is lower.
        var (k, _, _, mo4, _, _) = await Mrp73Async();

        Run(k, new ChangeProductionOrder(Id(), mo4, AsOf, Batches: 3m));

        Assert.Equal(["1 K-23 6"], Order(k, mo4)!.PlannedLots.Select(l => $"{l.ComponentLineNo} {l.Lot} {N(l.Quantity)}"));
    }

    // ==== MRP77 ============================================================================================================

    [Fact]
    public async Task MRP77_a_receipt_after_the_save_makes_the_record_warn_stale_and_the_set_can_still_be_accepted()
    {
        // [SCENARIO] MRP77
        var (k, _, _, _) = await Mrp70Async();
        Assert.DoesNotContain(RecordWarnings(await SetAsync(k, "S1")), w => w.StartsWith(ProposalsStale, StringComparison.Ordinal));

        Run(k, CoilIn(Coil1000, "K-30", 1000m, 30m, 16.00m, AsOf));

        Assert.Contains(RecordWarnings(await SetAsync(k, "S1")), w => w.StartsWith(ProposalsStale + " ", StringComparison.Ordinal));
        Accept(k, "S1");
    }

    [Fact]
    public async Task MRP77_a_change_outside_the_sets_scope_does_not_make_it_stale()
    {
        // [SCENARIO] MRP77, the negative: the stale check recomputes the basis of the set's scope only (O(scope)). A receipt
        // of an item outside DOOR's scope (STRIP) changes nothing the set's plan read.
        var (k, _, _, _) = await Mrp70Async();

        // STRIP keeps width and length (G-DOOR), so its lot carries them.
        Run(k, StockIn(AsOf, Plant, new StockReceiptLine(Strip, 5m, 2.00m, Lot: "ST-1") with { LotAttributes = new LotAttributes(250m, null, 5m, null) }));

        Assert.DoesNotContain(RecordWarnings(await SetAsync(k, "S1")), w => w.StartsWith(ProposalsStale, StringComparison.Ordinal));
    }

    // ==== MRP78 ============================================================================================================

    [Fact]
    public async Task MRP78_cancelling_MO_3_brings_P_1_back_and_BLANK_stays_covered_by_MO_4_and_MO_5()
    {
        // [SCENARIO] MRP78
        var (k, d, mo3, mo4, mo5, _) = await Mrp73Async();

        Run(k, new CancelProductionOrder(Id(), mo3), PWithReason("customer changed date"));

        var plan = await CutPlanAsync(k, Door);
        Assert.Equal([$"P-1 production {Door} 1 q=4 excess=0 start 2026-12-12 due 2026-12-14 for [{d.So1}/1 4]"], plan.AllProposals);
        Assert.DoesNotContain(plan.Proposals, p => Txt(p, "itemNo") == Blank);
        Assert.Equal(
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, incoming {mo4}/1 2026-12-09 1 => covered",
            RowText(plan.Row(Blank, $"{d.Mo1}/1")));
        Assert.Equal(
            $"{Blank} planned-component P-1/1 2026-12-12 4: incoming {mo4}/1 2026-12-09 1, incoming {mo5}/1 2026-12-12 3 => covered",
            RowText(plan.Row(Blank, "P-1/1")));
    }
}
