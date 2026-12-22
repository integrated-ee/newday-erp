using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/company-archive.md section 4 (CA33–CA40): the scheduler leaves out a schedule whose company is
/// archived before anything else it does for it, records nothing for it, and after an unarchive considers only
/// occurrences later than the unarchive's commit time. The standard schedule deposits 10 into toy account A1 at 17:00
/// Berlin (16:00Z) on weekdays; it is created on Monday 9 Nov 2026 at 10:00Z. "Day 1" is Monday 9 Nov, "day 2" Tuesday
/// 10 Nov, "day 3" Wednesday 11 Nov; 12:00 Berlin is 11:00Z.
/// </summary>
public sealed class CompanyArchiveScheduleTests
{
    private static readonly CommandContext InB = TestContexts.Default with { Company = ArchiveToys.B };

    /// <summary>The person runs the commands at that time, signed in: only a person signed in now may unarchive a company (#859).</summary>
    private static SchedulingKit At(SchedulingKit kit, DateTimeOffset at, params Command[] commands)
    {
        kit.Clock.Now = at;
        return kit.GivenAs(TestContexts.SignedIn(at), commands);
    }

    private static ArchiveCompany Archive() => new(Guid.NewGuid());

    private static UnarchiveCompany Unarchive() => new(Guid.NewGuid());

    private static (DateTimeOffset Occurrence, ScheduleRunOutcome Outcome)[] RunsOf(SchedulingKit kit, string code = Code) =>
        [.. kit.Runs(code).Select(r => (r.Occurrence, r.Outcome))];

    [Fact]
    public void CA33_a_schedule_of_an_archived_company_does_not_run_and_nothing_is_recorded()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 11), Archive());

        var day1 = kit.TickAt(Nov(9, 16, 1));
        var day2 = kit.TickAt(Nov(10, 16, 1));

        Assert.Empty(day1);
        Assert.Empty(day2);
        Assert.Equal(0m, kit.Balance());
        Assert.Empty(kit.Runs());
        Assert.DoesNotContain(kit.Kernel.Log, e => e.Event is ScheduleRunRecorded);
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName is "toy.deposit" or "schedule.record-run");
    }

    [Fact]
    public async Task CA33_the_tick_reports_no_failure_for_the_archived_company()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 11), Archive());
        kit.Clock.Now = Nov(9, 16, 1);

        // RunDueAsync throws ScheduleRunException for a schedule that failed; an archived company's is not a failure.
        var reports = await kit.Runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken);

        Assert.Empty(reports);
    }

    [Fact]
    public void CA34_occurrences_due_while_the_company_was_archived_are_dropped_after_the_unarchive()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 11), Archive());
        kit.TickAt(Nov(9, 16, 1));
        kit.TickAt(Nov(10, 16, 1));
        At(kit, Nov(11, 11), Unarchive());

        var reports = kit.TickAt(Nov(11, 11, 1));

        Assert.Empty(reports);
        Assert.Empty(kit.Runs());
        Assert.Equal(0m, kit.Balance());
    }

    [Fact]
    public void CA35_the_first_occurrence_after_the_unarchive_runs_once_and_nothing_is_caught_up()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 11), Archive());
        kit.TickAt(Nov(9, 16, 1));
        kit.TickAt(Nov(10, 16, 1));
        At(kit, Nov(11, 11), Unarchive());
        kit.TickAt(Nov(11, 11, 1));

        var report = Assert.Single(kit.TickAt(Nov(11, 16, 1)));
        kit.TickAt(Nov(11, 16, 30));

        Assert.Equal((Nov(11, 16), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal([(Nov(11, 16), ScheduleRunOutcome.Succeeded)], RunsOf(kit));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void CA36_an_occurrence_due_before_a_short_archive_is_not_run_after_it()
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 16, 5), Archive());
        At(kit, Nov(9, 16, 30), Unarchive());

        var after = kit.TickAt(Nov(9, 16, 31));

        Assert.Empty(after);
        Assert.Empty(kit.Runs());
        Assert.Equal(0m, kit.Balance());

        var next = Assert.Single(kit.TickAt(Nov(10, 16, 1)));
        Assert.Equal((Nov(10, 16), ScheduleRunOutcome.Succeeded), (next.Occurrence, next.Outcome));
        Assert.Equal([(Nov(10, 16), ScheduleRunOutcome.Succeeded)], RunsOf(kit));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void CA37_a_company_archived_while_its_occurrence_is_prepared_gets_no_refused_record()
    {
        var input = new ArchivingInput();
        var kit = new SchedulingKit(inputs: [input]).WithStandardSchedule();
        input.Kernel = kit.Kernel;

        var reports = kit.TickAt(Nov(9, 16, 0, 30));

        Assert.True(input.Archived, "Test setup: the input must have archived the company.");
        Assert.DoesNotContain(reports, r => r.Outcome is ScheduleRunOutcome.Succeeded or ScheduleRunOutcome.Refused or ScheduleRunOutcome.Missed);
        Assert.Empty(kit.Runs());
        Assert.DoesNotContain(kit.Kernel.Log, e => e.Event is ScheduleRunRecorded);
        Assert.DoesNotContain(kit.Kernel.Audit, a => a.CommandName == "toy.deposit");
        Assert.Equal(0m, kit.Balance());
    }

    public static TheoryData<ScheduleRunOutcome> RecordedOutcomes() => [ScheduleRunOutcome.Missed, ScheduleRunOutcome.Refused];

    private static RecordScheduleRun RecordRun(ScheduleRunOutcome outcome, string code) => outcome == ScheduleRunOutcome.Refused
        ? new RecordScheduleRun(Guid.NewGuid(), code, Nov(9, 16), outcome, null, [ScheduleRunError.Of(new TypedError("toy.account-not-found", "No account."))])
        : new RecordScheduleRun(Guid.NewGuid(), code, Nov(9, 16), outcome, null, []);

    [Theory]
    [MemberData(nameof(RecordedOutcomes))]
    public void CA37a_a_run_recorded_by_the_scheduler_in_an_archived_company_is_accepted_and_saves_nothing(ScheduleRunOutcome outcome)
    {
        // The scheduler read the company as not archived, then the archive committed before its schedule.record-run: the
        // command reads the archive record itself, so no run is written into the archived company.
        var kit = new SchedulingKit().WithStandardSchedule();
        At(kit, Nov(9, 11), Archive());
        kit.Clock.Now = Nov(9, 16, 0, 30);
        var (log, versions) = (kit.Kernel.Log.Count, kit.Kernel.RecordVersions.Count);

        var result = kit.Kernel.Execute(new CommandContext(Tenant, Company, ScheduleRunner.SystemActor), CommandPlan.Of(RecordRun(outcome, Code)));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Code)));
        Assert.Empty(result.Errors);
        Assert.Empty(kit.Runs());
        Assert.DoesNotContain(kit.Kernel.Log, e => e.Event is ScheduleRunRecorded);
        Assert.Equal((log, versions), (kit.Kernel.Log.Count, kit.Kernel.RecordVersions.Count));
    }

    [Theory]
    [MemberData(nameof(RecordedOutcomes))]
    public void CA37a_control_the_same_run_in_a_company_that_is_not_archived_is_recorded(ScheduleRunOutcome outcome)
    {
        var kit = new SchedulingKit().WithStandardSchedule().GivenAs(InB, NewSchedule(code: "other-deposit"));
        At(kit, Nov(9, 11), Archive());
        kit.Clock.Now = Nov(9, 16, 0, 30);

        var result = kit.Kernel.Execute(new CommandContext(Tenant, ArchiveToys.B, ScheduleRunner.SystemActor), CommandPlan.Of(RecordRun(outcome, "other-deposit")));

        Assert.True(result.Committed && result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Code)));
        var ofB = kit.Kernel.Log.Where(e => e.Stream == Schedules.Runs(ArchiveToys.B, "other-deposit")).Select(e => e.Event).OfType<ScheduleRunRecorded>().Select(r => (r.Occurrence, r.Outcome)).ToArray();
        Assert.Equal([(Nov(9, 16), outcome)], ofB);
    }

    [Fact]
    public void CA38_a_waiting_occurrence_approved_after_the_unarchive_runs_and_is_refused_while_archived()
    {
        var kit = new SchedulingKit();
        var admin = TestContexts.Default with { SignedInAt = kit.Clock.Now };
        var agent = new Actor("agent-1", ActorKind.Agent);
        kit.Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"))
            .GivenAs(admin, new UpdatePolicy(Guid.NewGuid(), [new PolicyRule("deposits", ActorKind.Agent, "toy.deposit", AutonomyLevel.ApprovalRequired)]))
            .GivenAs(TestContexts.AgentForUser with { Actor = agent }, NewSchedule());
        var monday = Nov(9, 16);
        kit.TickAt(monday);
        Assert.Equal([(monday, ScheduleRunOutcome.AwaitingApproval)], RunsOf(kit));
        var approval = Approvals.Id(Tenant, Company, Schedules.PlanId(Tenant, Company, Code, monday));
        var ben = new Actor("ben", ActorKind.Person);

        At(kit, Nov(10, 11), Archive());
        kit.Clock.Now = Nov(10, 12);
        var onDay2 = kit.Kernel.Execute(TestContexts.Default with { Actor = ben, SignedInAt = kit.Clock.Now }, CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), approval)));

        Assert.False(onDay2.Committed);
        var error = Assert.Single(onDay2.Errors);
        Assert.Equal((CompanyArchiveErrorCodes.Archived, "approval.approve"), (error.Code, error.Args?["command"]));
        Assert.Equal(0m, kit.Balance());

        At(kit, Nov(11, 11), Unarchive());
        kit.Clock.Now = Nov(11, 12);
        var onDay3 = kit.Kernel.Execute(TestContexts.Default with { Actor = ben, SignedInAt = kit.Clock.Now }, CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), approval)));

        Assert.True(onDay3.Committed, string.Join("; ", onDay3.Errors.Select(e => e.Code)));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public void CA39_another_companys_schedule_runs_as_before_in_the_same_tick()
    {
        var kit = new SchedulingKit().WithStandardSchedule().GivenAs(InB, NewSchedule(code: "other-deposit"));
        At(kit, Nov(9, 11), Archive());

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal((ArchiveToys.B, "other-deposit", Nov(9, 16), ScheduleRunOutcome.Succeeded), (report.Company, report.Code, report.Occurrence, report.Outcome));
        var ofB = kit.Kernel.Log.Where(e => e.Stream == Schedules.Runs(ArchiveToys.B, "other-deposit")).Select(e => e.Event).OfType<ScheduleRunRecorded>().Select(r => (r.Occurrence, r.Outcome)).ToArray();
        Assert.Equal([(Nov(9, 16), ScheduleRunOutcome.Succeeded)], ofB);
        Assert.Empty(kit.Runs());
        Assert.Equal(10m, kit.Balance());
    }

    public static TheoryData<string> ScheduleCommands() => ["schedule.create", "schedule.pause", "schedule.resume"];

    [Theory]
    [MemberData(nameof(ScheduleCommands))]
    public void CA40_schedule_commands_in_an_archived_company_are_refused(string command)
    {
        var kit = new SchedulingKit().WithStandardSchedule();
        if (command == "schedule.resume")
        {
            kit.Given(new PauseSchedule(Guid.NewGuid(), Code));
        }

        At(kit, Nov(9, 11), Archive());
        Command step = command switch
        {
            "schedule.create" => NewSchedule(code: "another"),
            "schedule.pause" => new PauseSchedule(Guid.NewGuid(), Code),
            _ => new ResumeSchedule(Guid.NewGuid(), Code),
        };

        var result = kit.Kernel.Execute(TestContexts.Default, CommandPlan.Of(step));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((CompanyArchiveErrorCodes.Archived, command), (error.Code, error.Args?["command"]));
        Assert.Equal(command != "schedule.resume", kit.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Enabled);
        Assert.Null(kit.Kernel.State<ScheduleState>(Schedules.Record(Company, "another")));
    }

    /// <summary>An input that archives the schedule's company while its occurrence is prepared (a person pressing Archive mid-run).</summary>
    private sealed class ArchivingInput : IScheduledInput
    {
        public InMemoryKernel? Kernel { get; set; }

        public bool Archived { get; private set; }

        public string Command => "toy.deposit";

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            if (!Archived && Kernel is not null)
            {
                var archived = Kernel.Execute(TestContexts.Default, CommandPlan.Of(new ArchiveCompany(Guid.NewGuid())));
                Archived = archived.Committed;
            }

            return Task.FromResult(new ScheduledInputResult(request.Command, []));
        }
    }
}
