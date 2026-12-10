using NewDay.Kernel;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// An explain service that forwards to the kernel's and runs <c>onFirstRead</c> right after the first journal read
/// returns: a posting committed in the middle of a report run (spec R46).
/// </summary>
internal sealed class HookedExplain(IExplainService inner, Action onFirstRead) : IExplainService
{
    private int _reads;

    public int Reads => _reads;

    public int ReadsAfterHook { get; private set; }

    private T After<T>(T value)
    {
        if (Interlocked.Increment(ref _reads) == 1)
        {
            onFirstRead();
        }
        else
        {
            ReadsAfterHook++;
        }

        return value;
    }

    public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default) =>
        inner.ExplainAsync(context, request, cancellationToken);

    public Task<IReadOnlyDictionary<PartyRef, decimal>> PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default) =>
        inner.PartyBalancesAsync(context, parties, cancellationToken);

    public Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default) =>
        inner.AccountBalancesAsync(context, accounts, asOf, cancellationToken);

    public Task<IReadOnlyList<AccountLine>> AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default) =>
        inner.AccountLinesAsync(context, account, limit, after, cancellationToken);

    public async Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default) =>
        After(await inner.SummarizeJournalAsync(context, query, cancellationToken));

    public async Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default) =>
        After(await inner.FindJournalLinesAsync(context, query, order, limit, after, cancellationToken));

    public Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) =>
        inner.JournalPositionAsync(context, knownAt, cancellationToken);
}

/// <summary>
/// Spec docs/specs/slice-4/reporting.md R45–R48 and R65: one consistent read per run. A run without <c>knownAt</c>
/// fixes its read instant when it starts and puts it on every cell; postings committed later do not change the run, a
/// later explanation of its cells, or later pages of a G/L detail. An explicit <c>knownAt</c> must be at least 5
/// seconds in the past. Postings "later" are stamped a minute after the real clock (the service reads the system clock).
/// </summary>
public sealed class ReadInstantTests
{
    /// <summary>Two postings, one before March and one in it, so any order of the run's reads would see a mismatch.</summary>
    private static void PostLate(InMemoryKernelWithClock k)
    {
        k.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(1);
        Given(
            k.Kernel,
            Entry(Id(), D(2, 15), "LATE-FEB", new(Bank, 100.00m), new(Revenue, -100.00m)),
            Entry(Id(), D(3, 15), "LATE-MAR", new(Bank, 10.00m), new(Revenue, -10.00m)));
    }

    internal sealed record InMemoryKernelWithClock(NewDay.Kernel.Testing.InMemoryKernel Kernel, TestClock Clock);

    private static InMemoryKernelWithClock Entries()
    {
        var clock = new TestClock(SetupAt);
        return new(WithEntries(clock), clock);
    }

    [Fact]
    public async Task R45_a_run_without_known_at_states_its_read_instant_on_the_result_and_every_cell()
    {
        var before = DateTimeOffset.UtcNow;
        var tb = await Run(Entries().Kernel, StandardReports.TrialBalance, March());
        var after = DateTimeOffset.UtcNow;

        Assert.NotNull(tb.KnownAt);
        Assert.InRange(tb.KnownAt!.Value, before.AddSeconds(-1), after.AddSeconds(1));
        Assert.All(tb.Rows.SelectMany(r => r.Cells), c => Assert.Equal(tb.KnownAt, c.Query.KnownAt));
    }

    [Fact]
    public async Task R46_a_posting_committed_between_two_reads_of_a_run_does_not_break_the_run()
    {
        var k = Entries();
        var hooked = new HookedExplain(k.Kernel.Explainer(), () => PostLate(k));
        var reports = new ReportService(new ReadScope(Tenant, Company, k.Kernel, k.Kernel, hooked));

        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        Assert.True(hooked.Reads >= 1, "The run must read the journal through its read scope.");
        foreach (var row in tb.Rows.Where(r => r.Parent == "ACCOUNTS"))
        {
            Assert.Equal(Amount(tb, row.Code, "OPENING") + Amount(tb, row.Code, "NET"), Amount(tb, row.Code, "CLOSING"));
            Assert.Equal(Amount(tb, row.Code, "DEBIT") - Amount(tb, row.Code, "CREDIT"), Amount(tb, row.Code, "NET"));
        }

        Assert.Equal(A(2500.00m, 0m, 0m, 0m, 2500.00m), Row(tb, "ACCOUNTS:1000").Cells.Select(c => c.Amount));
        Assert.Equal(A(0m, 1540.00m, 1540.00m, 0m, 0m), Row(tb, "ACCOUNTS").Cells.Select(c => c.Amount));
    }

    [Fact]
    public async Task R46_the_income_statement_and_balance_sheet_hold_together_too()
    {
        var k = Entries();
        var hooked = new HookedExplain(k.Kernel.Explainer(), () => PostLate(k));
        var reports = new ReportService(new ReadScope(Tenant, Company, k.Kernel, k.Kernel, hooked));

        var bs = await reports.RunAsync(StandardReports.BalanceSheet, Period(null, D(3, 31)), Ct);

        Assert.Empty(bs.Checks.UnbalancedColumns);
        Assert.Equal(3740.00m, Amount(bs, "ASSETS", "BALANCE"));
        Assert.Equal(700.00m, Amount(bs, "RESULT", "BALANCE"));
    }

    [Fact]
    public async Task R47_explaining_a_cell_after_a_later_posting_gives_the_cell_s_amount()
    {
        var k = Entries();
        var reports = Reports(k.Kernel);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);
        PostLate(k);

        foreach (var (row, column) in new[] { ("ACCOUNTS:1000", "CLOSING"), ("ACCOUNTS:3000", "CREDIT"), ("ACCOUNTS", "DEBIT") })
        {
            var cell = Cell(tb, row, column);
            var explained = await reports.ExplainCellAsync(cell.Query, cancellationToken: Ct);
            Assert.Equal(cell.Amount, explained.Amount);
            Assert.DoesNotContain(explained.Lines, l => l.DocumentNo is "LATE-FEB" or "LATE-MAR");
        }
    }

    [Fact]
    public async Task R47_explaining_a_cell_of_a_run_just_made_is_not_refused_as_too_recent()
    {
        var reports = Reports(Entries().Kernel);
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        var explained = await reports.ExplainCellAsync(Cell(tb, "ACCOUNTS:1200", "CLOSING").Query, cancellationToken: Ct);

        Assert.Equal(1240.00m, explained.Amount);
    }

    [Fact]
    public async Task R48_an_explicit_known_at_within_5_seconds_of_now_or_in_the_future_is_refused()
    {
        var reports = Reports(Entries().Kernel);

        foreach (var knownAt in new[] { DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddSeconds(-2), DateTimeOffset.UtcNow.AddHours(1) })
        {
            var run = await Assert.ThrowsAsync<ReportException>(() => reports.RunAsync(StandardReports.TrialBalance, March(knownAt), Ct));
            Assert.Equal("knownAt", SingleError(run, ReportingErrors.KnownAtTooRecent).Field);

            var preview = await Assert.ThrowsAsync<ReportException>(() => reports.PreviewAsync(Pl(), March(knownAt), Ct));
            Assert.Equal("knownAt", SingleError(preview, ReportingErrors.KnownAtTooRecent).Field);

            var detail = await Assert.ThrowsAsync<ReportException>(() => reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: knownAt), Ct));
            Assert.Equal("knownAt", SingleError(detail, ReportingErrors.KnownAtTooRecent).Field);
        }

        var minuteAgo = await reports.RunAsync(StandardReports.TrialBalance, March(DateTimeOffset.UtcNow.AddMinutes(-1)), Ct);
        Assert.Equal(1240.00m, Amount(minuteAgo, "ACCOUNTS:1200", "CLOSING"));
    }

    [Fact]
    public async Task R65_a_later_page_of_the_G_L_detail_reads_at_the_first_page_s_instant()
    {
        var k = Entries();
        var reports = Reports(k.Kernel);
        var first = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), "1000", Limit: 1), Ct);
        var bank = Assert.Single(first.Accounts);
        Assert.Equal(2940.00m, bank.Closing);
        Assert.NotNull(first.Next);

        PostLate(k);

        var lines = new List<GlDetailLine>(bank.Lines);
        var after = first.Next;
        while (after is not null)
        {
            var page = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), "1000", Limit: 1, After: after), Ct);
            var account = Assert.Single(page.Accounts);
            Assert.Equal((0m, 2940.00m), (account.Opening, account.Closing));
            lines.AddRange(account.Lines);
            after = page.Next;
        }

        Assert.Equal(["CAP-1", "PAY-1", "SAL-1"], lines.Select(l => l.DocumentNo));
        Assert.Equal(2940.00m, lines[^1].Balance);
    }
}
