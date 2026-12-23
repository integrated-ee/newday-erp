using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>What a row of a report definition is (spec docs/specs/slice-4/reporting.md, "Definition model").</summary>
public enum ReportRowType
{
    /// <summary>A caption only; it has no cells.</summary>
    Heading,

    /// <summary>The total of the accounts its selector picks (an account selector row).</summary>
    Accounts,

    /// <summary>A formula over other rows, shown as a total.</summary>
    Total,

    /// <summary>A formula over other rows.</summary>
    Formula,
}

/// <summary>
/// Whether a report column counts closing entries (docs/specs/year-end-close.md decision 7, erratum YEE5): a column
/// offers only these two; the kernel's <see cref="NewDay.Kernel.ClosingEntries"/> also has <c>Only</c>, which a
/// column's cell query never uses. Labels: Include / Arvesta, Exclude / Jäta välja.
/// </summary>
public enum ClosingEntriesColumn
{
    /// <summary>Every line, closing entries included (the default).</summary>
    Include,

    /// <summary>No line of a closing entry.</summary>
    Exclude,
}

/// <summary>What a column of a report definition shows.</summary>
public enum ReportColumnType
{
    /// <summary>The balance at the end of the column's period: every line posted on or before its last day.</summary>
    Balance,

    /// <summary>The balance before the column's period: every line posted before its first day.</summary>
    OpeningBalance,

    /// <summary>The net change within the column's period.</summary>
    NetChange,

    /// <summary>The sum of the debit lines (amount above zero) within the column's period.</summary>
    Debit,

    /// <summary>The sum of the credit lines within the column's period, as a positive number.</summary>
    Credit,

    /// <summary>A formula over other columns of the same row.</summary>
    Formula,
}

/// <summary>Which period a column covers, relative to the run's period.</summary>
public enum ReportPeriod
{
    /// <summary>The run's period: from its first to its last day.</summary>
    Current,

    /// <summary>The run's period one year earlier.</summary>
    PriorYear,

    /// <summary>From the first day of the fiscal year that contains the run's last day, to the run's last day.</summary>
    YearToDate,
}

/// <summary>Which accounts a statutory statement must map exactly once (the coverage check).</summary>
public enum ReportCoverage
{
    /// <summary>No coverage check.</summary>
    None,

    /// <summary>Every asset, liability and equity account.</summary>
    BalanceSheet,

    /// <summary>Every income and expense account.</summary>
    IncomeStatement,

    /// <summary>Every account of the chart.</summary>
    All,
}

/// <summary>Restricts amounts to journal lines with one value of a global dimension.</summary>
/// <param name="Dimension">The dimension code; it must be one of the company's global dimensions.</param>
/// <param name="Value">The dimension value code.</param>
public sealed record DimensionFilter(
    [Label("en", "Dimension"), Label("et", "Dimensioon")] string Dimension,
    [Label("en", "Value"), Label("et", "Väärtus")] string Value);

/// <summary>A caption in another UI language than English.</summary>
/// <param name="Language">The language code, e.g. <c>et</c>.</param>
/// <param name="Text">The caption in that language.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportText(
    [Label("en", "Language"), Label("et", "Keel")] string Language,
    [Label("en", "Text"), Label("et", "Tekst")] string Text);

/// <summary>One row of a report definition.</summary>
/// <param name="Code">The row's code: 1–20 characters, uppercase letters, digits and '_', starting with a letter; unique in the definition.</param>
/// <param name="Label">The row's caption (English).</param>
/// <param name="Type">What the row is.</param>
/// <param name="Accounts">
/// For an <see cref="ReportRowType.Accounts"/> row: the account selector, items separated by commas: an account number
/// (<c>2410</c>), an inclusive range (<c>1000..1999</c>, ordinal), a prefix (<c>24*</c>), a category
/// (<c>category:Asset</c>) or <c>*</c> for every account. Null for other rows.
/// </param>
/// <param name="Formula">For a <see cref="ReportRowType.Total"/> or <see cref="ReportRowType.Formula"/> row: arithmetic on row codes and numbers with + − × ÷ and parentheses, plus <c>sum(A..B)</c>, <c>sum(A, B)</c>, <c>abs(x)</c> and <c>divnz(a, b)</c>.</param>
/// <param name="FlipSign">True shows the row's amounts with the opposite sign (e.g. income as a positive number).</param>
/// <param name="HideZero">True leaves the row out of the result when every cell is zero or empty.</param>
/// <param name="ExpandByAccount">True adds one row per account the selector picks (with a non-zero cell), before the row itself.</param>
/// <param name="Dimension">Restricts the row's amounts to one value of a global dimension; null for no restriction.</param>
/// <param name="Translations">The row's caption in other UI languages; null or empty to show the English one.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportRowDefinition(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Label"), Label("et", "Nimetus")] string Label,
    [Label("en", "Type"), Label("et", "Tüüp")] ReportRowType Type,
    [Label("en", "Accounts"), Label("et", "Kontod")] string? Accounts = null,
    [Label("en", "Formula"), Label("et", "Valem")] string? Formula = null,
    [Label("en", "Flip sign"), Label("et", "Vastupidine märk")] bool FlipSign = false,
    [Label("en", "Hide when zero"), Label("et", "Peida nulli korral")] bool HideZero = false,
    [Label("en", "Expand by account"), Label("et", "Laienda kontode kaupa")] bool ExpandByAccount = false,
    [Label("en", "Dimension filter"), Label("et", "Dimensiooni filter")] DimensionFilter? Dimension = null,
    [Label("en", "Translations"), Label("et", "Tõlked")] IReadOnlyList<ReportText>? Translations = null);

/// <summary>One column of a report definition.</summary>
/// <param name="Code">The column's code: 1–20 characters, uppercase letters, digits and '_', starting with a letter; unique in the definition.</param>
/// <param name="Label">The column's caption (English).</param>
/// <param name="Type">What the column shows.</param>
/// <param name="Period">Which period it covers, relative to the run's period; ignored by formula columns.</param>
/// <param name="Formula">For a <see cref="ReportColumnType.Formula"/> column: arithmetic on column codes, with the same grammar as row formulas.</param>
/// <param name="Dimension">Restricts the column's amounts to one value of a global dimension; null for no restriction.</param>
/// <param name="Translations">The column's caption in other UI languages; null or empty to show the English one.</param>
/// <param name="ClosingEntries">
/// Whether the column's amounts count closing entries (docs/specs/year-end-close.md decision 7): <c>Include</c> (the
/// default; a definition saved before has none and reads as it) or <c>Exclude</c>.
/// </param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ReportColumnDefinition(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Label"), Label("et", "Nimetus")] string Label,
    [Label("en", "Type"), Label("et", "Tüüp")] ReportColumnType Type,
    [Label("en", "Period"), Label("et", "Periood")] ReportPeriod Period = ReportPeriod.Current,
    [Label("en", "Formula"), Label("et", "Valem")] string? Formula = null,
    [Label("en", "Dimension filter"), Label("et", "Dimensiooni filter")] DimensionFilter? Dimension = null,
    [Label("en", "Translations"), Label("et", "Tõlked")] IReadOnlyList<ReportText>? Translations = null,
    [Label("en", "Closing entries"), Label("et", "Sulgemiskanded"),
     Option("include", "en", "Include"), Option("include", "et", "Arvesta"),
     Option("exclude", "en", "Exclude"), Option("exclude", "et", "Jäta välja")] ClosingEntriesColumn ClosingEntries = ClosingEntriesColumn.Include);

/// <summary>
/// Defines a report of the company: version 1 when the code is new, the next version otherwise (a report definition is
/// versioned master data). Refused when the definition is malformed, when a formula is invalid or circular, when the
/// code is a standard report's, or when <paramref name="Coverage"/> is set and an account it names is mapped by no
/// account row or by more than one.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The report's code: 1–20 characters, uppercase letters, digits, '-' and '_'; unique per company.</param>
/// <param name="Name">The report's name (English).</param>
/// <param name="Rows">The rows, in display order; at least one.</param>
/// <param name="Columns">The columns, in display order; at least one.</param>
/// <param name="Coverage">Which accounts must each be mapped by exactly one account row.</param>
/// <param name="BalanceCheck">A row formula that must be zero in every column (e.g. <c>ASSETS - LIAB_EQUITY</c>); null for none.</param>
/// <param name="Translations">The report's name in other UI languages; null or empty to show the English one.</param>
[ContractName("reporting.define-report")]
[Keywords("en", "report", "financial statement", "balance sheet", "income statement")]
[Keywords("et", "aruanne", "finantsaruanne", "bilanss", "kasumiaruanne")]
[Label("en", "Define report")]
[Label("et", "Määra aruanne")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DefineReport(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Rows"), Label("et", "Read")] IReadOnlyList<ReportRowDefinition> Rows,
    [Label("en", "Columns"), Label("et", "Veerud")] IReadOnlyList<ReportColumnDefinition> Columns,
    [Label("en", "Coverage check"), Label("et", "Katvuse kontroll")] ReportCoverage Coverage = ReportCoverage.None,
    [Label("en", "Balance check"), Label("et", "Tasakaalu kontroll")] string? BalanceCheck = null,
    [Label("en", "Translations"), Label("et", "Tõlked")] IReadOnlyList<ReportText>? Translations = null) : Command(CommandId);

/// <summary>A saved report definition: the state of record <see cref="ReportingStreams.Definition"/>.</summary>
/// <param name="Code">The report's code.</param>
/// <param name="Name">The report's name (English).</param>
/// <param name="Rows">The rows, in display order.</param>
/// <param name="Columns">The columns, in display order.</param>
/// <param name="Coverage">Which accounts must each be mapped exactly once.</param>
/// <param name="BalanceCheck">The balance check formula, or null.</param>
/// <param name="Translations">The name in other UI languages, or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Report definition"), Label("et", "Aruande vorm")]
public sealed record ReportDefinitionState(
    string Code,
    string Name,
    IReadOnlyList<ReportRowDefinition> Rows,
    IReadOnlyList<ReportColumnDefinition> Columns,
    ReportCoverage Coverage,
    string? BalanceCheck,
    IReadOnlyList<ReportText>? Translations);

/// <summary>The record streams of the reporting module.</summary>
public static class ReportingStreams
{
    /// <summary>Category of report definition records.</summary>
    public const string DefinitionCategory = "reporting.definition";

    /// <summary>Category of the chart rows the define handler checks coverage against.</summary>
    public const string ChartCategory = "reporting.chart";

    /// <summary>The company's chart row (every account with its category): key <c>{company:D}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Chart(CompanyId company) => StreamId.For(ChartCategory, company.Value.ToString("D"));

    /// <summary>The record of a company's report definition: key <c>{company:D}:{code}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The report's code.</param>
    public static StreamId Definition(CompanyId company, string code) =>
        StreamId.For(DefinitionCategory, company.Value.ToString("D") + ":" + code);
}

/// <summary>
/// The standard reports every company has without defining them: built-in definitions shipped with the module
/// (country-neutral, by account category). Their codes are reserved.
/// </summary>
public static class StandardReports
{
    /// <summary>Trial balance: every account, opening balance, debit, credit, net change and closing balance.</summary>
    public const string TrialBalance = "TB";

    /// <summary>Income statement by nature: income, expenses and the result, for the period and the year to date.</summary>
    public const string IncomeStatement = "IS";

    /// <summary>Balance sheet: assets, liabilities, equity and the result, at the period end and one year earlier.</summary>
    public const string BalanceSheet = "BS";

    /// <summary>The reserved codes.</summary>
    public static IReadOnlyList<string> Codes { get; } = [TrialBalance, IncomeStatement, BalanceSheet];
}
