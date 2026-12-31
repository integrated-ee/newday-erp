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

    [Fact]
    public void SP22_a_schedule_does_not_restore_it()
    {
        // [SCENARIO] SP22: off, then on; the schedule would restore version 1, off.
        var kit = new SchedulingKit();
        kit.GivenAs(
            TestContexts.SignedIn(kit.Clock.Now),
            new SetSecondPerson(Guid.NewGuid(), false),
            new SetSecondPerson(Guid.NewGuid(), true),
            new OpenAccount(Guid.NewGuid(), "A1", "Account A1"),
            NewSchedule([new ScheduledStep("record.restore-version", Json($$"""{"record":"{{TheRecord}}","version":1}"""))]));

        var report = Assert.Single(kit.TickAt(Nov(9, 16, 0, 30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Equal(PolicyErrorCodes.RestoreThroughUpdate, Assert.Single(report.Errors).Code);
        Assert.Equal(PolicyErrorCodes.RestoreThroughUpdate, Assert.Single(Assert.Single(kit.Runs()).Errors).Code);
        Assert.Equal(new SecondPersonState(true), kit.Kernel.State<SecondPersonState>(TheRecord));
        Assert.Equal(2, kit.Kernel.RecordVersions.Count(v => v.Record == TheRecord));
    }
}
