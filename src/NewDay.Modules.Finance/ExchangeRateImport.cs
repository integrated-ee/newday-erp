using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Sets the exchange rates of one publication of a rate source (spec X30–X37): the rates of every
/// currency the company has created, valid from <paramref name="RateDate"/>, with the source recorded.
/// Currencies the company has not created are ignored. <see cref="RateQuotation.UnitsPerBase"/> rates
/// are converted to base currency per unit, <c>1 / rate</c> rounded half away from zero to 10 decimals.
/// A currency whose rate or source on that date differs gets a new version; one that has the same rate
/// from the same source gets nothing, so importing a day again changes nothing, and a correction of a
/// past day is a new version, never an edit. Its I/O-derived fields are filled by the scheduler's
/// <see cref="ExchangeRateImportInput"/> when it runs on a schedule.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Source">The rate source code, 1–20 letters (A–Z, a–z), digits and hyphens, e.g. the code of a central bank's reference rates.</param>
/// <param name="RateDate">The publication's date: the first day its rates apply.</param>
/// <param name="BaseCurrency">The publication's base currency; must be the company's base currency.</param>
/// <param name="Rates">The published rates; at least one, each currency once.</param>
/// <param name="Quotation">How the rates are quoted.</param>
/// <param name="FillMissingOnly">
/// True to set only the currencies that have no rate on <paramref name="RateDate"/> at all (a backfilled older
/// publication, spec decision 27), so a rate already there, e.g. set by hand, is never overwritten.
/// </param>
[ContractName("currency.import-rates")]
[Label("en", "Import exchange rates")]
[Label("et", "Impordi valuutakursid")]
public sealed record ImportExchangeRates(
    Guid CommandId,
    [Label("en", "Source"), Label("et", "Allikas")] string Source,
    [Label("en", "Rate date"), Label("et", "Kursi kuupäev")] DateOnly RateDate,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta")] string BaseCurrency,
    [Label("en", "Rates"), Label("et", "Kursid")] IReadOnlyList<ImportedRate> Rates,
    [Label("en", "Quotation"), Label("et", "Noteering")] RateQuotation Quotation = RateQuotation.UnitsPerBase,
    [Label("en", "Fill missing dates only"), Label("et", "Ainult puuduvad kuupäevad")] bool FillMissingOnly = false) : Command(CommandId);

/// <summary>One published rate.</summary>
/// <param name="Currency">The currency code.</param>
/// <param name="Rate">The rate as published; greater than 0, at most 10 decimals.</param>
[Label("en", "Rate")]
[Label("et", "Kurss")]
public sealed record ImportedRate(
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Rate"), Label("et", "Kurss"), Scale(10)] decimal Rate);

/// <summary>How a publication quotes its rates.</summary>
public enum RateQuotation
{
    /// <summary>Units of the currency per one unit of the base currency (1 EUR = 1.1590 USD).</summary>
    UnitsPerBase,

    /// <summary>Base currency per one unit of the currency (0.92 EUR per USD), as the company stores rates.</summary>
    BasePerUnit,
}
