using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/provenance-shared-key.md decision 3 (#811, the test-author's gap 10): a schedule saved without its own
/// reason keeps the context's reason (<see cref="ReasonRules.WithScheduleReason"/>, review M3 of #368). A context reason
/// that has a sealed form (an in-process caller's; REST, MCP and uploads refuse one, PSK27) never becomes a schedule's
/// reason: the copy is checked like a reason the caller typed, so the step is refused as <c>provenance.invalid-reason</c>,
/// rule <c>plain-text</c>, at <c>reason</c>, in simulate and in execute, and nothing is saved.
/// </summary>
public sealed class ScheduleContextReasonTests
{
    private const string Correct = "nightly-correct";

    /// <summary>A valid <c>pd1:</c> value: PD6's first pinned vector (PersonalDataCipherTests).</summary>
    private const string SealedPd1 = "pd1:m:FEz6j3oOJgCWHB-e6MXi64q2QSjRXJiZFbSeB67N_sI";

    /// <summary>A valid <c>pd2:</c> value: vector (a) of the spec, PSK1.</summary>
    private const string SealedPd2 = PersonalDataSharedCipherTests.VectorA;

    private static readonly CommandContext NoReason = TestContexts.WithoutReason();

    private static CommandContext Because(string reason) => NoReason with { Provenance = new Provenance(reason) };

    private static ScheduledStep CorrectionStep() => new("sched-reason.correct", Json("""{"key":"k1"}"""));

    private static InMemoryKernel Start() =>
        new(ModuleCatalog.Build([new ToyModule(), new SchedulerModule(), new ScheduledCorrectionModule()]), new ManualClock(Monday10));

    private static void AssertRefusedAsSealed(ExecutionResult result)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(("provenance.invalid-reason", "reason", "plain-text"), (error.Code, error.Field, error.Rule));
    }

    [Theory]
    [InlineData(SealedPd1)]
    [InlineData(SealedPd2)]
    [InlineData(" " + SealedPd2 + " ")]
    public void A_sealed_context_reason_is_not_copied_into_a_new_schedule_in_simulate_or_execute(string sealedReason)
    {
        // [SCENARIO] Gap 10: schedule.create without its own reason, in a context whose reason has a sealed form.
        var kernel = Start();
        var create = NewSchedule([CorrectionStep()], code: Correct);
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(Because(sealedReason), CommandPlan.Of(create));
        var executed = kernel.Execute(Because(sealedReason), CommandPlan.Of(create));

        AssertRefusedAsSealed(simulated);
        AssertRefusedAsSealed(executed);
        Assert.Null(kernel.State<ScheduleState>(Schedules.Record(Company, Correct)));
        Assert.Equal(log, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == "schedule.create");
    }

    [Theory]
    [InlineData(SealedPd1)]
    [InlineData(SealedPd2)]
    public void A_sealed_context_reason_is_not_copied_into_an_updated_schedule_and_the_saved_reason_stays(string sealedReason)
    {
        // [SCENARIO] Gap 10: schedule.update without its own reason, in a context whose reason has a sealed form.
        var kernel = Start();
        Assert.True(kernel.Execute(Because("Monthly accrual correction"), CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct))).Committed);
        var update = new UpdateSchedule(Guid.NewGuid(), Correct, "Nightly correction", [CorrectionStep()], WeekdaysAt17Berlin);
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(Because(sealedReason), CommandPlan.Of(update));
        var executed = kernel.Execute(Because(sealedReason), CommandPlan.Of(update));

        AssertRefusedAsSealed(simulated);
        AssertRefusedAsSealed(executed);
        Assert.Equal("Monthly accrual correction", kernel.State<ScheduleState>(Schedules.Record(Company, Correct))?.Reason);
        Assert.Equal(log, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Audit, a => a.CommandName == "schedule.update");
    }

    [Fact]
    public void A_context_reason_that_only_starts_like_the_new_form_is_copied_as_written()
    {
        // [SCENARIO] Control (PSK27): "pd2: see the note" is plain text, so the schedule keeps it.
        var kernel = Start();

        var result = kernel.Execute(Because("pd2: see the note"), CommandPlan.Of(NewSchedule([CorrectionStep()], code: Correct)));

        Assert.True(result.Committed, string.Join("; ", result.Errors.Select(e => e.Code)));
        Assert.Equal("pd2: see the note", kernel.State<ScheduleState>(Schedules.Record(Company, Correct))?.Reason);
    }
}
