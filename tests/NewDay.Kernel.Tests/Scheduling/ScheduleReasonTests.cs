using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>A correction a schedule may run: marked <see cref="RequiresReasonAttribute"/>.</summary>
[ContractName("sched-reason.correct")]
[RequiresReason]
public sealed record ScheduledCorrection(Guid CommandId, string Key) : Command(CommandId);

[ContractName("sched-reason.corrected")]
public sealed record ScheduledCorrected(string Key) : Event;

/// <summary>A module with one marked command, for schedules whose steps need a reason.</summary>
public sealed class ScheduledCorrectionModule : IModule
{
    public string Name => "sched-reason";

    public void Register(IModuleBuilder builder) => builder
        .Event<ScheduledCorrected>()
        .Projection<ScheduledCorrected>("sched-reason.thing", (_, e) => e as ScheduledCorrected)
        .Handle<ScheduledCorrection>((c, _) => Decision.Emit(StreamId.For("sched-reason.thing", c.Key), new ScheduledCorrected(c.Key)));
}

/// <summary>
/// Spec docs/specs/provenance-and-activity-log.md PV95 (review of #368): saving a schedule whose steps include a command
/// marked [RequiresReason] needs a reason from a person (or a service), on create and on update; the schedule keeps it,
/// and each occurrence's audit reason is that reason followed by the occurrence, with the schedule source as before.
/// </summary>
public sealed class ScheduleReasonTests
{
    private const string Correct = "nightly-correct";

    private static readonly CommandContext NoReason = TestContexts.WithoutReason();

    private static CommandContext Because(string reason) => NoReason with { Provenance = new Provenance(reason) };

    private static ScheduledStep CorrectionStep() => new("sched-reason.correct", Json("""{"key":"k1"}"""));

    private static (InMemoryKernel Kernel, ManualClock Clock, ScheduleRunner Runner) Start()
    {
        var clock = new ManualClock(Monday10);
        var catalog = ModuleCatalog.Build([new ToyModule(), new SchedulerModule(), new ScheduledCorrectionModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        return (kernel, clock, new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowingPrincipals(), clock, null));
    }

    [Fact]
    public void PV95_saving_a_schedule_with_a_marked_step_needs_a_reason_on_create_and_on_update()
    {
        var (kernel, _, _) = Start();

        var refused = kernel.Execute(NoReason, CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct)));
        var created = kernel.Execute(Because("Monthly accrual correction"), CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct)));
        var update = kernel.Execute(NoReason, CommandPlan.Of(new UpdateSchedule(Guid.NewGuid(), Correct, "Nightly correction", [CorrectionStep()], WeekdaysAt17Berlin)));
        var unmarked = kernel.Execute(NoReason, CommandPlan.Of(NewSchedule([DepositStep()], code: "plain-deposit")));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((KernelErrorCodes.ReasonRequired, "provenance.reason", "requires-reason"), (error.Code, error.Field, error.Rule));
        Assert.True(created.Committed, string.Join("; ", created.Errors.Select(e => e.Code)));
        Assert.False(update.Committed);
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(update.Errors).Code);
        Assert.True(unmarked.Committed, string.Join("; ", unmarked.Errors.Select(e => e.Code)));
    }

    [Fact]
    public async Task PV95_each_occurrence_is_audited_with_the_saved_reason_and_the_occurrence()
    {
        var (kernel, clock, runner) = Start();
        Assert.True(kernel.Execute(Because("Monthly accrual correction"), CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct))).Committed);

        clock.Now = Nov(9, 16, 0, 30);
        var report = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "sched-reason.correct");
        Assert.NotNull(audit.Provenance.Reason);
        Assert.StartsWith("Monthly accrual correction", audit.Provenance.Reason, StringComparison.Ordinal);
        Assert.Contains("2026-11-09T16:00Z", audit.Provenance.Reason, StringComparison.Ordinal);
        Assert.Contains(audit.Provenance.Sources, s => s.Kind == Schedules.SourceKind && s.Id == Correct + "@2026-11-09T16:00Z");
    }

    [Fact]
    public async Task PV107_the_schedulers_sources_are_claimed_not_vouched()
    {
        // [SCENARIO] PV107 (#368 re-review M-B): a schedule's steps come from whoever saved it, so the scheduler never vouches.
        var (kernel, clock, runner) = Start();
        Assert.True(kernel.Execute(Because("Monthly accrual correction"), CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct))).Committed);

        clock.Now = Nov(9, 16, 0, 30);
        await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken);

        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "sched-reason.correct");
        Assert.False(audit.Provenance.Vouched);
    }

    [Theory]
    [InlineData("long", "max-length")]
    [InlineData("Paid ‮ twice", "plain-text")]
    [InlineData("Paidtwice", "plain-text")]
    public void PV105_a_schedules_reason_follows_the_envelope_rules(string reason, string rule)
    {
        // [SCENARIO] PV105 (minor 2; test author's choice of code): the member is checked like provenance.reason.
        var (kernel, _, _) = Start();
        var text = reason == "long" ? new string('x', 1001) : reason;

        var result = kernel.Execute(NoReason, CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct) with { Reason = text }));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("provenance.invalid-reason", "reason", rule), (error.Code, error.Field, error.Rule));
    }

    [Theory]
    [InlineData("!!! ???")]
    [InlineData("​⁠")]
    public void PV105_a_schedule_reason_without_a_letter_or_digit_is_no_reason(string reason)
    {
        // [SCENARIO] PV105: a marked step then has no reason at all.
        var (kernel, _, _) = Start();

        var result = kernel.Execute(NoReason, CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct) with { Reason = reason }));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReasonRequired, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task PV106_a_schedule_saved_through_an_approved_plan_keeps_the_approvals_reason_and_its_marked_steps_run()
    {
        // [SCENARIO] PV106 (minor 3): an agent's schedule waits for a person; once approved it keeps the agent's reason,
        // and its correction runs at the occurrence.
        var (kernel, clock, runner) = Start();
        var ann = TestContexts.Default with { Actor = new Actor("ann", ActorKind.Person), SignedInAt = clock.Now };
        var ben = TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = clock.Now };
        var bot = TestContexts.WithoutReason() with { Actor = new Actor("agent-1", ActorKind.Agent), OnBehalfOf = ann.Actor, Provenance = new Provenance("Monthly correction run") };
        Assert.True(kernel.Execute(ann, CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("schedules", ActorKind.Agent, "schedule.create", AutonomyLevel.ApprovalRequired)]))).Committed);

        var proposed = kernel.Execute(bot, CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct)));
        Assert.Equal(AutonomyLevel.ApprovalRequired, proposed.Policy?.Level);
        var approved = kernel.Execute(ben, CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), proposed.Policy!.ApprovalId!.Value)));

        Assert.True(approved.Committed, string.Join("; ", approved.Errors.Select(e => e.Code)));
        Assert.Equal("Monthly correction run", kernel.State<ScheduleState>(Schedules.Record(Company, Correct))?.Reason);

        clock.Now = Nov(9, 16, 0, 30);
        var report = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));
        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "sched-reason.correct");
        Assert.StartsWith("Monthly correction run", audit.Provenance.Reason ?? "", StringComparison.Ordinal);
    }

    /// <summary>A valid <c>pd1:</c> value: PD6's first pinned vector (PersonalDataCipherTests).</summary>
    private const string SealedPd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value: vector (a) of spec docs/specs/provenance-shared-key.md, PSK1.</summary>
    private const string SealedPd2 = PersonalDataSharedCipherTests.VectorA;

    [Theory]
    [InlineData(SealedPd1)]
    [InlineData(SealedPd2)]
    [InlineData(" " + SealedPd2 + " ")]
    public void PSK27_a_schedule_reason_that_has_a_sealed_form_is_refused_in_simulate_and_execute_and_nothing_is_saved(string reason)
    {
        // [SCENARIO] PSK27 (spec provenance-shared-key, decision 3): schedule.create's own reason follows the rules of
        // provenance.reason (PV105), and a sealed form is not plain text; at the member's field, before anything is saved.
        var (kernel, _, _) = Start();
        var create = NewSchedule([CorrectionStep()], code: Correct) with { Reason = reason };
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(NoReason, CommandPlan.Of(create));
        var executed = kernel.Execute(NoReason, CommandPlan.Of(create));

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            var error = Assert.Single(result.Errors);
            Assert.Equal(("provenance.invalid-reason", "reason", "plain-text"), (error.Code, error.Field, error.Rule));
        }

        Assert.Null(kernel.State<ScheduleState>(Schedules.Record(Company, Correct)));
        Assert.Equal(log, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == "schedule.create");
    }

    [Fact]
    public void PSK27_a_schedule_reason_that_only_starts_like_the_new_form_is_saved_as_written()
    {
        // [SCENARIO] PSK27: "pd2: see the note" is plain text and is kept.
        var (kernel, _, _) = Start();

        var result = kernel.Execute(NoReason, CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct) with { Reason = "pd2: see the note" }));

        Assert.True(result.Committed, string.Join("; ", result.Errors.Select(e => e.Code)));
        Assert.Equal("pd2: see the note", kernel.State<ScheduleState>(Schedules.Record(Company, Correct))?.Reason);
    }
}
