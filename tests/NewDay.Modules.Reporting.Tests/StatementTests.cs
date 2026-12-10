using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 2 (R20–R31): the standard trial balance, income statement and balance
/// sheet on the framework chart with E1–E5, column periods and formulas, row options, dimension filters, run errors
/// and previews of unsaved definitions.
/// </summary>
public sealed class StatementTests
{
    [Fact]
    public async Task R20_trial_balance_for_March()
    {
        var kernel = WithEntries();
        var tb = await Run(kernel, StandardReports.TrialBalance, March());

        Assert.Equal("TB", tb.Code);
        Assert.Equal(0, tb.DefinitionVersion);
        Assert.Equal("EUR", tb.Currency);
        Assert.Equal((D(3, 1), D(3, 31)), (tb.From, tb.To));
        Assert.Equal(["OPENING", "DEBIT", "CREDIT", "NET", "CLOSING"], tb.Columns.Select(c => c.Code));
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
    }

    [Fact]
    public async Task R20_account_rows_carry_the_account_its_name_and_their_parent()
    {
        var tb = await Run(WithEntries(), StandardReports.TrialBalance, March());

        var bank = Row(tb, "ACCOUNTS:1000");
        Assert.Equal(("Bank", "1000", "ACCOUNTS", ReportRowType.Accounts), (bank.Label, bank.Account, bank.Parent, bank.Type));
        var total = Row(tb, "ACCOUNTS");
        Assert.Equal(("Total", null, null), (total.Label, total.Account, total.Parent));
        Assert.Equal(["OPENING", "DEBIT", "CREDIT", "NET", "CLOSING"], total.Cells.Select(c => c.Column));
    }

    [Fact]
    public async Task R20_trial_balance_columns_resolve_their_periods()
    {
        var tb = await Run(WithEntries(), StandardReports.TrialBalance, March());

        Assert.Equal(
            [
                ("OPENING", ReportColumnType.OpeningBalance, (DateOnly?)null, (DateOnly?)D(2, 28)),
                ("DEBIT", ReportColumnType.Debit, D(3, 1), D(3, 31)),
                ("CREDIT", ReportColumnType.Credit, D(3, 1), D(3, 31)),
                ("NET", ReportColumnType.NetChange, D(3, 1), D(3, 31)),
                ("CLOSING", ReportColumnType.Balance, null, D(3, 31)),
            ],
            tb.Columns.Select(c => (c.Code, c.Type, c.From, c.To)));
    }

    [Fact]
    public async Task R21_income_statement_for_April_with_the_year_to_date()
    {
        var @is = await Run(WithEntries(), StandardReports.IncomeStatement, April());

        Assert.Equal(["PERIOD", "YTD"], @is.Columns.Select(c => c.Code));
        Assert.Equal((D(4, 1), D(4, 30)), (@is.Columns[0].From, @is.Columns[0].To));
        Assert.Equal((D(1, 1), D(4, 30)), (@is.Columns[1].From, @is.Columns[1].To));
        AssertRows(
            @is,
            ("INCOME:3000", A(0m, 1000.00m)),
            ("INCOME", A(0m, 1000.00m)),
            ("EXPENSES:4000", A(0m, 300.00m)),
            ("EXPENSES:4100", A(800.00m, 800.00m)),
            ("EXPENSES", A(800.00m, 1100.00m)),
            ("RESULT", A(-800.00m, -100.00m)));
    }

    [Fact]
    public async Task R22_balance_sheet_at_30_April_balances()
    {
        var bs = await Run(WithEntries(), StandardReports.BalanceSheet, Period(null, D(4, 30)));

        Assert.Equal(D(1, 1), bs.From);
        Assert.Equal(["BALANCE", "PRIOR"], bs.Columns.Select(c => c.Code));
        Assert.Equal((DateOnly?)D(4, 30, 2025), bs.Columns[1].To);
        AssertRows(
            bs,
            ("ASSETS:1000", A(2940.00m, 0m)),
            ("ASSETS", A(2940.00m, 0m)),
            ("LIABILITIES:2100", A(300.00m, 0m)),
            ("LIABILITIES:2410", A(240.00m, 0m)),
            ("LIABILITIES", A(540.00m, 0m)),
            ("EQUITY:2900", A(2500.00m, 0m)),
            ("EQUITY", A(2500.00m, 0m)),
            ("RESULT", A(-100.00m, 0m)),
            ("LIAB_EQUITY", A(2940.00m, 0m)));
        Assert.Empty(bs.Checks.UnbalancedColumns);
        Assert.Empty(bs.Checks.UnmappedAccounts);
        Assert.Empty(bs.Checks.AccountsMappedTwice);
    }

    [Fact]
    public async Task R23_the_balance_sheet_result_equals_the_income_statement_year_to_date_result()
    {
        var kernel = WithEntries();
        foreach (var to in new[] { D(1, 31), D(3, 15), D(3, 31), D(4, 30), D(12, 31) })
        {
            var bs = await Run(kernel, StandardReports.BalanceSheet, Period(null, to));
            var @is = await Run(kernel, StandardReports.IncomeStatement, Period(new DateOnly(to.Year, to.Month, 1), to));
            Assert.Equal(Amount(@is, "RESULT", "YTD"), Amount(bs, "RESULT", "BALANCE"));
        }

        var april = await Run(kernel, StandardReports.BalanceSheet, Period(null, D(4, 30)));
        Assert.Equal(-100.00m, Amount(april, "RESULT", "BALANCE"));
    }

    private static InMemoryKernel WithComparison()
    {
        var clock = new TestClock(SetupAt);
        var kernel = WithEntries(clock, withFiscalYear2025: true);
        clock.Now = CommitOf(30);
        Given(
            kernel,
            Entry(Fixed(200), D(6, 30, 2025), "OTH-1", new(Bank, 100.00m), new(OtherIncome, -100.00m)),
            Entry(Fixed(201), D(6, 15), "INV-2", new(Receivables, 500.00m), new(Revenue, -500.00m)));
        return kernel;
    }

    private static DefineReport Cmp() =>
        Define(
            "CMP",
            [AccountsRow("INC", "category:Income", flip: true, expand: true)],
            [
                Column("CUR"),
                Column("PY", period: ReportPeriod.PriorYear),
                FormulaColumn("VAR", "CUR - PY"),
                FormulaColumn("PCT", "divnz(CUR - PY, PY) * 100"),
                FormulaColumn("RAW", "VAR / PY"),
            ]);

    [Fact]
    public async Task R24_prior_year_and_formula_columns()
    {
        var kernel = WithComparison();
        Given(kernel, Cmp());

        var result = await Run(kernel, "CMP", Period(D(6, 1), D(6, 30)));

        Assert.Equal(1, result.DefinitionVersion);
        Assert.Equal(((DateOnly?)D(6, 1, 2025), (DateOnly?)D(6, 30, 2025)), (result.Columns[1].From, result.Columns[1].To));
        AssertRows(
            result,
            ("INC:3000", A(500.00m, 0m, 500.00m, 0m, null)),
            ("INC:3100", A(0m, 100.00m, -100.00m, -100.00m, -1.00m)),
            ("INC", A(500.00m, 100.00m, 400.00m, 400.00m, 4.00m)));
    }

    [Fact]
    public async Task R24_a_formula_cell_names_its_operands()
    {
        var kernel = WithComparison();
        Given(kernel, Cmp());

        var result = await Run(kernel, "CMP", Period(D(6, 1), D(6, 30)));

        var pct = Cell(result, "INC", "PCT").Query;
        Assert.Equal(CellMeasure.Formula, pct.Measure);
        Assert.Empty(pct.Accounts);
        Assert.Equal([new CellRef("INC", "CUR"), new CellRef("INC", "PY")], pct.Operands.Distinct());
    }

    private static DefineReport Opt() =>
        Define(
            "OPT",
            [
                Heading("H1"),
                AccountsRow("SAL", "3000..3999", flip: true),
                AccountsRow("OTH", "3100", flip: true, hideZero: true),
                AccountsRow("EXP", "4*"),
                FormulaRow("NET", "SAL - EXP"),
                FormulaRow("ABSNET", "abs(NET)"),
                FormulaRow("SUMALL", "sum(SAL..EXP)"),
                FormulaRow("HALF", "(SAL - EXP) * 2 / 4"),
                FormulaRow("RND", "SAL / 400 * 3.33"),
            ],
            [Column("P")]);

    [Fact]
    public async Task R25_row_options_and_formulas_in_March()
    {
        var kernel = WithEntries();
        Given(kernel, Opt());

        var march = await Run(kernel, "OPT", March());

        AssertRows(
            march,
            ("H1", A()),
            ("SAL", A(1000.00m)),
            ("EXP", A(300.00m)),
            ("NET", A(700.00m)),
            ("ABSNET", A(700.00m)),
            ("SUMALL", A(1300.00m)),
            ("HALF", A(350.00m)),
            ("RND", A(8.33m)));
        Assert.Equal(ReportRowType.Heading, Row(march, "H1").Type);
        Assert.True(Cell(march, "SAL", "P").Query.FlipSign);
        Assert.False(Cell(march, "EXP", "P").Query.FlipSign);
    }

    [Fact]
    public async Task R25_row_options_and_formulas_in_April()
    {
        var kernel = WithEntries();
        Given(kernel, Opt());

        var april = await Run(kernel, "OPT", April());

        Assert.Equal(0m, Amount(april, "SAL", "P"));
        Assert.Equal(800.00m, Amount(april, "EXP", "P"));
        Assert.Equal(-800.00m, Amount(april, "NET", "P"));
        Assert.Equal(800.00m, Amount(april, "ABSNET", "P"));
        Assert.Equal(800.00m, Amount(april, "SUMALL", "P"));
        Assert.DoesNotContain(april.Rows, r => r.Code == "OTH");
    }

    [Fact]
    public async Task R25_a_hidden_row_still_counts_in_formulas()
    {
        var kernel = WithComparison();
        Given(kernel, Define("HID", [AccountsRow("OTH", "3100", flip: true, hideZero: true), AccountsRow("REV", "3000", flip: true), FormulaRow("T", "OTH + REV")], [Column("P")]));

        var june2025 = await Run(kernel, "HID", Period(D(6, 1, 2025), D(6, 30, 2025)));
        AssertRows(june2025, ("OTH", A(100.00m)), ("REV", A(0m)), ("T", A(100.00m)));

        var june2026 = await Run(kernel, "HID", Period(D(6, 1), D(6, 30)));
        AssertRows(june2026, ("REV", A(500.00m)), ("T", A(500.00m)));
    }

    [Fact]
    public async Task R25_a_formula_column_wins_over_a_formula_row()
    {
        var kernel = WithEntries();
        Given(kernel, Define("WIN", [AccountsRow("A", "3*", flip: true), AccountsRow("B", "4*"), FormulaRow("R", "A * B")], [Column("C1"), Column("C2", period: ReportPeriod.YearToDate), FormulaColumn("S", "C1 + C2")]));

        var result = await Run(kernel, "WIN", March());

        // A: 1000, 1000; B: 300, 300. Row R by its formula: 300000, 300000. Column S on row R: C1 + C2 = 600000 (not A*B over S).
        Assert.Equal(300000.00m, Amount(result, "R", "C1"));
        Assert.Equal(600000.00m, Amount(result, "R", "S"));
        Assert.Equal(2000.00m, Amount(result, "A", "S"));
    }

    [Fact]
    public async Task R26_a_trial_balance_filtered_by_a_global_dimension_keeps_only_those_lines()
    {
        var tb = await Run(WithEntries(), StandardReports.TrialBalance, March(dimensions: new DimensionFilter("DEPT", "ADMIN")));

        AssertRows(
            tb,
            ("ACCOUNTS:4000", A(0m, 300.00m, 0m, 300.00m, 300.00m)),
            ("ACCOUNTS", A(0m, 300.00m, 0m, 300.00m, 300.00m)));
        Assert.Equal([new DimensionFilter("DEPT", "ADMIN")], tb.Dimensions);
    }

    [Fact]
    public async Task R27_row_and_column_dimension_filters_both_apply()
    {
        var kernel = WithEntries();
        Given(
            kernel,
            Define(
                "DEPTS",
                [
                    AccountsRow("REV", "category:Income", flip: true),
                    AccountsRow("EXP", "category:Expense"),
                    AccountsRow("EXPADMIN", "category:Expense", dimension: new DimensionFilter("DEPT", "ADMIN")),
                ],
                [Column("ALL"), Column("SALES", dimension: new DimensionFilter("DEPT", "SALES")), Column("ADMIN", dimension: new DimensionFilter("DEPT", "ADMIN"))]));

        var result = await Run(kernel, "DEPTS", Period(D(1, 1), D(4, 30)));

        AssertRows(
            result,
            ("REV", A(1000.00m, 1000.00m, 0m)),
            ("EXP", A(1100.00m, 0m, 1100.00m)),
            ("EXPADMIN", A(1100.00m, 0m, 1100.00m)));
        Assert.Equal([new DimensionFilter("DEPT", "ADMIN")], Cell(result, "EXP", "ADMIN").Query.Dimensions);
        Assert.Equal(2, Cell(result, "EXPADMIN", "SALES").Query.Dimensions.Count);
    }

    [Fact]
    public async Task R28_run_errors()
    {
        var reports = Reports(WithEntries());

        await AssertRefused(reports.RunAsync("NOPE", March(), Ct), ReportingErrors.NotFound, "code");
        await AssertRefused(reports.RunAsync(StandardReports.TrialBalance, Period(D(4, 1), D(3, 31)), Ct), ReportingErrors.PeriodInvalid, "from");
        await AssertRefused(reports.RunAsync(StandardReports.TrialBalance, March(dimensions: new DimensionFilter("NOPE", "X")), Ct), ReportingErrors.DimensionNotFound, "dimensions[0].dimension");
        await AssertRefused(reports.RunAsync(StandardReports.TrialBalance, March(dimensions: new DimensionFilter("PROJ", "P1")), Ct), ReportingErrors.DimensionNotGlobal, "dimensions[0].dimension");
        await AssertRefused(reports.RunAsync(StandardReports.TrialBalance, March(dimensions: new DimensionFilter("DEPT", "NOPE")), Ct), ReportingErrors.DimensionValueNotFound, "dimensions[0].value");
        await AssertRefused(reports.RunAsync(StandardReports.TrialBalance, Period(null, D(3, 31, 2030)), Ct), ReportingErrors.NoFiscalYear, "to");
        await AssertRefused(reports.RunAsync(StandardReports.IncomeStatement, Period(D(3, 1, 2030), D(3, 31, 2030)), Ct), ReportingErrors.NoFiscalYear, "to");
    }

    [Fact]
    public async Task R28_a_trial_balance_with_from_and_to_needs_no_fiscal_year()
    {
        // Only YTD columns and a missing from need the fiscal year; a plain period in 2030 just shows the balances.
        var tb = await Run(WithEntries(), StandardReports.TrialBalance, Period(D(3, 1, 2030), D(3, 31, 2030)));
        Assert.Equal(2940.00m, Amount(tb, "ACCOUNTS:1000", "CLOSING"));
        Assert.Equal(0m, Amount(tb, "ACCOUNTS:1000", "NET"));
    }

    [Fact]
    public async Task R29_a_preview_runs_an_unsaved_definition_and_saves_nothing()
    {
        var kernel = WithEntries();
        var before = kernel.RecordVersions.Count;

        var preview = await Reports(kernel).PreviewAsync(Pl(), March(), Ct);

        AssertRows(preview, ("REV", A(1000.00m)), ("EXP", A(300.00m)), ("NET", A(700.00m)));
        Assert.Equal(0, preview.DefinitionVersion);
        Assert.Equal(before, kernel.RecordVersions.Count);
        Assert.Null(kernel.State<ReportDefinitionState>(ReportingStreams.Definition(Company, "PL")));

        Given(kernel, Pl());
        var saved = await Run(kernel, "PL", March());
        Assert.Equal(1, saved.DefinitionVersion);
        Assert.Equal(Text(Rows(preview)), Text(Rows(saved)));
    }

    [Fact]
    public async Task R29_a_preview_of_a_malformed_definition_is_refused_with_the_definition_errors()
    {
        var reports = Reports(WithEntries());

        var circular = await Assert.ThrowsAsync<ReportException>(() =>
            reports.PreviewAsync(Define("X", [AccountsRow("REV", "3*"), FormulaRow("A", "A")], [Column("P")]), March(), Ct));
        Assert.Equal("rows[1].formula", SingleError(circular, ReportingErrors.FormulaCircular).Field);

        var selector = await Assert.ThrowsAsync<ReportException>(() =>
            reports.PreviewAsync(Define("X", [AccountsRow("REV", "1999..1000")], [Column("P")]), March(), Ct));
        Assert.Equal("rows[0].accounts", SingleError(selector, ReportingErrors.SelectorInvalid).Field);
    }

    [Fact]
    public async Task R29_a_preview_lists_coverage_gaps_instead_of_refusing()
    {
        var preview = await Reports(WithEntries()).PreviewAsync(Define("ALL", [AccountsRow("A", "1*"), AccountsRow("L", "2*")], [Column("P", ReportColumnType.Balance)], ReportCoverage.All), March(), Ct);

        Assert.Equal(["3000", "3100", "4000", "4100"], preview.Checks.UnmappedAccounts);
        Assert.Equal(2500.00m + 1240.00m, Amount(preview, "A", "P"));
    }

    [Fact]
    public async Task R30_a_run_uses_the_current_version_of_a_saved_definition()
    {
        var kernel = WithEntries();
        Given(kernel, Pl(), Pl(expenses: "4000", name: "P and L v2"));

        var result = await Run(kernel, "PL", April());

        Assert.Equal(2, result.DefinitionVersion);
        Assert.Equal("P and L v2", result.Name);
        AssertRows(result, ("REV", A(0m)), ("EXP", A(0m)), ("NET", A(0m)));
    }

    [Fact]
    public async Task R31_a_balance_check_that_is_not_zero_names_the_column()
    {
        var kernel = WithEntries();
        Given(kernel, Define("CHK", [AccountsRow("A", "1*"), AccountsRow("L", "2*", flip: true)], [Column("B", ReportColumnType.Balance)], balanceCheck: "A - L"));

        var result = await Run(kernel, "CHK", Period(null, D(4, 30)));

        Assert.Equal(["B"], result.Checks.UnbalancedColumns);
        Assert.Equal(2940.00m, Amount(result, "A", "B"));
        Assert.Equal(3040.00m, Amount(result, "L", "B"));
    }

    [Fact]
    public async Task R31_the_standard_balance_sheet_check_is_met_in_both_columns()
    {
        var kernel = WithComparison();
        var bs = await Run(kernel, StandardReports.BalanceSheet, Period(null, D(6, 30)));

        Assert.Empty(bs.Checks.UnbalancedColumns);
        // 30 Jun 2025: E0 only: bank 100, other income result 100.
        Assert.Equal(100.00m, Amount(bs, "ASSETS", "PRIOR"));
        Assert.Equal(100.00m, Amount(bs, "RESULT", "PRIOR"));
        // 30 Jun 2026: bank 3040, receivables 500; the result holds both years' P&L: 100 + 1000 + 500 − 300 − 800.
        Assert.Equal(3540.00m, Amount(bs, "ASSETS", "BALANCE"));
        Assert.Equal(500.00m, Amount(bs, "RESULT", "BALANCE"));
    }

    [Fact]
    public async Task R96_running_the_same_request_twice_gives_identical_results()
    {
        var kernel = WithEntries();
        // With an explicit instant the whole result is identical; without one only the read instant may differ (R45).
        var knownAt = new DateTimeOffset(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);
        var first = await Run(kernel, StandardReports.TrialBalance, March(knownAt));
        var second = await Run(kernel, StandardReports.TrialBalance, March(knownAt));
        Assert.Equal(Json(first), Json(second));
        Assert.Equal(Text(Rows(await Run(kernel, StandardReports.TrialBalance, March()))), Text(Rows(first)));
        Assert.NotEmpty(first.Rows);
    }

    private static async Task AssertRefused(Task<ReportResult> run, string code, string field)
    {
        var refused = await Assert.ThrowsAsync<ReportException>(() => run);
        Assert.Equal(field, SingleError(refused, code).Field);
    }
}
