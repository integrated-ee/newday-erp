using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;
using static NewDay.Modules.Reporting.Tests.YearEndLedgerData;
using static NewDay.Modules.Reporting.Tests.YearEndTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/year-end-close.md §7 end to end (#71, increment B): YE70–YE81 after the real <c>year-end.close</c> (and
/// <c>year-end.reopen</c>). Each report equals the one increment A proved with <c>test.close</c> posting the spec's closing
/// entry (so the ledger posts exactly that entry), and the key figures are checked against the spec's numbers.
/// </summary>
public sealed class YearEndBReportTests
{
    public static TheoryData<string, string, string?, string> Reads() => new()
    {
        { "YE70", StandardReports.IncomeStatement, "2026-12-01", "2026-12-31" },
        { "YE71", StandardReports.BalanceSheet, null, "2026-12-31" },
        { "YE72", StandardReports.BalanceSheet, null, "2026-06-30" },
        { "YE73", StandardReports.BalanceSheet, null, "2027-01-31" },
        { "YE73", StandardReports.IncomeStatement, "2027-01-01", "2027-01-31" },
        { "YE74", StandardReports.TrialBalance, "2026-12-01", "2026-12-31" },
        { "YE74", StandardReports.TrialBalance, "2027-01-01", "2027-01-31" },
    };

    private static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [MemberData(nameof(Reads))]
    public async Task YE70_YE74_each_standard_report_after_year_end_close_equals_the_report_on_the_specs_closing_entry(string scenario, string report, string? from, string to)
    {
        // [SCENARIO] YE70–YE74, increment B: the ledger's close gives exactly the reports of the spec's YE2026-12.
        _ = scenario;
        var parameters = Period(from is null ? null : Day(from), Day(to));

        var byLedger = await Run(LedgerClosed(), report, parameters);
        var bySpec = await Run(Closed(), report, parameters);

        AssertRows(byLedger, Rows(bySpec));
    }

    [Fact]
    public async Task YE71_the_balance_sheet_at_the_year_end_after_year_end_close_moves_the_result_into_2950()
    {
        // [SCENARIO] YE71 after the real close.
        var after = await Run(LedgerClosed(), StandardReports.BalanceSheet, BsTo(D(12, 31)));

        Assert.Equal((2500.00m, 400.00m, 2900.00m, 0m, 3560.00m, 3560.00m), (Amount(after, "EQUITY:2900", "BALANCE"), Amount(after, "EQUITY:2950", "BALANCE"), Amount(after, "EQUITY", "BALANCE"), Amount(after, "RESULT", "BALANCE"), Amount(after, "LIAB_EQUITY", "BALANCE"), Amount(after, "ASSETS", "BALANCE")));
        Assert.Empty(after.Checks.UnbalancedColumns);
    }

    [Fact]
    public async Task YE70_YE80_after_year_end_reopen_the_income_statement_is_unchanged_the_trial_balance_shows_both_entries_and_the_balance_sheet_is_as_before()
    {
        // [SCENARIO] YE70 ("the same after YE50") and YE80, by the real reopen.
        var reopened = LedgerReopened();

        var income = await Run(reopened, StandardReports.IncomeStatement, December());
        Assert.Equal((500.00m, 400.00m), (Amount(income, "RESULT", "PERIOD"), Amount(income, "RESULT", "YTD")));

        var tb = await Run(reopened, StandardReports.TrialBalance, December());
        Assert.Equal((-1000.00m, 1500.00m, 2000.00m, -500.00m, -1500.00m), Tb(tb, Revenue));
        Assert.Equal((0m, 400.00m, 400.00m, 0m, 0m), Tb(tb, Retained));
        Assert.Equal((300.00m, 300.00m, 300.00m, 0m, 300.00m), Tb(tb, Purchases));
        AssertRows(await Run(reopened, StandardReports.BalanceSheet, BsTo(D(12, 31))), Rows(await Run(LedgerGivens(), StandardReports.BalanceSheet, BsTo(D(12, 31)))));
    }

    [Fact]
    public async Task YE75_the_trial_balance_before_closing_after_year_end_close()
    {
        // [SCENARIO] YE75 by the real close.
        var kernel = LedgerClosed();
        Given(kernel, TbPre());

        var pre = await Run(kernel, "TBPRE", December());

        Assert.Equal(-1500.00m, Amount(pre, "ACCOUNTS:3000", "CLOSING"));
        Assert.Equal((300.00m, 800.00m), (Amount(pre, "ACCOUNTS:4000", "CLOSING"), Amount(pre, "ACCOUNTS:4100", "CLOSING")));
        Assert.False(HasRow(pre, "ACCOUNTS:2950"));
    }

    [Fact]
    public async Task YE76_kernel_explain_of_a_closing_line_names_year_end_close()
    {
        // [SCENARIO] YE76: the TB cell (ACCOUNTS:3000, DEBIT) lists YE2026-12 line 0 (closing); the kernel explain of that
        // line names the command year-end.close.
        var kernel = LedgerClosed();
        var tb = await Run(kernel, StandardReports.TrialBalance, December());
        var explained = await Reports(kernel).ExplainCellAsync(Cell(tb, "ACCOUNTS:3000", "DEBIT").Query, cancellationToken: Ct);
        var line = Assert.Single(explained.Lines);
        Assert.Equal(("YE2026-12", 0, 1500.00m, true), (line.DocumentNo, line.Index, line.Amount, line.Closing));

        var kernelExplain = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(line.Sequence, line.Index)), Ct);

        var entry = Assert.Single(kernelExplain!.Entries);
        Assert.Equal("year-end.close", entry.Command.CommandName);
        Assert.True(entry.Closing);
        Assert.True(Assert.Single(entry.Lines).Closing);
    }

    [Fact]
    public async Task YE77_the_g_l_detail_of_revenue_after_year_end_close()
    {
        // [SCENARIO] YE77 by the real close.
        var page = await Reports(LedgerClosed()).GlDetailAsync(new GlDetailRequest(D(12, 1), D(12, 31), Revenue), Ct);

        var revenue = Assert.Single(page.Accounts);
        Assert.Equal(
            [("INV-3", -500.00m, -1500.00m, false), ("YE2026-12", 1500.00m, 0m, true)],
            revenue.Lines.Select(l => (l.DocumentNo, l.Amount, l.Balance, l.Closing)).ToArray());
    }

    [Fact]
    public async Task YE78_the_chart_of_accounts_after_year_end_close()
    {
        // [SCENARIO] YE78 by the real close: today 10 Jan 2027, 3000 0.00 and 2950 −400.00.
        var kernel = LedgerClosed();
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = D(1, 10, 2027) };
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == FinanceReadNames.AccountList);

        var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        var balances = page.Rows
            .Select(r => JsonElement.Parse(KernelJson.Serialize(r)))
            .ToDictionary(r => r.GetProperty("no").GetString()!, r => r.GetProperty("balance").GetDecimal());
        Assert.Equal((0m, -400.00m), (balances[Revenue], balances[Retained]));
    }

    [Fact]
    public async Task YE79_the_balance_sheet_known_before_year_end_close_committed_shows_the_figures_before_it()
    {
        // [SCENARIO] YE79 by the real close.
        var kernel = LedgerClosed();

        var known = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(12, 31), CloseAt.AddMinutes(-1)));
        var at = await Run(kernel, StandardReports.BalanceSheet, BsTo(D(12, 31), CloseAt));

        Assert.Equal((2500.00m, 400.00m), (Amount(known, "EQUITY", "BALANCE"), Amount(known, "RESULT", "BALANCE")));
        Assert.False(HasRow(known, "EQUITY:2950"));
        Assert.Equal((2900.00m, 0m), (Amount(at, "EQUITY", "BALANCE"), Amount(at, "RESULT", "BALANCE")));
    }

    [Fact]
    public async Task YE81_home_key_figures_after_year_end_close()
    {
        // [SCENARIO] YE81 by the real close.
        var kernel = LedgerClosed();

        var figures = await new KeyFiguresService(kernel.Catalog, new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = D(12, 31) }).ReadAsync(new KeyFiguresRequest(D(12, 31)), Ct);

        var pl = figures.ProfitAndLoss!;
        Assert.Equal((500.00m, 0m, 500.00m), (pl.Month.Revenue, pl.Month.Expenses, pl.Month.Profit));
        Assert.Equal((1500.00m, 1100.00m, 400.00m), (pl.YearToDate!.Revenue, pl.YearToDate.Expenses, pl.YearToDate.Profit));
        var sheet = figures.BalanceSheet!;
        Assert.Equal((3560.00m, 660.00m, 2900.00m, 0m, 3560.00m), (sheet.Assets, sheet.Liabilities, sheet.Equity, sheet.Result, sheet.LiabilitiesAndEquity));
    }

    [Fact]
    public async Task YE15a_after_a_remap_the_trial_balance_filtered_by_dept_sales_in_slot_2_closes_revenue_to_zero()
    {
        // [SCENARIO] YE15a, the report half: REGION becomes slot 1 and DEPT slot 2 on 1 Jul 2026; E7 (posted after, as a
        // general journal, so finance fills the slots from the new setup) carries REGION NORTH and DEPT SALES. TB December
        // filtered by DEPT=SALES (now slot 2) shows 3000: opening 0 (E2's SALES is in slot 1), debit 500.00 (the closing
        // line of the (NORTH, SALES) key), credit 500.00 (E7), closing 0.
        var clock = new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(LedgerModules()), clock);
        kernel.DefineNumberSeries(new NumberSeriesDefinition(LedgerNumberSeries.Journal, "GJ-", 0), 0, Company);
        Given(kernel, [.. Setup(), Account(Retained, "Retained earnings", AccountCategory.Equity, Fixed(19)), new OpenFiscalYear(Fixed(26), new DateOnly(2027, 1, 1))]);
        Given(kernel, new CreateDimension(Id(), "REGION", "Region"), new CreateDimensionValue(Id(), "REGION", "NORTH", "North"), new CreateDimensionValue(Id(), "REGION", "SOUTH", "South"));
        Given(kernel, Entries());
        Given(kernel, new SetGlobalDimensions(Id(), "REGION", "DEPT", null, null));
        Given(kernel, new PostJournal(Id(), D(12, 10), "INV-3", [
            new JournalLineInput(Receivables, 620.00m),
            new JournalLineInput(Revenue, -500.00m, Dimensions: [new DimensionValueRef("REGION", "NORTH"), new DimensionValueRef("DEPT", "SALES")]),
            new JournalLineInput(Vat, -120.00m)]));
        Given(kernel, [.. CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
        Given(kernel, new CloseFiscalYear(Id(), Y2026));

        var sales = await Run(kernel, StandardReports.TrialBalance, Period(D(12, 1), D(12, 31), null, new DimensionFilter("DEPT", "SALES")));

        Assert.Equal((0m, 500.00m, 500.00m, 0m, 0m), Tb(sales, Revenue));
        var unfiltered = await Run(kernel, StandardReports.TrialBalance, December());
        Assert.Equal(0m, Amount(unfiltered, "ACCOUNTS:3000", "CLOSING"));
    }
}
