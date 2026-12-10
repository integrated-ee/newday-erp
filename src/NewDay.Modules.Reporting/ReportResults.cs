using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>The parameters of a report run.</summary>
/// <param name="From">The run's first posting date; null for the first day of the fiscal year that contains <paramref name="To"/>.</param>
/// <param name="To">The run's last posting date.</param>
/// <param name="KnownAt">
/// The second time axis: only journal entries whose command committed at or before this instant count ("March as it
/// stood at close"); null for everything committed so far.
/// </param>
/// <param name="Dimensions">Restricts every amount to journal lines with these global dimension values (all of them); null or empty for none.</param>
public sealed record ReportParameters(
    DateOnly? From,
    DateOnly To,
    DateTimeOffset? KnownAt = null,
    IReadOnlyList<DimensionFilter>? Dimensions = null);

/// <summary>What an amount cell totals.</summary>
public enum CellMeasure
{
    /// <summary>Every line, debit positive.</summary>
    Net,

    /// <summary>Debit lines only (amount above zero).</summary>
    Debit,

    /// <summary>Credit lines only, as a positive number.</summary>
    Credit,

    /// <summary>Not an amount: a formula over other cells (<see cref="CellQuery.Operands"/>).</summary>
    Formula,
}

/// <summary>A cell of a report result, by row and column code.</summary>
/// <param name="Row">The row's code (an expanded account row's code is <c>{row}:{account}</c>).</param>
/// <param name="Column">The column's code.</param>
public sealed record CellRef(string Row, string Column);

/// <summary>
/// What a cell is computed from, so it can be explained (design: "each cell carries its query"). An amount cell totals
/// the primary-ledger journal lines on <see cref="Accounts"/> posted from <see cref="From"/> to <see cref="To"/>,
/// committed by <see cref="KnownAt"/>, with the <see cref="Dimensions"/> values, by <see cref="Measure"/>, then flips
/// the sign when <see cref="FlipSign"/>. A formula cell is computed from <see cref="Operands"/>, cells of the same result.
/// </summary>
/// <param name="Cell">The cell.</param>
/// <param name="Measure">What it totals, or <see cref="CellMeasure.Formula"/>.</param>
/// <param name="Accounts">The account numbers the row's selector picks (ordinal order); empty for a formula cell.</param>
/// <param name="From">The first posting date; null for no lower bound (a balance).</param>
/// <param name="To">The last posting date.</param>
/// <param name="KnownAt">The as-known-at instant, or null.</param>
/// <param name="Dimensions">The dimension filters of the run, the row and the column together.</param>
/// <param name="FlipSign">True when the shown amount is the total with the opposite sign.</param>
/// <param name="Operands">For a formula cell: the cells it is computed from, in formula order; empty for an amount cell.</param>
/// <param name="ClosingEntries">Which entries the amount counts by their closing mark: the column's (docs/specs/year-end-close.md).</param>
public sealed record CellQuery(
    CellRef Cell,
    CellMeasure Measure,
    IReadOnlyList<string> Accounts,
    DateOnly? From,
    DateOnly To,
    DateTimeOffset? KnownAt,
    IReadOnlyList<DimensionFilter> Dimensions,
    bool FlipSign,
    IReadOnlyList<CellRef> Operands,
    ClosingEntries ClosingEntries = ClosingEntries.Include);

/// <summary>One cell of a report result.</summary>
/// <param name="Column">The column's code.</param>
/// <param name="Amount">The amount as shown, at the base currency's precision; null when a formula divides by zero.</param>
/// <param name="Query">What it is computed from.</param>
public sealed record ReportCell(string Column, decimal? Amount, CellQuery Query);

/// <summary>A column of a report result, with the period it resolved to.</summary>
/// <param name="Code">The column's code.</param>
/// <param name="Label">Its caption (English).</param>
/// <param name="Type">What it shows.</param>
/// <param name="From">The first posting date its amounts include; null for a balance (no lower bound) or a formula.</param>
/// <param name="To">The last posting date its amounts include; for an opening balance the day before the period.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportResultColumn(string Code, string Label, ReportColumnType Type, DateOnly? From, DateOnly? To)
{
    /// <summary>The column's caption in other UI languages (spec reports-and-navigation-ui RN4); empty when the definition has none.</summary>
    public IReadOnlyList<ReportText> Translations { get; init; } = [];
}

/// <summary>A row of a report result.</summary>
/// <param name="Code">The row's code; an expanded account row's is <c>{row}:{account}</c>.</param>
/// <param name="Label">Its caption (English); an expanded account row's is the account's name.</param>
/// <param name="Type">The definition row's type (an expanded account row is <see cref="ReportRowType.Accounts"/>).</param>
/// <param name="Account">An expanded account row's account number; null otherwise.</param>
/// <param name="Parent">An expanded account row's row code; null otherwise.</param>
/// <param name="Cells">One cell per column, in column order; empty for a heading.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportResultRow(string Code, string Label, ReportRowType Type, string? Account, string? Parent, IReadOnlyList<ReportCell> Cells)
{
    /// <summary>The row's caption in other UI languages (RN4); empty for an expanded account row and when the definition has none.</summary>
    public IReadOnlyList<ReportText> Translations { get; init; } = [];
}

/// <summary>The checks a run makes beside the numbers.</summary>
/// <param name="UnmappedAccounts">Accounts the definition's coverage names that no account row maps (ordinal order); empty without coverage.</param>
/// <param name="AccountsMappedTwice">Accounts the coverage names that more than one account row maps (ordinal order).</param>
/// <param name="UnbalancedColumns">Columns in which the balance check is not zero (column order); empty without a balance check.</param>
public sealed record ReportChecks(
    IReadOnlyList<string> UnmappedAccounts,
    IReadOnlyList<string> AccountsMappedTwice,
    IReadOnlyList<string> UnbalancedColumns);

/// <summary>The result of a report run.</summary>
/// <param name="Code">The report's code.</param>
/// <param name="Name">Its name (English).</param>
/// <param name="DefinitionVersion">The saved definition's version that ran; 0 for a standard report or a preview.</param>
/// <param name="From">The run's first posting date (resolved when the request left it out).</param>
/// <param name="To">The run's last posting date.</param>
/// <param name="KnownAt">The as-known-at instant, or null.</param>
/// <param name="Dimensions">The run's dimension filters.</param>
/// <param name="Currency">The company's base currency: every amount is in it.</param>
/// <param name="Columns">The columns, in definition order.</param>
/// <param name="Rows">The rows, in definition order, expanded account rows before their row; hidden rows left out.</param>
/// <param name="JournalPosition">
/// The journal position the result reflects: the highest journal entry sequence committed by <paramref name="KnownAt"/>
/// (or so far), whatever the filters; 0 when there is none.
/// </param>
/// <param name="Checks">Coverage and balance checks.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportResult(
    string Code,
    string Name,
    long DefinitionVersion,
    DateOnly From,
    DateOnly To,
    DateTimeOffset? KnownAt,
    IReadOnlyList<DimensionFilter> Dimensions,
    string Currency,
    IReadOnlyList<ReportResultColumn> Columns,
    IReadOnlyList<ReportResultRow> Rows,
    long JournalPosition,
    ReportChecks Checks)
{
    /// <summary>The report's name in other UI languages (RN4); empty when the definition has none.</summary>
    public IReadOnlyList<ReportText> Translations { get; init; } = [];
}

/// <summary>An account's part of an explained cell.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Name">Its name, or null.</param>
/// <param name="Amount">Its total by the cell's measure, before any sign flip (net: debit positive).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CellAccountTotal(string Account, string? Name, decimal Amount);

/// <summary>A journal line behind a cell; <c>(Sequence, Index)</c> is a kernel <see cref="JournalLineTarget"/>, which explains on to the command, actor and evidence.</summary>
/// <param name="Sequence">The entry's sequence.</param>
/// <param name="Index">The line's index in the entry, from 0.</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number, or null.</param>
/// <param name="Description">The line's text, or the entry's when the line has none.</param>
/// <param name="Account">The account.</param>
/// <param name="Amount">The line's amount, debit positive.</param>
/// <param name="Party">The line's party, or null.</param>
/// <param name="Closing">True when the line's entry is a closing entry (docs/specs/year-end-close.md).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CellLine(long Sequence, int Index, DateOnly PostingDate, string? DocumentNo, string? Description, string Account, decimal Amount, PartyRef? Party, bool Closing = false);

/// <summary>The explanation of an amount cell: the per-account totals, then the journal lines.</summary>
/// <param name="Query">The cell's query.</param>
/// <param name="Amount">The cell's amount as shown (sign flipped when the query says so), over every line.</param>
/// <param name="Accounts">The total per account that has a matching line, in ordinal account order.</param>
/// <param name="Lines">The matching lines in journal order (sequence, then index), at most the requested number.</param>
/// <param name="Truncated">True when more lines match than were listed.</param>
public sealed record CellExplanation(
    CellQuery Query,
    decimal Amount,
    IReadOnlyList<CellAccountTotal> Accounts,
    IReadOnlyList<CellLine> Lines,
    bool Truncated);
