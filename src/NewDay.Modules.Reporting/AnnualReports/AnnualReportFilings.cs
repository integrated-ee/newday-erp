using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The filing of an annual report (docs/specs/annual-report.md decisions 14 and 17, AR65–AR72): the handler of
/// <c>annual-report.record-filing</c>, the fold of the year's stream and what the reads show of it. Pure but for the record read.
/// </summary>
internal static class AnnualReportFilings
{
    /// <summary>
    /// Records that a person uploaded the file: computes the report again from the ledger balances and refuses unless it has
    /// no errors and its file is the one the person names by hash. Locks nothing.
    /// </summary>
    public static Decision Record(RecordAnnualReportFiling command, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                AnnualReportErrors.PersonRequired, "Only a signed-in person can record that an annual report was filed.", rule: "file-by-person"));
        }

        var company = reads.Context.Company;
        var setup = AnnualReportPreparation.Load(reads, company, command.Definition, command.FiscalYearStart, command.On, toFile: true);
        if (setup.Refusals.Count > 0)
        {
            return Decision.Refuse(setup.Refusals);
        }

        var version = setup.Version!;
        var report = Compute(reads, company, setup, command.On);
        if (report.File is not { } file)
        {
            return Decision.Refuse(report.Errors);
        }

        if (!string.Equals(file.Sha256, command.ExpectedHash, StringComparison.Ordinal))
        {
            return Decision.Refuse(new TypedError(
                AnnualReportErrors.FileChanged,
                $"The report's file has changed: its hash is {file.Sha256}, not {command.ExpectedHash}. Read the report again.",
                "expectedHash",
                "file-unchanged",
                args: ErrorArgs.Of(("expected", command.ExpectedHash), ("actual", file.Sha256))));
        }

        var stream = AnnualReportStreams.Year(company, version.Code, setup.Year.Start);
        var filingNo = (reads.Get<AnnualReportYearState>(stream)?.Filings.Count ?? 0) + 1;
        return Decision.Emit(stream, new AnnualReportFiledByHand(
            version.Code, version.ValidFrom, setup.Year.Start, setup.Year.End, command.On, filingNo, file.FileName, file.MediaType, file.Content, file.Sha256));
    }

    /// <summary>The report computed from the read context's ledger balances (decision 8): the same legs as the preview's batch.</summary>
    private static AnnualReportFormatResult Compute(IReadContext reads, CompanyId company, AnnualReportSetup setup, DateOnly on)
    {
        AnnualReportLegTotals Legs(DateOnly start, DateOnly end) => new(
            Nets(reads.LedgerBalances(DateOnly.MinValue, start.AddDays(-1), ClosingEntries.Include)),
            Nets(reads.LedgerBalances(start, end, ClosingEntries.Exclude)));

        var current = Legs(setup.Year.Start, setup.Year.End);
        var priorLegs = setup.Entered is null && setup.PriorBooks is { } books ? Legs(books.Start, books.End) : null;
        AnnualReportLegTotals[] columns = priorLegs is null ? [current] : [current, priorLegs];

        // The accounts with lines are the whole chart as far as the report goes: an account without any adds nothing.
        AnnualReportAccount[] chart =
        [
            .. columns.SelectMany(c => c.Opening.Concat(c.Movement))
                .Select(n => n.Account)
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .Select(no => reads.Get<AccountState>(FinanceStreams.Account(company, no)))
                .OfType<AccountState>()
                .Select(a => new AnnualReportAccount(a.No, a.Name, a.Category)),
        ];
        var asked = AnnualReportPreparation.Asked(chart, columns);
        var version = setup.Version!;
        var answers = AnnualReportPreparation.LineRequests(company, version, [.. chart.Where(a => asked.Contains(a.Number))], setup.Rows)
            .ToDictionary(r => r.Account, r => reads.Provide(AnnualReportSlots.Line, r), StringComparer.Ordinal);

        var prior = AnnualReportPreparation.Prior(setup, priorLegs);
        var computed = AnnualReportComputation.Compute(new AnnualReportComputationInput(
            version, chart, answers, new AnnualReportColumnInput(setup.Year, AnnualReportComparativesSource.Books, current, null), prior, null));
        return AnnualReportPreparation.Write(setup, prior, computed, on);
    }

    /// <summary>The balances summed over the global slots, per account in account order.</summary>
    private static AnnualReportAccountNet[] Nets(LedgerBalanceRows balances) =>
    [
        .. balances.Rows
            .GroupBy(r => r.Account, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new AnnualReportAccountNet(g.Key, g.Sum(r => r.Net))),
    ];

    /// <summary>The year's filings, folded from its stream.</summary>
    public static AnnualReportYearState? Apply(AnnualReportYearState? state, Event e) => e is AnnualReportFiledByHand filed
        ? new AnnualReportYearState(
            filed.Definition,
            filed.FiscalYearStart,
            filed.FiscalYearEnd,
            [
                .. state?.Filings ?? [],
                new AnnualReportFiling(filed.FilingNo, filed.Version, filed.On, new AnnualReportFile(filed.FileName, filed.MediaType, filed.Content, filed.Sha256)),
            ])
        : state;

    /// <summary>
    /// The filings of one fiscal year over its definitions, oldest first. The filing date is the only time a filing keeps, so
    /// it orders definitions among themselves (equal dates by code); within a definition the numbers order, also when a
    /// later filing was recorded with an earlier date.
    /// </summary>
    /// <param name="years">The year's states, one per definition filed.</param>
    public static IReadOnlyList<AnnualReportFilingSummary> Summaries(IEnumerable<AnnualReportYearState> years)
    {
        var filings = new List<(DateOnly Reached, AnnualReportFilingSummary Filing)>();
        foreach (var year in years)
        {
            var reached = DateOnly.MinValue;
            foreach (var filing in year.Filings)
            {
                reached = filing.On > reached ? filing.On : reached;
                filings.Add((reached, new AnnualReportFilingSummary(year.Definition, filing.FilingNo, filing.On, filing.File.Sha256)));
            }
        }

        return [.. filings
            .OrderBy(f => f.Reached)
            .ThenBy(f => f.Filing.Definition, StringComparer.Ordinal)
            .ThenBy(f => f.Filing.FilingNo)
            .Select(f => f.Filing)];
    }

    /// <summary>The record <c>annual-report-year/{definition}:{yyyy-MM-dd}</c> of the scope's company; null when nothing was filed.</summary>
    public static async Task<RecordSnapshot?> ReadYearAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (YearOf(scope.Company, id) is not { } stream
            || await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false) is not { State: AnnualReportYearState state } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new AnnualReportYearView(
            id,
            state.Definition,
            state.Start,
            state.End,
            [.. state.Filings.Select(f => new AnnualReportFilingView(f.FilingNo, f.On, f.Version, f.File))]));
    }

    /// <summary>The year's stream of the record id <c>{definition}:{yyyy-MM-dd}</c>, or null for any other text.</summary>
    private static StreamId? YearOf(CompanyId company, string id)
    {
        var colon = id.LastIndexOf(':');
        return colon is >= 1 and <= 20
            && id[..colon].All(ch => ch is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-')
            && DateOnly.TryParseExact(id[(colon + 1)..], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
            ? AnnualReportStreams.Year(company, id[..colon], start)
            : null;
    }
}
