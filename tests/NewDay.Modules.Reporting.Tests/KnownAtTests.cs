using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 3 (R40–R44): the second time axis. E1–E5 commit on 1 May 09:01–09:05;
/// on 10 May the reversal of E2 (12:00) and the corrected E2b (12:01) post back into March.
/// </summary>
public sealed class KnownAtTests
{
    private static readonly DateTimeOffset MayFirstTen = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task R40_March_as_known_on_1_May_is_the_original_trial_balance()
    {
        var kernel = WithCorrection();
        var tb = await Run(kernel, StandardReports.TrialBalance, March(MayFirstTen));

        AssertRows(
            tb,
            ("ACCOUNTS:1000", A(2500.00m, 0m, 0m, 0m, 2500.00m)),
            ("ACCOUNTS:1200", A(0m, 1240.00m, 0m, 1240.00m, 1240.00m)),
            ("ACCOUNTS:2100", A(0m, 0m, 300.00m, -300.00m, -300.00m)),
            ("ACCOUNTS:2410", A(0m, 0m, 240.00m, -240.00m, -240.00m)),
            ("ACCOUNTS:2900", A(-2500.00m, 0m, 0m, 0m, -2500.00m)),
            ("ACCOUNTS:3000", A(0m, 0m, 1000.00m, -1000.00m, -1000.00m)),
            ("ACCOUNTS:4000", A(0m, 300.00m, 0m, 300.00m, 300.00m)),
            ("ACCOUNTS", A(0m, 1540.00m, 1540.00m, 0m, 0m)));
        Assert.Equal(MayFirstTen, tb.KnownAt);
        Assert.Equal(SequenceOf(kernel, E5().CommandId), tb.JournalPosition);
    }

    [Fact]
    public async Task R41_March_now_shows_the_correction_and_its_reversal_in_debit_and_credit()
    {
        var kernel = WithCorrection();
        var tb = await Run(kernel, StandardReports.TrialBalance, March());

        Assert.Equal(A(0m, 2356.00m, 1240.00m, 1116.00m, 1116.00m), Row(tb, "ACCOUNTS:1200").Cells.Select(c => c.Amount));
        Assert.Equal(A(0m, 1000.00m, 1900.00m, -900.00m, -900.00m), Row(tb, "ACCOUNTS:3000").Cells.Select(c => c.Amount));
        Assert.Equal(-216.00m, Amount(tb, "ACCOUNTS:2410", "CLOSING"));
        Assert.Equal(A(0m, 3896.00m, 3896.00m, 0m, 0m), Row(tb, "ACCOUNTS").Cells.Select(c => c.Amount));
        // R45: the run fixed its read instant (after the correction committed) and states it.
        Assert.True(tb.KnownAt >= CorrectionAt, $"Read instant {tb.KnownAt}.");
        Assert.All(tb.Rows.SelectMany(r => r.Cells), c => Assert.Equal(tb.KnownAt, c.Query.KnownAt));
        Assert.Equal(SequenceOf(kernel, E2b().CommandId), tb.JournalPosition);
    }

    [Fact]
    public async Task R42_known_at_is_inclusive_to_the_tick()
    {
        var kernel = WithCorrection();

        var at = await Run(kernel, StandardReports.TrialBalance, March(CommitOf(3)));
        Assert.Equal(300.00m, Amount(at, "ACCOUNTS:4000", "CLOSING"));
        Assert.Equal(SequenceOf(kernel, E3().CommandId), at.JournalPosition);

        var before = await Run(kernel, StandardReports.TrialBalance, March(CommitOf(3).AddTicks(-1)));
        Assert.DoesNotContain(before.Rows, r => r.Code == "ACCOUNTS:4000");
        Assert.Equal(1240.00m, Amount(before, "ACCOUNTS:1200", "CLOSING"));
        Assert.Equal(SequenceOf(kernel, E2().CommandId), before.JournalPosition);
    }

    [Fact]
    public async Task R43_known_before_every_commit_shows_only_the_zero_total()
    {
        var tb = await Run(WithCorrection(), StandardReports.TrialBalance, March(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));

        AssertRows(tb, ("ACCOUNTS", A(0m, 0m, 0m, 0m, 0m)));
        Assert.Equal(0, tb.JournalPosition);
    }

    [Fact]
    public async Task R44_instants_compare_not_clock_text()
    {
        var kernel = WithCorrection();
        var utc = await Run(kernel, StandardReports.TrialBalance, March(MayFirstTen));
        var tallinn = await Run(kernel, StandardReports.TrialBalance, March(new DateTimeOffset(2026, 5, 1, 13, 0, 0, TimeSpan.FromHours(3))));

        Assert.Equal(Text(Rows(utc)), Text(Rows(tallinn)));
        Assert.Equal(utc.JournalPosition, tallinn.JournalPosition);
    }

    [Fact]
    public async Task R40_the_balance_sheet_and_income_statement_follow_known_at_too()
    {
        var kernel = WithCorrection();

        var then = await Run(kernel, StandardReports.IncomeStatement, Period(D(3, 1), D(3, 31), MayFirstTen));
        var now = await Run(kernel, StandardReports.IncomeStatement, Period(D(3, 1), D(3, 31)));
        Assert.Equal(700.00m, Amount(then, "RESULT", "PERIOD"));
        Assert.Equal(600.00m, Amount(now, "RESULT", "PERIOD"));

        var bsThen = await Run(kernel, StandardReports.BalanceSheet, Period(null, D(3, 31), MayFirstTen));
        Assert.Equal(1240.00m + 2500.00m, Amount(bsThen, "ASSETS", "BALANCE"));
        Assert.Empty(bsThen.Checks.UnbalancedColumns);
    }
}
