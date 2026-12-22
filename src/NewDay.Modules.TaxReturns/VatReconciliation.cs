using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

// stub for tests (#95): the public surface of docs/specs/standard-reports.md increment F. The records are the spec's; the
// bodies throw until the implementation replaces them. No route is declared here, so no generated contract changes.

/// <summary>One check of one period of a VAT reconciliation, as <c>get_tax_period</c> computes it.</summary>
/// <param name="Code">The check's code, e.g. <c>output-vat</c>.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Declared">The check's boxes × factors of the return as it would be filed now.</param>
/// <param name="Filed">The same sum over the counting filing's boxes; null without a counting filing.</param>
/// <param name="Booked">The tax the period's documents booked on the check's accounts, times the sign.</param>
/// <param name="Ledger">The period's journal lines on the check's accounts by tax date, times the sign; null when the ledger was not read.</param>
/// <param name="BoxDifference">Declared − booked.</param>
/// <param name="LedgerDifference">Ledger − booked; null when the ledger was not read.</param>
/// <param name="Allowance">The rounding allowance between declared and booked.</param>
/// <param name="Reconciles">The box difference is within the allowance and, when it was read, the ledger equals booked exactly.</param>
public sealed record VatReconciliationCheckRow(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    decimal Declared,
    decimal? Filed,
    decimal Booked,
    decimal? Ledger,
    decimal BoxDifference,
    decimal? LedgerDifference,
    decimal Allowance,
    bool Reconciles);

/// <summary>One period of a VAT reconciliation.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Status">Open, filed or amended.</param>
/// <param name="Next">What filing the period needs next.</param>
/// <param name="Checks">The checks of the return's settlement setup, in its order.</param>
public sealed record VatReconciliationPeriod(
    DateOnly Start,
    DateOnly End,
    TaxPeriodStatus Status,
    TaxReturnNextStep Next,
    IReadOnlyList<VatReconciliationCheckRow> Checks);

/// <summary>A check's totals over the range.</summary>
/// <param name="Code">The check's code.</param>
/// <param name="Declared">The sum of the periods' declared.</param>
/// <param name="Filed">The sum of filed over the periods with a counting filing.</param>
/// <param name="Booked">The sum of the periods' booked.</param>
/// <param name="Ledger">The sum of the periods' ledger; null when the ledger was not read.</param>
public sealed record VatReconciliationTotal(string Code, decimal Declared, decimal Filed, decimal Booked, decimal? Ledger);

/// <summary>The movement of a check's accounts over the range, by posting date, times the check's sign.</summary>
/// <param name="Code">The check's code.</param>
/// <param name="Accounts">The accounts.</param>
/// <param name="Sign">−1 for accounts with a credit balance, +1 for a debit balance.</param>
/// <param name="Opening">The balance before the first period.</param>
/// <param name="Movement">The lines that are not settlement entries; null when the ledger was not read.</param>
/// <param name="Settlements">The lines of settlement entries; null when the ledger was not read.</param>
/// <param name="Closing">The balance at the last period's end.</param>
/// <param name="Ledger">The sum of the periods' ledger side; null when the ledger was not read.</param>
/// <param name="TaxDateDifference">Movement − ledger; null when the ledger was not read.</param>
public sealed record VatReconciliationAccounts(
    string Code,
    IReadOnlyList<string> Accounts,
    decimal Sign,
    decimal Opening,
    decimal? Movement,
    decimal? Settlements,
    decimal Closing,
    decimal? Ledger,
    decimal? TaxDateDifference);

/// <summary>The VAT reconciliation of one return over a range of periods.</summary>
/// <param name="ReturnCode">The return.</param>
/// <param name="ReturnLabels">Its display names by language.</param>
/// <param name="From">The range's first date.</param>
/// <param name="To">The range's last date.</param>
/// <param name="Periods">The periods, oldest first.</param>
/// <param name="Totals">The totals per check.</param>
/// <param name="Accounts">The accounts' movement per check.</param>
/// <param name="Reconciles">Every check of every period reconciles.</param>
/// <param name="Warnings">Only <c>vat.reconciliation-unavailable</c>, when the ledger scan exceeds its cap.</param>
public sealed record VatReconciliationReport(
    string ReturnCode,
    IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<VatReconciliationPeriod> Periods,
    IReadOnlyList<VatReconciliationTotal> Totals,
    IReadOnlyList<VatReconciliationAccounts> Accounts,
    bool Reconciles,
    IReadOnlyList<TypedError> Warnings);

/// <summary>The options of the module's reads (a test host lowers the cap).</summary>
public sealed record TaxReturnReadOptions
{
    /// <summary>The most journal lines one ledger scan reads; a scan of more leaves the ledger figures out, with a warning.</summary>
    public int MaxLedgerLines { get; init; } = 100_000;
}

public sealed partial class TaxReturnReader
{
    /// <summary>Creates the reader with the module's read options.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="scope">The caller's tenant, company, stores and today.</param>
    /// <param name="options">The read options.</param>
    public TaxReturnReader(ModuleCatalog catalog, ReadScope scope, TaxReturnReadOptions options)
        : this(catalog, scope) =>
        throw new NotImplementedException("stub for tests (#95)"); // stub for tests (#95)

    /// <summary>
    /// The per-period checks of a return over a range of periods, their totals and the movement of the checks' accounts
    /// (spec standard-reports section 5): what <c>GET /vat/reconciliation/{returnCode}</c> answers. Writes nothing.
    /// </summary>
    /// <param name="returnCode">The return.</param>
    /// <param name="from">The first period starts on or after this date.</param>
    /// <param name="to">The last period starts on or before this date.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="TaxReturnReadException">The return is not offered, or the range is not valid or too long.</exception>
    public Task<VatReconciliationReport> ReconciliationAsync(string returnCode, DateOnly from, DateOnly to, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException("stub for tests (#95)"); // stub for tests (#95)
}

public sealed partial class TaxReturnsModule
{
    /// <summary>The module with the default read options.</summary>
    public TaxReturnsModule()
    {
    }

    /// <summary>The module with the given read options (a test host lowers the ledger scan's cap).</summary>
    /// <param name="options">The read options.</param>
    public TaxReturnsModule(TaxReturnReadOptions options) =>
        throw new NotImplementedException("stub for tests (#95)"); // stub for tests (#95)
}
