using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/policy-order-totals.md (#566) section 5 on the shipped planning acceptance: a person's rule over the base
/// total of <c>purchase.create-order</c> holds <c>planning.accept-proposals</c> because of the purchase order follow-up it
/// adds, judged on the decided follow-up's facts (decision 9), stores the facts of every follow-up order (decision 8), and
/// refuses the approval <c>approval.facts-changed</c> when a rate on the order date changes the base total of an explicitly
/// priced order (POT44 (ii)). Givens: MRP51's state (G-PLAN), with purchase proposals by hand.
/// </summary>
public sealed class AcceptFactsPolicyTests
{
    private const string CreatePurchase = "purchase.create-order";
    private const string TotalFacts = "order.total-facts";

    private static readonly CommandContext Ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = ClockNow };

    /// <summary><c>pb (person, purchase.create-order, approval-required, derived.netTotalBase &gt; 10000.0)</c>.</summary>
    private static readonly PolicyRule Pb = new("pb", ActorKind.Person, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0");

    private static readonly DateOnly OrderOn = Dec(20);

    private static readonly DateOnly Due = new(2027, 1, 10);

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>V1's proposal: COIL-2000 375 × 32.00 EUR = 12,000.00 EUR.</summary>
    private static ProposalInput V1Proposal(string currency = "EUR", decimal price = 32.00m, decimal quantity = 375m) =>
        Purchase("P-1", Coil2000, V1, quantity, OrderOn, Due, price, currency);

    /// <summary>V2's proposal: COIL-1000 200 × 15.00 EUR = 3,000.00 EUR.</summary>
    private static ProposalInput V2Proposal() => Purchase("P-2", Coil1000, V2, 200m, OrderOn, Due, 15.00m, "EUR");

    /// <summary>MRP51's state, the set S1 saved by agent G with <paramref name="proposals"/>, and rule pb.</summary>
    private static InMemoryKernel Givens(params ProposalInput[] proposals)
    {
        var (k, _) = Mrp51();
        Commit(k, Save(proposals, setId: "S1"), G);
        Commit(k, new UpdatePolicy(Id(), [Pb]), TestContexts.SignedIn(ClockNow));
        return k;
    }

    private static (string Command, Guid CommandId, string Facts, JsonElement Values)[] FactsOf(object approval)
    {
        var json = JsonSerializer.SerializeToElement(approval, approval.GetType(), Wire);
        Assert.True(json.TryGetProperty("facts", out var facts) && facts.ValueKind == JsonValueKind.Array, "The approval has no facts member.");
        return [.. facts.EnumerateArray().Select(e => (e.GetProperty("command").GetString()!, e.GetProperty("commandId").GetGuid(), e.GetProperty("facts").GetString()!, e.GetProperty("values").Clone()))];
    }

    private static decimal? Num(JsonElement values, string name) =>
        values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDecimal() : null;

    private static string? Text(JsonElement values, string name) =>
        values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetString() : null;

    private static (ExecutionResult Result, Guid ApprovalId, AcceptProposals Accept) Held(InMemoryKernel k)
    {
        var accept = new AcceptProposals(Id(), "S1");
        var (_, result) = SimulateThenExecute(k, accept, P);
        var approvalId = result.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The acceptance was not held: {Json(result.Errors)}");
        return (result, approvalId, accept);
    }

    [Fact]
    public void POT41_a_rule_on_the_base_total_holds_the_acceptance_and_stores_the_facts_of_both_orders_in_step_order()
    {
        // [SCENARIO] POT41
        var k = Givens(V1Proposal(), V2Proposal());
        var v1Order = PurchaseFollowUp("S1", V1, "EUR", OrderOn);
        var v2Order = PurchaseFollowUp("S1", V2, "EUR", OrderOn);

        var (result, approvalId, accept) = Held(k);

        Assert.False(result.Committed);
        Assert.Equal((AutonomyLevel.ApprovalRequired, "pb"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp(CreatePurchase, v1Order, AcceptName), result.Policy?.FollowUp);
        var requested = Assert.Single(LogOf<ApprovalRequested>(k));
        Assert.Equal(approvalId, requested.ApprovalId);
        Assert.Equal(accept.CommandId, Assert.Single(requested.Steps).Input.GetProperty("commandId").GetGuid());
        Assert.NotNull(requested.FollowUps);
        var followUpIds = requested.FollowUps.Select(f => f.Input.GetProperty("commandId").GetGuid()).ToArray();
        Assert.Equal(new[] { v1Order, v2Order }.Order(), followUpIds.Order());

        var facts = FactsOf(requested);
        Assert.Equal(followUpIds, facts.Select(f => f.CommandId).ToArray());
        Assert.All(facts, f => Assert.Equal((CreatePurchase, TotalFacts), (f.Command, f.Facts)));
        var v1 = Assert.Single(facts, f => f.CommandId == v1Order).Values;
        var v2 = Assert.Single(facts, f => f.CommandId == v2Order).Values;
        Assert.Equal((12000.00m, "EUR", 12000.00m, "EUR"), (Num(v1, "netTotal"), Text(v1, "currency"), Num(v1, "netTotalBase"), Text(v1, "baseCurrency")));
        Assert.Equal((3000.00m, "EUR", 3000.00m, "EUR"), (Num(v2, "netTotal"), Text(v2, "currency"), Num(v2, "netTotalBase"), Text(v2, "baseCurrency")));
        Assert.DoesNotContain(k.Log, e => e.CommandId == v1Order || e.CommandId == v2Order || e.CommandId == accept.CommandId);
    }

    [Fact]
    public void POT42_a_set_with_only_the_small_order_commits()
    {
        // [SCENARIO] POT42
        var k = Givens(V2Proposal());

        var result = Commit(k, new AcceptProposals(Id(), "S1"), P);

        Assert.Null(result.Policy);
        Assert.Contains(k.Log, e => e.CommandId == PurchaseFollowUp("S1", V2, "EUR", OrderOn) && e.Event is NewDay.Modules.Orders.PurchaseOrderCreated);
    }

    [Fact]
    public void POT44_ii_a_new_rate_on_the_order_date_passes_the_follow_up_comparison_and_is_refused_facts_changed()
    {
        // [SCENARIO] POT44 (ii): V1's proposal in USD with an explicit price, 400 × 32.00 USD = 12,800.00 USD, at the
        // 1 Dec rate (1 ÷ 1.08) 11,851.85 EUR. A rate valid on the order date changes the base total; the decided follow-up
        // (explicit price) does not change.
        var k = Givens(V1Proposal(PlanningKit.Usd, 32.00m, 400m));
        var (_, approvalId, _) = Held(k);
        var stored = Assert.Single(FactsOf(Assert.Single(LogOf<ApprovalRequested>(k)))).Values;
        Assert.Equal((12800.00m, PlanningKit.Usd, 11851.85m), (Num(stored, "netTotal"), Text(stored, "currency"), Num(stored, "netTotalBase")));
        Commit(k, new SetExchangeRate(Id(), PlanningKit.Usd, OrderOn, 0.95m), P);

        var result = k.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("approval.facts-changed", "approvalId", "approved-facts-unchanged"), (error.Code, error.Field, error.Rule));
        Assert.Equal((CreatePurchase, "netTotalBase"), (ArgText(error, "command"), ArgText(error, "fact")));
        Assert.Equal(ApprovalStatus.Pending, k.State<ApprovalState>(Approvals.Stream(TestContexts.Default.Company, approvalId))?.Status);
    }

    [Fact]
    public async Task POT45_approving_accepts_the_set_and_creates_both_orders_with_the_stored_ids()
    {
        // [SCENARIO] POT45
        var k = Givens(V1Proposal(), V2Proposal());
        var (_, approvalId, accept) = Held(k);
        var v1Order = PurchaseFollowUp("S1", V1, "EUR", OrderOn);
        var v2Order = PurchaseFollowUp("S1", V2, "EUR", OrderOn);

        var result = k.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal("accepted", Txt(await SetAsync(k, "S1"), "status"));
        // The orders this approval created (G-PLAN's own given orders PO-1 and PO-2 are in the log before it).
        var created = result.Steps
            .Select(s => (s.Command.CommandId, Created: s.Events.Select(e => e.Event).OfType<NewDay.Modules.Orders.PurchaseOrderCreated>().SingleOrDefault()))
            .Where(s => s.Created is not null)
            .ToArray();
        Assert.Equal(new[] { v1Order, v2Order }.Order(), created.Select(s => s.CommandId).Order());
        Assert.Equal([12000.00m, 3000.00m], new[] { v1Order, v2Order }.Select(id => created.Single(s => s.CommandId == id).Created!.NetTotal).ToArray());
        Assert.All(created, s => Assert.Contains(k.Log, e => e.CommandId == s.CommandId && e.Event is NewDay.Modules.Orders.PurchaseOrderCreated));
        var audits = await k.FindAuditAsync(TestContexts.Default.Tenant, [accept.CommandId, v1Order, v2Order], TestContext.Current.CancellationToken);
        Assert.Equal(3, audits.Count);
        Assert.All(audits, a => Assert.Contains(a.PolicyDecisions, d => d.Policy == "pb" && d.Approver == Ben.Actor));
    }
}
