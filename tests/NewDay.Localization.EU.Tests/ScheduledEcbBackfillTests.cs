using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Localization.EU.Tests.EcbFeeds;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Second review of PR #226: decision 27 (a backfilled older publication fills only dates a currency has no rate for;
/// the latest publication still replaces a manual rate of its date, X33) and the stored scopes of a schedule a
/// scheduled run saves (minor 2). The ECB feed is a local fake; 17:00 Berlin is 16:00Z in November.
/// </summary>
public sealed class ScheduledEcbBackfillTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly D(int day) => new(2026, 11, day);

    private static DateTimeOffset Nov(int day, int hour, int minute = 0, int second = 0) => new(2026, 11, day, hour, minute, second, TimeSpan.Zero);

    private static decimal PerUnit(decimal unitsPerEuro) => Math.Round(1m / unitsPerEuro, 10, MidpointRounding.AwayFromZero);

    private static ImportExchangeRates Ecb(int day, decimal usd, decimal gbp) =>
        new(Guid.NewGuid(), "ECB", D(day), "EUR", [new ImportedRate("USD", usd), new ImportedRate("GBP", gbp)]);

    private static (InMemoryKernel Kernel, ManualClock Clock, ModuleCatalog Catalog) EuCompany(DateTimeOffset at, params Command[] more)
    {
        var clock = new ManualClock(at);
        var catalog = ModuleCatalog.Build([new FinanceModule(), new MadeUpCountries(), new SchedulerModule(), new EuLocalizationModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        Command[] givens =
        [
            new CreateCompany(Guid.NewGuid(), Company.Value, "Demo SA", "12345678", "EUR", "XX", new DateOnly(2026, 1, 1)),
            new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2),
            new CreateCurrency(Guid.NewGuid(), "GBP", "Pound sterling", 2),
            .. more,
            new ApplyCountryPack(Guid.NewGuid(), EuLocalizationModule.PackCode),
        ];
        foreach (var command in givens)
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Succeeded, $"Test setup: {command.GetType().Name} was refused: {string.Join("; ", result.Errors.Select(e => e.Code))}");
        }

        return (kernel, clock, catalog);
    }

    private static async Task<IReadOnlyList<ScheduleRunReport>> TickAsync(InMemoryKernel kernel, ModuleCatalog catalog, ManualClock clock, DateTimeOffset at, FakeEcbHandler handler)
    {
        clock.Now = at;
        var input = new ExchangeRateImportInput([new EcbExchangeRateSource(new HttpClient(handler), FakeDaily, FakeNinetyDay)]);
        return await new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowAll(), clock, [input]).RunDueAsync(Tenant, Ct);
    }

    private static ExchangeRate? Rate(InMemoryKernel kernel, string currency, DateOnly day) =>
        kernel.State<CurrencyState>(FinanceStreams.Currency(Company, currency))?.Rates.SingleOrDefault(r => r.ValidFrom == day);

    [Fact]
    public async Task Decision_27_a_backfilled_day_never_overwrites_a_rate_set_by_hand()
    {
        // ECB rows up to Mon 9 Nov; someone set USD of Tue 10 Nov by hand. The Wed run backfills Tue from the 90-day
        // feed: GBP gets Tue's ECB rate, USD keeps the manual one; Wed's rates are stored for both.
        var (kernel, clock, catalog) = EuCompany(Nov(9, 10), Ecb(9, 1.1610m, 0.8770m), new SetExchangeRate(Guid.NewGuid(), "USD", D(10), 0.85m));
        var handler = new FakeEcbHandler()
            .Serve(FakeDaily, Document(Day("2026-11-11", ("USD", "1.1630"), ("GBP", "0.8790"))))
            .Serve(FakeNinetyDay, Document(
                Day("2026-11-11", ("USD", "1.1630"), ("GBP", "0.8790")),
                Day("2026-11-10", ("USD", "1.1620"), ("GBP", "0.8780")),
                Day("2026-11-09", ("USD", "1.1610"), ("GBP", "0.8770"))));

        var reports = await TickAsync(kernel, catalog, clock, Nov(11, 16, 0, 30), handler);

        Assert.Equal(ScheduleRunOutcome.Succeeded, reports[^1].Outcome);
        Assert.Equal(new ExchangeRate(D(10), 0.85m), Rate(kernel, "USD", D(10)));
        Assert.Equal(new ExchangeRate(D(10), PerUnit(0.8780m), "ECB"), Rate(kernel, "GBP", D(10)));
        Assert.Equal(new ExchangeRate(D(11), PerUnit(1.1630m), "ECB"), Rate(kernel, "USD", D(11)));
        Assert.Equal(new ExchangeRate(D(11), PerUnit(0.8790m), "ECB"), Rate(kernel, "GBP", D(11)));
    }

    [Fact]
    public async Task Decision_27_the_latest_publication_still_replaces_a_manual_rate_of_its_date()
    {
        // [SCENARIO] X33 through the schedule: USD of Wed 11 Nov was set by hand that morning; the 17:00 import replaces it.
        var (kernel, clock, catalog) = EuCompany(Nov(10, 10), Ecb(10, 1.1620m, 0.8780m), new SetExchangeRate(Guid.NewGuid(), "USD", D(11), 0.85m));
        var handler = new FakeEcbHandler().Serve(FakeDaily, Document(Day("2026-11-11", ("USD", "1.1630"), ("GBP", "0.8790"))));

        var reports = await TickAsync(kernel, catalog, clock, Nov(11, 16, 0, 30), handler);

        Assert.Equal(ScheduleRunOutcome.Succeeded, reports[^1].Outcome);
        Assert.Equal(new ExchangeRate(D(11), PerUnit(1.1630m), "ECB"), Rate(kernel, "USD", D(11)));
        Assert.DoesNotContain(FakeNinetyDay, handler.Requests);
    }

    [Fact]
    public async Task A_schedule_saved_by_a_scheduled_run_stores_the_running_schedules_scopes()
    {
        // [SCENARIO] Minor 2: a schedule that applies the EU pack, saved with scopes [setup.admin], runs; the ecb-rates
        // schedule the pack saves in that run stores the same scopes, so its own runs have the same ceiling.
        var clock = new ManualClock(Nov(9, 10));
        var catalog = ModuleCatalog.Build([new FinanceModule(), new MadeUpCountries(), new SchedulerModule(), new EuLocalizationModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        using var arguments = JsonDocument.Parse("""{"packCode":"EU"}""");
        var admin = TestContexts.Default with { Scopes = ["setup.admin"] };
        foreach (var command in new Command[]
                 {
                     new CreateCompany(Guid.NewGuid(), Company.Value, "Demo SA", "12345678", "EUR", "XX", new DateOnly(2026, 1, 1)),
                     new CreateSchedule(Guid.NewGuid(), "eu-pack", "Apply the EU pack", [new ScheduledStep("countrypack.apply", arguments.RootElement.Clone())], new Recurrence("0 12 * * *", "UTC")),
                 })
        {
            Assert.True(kernel.Execute(admin, CommandPlan.Of(command)).Succeeded, $"Test setup: {command.GetType().Name} was refused.");
        }

        clock.Now = Nov(9, 12, 0, 30);
        var report = Assert.Single(await new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowAll(), clock).RunDueAsync(Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var ecb = kernel.State<ScheduleState>(Schedules.Record(Company, EuLocalizationModule.EcbScheduleCode));
        Assert.NotNull(ecb);
        Assert.Equal(new[] { "setup.admin" }, ecb.Scopes);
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
