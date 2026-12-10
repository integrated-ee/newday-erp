using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md YE96 (#71, increment A) in memory, as BP20: BP20's ten years (2026–2035), each closed on
/// 31 Dec by test.close (ten closing entries). TB December 2035 with Include and with TBPRE's Exclude, and IS 2035 year to
/// date, equal a reference that sums every line filtered by the mode, and each read touches at most 2 × 120 projection
/// rows per key (the closing row is one more per key a year) and no journal entry beyond its position: the whole
/// months come from the projection in either mode. The buffers on PostgreSQL are ClosingReadCostTests' (BP19's way).
/// </summary>
public sealed class YearEndReportCostTests
{
    private const int PositionSlack = 16;

    /// <summary>The keys of the ten years: (1000), (3000, SALES), (4100, ADMIN), (2950).</summary>
    private const int Keys = 4;

    private sealed record Line(DateOnly Date, bool Closing, TestLine TestLine);

    private sealed record TenYears(InMemoryKernel Kernel, TestClock Clock, IReadOnlyList<Line> Lines);

    /// <summary>
    /// The framework chart, 2950, fiscal years 2026–2035; every month 5th Bank +1000.00 / Revenue −1000.00 (SALES), 20th
    /// Salaries +300.00 (ADMIN) / Bank −300.00; every 31 Dec test.close: 3000 +12 000.00 (SALES), 4100 −3600.00 (ADMIN),
    /// 2950 −8400.00.
    /// </summary>
    private static TenYears Build()
    {
        var clock = new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(YearEndModules()), clock);
        var lines = new List<Line>();
        void Commit(Command command)
        {
            clock.Now = clock.Now.AddMinutes(1);
            Given(kernel, command);
        }

        foreach (var command in Setup())
        {
            Commit(command);
        }

        Commit(Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)));
        for (var year = 2027; year <= 2035; year++)
        {
            Commit(new OpenFiscalYear(Fixed(9000 + year), new DateOnly(year, 1, 1)));
        }

        var n = 0;
        for (var year = 2026; year <= 2035; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                TestLine[] sale = [new(Bank, 1000m), new(Revenue, -1000m, Dept: "SALES")];
                TestLine[] pay = [new(Salaries, 300m, Dept: "ADMIN"), new(Bank, -300m)];
                Commit(Entry(Fixed(20_000 + n++), D(month, 5, year), FormattableString.Invariant($"S{year}{month:00}"), sale));
                Commit(Entry(Fixed(20_000 + n++), D(month, 20, year), FormattableString.Invariant($"P{year}{month:00}"), pay));
                lines.AddRange(sale.Select(l => new Line(D(month, 5, year), false, l)));
                lines.AddRange(pay.Select(l => new Line(D(month, 20, year), false, l)));
            }

            TestLine[] close = [new(Revenue, 12_000m, Dept: "SALES"), new(Salaries, -3600m, Dept: "ADMIN"), new(Retained, -8400m)];
            Commit(new TestCloseEntry(Fixed(30_000 + year), D(12, 31, year), FormattableString.Invariant($"YE{year}-12"), close));
            lines.AddRange(close.Select(l => new Line(D(12, 31, year), true, l)));
        }

        clock.Now = clock.Now.AddHours(1);
        return new TenYears(kernel, clock, lines);
    }

    private static decimal Sum(IReadOnlyList<Line> lines, string account, DateOnly? from, DateOnly to, ClosingEntries mode, int side = 0) =>
        lines.Where(l => (from is null || l.Date >= from) && l.Date <= to && l.TestLine.Account == account
                && (mode == ClosingEntries.Include || (mode == ClosingEntries.Exclude ? !l.Closing : l.Closing))
                && (side == 0 || Math.Sign(l.TestLine.Amount) == side))
            .Sum(l => l.TestLine.Amount);

    private static (ReportService Reports, CountingKernelHistory Counting) Counted(TenYears books)
    {
        var counting = new CountingKernelHistory(books.Kernel);
        var scope = new ReadScope(Tenant, Company, books.Kernel, books.Kernel, new ExplainService(books.Kernel.Catalog, counting)) { Today = D(12, 31, 2035) };
        return (new ReportService(scope, books.Clock), counting);
    }

    private static void AssertBounded(CountingKernelHistory counting, int queries, string what)
    {
        Assert.True(counting.ProjectionRows <= queries * 2 * 120 * Keys, $"{what} read {counting.ProjectionRows} projection rows; at most {queries * 2 * 120 * Keys}.");
        Assert.True(counting.EntriesRead.Count <= PositionSlack, $"{what} read {counting.EntriesRead.Count} journal entries; a run over whole months reads at most {PositionSlack} (its position).");
    }

    [Fact]
    public async Task YE96_ten_closed_years_give_the_line_sums_in_both_modes_from_projection_rows_not_history()
    {
        // [SCENARIO] YE96: TB December 2035 (Include and TBPRE's Exclude) and IS 2035 YTD over ten closed years equal the
        // line sums filtered by the mode; each read stays within 2 × 120 rows per key and reads no journal entry beyond
        // its position. Include: 3000 opening −11 000.00, closing 0; Exclude: 3000 closing −120 000.00, 2950 no row.
        var books = Build();
        Given(books.Kernel, TbPre());
        var (reports, counting) = Counted(books);
        var december = Period(D(12, 1, 2035), D(12, 31, 2035));

        counting.Reset();
        var tb = await reports.RunAsync(StandardReports.TrialBalance, december, Ct);
        AssertBounded(counting, 3, "TB December 2035");
        counting.Reset();
        var pre = await reports.RunAsync("TBPRE", december, Ct);
        AssertBounded(counting, 3, "TBPRE December 2035");
        counting.Reset();
        var income = await reports.RunAsync(StandardReports.IncomeStatement, december, Ct);
        AssertBounded(counting, 2, "IS December 2035");

        foreach (var (result, mode) in new[] { (tb, ClosingEntries.Include), (pre, ClosingEntries.Exclude) })
        {
            foreach (var account in new[] { Bank, Revenue, Salaries, Retained })
            {
                var row = "ACCOUNTS:" + account;
                var closing = Sum(books.Lines, account, null, D(12, 31, 2035), mode);
                Assert.Equal(closing, result.Rows.Any(r => r.Code == row) ? Amount(result, row, "CLOSING") : 0m);
                if (result.Rows.Any(r => r.Code == row))
                {
                    Assert.Equal(Sum(books.Lines, account, null, D(11, 30, 2035), mode), Amount(result, row, "OPENING"));
                    Assert.Equal(Sum(books.Lines, account, D(12, 1, 2035), D(12, 31, 2035), mode, 1), Amount(result, row, "DEBIT"));
                    Assert.Equal(-Sum(books.Lines, account, D(12, 1, 2035), D(12, 31, 2035), mode, -1), Amount(result, row, "CREDIT"));
                }
            }
        }

        Assert.Equal((-11_000m, 0m), (Amount(tb, "ACCOUNTS:3000", "OPENING")!.Value, Amount(tb, "ACCOUNTS:3000", "CLOSING")!.Value));
        Assert.Equal(-84_000m, Amount(tb, "ACCOUNTS:2950", "CLOSING"));
        Assert.Equal((-119_000m, -120_000m), (Amount(pre, "ACCOUNTS:3000", "OPENING")!.Value, Amount(pre, "ACCOUNTS:3000", "CLOSING")!.Value));
        Assert.False(pre.Rows.Any(r => r.Code == "ACCOUNTS:2950"), "Before closing, 2950 has no line.");
        Assert.Equal((1000m, 12_000m), (Amount(income, "INCOME:3000", "PERIOD")!.Value, Amount(income, "INCOME:3000", "YTD")!.Value));
        Assert.Equal((300m, 3600m), (Amount(income, "EXPENSES:4100", "PERIOD")!.Value, Amount(income, "EXPENSES:4100", "YTD")!.Value));
        Assert.Equal(8400m, Amount(income, "RESULT", "YTD"));
    }
}
