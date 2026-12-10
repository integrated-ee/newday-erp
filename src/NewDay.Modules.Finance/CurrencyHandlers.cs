using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers, projection and lookup of currencies and exchange rates.</summary>
internal static partial class CurrencyHandlers
{
    /// <summary>The most decimals an exchange rate may carry.</summary>
    private const int RateDecimals = 10;

    public static Decision Create(CreateCurrency c, IReadContext reads)
    {
        var baseCurrency = BaseCurrency(reads);
        if (baseCurrency is null)
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!IsCode(c.Code))
        {
            errors.Add(new TypedError(FinanceErrors.CurrencyCodeInvalid, $"'{c.Code}' is not a currency code: three uppercase letters (ISO 4217).", "code", "currency-code-format"));
        }
        else if (string.Equals(c.Code, baseCurrency, StringComparison.Ordinal))
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyIsBase,
                $"{c.Code} is the company's base currency; it needs no currency record and no exchange rate.",
                "code",
                "not-base-currency"));
        }

        if (Rules.IsBlank(c.Name))
        {
            errors.Add(new TypedError(FinanceErrors.CurrencyNameRequired, "The currency needs a name.", "name", "name-required"));
        }

        if (c.Decimals is < 0 or > 4)
        {
            errors.Add(new TypedError(FinanceErrors.CurrencyDecimalsInvalid, "Decimals must be 0 to 4.", "decimals", "decimals-range"));
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.Currency(reads.Context.Company, c.Code);
        return reads.Get<CurrencyState>(stream) is not null
            ? Decision.Refuse(new TypedError(FinanceErrors.CurrencyDuplicate, $"Currency {c.Code} already exists.", "code", "currency-unique"))
            : Decision.Emit(stream, new CurrencyCreated(c.Code, c.Name, c.Decimals));
    }

    public static Decision SetRate(SetExchangeRate c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var stream = IsCode(c.Currency) ? FinanceStreams.Currency(reads.Context.Company, c.Currency) : default;
        var state = IsCode(c.Currency) ? reads.Get<CurrencyState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(NotFound(c.Currency, "currency"));
        }

        if (c.Rate <= 0m || decimal.Round(c.Rate, RateDecimals) != c.Rate)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.CurrencyRateInvalid,
                FormattableString.Invariant($"The exchange rate must be greater than 0 with at most {RateDecimals} decimals; got {c.Rate}."),
                "rate",
                "rate-positive"));
        }

        // A rate set by hand has no source: the same rate as an imported row still saves, so the row's source stays true.
        return state.Rates.Any(r => r.ValidFrom == c.ValidFrom && r.Rate == c.Rate && r.Source is null)
            ? Decision.None
            : Decision.Emit(stream, new ExchangeRateSet(state.Code, state.Version + 1, c.ValidFrom, c.Rate));
    }

    public static Decision Import(ImportExchangeRates c, IReadContext reads)
    {
        var baseCurrency = BaseCurrency(reads);
        if (baseCurrency is null)
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!IsSource(c.Source))
        {
            errors.Add(new TypedError(FinanceErrors.CurrencySourceInvalid, $"'{c.Source}' is not a rate source code: 1 to 20 letters, digits and hyphens.", "source", "source-code-format"));
        }

        if (!string.Equals(c.BaseCurrency, baseCurrency, StringComparison.Ordinal))
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyImportBaseMismatch,
                $"The publication is quoted against {c.BaseCurrency}; the company's base currency is {baseCurrency}.",
                "baseCurrency",
                "import-base-is-company-base"));
        }

        var rates = c.Rates ?? [];
        if (rates.Count == 0)
        {
            errors.Add(new TypedError(FinanceErrors.CurrencyImportEmpty, "The publication has no rates.", "rates", "import-has-rates"));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < rates.Count; i++)
        {
            var line = FormattableString.Invariant($"rates[{i}]");
            var rate = rates[i];
            if (rate is null || !IsCode(rate.Currency))
            {
                errors.Add(new TypedError(FinanceErrors.CurrencyCodeInvalid, $"'{rate?.Currency}' is not a currency code: three uppercase letters (ISO 4217).", line + ".currency", "currency-code-format"));
                continue;
            }

            if (!seen.Add(rate.Currency))
            {
                errors.Add(new TypedError(FinanceErrors.CurrencyImportDuplicate, $"{rate.Currency} is listed twice.", line + ".currency", "import-currency-once"));
            }

            if (rate.Rate <= 0m || decimal.Round(rate.Rate, RateDecimals) != rate.Rate || ToBasePerUnit(rate.Rate, c.Quotation) <= 0m)
            {
                errors.Add(new TypedError(
                    FinanceErrors.CurrencyRateInvalid,
                    FormattableString.Invariant($"The exchange rate must be greater than 0 with at most {RateDecimals} decimals; got {rate.Rate}."),
                    line + ".rate",
                    "rate-positive"));
            }
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        // Only the currencies the company has created; a rate equal to the day's row from the same source changes nothing.
        var decision = Decision.None;
        foreach (var rate in rates)
        {
            var stream = FinanceStreams.Currency(reads.Context.Company, rate.Currency);
            if (reads.Get<CurrencyState>(stream) is not { } state)
            {
                continue;
            }

            if (c.FillMissingOnly && state.Rates.Any(r => r.ValidFrom == c.RateDate))
            {
                continue;
            }

            var value = ToBasePerUnit(rate.Rate, c.Quotation);
            if (!state.Rates.Any(r => r.ValidFrom == c.RateDate && r.Rate == value && string.Equals(r.Source, c.Source, StringComparison.Ordinal)))
            {
                decision = decision.AndEmit(stream, new ExchangeRateSet(state.Code, state.Version + 1, c.RateDate, value, c.Source));
            }
        }

        return decision;
    }

    /// <summary>A published rate as base currency per unit: <c>1 / rate</c> rounded half away from zero to 10 decimals for units per base.</summary>
    private static decimal ToBasePerUnit(decimal rate, RateQuotation quotation) =>
        quotation == RateQuotation.UnitsPerBase && rate > 0m ? decimal.Round(1m / rate, RateDecimals, MidpointRounding.AwayFromZero) : rate;

    public static CurrencyState? Apply(CurrencyState? state, Event e) => e switch
    {
        CurrencyCreated c => new CurrencyState(c.Code, c.Name, c.Decimals, [], 1),
        ExchangeRateSet r when state is not null => state with
        {
            Rates = state.Rates.Where(x => x.ValidFrom != r.ValidFrom).Append(new ExchangeRate(r.ValidFrom, r.Rate, r.Source)).OrderBy(x => x.ValidFrom).ToArray(),
            Version = r.Version,
        },
        _ => state,
    };

    public static CurrencyLookup Lookup(CompanyId company, string? currency, DateOnly date, string? field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var baseCurrency = reads.Use<CompanyState, (string Code, int Decimals)?>(
            FinanceStreams.Company(company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals));
        if (baseCurrency is not { } accounting)
        {
            return Refused(Rules.CompanyNotFound());
        }

        if (string.IsNullOrWhiteSpace(currency) || string.Equals(currency, accounting.Code, StringComparison.Ordinal))
        {
            return new CurrencyLookup(new Currency(accounting.Code, accounting.Decimals), 1m, null, true, null);
        }

        // A value read of only what this date needs: a rate set for another date does not rerun the posting.
        var found = IsCode(currency)
            ? reads.Use<CurrencyState, (int Decimals, ExchangeRate? Rate)?>(FinanceStreams.Currency(company, currency), s => s is null ? null : (s.Decimals, s.RateOn(date)))
            : null;
        if (found is not { } known)
        {
            return Refused(NotFound(currency, field));
        }

        if (known.Rate is not { } rate)
        {
            return Refused(new TypedError(
                FinanceErrors.CurrencyNoRate,
                FormattableString.Invariant($"Currency {currency} has no exchange rate valid on {date:yyyy-MM-dd}."),
                field,
                "rate-valid-on-date",
                new SuggestedCommand(Rules.Name<SetExchangeRate>(), FormattableString.Invariant($"Set an exchange rate of {currency} valid from {date:yyyy-MM-dd} or earlier.")),
                ErrorArgs.Of(("currency", currency), ("date", ErrorArgs.Date(date)))));
        }

        if (rate.Source is not null && MissedPublication(rate, date, reads) is { } missed)
        {
            return Refused(new TypedError(
                FinanceErrors.CurrencyRateOutdated,
                FormattableString.Invariant($"The last {currency} rate is from {rate.ValidFrom:yyyy-MM-dd}, but {rate.Source} also published on {missed:yyyy-MM-dd} and that rate is missing, so it cannot be used on {date:yyyy-MM-dd}."),
                field,
                "rate-not-outdated",
                new SuggestedCommand(Rules.Name<SetExchangeRate>(), FormattableString.Invariant($"Import or set the {currency} rate of {missed:yyyy-MM-dd}."))));
        }

        return new CurrencyLookup(new Currency(currency, known.Decimals), rate.Rate, rate.ValidFrom, false, null) { Source = rate.Source };
    }

    /// <summary>
    /// The first day after the row's date and before <paramref name="date"/> on which the row's source published
    /// (by its calendar, <see cref="ExchangeRateCalendars.Slot"/>), or null. The date itself may lack its rate: it is
    /// published during the day. A source without a calendar has none.
    /// </summary>
    private static DateOnly? MissedPublication(ExchangeRate row, DateOnly date, IReadContext reads)
    {
        var from = row.ValidFrom.AddDays(1);
        var to = date.AddDays(-1);
        if (from > to || reads.Provide(ExchangeRateCalendars.Slot, new RateCalendarRequest(row.Source!, from, to)) is not { } calendar)
        {
            return null;
        }

        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (calendar.Publishes(day))
            {
                return day;
            }
        }

        return null;
    }

    private static string? BaseCurrency(IReadContext reads) =>
        reads.Use<CompanyState, string?>(FinanceStreams.Company(reads.Context.Company), s => s?.BaseCurrency);

    private static TypedError NotFound(string? currency, string? field) => new(
        FinanceErrors.CurrencyNotFound,
        $"Currency '{currency}' does not exist.",
        field,
        "currency-exists",
        new SuggestedCommand(Rules.Name<CreateCurrency>(), $"Create currency {currency} and set its exchange rate."),
        ErrorArgs.Of(("currency", currency)));

    private static CurrencyLookup Refused(TypedError error) => new(default, 0m, null, false, error);

    private static bool IsCode(string? code) => code is not null && CodePattern().IsMatch(code);

    private static bool IsSource(string? source) => source is not null && SourcePattern().IsMatch(source);

    [GeneratedRegex("^[A-Za-z0-9-]{1,20}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex SourcePattern();

    [GeneratedRegex("^[A-Z]{3}\\z", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
