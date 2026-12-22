using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

/// <summary>
/// Reads tax periods for the VAT returns page and agents (spec vat-returns-web §1, §2): the periods a company must file
/// and one period with its filings and its preview, also a period that was never filed. Asks the providers on the read
/// side over committed state; writes nothing and needs no person. The preview is computed by the filing's own code
/// (<see cref="TaxReturnHandlers"/>), so it equals what simulating <c>vat.file-return</c> or <c>vat.amend-return</c> returns.
/// </summary>
public sealed partial class TaxReturnReader
{
    /// <summary>The page size of the scans of ledger lines.</summary>
    private const int Page = 500;

    /// <summary>
    /// The page size of the scans of period states and tax-line months. One state holds a period's filed returns with their
    /// files, or a month's tax lines: megabytes for a large company. Only one page of them is in memory at a time, however
    /// many years the company has filed.
    /// </summary>
    private const int StatePage = 4;

    private readonly ModuleCatalog _catalog;
    private readonly ReadScope _scope;
    private readonly TaxReturnReadOptions _options;
    private readonly ReadSideView _view;

    /// <summary>Creates the reader with the default read options.</summary>
    /// <param name="catalog">The installed modules (for the definitions, formats, channels and settlement slots).</param>
    /// <param name="scope">The caller's tenant, company, stores and today.</param>
    public TaxReturnReader(ModuleCatalog catalog, ReadScope scope)
        : this(catalog, scope, new TaxReturnReadOptions())
    {
    }

    /// <summary>Creates the reader with the module's read options.</summary>
    /// <param name="catalog">The installed modules (for the definitions, formats, channels and settlement slots).</param>
    /// <param name="scope">The caller's tenant, company, stores and today.</param>
    /// <param name="options">The read options.</param>
    public TaxReturnReader(ModuleCatalog catalog, ReadScope scope, TaxReturnReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(options);
        _catalog = catalog;
        _scope = scope;
        _options = options;
        _view = new ReadSideView(scope.State, scope.Tenant);
    }

    /// <summary>The actor the reads run as: the providers see a system read, never a person.</summary>
    public static Actor ReadActor { get; } = new("tax-returns.read", ActorKind.System);

    private CommandContext Context => new(_scope.Tenant, _scope.Company, ReadActor);

    /// <summary>The company's tax periods, newest first, then by return code (spec VR1–VR5).</summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public Task<IReadOnlyList<TaxPeriodSummary>> PeriodsAsync(CancellationToken cancellationToken = default) => ListAsync(null, null, cancellationToken);

    /// <summary>
    /// The period list (spec VR1–VR5, vat-returns-history decisions 2 and 13): per return, from its first month with a
    /// tax line or a filing up to the current period, each period with its own version; a period before the return's
    /// first period never, one before the company's effective first period only with a counting filing of its own.
    /// <paramref name="returnCode"/> and <paramref name="firstPeriod"/> stand in for that return's effective first
    /// period (<see cref="FirstPeriodChangeAsync"/>); null for the list as it is.
    /// </summary>
    private async Task<IReadOnlyList<TaxPeriodSummary>> ListAsync(string? returnCode, DateOnly? firstPeriod, CancellationToken cancellationToken)
    {
        await _view.LoadAsync(FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false);
        var company = await ReadAsync(r => r.Get<CompanyState>(FinanceStreams.Company(r.Context.Company)), cancellationToken).ConfigureAwait(false);
        if (company is null)
        {
            return [];
        }

        var returns = await ReadAsync(
            r => TaxReturnVersions.Returns(r.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(r.Context.Company, company.Country))),
            cancellationToken).ConfigureAwait(false);
        if (returns.Count == 0)
        {
            return [];
        }

        // What the list needs of each period with a filing; the states (with the filed returns and files) are not kept.
        var facts = new Dictionary<(string ReturnCode, DateOnly Start), PeriodFacts>();
        await ScanAsync(TaxReturnStreams.PeriodCategory, row =>
        {
            if (row.State is TaxPeriodState state)
            {
                facts[(state.ReturnCode, state.Start)] = PeriodFacts.Of(state);
            }
        }, cancellationToken).ConfigureAwait(false);

        // The months with a posted tax line, from the row keys ({company}:{yyyy-MM}); the rows are not kept.
        var months = new SortedSet<DateOnly>();
        foreach (var category in TaxReturnStreams.LineCategories)
        {
            await ScanAsync(category, row =>
            {
                var key = row.Stream.Key;
                if (DateOnly.TryParseExact(key[(key.LastIndexOf(':') + 1)..] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
                {
                    months.Add(month);
                }
            }, cancellationToken).ConfigureAwait(false);
        }

        var today = _scope.Today;
        var periods = new List<TaxPeriodSummary>();
        foreach (var set in returns.Where(s => s.Versions.Any(d => d.PeriodMonths > 0)))
        {
            var code = set.Code;
            var effective = string.Equals(code, returnCode, StringComparison.Ordinal) && firstPeriod is { } proposed
                ? proposed
                : await ReadAsync(r => TaxReturnStarts.Effective(r, r.Context.Company, code), cancellationToken).ConfigureAwait(false);
            var current = TaxReturnVersions.PeriodStartOf(set, today);
            DateOnly[] marks =
            [
                .. months.Select(m => TaxReturnVersions.PeriodStartOf(set, m)),
                .. facts.Keys.Where(k => k.ReturnCode == code).Select(k => k.Start),
            ];
            var first = marks.Length > 0 ? marks.Min() : current;
            var last = marks.Length > 0 && marks.Max() > current ? marks.Max() : current;
            for (var start = first; start <= last; start = start.AddMonths(TaxReturnVersions.Step(set, start)))
            {
                var period = facts.GetValueOrDefault((code, start)) ?? PeriodFacts.None;
                if (start < set.FirstPeriod || (start < effective && !period.Counting))
                {
                    continue;
                }

                var definition = TaxReturnVersions.At(set, start);
                if (!definition.NilReturnRequired && !period.Counting)
                {
                    // Not required, so not listed, when the period declares nothing (spec VR1, VR23). Only these
                    // periods read their tax-line months.
                    var periodStart = start;
                    var declares = await ReadAsync(
                        r => TaxReturnHandlers.Declares(company.Country, company.BaseCurrencyDecimals, definition, periodStart, r),
                        cancellationToken).ConfigureAwait(false);
                    if (!declares)
                    {
                        continue;
                    }
                }

                periods.Add(Summary(definition, start, period, today));
            }
        }

        return [.. periods.OrderByDescending(p => p.Start).ThenBy(p => p.ReturnCode, StringComparer.Ordinal)];
    }

    /// <summary>
    /// The period to file next as of <paramref name="asOf"/>, for the home page's VAT figure (spec
    /// docs/specs/home-key-figures.md): of the returns the company is offered that have a settlement setup (they declare
    /// a payable), the first by return code; its oldest period that has ended by <paramref name="asOf"/> and has no
    /// counting filing, from the first period the period list shows (the first month with a tax line or a filing, never
    /// before the company's effective first period, spec vat-returns-history decision 13); when there is none, the
    /// period that contains <paramref name="asOf"/>. Each period is read with its own version.
    /// <see cref="TaxPeriodSummary.Overdue"/> and <see cref="TaxPeriodSummary.Ended"/> are read at <paramref name="asOf"/>.
    /// Null when no such return is offered. Reads the company's period states and the first row of each tax-line
    /// category, never the tax lines (except, for a return without nil returns, the months of an unfiled ended period,
    /// to see whether it declares anything).
    /// </summary>
    /// <param name="asOf">The day.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<TaxPeriodSummary?> PeriodToFileAsync(DateOnly asOf, CancellationToken cancellationToken = default)
    {
        await _view.LoadAsync(FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false);
        var company = await ReadAsync(r => r.Get<CompanyState>(FinanceStreams.Company(r.Context.Company)), cancellationToken).ConfigureAwait(false);
        if (company is null)
        {
            return null;
        }

        var returns = await ReadAsync(
            r => TaxReturnVersions.Returns(r.Provide(TaxReturnSlots.Definitions, new TaxReturnDefinitionRequest(r.Context.Company, company.Country))),
            cancellationToken).ConfigureAwait(false);
        TaxReturnVersionSet? set = null;
        foreach (var offered in returns.Where(s => s.Versions.Any(d => d.PeriodMonths > 0)).OrderBy(s => s.Code, StringComparer.Ordinal))
        {
            var code = offered.Code;
            var settlement = await ReadAsync(
                r => r.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(r.Context.Company, company.Country, code)),
                cancellationToken).ConfigureAwait(false);
            if (settlement is not null)
            {
                set = offered;
                break;
            }
        }

        if (set is null)
        {
            return null;
        }

        var facts = new Dictionary<DateOnly, PeriodFacts>();
        await ScanAsync(TaxReturnStreams.PeriodCategory, row =>
        {
            if (row.State is TaxPeriodState state && string.Equals(state.ReturnCode, set.Code, StringComparison.Ordinal))
            {
                facts[state.Start] = PeriodFacts.Of(state);
            }
        }, cancellationToken).ConfigureAwait(false);

        // The first month with a posted tax line: the first row of each line category ({company}:{yyyy-MM}, key order).
        var marks = facts.Keys.ToList();
        foreach (var category in TaxReturnStreams.LineCategories)
        {
            var first = await _scope.State.ListStatesAsync(_scope.Tenant, category, _scope.CompanyPrefix, null, 1, cancellationToken).ConfigureAwait(false);
            if (first.Count > 0)
            {
                var key = first[0].Stream.Key;
                if (DateOnly.TryParseExact(key[(key.LastIndexOf(':') + 1)..] + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
                {
                    marks.Add(TaxReturnVersions.PeriodStartOf(set, month));
                }
            }
        }

        var effective = await ReadAsync(r => TaxReturnStarts.Effective(r, r.Context.Company, set.Code), cancellationToken).ConfigureAwait(false);
        var current = TaxReturnVersions.PeriodStartOf(set, asOf);
        var from = marks.Count > 0 && marks.Min() < current ? marks.Min() : current;
        for (var start = from; start < current; start = start.AddMonths(TaxReturnVersions.Step(set, start)))
        {
            var period = facts.GetValueOrDefault(start) ?? PeriodFacts.None;
            var definition = TaxReturnVersions.At(set, start);
            if (start < set.FirstPeriod || start < effective || period.Counting || asOf <= TaxReturnCalculator.PeriodEnd(definition, start))
            {
                continue;
            }

            if (!definition.NilReturnRequired)
            {
                var periodStart = start;
                var declares = await ReadAsync(
                    r => TaxReturnHandlers.Declares(company.Country, company.BaseCurrencyDecimals, definition, periodStart, r),
                    cancellationToken).ConfigureAwait(false);
                if (!declares)
                {
                    continue;
                }
            }

            return Summary(definition, start, period, asOf);
        }

        var now = facts.GetValueOrDefault(current) ?? PeriodFacts.None;
        return current < set.FirstPeriod || (current < effective && !now.Counting) ? null : Summary(TaxReturnVersions.At(set, current), current, now, asOf);
    }

    /// <summary>One period with its filings and preview (spec VR10–VR19).</summary>
    /// <param name="returnCode">The return code.</param>
    /// <param name="periodStart">The period's first day.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="TaxReturnReadException">Unknown return, not a period start, or before the definition applies.</exception>
    public async Task<TaxPeriodDetail> PeriodAsync(string returnCode, DateOnly periodStart, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(returnCode);

        // The streams every preview reads, loaded up front so the pure read does not stop once for each of them.
        await _view.LoadAsync(FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false);
        await _view.LoadAsync(FinanceStreams.CompanyDetails(_scope.Company), cancellationToken).ConfigureAwait(false);
        if (returnCode is { Length: >= 1 and <= 20 } && returnCode.All(c => c is (>= 'A' and <= 'Z') or (>= '0' and <= '9') or '-'))
        {
            await _view.LoadAsync(TaxReturnStreams.Period(_scope.Company, returnCode, periodStart), cancellationToken).ConfigureAwait(false);
        }

        foreach (var category in TaxReturnStreams.LineCategories)
        {
            await _view.LoadAsync(StreamId.For(category, TaxReturnStreams.MonthKey(_scope.Company, periodStart)), cancellationToken).ConfigureAwait(false);
        }

        await PreloadCreditMemosAsync(returnCode, periodStart, cancellationToken).ConfigureAwait(false);
        await PreloadWarnedPartiesAsync(returnCode, periodStart, cancellationToken).ConfigureAwait(false);

        var read = await ReadAsync(r => TaxReturnPreviews.Read(returnCode, periodStart, r), cancellationToken).ConfigureAwait(false);
        var figures = read.Figures;
        var ledger = await LedgerAsync(figures, cancellationToken).ConfigureAwait(false);
        var checks = Checks(figures.Reconciliation, ledger);
        IReadOnlyList<TypedError> warnings = [.. read.AnnexWarnings, .. TaxReturnPreviews.Warnings(checks, figures.Decimals, ledgerUnread: ledger is null && checks.Count > 0)];

        // What the localizations add on the reader's today (spec vat-returns-history decision E2; #498): after
        // every warning above, in the slot's order. Only this read asks the slot; no command or simulation does.
        var today = _scope.Today;
        var added = await ReadAsync(
            r => r.Get<CompanyState>(FinanceStreams.Company(r.Context.Company)) is { } company
                ? r.Provide(TaxReturnSlots.PeriodWarnings, new TaxPeriodWarningRequest(r.Context.Company, company.Country, figures.Definition, periodStart, figures.Next, today))
                : (IReadOnlyList<TypedError>)[],
            cancellationToken).ConfigureAwait(false);
        if (added.Count > 0)
        {
            warnings = [.. warnings, .. added];
        }

        var definition = figures.Definition;
        var summary = Summary(definition, periodStart, PeriodFacts.Of(figures.State), today);
        var layout = new TaxReturnLayout(
            [.. definition.Boxes.Select(b => new TaxReturnBoxLayout(b.Code, b.Labels, b.Formula is { Count: > 0 } formula ? formula : null, b.Clamp))],
            [
                .. definition.Annexes.Select(a => new TaxReturnAnnexLayout(
                    a.Code,
                    a.Labels,
                    a.Grouping,
                    [.. (a.Grouping == TaxReturnAnnexGrouping.PerParty ? a.Columns ?? [] : []).Select(c => new TaxReturnAnnexColumnLayout(c.Code, c.Labels))])),
            ]);
        var preview = new TaxReturnPreview(figures.Return, read.File, read.Errors, figures.Next, figures.Difference, checks, warnings, read.WarningParties, read.Channels);
        return new TaxPeriodDetail(
            definition.Code,
            definition.Labels,
            periodStart,
            summary.End,
            summary.DueDate,
            summary.Status,
            summary.Overdue,
            summary.FilingPending,
            figures.Required,
            summary.Ended,
            figures.State?.Filings ?? [],
            figures.State?.LateDocuments ?? [],
            layout,
            preview);
    }

    /// <summary>
    /// Loads the streams of the period's credit memos, whose internal-correction mark an annex that leaves marked pairs
    /// out reads (spec annex-internal-pairs), so the read does not stop once for each of them. Nothing for a definition
    /// without such an annex.
    /// </summary>
    private async Task PreloadCreditMemosAsync(string returnCode, DateOnly periodStart, CancellationToken cancellationToken)
    {
        var definition = await ReadAsync(r => TaxReturnHandlers.ResolveDefinition(returnCode, periodStart, r).Definition, cancellationToken).ConfigureAwait(false);
        if (definition is null || !TaxReturnHandlers.OmitsInternalPairs(definition))
        {
            return;
        }

        var end = TaxReturnCalculator.PeriodEnd(definition, periodStart);
        for (var month = periodStart; month <= end; month = month.AddMonths(1))
        {
            foreach (var (category, stream) in new (string Category, Func<CompanyId, string, StreamId> Stream)[]
            {
                (TaxReturnStreams.SalesCreditMemoLinesCategory, SalesStreams.CreditMemo),
                (TaxReturnStreams.PurchaseCreditMemoLinesCategory, PurchaseStreams.CreditMemo),
            })
            {
                var rowStream = StreamId.For(category, TaxReturnStreams.MonthKey(_scope.Company, month));
                await _view.LoadAsync(rowStream, cancellationToken).ConfigureAwait(false);
                if (_view.Load(rowStream).State is TaxReturnLineRow row)
                {
                    foreach (var no in row.Lines.Select(l => l.DocumentNo).Distinct(StringComparer.Ordinal))
                    {
                        await _view.LoadAsync(stream(_scope.Company, no), cancellationToken).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Loads the record of each party the period's annex warnings name, whose number and name the preview shows, so the read
    /// does not stop, and compute the return again, once for each of them.
    /// </summary>
    private async Task PreloadWarnedPartiesAsync(string returnCode, DateOnly periodStart, CancellationToken cancellationToken)
    {
        foreach (var party in await ReadAsync(r => TaxReturnHandlers.WarnedParties(returnCode, periodStart, r), cancellationToken).ConfigureAwait(false))
        {
            await _view.LoadAsync(party, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>The due date of the period ending on <paramref name="end"/>, or null when the definition has none.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="end">The period's last day.</param>
    public static DateOnly? DueDate(TaxReturnDefinition definition, DateOnly end)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (definition.Due is not { } due)
        {
            return null;
        }

        var month = new DateOnly(end.Year, end.Month, 1).AddMonths(due.MonthsAfterPeriodEnd);
        return new DateOnly(month.Year, month.Month, Math.Clamp(due.Day, 1, DateTime.DaysInMonth(month.Year, month.Month)));
    }

    private static TaxPeriodSummary Summary(TaxReturnDefinition definition, DateOnly start, PeriodFacts period, DateOnly today)
    {
        var end = TaxReturnCalculator.PeriodEnd(definition, start);
        var due = DueDate(definition, end);
        return new TaxPeriodSummary(
            definition.Code,
            definition.Labels,
            start,
            end,
            due,
            period.Status,
            !period.Counting && due is { } d && today > d,
            period.Pending,
            period.LateDocuments,
            period.LastFiling,
            true,
            today > end);
    }

    /// <summary>Calls <paramref name="each"/> for every state of the company in <paramref name="category"/>, a page at a time; nothing is kept.</summary>
    private async Task ScanAsync(string category, Action<StateRow> each, CancellationToken cancellationToken)
    {
        string? after = null;
        do
        {
            after = await ScanPageAsync(category, after, each, cancellationToken).ConfigureAwait(false);
        }
        while (after is not null);
    }

    /// <summary>
    /// Calls <paramref name="each"/> for the next page of the company's states in <paramref name="category"/>. The page is let go
    /// when this returns: what the caller reads next shares the memory only with what <paramref name="each"/> kept.
    /// </summary>
    /// <returns>The key after which the next page starts, or null after the last page.</returns>
    private async Task<string?> ScanPageAsync(string category, string? after, Action<StateRow> each, CancellationToken cancellationToken)
    {
        var page = await _scope.State.ListStatesAsync(_scope.Tenant, category, _scope.CompanyPrefix, after, StatePage, cancellationToken).ConfigureAwait(false);
        foreach (var row in page)
        {
            each(row);
        }

        return page.Count < StatePage ? null : page[^1].Stream.Key;
    }

    /// <summary>
    /// The ledger side of the reconciliation by account (spec §4): the journal lines on the rules' accounts whose tax
    /// date (the posting date when the line has none) is in the period, leaving out the settlements and their reversals
    /// the tax returns module posted for any period (their document number and text, as the period states record
    /// them). Lines are read from one year before the period on: a line whose tax date is more than a year after its
    /// posting date is not counted. Null when the accounts have more than <see cref="TaxReturnReadOptions.MaxLedgerLines"/>
    /// lines to read or the journal read refuses as too large (<see cref="ReadLimitExceededException"/>); an empty map when
    /// there is no rule. The checks are then shown without their ledger side and a warning says so (review of #373, M1):
    /// the preview, and filing, never fail on it.
    /// </summary>
    private async Task<Dictionary<string, decimal>?> LedgerAsync(TaxPeriodFigures figures, CancellationToken cancellationToken)
    {
        try
        {
            return await ReadLedgerAsync(figures, cancellationToken).ConfigureAwait(false);
        }
        catch (ReadLimitExceededException)
        {
            return null;
        }
    }

    private async Task<Dictionary<string, decimal>?> ReadLedgerAsync(TaxPeriodFigures figures, CancellationToken cancellationToken)
    {
        if (figures.Reconciliation.Count == 0)
        {
            return new Dictionary<string, decimal>(StringComparer.Ordinal);
        }

        var settlements = new SettlementEntries();
        await ScanAsync(TaxReturnStreams.PeriodCategory, row => settlements.Add(row.State), cancellationToken).ConfigureAwait(false);

        var ledger = new LedgerSide([new TaxPeriodDates(figures.Return.Start, figures.Return.End)]);
        var query = new JournalLineQuery(Accounts: AccountsOf(figures.Reconciliation.Select(r => r.Rule)), From: LedgerSide.FirstPosting(figures.Return.Start));
        JournalLineCursor? after = null;
        var count = 0;
        while (true)
        {
            var page = await _scope.Explain.FindJournalLinesAsync(Context, query, JournalLineOrder.Journal, Page, after, cancellationToken).ConfigureAwait(false);
            count += page.Count;
            if (count > _options.MaxLedgerLines)
            {
                return null;
            }

            foreach (var row in page)
            {
                ledger.Add(row, settlements.Contains(row));
            }

            if (page.Count < Page)
            {
                return ledger.Periods[0];
            }

            after = JournalLineCursor.After(page[^1]);
        }
    }

    /// <summary>The accounts of the rules, each once.</summary>
    private static string[] AccountsOf(IEnumerable<TaxReconciliationRule> rules) => [.. rules.SelectMany(r => r.Accounts).Distinct(StringComparer.Ordinal)];

    /// <summary>The checks with their ledger side; without one (<paramref name="ledger"/> null) they compare declared and booked only.</summary>
    private static IReadOnlyList<TaxReconciliationCheck> Checks(IReadOnlyList<TaxReconciliationBase> reconciliation, Dictionary<string, decimal>? ledger) =>
    [
        .. reconciliation.Select(r =>
        {
            var boxes = Math.Abs(r.Declared - r.Booked) <= r.Allowance;
            if (ledger is null)
            {
                return new TaxReconciliationCheck(r.Rule.Code, r.Rule.Labels, r.Rule.Boxes, r.Rule.Accounts, r.Declared, r.Booked, 0m, r.Allowance, boxes, LedgerKnown: false);
            }

            var onLedger = Signed(r.Rule, ledger);
            return new TaxReconciliationCheck(r.Rule.Code, r.Rule.Labels, r.Rule.Boxes, r.Rule.Accounts, r.Declared, r.Booked, onLedger, r.Allowance, boxes && onLedger == r.Booked);
        }),
    ];

    /// <summary>The sum of a rule's accounts in <paramref name="amounts"/>, times its sign.</summary>
    private static decimal Signed(TaxReconciliationRule rule, Dictionary<string, decimal> amounts) =>
        rule.AccountSign * rule.Accounts.Distinct(StringComparer.Ordinal).Sum(a => amounts.GetValueOrDefault(a));

    /// <summary>Runs <paramref name="read"/> over committed state, loading each stream it asks for, until it answers.</summary>
    private async Task<T> ReadAsync<T>(Func<IReadContext, T> read, CancellationToken cancellationToken)
    {
        while (true)
        {
            try
            {
                return read(new RecordingReadContext(Context, _view, _catalog));
            }
            catch (StreamNotLoadedException missing)
            {
                await _view.LoadAsync(missing.Stream, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// The settlement entries the company's period states record, by document number and text, which their reversals share.
    /// </summary>
    private sealed class SettlementEntries
    {
        private readonly HashSet<(string DocumentNo, string Description)> _entries = [];

        /// <summary>Adds those of one period state.</summary>
        public void Add(object periodState)
        {
            if (periodState is TaxPeriodState { Settlements: { } posted } state)
            {
                foreach (var settlement in posted)
                {
                    _entries.Add((settlement.DocumentNo, TaxSettlements.Description(state.ReturnCode, state.Start)));
                }
            }
        }

        /// <summary>The line is one of a settlement added so far.</summary>
        public bool Contains(JournalLineRow row) => row is { DocumentNo: { } no, EntryDescription: { } text } && _entries.Contains((no, text));
    }

    /// <summary>
    /// The ledger side of consecutive periods, added up line by line (spec §4; docs/specs/standard-reports.md section 5): one
    /// rule for the period page and for the reconciliation over a range. Keeps sums by account, never a line.
    /// </summary>
    /// <param name="periods">The periods, oldest first.</param>
    private sealed class LedgerSide(IReadOnlyList<TaxPeriodDates> periods)
    {
        /// <summary>
        /// Per period, the lines that are not a settlement's whose tax date (the posting date when the line has none) is in
        /// the period, posted on or after <see cref="FirstPosting"/> of its start.
        /// </summary>
        public IReadOnlyList<Dictionary<string, decimal>> Periods { get; } = [.. periods.Select(_ => new Dictionary<string, decimal>(StringComparer.Ordinal))];

        /// <summary>The lines posted from the first period's start to the last one's end that are not a settlement's.</summary>
        public Dictionary<string, decimal> Movement { get; } = new(StringComparer.Ordinal);

        /// <summary>The settlements' lines posted from the first period's start to the last one's end.</summary>
        public Dictionary<string, decimal> Settlements { get; } = new(StringComparer.Ordinal);

        /// <summary>The earliest posting date a period counts: a line dated more than a year after its posting is not counted.</summary>
        public static DateOnly FirstPosting(DateOnly periodStart) => periodStart.AddYears(-1);

        /// <summary>Adds one line.</summary>
        /// <param name="row">The line.</param>
        /// <param name="settlement">It is a settlement's or its reversal's (<see cref="SettlementEntries.Contains"/>).</param>
        public void Add(JournalLineRow row, bool settlement)
        {
            if (row.PostingDate >= periods[0].Start && row.PostingDate <= periods[^1].End)
            {
                Add(settlement ? Settlements : Movement, row.Line);
            }

            if (settlement)
            {
                return;
            }

            var taxDate = row.Line.TaxDate ?? row.PostingDate;
            for (var i = 0; i < periods.Count; i++)
            {
                if (taxDate >= periods[i].Start && taxDate <= periods[i].End && row.PostingDate >= FirstPosting(periods[i].Start))
                {
                    Add(Periods[i], row.Line);
                }
            }
        }

        private static void Add(Dictionary<string, decimal> amounts, JournalLine line) =>
            amounts[line.Account] = amounts.GetValueOrDefault(line.Account) + line.Amount.Amount;
    }

    /// <summary>What the period list shows of a period's state.</summary>
    private sealed record PeriodFacts(TaxPeriodStatus Status, bool Counting, bool Pending, int LateDocuments, TaxPeriodFilingSummary? LastFiling)
    {
        public static PeriodFacts None { get; } = new(TaxPeriodStatus.Open, false, false, 0, null);

        public static PeriodFacts Of(TaxPeriodState? state)
        {
            if (state is null)
            {
                return None;
            }

            var last = state.Filings.Count > 0 ? state.Filings[^1] : null;
            return new PeriodFacts(
                state.Status,
                TaxReturnFolds.Counting(state) is not null,
                state.Filings.Any(f => f.Status == TaxFilingStatus.Pending),
                state.LateDocuments.Count,
                last is null ? null : new TaxPeriodFilingSummary(last.FilingNo, last.Kind, last.Channel, last.Status, last.Reference));
        }
    }

    /// <summary>
    /// The committed state the reader's pure reads see: streams loaded so far (kept for the reader's life, so every
    /// read of one request sees the same state, unless the reader releases them); any other stream stops the read, is
    /// loaded and the read runs again.
    /// </summary>
    private sealed class ReadSideView(IStateStore store, TenantId tenant) : IStateView
    {
        /// <summary>The most streams one reader loads before it is treated as a runaway read.</summary>
        private const int MaxStreams = 50_000;

        private readonly Dictionary<StreamId, StreamSnapshot> _loaded = [];

        public async Task LoadAsync(StreamId stream, CancellationToken cancellationToken)
        {
            if (_loaded.ContainsKey(stream))
            {
                return;
            }

            if (_loaded.Count >= MaxStreams)
            {
                throw new InvalidOperationException(string.Create(CultureInfo.InvariantCulture, $"A tax period read loaded more than {MaxStreams} streams."));
            }

            var row = await store.GetStateAsync(tenant, stream, cancellationToken).ConfigureAwait(false);
            _loaded[stream] = row is null ? StreamSnapshot.Empty : new StreamSnapshot(row.State, row.Version);
        }

        /// <summary>Keeps the state a scan read, so no read loads it again.</summary>
        public void Put(StreamId stream, StreamSnapshot state) => _loaded[stream] = state;

        /// <summary>Forgets the streams of <paramref name="categories"/>; a read that needs one again loads it again.</summary>
        public void Release(HashSet<string> categories)
        {
            foreach (var stream in _loaded.Keys.Where(s => categories.Contains(s.Category)).ToArray())
            {
                _loaded.Remove(stream);
            }
        }

        public StreamSnapshot Load(StreamId stream) =>
            _loaded.TryGetValue(stream, out var snapshot) ? snapshot : throw new StreamNotLoadedException(stream);

        public StreamSnapshot LoadVersion(StreamId record, long version) =>
            throw new NotSupportedException("A tax period read reads current state only, not earlier record versions.");
    }
}
