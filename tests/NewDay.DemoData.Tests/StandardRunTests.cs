using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// "The standard run" (docs/specs/demo-data.md 9): the default options with Today 4 Dec 2026 on <c>local</c>
/// (PostgreSQL 17), so Start is 1 Dec 2024, 24 months, <c>--parallel 4</c>. Generated once and timed (DD60), then
/// verified. A performance run only: <c>NEWDAY_PERFORMANCE=1 dotnet test tests/NewDay.DemoData.Tests --filter
/// "Category=Performance"</c>; otherwise the fixture does nothing and every test is skipped, so fast CI never pays for it.
/// </summary>
public sealed class StandardRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;
    private DemoVerifyReport? _verify;

    internal DevDatabase Db => _db ?? throw new InvalidOperationException("The standard run did not start.");

    internal TargetRun Run => _run ?? throw new InvalidOperationException("The standard run did not start.");

    internal DemoVerifyReport Verify => _verify ?? throw new InvalidOperationException("The standard run did not complete.");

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
        _run = await TargetRun.RunAsync(Demo.StandardRun(DemoTargetKind.Local, _db.ConnectionString), target, Demo.Settings(), cancellationToken: CancellationToken.None);
        watch.Stop();
        Elapsed = watch.Elapsed;
        Load = await load.StopAsync();
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = _run.Report.Verification;
        }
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

/// <summary>DD30–DD38, DD79, DD40–DD44, DD50, DD51 and DD60 on the standard run (see <see cref="StandardRunFixture"/>).</summary>
public sealed class StandardRunTests(StandardRunFixture fixture, ITestOutputHelper output) : IClassFixture<StandardRunFixture>
{
    private const string Skip = "The standard run: set NEWDAY_PERFORMANCE=1 and filter Category=Performance.";

    private static readonly DateOnly Start = new(2024, 12, 1);
    private static readonly DateOnly R = new(2026, 8, 1);

    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    private TargetRun Run => fixture.Run.AssertComplete();

    private Guid Company => Run.Company;

    /// <summary>The 23 months Dec 2024–Oct 2026 whose returns were due by Today.</summary>
    private static IReadOnlyList<DateOnly> FiledMonths => Enumerable.Range(0, 23).Select(i => Start.AddMonths(i)).ToArray();

    private void Passed(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    private Task<IReadOnlyList<JsonElement>> Events(string contract) => fixture.Db.EventsAsync(Company, contract);

    private int Count(string command) => Run.Log.CommandsNamed(command).Count;

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD60_the_standard_run_on_local_takes_under_10_minutes_in_3000_to_4000_plans_of_at_most_250_steps()
    {
        // [SCENARIO] DD60. The time goes in the PR (printed below).
        var report = Run.Report;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"DD60 standard run on local: {fixture.Elapsed.TotalMinutes:0.00} min, {report.PlansSent} plans, {report.Steps} steps"));
        if (report.Timings is { } t)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {t.PlansPerSecond:0.0} plans/s, {t.StepsPerSecond:0.0} steps/s"));
            foreach (var stage in t.Stages)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  stage {stage.Name}: {stage.Elapsed.TotalSeconds:0.0} s"));
            }
        }

        output.WriteLine("  " + fixture.Load);
        Assert.True(fixture.Elapsed < TimeSpan.FromMinutes(10), $"The standard run took {fixture.Elapsed.TotalMinutes:0.0} min.");
        Assert.All(Run.Plans, p => Assert.True(p.Plan.Commands.Count <= 250, $"Plan {p.Key} has {p.Plan.Commands.Count} steps."));
        Assert.InRange(Run.Plans.Count, 3000, 4000);
        Assert.InRange(Run.Plans.Sum(p => p.Plan.Commands.Count), 45_000, 58_000);
        Assert.Equal((DemoScale.Standard, 24, Start, DemoTargetKind.Local, 4), (report.Scale, report.Months, report.Start, report.Target, report.Parallel));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void Verify_passes_every_check_on_the_standard_run_DD31_DD32_DD34_DD35_DD43_DD44()
    {
        var ids = new[] { "V1", "V2", "V3", "V4", "V5", "V6", "V7", "V8", "V9", "V10", "key-figures", "smoke" };
        Assert.Equal(ids.Order(StringComparer.Ordinal), fixture.Verify.Checks.Select(c => c.Id).Order(StringComparer.Ordinal));
        foreach (var id in ids)
        {
            Passed(id);
        }
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD30_every_entry_balances_and_the_trial_balance_is_zero_for_every_month()
    {
        Passed("V1");
        var lines = await fixture.Db.JournalLinesAsync(Company);
        Assert.NotEmpty(lines);
        Assert.All(lines.GroupBy(l => l.EntryId), e => Assert.True(e.Sum(l => l.Amount) == 0m, $"Entry {e.Key} sums to {e.Sum(l => l.Amount)}."));
        Assert.All(lines.GroupBy(l => Demo.MonthStart(l.PostingDate)), m => Assert.Equal(0m, m.Sum(l => l.Amount)));
        Assert.Equal(25, lines.Select(l => Demo.MonthStart(l.PostingDate)).Distinct().Count());
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD33_KMD_for_each_of_the_23_months_VD_for_the_months_with_EU_sales_and_one_amendment_for_August_2026()
    {
        Passed("V4");
        var filed = await Events("vat.return-filed");
        Assert.Equal(FiledMonths, filed.Where(e => e.Str("returnCode") == "KMD").Select(e => e.Date("periodStart")).Order().ToArray());
        var vd = filed.Where(e => e.Str("returnCode") == "VD").Select(e => e.Date("periodStart")).Order().ToArray();
        Assert.Equal(vd.Distinct().Count(), vd.Length);
        Assert.All(vd, m => Assert.Contains(m, FiledMonths));
        Assert.Equal(23, vd.Length);
        Assert.All(filed, e => Assert.Equal("manual", e.Str("channel")));
        var amended = Assert.Single(await Events("vat.return-amended"));
        Assert.Equal(("KMD", R), (amended.Str("returnCode"), amended.Date("periodStart")));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD36_closed_are_Jan_to_Nov_2024_and_Dec_2024_to_Oct_2026_and_August_2026_was_reopened_once_on_26_October()
    {
        Passed("V7");
        var closed = new HashSet<DateOnly>();
        var reopened = new List<DateOnly>();
        foreach (var (contract, data) in await fixture.Db.EventTextsAsync(Company))
        {
            if (contract is "period.closed" or "period.reopened")
            {
                var start = JsonDocument.Parse(data).RootElement.Date("start");
                if (contract == "period.closed")
                {
                    closed.Add(start);
                }
                else
                {
                    closed.Remove(start);
                    reopened.Add(start);
                }
            }
        }

        var expected = Enumerable.Range(0, 11).Select(i => new DateOnly(2024, 1, 1).AddMonths(i)).Concat(FiledMonths).ToArray();
        Assert.Equal(34, expected.Length);
        Assert.Equal(expected.Order(), closed.Order());
        Assert.Equal([R], reopened);
        var audit = await fixture.Db.AuditAsync(Company);
        var reopen = Assert.Single(audit, a => a.CommandName == "period.reopen");
        Assert.Equal(new DateOnly(2026, 10, 26), Demo.TallinnDate(reopen.CommittedAt));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD37_WIP_is_fully_posted_at_every_closed_month_end() => Passed("V8");

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD38_every_audit_record_has_a_reason_and_one_demo_source()
    {
        Passed("V9");
        var audit = await fixture.Db.AuditAsync(Company);
        Assert.All(audit, a =>
        {
            Assert.False(string.IsNullOrWhiteSpace(AuditRow.Member(a.Provenance, "reason")?.GetString()), a.CommandName);
            var source = Assert.Single(AuditRow.Member(a.Provenance, "sources")!.Value.EnumerateArray());
            Assert.Equal("demo", AuditRow.Prop(source, "kind"));
        });
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD79_ecb_rates_is_paused_in_the_packs_plan_and_no_schedule_ran()
    {
        Passed("V10");
        var packs = Assert.Single(Run.Plans, p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "countrypack.apply"));
        Assert.Contains(packs.Plan.Commands, c => Demo.ContractName(c) == "schedule.pause" && Demo.Json(c).GetRawText().Contains("ecb-rates", StringComparison.Ordinal));
        Assert.Empty(await Events("schedule.run-recorded"));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD40_every_exact_quota_and_range_of_section_3_4_holds()
    {
        var setup = new PlanLog(Run.Plans.Where(p => p.Stage == DemoStage.Setup).ToArray());
        var internalName = $"{Run.Options.CompanyName} sisetööd";
        bool External(JsonElement c) => c.Str("name") != internalName;

        Assert.Equal(42, Count("resource.create"));
        Assert.Equal(2, Run.Log.CommandsNamed("resource.update").Count(c => c.Has("blocked") && c.Get("blocked").GetBoolean()));
        Assert.Equal(96, Run.Log.CommandsNamed("customer.create").Count(External));
        Assert.Equal(60, setup.CommandsNamed("customer.create").Count(External));
        Assert.Equal(53, Count("vendor.create"));
        Assert.Equal(45, setup.CommandsNamed("vendor.create").Count);
        Assert.InRange(Count("contact.create"), 150, 170);

        var created = (await Events("crm.opportunity-created")).Count;
        var won = (await Events("crm.opportunity-won")).Count;
        var lost = (await Events("crm.opportunity-lost")).Count;
        Assert.InRange(created, 230, 270);
        Assert.InRange(created - won - lost, 20, 30);
        Assert.InRange(Count("sales.create-quote"), 150, 190);

        var projects = Run.Log.CommandsNamed("project.create").Where(c => c.Str("projectCode") != "INTERNAL").ToArray();
        Assert.Equal(22, setup.CommandsNamed("project.create").Count(c => c.Str("projectCode") != "INTERNAL"));
        Assert.InRange(projects.Length - 22, 80, 100);
        Assert.InRange(Count("contract.create"), 22, 26);
        Assert.Equal(10, setup.CommandsNamed("contract.create").Count);

        Assert.InRange((await Events("project-entry.time-recorded")).Count, 32_000, 42_000);
        Assert.InRange((await Events("project-entry.expense-recorded")).Count, 430, 480);
        Assert.InRange((await Events("sales.invoice-posted")).Count, 850, 1150);
        Assert.InRange((await Events("sales.credit-memo-posted")).Count, 12, 13);
        Assert.InRange((await Events("purchase.invoice-posted")).Count, 750, 900);

        var statements = (await Events("bank.statement-imported")).Select(e => e.Date("toDate")).ToArray();
        Assert.InRange(statements.Length, 480, 510);
        Assert.Equal(Demo.WorkingDays(Start, Demo.Today.AddDays(-1)).ToArray(), statements.Order().ToArray());
        Assert.InRange((await Events("bank.entry-imported")).Count, 2000, 2700);
        Assert.InRange(Count("payment.record-received"), 850, 1150);
        Assert.InRange(Count("payment.record-made"), 750, 900);

        var journals = await Events("ledger.journal-posted");
        Assert.Equal(26, journals.Count(e => e.StrOrNull("description")?.StartsWith("Payroll", StringComparison.Ordinal) == true) + (await Events("ledger.journal-reversed")).Count);
        Assert.Equal(24, journals.Count(e => e.StrOrNull("recurringCode") == "DEPR"));
        Assert.InRange(Run.Log.CommandsNamed("currency.set-exchange-rate").Count(c => c.Str("currency") == "USD"), 120, 130);
        Assert.InRange(Count("project.post-wip"), 500, 800);
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD41_the_financial_shape_of_section_3_4_holds()
    {
        var category = (await Events("account.created")).GroupBy(e => e.Str("no")).ToDictionary(g => g.Key, g => g.Last().Str("category").ToUpperInvariant());
        var lines = await fixture.Db.JournalLinesAsync(Company);
        decimal Income(IEnumerable<LineRow> ls) => -ls.Where(l => category.GetValueOrDefault(l.Account) == "INCOME").Sum(l => l.Amount);
        decimal Expense(IEnumerable<LineRow> ls) => ls.Where(l => category.GetValueOrDefault(l.Account) == "EXPENSE").Sum(l => l.Amount);
        IEnumerable<LineRow> Months(int from, int count) => lines.Where(l => l.PostingDate >= Start.AddMonths(from) && l.PostingDate < Start.AddMonths(from + count));

        var first12 = Income(Months(0, 12));
        var last12 = Income(Months(12, 12));
        Assert.InRange(first12, 2_400_000m, 3_000_000m);
        Assert.InRange(last12 / first12, 1.12m, 1.30m);

        foreach (var period in new[] { lines.Where(l => l.PostingDate.Year == 2025).ToArray(), lines.ToArray() })
        {
            var revenue = Income(period);
            Assert.InRange((revenue - Expense(period)) / revenue, 0.03m, 0.15m);
        }

        var lossMonths = lines.GroupBy(l => Demo.MonthStart(l.PostingDate)).Where(g => g.Key < new DateOnly(2026, 12, 1) && Income(g) - Expense(g) < 0).Select(g => g.Key.Month).ToArray();
        Assert.All(lossMonths, m => Assert.Contains(m, new[] { 7, 12 }));

        var payroll = Run.Log.Commands.Where(c => c.Name == "journal.reverse" || (c.Name == "journal.post" && c.Json.StrOrNull("description")?.StartsWith("Payroll", StringComparison.Ordinal) == true))
            .Select(c => c.Json.Id("commandId")).ToHashSet();
        Assert.InRange(Expense(lines.Where(l => payroll.Contains(l.CommandId))) / Expense(lines), 0.60m, 0.72m);

        var open = await OpenSalesInvoicesAsync();
        var overdue = open.Where(i => i.DueDate < Demo.Today).Sum(i => i.Total - i.Settled);
        Assert.InRange(overdue / open.Sum(i => i.Total - i.Settled), 0.15m, 0.35m);

        // July's billable hours per person below 0.7 × the next September's.
        var time = await Events("project-entry.time-recorded");
        decimal PerPerson(DateOnly month)
        {
            var inMonth = time.Where(e => Demo.MonthStart(e.Date("date")) == month).ToArray();
            return inMonth.Where(e => e.Str("projectCode") != "INTERNAL").Sum(e => e.Dec("hours")) / inMonth.Select(e => e.Id("resourceId")).Distinct().Count();
        }

        Assert.True(PerPerson(new DateOnly(2025, 7, 1)) < 0.7m * PerPerson(new DateOnly(2025, 9, 1)));
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task DD42_the_standard_run_has_every_story_of_section_3_6()
    {
        var open = await OpenSalesInvoicesAsync();
        var overdue = open.Where(i => i.DueDate < Demo.Today).ToArray();
        Assert.True(overdue.Length >= 8, $"{overdue.Length} overdue invoices.");
        Assert.True(overdue.Count(i => i.DueDate < Demo.Today.AddDays(-60)) >= 3);
        Assert.Contains(overdue, i => i.DueDate < Demo.Today.AddDays(-90));
        Assert.Contains(open, i => i.Settled > 0 && i.Settled < i.Total);
        Assert.DoesNotContain(Run.Log.CommandsNamed("settlement.write-off"), c => overdue.Any(i => c.GetRawText().Contains($"\"{i.No}\"", StringComparison.Ordinal)));

        var memos = await Events("sales.credit-memo-posted");
        Assert.InRange(memos.Count, 12, 13);
        Assert.True(Count("project-entry.reverse") >= memos.Count, "Not every credit-memo cycle reversed its disputed entries.");
        Assert.Single(await Events("period.reopened"));

        Assert.NotEmpty(await Events("sales.quote-accepted"));
        Assert.NotEmpty(await Events("sales.quote-declined"));
        Assert.NotEmpty(await Events("sales.quote-expired"));
        var lastMonth = Demo.Today.AddMonths(-1);
        Assert.Contains(await Events("crm.opportunity-won"), e => e.Date("closedOn") >= lastMonth);
        Assert.Contains(await Events("crm.opportunity-lost"), e => e.Date("closedOn") >= lastMonth);
        Assert.NotEmpty(Run.Report.RecentBankEntries);
        Assert.NotEmpty(Run.Report.UnidentifiedBankEntries);

        var revaluations = Run.Log.CommandsNamed("revaluation.post").Select(c => Demo.MonthStart(c.Date("postingDate"))).ToHashSet();
        var purchases = await Events("purchase.invoice-posted");
        for (var month = Start; month < new DateOnly(2026, 12, 1); month = month.AddMonths(1))
        {
            Assert.Contains(month, revaluations);
            Assert.Contains(purchases, e => e.Str("currency") == "USD" && Demo.MonthStart(e.Date("postingDate")) == month);
        }
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD50_names_e_mails_and_phones_on_the_standard_run_s_plan_log()
    {
        FakeDataChecks.Names(Run.Log);
        FakeDataChecks.ContactFields(Run.Log);
    }

    [Fact(Skip = Skip, SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public void DD51_identifiers_on_the_standard_run_s_plan_log()
    {
        FakeDataChecks.RegistryCodes(Run.Log);
        FakeDataChecks.VatNumbers(Run.Log);
        FakeDataChecks.Ibans(Run.Log);
        FakeDataChecks.Unique(Run.Log);
    }

    private sealed record OpenInvoice(string No, DateOnly DueDate, decimal Total, decimal Settled);

    private async Task<IReadOnlyList<OpenInvoice>> OpenSalesInvoicesAsync()
    {
        var settled = (await Events("payments.item-settled")).GroupBy(e => e.Str("documentNo")).ToDictionary(g => g.Key, g => g.Sum(e => Math.Abs(e.Dec("amount"))));
        return (await Events("sales.invoice-posted"))
            .Select(e => new OpenInvoice(e.Str("no"), e.Date("dueDate"), e.Dec("total"), settled.GetValueOrDefault(e.Str("no"))))
            .Where(i => i.Settled < i.Total)
            .ToArray();
    }
}
