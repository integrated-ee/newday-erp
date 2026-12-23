using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a foreign currency the company trades in, e.g. <c>USD</c>: its precision and name. The
/// company's base (accounting) currency is not created this way; it is set by <c>company.create</c>.
/// Exchange rates are added with <see cref="SetExchangeRate"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">ISO 4217 code: three uppercase letters; unique per company; not the base currency.</param>
/// <param name="Name">Display name, e.g. "US dollar"; required.</param>
/// <param name="Decimals">Decimals of an amount in the currency, 0–4.</param>
[ContractName("currency.create")]
[Keywords("en", "new currency")]
[Keywords("et", "uus valuuta")]
[Label("en", "Create currency")]
[Label("et", "Loo valuuta")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCurrency(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Decimals"), Label("et", "Komakohad")] int Decimals = 2) : Command(CommandId);

/// <summary>
/// Sets the exchange rate of a currency valid from a date: how much of the company's base currency
/// one unit of the currency is worth (e.g. 0.92 EUR per USD). A rate stays valid until a later one
/// starts. Setting a rate for a date that already has one replaces it; every change makes a new version.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Currency">The currency code; must have been created.</param>
/// <param name="ValidFrom">The first day the rate applies.</param>
/// <param name="Rate">Base currency per one unit of the currency; greater than 0, at most 10 decimals.</param>
[ContractName("currency.set-exchange-rate")]
[Label("en", "Set exchange rate")]
[Label("et", "Määra valuutakurss")]
public sealed record SetExchangeRate(
    Guid CommandId,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate"), Label("et", "Kurss"), Scale(10)] decimal Rate) : Command(CommandId);

/// <summary>A currency was created (version 1, no rates yet).</summary>
/// <param name="Code">The currency code.</param>
/// <param name="Name">The name.</param>
/// <param name="Decimals">Decimals of an amount in it.</param>
[ContractName("currency.created")]
[Label("et", "Valuuta loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CurrencyCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Decimals"), Label("et", "Komakohad")] int Decimals) : Event;

/// <summary>An exchange rate was set; replaces a rate valid from the same date.</summary>
/// <param name="Currency">The currency code.</param>
/// <param name="Version">The currency's new version.</param>
/// <param name="ValidFrom">The first day the rate applies.</param>
/// <param name="Rate">Base currency per one unit of the currency.</param>
/// <param name="Source">The rate source code (e.g. of an imported publication), or null for a rate set by hand.</param>
[ContractName("currency.exchange-rate-set")]
[Label("et", "Vahetuskurss määratud")]
public sealed record ExchangeRateSet(
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate"), Label("et", "Kurss")] decimal Rate,
    [Label("en", "Source"), Label("et", "Allikas")] string? Source = null) : Event;

/// <summary>One row of a currency's dated rate table.</summary>
/// <param name="ValidFrom">The first day the rate applies.</param>
/// <param name="Rate">Base currency per one unit of the currency.</param>
/// <param name="Source">The rate source code the row came from, or null for a rate set by hand.</param>
public sealed record ExchangeRate(DateOnly ValidFrom, decimal Rate, string? Source = null);

/// <summary>The state of a currency.</summary>
/// <param name="Code">The currency code.</param>
/// <param name="Name">The name.</param>
/// <param name="Decimals">Decimals of an amount in it.</param>
/// <param name="Rates">The rate table, ordered by date.</param>
/// <param name="Version">1 after creation, plus one per rate set.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CurrencyState(string Code, string Name, int Decimals, IReadOnlyList<ExchangeRate> Rates, long Version)
{
    /// <summary>The rate valid on <paramref name="date"/>: the latest row valid from that day or earlier, or null.</summary>
    /// <param name="date">The date.</param>
    public ExchangeRate? RateOn(DateOnly date) => Rates.LastOrDefault(r => r.ValidFrom <= date);
}

/// <summary>
/// The currency and exchange rate a document uses, or why none can be used.
/// </summary>
/// <param name="Currency">The document currency with its precision; default when <see cref="Error"/> is set.</param>
/// <param name="Rate">Base currency per one unit of <see cref="Currency"/>; exactly 1 for the base currency.</param>
/// <param name="ValidFrom">The date the rate row used is valid from; null for the base currency or on error.</param>
/// <param name="IsBaseCurrency">True when the document is in the company's base currency.</param>
/// <param name="Error">The refusal, or null.</param>
public sealed record CurrencyLookup(Currency Currency, decimal Rate, DateOnly? ValidFrom, bool IsBaseCurrency, TypedError? Error)
{
    /// <summary>True when a currency and rate were found.</summary>
    public bool Found => Error is null;

    /// <summary>The source code of the rate row used, or null (base currency, a rate set by hand, or on error).</summary>
    public string? Source { get; init; }
}

/// <summary>
/// Finds the currency and exchange rate of a document, for posting handlers (sales, purchase). Pure;
/// reads through the context. The rate is read as a value (only the row the date picks), so a rate
/// added for another date does not rerun the posting.
/// </summary>
public static class ExchangeRates
{
    /// <summary>
    /// The currency and the rate valid on <paramref name="date"/>: the last row valid on or before it, with
    /// that row's date and source (spec X40–X44). A row from a source with a publication calendar
    /// (<see cref="ExchangeRateCalendars.Slot"/>) is refused <see cref="FinanceErrors.CurrencyRateOutdated"/>
    /// when the source published on a day after the row's date and before <paramref name="date"/>. A null, blank or base currency code gives
    /// the company's base currency at rate 1. Errors: <see cref="FinanceErrors.CompanyNotFound"/>,
    /// <see cref="FinanceErrors.CurrencyNotFound"/> (suggests <c>currency.create</c>) and
    /// <see cref="FinanceErrors.CurrencyNoRate"/> (suggests <c>currency.set-exchange-rate</c>), on
    /// <paramref name="field"/>.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="currency">The document's currency code, or null for the base currency.</param>
    /// <param name="date">The date whose rate applies (e.g. the posting date).</param>
    /// <param name="field">JSON path of the currency field in the command, used on errors.</param>
    /// <param name="reads">The read context.</param>
    public static CurrencyLookup Lookup(CompanyId company, string? currency, DateOnly date, string? field, IReadContext reads) =>
        CurrencyHandlers.Lookup(company, currency, date, field, reads);
}
