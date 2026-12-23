using System.Diagnostics;
using System.Globalization;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD61 and the timings of the report (docs/specs/demo-data.md 6). The 60-second budget is a performance test:
/// <c>NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.DemoData.Tests --filter "Category=Performance"</c>. The correctness
/// run reports the shared small run's timings and fails only at ten times the budget.
/// </summary>
[Collection(SmallRunGroup.Name)]
public sealed class SpeedTests(SmallRunFixture fixture, ITestOutputHelper output)
{
    [Fact]
    public void The_report_gives_time_per_lane_and_stage_throughput_and_the_slowest_ten_plans()
    {
        var report = fixture.Run.AssertComplete().Report;
        var timings = Assert.IsType<DemoTimings>(report.Timings);
        Report(report, timings.Total);

        Assert.True(timings.Total > TimeSpan.Zero);
        Assert.True(timings.Total < TimeSpan.FromMinutes(10), $"The small run took {timings.Total.TotalSeconds:0.0} s, ten times the DD61 budget.");
        Assert.Equal(report.Lanes.Select(l => l.Lane).Order(StringComparer.Ordinal), timings.Lanes.Select(l => l.Name).Order(StringComparer.Ordinal));
        Assert.Contains(timings.Lanes, l => l.Name == "people/1");
        Assert.Contains(timings.Lanes, l => l.Name == "bank");
        // Snapshot and Verify (#916) are timed after the stages; they are not counted as stages.
        Assert.True(timings.Stages.Count(s => s.Name is not ("Snapshot" or "Verify")) >= 5, "Fewer than five stages are timed.");
        Assert.InRange(timings.PlansPerSecond, double.Epsilon, double.MaxValue);
        Assert.True(timings.StepsPerSecond >= timings.PlansPerSecond);
        Assert.Equal(10, timings.SlowestPlans.Count);
        Assert.Equal(timings.SlowestPlans.OrderByDescending(p => p.Elapsed).Select(p => p.PlanKey), timings.SlowestPlans.Select(p => p.PlanKey));
        var keys = fixture.Run.Plans.Select(p => p.Key).ToHashSet();
        Assert.All(timings.SlowestPlans, p => Assert.Contains(p.PlanKey, keys));
        Assert.Equal(fixture.Run.Executions.Count, report.PlansSent);
        Assert.Equal(fixture.Run.Executions.Sum(s => s.Plan.Plan.Commands.Count), report.Steps);
    }

    private void Report(DemoRunReport report, TimeSpan elapsed) => Timing.Write(output, report, elapsed);
}

/// <summary>DD61, the budget: a fresh small run of its own, outside the shared run's group.</summary>
public sealed class SmallRunBudgetTests(ITestOutputHelper output)
{
    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD61_the_small_run_on_memory_takes_under_60_seconds()
    {
        // [SCENARIO] DD61: a fresh small run on memory, timed from the call to the report, setup included.
        var watch = Stopwatch.StartNew();
        var run = (await Demo.RunAsync(Demo.SmallRun())).AssertComplete();
        watch.Stop();

        Timing.Write(output, run.Report, watch.Elapsed);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(60), $"The small run took {watch.Elapsed.TotalSeconds:0.0} s.");
    }
}

/// <summary>Writes a run's timings to the test output.</summary>
internal static class Timing
{
    public static void Write(ITestOutputHelper output, DemoRunReport report, TimeSpan elapsed)
    {
        var t = report.Timings;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"DD61 small run on memory: {elapsed.TotalSeconds:0.00} s, {report.PlansSent} plans, {report.Steps} steps"));
        if (t is null)
        {
            return;
        }

        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {t.PlansPerSecond:0.0} plans/s, {t.StepsPerSecond:0.0} steps/s"));
        foreach (var stage in t.Stages)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  stage {stage.Name}: {stage.Elapsed.TotalSeconds:0.00} s"));
        }

        foreach (var lane in t.Lanes)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  lane {lane.Name}: {lane.Elapsed.TotalSeconds:0.00} s"));
        }

        foreach (var plan in t.SlowestPlans)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  slow plan {plan.PlanKey}: {plan.Elapsed.TotalMilliseconds:0} ms"));
        }
    }
}
