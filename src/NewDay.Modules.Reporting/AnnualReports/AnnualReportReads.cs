using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

// The annual report's reads (docs/specs/annual-report.md Model "Reads"): GET /annual-reports (list_annual_reports),
// GET /annual-reports/{definition}/{fiscalYearStart} (get_annual_report), its /file, and
// GET /annual-reports/{definition}/mapping (get_annual_report_mapping), all on operation reporting.read.

/// <summary>The prior column's dates and source.</summary>
/// <param name="Start">The prior year's first day; null when there is no prior column.</param>
/// <param name="End">The prior year's last day; null when there is no prior column.</param>
/// <param name="Source">Books, entered or none.</param>
public sealed record AnnualReportPriorYear(DateOnly? Start, DateOnly? End, AnnualReportComparativesSource Source);

/// <summary>The answer of <c>get_annual_report</c>.</summary>
/// <param name="Definition">The definition's code.</param>
/// <param name="Version">The version used (its <see cref="AnnualReportDefinition.ValidFrom"/>).</param>
/// <param name="Taxonomy">The version's taxonomy.</param>
/// <param name="On">The filing date the version was chosen for.</param>
/// <param name="FiscalYear">The fiscal year.</param>
/// <param name="PriorYear">The prior column.</param>
/// <param name="Statements">The statements.</param>
/// <param name="Errors">Every error; the file is null when there is one.</param>
/// <param name="Warnings">Every warning.</param>
/// <param name="File">The file, or null.</param>
/// <param name="JournalPosition">The journal position the read reflects.</param>
/// <param name="ReadAt">The read instant (the known-at given, else the run's instant).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportPreview(
    string Definition,
    DateOnly Version,
    string Taxonomy,
    DateOnly On,
    AnnualReportYear FiscalYear,
    AnnualReportPriorYear PriorYear,
    IReadOnlyList<AnnualReportStatementView> Statements,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<TypedError> Warnings,
    AnnualReportFile? File,
    long JournalPosition,
    DateTimeOffset ReadAt);

/// <summary>An account of <c>get_annual_report_mapping</c>.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Name">The account's name.</param>
/// <param name="Category">The account's category.</param>
/// <param name="Line">The effective line, or null.</param>
/// <param name="Source">Company, default, rule or none.</param>
/// <param name="CompanyLine">The company's row, if any (also when it no longer fits).</param>
/// <param name="Current">The account's amount in the given year from the books; null without a year.</param>
/// <param name="Prior">The account's amount in the prior year from the books; null without one.</param>
/// <param name="UnmappedWithAmount">True when the account has an amount and feeds no line.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportMappingAccount(
    string Account,
    string Name,
    AccountCategory Category,
    string? Line,
    AnnualReportLineSource Source,
    string? CompanyLine,
    decimal? Current,
    decimal? Prior,
    bool UnmappedWithAmount);

/// <summary>The answer of <c>get_annual_report_mapping</c>.</summary>
/// <param name="Definition">The definition's code.</param>
/// <param name="Version">The latest version's <see cref="AnnualReportDefinition.ValidFrom"/>.</param>
/// <param name="FiscalYearStart">The year of the amounts, or null.</param>
/// <param name="Accounts">Every account of the chart, in account order.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportMappingView(string Definition, DateOnly Version, DateOnly? FiscalYearStart, IReadOnlyList<AnnualReportMappingAccount> Accounts);

/// <summary>A version of a definition as <c>list_annual_reports</c> shows it.</summary>
/// <param name="ValidFrom">The version's first filing date.</param>
/// <param name="Taxonomy">Its taxonomy.</param>
public sealed record AnnualReportVersionSummary(DateOnly ValidFrom, string Taxonomy);

/// <summary>A definition as <c>list_annual_reports</c> shows it.</summary>
/// <param name="Code">The code.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Versions">The versions, oldest first.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportDefinitionSummary(string Code, IReadOnlyDictionary<string, string> Labels, IReadOnlyList<AnnualReportVersionSummary> Versions);

/// <summary>A filing of a year (increment C).</summary>
/// <param name="FilingNo">The filing's number.</param>
/// <param name="On">The filing date.</param>
/// <param name="Sha256">The filed file's hash.</param>
public sealed record AnnualReportFilingSummary(int FilingNo, DateOnly On, string Sha256);

/// <summary>A fiscal year as <c>list_annual_reports</c> shows it.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Ended">True when the company's today is after the last day.</param>
/// <param name="LedgerStatus">The year's ledger status (e.g. open, closed), or null without the ledger module.</param>
/// <param name="Filings">The filings, oldest first.</param>
/// <param name="LatestHash">The latest filing's hash, or null.</param>
public sealed record AnnualReportFiscalYearSummary(DateOnly Start, DateOnly End, bool Ended, string? LedgerStatus, IReadOnlyList<AnnualReportFilingSummary> Filings, string? LatestHash);

/// <summary>The answer of <c>list_annual_reports</c>.</summary>
/// <param name="Definitions">The definitions offered.</param>
/// <param name="FiscalYears">The company's fiscal years, newest first.</param>
public sealed record AnnualReportList(IReadOnlyList<AnnualReportDefinitionSummary> Definitions, IReadOnlyList<AnnualReportFiscalYearSummary> FiscalYears);

/// <summary>
/// The annual report reads over committed state (docs/specs/annual-report.md decision 8): definitions and formats from
/// the slots, the line rule through <see cref="ReadScope.Rules"/>, the legs in one journal batch. Refusals throw
/// <see cref="AnnualReportReadException"/>.
/// </summary>
/// <param name="scope">The read scope (tenant, company, state, explain, rules, committed reads).</param>
/// <param name="time">The clock for the run's instant; null for the system clock.</param>
public sealed class AnnualReportReader(ReadScope scope, TimeProvider? time = null)
{
    /// <summary>The scope.</summary>
    public ReadScope Scope { get; } = scope;

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; } = time ?? TimeProvider.System;

    /// <summary><c>list_annual_reports</c>.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<AnnualReportList> ListAsync(CancellationToken cancellationToken = default) => throw new NotImplementedException();

    /// <summary><c>get_annual_report</c>.</summary>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The fiscal year's first day.</param>
    /// <param name="on">The filing date; null for the company's today.</param>
    /// <param name="knownAt">The as-known-at instant; null for now.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<AnnualReportPreview> GetAsync(string definition, DateOnly fiscalYearStart, DateOnly? on = null, DateTimeOffset? knownAt = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();

    /// <summary><c>get_annual_report_mapping</c>.</summary>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The year of the amounts; null for none.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<AnnualReportMappingView> GetMappingAsync(string definition, DateOnly? fiscalYearStart = null, CancellationToken cancellationToken = default) =>
        throw new NotImplementedException();
}
