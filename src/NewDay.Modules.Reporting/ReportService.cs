using System.Globalization;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Reporting;

/// <summary>
/// Runs reports for one company: saved and standard definitions, previews of unsaved definitions, cell explanations,
/// the G/L detail and aged receivables and payables. Reads only (committed state, read models and the kernel's journal
/// reads through <see cref="ReadScope"/>); never writes. Every method refuses a bad request with a
/// <see cref="ReportException"/> carrying typed errors. Deterministic: the same request on the same committed data
/// gives the same result. Each run reads at one instant (spec R45): the request's <c>knownAt</c>, or the clock when the
/// run starts, and every journal read of the run is one batch (one snapshot on PostgreSQL).
/// </summary>
public sealed partial class ReportService
{
    /// <summary>The most accounts, fiscal years or open items a report holds in memory.</summary>
    private const int MaxRows = 200_000;

    /// <summary>The party kind of customers on open items: their items are receivables, every other kind's payables.</summary>
    private const string CustomerPartyKind = "customer";

    /// <summary>The longest bucket bound, in days (spec R79).</summary>
    private const int MaxBucketDays = 36_500;

    /// <summary>How long before now an explicit "known at" must be (spec R48): a command is stamped before it commits.</summary>
    private static readonly TimeSpan KnownAtMargin = TimeSpan.FromSeconds(5);

    /// <summary>The first date a request may name (spec R28, R79).</summary>
    private static readonly DateOnly FirstDate = new(1900, 1, 1);

    private static readonly int[] DefaultBuckets = [30, 60, 90];

    private readonly ReadScope _scope;
    private readonly TimeProvider _time;
    private readonly ModuleCatalog? _modules;

    /// <summary>Creates the service over a company's read scope.</summary>
    /// <param name="scope">The caller's tenant, company and the kernel's read stores.</param>
    /// <param name="time">The clock that fixes a run's read instant; the system clock when null.</param>
    /// <param name="modules">The installed modules, for the catalogue's entries that need one (standard-reports decision 16); none of those when null.</param>
    public ReportService(ReadScope scope, TimeProvider? time = null, ModuleCatalog? modules = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        _scope = scope;
        _time = time ?? TimeProvider.System;
        _modules = modules;
    }

    private CommandContext ReadContext => new(_scope.Tenant, _scope.Company, new Actor("read", ActorKind.System));

    /// <summary>Runs the company's saved report with this code (its current version), or the standard report.</summary>
    /// <param name="code">The report's code.</param>
    /// <param name="parameters">The period, as-known-at instant and dimension filters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ReportException"><c>report.not-found</c>, <c>report.period-invalid</c>, <c>report.no-fiscal-year</c>, <c>report.known-at-too-recent</c>, <c>report.dimension-*</c>.</exception>
    public async Task<ReportResult> RunAsync(string code, ReportParameters parameters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parameters);
        var instant = CheckParameters(parameters);
        if (code is not null && StandardDefinitions.Of(code) is { } standard)
        {
            return await ExecuteAsync(standard, 0, standard: true, parameters, instant, cancellationToken).ConfigureAwait(false);
        }

        var row = string.IsNullOrEmpty(code) ? null : await StateAsync(() => ReportingStreams.Definition(_scope.Company, code), cancellationToken).ConfigureAwait(false);
        if (row?.State is not ReportDefinitionState saved)
        {
            throw new ReportException([new TypedError(ReportingErrors.NotFound, $"There is no report with the code {code}.", "code", "report-exists", args: ErrorArgs.Of(("code", code)))]);
        }

        return await ExecuteAsync(saved, row.Version, standard: false, parameters, instant, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Runs a definition without saving it (simulating a definition): the output on current data, the unmapped accounts
    /// and the balance check. A definition <c>reporting.define-report</c> would refuse for coverage still runs and lists
    /// the accounts in <see cref="ReportResult.Checks"/>; a malformed one is refused with the same errors.
    /// </summary>
    /// <param name="definition">The definition; its command id is ignored.</param>
    /// <param name="parameters">The period, as-known-at instant and dimension filters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ReportException">The <c>report-definition.*</c> errors of the definition, or a run error.</exception>
    public async Task<ReportResult> PreviewAsync(DefineReport definition, ReportParameters parameters, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(parameters);
        var instant = CheckParameters(parameters);
        var state = new ReportDefinitionState(definition.Code, definition.Name, definition.Rows, definition.Columns, definition.Coverage, definition.BalanceCheck, definition.Translations);
        return await ExecuteAsync(state, 0, standard: false, parameters, instant, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Explains an amount cell: its total per account, then its journal lines, at the cell's read instant (which a run
    /// fixed, so it is not refused as too recent).
    /// </summary>
    /// <param name="query">The cell's query, from <see cref="ReportCell.Query"/>.</param>
    /// <param name="maxLines">The most lines to list, 1 to 1000; the amount always covers every line.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The query is a formula cell's (it explains through its operands).</exception>
    public async Task<CellExplanation> ExplainCellAsync(CellQuery query, int maxLines = 200, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.Measure == CellMeasure.Formula)
        {
            throw new ArgumentException("A formula cell is explained by its operands, which are cells of the same result.", nameof(query));
        }

        ArgumentOutOfRangeException.ThrowIfLessThan(maxLines, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(maxLines, ExplainRequest.MaxEntriesLimit);
        var errors = new List<TypedError>();
        if (query.From is { } from && from < FirstDate)
        {
            errors.Add(PeriodInvalid("from"));
        }

        if (query.To < FirstDate)
        {
            errors.Add(PeriodInvalid("to"));
        }

        var filters = query.Dimensions ?? [];
        errors.AddRange(NullFilters(filters));
        Throw(errors);
        var dimensions = await DimensionsAsync(filters, cancellationToken).ConfigureAwait(false);
        Throw(filters.Select((f, i) => DefinitionCompiler.DimensionError(f, $"dimensions[{i}]", dimensions)).OfType<TypedError>());

        var side = query.Measure switch
        {
            CellMeasure.Debit => JournalSide.Debit,
            CellMeasure.Credit => JournalSide.Credit,
            _ => (JournalSide?)null,
        };
        var instant = (query.KnownAt ?? _time.GetUtcNow()).ToUniversalTime();
        var journal = new JournalLineQuery(query.Accounts ?? [], query.From, query.To, instant, Slots(filters, dimensions), side, query.ClosingEntries);
        var read = await _scope.Explain.ReadJournalBatchAsync(
            ReadContext, new JournalReadBatch([journal], new JournalLinePage(journal, JournalLineOrder.Journal, maxLines + 1)), cancellationToken).ConfigureAwait(false);
        var names = (await ChartAsync(cancellationToken).ConfigureAwait(false)).ToDictionary(a => a.No, a => a.Name, StringComparer.Ordinal);

        var accounts = read.Totals[0]
            .OrderBy(t => t.Account, StringComparer.Ordinal)
            .Select(t => new CellAccountTotal(t.Account, names.GetValueOrDefault(t.Account), Measure(t, query.Measure)))
            .ToList();
        var amount = accounts.Sum(a => a.Amount);
        return new CellExplanation(
            query,
            query.FlipSign ? -amount : amount,
            accounts,
            [.. read.Lines.Take(maxLines).Select(l => new CellLine(l.Sequence, l.Index, l.PostingDate, l.DocumentNo, l.Line.Description ?? l.EntryDescription, l.Line.Account, l.Line.Amount.Amount, l.Line.Party, l.Closing))],
            read.Lines.Count > maxLines);
    }

    /// <summary>One page of the G/L detail. Later pages read at the first page's instant (the cursor carries it).</summary>
    /// <param name="request">The period, accounts, filters and page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ReportException"><c>report.period-invalid</c>, <c>report.page-invalid</c>, <c>report.known-at-too-recent</c>, <c>report-definition.selector-invalid</c>, <c>report.dimension-*</c>.</exception>
    public async Task<GlDetailPage> GlDetailAsync(GlDetailRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<TypedError>();
        if (request.From < FirstDate)
        {
            errors.Add(PeriodInvalid("from"));
        }

        if (request.To < FirstDate)
        {
            errors.Add(PeriodInvalid("to"));
        }

        if (errors.Count == 0 && request.From > request.To)
        {
            errors.Add(PeriodInvalid("from"));
        }

        if (request.Limit is < 1 or > 5000)
        {
            errors.Add(new TypedError(ReportingErrors.PageInvalid, "The page size must be 1–5000.", "limit", "page-size"));
        }

        GlCursor? cursor = null;
        if (request.After is not null && (cursor = GlCursor.Parse(request.After)) is null)
        {
            errors.Add(new TypedError(ReportingErrors.PageInvalid, "The cursor is not one this report gave.", "after", "page-cursor"));
        }

        if (TooRecent(request.KnownAt) is { } recent)
        {
            errors.Add(recent);
        }

        AccountSelector? selector = null;
        if (request.Accounts is not null && (selector = AccountSelector.Parse(request.Accounts)) is null)
        {
            errors.Add(new TypedError(ReportingErrors.SelectorInvalid, $"The account selector {request.Accounts} is not valid.", "accounts", "account-selector", args: ErrorArgs.Of(("selector", request.Accounts))));
        }

        var filters = request.Dimensions ?? [];
        errors.AddRange(NullFilters(filters));
        Throw(errors);
        var dimensions = await DimensionsAsync(filters, cancellationToken).ConfigureAwait(false);
        Throw(filters.Select((f, i) => DefinitionCompiler.DimensionError(f, $"dimensions[{i}]", dimensions)).OfType<TypedError>());

        var instant = cursor?.Instant ?? (request.KnownAt ?? _time.GetUtcNow()).ToUniversalTime();
        var chart = await ChartAsync(cancellationToken).ConfigureAwait(false);
        var picked = chart.Where(a => selector is null || selector.Picks(new ChartAccount(a.No, a.Category))).ToList();
        var numbers = picked.Select(a => a.No).ToArray();
        var slots = Slots(filters, dimensions);
        var read = await _scope.Explain.ReadJournalBatchAsync(
            ReadContext,
            new JournalReadBatch(
                [new JournalLineQuery(numbers, null, request.From.AddDays(-1), instant, slots), new JournalLineQuery(numbers, request.From, request.To, instant, slots)],
                new JournalLinePage(new JournalLineQuery(numbers, request.From, request.To, instant, slots), JournalLineOrder.AccountDate, request.Limit + 1, cursor?.Line),
                Position: true,
                PositionAt: instant),
            cancellationToken).ConfigureAwait(false);
        var opening = read.Totals[0].ToDictionary(t => t.Account, StringComparer.Ordinal);
        var period = read.Totals[1].ToDictionary(t => t.Account, StringComparer.Ordinal);
        var more = read.Lines.Count > request.Limit;
        var lines = read.Lines.Take(request.Limit).ToList();
        var lastAccount = more ? lines[^1].Line.Account : null;
        var byAccount = lines.GroupBy(l => l.Line.Account, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);

        var accounts = new List<GlDetailAccount>();
        var last = 0m;
        foreach (var account in picked)
        {
            if (cursor is not null && string.CompareOrdinal(account.No, cursor.Line.Account) < 0)
            {
                continue;
            }

            if (lastAccount is not null && string.CompareOrdinal(account.No, lastAccount) > 0)
            {
                break;
            }

            var open = opening.GetValueOrDefault(account.No)?.Net ?? 0m;
            var change = period.GetValueOrDefault(account.No);
            var closing = open + (change?.Net ?? 0m);
            if (byAccount.TryGetValue(account.No, out var own))
            {
                var balance = cursor is not null && string.Equals(account.No, cursor.Line.Account, StringComparison.Ordinal) ? cursor.Balance : open;
                var detail = new List<GlDetailLine>();
                foreach (var line in own)
                {
                    balance += line.Line.Amount.Amount;
                    detail.Add(new GlDetailLine(line.Sequence, line.Index, line.PostingDate, line.DocumentNo, line.Line.Description ?? line.EntryDescription, line.Line.Amount.Amount, balance, line.Line.Party, line.Closing));
                }

                last = balance;
                accounts.Add(new GlDetailAccount(account.No, account.Name, open, change?.Debit ?? 0m, change?.Credit ?? 0m, closing, detail));
            }
            else if (change is null && (open != 0m || closing != 0m)
                && (cursor is null || string.CompareOrdinal(account.No, cursor.Line.Account) > 0))
            {
                accounts.Add(new GlDetailAccount(account.No, account.Name, open, 0m, 0m, closing, []));
            }
        }

        var next = more ? new GlCursor(JournalLineCursor.After(lines[^1]), last, instant).Text() : null;
        return new GlDetailPage(request.From, request.To, accounts, next, read.Position);
    }

    /// <summary>An aged receivables or payables report.</summary>
    /// <param name="request">The kind, as-of date and buckets.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ReportException"><c>report.buckets-invalid</c>, <c>report.period-invalid</c>.</exception>
    public async Task<AgedReport> AgedAsync(AgedRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var errors = new List<TypedError>();
        if (request.AsOf < FirstDate)
        {
            errors.Add(PeriodInvalid("asOf"));
        }

        var bounds = request.Buckets ?? DefaultBuckets;
        if (bounds.Count is < 1 or > 10 || bounds[0] < 1 || bounds[^1] > MaxBucketDays || bounds.Zip(bounds.Skip(1)).Any(p => p.Second <= p.First))
        {
            errors.Add(new TypedError(ReportingErrors.BucketsInvalid, $"The bucket bounds must be 1 to 10 ascending numbers of days from 1 to {MaxBucketDays}.", "buckets", "aged-buckets"));
        }

        Throw(errors);
        var buckets = Buckets(bounds);
        var asOf = request.AsOf;
        var sign = request.Kind == AgedKind.Receivables ? 1m : -1m;
        var company = await CompanyAsync(cancellationToken).ConfigureAwait(false);
        var items = (await _scope.AllStatesWithinCapAsync(PaymentStreams.OpenItemCategory, _scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<OpenItemState>()
            .Where(i => (request.Kind == AgedKind.Receivables) == string.Equals(i.Item.Party.Kind, CustomerPartyKind, StringComparison.Ordinal))
            .Where(i => i.Item.PostingDate <= asOf)
            .ToList();

        var listed = new List<(OpenItemState State, AgedItem Item)>();
        foreach (var item in items.Where(i => i.ReversedOn is not { } reversed || reversed > asOf))
        {
            var holding = item.Settlements.Where(s => s.PostingDate <= asOf && (s.UnappliedOn is not { } unapplied || unapplied > asOf)).ToList();
            var remaining = item.Item.Amount - holding.Sum(s => s.Amount);
            var remainingAccounting = item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting);
            if (remaining == 0m && remainingAccounting == 0m)
            {
                continue;
            }

            var days = Math.Max(0, asOf.DayNumber - item.Item.DueDate.DayNumber);
            listed.Add((item, new AgedItem(
                item.Item.DocumentNo,
                item.Item.Kind,
                item.Item.Account,
                item.Item.PostingDate,
                item.Item.DueDate,
                days,
                BucketOf(days, bounds),
                item.Item.Currency,
                sign * remaining,
                sign * remainingAccounting)));
        }

        var parties = listed
            .GroupBy(l => l.State.Item.Party)
            .Select(g =>
            {
                var newest = g.OrderByDescending(l => l.State.Item.PostingDate).ThenByDescending(l => l.State.Item.DocumentNo, StringComparer.Ordinal).First();
                var amounts = new decimal[buckets.Count];
                foreach (var (_, item) in g)
                {
                    amounts[item.Bucket] += item.RemainingAccounting;
                }

                return new AgedParty(
                    g.Key,
                    newest.State.Item.PartyName,
                    amounts,
                    amounts.Sum(),
                    [.. g.Select(l => l.Item).OrderBy(i => i.DueDate).ThenBy(i => i.DocumentNo, StringComparer.Ordinal)]);
            })
            .OrderBy(p => p.Name, StringComparer.Ordinal)
            .ThenBy(p => p.Party.Kind, StringComparer.Ordinal)
            .ThenBy(p => p.Party.Id, StringComparer.Ordinal)
            .ToList();
        var totals = Enumerable.Range(0, buckets.Count).Select(b => parties.Sum(p => p.Amounts[b])).ToArray();

        var controlAccounts = items.Select(i => i.Item.Account).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var ledger = controlAccounts.Length == 0
            ? new Dictionary<string, decimal>()
            : await _scope.AccountBalancesAsync(controlAccounts, asOf, cancellationToken).ConfigureAwait(false);
        var checks = controlAccounts.Select(a =>
        {
            var balance = sign * ledger.GetValueOrDefault(a);
            var aged = listed.Where(l => string.Equals(l.Item.Account, a, StringComparison.Ordinal)).Sum(l => l.Item.RemainingAccounting);
            return new ControlAccountCheck(a, balance, aged, balance - aged);
        }).ToArray();

        return new AgedReport(request.Kind, asOf, company?.BaseCurrency ?? "", buckets, parties, totals, totals.Sum(), checks);
    }

    // ---- Running a definition -------------------------------------------------------------------------------

    /// <summary>The request checks that come before reading anything; the run's read instant.</summary>
    private DateTimeOffset CheckParameters(ReportParameters parameters)
    {
        var errors = new List<TypedError>();
        if (parameters.From is { } from && from < FirstDate)
        {
            errors.Add(PeriodInvalid("from"));
        }

        if (parameters.To < FirstDate)
        {
            errors.Add(PeriodInvalid("to"));
        }

        if (errors.Count == 0 && parameters.From is { } start && start > parameters.To)
        {
            errors.Add(PeriodInvalid("from"));
        }

        if (TooRecent(parameters.KnownAt) is { } recent)
        {
            errors.Add(recent);
        }

        errors.AddRange(NullFilters(parameters.Dimensions ?? []));
        Throw(errors);
        return (parameters.KnownAt ?? _time.GetUtcNow()).ToUniversalTime();
    }

    private async Task<ReportResult> ExecuteAsync(ReportDefinitionState state, long version, bool standard, ReportParameters parameters, DateTimeOffset knownAt, CancellationToken cancellationToken)
    {
        var runFilters = parameters.Dimensions ?? [];
        var definitionFilters = (state.Rows ?? []).Take(DefinitionCompiler.MaxRows + 1).Select(r => r?.Dimension)
            .Concat((state.Columns ?? []).Take(DefinitionCompiler.MaxColumns + 1).Select(c => c?.Dimension))
            .OfType<DimensionFilter>();
        var dimensions = await DimensionsAsync(runFilters.Concat(definitionFilters), cancellationToken).ConfigureAwait(false);

        var (compiled, definitionErrors) = DefinitionCompiler.Compile(state, dimensions, standard);
        Throw(definitionErrors);
        Throw(runFilters.Select((f, i) => DefinitionCompiler.DimensionError(f, $"dimensions[{i}]", dimensions)).OfType<TypedError>());

        var definition = compiled!;
        var to = parameters.To;
        DateOnly? yearStart = null;
        if (parameters.From is null || definition.Columns.Any(c => !c.IsFormula && c.Definition.Period == ReportPeriod.YearToDate))
        {
            var years = await _scope.AllStatesWithinCapAsync(FinanceStreams.FiscalYearCategory, _scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false);
            yearStart = years.Select(r => r.State).OfType<FiscalYearState>().FirstOrDefault(y => y.Start <= to && to <= y.End)?.Start
                ?? throw new ReportException([new TypedError(ReportingErrors.NoFiscalYear, $"No fiscal year contains {ErrorArgs.Date(to)}.", "to", "fiscal-year-exists", args: ErrorArgs.Of(("date", ErrorArgs.Date(to))))]);
        }

        var from = parameters.From ?? yearStart!.Value;
        var company = await CompanyAsync(cancellationToken).ConfigureAwait(false);
        var decimals = company?.BaseCurrencyDecimals ?? 2;
        var chart = await ChartAsync(cancellationToken).ConfigureAwait(false);
        var chartAccounts = chart.Select(a => new ChartAccount(a.No, a.Category)).ToList();
        var names = chart.ToDictionary(a => a.No, a => a.Name, StringComparer.Ordinal);
        var columns = definition.Columns.Select(c => Resolve(c, from, to, yearStart)).ToList();
        var amountColumns = columns.Where(c => !c.Column.IsFormula).ToList();

        // Every journal read of the run in one batch (one snapshot on PostgreSQL): the totals of each distinct
        // (period, dimension filters) an amount cell needs, and the journal position, all at the read instant.
        var accountRows = definition.Rows.Where(r => r.Selector is not null).ToList();
        var totalsIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var queries = new List<JournalLineQuery>();
        string Key(ResolvedColumn column, IReadOnlyList<DimensionFilter> filters) => string.Join(
            '|',
            column.From?.ToString("O", CultureInfo.InvariantCulture),
            column.To.ToString("O", CultureInfo.InvariantCulture),
            column.ClosingEntries.ToString(),
            string.Join(',', filters.Select(f => f.Dimension + "=" + f.Value)));
        foreach (var row in accountRows)
        {
            foreach (var column in amountColumns)
            {
                var filters = Combine(Combine(runFilters, row.Definition.Dimension), column.Column.Definition.Dimension);
                if (totalsIndex.TryAdd(Key(column, filters), queries.Count))
                {
                    queries.Add(new JournalLineQuery(null, column.From, column.To, knownAt, Slots(filters, dimensions), ClosingEntries: column.ClosingEntries));
                }
            }
        }

        var read = await _scope.Explain.ReadJournalBatchAsync(ReadContext, new JournalReadBatch(queries, Position: true, PositionAt: knownAt), cancellationToken).ConfigureAwait(false);
        var totalsOf = read.Totals.Select(t => t.ToDictionary(x => x.Account, StringComparer.Ordinal)).ToList();

        var values = new Dictionary<(string Row, string Column), decimal?>();
        var cellQueries = new Dictionary<(string Row, string Column), CellQuery>();
        var cellRows = new List<(string Code, IReadOnlyList<DimensionFilter> Filters)>();
        var picks = new Dictionary<string, IReadOnlyList<ChartAccount>>(StringComparer.Ordinal);

        // Amount cells of account rows (and of their expanded account rows).
        foreach (var row in accountRows)
        {
            var picked = row.Selector!.Pick(chartAccounts);
            picks[row.Code] = picked;
            var rowFilters = Combine(runFilters, row.Definition.Dimension);
            var flip = row.Definition.FlipSign ? -1m : 1m;
            if (row.Definition.ExpandByAccount)
            {
                cellRows.AddRange(picked.Select(a => (Expanded(row.Code, a.No), rowFilters)));
            }

            cellRows.Add((row.Code, rowFilters));
            foreach (var column in amountColumns)
            {
                var filters = Combine(rowFilters, column.Column.Definition.Dimension);
                var totals = totalsOf[totalsIndex[Key(column, filters)]];
                var sum = 0m;
                foreach (var account in picked)
                {
                    var amount = totals.TryGetValue(account.No, out var t) ? Measure(t, column.Measure) : 0m;
                    sum += amount;
                    if (row.Definition.ExpandByAccount)
                    {
                        var code = Expanded(row.Code, account.No);
                        values[(code, column.Column.Code)] = flip * amount;
                        cellQueries[(code, column.Column.Code)] = new CellQuery(
                            new CellRef(code, column.Column.Code), column.Measure, [account.No], column.From, column.To, knownAt, filters, row.Definition.FlipSign, [], column.ClosingEntries);
                    }
                }

                values[(row.Code, column.Column.Code)] = flip * sum;
                cellQueries[(row.Code, column.Column.Code)] = new CellQuery(
                    new CellRef(row.Code, column.Column.Code), column.Measure, [.. picked.Select(a => a.No)], column.From, column.To, knownAt, filters, row.Definition.FlipSign, [], column.ClosingEntries);
            }
        }

        // Formula rows in the amount columns, each after the rows it reads; formulas use the amounts as shown.
        foreach (var row in definition.RowFormulaOrder)
        {
            var rowFilters = Combine(runFilters, row.Definition.Dimension);
            cellRows.Add((row.Code, rowFilters));
            foreach (var column in amountColumns)
            {
                var code = column.Column.Code;
                values[(row.Code, code)] = DefinitionCompiler.Round(row.Formula!.Evaluate(r => values.GetValueOrDefault((r, code))), decimals);
                cellQueries[(row.Code, code)] = new CellQuery(
                    new CellRef(row.Code, code), CellMeasure.Formula, [], column.From, column.To, knownAt, Combine(rowFilters, column.Column.Definition.Dimension), false,
                    [.. row.Formula.References().Select(r => new CellRef(r, code))],
                    column.ClosingEntries);
            }
        }

        // Formula columns on every row with cells: where a formula column meets a formula row, the column's formula wins.
        foreach (var column in definition.ColumnFormulaOrder)
        {
            foreach (var (rowCode, rowFilters) in cellRows)
            {
                values[(rowCode, column.Code)] = DefinitionCompiler.Round(column.Formula!.Evaluate(c => values.GetValueOrDefault((rowCode, c))), decimals);
                cellQueries[(rowCode, column.Code)] = new CellQuery(
                    new CellRef(rowCode, column.Code), CellMeasure.Formula, [], null, to, knownAt, Combine(rowFilters, column.Definition.Dimension), false,
                    [.. column.Formula.References().Select(c => new CellRef(rowCode, c))],
                    Mode(column.Definition.ClosingEntries));
            }
        }

        IReadOnlyList<ReportCell> Cells(string rowCode) =>
            [.. columns.Select(c => new ReportCell(c.Column.Code, values.GetValueOrDefault((rowCode, c.Column.Code)), cellQueries[(rowCode, c.Column.Code)]))];

        var rows = new List<ReportResultRow>();
        foreach (var row in definition.Rows)
        {
            var type = row.Definition.Type;
            if (type == ReportRowType.Heading)
            {
                rows.Add(new ReportResultRow(row.Code, row.Definition.Label, type, null, null, []) { Translations = Texts(row.Definition.Translations) });
                continue;
            }

            if (row.Selector is not null && row.Definition.ExpandByAccount)
            {
                foreach (var account in picks[row.Code])
                {
                    var code = Expanded(row.Code, account.No);
                    var cells = Cells(code);
                    if (cells.Any(c => c.Amount is { } amount && amount != 0m))
                    {
                        rows.Add(new ReportResultRow(code, names.GetValueOrDefault(account.No) ?? account.No, ReportRowType.Accounts, account.No, row.Code, cells));
                    }
                }
            }

            var own = Cells(row.Code);
            if (!row.Definition.HideZero || own.Any(c => c.Amount is { } amount && amount != 0m))
            {
                rows.Add(new ReportResultRow(row.Code, row.Definition.Label, type, null, null, own) { Translations = Texts(row.Definition.Translations) });
            }
        }

        var (unmapped, twice) = DefinitionCompiler.Coverage(definition, chartAccounts);
        IReadOnlyList<string> unbalanced = definition.BalanceCheck is not { } check
            ? []
            : [.. columns
                .Where(c => DefinitionCompiler.Round(check.Evaluate(r => values.GetValueOrDefault((r, c.Column.Code))), decimals) is not 0m)
                .Select(c => c.Column.Code)];
        return new ReportResult(
            state.Code,
            state.Name,
            version,
            from,
            to,
            knownAt,
            [.. runFilters],
            company?.BaseCurrency ?? "",
            [.. columns.Select(c => new ReportResultColumn(c.Column.Code, c.Column.Definition.Label, c.Column.Definition.Type, c.Column.IsFormula ? null : c.From, c.Column.IsFormula ? null : c.To)
            {
                Translations = Texts(c.Column.Definition.Translations),
            })],
            rows,
            read.Position,
            new ReportChecks(unmapped, [.. twice.Select(t => t.Account).Distinct(StringComparer.Ordinal)], unbalanced))
        {
            Translations = Texts(state.Translations),
        };
    }

    /// <summary>A column with the posting dates its amounts include and what they total.</summary>
    private sealed record ResolvedColumn(CompiledColumn Column, DateOnly? From, DateOnly To, CellMeasure Measure)
    {
        /// <summary>Which entries the column's amounts count by their closing mark.</summary>
        public ClosingEntries ClosingEntries => Mode(Column.Definition.ClosingEntries);
    }

    /// <summary>The kernel's mode of a column's closing-entries choice (docs/specs/year-end-close.md decision 7).</summary>
    private static ClosingEntries Mode(ClosingEntriesColumn column) =>
        column == ClosingEntriesColumn.Exclude ? ClosingEntries.Exclude : ClosingEntries.Include;

    private static ResolvedColumn Resolve(CompiledColumn column, DateOnly from, DateOnly to, DateOnly? yearStart)
    {
        if (column.IsFormula)
        {
            return new ResolvedColumn(column, null, to, CellMeasure.Formula);
        }

        var (start, end) = column.Definition.Period switch
        {
            ReportPeriod.PriorYear => (from.AddYears(-1), to.AddYears(-1)),
            ReportPeriod.YearToDate => (yearStart!.Value, to),
            _ => (from, to),
        };
        return column.Definition.Type switch
        {
            ReportColumnType.Balance => new ResolvedColumn(column, null, end, CellMeasure.Net),
            ReportColumnType.OpeningBalance => new ResolvedColumn(column, null, start.AddDays(-1), CellMeasure.Net),
            ReportColumnType.Debit => new ResolvedColumn(column, start, end, CellMeasure.Debit),
            ReportColumnType.Credit => new ResolvedColumn(column, start, end, CellMeasure.Credit),
            _ => new ResolvedColumn(column, start, end, CellMeasure.Net),
        };
    }

    private static string Expanded(string row, string account) => row + ":" + account;

    private static decimal Measure(JournalAccountTotals totals, CellMeasure measure) => measure switch
    {
        CellMeasure.Debit => totals.Debit,
        CellMeasure.Credit => totals.Credit,
        _ => totals.Net,
    };

    /// <summary>The run's, row's and column's filters together, each once.</summary>
    private static IReadOnlyList<DimensionFilter> Combine(IReadOnlyList<DimensionFilter> filters, DimensionFilter? more) =>
        more is null || filters.Contains(more) ? filters : [.. filters, more];

    // ---- Reads ----------------------------------------------------------------------------------------------

    private async Task<CompanyState?> CompanyAsync(CancellationToken cancellationToken) =>
        (await _scope.State.GetStateAsync(_scope.Tenant, FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false))?.State as CompanyState;

    /// <summary>The company's chart of accounts in ordinal order.</summary>
    private async Task<IReadOnlyList<AccountState>> ChartAsync(CancellationToken cancellationToken) =>
        [.. (await _scope.AllStatesWithinCapAsync(FinanceStreams.AccountCategory, _scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<AccountState>()
            .OrderBy(a => a.No, StringComparer.Ordinal)];

    /// <summary>The state of a stream whose key comes from the request; null when there is none or the key is not a valid key.</summary>
    private async Task<StateRow?> StateAsync(Func<StreamId> stream, CancellationToken cancellationToken)
    {
        StreamId id;
        try
        {
            id = stream();
        }
        catch (ArgumentException)
        {
            return null;
        }

        return await _scope.State.GetStateAsync(_scope.Tenant, id, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The company's dimensions that <paramref name="filters"/> name, read once.</summary>
    private async Task<IDimensionLookup> DimensionsAsync(IEnumerable<DimensionFilter> filters, CancellationToken cancellationToken)
    {
        var company = _scope.Company;
        var globals = (await StateAsync(() => FinanceStreams.GlobalDimensions(company), cancellationToken).ConfigureAwait(false))?.State as GlobalDimensionsState;
        var dimensions = new HashSet<string>(StringComparer.Ordinal);
        var values = new HashSet<(string, string)>();
        foreach (var filter in filters.Where(f => f is not null).Distinct())
        {
            if (string.IsNullOrEmpty(filter.Dimension))
            {
                continue;
            }

            if (!dimensions.Contains(filter.Dimension)
                && (await StateAsync(() => FinanceStreams.Dimension(company, filter.Dimension), cancellationToken).ConfigureAwait(false))?.State is DimensionState)
            {
                dimensions.Add(filter.Dimension);
            }

            if (!string.IsNullOrEmpty(filter.Value)
                && (await StateAsync(() => FinanceStreams.DimensionValue(company, filter.Dimension, filter.Value), cancellationToken).ConfigureAwait(false))?.State is DimensionValueState)
            {
                values.Add((filter.Dimension, filter.Value));
            }
        }

        return new KnownDimensions(globals, dimensions, values);
    }

    private static IReadOnlyList<GlobalDimensionValue> Slots(IEnumerable<DimensionFilter> filters, IDimensionLookup dimensions) =>
        [.. filters.Select(f => new GlobalDimensionValue(dimensions.GlobalSlot(f.Dimension) ?? throw new InvalidOperationException($"Dimension {f.Dimension} is not global."), f.Value))];

    private sealed class KnownDimensions(GlobalDimensionsState? globals, HashSet<string> dimensions, HashSet<(string, string)> values) : IDimensionLookup
    {
        public bool Exists(string dimension) => dimensions.Contains(dimension);

        public int? GlobalSlot(string dimension) => ReportingHandlers.Slot(globals, dimension);

        public bool ValueExists(string dimension, string value) => values.Contains((dimension, value));
    }

    // ---- Aged buckets ---------------------------------------------------------------------------------------

    private static List<AgedBucket> Buckets(IReadOnlyList<int> bounds)
    {
        var buckets = new List<AgedBucket> { new("not-due", "Not due", null, null) };
        var low = 1;
        foreach (var bound in bounds)
        {
            var from = low.ToString(CultureInfo.InvariantCulture);
            var to = bound.ToString(CultureInfo.InvariantCulture);
            buckets.Add(new AgedBucket(from + "-" + to, from + "–" + to, low, bound));
            low = bound + 1;
        }

        var last = bounds[^1].ToString(CultureInfo.InvariantCulture);
        buckets.Add(new AgedBucket("over-" + last, "Over " + last, low, null));
        return buckets;
    }

    private static int BucketOf(int days, IReadOnlyList<int> bounds)
    {
        if (days <= 0)
        {
            return 0;
        }

        for (var i = 0; i < bounds.Count; i++)
        {
            if (days <= bounds[i])
            {
                return i + 1;
            }
        }

        return bounds.Count + 1;
    }

    // ---- Errors ---------------------------------------------------------------------------------------------

    private static TypedError PeriodInvalid(string field) =>
        new(ReportingErrors.PeriodInvalid, "The period's start must not be after its end, and dates are from 1 January 1900.", field, "period");

    /// <summary>The refusal of an explicit "known at" less than 5 seconds before now (spec R48), or null.</summary>
    private TypedError? TooRecent(DateTimeOffset? knownAt) =>
        knownAt is { } instant && instant > _time.GetUtcNow() - KnownAtMargin
            ? new TypedError(ReportingErrors.KnownAtTooRecent, "\"Known at\" must be at least 5 seconds in the past.", "knownAt", "known-at-settled")
            : null;

    /// <summary>A refusal for each null dimension filter (spec R28).</summary>
    private static IEnumerable<TypedError> NullFilters(IReadOnlyList<DimensionFilter> filters) =>
        filters
            .Select((f, i) => f is null ? new TypedError(ReportingErrors.DimensionNotFound, "A dimension filter is empty.", $"dimensions[{i}]", "dimension-exists") : null)
            .OfType<TypedError>();

    private static void Throw(IEnumerable<TypedError> errors)
    {
        var list = errors.ToList();
        if (list.Count > 0)
        {
            throw new ReportException(list);
        }
    }

    /// <summary>
    /// The G/L detail cursor: the last line listed, the running balance after it (so the next page continues the
    /// balance without reading the lines before it) and the first page's read instant (so every page reads the same
    /// journal, spec R65). Opaque to callers: base64url of a versioned text.
    /// </summary>
    private sealed record GlCursor(JournalLineCursor Line, decimal Balance, DateTimeOffset Instant)
    {
        public string Text()
        {
            var text = string.Join(
                '|',
                "g2",
                Line.Account,
                Line.PostingDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Line.Sequence.ToString(CultureInfo.InvariantCulture),
                Line.Index.ToString(CultureInfo.InvariantCulture),
                Balance.ToString(CultureInfo.InvariantCulture),
                Instant.UtcTicks.ToString(CultureInfo.InvariantCulture));
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        }

        public static GlCursor? Parse(string value)
        {
            try
            {
                var base64 = value.Replace('-', '+').Replace('_', '/');
                base64 += new string('=', (4 - (base64.Length % 4)) % 4);
                var parts = Encoding.UTF8.GetString(Convert.FromBase64String(base64)).Split('|');
                return parts.Length == 7
                    && parts[0] == "g2"
                    && parts[1].Length > 0
                    && DateOnly.TryParseExact(parts[2], "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
                    && long.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out var sequence)
                    && int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                    && decimal.TryParse(parts[5], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var balance)
                    && long.TryParse(parts[6], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
                    && ticks <= DateTimeOffset.MaxValue.UtcTicks
                    ? new GlCursor(new JournalLineCursor(parts[1], date, sequence, index), balance, new DateTimeOffset(ticks, TimeSpan.Zero))
                    : null;
            }
            catch (FormatException)
            {
                return null;
            }
        }
    }
}
