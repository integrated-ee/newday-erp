using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md sections 7 and 8 (#71, increment A, with the test closing command): how the standard
/// reports, a definition's closingEntries column, cell explain, the G/L detail, the chart of accounts and the home key
/// figures treat closing entries (YE70–YE81, YE92, YE93). Every expected amount is the spec's hand-computed figure.
/// </summary>
public sealed class YearEndReportTests
{
    // ---- YE70–YE73: the income statement and the balance sheet ----------------------------------------------------

    [Fact]
    public async Task YE70_the_income_statement_of_december_is_the_same_before_the_close_after_it_and_after_its_reversal()
    {
        // [SCENARIO] YE70: IS 1–31 Dec 2026: INCOME:3000 period 500.00, YTD 1500.00; EXPENSES 0, 1100.00; RESULT 500.00,
        // 400.00 — before YE10, after YE10 and after YE50 (the standard IS excludes closing entries).
        var kernels = new[] { Givens(), Closed(), Reopened() };
        foreach (var kernel in kernels)
        {
            var result = await Run(kernel, StandardReports.IncomeStatement, December());

            Assert.Equal((500.00m, 1500.00m), (Amount(result, "INCOME:3000", "PERIOD"), Amount(result, "INCOME:3000", "YTD")));
            Assert.Equal((0m, 1100.00m), (Amount(result, "EXPENSES", "PERIOD"), Amount(result, "EXPENSES", "YTD")));
            Assert.Equal((500.00m, 400.00m), (Amount(result, "RESULT", "PERIOD"), Amount(result, "RESULT", "YTD")));
            Assert.Equal((300.00m, 800.00m), (Amount(result, "EXPENSES:4000", "YTD"), Amount(result, "EXPENSES:4100", "YTD")));
        }

        var closed = await Run(kernels[1], StandardReports.IncomeStatement, December());
        Assert.All(closed.Rows.Where(r => r.Cells.Count > 0).SelectMany(r => r.Cells), c => Assert.Equal(ClosingEntries.Exclude, c.Query.ClosingEntries));
    }

    [Fact]
    public async Task YE71_the_balance_sheet_at_the_year_end_moves_the_result_into_equity_and_balances_before_and_after()
    {
        // [SCENARIO] YE71: BS to 31 Dec 2026. Before: EQUITY:2900 2500.00, EQUITY 2500.00, RESULT 400.00, LIAB_EQUITY
        // 3560.00. After: EQUITY:2900 2500.00, EQUITY:2950 400.00, EQUITY 2900.00, RESULT 0, LIAB_EQUITY 3560.00. Balanced
        // both times; assets 3560.00 both times.
        var before = await Run(Givens(), StandardReports.BalanceSheet, BsTo(D(12, 31)));
        var after = await Run(Closed(), StandardReports.BalanceSheet, BsTo(D(12, 31)));

        Assert.Equal((2500.00m, 2500.00m, 400.00m, 3560.00m, 3560.00m), (Amount(before, "EQUITY:2900", "BALANCE"), Amount(before, "EQUITY", "BALANCE"), Amount(before, "RESULT", "BALANCE"), Amount(before, "LIAB_EQUITY", "BALANCE"), Amount(before, "ASSETS", "BALANCE")));
        Assert.False(HasRow(before, "EQUITY:2950"));
        Assert.Equal((2500.00m, 400.00m, 2900.00m, 0m, 3560.00m, 3560.00m), (Amount(after, "EQUITY:2900", "BALANCE"), Amount(after, "EQUITY:2950", "BALANCE"), Amount(after, "EQUITY", "BALANCE"), Amount(after, "RESULT", "BALANCE"), Amount(after, "LIAB_EQUITY", "BALANCE"), Amount(after, "ASSETS", "BALANCE")));
        Assert.Empty(before.Checks.UnbalancedColumns);
        Assert.Empty(after.Checks.UnbalancedColumns);
        Assert.Equal(660.00m, Amount(after, "LIABILITIES", "BALANCE"));
    }

    [Fact]
    public async Task YE72_the_balance_sheet_in_the_middle_of_a_closed_year_is_as_before_the_close()
    {
        // [SCENARIO] YE72: BS to 30 Jun 2026 after YE10 equals the one before (RESULT −100.00, no 2950 row): the closing
        // entry is dated 31 Dec.
        var before = await Run(Givens(), StandardReports.BalanceSheet, BsTo(D(6, 30)));
        var after = await Run(Closed(), StandardReports.BalanceSheet, BsTo(D(6, 30)));

        Assert.Equal(-100.00m, Amount(after, "RESULT", "BALANCE"));
        Assert.False(HasRow(after, "EQUITY:2950"));
        AssertRows(after, Rows(before));
    }

    [Fact]
    public async Task YE73_in_the_next_year_the_balance_sheet_result_is_that_year_s_only_and_equals_the_income_statement_s()
    {
        // [SCENARIO] YE73: after YE10, 5 Jan 2027 3000 −50.00 / 1000 +50.00. BS to 31 Jan 2027: EQUITY:2950 400.00, RESULT
        // 50.00 (2027 only), PRIOR (31 Jan 2026) unaffected; IS January 2027 RESULT 50.00 = BS RESULT.
        var unclosed = Givens();
        var kernel = Closed();
        foreach (var k in new[] { unclosed, kernel })
        {
            Given(k, Entry(Fixed(400), D(1, 5, 2027), "INV-2027", new(Revenue, -50.00m), new(Bank, 50.00m)));
        }

        var bs = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(1, 31, 2027)));
        var income = await Run(kernel, StandardReports.IncomeStatement, Period(D(1, 1, 2027), D(1, 31, 2027)));
        var bsUnclosed = await Run(unclosed, StandardReports.BalanceSheet, BsTo(D(1, 31, 2027)));

        Assert.Equal((400.00m, 50.00m), (Amount(bs, "EQUITY:2950", "BALANCE"), Amount(bs, "RESULT", "BALANCE")));
        Assert.Equal(50.00m, Amount(income, "RESULT", "PERIOD"));
        Assert.Equal(Amount(income, "RESULT", "YTD"), Amount(bs, "RESULT", "BALANCE"));
        Assert.Equal(450.00m, Amount(bsUnclosed, "RESULT", "BALANCE"));
        foreach (var row in bs.Rows.Where(r => r.Cells.Count > 0))
        {
            var expected = HasRow(bsUnclosed, row.Code) ? Amount(bsUnclosed, row.Code, "PRIOR") : 0m;
            Assert.Equal(expected, Amount(bs, row.Code, "PRIOR"));
        }

        Assert.Equal(2500.00m, Amount(bs, "EQUITY", "PRIOR"));
        Assert.Empty(bs.Checks.UnbalancedColumns);
    }

    // ---- YE74, YE75, YE80: the trial balance after and before closing ---------------------------------------------

    [Fact]
    public async Task YE74_the_trial_balance_is_after_closing_in_december_and_opens_january_without_income_or_expense_rows()
    {
        // [SCENARIO] YE74: TB December 2026: 3000 opening −1000.00, debit 1500.00, credit 500.00, net 1000.00, closing 0;
        // 4000 300.00, 0, 300.00, −300.00, 0; 4100 800.00, 0, 800.00, −800.00, 0; 2950 0, 0, 400.00, −400.00, −400.00;
        // ACCOUNTS closing 0. TB January 2027: openings 1000 2940.00, 1200 620.00, 2100 −300.00, 2410 −360.00, 2900
        // −2500.00, 2950 −400.00; no income or expense rows.
        var kernel = Closed();

        var december = await Run(kernel, StandardReports.TrialBalance, December());
        Assert.Equal((-1000.00m, 1500.00m, 500.00m, 1000.00m, 0m), Tb(december, Revenue));
        Assert.Equal((300.00m, 0m, 300.00m, -300.00m, 0m), Tb(december, Purchases));
        Assert.Equal((800.00m, 0m, 800.00m, -800.00m, 0m), Tb(december, Salaries));
        Assert.Equal((0m, 0m, 400.00m, -400.00m, -400.00m), Tb(december, Retained));
        Assert.Equal(0m, Amount(december, "ACCOUNTS", "CLOSING"));
        Assert.Equal(Amount(december, "ACCOUNTS", "DEBIT"), Amount(december, "ACCOUNTS", "CREDIT"));

        var january = await Run(kernel, StandardReports.TrialBalance, Period(D(1, 1, 2027), D(1, 31, 2027)));
        Assert.Equal(
            [("ACCOUNTS:1000", 2940.00m), ("ACCOUNTS:1200", 620.00m), ("ACCOUNTS:2100", -300.00m), ("ACCOUNTS:2410", -360.00m), ("ACCOUNTS:2900", -2500.00m), ("ACCOUNTS:2950", -400.00m)],
            january.Rows.Where(r => r.Parent == "ACCOUNTS").Select(r => (r.Code, Cell(january, r.Code, "OPENING").Amount!.Value)).ToArray());
    }

    [Fact]
    public async Task YE75_a_trial_balance_with_every_column_excluding_closing_entries_is_the_trial_balance_before_closing()
    {
        // [SCENARIO] YE75: TBPRE (TB with every column closingEntries Exclude), December 2026, after YE10: 3000 closing
        // −1500.00, 4000 300.00, 4100 800.00, no 2950 row. It equals TB December on the books before the close.
        var kernel = Closed();
        Given(kernel, TbPre());

        var pre = await Run(kernel, "TBPRE", December());

        Assert.Equal(-1500.00m, Amount(pre, "ACCOUNTS:3000", "CLOSING"));
        Assert.Equal((300.00m, 800.00m), (Amount(pre, "ACCOUNTS:4000", "CLOSING"), Amount(pre, "ACCOUNTS:4100", "CLOSING")));
        Assert.False(HasRow(pre, "ACCOUNTS:2950"));
        AssertRows(pre, Rows(await Run(Givens(), StandardReports.TrialBalance, December())));
        Assert.All(pre.Rows.SelectMany(r => r.Cells), c => Assert.Equal(ClosingEntries.Exclude, c.Query.ClosingEntries));
    }

    [Fact]
    public async Task YE80_after_the_close_and_its_reversal_the_trial_balance_shows_both_and_the_balance_sheet_is_as_before()
    {
        // [SCENARIO] YE80: YE50 (closed, then reversed). TB December 2026: 3000 opening −1000.00, debit 1500.00, credit
        // 2000.00, net −500.00, closing −1500.00; 2950 opening 0, debit 400.00, credit 400.00, net 0, closing 0 (listed:
        // it has non-zero cells); 4000 debit 300.00, credit 300.00, closing 300.00. BS to 31 Dec 2026 as before the close.
        var kernel = Reopened();

        var tb = await Run(kernel, StandardReports.TrialBalance, December());
        var bs = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(12, 31)));

        Assert.Equal((-1000.00m, 1500.00m, 2000.00m, -500.00m, -1500.00m), Tb(tb, Revenue));
        Assert.Equal((0m, 400.00m, 400.00m, 0m, 0m), Tb(tb, Retained));
        Assert.Equal((300.00m, 300.00m, 300.00m, 0m, 300.00m), Tb(tb, Purchases));
        AssertRows(bs, Rows(await Run(Givens(), StandardReports.BalanceSheet, BsTo(D(12, 31)))));
    }

    // ---- YE76, YE77: explain and the G/L detail -------------------------------------------------------------------

    [Fact]
    public async Task YE76_an_income_statement_cell_explains_without_the_closing_entry_and_a_trial_balance_cell_with_it()
    {
        // [SCENARIO] YE76: explain IS (INCOME, YTD): the cell's query carries closingEntries Exclude and lists E2 and E7
        // only. Explain TB (ACCOUNTS:3000, DEBIT): it lists YE2026-12 line 0 (closing true); the kernel explain of that line
        // names the command that posted it (test.close in increment A, year-end.close in B).
        var kernel = Closed();
        var reports = Reports(kernel);

        var income = await Run(kernel, StandardReports.IncomeStatement, December());
        var incomeCell = Cell(income, "INCOME", "YTD");
        Assert.Equal(ClosingEntries.Exclude, incomeCell.Query.ClosingEntries);
        var explainedIncome = await reports.ExplainCellAsync(incomeCell.Query, cancellationToken: Ct);
        Assert.Equal(1500.00m, explainedIncome.Amount);
        Assert.Equal(["INV-1", "INV-3"], explainedIncome.Lines.Select(l => l.DocumentNo).ToArray());
        Assert.All(explainedIncome.Lines, l => Assert.False(l.Closing));

        var tb = await Run(kernel, StandardReports.TrialBalance, December());
        var debitCell = Cell(tb, "ACCOUNTS:3000", "DEBIT");
        Assert.Equal(ClosingEntries.Include, debitCell.Query.ClosingEntries);
        var explainedDebit = await reports.ExplainCellAsync(debitCell.Query, cancellationToken: Ct);
        Assert.Equal(1500.00m, explainedDebit.Amount);
        var line = Assert.Single(explainedDebit.Lines);
        Assert.Equal(("YE2026-12", 0, 1500.00m, true), (line.DocumentNo, line.Index, line.Amount, line.Closing));

        var kernelExplain = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(line.Sequence, line.Index)), Ct);
        var entry = Assert.Single(kernelExplain!.Entries);
        Assert.Equal(TestClosingModule.CloseName, entry.Command.CommandName);
        Assert.True(Assert.Single(entry.Lines).Closing);
    }

    [Fact]
    public async Task YE76_a_cell_of_an_exclude_column_explains_to_its_amount_without_closing_lines()
    {
        // [SCENARIO] YE76 / R93 with Exclude: TBPRE's (ACCOUNTS:3000, CLOSING) explains to −1500.00 from E2 and E7, never
        // YE2026-12; TB's (ACCOUNTS:3000, CLOSING) explains to 0 with all three entries.
        var kernel = Closed();
        Given(kernel, TbPre());
        var reports = Reports(kernel);

        var pre = Cell(await Run(kernel, "TBPRE", December()), "ACCOUNTS:3000", "CLOSING");
        var after = Cell(await Run(kernel, StandardReports.TrialBalance, December()), "ACCOUNTS:3000", "CLOSING");

        var explainedPre = await reports.ExplainCellAsync(pre.Query, cancellationToken: Ct);
        Assert.Equal((-1500.00m, pre.Amount), (explainedPre.Amount, (decimal?)explainedPre.Amount));
        Assert.Equal(["INV-1", "INV-3"], explainedPre.Lines.Select(l => l.DocumentNo).ToArray());
        var explainedAfter = await reports.ExplainCellAsync(after.Query, cancellationToken: Ct);
        Assert.Equal(0m, explainedAfter.Amount);
        Assert.Equal(["INV-1", "INV-3", "YE2026-12"], explainedAfter.Lines.Select(l => l.DocumentNo).ToArray());
        Assert.Equal([false, false, true], explainedAfter.Lines.Select(l => l.Closing).ToArray());
    }

    [Fact]
    public async Task YE77_the_g_l_detail_of_revenue_in_december_lists_the_closing_line_marked_and_runs_to_zero()
    {
        // [SCENARIO] YE77: G/L detail 3000, December 2026: E7 (−500.00, balance −1500.00) and YE2026-12 (+1500.00, balance
        // 0, closing true).
        var page = await Reports(Closed()).GlDetailAsync(new GlDetailRequest(D(12, 1), D(12, 31), Revenue), Ct);

        var revenue = Assert.Single(page.Accounts);
        Assert.Equal((-1000.00m, 1500.00m, 500.00m, 0m), (revenue.Opening, revenue.Debit, revenue.Credit, revenue.Closing));
        Assert.Equal(
            [("INV-3", -500.00m, -1500.00m, false), ("YE2026-12", 1500.00m, 0m, true)],
            revenue.Lines.Select(l => (l.DocumentNo, l.Amount, l.Balance, l.Closing)).ToArray());
    }

    // ---- YE78, YE79: account list and known at -------------------------------------------------------------------

    [Fact]
    public async Task YE78_the_chart_of_accounts_shows_balances_after_closing()
    {
        // [SCENARIO] YE78: today 10 Jan 2027, account.list: 3000 balance 0.00 and 2950 −400.00.
        var kernel = Closed();
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = D(1, 10, 2027) };
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == FinanceReadNames.AccountList);

        var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        var balances = page.Rows
            .Select(r => JsonElement.Parse(KernelJson.Serialize(r)))
            .ToDictionary(r => r.GetProperty("no").GetString()!, r => r.GetProperty("balance").GetDecimal());
        Assert.Equal((0m, -400.00m, 2940.00m), (balances[Revenue], balances[Retained], balances[Bank]));
    }

    [Fact]
    public async Task YE79_the_balance_sheet_known_at_a_minute_before_the_close_committed_shows_the_figures_before_it()
    {
        // [SCENARIO] YE79: YE10 committed at T; BS to 31 Dec 2026 known at T − 1 minute gives YE71's "before" figures; known
        // at T it gives the "after" ones.
        var kernel = Closed();

        var known = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(12, 31), CloseAt.AddMinutes(-1)));
        var at = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(12, 31), CloseAt));

        Assert.Equal((2500.00m, 400.00m, 3560.00m), (Amount(known, "EQUITY", "BALANCE"), Amount(known, "RESULT", "BALANCE"), Amount(known, "LIAB_EQUITY", "BALANCE")));
        Assert.False(HasRow(known, "EQUITY:2950"));
        Assert.Equal((2900.00m, 0m), (Amount(at, "EQUITY", "BALANCE"), Amount(at, "RESULT", "BALANCE")));
    }

    // ---- YE81: home key figures ----------------------------------------------------------------------------------

    private static T Present<T>(T? section, string name)
        where T : class =>
        section ?? throw new Xunit.Sdk.XunitException($"The {name} section must be present.");

    private static Task<KeyFigures> KeyFiguresAsync(InMemoryKernel kernel, DateOnly asOf) =>
        new KeyFiguresService(kernel.Catalog, new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = asOf }).ReadAsync(new KeyFiguresRequest(asOf), Ct);

    private static (decimal, decimal, decimal) Pl(PeriodFigures p) => (p.Revenue, p.Expenses, p.Profit);

    [Fact]
    public async Task YE81_home_key_figures_keep_profit_and_loss_before_closing_and_the_balance_sheet_after()
    {
        // [SCENARIO] YE81: after YE10, as of 31 Dec 2026: ProfitAndLoss.Month (1–31 Dec) revenue 500.00, expenses 0.00,
        // profit 500.00; YearToDate revenue 1500.00, expenses 1100.00, profit 400.00 (closing entries excluded);
        // BalanceSheet assets 3560.00, liabilities 660.00, equity 2900.00, result 0.00, liabilities and equity 3560.00
        // (included). As of 10 Jan 2027: YearToDateLastYear (1–10 Jan 2026) as without the close; BalanceSheet equity
        // 2900.00, result 0.00.
        var kernel = Closed();
        var unclosed = Givens();

        var yearEnd = await KeyFiguresAsync(kernel, D(12, 31));
        var pl = Present(yearEnd.ProfitAndLoss, "profit and loss");
        Assert.Equal((500.00m, 0m, 500.00m), Pl(pl.Month));
        Assert.Equal((1500.00m, 1100.00m, 400.00m), Pl(Present(pl.YearToDate, "year to date")));
        var sheet = Present(yearEnd.BalanceSheet, "balance sheet");
        Assert.Equal((3560.00m, 660.00m, 2900.00m, 0m, 3560.00m), (sheet.Assets, sheet.Liabilities, sheet.Equity, sheet.Result, sheet.LiabilitiesAndEquity));

        var january = await KeyFiguresAsync(kernel, D(1, 10, 2027));
        var januaryUnclosed = await KeyFiguresAsync(unclosed, D(1, 10, 2027));
        var lastYear = Present(Present(january.ProfitAndLoss, "profit and loss").YearToDateLastYear, "year to date last year");
        Assert.Equal(Pl(Present(Present(januaryUnclosed.ProfitAndLoss, "profit and loss").YearToDateLastYear, "year to date last year")), Pl(lastYear));
        Assert.Equal((new DateOnly(2026, 1, 1), new DateOnly(2026, 1, 10)), (lastYear.From, lastYear.To));
        var januarySheet = Present(january.BalanceSheet, "balance sheet");
        Assert.Equal((2900.00m, 0m), (januarySheet.Equity, januarySheet.Result));
        Assert.Equal((2500.00m, 400.00m), (Present(januaryUnclosed.BalanceSheet, "balance sheet").Equity, Present(januaryUnclosed.BalanceSheet, "balance sheet").Result));
    }

    // ---- YE92, YE93: definitions and the closingEntries column ---------------------------------------------------

    [Fact]
    public async Task YE92_a_definition_saved_before_increment_a_reads_as_include_and_its_history_is_unchanged()
    {
        // [SCENARIO] YE92: a definition saved before (its JSON has no closingEntries) reads as Include: its state
        // deserializes with Include on every column, and running a definition with default columns after YE10 counts the
        // closing entry (3000 closing 0, a 2950 row). Running it adds no version to the record.
        var json = KernelJson.Serialize(TbCopy().Columns[0]);
        var node = System.Text.Json.Nodes.JsonNode.Parse(json)!.AsObject();
        Assert.True(node.Remove("closingEntries"), "The column's JSON must carry closingEntries (one contract).");
        var old = JsonSerializer.Deserialize<ReportColumnDefinition>(node.ToJsonString(), KernelJson.Options)!;
        Assert.Equal(ClosingEntriesColumn.Include, old.ClosingEntries);

        var kernel = Closed();
        Given(kernel, TbCopy());
        var versions = kernel.RecordVersions.Count(v => v.Record == ReportingStreams.Definition(Company, "TBCOPY"));

        var copy = await Run(kernel, "TBCOPY", December());

        AssertRows(copy, Rows(await Run(kernel, StandardReports.TrialBalance, December())));
        Assert.Equal(0m, Amount(copy, "ACCOUNTS:3000", "CLOSING"));
        Assert.Equal(-400.00m, Amount(copy, "ACCOUNTS:2950", "CLOSING"));
        Assert.Equal(versions, kernel.RecordVersions.Count(v => v.Record == ReportingStreams.Definition(Company, "TBCOPY")));
    }

    [Fact]
    public async Task YE93_a_definition_with_an_exclude_column_saves_previews_and_runs_and_without_closing_entries_changes_nothing()
    {
        // [SCENARIO] YE93: a report with a column closingEntries Exclude is saved and previewed; the saved definition keeps
        // Exclude (also after replay); on E1–E5 (no closing entries) it gives R20's TB March exactly, as the TB does.
        var kernel = WithEntries();
        var definition = TbPre();

        var preview = await Reports(kernel).PreviewAsync(definition, March(), Ct);
        Given(kernel, definition);
        var saved = await Run(kernel, "TBPRE", March());

        AssertRows(preview, Rows(saved));
        AssertRows(saved, Rows(await Run(kernel, StandardReports.TrialBalance, March())));
        Assert.Equal((0m, 1240.00m, 0m, 1240.00m, 1240.00m), Tb(saved, Receivables));
        var state = kernel.State<ReportDefinitionState>(ReportingStreams.Definition(Company, "TBPRE"))!;
        Assert.All(state.Columns, c => Assert.Equal(ClosingEntriesColumn.Exclude, c.ClosingEntries));
        var replayed = kernel.Replay().State<ReportDefinitionState>(ReportingStreams.Definition(Company, "TBPRE"))!;
        Assert.All(replayed.Columns, c => Assert.Equal(ClosingEntriesColumn.Exclude, c.ClosingEntries));
    }

    [Fact]
    public async Task YE93_columns_of_one_report_may_differ_and_each_cell_follows_its_own_column()
    {
        // [SCENARIO] YE93 / decision 7: one definition with a Balance column that includes closing entries and one that
        // excludes them shows, after YE10, 3000 at 0 and at −1500.00, and 2950 at −400.00 and 0 side by side; a formula
        // column over them is the closed amount.
        var kernel = Closed();
        Given(kernel, Define(
            "SIDE",
            [AccountsRow("ACCOUNTS", "*", expand: true)],
            [Column("AFTER", ReportColumnType.Balance), Exclude(Column("BEFORE", ReportColumnType.Balance)), FormulaColumn("CLOSED", "AFTER - BEFORE")]));

        var side = await Run(kernel, "SIDE", December());

        Assert.Equal((0m, -1500.00m, 1500.00m), (Amount(side, "ACCOUNTS:3000", "AFTER")!.Value, Amount(side, "ACCOUNTS:3000", "BEFORE")!.Value, Amount(side, "ACCOUNTS:3000", "CLOSED")!.Value));
        Assert.Equal((-400.00m, 0m, -400.00m), (Amount(side, "ACCOUNTS:2950", "AFTER")!.Value, Amount(side, "ACCOUNTS:2950", "BEFORE")!.Value, Amount(side, "ACCOUNTS:2950", "CLOSED")!.Value));
        Assert.Equal((2940.00m, 2940.00m), (Amount(side, "ACCOUNTS:1000", "AFTER")!.Value, Amount(side, "ACCOUNTS:1000", "BEFORE")!.Value));
    }

    [Fact]
    public async Task YE84_simulating_and_executing_the_closing_command_changes_no_report_until_it_commits()
    {
        // [SCENARIO] YE84 with K3 in the reports: a simulation of test.close leaves TB December as before; executing it
        // changes it to YE74's.
        var kernel = Givens();
        var before = await Run(kernel, StandardReports.TrialBalance, December());

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Ye2026()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.True(Assert.Single(simulated.JournalEntries).Closing);
        AssertRows(await Run(kernel, StandardReports.TrialBalance, December()), Rows(before));
        Given(kernel, Ye2026());
        Assert.Equal((-1000.00m, 1500.00m, 500.00m, 1000.00m, 0m), Tb(await Run(kernel, StandardReports.TrialBalance, December()), Revenue));
    }
}
