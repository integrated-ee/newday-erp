using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// Spec docs/specs/second-person-setting.md SP4 and SP22 (#1107) for schedules: no schedule runs <c>policy.set-second-person</c>, and one
/// that restores the record does not set it back. The other actors are in <c>SecondPersonScenarios</c>.
/// </summary>
public sealed class SecondPersonScheduleTests
{
    private static readonly StreamId TheRecord = SecondPerson.Record(Company);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SP4_no_schedule_has_it_as_a_step(bool required)
    {
        // [SCENARIO] SP4
        var kit = new SchedulingKit();
        var plan = CommandPlan.Of(NewSchedule([new ScheduledStep("policy.set-second-person", Json($$"""{"required":{{(required ? "true" : "false")}}}"""))]));

        foreach (var result in new[] { kit.Kernel.Simulate(TestContexts.SignedIn(kit.Clock.Now), plan), kit.Kernel.Execute(TestContexts.SignedIn(kit.Clock.Now), plan) })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command", "signed-in-person"), (error.Code, error.Field, error.Rule));
        }

        Assert.Null(kit.Kernel.State<ScheduleState>(Schedules.Record(Company, Code)));
    }

    /// <summary>Off, then on: version 1 of the record says off.</summary>
    private static SchedulingKit OffThenOn()
    {
        var kit = new SchedulingKit();
        return kit.GivenAs(
            TestContexts.SignedIn(kit.Clock.Now),
            new SetSecondPerson(Guid.NewGuid(), false),
            new SetSecondPerson(Guid.NewGuid(), true),
            new OpenAccount(Guid.NewGuid(), "A1", "Account A1"));
    }

    private static ScheduledStep RestoreStep => new("record.restore-version", Json($$"""{"record":"{{TheRecord}}","version":1}"""));

    private static void AssertStillOn(SchedulingKit kit)
    {
        Assert.Equal(new SecondPersonState(true), kit.Kernel.State<SecondPersonState>(TheRecord));
        Assert.Equal(2, kit.Kernel.RecordVersions.Count(v => v.Record == TheRecord));
    }

    [Fact]
    public void SP22_a_schedule_that_would_restore_it_is_not_saved()
    {
        // [SCENARIO] SP22: no contract surface offers record.restore-version, so no schedule takes it.
        var kit = OffThenOn();
        var plan = CommandPlan.Of(NewSchedule([RestoreStep]));

        foreach (var result in new[] { kit.Kernel.Simulate(TestContexts.Default, plan), kit.Kernel.Execute(TestContexts.Default, plan) })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command"), (error.Code, error.Field));
        }

        Assert.Null(kit.Kernel.State<ScheduleState>(Schedules.Record(Company, Code)));
        AssertStillOn(kit);
    }

    [Fact]
    public void SP22_a_stored_schedule_that_would_restore_it_is_refused_when_it_fires()
    {
        // [SCENARIO] SP22: a schedule record that holds the step all the same, as an older version could have stored it.
        var kit = OffThenOn().Given(NewSchedule());
        var record = Schedules.Record(Company, Code);
        kit.Kernel.SeedRecord(record, kit.Kernel.State<ScheduleState>(record)! with { Steps = [RestoreStep] });

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal((ScheduleRunOutcome.Refused, Nov(9, 16)), (report.Outcome, report.Occurrence));
        Assert.Equal(PolicyErrorCodes.RestoreThroughUpdate, Assert.Single(report.Errors).Code);
        Assert.Equal(PolicyErrorCodes.RestoreThroughUpdate, Assert.Single(Assert.Single(kit.Runs()).Errors).Code);
        AssertStillOn(kit);
    }
}
