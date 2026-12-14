using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>An input for <c>toy.deposit</c> whose answer the test chooses per occurrence; by default it passes the command on.</summary>
public sealed class ScriptedDepositInput : IScheduledInput
{
    /// <summary>The answer for the next occurrence; null passes the command on.</summary>
    public Func<ScheduledInputRequest, ScheduledInputResult>? Next { get; set; }

    /// <summary>Refuses every occurrence with these errors.</summary>
    /// <param name="errors">The errors.</param>
    public ScriptedDepositInput Refuse(params TypedError[] errors)
    {
        Next = _ => new ScheduledInputResult(null, errors);
        return this;
    }

    /// <summary>Skips every occurrence with this reason.</summary>
    /// <param name="reason">The reason.</param>
    public ScriptedDepositInput Skip(TypedError reason)
    {
        Next = _ => ScheduledInputResult.Nothing(reason);
        return this;
    }

    /// <summary>Passes every occurrence's command on (it succeeds when the account exists).</summary>
    public ScriptedDepositInput Pass()
    {
        Next = null;
        return this;
    }

    /// <inheritdoc />
    public string Command => "toy.deposit";

    /// <inheritdoc />
    public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default) =>
        Task.FromResult(Next?.Invoke(request) ?? new ScheduledInputResult(request.Command, []));
}

/// <summary>
/// Spec currencies §8.3 X75–X77 and the kernel side of §8.4 (#741, #740) on the in-memory kernel with the toy module:
/// what a refused, skipped, rejected, succeeded or missed occurrence stores (codes only, the schedule version stamp), the
/// record-run guard (X76), the run state's <c>RefusedSince</c> and <c>LastScheduleVersion</c> fold (decision 6), the list
/// index <c>schedule.open-refusals</c> (decision 8), the record and run list's stored errors and texts (decision 3, X63
/// amended), an old record read as it is (decision 2), and simulate equals commit (X92).
/// </summary>
public sealed class ScheduleRefusalStoreTests
{
    private const string Person = "Mari Maasikas";

    /// <summary>X75's refusal as the input gives it: a message that quotes the remote answer and names a person, a suggestion with a reason.</summary>
    private static readonly TypedError Unavailable = new(
        "toy.feed-unavailable",
        $"The feed answered 503 Service Unavailable for {Person}.",
        "steps[0].arguments.source",
        "source-available",
        new SuggestedCommand("toy.open-account", $"Open the account of {Person}."));

    /// <summary>A refusal without a field.</summary>
    private static readonly TypedError NoField = new("toy.no-field", $"Nothing about {Person}.");

    /// <summary>MRP79b's reason, with a message.</summary>
    private static readonly TypedError NothingToSave = new("toy.nothing-to-save", $"Nothing to save for {Person}.", "scope");

    private static readonly CommandContext System = new(Tenant, Company, ScheduleRunner.SystemActor);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The standard schedule (version 1) saved on Tue 10 Nov 10:00Z, with a scripted input; A1 open.</summary>
    private static (SchedulingKit Kit, ScriptedDepositInput Input) Standard()
    {
        var input = new ScriptedDepositInput();
        var kit = new SchedulingKit(inputs: [input], start: Nov(10, 10)).WithStandardSchedule();
        return (kit, input);
    }

    private static ScheduleRunState? RunState(SchedulingKit kit, string code = Code) => kit.Kernel.State<ScheduleRunState>(Schedules.Runs(Company, code));

    private static ReadScope Scope(SchedulingKit kit) => new(Tenant, Company, kit.Kernel, kit.Kernel, kit.Kernel.Explainer());

    private static async Task<ScheduleRunRow[]> RunRowsAsync(SchedulingKit kit, string code = Code)
    {
        var query = Assert.Single(kit.Catalog.Queries, q => q.Name == ScheduleReadNames.RunList);
        var page = await query.Read(Scope(kit), new QueryRequest(new Dictionary<string, string> { ["schedule"] = code }, null, 100), Ct);
        return [.. page.Rows.Cast<ScheduleRunRow>()];
    }

    private static async Task<ScheduleView> ViewAsync(SchedulingKit kit, string code = Code)
    {
        var record = Assert.Single(kit.Catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);
        var snapshot = await record.Read(Scope(kit), code, Ct);
        return Assert.IsType<ScheduleView>(snapshot?.Values);
    }

    private static async Task<StreamId[]> OpenRefusalsAsync(InMemoryKernel kernel)
    {
        var rows = await kernel.ListIndexAsync(Tenant, new ListIndexRead(ScheduleReadNames.OpenRefusals, ListKeys.Company(Company), 100), Ct);
        return [.. rows.Select(r => r.Row.Stream)];
    }

    private static AuditRecord RecordRunAudit(SchedulingKit kit, DateTimeOffset occurrence) =>
        Assert.Single(kit.Kernel.Audit, a => a.Command is RecordScheduleRun r && r.Occurrence == occurrence && r.Code == Code);

    /// <summary>Everything the kernel holds that a write would change: every stream, the log and the audit trail.</summary>
    private static string KernelText(InMemoryKernel kernel) =>
        KernelJson.Canonical(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray())
        + "|" + kernel.Log.Count + "|" + kernel.Audit.Count;

    private static ExecutionResult Save(SchedulingKit kit, Command command) => kit.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

    private static UpdateSchedule Update(string name = "Nightly deposit, changed") =>
        new(Guid.NewGuid(), Code, name, [DepositStep()], WeekdaysAt17Berlin);

    // ==== X75: a refused occurrence stores codes only ========================================================================

    [Fact]
    public void X75_a_refused_occurrence_stores_its_errors_as_codes_with_the_schedule_version_and_as_scheduler()
    {
        // [SCENARIO] X75: the input refuses Tue 10 Nov 16:00Z (17:00 Berlin); tick at 16:00:30.
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));

        var run = Assert.Single(kit.Runs());
        Assert.Equal((ScheduleRunOutcome.Refused, Nov(10, 16)), (run.Outcome, run.Occurrence));
        Assert.Equal([ScheduleRunError.Of(Unavailable)], run.Errors);
        Assert.All(run.Errors, e => Assert.Equal((null, null), (e.Message, e.Suggestion)));
        Assert.Equal(1L, run.ScheduleVersion);

        var audit = RecordRunAudit(kit, Nov(10, 16));
        Assert.Equal(ScheduleRunner.SystemActor, audit.Actor);
        var command = Assert.IsType<RecordScheduleRun>(audit.Command);
        Assert.Equal([ScheduleRunError.Of(Unavailable)], command.Errors);
    }

    [Fact]
    public void X75_neither_the_event_nor_the_audit_record_holds_the_message_or_the_suggestions_reason()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));

        var stored = new[]
        {
            KernelJson.Serialize(Assert.Single(kit.Kernel.Log, e => e.Event is ScheduleRunRecorded).Event),
            KernelJson.Serialize(RecordRunAudit(kit, Nov(10, 16)).Command),
            KernelJson.Serialize(RunState(kit)),
        };
        foreach (var json in stored)
        {
            Assert.DoesNotContain(Person, json, StringComparison.Ordinal);
            Assert.DoesNotContain("503", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"message\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"suggestion\"", json, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task X75_the_run_row_shows_the_codes_as_text_and_the_stored_errors()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));

        var row = Assert.Single(await RunRowsAsync(kit));
        Assert.Equal("refused", row.Outcome);
        Assert.Equal("toy.feed-unavailable (steps[0].arguments.source)", row.Errors);
        Assert.Equal([StoredError.Of(Unavailable)], row.StoredErrors);
        Assert.DoesNotContain(Person, KernelJson.Serialize(row), StringComparison.Ordinal);
    }

    [Fact]
    public async Task X63_amended_the_record_gives_last_stored_errors_and_the_text_of_codes_and_fields_joined()
    {
        // [SCENARIO] X63 amended, decision 3: lastErrors reads "{code} ({field})", "{code}" alone without a field, joined "; ".
        var (kit, input) = Standard();
        input.Refuse(Unavailable, NoField);

        kit.TickAt(Nov(10, 16, 0, 30));

        var view = await ViewAsync(kit);
        Assert.Equal("toy.feed-unavailable (steps[0].arguments.source); toy.no-field", view.LastErrors);
        Assert.Equal([StoredError.Of(Unavailable), StoredError.Of(NoField)], view.LastStoredErrors);
        var row = Assert.Single(await RunRowsAsync(kit));
        Assert.Equal(view.LastErrors, row.Errors);
        Assert.Equal(view.LastStoredErrors, row.StoredErrors);
    }

    [Fact]
    public async Task A_succeeded_occurrence_has_no_errors_and_no_stored_errors()
    {
        var (kit, _) = Standard();

        kit.TickAt(Nov(10, 16, 0, 30));

        var view = await ViewAsync(kit);
        Assert.Equal("succeeded", view.LastOutcome);
        Assert.Null(view.LastErrors);
        Assert.True(view.LastStoredErrors is null or { Count: 0 }, "A succeeded run has no stored errors.");
        var row = Assert.Single(await RunRowsAsync(kit));
        Assert.True(row.StoredErrors is null or { Count: 0 }, "A succeeded run row has no stored errors.");
    }

    // ==== X76: the guard ==========================================================================================================

    public static TheoryData<ScheduleRunOutcome> GuardedOutcomes() => [ScheduleRunOutcome.Refused, ScheduleRunOutcome.Skipped];

    [Theory]
    [MemberData(nameof(GuardedOutcomes))]
    public void X76_a_record_whose_error_has_a_message_is_refused_and_nothing_is_written(ScheduleRunOutcome outcome)
    {
        var (kit, _) = Standard();
        var before = KernelText(kit.Kernel);
        var withMessage = ScheduleRunError.Of(Unavailable) with { Message = Unavailable.Message };

        var result = kit.Kernel.Execute(System, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(11, 16), outcome, null, [withMessage])));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ScheduleErrorCodes.ErrorNotStoredAsCode, "errors[0]", "errors-stored-as-codes"), (error.Code, error.Field, error.Rule));
        Assert.Equal(before, KernelText(kit.Kernel));
    }

    [Fact]
    public void X76_a_record_whose_error_has_only_a_suggestion_is_refused_too()
    {
        var (kit, _) = Standard();
        var withSuggestion = ScheduleRunError.Of(NoField) with { Suggestion = new SuggestedCommand("toy.open-account", "Why.") };

        var result = kit.Kernel.Execute(System, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(11, 16), ScheduleRunOutcome.Refused, null, [withSuggestion])));

        var error = Assert.Single(result.Errors);
        Assert.Equal((ScheduleErrorCodes.ErrorNotStoredAsCode, "errors[0]", "errors-stored-as-codes"), (error.Code, error.Field, error.Rule));
        Assert.Empty(kit.Runs());
    }

    [Fact]
    public void X76_the_field_names_the_index_of_the_error_that_carries_a_message()
    {
        var (kit, _) = Standard();
        var errors = new[] { ScheduleRunError.Of(NoField), ScheduleRunError.Of(Unavailable) with { Message = "A message." } };

        var result = kit.Kernel.Execute(System, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(11, 16), ScheduleRunOutcome.Refused, null, errors)));

        Assert.Contains(result.Errors, e => e.Code == ScheduleErrorCodes.ErrorNotStoredAsCode && e.Field == "errors[1]");
        Assert.DoesNotContain(result.Errors, e => e.Field == "errors[0]");
        Assert.Empty(kit.Runs());
    }

    [Fact]
    public void X76_the_same_record_with_errors_stored_as_codes_is_accepted()
    {
        var (kit, _) = Standard();

        var result = kit.Kernel.Execute(System, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(11, 16), ScheduleRunOutcome.Refused, null, [ScheduleRunError.Of(Unavailable)])));

        Assert.True(result.Committed, KernelJson.Canonical(result));
        Assert.Equal([ScheduleRunError.Of(Unavailable)], Assert.Single(kit.Runs()).Errors);
    }

    // ==== X77: skipped, rejected, succeeded, missed ===================================================================================

    [Fact]
    public void X77_a_skipped_occurrence_stores_its_reason_as_a_code_with_the_schedule_version()
    {
        var (kit, input) = Standard();
        input.Skip(NothingToSave);

        kit.TickAt(Nov(10, 16, 0, 30));

        var run = Assert.Single(kit.Runs());
        Assert.Equal(ScheduleRunOutcome.Skipped, run.Outcome);
        Assert.Equal([ScheduleRunError.Of(NothingToSave)], run.Errors);
        Assert.Null(Assert.Single(run.Errors).Message);
        Assert.Equal(1L, run.ScheduleVersion);
        Assert.DoesNotContain(Person, KernelJson.Serialize(run), StringComparison.Ordinal);
    }

    [Fact]
    public void X77_a_rejected_approval_is_recorded_refused_with_approval_rejected_and_its_reason_arg_only()
    {
        // [SCENARIO] X77 with policy-engine decision 14 (PE70): rejected `suspicious`.
        var kit = AgentScheduleUnderApproval(out var approvalOf);
        kit.TickAt(Nov(9, 16));
        var rejected = kit.Kernel.Execute(TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = kit.Clock.Now }, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), approvalOf(Nov(9, 16)), RejectionReason.Suspicious)));
        Assert.True(rejected.Committed, KernelJson.Canonical(rejected));

        kit.TickAt(Nov(9, 16, 5));

        var runs = kit.Runs();
        Assert.Equal([ScheduleRunOutcome.AwaitingApproval, ScheduleRunOutcome.Refused], runs.Select(r => r.Outcome));
        var error = Assert.Single(runs[1].Errors);
        Assert.Equal(
            new ScheduleRunError(ApprovalErrorCodes.Rejected, error.Field, error.Rule, new Dictionary<string, string> { ["reason"] = "suspicious" }, error.SuggestedCommand),
            error);
        Assert.Equal((null, null), (error.Message, error.Suggestion));
        Assert.All(runs, r => Assert.Equal(1L, r.ScheduleVersion));
    }

    [Fact]
    public void X77_succeeded_and_missed_records_have_no_errors_and_carry_the_schedule_version()
    {
        var (kit, _) = Standard();

        kit.TickAt(Nov(12, 16, 0, 30)); // Tue and Wed one Missed record, Thu succeeded

        var runs = kit.Runs();
        Assert.Equal([ScheduleRunOutcome.Missed, ScheduleRunOutcome.Succeeded], runs.Select(r => r.Outcome));
        Assert.All(runs, r => Assert.Empty(r.Errors));
        Assert.All(runs, r => Assert.Equal(1L, r.ScheduleVersion));
    }

    [Fact]
    public void X77_the_stamp_is_the_version_the_record_read_after_an_update()
    {
        var (kit, input) = Standard();
        Assert.True(Save(kit, Update()).Committed);
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));

        Assert.Equal(2L, Assert.Single(kit.Runs()).ScheduleVersion);
        Assert.Equal(2L, RunState(kit)?.LastScheduleVersion);
    }

    // ==== Decision 6: the RefusedSince fold; decision 8: the list index =====================================================

    [Fact]
    public async Task A_refusal_starts_a_streak_at_its_occurrence_and_lists_the_run_state_in_the_index()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));

        var state = RunState(kit);
        Assert.Equal((Nov(10, 16), 1L), (state?.RefusedSince, state?.LastScheduleVersion));
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task X82a_a_second_refusal_at_the_same_version_keeps_the_streaks_first_occurrence()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(10, 16, 0, 30));
        kit.TickAt(Nov(11, 16, 0, 30));

        Assert.Equal(Nov(10, 16), RunState(kit)?.RefusedSince);
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task X82b_a_succeeded_occurrence_ends_the_streak_and_leaves_the_index()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        input.Pass();
        kit.TickAt(Nov(11, 16, 0, 30));

        Assert.Null(RunState(kit)?.RefusedSince);
        Assert.Empty(await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task X83b_a_skipped_occurrence_ends_the_streak_and_leaves_the_index()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        input.Skip(NothingToSave);
        kit.TickAt(Nov(11, 16, 0, 30));

        Assert.Null(RunState(kit)?.RefusedSince);
        Assert.Empty(await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task X83e_missed_then_refused_in_one_tick_starts_the_streak_at_the_refused_occurrence()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);

        kit.TickAt(Nov(11, 16, 0, 30)); // the worker was down on Tue: Missed Tue, Refused Wed

        Assert.Equal([ScheduleRunOutcome.Missed, ScheduleRunOutcome.Refused], kit.Runs().Select(r => r.Outcome));
        Assert.Equal(Nov(11, 16), RunState(kit)?.RefusedSince);
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public void A_missed_record_after_a_refusal_keeps_the_streak()
    {
        // Decision 6: Missed keeps RefusedSince; the next refusal at the same version continues the streak.
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        kit.TickAt(Nov(12, 16, 0, 30)); // Wed missed, Thu refused

        Assert.Equal([ScheduleRunOutcome.Refused, ScheduleRunOutcome.Missed, ScheduleRunOutcome.Refused], kit.Runs().Select(r => r.Outcome));
        Assert.Equal(Nov(10, 16), RunState(kit)?.RefusedSince);
    }

    [Fact]
    public async Task A_missed_record_under_a_new_stamp_ends_the_streak_and_the_next_refusal_starts_one()
    {
        // §8.9 (decision 6): Refused (v1), the schedule is updated (v2), then Missed (v2) and Refused (v2). The Missed record
        // under another stamp ends the v1 streak, so RefusedSince is the v2 refusal's occurrence, never the v1 one.
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));
        kit.Clock.Now = Nov(10, 16, 10);
        Assert.True(Save(kit, Update()).Committed);

        kit.TickAt(Nov(12, 16, 0, 30)); // Wed missed, Thu refused

        var runs = kit.Runs();
        Assert.Equal(
            [(ScheduleRunOutcome.Refused, 1L), (ScheduleRunOutcome.Missed, 2L), (ScheduleRunOutcome.Refused, 2L)],
            runs.Select(r => (r.Outcome, r.ScheduleVersion ?? 0L)));
        var state = RunState(kit);
        Assert.Equal((Nov(12, 16), 2L), (state?.RefusedSince, state?.LastScheduleVersion));
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public void A_missed_record_under_a_new_stamp_alone_leaves_no_streak()
    {
        // §8.9: the Missed record itself ends the streak (checked with the records the scheduler writes, so the state after
        // the Missed record can be read before the next refusal).
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));
        kit.Clock.Now = Nov(10, 16, 10);
        Assert.True(Save(kit, Update()).Committed);

        kit.Clock.Now = Nov(11, 16, 5);
        var missed = kit.Kernel.Execute(System, CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(11, 16), ScheduleRunOutcome.Missed, null, [], 1, Nov(11, 16))));
        Assert.True(missed.Committed, KernelJson.Canonical(missed.Errors));

        var state = RunState(kit);
        Assert.Equal((ScheduleRunOutcome.Missed, 2L), (state?.LastOutcome, state?.LastScheduleVersion));
        Assert.Null(state?.RefusedSince);
    }

    [Fact]
    public async Task X84_a_refusal_after_a_pause_and_resume_starts_a_new_streak_and_the_index_lists_it_while_paused()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        kit.Clock.Now = Nov(11, 10);
        Assert.True(Save(kit, new PauseSchedule(Guid.NewGuid(), Code)).Committed);

        // The index is over run states only: the schedule's side is read by the queue source (decision 8).
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));

        kit.Clock.Now = Nov(12, 10);
        Assert.True(Save(kit, new ResumeSchedule(Guid.NewGuid(), Code)).Committed);
        kit.TickAt(Nov(12, 16, 0, 30));

        var state = RunState(kit);
        Assert.Equal((Nov(12, 16), 3L), (state?.RefusedSince, state?.LastScheduleVersion));
    }

    [Fact]
    public async Task X83d_a_rejected_approval_as_the_latest_clears_the_streak_and_is_not_listed()
    {
        var kit = AgentScheduleUnderApproval(out var approvalOf);
        kit.TickAt(Nov(9, 16));
        var rejected = kit.Kernel.Execute(TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = kit.Clock.Now }, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), approvalOf(Nov(9, 16)), RejectionReason.Suspicious)));
        Assert.True(rejected.Committed, KernelJson.Canonical(rejected));

        kit.TickAt(Nov(9, 16, 5));

        Assert.Equal(ScheduleRunOutcome.Refused, RunState(kit)?.LastOutcome);
        Assert.Null(RunState(kit)?.RefusedSince);
        Assert.Empty(await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task X83c_an_occurrence_awaiting_approval_as_the_latest_ends_the_streak()
    {
        var input = new ScriptedDepositInput();
        var kit = AgentScheduleUnderApproval(out _, input);
        input.Refuse(Unavailable);
        kit.TickAt(Nov(9, 16));
        Assert.Equal(Nov(9, 16), RunState(kit)?.RefusedSince);

        input.Pass();
        kit.TickAt(Nov(10, 16));

        Assert.Equal(ScheduleRunOutcome.AwaitingApproval, RunState(kit)?.LastOutcome);
        Assert.Null(RunState(kit)?.RefusedSince);
        Assert.Empty(await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task A_late_resolved_record_changes_neither_RefusedSince_nor_LastScheduleVersion()
    {
        // [SCENARIO] Decision 6: Mon awaits approval; Tue is refused (streak at Tue, version 1); the schedule is changed
        // (version 2); Mon's approval is then rejected and recorded late. The late record changes neither.
        var input = new ScriptedDepositInput();
        var kit = AgentScheduleUnderApproval(out var approvalOf, input);
        kit.TickAt(Nov(9, 16));
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16));
        var before = RunState(kit);
        Assert.Equal((ScheduleRunOutcome.Refused, Nov(10, 16), 1L), (before?.LastOutcome, before?.RefusedSince, before?.LastScheduleVersion));

        kit.Clock.Now = Nov(10, 17);
        Assert.True(kit.Kernel.Execute(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, CommandPlan.Of(Update())).Committed);
        var rejected = kit.Kernel.Execute(TestContexts.Default with { Actor = new Actor("ben", ActorKind.Person), SignedInAt = kit.Clock.Now }, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), approvalOf(Nov(9, 16)), RejectionReason.Suspicious)));
        Assert.True(rejected.Committed, KernelJson.Canonical(rejected));
        kit.TickAt(Nov(10, 17, 5));

        Assert.Contains(kit.Runs(), r => r.Occurrence == Nov(9, 16) && r.Outcome == ScheduleRunOutcome.Refused);
        var after = RunState(kit);
        Assert.Equal((ScheduleRunOutcome.Refused, Nov(10, 16), Nov(10, 16), 1L), (after?.LastOutcome, after?.LastOccurrence, after?.RefusedSince, after?.LastScheduleVersion));
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task The_index_lists_each_refused_schedule_once_and_no_other()
    {
        var (kit, input) = Standard();
        kit.Given(NewSchedule(code: "quiet"), NewSchedule(code: "other"));
        input.Next = r => r.Schedule == "quiet" ? new ScheduledInputResult(r.Command, []) : new ScheduledInputResult(null, [Unavailable]);

        kit.TickAt(Nov(10, 16, 0, 30));
        kit.TickAt(Nov(11, 16, 0, 30));

        Assert.Equal(
            new[] { Schedules.Runs(Company, Code), Schedules.Runs(Company, "other") }.OrderBy(s => s.ToString(), StringComparer.Ordinal),
            (await OpenRefusalsAsync(kit.Kernel)).OrderBy(s => s.ToString(), StringComparer.Ordinal));
    }

    // ==== Decision 2: an old record is read as it is ==========================================================================

    /// <summary>The old event of X78, as the kernel wrote it before #741: a whole typed error, no schedule version.</summary>
    private static ScheduleRunRecorded OldRefusal(DateTimeOffset occurrence, string code = "customer.blocked") => new(
        Code,
        occurrence,
        ScheduleRunOutcome.Refused,
        Guid.NewGuid(),
        [new ScheduleRunError(code, "customerId", "customer-not-blocked", null, null, $"Customer {Person} is blocked: no new invoices.", new SuggestedCommand("customer.update", "Unblock the customer if new invoices are allowed again."))]);

    [Fact]
    public async Task An_old_record_reads_as_it_is_its_text_keeps_the_message_and_its_stored_errors_come_from_the_state()
    {
        // [SCENARIO] X78 on the in-memory kernel: seeding folds the old event as a rebuild would (case b).
        var (kit, _) = Standard();
        kit.Kernel.Seed(Schedules.Runs(Company, Code), OldRefusal(Nov(11, 4)));

        var view = await ViewAsync(kit);
        Assert.Equal($"customer.blocked (customerId): Customer {Person} is blocked: no new invoices.", view.LastErrors);
        Assert.Equal([new StoredError("customer.blocked", "customerId", "customer-not-blocked", null, "customer.update")], view.LastStoredErrors);

        var row = Assert.Single(await RunRowsAsync(kit));
        Assert.Equal(view.LastErrors, row.Errors);
        Assert.Equal(view.LastStoredErrors, row.StoredErrors);

        var error = Assert.Single(RunState(kit)!.LastErrors);
        Assert.Equal($"Customer {Person} is blocked: no new invoices.", error.Message);
        Assert.Null(RunState(kit)!.LastScheduleVersion);
    }

    [Fact]
    public async Task An_old_refusal_without_a_stamp_opens_no_streak_but_is_listed()
    {
        // Orchestrator correction (14 Dec 2026): an unstamped record opens no streak, so replay of old records
        // gives the stored state unchanged (X78 b, decision 2); the queue item falls back to LastOccurrence (8.9).
        var (kit, _) = Standard();
        kit.Kernel.Seed(Schedules.Runs(Company, Code), OldRefusal(Nov(11, 4)));

        Assert.Null(RunState(kit)?.RefusedSince);
        Assert.Equal([Schedules.Runs(Company, Code)], await OpenRefusalsAsync(kit.Kernel));
    }

    [Fact]
    public async Task An_old_error_with_a_code_no_module_declares_keeps_its_code()
    {
        var (kit, _) = Standard();
        kit.Kernel.Seed(Schedules.Runs(Company, Code), OldRefusal(Nov(11, 4), "toy.retired-code"));

        var view = await ViewAsync(kit);
        Assert.Equal([new StoredError("toy.retired-code", "customerId", "customer-not-blocked", null, "customer.update")], view.LastStoredErrors);
    }

    [Fact]
    public void Replay_of_old_and_new_records_rebuilds_identical_states()
    {
        var (kit, input) = Standard();
        kit.Kernel.Seed(Schedules.Runs(Company, Code), OldRefusal(Nov(10, 4)));
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        ReplayAssert.RebuildsIdenticalState(kit.Kernel);
    }

    // ==== X92: simulate equals commit ===================================================================================================

    public static TheoryData<string> RecordKinds() => ["refused", "skipped", "missed", "succeeded"];

    [Theory]
    [MemberData(nameof(RecordKinds))]
    public void X92_record_run_simulated_and_executed_gives_the_same_events_stamped_with_the_version(string kind)
    {
        // [SCENARIO] X92: the Scenario runner simulates, checks nothing changed, executes and compares both results.
        var occurrence = Nov(11, 16);
        var plan = kind switch
        {
            "refused" => CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, occurrence, ScheduleRunOutcome.Refused, null, [ScheduleRunError.Of(Unavailable)])),
            "skipped" => CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, occurrence, ScheduleRunOutcome.Skipped, null, [ScheduleRunError.Of(NothingToSave)])),
            "missed" => CommandPlan.Of(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Missed, null, [], 3, occurrence)),
            _ => new CommandPlan(
                Schedules.PlanId(Tenant, Company, Code, occurrence),
                [
                    new Deposit(Schedules.StepId(Tenant, Company, Code, occurrence, 0), "A1", 10m),
                    new RecordScheduleRun(Guid.NewGuid(), Code, occurrence, ScheduleRunOutcome.Succeeded, Schedules.PlanId(Tenant, Company, Code, occurrence), []),
                ]),
        };

        var result = Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecutedAs(TestContexts.Default, new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule())
            .As(System)
            .When(plan);

        var recorded = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<ScheduleRunRecorded>());
        Assert.Equal(1L, recorded.ScheduleVersion);
        Assert.Equal(
            KernelJson.Serialize(result.Simulated.Events.Select(e => e.Event).OfType<ScheduleRunRecorded>().Single()),
            KernelJson.Serialize(recorded));
    }

    // ==== Givens ==========================================================================================================================

    /// <summary>
    /// The standard schedule saved by agent-1 (version 1) under a rule that sends its deposits to approval (policy-engine
    /// decision 14, as in <see cref="SchedulePolicyTests"/>), from Mon 9 Nov 10:00Z.
    /// </summary>
    private static SchedulingKit AgentScheduleUnderApproval(out Func<DateTimeOffset, Guid> approvalOf, ScriptedDepositInput? input = null)
    {
        var kit = new SchedulingKit(inputs: input is null ? null : [input]);
        var admin = TestContexts.Default with { SignedInAt = kit.Clock.Now };
        kit.Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .GivenAs(admin, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired)]))
            .GivenAs(TestContexts.AgentForUser with { Actor = new Actor("agent-1", ActorKind.Agent) }, NewSchedule());
        approvalOf = occurrence => Approvals.Id(Tenant, Company, Schedules.PlanId(Tenant, Company, Code, occurrence));
        return kit;
    }

    [Fact]
    public void The_run_state_json_of_a_new_state_has_the_stamp_and_the_streak()
    {
        var (kit, input) = Standard();
        input.Refuse(Unavailable);
        kit.TickAt(Nov(10, 16, 0, 30));

        using var json = JsonDocument.Parse(KernelJson.Serialize(RunState(kit)));

        Assert.Equal(1L, json.RootElement.GetProperty("lastScheduleVersion").GetInt64());
        Assert.Equal(Nov(10, 16), json.RootElement.GetProperty("refusedSince").GetDateTimeOffset());
    }
}
