using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>One line of <see cref="PostLedgerEntry"/>: debit positive; without a tax date the posting date counts.</summary>
public sealed record LedgerLine(string Account, decimal Amount, DateOnly? TaxDate = null);

/// <summary>
/// Posts an entry that is not a document, with the posting date, tax dates, document number and text the test chooses: a
/// stand-in for any posting on a tax account that no posted document's tax line carries (as <c>straytest.post</c> of
/// vat-returns-web, which has no tax dates and one fixed text).
/// </summary>
[ContractName("reconciliationtest.post")]
public sealed record PostLedgerEntry(Guid CommandId, DateOnly PostingDate, string DocumentNo, string Text, IReadOnlyList<LedgerLine> Lines) : Command(CommandId);

[ContractName("reconciliationtest.posted")]
public sealed record LedgerEntryPosted(string DocumentNo) : Event;

public sealed record LedgerEntryState(string DocumentNo);

public sealed class LedgerPostingModule : IModule
{
    private const string Category = "reconciliationtest.entry";

    private static readonly Currency Eur = new("EUR", 2);

    public string Name => "reconciliationtest";

    public void Register(IModuleBuilder builder) => builder
        .Event<LedgerEntryPosted>()
        .Projection<LedgerEntryState>(Category, (_, e) => e is LedgerEntryPosted p ? new LedgerEntryState(p.DocumentNo) : null)
        .Handle<PostLedgerEntry>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new LedgerEntryPosted(c.DocumentNo))
            .AndPost(new JournalEntry(
                c.PostingDate,
                c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None, l.TaxDate)),
                c.DocumentNo,
                c.Text)));
}

/// <summary>
/// A VAT reconciliation as text, one line per period, check, total, account row and warning, with every figure of the
/// record: a test compares whole results, and a failure names the figure that differs. Figures are written to the last
/// decimal they have, so a fraction of a cent shows.
/// </summary>
public static class Rendered
{
    private static string N(decimal? value) => value is { } v ? v.ToString("0.00######", CultureInfo.InvariantCulture) : "null";

    private static string B(bool value) => value ? "true" : "false";

    private static string D(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Period(DateOnly start, DateOnly end, TaxPeriodStatus status, TaxReturnNextStep next) =>
        $"period {D(start)}..{D(end)} {status} next {next}";

    public static string Check(
        string code, decimal declared, decimal? filed, decimal booked, decimal? ledger, decimal boxDifference, decimal? ledgerDifference, decimal allowance, bool reconciles) =>
        $"check {code}: declared {N(declared)}, filed {N(filed)}, booked {N(booked)}, ledger {N(ledger)}, box difference {N(boxDifference)}, ledger difference {N(ledgerDifference)}, allowance {N(allowance)}, reconciles {B(reconciles)}";

    public static string Total(string code, decimal declared, decimal filed, decimal booked, decimal? ledger) =>
        $"total {code}: declared {N(declared)}, filed {N(filed)}, booked {N(booked)}, ledger {N(ledger)}";

    public static string Accounts(
        string code, string accounts, decimal sign, decimal opening, decimal? movement, decimal? settlements, decimal closing, decimal? ledger, decimal? taxDateDifference) =>
        $"accounts {code} ({accounts}; {N(sign)}): opening {N(opening)}, movement {N(movement)}, settlements {N(settlements)}, closing {N(closing)}, ledger {N(ledger)}, tax-date difference {N(taxDateDifference)}";

    public static string Reconciles(bool reconciles) => $"reconciles {B(reconciles)}";

    // The reasons a report does not reconcile that no check's row shows (spec SRE9), in the order they are named.

    /// <summary>No period of the return starts in the range.</summary>
    public static string NoPeriod => Warning("vat.reconciliation-no-period", "periods", "range-has-period");

    /// <summary>The return has no checks.</summary>
    public static string NoChecks => Warning("vat.reconciliation-no-checks", "reconciliation", "return-has-checks");

    /// <summary>The ledger scan is over the cap.</summary>
    public static string Unavailable => Warning("vat.reconciliation-unavailable", "reconciliation", "ledger-readable");

    /// <summary>The filed period at <paramref name="index"/> in the answer has late documents.</summary>
    public static string AmendmentPending(int index) => Warning("vat.amendment-pending", $"periods[{index}]", "tax-return-amended");

    /// <summary>The filed period at <paramref name="index"/> in the answer has no late document, and would be filed otherwise now.</summary>
    public static string FiledDiffers(int index) => Warning("vat.reconciliation-filed-differs", $"periods[{index}]", "filed-equals-declared");

    public static string Warning(string code, string? field, string? rule) => $"warning {code} ({field}, {rule})";

    public static string Of(TypedError warning) => Warning(warning.Code, warning.Field, warning.Rule);

    /// <summary>A warning's values and the command it suggests, e.g. <c>count=1 returnCode=TMON, suggests vat.amend-return</c>.</summary>
    public static string Details(TypedError warning) =>
        string.Join(" ", (warning.Args ?? new Dictionary<string, string>()).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => $"{a.Key}={a.Value}"))
        + $", suggests {warning.Suggestion?.Command ?? "nothing"}";

    /// <summary>The <see cref="Details"/> of <c>vat.amendment-pending</c>: how many documents came late into which period.</summary>
    public static string LateDocuments(string returnCode, DateOnly periodStart, int count) =>
        FormattableString.Invariant($"count={count} periodStart={D(periodStart)} returnCode={returnCode}, suggests vat.amend-return");

    /// <summary>The <see cref="Details"/> of <c>vat.reconciliation-filed-differs</c>.</summary>
    public static string OtherwiseNow(string returnCode, DateOnly periodStart) => $"periodStart={D(periodStart)} returnCode={returnCode}, suggests vat.amend-return";

    public static string Of(VatReconciliationCheckRow c) =>
        Check(c.Code, c.Declared, c.Filed, c.Booked, c.Ledger, c.BoxDifference, c.LedgerDifference, c.Allowance, c.Reconciles);

    public static string Of(VatReconciliationTotal t) => Total(t.Code, t.Declared, t.Filed, t.Booked, t.Ledger);

    public static string Of(VatReconciliationAccounts a) =>
        Accounts(a.Code, string.Join(", ", a.Accounts), a.Sign, a.Opening, a.Movement, a.Settlements, a.Closing, a.Ledger, a.TaxDateDifference);

    /// <summary>A period with its checks.</summary>
    public static string[] Of(VatReconciliationPeriod p) => [Period(p.Start, p.End, p.Status, p.Next), .. p.Checks.Select(Of)];

    /// <summary>The whole result but its range (From and To) and labels, in its own order.</summary>
    public static string[] Of(VatReconciliationReport r) =>
    [
        .. r.Periods.SelectMany(Of),
        .. r.Totals.Select(Of),
        .. r.Accounts.Select(Of),
        Reconciles(r.Reconciles),
        .. r.Warnings.Select(Of),
    ];

    /// <summary>
    /// A period as <c>get_tax_period</c> answers it (spec decision 9: each period's figures equal its page's), with
    /// <c>filed</c> computed here from the counting filing's boxes, which that read lists with the filing. The counting
    /// filing is the last one that is not void: one waiting for the channel's answer counts too (slice-3 K35).
    /// </summary>
    public static string[] Of(TaxPeriodDetail detail)
    {
        var counting = detail.Filings.LastOrDefault(f => f.Status is not (TaxFilingStatus.Rejected or TaxFilingStatus.Failed));
        return
        [
            Period(detail.Start, detail.End, detail.Status, detail.Preview.Next),
            .. detail.Preview.Reconciliation.Select(c => Check(
                c.Code,
                c.Declared,
                counting is null ? null : c.Boxes.Sum(t => t.Factor * counting.Return.Boxes.Single(b => b.Code == t.Box).Amount),
                c.Booked,
                c.LedgerKnown ? c.Ledger : null,
                c.Declared - c.Booked,
                c.LedgerKnown ? c.Ledger - c.Booked : null,
                c.Allowance,
                c.Reconciles)),
        ];
    }
}

/// <summary>
/// What the report's own <c>reconciles</c> and its warnings must be (spec section 5 and SRE9), from what
/// <c>get_tax_period</c> answers for each period of the range.
/// </summary>
public static class ReportOracle
{
    /// <summary>
    /// A filed period needs an amendment when it has late documents or its return would be filed otherwise now. Its next
    /// step does not say so while a filing waits for the channel's answer, and a period without a counting filing is open.
    /// </summary>
    public static bool NeedsAmendment(TaxPeriodDetail page) =>
        page.Status != TaxPeriodStatus.Open && (page.LateDocuments.Count > 0 || page.Preview.Difference is { } d && d.Boxes.Count + d.Annexes.Count > 0);

    /// <summary>The report's last lines as <see cref="Rendered"/> writes them: whether it reconciles, and its warnings in order.</summary>
    /// <param name="pages">The period pages of the range, oldest first.</param>
    /// <param name="ledgerRead">Whether the range's own scan is within the cap.</param>
    public static string[] Verdict(IReadOnlyList<TaxPeriodDetail> pages, bool ledgerRead = true)
    {
        var checks = pages.SelectMany(p => p.Preview.Reconciliation).ToArray();
        string[] warnings =
        [
            .. pages.Count == 0 ? [Rendered.NoPeriod] : checks.Length == 0 ? [Rendered.NoChecks] : ledgerRead ? Array.Empty<string>() : [Rendered.Unavailable],
            .. pages.Select((page, i) => (page, i)).Where(p => NeedsAmendment(p.page)).Select(p => p.page.LateDocuments.Count > 0 ? Rendered.AmendmentPending(p.i) : Rendered.FiledDiffers(p.i)),
        ];
        return [Rendered.Reconciles(warnings.Length == 0 && checks.All(c => c.Reconciles)), .. warnings];
    }

    /// <summary>The <see cref="Rendered.Details"/> of the warnings about filed periods, in order.</summary>
    /// <param name="returnCode">The return.</param>
    /// <param name="pages">The period pages of the range, oldest first.</param>
    public static string[] AmendmentDetails(string returnCode, IEnumerable<TaxPeriodDetail> pages) =>
        [.. pages.Where(NeedsAmendment).Select(p => p.LateDocuments.Count > 0 ? Rendered.LateDocuments(returnCode, p.Start, p.LateDocuments.Count) : Rendered.OtherwiseNow(returnCode, p.Start))];
}

/// <summary>Runs commands and reads on either kernel, in the default tenant.</summary>
public static class ReconciliationKit
{
    /// <summary>The context a command runs in: the signed-in person, or the system for a channel's answer.</summary>
    public static CommandContext ContextOf(Command command, CompanyId company) =>
        (command is RecordTaxFilingResult ? As(ActorKind.System) : DefaultContext) with { Company = company };

    /// <summary>Executes each command as its own plan in <paramref name="company"/>; fails unless each commits.</summary>
    public static async Task GivenAsync(IKernel kernel, CompanyId company, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(ContextOf(command, company), CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }
    }

    /// <summary>The read scope of <paramref name="company"/> over an in-memory kernel.</summary>
    public static ReadScope Scope(InMemoryKernel kernel, DateOnly today, CompanyId? company = null, IStateStore? state = null, IExplainService? explain = null) =>
        new(TestContexts.Default.Tenant, company ?? Company, state ?? kernel, kernel, explain ?? kernel.Explainer()) { Today = today };

    /// <summary>The refusal of a read; fails when it answers.</summary>
    public static async Task<TypedError> RefusedAsync(Func<Task<VatReconciliationReport>> read) =>
        (await Assert.ThrowsAsync<TaxReturnReadException>(read)).Error;
}

/// <summary>
/// An explain service that records which ledger reads are asked of it (spec SR133): how many scans of journal lines start
/// (a further page of the same scan is not a new one), over which accounts and dates, and how many balance reads are made,
/// whichever of the service's methods a reader uses.
/// </summary>
public sealed class RecordingExplain(IExplainService inner) : IExplainService
{
    private readonly Lock _gate = new();
    private readonly List<JournalLineQuery> _scans = [];
    private readonly List<string> _balances = [];

    /// <summary>The query of every scan of journal lines that started.</summary>
    public IReadOnlyList<JournalLineQuery> Scans
    {
        get
        {
            lock (_gate)
            {
                return [.. _scans];
            }
        }
    }

    /// <summary>Every balance or total read, described.</summary>
    public IReadOnlyList<string> Balances
    {
        get
        {
            lock (_gate)
            {
                return [.. _balances];
            }
        }
    }

    private void Scan(JournalLineQuery query)
    {
        lock (_gate)
        {
            _scans.Add(query);
        }
    }

    private void Balance(string what)
    {
        lock (_gate)
        {
            _balances.Add(what);
        }
    }

    private static string Describe(JournalLineQuery q) =>
        FormattableString.Invariant($"totals of {string.Join(",", q.Accounts ?? ["*"])} {q.From:yyyy-MM-dd}..{q.To:yyyy-MM-dd}");

    public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default)
    {
        Balance("explain " + request?.Target);
        return inner.ExplainAsync(context, request!, cancellationToken);
    }

    public Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default)
    {
        Balance(FormattableString.Invariant($"balances of {string.Join(",", accounts)} at {asOf:yyyy-MM-dd}"));
        return inner.AccountBalancesAsync(context, accounts, asOf, cancellationToken);
    }

    public Task<IReadOnlyList<AccountLine>> AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        if (after is null)
        {
            Scan(new JournalLineQuery([account]));
        }

        return inner.AccountLinesAsync(context, account, limit, after, cancellationToken);
    }

    public Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default)
    {
        Balance(Describe(query));
        return inner.SummarizeJournalAsync(context, query, cancellationToken);
    }

    public Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        if (after is null)
        {
            Scan(query);
        }

        return inner.FindJournalLinesAsync(context, query, order, limit, after, cancellationToken);
    }

    public Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) =>
        inner.JournalPositionAsync(context, knownAt, cancellationToken);

    public Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        foreach (var totals in batch.Totals)
        {
            Balance(Describe(totals));
        }

        if (batch.Lines is { After: null } lines)
        {
            Scan(lines.Query);
        }

        return inner.ReadJournalBatchAsync(context, batch, cancellationToken);
    }
}
