using System.Diagnostics;
using System.Globalization;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #30 simulate latency on PostgreSQL: agents simulate before every commit, so it must be interactive.
/// <para>
/// The 100 ms p95 budget is a performance target, measured in a dedicated performance run, not in the
/// parallel correctness run (a shared 2-core CI runner says little about latency). The default run
/// keeps a lenient smoke bound that catches order-of-magnitude regressions only. Run the strict test
/// on a quiet machine with:
/// <code>NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.Kernel.Postgres.Tests --filter "Category=Performance"</code>
/// </para>
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SimulateLatencyTests(PostgresServer server, ITestOutputHelper output)
{
    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task Simulating_one_invoice_takes_under_100_ms_at_the_95th_percentile()
    {
        // [SCENARIO] #30: simulate is the agent's preview of every plan; a slow preview makes agents skip
        // it or batch it. One invoice (account read, number preview, journal entry, sync projection
        // fold) on a warm kernel: 10 warm-ups, then 100 timed simulations, p95 under 100 ms.
        var (p95, line) = await MeasureAsync();

        Assert.True(p95 < 100, line);
    }

    [Fact]
    public async Task Simulating_one_invoice_stays_within_an_order_of_magnitude_of_its_latency_budget()
    {
        // [SCENARIO] #30 smoke bound for the correctness run: the same measurement as the performance
        // test, failing only when simulate is ten times over its 100 ms budget (p95 at or above 1,000 ms).
        var (p95, line) = await MeasureAsync();

        Assert.True(p95 < 1_000, line);
    }

    /// <summary>10 warm-ups and 100 timed simulations of one invoice; returns the p95 in ms and a report line.</summary>
    private async Task<(double P95, string Line)> MeasureAsync()
    {
        await using var kernel = await new PostgresKernelFactory(server).StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Guid.NewGuid(), "A", "Alice"));

        for (var i = 0; i < 10; i++)
        {
            var warm = await kernel.SimulateAsync(new IssueInvoice(Guid.NewGuid(), "A", 10m));
            Assert.True(warm.Succeeded, Canon.Json(warm.Errors));
        }

        var samples = new double[100];
        for (var i = 0; i < samples.Length; i++)
        {
            var started = Stopwatch.GetTimestamp();
            var result = await kernel.SimulateAsync(new IssueInvoice(Guid.NewGuid(), "A", 10m));
            samples[i] = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            Assert.Equal("SI-1", Assert.Single(result.Numbers).Value);
        }

        Array.Sort(samples);
        var p50 = samples[49];
        var p95 = samples[94];
        var line = string.Create(CultureInfo.InvariantCulture, $"Simulate one invoice on PostgreSQL: p50 {p50:F2} ms, p95 {p95:F2} ms, max {samples[^1]:F2} ms.");
        output.WriteLine(line);
        TestContext.Current.SendDiagnosticMessage(line);
        Assert.Equal(0, await kernel.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries));
        return (p95, line);
    }
}
