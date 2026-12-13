using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

// The computation (docs/specs/annual-report.md decisions 7, 8, 10 and 13): one pure function used by the read and by
// the filing handler.

/// <summary>An account of the chart as the computation sees it.</summary>
/// <param name="Number">The account number.</param>
/// <param name="Name">The account's name.</param>
/// <param name="Category">The account's category.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportAccount(string Number, string Name, AccountCategory Category);

/// <summary>An account's net (debit positive) in one leg.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Net">The net.</param>
public sealed record AnnualReportAccountNet(string Account, decimal Net);

/// <summary>A column's two legs from the books (decision 7), each in account order.</summary>
/// <param name="Opening">Every line dated before the column's first day, closing entries included.</param>
/// <param name="Movement">The lines within the column's year, closing entries excluded.</param>
public sealed record AnnualReportLegTotals(IReadOnlyList<AnnualReportAccountNet> Opening, IReadOnlyList<AnnualReportAccountNet> Movement);

/// <summary>Where the prior column comes from (decision 9).</summary>
public enum AnnualReportComparativesSource
{
    /// <summary>Computed from the books, as the current column.</summary>
    Books,

    /// <summary>The company's entered record.</summary>
    Entered,

    /// <summary>No prior column.</summary>
    None,
}

/// <summary>A column's input: its year and either its legs from the books or its entered amounts.</summary>
/// <param name="Year">The column's year.</param>
/// <param name="Source">Books or entered (never none: a missing prior column is a null <see cref="AnnualReportComputationInput.Prior"/>).</param>
/// <param name="Books">The legs, for a column from the books; null otherwise.</param>
/// <param name="Entered">The entered amounts (signed as reported), for an entered column; null otherwise.</param>
public sealed record AnnualReportColumnInput(
    AnnualReportYear Year,
    AnnualReportComparativesSource Source,
    AnnualReportLegTotals? Books,
    IReadOnlyList<AnnualReportComparativeAmount>? Entered);

/// <summary>What <see cref="AnnualReportComputation.Compute"/> is given.</summary>
/// <param name="Definition">The definition version.</param>
/// <param name="Chart">The account chart (number, name, category), in account order.</param>
/// <param name="Answers">The rule's answer per account asked (accounts with an amount in either column); an account not listed feeds no line.</param>
/// <param name="Current">The current column.</param>
/// <param name="Prior">The prior column, or null when there is none.</param>
/// <param name="KnownAt">The read instant the legs' <see cref="CellQuery"/> carry.</param>
public sealed record AnnualReportComputationInput(
    AnnualReportDefinition Definition,
    IReadOnlyList<AnnualReportAccount> Chart,
    IReadOnlyDictionary<string, AnnualReportLineResult> Answers,
    AnnualReportColumnInput Current,
    AnnualReportColumnInput? Prior,
    DateTimeOffset? KnownAt);

/// <summary>An amount of a line in one column, with the legs that explain it (decision 8).</summary>
/// <param name="Value">The amount as shown.</param>
/// <param name="Legs">
/// The queries that explain it: two for a balance sheet <c>Mapped</c> line (opening, movement), one for an income
/// statement line, up to three for the <c>YearResult</c> line, none for a total or an entered amount.
/// </param>
public sealed record AnnualReportAmount(decimal Value, IReadOnlyList<CellQuery> Legs);

/// <summary>A computed line.</summary>
/// <param name="Code">The line's code.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Element">The element, or null for a heading.</param>
/// <param name="Kind">The line's kind.</param>
/// <param name="Sign">The line's sign.</param>
/// <param name="Required">True when written to the file even when zero.</param>
/// <param name="Current">The current amount; null for a heading.</param>
/// <param name="Prior">The prior amount; null for a heading and when there is no prior column.</param>
/// <param name="Operands">For a total: the lines it is computed from, in formula order; empty otherwise.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportLineView(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    string? Element,
    AnnualReportLineKind Kind,
    AnnualReportSign Sign,
    bool Required,
    AnnualReportAmount? Current,
    AnnualReportAmount? Prior,
    IReadOnlyList<string> Operands)
{
    /// <summary>The line's dimension members (decision 4).</summary>
    public IReadOnlyList<XbrlMember> Members { get; init; } = [];
}

/// <summary>A computed statement.</summary>
/// <param name="Code">The statement's code.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Kind">Balance at end or change over the year.</param>
/// <param name="Lines">The lines, in definition order.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportStatementView(string Code, IReadOnlyDictionary<string, string> Labels, StatementKind Kind, IReadOnlyList<AnnualReportLineView> Lines);

/// <summary>What the computation gives: the statements and the errors (decisions 10 and 13).</summary>
/// <param name="Statements">The statements, in definition order.</param>
/// <param name="Errors">
/// Unmapped accounts, mappings that no longer fit, an earlier result not closed and failed checks, in that order within
/// each column; a column's checks are not evaluated while it has any of the others.
/// </param>
public sealed record AnnualReportComputed(IReadOnlyList<AnnualReportStatementView> Statements, IReadOnlyList<TypedError> Errors);

/// <summary>The annual report computation (decision 8). Pure.</summary>
public static class AnnualReportComputation
{
    /// <summary>Computes the statements and their errors.</summary>
    /// <param name="input">The definition, the rule's answers, the chart and the legs.</param>
    public static AnnualReportComputed Compute(AnnualReportComputationInput input) => throw new NotImplementedException();
}
