using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD85 (memory), DD83's second costing pass and DD95 on <c>memory</c> (docs/specs/demo-data.md 2.5, 2.6, 9.9): the serial
/// stock stage under <c>--parallel 8</c> with every wave reordered gives the fingerprints of <c>--parallel 1</c>; a rerun of
/// a complete run hands every stored event to the workers again and commits nothing; a run cancelled before a day's
/// costing pass resumes with the pass.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class TradingDeterminismTests(TradingRunFixture fixture)
{
    private RecordedRun Baseline => fixture.Run.AssertComplete();

    [Fact]
    public async Task DD85_parallel_1_and_parallel_8_with_reordered_waves_give_equal_fingerprints_and_the_stock_stage_is_serial()
    {
        // [SCENARIO] DD85, memory: two fresh kernels.
        var inFlight = 0;
        var stockOverlaps = new List<string>();
        var gate = new Lock();
        DemoPlanInterceptor watch = async (plan, mode, next, ct) =>
        {
            int now;
            lock (gate)
            {
                now = ++inFlight;
            }

            if (now > 1 && plan.Lane == Trading.StockLane)
            {
                lock (gate)
                {
                    stockOverlaps.Add(plan.Key);
                }
            }

            try
            {
                await Task.Yield();
                return await next(plan, mode, ct);
            }
            finally
            {
                lock (gate)
                {
                    inFlight--;
                }
            }
        };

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

        var one = (await Demo.RunAsync(Trading.SmallRun(parallel: 1))).AssertComplete();
        var eight = (await Demo.RunAsync(Trading.SmallRun(parallel: 8), intercept: watch, permuteWave: Shuffle)).AssertComplete();

        Assert.Empty(stockOverlaps);
        Assert.True(reordered > 0, "No wave of two or more plans was reordered.");
        Assert.Equal(one.Report.Fingerprints, eight.Report.Fingerprints);
        Assert.Equal(Baseline.Report.Fingerprints, one.Report.Fingerprints);
        Assert.NotEqual(DemoRunStatus.Failed, eight.Report.Status);
        Assert.NotEqual("demo.lane-overlap", eight.Report.Error?.Code);

        // The costing workers' derived ids and the CA numbers do not depend on the interleaving.
        static string[] Costing(RecordedRun run) => Trading.CostingAudit(run)
            .Select(a => $"{a.CommandId:N} {string.Join(",", a.Numbers.Select(n => n.Value))}").ToArray();
        Assert.Equal(Costing(one), Costing(eight));
        Assert.NotEmpty(Costing(one));
    }

    [Fact]
    public async Task DD95_DD83_a_run_cancelled_before_a_day_s_costing_pass_resumes_with_it_and_a_second_pass_commits_nothing()
    {
        // [SCENARIO] DD95: cancelled right after the stock stage of the 20th working day (Mon 28 Sep 2026), before that
        // day's costing pass. The baseline tells which stock plan is that day's last (the plans are the same on every run).
        var day20 = Demo.WorkingDays(Trading.Start, Trading.Today).ElementAt(19);
        Assert.Equal(new DateOnly(2026, 9, 28), day20);
        var lastStock = Trading.StockPlans(Baseline.Plans).Last(p => p.BusinessDate == day20).Key;
        var passInstant = Demo.Tallinn(day20, 14);
        Assert.Contains(Trading.CostingAudit(Baseline), a => a.CommittedAt == passInstant);

        var target = new MemoryTarget();
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        DemoPlanInterceptor stopAfterStock = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode == ExecutionMode.Execute && result.Committed && plan.Key == lastStock)
            {
                await cancel.CancelAsync();
            }

            return result;
        };

        var first = await Demo.RunAsync(Trading.SmallRun(), target, stopAfterStock, cancellationToken: cancel.Token);

        Assert.Equal(DemoRunStatus.Cancelled, first.Report.Status);
        Assert.Equal(lastStock, first.Committed[first.Committed.Count - 1].Plan.Key);
        Assert.DoesNotContain(Trading.CostingAudit(first), a => a.CommittedAt == passInstant);
        var committedFirst = first.Committed.Select(s => s.Plan.Plan.PlanId).ToArray();

        var second = (await Demo.RunAsync(Trading.SmallRun(), target)).AssertComplete();

        Assert.Equal(committedFirst, second.Executions.Take(committedFirst.Length).Select(s => s.Plan.Plan.PlanId));
        Assert.All(second.Executions.Take(committedFirst.Length), s => Assert.True(s.Result.Duplicate, $"Plan {s.Plan.Key} was not a duplicate."));
        Assert.All(second.Executions.Skip(committedFirst.Length), s => Assert.False(s.Result.Duplicate, $"Plan {s.Plan.Key} came back as a duplicate."));
        Assert.Contains(Trading.CostingAudit(second), a => a.CommittedAt == passInstant);
        Assert.Equal(Baseline.Report.Fingerprints, second.Report.Fingerprints);
        Assert.Equal(
            Trading.CostingAudit(Baseline).Select(a => a.CommandId).Order(),
            Trading.CostingAudit(second).Select(a => a.CommandId).Order());

        // [SCENARIO] DD83, second half: a second costing pass over the whole run (a rerun of the complete run hands every
        // stored event to the workers again) commits nothing, and every fingerprint is unchanged.
        var before = Counts.Of(target.Kernel);
        var third = (await Demo.RunAsync(Trading.SmallRun(), target)).AssertComplete();
        Assert.Equal(before, Counts.Of(target.Kernel));
        Assert.All(third.Executions, s => Assert.True(s.Result.Duplicate));
        Assert.Equal(second.Report.Fingerprints, third.Report.Fingerprints);
        Assert.True(third.Report.Verification?.Passed, "verify after the second pass did not pass.");
    }
}
