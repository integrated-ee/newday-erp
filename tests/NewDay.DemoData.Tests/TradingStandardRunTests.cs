using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// "The standard trading run" (docs/specs/demo-data.md 9): <c>trading-company@1</c> with its default options and Today
/// 4 Dec 2026 on <c>local</c> (PostgreSQL 17), so Start is 1 Dec 2024, 24 months, <c>--parallel 4</c>. Generated once and
/// timed (DD99). A performance run only, as D1's standard run: <c>NEWDAY_PERFORMANCE=1 dotnet test
/// tests/NewDay.DemoData.Tests --filter "Category=Performance"</c>.
/// </summary>
public sealed class StandardTradingRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;

    internal DevDatabase Db => _db ?? throw new InvalidOperationException("The standard trading run did not start.");

    internal TargetRun Run => _run ?? throw new InvalidOperationException("The standard trading run did not start.");

    internal DemoVerifyReport Verify => Run.Report.Verification ?? throw new InvalidOperationException("The standard trading run did not complete.");

    internal TimeSpan Elapsed { get; private set; }

    /// <summary>The machine's load during the run (#916).</summary>
    internal string Load { get; private set; } = "machine load: not read";

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        if (!StandardRunTests.PerformanceRun)
        {
            return;
        }

        await _postgres.InitializeAsync();
        _db = await DevDatabase.CreateAsync(_postgres);
        var target = _db.Target();
        await using var load = MachineLoad.Watch();
        var watch = Stopwatch.StartNew();
        _run = await TargetRun.RunAsync(Trading.StandardRun(DemoTargetKind.Local, _db.ConnectionString), target, Demo.Settings(), cancellationToken: CancellationToken.None);
        watch.Stop();
        Elapsed = watch.Elapsed;
        Load = await load.StopAsync();
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_run?.Target is IAsyncDisposable target)
        {
            await target.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>DD80–DD84, DD88, DD90 and DD99 on the standard trading run (see <see cref="StandardTradingRunFixture"/>).</summary>
public sealed class TradingStandardRunTests(StandardTradingRunFixture fixture, ITestOutputHelper output) : IClassFixture<StandardTradingRunFixture>
{
    private const string Skip = "The standard trading run: set NEWDAY_PERFORMANCE=1 and filter Category=Performance.";

    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => StandardRunTests.PerformanceRun;

    private static readonly DateOnly Start = new(2024, 12, 1);

    /// <summary>round(230 × 1.10^(i/12) × s(m)) per month (4.9), December 2026 pro rata (4 of 21 working days); 6,229 in all.</summary>
    private static readonly IReadOnlyDictionary<DateOnly, int> OrderQuota = new Dictionary<DateOnly, int>
    {
        [new(2024, 12, 1)] = 322, [new(2025, 1, 1)] = 232, [new(2025, 2, 1)] = 234, [new(2025, 3, 1)] = 236, [new(2025, 4, 1)] = 237,
        [new(2025, 5, 1)] = 239, [new(2025, 6, 1)] = 193, [new(2025, 7, 1)] = 195, [new(2025, 8, 1)] = 196, [new(2025, 9, 1)] = 247,
        [new(2025, 10, 1)] = 249, [new(2025, 11, 1)] = 351, [new(2025, 12, 1)] = 354, [new(2026, 1, 1)] = 255, [new(2026, 2, 1)] = 257,
        [new(2026, 3, 1)] = 259, [new(2026, 4, 1)] = 261, [new(2026, 5, 1)] = 263, [new(2026, 6, 1)] = 212, [new(2026, 7, 1)] = 214,
        [new(2026, 8, 1)] = 216, [new(2026, 9, 1)] = 272, [new(2026, 10, 1)] = 274, [new(2026, 11, 1)] = 387, [new(2026, 12, 1)] = 74,
    };

    /// <summary>The forced back order's day in the standard run: the first working day of January 2025 (1 Jan is a holiday).</summary>
    private static readonly DateOnly BackOrderDay = new(2025, 1, 2);

    private TargetRun Run => fixture.Run.AssertComplete();

    private int Count(string command) => Run.Log.CommandsNamed(command).Count;

    private IReadOnlyList<JsonElement> Sent(string command) => Run.Log.CommandsNamed(command);

    private void Passed(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD99_the_standard_trading_run_takes_under_10_minutes_in_4000_to_6500_plans_of_at_most_250_steps()
    {
        // [SCENARIO] DD99. The time goes in the PR (printed below), with the stock stage's and the costing pass's time (6).
        var report = Run.Report;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"DD99 standard trading run on local: {fixture.Elapsed.TotalMinutes:0.00} min, {report.PlansSent} plans, {report.Steps} steps"));
        foreach (var stage in report.Timings?.Stages ?? [])
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  stage {stage.Name}: {stage.Elapsed.TotalSeconds:0.0} s"));
        }

        output.WriteLine("  " + fixture.Load);

        Assert.True(fixture.Elapsed < TimeSpan.FromMinutes(10), $"The standard trading run took {fixture.Elapsed.TotalMinutes:0.0} min.");
        Assert.All(Run.Plans, p => Assert.True(p.Plan.Commands.Count <= 250, $"Plan {p.Key} has {p.Plan.Commands.Count} steps."));
        Assert.InRange(Run.Plans.Count, 4000, 6500);
        Assert.InRange(Run.Plans.Sum(p => p.Plan.Commands.Count), 33_000, 45_000);
        Assert.All(Trading.StockPlans(Run.Plans).GroupBy(p => p.BusinessDate), d => Assert.True(d.Count() <= 360, $"{d.Key}: {d.Count()} stock plans."));
        Assert.NotEqual("demo.plan-too-large", report.Error?.Code);
        Assert.Contains(report.Timings?.Stages ?? [], s => s.Name.Contains("stock", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(report.Timings?.Stages ?? [], s => s.Name.Contains("costing", StringComparison.OrdinalIgnoreCase));
    }

    [Theory(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    [InlineData("V11")]
    [InlineData("V12")]
    [InlineData("V13")]
    [InlineData("V14")]
    [InlineData("V15")]
    [InlineData("smoke")]
    [InlineData("key-figures")]
    public void DD80_to_DD84_DD90_verify_passes_on_the_standard_trading_run(string id) => Passed(id);

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD88_every_exact_quota_of_4_9_holds_and_every_range()
    {
        // [SCENARIO] DD88, standard column.
        var orders = Sent("sales.create-order");
        var byMonth = orders.GroupBy(o => Demo.MonthStart(o.Date("orderDate"))).ToDictionary(g => g.Key, g => g.Count());
        var expected = OrderQuota.ToDictionary(kv => kv.Key, kv => kv.Value + (kv.Key == Demo.MonthStart(BackOrderDay) ? 1 : 0));
        Assert.Equal(6229, OrderQuota.Values.Sum());
        Assert.Equal(expected.OrderBy(kv => kv.Key), byMonth.OrderBy(kv => kv.Key));
        Assert.InRange(orders.Sum(o => o.Arr("lines").Count), 15_000, 16_600);

        Assert.Equal(150, Count("item.create"));
        Assert.Equal(2, Count("location.create"));
        Assert.Equal(98, Count("customer.create"));
        Assert.Equal(28, Count("vendor.create"));
        Assert.Equal(98, Count("contact.create"));
        Assert.Equal(16, Count("resource.create"));
        Assert.Single(Sent("resource.update"), u => u.Has("blocked") && u.Get("blocked").GetBoolean());

        Assert.InRange(Count("sales.post-shipment"), 6000, 7000);
        Assert.InRange(Count("sales.post-invoice"), 6000, 7000);
        Assert.InRange(Count("sales.post-return-receipt"), 160, 220);
        Assert.Equal(Count("sales.post-return-receipt"), Sent("sales.post-credit-memo").Count(c => c.Arr("lines").Count > 0));
        Assert.InRange(Count("purchase.create-order"), 500, 800);
        Assert.InRange(Count("purchase.post-receipt"), 600, 1000);
        var invoices = Sent("purchase.post-invoice");
        Assert.InRange(invoices.Count(Trading.IsMatched), 590, 1000);
        Assert.InRange(invoices.Count(i => !Trading.IsMatched(i)), 280, 320);
        Assert.Equal(24, Count("purchase.post-return-shipment"));
        Assert.Equal(24, Count("purchase.post-standalone-credit-memo"));
        Assert.InRange(Count("stock.post-transfer"), 90, 105);
        Assert.Equal(24, Count("stock.move-bins"));
        Assert.Equal(24, Count("stock.post-issue"));
        Assert.Equal(16, Count("stock.post-count"));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void The_highest_numbered_tenth_of_each_group_starts_without_stock_and_every_other_item_with_it()
    {
        // 4.3 and erratum DTE5: floor(10 % × group size) items with the highest numbers: CBL-037…040, PER-033…035,
        // STO-019…020, OFF-028…030, CON-010, DSP-015. The two-lot rule and the US-item rule apply to the rest only.
        var none = Trading.WithoutOpeningStock(small: false);
        Assert.Equal(14, none.Count);
        Assert.Contains("CON-010", none);
        Assert.Contains("DSP-015", none);
        Assert.Contains("CBL-037", none);
        Assert.DoesNotContain("CBL-036", none);
        var opening = Sent("stock.post-receipt").Where(r => r.Date("postingDate") == Start).ToArray();
        var stocked = opening.Where(r => r.Str("locationCode") == "MAIN").SelectMany(r => r.Arr("lines")).Select(l => l.Str("itemNo")).ToHashSet(StringComparer.Ordinal);
        Assert.All(none, i => Assert.DoesNotContain(i, stocked));
        Assert.All(Trading.ItemNumbers(small: false).Except(none), i => Assert.Contains(i, stocked));
        var conLots = opening.SelectMany(r => r.Arr("lines")).Where(l => l.Str("itemNo").StartsWith("CON-", StringComparison.Ordinal))
            .GroupBy(l => l.Str("itemNo")).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(Enumerable.Range(1, 9).Select(i => $"CON-{i:D3}"), conLots.Keys.Order(StringComparer.Ordinal));
        Assert.All(conLots.Values, n => Assert.Equal(2, n));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD88_the_financial_shape_of_4_9_holds()
    {
        // [SCENARIO] DD88. Only the standard run has a full fiscal year, so only it checks the shape (erratum DTE10).
        // Revenue of the first 12 months EUR 2.0–3.2 million; gross margin 28–38 % per full fiscal year
        // (2025); profit 1–10 % of revenue per full fiscal year; Nov+Dec ÷ the average month ≥ 1.2; turnover 5–12.
        // Revenue = sales invoices less credit memos (all EUR, 4); COGS = account 4000 (COGS, price differences, counts and
        // damaged goods; 4.3).
        var invoices = await fixture.Db.EventsAsync(Run.Company, "sales.invoice-posted");
        var credits = await fixture.Db.EventsAsync(Run.Company, "sales.credit-memo-posted");
        decimal Revenue(DateOnly from, DateOnly to) =>
            invoices.Where(e => e.Date("postingDate") >= from && e.Date("postingDate") <= to).Sum(e => e.Dec("net"))
            - credits.Where(e => e.Date("postingDate") >= from && e.Date("postingDate") <= to).Sum(e => e.Dec("net"));
        var lines = await fixture.Db.JournalLinesAsync(Run.Company);
        decimal Movement(string account, DateOnly from, DateOnly to) =>
            lines.Where(l => l.Account == account && l.PostingDate >= from && l.PostingDate <= to).Sum(l => l.Amount);

        Assert.InRange(Revenue(Start, Start.AddMonths(12).AddDays(-1)), 2_000_000m, 3_200_000m);

        var year = (From: new DateOnly(2025, 1, 1), To: new DateOnly(2025, 12, 31));
        var revenue = Revenue(year.From, year.To);
        var cogs = Movement("4000", year.From, year.To);
        Assert.InRange((revenue - cogs) / revenue, 0.28m, 0.38m);
        var category = (await fixture.Db.EventsAsync(Run.Company, "account.created")).GroupBy(e => e.Str("no")).ToDictionary(g => g.Key, g => g.Last().Str("category").ToUpperInvariant());
        var result = -lines.Where(l => l.PostingDate >= year.From && l.PostingDate <= year.To && category.GetValueOrDefault(l.Account) is "INCOME" or "EXPENSE").Sum(l => l.Amount);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"2025: revenue {revenue:N2}, COGS {cogs:N2}, result {result:N2}"));
        Assert.InRange(result / revenue, 0.01m, 0.10m);
        Assert.True((Revenue(new(2025, 11, 1), new(2025, 12, 31)) / 2m) / (revenue / 12m) >= 1.2m, "November and December are not 1.2 × the average month.");

        var last12 = Movement("4000", new DateOnly(2025, 12, 1), Trading.Today);
        var inventory = lines.Where(l => l.Account == "1500" && l.PostingDate <= Trading.Today).Sum(l => l.Amount);
        Assert.InRange(last12 / inventory, 5m, 12m);
    }
}
