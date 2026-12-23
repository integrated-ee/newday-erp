using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 19, PE109 and PE111–PE113 (#940), in the kernel: only the scheduler itself says that a run
/// waits for approval, and the run of a schedule that was paused meanwhile gets its answer too. The scenarios over REST and MCP are in
/// <c>NewDay.Contracts.Tests/ScheduledApprovalSurfaceTests.cs</c>.
/// </summary>
public sealed class ScheduledApprovalTests
{
    private static readonly Actor Ben = new("ben", ActorKind.Person);

    private static readonly DateTimeOffset Monday = Nov(9, 16);

    private static readonly DateTimeOffset Tuesday = Nov(10, 16);

    /// <summary>The weekday deposit of 10 at 17:00 Berlin (16:00 UTC in November), saved by an agent whose deposits need approval.</summary>
    private static SchedulingKit Kit()
    {
        var kit = new SchedulingKit();
        return kit.Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .GivenAs(TestContexts.SignedIn(kit.Clock.Now), new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired)]))
            .GivenAs(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, NewSchedule());
    }

    private static Guid PlanOf(DateTimeOffset occurrence) => Schedules.PlanId(Tenant, Company, Code, occurrence);

    private static Guid ApprovalOf(DateTimeOffset occurrence) => Approvals.Id(Tenant, Company, PlanOf(occurrence));

    private static ExecutionResult Decide(SchedulingKit kit, Command command) =>
        kit.Kernel.Execute(TestContexts.SignedIn(kit.Clock.Now) with { Actor = Ben }, CommandPlan.Of(command));

    private static (DateTimeOffset Occurrence, ScheduleRunOutcome Outcome)[] Runs(SchedulingKit kit) => [.. kit.Runs().Select(r => (r.Occurrence, r.Outcome))];

    private static RecordScheduleRun Record(ScheduleRunOutcome outcome) => new(Guid.NewGuid(), Code, Monday, outcome, PlanOf(Monday), []);

    [Fact]
    public async Task PE109_a_stored_record_that_no_longer_reads_is_not_left_out()
    {
        // [SCENARIO] PE109: the shape of a stored command can change with a version. The kernel does not run such a plan either.
        var kit = Kit();
        kit.TickAt(Monday);
        var stored = Assert.IsType<ApprovalState>(kit.Kernel.State<ApprovalState>(Approvals.Stream(Company, ApprovalOf(Monday))));
        var changed = stored.Steps[^1] with { Input = JsonSerializer.SerializeToElement(new { occurrence = "yesterday" }) };

        Assert.True(await LastIsFreeAsync(stored));
        Assert.False(await LastIsFreeAsync(stored with { Steps = [.. stored.Steps.SkipLast(1), changed] }));

        Task<bool> LastIsFreeAsync(ApprovalState approval) => ScheduleRunner.LastStepNeedsNoRightAsync(kit.Kernel, Tenant, Company, approval, TestContext.Current.CancellationToken);
    }

    public static TheoryData<string, ActorKind> OthersThanTheScheduler => new()
    {
        { "owner", ActorKind.Person },
        { "scheduler", ActorKind.Person },
        { "scheduler", ActorKind.Agent },
        { "import", ActorKind.System },
    };

    [Theory]
    [MemberData(nameof(OthersThanTheScheduler))]
    public void PE111_only_the_scheduler_records_that_a_run_waits(string id, ActorKind kind)
    {
        // [SCENARIO] PE111: a waiting record says that the scheduler sent the plan, so no other command in the process writes one.
        var kit = Kit();
        var log = kit.Kernel.Log.Count;

        var refused = kit.Kernel.Execute(TestContexts.Default with { Actor = new Actor(id, kind) }, CommandPlan.Of(Record(ScheduleRunOutcome.AwaitingApproval)));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((KernelErrorCodes.InvalidPlan, "kernel-internal-command"), (error.Code, error.Rule));
        Assert.Equal(log, kit.Kernel.Log.Count);

        var recorded = kit.Kernel.Execute(TestContexts.Default with { Actor = ScheduleRunner.SystemActor }, CommandPlan.Of(Record(ScheduleRunOutcome.AwaitingApproval)));
        Assert.True(recorded.Committed, KernelJson.Canonical(recorded.Errors));
    }

    [Fact]
    public void PE112_a_run_rejected_while_its_schedule_is_paused_is_recorded_refused_at_the_next_poll()
    {
        // [SCENARIO] PE112: the paused schedule itself runs nothing, not Tuesday's occurrence and not after the poll that records.
        var kit = Kit();
        kit.TickAt(Monday);
        kit.Given(new PauseSchedule(Guid.NewGuid(), Code));
        Assert.True(Decide(kit, new RejectApproval(Guid.NewGuid(), ApprovalOf(Monday), RejectionReason.Duplicate)).Committed);

        var report = Assert.Single(kit.TickAt(Tuesday.AddMinutes(1)));

        Assert.Equal((Monday, ScheduleRunOutcome.Refused), (report.Occurrence, report.Outcome));
        Assert.Equal([(Monday, ScheduleRunOutcome.AwaitingApproval), (Monday, ScheduleRunOutcome.Refused)], Runs(kit));
        var error = Assert.Single(kit.Runs()[^1].Errors);
        Assert.Equal((ApprovalErrorCodes.Rejected, "duplicate"), (error.Code, error.Args?["reason"]));
        Assert.Empty(kit.TickAt(Tuesday.AddMinutes(2)));
        Assert.Equal(0m, kit.Balance());

        // It goes on after it is resumed, from then on.
        kit.GivenAs(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, new ResumeSchedule(Guid.NewGuid(), Code));
        Assert.Equal(Nov(11, 16), Assert.Single(kit.TickAt(Nov(11, 16, 1))).Occurrence);
    }

    [Fact]
    public void PE112_nothing_is_recorded_in_an_archived_company()
    {
        // [SCENARIO] PE112 with company-archive CA33: the rejection is recorded once the company is no longer archived.
        var kit = Kit();
        kit.TickAt(Monday);
        kit.Given(new PauseSchedule(Guid.NewGuid(), Code));
        Assert.True(Decide(kit, new RejectApproval(Guid.NewGuid(), ApprovalOf(Monday), RejectionReason.Duplicate)).Committed);
        kit.GivenAs(TestContexts.SignedIn(kit.Clock.Now), new ArchiveCompany(Guid.NewGuid()));

        Assert.Empty(kit.TickAt(Tuesday));
        Assert.Equal([(Monday, ScheduleRunOutcome.AwaitingApproval)], Runs(kit));

        kit.GivenAs(TestContexts.SignedIn(kit.Clock.Now), new UnarchiveCompany(Guid.NewGuid()));
        Assert.Equal(ScheduleRunOutcome.Refused, Assert.Single(kit.TickAt(Tuesday.AddMinutes(1))).Outcome);
    }

    [Fact]
    public void PE113_a_run_that_waits_when_its_schedule_is_paused_goes_on_waiting()
    {
        // [SCENARIO] PE113: approving is refused and says why; after the pause the same approval runs the plan, once.
        var kit = Kit();
        kit.TickAt(Monday);
        kit.Given(new PauseSchedule(Guid.NewGuid(), Code));

        var refused = Decide(kit, new ApproveApproval(Guid.NewGuid(), ApprovalOf(Monday)));

        Assert.Equal(ScheduleErrorCodes.Paused, Assert.Single(refused.Errors).Code);
        Assert.Empty(kit.TickAt(Monday.AddMinutes(5)));
        Assert.Equal([(Monday, ScheduleRunOutcome.AwaitingApproval)], Runs(kit));

        kit.GivenAs(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, new ResumeSchedule(Guid.NewGuid(), Code));
        Assert.True(Decide(kit, new ApproveApproval(Guid.NewGuid(), ApprovalOf(Monday))).Committed);
        Assert.Equal([(Monday, ScheduleRunOutcome.AwaitingApproval), (Monday, ScheduleRunOutcome.Succeeded)], Runs(kit));
        Assert.Equal(10m, kit.Balance());
    }
}
