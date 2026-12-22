using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 17, PE93–PE95 (#921): approving and rejecting are a person's decision at
/// that moment, so <c>approval.approve</c> and <c>approval.reject</c> are never a step of a schedule nor a follow-up. The
/// kernel has the module that offers these commands on the surfaces, as every host does.
/// </summary>
public sealed class ApprovalScheduleTests
{
    private const string Approve = "approval.approve";

    private const string Reject = "approval.reject";

    private const string Rule = "approval-by-person";

    private static readonly DateTimeOffset MondayRun = Nov(9, 16, 0, 30);

    private sealed record Kit(InMemoryKernel Kernel, ManualClock Clock, AllowingPrincipals Principals, Guid Approval, IReadOnlyList<Guid> Pending)
    {
        public decimal Balance => Kernel.State<ToyAccount>(ToyModule.Account("A1"))?.Balance ?? 0m;

        public ScheduleRunRecorded[] Runs => [.. Kernel.Log.Where(e => e.Stream == Schedules.Runs(Company, Code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

        public async Task<IReadOnlyList<ScheduleRunReport>> TickAsync(DateTimeOffset at)
        {
            Clock.Now = at;
            return await new ScheduleRunner(Kernel, Kernel.Catalog, Kernel, Kernel, Principals, Clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken);
        }

        public void AssertAllPending() =>
            Assert.All(Pending, id => Assert.Equal(ApprovalStatus.Pending, Kernel.State<ApprovalState>(Approvals.Stream(Company, id))?.Status));
    }

    private static CommandContext As(string id, ActorKind kind = ActorKind.Person) => TestContexts.Default with { Actor = new Actor(id, kind) };

    private static CommandContext Saver(string who) => who switch
    {
        "agent" => As("bot", ActorKind.Agent) with { OnBehalfOf = new Actor("x", ActorKind.Person) },
        "system" => As("sys", ActorKind.System),
        _ => As("x"),
    };

    /// <summary>A person's deposit waits for approval; nested, another person's plan that approves it waits too.</summary>
    private static Kit Start(bool nested, params IModule[] more)
    {
        var clock = new ManualClock(Monday10);
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule(), new SchedulerModule(), new PolicyModule(), .. more]), clock);
        Committed(kernel, TestContexts.Default, new OpenAccount(Guid.NewGuid(), "A1", "Account A1"));
        Committed(kernel, TestContexts.SignedIn(Monday10), new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Person, "toy.deposit", AutonomyLevel.ApprovalRequired)]));
        var approval = Asked(kernel, As("asker"), new Deposit(Guid.NewGuid(), "A1", 7m));
        List<Guid> pending = [approval];
        if (nested)
        {
            approval = Asked(kernel, As("wrapper"), new ApproveApproval(Guid.NewGuid(), approval), new Deposit(Guid.NewGuid(), "A1", 1m));
            pending.Add(approval);
        }

        return new Kit(kernel, clock, new AllowingPrincipals(), approval, pending);
    }

    private static void Committed(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
    }

    private static Guid Asked(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = kernel.Execute(context, new CommandPlan(Guid.NewGuid(), commands));
        return result.Policy?.ApprovalId ?? throw new InvalidOperationException(KernelJson.Canonical(result.Errors));
    }

    private static ScheduledStep Step(string command, Guid approval) =>
        new(command, Json(command == Reject ? $$"""{"approvalId":"{{approval}}","reason":"suspicious"}""" : $$"""{"approvalId":"{{approval}}"}"""));

    /// <summary>A schedule saved before the rule: the record as the older version stored it.</summary>
    private static void SavedBefore(Kit kit, CommandContext saver, params ScheduledStep[] steps)
    {
        Committed(kit.Kernel, saver, NewSchedule([DepositStep()]));
        var record = Schedules.Record(Company, Code);
        kit.Kernel.SeedRecord(record, kit.Kernel.State<ScheduleState>(record)! with { Steps = steps });
    }

    private static void AssertRule((string Code, string? Field, string? Rule) error, string field) =>
        Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, field, Rule), error);

    private static void AssertRefused(Kit kit, CommandContext context, Command command, string field)
    {
        var plan = CommandPlan.Of(command);
        var log = kit.Kernel.Log.Count;
        var records = KernelJson.Canonical(kit.Kernel.RecordVersions);
        foreach (var result in new[] { kit.Kernel.Simulate(context, plan), kit.Kernel.Execute(context, plan) })
        {
            Assert.False(result.Succeeded);
            var error = Assert.Single(result.Errors);
            AssertRule((error.Code, error.Field, error.Rule), field);
        }

        Assert.Equal((log, records), (kit.Kernel.Log.Count, KernelJson.Canonical(kit.Kernel.RecordVersions)));
        kit.AssertAllPending();
    }

    [Theory]
    [InlineData("person", false, Approve)]
    [InlineData("person", true, Approve)]
    [InlineData("agent", false, Approve)]
    [InlineData("agent", true, Approve)]
    [InlineData("system", false, Approve)]
    [InlineData("system", true, Approve)]
    [InlineData("person", false, Reject)]
    [InlineData("agent", false, Reject)]
    [InlineData("system", false, Reject)]
    public void PE93_a_schedule_with_a_decision_on_an_approval_is_not_saved(string who, bool nested, string command)
    {
        // [SCENARIO] PE93: schedule.create, schedule.update and schedule.resume, simulated and executed.
        var kit = Start(nested);
        var saver = Saver(who);

        AssertRefused(kit, saver, NewSchedule([DepositStep(), Step(command, kit.Approval)]), "steps[1].command");

        Committed(kit.Kernel, saver, NewSchedule());
        AssertRefused(kit, saver, new UpdateSchedule(Guid.NewGuid(), Code, "Nightly", [Step(command, kit.Approval)], WeekdaysAt17Berlin), "steps[0].command");

        Committed(kit.Kernel, saver, new PauseSchedule(Guid.NewGuid(), Code));
        var record = Schedules.Record(Company, Code);
        kit.Kernel.SeedRecord(record, kit.Kernel.State<ScheduleState>(record)! with { Steps = [Step(command, kit.Approval)] });
        AssertRefused(kit, saver, new ResumeSchedule(Guid.NewGuid(), Code), "steps[0].command");
    }

    [Theory]
    [InlineData("person", false, Approve)]
    [InlineData("person", true, Approve)]
    [InlineData("agent", false, Approve)]
    [InlineData("agent", true, Approve)]
    [InlineData("system", false, Approve)]
    [InlineData("system", true, Approve)]
    [InlineData("person", false, Reject)]
    [InlineData("agent", false, Reject)]
    [InlineData("system", false, Reject)]
    public async Task PE94_a_schedule_saved_before_with_such_a_step_is_refused_when_it_runs(string who, bool nested, string command)
    {
        // [SCENARIO] PE94: the occurrence is recorded refused, before its principal is asked for the step; no step of it runs, as
        // after any refused step; the schedule goes on, and the next occurrence is refused the same way.
        var kit = Start(nested);
        SavedBefore(kit, Saver(who), DepositStep(), Step(command, kit.Approval));

        var report = Assert.Single(await kit.TickAsync(MondayRun));
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        var error = Assert.Single(report.Errors);
        AssertRule((error.Code, error.Field, error.Rule), "steps[1].command");

        _ = await kit.TickAsync(Nov(10, 16, 0, 30));

        Assert.Equal([Nov(9, 16), Nov(10, 16)], kit.Runs.Select(r => r.Occurrence));
        Assert.All(kit.Runs, run =>
        {
            Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
            var stored = Assert.Single(run.Errors);
            AssertRule((stored.Code, stored.Field, stored.Rule), "steps[1].command");
        });
        Assert.DoesNotContain(kit.Principals.Asked, q => q.Command == command);
        Assert.Equal(0m, kit.Balance);
        kit.AssertAllPending();
    }

    [Theory]
    [InlineData(false, Approve)]
    [InlineData(true, Approve)]
    [InlineData(false, Reject)]
    public async Task PE94_nothing_is_decided_when_it_is_the_only_step(bool nested, string command)
    {
        // [SCENARIO] PE94 with a person's schedule whose only step it is, so that no other step can be what stops the run.
        var kit = Start(nested);
        SavedBefore(kit, As("x"), Step(command, kit.Approval));

        var report = Assert.Single(await kit.TickAsync(MondayRun));

        kit.AssertAllPending();
        Assert.Equal(0m, kit.Balance);
        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        var error = Assert.Single(report.Errors);
        AssertRule((error.Code, error.Field, error.Rule), "steps[0].command");
    }

    [Theory]
    [InlineData(false, Approve)]
    [InlineData(true, Approve)]
    [InlineData(false, Reject)]
    public void PE94a_an_occurrence_that_waits_already_does_not_decide_when_it_is_approved(bool nested, string command)
    {
        // [SCENARIO] PE94a: the plan of an occurrence from before the rule, as the scheduler sent it, waits for approval.
        var kit = Start(nested);
        Committed(kit.Kernel, As("x"), NewSchedule());
        Command decision = command == Reject ? new RejectApproval(Guid.NewGuid(), kit.Approval, RejectionReason.Suspicious) : new ApproveApproval(Guid.NewGuid(), kit.Approval);
        var plan = Guid.NewGuid();
        var asked = kit.Kernel.Execute(As("x"), new CommandPlan(plan,
            [decision, new Deposit(Guid.NewGuid(), "A1", 2m), new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Succeeded, plan, [])]));
        var waiting = asked.Policy?.ApprovalId ?? throw new InvalidOperationException(KernelJson.Canonical(asked.Errors));
        var approve = CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), waiting));

        foreach (var result in new[] { kit.Kernel.Simulate(As("y"), approve), kit.Kernel.Execute(As("y"), approve) })
        {
            var error = Assert.Single(result.Errors);
            AssertRule((error.Code, error.Field, error.Rule), "approvalId");
        }

        Assert.Equal(ApprovalStatus.Pending, kit.Kernel.State<ApprovalState>(Approvals.Stream(Company, waiting))?.Status);
        Assert.Equal(0m, kit.Balance);
        kit.AssertAllPending();
    }

    [Theory]
    [InlineData(false, Approve)]
    [InlineData(true, Approve)]
    [InlineData(false, Reject)]
    public void PE95_a_follow_up_never_decides_on_an_approval(bool nested, string command)
    {
        // [SCENARIO] PE95: a synchronous reactor answers a person's command with a decision on an approval. The person did not make
        // it, so the plan is refused, simulated and executed.
        var reactor = new DecidingModule { Command = command };
        var kit = Start(nested, reactor);
        reactor.Approval = kit.Approval;
        var plan = CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A2", "Account A2"));

        foreach (var result in new[] { kit.Kernel.Simulate(As("x"), plan), kit.Kernel.Execute(As("x"), plan) })
        {
            Assert.False(result.Succeeded);
            var error = Assert.Single(result.Errors);
            Assert.Equal((KernelErrorCodes.GovernanceNotFollowUp, "governance-not-follow-up"), (error.Code, error.Rule));
        }

        Assert.Null(kit.Kernel.State<ToyAccount>(ToyModule.Account("A2")));
        Assert.Equal(0m, kit.Balance);
        kit.AssertAllPending();
    }

    /// <summary>Answers every opened account with a decision on <see cref="Approval"/>, once that is set.</summary>
    private sealed class DecidingModule : IModule, ISyncReactor<AccountOpened>
    {
        public string Name => "deciding";

        public string Command { get; init; } = Approve;

        public Guid? Approval { get; set; }

        public void Register(IModuleBuilder builder) => builder.React(this);

        public IEnumerable<Command> React(AccountOpened e, IReadContext context) => Approval is not { } approval
            ? []
            : [Command == Reject ? new RejectApproval(Guid.NewGuid(), approval, RejectionReason.Suspicious) : new ApproveApproval(Guid.NewGuid(), approval)];
    }
}
