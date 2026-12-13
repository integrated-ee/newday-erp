using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md section 1, "Computing the statements" (#89, increment A): AR1–AR10. In memory, with the
/// ledger module and the test definition T-AR.
/// </summary>
public sealed class ArComputingTests
{
    [Fact]
    public async Task AR1_the_givens_give_the_spec_table_with_no_comparatives_and_the_year_not_closed()
    {
        // [SCENARIO] AR1.
        var preview = await Ar1(Givens());

        Assert.Equal((Definition, TestAnnualReportModule.V2020, "test-2020", On), (preview.Definition, preview.Version, preview.Taxonomy, preview.On));
        Assert.Equal(new AnnualReportYear(Y2026, D(12, 31)), preview.FiscalYear);
        Assert.Equal(["BS", "IS"], preview.Statements.Select(s => s.Code));
        Assert.Equal([StatementKind.BalanceAtEnd, StatementKind.ChangeOverYear], preview.Statements.Select(s => s.Kind));
        Assert.Equal(BsCodes, preview.Statements[0].Lines.Select(l => l.Code));
        Assert.Equal(IsCodes, preview.Statements[1].Lines.Select(l => l.Code));
        Assert.Equal(Expected(Ar1Current), CurrentText(preview));

        Assert.Equal(new AnnualReportPriorYear(null, null, AnnualReportComparativesSource.None), preview.PriorYear);
        Assert.All(Lines(preview), l => Assert.Null(l.Prior));

        // Warnings exactly no-comparatives (priorStart null) and year-not-closed (start 2026-01-01); no year-partly-booked: E1 is on 5 Jan.
        Assert.Equal([AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed], SortedCodes(preview.Warnings));
        var noComparatives = Assert.Single(preview.Warnings, w => w.Code == AnnualReportErrors.NoComparatives);
        Assert.Null(Arg(noComparatives, "priorStart"));
        AssertError(Assert.Single(preview.Warnings, w => w.Code == AnnualReportErrors.YearNotClosed), AnnualReportErrors.YearNotClosed, "fiscalYearStart", "year-closed", ("start", "2026-01-01"));
        Assert.Empty(preview.Errors);
        Assert.NotNull(preview.File);
    }

    [Fact]
    public async Task AR2_the_cash_line_has_an_opening_and_a_movement_leg_that_explain_to_its_amount()
    {
        // [SCENARIO] AR2: the legs are exactly the queries the read used; each explains through explain_report_cell.
        var kernel = Givens();
        var preview = await Ar1(kernel);
        var cash = Line(preview, "CASH").Current!;

        Assert.Equal(2, cash.Legs.Count);
        var opening = cash.Legs[0];
        Assert.Equal(new CellRef("CASH", "current-open"), opening.Cell);
        Assert.Equal(
            (CellMeasure.Net, "1000", (DateOnly?)null, new DateOnly(2025, 12, 31), (DateTimeOffset?)preview.ReadAt, 0, false, 0, ClosingEntries.Include),
            (opening.Measure, string.Join(",", opening.Accounts), opening.From, opening.To, opening.KnownAt, opening.Dimensions.Count, opening.FlipSign, opening.Operands.Count, opening.ClosingEntries));
        var movement = cash.Legs[1];
        Assert.Equal("CASH", movement.Cell.Row);
        Assert.NotEqual(opening.Cell.Column, movement.Cell.Column);
        Assert.Equal(
            (CellMeasure.Net, "1000", (DateOnly?)Y2026, D(12, 31), (DateTimeOffset?)preview.ReadAt, 0, false, 0, ClosingEntries.Exclude),
            (movement.Measure, string.Join(",", movement.Accounts), movement.From, movement.To, movement.KnownAt, movement.Dimensions.Count, movement.FlipSign, movement.Operands.Count, movement.ClosingEntries));

        var openingExplained = await ExplainAsync(kernel, opening);
        Assert.Equal(0.00m, openingExplained.Amount);
        Assert.Empty(openingExplained.Lines);
        var movementExplained = await ExplainAsync(kernel, movement);
        Assert.Equal(2940.00m, movementExplained.Amount);
        Assert.Equal(["CAP-1:2500.00", "PAY-1:1240.00", "SAL-1:-800.00"], movementExplained.Lines.Select(l => $"{l.DocumentNo}:{Amount(l.Amount)}"));
        Assert.Equal(cash.Value, openingExplained.Amount + movementExplained.Amount);
    }

    [Fact]
    public async Task AR2a_a_total_has_no_legs_and_lists_its_operand_lines()
    {
        // [SCENARIO] AR2a.
        var preview = await Ar1(Givens());

        var assets = Line(preview, "ASSETS");
        Assert.Empty(assets.Current!.Legs);
        Assert.Equal(["CASH", "RECEIVABLES"], assets.Operands);
        Assert.Equal(["PAYABLES", "EQUITY"], Line(preview, "LIAB_EQ").Operands);
        Assert.Empty(Line(preview, "CASH").Operands);
    }

    [Fact]
    public async Task AR3_the_year_result_explains_to_the_income_and_expense_nets_flipped()
    {
        // [SCENARIO] AR3: one movement leg over every income and expense account, closing entries excluded, flipped.
        var kernel = Givens();
        var preview = await Ar1(kernel);
        var result = Line(preview, "RESULT").Current!;

        var leg = Assert.Single(result.Legs);
        Assert.Equal(["3000", "3100", "4000", "4100"], leg.Accounts);
        Assert.True(leg.FlipSign, "The result is the income and expense nets flipped: a profit is positive.");
        Assert.Equal(((DateOnly?)Y2026, D(12, 31), ClosingEntries.Exclude), (leg.From, leg.To, leg.ClosingEntries));
        var explained = await ExplainAsync(kernel, leg);
        Assert.Equal(["3000:-1500.00", "4000:300.00", "4100:800.00"], explained.Accounts.Select(a => $"{a.Account}:{Amount(a.Amount)}"));
        Assert.Equal(400.00m, explained.Amount);
        Assert.Equal(400.00m, result.Value);
    }

    [Fact]
    public async Task AR4_closing_the_year_changes_neither_the_statements_nor_the_file()
    {
        // [SCENARIO] AR4: YE10 (2026 closed by year-end.close, entry YE2026-12); decision 7.
        var clock = new TestClock(SetupAt);
        var open = await Ar1(Givens());
        var kernel = Givens(clock: clock);
        clock.Now = YearEndTestData.CloseAt.AddDays(10);
        Run(kernel, new CloseFiscalYear(Id(), Y2026));
        Assert.Contains(kernel.Journal, e => e.Entry.Closing);

        var closed = await Ar1(kernel);

        Assert.Equal(Values(open), Values(closed));
        Assert.Equal(Bytes(open.File!), Bytes(closed.File!));
        Assert.Equal([AnnualReportErrors.NoComparatives], Codes(closed.Warnings));
        Assert.Empty(closed.Errors);
    }

    [Fact]
    public async Task AR5_reopening_the_year_gives_the_same_file_as_before_the_close()
    {
        // [SCENARIO] AR5: AR4, then year-end.reopen (the reversal is posted).
        var clock = new TestClock(SetupAt);
        var open = await Ar1(Givens());
        var kernel = Givens(clock: clock);
        clock.Now = YearEndTestData.CloseAt.AddDays(10);
        Run(kernel, new CloseFiscalYear(Id(), Y2026));
        var closed = await Ar1(kernel);
        clock.Now = YearEndTestData.CloseAt.AddDays(11);
        Run(kernel, new ReopenFiscalYear(Id(), Y2026, "Late supplier invoice"));
        Assert.Equal(2, kernel.Journal.Count(e => e.Entry.Closing));

        var reopened = await Ar1(kernel);

        Assert.Equal(open.File!.Content, reopened.File!.Content);
        Assert.Equal(closed.File!.Content, reopened.File!.Content);
        Assert.Equal(Values(open), Values(reopened));
        Assert.Contains(AnnualReportErrors.YearNotClosed, Codes(reopened.Warnings));
    }

    [Fact]
    public async Task AR6_a_closed_earlier_year_feeds_retained_earnings_and_the_prior_column_from_the_books()
    {
        // [SCENARIO] AR6: 2025 with E0 (1000 +100 / 3100 −100), closed (YE2025-12: 3100 +100 / 2950 −100).
        var preview = await Ar1(Givens(new ArSetup(FiscalYear2025: true, Close2025: true)));

        Assert.Equal(
            Expected(
                ("CASH", 3040.00m), ("RECEIVABLES", 620.00m), ("ASSETS", 3660.00m), ("PAYABLES", 660.00m), ("CAPITAL", 2500.00m),
                ("RETAINED", 100.00m), ("RESULT", 400.00m), ("EQUITY", 3000.00m), ("LIAB_EQ", 3660.00m),
                ("REVENUE", 1500.00m), ("OTHER_INCOME", 0.00m), ("MATERIALS", -300.00m), ("STAFF", -800.00m), ("PROFIT", 400.00m)),
            CurrentText(preview));
        Assert.Equal(new AnnualReportPriorYear(Y2025, new DateOnly(2025, 12, 31), AnnualReportComparativesSource.Books), preview.PriorYear);
        Assert.Equal(
            Expected(
                ("CASH", 100.00m), ("RECEIVABLES", 0.00m), ("ASSETS", 100.00m), ("PAYABLES", 0.00m), ("CAPITAL", 0.00m),
                ("RETAINED", 0.00m), ("RESULT", 100.00m), ("EQUITY", 100.00m), ("LIAB_EQ", 100.00m),
                ("REVENUE", 0.00m), ("OTHER_INCOME", 100.00m), ("MATERIALS", 0.00m), ("STAFF", 0.00m), ("PROFIT", 100.00m)),
            PriorText(preview));
        Assert.Equal([AnnualReportErrors.YearNotClosed], Codes(preview.Warnings));
        Assert.Empty(preview.Errors);

        // The prior column from the books explains as the current one does: the cash line has two legs over 2025.
        var priorCash = Line(preview, "CASH").Prior!;
        Assert.Equal(2, priorCash.Legs.Count);
        Assert.Equal(((DateOnly?)null, new DateOnly(2024, 12, 31)), (priorCash.Legs[0].From, priorCash.Legs[0].To));
        Assert.Equal(((DateOnly?)Y2025, new DateOnly(2025, 12, 31)), (priorCash.Legs[1].From, priorCash.Legs[1].To));
    }

    [Fact]
    public async Task AR7_known_at_before_a_posting_leaves_it_out_and_without_known_at_it_counts()
    {
        // [SCENARIO] AR7: a journal on 31 Dec 2026, 4100 +50.00 (DEPT ADMIN) / 1000 −50.00, committed at T2.
        var clock = new TestClock(SetupAt);
        var kernel = Givens(clock: clock);
        clock.Now = T2;
        Run(kernel, Entry(Id(), D(12, 31), "GJ-T2", new(Salaries, 50.00m, Dept: "ADMIN"), new(Bank, -50.00m)));

        var before = await Ar1(kernel, knownAt: T2.AddMinutes(-1));
        var now = await Ar1(kernel);

        Assert.Equal(Expected(Ar1Current), CurrentText(before));
        Assert.Equal(T2.AddMinutes(-1), before.ReadAt);
        Assert.Equal((-850.00m, 350.00m, 2890.00m, 350.00m), (Current(now, "STAFF"), Current(now, "PROFIT"), Current(now, "CASH"), Current(now, "RESULT")));
        Assert.True(now.JournalPosition > before.JournalPosition, $"The position must move past the T2 entry: {before.JournalPosition} then {now.JournalPosition}");
        Assert.Equal(kernel.Journal.Where(e => e.Entry.DocumentNo != "GJ-T2").Max(e => e.Sequence), before.JournalPosition);

        // The files differ only in the facts the posting moves. Spec question: AR7 names STAFF, PROFIT, CASH and RESULT; the
        // totals over CASH and RESULT (ASSETS, EQUITY, LIAB_EQ) necessarily move with them.
        var removed = FactSet(before.File!.Content);
        var added = FactSet(now.File!.Content);
        removed.ExceptWith(FactSet(now.File!.Content));
        added.ExceptWith(FactSet(before.File!.Content));
        Assert.Equal(
            ["t:Assets@CY_END=3510.00", "t:Cash@CY_END=2890.00", "t:Equity@CY_END=2850.00", "t:LiabilitiesAndEquity@CY_END=3510.00", "t:Profit@CY=350.00", "t:Staff@CY=-850.00", "t:YearResult@CY_END=350.00"],
            added.Order(StringComparer.Ordinal));
        Assert.Equal(
            ["t:Assets@CY_END=3560.00", "t:Cash@CY_END=2940.00", "t:Equity@CY_END=2900.00", "t:LiabilitiesAndEquity@CY_END=3560.00", "t:Profit@CY=400.00", "t:Staff@CY=-800.00", "t:YearResult@CY_END=400.00"],
            removed.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AR8_a_posting_in_the_next_year_changes_nothing()
    {
        // [SCENARIO] AR8: 15 Jan 2027: 1000 +70.00 / 3000 −70.00.
        var original = await Ar1(Givens());
        var kernel = Givens();
        Run(kernel, Entry(Id(), new DateOnly(2027, 1, 15), "INV-2027", new(Bank, 70.00m), new(Revenue, -70.00m)));

        var preview = await Ar1(kernel);

        Assert.Equal(Values(original), Values(preview));
        Assert.Equal(original.File!.Content, preview.File!.Content);
    }

    [Fact]
    public async Task AR9_mapping_2950_to_capital_moves_it_between_two_lines_of_one_total()
    {
        // [SCENARIO] AR9: AR6's givens; the company maps 2950 to CAPITAL.
        var setup = new ArSetup(FiscalYear2025: true, Close2025: true);
        var before = await Ar1(Givens(setup));
        var kernel = Givens(setup);
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(Retained, "CAPITAL")]));

        var after = await Ar1(kernel);

        Assert.Equal((2600.00m, 0.00m), (Current(after, "CAPITAL"), Current(after, "RETAINED")));
        foreach (var total in new[] { "ASSETS", "EQUITY", "LIAB_EQ", "PROFIT" })
        {
            Assert.Equal(Current(before, total), Current(after, total));
        }

        var removed = FactSet(before.File!.Content);
        var added = FactSet(after.File!.Content);
        removed.ExceptWith(FactSet(after.File!.Content));
        added.ExceptWith(FactSet(before.File!.Content));
        Assert.Equal(["t:Capital@CY_END=2500.00", "t:Retained@CY_END=100.00"], removed.Order(StringComparer.Ordinal));
        Assert.Equal(["t:Capital@CY_END=2600.00"], added.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task AR10_the_report_covers_the_whole_company_whatever_dimensions_lines_carry()
    {
        // [SCENARIO] AR10: dimensions exist (DEPT global 1, PROJ); the read has no dimension parameter and counts every line.
        Assert.DoesNotContain(
            typeof(AnnualReportReader).GetMethods(BindingFlags.Public | BindingFlags.Instance).SelectMany(m => m.GetParameters()),
            p => p.ParameterType == typeof(DimensionFilter) || typeof(IEnumerable<DimensionFilter>).IsAssignableFrom(p.ParameterType));
        var kernel = Givens();
        Run(kernel, Entry(Id(), D(12, 15), "DIM-1", new(Bank, 10.00m), new(Revenue, -10.00m, Dept: "ADMIN")));

        var preview = await Ar1(kernel);

        // E2 and E7 carry DEPT SALES, DIM-1 ADMIN, and the bank lines none: all count.
        Assert.Equal((1510.00m, 2950.00m, 410.00m), (Current(preview, "REVENUE"), Current(preview, "CASH"), Current(preview, "RESULT")));
        Assert.All(Lines(preview).Where(l => l.Current is not null).SelectMany(l => l.Current!.Legs), leg => Assert.Empty(leg.Dimensions));
    }
}
