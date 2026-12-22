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
/// <param name="Reconciles">
/// The ledger was read, at least one check was compared, every check of every period reconciles and no filed period needs an
/// amendment.
/// </param>
/// <param name="Warnings">Each reason <paramref name="Reconciles"/> is false that no check's row shows.</param>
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

    /// <summary>
    /// The most reconciliations over a range one server reads at once, for every company and tenant together: each holds up to
    /// <see cref="MaxLedgerLines"/> journal lines while it adds them up. At least 1.
    /// </summary>
    public int MaxConcurrentReconciliations
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            field = value;
        }
    } = 2;

    /// <summary>
    /// How long a reconciliation waits for one of the <see cref="MaxConcurrentReconciliations"/> before it is refused with
    /// <see cref="TaxReturnErrors.ReconciliationBusy"/>. Not negative; zero does not wait.
    /// </summary>
    public TimeSpan ReconciliationWait
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, TimeSpan.Zero);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, TimeSpan.FromHours(1));
            field = value;
        }
    } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// The slots for reconciliations over a range on one server (<see cref="TaxReturnReadOptions.MaxConcurrentReconciliations"/>),
/// one instance per host. A read takes one before it reads the journal and frees it when it has its answer.
/// </summary>
internal sealed class VatReconciliationSlots : IDisposable
{
    /// <summary>The Retry-After of a refused read, in seconds.</summary>
    public const int RetryAfterSeconds = 10;

    private readonly SemaphoreSlim _free;
    private readonly TimeSpan _wait;

    public VatReconciliationSlots(TaxReturnReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _free = new SemaphoreSlim(options.MaxConcurrentReconciliations, options.MaxConcurrentReconciliations);
        _wait = options.ReconciliationWait;
    }

    /// <summary>Takes a slot, waiting for one if it must; disposing the answer frees it.</summary>
    /// <param name="cancellationToken">Cancels the wait.</param>
    /// <exception cref="TaxReturnReadException">Every slot stayed taken (<see cref="TaxReturnErrors.ReconciliationBusy"/>).</exception>
    public async Task<IDisposable> TakeAsync(CancellationToken cancellationToken)
    {
        if (!await _free.WaitAsync(_wait, cancellationToken).ConfigureAwait(false))
        {
            throw new TaxReturnReadException(new TypedError(
                TaxReturnErrors.ReconciliationBusy,
                "The server is already reading as many VAT reconciliations as it can at once.",
                rule: "reconciliation-slots"));
        }

        return new Slot(_free);
    }

    /// <inheritdoc />
    public void Dispose() => _free.Dispose();

    private sealed class Slot(SemaphoreSlim free) : IDisposable
    {
        private int _freed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _freed, 1) == 0)
            {
                free.Release();
            }
        }
    }
}

public sealed partial class TaxReturnReader
{
    /// <summary>The most periods one reconciliation reads.</summary>
    private const int MaxReconciledPeriods = 24;

    /// <summary>The earliest first date of a reconciliation's range.</summary>
    private static readonly DateOnly EarliestReconciled = new(1900, 1, 1);

    /// <summary>
    /// The streams only one period's figures need. The reconciliation forgets them after each period, so what it holds does
    /// not grow with the range; the company's streams stay for the next period.
    /// </summary>
    private static readonly HashSet<string> OnePeriodOnly =
    [
        .. TaxReturnStreams.LineCategories, TaxReturnStreams.PeriodCategory, SalesStreams.CreditMemoCategory, PurchaseStreams.CreditMemoCategory,
    ];

    /// <summary>The server's slots for reconciliations over a range; null for a reader outside a host, which takes none.</summary>
    internal VatReconciliationSlots? Slots { get; init; }

    /// <summary>
    /// The per-period checks of a return over a range of periods, their totals and the movement of the checks' accounts
    /// (spec standard-reports section 5): what <c>GET /vat/reconciliation/{returnCode}</c> answers. Each period's figures are
    /// computed as <see cref="PeriodAsync"/> computes them. Writes nothing.
    /// </summary>
    /// <param name="returnCode">The return.</param>
    /// <param name="from">The first period starts on or after this date.</param>
    /// <param name="to">The last period starts on or before this date.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="TaxReturnReadException">The return is not offered, the range is not valid or too long, or the server is busy with others.</exception>
    /// <remarks>
    /// The balances and the journal lines come from one snapshot of the journal, so opening + movement + settlements =
    /// closing also while others post. The filed returns and the documents are read after it, so this one read may see what
    /// the snapshot does not hold: a filing that commits in between shows its period as filed without its settlement in the
    /// accounts; a document posted in between is booked but not on the ledger side, which shows as a difference or hides one.
    /// The other order would be worse: a settlement posted after the filings were read would count as movement.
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
            return new VatReconciliationReport(set.Code, labels, from, to, [], [], [], false, [NoPeriod]);
        }

        var settlement = await ReadAsync(
            r => r.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(r.Context.Company, company.Country, set.Code)),
            cancellationToken).ConfigureAwait(false);
        IReadOnlyList<TaxReconciliationRule> rules = settlement?.Reconciliation ?? [];

        using var slot = Slots is null ? null : await Slots.TakeAsync(cancellationToken).ConfigureAwait(false);
        var journal = await ReadJournalAsync(periods, AccountsOf(rules), cancellationToken).ConfigureAwait(false);
        var read = await ReadPeriodsAsync(set.Code, periods, journal, cancellationToken).ConfigureAwait(false);

        var ledger = journal.Ledger;
        VatReconciliationPeriod[] rows = [.. periods.Select((period, i) => Row(period, read[i], ledger?.Periods[i]))];
        VatReconciliationTotal[] totals = [.. rules.Select((rule, i) => Total(rule, [.. rows.Select(p => p.Checks[i])], ledger is not null))];
        TypedError[] warnings =
        [
            .. rules.Count == 0 ? [NoChecks] : TaxReturnPreviews.Warnings([], company.BaseCurrencyDecimals, ledgerUnread: ledger is null),
            .. read.Select((period, i) => AmendmentDue(set.Code, periods[i], period, i)).OfType<TypedError>(),
        ];
        return new VatReconciliationReport(
            set.Code,
            labels,
            from,
            to,
            rows,
            totals,
            [.. rules.Select((rule, i) => Accounts(rule, journal, totals[i].Ledger))],
            warnings.Length == 0 && rows.All(p => p.Checks.All(c => c.Reconciles)),
            warnings);
    }

    /// <summary>No period of the return starts in the range.</summary>
    private static TypedError NoPeriod => new(
        TaxReturnErrors.ReconciliationNoPeriod,
        "No period of this return starts in the range, so nothing was compared.",
        "periods",
        "range-has-period");

    /// <summary>The return's settlement setup has no checks.</summary>
    private static TypedError NoChecks => new(
        TaxReturnErrors.ReconciliationNoChecks,
        "This return has no checks against the tax accounts, so nothing was compared.",
        "reconciliation",
        "return-has-checks");

    /// <summary>
    /// The warning of a filed period that needs an amendment, also while a filing waits for its answer: documents posted after
    /// the filing, or else a return that would be filed otherwise now. Null when it needs none.
    /// </summary>
    private static TypedError? AmendmentDue(string returnCode, TaxPeriodDates period, PeriodRow read, int index)
    {
        var field = string.Create(CultureInfo.InvariantCulture, $"periods[{index}]");
        return read switch
        {
            { Filed: null } => null,
            { LateDocuments: > 0 } => TaxReturnCloseBlockers.AmendmentPending(returnCode, period.Start, read.LateDocuments, field),
            { Changed: true } => FiledDiffers(returnCode, period.Start, field),
            _ => null,
        };
    }

    private static TypedError FiledDiffers(string returnCode, DateOnly periodStart, string field)
    {
        var day = ErrorArgs.Date(periodStart);
        return new TypedError(
            TaxReturnErrors.ReconciliationFiledDiffers,
            $"The {returnCode} return filed for the period from {day} differs from what the books declare now.",
            field,
            "filed-equals-declared",
            new SuggestedCommand(TaxReturnHandlers.Name<AmendTaxReturn>(), "Amend the return for this period."),
            ErrorArgs.Of(("periodStart", day), ("returnCode", returnCode)));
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

        IReadOnlyList<TaxPeriodDates> periods =
        [
            .. TaxReturnVersions.Periods(set)
                .SkipWhile(p => p.Start < from)
                .TakeWhile(p => p.Start <= to)
                .Take(MaxReconciledPeriods + 1)
                .Select(p => new TaxPeriodDates(p.Start, p.End)),
        ];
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
    /// The journal side of the range. One batch reads the two balances and the lines from one snapshot: the lines are one page
    /// of at most the cap and one more, so a scan over the cap is seen and dropped before anything is added up. The lines are
    /// added up here, so none of them is in memory while the documents are read, except the few whose text is a settlement's.
    /// </summary>
    private async Task<RangeJournal> ReadJournalAsync(IReadOnlyList<TaxPeriodDates> periods, string[] accounts, CancellationToken cancellationToken)
    {
        var ledger = new LedgerSide(periods);
        if (accounts.Length == 0)
        {
            return new RangeJournal([], [], ledger, []);
        }

        var journal = await _scope.Explain.ReadJournalBatchAsync(
            Context,
            new JournalReadBatch(
                [new JournalLineQuery(accounts, To: periods[0].Start.AddDays(-1)), new JournalLineQuery(accounts, To: periods[^1].End)],
                new JournalLinePage(
                    new JournalLineQuery(accounts, From: LedgerSide.FirstPosting(periods[0].Start)),
                    JournalLineOrder.AccountDate, // along the index by account and date, so the read costs its own lines, not the journal's
                    _options.MaxLedgerLines + 1)),
            cancellationToken).ConfigureAwait(false);
        var opening = journal.Totals[0].ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
        var closing = journal.Totals[1].ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
        if (journal.Lines.Count > _options.MaxLedgerLines)
        {
            return new RangeJournal(opening, closing, null, []);
        }

        var undecided = new List<JournalLineRow>();
        foreach (var line in journal.Lines)
        {
            if (TaxSettlements.IsDescription(line.EntryDescription))
            {
                undecided.Add(line);
            }
            else
            {
                ledger.Add(line, settlement: false);
            }
        }

        return new RangeJournal(opening, closing, ledger, undecided);
    }

    /// <summary>
    /// The figures of the range's periods, and the last lines of <paramref name="journal"/>. One scan of the company's period
    /// states, a few at a time: the periods of the range among them are computed before the next ones are read and only their
    /// figures are kept, so what is in memory does not grow with the range or with the years filed. The same scan gives the
    /// settlements: a settlement and its entry commit together and the journal was read before, so each settlement line in it
    /// is known as one.
    /// </summary>
    private async Task<PeriodRow[]> ReadPeriodsAsync(string returnCode, IReadOnlyList<TaxPeriodDates> periods, RangeJournal journal, CancellationToken cancellationToken)
    {
        var places = new Dictionary<StreamId, int>();
        for (var i = 0; i < periods.Count; i++)
        {
            places[TaxReturnStreams.Period(_scope.Company, returnCode, periods[i].Start)] = i;
        }

        var read = new PeriodRow?[periods.Count];
        var settlements = new SettlementEntries();
        var due = new Queue<(int Place, StreamSnapshot State)>();
        string? after = null;
        do
        {
            after = await ScanPageAsync(
                TaxReturnStreams.PeriodCategory,
                after,
                row =>
                {
                    settlements.Add(row.State);
                    if (places.TryGetValue(row.Stream, out var place))
                    {
                        due.Enqueue((place, new StreamSnapshot(ForFigures(row.State), row.Version)));
                    }
                },
                cancellationToken).ConfigureAwait(false);
            while (due.TryDequeue(out var next))
            {
                read[next.Place] = await ReadPeriodAsync(returnCode, periods[next.Place], next.State, cancellationToken).ConfigureAwait(false);
            }
        }
        while (after is not null);

        for (var i = 0; i < periods.Count; i++)
        {
            read[i] ??= await ReadPeriodAsync(returnCode, periods[i], StreamSnapshot.Empty, cancellationToken).ConfigureAwait(false);
        }

        foreach (var line in journal.Undecided)
        {
            journal.Ledger?.Add(line, settlements.Contains(line));
        }

        return read!;
    }

    /// <summary>
    /// What <see cref="TaxReturnPreviews.Figures"/> needs of a period's state: its filings and the return that counts. The files
    /// and the returns that no longer count are left out, so they are not in memory while the period's documents are read.
    /// </summary>
    private static object ForFigures(object state)
    {
        if (state is not TaxPeriodState period)
        {
            return state;
        }

        var counting = TaxReturnFolds.Counting(period);
        return period with
        {
            Filings =
            [
                .. period.Filings.Select(f => f with
                {
                    File = f.File with { Content = string.Empty },
                    Return = ReferenceEquals(f, counting) ? f.Return : f.Return with { Boxes = [], Annexes = [] },
                    Difference = null,
                }),
            ],
        };
    }

    /// <summary>One period's figures, by the parts <see cref="PeriodAsync"/> uses, with what <see cref="ForFigures"/> left of its state.</summary>
    private async Task<PeriodRow> ReadPeriodAsync(string returnCode, TaxPeriodDates period, StreamSnapshot state, CancellationToken cancellationToken)
    {
        // The streams its figures need, loaded up front so the pure read does not stop once for each of them.
        _view.Put(TaxReturnStreams.Period(_scope.Company, returnCode, period.Start), state);
        for (var month = period.Start; month <= period.End; month = month.AddMonths(1))
        {
            foreach (var category in TaxReturnStreams.LineCategories)
            {
                await _view.LoadAsync(StreamId.For(category, TaxReturnStreams.MonthKey(_scope.Company, month)), cancellationToken).ConfigureAwait(false);
            }
        }

        await PreloadCreditMemosAsync(returnCode, period.Start, cancellationToken).ConfigureAwait(false);

        var figures = await ReadAsync(r => TaxReturnPreviews.Figures(returnCode, period.Start, r), cancellationToken).ConfigureAwait(false);
        _view.Release(OnePeriodOnly);
        return new PeriodRow(
            PeriodFacts.Of(figures.State).Status,
            figures.Next,
            figures.Reconciliation,
            TaxReturnFolds.Counting(figures.State)?.Return is { } filed ? [.. figures.Reconciliation.Select(c => TaxReturnPreviews.Declared(c.Rule, filed, figures.Decimals))] : null,
            figures.State?.LateDocuments.Count ?? 0,
            figures.Changed);
    }

    private static VatReconciliationPeriod Row(TaxPeriodDates period, PeriodRow read, Dictionary<string, decimal>? ledger) => new(
        period.Start,
        period.End,
        read.Status,
        read.Next,
        [
            .. Checks(read.Reconciliation, ledger).Select((c, i) => new VatReconciliationCheckRow(
                c.Code,
                c.Labels,
                c.Declared,
                read.Filed?[i],
                c.Booked,
                c.LedgerKnown ? c.Ledger : null,
                c.Declared - c.Booked,
                c.LedgerKnown ? c.Ledger - c.Booked : null,
                c.Allowance,
                c.Reconciles)),
        ]);

    private static VatReconciliationTotal Total(TaxReconciliationRule rule, IReadOnlyList<VatReconciliationCheckRow> periods, bool ledgerRead) => new(
        rule.Code,
        periods.Sum(c => c.Declared),
        periods.Sum(c => c.Filed ?? 0m),
        periods.Sum(c => c.Booked),
        ledgerRead ? periods.Sum(c => c.Ledger ?? 0m) : null);

    private static VatReconciliationAccounts Accounts(TaxReconciliationRule rule, RangeJournal journal, decimal? ledger)
    {
        decimal? movement = journal.Ledger is { } moved ? Signed(rule, moved.Movement) : null;
        return new VatReconciliationAccounts(
            rule.Code,
            rule.Accounts,
            rule.AccountSign,
            Signed(rule, journal.Opening),
            movement,
            journal.Ledger is { } settled ? Signed(rule, settled.Settlements) : null,
            Signed(rule, journal.Closing),
            ledger,
            movement - ledger);
    }

    /// <summary>What the journal holds of a range, by account.</summary>
    /// <param name="Opening">The balances before the first period.</param>
    /// <param name="Closing">The balances at the last period's end.</param>
    /// <param name="Ledger">The lines added up, or null when there are more than the cap.</param>
    /// <param name="Undecided">The lines whose text is a settlement's, not added up yet: the period states say which of them are one.</param>
    private sealed record RangeJournal(
        Dictionary<string, decimal> Opening,
        Dictionary<string, decimal> Closing,
        LedgerSide? Ledger,
        IReadOnlyList<JournalLineRow> Undecided);

    /// <summary>What is kept of a period while the others are read: its figures, not its return, its filings or their files.</summary>
    /// <param name="Status">Open, filed or amended.</param>
    /// <param name="Next">What filing the period needs next.</param>
    /// <param name="Reconciliation">The checks' declared and booked sides.</param>
    /// <param name="Filed">Per check, the same sum over the counting filing's boxes; null without a counting filing.</param>
    /// <param name="LateDocuments">The documents posted into the period after its last counting filing.</param>
    /// <param name="Changed">The return as it would be filed now differs from the counting filing.</param>
    private sealed record PeriodRow(
        TaxPeriodStatus Status,
        TaxReturnNextStep Next,
        IReadOnlyList<TaxReconciliationBase> Reconciliation,
        IReadOnlyList<decimal>? Filed,
        int LateDocuments,
        bool Changed);
}
