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
/// docs/specs/policy-order-totals.md (#566) POT43 and POT44 (i) on price-rules' G-PRICE and G-TOY-PRICE (W/MAIN average
/// 12.70, so <c>toy.markup</c> answers 13.970000): the purchase order a planning acceptance adds is judged on the facts of
/// the decided follow-up, whose price the bound <c>purchase.price</c> rule filled (decision 9), not on the reactor output;
/// and a stock receipt that changes the rule's answer while the approval waits is <c>approval.follow-ups-changed</c>,
/// checked before the facts (decision 8 "Order of checks"). Setup as price-rules PR35, with rule <c>pb</c> instead of
/// <c>po-approve</c>.
/// </summary>
public sealed class PriceFactsPolicyTests
{
    private const string CreatePurchase = "purchase.create-order";

    /// <summary><c>pb (person, purchase.create-order, approval-required, derived.netTotalBase &gt; 10000.0)</c>.</summary>
    private static readonly PolicyRule Pb = new("pb", ActorKind.Person, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0");

    private static readonly JsonSerializerOptions Wire = new(JsonSerializerDefaults.Web);

    /// <summary>G-PRICE with Planning; <c>purchase.price</c> bound to toy.markup when <paramref name="bound"/>; <paramref name="rule"/> (pb by default); S1 with V1's proposal W <paramref name="quantity"/> saved without a price (defaulted 11.80 from the sourcing).</summary>
    private static PriceWorld Givens(decimal quantity, bool bound = true, PolicyRule? rule = null)
    {
        var w = PlanningWorld();
        if (bound)
        {
            Bind(w, PurchaseSlot, PriceToys.Markup);
        }

        var p1 = Assert.Single(Saved(Commit(w, SaveWithoutBasis("S1", PurchaseProposal("P-1", W, quantity)))));
        Assert.Equal((11.800000m, (bool?)true), (p1.UnitPrice, PriceDefaultedOf(p1)));
        Commit(w, new UpdatePolicy(Id(), [rule ?? Pb]), Ann);
        return w;
    }

    private static JsonElement StoredFacts(ApprovalRequested requested)
    {
        var json = JsonSerializer.SerializeToElement(requested, Wire);
        Assert.True(json.TryGetProperty("facts", out var facts) && facts.ValueKind == JsonValueKind.Array, "approval.requested has no facts member.");
        var entry = Assert.Single(facts.EnumerateArray());
        Assert.Equal((CreatePurchase, "order.total-facts"), (entry.GetProperty("command").GetString(), entry.GetProperty("facts").GetString()));
        return entry.GetProperty("values");
    }

    private static decimal? Num(JsonElement values, string name) =>
        values.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.GetDecimal() : null;

    private static (ExecutionResult Result, Guid ApprovalId) Held(PriceWorld w)
    {
        var (_, result) = Both(w, new AcceptProposals(Id(), "S1"), Ann);
        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        return (result, result.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The acceptance was not held: {Json(result.Errors)}"));
    }

    [Fact]
    public void POT43_the_follow_up_is_judged_on_the_price_the_bound_rule_filled()
    {
        // [SCENARIO] POT43: W 1,000 × 13.970000 = 13,970.00 > 10,000.00.
        var w = Givens(1000m);

        var (result, approvalId) = Held(w);

        Assert.Equal((AutonomyLevel.ApprovalRequired, "pb"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(CreatePurchase, result.Policy?.FollowUp?.Command);
        var step = Assert.Single(PurchaseSteps(result));
        var decided = Assert.IsType<CreatePurchaseOrder>(step.Command);
        Assert.Equal(13.970000m, Assert.Single(decided.Lines).UnitPrice);
        var requested = Assert.Single(w.Kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>());
        Assert.Equal(approvalId, requested.ApprovalId);
        var facts = StoredFacts(requested);
        Assert.Equal((13970.00m, 13970.00m), (Num(facts, "netTotal"), Num(facts, "netTotalBase")));
        Assert.Equal(decided.CommandId, result.Policy?.FollowUp?.CommandId);
        Assert.DoesNotContain(w.Kernel.Log, e => e.Event is PurchaseOrderCreated);
    }

    [Fact]
    public void POT43_the_reactor_output_has_no_price_and_a_payload_condition_on_its_lines_still_sees_none()
    {
        // [SCENARIO] POT43: "A condition on payload.lines would still see the reactor output (FP8b)". A person rule that
        // holds a purchase order whose first line was sent without a price holds this acceptance, although the decided
        // follow-up has a price.
        var w = Givens(1000m, rule: new PolicyRule("no-price", ActorKind.Person, CreatePurchase, AutonomyLevel.ApprovalRequired, "payload.lines[0].unitPrice == null"));

        var (result, _) = Held(w);

        Assert.Equal("no-price", result.Policy?.Rule);
        Assert.Equal(13.970000m, Assert.Single(Assert.IsType<CreatePurchaseOrder>(Assert.Single(PurchaseSteps(result)).Command).Lines).UnitPrice);
    }

    [Fact]
    public void POT43_the_facts_follow_the_decided_price_not_the_saved_sourcing_price()
    {
        // [SCENARIO] Decision 9, discriminating: W 800 at the saved sourcing price 11.80 is 9,440.00 (not over), but the
        // bound rule decides 13.97, 11,176.00 (over). Unbound, the reactor sends 11.80 and the acceptance commits.
        var bound = Givens(800m);
        var unbound = Givens(800m, bound: false);

        var (held, approvalId) = Held(bound);
        var committed = Commit(unbound, new AcceptProposals(Id(), "S1"), Ann);

        Assert.Equal("pb", held.Policy?.Rule);
        Assert.Equal(11176.00m, Num(StoredFacts(Assert.Single(bound.Kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>(), r => r.ApprovalId == approvalId)), "netTotal"));
        Assert.Null(committed.Policy);
        Assert.Equal(9440.00m, Assert.Single(PurchaseSteps(committed)).Events.Select(e => e.Event).OfType<PurchaseOrderCreated>().Single().NetTotal);
    }

    [Fact]
    public void POT44_i_a_stock_receipt_that_changes_the_markup_is_follow_ups_changed_before_the_facts_are_compared()
    {
        // [SCENARIO] POT44 (i), as price-rules PR35 (i): W/MAIN 20, 261.00 → 13.05 × 1.1 = 14.355000.
        var w = Givens(1000m);
        var (_, approvalId) = Held(w);
        Commit(w, new PostStockReceipt(Id(), Nov(12), Main, [new StockReceiptLine(W, 5m, 14.10m, A01, OffsetAccount: OpeningBalances)]));
        var before = Footprint(w.Kernel);

        var result = w.Kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

        Assert.False(result.Committed);
        var error = ErrorOf(result, ApprovalErrorCodes.FollowUpsChanged, "approvalId");
        Assert.Equal((CreatePurchase, "changed"), (ArgOf(error, "command"), ArgOf(error, "change")));
        Assert.DoesNotContain(result.Errors, e => e.Code == "approval.facts-changed");
        Assert.Equal(ApprovalStatus.Pending, w.Kernel.State<ApprovalState>(Approvals.Stream(A, approvalId))?.Status);
        Assert.Equal(before, Footprint(w.Kernel));
    }
}
