using System.Net;
using Microsoft.Extensions.Configuration;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Server;
using static NewDay.Localization.EU.Tests.EcbFeeds;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// The EU pack's <c>ecb-rates</c> schedule end to end through the scheduler: spec X59 (decision 17, imports backfill
/// every publication after the latest stored ECB row, in the occurrence's one plan) and X57 (decision 21, the fixed
/// local rates are recorded as <c>fixed</c>, never as ECB). The ECB feed is a local fake; 9 Nov 2026 is a Monday and
/// 17:00 Berlin is 16:00Z.
/// </summary>
public sealed class ScheduledEcbImportTests
{
    private const string Ecb = "ECB";

    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateTimeOffset Nov(int day, int hour, int minute = 0, int second = 0) => new(2026, 11, day, hour, minute, second, TimeSpan.Zero);

    private static DateOnly D(int day) => new(2026, 11, day);

    /// <summary>EUR per unit from an ECB quote, as the import converts it (X30).</summary>
    private static decimal PerUnit(decimal unitsPerEuro) => Math.Round(1m / unitsPerEuro, 10, MidpointRounding.AwayFromZero);

    /// <summary>The 90-day feed the fake serves once the ECB is back: newest first, up to <paramref name="through"/>.</summary>
    private static string NinetyDayThrough(int through) => Document(
        [.. new (int Day, string Cube)[]
        {
            (12, Day("2026-11-12", ("USD", "1.1640"), ("GBP", "0.8800"))),
            (11, Day("2026-11-11", ("USD", "1.1630"), ("GBP", "0.8790"))),
            (10, Day("2026-11-10", ("USD", "1.1620"), ("GBP", "0.8780"))),
            (9, Day("2026-11-09", ("USD", "1.1610"), ("GBP", "0.8770"))),
            (6, Day("2026-11-06", ("USD", "1.1600"), ("GBP", "0.8760"))),
        }.Where(d => d.Day <= through).Select(d => d.Cube)]);

    private static string DailyOf(int day) => Document(day switch
    {
        11 => Day("2026-11-11", ("USD", "1.1630"), ("GBP", "0.8790")),
        12 => Day("2026-11-12", ("USD", "1.1640"), ("GBP", "0.8800")),
        _ => throw new ArgumentOutOfRangeException(nameof(day)),
    });

    /// <summary>A EUR company with USD and GBP, ECB rates stored up to Mon 9 Nov, and the EU pack applied at <paramref name="appliedAt"/>.</summary>
    private static (InMemoryKernel Kernel, ManualClock Clock, ModuleCatalog Catalog) EuCompany(DateTimeOffset appliedAt)
    {
        var clock = new ManualClock(appliedAt);
        var catalog = ModuleCatalog.Build([new FinanceModule(), new MadeUpCountries(), new SchedulerModule(), new EuLocalizationModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        Command[] givens =
        [
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo SA", "12345678", "EUR", "XX", new DateOnly(2026, 1, 1)),
            new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2),
            new CreateCurrency(Guid.NewGuid(), "GBP", "Pound sterling", 2),
            new ImportExchangeRates(Guid.NewGuid(), Ecb, D(9), "EUR", [new ImportedRate("USD", 1.1610m), new ImportedRate("GBP", 0.8770m)]),
            new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode),
        ];
        foreach (var command in givens)
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Succeeded, $"Test setup: {command.GetType().Name} was refused: {string.Join("; ", result.Errors.Select(e => e.Code))}");
        }

        return (kernel, clock, catalog);
    }

    private static ScheduleRunner Runner(InMemoryKernel kernel, ModuleCatalog catalog, TimeProvider clock, params IExchangeRateSource[] sources) =>
        new(kernel, catalog, kernel, kernel, new AllowAll(), clock, [new ExchangeRateImportInput(sources)]);

    private static async Task<IReadOnlyList<ScheduleRunReport>> TickAsync(ScheduleRunner runner, ManualClock clock, DateTimeOffset at)
    {
        clock.Now = at;
        return await runner.RunDueAsync(Tenant, Ct);
    }

    private static int CurrencyEvents(InMemoryKernel kernel) =>
        kernel.Log.Count(e => e.Stream == FinanceStreams.Currency(Company, "USD") || e.Stream == FinanceStreams.Currency(Company, "GBP"));

    private static CurrencyState Currency(InMemoryKernel kernel, string code) =>
        kernel.State<CurrencyState>(FinanceStreams.Currency(Company, code)) ?? throw new InvalidOperationException($"No currency {code}.");

    // --- X59 backfill -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task X59_a_failed_tuesday_is_filled_in_on_wednesday_with_both_days_from_the_ecb()
    {
        // [SCENARIO] X59: the feed answers 503 on Tuesday at 17:00 Berlin (the run is Refused). On Wednesday the run
        // stores Tuesday's rates from the 90-day feed and Wednesday's, all with source ECB.
        var (kernel, clock, catalog) = EuCompany(Nov(10, 10));
        var handler = new FakeEcbHandler().Fail(FakeDaily, HttpStatusCode.ServiceUnavailable).Fail(FakeNinetyDay, HttpStatusCode.ServiceUnavailable);
        var runner = Runner(kernel, catalog, clock, new EcbExchangeRateSource(new HttpClient(handler), FakeDaily, FakeNinetyDay));

        var tuesday = Assert.Single(await TickAsync(runner, clock, Nov(10, 16, 0, 30)));
        Assert.Equal(ScheduleRunOutcome.Refused, tuesday.Outcome);
        Assert.Contains(tuesday.Errors, e => e.Code == FinanceErrors.CurrencySourceUnavailable);
        Assert.DoesNotContain(Currency(kernel, "USD").Rates, r => r.ValidFrom == D(10));

        handler.Serve(FakeDaily, DailyOf(11)).Serve(FakeNinetyDay, NinetyDayThrough(11));
        var auditBefore = kernel.Audit.Count;
        var wednesday = await TickAsync(runner, clock, Nov(11, 16, 0, 30));

        Assert.Equal((Nov(11, 16), ScheduleRunOutcome.Succeeded), (wednesday[^1].Occurrence, wednesday[^1].Outcome));
        var usd = Currency(kernel, "USD");
        Assert.Contains(new ExchangeRate(D(10), PerUnit(1.1620m), Ecb), usd.Rates);
        Assert.Contains(new ExchangeRate(D(11), PerUnit(1.1630m), Ecb), usd.Rates);
        Assert.Contains(new ExchangeRate(D(9), PerUnit(1.1610m), Ecb), usd.Rates);
        var gbp = Currency(kernel, "GBP");
        Assert.Contains(new ExchangeRate(D(10), PerUnit(0.8780m), Ecb), gbp.Rates);
        Assert.Contains(new ExchangeRate(D(11), PerUnit(0.8790m), Ecb), gbp.Rates);

        // The whole backfill is the occurrence's one plan (decision 17), so it commits with its run record or not at all.
        var plan = Schedules.PlanId(Tenant, Company, EuLocalizationModule.EcbScheduleCode, Nov(11, 16));
        var imports = kernel.Audit.Skip(auditBefore).Where(a => a.CommandName == "currency.import-rates").ToArray();
        Assert.All(imports, a => Assert.Equal(plan, a.PlanId));
        Assert.Superset(new HashSet<DateOnly> { D(10), D(11) }, imports.Select(a => Assert.IsType<ImportExchangeRates>(a.Command).RateDate).ToHashSet());
        Assert.Contains(handler.Requests, u => u == FakeNinetyDay);
    }

    [Fact]
    public async Task X59_running_again_after_the_backfill_changes_no_rate()
    {
        // [SCENARIO] X59, X74: the 18:00 Berlin retry of Wednesday re-imports what is stored: no currency event.
        var (kernel, clock, catalog) = EuCompany(Nov(10, 10));
        var handler = new FakeEcbHandler().Fail(FakeDaily, HttpStatusCode.ServiceUnavailable).Fail(FakeNinetyDay, HttpStatusCode.ServiceUnavailable);
        var runner = Runner(kernel, catalog, clock, new EcbExchangeRateSource(new HttpClient(handler), FakeDaily, FakeNinetyDay));
        await TickAsync(runner, clock, Nov(10, 16, 0, 30));
        handler.Serve(FakeDaily, DailyOf(11)).Serve(FakeNinetyDay, NinetyDayThrough(11));
        await TickAsync(runner, clock, Nov(11, 16, 0, 30));
        Assert.Contains(Currency(kernel, "USD").Rates, r => r.ValidFrom == D(10));
        var currencyEvents = CurrencyEvents(kernel);
        var usd = Currency(kernel, "USD");
        var gbp = Currency(kernel, "GBP");

        var retry = await TickAsync(runner, clock, Nov(11, 17, 0, 30));

        Assert.Equal((Nov(11, 17), ScheduleRunOutcome.Succeeded), (retry[^1].Occurrence, retry[^1].Outcome));
        Assert.Equal(currencyEvents, CurrencyEvents(kernel));
        Assert.Equal(usd.Version, Currency(kernel, "USD").Version);
        Assert.Equal(gbp.Version, Currency(kernel, "GBP").Version);
    }

    [Fact]
    public async Task X59_working_days_missed_while_the_worker_was_down_are_filled_by_the_next_run()
    {
        // [SCENARIO] X59: down from Monday 10:00 to Thursday 17:00:30 Berlin. Mon–Wed are one Missed record; the Thursday
        // run stores Tuesday's, Wednesday's and Thursday's rates.
        var (kernel, clock, catalog) = EuCompany(Nov(9, 10));
        var handler = new FakeEcbHandler().Serve(FakeDaily, DailyOf(12)).Serve(FakeNinetyDay, NinetyDayThrough(12));
        var runner = Runner(kernel, catalog, clock, new EcbExchangeRateSource(new HttpClient(handler), FakeDaily, FakeNinetyDay));

        var reports = await TickAsync(runner, clock, Nov(12, 16, 0, 30));

        Assert.Equal((Nov(12, 16), ScheduleRunOutcome.Succeeded), (reports[^1].Occurrence, reports[^1].Outcome));
        var usd = Currency(kernel, "USD");
        Assert.Contains(new ExchangeRate(D(10), PerUnit(1.1620m), Ecb), usd.Rates);
        Assert.Contains(new ExchangeRate(D(11), PerUnit(1.1630m), Ecb), usd.Rates);
        Assert.Contains(new ExchangeRate(D(12), PerUnit(1.1640m), Ecb), usd.Rates);
        Assert.Equal(new ExchangeRate(D(9), PerUnit(1.1610m), Ecb), usd.RateOn(D(9)));
    }

    // --- X57 fixed rates are recorded as fixed ---------------------------------------------------------------------------------

    [Fact]
    public async Task X57_in_development_the_ecb_schedule_runs_on_the_fixed_rates_and_records_them_as_fixed()
    {
        // [SCENARIO] X57, decision 21: no URL in Development. The ecb-rates schedule ({"source":"ECB"}) runs, but the rates
        // it stores say where they came from: source "fixed", and the provenance does not claim the ECB either.
        var clock = new ManualClock(Nov(6, 10));
        var catalog = ModuleCatalog.Build([new FinanceModule(), new MadeUpCountries(), new SchedulerModule(), new EuLocalizationModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        foreach (var command in new Command[]
                 {
                     new CreateCompany(Guid.NewGuid(), Company.Value, "Demo SA", "12345678", "EUR", "XX", new DateOnly(2026, 1, 1)),
                     new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2),
                     new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode),
                 })
        {
            Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Succeeded, $"Test setup: {command.GetType().Name} was refused.");
        }

        using var http = new HttpClient(new FakeEcbHandler());
        var sources = Distribution.ExchangeRateSources(new ConfigurationBuilder().Build(), http, new FakeEnvironment("Development"));
        var runner = Runner(kernel, catalog, clock, [.. sources]);

        var reports = await TickAsync(runner, clock, Nov(6, 16, 0, 30));

        Assert.Equal((Nov(6, 16), ScheduleRunOutcome.Succeeded), (reports[^1].Occurrence, reports[^1].Outcome));
        var usd = Currency(kernel, "USD");
        var expected = PerUnit(FixedExchangeRateSource.LocalRates.Single(r => r.Currency == "USD").Rate);
        Assert.Contains(new ExchangeRate(D(6), expected, FixedExchangeRateSource.FixedOrigin), usd.Rates);
        Assert.All(usd.Rates, r => Assert.Equal("fixed", r.Source));
        var imports = kernel.Audit.Where(a => a.CommandName == "currency.import-rates").ToArray();
        Assert.NotEmpty(imports);
        Assert.All(imports, a => Assert.Equal("fixed", Assert.IsType<ImportExchangeRates>(a.Command).Source));
        Assert.DoesNotContain(imports.SelectMany(a => a.Provenance.Sources), s => s.Kind == ExchangeRateImportInput.SourceKind && s.Id.StartsWith("ECB:", StringComparison.Ordinal));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
