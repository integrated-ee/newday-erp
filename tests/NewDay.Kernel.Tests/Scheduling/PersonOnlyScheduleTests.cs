using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Issue #813, the orchestrator's scenarios for schedules (comment on #813, logged on #194): a schedule never runs a command
/// declared <see cref="RequiresSignedInPersonAttribute"/>, because nobody is signed in when it runs. <c>schedule.create</c>,
/// <c>schedule.update</c> and <c>schedule.resume</c> refuse a declared step with <c>schedule.command-not-schedulable</c>,
/// field <c>steps[i].command</c>, rule <c>signed-in-person</c> (in simulate too; nothing saved). A schedule saved before the
/// command was declared is refused when it runs, before its principal is authorised, and the occurrence is recorded
/// Refused, also when its plan would need approval. The runner clears <see cref="CommandContext.SignedInAt"/> from the
/// context it runs in, whatever the principal check returns. As in IC26 and IC27, "saved before" is a schedule saved
/// while the same contract was not declared (an older module version), then read by a kernel with the newer version.
/// </summary>
public sealed class PersonOnlyScheduleTests
{
    private const string FilingCommand = "toyfile.record-filing";

    /// <summary>The rule of the refusal (the orchestrator's decision).</summary>
    private const string SignedInPersonRule = "signed-in-person";

    /// <summary>A person who signed in at 10:00 on Monday saves the schedules: even a signed-in person cannot schedule it.</summary>
    private static readonly CommandContext Saver = TestContexts.SignedIn(Monday10);

    /// <summary>Monday's occurrence (17:00 Berlin) has just become due.</summary>
    private static readonly DateTimeOffset MondayRun = Nov(9, 16, 0, 30);

    private static ScheduledStep FilingStep(string key = "f") => new(FilingCommand, Json($$"""{"key":"{{key}}"}"""));

    private static ScheduledStep ProbeStep() => new("toyfile.probe", Json("""{"key":"p"}"""));

    private static ModuleCatalog Declared() => ModuleCatalog.Build([new ToyModule(), new DeclaredFilingModule(), new SchedulerModule()]);

    private static ModuleCatalog Undeclared() => ModuleCatalog.Build([new ToyModule(), new UndeclaredFilingModule(), new SchedulerModule()]);

    private static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed, $"Given {ContractNameAttribute.Of(command.GetType())} must commit; got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>
    /// A kernel with the newer module version (the filing command declared) whose log holds what <paramref name="setup"/>
    /// committed under the older version (not declared), at <see cref="Monday10"/>; and the older kernel itself, for the
    /// controls.
    /// </summary>
    private static (InMemoryKernel Now, InMemoryKernel Before, ManualClock Clock) SavedBeforeTheChange(Action<InMemoryKernel> setup)
    {
        var clock = new ManualClock(Monday10);
        var before = new InMemoryKernel(Undeclared(), clock);
        setup(before);
        return (before.Replay(Declared()), before, clock);
    }

    private static ScheduleRunner Runner(InMemoryKernel kernel, ModuleCatalog catalog, ISchedulePrincipals principals, ManualClock clock) =>
        new(kernel, catalog, kernel, kernel, principals, clock);

    private static ScheduleRunRecorded[] Runs(InMemoryKernel kernel) =>
        [.. kernel.Log.Where(e => e.Stream == Schedules.Runs(Company, Code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

    private static void AssertSignedInPersonRule(IReadOnlyList<TypedError> errors, string field)
    {
        var error = Assert.Single(errors);
        Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, field, SignedInPersonRule), (error.Code, error.Field, error.Rule));
    }

    private static void AssertSignedInPersonRule(IReadOnlyList<ScheduleRunError> errors, string field)
    {
        var error = Assert.Single(errors);
        Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, field, SignedInPersonRule), (error.Code, error.Field, error.Rule));
    }

    private static void AssertNothingFiled(InMemoryKernel kernel)
    {
        Assert.DoesNotContain(kernel.Log, e => e.Event is ToyFiled);
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == FilingCommand);
    }

    // --- Saving: create, update, resume ----------------------------------------------------------------------------------

    [Fact]
    public void Creating_a_schedule_with_a_declared_step_is_refused_as_not_schedulable()
    {
        // [SCENARIO] schedule.create refuses a declared step: field steps[i].command, rule signed-in-person; simulated too.
        var result = Scenario.For(new ToyModule(), new DeclaredFilingModule(), new SchedulerModule())
            .As(Saver)
            .GivenExecuted(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .When(NewSchedule([DepositStep(), FilingStep()]))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[1].command");

        AssertSignedInPersonRule(result.Executed.Errors, "steps[1].command");
        AssertSignedInPersonRule(result.Simulated.Errors, "steps[1].command");
        Assert.Null(result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code)));
    }

    [Fact]
    public void Updating_a_schedule_to_a_declared_step_is_refused_and_the_schedule_is_unchanged()
    {
        // [SCENARIO] schedule.update refuses a declared step.
        var result = Scenario.For(new ToyModule(), new DeclaredFilingModule(), new SchedulerModule())
            .As(Saver)
            .GivenExecuted(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"), NewSchedule())
            .When(new UpdateSchedule(Guid.NewGuid(), Code, "Nightly filing", [FilingStep()], WeekdaysAt17Berlin))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command");

        AssertSignedInPersonRule(result.Executed.Errors, "steps[0].command");
        AssertSignedInPersonRule(result.Simulated.Errors, "steps[0].command");
        Assert.Equal("toy.deposit", Assert.Single(result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Steps).Command);
    }

    [Fact]
    public void The_same_command_not_declared_can_be_scheduled()
    {
        // Control: the refusals are about the declaration, not about the command, its arguments or the saver.
        var result = Scenario.For(new ToyModule(), new UndeclaredFilingModule(), new SchedulerModule())
            .As(Saver)
            .When(NewSchedule([FilingStep()]));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
    }

    [Fact]
    public void Resuming_a_paused_schedule_saved_before_the_command_was_declared_is_refused()
    {
        // [SCENARIO] schedule.resume refuses a declared step: resuming would make it run as the resumer.
        var (kernel, _, _) = SavedBeforeTheChange(k => Given(k, TestContexts.Default, NewSchedule([FilingStep()]), new PauseSchedule(Guid.NewGuid(), Code)));
        var resume = CommandPlan.Of(new ResumeSchedule(Guid.NewGuid(), Code));
        var records = KernelJson.Canonical(kernel.RecordVersions);

        var simulated = kernel.Simulate(Saver, resume);
        var executed = kernel.Execute(Saver, resume);

        Assert.False(executed.Committed);
        AssertSignedInPersonRule(executed.Errors, "steps[0].command");
        AssertSignedInPersonRule(simulated.Errors, "steps[0].command");
        Assert.Equal(records, KernelJson.Canonical(kernel.RecordVersions));
        Assert.False(kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Enabled);
    }

    // --- Running a schedule saved before the change ----------------------------------------------------------------------

    [Fact]
    public async Task An_old_schedules_run_is_refused_before_authorising_and_recorded_refused()
    {
        // [SCENARIO] "An old schedule's run refuses before authorising and records the occurrence Refused." The principal
        // check would even say the saver is signed in; the step never runs.
        var (kernel, before, clock) = SavedBeforeTheChange(k => Given(k, TestContexts.Default, NewSchedule([FilingStep()])));
        var principals = new SignedInPrincipals(Monday10);
        clock.Now = MondayRun;

        var report = Assert.Single(await Runner(kernel, Declared(), principals, clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        AssertSignedInPersonRule(report.Errors, "steps[0].command");
        var run = Assert.Single(Runs(kernel));
        Assert.Equal((ScheduleRunOutcome.Refused, Nov(9, 16)), (run.Outcome, run.Occurrence));
        AssertSignedInPersonRule(run.Errors, "steps[0].command");
        Assert.DoesNotContain(principals.Asked, q => q.Command == FilingCommand);
        AssertNothingFiled(kernel);

        // Control: under the older module version the same schedule files with nobody signed in (the bug of #813).
        var old = Assert.Single(await Runner(before, Undeclared(), new SignedInPrincipals(Monday10), clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken));
        Assert.Equal(ScheduleRunOutcome.Succeeded, old.Outcome);
        Assert.Contains(before.Log, e => e.Event is ToyFiled);
    }

    [Fact]
    public async Task An_old_schedules_run_is_refused_as_not_schedulable_even_when_its_principal_is_denied()
    {
        // "Before authorising": the refusal is the person-only one, not the principal check's.
        var (kernel, _, clock) = SavedBeforeTheChange(k => Given(k, TestContexts.Default, NewSchedule([FilingStep()])));
        clock.Now = MondayRun;

        var report = Assert.Single(await Runner(kernel, Declared(), new DenyingPrincipals(), clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        AssertSignedInPersonRule(report.Errors, "steps[0].command");
        AssertSignedInPersonRule(Assert.Single(Runs(kernel)).Errors, "steps[0].command");
    }

    [Fact]
    public async Task An_old_schedules_occurrence_that_needs_approval_is_recorded_refused_not_awaiting_approval()
    {
        // [SCENARIO] "A schedule occurrence needing approval is Refused, not AwaitingApproval": no approval is stored, so no
        // person can later approve a filing that nobody signed in asked for. The policy asks approval for every toyfile
        // command a person runs; the second schedule (the probe, not declared) is the control that it does.
        const string ProbeSchedule = "nightly-probe";
        var admin = TestContexts.SignedIn(Monday10);
        var (kernel, _, clock) = SavedBeforeTheChange(k =>
        {
            Given(k, admin, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("filings", ActorKind.Person, "toyfile.*", AutonomyLevel.ApprovalRequired)]));
            Given(k, TestContexts.Default, NewSchedule([FilingStep()]), NewSchedule([ProbeStep()], code: ProbeSchedule));
        });
        clock.Now = MondayRun;

        var reports = await Runner(kernel, Declared(), new SignedInPrincipals(Monday10), clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken);

        var filing = Assert.Single(reports, r => r.Code == Code);
        Assert.Equal(ScheduleRunOutcome.Refused, filing.Outcome);
        AssertSignedInPersonRule(filing.Errors, "steps[0].command");
        Assert.Equal(ScheduleRunOutcome.Refused, Assert.Single(Runs(kernel)).Outcome);
        Assert.DoesNotContain(
            kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>(),
            a => a.Steps.Any(s => s.Command == FilingCommand) || a.FollowUps?.Any(s => s.Command == FilingCommand) == true);
        AssertNothingFiled(kernel);

        // Control: the probe's occurrence, under the same policy, waits for approval.
        Assert.Equal(ScheduleRunOutcome.AwaitingApproval, Assert.Single(reports, r => r.Code == ProbeSchedule).Outcome);
    }

    // --- The run context ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_runner_clears_the_sign_in_time_whatever_the_principal_check_returns()
    {
        // [SCENARIO] "ScheduleRunner clears SignedInAt in its run context": the probe's handler records whether the context
        // it ran in had a sign-in time; the principal check returns one.
        var clock = new ManualClock(Monday10);
        var kernel = new InMemoryKernel(Declared(), clock);
        Given(kernel, TestContexts.Default, NewSchedule([ProbeStep()]));
        clock.Now = MondayRun;

        var report = Assert.Single(await Runner(kernel, Declared(), new SignedInPrincipals(Monday10), clock).RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(new RunContextProbed("p", SignedIn: false), kernel.State<RunContextProbed>(DeclaredFilingModule.Probe("p")));

        // Control: the probe sees a sign-in time when there is one.
        Given(kernel, TestContexts.SignedIn(Monday10), new ProbeRunContext(Guid.NewGuid(), "direct"));
        Assert.Equal(new RunContextProbed("direct", SignedIn: true), kernel.State<RunContextProbed>(DeclaredFilingModule.Probe("direct")));
    }

    /// <summary>Allows every principal and builds a context that says the principal signed in at <paramref name="signedInAt"/>.</summary>
    private sealed class SignedInPrincipals(DateTimeOffset signedInAt) : ISchedulePrincipals
    {
        private readonly List<(Actor RunAs, string Command)> _asked = [];

        public IReadOnlyList<(Actor RunAs, string Command)> Asked
        {
            get
            {
                lock (_asked)
                {
                    return [.. _asked];
                }
            }
        }

        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
        {
            lock (_asked)
            {
                _asked.Add((runAs, contractName));
            }

            return Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf, SignedInAt: signedInAt)));
        }
    }
}

/// <summary>Records a filing (the newer module version: only a person signed in now may run it).</summary>
[ContractName("toyfile.record-filing")]
[RequiresSignedInPerson("toyfile.person-required", "file-by-person")]
public sealed record RecordToyFilingDeclared(Guid CommandId, string Key) : Command(CommandId);

/// <summary>The same contract in the older module version, before it was declared.</summary>
[ContractName("toyfile.record-filing")]
public sealed record RecordToyFilingUndeclared(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Records whether the context the command ran in had a sign-in time (a test probe; real handlers never look).</summary>
[ContractName("toyfile.probe")]
public sealed record ProbeRunContext(Guid CommandId, string Key) : Command(CommandId);

[ContractName("toyfile.filed")]
public sealed record ToyFiled(string Key) : Event;

[ContractName("toyfile.probed")]
public sealed record RunContextProbed(string Key, bool SignedIn) : Event;

/// <summary>The filing module, newer version: <c>toyfile.record-filing</c> is declared.</summary>
public sealed class DeclaredFilingModule : IModule
{
    public string Name => "toyfile";

    public static StreamId Filing(string key) => StreamId.For("toyfile.filing", key);

    public static StreamId Probe(string key) => StreamId.For("toyfile.probe", key);

    internal static IModuleBuilder Common(IModuleBuilder builder) => builder
        .Event<ToyFiled>()
        .Event<RunContextProbed>()
        .Projection<ToyFiled>("toyfile.filing", (_, e) => e as ToyFiled)
        .Projection<RunContextProbed>("toyfile.probe", (_, e) => e as RunContextProbed)
        .Handle<ProbeRunContext>((c, reads) => Decision.Emit(Probe(c.Key), new RunContextProbed(c.Key, reads.Context.SignedInAt is not null)));

    public void Register(IModuleBuilder builder) =>
        Common(builder).Handle<RecordToyFilingDeclared>((c, _) => Decision.Emit(Filing(c.Key), new ToyFiled(c.Key)));
}

/// <summary>The filing module, older version: <c>toyfile.record-filing</c> is not declared.</summary>
public sealed class UndeclaredFilingModule : IModule
{
    public string Name => "toyfile";

    public void Register(IModuleBuilder builder) =>
        DeclaredFilingModule.Common(builder).Handle<RecordToyFilingUndeclared>((c, _) => Decision.Emit(DeclaredFilingModule.Filing(c.Key), new ToyFiled(c.Key)));
}
