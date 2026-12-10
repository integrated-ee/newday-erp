using NewDay.Kernel;

namespace NewDay.Modules.TaxReturns;

// Public surface of spec docs/specs/vat-returns-web.md (#373): tax periods with due dates, the period preview, per-party
// annexes and the reconciliation of a return with the tax accounts. The reader is in TaxReturnReader.cs.

/// <summary>When a period's return is due: the period's last day plus <paramref name="MonthsAfterPeriodEnd"/> months, on <paramref name="Day"/> (the month's last day when shorter).</summary>
/// <param name="MonthsAfterPeriodEnd">Months after the month the period ends in, e.g. 1.</param>
/// <param name="Day">The day of that month, e.g. 20.</param>
public sealed record TaxReturnDueRule(int MonthsAfterPeriodEnd, int Day);

/// <summary>How an annex lists what it covers.</summary>
public enum TaxReturnAnnexGrouping
{
    /// <summary>One row per document (and rate), e.g. an annex of invoices.</summary>
    PerDocument,

    /// <summary>One row per party VAT number with an amount per column, e.g. the EU sales list.</summary>
    PerParty,
}

/// <summary>An amount column of a per-party annex: the sum of the matching lines' measure for the party.</summary>
/// <param name="Code">The column code, unique in the annex.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Rules">The lines the column adds; empty for a column that is always 0.</param>
public sealed record TaxReturnAnnexColumn(string Code, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<TaxReturnLineRule> Rules);

/// <summary>One amount of a per-party row, with the documents it is made of.</summary>
/// <param name="Column">The column code.</param>
/// <param name="Amount">The amount in the accounting currency (signed).</param>
/// <param name="Sources">One per document, ordered by document kind then number (ordinal); they sum to <paramref name="Amount"/>.</param>
public sealed record TaxReturnPartyAmount(string Column, decimal Amount, IReadOnlyList<TaxReturnSource> Sources);

/// <summary>One row of a per-party annex: a party VAT number as posted (normalized) and an amount per column.</summary>
/// <param name="VatNumber">The VAT number without spaces, upper case; null for lines of a party without one.</param>
/// <param name="PartyName">The party name of the row's latest document.</param>
/// <param name="Amounts">One per column of the annex, in column order.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxReturnPartyRow(
    [AgentVisible("master data of the company's customer or vendor")] [UnattributedPersonalData("a tax return's copy of a party, filed with the authority; listed, sealed in a later increment")] string? VatNumber,
    [AgentVisible("master data of the company's customer or vendor")] [UnattributedPersonalData("a tax return's copy of a party, filed with the authority; listed, sealed in a later increment")] string PartyName,
    IReadOnlyList<TaxReturnPartyAmount> Amounts);

/// <summary>
/// Ties boxes of a return to tax accounts (spec vat-returns-web §4): the declared side is the sum of
/// <paramref name="Boxes"/>; the booked side is the tax the period's lines booked on <paramref name="Accounts"/> times
/// <paramref name="AccountSign"/>.
/// </summary>
/// <param name="Code">The check's code, e.g. <c>output-vat</c>.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Boxes">The declared side: box × factor.</param>
/// <param name="Accounts">The tax accounts.</param>
/// <param name="AccountSign">−1 for accounts with a credit balance (output tax), +1 for a debit balance (input tax).</param>
public sealed record TaxReconciliationRule(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<TaxReturnTerm> Boxes,
    IReadOnlyList<string> Accounts,
    decimal AccountSign);

/// <summary>One reconciliation check of a preview.</summary>
/// <param name="Code">The rule's code.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Boxes">The declared side's boxes.</param>
/// <param name="Accounts">The accounts.</param>
/// <param name="Declared">The sum of the boxes × factors.</param>
/// <param name="Booked">The tax the period's tax lines booked on the accounts, times the sign.</param>
/// <param name="Ledger">The journal lines on the accounts with a tax date (else posting date) in the period, times the sign, leaving out the entries the tax returns module posted.</param>
/// <param name="Allowance">The rounding allowance between declared and booked.</param>
/// <param name="Reconciles">|declared − booked| ≤ allowance and ledger = booked (the ledger only when it was read).</param>
/// <param name="LedgerKnown">False when the ledger side was not read (too many journal lines, <see cref="TaxReturnErrors.ReconciliationUnavailable"/>); <paramref name="Ledger"/> is then 0.</param>
public sealed record TaxReconciliationCheck(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<TaxReturnTerm> Boxes,
    IReadOnlyList<string> Accounts,
    decimal Declared,
    decimal Booked,
    decimal Ledger,
    decimal Allowance,
    bool Reconciles,
    bool LedgerKnown = true);

/// <summary>What filing a period needs next.</summary>
public enum TaxReturnNextStep
{
    /// <summary>Nothing (filed and unchanged, a filing pending, or not required).</summary>
    None,

    /// <summary><c>vat.file-return</c>.</summary>
    File,

    /// <summary><c>vat.amend-return</c>.</summary>
    Amend,
}

/// <summary>The last filing of a period, as the period list shows it.</summary>
/// <param name="FilingNo">The number in the period.</param>
/// <param name="Kind">Original or amendment.</param>
/// <param name="Channel">The channel code.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Reference">The authority's reference, or null.</param>
public sealed record TaxPeriodFilingSummary(int FilingNo, TaxFilingKind Kind, string Channel, TaxFilingStatus Status, string? Reference);

/// <summary>One tax period of the list (spec vat-returns-web §1).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="ReturnLabels">The return's names by language.</param>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="DueDate">The due date, or null when the definition has none.</param>
/// <param name="Status">Open, filed or amended.</param>
/// <param name="Overdue">No counting filing and today is after the due date.</param>
/// <param name="FilingPending">A filing waits for the channel's answer.</param>
/// <param name="LateDocuments">Documents posted into the period after its counting filing (amendment due).</param>
/// <param name="LastFiling">The last filing, or null.</param>
/// <param name="Required">
/// False for a period of a definition without nil returns that has nothing to declare and no counting filing. Always
/// true in <see cref="TaxReturnReader.PeriodsAsync"/>, which leaves such periods out; the period's detail can say false.
/// </param>
/// <param name="Ended">Today is after the period's last day.</param>
public sealed record TaxPeriodSummary(
    string ReturnCode,
    IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly Start,
    DateOnly End,
    DateOnly? DueDate,
    TaxPeriodStatus Status,
    bool Overdue,
    bool FilingPending,
    int LateDocuments,
    TaxPeriodFilingSummary? LastFiling,
    bool Required,
    bool Ended);

/// <summary>One box of a return's layout.</summary>
/// <param name="Code">The box code.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Formula">A formula box's terms; null for a lines box.</param>
/// <param name="Clamp">A formula box's clamp.</param>
public sealed record TaxReturnBoxLayout(string Code, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<TaxReturnTerm>? Formula, TaxReturnClamp Clamp);

/// <summary>One column of a per-party annex's layout.</summary>
/// <param name="Code">The column code.</param>
/// <param name="Labels">Display names by language.</param>
public sealed record TaxReturnAnnexColumnLayout(string Code, IReadOnlyDictionary<string, string> Labels);

/// <summary>One annex of a return's layout.</summary>
/// <param name="Code">The annex code.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Grouping">Per document or per party.</param>
/// <param name="Columns">A per-party annex's columns; empty for a per-document annex.</param>
public sealed record TaxReturnAnnexLayout(string Code, IReadOnlyDictionary<string, string> Labels, TaxReturnAnnexGrouping Grouping, IReadOnlyList<TaxReturnAnnexColumnLayout> Columns);

/// <summary>A return definition's form: boxes and annexes in form order (no rules).</summary>
/// <param name="Boxes">The boxes.</param>
/// <param name="Annexes">The annexes.</param>
public sealed record TaxReturnLayout(IReadOnlyList<TaxReturnBoxLayout> Boxes, IReadOnlyList<TaxReturnAnnexLayout> Annexes);

/// <summary>A period's return as it would be filed now (spec vat-returns-web §2), computed by the filing's own code.</summary>
/// <param name="Return">Every box with its sources and every annex.</param>
/// <param name="File">The file as it would be filed now; null when it cannot be written.</param>
/// <param name="Errors">What filing would be refused with that comes from the books (format and settlement errors).</param>
/// <param name="Next">What filing the period needs next.</param>
/// <param name="Difference">Against the counting filing; null when there is none.</param>
/// <param name="Reconciliation">The checks of the return's settlement setup; empty for none.</param>
/// <param name="Warnings">
/// The annex warnings (<c>vat.annex-identifier-missing</c>, spec issued-numbers-and-annex-warnings IN30), then the checks
/// that do not reconcile, as typed errors. Only a warning with a <c>confirmKey</c> arg holds filing back, until the command
/// confirms that key; the others never do.
/// </param>
/// <param name="WarningParties">
/// Per annex warning (<c>vat.annex-identifier-missing</c>), in the warnings' order, the party it names by kind and id with
/// its current name, read now so the page can show it; nothing stores it (spec docs/specs/command-warnings.md section 7).
/// </param>
/// <param name="Channels">The channels that carry the definition's format, <c>manual</c> first.</param>
public sealed record TaxReturnPreview(
    TaxReturn Return,
    TaxReturnFile? File,
    IReadOnlyList<TypedError> Errors,
    TaxReturnNextStep Next,
    TaxReturnDifference? Difference,
    IReadOnlyList<TaxReconciliationCheck> Reconciliation,
    IReadOnlyList<TypedError> Warnings,
    IReadOnlyList<TaxWarningParty> WarningParties,
    IReadOnlyList<TaxFilingChannelInfo> Channels);

/// <summary>The party an annex warning names, with its name as read now (spec docs/specs/command-warnings.md section 7).</summary>
/// <param name="ConfirmKey">The warning's <c>confirmKey</c>.</param>
/// <param name="PartyKind"><c>customer</c> or <c>vendor</c>.</param>
/// <param name="PartyId">The party's id.</param>
/// <param name="Name">The party's current name; null when its record cannot be read.</param>
public sealed record TaxWarningParty(
    string ConfirmKey,
    string PartyKind,
    string PartyId,
    [UnattributedPersonalData("a party's current name, read for the page and never stored")][AgentVisible(TrustReasons.CompanyText)] string? Name);

/// <summary>One tax period with its filings and its preview (spec vat-returns-web §2).</summary>
/// <param name="ReturnCode">The return code.</param>
/// <param name="ReturnLabels">The return's names by language.</param>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="DueDate">The due date, or null.</param>
/// <param name="Status">Open, filed or amended.</param>
/// <param name="Overdue">No counting filing and today is after the due date.</param>
/// <param name="FilingPending">A filing waits for the channel's answer.</param>
/// <param name="Required">See <see cref="TaxPeriodSummary.Required"/>.</param>
/// <param name="Ended">Today is after the period's last day.</param>
/// <param name="Filings">Every filing as filed, in order.</param>
/// <param name="LateDocuments">Documents posted after the counting filing.</param>
/// <param name="Layout">The definition's form.</param>
/// <param name="Preview">The return as it would be filed now.</param>
public sealed record TaxPeriodDetail(
    string ReturnCode,
    IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly Start,
    DateOnly End,
    DateOnly? DueDate,
    TaxPeriodStatus Status,
    bool Overdue,
    bool FilingPending,
    bool Required,
    bool Ended,
    IReadOnlyList<TaxReturnFiling> Filings,
    IReadOnlyList<TaxDocumentRef> LateDocuments,
    TaxReturnLayout Layout,
    TaxReturnPreview Preview);

/// <summary>A tax period read refused its request (unknown return, not a period start, before the definition).</summary>
public sealed class TaxReturnReadException : Exception
{
    /// <summary>Creates the exception.</summary>
    public TaxReturnReadException()
        : this(new TypedError("vat.read-refused", "The tax period read was refused."))
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    public TaxReturnReadException(string message)
        : this(new TypedError("vat.read-refused", message))
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public TaxReturnReadException(string message, Exception innerException)
        : base(message, innerException) => Error = new TypedError("vat.read-refused", message);

    /// <summary>Creates the exception for a typed error.</summary>
    /// <param name="error">The refusal.</param>
    public TaxReturnReadException(TypedError error)
        : base(error?.Message) => Error = error ?? throw new ArgumentNullException(nameof(error));

    /// <summary>The refusal.</summary>
    public TypedError Error { get; }
}
