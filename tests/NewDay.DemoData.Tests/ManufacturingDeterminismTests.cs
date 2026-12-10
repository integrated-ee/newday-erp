using System.Collections.Concurrent;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD113 (memory) and DD120 (memory) on the small manufacturing run (docs/specs/demo-data.md 1.2, 2.5, 4b.6, 9.10): the
/// planning read gives the same proposals under <c>--parallel 1</c> and <c>8</c>; a run cancelled after an MRP day's stock
/// stage resumes from the stored sets and ends with the same fingerprints.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingDeterminismTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Baseline => fixture.Run.AssertComplete();

    [Fact]
    public async Task DD113_parallel_1_and_parallel_8_with_reordered_waves_give_equal_fingerprints_and_equal_saved_sets()
    {
        // [SCENARIO] DD113, memory: two fresh kernels.
        var reordered = 0;
        var random = new Random(583);
        IReadOnlyList<DemoPlan> Shuffle(IReadOnlyList<DemoPlan> wave)
        {
            Assert.DoesNotContain(wave, p => p.Lane == Trading.StockLane && wave.Count > 1);
            var copy = wave.ToArray();
            random.Shuffle(copy);
            if (!copy.SequenceEqual(wave))
            {
                Interlocked.Increment(ref reordered);
            }

            return copy;
        }

        var one = (await Demo.RunAsync(Manufacturing.SmallRun(parallel: 1))).AssertComplete();
        var eight = (await Demo.RunAsync(Manufacturing.SmallRun(parallel: 8), permuteWave: Shuffle)).AssertComplete();

        Assert.True(reordered > 0, "No wave of two or more plans was reordered.");
        Assert.Equal(one.Report.Fingerprints, eight.Report.Fingerprints);
        Assert.Equal(Baseline.Report.Fingerprints, one.Report.Fingerprints);

        // The saved sets (what the reads returned) are equal command for command.
        static string[] Sets(RecordedRun run) => run.CommandsNamed("planning.save-proposals").Select(s => Demo.Canonical(s)).ToArray();
        Assert.Equal(Sets(Baseline), Sets(one));
        Assert.Equal(Sets(Baseline), Sets(eight));
        Assert.NotEmpty(Sets(one));

        // The production costing worker's batches do not depend on the interleaving.
        static string[] Costing(RecordedRun run) => Manufacturing.CostingAudit(run).Select(a => $"{a.CommandId:N} {string.Join(",", a.Numbers.Select(n => n.Value))}").ToArray();
        Assert.Equal(Costing(one), Costing(eight));
    }

    [Fact]
    public async Task DD120_a_run_cancelled_after_the_stock_stage_of_Monday_12_October_resumes_from_the_stored_sets()
    {
        // [SCENARIO] DD120, memory. The baseline names the last stock plan of Mon 12 Oct (the plans are the same on every run).
        Assert.Equal(DayOfWeek.Monday, Manufacturing.CancelDay.DayOfWeek);
        Assert.Contains(Baseline.Plans, p => p.BusinessDate == Manufacturing.CancelDay && p.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals"));

        var run = await CancelAndResumeAsync(Manufacturing.CancelDay);
        Assert.Contains(Manufacturing.SetId(Manufacturing.CancelDay), run.SetsFirst);
        AssertResumedLikeTheBaseline(run);

        // [SCENARIO] DD120: the rerun reads no planning.proposals for 1 Sep to 12 Oct; it reads each later MRP day once.
        AssertReads(MrpDays(d => d <= Manufacturing.CancelDay), run.FirstReads, "the first run");
        Assert.DoesNotContain(run.ResumeReads, d => d <= Manufacturing.CancelDay);
        AssertReads(MrpDays(d => d > Manufacturing.CancelDay), run.ResumeReads, "the resumed run");
    }

    [Fact]
    public async Task DD120_an_empty_MRP_day_before_the_last_stored_set_is_skipped_without_a_read_on_resume()
    {
        // [SCENARIO] DD120 with DME29: an MRP day whose read had no proposals saved nothing; on resume an MRP day before the
        // last stored set that has no set is skipped without a read. Seed 583's small run has one: the first MRP day with no
        // saved set (Mon 7 Sep 2026 at the time of writing). The run is cancelled two stock days after the next MRP day
        // (which saved a set) and before the one after it.
        var (empty, next) = EmptyMrpDay();
        var following = Manufacturing.SmallMrpDays.First(d => d > next);
        Assert.Contains(Manufacturing.SetId(next), Sets(Baseline));
        var cancelDay = StockDays(d => d > next && d < following).ElementAt(1);

        var run = await CancelAndResumeAsync(cancelDay);
        Assert.Contains(Manufacturing.SetId(next), run.SetsFirst);
        Assert.DoesNotContain(Manufacturing.SetId(empty), run.SetsFirst);
        AssertResumedLikeTheBaseline(run);

        // The first run read the empty day (and found nothing); the resume does not read it, nor any day up to the cancellation.
        AssertReads(MrpDays(d => d <= cancelDay), run.FirstReads, "the first run");
        Assert.Contains(empty, run.FirstReads);
        Assert.DoesNotContain(empty, run.ResumeReads);
        Assert.DoesNotContain(run.ResumeReads, d => d <= cancelDay);
        AssertReads(MrpDays(d => d > cancelDay), run.ResumeReads, "the resumed run");
    }

    [Fact]
    public async Task DD120_a_run_cancelled_between_an_empty_MRP_day_and_the_next_MRP_day_resumes_to_the_same_fingerprints()
    {
        // [SCENARIO] DD120 / 2.6 (an idempotent rerun sends the same plans) with DME29 as amended (orchestrator's ruling, 7 Dec
        // 2026): on resume, any MRP day before the run's resume point (where the first run stopped) without a stored set is
        // skipped without a read; reading it again would see later state for an earlier day. Cancelled three stock days
        // after the empty MRP day, before the next MRP day, so the last stored set is the MRP day before the empty one.
        var (empty, next) = EmptyMrpDay();
        var lastSet = Manufacturing.SmallMrpDays.Last(d => d < empty);
        Assert.Contains(Manufacturing.SetId(lastSet), Sets(Baseline));
        var between = StockDays(d => d > empty && d < next);
        var cancelDay = between[Math.Min(2, between.Count - 1)];

        var run = await CancelAndResumeAsync(cancelDay);
        Assert.Contains(Manufacturing.SetId(lastSet), run.SetsFirst);
        Assert.DoesNotContain(Manufacturing.SetId(empty), run.SetsFirst);
        AssertResumedLikeTheBaseline(run);

        AssertReads(MrpDays(d => d <= cancelDay), run.FirstReads, "the first run");
        Assert.Contains(empty, run.FirstReads);
        Assert.DoesNotContain(empty, run.ResumeReads);
        Assert.DoesNotContain(run.ResumeReads, d => d <= cancelDay);
        AssertReads(MrpDays(d => d > cancelDay), run.ResumeReads, "the resumed run");
    }

    /// <summary>A run cancelled after the last stock plan of a day and run again on the same target, with the reads of each.</summary>
    private sealed record Resumed(
        RecordedRun First,
        RecordedRun Second,
        Guid[] CommittedFirst,
        string[] SetsFirst,
        DateOnly[] FirstReads,
        DateOnly[] ResumeReads);

    private async Task<Resumed> CancelAndResumeAsync(DateOnly cancelDay)
    {
        var lastStock = Trading.StockPlans(Baseline.Plans).Last(p => p.BusinessDate == cancelDay).Key;

        var target = new MemoryTarget();
        var firstReads = new ConcurrentQueue<DateOnly>();
        var resumeReads = new ConcurrentQueue<DateOnly>();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        DemoPlanInterceptor stop = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode == ExecutionMode.Execute && result.Committed && plan.Key == lastStock)
            {
                await cancel.CancelAsync();
            }

            return result;
        };

        var first = await Demo.RunAsync(
            Manufacturing.SmallRun(), target, stop, cancellationToken: cancel.Token,
            configure: s => s with { OnPlanningRead = firstReads.Enqueue });
        Assert.Equal(DemoRunStatus.Cancelled, first.Report.Status);
        Assert.DoesNotContain(first.Committed, s => s.Plan.BusinessDate > cancelDay);

        var second = (await Demo.RunAsync(
            Manufacturing.SmallRun(), target,
            configure: s => s with { OnPlanningRead = resumeReads.Enqueue })).AssertComplete();

        return new Resumed(
            first,
            second,
            first.Committed.Select(s => s.Plan.Plan.PlanId).ToArray(),
            Sets(first),
            firstReads.ToArray(),
            resumeReads.ToArray());
    }

    private void AssertResumedLikeTheBaseline(Resumed run)
    {
        var (first, second, committedFirst, setsFirst) = (run.First, run.Second, run.CommittedFirst, run.SetsFirst);

        // The rerun's plans up to there are duplicates, the save-and-accept plans included, rebuilt from the stored sets.
        Assert.Equal(committedFirst, second.Executions.Take(committedFirst.Length).Select(s => s.Plan.Plan.PlanId));
        Assert.All(second.Executions.Take(committedFirst.Length), s => Assert.True(s.Result.Duplicate, $"Plan {s.Plan.Key} was not a duplicate."));
        Assert.All(second.Executions.Skip(committedFirst.Length), s => Assert.False(s.Result.Duplicate, $"Plan {s.Plan.Key} came back as a duplicate."));
        var rebuilt = second.Executions.Take(committedFirst.Length).Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals")).ToArray();
        Assert.Equal(setsFirst.Length, rebuilt.Length);
        Assert.NotEmpty(first.Committed);

        // The rebuilt plans equal the first run's command for command, so no later state was read for an earlier day, and
        // the issue plans that follow use the order numbers of the stored results.
        Assert.Equal(
            Baseline.Plans.Select(p => Demo.Canonical(p.Plan.Commands)),
            second.Executions.Select(s => Demo.Canonical(s.Plan.Plan.Commands)));
        Assert.Equal(Baseline.Report.Fingerprints, second.Report.Fingerprints);
    }

    /// <summary>Each expected day read exactly once, and no other day (order free: lanes may interleave).</summary>
    private static void AssertReads(DateOnly[] expected, DateOnly[] actual, string run)
    {
        Assert.True(
            expected.SequenceEqual(actual.Order()),
            $"Expected {run} to read planning.proposals for [{Days(expected)}] once each, but it read [{Days(actual.Order())}].");
    }

    private static string Days(IEnumerable<DateOnly> days) => string.Join(", ", days.Select(Manufacturing.Iso));

    private static DateOnly[] MrpDays(Func<DateOnly, bool> where) => Manufacturing.SmallMrpDays.Where(where).Order().ToArray();

    private static string[] Sets(RecordedRun run) => run.CommandsNamed("planning.save-proposals").Select(s => s.Str("setId")).ToArray();

    private List<DateOnly> StockDays(Func<DateOnly, bool> where) =>
        Trading.StockPlans(Baseline.Plans).Select(p => p.BusinessDate).Where(where).Distinct().Order().ToList();

    /// <summary>The first MRP day of the baseline with no saved set (its read returned nothing, 4b.6 item 2), and the next MRP day.</summary>
    private (DateOnly Empty, DateOnly Next) EmptyMrpDay()
    {
        var saved = Sets(Baseline).ToHashSet(StringComparer.Ordinal);
        var empty = Manufacturing.SmallMrpDays.Where(d => !saved.Contains(Manufacturing.SetId(d))).ToArray();
        Assert.True(empty.Length > 0, "Seed 583's small run has no MRP day without a saved set; the empty-day cases need one.");
        var day = empty[0];
        Assert.NotEqual(Manufacturing.SmallMrpDays[0], day);
        var next = Manufacturing.SmallMrpDays.First(d => d > day);
        Assert.Contains(Manufacturing.SetId(next), saved);
        return (day, next);
    }
}
