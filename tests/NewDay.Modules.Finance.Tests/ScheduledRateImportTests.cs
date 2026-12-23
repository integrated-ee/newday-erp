using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec §5 (X21, X53–X55) in the finance core: rate sources are I/O outside handlers; the scheduler's
/// <see cref="ExchangeRateImportInput"/> fetches a publication and fills in currency.import-rates; the
/// rates enter only through that command. Sources here are fictional ("XRATE"); the real ECB source is
/// in Localization.EU.
/// </summary>
public sealed class ScheduledRateImportTests
{
    private const string Source = "XRATE";

    private static readonly DateTimeOffset Friday17Berlin = new(2026, 11, 6, 16, 0, 0, TimeSpan.Zero);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static FixedExchangeRateSource Fixed(string code = Source) =>
        new(code, "EUR", [new ImportedRate("USD", 1.1600m), new ImportedRate("GBP", 0.8700m)]);

    private static ScheduledInputRequest Request(Command command, DateOnly date, int step = 0) =>
        new(TestContexts.Default, "rates", step, Friday17Berlin, date, command);

    private static ImportExchangeRates Partial(string source = Source) => new(Guid.NewGuid(), source, default, null!, null!);

    // --- X53 the fixed source ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("2026-11-06", "2026-11-06")]
    [InlineData("2026-11-07", "2026-11-06")]
    [InlineData("2026-11-08", "2026-11-06")]
    [InlineData("2026-11-09", "2026-11-09")]
    public async Task X53_the_fixed_source_publishes_its_rates_every_weekday(string asked, string published)
    {
        var publication = await Fixed().FetchAsync(Day(asked), Ct);

        Assert.NotNull(publication);
        Assert.Equal((Source, Day(published), "EUR", RateQuotation.UnitsPerBase), (publication.Source, publication.RateDate, publication.BaseCurrency, publication.Quotation));
        Assert.Equal(new[] { ("USD", 1.1600m), ("GBP", 0.8700m) }, publication.Rates.Select(r => (r.Currency, r.Rate)).ToArray());
        Assert.Equal("fixed", publication.Origin);
        Assert.Matches("^sha256:[0-9a-f]{64}$", publication.ContentHash);
    }

    [Fact]
    public async Task X53_the_same_publication_has_the_same_hash_and_another_day_another()
    {
        var friday = await Fixed().FetchAsync(Day("2026-11-06"), Ct);
        var saturday = await Fixed().FetchAsync(Day("2026-11-07"), Ct);
        var monday = await Fixed().FetchAsync(Day("2026-11-09"), Ct);

        Assert.Equal(friday!.ContentHash, saturday!.ContentHash);
        Assert.NotEqual(friday.ContentHash, monday!.ContentHash);
    }

    [Fact]
    public void X53_the_local_rates_are_the_documented_fixed_set() =>
        Assert.Equal(
            new[] { ("USD", 1.1600m), ("GBP", 0.8700m), ("SEK", 11.2000m), ("NOK", 11.7000m), ("CHF", 0.9400m), ("JPY", 177.00m) },
            FixedExchangeRateSource.LocalRates.Select(r => (r.Currency, r.Rate)).ToArray());

    // --- X21, X54, X55 the input --------------------------------------------------------------------------------

    [Fact]
    public void X21_the_input_prepares_currency_import_rates() =>
        Assert.Equal("currency.import-rates", new ExchangeRateImportInput([]).Command);

    [Fact]
    public async Task X54_the_input_fills_in_the_publication_and_names_it_with_its_hash()
    {
        var partial = Partial();
        var result = await new ExchangeRateImportInput([Fixed("OTHER"), Fixed()]).PrepareAsync(Request(partial, Day("2026-11-07")), Ct);

        Assert.Empty(result.Errors);
        var command = Assert.IsType<ImportExchangeRates>(result.Command);
        Assert.Equal((partial.CommandId, Source, Day("2026-11-06"), "EUR", RateQuotation.UnitsPerBase), (command.CommandId, command.Source, command.RateDate, command.BaseCurrency, command.Quotation));
        Assert.Equal(new[] { ("USD", 1.1600m), ("GBP", 0.8700m) }, command.Rates.Select(r => (r.Currency, r.Rate)).ToArray());
        var source = Assert.Single(result.Sources ?? []);
        Assert.Equal((ExchangeRateImportInput.SourceKind, "XRATE:2026-11-06"), (source.Kind, source.Id));
        Assert.Matches("^sha256:[0-9a-f]{64}$", source.ContentHash);
    }

    [Fact]
    public async Task X55_an_unknown_source_is_refused_on_the_steps_source_argument()
    {
        var result = await new ExchangeRateImportInput([Fixed()]).PrepareAsync(Request(Partial("NOPE"), Day("2026-11-06"), step: 2), Ct);

        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal((FinanceErrors.CurrencySourceUnknown, "steps[2].arguments.source"), (error.Code, error.Field));
    }

    [Fact]
    public async Task X55_a_source_that_fails_or_has_nothing_is_unavailable_never_an_exception()
    {
        var failing = await new ExchangeRateImportInput([new FailingSource()]).PrepareAsync(Request(Partial("DOWN"), Day("2026-11-06")), Ct);
        var empty = await new ExchangeRateImportInput([new EmptySource()]).PrepareAsync(Request(Partial("EMPTY"), Day("2026-11-06")), Ct);

        Assert.Equal(FinanceErrors.CurrencySourceUnavailable, Assert.Single(failing.Errors).Code);
        Assert.Equal(FinanceErrors.CurrencySourceUnavailable, Assert.Single(empty.Errors).Code);
        Assert.Null(failing.Command);
        Assert.Null(empty.Command);
    }

    // --- the schedule end to end ---------------------------------------------------------------------------------

    [Fact]
    public void X1_a_schedule_of_currency_import_rates_needs_only_the_source() =>
        // [SCENARIO] X1: the rates, date and base are filled in at run time by the input; saving the schedule must
        // accept the partial arguments.
        FinanceScenario(new SchedulerModule())
            .GivenExecuted(NewCompany())
            .When(new CreateSchedule(Guid.NewGuid(), "rates", "Daily rates", [new ScheduledStep("currency.import-rates", Json("""{"source":"XRATE"}"""))], new Recurrence("0 17 * * 1-5", "Europe/Berlin")))
            .ThenNoEvents();

    [Theory]
    [InlineData("""{}""")]
    [InlineData("""{"rateDate":"2026-11-06"}""")]
    public void X8_a_rates_schedule_without_its_source_is_refused_at_save(string arguments) =>
        // [SCENARIO] X8, decision 19: the input fills the date, base and rates, never the source; without it the step
        // could never run, so it is refused when saved.
        FinanceScenario(new SchedulerModule())
            .GivenExecuted(NewCompany())
            .When(new CreateSchedule(Guid.NewGuid(), "rates", "Daily rates", [new ScheduledStep("currency.import-rates", Json(arguments))], new Recurrence("0 17 * * 1-5", "Europe/Berlin")))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");

    [Fact]
    public void X8_a_manual_rate_schedule_must_name_every_member_no_input_fills() =>
        // [SCENARIO] currency.set-exchange-rate has no scheduled input: its currency, date and rate are all required.
        FinanceScenario(new SchedulerModule())
            .GivenExecuted(NewCompany())
            .When(new CreateSchedule(Guid.NewGuid(), "usd", "USD rate", [new ScheduledStep("currency.set-exchange-rate", Json("""{"currency":"USD","rate":0.92}"""))], new Recurrence("0 17 * * 1-5", "Europe/Berlin")))
            .ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");

    [Fact]
    public void X2_company_create_cannot_be_scheduled() =>
        FinanceScenario(new SchedulerModule())
            .When(new CreateSchedule(Guid.NewGuid(), "companies", "Companies", [new ScheduledStep("company.create", Json("""{"name":"X"}"""))], new Recurrence("0 17 * * 1-5", "Europe/Berlin")))
            .ThenRefused(ScheduleErrorCodes.CommandNotSchedulable, "steps[0].command");

    [Fact]
    public async Task X54_the_scheduled_import_sets_the_days_rates_from_the_source_and_audits_the_publication()
    {
        // [SCENARIO] X54: Friday 6 Nov, 17:00 Berlin: the run fetches the 6 Nov publication and USD gets 1 / 1.16.
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 6, 10, 0, 0, TimeSpan.Zero));
        var catalog = ModuleCatalog.Build([new FinanceModule(), new MadeUpCountries(), new SchedulerModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        foreach (var command in new Command[]
                 {
                     NewCompany(),
                     new CreateCurrency(Id(), "USD", "US dollar", 2),
                     new CreateSchedule(Guid.NewGuid(), "rates", "Daily rates", [new ScheduledStep("currency.import-rates", Json("""{"source":"XRATE"}"""))], new Recurrence("0 17 * * 1-5", "Europe/Berlin")),
                 })
        {
            Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Succeeded);
        }

        clock.Now = Friday17Berlin.AddSeconds(30);
        var runner = new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowAll(), clock, [new ExchangeRateImportInput([Fixed()])]);
        var report = Assert.Single(await runner.RunDueAsync(TestContexts.Default.Tenant, Ct));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        var usd = kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "USD"));
        Assert.Equal(new ExchangeRate(Day("2026-11-06"), 0.8620689655m, Source), Assert.Single(usd!.Rates));
        var import = Assert.Single(kernel.Audit, a => a.CommandName == "currency.import-rates");
        Assert.Contains(import.Provenance.Sources, s => s.Kind == ExchangeRateImportInput.SourceKind && s.Id == "XRATE:2026-11-06" && s.ContentHash!.StartsWith("sha256:", StringComparison.Ordinal));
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

    private sealed class FailingSource : IExchangeRateSource
    {
        public string Code => "DOWN";

        public Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default) =>
            throw new HttpRequestException("The feed did not answer.");
    }

    private sealed class EmptySource : IExchangeRateSource
    {
        public string Code => "EMPTY";

        public Task<RatePublication?> FetchAsync(DateOnly onOrBefore, CancellationToken cancellationToken = default) =>
            Task.FromResult<RatePublication?>(null);
    }
}
