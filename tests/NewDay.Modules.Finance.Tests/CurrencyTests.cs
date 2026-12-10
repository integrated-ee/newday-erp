using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec V7's setup: currency.create and currency.set-exchange-rate. A currency is a company's record of a
/// foreign currency (never the base currency, which company.create sets) with a dated rate table; every
/// change is a new version, and setting a rate for a date that has one replaces it.
/// </summary>
public sealed class CurrencyTests
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static CreateCurrency Usd(string code = "USD", string name = "US dollar", int decimals = 2) => new(Id(), code, name, decimals);

    private static SetExchangeRate Rate(DateOnly validFrom, decimal rate, string currency = "USD") => new(Id(), currency, validFrom, rate);

    private static StreamId UsdStream => FinanceStreams.Currency(Company, "USD");

    // --- currency.create ---------------------------------------------------------------------------

    [Fact]
    public void Creating_a_currency_records_version_1_without_rates()
    {
        // [SCENARIO] V7 setup: USD with 2 decimals; rates come separately, so a new currency has none yet.
        WithCompany()
            .When(Usd())
            .ThenEvents(new CurrencyCreated("USD", "US dollar", 2))
            .ThenEventsIn(UsdStream, new CurrencyCreated("USD", "US dollar", 2))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [], 1));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(4)]
    public void Decimals_from_0_to_4_are_accepted(int decimals) =>
        // [SCENARIO] 0 (e.g. yen) to 4 decimals is what Money supports.
        WithCompany()
            .When(Usd(decimals: decimals))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", decimals, [], 1));

    [Theory]
    [InlineData("usd")]
    [InlineData("US")]
    [InlineData("USDX")]
    [InlineData("U5D")]
    [InlineData("")]
    public void A_code_that_is_not_three_uppercase_letters_is_refused(string code) =>
        // [SCENARIO] ISO 4217 codes; the code is part of the stream key, so it is checked before any read.
        WithCompany()
            .When(Usd(code: code))
            .ThenRefused(FinanceErrors.CurrencyCodeInvalid, "code");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    public void A_currency_without_a_name_is_refused(string name) =>
        WithCompany()
            .When(Usd(name: name))
            .ThenRefused(FinanceErrors.CurrencyNameRequired, "name");

    [Theory]
    [InlineData(-1)]
    [InlineData(5)]
    public void Decimals_outside_0_to_4_are_refused(int decimals) =>
        WithCompany()
            .When(Usd(decimals: decimals))
            .ThenRefused(FinanceErrors.CurrencyDecimalsInvalid, "decimals");

    [Fact]
    public void Every_field_error_of_a_currency_is_reported_together() =>
        WithCompany()
            .When(new CreateCurrency(Id(), "us", "", 9))
            .ThenRefused(FinanceErrors.CurrencyCodeInvalid, "code")
            .ThenRefused(FinanceErrors.CurrencyNameRequired, "name")
            .ThenRefused(FinanceErrors.CurrencyDecimalsInvalid, "decimals");

    [Fact]
    public void The_base_currency_cannot_be_created_as_a_foreign_currency()
    {
        // [SCENARIO] EUR is the company's base currency (rate 1 by definition); a EUR record with its own
        // rates would let two answers exist for "1 EUR in EUR".
        WithCompany()
            .When(Usd(code: "EUR", name: "Euro"))
            .ThenRefused(FinanceErrors.CurrencyIsBase, "code");
    }

    [Fact]
    public void A_second_currency_with_the_same_code_is_refused() =>
        WithCompany()
            .GivenExecuted(Usd())
            .When(Usd(name: "Dollar"))
            .ThenRefused(FinanceErrors.CurrencyDuplicate, "code");

    [Fact]
    public void A_currency_of_a_company_that_does_not_exist_is_refused() =>
        FinanceScenario()
            .When(Usd())
            .ThenRefused(FinanceErrors.CompanyNotFound);

    // --- currency.set-exchange-rate ------------------------------------------------------------------

    [Fact]
    public void Setting_a_rate_makes_version_2_with_the_rate_row()
    {
        // [SCENARIO] V7: 0.92 EUR per USD from 1 Nov 2026.
        WithCompany()
            .GivenExecuted(Usd())
            .When(Rate(Nov1, 0.92m))
            .ThenEvents(new ExchangeRateSet("USD", 2, Nov1, 0.92m))
            .ThenEventsIn(UsdStream, new ExchangeRateSet("USD", 2, Nov1, 0.92m))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov1, 0.92m)], 2));
    }

    [Fact]
    public void Rates_are_kept_ordered_by_date_whatever_order_they_are_set_in()
    {
        // [SCENARIO] RateOn takes the last row valid on the date, which only works on a table ordered by date.
        var result = WithCompany()
            .GivenExecuted(Usd(), Rate(Nov1, 0.92m))
            .When(Rate(new DateOnly(2026, 1, 1), 0.90m))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(new DateOnly(2026, 1, 1), 0.90m), new ExchangeRate(Nov1, 0.92m)], 3));

        var state = result.Kernel.State<CurrencyState>(UsdStream);
        Assert.NotNull(state);
        Assert.Equal(0.90m, state.RateOn(new DateOnly(2026, 10, 31))?.Rate);
        Assert.Equal(0.92m, state.RateOn(new DateOnly(2026, 11, 5))?.Rate);
        Assert.Null(state.RateOn(new DateOnly(2025, 12, 31)));
    }

    [Fact]
    public void A_rate_for_a_date_that_has_one_replaces_it_as_a_new_version() =>
        // [SCENARIO] A corrected rate for the same day must not leave two rows that disagree.
        WithCompany()
            .GivenExecuted(Usd(), Rate(Nov1, 0.92m))
            .When(Rate(Nov1, 0.93m))
            .ThenEvents(new ExchangeRateSet("USD", 3, Nov1, 0.93m))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov1, 0.93m)], 3));

    [Fact]
    public void Setting_the_same_rate_for_the_same_date_again_emits_nothing() =>
        WithCompany()
            .GivenExecuted(Usd(), Rate(Nov1, 0.92m))
            .When(Rate(Nov1, 0.920m))
            .ThenNoEvents()
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov1, 0.92m)], 2));

    [Fact]
    public void A_rate_for_a_currency_that_was_never_created_is_refused_suggesting_its_creation()
    {
        var result = WithCompany()
            .When(Rate(Nov1, 0.92m))
            .ThenRefused(FinanceErrors.CurrencyNotFound, "currency");

        Assert.Equal("currency.create", Error(result, FinanceErrors.CurrencyNotFound).Suggestion?.Command);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-0.92")]
    [InlineData("0.00000000001")]
    public void A_rate_not_above_zero_or_with_more_than_10_decimals_is_refused(string rate) =>
        WithCompany()
            .GivenExecuted(Usd())
            .When(Rate(Nov1, Dec(rate)))
            .ThenRefused(FinanceErrors.CurrencyRateInvalid, "rate");

    [Fact]
    public void A_rate_with_10_decimals_is_accepted() =>
        WithCompany()
            .GivenExecuted(Usd())
            .When(Rate(Nov1, 0.9213456789m))
            .ThenState(UsdStream, new CurrencyState("USD", "US dollar", 2, [new ExchangeRate(Nov1, 0.9213456789m)], 2));
}
