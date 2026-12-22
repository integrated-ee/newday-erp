using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.TaxReturns;

// The VAT reconciliation across periods (docs/specs/standard-reports.md section 5, increment F, #95). Country-neutral: the
// checks are the localization's settlement setup.

/// <summary>One check of one period of a VAT reconciliation, as <c>get_tax_period</c> computes it.</summary>
/// <param name="Code">The check's code, e.g. <c>output-vat</c>.</param>
/// <param name="Labels">Display names by language.</param>
/// <param name="Declared">The check's boxes × factors of the return as it would be filed now.</param>
/// <param name="Filed">The same sum over the counting filing's boxes; null without a counting filing.</param>
/// <param name="Booked">The tax the period's documents booked on the check's accounts, times the sign.</param>
/// <param name="Ledger">The period's journal lines on the check's accounts by tax date, times the sign; null when the ledger was not read.</param>
/// <param name="BoxDifference">Declared − booked.</param>
/// <param name="LedgerDifference">Ledger − booked; null when the ledger was not read.</param>
/// <param name="Allowance">The rounding allowance between declared and booked.</param>
/// <param name="Reconciles">The box difference is within the allowance and, when it was read, the ledger equals booked exactly.</param>
public sealed record VatReconciliationCheckRow(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    decimal Declared,
    decimal? Filed,
    decimal Booked,
    decimal? Ledger,
    decimal BoxDifference,
    decimal? LedgerDifference,
    decimal Allowance,
    bool Reconciles);

/// <summary>One period of a VAT reconciliation.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
/// <param name="Status">Open, filed or amended.</param>
/// <param name="Next">What filing the period needs next.</param>
/// <param name="Checks">The checks of the return's settlement setup, in its order.</param>
public sealed record VatReconciliationPeriod(
    DateOnly Start,
    DateOnly End,
    TaxPeriodStatus Status,
    TaxReturnNextStep Next,
    IReadOnlyList<VatReconciliationCheckRow> Checks);

/// <summary>A check's totals over the range.</summary>
/// <param name="Code">The check's code.</param>
/// <param name="Declared">The sum of the periods' declared.</param>
/// <param name="Filed">The sum of filed over the periods with a counting filing.</param>
/// <param name="Booked">The sum of the periods' booked.</param>
/// <param name="Ledger">The sum of the periods' ledger; null when the ledger was not read.</param>
public sealed record VatReconciliationTotal(string Code, decimal Declared, decimal Filed, decimal Booked, decimal? Ledger);

/// <summary>The movement of a check's accounts over the range, by posting date, times the check's sign.</summary>
/// <param name="Code">The check's code.</param>
/// <param name="Accounts">The accounts.</param>
/// <param name="Sign">−1 for accounts with a credit balance, +1 for a debit balance.</param>
/// <param name="Opening">The balance before the first period.</param>
/// <param name="Movement">The lines that are not settlement entries; null when the ledger was not read.</param>
/// <param name="Settlements">The lines of settlement entries; null when the ledger was not read.</param>
/// <param name="Closing">The balance at the last period's end.</param>
/// <param name="Ledger">The sum of the periods' ledger side; null when the ledger was not read.</param>
/// <param name="TaxDateDifference">Movement − ledger; null when the ledger was not read.</param>
public sealed record VatReconciliationAccounts(
    string Code,
    IReadOnlyList<string> Accounts,
    decimal Sign,
    decimal Opening,
    decimal? Movement,
    decimal? Settlements,
    decimal Closing,
    decimal? Ledger,
    decimal? TaxDateDifference);

/// <summary>The VAT reconciliation of one return over a range of periods.</summary>
/// <param name="ReturnCode">The return.</param>
/// <param name="ReturnLabels">Its display names by language.</param>
/// <param name="From">The range's first date.</param>
/// <param name="To">The range's last date.</param>
/// <param name="Periods">The periods, oldest first.</param>
/// <param name="Totals">The totals per check.</param>
/// <param name="Accounts">The accounts' movement per check.</param>
/// <param name="Reconciles">Every check of every period reconciles.</param>
/// <param name="Warnings">Only <c>vat.reconciliation-unavailable</c>, when the ledger scan exceeds its cap.</param>
public sealed record VatReconciliationReport(
    string ReturnCode,
    IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly From,
    DateOnly To,
    IReadOnlyList<VatReconciliationPeriod> Periods,
    IReadOnlyList<VatReconciliationTotal> Totals,
    IReadOnlyList<VatReconciliationAccounts> Accounts,
    bool Reconciles,
    IReadOnlyList<TypedError> Warnings);

/// <summary>The options of the module's reads (a test host lowers the cap).</summary>
public sealed record TaxReturnReadOptions
{
    /// <summary>
    /// The most journal lines one ledger scan reads, for a period's page and for the reconciliation over a range; a scan of
    /// more leaves the ledger figures out, with a warning. Not negative and below <see cref="int.MaxValue"/>: the
    /// reconciliation asks for one line more, to see that there are more.
    /// </summary>
    public int MaxLedgerLines
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfEqual(value, int.MaxValue);
            field = value;
        }
    } = 100_000;
}

public sealed partial class TaxReturnReader
{
    /// <summary>The most periods one reconciliation reads.</summary>
    private const int MaxReconciledPeriods = 24;

    /// <summary>The earliest first date of a reconciliation's range.</summary>
    private static readonly DateOnly EarliestReconciled = new(1900, 1, 1);

    /// <summary>
    /// The streams only one period's preview reads. The reconciliation forgets them after each period, so what it holds does
    /// not grow with the range; the company's and the parties' streams stay for the next period.
    /// </summary>
    private static readonly HashSet<string> OnePeriodOnly =
    [
        .. TaxReturnStreams.LineCategories, TaxReturnStreams.LateLinesCategory, TaxReturnStreams.PeriodCategory,
        SalesStreams.CreditMemoCategory, PurchaseStreams.CreditMemoCategory,
    ];

    /// <summary>
    /// The per-period checks of a return over a range of periods, their totals and the movement of the checks' accounts
    /// (spec standard-reports section 5): what <c>GET /vat/reconciliation/{returnCode}</c> answers. Each period's figures are
    /// computed as <see cref="PeriodAsync"/> computes them. Writes nothing.
    /// </summary>
    /// <param name="returnCode">The return.</param>
    /// <param name="from">The first period starts on or after this date.</param>
    /// <param name="to">The last period starts on or before this date.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="TaxReturnReadException">The return is not offered, or the range is not valid or too long.</exception>
    /// <remarks>
    /// The balances and the journal lines come from one snapshot of the journal, so opening + movement + settlements =
    /// closing also while others post. The documents are read after it: one posted in between is booked but not yet in the
    /// ledger figures, and shows as a difference until the next read.
    /// </remarks>
    public async Task<VatReconciliationReport> ReconciliationAsync(string returnCode, DateOnly from, DateOnly to, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(returnCode);
        await _view.LoadAsync(FinanceStreams.Company(_scope.Company), cancellationToken).ConfigureAwait(false);
        var (company, set, problems) = await ReadAsync(r => TaxReturnHandlers.ResolveReturn(returnCode, r), cancellationToken).ConfigureAwait(false);
        if (company is null || set is null)
        {
            throw new TaxReturnReadException(problems[0]);
        }

        var periods = ReconciledPeriods(set, from, to);
        var labels = TaxReturnVersions.At(set, to).Labels;
        if (periods.Count == 0)
        {
            return new VatReconciliationReport(set.Code, labels, from, to, [], [], [], true, []);
        }

        var settlement = await ReadAsync(
            r => r.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(r.Context.Company, company.Country, set.Code)),
            cancellationToken).ConfigureAwait(false);
        IReadOnlyList<TaxReconciliationRule> rules = settlement?.Reconciliation ?? [];
        var books = await ReadBooksAsync(set.Code, periods, AccountsOf(rules), cancellationToken).ConfigureAwait(false);

        var rows = new List<VatReconciliationPeriod>(periods.Count);
        for (var i = 0; i < periods.Count; i++)
        {
            var stream = TaxReturnStreams.Period(_scope.Company, set.Code, periods[i].Start);
            _view.Put(stream, books.States.Remove(stream, out var state) ? state : StreamSnapshot.Empty);
            rows.Add(await ReconcilePeriodAsync(set.Code, periods[i], books.Ledger?.Periods[i], cancellationToken).ConfigureAwait(false));
            _view.Release(OnePeriodOnly);
        }

        var totals = rules.Select((rule, i) => Total(rule, [.. rows.Select(p => p.Checks[i])], books.Ledger is not null)).ToArray();
        return new VatReconciliationReport(
            set.Code,
            labels,
            from,
            to,
            rows,
            totals,
            [.. rules.Select((rule, i) => Accounts(rule, books, totals[i].Ledger))],
            rows.All(p => p.Checks.All(c => c.Reconciles)),
            TaxReturnPreviews.Warnings([], company.BaseCurrencyDecimals, ledgerUnread: books.Ledger is null));
    }

    /// <summary>The periods of the range, or its refusal.</summary>
    private static IReadOnlyList<TaxPeriodDates> ReconciledPeriods(TaxReturnVersionSet set, DateOnly from, DateOnly to)
    {
        if (from > to || from < EarliestReconciled)
        {
            throw new TaxReturnReadException(new TypedError(
                TaxReturnErrors.ReconciliationRangeInvalid,
                "The range must not start before 1 January 1900 or end before it starts.",
                "from",
                "reconciliation-range"));
        }

        var periods = TaxReturnVersions.PeriodsBetween(set, from, to, MaxReconciledPeriods + 1);
        if (periods.Count > MaxReconciledPeriods)
        {
            var max = MaxReconciledPeriods.ToString(CultureInfo.InvariantCulture);
            throw new TaxReturnReadException(new TypedError(
                TaxReturnErrors.ReconciliationRangeTooLong,
                $"The range has more than {max} {set.Code} periods.",
                "to",
                "reconciliation-at-most-24-periods",
                args: ErrorArgs.Of(("max", max))));
        }

        return periods;
    }

    /// <summary>
    /// The journal side of the range and the states of its periods. One batch reads the two balances and the lines from one
    /// snapshot: the lines are one page of at most the cap and one more, so a scan over the cap is seen and dropped before
    /// anything is added up. The settlements are read after it, in the one scan that also gives the periods' states: a
    /// settlement and its entry commit together, so every settlement line of the snapshot is known as one.
    /// </summary>
    private async Task<RangeBooks> ReadBooksAsync(string returnCode, IReadOnlyList<TaxPeriodDates> periods, string[] accounts, CancellationToken cancellationToken)
    {
        IReadOnlyList<JournalAccountTotals> opening = [], closing = [];
        IReadOnlyList<JournalLineRow>? lines = [];
        if (accounts.Length > 0)
        {
            var journal = await _scope.Explain.ReadJournalBatchAsync(
                Context,
                new JournalReadBatch(
                    [new JournalLineQuery(accounts, To: periods[0].Start.AddDays(-1)), new JournalLineQuery(accounts, To: periods[^1].End)],
                    new JournalLinePage(
                        new JournalLineQuery(accounts, From: LedgerSide.FirstPosting(periods[0].Start)),
                        JournalLineOrder.AccountDate, // along the index by account and date, so the read costs its own lines, not the journal's
                        _options.MaxLedgerLines + 1)),
                cancellationToken).ConfigureAwait(false);
            (opening, closing) = (journal.Totals[0], journal.Totals[1]);
            lines = journal.Lines.Count > _options.MaxLedgerLines ? null : journal.Lines;
        }

        var inRange = periods.Select(p => TaxReturnStreams.Period(_scope.Company, returnCode, p.Start)).ToHashSet();
        var states = new Dictionary<StreamId, StreamSnapshot>();
        var settlements = new HashSet<(string DocumentNo, string Description)>();
        await ScanAsync(TaxReturnStreams.PeriodCategory, row =>
        {
            LedgerSide.AddSettlements(settlements, row.State);
            if (inRange.Contains(row.Stream))
            {
                states[row.Stream] = new StreamSnapshot(row.State, row.Version);
            }
        }, cancellationToken).ConfigureAwait(false);

        LedgerSide? ledger = null;
        if (lines is not null)
        {
            ledger = new LedgerSide(periods, settlements);
            foreach (var line in lines)
            {
                ledger.Add(line);
            }
        }

        return new RangeBooks(
            opening.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal),
            closing.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal),
            ledger,
            states);
    }

    /// <summary>One period with its checks, by the parts <see cref="PeriodAsync"/> uses; its state is already in the view.</summary>
    private async Task<VatReconciliationPeriod> ReconcilePeriodAsync(string returnCode, TaxPeriodDates period, Dictionary<string, decimal>? ledger, CancellationToken cancellationToken)
    {
        // The streams its preview reads, loaded up front so the pure read does not stop once for each of them.
        await _view.LoadAsync(FinanceStreams.CompanyDetails(_scope.Company), cancellationToken).ConfigureAwait(false);
        for (var month = period.Start; month <= period.End; month = month.AddMonths(1))
        {
            foreach (var category in TaxReturnStreams.LineCategories)
            {
                await _view.LoadAsync(StreamId.For(category, TaxReturnStreams.MonthKey(_scope.Company, month)), cancellationToken).ConfigureAwait(false);
            }

            await _view.LoadAsync(TaxReturnStreams.LateLines(_scope.Company, month), cancellationToken).ConfigureAwait(false);
        }

        await PreloadCreditMemosAsync(returnCode, period.Start, cancellationToken).ConfigureAwait(false);

        var read = await ReadAsync(r => TaxReturnPreviews.Read(returnCode, period.Start, r), cancellationToken).ConfigureAwait(false);
        var filed = TaxReturnFolds.Counting(read.State)?.Return;
        return new VatReconciliationPeriod(
            period.Start,
            period.End,
            PeriodFacts.Of(read.State).Status,
            read.Next,
            [
                .. Checks(read.Reconciliation, ledger).Select((c, i) => new VatReconciliationCheckRow(
                    c.Code,
                    c.Labels,
                    c.Declared,
                    filed is null ? null : TaxReturnPreviews.Declared(read.Reconciliation[i].Rule, filed, read.Decimals),
                    c.Booked,
                    c.LedgerKnown ? c.Ledger : null,
                    c.Declared - c.Booked,
                    c.LedgerKnown ? c.Ledger - c.Booked : null,
                    c.Allowance,
                    c.Reconciles)),
            ]);
    }

    private static VatReconciliationTotal Total(TaxReconciliationRule rule, IReadOnlyList<VatReconciliationCheckRow> periods, bool ledgerRead) => new(
        rule.Code,
        periods.Sum(c => c.Declared),
        periods.Sum(c => c.Filed ?? 0m),
        periods.Sum(c => c.Booked),
        ledgerRead ? periods.Sum(c => c.Ledger ?? 0m) : null);

    private static VatReconciliationAccounts Accounts(TaxReconciliationRule rule, RangeBooks books, decimal? ledger)
    {
        decimal? movement = books.Ledger is { } moved ? Signed(rule, moved.Movement) : null;
        return new VatReconciliationAccounts(
            rule.Code,
            rule.Accounts,
            rule.AccountSign,
            Signed(rule, books.Opening),
            movement,
            books.Ledger is { } settled ? Signed(rule, settled.Settlements) : null,
            Signed(rule, books.Closing),
            ledger,
            movement - ledger);
    }

    /// <summary>What the journal and the period states hold of a range, by account; no journal line is kept.</summary>
    /// <param name="Opening">The balances before the first period.</param>
    /// <param name="Closing">The balances at the last period's end.</param>
    /// <param name="Ledger">The lines added up, or null when there are more than the cap.</param>
    /// <param name="States">The state of each period of the range that has one.</param>
    private sealed record RangeBooks(
        Dictionary<string, decimal> Opening,
        Dictionary<string, decimal> Closing,
        LedgerSide? Ledger,
        Dictionary<StreamId, StreamSnapshot> States);
}
