using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/reactor-follow-up-policy.md (#562) FP60–FP62 on the shipped planning acceptance: a company rule on
/// <c>purchase.create-order</c> holds a person's <c>planning.accept-proposals</c> because of the purchase order its
/// <c>AcceptanceReactor</c> adds (decisions 1, 6 and 7); the approval runs the stored follow-ups (decision 8); and the
/// acceptance's own rule, decided on today's state, still refuses a superseded set (policy-engine decision 8).
/// Givens: MRP54's set S1 with one purchase proposal (P-1) and one production proposal (P-2).
/// </summary>
public sealed class AcceptFollowUpPolicyTests
{
    private const string AcceptName = "planning.accept-proposals";
    private const string CreateProduction = "production.create-order";
    private const string CreatePurchase = "purchase.create-order";

    private static readonly CommandContext Ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = ClockNow };

    /// <summary>FP60's givens: MRP54, S1 and S2 saved from the same read by G, and rule po-approve.</summary>
    private static async Task<InMemoryKernel> GivensAsync()
    {
        var (k, _) = Mrp54();
        var (s1, _) = await SaveFromReadAsync(k, "S1", Blank);
        var (s2, _) = await SaveFromReadAsync(k, "S2", Blank);
        Commit(k, s1, G);
        Commit(k, s2, G);
        Commit(k, new UpdatePolicy(Id(), [new PolicyRule("po-approve", ActorKind.Person, CreatePurchase, AutonomyLevel.ApprovalRequired)]), TestContexts.SignedIn(ClockNow));
        return k;
    }

    private static Guid Production => ProductionFollowUp("S1", "P-2");

    private static Guid PurchaseGroup => PurchaseFollowUp("S1", V2, Usd, Dec(20));

    /// <summary>FP60: P accepts S1; the plan waits for approval.</summary>
    private static (AcceptProposals Accept, ExecutionResult Result, Guid ApprovalId) Held(InMemoryKernel k)
    {
        var accept = new AcceptProposals(Id(), "S1");
        var (simulated, result) = SimulateThenExecute(k, accept, P);
        Assert.Equal(Json(simulated.Policy?.FollowUp), Json(result.Policy?.FollowUp));
        var approvalId = result.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"The acceptance was not held: {Json(result.Errors)}");
        return (accept, result, approvalId);
    }

    [Fact]
    public async Task FP60_a_rule_on_purchase_create_order_holds_the_acceptance_and_stores_both_order_follow_ups()
    {
        // [SCENARIO] FP60
        var k = await GivensAsync();

        var (accept, result, approvalId) = Held(k);

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "po-approve"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp(CreatePurchase, PurchaseGroup, AcceptName), result.Policy?.FollowUp);
        Assert.Equal([accept.CommandId, Production, PurchaseGroup], result.Steps.Select(s => s.Command.CommandId).ToArray());

        var requested = Assert.Single(LogOf<ApprovalRequested>(k));
        Assert.Equal((AcceptName, accept.CommandId), (Assert.Single(requested.Steps).Command, requested.Steps[0].Input.GetProperty("commandId").GetGuid()));
        Assert.NotNull(requested.FollowUps);
        Assert.Equal(
            [$"{CreateProduction} {Production:D}", $"{CreatePurchase} {PurchaseGroup:D}"],
            requested.FollowUps.Select(f => $"{f.Command} {f.Input.GetProperty("commandId").GetGuid():D}").ToArray());
        Assert.Equal(approvalId, requested.ApprovalId);

        Assert.Equal("saved", Txt(await SetAsync(k, "S1"), "status"));
        Assert.DoesNotContain(k.Log, e => e.CommandId == Production || e.CommandId == PurchaseGroup || e.CommandId == accept.CommandId);
        Assert.Equal(0L, AcceptanceVersion(k));
    }

    [Fact]
    public async Task FP61_the_approval_accepts_the_set_and_creates_both_drafts_with_the_stored_ids()
    {
        // [SCENARIO] FP61
        var k = await GivensAsync();
        var (accept, _, approvalId) = Held(k);
        var approve = new ApproveApproval(Id(), approvalId);

        var result = k.Execute(Ben, CommandPlan.Of(approve));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([approve.CommandId, accept.CommandId, Production, PurchaseGroup], result.Steps.Select(s => s.Command.CommandId).ToArray());
        Assert.Equal("accepted", Txt(await SetAsync(k, "S1"), "status"));
        Assert.Equal(1L, AcceptanceVersion(k));
        Assert.Equal("S1 Purchase [P-1] " + No(result, "PO"), AcceptedText(await AcceptedOrderAsync(k, PurchaseGroup)));
        var audits = await k.FindAuditAsync(TestContexts.Default.Tenant, [accept.CommandId, Production, PurchaseGroup], TestContext.Current.CancellationToken);
        Assert.Equal(3, audits.Count);
        Assert.All(audits, a =>
        {
            Assert.Equal(TestContexts.Default.Actor, a.Actor);
            var decision = Assert.Single(a.PolicyDecisions);
            Assert.Equal(("po-approve", PolicyOutcome.RequireApproval, (Actor?)Ben.Actor), (decision.Policy, decision.Outcome, decision.Approver));
        });
    }

    [Fact]
    public async Task FP62_a_set_superseded_while_its_acceptance_waits_is_refused_by_the_acceptances_own_rule()
    {
        // [SCENARIO] FP62. S2 (same location, saved from the same read) cannot be accepted in part (its production
        // proposal's cuts draw on the purchase proposal: planning.proposal-depends), and accepting all of it would be
        // held by po-approve too. So, while S1's acceptance waits, Ann removes the rule and S2 is accepted whole; that
        // supersedes S1. Approval-run steps are not judged again (FP35), so the removed rule plays no part in Ben's
        // approval: only the acceptance's own rule, decided on today's state, refuses it.
        var k = await GivensAsync();
        var (_, _, approvalId) = Held(k);
        Commit(k, new UpdatePolicy(Id(), []), TestContexts.SignedIn(ClockNow));
        Accept(k, "S2");
        Assert.Equal(1L, AcceptanceVersion(k));
        var footprint = ProposalKit.Footprint(k);

        var result = k.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), approvalId)));

        Assert.False(result.Committed);
        ErrorOn(result, ProposalsSuperseded, "setId");
        Assert.DoesNotContain(result.Errors, e => e.Code == "approval.follow-ups-changed");
        Assert.Equal(footprint, ProposalKit.Footprint(k));
        Assert.Equal(ApprovalStatus.Pending, k.State<ApprovalState>(Approvals.Stream(TestContexts.Default.Company, approvalId))?.Status);
        Assert.Equal("saved", Txt(await SetAsync(k, "S1"), "status"));
    }
}
