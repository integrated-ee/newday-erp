using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/balance-projection.md section 3 (#303; Villem, 2 Dec 2026: "a customer with 10 million entries over 10
/// years — can I still get the balance?"): the trial balance, income statement, balance sheet, G/L detail and the
/// chart of accounts' balances over ten years of books. Each equals the sum of its journal lines and reads at most a
/// projection row per month and key, and journal entries only of its partial months (BP20–BP22). The reads go through a
/// <see cref="CountingKernelHistory"/> over the in-memory kernel (the interface defaults); BP23 runs the same reports on
/// PostgreSQL.
/// </summary>
public sealed class BalanceProjectionReportTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    /// <summary>Slack for a run's journal position: it may read a few of the newest entries.</summary>
    private const int PositionSlack = 16;

    /// <summary>The keys the ten years post to: (1000), (3000, SALES), (4100, ADMIN).</summary>
    private const int Keys = 3;

    private sealed record Posted(DateOnly Date, TestLine[] Lines);

    private sealed record TenYears(InMemoryKernel Kernel, TestClock Clock, IReadOnlyList<Posted> Entries, IReadOnlyList<Command> Commands);

    /// <summary>
    /// The framework chart with fiscal years 2026–2035; every month of them: 5th Bank +1000.00 / Revenue −1000.00
    /// (SALES), 20th Salaries +300.00 (ADMIN) / Bank −300.00. 240 commands, committed a minute apart from 1 May 2026.
    /// </summary>
    private static List<Command> TenYearCommands(out IReadOnlyList<Posted> entries)
    {
        var commands = new List<Command>(Setup());
        commands.AddRange(Enumerable.Range(2027, 9).Select(year => (Command)new OpenFiscalYear(Fixed(9000 + year), new DateOnly(year, 1, 1))));
        var posted = new List<Posted>();
        var n = 0;
        for (var year = 2026; year <= 2035; year++)
        {
            for (var month = 1; month <= 12; month++)
            {
                var sale = new Posted(D(month, 5, year), [new(Bank, 1000m), new(Revenue, -1000m, Dept: "SALES")]);
                var pay = new Posted(D(month, 20, year), [new(Salaries, 300m, Dept: "ADMIN"), new(Bank, -300m)]);
                commands.Add(Entry(Fixed(20_000 + n++), sale.Date, FormattableString.Invariant($"S{year}{month:00}"), sale.Lines));
                commands.Add(Entry(Fixed(20_000 + n++), pay.Date, FormattableString.Invariant($"P{year}{month:00}"), pay.Lines));
                posted.Add(sale);
                posted.Add(pay);
            }
        }

        entries = posted;
        return commands;
    }

    private static TenYears InMemory()
    {
        var clock = new TestClock(SetupAt);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        var commands = TenYearCommands(out var entries);
        foreach (var command in commands)
        {
            clock.Now = clock.Now.AddMinutes(1);
            Given(kernel, command);
        }

        clock.Now = clock.Now.AddHours(1);
        return new TenYears(kernel, clock, entries, commands);
    }

    /// <summary>The sum of the lines on <paramref name="account"/> dated within the range (debit or credit only when asked).</summary>
    private static decimal Sum(IReadOnlyList<Posted> entries, string account, DateOnly? from, DateOnly? to, int side = 0) =>
        entries.Where(e => (from is null || e.Date >= from) && (to is null || e.Date <= to))
            .SelectMany(e => e.Lines)
            .Where(l => l.Account == account && (side == 0 || Math.Sign(l.Amount) == side))
            .Sum(l => l.Amount);

    private static (ReportService Reports, CountingKernelHistory Counting, ReadScope Scope) Counted(TenYears books, DateOnly? today = null)
    {
        var counting = new CountingKernelHistory(books.Kernel);
        var scope = new ReadScope(Tenant, Company, books.Kernel, books.Kernel, new ExplainService(books.Kernel.Catalog, counting)) { Today = today ?? D(12, 15, 2035) };
        return (new ReportService(scope, books.Clock), counting, scope);
    }

    private static void AssertBounded(CountingKernelHistory counting, int queries, Func<DateOnly, bool> partial, string what)
    {
        Assert.True(counting.ProjectionRows <= queries * 120 * Keys, $"{what} read {counting.ProjectionRows} projection rows; at most {queries * 120 * Keys}.");
        var outside = counting.EntriesRead.Where(e => !partial(e.Entry.PostingDate)).ToArray();
        Assert.True(
            outside.Length <= PositionSlack,
            $"{what} read {counting.EntriesRead.Count} journal entries, {outside.Length} outside its partial months (e.g. {string.Join(", ", outside.Take(5).Select(e => e.Entry.PostingDate))}); at most {PositionSlack}.");
    }

    [Fact]
    public async Task BP20_the_trial_balance_of_a_month_ten_years_in_equals_its_lines_and_reads_rows_not_history()
    {
        // [SCENARIO] BP20: TB March 2035. Bank: opening 77 000.00 (110 months × 700.00), debit 1000.00, credit 300.00, net
        // 700.00, closing 77 700.00; Revenue and Salaries likewise from their lines. The run reads at most 3 × 120 rows per
        // key and no journal entry beyond its position (the month is whole).
        var books = InMemory();
        var (reports, counting, _) = Counted(books);

        var result = await reports.RunAsync("TB", Period(D(3, 1, 2035), D(3, 31, 2035)), Ct);

        Assert.Equal((77_000m, 1000m, 300m, 700m, 77_700m), (
            Amount(result, "ACCOUNTS:1000", "OPENING")!.Value, Amount(result, "ACCOUNTS:1000", "DEBIT")!.Value, Amount(result, "ACCOUNTS:1000", "CREDIT")!.Value,
            Amount(result, "ACCOUNTS:1000", "NET")!.Value, Amount(result, "ACCOUNTS:1000", "CLOSING")!.Value));
        foreach (var account in new[] { Bank, Revenue, Salaries })
        {
            var row = "ACCOUNTS:" + account;
            Assert.Equal(Sum(books.Entries, account, null, D(2, 28, 2035)), Amount(result, row, "OPENING"));
            Assert.Equal(Sum(books.Entries, account, D(3, 1, 2035), D(3, 31, 2035), 1), Amount(result, row, "DEBIT"));
            Assert.Equal(-Sum(books.Entries, account, D(3, 1, 2035), D(3, 31, 2035), -1), Amount(result, row, "CREDIT"));
            Assert.Equal(Sum(books.Entries, account, null, D(3, 31, 2035)), Amount(result, row, "CLOSING"));
        }

        Assert.Equal(0m, Amount(result, "ACCOUNTS", "CLOSING"));
        AssertBounded(counting, 3, _ => false, "TB March 2035");
    }

    [Fact]
    public async Task BP20_a_trial_balance_from_mid_month_to_mid_month_reads_only_its_two_partial_months()
    {
        // [SCENARIO] BP20: TB 10 Mar–20 Jun 2035 equals the line sums and reads journal entries of March and June 2035 only.
        var books = InMemory();
        var (reports, counting, _) = Counted(books);

        var result = await reports.RunAsync("TB", Period(D(3, 10, 2035), D(6, 20, 2035)), Ct);

        foreach (var account in new[] { Bank, Revenue, Salaries })
        {
            var row = "ACCOUNTS:" + account;
            Assert.Equal(Sum(books.Entries, account, null, D(3, 9, 2035)), Amount(result, row, "OPENING"));
            Assert.Equal(Sum(books.Entries, account, D(3, 10, 2035), D(6, 20, 2035)), Amount(result, row, "NET"));
            Assert.Equal(Sum(books.Entries, account, null, D(6, 20, 2035)), Amount(result, row, "CLOSING"));
        }

        AssertBounded(counting, 3, d => (d.Year, d.Month) is (2035, 3) or (2035, 6), "TB 10 Mar–20 Jun 2035");
    }

    [Fact]
    public async Task BP20_the_income_statement_and_balance_sheet_ten_years_in_equal_their_lines_and_read_rows_not_history()
    {
        // [SCENARIO] BP20: IS April 2035: Revenue 1000.00 for the period, 4000.00 year to date; Salaries 300.00 and
        // 1200.00. BS to 30 Apr 2035: Bank 78 400.00 (112 months × 700.00), prior year 70 000.00; it balances. Each run reads
        // at most 2 × 120 rows per key and no journal entry beyond its position.
        var books = InMemory();
        var (reports, counting, _) = Counted(books);

        var income = await reports.RunAsync("IS", Period(D(4, 1, 2035), D(4, 30, 2035)), Ct);
        AssertBounded(counting, 2, _ => false, "IS April 2035");
        counting.Reset();
        var balance = await reports.RunAsync("BS", Period(null, D(4, 30, 2035)), Ct);
        AssertBounded(counting, 2, _ => false, "BS 30 Apr 2035");

        Assert.Equal((1000m, 4000m), (Amount(income, "INCOME:3000", "PERIOD")!.Value, Amount(income, "INCOME:3000", "YTD")!.Value));
        Assert.Equal((300m, 1200m), (Amount(income, "EXPENSES:4100", "PERIOD")!.Value, Amount(income, "EXPENSES:4100", "YTD")!.Value));
        Assert.Equal((78_400m, 70_000m), (Amount(balance, "ASSETS:1000", "BALANCE")!.Value, Amount(balance, "ASSETS:1000", "PRIOR")!.Value));
        Assert.Empty(balance.Checks.UnbalancedColumns);
    }

    [Fact]
    public async Task BP22_the_g_l_detail_of_a_month_ten_years_in_takes_its_opening_from_the_projection()
    {
        // [SCENARIO] BP22: G/L detail of 1000 for March 2035: opening 77 000.00, lines 5 Mar +1000.00 (78 000.00) and 20 Mar
        // −300.00 (77 700.00), closing 77 700.00. It reads journal entries of March 2035 only (the page and its partial
        // months), never the 220 before. From 10 Mar to 20 Jun 2035 the same holds for March to June 2035.
        var books = InMemory();
        var (reports, counting, _) = Counted(books);

        var page = await reports.GlDetailAsync(new GlDetailRequest(D(3, 1, 2035), D(3, 31, 2035), Bank), Ct);

        var bank = Assert.Single(page.Accounts);
        Assert.Equal((77_000m, 1000m, 300m, 77_700m), (bank.Opening, bank.Debit, bank.Credit, bank.Closing));
        Assert.Equal([(1000m, 78_000m), (-300m, 77_700m)], bank.Lines.Select(l => (l.Amount, l.Balance)).ToArray());
        AssertBounded(counting, 4, d => (d.Year, d.Month) is (2035, 3), "G/L detail March 2035");

        counting.Reset();
        var wide = await reports.GlDetailAsync(new GlDetailRequest(D(3, 10, 2035), D(6, 20, 2035), Bank), Ct);
        var wideBank = Assert.Single(wide.Accounts);
        Assert.Equal(Sum(books.Entries, Bank, null, D(3, 9, 2035)), wideBank.Opening);
        Assert.Equal(Sum(books.Entries, Bank, null, D(6, 20, 2035)), wideBank.Closing);
        AssertBounded(counting, 4, d => d >= D(3, 1, 2035) && d <= D(6, 30, 2035), "G/L detail 10 Mar–20 Jun 2035");
    }

    [Fact]
    public async Task BP21_the_chart_of_accounts_shows_balances_as_of_today_from_the_projection()
    {
        // [SCENARIO] BP21: account.list with today 15 Dec 2035: Bank 84 300.00 (119 × 700.00 + 1000.00), Revenue
        // −120 000.00, Salaries 35 700.00; the page reads at most 120 rows per key and journal entries of 1–15 Dec 2035 only.
        var books = InMemory();
        var (_, counting, scope) = Counted(books, D(12, 15, 2035));
        var query = Assert.Single(books.Kernel.Catalog.Queries, q => q.Name == FinanceReadNames.AccountList);

        var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        var balances = page.Rows
            .Select(r => JsonElement.Parse(KernelJson.Serialize(r)))
            .ToDictionary(r => r.GetProperty("no").GetString()!, r => r.GetProperty("balance").GetDecimal());
        Assert.Equal((84_300m, -120_000m, 35_700m), (balances[Bank], balances[Revenue], balances[Salaries]));
        AssertBounded(counting, 1, d => d >= D(12, 1, 2035) && d <= D(12, 15, 2035), "account.list as of 15 Dec 2035");
        Assert.DoesNotContain(counting.EntriesRead, e => e.Entry.PostingDate < D(12, 1, 2035) || e.Entry.PostingDate > D(12, 15, 2035));
    }

    [Fact]
    public async Task BP23_on_postgres_the_ten_year_reports_equal_the_in_memory_ones()
    {
        // [SCENARIO] BP23: the same commands on PostgreSQL: TB March 2035, BS to 30 Apr 2035 and the G/L detail of 1000 for
        // March 2035 give the in-memory results (amounts, rows, lines).
        var memory = InMemory();
        var clock = new TestClock(SetupAt);
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var command in memory.Commands)
        {
            clock.Now = clock.Now.AddMinutes(1);
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        clock.Now = clock.Now.AddHours(1);
        var onPostgres = new ReportService(new ReadScope(Tenant, Company, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel)), clock);
        var inMemory = new ReportService(Scope(memory.Kernel), memory.Clock);
        var knownAt = clock.Now.AddMinutes(-1);

        foreach (var (code, parameters) in new[] { ("TB", Period(D(3, 1, 2035), D(3, 31, 2035), knownAt)), ("BS", Period(null, D(4, 30, 2035), knownAt)) })
        {
            AssertRows(await inMemory.RunAsync(code, parameters, Ct), Rows(await onPostgres.RunAsync(code, parameters, Ct)));
        }

        var request = new GlDetailRequest(D(3, 1, 2035), D(3, 31, 2035), Bank, KnownAt: knownAt);
        var expected = Assert.Single((await inMemory.GlDetailAsync(request, Ct)).Accounts);
        var actual = Assert.Single((await onPostgres.GlDetailAsync(request, Ct)).Accounts);
        Assert.Equal((expected.Opening, expected.Debit, expected.Credit, expected.Closing), (actual.Opening, actual.Debit, actual.Credit, actual.Closing));
        Assert.Equal(expected.Lines.Select(l => (l.PostingDate, l.Amount, l.Balance)), actual.Lines.Select(l => (l.PostingDate, l.Amount, l.Balance)));
        Assert.Equal(77_700m, actual.Closing);
    }
}
