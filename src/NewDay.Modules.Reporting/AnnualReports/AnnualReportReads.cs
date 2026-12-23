using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;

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
    DateTimeOffset ReadAt)
{
    /// <summary>The version's checks, so a client can evaluate them on entered amounts (AR64).</summary>
    public IReadOnlyList<AnnualReportCheck> Checks { get; init; } = [];
}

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
/// <param name="Definition">The code of the definition filed; numbers run per definition and year.</param>
/// <param name="FilingNo">The filing's number.</param>
/// <param name="On">The filing date.</param>
/// <param name="Sha256">The filed file's hash.</param>
public sealed record AnnualReportFilingSummary(string Definition, int FilingNo, DateOnly On, string Sha256);

/// <summary>The names of the annual report's record reads.</summary>
public static class AnnualReportReadNames
{
    /// <summary>The record read of a year's filings, id <c>{definition}:{yyyy-MM-dd}</c>.</summary>
    public const string Year = "annual-report-year";
}

/// <summary>One filing as the record <c>annual-report-year</c> shows it.</summary>
/// <param name="FilingNo">The filing's number.</param>
/// <param name="On">The filing date.</param>
/// <param name="Version">The definition version used.</param>
/// <param name="File">The exact file filed (to download).</param>
public sealed record AnnualReportFilingView(
    [Label("en", "Filing no."), Label("et", "Esitamise nr")] int FilingNo,
    [Label("en", "Filing date"), Label("et", "Esitamise kuupäev")] DateOnly On,
    [Label("en", "Version"), Label("et", "Versioon")] DateOnly Version,
    [Label("en", "File"), Label("et", "Fail")] AnnualReportFile File);

/// <summary>The record <c>annual-report-year</c>: a fiscal year's filings of one definition (AR71).</summary>
/// <param name="Id">The record id, <c>{definition}:{yyyy-MM-dd}</c>.</param>
/// <param name="Definition">The definition's code.</param>
/// <param name="Start">The fiscal year's first day.</param>
/// <param name="End">The fiscal year's last day.</param>
/// <param name="Filings">The filings, oldest first.</param>
[Label("en", "Annual report"), Label("et", "Majandusaasta aruanne")]
public sealed record AnnualReportYearView(
    [Label("en", "Id"), Label("et", "Tunnus")] string Id,
    [Label("en", "Definition"), Label("et", "Aruande vorm")] string Definition,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly Start,
    [Label("en", "Fiscal year end"), Label("et", "Majandusaasta lõpp")] DateOnly End,
    [Label("en", "Filings"), Label("et", "Esitamised")] IReadOnlyList<AnnualReportFilingView> Filings);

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
    /// <summary>The most accounts or fiscal years a read holds in memory.</summary>
    private const int MaxRows = 200_000;

    /// <summary>How long before now an explicit "known at" must be (as the reports, spec reporting R48).</summary>
    private static readonly TimeSpan KnownAtMargin = TimeSpan.FromSeconds(5);

    /// <summary>The scope.</summary>
    public ReadScope Scope { get; } = scope ?? throw new ArgumentNullException(nameof(scope));

    /// <summary>The clock.</summary>
    public TimeProvider Time { get; } = time ?? TimeProvider.System;

    private CommandContext ReadContext => new(Scope.Tenant, Scope.Company, new Actor("read", ActorKind.System));

    /// <summary><c>list_annual_reports</c>.</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<AnnualReportList> ListAsync(CancellationToken cancellationToken = default)
    {
        var company = Scope.Company;
        var years = (await Scope.AllStatesWithinCapAsync(FinanceStreams.FiscalYearCategory, Scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<FiscalYearState>()
            .OrderByDescending(y => y.Start)
            .ToList();
        var filed = (await Scope.AllStatesWithinCapAsync(AnnualReportStreams.YearCategory, Scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<AnnualReportYearState>()
            .ToLookup(y => y.Start);
        var (offered, statuses) = await Committed().ReadCommittedAsync(
            ReadContext,
            reads => (AnnualReportPreparation.Offered(reads, company), years.Select(y => LedgerStatus(reads, company, y.Start)).ToList()),
            cancellationToken).ConfigureAwait(false);
        var definitions = offered
            .Select(d => d.Code)
            .Distinct(StringComparer.Ordinal)
            .Select(code => AnnualReportVersions.Of(offered, code))
            .Select(versions => new AnnualReportDefinitionSummary(
                versions[^1].Code,
                versions[^1].Labels,
                [.. versions.Select(v => new AnnualReportVersionSummary(v.ValidFrom, v.Taxonomy))]))
            .ToList();
        var fiscalYears = years.Select((y, i) =>
        {
            var filings = AnnualReportFilings.Summaries(filed[y.Start]);
            return new AnnualReportFiscalYearSummary(
                y.Start,
                y.End,
                Scope.Today > y.End,
                statuses[i] is { } status ? StatusText(status) : null,
                filings,
                filings.Count == 0 ? null : filings[^1].Sha256);
        }).ToList();
        return new AnnualReportList(definitions, fiscalYears);
    }

    /// <summary><c>get_annual_report</c>.</summary>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The fiscal year's first day.</param>
    /// <param name="on">The filing date; null for the company's today.</param>
    /// <param name="knownAt">The as-known-at instant; null for now.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<AnnualReportPreview> GetAsync(string definition, DateOnly fiscalYearStart, DateOnly? on = null, DateTimeOffset? knownAt = null, CancellationToken cancellationToken = default)
    {
        var instant = Instant(knownAt);
        var filing = on ?? Scope.Today;
        var (setup, ledgerStatus) = await LoadAsync(definition, fiscalYearStart, filing, cancellationToken).ConfigureAwait(false);
        var version = setup.Version!;
        var year = setup.Year;
        var chart = await ChartAsync(cancellationToken).ConfigureAwait(false);

        // One batch, one snapshot (decision 8): the two legs of each column from the books, the current year's first
        // month (for year-partly-booked) and the journal position, all at the read instant.
        var queries = new List<JournalLineQuery>
        {
            new(null, null, year.Start.AddDays(-1), instant, ClosingEntries: ClosingEntries.Include),
            new(null, year.Start, year.End, instant, ClosingEntries: ClosingEntries.Exclude),
            new(null, year.Start, year.Start.AddMonths(1).AddDays(-1), instant, ClosingEntries: ClosingEntries.Include),
        };
        var priorBooks = setup.Entered is null ? setup.PriorBooks : null;
        if (priorBooks is not null)
        {
            queries.Add(new(null, null, priorBooks.Start.AddDays(-1), instant, ClosingEntries: ClosingEntries.Include));
            queries.Add(new(null, priorBooks.Start, priorBooks.End, instant, ClosingEntries: ClosingEntries.Exclude));
        }

        // The year's later months, for the first entry's date when the first month is empty (year-partly-booked).
        var months = Months(year);
        var monthBase = queries.Count;
        queries.AddRange(months.Skip(1).Select(m => new JournalLineQuery(null, m.From, m.To, instant, ClosingEntries: ClosingEntries.Include)));

        var read = await Scope.Explain.ReadJournalBatchAsync(ReadContext, new JournalReadBatch(queries, Position: true, PositionAt: instant), cancellationToken).ConfigureAwait(false);
        var current = new AnnualReportLegTotals(Nets(read.Totals[0]), Nets(read.Totals[1]));
        var priorLegs = priorBooks is null ? null : new AnnualReportLegTotals(Nets(read.Totals[3]), Nets(read.Totals[4]));

        var asked = AnnualReportPreparation.Asked(chart, [current, .. priorLegs is null ? Array.Empty<AnnualReportLegTotals>() : [priorLegs]]);
        var answers = await AnswersAsync(version, chart.Where(a => asked.Contains(a.Number)).ToList(), setup.Rows, cancellationToken).ConfigureAwait(false);

        var prior = AnnualReportPreparation.Prior(setup, priorLegs);
        var source = prior?.Source ?? AnnualReportComparativesSource.None;
        var computed = AnnualReportComputation.Compute(new AnnualReportComputationInput(
            version,
            chart,
            answers,
            new AnnualReportColumnInput(year, AnnualReportComparativesSource.Books, current, null),
            prior,
            instant));

        var (file, errors) = AnnualReportPreparation.Write(setup, prior, computed, filing);

        var warnings = new List<TypedError>();
        if (filing <= year.End)
        {
            warnings.Add(AnnualReportPreparation.YearNotEnded(year.End, filing));
        }

        var firstMonth = read.Totals[2].Count > 0
            ? 0
            : Enumerable.Range(1, months.Count - 1).FirstOrDefault(m => read.Totals[monthBase + m - 1].Count > 0, -1);
        if (firstMonth > 0
            && await FirstDayAsync(months[firstMonth], instant, cancellationToken).ConfigureAwait(false) is { } firstEntry)
        {
            warnings.Add(new TypedError(
                AnnualReportErrors.YearPartlyBooked,
                $"The year's first entry is on {ErrorArgs.Date(firstEntry)}; the months before it have no entries.",
                "fiscalYearStart",
                "year-booked",
                args: ErrorArgs.Of(("firstEntry", ErrorArgs.Date(firstEntry)))));
        }

        if (source == AnnualReportComparativesSource.None)
        {
            warnings.Add(new TypedError(
                AnnualReportErrors.NoComparatives,
                "The report has no comparatives for the prior year.",
                "fiscalYearStart",
                "comparatives",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetAnnualReportComparatives))!, "Enter the prior year's figures if the company existed then.")));
        }
        else if (source == AnnualReportComparativesSource.Entered && setup.PriorBooks is not null)
        {
            warnings.Add(new TypedError(
                AnnualReportErrors.ComparativesEntered,
                $"The prior year from {ErrorArgs.Date(prior!.Year.Start)} is shown as entered, not from the books.",
                "fiscalYearStart",
                "comparatives",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetAnnualReportComparatives))!, "Remove the entered figures to show the books."),
                ErrorArgs.Of(("priorStart", ErrorArgs.Date(prior.Year.Start)))));
        }

        if (ledgerStatus == YearEndStatus.Open)
        {
            warnings.Add(new TypedError(
                AnnualReportErrors.YearNotClosed,
                $"The fiscal year starting on {ErrorArgs.Date(year.Start)} is not closed yet.",
                "fiscalYearStart",
                "year-closed",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CloseFiscalYear))!, "Close the fiscal year when its books are final."),
                ErrorArgs.Of(("start", ErrorArgs.Date(year.Start)))));
        }

        return new AnnualReportPreview(
            version.Code,
            version.ValidFrom,
            version.Taxonomy,
            filing,
            year,
            new AnnualReportPriorYear(prior?.Year.Start, prior?.Year.End, source),
            computed.Statements,
            errors,
            warnings,
            file,
            read.Position,
            instant)
        {
            Checks = version.Checks,
        };
    }

    /// <summary><c>get_annual_report_mapping</c>.</summary>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The year of the amounts; null for none.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<AnnualReportMappingView> GetMappingAsync(string definition, DateOnly? fiscalYearStart = null, CancellationToken cancellationToken = default)
    {
        var instant = Time.GetUtcNow().ToUniversalTime();
        var company = Scope.Company;
        var setup = await Committed().ReadCommittedAsync(
            ReadContext,
            reads =>
            {
                var latest = AnnualReportVersions.Latest(AnnualReportPreparation.Offered(reads, company), definition);
                var rows = reads.Get<AnnualReportMappingState>(AnnualReportStreams.Mapping(company, definition))?.Rows ?? [];
                FiscalYearState? year = null;
                FiscalYearState? prior = null;
                if (latest is not null && fiscalYearStart is { } start)
                {
                    year = reads.Get<FiscalYearState>(FinanceStreams.FiscalYear(company, start.Year)) is { } found && found.Start == start ? found : null;
                    prior = year is null ? null : FiscalYears.Containing(reads, company, start.AddDays(-1));
                }

                return (Latest: latest, Rows: rows, Year: year, Prior: prior);
            },
            cancellationToken).ConfigureAwait(false);
        if (setup.Latest is not { } latest)
        {
            throw new AnnualReportReadException([AnnualReportHandlers.DefinitionUnknown(definition)]);
        }

        if (fiscalYearStart is { } wanted && setup.Year is null)
        {
            throw new AnnualReportReadException([AnnualReportHandlers.FiscalYearNotFound(wanted)]);
        }

        var chart = await ChartAsync(cancellationToken).ConfigureAwait(false);
        Dictionary<string, decimal>? current = null;
        Dictionary<string, decimal>? prior = null;
        if (setup.Year is { } year)
        {
            var queries = new List<JournalLineQuery>
            {
                new(null, null, year.Start.AddDays(-1), instant, ClosingEntries: ClosingEntries.Include),
                new(null, year.Start, year.End, instant, ClosingEntries: ClosingEntries.Exclude),
            };
            if (setup.Prior is { } priorYear)
            {
                queries.Add(new(null, null, priorYear.Start.AddDays(-1), instant, ClosingEntries: ClosingEntries.Include));
                queries.Add(new(null, priorYear.Start, priorYear.End, instant, ClosingEntries: ClosingEntries.Exclude));
            }

            var read = await Scope.Explain.ReadJournalBatchAsync(ReadContext, new JournalReadBatch(queries), cancellationToken).ConfigureAwait(false);
            current = Amounts(chart, read.Totals[0], read.Totals[1]);
            prior = setup.Prior is null ? null : Amounts(chart, read.Totals[2], read.Totals[3]);
        }

        var answers = await AnswersAsync(latest, chart, setup.Rows, cancellationToken).ConfigureAwait(false);
        var mappable = AnnualReportVersions.Mappable(latest).ToDictionary(l => l.Code, StringComparer.Ordinal);
        var companyRows = setup.Rows.ToDictionary(r => r.Account, r => r.Line, StringComparer.Ordinal);
        var accounts = chart.Select(a =>
        {
            var answer = answers.GetValueOrDefault(a.Number) ?? new AnnualReportLineResult(null, AnnualReportLineSource.None);
            var fits = answer.Line is { } line && mappable.TryGetValue(line, out var target) && target.Statement == AnnualReportLineRule.StatementOf(a.Category);
            decimal? amount = current is null ? null : current.GetValueOrDefault(a.Number);
            decimal? priorAmount = prior is null ? null : prior.GetValueOrDefault(a.Number);
            return new AnnualReportMappingAccount(
                a.Number,
                a.Name,
                a.Category,
                answer.Line,
                answer.Source,
                companyRows.GetValueOrDefault(a.Number),
                amount,
                priorAmount,
                !fits && ((amount ?? 0m) != 0m || (priorAmount ?? 0m) != 0m));
        }).ToList();
        return new AnnualReportMappingView(latest.Code, latest.ValidFrom, fiscalYearStart, accounts);
    }

    // ---- Loading ----------------------------------------------------------------------------------------------------

    /// <summary>The report's setup and the year's ledger status, in one pass of the committed read context.</summary>
    private async Task<(AnnualReportSetup Setup, YearEndStatus? LedgerStatus)> LoadAsync(string definition, DateOnly fiscalYearStart, DateOnly on, CancellationToken cancellationToken)
    {
        var company = Scope.Company;
        var loaded = await Committed().ReadCommittedAsync(
            ReadContext,
            reads => (Setup: AnnualReportPreparation.Load(reads, company, definition, fiscalYearStart, on), Status: LedgerStatus(reads, company, fiscalYearStart)),
            cancellationToken).ConfigureAwait(false);
        return loaded.Setup.Refusals is { Count: > 0 } refusals ? throw new AnnualReportReadException(refusals) : loaded;
    }

    /// <summary>The year's state in the ledger (decision 12): open when it was never closed; null without the ledger module.</summary>
    private static YearEndStatus? LedgerStatus(IReadContext reads, CompanyId company, DateOnly start)
    {
        // Without the ledger module its slot answers its default, false (as the country packs ask it).
        return reads.Provide(LedgerSlots.Registered, company)
            ? reads.Get<YearEndState>(LedgerStreams.YearEnd(company, start))?.Status ?? YearEndStatus.Open
            : null;
    }

    private static string StatusText(YearEndStatus status) => status switch
    {
        YearEndStatus.Open => "open",
        YearEndStatus.Closed => "closed",
        YearEndStatus.HardClosed => "hard-closed",
        _ => status.ToString(),
    };

    private ICommittedReads Committed() =>
        Scope.Committed
        ?? Scope.State as ICommittedReads
        ?? Scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads
        ?? throw new InvalidOperationException("The annual report needs committed reads (ReadScope.Committed); the host did not provide them.");

    /// <summary>The company's chart of accounts in ordinal order.</summary>
    private async Task<IReadOnlyList<AnnualReportAccount>> ChartAsync(CancellationToken cancellationToken) =>
        [.. (await Scope.AllStatesWithinCapAsync(FinanceStreams.AccountCategory, Scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<AccountState>()
            .OrderBy(a => a.No, StringComparer.Ordinal)
            .Select(a => new AnnualReportAccount(a.No, a.Name, a.Category))];

    /// <summary>The read instant: the "known at" given (at least 5 seconds ago), else now.</summary>
    private DateTimeOffset Instant(DateTimeOffset? knownAt)
    {
        var now = Time.GetUtcNow();
        if (knownAt is { } given && given > now - KnownAtMargin)
        {
            throw new AnnualReportReadException([new TypedError(ReportingErrors.KnownAtTooRecent, "\"Known at\" must be at least 5 seconds in the past.", "knownAt", "known-at-settled")]);
        }

        return (knownAt ?? now).ToUniversalTime();
    }

    // ---- The journal ------------------------------------------------------------------------------------------------

    private static AnnualReportAccountNet[] Nets(IReadOnlyList<JournalAccountTotals> totals) =>
        [.. totals.OrderBy(t => t.Account, StringComparer.Ordinal).Select(t => new AnnualReportAccountNet(t.Account, t.Net))];

    private static Dictionary<string, decimal> Amounts(IReadOnlyList<AnnualReportAccount> chart, IReadOnlyList<JournalAccountTotals> opening, IReadOnlyList<JournalAccountTotals> movement)
    {
        var open = opening.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
        var move = movement.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
        return chart.ToDictionary(
            a => a.Number,
            a => AnnualReportLineRule.StatementOf(a.Category) == StatementKind.ChangeOverYear
                ? move.GetValueOrDefault(a.Number)
                : open.GetValueOrDefault(a.Number) + move.GetValueOrDefault(a.Number),
            StringComparer.Ordinal);
    }

    /// <summary>The year's months: from each month's first day to the day before the same day of the next month (the last one ends with the year).</summary>
    private static List<(DateOnly From, DateOnly To)> Months(AnnualReportYear year)
    {
        var months = new List<(DateOnly From, DateOnly To)>();
        for (var from = year.Start; from <= year.End; from = from.AddMonths(1))
        {
            var to = from.AddMonths(1).AddDays(-1);
            months.Add((from, to < year.End ? to : year.End));
        }

        return months;
    }

    /// <summary>
    /// The first day of <paramref name="month"/> with a journal line (decision: year-partly-booked): one batch of a query
    /// per day at the same instant as the report, so its answer belongs to the same snapshot.
    /// </summary>
    private async Task<DateOnly?> FirstDayAsync((DateOnly From, DateOnly To) month, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var days = new List<DateOnly>();
        for (var day = month.From; day <= month.To; day = day.AddDays(1))
        {
            days.Add(day);
        }

        var read = await Scope.Explain.ReadJournalBatchAsync(
            ReadContext,
            new JournalReadBatch([.. days.Select(d => new JournalLineQuery(null, d, d, instant, ClosingEntries: ClosingEntries.Include))]),
            cancellationToken).ConfigureAwait(false);
        var first = Enumerable.Range(0, days.Count).FirstOrDefault(i => read.Totals[i].Count > 0, -1);
        return first < 0 ? null : days[first];
    }

    // ---- The line rule ------------------------------------------------------------------------------------------------

    /// <summary>
    /// The line rule's answer for each account (decision 3), through one read-side rule session: a discovery pass when a
    /// provider prefetches, then real passes that load what they stopped on. Without a session, the built-in rule.
    /// </summary>
    private async Task<Dictionary<string, AnnualReportLineResult>> AnswersAsync(
        AnnualReportDefinition version, IReadOnlyList<AnnualReportAccount> accounts, IReadOnlyList<AnnualReportMappingRow> rows, CancellationToken cancellationToken)
    {
        var requests = AnnualReportPreparation.LineRequests(Scope.Company, version, accounts, rows);

        Dictionary<string, AnnualReportLineResult> Ask(Func<AnnualReportLineRequest, AnnualReportLineResult> ask) =>
            requests.ToDictionary(r => r.Account, ask, StringComparer.Ordinal);

        if (Scope.Rules is null || requests.Count == 0)
        {
            return Ask(AnnualReportLineRule.BuiltIn);
        }

        try
        {
            var session = await Scope.Rules.OpenAsync([AnnualReportSlots.Line.Name], requests.Count, cancellationToken).ConfigureAwait(false);
            if (session.IsBuiltIn(AnnualReportSlots.Line.Name))
            {
                return Ask(AnnualReportLineRule.BuiltIn);
            }

            if (session.NeedsDiscovery)
            {
                session.BeginPass(discovery: true);
                try
                {
                    Ask(r => session.Provide(AnnualReportSlots.Line, r));
                }
                catch (Exception e) when (e is StreamNotLoadedException or RuleRefusedException)
                {
                    // A discovery pass only collects what to load; the real pass decides.
                }

                await session.LoadPendingAsync(cancellationToken).ConfigureAwait(false);
            }

            var passes = 64 + (2 * requests.Count) + 2;
            StreamId? stoppedOn = null;
            while (true)
            {
                session.BeginPass(discovery: false);
                try
                {
                    return Ask(r => session.Provide(AnnualReportSlots.Line, r));
                }
                catch (StreamNotLoadedException missing) when (--passes > 0 && missing.Stream != stoppedOn)
                {
                    stoppedOn = missing.Stream;
                    await session.LoadPendingAsync(cancellationToken).ConfigureAwait(false);
                }
            }
        }
        catch (RuleRefusedException e)
        {
            throw new AnnualReportReadException([e.Error]);
        }
    }
}
