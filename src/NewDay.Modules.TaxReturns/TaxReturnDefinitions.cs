using NewDay.Modules.Finance;

namespace NewDay.Modules.TaxReturns;

/// <summary>Which amount of a tax line a box rule adds: the taxable base or the tax.</summary>
public enum TaxReturnMeasure
{
    /// <summary>The taxable amount (<c>baseAccounting</c>).</summary>
    Base,

    /// <summary>The tax (<c>amountAccounting</c>): charged on sales; charged or self-assessed and deducted on purchases.</summary>
    Tax,
}

/// <summary>How a formula box limits its result.</summary>
public enum TaxReturnClamp
{
    /// <summary>The sum of the terms as it is.</summary>
    None,

    /// <summary>The sum when it is positive, else 0 (e.g. tax payable).</summary>
    PositivePart,

    /// <summary>Minus the sum when it is negative, else 0 (e.g. tax refundable).</summary>
    NegativePart,
}

/// <summary>
/// Selects tax lines for a box or an annex (spec slice-3/tax-returns, "Return definitions are data"). A line matches
/// when its direction is <paramref name="Direction"/> and every criterion given matches; a criterion left null matches
/// any line.
/// </summary>
/// <param name="Direction">Sales or purchase lines.</param>
/// <param name="Measure">The amount the rule adds.</param>
/// <param name="Treatments">The tax category treatments that match; null for any.</param>
/// <param name="Categories">The tax category codes that match; null for any.</param>
/// <param name="Rate">The rate in percent that matches (e.g. 24); null for any.</param>
/// <param name="PartyTreatments">The party treatments that match; a line whose party treatment is unknown does not match. Null for any.</param>
/// <param name="ExceptPartyTreatments">Party treatments that do not match; a line whose party treatment is unknown matches. Null for none.</param>
public sealed record TaxReturnLineRule(
    TaxDirection Direction,
    TaxReturnMeasure Measure,
    IReadOnlyList<TaxTreatment>? Treatments = null,
    IReadOnlyList<string>? Categories = null,
    decimal? Rate = null,
    IReadOnlyList<PartyVatTreatment>? PartyTreatments = null,
    IReadOnlyList<PartyVatTreatment>? ExceptPartyTreatments = null);

/// <summary>One term of a formula box: another box's amount times a factor.</summary>
/// <param name="Box">The other box's code; it must come earlier in the definition.</param>
/// <param name="Factor">The factor, e.g. <c>0.24</c> or <c>-1</c>.</param>
public sealed record TaxReturnTerm(string Box, decimal Factor);

/// <summary>
/// One box (cell) of a return: a lines box (<paramref name="Rules"/>: the sum of the matching tax lines, each line
/// counted once even if several rules match) or a formula box (<paramref name="Formula"/>: the sum of its terms, rounded
/// half away from zero to the currency's precision, then clamped). A box with neither is always 0.
/// </summary>
/// <param name="Code">The box code, unique in the definition, e.g. <c>1</c>, <c>3.1</c>, <c>S-STD</c>.</param>
/// <param name="Labels">Display names by language (<c>en</c>, <c>et</c>, …).</param>
/// <param name="Rules">The rules of a lines box; null for a formula box.</param>
/// <param name="Formula">The terms of a formula box; null for a lines box.</param>
/// <param name="Clamp">How a formula box limits its result.</param>
public sealed record TaxReturnBox(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<TaxReturnLineRule>? Rules = null,
    IReadOnlyList<TaxReturnTerm>? Formula = null,
    TaxReturnClamp Clamp = TaxReturnClamp.None);

/// <summary>
/// An annex that lists documents (e.g. invoices per partner above a threshold). A document is listed when it has at
/// least one covered line (matching <paramref name="Rules"/>) with a tax date in the period, its party's registration
/// number matches <paramref name="RegistrationPattern"/>, and the party's documents with covered lines in the period
/// have net amounts (excluding tax; credit memos negative) summing to at least <paramref name="Threshold"/>.
/// </summary>
/// <param name="Code">The annex code, unique in the definition.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Direction">Sales or purchase documents.</param>
/// <param name="Rules">The covered lines.</param>
/// <param name="Threshold">The least total of a party's documents' net amounts in the period, in the accounting currency.</param>
/// <param name="RegistrationPattern">A regular expression the party's registration number must match; null lists parties with any number or none.</param>
/// <param name="RowPerRate">True for one row per document and rate; false for one row per document.</param>
/// <param name="MixedDocumentCode">The code a row gets when its document also has lines the annex does not cover, or covered lines at two or more rates; null for none.</param>
/// <param name="Grouping">
/// One row per document (<see cref="TaxReturnAnnexGrouping.PerDocument"/>, <see cref="TaxReturnAnnex.Rows"/>) or one row
/// per party VAT number with an amount per column (<see cref="TaxReturnAnnexGrouping.PerParty"/>,
/// <see cref="TaxReturnAnnex.PartyRows"/>; spec vat-returns-web).
/// </param>
/// <param name="Columns">The amount columns of a per-party annex, in order; null for a per-document annex.</param>
/// <param name="MissingIdentifier">
/// What filing does about a party the annex leaves out for want of a registration number matching
/// <paramref name="RegistrationPattern"/> although its documents reach <paramref name="Threshold"/> and it is not known to be
/// a natural person (spec issued-numbers-and-annex-warnings IN30–IN43): <see cref="TaxReturnMissingIdentifier.Ignore"/>
/// (default) leaves it out silently; <see cref="TaxReturnMissingIdentifier.Confirm"/> warns in the preview and refuses
/// filing until the person confirms it. Per-document annexes only.
/// </param>
/// <param name="RegistrationForm">
/// The form of the posted registration number the annex groups partners by, matches against
/// <paramref name="RegistrationPattern"/> and lists (spec registration-normalisation decision 4):
/// <see cref="TaxReturnRegistrationForm.AsPosted"/> (default) or <see cref="TaxReturnRegistrationForm.Compact"/>.
/// </param>
/// <param name="InternalPairs">
/// Whether the annex lists (<see cref="TaxReturnInternalPairs.List"/>, default) or leaves out
/// (<see cref="TaxReturnInternalPairs.Omit"/>) internal correction pairs (spec annex-internal-pairs). Per-document annexes only.
/// </param>
public sealed record TaxReturnAnnexDefinition(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    TaxDirection Direction,
    IReadOnlyList<TaxReturnLineRule> Rules,
    decimal Threshold,
    string? RegistrationPattern,
    bool RowPerRate,
    string? MixedDocumentCode,
    TaxReturnAnnexGrouping Grouping = TaxReturnAnnexGrouping.PerDocument,
    IReadOnlyList<TaxReturnAnnexColumn>? Columns = null,
    TaxReturnMissingIdentifier MissingIdentifier = TaxReturnMissingIdentifier.Ignore,
    TaxReturnRegistrationForm RegistrationForm = TaxReturnRegistrationForm.AsPosted,
    TaxReturnInternalPairs InternalPairs = TaxReturnInternalPairs.List);

/// <summary>
/// The form of a posted registration number an annex reads (spec docs/specs/registration-normalisation.md decision 4).
/// Posted documents keep their snapshot; the form only decides how the annex compares and lists it.
/// </summary>
public enum TaxReturnRegistrationForm
{
    /// <summary>As the document's party snapshot recorded it.</summary>
    AsPosted,

    /// <summary><see cref="RegistrationNumbers.Compact"/> of the recorded number: white space and format characters removed, ASCII a-z upper-cased; none when nothing is left.</summary>
    Compact,
}

/// <summary>
/// What a per-document annex does with an invoice and the credit memo that credits it in full in the same period when
/// the credit memo is marked an internal correction (spec annex-internal-pairs decision 1): the localization declares it
/// per annex.
/// </summary>
public enum TaxReturnInternalPairs
{
    /// <summary>Every covered document is a row (default).</summary>
    List,

    /// <summary>The pair is left out of the rows and recorded in <see cref="TaxReturnAnnex.Omitted"/>.</summary>
    Omit,
}

/// <summary>
/// What filing does about a party a per-document annex leaves out for want of the registration number it lists parties by
/// (spec issued-numbers-and-annex-warnings): the localization declares it per annex, with the pattern and the threshold.
/// </summary>
public enum TaxReturnMissingIdentifier
{
    /// <summary>The party is left out silently.</summary>
    Ignore,

    /// <summary>
    /// The preview warns (<c>vat.annex-identifier-missing</c>) and filing is refused (<c>vat.annex-identifier-unconfirmed</c>)
    /// until the command confirms the warning's <c>confirmKey</c> in <c>confirmedWarnings</c>.
    /// </summary>
    Confirm,
}

/// <summary>
/// A tax return as data (spec slice-3/tax-returns): its periods, boxes, annexes and output format. Localizations offer
/// definitions through <see cref="TaxReturnSlots.Definitions"/>; the core ships none.
/// </summary>
/// <param name="Code">The return code; 1–20 characters, uppercase letters, digits and '-'.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="PeriodMonths">The period length in months (1, 3, 6 or 12); periods start on 1 January and every <paramref name="PeriodMonths"/> months after.</param>
/// <param name="ValidFrom">The first day of the first period the definition applies to.</param>
/// <param name="Format">The code of the output format (<see cref="TaxReturnSlots.Format"/>).</param>
/// <param name="Boxes">The boxes, in form order.</param>
/// <param name="Annexes">The annexes, in form order.</param>
/// <param name="Due">When a period's return is due (spec vat-returns-web); null for no due date (never overdue).</param>
/// <param name="NilReturnRequired">True (default) when a period with nothing to declare must still be filed; false when only a period with something to declare needs a return (e.g. an EU sales list).</param>
public sealed record TaxReturnDefinition(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    int PeriodMonths,
    DateOnly ValidFrom,
    string Format,
    IReadOnlyList<TaxReturnBox> Boxes,
    IReadOnlyList<TaxReturnAnnexDefinition> Annexes,
    TaxReturnDueRule? Due = null,
    bool NilReturnRequired = true);
