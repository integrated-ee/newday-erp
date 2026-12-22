using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// SR122 and SR126 of docs/specs/standard-reports.md over random books (CsCheck, in memory, no country pack): sales (some in
/// another currency, some at a rate the monthly return does not declare) and purchases, late ones among both; credit memos;
/// entries on the tax accounts that no document carries, with a tax date up to two years after their posting date; filings
/// of three returns by hand and through a channel, their answers and amendments; and closed accounting periods, which move
/// a settlement or its reversal into a later month. A random return is then read over a random range, and every figure is
/// checked twice: against the reads the spec names (<c>get_tax_period</c>, the trial balance) and against an oracle
/// computed here from the journal lines.
/// </summary>
/// <remarks>
/// Every run also holds <see cref="Anchors"/>, so the cases the invariants are about (decision 9's lines outside a period's
/// own year, a settlement outside its period, a reversed settlement, a filed month with a late sale) are in every run, not
/// only when the mix reaches them.
/// </remarks>
public sealed class RangeReconciliationPropertyTests
{
    private static readonly DateOnly FirstPosting = Day(1, 5);

    private static readonly decimal[] Nets = [0.02m, 0.10m, 1.02m, 99.99m, 100.00m, 1234.56m];

    private static readonly decimal[] Strays = [0.01m, -0.01m, 5.00m, -7.77m, 120.00m];

    private static readonly string[] TaxAccounts = [OutputTax, SelfAssessedTax, InputTax];

    private static readonly TaxFilingOutcome[] Outcomes = [TaxFilingOutcome.Accepted, TaxFilingOutcome.Rejected, TaxFilingOutcome.Failed];

    private static readonly Gen<Command> SaleGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 290], Gen.Int[0, 45], Gen.OneOf(Nets), Gen.OneOf(Standard, Standard, Standard, High), Gen.Int[0, 4], (id, day, back, net, category, currency) =>
            (Command)(Sold(FirstPosting.AddDays(day), net, FirstPosting.AddDays(Math.Max(0, day - back)), category, id) with { Currency = currency == 0 ? "USD" : null }));

    private static readonly Gen<Command> PurchaseGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 290], Gen.Int[0, 45], Gen.OneOf(Nets), Gen.Int[1, 60], Gen.OneOf(Standard, Standard, SelfAssessed), (id, day, back, net, no, category) =>
            (Command)BoughtFrom(FirstPosting.AddDays(day), net, FormattableString.Invariant($"P-{no}"), FirstPosting.AddDays(Math.Max(0, day - back)), category, id));

    private static readonly Gen<Command> CreditGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Int[1, 6], Gen.Int[0, 290], (id, sales, no, day) => sales
            ? (Command)new PostSalesCreditMemo(id, FormattableString.Invariant($"SI-{no}"), FirstPosting.AddDays(day))
            : new PostPurchaseCreditMemo(id, FormattableString.Invariant($"PI-{no}"), FirstPosting.AddDays(day)));

    /// <summary>An entry of 2025 or 2026 on a tax account, half of them with a tax date in 2026.</summary>
    private static readonly Gen<Command> EntryGen =
        Gen.Select(Gen.Guid, Gen.Int[0, 700], Gen.OneOf(TaxAccounts), Gen.OneOf(Strays), Gen.Bool, Gen.Int[0, 330], (id, posted, account, amount, dated, tax) =>
            (Command)Entry(Day(1, 1, 2025).AddDays(posted), account, amount, dated ? Day(1, 15).AddDays(tax) : null, id: id));

    /// <summary>
    /// The first steps of a period's life: its filing, sometimes the closing of the month it settles in, the channel's answer
    /// (refused by hand-filed ones), a late sale (sometimes before that answer), the amendment and the answer to that.
    /// </summary>
    private static readonly Gen<Command[]> FilingGen =
        Gen.Select(Gen.Guid.Array[6], Gen.OneOf(Monthly, Monthly, Versioned, Quarterly), Gen.Int[0, 9], Gen.Int[0, 3], Gen.OneOf(Outcomes).Array[2], Gen.Int[1, 6], (ids, code, period, how, outcomes, steps) =>
        {
            var start = code == Quarterly ? Day(1, 1).AddMonths(period % 3 * 3) : Day(1, 1).AddMonths(period);
            var end = EndOf(code, start);
            var channel = how == 0 ? null : Wire;
            Command Answer(int filing) => new RecordTaxFilingResult(
                ids[filing], code, start, filing, outcomes[filing - 1], outcomes[filing - 1] == TaxFilingOutcome.Accepted ? "R-1" : null, outcomes[filing - 1] == TaxFilingOutcome.Accepted ? null : ["x"]);
            Command late = Sold(end.AddDays(9), 77.70m, end.AddDays(-9), id: ids[4]);
            Command[] life =
            [
                new FileTaxReturn(ids[0], code, start, channel),
                .. how == 1 ? new Command[] { new ClosePeriod(ids[3], new DateOnly(end.Year, end.Month, 1)) } : [],
                .. how == 2 ? new[] { late, Answer(1) } : [Answer(1), late],
                new AmendTaxReturn(ids[5], code, start, channel),
                Answer(2),
            ];
            return life[..Math.Min(steps, life.Length)];
        });

    private static readonly Gen<Command> CloseGen = Gen.Select(Gen.Guid, Gen.Int[0, 9], (id, month) => (Command)new ClosePeriod(id, Day(1, 1).AddMonths(month)));

    private static readonly Gen<Command[]> StepGen =
        Gen.Frequency((15, Gen.Frequency((6, SaleGen), (4, PurchaseGen), (1, CreditGen), (4, EntryGen), (1, CloseGen)).Select(c => new[] { c })), (4, FilingGen));

    /// <summary>
    /// A read: the return, its periods (by index from the definition's first), and how many days before the first period's
    /// start and after the last one's the range runs, never as far as another period's first day.
    /// </summary>
    private sealed record Read(string ReturnCode, DateOnly[] Starts, DateOnly From, DateOnly To)
    {
        public DateOnly First => Starts[0];

        public DateOnly LastDay => EndOf(ReturnCode, Starts[^1]);
    }

    private static DateOnly EndOf(string returnCode, DateOnly start) => start.AddMonths(returnCode == Quarterly ? 3 : 1).AddDays(-1);

    private static readonly Gen<Read> ReadGen =
        Gen.Select(Gen.OneOf(Monthly, Monthly, Versioned, Quarterly), Gen.Int[0, 7], Gen.Int[1, 8], Gen.Int[0, 27], Gen.Int[0, 27], (code, skip, count, before, after) =>
        {
            var (first, months) = code switch
            {
                Quarterly => (Day(1, 1), 3),
                Monthly => (Day(3, 1), 1),
                _ => (Day(1, 1), 1),
            };
            DateOnly[] starts = [.. Enumerable.Range(skip, count).Select(i => first.AddMonths(i * months))];
            return new Read(code, starts, starts[0].AddDays(-before), starts[^1].AddDays(after));
        });

    /// <summary>What every run holds besides its random commands.</summary>
    private static Command[] Anchors() =>
    [
        new CreateCurrency(Id(), "USD", "US dollar", 2),
        new SetExchangeRate(Id(), "USD", Day(1, 1, 2025), 0.92m),
        OutputEntry(Day(3, 20, 2025), 1000m, Day(5, 10)), // in the scan of a range from March, but posted more than a year before May
        OutputEntry(Day(6, 20, 2025), 2000m, Day(5, 10)), // within May's year
        OutputEntry(Day(11, 20), 4000m, Day(4, 10)), // posted long after the month it is dated in
        Sold(Day(1, 10), 100m),
        File(Versioned, Day(1, 1), Wire), // settled on 31 January
        Sold(Day(2, 10), 100m),
        new ClosePeriod(Id(), Day(1, 1)),
        new ClosePeriod(Id(), Day(2, 1)),
        new RecordTaxFilingResult(Id(), Versioned, Day(1, 1), 1, TaxFilingOutcome.Rejected, null, ["x"]), // reversed on 1 March
        File(Versioned, Day(2, 1)), // settled on 1 March, February being closed
        Sold(Day(3, 10), 200m),
        File(Monthly, Day(3, 1), Wire),
        new RecordTaxFilingResult(Id(), Monthly, Day(3, 1), 1, TaxFilingOutcome.Rejected, null, ["x"]), // settled and reversed on 31 March
        Sold(Day(6, 10), 300m),
        File(Monthly, Day(6, 1)),
        Sold(Day(7, 9), 77.70m, Day(6, 21)), // late for June, which therefore needs an amendment
    ];

    [Fact]
    public void SR122_SR126_every_figure_ties_to_the_accounts_the_period_pages_and_the_journal_and_a_replay_gives_the_same()
    {
        Gen.Select(StepGen.Array[4, 28], ReadGen).Sample(
            (steps, read) =>
            {
                var kernel = Wait(KernelAsync(Anchors()));
                foreach (var command in steps.SelectMany(c => c))
                {
                    // A refused command changes nothing (a duplicate, a closed period, nothing to amend): the rest go on.
                    _ = kernel.Execute(ContextOf(command, Company), CommandPlan.Of(command));
                }

                Check(kernel, read);
            },
            iter: 60,
            threads: 1,
            print: run => $"{Json(run.Item2)}\n{string.Join("\n", run.Item1.SelectMany(c => c).Select(c => $"{ContractNameAttribute.Of(c.GetType())} {Json(c)}"))}");
    }

    private static T Wait<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>One line on a tax account: when it was posted, the tax date it counts by, and whether a tax return settled with it.</summary>
    private sealed record Line(string Account, decimal Amount, DateOnly Posted, DateOnly Tax, bool Settlement);

    private static readonly string[] SettlementNumbers = [Monthly + "-", Versioned + "-", Quarterly + "-"];

    private static void Check(InMemoryKernel kernel, Read read)
    {
        var before = (kernel.Log.Count, StatesJson(kernel));
        var reader = Reader(kernel);
        var report = Wait(reader.ReconciliationAsync(read.ReturnCode, read.From, read.To, Ct));

        // [INVARIANT] The range holds exactly its periods.
        Assert.Equal(read.Starts, Starts(report));

        // [INVARIANT] Each period's figures equal get_tax_period's.
        TaxPeriodDetail[] pages = [.. read.Starts.Select(start => Wait(reader.PeriodAsync(read.ReturnCode, start, Ct)))];
        Assert.Equal(pages.SelectMany(Rendered.Of), report.Periods.SelectMany(Rendered.Of));

        // Only the tax returns module numbers an entry {return}-{month}-{filing}: the documents and entries here do not.
        Line[] lines =
        [
            .. kernel.Journal.SelectMany(e => e.Entry.Lines.Select(l => new Line(
                l.Account, l.Amount.Amount, e.Entry.PostingDate, l.TaxDate ?? e.Entry.PostingDate,
                SettlementNumbers.Any(n => e.Entry.DocumentNo?.StartsWith(n, StringComparison.Ordinal) == true)))),
        ];
        var trialBalance = Wait(new ReportService(Scope(kernel, Today)).RunAsync(StandardReports.TrialBalance, new ReportParameters(read.First, read.LastDay), Ct));

        Assert.Equal([Out, In], report.Accounts.Select(a => a.Code));
        Assert.Equal([Out, In], report.Totals.Select(t => t.Code));
        foreach (var (check, accounts, sign) in new[] { (Out, new[] { OutputTax, SelfAssessedTax }, -1m), (In, [InputTax], 1m) })
        {
            var row = AccountsOf(report, check);
            var total = TotalOf(report, check);
            var checks = read.Starts.Select(start => Row(report, start, check)).ToArray();
            decimal Sum(Func<Line, bool> counts) => sign * lines.Where(l => accounts.Contains(l.Account) && counts(l)).Sum(l => l.Amount);
            decimal Balance(string column) => sign * trialBalance.Rows.Where(r => accounts.Contains(r.Account)).Sum(r => r.Cells.Single(c => c.Column == column).Amount!.Value);

            Assert.Equal((string.Join(",", accounts), sign), (string.Join(",", row.Accounts), row.Sign));

            // [INVARIANT] Opening + movement + settlements = closing; opening and closing are the trial balance's.
            Assert.Equal(row.Closing, row.Opening + row.Movement + row.Settlements);
            Assert.Equal((Balance("OPENING"), Balance("CLOSING")), (row.Opening, row.Closing));

            // The oracle: the same figures from the journal lines.
            bool InRange(Line l) => l.Posted >= read.First && l.Posted <= read.LastDay;
            Assert.Equal(
                (Sum(l => l.Posted < read.First), Sum(l => !l.Settlement && InRange(l)), Sum(l => l.Settlement && InRange(l)), Sum(l => l.Posted <= read.LastDay)),
                (row.Opening, row.Movement!.Value, row.Settlements!.Value, row.Closing));
            foreach (var (start, period) in read.Starts.Zip(checks))
            {
                var end = EndOf(read.ReturnCode, start);
                Assert.Equal(Sum(l => !l.Settlement && l.Posted >= start.AddYears(-1) && l.Tax >= start && l.Tax <= end), period.Ledger);
                Assert.Equal((period.Declared - period.Booked, period.Ledger - period.Booked), (period.BoxDifference, period.LedgerDifference));
                Assert.Equal(Math.Abs(period.BoxDifference) <= period.Allowance && period.Ledger == period.Booked, period.Reconciles);
            }

            // [INVARIANT] The totals are the periods' sums; the ledger total is the sum of their ledger figures.
            Assert.Equal(
                (checks.Sum(c => c.Declared), checks.Sum(c => c.Filed ?? 0m), checks.Sum(c => c.Booked), checks.Sum(c => c.Ledger)),
                (total.Declared, total.Filed, total.Booked, total.Ledger));
            Assert.Equal((total.Ledger, row.Movement - total.Ledger), (row.Ledger, row.TaxDateDifference));
        }

        // [INVARIANT] A period without a counting filing, and only such a period, is open and has nothing filed.
        Assert.All(report.Periods, p => Assert.All(p.Checks, c => Assert.Equal(p.Status == TaxPeriodStatus.Open, c.Filed is null)));

        // [INVARIANT] SRE9: the report reconciles when every check of every period does and no filed period needs an amendment.
        // Each period that needs one has its warning, and there is no other: the ledger was read, and there are checks.
        string[] verdict = [Rendered.Reconciles(report.Reconciles), .. report.Warnings.Select(Rendered.Of)];
        Assert.Equal(ReportOracle.Verdict(pages), verdict);
        Assert.Equal(ReportOracle.AmendmentDetails(read.ReturnCode, pages), report.Warnings.Select(Rendered.Details));

        // [INVARIANT] SR126: the same result twice, and over the books a replay of the log rebuilds. Reads write nothing.
        Assert.Equal(Json(report), Json(Wait(reader.ReconciliationAsync(read.ReturnCode, read.From, read.To, Ct))));
        Assert.Equal(Json(report), Json(Wait(Reader(kernel.Replay()).ReconciliationAsync(read.ReturnCode, read.From, read.To, Ct))));
        Assert.Equal(before, (kernel.Log.Count, StatesJson(kernel)));
    }
}
