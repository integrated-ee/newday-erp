using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD10, DD11 (memory half) and DD12 (docs/specs/demo-data.md 9.2), compared with the shared small run, which is itself
/// a run on a fresh kernel.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class DeterminismTests(SmallRunFixture fixture)
{
    private RecordedRun Baseline => fixture.Run.AssertComplete();

    [Fact]
    public async Task DD10_two_fresh_kernels_give_equal_fingerprints_and_reports_apart_from_timings()
    {
        // [SCENARIO] DD10: the small run on two fresh kernels.
        var second = (await Demo.RunAsync(Demo.SmallRun())).AssertComplete();

        AssertFingerprintsComplete(Baseline.Report.Fingerprints);
        Assert.Equal(Baseline.Report.Fingerprints, second.Report.Fingerprints);
        Assert.Equal(WithoutTimings(Baseline.Report), WithoutTimings(second.Report));
        Assert.Equal(Baseline.Plans.Select(p => p.Plan.PlanId), second.Plans.Select(p => p.Plan.PlanId));
    }

    [Fact]
    public async Task DD11_parallel_1_and_parallel_8_with_shuffled_and_reversed_waves_give_equal_fingerprints()
    {
        // [SCENARIO] DD11 on memory, with a real interleaving: --parallel 1 in the engine's order against --parallel 8 with
        // every wave shuffled (seeded) and with every wave reversed. Equal plan, ledger and state fingerprints, no lane overlap.
        var one = (await Demo.RunAsync(Demo.SmallRun(parallel: 1))).AssertComplete();

        var shuffled = new WaveLog(Shuffle(new Random(406)));
        var eightShuffled = (await Demo.RunAsync(Demo.SmallRun(parallel: 8), permuteWave: shuffled.Permute)).AssertComplete();
        var reversed = new WaveLog(wave => wave.Reverse().ToArray());
        var eightReversed = (await Demo.RunAsync(Demo.SmallRun(parallel: 8), permuteWave: reversed.Permute)).AssertComplete();

        foreach (var log in new[] { shuffled, reversed })
        {
            Assert.True(log.Changed > 0, "No wave of more than one plan was reordered, so the run proved nothing about interleaving.");
        }

        AssertFingerprintsComplete(one.Report.Fingerprints);
        Assert.Equal(one.Report.Fingerprints, eightShuffled.Report.Fingerprints);
        Assert.Equal(one.Report.Fingerprints, eightReversed.Report.Fingerprints);
        Assert.Equal(Baseline.Report.Fingerprints, one.Report.Fingerprints);
        foreach (var run in new[] { one, eightShuffled, eightReversed })
        {
            Assert.NotEqual("demo.lane-overlap", run.Report.Error?.Code);
        }

        // The same numbers end up on the same documents whatever the interleaving.
        Assert.Equal(Numbers(one), Numbers(eightShuffled));
        Assert.Equal(Numbers(one), Numbers(eightReversed));
    }

    /// <summary>Wraps a permutation, counting the waves it really reordered.</summary>
    private sealed class WaveLog(Func<IReadOnlyList<DemoPlan>, IReadOnlyList<DemoPlan>> permute)
    {
        private int _changed;

        public int Changed => _changed;

        public IReadOnlyList<DemoPlan> Permute(IReadOnlyList<DemoPlan> wave)
        {
            var result = permute(wave);
            if (!result.Select(p => p.Key).SequenceEqual(wave.Select(p => p.Key)))
            {
                Interlocked.Increment(ref _changed);
            }

            return result;
        }
    }

    private static Func<IReadOnlyList<DemoPlan>, IReadOnlyList<DemoPlan>> Shuffle(Random random) => wave =>
    {
        var list = wave.ToArray();
        lock (random)
        {
            random.Shuffle(list);
        }

        return list;
    };

    [Fact]
    public async Task DD12_another_seed_and_name_give_other_fingerprints_and_names_and_every_quota_still_holds()
    {
        // [SCENARIO] DD12: seed 407 and another company name.
        var other = (await Demo.RunAsync(Demo.SmallRun(seed: 407, companyName: "Teine Testimise OÜ"))).AssertComplete();

        var a = Baseline.Report.Fingerprints!;
        var b = other.Report.Fingerprints!;
        Assert.NotEqual(a.Plan, b.Plan);
        Assert.NotEqual(a.Ledger, b.Ledger);
        Assert.NotEqual(a.State, b.State);
        Assert.NotEqual(DemoIds.Company(Demo.CompanyName), DemoIds.Company("Teine Testimise OÜ"));
        Assert.Equal(new CompanyId(DemoIds.Company("Teine Testimise OÜ")), other.Report.Company);

        var namesA = SmallScale.ExternalCustomers(Baseline).Select(c => c.Str("name")).ToHashSet();
        var namesB = SmallScale.ExternalCustomers(other).Select(c => c.Str("name")).ToHashSet();
        Assert.False(namesA.SetEquals(namesB), "Seed 407 drew the same customer names as seed 406.");

        SmallScale.All(other);
    }

    internal static void AssertFingerprintsComplete(DemoFingerprints? fingerprints)
    {
        Assert.NotNull(fingerprints);
        foreach (var value in new[] { fingerprints.Plan, fingerprints.Ledger, fingerprints.State })
        {
            Assert.NotNull(value);
            Assert.Matches("^[0-9a-f]{64}$", value);
        }

        Assert.Equal(3, new[] { fingerprints.Plan, fingerprints.Ledger, fingerprints.State }.Distinct().Count());
    }

    /// <summary>The report's JSON without its <c>timings</c>.</summary>
    internal static string WithoutTimings(DemoRunReport report)
    {
        var json = JsonNode.Parse(report.ToJson())!.AsObject();
        Assert.True(json.ContainsKey("timings"), "The report has no timings.");
        json.Remove("timings");
        return json.ToJsonString();
    }

    /// <summary>Every number drawn, by the command that drew it.</summary>
    private static string Numbers(RecordedRun run) => Demo.Canonical(run.Committed
        .SelectMany(s => s.Result.Steps.Select(step => new { command = step.Command.CommandId, numbers = step.Numbers }))
        .Where(x => x.numbers.Count > 0)
        .OrderBy(x => x.command)
        .ToArray());
}

/// <summary>DD13: a run whose Today is a Tuesday in the middle of a month (docs/specs/demo-data.md 2.4, 9.2).</summary>
public sealed class TodayMidMonthTests
{
    private static readonly DateOnly Tuesday = new(2026, 11, 17);

    [Fact]
    public async Task DD13_nothing_is_dated_after_Today_and_Today_s_statement_and_week_are_left_open()
    {
        // [SCENARIO] DD13: Today 2026-11-17 → Start 2026-08-01.
        var run = (await Demo.RunAsync(Demo.SmallRun(today: Tuesday))).AssertComplete();
        Assert.Equal(new DateOnly(2026, 8, 1), run.Report.Start);

        var time = run.Events("project-entry.time-recorded");
        var dates = time.Select(e => e.Date("date")).ToArray();
        Assert.Equal(Tuesday, dates.Max());
        Assert.True(dates.Min() >= run.Report.Start);
        Assert.DoesNotContain(dates, d => !Demo.IsWorkingDay(d));
        Assert.DoesNotContain(new DateOnly(2026, 8, 20), dates);

        Assert.All(run.Kernel.Journal, p => Assert.True(p.Entry.PostingDate <= Tuesday, $"Entry {p.Sequence} posts on {p.Entry.PostingDate}."));
        Assert.All(run.Events("sales.invoice-posted"), e => Assert.True(e.Date("postingDate") <= Tuesday && e.Date("documentDate") <= Tuesday));
        Assert.All(run.Events("purchase.invoice-posted"), e => Assert.True(e.Date("postingDate") <= Tuesday && e.Date("documentDate") <= Tuesday));
        Assert.All(run.Events("project-entry.expense-recorded"), e => Assert.True(e.Date("date") <= Tuesday));
        Assert.All(run.Plans, p => Assert.True(p.BusinessDate <= Tuesday, $"Plan {p.Key} is of {p.BusinessDate}."));

        // Today's bank movements arrive the next morning: the last statement is Monday 16 Nov's.
        Assert.Equal(new DateOnly(2026, 11, 16), run.Events("bank.statement-imported").Max(e => e.Date("toDate")));

        // Monday 16 Nov approves the week of 9 Nov; the week of 16 Nov is not approved.
        var approved = run.Events("project-entry.approved").Select(e => e.Id("entryId")).ToHashSet();
        var thisWeek = time.Where(e => e.Date("date") >= new DateOnly(2026, 11, 16)).ToArray();
        Assert.NotEmpty(thisWeek);
        Assert.DoesNotContain(thisWeek, e => approved.Contains(e.Id("entryId")));
        var lastWeek = time.Where(e => e.Date("date") >= new DateOnly(2026, 11, 9) && e.Date("date") <= new DateOnly(2026, 11, 13) && e.Str("projectCode") != "INTERNAL").ToArray();
        Assert.NotEmpty(lastWeek);
        Assert.All(lastWeek, e => Assert.Contains(e.Id("entryId"), approved));
    }
}

/// <summary>DD17: <c>--check-simulate</c> in the first month of the small run (docs/specs/demo-data.md 9.2; design rule 3).</summary>
public sealed class CheckSimulateTests
{
    private static readonly DateOnly October = new(2026, 10, 1);

    [Fact]
    public async Task DD17_every_plan_is_simulated_first_and_the_simulation_equals_the_execution_and_writes_nothing()
    {
        // [SCENARIO] DD17: the first month (September 2026) with --check-simulate; the run is cancelled at October.
        using var cancel = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        DemoPlanInterceptor stopAtOctober = async (plan, mode, next, ct) =>
        {
            if (plan.Stage != DemoStage.Setup && plan.BusinessDate >= October)
            {
                await cancel.CancelAsync();
            }

            return await next(plan, mode, ct);
        };

        var run = await Demo.RunAsync(Demo.SmallRun(checkSimulate: true), intercept: stopAtOctober, cancellationToken: cancel.Token);

        Assert.Equal(DemoRunStatus.Cancelled, run.Report.Status);
        var executed = run.Executions.Where(s => s.Result.Committed && !s.Result.Duplicate).ToArray();
        Assert.Contains(executed, s => s.Plan.Stage == DemoStage.People);
        Assert.Contains(executed, s => s.Plan.Stage == DemoStage.Bank);
        Assert.Contains(executed, s => s.Plan.Stage == DemoStage.Close);
        foreach (var execution in executed)
        {
            var simulation = run.Sends.LastOrDefault(s => s.Mode == ExecutionMode.Simulate && s.Index < execution.Index && s.Plan.Plan.PlanId == execution.Plan.Plan.PlanId);
            Assert.True(simulation is not null, $"Plan {execution.Plan.Key} was executed without a simulation.");
            Assert.Equal(Demo.Canonical(execution.Plan.Plan.Commands), Demo.Canonical(simulation.Plan.Plan.Commands));
            Assert.Equal(ExecutionMode.Simulate, simulation.Result.Mode);
            Assert.False(simulation.Result.Committed);
            Assert.True(simulation.Result.Succeeded, $"The simulation of {execution.Plan.Key} was refused: {Demo.Canonical(simulation.Result.Errors)}");
            Assert.Equal(Outcome(execution.Result), Outcome(simulation.Result));
            Assert.Equal(simulation.Before, simulation.After);
        }
    }

    [Fact]
    public async Task DD17_a_simulation_that_differs_from_the_execution_stops_the_run_before_that_plan_executes()
    {
        // A plausible wrong implementation simulates and ignores the result. Here one simulation loses an event.
        Guid? tampered = null;
        DemoPlanInterceptor dropAnEvent = async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode == ExecutionMode.Simulate && tampered is null && plan.Stage == DemoStage.People && result.Steps.Count > 0 && result.Steps[0].Events.Count > 0)
            {
                tampered = plan.Plan.PlanId;
                return result with { Steps = [result.Steps[0] with { Events = result.Steps[0].Events.Skip(1).ToArray() }, .. result.Steps.Skip(1)] };
            }

            return result;
        };

        var run = await Demo.RunAsync(Demo.SmallRun(checkSimulate: true), intercept: dropAnEvent);

        Assert.NotNull(tampered);
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        Assert.NotNull(run.Report.Error);
        Assert.DoesNotContain(run.Executions, s => s.Plan.Plan.PlanId == tampered);
        Assert.DoesNotContain(run.Kernel.Audit, a => a.PlanId == tampered);
    }

    /// <summary>What must be equal between a simulation and its execution: events, journal entries and numbers, per step.</summary>
    private static string Outcome(ExecutionResult result) => Demo.Canonical(result.Steps.Select(s => new
    {
        command = Demo.ContractName(s.Command),
        id = s.Command.CommandId,
        events = s.Events,
        entries = s.JournalEntries,
        numbers = s.Numbers,
        errors = s.Errors,
    }).ToArray());
}
