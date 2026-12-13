using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

// The annual report framework (docs/specs/annual-report.md, #89, increment A): an annual report definition is data a
// localization offers through reporting.annual-report-definitions (decision 2). Country-neutral: the core passes a
// line's element and members on to the format and never interprets them.

/// <summary>What a statement's amounts are (decision 2).</summary>
public enum StatementKind
{
    /// <summary>Balances at the year's last day, before the year's own close (a balance sheet).</summary>
    BalanceAtEnd,

    /// <summary>Movements over the year, closing entries excluded (an income statement).</summary>
    ChangeOverYear,
}

/// <summary>What a line of a statement shows (decision 2).</summary>
public enum AnnualReportLineKind
{
    /// <summary>The total of the accounts mapped to it.</summary>
    Mapped,

    /// <summary>A formula over other lines of the same statement.</summary>
    Total,

    /// <summary>A balance sheet line: the income statement's result of the year, plus any accounts mapped to it.</summary>
    YearResult,

    /// <summary>A caption: no amount, no element.</summary>
    Heading,
}

/// <summary>How a mapped amount is signed (decision 2).</summary>
public enum AnnualReportSign
{
    /// <summary>The amount is the net (debit positive).</summary>
    Debit,

    /// <summary>The amount is the net negated (credit positive).</summary>
    Credit,
}

/// <summary>An explicit dimension member of an XBRL context: a dimension QName and a member QName (decision 4).</summary>
/// <param name="Dimension">The dimension's QName, e.g. <c>t:ScopeAxis</c>.</param>
/// <param name="Member">The member's QName.</param>
public sealed record XbrlMember(string Dimension, string Member);

/// <summary>A line of a statement (decision 2).</summary>
/// <param name="Code">The line's code, <c>^[A-Z][A-Z0-9_]{0,19}$</c>, unique in the definition.</param>
/// <param name="Labels">The labels by language code (<c>en</c>, <c>et</c>).</param>
/// <param name="Element">An opaque text the format writes (for example a QName); null for a heading.</param>
/// <param name="Kind">Mapped, total, year result or heading.</param>
/// <param name="Sign">Applies to the mapped amounts of a <see cref="AnnualReportLineKind.Mapped"/> or <see cref="AnnualReportLineKind.YearResult"/> line.</param>
/// <param name="Formula">A total's formula in the reporting framework's grammar; null otherwise.</param>
/// <param name="Required">True when the line is written to the file even when zero.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportLine(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    string? Element,
    AnnualReportLineKind Kind,
    AnnualReportSign Sign = AnnualReportSign.Debit,
    string? Formula = null,
    bool Required = false)
{
    /// <summary>The dimension members the format puts on this line's facts' contexts; empty for none (decision 4).</summary>
    public IReadOnlyList<XbrlMember> Members { get; init; } = [];
}

/// <summary>A statement of a definition (decision 2).</summary>
/// <param name="Code">The statement's code, <c>^[A-Z][A-Z0-9_]{0,19}$</c>.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Kind">Balance at end or change over the year.</param>
/// <param name="Lines">The lines, in order.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportStatement(string Code, IReadOnlyDictionary<string, string> Labels, StatementKind Kind, IReadOnlyList<AnnualReportLine> Lines);

/// <summary>An equality between two line codes of the definition that must hold in every column (decision 13).</summary>
/// <param name="Code">The check's code, e.g. <c>balance-sheet-balances</c>.</param>
/// <param name="Left">The left line's code.</param>
/// <param name="Right">The right line's code.</param>
public sealed record AnnualReportCheck(string Code, string Left, string Right);

/// <summary>One row of a definition's default mapping: accounts the selector picks feed the line (decision 2).</summary>
/// <param name="Selector">An account selector in the reporting framework's syntax (numbers, ranges, prefixes, categories).</param>
/// <param name="Line">The line's code.</param>
public sealed record AnnualReportDefaultMapping(string Selector, string Line);

/// <summary>
/// An annual report definition version, offered by a localization (decision 2). Versions of one code are told apart by
/// <see cref="ValidFrom"/> (decision 11).
/// </summary>
/// <param name="Code">The definition's code, <c>^[A-Z0-9-]{1,20}$</c>.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="ValidFrom">The first filing date this version applies to.</param>
/// <param name="Taxonomy">An opaque text the format understands, shown to people.</param>
/// <param name="FormatCode">The format that writes the file.</param>
/// <param name="Statements">The statements, in order.</param>
/// <param name="Checks">The checks.</param>
/// <param name="DefaultMapping">The default mapping, tried in order; the first match wins.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportDefinition(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    DateOnly ValidFrom,
    string Taxonomy,
    string FormatCode,
    IReadOnlyList<AnnualReportStatement> Statements,
    IReadOnlyList<AnnualReportCheck> Checks,
    IReadOnlyList<AnnualReportDefaultMapping> DefaultMapping);

/// <summary>Chooses the version of a definition a report uses (decision 11). Pure.</summary>
public static class AnnualReportVersions
{
    /// <summary>
    /// The version of <paramref name="code"/> with the greatest <see cref="AnnualReportDefinition.ValidFrom"/> on or before
    /// <paramref name="on"/>; null when <paramref name="on"/> is before every version or no version has the code.
    /// </summary>
    /// <param name="definitions">What the slot offers (every code, every version).</param>
    /// <param name="code">The definition's code.</param>
    /// <param name="on">The filing date.</param>
    public static AnnualReportDefinition? Pick(IReadOnlyList<AnnualReportDefinition> definitions, string code, DateOnly on)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        AnnualReportDefinition? picked = null;
        foreach (var definition in Of(definitions, code))
        {
            if (definition.ValidFrom <= on && (picked is null || definition.ValidFrom > picked.ValidFrom))
            {
                picked = definition;
            }
        }

        return picked;
    }

    /// <summary>The versions of <paramref name="code"/> the slot offers, oldest first (the first of equal dates wins).</summary>
    /// <param name="definitions">What the slot offers.</param>
    /// <param name="code">The definition's code.</param>
    public static IReadOnlyList<AnnualReportDefinition> Of(IReadOnlyList<AnnualReportDefinition> definitions, string code)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        return [.. definitions
            .Where(d => d is not null && string.Equals(d.Code, code, StringComparison.Ordinal))
            .GroupBy(d => d.ValidFrom)
            .Select(g => g.First())
            .OrderBy(d => d.ValidFrom)];
    }

    /// <summary>The newest version of <paramref name="code"/> (what the commands check lines against), or null.</summary>
    /// <param name="definitions">What the slot offers.</param>
    /// <param name="code">The definition's code.</param>
    public static AnnualReportDefinition? Latest(IReadOnlyList<AnnualReportDefinition> definitions, string code) =>
        Of(definitions, code) is { Count: > 0 } versions ? versions[^1] : null;

    /// <summary>The <c>Mapped</c> and <c>YearResult</c> lines of <paramref name="definition"/> with their statements' kinds, in order.</summary>
    /// <param name="definition">A definition version.</param>
    public static IReadOnlyList<MappableLine> Mappable(AnnualReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        return [.. definition.Statements
            .SelectMany(s => s.Lines.Where(l => l.Kind is AnnualReportLineKind.Mapped or AnnualReportLineKind.YearResult).Select(l => new MappableLine(l.Code, s.Kind)))];
    }

    /// <summary>The line the definition's default mapping gives the account (the first selector that picks it wins), or null.</summary>
    /// <param name="definition">A definition version.</param>
    /// <param name="account">The account number.</param>
    /// <param name="category">The account's category.</param>
    public static string? DefaultLine(AnnualReportDefinition definition, string account, AccountCategory category)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var chart = new ChartAccount(account, category);
        foreach (var row in definition.DefaultMapping)
        {
            if (AccountSelector.Parse(row.Selector) is { } selector && selector.Picks(chart))
            {
                return row.Line;
            }
        }

        return null;
    }
}
