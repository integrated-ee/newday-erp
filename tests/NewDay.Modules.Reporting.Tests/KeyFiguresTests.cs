using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/home-key-figures.md section 2 (#403): the key figures of HK-data in memory, figure by figure, with the
/// edge cases (dates around the statement and the postings, zero data, shared G/L accounts, blocked accounts, another
/// company, a leap day, a missing fiscal year, the cap on work counts), and section 3's permissions in process.
/// Every expected amount is the spec's hand-computed number; the cash and control totals are also checked against the
/// journal itself, so a wrong account set fails twice.
/// </summary>
public sealed class KeyFiguresTests
{
    private static CancellationToken Ct => ReportingTestData.Ct;

    private static T Present<T>(T? section, string name)
        where T : class =>
        section ?? throw new Xunit.Sdk.XunitException($"The {name} section must be present.");

    private static (string, string, string, string, decimal, DateOnly?, decimal?, decimal?, int) Bank(BankAccountFigure b) =>
        (b.Code, b.Name, b.Currency, b.GlAccount, b.Balance, b.StatementDate, b.StatementBalance, b.Difference, b.UnclearedEntries);

    private static (decimal Open, decimal Overdue, int OverdueCount, DateOnly? Oldest, int? OldestDays, decimal DueSoon, int DueSoonCount, DateOnly DueSoonTo, decimal Ledger, decimal Difference) Items(OpenItemFigures f) =>
        (f.Open, f.Overdue, f.OverdueCount, f.OldestOverdueDueDate, f.OldestOverdueDays, f.DueSoon, f.DueSoonCount, f.DueSoonTo, f.Ledger, f.Difference);

    private static (DateOnly From, DateOnly To, decimal Revenue, decimal Expenses, decimal Profit) Period(PeriodFigures p) => (p.From, p.To, p.Revenue, p.Expenses, p.Profit);

    // ---- HK10–HK18: HK-data as of today ------------------------------------------------------------------------------

    [Fact]
    public async Task HK10_without_a_date_the_figures_are_as_of_the_company_s_today_in_its_base_currency()
    {
        // [SCENARIO] HK10: no asOf → the company's today (ReadScope.Today, 3 Dec 2026), EUR; a caller permitted
        // everything gets every section.
        var kernel = HkData();

        var figures = await ReadAsync(kernel);

        Assert.Equal((Today, "EUR"), (figures.AsOf, figures.Currency));
        Assert.NotNull(figures.Cash);
        Assert.NotNull(figures.Receivables);
        Assert.NotNull(figures.Payables);
        Assert.NotNull(figures.BalanceSheet);
        Assert.NotNull(figures.ProfitAndLoss);
        Assert.NotNull(figures.Vat);
        Assert.NotEmpty(figures.Work);
    }

    [Fact]
    public async Task HK11_cash_is_the_bank_accounts_g_l_accounts_and_the_marked_cash_accounts_never_an_account_by_its_number()
    {
        // [SCENARIO] HK11: total 8390.50 = 10111 170.50 + 10121 4800.00 + 10122 920.00 + 10124 2500.00; 10500 (an asset,
        // not cash) never counts. Bank accounts by code with the statement of 30 Nov; marked accounts no bank account
        // uses, by number. Each figure links to its list or record.
        var kernel = HkData();

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(8390.50m, cash.Total);
        Assert.Equal(
            LedgerBalance(kernel, Kassa, Today) + LedgerBalance(kernel, LhvEurGl, Today) + LedgerBalance(kernel, LhvUsdGl, Today) + LedgerBalance(kernel, Broker, Today),
            cash.Total);
        Assert.Equal(3, cash.UnclearedEntries);
        Assert.Equal(
            new (string, string, string, string, decimal, DateOnly?, decimal?, decimal?, int)[]
            {
                (LhvEur, "LHV EUR arveldus", "EUR", LhvEurGl, 4800.00m, Nov(30), 4797.50m, -2.50m, 3),
                (LhvUsd, "LHV USD arveldus", Usd, LhvUsdGl, 920.00m, Nov(30), 1000.00m, null, 0),
            },
            cash.BankAccounts.Select(Bank).ToArray());
        Assert.Equal(
            new (string, string, decimal)[] { (Kassa, "Kassa", 170.50m), (Broker, "Maakleri raha", 2500.00m) },
            cash.Accounts.Select(a => (a.Account, a.Name, a.Balance)).ToArray());

        Assert.Equal("List bank-account.list", Text(cash.Link));
        Assert.Equal(["Record company-bank-account?id=LHV-EUR", "Record company-bank-account?id=LHV-USD"], cash.BankAccounts.Select(b => Text(b.Link)).ToArray());
        Assert.Equal(["Record account?id=10111", "Record account?id=10124"], cash.Accounts.Select(a => Text(a.Link)).ToArray());
    }

    [Fact]
    public async Task HK11_the_statement_figures_of_each_bank_account_are_those_of_the_bank_account_list()
    {
        // [SCENARIO] HK50 (e) on HK-data: with the latest statement on or before asOf, a bank account's statement date,
        // balance, difference and uncleared entries are bank-account.list's (bank-web BW46).
        var kernel = HkData();
        var list = kernel.Catalog.Queries.Single(q => q.Name == BankReadNames.AccountList);
        var page = await list.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string>(StringComparer.Ordinal), null, 100), Ct);
        var rows = page.Rows.Cast<BankAccountListRow>().ToDictionary(r => r.Code, StringComparer.Ordinal);

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(rows.Keys.Order(StringComparer.Ordinal), cash.BankAccounts.Select(b => b.Code));
        foreach (var account in cash.BankAccounts)
        {
            var row = rows[account.Code];
            Assert.Equal(
                (row.StatementDate, row.StatementBalance, row.Difference, row.UnclearedEntries, row.Currency, row.GlAccount),
                (account.StatementDate, account.StatementBalance, account.Difference, account.UnclearedEntries, account.Currency, account.GlAccount));
        }
    }

    [Fact]
    public async Task HK12_receivables_are_the_open_items_aged_at_the_date_owed_positive()
    {
        // [SCENARIO] HK12: open 670.08 (SI-1 234.00 after PR-1, SI-4 114.08 from 124.00 USD at 0.92, SI-2 124.00, SI-3
        // 248.00, PR-2 −50.00 unapplied); overdue 184.00 (SI-1 and PR-2, both due before 3 Dec); one overdue invoice
        // still owed, the oldest due 15 Nov (18 days); due in 7 days (3–9 Dec) 238.08 = SI-4 + SI-2, not SI-3 (15 Dec);
        // the posting groups' control account 1200 holds 670.08: no difference.
        var kernel = HkData();

        var receivables = Present((await ReadAsync(kernel)).Receivables, "receivables");

        Assert.Equal((670.08m, 184.00m, 1, (DateOnly?)Nov(15), (int?)18, 238.08m, 2, Dec(9), 670.08m, 0m), Items(receivables));
        Assert.Equal(LedgerBalance(kernel, EstonianAccounts.Receivables, Today), receivables.Ledger);
        Assert.Equal("AgedReport receivables?asOf=2026-12-03", Text(receivables.Link));
    }

    [Fact]
    public async Task HK13_payables_are_owed_positive_with_what_falls_due_this_week()
    {
        // [SCENARIO] HK13: PI-1 600.00 after PM-1 (overdue since 15 Nov), PI-2 300.00 due 4 Dec (due soon), PI-3 500.00
        // due 31 Dec: open 1400.00; 2100's credit 1400.00 reads as 1400.00 owed.
        var kernel = HkData();

        var payables = Present((await ReadAsync(kernel)).Payables, "payables");

        Assert.Equal((1400.00m, 600.00m, 1, (DateOnly?)Nov(15), (int?)18, 300.00m, 1, Dec(9), 1400.00m, 0m), Items(payables));
        Assert.Equal(-LedgerBalance(kernel, EstonianAccounts.Payables, Today), payables.Ledger);
        Assert.Equal("AgedReport payables?asOf=2026-12-03", Text(payables.Link));
    }

    [Fact]
    public async Task HK14_the_balance_sheet_totals_are_the_BS_rows_as_of_the_date()
    {
        // [SCENARIO] HK14: assets 24510.58; liabilities 1578.08 (2100 1400.00 + 2410 178.08); equity 18540.50; result
        // 4392.00 (income 6742.00 − expenses 2350.00 to date); liabilities and equity 24510.58.
        var kernel = HkData();

        var sheet = Present((await ReadAsync(kernel)).BalanceSheet, "balance sheet");

        Assert.Equal((24510.58m, 1578.08m, 18540.50m, 4392.00m, 24510.58m), (sheet.Assets, sheet.Liabilities, sheet.Equity, sheet.Result, sheet.LiabilitiesAndEquity));
        Assert.Equal("Report BS?to=2026-12-03", Text(sheet.Link));
    }

    [Fact]
    public async Task HK15_profit_for_the_month_and_the_year_to_date_next_to_the_same_days_last_year()
    {
        // [SCENARIO] HK15: month 1–3 Dec 2026 200.00 / 500.00 / −300.00; last year 1–3 Dec 2025 1000.00 / 0 / 1000.00
        // (J4 on 4 Dec 2025 is after the day); YTD 742.00 / 2050.00 / −1308.00; YTD last year 6000.00 / 0 / 6000.00.
        var kernel = HkData();

        var pl = Present((await ReadAsync(kernel)).ProfitAndLoss, "profit and loss");

        Assert.Equal((Dec(1), Today, 200.00m, 500.00m, -300.00m), Period(pl.Month));
        Assert.Equal((new DateOnly(2025, 12, 1), new DateOnly(2025, 12, 3), 1000.00m, 0m, 1000.00m), Period(Present(pl.MonthLastYear, "month last year")));
        Assert.Equal((new DateOnly(2026, 1, 1), Today, 742.00m, 2050.00m, -1308.00m), Period(Present(pl.YearToDate, "year to date")));
        Assert.Equal((new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 3), 6000.00m, 0m, 6000.00m), Period(Present(pl.YearToDateLastYear, "year to date last year")));
        Assert.Equal("Report IS?from=2026-12-01&to=2026-12-03", Text(pl.Month.Link));
        Assert.Equal("Report IS?from=2026-01-01&to=2026-12-03", Text(pl.YearToDate!.Link));
        Assert.Equal("Report IS?from=2025-12-01&to=2025-12-03", Text(pl.MonthLastYear!.Link));
    }

    [Fact]
    public async Task HK16_VAT_is_the_booked_VAT_of_the_period_to_file_next()
    {
        // [SCENARIO] HK16: the return with a settlement (KMD; VD declares no payable), the oldest ended period without a
        // filing (November), its tax accounts' movement: 2410 −84.00 − 22.08 − 24.00 → 130.08 to pay, due 20 Dec.
        var kernel = HkData();

        var vat = Present((await ReadAsync(kernel)).Vat, "VAT");

        Assert.Equal(("KMD", Nov(1), Nov(30), Nov(30), (DateOnly?)Dec(20), false, true, 130.08m), (vat.ReturnCode, vat.PeriodStart, vat.PeriodEnd, vat.To, vat.DueDate, vat.Overdue, vat.Ended, vat.Payable));
        Assert.True(vat.ReturnLabels.ContainsKey("et") && vat.ReturnLabels.ContainsKey("en"), "The return's names in both languages.");
        Assert.Equal("VatPeriod KMD?periodStart=2026-11-01", Text(vat.Link));
    }

    [Fact]
    public async Task HK17_once_November_is_filed_VAT_shows_December_so_far_without_November_s_settlement()
    {
        // [SCENARIO] HK17: after vat.file-return KMD November (its settlement dated 30 Nov moves November to the authority
        // account), the period to file next is December, read to 3 Dec: SI-3's 48.00.
        var kernel = HkData(new FileTaxReturn(Id(), "KMD", Nov(1)));

        var vat = Present((await ReadAsync(kernel)).Vat, "VAT");

        Assert.Equal(("KMD", Dec(1), Dec(31), Today, (DateOnly?)new DateOnly(2027, 1, 20), false, false, 48.00m), (vat.ReturnCode, vat.PeriodStart, vat.PeriodEnd, vat.To, vat.DueDate, vat.Overdue, vat.Ended, vat.Payable));
    }

    [Fact]
    public async Task HK18_work_waiting_lists_the_installed_items_in_order_with_counts_labels_and_links()
    {
        // [SCENARIO] HK18: approvals 0; two unmatched bank entries (+200.00 and −2.50); one proposal (the PM-1 line); no
        // inbox or e-invoice item, their modules are not installed.
        var kernel = HkData();

        var work = (await ReadAsync(kernel)).Work;

        Assert.Equal(
            new (string, int, bool, string)[]
            {
                ("approvals", 0, false, "Queue home"),
                ("bank-entries", 2, false, "List bank-entry.list?status=unmatched"),
                ("bank-proposals", 1, false, "List bank-proposal.list"),
                ("pack-updates", 0, false, "Page system-modules"), // #505: finance is in HK-data's catalog; EE is current.
            },
            work.Select(w => (w.Code, w.Count, w.More, Text(w.Link))).ToArray());
        Assert.Equal(
            new (string?, string?)[] { ("Waiting for approval", "Ootab kinnitamist"), ("Bank entries to match", "Sobitamata pangakanded"), ("Bank proposals to confirm", "Kinnitamata pangaettepanekud"), ("Country pack updates", "Riigipaketi uuendused") },
            work.Select(w => (w.Labels.GetValueOrDefault("en"), w.Labels.GetValueOrDefault("et"))).ToArray());
    }

    // ---- HK19–HK20: other dates ---------------------------------------------------------------------------------------

    [Fact]
    public async Task HK19_as_of_30_November_leaves_out_what_was_posted_later()
    {
        // [SCENARIO] HK19: cash without PR-2 (10111 120.50; total 8340.50); receivables without SI-3 and PR-2: open
        // 472.08, overdue SI-1 234.00 (15 days), due to 6 Dec SI-4 114.08; P&L month November (542.00 / 1300.00) and
        // November 2025 (zeros, present: the books reach it); VAT November read to 30 Nov, not ended as of that day.
        var kernel = HkData();

        var figures = await ReadAsync(kernel, Nov(30));

        var cash = Present(figures.Cash, "cash");
        Assert.Equal(8340.50m, cash.Total);
        Assert.Equal(new (string, decimal)[] { (Kassa, 120.50m), (Broker, 2500.00m) }, cash.Accounts.Select(a => (a.Account, a.Balance)).ToArray());
        Assert.Equal((LhvEur, (DateOnly?)Nov(30), (decimal?)4797.50m), (cash.BankAccounts[0].Code, cash.BankAccounts[0].StatementDate, cash.BankAccounts[0].StatementBalance));

        Assert.Equal((472.08m, 234.00m, 1, (DateOnly?)Nov(15), (int?)15, 114.08m, 1, Dec(6), 472.08m, 0m), Items(Present(figures.Receivables, "receivables")));

        var pl = Present(figures.ProfitAndLoss, "profit and loss");
        Assert.Equal((Nov(1), Nov(30), 542.00m, 1300.00m, -758.00m), Period(pl.Month));
        Assert.Equal((new DateOnly(2025, 11, 1), new DateOnly(2025, 11, 30), 0m, 0m, 0m), Period(Present(pl.MonthLastYear, "month last year")));

        var vat = Present(figures.Vat, "VAT");
        Assert.Equal((Nov(1), Nov(30), false, 130.08m), (vat.PeriodStart, vat.To, vat.Ended, vat.Payable));
    }

    [Fact]
    public async Task HK20_a_statement_that_ends_after_the_date_is_not_shown()
    {
        // [SCENARIO] HK20: as of 29 Nov no statement ends on or before the day: no statement date, balance or
        // difference; the uncleared entries are counted now (3).
        var kernel = HkData();

        var cash = Present((await ReadAsync(kernel, Nov(29))).Cash, "cash");

        Assert.All(cash.BankAccounts, b => Assert.Equal(((DateOnly?)null, (decimal?)null, (decimal?)null), (b.StatementDate, b.StatementBalance, b.Difference)));
        Assert.Equal(3, cash.BankAccounts.Single(b => b.Code == LhvEur).UnclearedEntries);
        Assert.Equal(LedgerBalance(kernel, LhvEurGl, Nov(29)), cash.BankAccounts.Single(b => b.Code == LhvEur).Balance);
    }

    // ---- HK21–HK30: edge cases ----------------------------------------------------------------------------------------

    [Fact]
    public async Task HK21_a_company_with_only_its_chart_gets_zeros_not_errors()
    {
        // [SCENARIO] HK21: no bank account, nothing posted, nothing marked: cash 0 with empty lists; open items 0 with no
        // oldest; balance sheet 0; this month and YTD 0 (present), last year null (no fiscal year 2025); VAT the period
        // that contains the day with 0; work counts 0.
        var kernel = ChartOnly();

        var figures = await ReadAsync(kernel);

        var cash = Present(figures.Cash, "cash");
        Assert.Equal((0m, 0, 0, 0), (cash.Total, cash.UnclearedEntries, cash.BankAccounts.Count, cash.Accounts.Count));
        Assert.Equal((0m, 0m, 0, (DateOnly?)null, (int?)null, 0m, 0, Dec(9), 0m, 0m), Items(Present(figures.Receivables, "receivables")));
        Assert.Equal((0m, 0m, 0, (DateOnly?)null, (int?)null, 0m, 0, Dec(9), 0m, 0m), Items(Present(figures.Payables, "payables")));
        var sheet = Present(figures.BalanceSheet, "balance sheet");
        Assert.Equal((0m, 0m, 0m, 0m, 0m), (sheet.Assets, sheet.Liabilities, sheet.Equity, sheet.Result, sheet.LiabilitiesAndEquity));
        var pl = Present(figures.ProfitAndLoss, "profit and loss");
        Assert.Equal((Dec(1), Today, 0m, 0m, 0m), Period(pl.Month));
        Assert.Equal((new DateOnly(2026, 1, 1), Today, 0m, 0m, 0m), Period(Present(pl.YearToDate, "year to date")));
        Assert.Null(pl.MonthLastYear);
        Assert.Null(pl.YearToDateLastYear);
        var vat = Present(figures.Vat, "VAT");
        Assert.Equal(("KMD", Dec(1), 0m), (vat.ReturnCode, vat.PeriodStart, vat.Payable));
        Assert.All(figures.Work, w => Assert.Equal((0, false), (w.Count, w.More)));
    }

    [Fact]
    public async Task HK22_a_G_L_account_shared_by_two_bank_accounts_and_marked_cash_counts_once()
    {
        // [SCENARIO] HK22: LHV-2 on 10121 too, and 10121 marked cash: the total stays 8390.50; both bank accounts show
        // 4800.00; 10121 is not repeated among the cash accounts.
        var kernel = HkData(BankAccount("LHV-2", SecondIban, LhvEurGl), new UpdateAccount(Id(), LhvEurGl, Cash: Optional.Of(true)));

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(8390.50m, cash.Total);
        Assert.Equal(new (string, decimal)[] { ("LHV-2", 4800.00m), (LhvEur, 4800.00m), (LhvUsd, 920.00m) }, cash.BankAccounts.Select(b => (b.Code, b.Balance)).ToArray());
        Assert.Equal([Kassa, Broker], cash.Accounts.Select(a => a.Account).ToArray());
    }

    [Fact]
    public async Task HK23_a_blocked_bank_account_is_still_money()
    {
        // [SCENARIO] HK23: LHV-USD blocked: still listed and counted.
        var kernel = HkData(new UpdateBankAccount(Id(), LhvUsd, Blocked: true));

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(8390.50m, cash.Total);
        Assert.Contains(cash.BankAccounts, b => b.Code == LhvUsd && b.Balance == 920.00m);
    }

    [Fact]
    public async Task HK24_what_is_dated_after_the_day_counts_only_from_its_date()
    {
        // [SCENARIO] HK24: SI-5 (10.00 + VAT = 12.40, dated 10 Dec) and 10121 +77.00 / 40100 −77.00 on 10 Dec: nothing of
        // either on 3 Dec; on 10 Dec both count and the ledger still agrees with the open items.
        var kernel = HkData(
            Sale(CustomerC, Dec(10), Dec(24), 10.00m),
            Journal(Dec(10), "J6", new(LhvEurGl, 77.00m), new(OtherIncome, -77.00m)));

        var before = await ReadAsync(kernel, Today);
        var after = await ReadAsync(kernel, Dec(10));

        Assert.Equal(8390.50m, Present(before.Cash, "cash").Total);
        Assert.Equal((670.08m, 670.08m), (Present(before.Receivables, "receivables").Open, before.Receivables!.Ledger));
        Assert.Equal(200.00m, Present(before.ProfitAndLoss, "profit and loss").Month.Revenue);

        Assert.Equal(8467.50m, Present(after.Cash, "cash").Total);
        var receivables = Present(after.Receivables, "receivables");
        Assert.Equal((682.48m, 682.48m, 0m), (receivables.Open, receivables.Ledger, receivables.Difference));
        Assert.Equal((287.00m, 500.00m), (after.ProfitAndLoss!.Month.Revenue, after.ProfitAndLoss.Month.Expenses));
    }

    [Fact]
    public async Task HK25_a_date_before_1900_is_refused_on_asOf()
    {
        // [SCENARIO] HK25: report.period-invalid on asOf, as every report refuses a date before 1 Jan 1900.
        var kernel = HkData();

        var error = await Assert.ThrowsAsync<ReportException>(() => ReadAsync(kernel, new DateOnly(1899, 12, 31)));

        var invalid = Assert.Single(error.Errors);
        Assert.Equal(("report.period-invalid", "asOf"), (invalid.Code, invalid.Field));
    }

    private static ImportBankStatement UnmatchedLines(int count) => new(
        Id(), LhvEur, LhvEurIban, "S-12", Dec(1), Dec(2), "EUR", 4797.50m, 4797.50m + count,
        [.. Enumerable.Range(1, count).Select(i => new BankStatementLine(Dec(1), 1.00m, Dec(1), "U" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)))]);

    [Fact]
    public async Task HK26_a_work_count_stops_at_100_and_says_there_are_more()
    {
        // [SCENARIO] HK26: 150 more unmatched entries (152 in all): 100 and more; with 98 more (100 in all): 100, not more.
        var many = (await ReadAsync(HkData(UnmatchedLines(150)))).Work.Single(w => w.Code == "bank-entries");
        var exactly = (await ReadAsync(HkData(UnmatchedLines(98)))).Work.Single(w => w.Code == "bank-entries");

        Assert.Equal((100, true), (many.Count, many.More));
        Assert.Equal((100, false), (exactly.Count, exactly.More));
    }

    [Fact]
    public async Task HK26_the_uncleared_count_of_a_bank_account_is_exact_beyond_the_work_cap()
    {
        // [SCENARIO] HK26 with HK11: the bank account's uncleared entries are its own count, not the capped work count.
        var kernel = HkData(UnmatchedLines(150));

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(153, cash.BankAccounts.Single(b => b.Code == LhvEur).UnclearedEntries);
        Assert.Equal(153, cash.UnclearedEntries);
    }

    [Fact]
    public async Task HK27_another_company_of_the_tenant_changes_nothing()
    {
        // [SCENARIO] HK27: company B with the same account numbers, a bank account LHV-EUR on 10121 marked cash and 999.00
        // on it: A's figures are HK11's.
        var kernel = HkData();
        var companyB = new CompanyId(new Guid("00000000-0000-0000-0000-0000004030b2"));
        GivenIn(kernel, Person(companyB), new Command[]
        {
            new CreateCompany(Id(), companyB.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            Account(LhvEurGl, "LHV B", AccountCategory.Asset, cash: true),
            Account(ShareCapital, "Kapital B", AccountCategory.Equity),
            BankAccount(LhvEur, LhvEurIban, LhvEurGl),
            Journal(Nov(5), "B-1", new(LhvEurGl, 999.00m), new(ShareCapital, -999.00m)),
        });

        var cash = Present((await ReadAsync(kernel)).Cash, "cash");

        Assert.Equal(8390.50m, cash.Total);
        Assert.Equal([LhvEur, LhvUsd], cash.BankAccounts.Select(b => b.Code).ToArray());
        Assert.Equal(4800.00m, cash.BankAccounts[0].Balance);
    }

    [Fact]
    public async Task HK28_on_a_leap_day_last_year_ends_on_28_February()
    {
        // [SCENARIO] HK28: as of 29 Feb 2028 (fiscal years to 2028): the month last year is 1–28 Feb 2027, the year to
        // date last year 1 Jan–28 Feb 2027.
        var kernel = HkData(new OpenFiscalYear(Id(), new DateOnly(2027, 1, 1)), new OpenFiscalYear(Id(), new DateOnly(2028, 1, 1)));

        var pl = Present((await ReadAsync(kernel, new DateOnly(2028, 2, 29))).ProfitAndLoss, "profit and loss");

        Assert.Equal((new DateOnly(2028, 2, 1), new DateOnly(2028, 2, 29)), (pl.Month.From, pl.Month.To));
        Assert.Equal((new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 28)), (pl.MonthLastYear!.From, pl.MonthLastYear.To));
        Assert.Equal((new DateOnly(2027, 1, 1), new DateOnly(2027, 2, 28)), (pl.YearToDateLastYear!.From, pl.YearToDateLastYear.To));
    }

    [Fact]
    public async Task HK29_without_last_year_s_fiscal_year_there_is_no_comparison()
    {
        // [SCENARIO] HK29: fiscal year 2025 never opened (and nothing posted in it): last year null; this month and YTD as
        // HK15.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [
            .. Setup().Where(c => c is not OpenFiscalYear),
            BankAccount(LhvEur, LhvEurIban, LhvEurGl),
            JournalEntries()[^1],
            .. HkDocuments(),
        ]);

        var pl = Present((await ReadAsync(kernel)).ProfitAndLoss, "profit and loss");

        Assert.Null(pl.MonthLastYear);
        Assert.Null(pl.YearToDateLastYear);
        Assert.Equal((Dec(1), Today, 200.00m, 500.00m, -300.00m), Period(pl.Month));
        Assert.Equal((new DateOnly(2026, 1, 1), Today, 742.00m, 2050.00m, -1308.00m), Period(Present(pl.YearToDate, "year to date")));
    }

    [Fact]
    public async Task HK30_the_figures_are_deterministic_and_the_replayed_kernel_reads_the_same()
    {
        // [INVARIANT] Replay = state; a read is a function of committed state and read models.
        var kernel = HkData();

        var first = KernelJson.Canonical(await ReadAsync(kernel));
        var second = KernelJson.Canonical(await ReadAsync(kernel));
        var replayed = KernelJson.Canonical(await ReadAsync(kernel.Replay()));

        Assert.Equal(first, second);
        Assert.Equal(first, replayed);
        Assert.Contains("8390.5", first, StringComparison.Ordinal);
    }

    // ---- HK40–HK41: permissions in process -------------------------------------------------------------------------

    [Fact]
    public async Task HK40_without_reporting_read_only_work_is_given_and_no_balance_is_read()
    {
        // [SCENARIO] HK40 (open question 2 decided: cash is financial data): every financial section is null, never an
        // error; work as HK18. Nothing financial is computed: the kernel's balance reads do not run at all.
        var kernel = HkData();
        var history = new CountingKernelHistory(kernel);
        var scope = Scope(kernel, explain: new ExplainService(kernel.Catalog, history));
        var asked = new List<string>();

        var figures = await new KeyFiguresService(kernel.Catalog, scope, operation =>
        {
            asked.Add(operation);
            return operation != "reporting.read";
        }).ReadAsync(new KeyFiguresRequest(), Ct);

        Assert.Equal((Today, "EUR"), (figures.AsOf, figures.Currency));
        Assert.Null(figures.Cash);
        Assert.Null(figures.Receivables);
        Assert.Null(figures.Payables);
        Assert.Null(figures.BalanceSheet);
        Assert.Null(figures.ProfitAndLoss);
        Assert.Null(figures.Vat);
        Assert.Equal(
            new (string, int)[] { ("approvals", 0), ("bank-entries", 2), ("bank-proposals", 1), ("pack-updates", 0) },
            figures.Work.Select(w => (w.Code, w.Count)).ToArray());
        Assert.Contains("reporting.read", asked);

        Assert.Equal(0, history.ProjectionCalls);
        Assert.Empty(history.EntriesRead);
    }

    [Fact]
    public async Task HK41_a_caller_permitted_nothing_still_gets_the_work_card()
    {
        // [SCENARIO] HK41: work needs membership only, which the route checked; nothing is refused.
        var kernel = HkData();

        var figures = await ReadAsync(kernel, permits: _ => false);

        Assert.Equal(3, figures.Work.Count);
        Assert.DoesNotContain(figures.Work, w => w.Code == "pack-updates"); // #505: listed only when permitted countrypack.apply.
        Assert.Null(figures.Cash);
        Assert.Null(figures.Receivables);
        Assert.Null(figures.Vat);
    }
}
