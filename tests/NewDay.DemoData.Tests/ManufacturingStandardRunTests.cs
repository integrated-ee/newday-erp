using System.Diagnostics;
using System.Globalization;

namespace NewDay.DemoData.Tests;

/// <summary>
/// "The standard manufacturing run" (docs/specs/demo-data.md 9): <c>manufacturing-company@1</c> with its default options
/// and Today 4 Dec 2026 on <c>local</c> (PostgreSQL 17), so Start is 1 Dec 2024, 24 months, <c>--parallel 4</c>. A
/// performance run only: <c>NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.DemoData.Tests --filter "Category=Performance"</c>.
/// </summary>
public sealed class StandardManufacturingRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;

    internal DevDatabase Db => _db ?? throw new InvalidOperationException("The standard manufacturing run did not start.");

    internal TargetRun Run => _run ?? throw new InvalidOperationException("The standard manufacturing run did not start.");

    internal DemoVerifyReport Verify => Run.Report.Verification ?? throw new InvalidOperationException("The standard manufacturing run did not complete.");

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
        _run = await TargetRun.RunAsync(Manufacturing.StandardRun(DemoTargetKind.Local, _db.ConnectionString), target, Demo.Settings(), cancellationToken: CancellationToken.None);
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

/// <summary>DD103, DD104, DD108–DD110, DD114 and DD116 on the standard manufacturing run.</summary>
public sealed class ManufacturingStandardRunTests(StandardManufacturingRunFixture fixture, ITestOutputHelper output) : IClassFixture<StandardManufacturingRunFixture>
{
    private const string Skip = "The standard manufacturing run: set NEWDAY_PERFORMANCE=1 and filter Category=Performance.";

    private static readonly DateOnly Start = new(2024, 12, 1);

    /// <summary>True in a performance run.</summary>
    public static bool PerformanceRun => StandardRunTests.PerformanceRun;

    private TargetRun Run => fixture.Run.AssertComplete();

    private int Count(string command) => Run.Log.CommandsNamed(command).Count;

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD114_the_standard_manufacturing_run_takes_under_10_minutes_in_5000_to_8000_plans()
    {
        // [SCENARIO] DD114. The time goes in the PR.
        var report = Run.Report;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"DD114 standard manufacturing run on local: {fixture.Elapsed.TotalMinutes:0.00} min, {report.PlansSent} plans, {report.Steps} steps"));
        foreach (var stage in report.Timings?.Stages ?? [])
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  stage {stage.Name}: {stage.Elapsed.TotalSeconds:0.0} s"));
        }

        output.WriteLine("  " + fixture.Load);
        Assert.True(fixture.Elapsed < TimeSpan.FromMinutes(10), $"The run took {fixture.Elapsed.TotalMinutes:0.0} min.");
        Assert.InRange(Run.Plans.Count, 5000, 8000);
        Assert.InRange(Run.Plans.Sum(p => p.Plan.Commands.Count), 35_000, 50_000);
        Assert.All(Run.Plans, p => Assert.True(p.Plan.Commands.Count <= 250, $"Plan {p.Key} has {p.Plan.Commands.Count} steps."));
        Assert.All(Trading.StockPlans(Run.Plans).GroupBy(p => p.BusinessDate), d => Assert.True(d.Count() <= 360));
    }

    [Theory(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    [InlineData("V11")]
    [InlineData("V12")]
    [InlineData("V13")]
    [InlineData("V14")]
    [InlineData("V15")]
    [InlineData("V16")]
    [InlineData("V17")]
    [InlineData("V18")]
    [InlineData("V19")]
    [InlineData("smoke")]
    [InlineData("key-figures")]
    public void DD103_DD104_DD108_DD110_verify_passes_on_the_standard_manufacturing_run(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD109_the_exact_quotas_and_the_ranges_of_4b_9_hold()
    {
        // [SCENARIO] DD109, standard column: 2,390 product and 1,062 accessory orders by month.
        Assert.Equal(2390, Manufacturing.StandardProductQuota.Values.Sum());
        Assert.Equal(1062, Manufacturing.StandardAccessoryQuota.Values.Sum());
        Manufacturing.AssertQuotas(Run.Log.CommandsNamed("sales.create-order"), Manufacturing.StandardProductQuota, Manufacturing.StandardAccessoryQuota, new DateOnly(2025, 1, 2));

        var items = ManufacturingItems.Of(Run.Log);
        Assert.Equal(69, items.All.Count);
        Assert.Equal(Manufacturing.Products(small: false).Order(StringComparer.Ordinal), items.Products);
        Assert.Equal(Manufacturing.Frames(small: false).Order(StringComparer.Ordinal), items.Frames);
        Assert.Equal(36, items.Components.Count);
        Assert.Contains("TRAY-01", items.Components);
        Assert.Equal(28, items.Components.Count(i => items.Method(i) == "average"));
        Assert.Equal(8, items.Components.Count(i => items.Method(i) == "fifo"));
        Assert.Equal(4, items.Components.Count(i => items.Tracking(i) == "lot"));
        Assert.Equal(20, items.Accessories.Count);

        Assert.Equal(4, Count("work-center.create"));
        Assert.Equal(4, Count("overhead-rule.set"));
        Assert.Equal(14, Count("bom.certify"));
        Assert.Equal(13, Count("routing.certify"));
        Assert.Equal(["STD-2024", "STD-2025", "STD-2026"], Run.Log.CommandsNamed("standard-cost.create-version").Select(v => v.Str("code")).Order(StringComparer.Ordinal));
        Assert.Equal(39, Count("standard-cost.activate"));
        Assert.Equal(25, Count("resource.create"));
        Assert.Equal(8, Run.Log.CommandsNamed("planning.set-sourcing").Where(s => s.Date("validFrom") == Start).GroupBy(s => s.Str("itemNo")).Count(g => g.Count() == 2));

        var sets = Run.Log.CommandsNamed("planning.save-proposals");
        Assert.InRange(sets.Count, 100, 105);
        Assert.All(sets, s => Assert.InRange(s.Arr("proposals").Count, 1, 248));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD109_production_volumes_and_the_financial_shape_of_4b_9_hold()
    {
        // [SCENARIO] DD109: production orders 600–1,400 and time postings 2,000–6,000 (erratum DME32); purchase orders from
        // acceptances 400–900; revenue of the first 12 months EUR 3.0–4.5 million; 2025 a profit of 2–12 %; variances (4050,
        // 4070) of 2025 within ±5 % of its output at standard; 1520 at every closed month end in (0, 0.5) × that month's
        // output at standard, except the month Start falls in (erratum DME33).
        var created = await fixture.Db.EventsAsync(Run.Company, "production.order-created");
        Assert.InRange(created.Count, 600, 1400);
        var posted = await fixture.Db.EventsAsync(Run.Company, "production.posted");
        Assert.InRange(posted.Count(p => p.Str("kind") == "time"), 2000, 6000);
        var audit = await fixture.Db.AuditAsync(Run.Company);
        var acceptPlans = audit.Where(a => a.CommandName == "planning.accept-proposals").Select(a => a.PlanId).ToHashSet();
        Assert.InRange(audit.Count(a => a.CommandName == "purchase.create-order" && acceptPlans.Contains(a.PlanId)), 400, 900);

        var invoices = await fixture.Db.EventsAsync(Run.Company, "sales.invoice-posted");
        var credits = await fixture.Db.EventsAsync(Run.Company, "sales.credit-memo-posted");
        decimal Revenue(DateOnly from, DateOnly to) =>
            invoices.Where(e => e.Date("postingDate") >= from && e.Date("postingDate") <= to).Sum(e => e.Dec("net"))
            - credits.Where(e => e.Date("postingDate") >= from && e.Date("postingDate") <= to).Sum(e => e.Dec("net"));
        Assert.InRange(Revenue(Start, Start.AddMonths(12).AddDays(-1)), 3_000_000m, 4_500_000m);

        var lines = await fixture.Db.JournalLinesAsync(Run.Company);
        decimal Movement(string account, DateOnly from, DateOnly to) => lines.Where(l => l.Account == account && l.PostingDate >= from && l.PostingDate <= to).Sum(l => l.Amount);
        decimal Output(DateOnly from, DateOnly to) => posted.Where(p => p.Str("kind") == "output" && p.Date("postingDate") >= from && p.Date("postingDate") <= to)
            .SelectMany(p => p.Arr("lines")).Sum(l => Manufacturing.Total(l.Get("value")));

        var year = (From: new DateOnly(2025, 1, 1), To: new DateOnly(2025, 12, 31));
        var revenue = Revenue(year.From, year.To);
        var category = (await fixture.Db.EventsAsync(Run.Company, "account.created")).GroupBy(e => e.Str("no")).ToDictionary(g => g.Key, g => g.Last().Str("category").ToUpperInvariant());
        var result = -lines.Where(l => l.PostingDate >= year.From && l.PostingDate <= year.To && category.GetValueOrDefault(l.Account) is "INCOME" or "EXPENSE").Sum(l => l.Amount);
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"2025: revenue {revenue:N2}, result {result:N2}"));
        Assert.InRange(result / revenue, 0.02m, 0.12m);
        var variances = Movement(Manufacturing.Variances, year.From, year.To) + Movement(Manufacturing.AbnormalLoss, year.From, year.To);
        Assert.InRange(variances / Output(year.From, year.To), -0.05m, 0.05m);

        var closed = new HashSet<DateOnly>();
        foreach (var e in await fixture.Db.EventsAsync(Run.Company, "period.closed"))
        {
            closed.Add(e.Date("start"));
        }

        // The month Start falls in is exempt (erratum DME33); every later closed month is checked, and there are some.
        var startMonth = new DateOnly(Start.Year, Start.Month, 1);
        var checkedMonths = closed.Where(m => m > startMonth).ToArray();
        Assert.NotEmpty(checkedMonths);
        foreach (var month in checkedMonths)
        {
            var end = month.AddMonths(1).AddDays(-1);
            var wip = lines.Where(l => l.Account == Manufacturing.Wip && l.PostingDate <= end).Sum(l => l.Amount);
            var ratio = wip / Output(month, end);
            Assert.True(ratio > 0m && ratio < 0.5m, $"WIP at {end} is {ratio:P1} of the month's output at standard.");
        }
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD116_DESK_140_V2_with_TRAY_01_from_1_January_2026_and_V1_closed_on_2_January_with_V1_orders_open()
    {
        // [SCENARIO] DD116: saved and certified on the 2nd working day of November 2025 (Tue 4 Nov), valid from 1 Jan 2026.
        var day = Trading.NthWorkingDay(new DateOnly(2025, 11, 1), 2);
        Assert.Equal(new DateOnly(2025, 11, 4), day);
        var v2 = Assert.Single(Run.Plans.SelectMany(p => p.Plan.Commands.Select(c => (p, Json: Demo.Json(c), Name: Demo.ContractName(c)))),
            x => x.Name == "bom.save-version" && x.Json.Str("itemNo") == "DESK-140" && x.Json.Str("versionCode") == "V2");
        Assert.Equal(day, v2.p.BusinessDate);
        Assert.Equal(new DateOnly(2026, 1, 1), v2.Json.Date("validFrom"));
        Assert.Equal(1m, Assert.Single(v2.Json.Arr("lines"), l => l.Str("componentItemNo") == "TRAY-01").Dec("quantityPer"));
        Assert.Contains(Run.Plans.Where(p => p.BusinessDate == day).SelectMany(p => p.Plan.Commands).Where(c => Demo.ContractName(c) == "bom.certify").Select(Demo.Json), c => c.Str("versionCode") == "V2" && c.Str("itemNo") == "DESK-140");

        var close = Assert.Single(Run.Plans.SelectMany(p => p.Plan.Commands.Select(c => (p, Json: Demo.Json(c), Name: Demo.ContractName(c)))), x => x.Name == "bom.close-version");
        Assert.Equal(("DESK-140", "V1"), (close.Json.Str("itemNo"), close.Json.Str("versionCode")));
        Assert.Equal(new DateOnly(2026, 1, 2), close.p.BusinessDate);

        var orders = (await fixture.Db.EventsAsync(Run.Company, "production.order-created")).Where(o => o.Str("itemNo") == "DESK-140").ToArray();
        Assert.All(orders, o => Assert.Equal(o.Date("startDate") < new DateOnly(2026, 1, 1) ? "V1" : "V2", o.Str("bomVersion")));
        var closedOrders = (await fixture.Db.EventsAsync(Run.Company, "production.order-closed")).Where(c => c.Date("postingDate") <= new DateOnly(2026, 1, 2)).Select(c => c.Str("orderNo")).ToHashSet(StringComparer.Ordinal);
        var released = (await fixture.Db.EventsAsync(Run.Company, "production.order-released")).Where(r => r.Date("postingDate") < new DateOnly(2026, 1, 2)).Select(r => r.Str("orderNo")).ToHashSet(StringComparer.Ordinal);
        Assert.Contains(orders, o => o.Str("bomVersion") == "V1" && released.Contains(o.Str("orderNo")) && !closedOrders.Contains(o.Str("orderNo")));
    }
}
