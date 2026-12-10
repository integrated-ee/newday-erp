using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.DraftOrderKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md <i>C1</i> MRP104 on the shipped planning acceptance, in reactor-follow-up-policy FP60's form: a
/// company rule on <c>purchase.change-order</c> holds a person's <c>planning.accept-proposals</c> because of the change
/// follow-up its reactor adds; the set stays saved and PO-2 unchanged; when PO-2 changes before the approval, the stored
/// plan is refused <c>planning.order-changed</c> by the acceptance's own check and nothing changes.
/// </summary>
public sealed class ChangeFollowUpPolicyTests
{
    private static readonly CommandContext Ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = ClockNow };

    /// <summary>MRP97's set S9 (G-DRAFT-PO, MRP94's proposals) and the rule po-approve on purchase.change-order.</summary>
    private static async Task<DraftWorld> GivensAsync()
    {
        var w = DraftPo();
        var (save, _) = await SaveFromReadC1Async(w.Kernel, "S9", Coil1000);
        Commit(w.Kernel, save, G);
        Commit(w.Kernel, new UpdatePolicy(Id(), [new PolicyRule("po-approve", ActorKind.Person, ChangePurchase, AutonomyLevel.ApprovalRequired)]), TestContexts.SignedIn(ClockNow));
        return w;
    }

    private static Guid Held(InMemoryKernel k, Command command, out ExecutionResult result)
    {
        var (simulated, executed) = SimulateThenExecute(k, command, P);
        Assert.Equal(Json(simulated.Policy?.FollowUp), Json(executed.Policy?.FollowUp));
        result = executed;
        return executed.Policy?.ApprovalId ?? throw new Xunit.Sdk.XunitException($"{ContractNameAttribute.Of(command.GetType())} was not held: {Json(executed.Errors)}");
    }

    [Fact]
    public async Task MRP104_a_rule_on_purchase_change_order_holds_the_acceptance_and_names_the_change_follow_up()
    {
        // [SCENARIO] MRP104: approval required, rule po-approve, followUp (purchase.change-order, its derived id,
        // planning.accept-proposals); the set stays saved, PO-2 unchanged.
        var w = await GivensAsync();
        var version = w.Po2Version;
        var accept = new AcceptProposals(Id(), "S9");
        var follow = PurchaseChangeFollowUp("S9", w.Docs.Po2);

        Held(w.Kernel, accept, out var result);

        Assert.False(result.Committed);
        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal((AutonomyLevel.ApprovalRequired, "po-approve"), (result.Policy?.Level, result.Policy?.Rule));
        Assert.Equal(new PolicyFollowUp(ChangePurchase, follow, AcceptName), result.Policy?.FollowUp);
        Assert.Equal([accept.CommandId, follow], result.Steps.Select(s => s.Command.CommandId).ToArray());
        var requested = Assert.Single(LogOf<ApprovalRequested>(w.Kernel));
        Assert.NotNull(requested.FollowUps);
        Assert.Equal([$"{ChangePurchase} {follow:D}"], requested.FollowUps.Select(f => $"{f.Command} {f.Input.GetProperty("commandId").GetGuid():D}").ToArray());
        Assert.Equal("saved", Txt(await SetAsync(w.Kernel, "S9"), "status"));
        Assert.Equal((version, 30m), (w.Po2Version, PurchaseOrder(w.Kernel, w.Docs.Po2).Line(1)!.Line.Quantity));
    }

    [Fact]
    public async Task MRP104_when_PO_2_changes_before_the_approval_the_stored_plan_is_refused_order_changed_and_nothing_changes()
    {
        // [SCENARIO] MRP104: PO-2 is changed by a person (held by the same rule and approved by Ben), then Ben approves the
        // acceptance: refused planning.order-changed; the set stays saved and PO-2 keeps the person's change.
        var w = await GivensAsync();
        var v = w.Po2Version;
        var acceptance = Held(w.Kernel, new AcceptProposals(Id(), "S9"), out _);
        var personChange = Held(w.Kernel, new ChangePurchaseOrder(Id(), w.Docs.Po2, [new PurchaseOrderLineInput(Coil1000, 40m, 16.50m, ExpectedDate: Dec(16), LineNo: 1)]), out _);
        var changed = w.Kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), personChange)));
        Assert.True(changed.Committed, Json(changed.Errors));
        Assert.Equal(v + 1, w.Po2Version);
        var footprint = ProposalKit.Footprint(w.Kernel);

        var result = w.Kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), acceptance)));

        Assert.False(result.Committed);
        var error = ErrorOn(result, "planning.order-changed", "setId");
        Assert.Equal(("P-1", w.Docs.Po2), (ArgText(error, "proposal"), ArgText(error, "order")));
        Assert.Equal(footprint, ProposalKit.Footprint(w.Kernel));
        Assert.Equal("saved", Txt(await SetAsync(w.Kernel, "S9"), "status"));
        Assert.Equal((v + 1, 40m), (w.Po2Version, PurchaseOrder(w.Kernel, w.Docs.Po2).Line(1)!.Line.Quantity));
    }

    [Fact]
    public async Task MRP104_edge_approved_without_a_change_in_between_PO_2_becomes_60()
    {
        // FP61's form: Ben's approval runs the stored follow-ups with their stored ids.
        var w = await GivensAsync();
        var acceptance = Held(w.Kernel, new AcceptProposals(Id(), "S9"), out _);

        var result = w.Kernel.Execute(Ben, CommandPlan.Of(new ApproveApproval(Id(), acceptance)));

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Contains(result.Steps, s => s.Command.CommandId == PurchaseChangeFollowUp("S9", w.Docs.Po2) && s.Command is ChangePurchaseOrder);
        Assert.Equal(60m, PurchaseOrder(w.Kernel, w.Docs.Po2).Line(1)!.Line.Quantity);
        Assert.Equal("accepted", Txt(await SetAsync(w.Kernel, "S9"), "status"));
    }
}
