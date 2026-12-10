using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md invariant YE107 (#71, increment A, with the test closing command), in memory: over random
/// postings in 2025–2027 (every category, DEPT on some lines), closes of a year computed from its lines and reversals of
/// those closes (a closed year takes no posting until its close is reversed, as increment B enforces):
/// BS balances at every date; BS RESULT at D is the sum of IS RESULT over the parts up to D of the years not closed by D
/// (closed by D: its closing entry is dated on or before D); TB closing per account equals LedgerBalances with Include;
/// and IS, a TB with Exclude and the key figures' profit and loss equal the same reads on the counterfactual books that
/// had every posting but no closing entry.
/// </summary>
public sealed class YearEndReportPropertyTests
{
    private static readonly string[] Chart = [Bank, Receivables, Payables, Vat, Capital, Retained, Revenue, OtherIncome, Purchases, Salaries];
    private static readonly string[] ProfitAndLoss = [Revenue, OtherIncome, Purchases, Salaries];
    private static readonly string?[] Depts = [null, "SALES", "ADMIN"];
    private static readonly int[] Years = [2025, 2026, 2027];
    private static readonly DateOnly[] Dates = [new(2025, 6, 30), new(2025, 12, 30), new(2025, 12, 31), new(2026, 1, 1), new(2026, 8, 15), new(2026, 12, 31), new(2027, 2, 28), new(2027, 12, 31)];

    private abstract record Op;

    private sealed record PostOp(int Day, TestLine[] Lines, string Balancing, string? Dept) : Op;

    private sealed record CloseOp(int Year) : Op;

    private sealed record ReopenOp(int Year) : Op;

    private static readonly Gen<TestLine> LineGen =
        Gen.Select(Gen.OneOf(Chart), Gen.Int[-500_000, 500_000], Gen.OneOf(Depts), (account, cents, dept) => new TestLine(account, cents == 0 ? 0.01m : cents / 100m, dept));

    private static readonly Gen<Op> OpGen = Gen.Frequency(
        (6, Gen.Select(Gen.Int[0, (365 * 3) - 1], LineGen.Array[1, 3], Gen.OneOf(Chart), Gen.OneOf(Depts), (day, lines, balancing, dept) => (Op)new PostOp(day, lines, balancing, dept))),
        (2, Gen.OneOf(Years).Select(y => (Op)new CloseOp(y))),
        (1, Gen.OneOf(Years).Select(y => (Op)new ReopenOp(y))));

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static ReportResult RunSync(InMemoryKernel kernel, string code, ReportParameters parameters) => Sync(Reports(kernel).RunAsync(code, parameters, CancellationToken.None));

    private static decimal Value(ReportResult result, string row, string column) =>
        result.Rows.FirstOrDefault(r => r.Code == row) is { } found ? Assert.Single(found.Cells, c => c.Column == column).Amount ?? 0m : 0m;

    /// <summary>A kernel with the chart, 2950 and fiscal years 2025–2027; with the closing module or without (the counterfactual).</summary>
    private static InMemoryKernel Start(bool closing)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(closing ? YearEndModules() : AllModules()), new TestClock(SetupAt));
        Given(kernel, [.. Setup(withFiscalYear2025: true), Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)), new OpenFiscalYear(Fixed(26), new DateOnly(2027, 1, 1))]);
        return kernel;
    }

    /// <summary>YE10's rule over the committed lines of <paramref name="year"/>: every P&amp;L (account, slot 1) net negated, the sum to 2950.</summary>
    private static TestLine[] ClosingLines(InMemoryKernel kernel, int year)
    {
        var lines = kernel.Journal
            .Where(p => p.Entry.PostingDate.Year == year)
            .SelectMany(p => p.Entry.Lines)
            .Where(l => l.Ledger is null && ProfitAndLoss.Contains(l.Account))
            .GroupBy(l => (l.Account, l.Dimensions.Global1))
            .Select(g => new TestLine(g.Key.Account, -g.Sum(l => l.Amount.Amount), g.Key.Global1))
            .Where(l => l.Amount != 0m)
            .OrderBy(l => l.Account, StringComparer.Ordinal).ThenBy(l => l.Dept, StringComparer.Ordinal)
            .ToList();
        var sum = lines.Sum(l => l.Amount);
        if (lines.Count > 0 && sum != 0m)
        {
            lines.Add(new TestLine(Retained, -sum));
        }

        return [.. lines];
    }

    [Fact]
    public void YE107_reports_agree_balance_sheet_result_is_the_unclosed_years_and_exclude_reads_equal_the_books_without_closing_entries() =>
        Check.Sample(OpGen.Array[1, 14], ops =>
        {
            var kernel = Start(closing: true);
            var counterfactual = Start(closing: false);
            Given(kernel, TbPre());
            var holding = new Dictionary<int, TestLine[]>();
            var closed = new HashSet<int>();
            var n = 0;
            foreach (var op in ops)
            {
                switch (op)
                {
                    case PostOp post:
                    {
                        var date = new DateOnly(2025, 1, 1).AddDays(post.Day);
                        if (closed.Contains(date.Year))
                        {
                            break; // A closed year takes no posting (increment B's period rule).
                        }

                        var entry = Entry(Guid.NewGuid(), date, "P" + n++, [.. post.Lines, new TestLine(post.Balancing, -post.Lines.Sum(l => l.Amount), post.Dept)]);
                        Given(kernel, entry);
                        Given(counterfactual, entry);
                        break;
                    }

                    case CloseOp close when !closed.Contains(close.Year):
                    {
                        var lines = ClosingLines(kernel, close.Year);
                        if (lines.Length > 0)
                        {
                            Given(kernel, new TestCloseEntry(Guid.NewGuid(), new DateOnly(close.Year, 12, 31), FormattableString.Invariant($"YE{close.Year}-12"), lines));
                            holding[close.Year] = lines;
                        }

                        closed.Add(close.Year);
                        break;
                    }

                    case ReopenOp reopen when closed.Contains(reopen.Year):
                    {
                        if (holding.Remove(reopen.Year, out var lines))
                        {
                            Given(kernel, new TestCloseEntry(Guid.NewGuid(), new DateOnly(reopen.Year, 12, 31), FormattableString.Invariant($"YE{reopen.Year}-12"), lines, Reverse: true));
                        }

                        closed.Remove(reopen.Year);
                        break;
                    }
                }
            }

            foreach (var date in Dates)
            {
                var bs = RunSync(kernel, StandardReports.BalanceSheet, Period(null, date));
                Assert.Empty(bs.Checks.UnbalancedColumns);

                // BS RESULT at D = IS RESULT over the parts up to D of the years not closed by D.
                var expected = 0m;
                foreach (var year in Years.Where(y => new DateOnly(y, 1, 1) <= date))
                {
                    var end = new DateOnly(year, 12, 31);
                    if (holding.ContainsKey(year) && end <= date)
                    {
                        continue;
                    }

                    expected += Value(RunSync(kernel, StandardReports.IncomeStatement, Period(new DateOnly(year, 1, 1), date < end ? date : end)), "RESULT", "PERIOD");
                }

                Assert.Equal(expected, Value(bs, "RESULT", "BALANCE"));

                // TB closing per account = LedgerBalances(Include) summed per account.
                var tb = RunSync(kernel, StandardReports.TrialBalance, Period(new DateOnly(date.Year, 1, 1), date));
                var ledger = Sync(kernel.ReadCommittedAsync(TestContexts.Default, r => r.LedgerBalances(new DateOnly(2025, 1, 1), date, ClosingEntries.Include), CancellationToken.None)).Rows
                    .GroupBy(r => r.Account).ToDictionary(g => g.Key, g => g.Sum(r => r.Net));
                foreach (var account in Chart)
                {
                    Assert.Equal(ledger.GetValueOrDefault(account), Value(tb, "ACCOUNTS:" + account, "CLOSING"));
                }

                // Exclude reads equal the books without closing entries.
                var from = new DateOnly(date.Year, date.Month, 1);
                AssertRows(RunSync(kernel, StandardReports.IncomeStatement, Period(from, date)), Rows(RunSync(counterfactual, StandardReports.IncomeStatement, Period(from, date))));
                AssertRows(RunSync(kernel, "TBPRE", Period(from, date)), Rows(RunSync(counterfactual, StandardReports.TrialBalance, Period(from, date))));
                var figures = Sync(KeyFigures(kernel, date)).ProfitAndLoss!;
                var plain = Sync(KeyFigures(counterfactual, date)).ProfitAndLoss!;
                Assert.Equal(Text(plain.Month), Text(figures.Month));
                Assert.Equal(Text(plain.YearToDate), Text(figures.YearToDate));
            }
        }, iter: 25, threads: 1);

    private static Task<KeyFigures> KeyFigures(InMemoryKernel kernel, DateOnly asOf) =>
        new KeyFiguresService(kernel.Catalog, new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = asOf }).ReadAsync(new KeyFiguresRequest(asOf), CancellationToken.None);

    private static string Text(PeriodFigures? p) => p is null ? "none" : FormattableString.Invariant($"{p.From}..{p.To}: {p.Revenue} {p.Expenses} {p.Profit}");
}
