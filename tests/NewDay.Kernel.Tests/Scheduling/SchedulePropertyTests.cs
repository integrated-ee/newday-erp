using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Scheduling.SchedulingKit;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>
/// The scheduler's invariant (spec §2, "a missed or repeated tick runs each occurrence exactly once"):
/// whatever the ticks, every occurrence since the schedule was enabled is recorded once, in order; the
/// work committed is exactly the recorded successes; and the event log replays to the same state.
/// </summary>
public sealed class SchedulePropertyTests
{
    private static readonly Recurrence Hourly = new("0 * * * *", "UTC");

    /// <summary>
    /// The occurrences a run record accounts for (decision 16): a Missed record covers Occurrence..Through, Count of
    /// them, every hour of the hourly schedule; any other record covers its one occurrence. Fails on a record whose
    /// Count and Through disagree.
    /// </summary>
    private static IEnumerable<DateTimeOffset> Covered(ScheduleRunRecorded run)
    {
        if (run.Outcome != ScheduleRunOutcome.Missed)
        {
            Assert.Equal((1, (DateTimeOffset?)null), (run.Count, run.Through));
            return [run.Occurrence];
        }

        Assert.True(run.Count >= 1, $"A Missed record covers at least one occurrence; got {run.Count}.");
        Assert.Equal(run.Occurrence.AddHours(run.Count - 1), run.Through);
        return Enumerable.Range(0, run.Count).Select(h => run.Occurrence.AddHours(h));
    }

    [Fact]
    public void Any_tick_sequence_records_every_occurrence_once_in_order_and_commits_only_the_recorded_successes() =>
        Gen.Int[0, 60 * 24 * 3].Array[1, 12].Sample(
            gaps =>
            {
                var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule(recurrence: Hourly));
                var now = Monday10;
                foreach (var gap in gaps)
                {
                    now = now.AddMinutes(gap);
                    kit.TickAt(now);
                    kit.TickAt(now); // a repeated tick at the same instant adds nothing
                }

                var runs = kit.Runs();
                var hours = (int)Math.Floor((now - Monday10).TotalHours);
                var expected = Enumerable.Range(1, hours).Select(h => Monday10.AddHours(h)).ToArray();
                Assert.Equal(expected, runs.SelectMany(Covered).ToArray());
                Assert.DoesNotContain(runs.Zip(runs.Skip(1)), pair => pair.First.Outcome == ScheduleRunOutcome.Missed && pair.Second.Outcome == ScheduleRunOutcome.Missed);

                var succeeded = runs.Count(r => r.Outcome == ScheduleRunOutcome.Succeeded);
                Assert.Equal(succeeded * 10m, kit.Balance());
                Assert.Equal(succeeded, kit.Kernel.Audit.Count(a => a.CommandName == "toy.deposit"));
                Assert.All(runs.Where(r => r.Outcome == ScheduleRunOutcome.Succeeded), r => Assert.Equal(Schedules.PlanId(Tenant, Company, Code, r.Occurrence), r.PlanId));
                Assert.DoesNotContain(runs, r => r.Outcome == ScheduleRunOutcome.Refused);

                ReplayAssert.RebuildsIdenticalState(kit.Kernel);
            },
            iter: 40);

    [Fact]
    public void X70_restarts_and_overlapping_workers_still_record_every_occurrence_exactly_once() =>
        // [SCENARIO] X70: each tick is served by the long-running runner, a freshly started one (a restart), or two
        // runners at once (a second worker), in any mix. None of them may repeat or lose an occurrence.
        Gen.Select(Gen.Int[0, 60 * 30], Gen.Int[0, 2]).Array[1, 15].Sample(
            ticks =>
            {
                var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule(recurrence: Hourly));
                var now = Monday10;
                foreach (var (gap, mode) in ticks)
                {
                    now = now.AddMinutes(gap);
                    kit.Clock.Now = now;
                    var ct = TestContext.Current.CancellationToken;
                    switch (mode)
                    {
                        case 0:
                            kit.Runner.RunDueAsync(Tenant, ct).GetAwaiter().GetResult();
                            break;
                        case 1:
                            kit.NewRunner().RunDueAsync(Tenant, ct).GetAwaiter().GetResult();
                            break;
                        default:
                            Task.WhenAll(kit.NewRunner().RunDueAsync(Tenant, ct), kit.NewRunner().RunDueAsync(Tenant, ct)).GetAwaiter().GetResult();
                            break;
                    }
                }

                var runs = kit.Runs();
                var hours = (int)Math.Floor((now - Monday10).TotalHours);
                Assert.Equal(Enumerable.Range(1, hours).Select(h => Monday10.AddHours(h)).ToArray(), runs.SelectMany(Covered).ToArray());
                var succeeded = runs.Count(r => r.Outcome == ScheduleRunOutcome.Succeeded);
                Assert.Equal(succeeded * 10m, kit.Balance());
                Assert.Equal(succeeded, kit.Kernel.Audit.Count(a => a.CommandName == "toy.deposit"));
                ReplayAssert.RebuildsIdenticalState(kit.Kernel);
            },
            iter: 30);

    [Fact]
    public void Each_tick_runs_at_most_one_occurrence_per_schedule_and_records_the_gap_before_it_once() =>
        Gen.Int[1, 60 * 24 * 3].Array[1, 10].Sample(
            gaps =>
            {
                var kit = new SchedulingKit().Given(new OpenAccount(Guid.NewGuid(), "A1", "A1"), NewSchedule(recurrence: Hourly));
                var now = Monday10;
                foreach (var gap in gaps)
                {
                    now = now.AddMinutes(gap);
                    var reports = kit.TickAt(now);
                    var ran = reports.Where(r => r.Outcome == ScheduleRunOutcome.Succeeded).ToArray();
                    Assert.True(ran.Length <= 1, $"A tick ran {ran.Length} occurrences of one schedule.");
                    var missed = reports.Count(r => r.Outcome == ScheduleRunOutcome.Missed);
                    Assert.True(missed <= 1, $"A tick wrote {missed} Missed records for one schedule; a gap is one record (decision 16).");
                    if (ran.Length == 1)
                    {
                        Assert.Equal(reports[^1], ran[0]);
                        Assert.All(reports.Take(reports.Count - 1), r => Assert.Equal(ScheduleRunOutcome.Missed, r.Outcome));
                    }
                }
            },
            iter: 40);
}
