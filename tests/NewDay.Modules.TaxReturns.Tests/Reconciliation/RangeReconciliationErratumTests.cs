using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// The points the erratum of 22 Dec 2026 to docs/specs/standard-reports.md settles for the VAT reconciliation over a range:
/// where the range starts, what <c>from</c> and <c>to</c> answer, a range without a period, the cap the period page shares,
/// the one read of the journal and the field of an invalid range. The dates of a REST call are in
/// <c>VatReconciliationRequestTests</c> (host tests), the snapshot under a concurrent posting in
/// <see cref="RangeReconciliationSnapshotPostgresTests"/>.
/// </summary>
public sealed class RangeReconciliationErratumTests
{
    private static readonly DateOnly March = Day(3, 1);

    private static readonly DateOnly April = Day(4, 1);

    private static readonly DateOnly May = Day(5, 1);

    // ---- 1. The first period -------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_range_starts_at_the_definitions_first_period_also_when_the_company_files_from_a_later_one()
    {
        // The company files TMON from May; the definition is valid from March. The period list hides March and April, but
        // the range has them, open, as their own pages show them.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), Sold(Day(5, 10), 100m), new SetTaxFirstPeriod(Id(), Monthly, May));

        var report = await ReadAsync(kernel, Monthly, Day(1, 1), May);

        Assert.Equal(May, (await Reader(kernel).PeriodsAsync(Ct)).Where(p => p.ReturnCode == Monthly).Min(p => p.Start));
        Assert.Equal([March, April, May], Starts(report));
        Assert.All(report.Periods, p => Assert.Equal(TaxPeriodStatus.Open, p.Status));
        Assert.Equal(Rendered.Check(Out, 240m, null, 240m, 240m, 0m, 0m, 0.01m, true), Rendered.Of(Row(report, March, Out)));
        Assert.Equal(await PagesAsync(Reader(kernel), report), report.Periods.SelectMany(Rendered.Of));
    }

    // ---- 2. From and to ------------------------------------------------------------------------------------------------

    [Fact]
    public async Task From_and_to_answer_what_was_asked_not_the_periods_bounds()
    {
        var report = await ReadAsync(await KernelAsync(), Monthly, Day(3, 15), Day(5, 20));

        Assert.Equal([April, May], Starts(report));
        Assert.Equal((Day(3, 15), Day(5, 20)), (report.From, report.To));
    }

    // ---- 3. No period in the range -------------------------------------------------------------------------------------

    [Fact]
    public async Task A_range_without_a_period_answers_empty_lists_and_reads_no_journal()
    {
        // The books have lines on the tax accounts and the cap is 0, so any scan would warn.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), OutputEntry(Day(3, 20), 5m));
        var journal = new BatchesOnly(kernel.Explainer());

        var report = await new TaxReturnReader(kernel.Catalog, Scope(kernel, Today, explain: journal), new TaxReturnReadOptions { MaxLedgerLines = 0 })
            .ReconciliationAsync(Monthly, Day(3, 2), Day(3, 31), Ct);

        Assert.Equal([Rendered.Reconciles(false), Rendered.NoPeriod], Rendered.Of(report)); // SRE9
        Assert.Equal((Monthly, Day(3, 2), Day(3, 31)), (report.ReturnCode, report.From, report.To));
        Assert.Equal("Test return TMON", report.ReturnLabels["en"]);
        Assert.Empty(journal.Batches);
    }

    // ---- 4. The cap ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task The_cap_of_the_options_is_the_period_pages_too()
    {
        // Two lines on the checks' accounts from a year before March: the sale's tax and the entry's.
        var kernel = await KernelAsync(Sold(Day(3, 10), 1000m), OutputEntry(Day(3, 20), 5m));
        Task<TaxPeriodDetail> Page(int cap) => Reader(kernel, new TaxReturnReadOptions { MaxLedgerLines = cap }).PeriodAsync(Monthly, March, Ct);

        var atTheCap = await Page(2);
        var overTheCap = await Page(1);

        Assert.Equal([(true, 245m), (true, 0m)], atTheCap.Preview.Reconciliation.Select(c => (c.LedgerKnown, c.Ledger)));
        Assert.Equal(["vat.reconciliation-ledger-differs"], atTheCap.Preview.Warnings.Select(w => w.Code));
        Assert.Equal([false, false], overTheCap.Preview.Reconciliation.Select(c => c.LedgerKnown));
        Assert.Equal(["vat.reconciliation-unavailable"], overTheCap.Preview.Warnings.Select(w => w.Code));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(int.MaxValue)] // the range asks for one line more than the cap
    public void A_cap_that_no_scan_can_keep_is_refused(int cap) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TaxReturnReadOptions { MaxLedgerLines = cap });

    // ---- 6. One read of the journal ------------------------------------------------------------------------------------

    /// <summary>
    /// An explain service that reads the journal in batches only, and keeps each: every other read of the interface fails
    /// the test (their defaults explain, or are not supported), for it would be another snapshot.
    /// </summary>
    private sealed class BatchesOnly(IExplainService inner) : IExplainService
    {
        public List<JournalReadBatch> Batches { get; } = [];

        public Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The reconciliation reads the journal outside its batch.");

        public Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default)
        {
            Batches.Add(batch);
            return inner.ReadJournalBatchAsync(context, batch, cancellationToken);
        }
    }

    [Fact]
    public async Task The_balances_and_all_the_lines_are_one_batch_of_the_cap_and_one_more_line()
    {
        // 600 lines are more than a page of the module's other scans, and no later page follows.
        var kernel = await KernelAsync(
            new PostLedgerEntry(Id(), Day(3, 5), "X-1", "Cents", [.. Enumerable.Range(0, 600).Select(_ => new LedgerLine(OutputTax, -0.01m)), new LedgerLine(Bank, 6m)]));
        var journal = new BatchesOnly(kernel.Explainer());

        var report = await new TaxReturnReader(kernel.Catalog, Scope(kernel, Today, explain: journal), new TaxReturnReadOptions { MaxLedgerLines = 600 })
            .ReconciliationAsync(Monthly, March, Day(5, 31), Ct);

        var batch = Assert.Single(journal.Batches);
        Assert.Equal([(null, Day(2, 28)), (null, Day(5, 31))], batch.Totals.Select(t => (t.From, t.To)));
        var lines = Assert.IsType<JournalLinePage>(batch.Lines);
        Assert.Equal((Day(3, 1, 2025), null, 601, null), (lines.Query.From, lines.Query.To, lines.Limit, lines.After));
        Assert.All([.. batch.Totals, lines.Query], q => Assert.Equal([InputTax, OutputTax, SelfAssessedTax], (q.Accounts ?? []).Order(StringComparer.Ordinal)));
        Assert.Equal((6m, 6m, 6m), (Row(report, March, Out).Ledger, AccountsOf(report, Out).Movement, AccountsOf(report, Out).Closing));
        Assert.Empty(report.Warnings);
    }

    // ---- 8. The field of an invalid range --------------------------------------------------------------------------------

    [Theory]
    [InlineData(1898, 1, 1, 1899, 12, 31)] // both before 1900
    [InlineData(2026, 4, 1, 1899, 12, 31)] // to before 1900, so also before from
    public async Task An_invalid_range_names_from_also_when_to_is_before_1900(int fromYear, int fromMonth, int fromDay, int toYear, int toMonth, int toDay)
    {
        var kernel = await KernelAsync();

        var error = await RefusedAsync(() => ReadAsync(kernel, Monthly, new DateOnly(fromYear, fromMonth, fromDay), new DateOnly(toYear, toMonth, toDay)));

        Assert.Equal(("vat.reconciliation-range-invalid", "from", "reconciliation-range"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public async Task An_unknown_return_is_refused_before_the_range_is_looked_at()
    {
        var kernel = await KernelAsync();

        var error = await RefusedAsync(() => ReadAsync(kernel, "NOPE", April, March));

        Assert.Equal("vat.return-unknown", error.Code);
    }

    [Fact]
    public async Task The_calendars_last_year_answers_the_periods_whose_end_it_can_name()
    {
        // December 9999 ends on the last day there is, which is counted back from a day that is not: left out, not a failure.
        var report = await ReadAsync(await KernelAsync(Sold(Day(3, 10), 1000m)), Monthly, Day(1, 1, 9999), DateOnly.MaxValue);

        Assert.Equal((11, Day(11, 1, 9999), Day(11, 30, 9999)), (report.Periods.Count, report.Periods[^1].Start, report.Periods[^1].End));
        Assert.Equal((240m, 0m, 240m), (AccountsOf(report, Out).Opening, AccountsOf(report, Out).Movement, AccountsOf(report, Out).Closing));
    }
}
