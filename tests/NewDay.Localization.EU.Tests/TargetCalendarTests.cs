using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;

namespace NewDay.Localization.EU.Tests;

/// <summary>A test command that asks the publication calendar slot about a source and a range.</summary>
[ContractName("testcal.ask")]
public sealed record AskCalendar(Guid CommandId, string Source, DateOnly From, DateOnly To) : Command(CommandId);

/// <summary>What the slot answered; null lists when it had no calendar.</summary>
[ContractName("testcal.answered")]
public sealed record CalendarAnswered(bool HasCalendar, IReadOnlyList<DayOfWeek> PublishingDays, IReadOnlyList<DateOnly> ClosingDays) : Event;

/// <summary>A test command that looks up the USD rate on a date, as a posting handler does.</summary>
[ContractName("testcal.look-up")]
public sealed record LookUpUsd(Guid CommandId, DateOnly Date) : Command(CommandId);

/// <summary>The rate the lookup found.</summary>
[ContractName("testcal.rate-found")]
public sealed record UsdRateFound(decimal Rate, DateOnly? ValidFrom, string? Source) : Event;

/// <summary>The probe's output stream state.</summary>
public sealed record ProbeState(int Answers);

/// <summary>Asks <see cref="ExchangeRateCalendars.Slot"/> and <see cref="ExchangeRates.Lookup"/> inside handlers, where providers are reachable.</summary>
public sealed class CalendarProbeModule : IModule
{
    public string Name => "testcal";

    public void Register(IModuleBuilder builder) => builder
        .Event<CalendarAnswered>()
        .Event<UsdRateFound>()
        .Projection<ProbeState>("testcal.out", (s, _) => new ProbeState((s?.Answers ?? 0) + 1))
        .Handle<AskCalendar>((c, reads) =>
        {
            var calendar = reads.Provide(ExchangeRateCalendars.Slot, new RateCalendarRequest(c.Source, c.From, c.To));
            return Decision.Emit(
                StreamId.For("testcal.out", c.CommandId),
                new CalendarAnswered(calendar is not null, calendar?.PublishingDays ?? [], calendar?.ClosingDays ?? []));
        })
        .Handle<LookUpUsd>((c, reads) =>
        {
            var found = ExchangeRates.Lookup(reads.Context.Company, "USD", c.Date, "currency", reads);
            return found.Error is { } error
                ? Decision.Refuse(error)
                : Decision.Emit(StreamId.For("testcal.out", c.CommandId), new UsdRateFound(found.Rate, found.ValidFrom, found.Source));
        });
}

/// <summary>
/// Spec X45 and X41/X43 with the shipped EU pack: the TARGET closing days are a rule table (fixed dates and
/// Easter offsets), and the EU pack answers the country-neutral calendar slot for the <c>ECB</c> source only.
/// </summary>
public sealed class TargetCalendarTests
{
    private static readonly DayOfWeek[] Weekdays = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];

    private static DateOnly D(int year, int month, int day) => new(year, month, day);

    private static Scenario WithEu() => Scenario.For(new FinanceModule(), new MadeUpCountries(), new EuLocalizationModule(), new CalendarProbeModule());

    private static CreateCompany Company(string baseCurrency = "EUR") =>
        new(Guid.NewGuid(), TestContexts.Default.Company.Value, "Demo SA", "12345678", baseCurrency, "XX", D(2026, 1, 1));

    private static ImportExchangeRates Ecb(DateOnly date, decimal usdPerEuro) =>
        new(Guid.NewGuid(), EcbReferenceRates.SourceCode, date, "EUR", [new ImportedRate("USD", usdPerEuro)], RateQuotation.UnitsPerBase);

    [Theory]
    [InlineData(2026, 4, 5)]
    [InlineData(2027, 3, 28)]
    [InlineData(2024, 3, 31)]
    [InlineData(2025, 4, 20)]
    [InlineData(2038, 4, 25)]
    public void Easter_sunday_follows_the_gregorian_computus(int year, int month, int day) =>
        Assert.Equal(D(year, month, day), TargetCalendar.EasterSunday(year));

    [Fact]
    public void X45_the_closing_days_of_2026_and_2027()
    {
        // [SCENARIO] X45: 1 Jan, Good Friday, Easter Monday, 1 May, 25 and 26 Dec, in date order.
        Assert.Equal([D(2026, 1, 1), D(2026, 4, 3), D(2026, 4, 6), D(2026, 5, 1), D(2026, 12, 25), D(2026, 12, 26)], TargetCalendar.ClosingDays(2026));
        Assert.Equal([D(2027, 1, 1), D(2027, 3, 26), D(2027, 3, 29), D(2027, 5, 1), D(2027, 12, 25), D(2027, 12, 26)], TargetCalendar.ClosingDays(2027));
    }

    [Fact]
    public void X45_the_rules_are_data_four_fixed_dates_and_two_easter_offsets()
    {
        Assert.Equal(
            new (int?, int?, int?)[] { (1, 1, null), (null, null, -2), (null, null, 1), (5, 1, null), (12, 25, null), (12, 26, null) },
            TargetCalendar.Rules.Select(r => (r.Month, r.Day, r.EasterOffset)).ToArray());
        Assert.Equal(Weekdays, TargetCalendar.PublishingDays);
    }

    [Theory]
    [InlineData("2026-11-06", true)] // Friday
    [InlineData("2026-11-07", false)] // Saturday
    [InlineData("2026-11-08", false)] // Sunday
    [InlineData("2026-11-09", true)] // Monday
    [InlineData("2027-03-26", false)] // Good Friday
    [InlineData("2027-03-29", false)] // Easter Monday
    [InlineData("2027-03-30", true)]
    [InlineData("2026-12-24", true)] // Christmas Eve is not a TARGET closing day
    [InlineData("2026-12-25", false)]
    [InlineData("2027-05-01", false)] // a Saturday and a closing day
    public void The_ecb_publishes_on_weekdays_that_are_not_closing_days(string date, bool publishes) =>
        Assert.Equal(publishes, TargetCalendar.Publishes(DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)));

    [Fact]
    public void The_eu_pack_answers_the_calendar_slot_for_ecb_with_the_closing_days_in_the_range()
    {
        // [SCENARIO] Spec §4: the calendar is data through the country-neutral slot finance.exchange-rate-calendar;
        // only the closing days inside the asked range come back.
        WithEu()
            .When(new AskCalendar(Guid.NewGuid(), "ECB", D(2027, 3, 20), D(2027, 4, 30)))
            .ThenEvents(new CalendarAnswered(true, Weekdays, [D(2027, 3, 26), D(2027, 3, 29)]));
    }

    [Fact]
    public void Other_sources_get_no_calendar_from_the_eu_pack() =>
        WithEu()
            .When(new AskCalendar(Guid.NewGuid(), "XRATE", D(2027, 3, 20), D(2027, 4, 30)))
            .ThenEvents(new CalendarAnswered(false, [], []));

    [Theory]
    [InlineData("2027-03-26")]
    [InlineData("2027-03-29")]
    [InlineData("2027-03-30")]
    public void X41_around_easter_the_lookup_uses_thursdays_ecb_rate(string date) =>
        // [SCENARIO] X41: Thursday 25 Mar 2027, then nothing until Tuesday 30 Mar (published in the afternoon).
        WithEu()
            .GivenExecuted(Company(), new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2), Ecb(D(2027, 3, 25), 1.1590m))
            .When(new LookUpUsd(Guid.NewGuid(), DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture)))
            .ThenEvents(new UsdRateFound(0.8628127696m, D(2027, 3, 25), "ECB"));

    [Fact]
    public void X43_a_missing_ecb_publishing_day_refuses_the_lookup() =>
        WithEu()
            .GivenExecuted(Company(), new CreateCurrency(Guid.NewGuid(), "USD", "US dollar", 2), Ecb(D(2026, 11, 9), 1.1590m))
            .When(new LookUpUsd(Guid.NewGuid(), D(2026, 11, 11)))
            .ThenRefused(FinanceErrors.CurrencyRateOutdated, "currency");
}
