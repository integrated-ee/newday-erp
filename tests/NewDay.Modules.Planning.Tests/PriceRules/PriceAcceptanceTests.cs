using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Orders.Tests.PriceRules;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PriceRules.PriceKit;
using static NewDay.Modules.Planning.Tests.PriceRules.PendingPlanningPrice;
using static NewDay.Modules.Planning.Tests.PriceRules.PlanningPriceKit;

namespace NewDay.Modules.Planning.Tests.PriceRules;

/// <summary>
/// docs/specs/price-rules.md decision 14 and §5 (planning acceptance): PR33–PR38 (C# half; the web half of PR38 is in
/// web/e2e/price-rules.spec.ts). A set saved without a basis at MAIN; P accepts it; the <c>AcceptanceReactor</c> builds the
/// <c>purchase.create-order</c> follow-up, sending a sourcing-defaulted price only when <c>purchase.price</c> is unbound
/// or bound to <c>built-in</c>. PR35 and PR36 hold the acceptance with FP60's rule <c>po-approve</c>.
/// </summary>
public sealed class PriceAcceptanceTests
{
    private static ExecutionResult Accept(PriceWorld w, string setId) => Commit(w, new AcceptProposals(Id(), setId));

    private static int PurchaseStepIndex(ExecutionResult result) => result.Steps.ToList().FindIndex(s => s.Command is CreatePurchaseOrder);

    private static PurchaseOrderCreated CreatedPo(ExecutionResult result) =>
        Assert.Single(result.Steps[PurchaseStepIndex(result)].Events.Select(e => e.Event).OfType<PurchaseOrderCreated>());

    // ==== PR33, PR34: a proposal without a price, toy.markup bound ======================================================

    /// <summary>PR33's set: K 2, V1, EUR, order 12 Nov, due 20 Nov, no price (K has no sourcing, so it stays without one).</summary>
    private static PriceWorld Pr33Givens()
    {
        var w = PlanningWorld();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        var saved = Saved(Commit(w, SaveWithoutBasis("S1", PurchaseProposal("P-1", K, 2m))));
        var p1 = Assert.Single(saved);
        Assert.Null(p1.UnitPrice);
        Assert.Null(PriceDefaultedOf(p1));
        return w;
    }

    [Fact]
    public void PR33_with_the_bound_provider_uninstalled_the_purchase_follow_up_and_so_the_acceptance_is_refused()
    {
        // [SCENARIO] PR33
        var w = Uninstall(Pr33Givens());

        var result = Refused(w, new AcceptProposals(Id(), "S1"));

        AssertRuleRefusal(result, RuleProviderMissing, PurchaseSlot, PriceToys.Markup);
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event is ProposalsAccepted or PurchaseOrderCreated);
    }

    [Fact]
    public void PR34_with_the_provider_installed_the_markup_prices_the_proposal_without_a_price()
    {
        // [SCENARIO] PR34: 7.500000 × 1.1.
        var w = Pr33Givens();

        var result = Accept(w, "S1");

        var created = CreatedPo(result);
        Assert.Equal([$"1 KNOB 2x8.25=16.5 {PriceToys.Markup}"], created.Lines.Select(Text));
        Assert.Equal("PLN-1", created.SourceRef);
        Assert.Single(w.Spy.PurchaseRequests(PriceToys.Markup));
    }

    // ==== PR35, PR36: an acceptance held for approval ===================================================================

    /// <summary>PR35's givens: toy.markup bound, po-approve, S1 W 5 V1 EUR without a price (saved 11.80, defaulted).</summary>
    private static PriceWorld Pr35Givens()
    {
        var w = PlanningWorld();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        var p1 = Assert.Single(Saved(Commit(w, SaveWithoutBasis("S1", PurchaseProposal("P-1", W, 5m)))));
        Assert.Equal((11.800000m, (bool?)true), (p1.UnitPrice, PriceDefaultedOf(p1)));
        Commit(w, new UpdatePolicy(Id(), [new PolicyRule("po-approve", ActorKind.Person, "purchase.create-order", AutonomyLevel.ApprovalRequired)]), Ann);
        w.Spy.Reset();
        return w;
    }

    /// <summary>Ann accepts S1; the acceptance is held. Returns the approval id.</summary>
    private static Guid Held(PriceWorld w)
    {
        var result = w.Kernel.Execute(Ann, CommandPlan.Of(new AcceptProposals(Id(), "S1")));
        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        return result.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The acceptance was not held: {Json(result.Errors)}");
    }

    private static ApprovalState Approval(PriceWorld w, Guid approvalId) =>
        w.Kernel.State<ApprovalState>(Approvals.Stream(A, approvalId)) ?? throw new Xunit.Sdk.XunitException("No approval state.");

    private static ExecutionResult Approve(PriceWorld w, Guid approvalId) => w.Kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

    /// <summary>The refused approval: stale, still pending, nothing written or drawn.</summary>
    private static void AssertStale(PriceWorld w, Guid approvalId)
    {
        var before = Footprint(w.Kernel);

        var result = Approve(w, approvalId);

        Assert.False(result.Committed);
        var error = ErrorOf(result, ApprovalErrorCodes.FollowUpsChanged, "approvalId");
        Assert.Equal(("purchase.create-order", "changed"), (ArgOf(error, "command"), ArgOf(error, "change")));
        Assert.Equal(ApprovalStatus.Pending, Approval(w, approvalId).Status);
        Assert.Equal(before, Footprint(w.Kernel));
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event is PurchaseOrderCreated);
    }

    [Fact]
    public void PR35_the_approval_stores_the_follow_up_as_the_rule_priced_it()
    {
        // [SCENARIO] PR35 (given): the stored follow-up is the decided purchase order, W 5 × 13.970000 marked toy.markup.
        var w = Pr35Givens();

        var approvalId = Held(w);

        var followUp = Assert.Single(Approval(w, approvalId).FollowUps ?? []);
        Assert.Equal("purchase.create-order", followUp.Command);
        var line = Assert.Single(followUp.Input.GetProperty("lines").EnumerateArray());
        Assert.Equal(13.97m, line.GetProperty("unitPrice").GetDecimal());
        Assert.Equal(PriceToys.Markup, line.GetProperty("priceRule").GetString());
    }

    [Fact]
    public void PR35_control_with_nothing_changed_Ben_approves_and_the_order_is_as_stored()
    {
        // Without a change the approval runs the stored follow-up: the staleness below is caused by the change alone.
        var w = Pr35Givens();
        var approvalId = Held(w);

        var result = Approve(w, approvalId);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([$"1 WIDGET 5x13.97=69.85 {PriceToys.Markup}"], CreatedPo(result).Lines.Select(Text));
    }

    [Fact]
    public void PR35_i_a_stock_receipt_changes_the_markup_price_and_makes_the_approval_stale()
    {
        // [SCENARIO] PR35 (i): W/MAIN 20, 261.00 → 13.05 × 1.1 = 14.355000.
        var w = Pr35Givens();
        var approvalId = Held(w);
        Commit(w, new PostStockReceipt(Id(), Nov(12), Main, [new StockReceiptLine(W, 5m, 14.10m, A01, OffsetAccount: OpeningBalances)]));
        var now = w.Kernel.Simulate(Person, CommandPlan.Of(PurchaseOrder(Nov(12), V1, null, PLine(W, 5m))));
        Assert.Equal($"1 WIDGET 5x14.355=71.78 {PriceToys.Markup}", Text(Assert.Single(PurchaseLines(now))));

        AssertStale(w, approvalId);
    }

    [Fact]
    public void PR35_ii_a_binding_change_to_toy_pass_makes_the_approval_stale()
    {
        // [SCENARIO] PR35 (ii): now 12.700000, marker toy.pass.
        var w = Pr35Givens();
        var approvalId = Held(w);
        Bind(w, PurchaseSlot, PriceToys.Pass, Ann);

        AssertStale(w, approvalId);
    }

    [Fact]
    public void PR35_iii_the_same_price_under_another_marker_alone_makes_the_approval_stale()
    {
        // [SCENARIO] PR35 (iii): toy.list-price gives 13.97 EUR, the same price; only the marker differs.
        var w = Pr35Givens();
        var approvalId = Held(w);
        ToyPriceOf(w, W, 13.97m, context: Ann);
        Bind(w, PurchaseSlot, PriceToys.ListPrice, Ann);
        var now = w.Kernel.Simulate(Person, CommandPlan.Of(PurchaseOrder(Nov(12), V1, null, PLine(W, 5m))));
        Assert.Equal($"1 WIDGET 5x13.97=69.85 {PriceToys.ListPrice}", Text(Assert.Single(PurchaseLines(now))));

        AssertStale(w, approvalId);
    }

    [Fact]
    public void PR36_the_bound_provider_uninstalled_while_the_approval_waits_refuses_the_approval()
    {
        // [SCENARIO] PR36
        var held = Pr35Givens();
        var approvalId = Held(held);
        var w = Uninstall(held);
        var before = Footprint(w.Kernel);

        var result = Approve(w, approvalId);

        Assert.False(result.Committed);
        AssertRuleRefusal(result, RuleProviderMissing, PurchaseSlot, PriceToys.Markup);
        Assert.Equal(ApprovalStatus.Pending, Approval(w, approvalId).Status);
        Assert.Equal(before, Footprint(w.Kernel));
    }

    // ==== PR37, PR38: a defaulted price and a given price in one set ==================================================

    /// <summary>
    /// PR37's (and PR38's C# half) set S2: P-1 W 5, V1, EUR, 12 Nov, no price (saved 11.80, defaulted); P-2 K 2, V1, EUR,
    /// 12 Nov, 8.00 given. <paramref name="bind"/> runs first (null: unbound).
    /// </summary>
    private static PriceWorld Pr37Givens(Action<PriceWorld>? bind)
    {
        var w = PlanningWorld();
        bind?.Invoke(w);
        var saved = Saved(Commit(w, SaveWithoutBasis("S2", PurchaseProposal("P-1", W, 5m), PurchaseProposal("P-2", K, 2m, 8.00m))));
        Assert.Equal(
            ["P-1 11.8 True", "P-2 8 -"],
            saved.Select(p => $"{p.Id} {N(p.UnitPrice ?? -1m)} {PriceDefaultedOf(p)?.ToString() ?? "-"}"));
        w.Spy.Reset();
        return w;
    }

    [Fact]
    public void PR37_unbound_both_prices_are_sent_explicitly_without_markers_and_the_acceptance_reads_the_binding_at_0()
    {
        // [SCENARIO] PR37 (unbound), PR3 (acceptance read sets gain the binding at 0), PR38 (unbound half)
        var w = Pr37Givens(null);

        var result = Accept(w, "S2");

        var step = PurchaseStepIndex(result);
        Assert.Single(result.Steps, s => s.Command is CreatePurchaseOrder);
        var sent = Assert.IsType<CreatePurchaseOrder>(result.Steps[step].Command);
        Assert.Equal([11.800000m, 8.000000m], sent.Lines.Select(l => l.UnitPrice));
        Assert.Equal(["1 WIDGET 5x11.8=59 -", "2 KNOB 2x8=16 -"], CreatedPo(result).Lines.Select(Text));
        // Erratum PRE1: the kernel records a sync reactor's reads on the step that triggered it, the acceptance (step 0).
        Assert.Contains($"{BindingOf(A, PurchaseSlot)}@0", Reads(result, 0));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void PR37_bound_to_toy_markup_the_defaulted_price_is_left_to_the_rule_and_the_given_one_kept()
    {
        // [SCENARIO] PR37 (toy.markup), PR38 (acceptance after the web save): W 12.700000 × 1.1; K stays 8.00.
        var w = Pr37Givens(x => Bind(x, PurchaseSlot, PriceToys.Markup));

        var result = Accept(w, "S2");

        Assert.Equal([$"1 WIDGET 5x13.97=69.85 {PriceToys.Markup}", "2 KNOB 2x8=16 -"], CreatedPo(result).Lines.Select(Text));
        var request = Assert.Single(w.Spy.PurchaseRequests(PriceToys.Markup));
        Assert.Equal((W, V1, 5m), (request.ItemNo, request.VendorId, request.Quantity));
        Assert.Contains($"{BindingOf(A, PurchaseSlot)}@1", Reads(result, PurchaseStepIndex(result)));
    }

    [Fact]
    public void PR37_bound_to_planning_sourcing_price_the_rule_prices_W_at_the_sourcing_price_with_its_marker()
    {
        // [SCENARIO] PR37 (planning.sourcing-price)
        var w = Pr37Givens(x => Bind(x, PurchaseSlot, SourcingPrice));

        var result = Accept(w, "S2");

        Assert.Equal([$"1 WIDGET 5x11.8=59 {SourcingPrice}", "2 KNOB 2x8=16 -"], CreatedPo(result).Lines.Select(Text));
        Assert.Contains($"{PlanningStreams.Sourcing(A, W, V1)}@2", Reads(result, PurchaseStepIndex(result)));
    }

    [Fact]
    public void PR37_bound_and_set_back_to_built_in_behaves_as_unbound_and_reads_the_binding_at_2()
    {
        // [SCENARIO] PR37 (back to built-in)
        var w = Pr37Givens(x =>
        {
            Bind(x, PurchaseSlot, PriceToys.Markup);
            Bind(x, PurchaseSlot, RuleBindings.BuiltIn);
        });

        var result = Accept(w, "S2");

        var step = PurchaseStepIndex(result);
        Assert.Equal([11.800000m, 8.000000m], Assert.IsType<CreatePurchaseOrder>(result.Steps[step].Command).Lines.Select(l => l.UnitPrice));
        Assert.Equal(["1 WIDGET 5x11.8=59 -", "2 KNOB 2x8=16 -"], CreatedPo(result).Lines.Select(Text));
        // Erratum PRE1: the reactor's binding read is on the acceptance step (step 0).
        Assert.Contains($"{BindingOf(A, PurchaseSlot)}@2", Reads(result, 0));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void Decision_14_a_sourcing_price_the_caller_typed_counts_as_given_even_when_it_equals_the_sourcing()
    {
        // A typed 11.80 is a given price (PriceDefaulted null), so a bound rule does not reprice it.
        var w = PlanningWorld();
        Bind(w, PurchaseSlot, PriceToys.Markup);
        var p1 = Assert.Single(Saved(Commit(w, SaveWithoutBasis("S3", PurchaseProposal("P-1", W, 5m, 11.80m)))));
        Assert.Null(PriceDefaultedOf(p1));
        w.Spy.Reset();

        var result = Accept(w, "S3");

        Assert.Equal(["1 WIDGET 5x11.8=59 -"], CreatedPo(result).Lines.Select(Text));
        Assert.Equal(0, w.Spy.AllCalls);
    }

    [Fact]
    public void Decision_14_the_save_defaults_the_price_from_save_time_sourcing_for_the_proposals_order_date()
    {
        // PriceOf: the latest version with ValidFrom <= the proposal's order date (21 Nov → 12.10), same currency. The due
        // date (28 Nov) is after the order date, as the save requires.
        var w = PlanningWorld();

        var p1 = Assert.Single(Saved(Commit(w, SaveWithoutBasis("S4", PurchaseProposal("P-1", W, 5m, order: Nov(21), due: Nov(28))))));

        Assert.Equal((12.100000m, "EUR", (bool?)true), (p1.UnitPrice, p1.Currency, PriceDefaultedOf(p1)));
    }

    [Fact]
    public void Decision_14_simulating_the_held_acceptance_decides_the_same_follow_up_as_executing_it()
    {
        // Simulate equals commit (invariant): the follow-up a held acceptance would store.
        var w = Pr35Givens();
        var accept = new AcceptProposals(Id(), "S1");

        var simulated = w.Kernel.Simulate(Ann, CommandPlan.Of(accept));
        var executed = w.Kernel.Execute(Ann, CommandPlan.Of(accept));

        Assert.Equal(Outcome(simulated), Outcome(executed));
        Assert.Equal(Json(simulated.Policy?.FollowUp), Json(executed.Policy?.FollowUp));
        var stored = Assert.Single(Approval(w, executed.Policy!.ApprovalId!.Value).FollowUps ?? []);
        var decided = Assert.IsType<CreatePurchaseOrder>(Assert.Single(simulated.Steps, s => s.Command is CreatePurchaseOrder).Command);
        Assert.Equal(13.970000m, Assert.Single(decided.Lines).UnitPrice);
        Assert.Equal(13.97m, stored.Input.GetProperty("lines")[0].GetProperty("unitPrice").GetDecimal());
    }

    private static string Json(object? value) => JsonSerializer.Serialize(value);
}
