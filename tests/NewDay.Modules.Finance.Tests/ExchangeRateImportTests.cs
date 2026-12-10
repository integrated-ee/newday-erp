using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md §3 (X30–X36): currency.import-rates sets the rates of one
/// publication for the currencies the company has, with the source recorded. Re-importing a day changes
/// nothing; a correction is a new version. Every scenario also simulates (the scenario DSL compares
/// simulate and execute). The source code "XRATE" is fictional: the finance core names no real source.
/// </summary>
public sealed class ExchangeRateImportTests
{
    private const string Source = "XRATE";

    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static StreamId UsdStream => FinanceStreams.Currency(Company, "USD");

    private static StreamId GbpStream => FinanceStreams.Currency(Company, "GBP");

    private static CreateCurrency Currency(string code, string name) => new(Id(), code, name, 2);

    private static Scenario WithUsdAndGbp() => WithCompany().GivenExecuted(Currency("USD", "US dollar"), Currency("GBP", "Pound sterling"));

    private static ImportExchangeRates Import(DateOnly date, params (string Currency, decimal Rate)[] rates) =>
        new(Id(), Source, date, "EUR", [.. rates.Select(r => new ImportedRate(r.Currency, r.Rate))], RateQuotation.UnitsPerBase);

    /// <summary>The X30 publication: USD 1.1590, GBP 0.8750 and JPY 176.12 per euro.</summary>
    private static ImportExchangeRates X30() => Import(Nov5, ("USD", 1.1590m), ("GBP", 0.8750m), ("JPY", 176.12m));

    [Fact]
    public void X30_an_import_sets_a_new_version_of_every_created_currency_from_the_rate_date_with_its_source()
    {
        // [SCENARIO] X30: 1 / 1.1590 = 0.86281276962... -> 0.8628127696; 1 / 0.8750 = 1.142857142857... -> 1.1428571429
        // (half away from zero, 10 decimals). JPY is published but the company has no JPY: ignored.
        var result = WithUsdAndGbp()
            .When(X30())
            .ThenEventsIn(UsdStream, new ExchangeRateSet("USD", 2, Nov5, 0.8628127696m, Source))
            .ThenEventsIn(GbpStream, new ExchangeRateSet("GBP", 2, Nov5, 1.1428571429m, Source))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.8628127696m, Source)], 2))
            .ThenState(GbpStream, new CurrencyState("GBP", "Pound sterling", 2, [new ExchangeRate(Nov5, 1.1428571429m, Source)], 2));

        Assert.Equal(2, result.Executed.Events.Count);
        Assert.Null(result.Kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "JPY")));
    }

    [Fact]
    public void X30_rates_of_other_dates_stay_and_the_table_stays_ordered()
    {
        var result = WithUsdAndGbp()
            .GivenExecuted(Import(new DateOnly(2026, 11, 6), ("USD", 1.1600m)))
            .When(Import(Nov5, ("USD", 1.1590m)));

        var usd = result.Kernel.State<CurrencyState>(UsdStream);
        Assert.NotNull(usd);
        Assert.Equal(
            new[] { (Nov5, 0.8628127696m), (new DateOnly(2026, 11, 6), 0.8620689655m) },
            usd.Rates.Select(r => (r.ValidFrom, r.Rate)).ToArray());
    }

    [Fact]
    public void X31_importing_the_same_publication_again_changes_nothing() =>
        WithUsdAndGbp()
            .GivenExecuted(X30())
            .When(X30())
            .ThenNoEvents()
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.8628127696m, Source)], 2));

    [Fact]
    public void X32_a_corrected_rate_for_a_past_day_is_a_new_version_and_the_old_one_stays_in_history()
    {
        // [SCENARIO] X32: USD corrected to 1.1600 -> 0.8620689655, version 3; GBP has the same rate: nothing.
        var result = WithUsdAndGbp()
            .GivenExecuted(X30())
            .When(Import(Nov5, ("USD", 1.1600m), ("GBP", 0.8750m)))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov5, 0.8620689655m, Source))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.8620689655m, Source)], 3));

        var history = result.Kernel.Log.Where(e => e.Stream == UsdStream).Select(e => e.Event).OfType<ExchangeRateSet>().ToArray();
        Assert.Equal(new[] { 0.8628127696m, 0.8620689655m }, history.Select(e => e.Rate).ToArray());
    }

    [Fact]
    public void X33_an_import_replaces_the_days_manual_rate_and_records_its_source() =>
        WithUsdAndGbp()
            .GivenExecuted(new SetExchangeRate(Id(), "USD", Nov5, 0.92m))
            .When(Import(Nov5, ("USD", 1.1590m)))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov5, 0.8628127696m, Source))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.8628127696m, Source)], 3));

    [Fact]
    public void X33_the_same_rate_from_another_source_is_a_new_version_so_the_source_is_always_true() =>
        WithUsdAndGbp()
            .GivenExecuted(new SetExchangeRate(Id(), "USD", Nov5, 0.8628127696m))
            .When(Import(Nov5, ("USD", 1.1590m)))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov5, 0.8628127696m, Source));

    [Fact]
    public void X33_a_manual_rate_set_after_an_import_has_no_source()
    {
        // [SCENARIO] currency.set-exchange-rate stays the manual way: its row carries no source, so no publication
        // calendar applies to it.
        WithUsdAndGbp()
            .GivenExecuted(X30())
            .When(new SetExchangeRate(Id(), "USD", Nov5, 0.86m))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov5, 0.86m))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov5, 0.86m)], 3));
    }

    [Fact]
    public void X34_base_per_unit_rates_are_taken_as_they_are() =>
        WithUsdAndGbp()
            .When(new ImportExchangeRates(Id(), Source, Nov5, "EUR", [new ImportedRate("USD", 0.9200m)], RateQuotation.BasePerUnit))
            .ThenEvents(new ExchangeRateSet("USD", 2, Nov5, 0.92m, Source));

    [Fact]
    public void X34_inverting_rounds_half_away_from_zero_at_10_decimals()
    {
        // [SCENARIO] 1 / 176.12 = 0.0056779468544... -> 0.0056779469 (JPY created this time).
        WithCompany()
            .GivenExecuted(new CreateCurrency(Id(), "JPY", "Yen", 0))
            .When(Import(Nov5, ("JPY", 176.12m)))
            .ThenEvents(new ExchangeRateSet("JPY", 2, Nov5, 0.0056779469m, Source));
    }

    [Fact]
    public void X35_an_import_in_another_base_currency_is_refused() =>
        WithUsdAndGbp()
            .When(X30() with { BaseCurrency = "USD" })
            .ThenRefused(FinanceErrors.CurrencyImportBaseMismatch, "baseCurrency");

    [Fact]
    public void X36_a_rate_not_above_zero_is_refused_on_its_line() =>
        WithUsdAndGbp().When(Import(Nov5, ("USD", 1.1590m), ("GBP", 0m))).ThenRefused(FinanceErrors.CurrencyRateInvalid, "rates[1].rate");

    [Fact]
    public void X36_a_negative_rate_is_refused_on_its_line() =>
        WithUsdAndGbp().When(Import(Nov5, ("USD", -1.1590m))).ThenRefused(FinanceErrors.CurrencyRateInvalid, "rates[0].rate");

    [Fact]
    public void X36_a_currency_listed_twice_is_refused() =>
        WithUsdAndGbp().When(Import(Nov5, ("USD", 1.1590m), ("USD", 1.1600m))).ThenRefused(FinanceErrors.CurrencyImportDuplicate, "rates[1].currency");

    [Fact]
    public void X36_an_import_without_rates_is_refused() =>
        WithUsdAndGbp().When(Import(Nov5)).ThenRefused(FinanceErrors.CurrencyImportEmpty, "rates");

    [Theory]
    [InlineData("ecb rates")]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    [InlineData("A/B")]
    public void X36_a_malformed_source_code_is_refused(string source) =>
        WithUsdAndGbp().When(X30() with { Source = source }).ThenRefused(FinanceErrors.CurrencySourceInvalid, "source");

    [Fact]
    public void X36_a_malformed_currency_code_is_refused_on_its_line() =>
        WithUsdAndGbp().When(Import(Nov5, ("usd", 1.1590m))).ThenRefused(FinanceErrors.CurrencyCodeInvalid, "rates[0].currency");

    [Fact]
    public void X36_a_base_per_unit_rate_with_more_than_10_decimals_is_refused() =>
        WithUsdAndGbp()
            .When(new ImportExchangeRates(Id(), Source, Nov5, "EUR", [new ImportedRate("USD", 0.92000000001m)], RateQuotation.BasePerUnit))
            .ThenRefused(FinanceErrors.CurrencyRateInvalid, "rates[0].rate");

    [Fact]
    public void X36_an_import_for_a_company_that_does_not_exist_is_refused() =>
        FinanceScenario().When(X30()).ThenRefused(FinanceErrors.CompanyNotFound);

    [Fact]
    public void X36_nothing_of_a_refused_import_is_written()
    {
        // [SCENARIO] One bad line refuses the whole publication: no partial day.
        var result = WithUsdAndGbp().When(Import(Nov5, ("USD", 1.1590m), ("GBP", 0m))).ThenRefused(FinanceErrors.CurrencyRateInvalid);

        Assert.Empty(result.Kernel.State<CurrencyState>(UsdStream)!.Rates);
    }

    [Fact]
    public void The_import_command_is_labelled_in_both_languages_and_registered_under_its_contract_name()
    {
        var commands = ModuleCatalog.Build([new FinanceModule()]).Commands;

        Assert.Equal("currency.import-rates", commands[typeof(ImportExchangeRates)]);
        foreach (var language in new[] { "en", "et" })
        {
            Assert.Single(typeof(ImportExchangeRates).GetCustomAttributes(typeof(LabelAttribute), false).Cast<LabelAttribute>(), l => l.Language == language);
        }
    }
}
