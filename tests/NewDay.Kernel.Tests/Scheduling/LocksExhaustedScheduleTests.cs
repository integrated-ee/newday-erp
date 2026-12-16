using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// docs/specs/slice-4/period-close.md decision 18 (#318, reviewer M1): <c>kernel.locks-exhausted</c> is a condition of
/// that moment, "as with a conflict", and its refusal is not stored, so a retry with the same ids runs again. The
/// schedule runner records a typed refusal for good (a Refused run ends the occurrence), so for this answer it must
/// record nothing and leave the occurrence due for the next tick, as it does when the kernel throws (currencies.md §2).
/// The standard schedule deposits 10 into toy account A1 at 17:00 Berlin (16:00Z) on weekdays, created Monday 9 Nov 2026.
/// </summary>
public sealed class LocksExhaustedScheduleTests
{
    private static bool DepositsInto(CommandPlan plan, string account) => plan.Commands.OfType<Deposit>().Any(d => d.AccountNo == account);

    /// <summary>One tick of <paramref name="runner"/>: what it returned, or what the tick's exception carries for the schedules that did not fail.</summary>
    private static async Task<IReadOnlyList<ScheduleRunReport>> TickAsync(ScheduleRunner runner)
    {
        try
        {
            return await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken);
        }
        catch (ScheduleRunException e)
        {
            return e.Reports;
        }
    }

    [Fact]
    public async Task A_locks_exhausted_occurrence_is_not_recorded_refused_and_runs_on_the_next_tick()
    {
        // [SCENARIO] The 16:00Z occurrence's plan is answered kernel.locks-exhausted once. The tick records nothing for it
        // (no Refused run, no Missed run; the deposit did not happen); at the next tick it is still due and runs: one
        // Succeeded run for 16:00Z under the same plan id the refused attempt had, and the deposit is made once.
        var kit = new SchedulingKit().WithStandardSchedule();
        var kernel = new LocksExhaustedKernel(kit.Kernel, p => DepositsInto(p, "A1"));
        var runner = new ScheduleRunner(kernel, kit.Catalog, kit.Kernel, kit.Kernel, kit.Principals, kit.Clock);

        kit.Clock.Now = Nov(9, 16, 0, 30);
        var first = await TickAsync(runner);

        var refusedPlan = Assert.Single(kernel.Refused); // Test setup: the occurrence was answered locks-exhausted.
        Assert.DoesNotContain(first, r => r.Code == Code && r.Outcome != ScheduleRunOutcome.Succeeded);
        Assert.Empty(kit.Runs());
        Assert.DoesNotContain(kit.Kernel.Log, e => e.Stream == Schedules.Runs(Company, Code));
        Assert.Equal(0m, kit.Balance());

        kit.Clock.Now = Nov(9, 16, 5);
        var report = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded, (Guid?)refusedPlan), (report.Occurrence, report.Outcome, report.PlanId));
        var run = Assert.Single(kit.Runs());
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (run.Occurrence, run.Outcome));
        Assert.Equal(10m, kit.Balance());
    }

    [Fact]
    public async Task Repeated_locks_exhausted_answers_never_record_a_refusal_and_other_schedules_still_run()
    {
        // [SCENARIO] Two schedules due at 16:00Z: the standard one (A1) is answered kernel.locks-exhausted on two ticks in a
        // row, the other (A2, 5) is not. The other runs and records Succeeded on the first tick; the standard one records
        // nothing on either tick and runs on the third, once.
        var kit = new SchedulingKit().WithStandardSchedule();
        kit.Given(new OpenAccount(Guid.NewGuid(), "A2", "Account A2"), NewSchedule([DepositStep("A2", "5")], code: "other"));
        var kernel = new LocksExhaustedKernel(kit.Kernel, p => DepositsInto(p, "A1"), times: 2);
        var runner = new ScheduleRunner(kernel, kit.Catalog, kit.Kernel, kit.Kernel, kit.Principals, kit.Clock);

        kit.Clock.Now = Nov(9, 16, 0, 30);
        var first = await TickAsync(runner);

        Assert.Single(kernel.Refused);
        var other = Assert.Single(first, r => r.Code == "other");
        Assert.Equal((Nov(9, 16), ScheduleRunOutcome.Succeeded), (other.Occurrence, other.Outcome));
        Assert.DoesNotContain(first, r => r.Code == Code);
        Assert.Equal(5m, kit.Balance("A2"));
        Assert.Empty(kit.Runs());

        kit.Clock.Now = Nov(9, 16, 2);
        var second = await TickAsync(runner);

        Assert.Equal(2, kernel.Refused.Count);
        Assert.Equal(kernel.Refused[0], kernel.Refused[1]); // A retry with the same ids (decision 18).
        Assert.DoesNotContain(second, r => r.Code == Code);
        Assert.Empty(kit.Runs());
        Assert.Equal(0m, kit.Balance());

        kit.Clock.Now = Nov(9, 16, 4);
        var third = Assert.Single(await runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken));

        Assert.Equal((Code, Nov(9, 16), ScheduleRunOutcome.Succeeded), (third.Code, third.Occurrence, third.Outcome));
        Assert.Equal(ScheduleRunOutcome.Succeeded, Assert.Single(kit.Runs()).Outcome);
        Assert.Equal(ScheduleRunOutcome.Succeeded, Assert.Single(kit.Runs("other")).Outcome);
        Assert.Equal((10m, 5m), (kit.Balance(), kit.Balance("A2")));
    }
}
