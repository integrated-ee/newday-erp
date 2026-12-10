using System.Reflection;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// docs/specs/planning.md P3, "Changes to other specs", Kernel scheduler (MRP79b): an input may answer
/// <see cref="ScheduledInputResult.Nothing"/> with a typed reason. The occurrence is then recorded as
/// <see cref="ScheduleRunOutcome.Skipped"/> with the reason in its errors, no step of it runs (a plan is all or nothing),
/// the record commits alone, and the next occurrence runs normally. A null command with no errors and no skip is still
/// refused <c>schedule.invalid-arguments</c>. <c>Skipped</c> is an option of every outcome column (en <i>Skipped</i>, et
/// <i>Vahele jäetud</i>).
/// </summary>
public sealed class ScheduleSkippedTests
{
    private static readonly TypedError NothingToDo = new("toy.nothing-to-do", "There was nothing to deposit.", "accountNo");

    /// <summary>Skips the occurrences whose local date is in <see cref="SkipOn"/>; otherwise passes the command on.</summary>
    private sealed class SkippingInput(params DateOnly[] skipOn) : IScheduledInput
    {
        public HashSet<DateOnly> SkipOn { get; } = [.. skipOn];

        /// <summary>Only this step (0-based) skips; null: every step.</summary>
        public int? OnlyStep { get; init; }

        public List<DateOnly> Asked { get; } = [];

        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            Asked.Add(request.OccurrenceDate);
            return Task.FromResult(SkipOn.Contains(request.OccurrenceDate) && (OnlyStep is null || OnlyStep == request.Step)
                ? ScheduledInputResult.Nothing(NothingToDo)
                : new ScheduledInputResult(request.Command, []));
        }
    }

    /// <summary>Answers no command, no errors and no skip.</summary>
    private sealed class EmptyInput : IScheduledInput
    {
        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScheduledInputResult(null, []));
    }

    private static readonly DateOnly Monday9 = new(2026, 11, 9);

    [Fact]
    public void Nothing_is_no_command_no_errors_and_the_reason_as_skip()
    {
        // [SCENARIO] MRP79b: ScheduledInputResult.Nothing(reason) = new(null, [], Skip: reason).
        var result = ScheduledInputResult.Nothing(NothingToDo);

        Assert.Null(result.Command);
        Assert.Empty(result.Errors);
        Assert.Same(NothingToDo, result.Skip);
        Assert.Null(result.Preceding);
    }

    [Fact]
    public void MRP79b_an_input_that_skips_records_the_occurrence_as_Skipped_with_the_reason_and_runs_nothing()
    {
        // [SCENARIO] MRP79b (kernel part): the run is Skipped, not Refused; the reason is in the run's errors; no deposit.
        var input = new SkippingInput(Monday9);
        var kit = new SchedulingKit(inputs: [input]).WithStandardSchedule();
        var logBefore = kit.Kernel.Log.Count;

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Skipped, report.Outcome);
        var reason = Assert.Single(report.Errors);
        Assert.Equal(("toy.nothing-to-do", "accountNo"), (reason.Code, reason.Field));
        Assert.Equal(0m, kit.Balance());

        var run = Assert.Single(kit.Runs());
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Skipped), (run.Occurrence, run.Outcome));
        Assert.Null(run.PlanId);
        Assert.Equal(["toy.nothing-to-do"], run.Errors.Select(e => e.Code));
        Assert.NotEqual(ScheduleErrorCodes.InvalidArguments, run.Errors[0].Code);

        // The record commits alone: the only new event is the run record.
        var added = kit.Kernel.Log.Skip(logBefore).Select(e => e.Event).ToArray();
        Assert.Equal([typeof(ScheduleRunRecorded)], added.Select(e => e.GetType()).Distinct());
    }

    [Fact]
    public void MRP79b_a_skipped_step_skips_the_whole_plan_even_when_another_step_would_run()
    {
        // [SCENARIO] MRP79b: "no step of the occurrence runs (a plan is all or nothing)". A second, plain step (A2) is
        // not run either, although its input passes it on.
        var input = new SkippingInput(Monday9) { OnlyStep = 1 };
        var kit = new SchedulingKit(inputs: [input]);
        kit.Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"), new OpenAccount(Guid.NewGuid(), "A2", "Account A2"));
        kit.Given(NewSchedule([DepositStep("A2", "5"), DepositStep("A1", "10")]));

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Skipped, report.Outcome);
        Assert.Equal((0m, 0m), (kit.Balance("A1"), kit.Balance("A2")));
    }

    [Fact]
    public void MRP79b_the_next_occurrence_after_a_skip_runs_normally()
    {
        // [SCENARIO] MRP79b: "The run of 10 Dec runs normally" (here: Tuesday 10 Nov after Monday 9 Nov).
        var input = new SkippingInput(Monday9);
        var kit = new SchedulingKit(inputs: [input]).WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));

        var report = Assert.Single(kit.TickAt(Nov(10, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(10m, kit.Balance());
        Assert.Equal([ScheduleRunOutcome.Skipped, ScheduleRunOutcome.Succeeded], kit.Runs().Select(r => r.Outcome));
        Assert.Equal([Monday9, new DateOnly(2026, 11, 10)], input.Asked);
    }

    [Fact]
    public void MRP79b_a_null_command_without_errors_and_without_skip_is_still_refused_invalid_arguments()
    {
        // [SCENARIO] MRP79b: "An input that returns no command, no errors and no reason is still refused
        // schedule.invalid-arguments, as today."
        var kit = new SchedulingKit(inputs: [new EmptyInput()]).WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == ScheduleErrorCodes.InvalidArguments);
        Assert.Equal(ScheduleRunOutcome.Refused, Assert.Single(kit.Runs()).Outcome);
    }

    [Fact]
    public async Task MRP79b_the_schedule_list_and_record_show_lastOutcome_skipped()
    {
        // [SCENARIO] MRP79b: "the schedule's lastOutcome is Skipped … not Refused".
        var kit = new SchedulingKit(inputs: [new SkippingInput(Monday9)]).WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));
        var scope = new ReadScope(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer());

        var list = Assert.Single(kit.Catalog.Queries, q => q.Name == ScheduleReadNames.List);
        var page = await list.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 10), TestContext.Current.CancellationToken);
        Assert.Equal("skipped", Assert.Single(page.Rows.Cast<ScheduleListRow>()).LastOutcome);

        var record = Assert.Single(kit.Catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);
        var snapshot = await record.Read(scope, Code, TestContext.Current.CancellationToken);
        Assert.Equal("skipped", Assert.IsType<ScheduleView>(snapshot!.Values).LastOutcome);
    }

    public static TheoryData<Type, string> OutcomeColumns() => new()
    {
        { typeof(ScheduleListRow), "LastOutcome" },
        { typeof(ScheduleView), "LastOutcome" },
        { typeof(ScheduleRunRow), "Outcome" },
    };

    [Theory]
    [MemberData(nameof(OutcomeColumns))]
    public void MRP79b_every_outcome_column_offers_skipped_in_en_and_et(Type row, string member)
    {
        // [SCENARIO] MRP79b: lastOutcome gains the option, en "Skipped", et "Vahele jäetud".
        var parameter = row.GetConstructors().Single().GetParameters().Single(p => p.Name == member);
        var options = parameter.GetCustomAttributes<OptionAttribute>().Where(o => o.Value == "skipped").ToDictionary(o => o.Language, o => o.Text, StringComparer.Ordinal);

        Assert.Equal("Skipped", options.GetValueOrDefault("en"));
        Assert.Equal("Vahele jäetud", options.GetValueOrDefault("et"));
    }
}
