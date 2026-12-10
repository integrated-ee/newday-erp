using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md §1 (X1–X6): schedules are versioned records saved by the
/// kernel's schedule.* commands; a schedule runs as the principal who last saved it.
/// </summary>
public sealed class ScheduleCommandTests
{
    private static readonly StreamId Record = Schedules.Record(Company, Code);

    private static readonly CommandContext OtherPerson = TestContexts.Default with { Actor = new Actor("other-user", ActorKind.Person) };

    private static Scenario Modules() => Scenario.For(new ToyModule(), new SchedulerModule());

    private static ScheduleState State(InMemoryKernel kernel) =>
        kernel.State<ScheduleState>(Record) ?? throw new InvalidOperationException("The schedule record does not exist.");

    private static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    // --- X1 create ---------------------------------------------------------------------------------

    [Fact]
    public void X1_creating_a_schedule_saves_version_1_enabled_running_as_its_creator()
    {
        // [SCENARIO] X1: the record schedule/{company}:{code}, version 1, with the steps, the recurrence,
        // enabled, and the saving principal as the one it runs as. Simulate shows the same record.
        var result = Modules().When(NewSchedule());

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((Record, 1L), (saved.Record, saved.Version));
        var simulated = Assert.Single(result.Simulated.Records);
        Assert.Equal((Record, 1L), (simulated.Record, simulated.Version));

        var state = State(result.Kernel);
        Assert.Equal(Code, state.Code);
        Assert.Equal("Nightly deposit", state.Name);
        Assert.Equal(WeekdaysAt17Berlin, state.Recurrence);
        Assert.True(state.Enabled);
        Assert.Equal(Person, state.RunAs);
        Assert.Null(state.RunAsOnBehalfOf);
        var step = Assert.Single(state.Steps);
        Assert.Equal("toy.deposit", step.Command);
        Assert.True(JsonElement.DeepEquals(Json("""{"accountNo":"A1","amount":10}"""), step.Arguments), $"Arguments were {step.Arguments}.");
    }

    [Fact]
    public void X1_creating_a_schedule_stores_the_savers_granted_scopes_sorted()
    {
        // [SCENARIO] X1, X7, decision 14: the gateway puts the token's granted scopes in the context; the schedule keeps
        // them (sorted ordinally, so replay and simulate compare equal) and every run is checked against them.
        var result = Modules().As(WithScopes(TestContexts.Default, "toy.accounting", "setup.admin")).When(NewSchedule());

        Assert.Equal(new[] { "setup.admin", "toy.accounting" }, State(result.Kernel).Scopes);
        Assert.Equal(new[] { "setup.admin", "toy.accounting" }, Assert.IsType<ScheduleState>(Assert.Single(result.Simulated.Records).State).Scopes);
    }

    [Fact]
    public void X1_a_schedule_saved_in_process_without_a_token_has_no_stored_scopes() =>
        // [SCENARIO] Decision 14: a context without scopes (a seed, a test) stores none: no scope ceiling.
        Assert.Null(State(Modules().When(NewSchedule()).Kernel).Scopes);

    [Fact]
    public void X7_an_update_or_resume_stores_the_new_savers_scopes_and_a_pause_keeps_them()
    {
        var kit = new SchedulingKit().GivenAs(WithScopes(TestContexts.Default, "setup.admin", "toy.accounting"), NewSchedule());

        kit.GivenAs(WithScopes(TestContexts.AgentForUser, "setup.admin"), new UpdateSchedule(Guid.NewGuid(), Code, "Renamed", [DepositStep()], WeekdaysAt17Berlin));
        Assert.Equal(new[] { "setup.admin" }, State(kit.Kernel).Scopes);

        kit.GivenAs(WithScopes(OtherPerson, "toy.accounting"), new PauseSchedule(Guid.NewGuid(), Code));
        Assert.Equal(new[] { "setup.admin" }, State(kit.Kernel).Scopes);
        Assert.Equal(TestContexts.AgentForUser.Actor, State(kit.Kernel).RunAs);

        kit.GivenAs(WithScopes(OtherPerson, "toy.accounting", "setup.admin", "toy.reporting"), new ResumeSchedule(Guid.NewGuid(), Code));
        Assert.Equal(new[] { "setup.admin", "toy.accounting", "toy.reporting" }, State(kit.Kernel).Scopes);
        Assert.Equal(OtherPerson.Actor, State(kit.Kernel).RunAs);
    }

    [Fact]
    public void X7_resuming_in_process_clears_the_stored_scopes_with_the_new_saver() =>
        // [SCENARIO] The scopes always belong to whoever the schedule runs as; a token-less resume leaves none.
        Assert.Null(State(new SchedulingKit()
            .GivenAs(WithScopes(TestContexts.Default, "setup.admin"), NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code))
            .GivenAs(OtherPerson, new ResumeSchedule(Guid.NewGuid(), Code))
            .Kernel).Scopes);

    private static CommandContext WithScopes(CommandContext context, params string[] scopes) => context with { Scopes = scopes };

    [Fact]
    public void X1_a_schedule_can_be_created_paused() =>
        Assert.False(State(Modules().When(NewSchedule() with { Enabled = false }).Kernel).Enabled);

    [Fact]
    public void X1_an_agent_creating_a_schedule_makes_it_run_as_the_agent_for_its_person()
    {
        // [SCENARIO] Nobody schedules work as someone else: an agent's schedule runs as that agent, on behalf
        // of the person it acted for, so the agent's ceiling and the person's roles both apply at run time.
        var state = State(Modules().As(TestContexts.AgentForUser).When(NewSchedule()).Kernel);

        Assert.Equal(TestContexts.AgentForUser.Actor, state.RunAs);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, state.RunAsOnBehalfOf);
    }

    [Fact]
    public void X1_a_schedule_of_several_steps_keeps_them_in_order() =>
        Assert.Equal(
            new[] { "toy.open-account", "toy.deposit" },
            State(Modules().When(NewSchedule([new ScheduledStep("toy.open-account", Json("""{"accountNo":"B1","name":"B"}""")), DepositStep("B1")])).Kernel)
                .Steps.Select(s => s.Command).ToArray());

    // --- X2 validation -------------------------------------------------------------------------------

    [Theory]
    [InlineData("toy.nope")]
    [InlineData("")]
    public void X2_a_step_naming_no_installed_command_is_refused(string command) =>
        Modules()
            .When(NewSchedule([new ScheduledStep(command, Json("{}"))]))
            .ThenRefused(ScheduleErrorCodes.UnknownCommand, "steps[0].command");

    [Theory]
    [InlineData("schedule.pause")]
    [InlineData("schedule.create")]
    [InlineData("schedule.record-run")]
    [InlineData("period.open")]
    public void X2_a_step_naming_a_schedule_or_kernel_internal_command_is_refused(string command) =>
        // [SCENARIO] A schedule cannot manage schedules or forge run records, and only commands on the contract
        // surfaces (which the scope catalog can authorize) may be scheduled.
        Modules()
            .When(NewSchedule([new ScheduledStep(command, Json("""{"code":"x"}"""))]))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command");

    [Theory]
    [InlineData("""{"accountNo":"A1","amount":10,"colour":"red"}""")]
    [InlineData("""{"accountNo":"A1","amount":"ten"}""")]
    [InlineData("""{"accountNo":12,"amount":10}""")]
    [InlineData("""[1,2]""")]
    [InlineData("""null""")]
    public void X2_arguments_that_do_not_read_as_the_command_are_refused(string arguments)
    {
        // [SCENARIO] Arguments are decoded into the command type when the schedule is saved (strictly: unknown
        // members refused), so a typo surfaces now and not at 17:00 on a Friday.
        var result = Modules()
            .When(NewSchedule([new ScheduledStep("toy.deposit", Json(arguments))]))
            .ThenRefused(ScheduleErrorCodes.InvalidArguments);

        Assert.StartsWith("steps[0].arguments", Error(result, ScheduleErrorCodes.InvalidArguments).Field, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"accountNo":"A1"}""")]
    [InlineData("""{"amount":10}""")]
    [InlineData("""{}""")]
    public void X8_arguments_missing_a_required_member_are_refused_at_save(string arguments)
    {
        // [SCENARIO] X8, decision 19 (changes the earlier rule that missing members wait for run time): a step that
        // can never run is refused when it is saved, not every night at 17:00.
        var result = Modules()
            .When(NewSchedule([new ScheduledStep("toy.deposit", Json(arguments))]))
            .ThenRefused(ScheduleErrorCodes.StepInvalid);

        Assert.StartsWith("steps[0].arguments", Error(result, ScheduleErrorCodes.StepInvalid).Field, StringComparison.Ordinal);
        Assert.Null(result.Kernel.State<ScheduleState>(Record));
    }

    [Fact]
    public void X8_a_later_steps_missing_member_names_that_step() =>
        Modules()
            .When(NewSchedule([DepositStep(), new ScheduledStep("toy.open-account", Json("""{"accountNo":"B1"}"""))]))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[1].arguments");

    [Fact]
    public void X8_an_update_with_a_missing_member_is_refused_and_the_schedule_keeps_its_steps()
    {
        var result = Modules()
            .GivenExecuted(NewSchedule())
            .When(new UpdateSchedule(Guid.NewGuid(), Code, "Nightly deposit", [new ScheduledStep("toy.deposit", Json("""{"accountNo":"A1"}"""))], WeekdaysAt17Berlin))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");

        Assert.True(JsonElement.DeepEquals(Json("""{"accountNo":"A1","amount":10}"""), Assert.Single(State(result.Kernel).Steps).Arguments));
    }

    [Fact]
    public void X8_complete_arguments_are_saved() =>
        Modules().When(NewSchedule([new ScheduledStep("toy.open-account", Json("""{"accountNo":"B1","name":"B"}"""))])).ThenNoEvents();

    [Fact]
    public void X2_arguments_carrying_a_command_id_are_refused_on_that_member() =>
        // [SCENARIO] The scheduler derives a command id per occurrence; a fixed one would make every occurrence a duplicate of the first.
        Modules()
            .When(NewSchedule([new ScheduledStep("toy.deposit", Json("""{"commandId":"7f9c4b2e-0d1a-4c3b-9e8f-112233445566","accountNo":"A1","amount":10}"""))]))
            .ThenRefused(ScheduleErrorCodes.InvalidArguments, "steps[0].arguments.commandId");

    [Fact]
    public void X2_a_schedule_without_steps_is_refused() =>
        Modules().When(NewSchedule([])).ThenRefused(ScheduleErrorCodes.NoSteps, "steps");

    [Theory]
    [InlineData("61 * * * *")]
    [InlineData("* * * *")]
    [InlineData("0 0 * * * *")]
    [InlineData("every day")]
    [InlineData("")]
    public void X2_a_cron_that_is_not_a_5_field_expression_is_refused(string cron) =>
        Modules()
            .When(NewSchedule(recurrence: new Recurrence(cron, "Europe/Berlin")))
            .ThenRefused(ScheduleErrorCodes.InvalidRecurrence, "recurrence.cron");

    [Theory]
    [InlineData("Mars/Base")]
    [InlineData("")]
    [InlineData("W. Europe Standard Time")]
    [InlineData("FLE Standard Time")]
    [InlineData("Pacific Standard Time")]
    public void X2_an_unknown_or_windows_time_zone_is_refused(string zone) =>
        // [SCENARIO] X2, decision 20: IANA ids only, on every OS. .NET on Windows also resolves Windows ids, which a
        // Linux server does not know; a schedule saved on one would not run on the other.
        Modules()
            .When(NewSchedule(recurrence: new Recurrence("0 17 * * 1-5", zone)))
            .ThenRefused(ScheduleErrorCodes.InvalidTimeZone, "recurrence.timeZone");

    [Theory]
    [InlineData("Europe/Tallinn")]
    [InlineData("UTC")]
    [InlineData("America/New_York")]
    public void X2_iana_time_zones_are_accepted(string zone) =>
        Modules().When(NewSchedule(recurrence: new Recurrence("30 16 * * 1-5", zone))).ThenNoEvents();

    [Theory]
    [InlineData("ECB Rates")]
    [InlineData("Ecb-rates")]
    [InlineData("-rates")]
    [InlineData("")]
    [InlineData("a/b")]
    [InlineData("a:b")]
    public void X2_a_malformed_code_is_refused(string code) =>
        Modules().When(NewSchedule(code: code)).ThenRefused(ScheduleErrorCodes.CodeInvalid, "code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void X2_a_blank_name_is_refused(string name) =>
        Modules().When(NewSchedule() with { Name = name }).ThenRefused(ScheduleErrorCodes.NameRequired, "name");

    [Fact]
    public void X2_every_problem_is_reported_together_with_its_step_index() =>
        // [SCENARIO] X2: all problems at once, each on its own field; the second step's problem names steps[1].
        Modules()
            .When(new CreateSchedule(
                Guid.NewGuid(),
                "ECB Rates",
                " ",
                [DepositStep(), new ScheduledStep("toy.nope", Json("{}"))],
                new Recurrence("61 * * * *", "Mars/Base")))
            .ThenRefused(ScheduleErrorCodes.CodeInvalid, "code")
            .ThenRefused(ScheduleErrorCodes.NameRequired, "name")
            .ThenRefused(ScheduleErrorCodes.UnknownCommand, "steps[1].command")
            .ThenRefused(ScheduleErrorCodes.InvalidRecurrence, "recurrence.cron")
            .ThenRefused(ScheduleErrorCodes.InvalidTimeZone, "recurrence.timeZone");

    // --- X3 duplicate ----------------------------------------------------------------------------------

    [Fact]
    public void X3_a_second_schedule_with_the_same_code_is_refused() =>
        Modules().GivenExecuted(NewSchedule()).When(NewSchedule()).ThenRefused(ScheduleErrorCodes.Duplicate, "code");

    [Fact]
    public void X3_the_same_code_in_another_company_is_another_schedule()
    {
        var other = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };
        var kit = new SchedulingKit().Given(NewSchedule()).GivenAs(other, NewSchedule());

        Assert.NotNull(kit.Kernel.State<ScheduleState>(Schedules.Record(other.Company, Code)));
        Assert.NotNull(kit.Kernel.State<ScheduleState>(Record));
    }

    // --- X4 pause and resume -----------------------------------------------------------------------------

    [Fact]
    public void X4_pausing_saves_version_2_disabled_and_pausing_again_saves_nothing()
    {
        var create = NewSchedule();
        var paused = Modules().GivenExecuted(create).When(new PauseSchedule(Guid.NewGuid(), Code));

        Assert.Equal(2L, Assert.Single(paused.Executed.Records).Version);
        Assert.False(State(paused.Kernel).Enabled);

        var again = Modules().GivenExecuted(create, new PauseSchedule(Guid.NewGuid(), Code)).When(new PauseSchedule(Guid.NewGuid(), Code));
        Assert.True(again.Executed.Succeeded);
        Assert.Empty(again.Executed.Records);
    }

    [Fact]
    public void X4_resuming_by_another_person_saves_version_3_running_as_that_person()
    {
        // [SCENARIO] Resume = "set to ready": the schedule now runs as whoever resumed it.
        var kit = new SchedulingKit().Given(NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code));
        var resume = new ResumeSchedule(Guid.NewGuid(), Code);

        var simulated = kit.Kernel.Simulate(OtherPerson, CommandPlan.Of(resume));
        var executed = kit.Kernel.Execute(OtherPerson, CommandPlan.Of(resume));

        Assert.True(executed.Succeeded, string.Join("; ", executed.Errors.Select(e => e.Code)));
        Assert.Equal(3L, Assert.Single(simulated.Records).Version);
        Assert.Equal(3L, Assert.Single(executed.Records).Version);
        var state = State(kit.Kernel);
        Assert.True(state.Enabled);
        Assert.Equal(OtherPerson.Actor, state.RunAs);
    }

    [Fact]
    public void X4_resuming_an_enabled_schedule_saves_nothing() =>
        Assert.Empty(Modules().GivenExecuted(NewSchedule()).When(new ResumeSchedule(Guid.NewGuid(), Code)).Executed.Records);

    // --- X5 update ------------------------------------------------------------------------------------------

    [Fact]
    public void X5_an_update_by_an_agent_saves_a_new_version_running_as_the_agent_for_its_person()
    {
        var kit = new SchedulingKit().Given(NewSchedule());
        var update = new UpdateSchedule(Guid.NewGuid(), Code, "Morning deposit", [DepositStep(amount: "25")], new Recurrence("0 9 * * 1-5", "Europe/Berlin"));

        var result = kit.Kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(update));

        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Code)));
        Assert.Equal(2L, Assert.Single(result.Records).Version);
        var state = State(kit.Kernel);
        Assert.Equal("Morning deposit", state.Name);
        Assert.Equal(new Recurrence("0 9 * * 1-5", "Europe/Berlin"), state.Recurrence);
        Assert.True(JsonElement.DeepEquals(Json("""{"accountNo":"A1","amount":25}"""), Assert.Single(state.Steps).Arguments));
        Assert.True(state.Enabled, "An update keeps the schedule enabled.");
        Assert.Equal(TestContexts.AgentForUser.Actor, state.RunAs);
        Assert.Equal(TestContexts.AgentForUser.OnBehalfOf, state.RunAsOnBehalfOf);
    }

    [Fact]
    public void X5_an_update_keeps_a_paused_schedule_paused()
    {
        var kit = new SchedulingKit().Given(NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code));

        kit.Given(new UpdateSchedule(Guid.NewGuid(), Code, "Renamed", [DepositStep()], WeekdaysAt17Berlin));

        Assert.False(State(kit.Kernel).Enabled);
    }

    [Fact]
    public void X5_an_update_is_validated_like_a_creation() =>
        Modules()
            .GivenExecuted(NewSchedule())
            .When(new UpdateSchedule(Guid.NewGuid(), Code, "", [new ScheduledStep("toy.nope", Json("{}"))], new Recurrence("61 * * * *", "Europe/Berlin")))
            .ThenRefused(ScheduleErrorCodes.NameRequired, "name")
            .ThenRefused(ScheduleErrorCodes.UnknownCommand, "steps[0].command")
            .ThenRefused(ScheduleErrorCodes.InvalidRecurrence, "recurrence.cron");

    [Fact]
    public void X5_changing_a_schedule_that_does_not_exist_is_refused_suggesting_its_creation()
    {
        var updated = Modules().When(new UpdateSchedule(Guid.NewGuid(), Code, "x", [DepositStep()], WeekdaysAt17Berlin)).ThenRefused(ScheduleErrorCodes.NotFound, "code");
        Assert.Equal("schedule.create", Error(updated, ScheduleErrorCodes.NotFound).Suggestion?.Command);

        Modules().When(new PauseSchedule(Guid.NewGuid(), Code)).ThenRefused(ScheduleErrorCodes.NotFound, "code");
        Modules().When(new ResumeSchedule(Guid.NewGuid(), Code)).ThenRefused(ScheduleErrorCodes.NotFound, "code");
    }

    // --- X6 no generic restore ------------------------------------------------------------------------------

    [Fact]
    public void X6_record_restore_version_is_refused_for_schedules_suggesting_an_update()
    {
        // [SCENARIO] Restoring version 1 would make the schedule run as whoever saved version 1 again: a way to
        // run work as another principal. The history stays; the way back is schedule.update.
        var result = Modules()
            .GivenExecuted(NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code))
            .When(new RestoreRecordVersion(Guid.NewGuid(), Record.ToString(), 1))
            .ThenRefused(ScheduleErrorCodes.RestoreNotSupported, "record");

        Assert.Equal("schedule.update", Error(result, ScheduleErrorCodes.RestoreNotSupported).Suggestion?.Command);
        Assert.False(State(result.Kernel).Enabled);
    }

    [Fact]
    public void X6_every_save_is_kept_in_the_record_history_with_its_command()
    {
        var kit = new SchedulingKit().Given(NewSchedule(), new PauseSchedule(Guid.NewGuid(), Code));
        kit.GivenAs(OtherPerson, new ResumeSchedule(Guid.NewGuid(), Code));

        var versions = kit.Kernel.RecordVersions.Where(v => v.Record == Record).ToArray();

        Assert.Equal(new long[] { 1, 2, 3 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(
            new[] { "schedule.create", "schedule.pause", "schedule.resume" },
            versions.Select(v => kit.Kernel.Audit.Single(a => a.CommandId == v.CommandId).CommandName).ToArray());
    }
}
