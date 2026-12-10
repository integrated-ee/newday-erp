using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 14, PE68–PE70: an occurrence whose plan the policy sends to
/// approval is recorded once as awaiting approval, not decided again on later polls, and recorded as succeeded once its
/// approval is approved, or as refused with the rejection reason once it is rejected.
/// </summary>
public sealed class SchedulePolicyTests
{
    private static readonly Actor Agent = new("agent-1", ActorKind.Agent);

    private static readonly Actor Ben = new("ben", ActorKind.Person);

    private static readonly DateTimeOffset Monday = Nov(9, 16);

    private static readonly DateTimeOffset Tuesday = Nov(10, 16);

    /// <summary>The agent's weekday deposit at 17:00 Berlin (16:00 UTC in November), under a rule that needs approval.</summary>
    private static SchedulingKit Kit()
    {
        var kit = new SchedulingKit();
        var admin = TestContexts.Default with { SignedInAt = kit.Clock.Now };
        return kit.Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .GivenAs(admin, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired)]))
            .GivenAs(TestContexts.AgentForUser with { Actor = Agent }, NewSchedule());
    }

    private static Guid PlanOf(DateTimeOffset occurrence) => Schedules.PlanId(Tenant, Company, Code, occurrence);

    private static Guid ApprovalOf(DateTimeOffset occurrence) => Approvals.Id(Tenant, Company, PlanOf(occurrence));

    private static ExecutionResult Decide(SchedulingKit kit, Command command) =>
        kit.Kernel.Execute(TestContexts.Default with { Actor = Ben, SignedInAt = kit.Clock.Now }, CommandPlan.Of(command));

    [Fact]
    public void PE68_an_occurrence_that_needs_approval_is_recorded_once_as_awaiting_approval()
    {
        // [SCENARIO] PE68
        var kit = Kit();

        kit.TickAt(Monday);
        kit.TickAt(Monday.AddMinutes(1));
        kit.TickAt(Monday.AddMinutes(30));

        var run = Assert.Single(kit.Runs());
        Assert.Equal((ScheduleRunOutcome.AwaitingApproval, Monday, (Guid?)PlanOf(Monday)), (run.Outcome, run.Occurrence, run.PlanId));
        Assert.Empty(run.Errors);
        Assert.Single(kit.Kernel.Log, e => e.Event is ApprovalRequested);
        var approval = kit.Kernel.State<ApprovalState>(Approvals.Stream(Company, ApprovalOf(Monday)));
        Assert.Equal((ApprovalStatus.Pending, Agent), (approval?.Status, approval?.RequestedBy));
        Assert.Equal(0m, kit.Balance());

        // The next day's occurrence is a new plan and a new approval.
        kit.TickAt(Tuesday);

        Assert.Equal(
            new[] { (Monday, ScheduleRunOutcome.AwaitingApproval), (Tuesday, ScheduleRunOutcome.AwaitingApproval) },
            kit.Runs().Select(r => (r.Occurrence, r.Outcome)));
        Assert.Equal(2, kit.Kernel.Log.Count(e => e.Event is ApprovalRequested));
        Assert.Equal(0m, kit.Balance());
    }

    [Fact]
    public void PE69_an_approved_occurrence_is_recorded_as_succeeded()
    {
        // [SCENARIO] PE69 (re-review, 2 Dec)
        var kit = Kit();
        kit.TickAt(Monday);

        var approved = Decide(kit, new ApproveApproval(Guid.NewGuid(), ApprovalOf(Monday)));
        kit.TickAt(Monday.AddMinutes(5));

        Assert.True(approved.Committed, KernelJson.Canonical(approved.Errors));
        Assert.Equal(10m, kit.Balance());
        var runs = kit.Runs();
        Assert.Equal(new[] { ScheduleRunOutcome.AwaitingApproval, ScheduleRunOutcome.Succeeded }, runs.Select(r => r.Outcome));
        Assert.All(runs, r => Assert.Equal((Monday, (Guid?)PlanOf(Monday)), (r.Occurrence, r.PlanId)));
        Assert.Empty(runs[1].Errors);

        // Nothing more happens on later polls of the same day.
        kit.TickAt(Monday.AddMinutes(30));
        Assert.Equal(2, kit.Runs().Count);
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void PE70_a_rejected_occurrence_is_recorded_as_refused_with_the_rejection_reason()
    {
        // [SCENARIO] PE70 (re-review, 2 Dec)
        var kit = Kit();
        kit.TickAt(Monday);

        var rejected = Decide(kit, new RejectApproval(Guid.NewGuid(), ApprovalOf(Monday), RejectionReason.Suspicious));
        kit.TickAt(Monday.AddMinutes(5));

        Assert.True(rejected.Committed, KernelJson.Canonical(rejected.Errors));
        Assert.Equal(0m, kit.Balance());
        var runs = kit.Runs();
        Assert.Equal(new[] { ScheduleRunOutcome.AwaitingApproval, ScheduleRunOutcome.Refused }, runs.Select(r => r.Outcome));
        Assert.Equal(Monday, runs[1].Occurrence);
        var error = Assert.Single(runs[1].Errors);
        Assert.Equal((ApprovalErrorCodes.Rejected, "suspicious"), (error.Code, error.Args?["reason"]));

        kit.TickAt(Monday.AddMinutes(30));
        Assert.Equal(2, kit.Runs().Count);
    }
}
