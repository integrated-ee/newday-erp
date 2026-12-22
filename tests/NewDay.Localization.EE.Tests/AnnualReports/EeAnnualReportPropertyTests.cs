using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;
using NewDay.Modules.Reporting.Tests;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// The invariants of docs/specs/annual-report.md that increment B touches (AR100-AR102, AR104), over random balanced books
/// on the EE chart with the default mapping: the Estonian definition, not the core's test definition.
/// </summary>
public sealed class EeAnnualReportPropertyTests
{
    /// <summary>Every account of the EE chart but 2990 (the year-end result) and the stock accounts a module keeps.</summary>
    private static readonly string[] Accounts =
    [
        "1000", "1020", "1210", "1300", "1350", "1400", "1700", "1790", "2000", "2200", "2300", "2420", "2430", "2440", "2450", "2460", "2500", "2800", "2850", "2900",
        "3000", "3100", "3500", "3510", "3520", "4000", "4100", "4200", "4210", "4300", "4400", "4500", "4510", "4520", "4800", "4900",
    ];

    private static readonly Gen<(int Day, TestLine[] Lines)> Posting =
        Gen.Select(
            Gen.Int[0, 364],
            Gen.Select(Gen.OneOf(Accounts), Gen.Int[-500_000, 500_000], (account, cents) => new TestLine(account, cents == 0 ? 0.01m : cents / 100m)).Array[1, 4],
            Gen.OneOf(Accounts),
            (day, lines, balancing) =>
            {
                var sum = lines.Sum(l => l.Amount);
                return (day, sum == 0 ? lines : [.. lines, new TestLine(balancing, -sum)]);
            });

    [Fact]
    public void AR100_AR102_random_books_balance_reach_their_default_lines_and_closing_changes_nothing()
    {
        // [INVARIANT] AR102, AR104: no error, both checks hold, every line is the exact sum of its accounts' cents.
        // [INVARIANT] AR100, AR101: the file is the same twice and after year-end.close.
        Posting.Array[1, 8].Sample(books =>
        {
            var kernel = NewCompany();
            // A sale first, so the close always has a result to move.
            Run(kernel, Entry(D(1, 1), "FIRST", new("1020", 0.07m), new("3000", -0.07m)));
            Run(kernel, [.. books.Select((b, i) => (Command)Entry(Y2026.AddDays(b.Day), $"R-{i}", b.Lines))]);
            var nets = books.SelectMany(b => b.Lines).Append(new TestLine("1020", 0.07m)).Append(new TestLine("3000", -0.07m))
                .GroupBy(l => l.Account, StringComparer.Ordinal)
                .ToDictionary(g => int.Parse(g.Key, System.Globalization.CultureInfo.InvariantCulture), g => g.Sum(l => l.Amount));
            var mapped = nets.GroupBy(n => EeAnnualReportTable.DefaultLine(n.Key)!, StringComparer.Ordinal)
                .ToDictionary(g => g.Key, g => g.Sum(n => n.Value) * (EeAnnualReportTable.Row(g.Key).Sign == AnnualReportSign.Debit ? 1 : -1), StringComparer.Ordinal);

            var open = Report(kernel).GetAwaiter().GetResult();

            Assert.Empty(Codes(open.Errors));
            AssertColumn(open, mapped);
            Assert.Equal(Current(open, "ASSETS"), Current(open, "LIAB_EQUITY"));
            Assert.Equal(Current(open, "YEAR_RESULT"), Current(open, "PROFIT"));
            Assert.Equal(ExpectedFacts(mapped), Facts(open.File!.Content));
            Assert.Equal(open.File, Report(kernel).GetAwaiter().GetResult().File);

            Close2026(kernel);
            Assert.Equal(open.File, Report(kernel).GetAwaiter().GetResult().File);
        }, iter: 20);
    }
}
