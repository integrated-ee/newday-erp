using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

// The annual report's commands and records (docs/specs/annual-report.md Model "Commands", decisions 5 and 9).

/// <summary>One row of <see cref="SetAnnualReportMapping"/>.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Line">The line's code; null removes the company's row (back to the default).</param>
public sealed record AnnualReportMappingRowInput(
    [Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Line"), Label("et", "Rida")] string? Line);

/// <summary>
/// Sets the company's mapping overrides of an annual report definition (decision 5): a new version of
/// <c>annual-report.mapping/{company}:{definition}</c>; nothing when no row changes. Person or agent, scope
/// <c>reporting.admin</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Definition">The definition's code.</param>
/// <param name="Rows">The rows to set or remove.</param>
[ContractName("annual-report.set-mapping")]
[Label("en", "Set annual report mapping"), Label("et", "Määra majandusaasta aruande vastavused")]
public sealed record SetAnnualReportMapping(
    Guid CommandId,
    [Label("en", "Definition"), Label("et", "Aruande vorm")] string Definition,
    [Label("en", "Rows"), Label("et", "Read")] IReadOnlyList<AnnualReportMappingRowInput> Rows) : Command(CommandId);

/// <summary>One amount of <see cref="SetAnnualReportComparatives"/>: as reported (signed per the line), not a journal net.</summary>
/// <param name="Line">The line's code.</param>
/// <param name="Amount">The amount, at most two decimals.</param>
public sealed record AnnualReportComparativeAmount(
    [Label("en", "Line"), Label("et", "Rida")] string Line,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount);

/// <summary>
/// Sets the prior year's figures shown as comparatives in the report of the fiscal year starting on
/// <paramref name="FiscalYearStart"/> (decision 9). Scope <c>reporting.admin</c>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Definition">The definition's code.</param>
/// <param name="FiscalYearStart">The first day of the year whose report shows them.</param>
/// <param name="PriorStart">The prior year's first day; its last day is <paramref name="FiscalYearStart"/> − 1.</param>
/// <param name="Amounts">The amounts; empty removes the record's amounts.</param>
[ContractName("annual-report.set-comparatives")]
[Label("en", "Set annual report comparatives"), Label("et", "Määra majandusaasta aruande võrdlusandmed")]
public sealed record SetAnnualReportComparatives(
    Guid CommandId,
    [Label("en", "Definition"), Label("et", "Aruande vorm")] string Definition,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly FiscalYearStart,
    [Label("en", "Prior year start"), Label("et", "Eelmise aasta algus")] DateOnly PriorStart,
    [Label("en", "Amounts"), Label("et", "Summad")] IReadOnlyList<AnnualReportComparativeAmount> Amounts) : Command(CommandId);

/// <summary>A company's mapping row: the account feeds the line.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Line">The line's code.</param>
public sealed record AnnualReportMappingRow(string Account, string Line);

/// <summary>A version of <c>annual-report.mapping/{company}:{definition}</c>: the company's rows, in account order.</summary>
/// <param name="Rows">The rows.</param>
public sealed record AnnualReportMappingState(IReadOnlyList<AnnualReportMappingRow> Rows);

/// <summary>
/// A version of <c>annual-report.comparatives/{company}:{definition}:{fiscalYearStart}</c>: the prior year's dates and
/// amounts as entered; no amounts reads as no record.
/// </summary>
/// <param name="PriorStart">The prior year's first day.</param>
/// <param name="PriorEnd">The prior year's last day.</param>
/// <param name="Amounts">The amounts.</param>
public sealed record AnnualReportComparativesState(DateOnly PriorStart, DateOnly PriorEnd, IReadOnlyList<AnnualReportComparativeAmount> Amounts);

/// <summary>The annual report's record categories and keys.</summary>
public static class AnnualReportStreams
{
    /// <summary>The mapping record category.</summary>
    public const string MappingCategory = "annual-report.mapping";

    /// <summary>The comparatives record category.</summary>
    public const string ComparativesCategory = "annual-report.comparatives";

    /// <summary><c>annual-report.mapping/{company:D}:{definition}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="definition">The definition's code.</param>
    public static StreamId Mapping(CompanyId company, string definition) =>
        StreamId.For(MappingCategory, company.Value.ToString("D", CultureInfo.InvariantCulture) + ":" + definition);

    /// <summary><c>annual-report.comparatives/{company:D}:{definition}:{fiscalYearStart yyyy-MM-dd}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The first day of the year whose report shows them.</param>
    public static StreamId Comparatives(CompanyId company, string definition, DateOnly fiscalYearStart) =>
        StreamId.For(
            ComparativesCategory,
            company.Value.ToString("D", CultureInfo.InvariantCulture) + ":" + definition + ":" + fiscalYearStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
}
