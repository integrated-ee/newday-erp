using System.Security.Claims;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec <c>docs/specs/slice-4/internal-commands.md</c> IC26 and IC27 (review of #280): a schedule never runs an internal
/// command. <c>schedule.create</c> and <c>schedule.update</c> refuse a step whose command is <c>[InternalCommand]</c>, and
/// the runner refuses it at run time too (a schedule saved while the command was public). The test command has a scope
/// (<see cref="WorkerScopes"/>) and the saver holds it, so the refusal is due to the command being internal, not to a
/// missing scope.
/// </summary>
public sealed class InternalCommandScheduleTests
{
    private const string WorkerCommand = "toyworker.record-reading";

    private const string WorkerScope = "toy.worker";

    private static readonly StreamId Reading = StreamId.For("toyworker.reading", "r");

    private static readonly CommandContext Saver = TestContexts.Default with { Scopes = [WorkerScope, "toy.accounting"] };

    private static ScheduledStep WorkerStep() => new(WorkerCommand, Json("""{"value":5}"""));

    // --- IC26 saving -----------------------------------------------------------------------------------------------------

    [Fact]
    public void IC26_creating_a_schedule_with_an_internal_step_is_refused_as_not_schedulable()
    {
        var result = Scenario.For(new ToyModule(), new InternalWorkerModule(), new SchedulerModule())
            .As(Saver)
            .GivenExecuted(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .When(NewSchedule([DepositStep(), WorkerStep()]))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[1].command");

        AssertInternalRule(result.Executed.Errors, "steps[1].command");
        AssertInternalRule(result.Simulated.Errors, "steps[1].command");
        Assert.Null(result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code)));
    }

    [Fact]
    public void IC26_updating_a_schedule_to_an_internal_step_is_refused_as_not_schedulable()
    {
        var result = Scenario.For(new ToyModule(), new InternalWorkerModule(), new SchedulerModule())
            .As(Saver)
            .GivenExecuted(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"), NewSchedule())
            .When(new UpdateSchedule(Guid.NewGuid(), Code, "Nightly reading", [WorkerStep()], WeekdaysAt17Berlin))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command");

        AssertInternalRule(result.Executed.Errors, "steps[0].command");
        AssertInternalRule(result.Simulated.Errors, "steps[0].command");
        Assert.Equal("toy.deposit", Assert.Single(result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Steps).Command);
    }

    [Fact]
    public void IC26_the_same_command_while_public_can_be_scheduled()
    {
        // Control: the refusal above is about the attribute, not about the command, its arguments or its scope.
        var result = Scenario.For(new ToyModule(), new PublicWorkerModule(), new SchedulerModule())
            .As(Saver)
            .When(NewSchedule([WorkerStep()]));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
    }

    // --- IC27 running ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task IC27_the_runner_refuses_a_stored_step_whose_command_is_internal_now()
    {
        // The schedule was saved while toyworker.record-reading was public (the kernel's catalog); the runner runs with
        // the newer module version, in which the same contract is internal.
        var clock = new ManualClock(Monday10);
        var kernel = new InMemoryKernel(ModuleCatalog.Build([new ToyModule(), new PublicWorkerModule(), new SchedulerModule()]), clock);
        var saved = kernel.Execute(Saver, CommandPlan.Of(NewSchedule([WorkerStep()])));
        Assert.True(saved.Succeeded, "Test setup: the schedule must be saved while the command is public; got " + KernelJson.Canonical(saved.Errors));
        var runner = new ScheduleRunner(
            kernel,
            ModuleCatalog.Build([new ToyModule(), new InternalWorkerModule(), new SchedulerModule()]),
            kernel,
            kernel,
            new AllowingPrincipals(),
            clock,
            inputs: null,
            access: new WorkerScopes());

        clock.Now = Nov(9, 16, 0, 30);
        var report = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        AssertInternalRule(report.Errors, "steps[0].command");
        var run = Assert.Single(kernel.Log.Where(e => e.Stream == Schedules.Runs(Company, Code)).Select(e => e.Event).OfType<ScheduleRunRecorded>());
        Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
        AssertInternalRule(run.Errors, "steps[0].command");
        Assert.DoesNotContain(kernel.Log, e => e.Stream == Reading);
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == WorkerCommand);
    }

    private static void AssertInternalRule(IReadOnlyList<TypedError> errors, string field)
    {
        var error = Assert.Single(errors, e => e.Code == ScheduleErrorCodes.CommandNotSchedulable);
        Assert.Equal((field, "internal-command"), (error.Field, error.Rule));
    }

    private static void AssertInternalRule(IReadOnlyList<ScheduleRunError> errors, string field)
    {
        var error = Assert.Single(errors, e => e.Code == ScheduleErrorCodes.CommandNotSchedulable);
        Assert.Equal((field, "internal-command"), (error.Field, error.Rule));
    }

    /// <summary>The scope catalog of these tests: the worker command needs <c>toy.worker</c>, the toy commands <c>toy.accounting</c>.</summary>
    private sealed class WorkerScopes : ICommandAccess
    {
        public string? RequiredScope(string contractName) =>
            contractName.StartsWith("toyworker.", StringComparison.Ordinal) ? WorkerScope
            : contractName.StartsWith("toy.", StringComparison.Ordinal) ? "toy.accounting"
            : null;

        public bool IsVisible(ClaimsPrincipal caller, string contractName) => true;

        public Task<AccessDecision> AuthorizeAsync(ClaimsPrincipal caller, string contractName, CompanyId? company, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException("The runner authorizes through ISchedulePrincipals.");
    }
}

/// <summary>Records a reading (a worker's command in its public version).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Value">The reading.</param>
[ContractName("toyworker.record-reading")]
public sealed record RecordReadingPublic(Guid CommandId, decimal Value) : Command(CommandId);

/// <summary>The same contract in a newer module version, where only the platform runs it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Value">The reading.</param>
[InternalCommand]
[ContractName("toyworker.record-reading")]
public sealed record RecordReadingInternal(Guid CommandId, decimal Value) : Command(CommandId);

/// <summary>A reading was recorded.</summary>
/// <param name="Value">The reading.</param>
[ContractName("toyworker.reading-recorded")]
public sealed record ReadingRecorded(decimal Value) : Event;

/// <summary>The last reading.</summary>
/// <param name="Value">The reading.</param>
public sealed record ToyReading(decimal Value);

/// <summary>The worker module with the public command.</summary>
public sealed class PublicWorkerModule : IModule
{
    public string Name => "toyworker";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<ReadingRecorded>()
            .Projection<ToyReading>("toyworker.reading", (state, e) => e is ReadingRecorded r ? new ToyReading(r.Value) : state)
            .Handle<RecordReadingPublic>((c, _) => Decision.Emit(StreamId.For("toyworker.reading", "r"), new ReadingRecorded(c.Value)));
}

/// <summary>The worker module with the internal command.</summary>
public sealed class InternalWorkerModule : IModule
{
    public string Name => "toyworker";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<ReadingRecorded>()
            .Projection<ToyReading>("toyworker.reading", (state, e) => e is ReadingRecorded r ? new ToyReading(r.Value) : state)
            .Handle<RecordReadingInternal>((c, _) => Decision.Emit(StreamId.For("toyworker.reading", "r"), new ReadingRecorded(c.Value)));
}
