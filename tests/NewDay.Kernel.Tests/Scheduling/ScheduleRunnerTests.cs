using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md §2 (X10–X21): the runner decides with the injected clock what is
/// due, runs each occurrence through the kernel as the schedule's principal, and records it exactly once.
/// The standard schedule deposits 10 into toy account A1 at 17:00 Berlin (16:00Z) on weekdays; it is
/// created on Monday 9 Nov 2026 at 10:00Z.
/// </summary>
public sealed class ScheduleRunnerTests
{
    private static readonly StreamId RunStream = Schedules.Runs(Company, Code);

    private static void Recorded(ScheduleRunRecorded run, DateTimeOffset occurrence, ScheduleRunOutcome outcome)
    {
        Assert.Equal(Code, run.Code);
        Assert.Equal(occurrence, run.Occurrence);
        Assert.Equal(outcome, run.Outcome);
    }

    // --- X10 not yet due ---------------------------------------------------------------------------------

    [Fact]
    public void X10_nothing_runs_before_the_first_occurrence()
    {
        var kit = new SchedulingKit().WithStandardSchedule();

        Assert.Empty(kit.TickAt(Nov(9, 15, 59)));
        Assert.Equal(0m, kit.Balance());
        Assert.Empty(kit.Runs());
    }

    [Fact]
    public void X10_a_paused_schedule_never_runs()
    {
        var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule() with { Enabled = false });

        Assert.Empty(kit.TickAt(Nov(12, 18)));
        Assert.Equal(0m, kit.Balance());
    }

    // --- X11 a due occurrence runs ---------------------------------------------------------------------------

    [Fact]
    public void X11_a_due_occurrence_runs_its_step_and_records_success_in_the_same_plan()
    {
        // [SCENARIO] X11: one plan with the derived id: the deposit, then schedule.record-run Succeeded.
        var kit = new SchedulingKit().WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        var planId = Schedules.PlanId(Tenant, Company, Code, Nov(9, 16));
        Assert.Equal((Company, Code, Nov(9, 16), ScheduleRunOutcome.Succeeded, (Guid?)planId), (report.Company, report.Code, report.Occurrence, report.Outcome, report.PlanId));
        Assert.Empty(report.Errors);
        Assert.Equal(10m, kit.Balance());

        var plan = kit.Kernel.Audit.Where(a => a.PlanId == planId).ToArray();
        Assert.Equal(new[] { "toy.deposit", "schedule.record-run" }, plan.Select(a => a.CommandName).ToArray());
        Assert.Equal(Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0), plan[0].CommandId);

        var run = Assert.Single(kit.Runs());
        Recorded(run, Nov(9, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal(planId, run.PlanId);
        Assert.Empty(run.Errors);
    }

    [Fact]
    public void X11_the_occurrence_runs_as_the_schedules_principal_and_is_audited_with_the_schedule_as_its_source()
    {
        var principals = new AllowingPrincipals();
        var kit = new SchedulingKit(principals).WithStandardSchedule();

        kit.TickAt(Nov(9, 16, 0, 30));

        Assert.Contains((Person, (Actor?)null, "toy.deposit", Company), principals.Asked);
        var deposit = Assert.Single(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal(Person, deposit.Actor);
        Assert.Equal(Company, deposit.Company);
        var source = Assert.Single(deposit.Provenance.Sources, s => s.Kind == Schedules.SourceKind);
        Assert.Equal("nightly-deposit@2026-11-09T16:00Z", source.Id);
    }

    [Fact]
    public void X11_an_agents_schedule_runs_as_the_agent_on_behalf_of_its_person()
    {
        var principals = new AllowingPrincipals();
        var kit = new SchedulingKit(principals)
            .Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"))
            .GivenAs(TestContexts.AgentForUser, NewSchedule());

        kit.TickAt(Nov(9, 16, 0, 30));

        Assert.Contains((TestContexts.AgentForUser.Actor, TestContexts.AgentForUser.OnBehalfOf, "toy.deposit", Company), principals.Asked);
        var deposit = Assert.Single(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal((TestContexts.AgentForUser.Actor, TestContexts.AgentForUser.OnBehalfOf), (deposit.Actor, deposit.OnBehalfOf));
    }

    [Fact]
    public void X11_the_run_stream_keeps_the_last_occurrence()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));
        kit.TickAt(Nov(10, 16, 0, 30));

        var state = kit.Kernel.State<ScheduleRunState>(RunStream);

        Assert.NotNull(state);
        Assert.Equal((Nov(10, 16), ScheduleRunOutcome.Succeeded, 2L), (state.LastOccurrence, state.LastOutcome, state.Recorded));
        Assert.Equal(Schedules.PlanId(Tenant, Company, Code, Nov(10, 16)), state.LastPlanId);
        Assert.Equal(20m, kit.Balance());
    }

    [Fact]
    public void X11_a_late_tick_still_runs_the_occurrence_once()
    {
        // [SCENARIO] A missed tick: the worker polls at 16:45 instead of 16:00; the 16:00 occurrence runs then.
        var kit = new SchedulingKit().WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 45)));

        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void X11_schedules_of_every_company_run_in_their_own_company()
    {
        var principals = new AllowingPrincipals();
        var other = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };
        var kit = new SchedulingKit(principals).WithStandardSchedule().GivenAs(other, NewSchedule(code: "other-deposit"));

        var reports = kit.TickAt(Nov(9, 16, 0, 30));

        Assert.Equal(
            new[] { (Company, Code), (other.Company, "other-deposit") }.OrderBy(r => r.Item2, StringComparer.Ordinal).ToArray(),
            reports.Select(r => (r.Company, r.Code)).OrderBy(r => r.Item2, StringComparer.Ordinal).ToArray());
        Assert.Contains(principals.Asked, a => a.Company == other.Company);
        Assert.Single(kit.Kernel.Log, e => e.Stream == Schedules.Runs(other.Company, "other-deposit"));
    }

    // --- X12 repeated and concurrent ticks ---------------------------------------------------------------------

    [Fact]
    public async Task X12_a_repeated_tick_runs_nothing_new()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));

        Assert.Empty(kit.TickAt(Nov(9, 16, 1)));
        Assert.Empty(await kit.NewRunner().RunDueAsync(Tenant, TestContext.Current.CancellationToken));
        Assert.Equal(10m, kit.Balance());
        Assert.Single(kit.Runs());
    }

    [Fact]
    public async Task X12_two_workers_ticking_at_once_run_the_occurrence_once()
    {
        // [SCENARIO] Both workers find 16:00 due; the plan id is derived from company, code and occurrence, so the
        // second submission is a duplicate and never a second deposit or a second record.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.Clock.Now = Nov(9, 16, 0, 30);
        var first = kit.NewRunner();
        var second = kit.NewRunner();

        await Task.WhenAll(first.RunDueAsync(Tenant, TestContext.Current.CancellationToken), second.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal(10m, kit.Balance());
        Assert.Single(kit.Runs());
        Assert.Single(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
    }

    [Fact]
    public void X12_resubmitting_an_occurrences_plan_is_a_duplicate_and_changes_nothing()
    {
        // [SCENARIO] X12: a worker that crashed after the commit but before it saw the answer submits the same
        // occurrence again; the derived plan id makes it a duplicate, not a second deposit or run record.
        // The plan is exactly what the runner submits: steps are numbered from 0 and the record-run is the step
        // after the schedule's last one (index 1 for the one-step standard schedule).
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));
        var logBefore = kit.Kernel.Log.Count;

        var again = kit.Kernel.Execute(TestContexts.Default, OccurrencePlan(Nov(9, 16), Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 1)));

        Assert.True(again.Duplicate, "The occurrence's plan id was already committed.");
        Assert.Equal(logBefore, kit.Kernel.Log.Count);
        Assert.Equal(10m, kit.Balance());
        Assert.Single(kit.Runs());
    }

    [Fact]
    public void X12_a_different_plan_under_an_occurrences_plan_id_is_refused_as_a_reused_id()
    {
        // [INVARIANT] Idempotent retries (ADR 0001 point 6, Command.CommandId): the derived plan id is the
        // occurrence's idempotency key, so a plan with other content under it is refused, never run or reported
        // as the stored result.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));
        var logBefore = kit.Kernel.Log.Count;

        var other = kit.Kernel.Execute(TestContexts.Default, OccurrencePlan(Nov(9, 16), Guid.NewGuid()));

        Assert.False(other.Duplicate, "A different payload is not a retry of the committed plan.");
        Assert.False(other.Committed);
        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(other.Errors).Code);
        Assert.Equal(logBefore, kit.Kernel.Log.Count);
        Assert.Equal(10m, kit.Balance());
        Assert.Single(kit.Runs());
    }

    /// <summary>The standard schedule's plan for an occurrence: the deposit, then the Succeeded run record.</summary>
    private static CommandPlan OccurrencePlan(DateTimeOffset occurrence, Guid recordRunId) =>
        new(
            Schedules.PlanId(Tenant, Company, Code, occurrence),
            [
                new Deposit(Schedules.StepId(Tenant, Company, Code, occurrence, 0), "A1", 10m),
                new RecordScheduleRun(recordRunId, Code, occurrence, ScheduleRunOutcome.Succeeded, Schedules.PlanId(Tenant, Company, Code, occurrence), []),
            ]);

    [Fact]
    public async Task X12_a_restarted_runner_repeats_nothing_and_runs_the_next_occurrence()
    {
        // [SCENARIO] X70: the runner keeps no memory of its own; what is due comes from the run stream, so a new
        // runner after a restart neither repeats Monday nor skips Tuesday.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));

        kit.Clock.Now = Nov(9, 18);
        Assert.Empty(await kit.NewRunner().RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        kit.Clock.Now = Nov(10, 16, 0, 30);
        var report = Assert.Single(await kit.NewRunner().RunDueAsync(Tenant, TestContext.Current.CancellationToken));
        Assert.Equal((Nov(10, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(20m, kit.Balance());
        Assert.Equal(new[] { Nov(9, 16), Nov(10, 16) }, kit.Runs().Select(r => r.Occurrence).ToArray());
    }

    [Fact]
    public void X12_plan_step_and_record_ids_depend_on_tenant_company_code_and_occurrence_only()
    {
        // [SCENARIO] X12, decision 15: the derived ids include the tenant, so two tenants' companies with the same id
        // (a restored copy, a test tenant) never share an occurrence's idempotency key.
        var otherCompany = new CompanyId(Guid.NewGuid());
        var otherTenant = new TenantId(Guid.NewGuid());

        Assert.Equal(Schedules.PlanId(Tenant, Company, Code, Nov(9, 16)), Schedules.PlanId(Tenant, Company, Code, Nov(9, 16)));
        Assert.Equal(Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 1), Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 1));
        Assert.Equal(Schedules.RecordId(Tenant, Company, Code, Nov(9, 16)), Schedules.RecordId(Tenant, Company, Code, Nov(9, 16)));
        var ids = new[]
        {
            Schedules.PlanId(Tenant, Company, Code, Nov(9, 16)),
            Schedules.PlanId(Tenant, Company, Code, Nov(10, 16)),
            Schedules.PlanId(Tenant, Company, "other", Nov(9, 16)),
            Schedules.PlanId(Tenant, otherCompany, Code, Nov(9, 16)),
            Schedules.PlanId(otherTenant, Company, Code, Nov(9, 16)),
            Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0),
            Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 1),
            Schedules.StepId(otherTenant, Company, Code, Nov(9, 16), 0),
            Schedules.RecordId(Tenant, Company, Code, Nov(9, 16)),
            Schedules.RecordId(otherTenant, Company, Code, Nov(9, 16)),
        };
        Assert.Equal(ids.Length, ids.Distinct().Count());
        Assert.DoesNotContain(Guid.Empty, ids);
    }

    [Fact]
    public void X12_derived_ids_are_uuid_version_8_of_the_rfc_9562_variant()
    {
        // [SCENARIO] Decision 15: version 8 marks an id as kernel-derived; the gateway refuses version 8 ids from clients.
        Guid[] ids =
        [
            Schedules.PlanId(Tenant, Company, Code, Nov(9, 16)),
            Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0),
            Schedules.RecordId(Tenant, Company, Code, Nov(9, 16)),
        ];

        Assert.All(ids, id => Assert.Equal(8, id.Version));
        Assert.All(ids, id => Assert.Equal(0x80, id.ToByteArray(bigEndian: true)[8] & 0xC0));
    }

    [Fact]
    public void X12_the_runner_submits_the_occurrence_under_the_tenant_derived_ids()
    {
        var kit = new SchedulingKit().WithStandardSchedule();

        kit.TickAt(Nov(9, 16, 0, 30));

        var deposit = Assert.Single(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal((Schedules.PlanId(Tenant, Company, Code, Nov(9, 16)), Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0)), (deposit.PlanId, deposit.CommandId));
        Assert.Equal(8, deposit.PlanId.Version);
    }

    [Fact]
    public void X12_the_occurrence_key_is_utc_to_the_minute()
    {
        Assert.Equal("2026-11-09T16:00Z", Schedules.OccurrenceKey(Nov(9, 16)));
        Assert.Equal("2026-11-09T16:00Z", Schedules.OccurrenceKey(new DateTimeOffset(2026, 11, 9, 17, 0, 0, TimeSpan.FromHours(1))));
    }

    // --- X13 missed occurrences ----------------------------------------------------------------------------------

    [Fact]
    public void X13_after_downtime_the_latest_occurrence_runs_and_the_earlier_ones_are_one_missed_record()
    {
        // [SCENARIO] X13, decision 16: down from Monday 10:00 to Wednesday 17:00Z. Mon and Tue 16:00 are ONE Missed
        // record (occurrence Mon, through Tue, count 2); Wed 16:00 runs.
        var kit = new SchedulingKit().WithStandardSchedule();

        var reports = kit.TickAt(Nov(11, 17));

        Assert.Equal(
            new[] { (Nov(9, 16), ScheduleRunOutcome.Missed), (Nov(11, 16), ScheduleRunOutcome.Succeeded) },
            reports.Select(r => (r.Occurrence, r.Outcome)).ToArray());
        Assert.Null(reports[0].PlanId);
        Assert.Equal(10m, kit.Balance());

        var runs = kit.Runs();
        Assert.Equal(2, runs.Count);
        Recorded(runs[0], Nov(9, 16), ScheduleRunOutcome.Missed);
        Assert.Equal((2, (DateTimeOffset?)Nov(10, 16)), (runs[0].Count, runs[0].Through));
        Assert.Null(runs[0].PlanId);
        Recorded(runs[1], Nov(11, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal((1, (DateTimeOffset?)null), (runs[1].Count, runs[1].Through));
        Assert.Empty(kit.TickAt(Nov(11, 17, 5)));
        Assert.Equal(2, kit.Runs().Count);
    }

    [Fact]
    public void X13_a_single_skipped_occurrence_is_a_missed_record_of_count_1_through_itself()
    {
        var kit = new SchedulingKit().WithStandardSchedule();

        kit.TickAt(Nov(10, 17));

        var runs = kit.Runs();
        Assert.Equal(2, runs.Count);
        Recorded(runs[0], Nov(9, 16), ScheduleRunOutcome.Missed);
        Assert.Equal((1, (DateTimeOffset?)Nov(9, 16)), (runs[0].Count, runs[0].Through));
        Recorded(runs[1], Nov(10, 16), ScheduleRunOutcome.Succeeded);
    }

    [Fact]
    public void X13_missed_occurrences_are_recorded_by_the_scheduler_itself_in_one_command()
    {
        var kit = new SchedulingKit().WithStandardSchedule();

        kit.TickAt(Nov(11, 17));

        var missed = Assert.Single(kit.Kernel.Audit, a => a.CommandName == "schedule.record-run" && a.Command is RecordScheduleRun { Outcome: ScheduleRunOutcome.Missed });
        Assert.Equal(ScheduleRunner.SystemActor, missed.Actor);
        var command = Assert.IsType<RecordScheduleRun>(missed.Command);
        Assert.Equal((Nov(9, 16), 2, (DateTimeOffset?)Nov(10, 16)), (command.Occurrence, command.Count, command.Through));
        Assert.Equal(Schedules.RecordId(Tenant, Company, Code, Nov(9, 16)), command.CommandId);
    }

    [Fact]
    public void X13_the_occurrence_after_a_missed_range_is_due_and_nothing_inside_it_is()
    {
        // [SCENARIO] Due = after the Missed record's Through, not after its Occurrence: Tue 16:00 (inside the range)
        // is never run again.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(11, 17));

        var report = Assert.Single(kit.TickAt(Nov(12, 16, 0, 30)));

        Assert.Equal((Nov(12, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(new[] { Nov(9, 16), Nov(11, 16), Nov(12, 16) }, kit.Runs().Select(r => r.Occurrence).ToArray());
        Assert.Equal(20m, kit.Balance());
    }

    [Fact]
    public void X24_a_per_minute_schedule_after_seven_days_down_writes_one_missed_record_and_one_run_in_one_tick()
    {
        // [SCENARIO] X24, decision 16: 10 080 minutes are due; the latest runs, the other 10 079 are one record.
        var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule(recurrence: new Recurrence("* * * * *", "UTC")));
        var latest = Monday10.AddDays(7);

        var reports = kit.TickAt(latest.AddSeconds(30));

        Assert.Equal(
            new[] { (Monday10.AddMinutes(1), ScheduleRunOutcome.Missed), (latest, ScheduleRunOutcome.Succeeded) },
            reports.Select(r => (r.Occurrence, r.Outcome)).ToArray());
        var runs = kit.Runs();
        Assert.Equal(2, runs.Count);
        Assert.Equal(
            (ScheduleRunOutcome.Missed, Monday10.AddMinutes(1), 10_079, (DateTimeOffset?)latest.AddMinutes(-1)),
            (runs[0].Outcome, runs[0].Occurrence, runs[0].Count, runs[0].Through));
        Assert.Equal((ScheduleRunOutcome.Succeeded, latest), (runs[1].Outcome, runs[1].Occurrence));
        Assert.Equal(10m, kit.Balance());
        Assert.Equal(2, kit.Kernel.Audit.Count(a => a.CommandName == "schedule.record-run"));
    }

    // --- X14, X15, X20 refusals ----------------------------------------------------------------------------------

    [Fact]
    public void X14_a_refused_step_commits_only_a_refused_run_record_and_is_not_retried()
    {
        // [SCENARIO] X14: the deposit goes to an account that does not exist; the occurrence is recorded Refused with
        // the command's typed error, by the scheduler; the next tick does not try it again.
        var kit = new SchedulingKit().Given(NewSchedule([DepositStep("ZZ")]));

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == "toy.account-not-found");
        var run = Assert.Single(kit.Runs());
        Recorded(run, Nov(9, 16), ScheduleRunOutcome.Refused);
        Assert.Contains(run.Errors, e => e.Code == "toy.account-not-found");
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal(ScheduleRunner.SystemActor, Assert.Single(kit.Kernel.Audit, a => a.CommandName == "schedule.record-run").Actor);

        Assert.Empty(kit.TickAt(Nov(9, 16, 10)));
        Assert.Single(kit.Runs());
    }

    [Fact]
    public void X14_a_refused_occurrence_does_not_stop_the_next_one()
    {
        var kit = new SchedulingKit().Given(NewSchedule([DepositStep("ZZ")]));
        kit.TickAt(Nov(9, 16, 0, 30));
        kit.Given(new OpenAccount(Guid.NewGuid(), "ZZ", "Now it exists"));

        var report = Assert.Single(kit.TickAt(Nov(10, 16, 0, 30)));

        Assert.Equal((Nov(10, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(10m, kit.Balance("ZZ"));
    }

    [Fact]
    public void X15_a_principal_without_permission_gets_a_refused_run_and_nothing_executes()
    {
        var kit = new SchedulingKit(new DenyingPrincipals()).WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == AccessErrorCodes.NotPermitted);
        Assert.Equal(0m, kit.Balance());
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Contains(Assert.Single(kit.Runs()).Errors, e => e.Code == AccessErrorCodes.NotPermitted);
    }

    [Fact]
    public void X20_a_plan_whose_second_step_is_refused_commits_neither_step()
    {
        // [SCENARIO] X20: the steps are one plan: all of it or none of it.
        var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule([DepositStep("A1"), DepositStep("ZZ", "5")]));

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == "toy.account-not-found");
        Assert.Equal(0m, kit.Balance());
        Assert.Single(kit.Runs());
    }

    // --- X16, X17 pause and recurrence changes -----------------------------------------------------------------------

    [Fact]
    public void X16_occurrences_while_paused_are_neither_run_nor_recorded()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.Clock.Now = Nov(9, 12);
        kit.Given(new PauseSchedule(Guid.NewGuid(), Code));

        Assert.Empty(kit.TickAt(Nov(9, 16, 30)));
        Assert.Empty(kit.TickAt(Nov(11, 16, 30)));

        kit.Clock.Now = Nov(12, 12);
        kit.Given(new ResumeSchedule(Guid.NewGuid(), Code));
        var reports = kit.TickAt(Nov(12, 16, 0, 30));

        var report = Assert.Single(reports);
        Assert.Equal((Nov(12, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Recorded(Assert.Single(kit.Runs()), Nov(12, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void X17_a_changed_recurrence_does_not_run_its_occurrences_from_before_the_change()
    {
        // [SCENARIO] X17: changed on Tuesday at 12:00Z to 09:00 Berlin (08:00Z); Tuesday 08:00Z was before the change.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.TickAt(Nov(9, 16, 0, 30));
        kit.Clock.Now = Nov(10, 12);
        kit.Given(new UpdateSchedule(Guid.NewGuid(), Code, "Morning deposit", [DepositStep()], new Recurrence("0 9 * * 1-5", "Europe/Berlin")));

        Assert.Empty(kit.TickAt(Nov(10, 12, 0, 30)));
        var report = Assert.Single(kit.TickAt(Nov(11, 8, 0, 30)));

        Assert.Equal((Nov(11, 8), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(new[] { Nov(9, 16), Nov(11, 8) }, kit.Runs().Select(r => r.Occurrence).ToArray());
    }

    [Fact]
    public void X17_a_rename_keeps_due_occurrences_due()
    {
        // [SCENARIO] Only enabling or a recurrence change moves the start; renaming at 16:30 must not lose 16:00.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.Clock.Now = Nov(9, 16, 30);
        kit.Given(new UpdateSchedule(Guid.NewGuid(), Code, "Renamed", [DepositStep()], WeekdaysAt17Berlin));

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 31)));

        Assert.Equal(Nov(9, 16), report.Occurrence);
    }

    // --- X21 inputs ----------------------------------------------------------------------------------------------------

    [Fact]
    public void X21_an_input_prepares_the_command_outside_the_core_and_its_sources_join_the_provenance()
    {
        var input = new DoublingInput();
        var kit = new SchedulingKit(inputs: [input]).WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.Equal(20m, kit.Balance());
        var request = Assert.Single(input.Requests);
        Assert.Equal((Code, 0, Nov(9, 16), new DateOnly(2026, 11, 9), Person), (request.Schedule, request.Step, request.Occurrence, request.OccurrenceDate, request.Context.Actor));
        var asked = Assert.IsType<Deposit>(request.Command);
        Assert.Equal((Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0), "A1", 10m), (asked.CommandId, asked.AccountNo, asked.Amount));

        var deposit = Assert.Single(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal(Schedules.StepId(Tenant, Company, Code, Nov(9, 16), 0), deposit.CommandId);
        Assert.Contains(deposit.Provenance.Sources, s => s.Kind == "rate-sheet" && s.Id == "sheet-1" && s.ContentHash == "sha256:abc");
        Assert.Contains(deposit.Provenance.Sources, s => s.Kind == Schedules.SourceKind);
    }

    [Fact]
    public void X21_an_input_error_refuses_the_occurrence_with_that_error()
    {
        var kit = new SchedulingKit(inputs: [new RefusingInput()]).WithStandardSchedule();

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == "toy.feed-unavailable");
        Assert.Equal(0m, kit.Balance());
        Assert.Contains(Assert.Single(kit.Runs()).Errors, e => e.Code == "toy.feed-unavailable");
    }

    // --- schedule.record-run itself -------------------------------------------------------------------------------------

    [Fact]
    public void Record_run_refuses_an_occurrence_that_is_not_after_the_last_one() =>
        Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule(), new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Missed, null, []))
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Missed, null, []))
            .ThenRefused(ScheduleErrorCodes.OccurrenceAlreadyRecorded, "occurrence");

    [Fact]
    public void Record_run_refuses_the_same_occurrence_twice() =>
        Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule(), new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Missed, null, []))
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Succeeded, Guid.NewGuid(), []))
            .ThenRefused(ScheduleErrorCodes.OccurrenceAlreadyRecorded, "occurrence");

    [Fact]
    public void Record_run_refuses_an_occurrence_inside_an_earlier_missed_range() =>
        // [SCENARIO] Decision 16: a Missed record covers Occurrence..Through; nothing inside it can be recorded again.
        Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule(), new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Missed, null, [], 3, Nov(11, 16)))
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Succeeded, Guid.NewGuid(), []))
            .ThenRefused(ScheduleErrorCodes.OccurrenceAlreadyRecorded, "occurrence");

    [Fact]
    public void Record_run_keeps_the_count_and_through_of_a_missed_record()
    {
        var result = Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule())
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Missed, null, [], 3, Nov(11, 16)));

        var run = Assert.IsType<ScheduleRunRecorded>(Assert.Single(result.Executed.Events).Event);
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Missed, 3, (DateTimeOffset?)Nov(11, 16)), (run.Occurrence, run.Outcome, run.Count, run.Through));
        Assert.Equal(Nov(11, 16), result.Kernel.State<ScheduleRunState>(RunStream)?.LastOccurrence);
    }

    [Fact]
    public void Record_run_refuses_a_succeeded_record_for_a_paused_schedule() =>
        // [SCENARIO] X25, decision 18: a run prepared before a pause and committed after it aborts with its whole plan.
        Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code))
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(9, 16), ScheduleRunOutcome.Succeeded, Guid.NewGuid(), []))
            .ThenRefused(ScheduleErrorCodes.Paused);

    [Fact]
    public void Record_run_of_an_unknown_schedule_is_refused() =>
        Scenario.For(new ToyModule(), new SchedulerModule())
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Missed, null, []))
            .ThenRefused(ScheduleErrorCodes.NotFound, "code");

    [Fact]
    public void Record_run_appends_one_event_to_the_run_stream()
    {
        var plan = Guid.NewGuid();
        var result = Scenario.For(new ToyModule(), new SchedulerModule())
            .GivenExecuted(NewSchedule())
            .When(new RecordScheduleRun(Guid.NewGuid(), Code, Nov(10, 16), ScheduleRunOutcome.Succeeded, plan, []));

        var emitted = Assert.Single(result.Executed.Events);
        Assert.Equal(RunStream, emitted.Stream);
        var run = Assert.IsType<ScheduleRunRecorded>(emitted.Event);
        Recorded(run, Nov(10, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal(plan, run.PlanId);
    }

    // --- X25 a pause during a run ------------------------------------------------------------------------------------

    [Fact]
    public void X25_a_schedule_paused_while_its_occurrence_is_prepared_aborts_the_run_cleanly()
    {
        // [SCENARIO] X25, decision 18: the person pauses at 16:00:10 while the 16:00 run is being prepared. The plan is
        // refused schedule.paused: no deposit, no run record (paused occurrences are never recorded), no exception.
        var input = new PausingInput();
        var kit = new SchedulingKit(inputs: [input]).WithStandardSchedule();
        input.Kernel = kit.Kernel;

        var reports = kit.TickAt(Nov(9, 16, 0, 30));

        Assert.True(input.Paused, "Test setup: the input must have paused the schedule.");
        Assert.DoesNotContain(reports, r => r.Outcome == ScheduleRunOutcome.Succeeded);
        Assert.Equal(0m, kit.Balance());
        Assert.Empty(kit.Runs());
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.False(kit.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Enabled);

        kit.Clock.Now = Nov(10, 12);
        kit.Given(new ResumeSchedule(Guid.NewGuid(), Code));
        var report = Assert.Single(kit.TickAt(Nov(10, 16, 0, 30)));
        Assert.Equal((Nov(10, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(new[] { Nov(10, 16) }, kit.Runs().Select(r => r.Occurrence).ToArray());
        Assert.Equal(10m, kit.Balance());
    }

    // --- X26 an exception leaves the occurrence due ---------------------------------------------------------------------

    [Fact]
    public async Task X26_an_input_that_throws_leaves_the_occurrence_due_and_the_next_tick_runs_it()
    {
        // [SCENARIO] X26, decision 23: an exception is not a refusal; nothing is recorded and Mon 16:00 runs at 16:05.
        var kit = new SchedulingKit(inputs: [new ThrowingOnceInput()]).WithStandardSchedule();
        kit.Clock.Now = Nov(9, 16, 0, 30);

        _ = await Record.ExceptionAsync(() => kit.Runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Empty(kit.Runs());
        Assert.Equal(0m, kit.Balance());

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 5)));
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Recorded(Assert.Single(kit.Runs()), Nov(9, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public async Task X26_a_principal_check_that_throws_leaves_the_occurrence_due()
    {
        var principals = new ThrowingOncePrincipals();
        var kit = new SchedulingKit(principals).WithStandardSchedule();
        kit.Clock.Now = Nov(9, 16, 0, 30);

        _ = await Record.ExceptionAsync(() => kit.Runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.True(principals.Threw, "Test setup: the principal check must have thrown once.");
        Assert.Empty(kit.Runs());

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 5)));
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public async Task X26_a_kernel_that_throws_leaves_the_occurrence_due_and_records_nothing()
    {
        // [SCENARIO] The database is briefly unreachable: the submission throws. The occurrence is neither Missed nor
        // Refused; the next tick runs it.
        var kit = new SchedulingKit().WithStandardSchedule();
        var flaky = new ThrowingOnceKernel(kit.Kernel);
        var runner = new ScheduleRunner(flaky, kit.Catalog, kit.Kernel, kit.Kernel, kit.Principals, kit.Clock);
        kit.Clock.Now = Nov(9, 16, 0, 30);

        _ = await Record.ExceptionAsync(() => runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.True(flaky.Threw, "Test setup: the kernel must have thrown once.");
        Assert.Empty(kit.Runs());

        kit.Clock.Now = Nov(9, 16, 5);
        var report = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Recorded(Assert.Single(kit.Runs()), Nov(9, 16), ScheduleRunOutcome.Succeeded);
        Assert.Equal(10m, kit.Balance());
    }

    /// <summary>An input that pauses its own schedule while preparing (a person pressing Pause mid-run).</summary>
    private sealed class PausingInput : IScheduledInput
    {
        public InMemoryKernel? Kernel { get; set; }

        public bool Paused { get; private set; }

        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            if (!Paused && Kernel is not null)
            {
                var paused = Kernel.Execute(TestContexts.Default, CommandPlan.Of(new PauseSchedule(Guid.NewGuid(), request.Schedule)));
                Paused = paused.Succeeded;
            }

            return Task.FromResult(new ScheduledInputResult(request.Command, []));
        }
    }

    /// <summary>An input whose first call throws (a bug or a timeout), then works.</summary>
    private sealed class ThrowingOnceInput : IScheduledInput
    {
        private int _calls;

        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _calls) == 1
                ? throw new InvalidOperationException("The input failed.")
                : Task.FromResult(new ScheduledInputResult(request.Command, []));
    }

    /// <summary>A principal check whose first call throws, then allows.</summary>
    private sealed class ThrowingOncePrincipals : ISchedulePrincipals
    {
        private readonly AllowingPrincipals _allow = new();
        private int _calls;

        public bool Threw => _calls > 0;

        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _calls) == 1
                ? throw new InvalidOperationException("The identity store did not answer.")
                : _allow.AuthorizeAsync(tenant, company, runAs, onBehalfOf, contractName, cancellationToken);
    }

    /// <summary>A kernel whose first execution throws (the database is briefly unreachable), then delegates.</summary>
    private sealed class ThrowingOnceKernel(IKernel inner) : IKernel
    {
        private int _executions;

        public bool Threw => _executions > 0;

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            Interlocked.Increment(ref _executions) == 1
                ? throw new TimeoutException("The database did not answer.")
                : inner.ExecuteAsync(context, plan, cancellationToken);
    }

    /// <summary>An input that doubles the deposit and names the sheet it "read".</summary>
    private sealed class DoublingInput : IScheduledInput
    {
        private readonly List<ScheduledInputRequest> _requests = [];

        public IReadOnlyList<ScheduledInputRequest> Requests => _requests;

        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            _requests.Add(request);
            var deposit = (Deposit)request.Command;
            return Task.FromResult(new ScheduledInputResult(deposit with { Amount = deposit.Amount * 2 }, [], [new SourceReference("rate-sheet", "sheet-1", "sha256:abc")]));
        }
    }

    /// <summary>An input whose feed is down.</summary>
    private sealed class RefusingInput : IScheduledInput
    {
        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ScheduledInputResult(null, [new TypedError("toy.feed-unavailable", "The feed did not answer.")]));
    }
}
