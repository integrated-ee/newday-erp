using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>A test command that looks up the rate a posting on <paramref name="Date"/> would use.</summary>
[ContractName("testrate.look-up")]
public sealed record LookUpRate(Guid CommandId, string Currency, DateOnly Date) : Command(CommandId);

/// <summary>What <see cref="ExchangeRates.Lookup"/> answered.</summary>
[ContractName("testrate.rate-found")]
public sealed record RateFound(string Currency, decimal Rate, DateOnly? ValidFrom, string? Source) : Event;

/// <summary>Runs <see cref="ExchangeRates.Lookup"/> inside a command, as a posting handler does.</summary>
public sealed class RateLookupModule : IModule
{
    public string Name => "testrate";

    public void Register(IModuleBuilder builder) => builder
        .Event<RateFound>()
        .Projection<TestDocState>("testrate.found", (s, _) => new TestDocState((s?.Events ?? 0) + 1))
        .Handle<LookUpRate>((c, reads) =>
        {
            var found = ExchangeRates.Lookup(reads.Context.Company, c.Currency, c.Date, "currency", reads);
            return found.Error is { } error
                ? Decision.Refuse(error)
                : Decision.Emit(StreamId.For("testrate.found", c.CommandId), new RateFound(found.Currency.Code, found.Rate, found.ValidFrom, found.Source));
        });
}

/// <summary>
/// A fictional rate source "XRATE" with a publication calendar as data: Monday to Friday, closed on the
/// listed days. Stands in for a localization's calendar (the core tests name no real source).
/// </summary>
public sealed class XrateCalendarModule(params DateOnly[] closingDays) : IModule
{
    public string Name => "testrate.calendar";

    public void Register(IModuleBuilder builder) => builder.Provide(ExchangeRateCalendars.Slot, new Calendar(closingDays));

    private sealed class Calendar(DateOnly[] closingDays) : IChainedProvider<RateCalendarRequest, RateCalendar?>
    {
        public RateCalendar? Provide(RateCalendarRequest request, RateCalendar? previous, IReadContext reads) =>
            request.Source == "XRATE"
                ? new RateCalendar(
                    [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
                    [.. closingDays.Where(d => d >= request.From && d <= request.To)])
                : previous;
    }
}

/// <summary>
/// Spec §4 (X40–X44): the lookup uses the last rate on or before the date and says which row it used; a
/// row from a source with a publication calendar is refused as outdated when a publishing day after it and
/// before the date has no rate. The requested date itself may lack its rate (it is published in the afternoon).
/// </summary>
public sealed class RateLookupTests
{
    private static readonly DateOnly GoodFriday2027 = new(2027, 3, 26);
    private static readonly DateOnly EasterMonday2027 = new(2027, 3, 29);

    private static DateOnly Nov(int day) => new(2026, 11, day);

    private static ImportExchangeRates Xrate(DateOnly date, decimal usdPerEuro) =>
        new(Id(), "XRATE", date, "EUR", [new ImportedRate("USD", usdPerEuro)], RateQuotation.UnitsPerBase);

    private static Scenario WithUsd(params Command[] rates) =>
        FinanceScenario(new RateLookupModule(), new XrateCalendarModule(GoodFriday2027, EasterMonday2027))
            .GivenExecuted([NewCompany(), new CreateCurrency(Id(), "USD", "US dollar", 2), .. rates]);

    private static LookUpRate On(DateOnly date) => new(Id(), "USD", date);

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public void X40_a_weekend_uses_fridays_rate_and_says_so(int day) =>
        // [SCENARIO] X40: Saturday and Sunday: the source does not publish, Friday's rate applies; the lookup reports
        // the row's date and source, so a posting can record which rate date it used.
        WithUsd(Xrate(Nov(5), 1.1590m), Xrate(Nov(6), 1.1600m))
            .When(On(Nov(day)))
            .ThenEvents(new RateFound("USD", 0.8620689655m, Nov(6), "XRATE"));

    [Fact]
    public void X40_a_publishing_day_with_its_rate_uses_it() =>
        WithUsd(Xrate(Nov(5), 1.1590m), Xrate(Nov(6), 1.1600m))
            .When(On(Nov(5)))
            .ThenEvents(new RateFound("USD", 0.8628127696m, Nov(5), "XRATE"));

    [Theory]
    [InlineData("2027-03-26")]
    [InlineData("2027-03-27")]
    [InlineData("2027-03-28")]
    [InlineData("2027-03-29")]
    [InlineData("2027-03-30")]
    public void X41_closing_days_and_the_weekend_between_them_use_the_last_published_rate(string date) =>
        // [SCENARIO] X41: Good Friday and Easter Monday are closing days; Tuesday morning has no Tuesday rate yet.
        WithUsd(Xrate(new DateOnly(2027, 3, 25), 1.1590m))
            .When(On(Day(date)))
            .ThenEvents(new RateFound("USD", 0.8628127696m, new DateOnly(2027, 3, 25), "XRATE"));

    [Fact]
    public void X42_a_working_day_before_its_rate_is_published_uses_the_previous_days_rate() =>
        WithUsd(Xrate(Nov(9), 1.1590m), Xrate(Nov(10), 1.1600m))
            .When(On(Nov(11)))
            .ThenEvents(new RateFound("USD", 0.8620689655m, Nov(10), "XRATE"));

    [Fact]
    public void X43_a_missing_publishing_day_before_the_date_refuses_the_lookup_as_outdated()
    {
        // [SCENARIO] X43: rates up to Monday 9 Nov; Tuesday's import is missing, so on Wednesday the last rate is a
        // day stale. Using it silently would post at the wrong rate; the refusal suggests setting the rate by hand.
        var result = WithUsd(Xrate(Nov(9), 1.1590m))
            .When(On(Nov(11)))
            .ThenRefused(FinanceErrors.CurrencyRateOutdated, "currency");

        Assert.Equal("currency.set-exchange-rate", Error(result, FinanceErrors.CurrencyRateOutdated).Suggestion?.Command);
        Assert.Contains("2026-11-10", Error(result, FinanceErrors.CurrencyRateOutdated).Message, StringComparison.Ordinal);
    }

    [Fact]
    public void X43_a_week_old_rate_after_a_failed_week_is_refused() =>
        WithUsd(Xrate(Nov(2), 1.1590m))
            .When(On(Nov(9)))
            .ThenRefused(FinanceErrors.CurrencyRateOutdated, "currency");

    [Fact]
    public void X43_a_date_before_the_first_rate_is_still_no_rate() =>
        WithUsd(Xrate(Nov(9), 1.1590m))
            .When(On(Nov(6)))
            .ThenRefused(FinanceErrors.CurrencyNoRate, "currency");

    [Fact]
    public void X44_a_manual_rate_has_no_calendar_and_is_used_however_old() =>
        // [SCENARIO] X44: Slice 1 behaviour: a rate set by hand stays valid until a later one starts.
        WithUsd(new SetExchangeRate(Id(), "USD", new DateOnly(2026, 10, 1), 0.92m))
            .When(On(Nov(11)))
            .ThenEvents(new RateFound("USD", 0.92m, new DateOnly(2026, 10, 1), null));

    [Fact]
    public void X44_a_source_without_a_calendar_takes_its_rates_as_given() =>
        WithUsd(new ImportExchangeRates(Id(), "OTHER", Nov(2), "EUR", [new ImportedRate("USD", 1.1590m)], RateQuotation.UnitsPerBase))
            .When(On(Nov(11)))
            .ThenEvents(new RateFound("USD", 0.8628127696m, Nov(2), "OTHER"));

    [Fact]
    public void X44_a_manual_rate_after_an_imported_one_takes_over_without_a_calendar_check() =>
        // [SCENARIO] The way out of X43: set the missing day's rate by hand.
        WithUsd(Xrate(Nov(9), 1.1590m), new SetExchangeRate(Id(), "USD", Nov(10), 0.8625m))
            .When(On(Nov(11)))
            .ThenEvents(new RateFound("USD", 0.8625m, Nov(10), null));

    [Fact]
    public void The_base_currency_needs_no_rate_and_has_no_source() =>
        WithUsd()
            .When(new LookUpRate(Id(), "EUR", Nov(11)))
            .ThenEvents(new RateFound("EUR", 1m, null, null));

    [Fact]
    public void A_rate_for_another_date_does_not_change_the_value_a_lookup_read()
    {
        // [SCENARIO] Read-mostly data (design doc, concurrency): the lookup's value read covers only the row the date
        // picks and its source, so a rate imported for a later date does not invalidate it, and one for the same
        // date does.
        var result = WithUsd(Xrate(Nov(5), 1.1590m)).When(On(Nov(5)));
        var read = Assert.Single(result.Executed.Steps[0].Reads.OfType<ValueRead>(), r => r.Stream == FinanceStreams.Currency(Company, "USD"));

        SalesLikeGiven(result.Kernel, Xrate(Nov(6), 1.1600m));
        Assert.True(read.StillHolds(result.Kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "USD"))), "A rate for 6 Nov must not rerun a lookup for 5 Nov.");

        SalesLikeGiven(result.Kernel, Xrate(Nov(5), 1.1700m));
        Assert.False(read.StillHolds(result.Kernel.State<CurrencyState>(FinanceStreams.Currency(Company, "USD"))), "A corrected rate for 5 Nov must rerun a lookup for 5 Nov.");
    }

    private static void SalesLikeGiven(InMemoryKernel kernel, Command command) =>
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Succeeded);
}
