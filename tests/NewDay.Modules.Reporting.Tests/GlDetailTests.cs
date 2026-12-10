using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>Spec docs/specs/slice-4/reporting.md section 5 (R60–R64): the G/L detail, its paging and its filters.</summary>
public sealed class GlDetailTests
{
    [Fact]
    public async Task R60_G_L_detail_lists_each_account_with_opening_lines_running_balance_and_closing()
    {
        var kernel = WithEntries();
        var page = await Reports(kernel).GlDetailAsync(new GlDetailRequest(D(3, 1), D(4, 30), "1000..1999"), Ct);

        Assert.Null(page.Next);
        Assert.Equal((D(3, 1), D(4, 30)), (page.From, page.To));
        Assert.Equal(["1000", "1200"], page.Accounts.Select(a => a.Account));

        var bank = page.Accounts[0];
        Assert.Equal(("Bank", 2500.00m, 1240.00m, 800.00m, 2940.00m), (bank.Name, bank.Opening, bank.Debit, bank.Credit, bank.Closing));
        Assert.Equal(
            [
                new GlDetailLine(SequenceOf(kernel, E4().CommandId), 0, D(4, 2), "PAY-1", null, 1240.00m, 3740.00m, null),
                new GlDetailLine(SequenceOf(kernel, E5().CommandId), 1, D(4, 15), "SAL-1", null, -800.00m, 2940.00m, null),
            ],
            bank.Lines);

        var receivables = page.Accounts[1];
        Assert.Equal((0m, 1240.00m, 1240.00m, 0m), (receivables.Opening, receivables.Debit, receivables.Credit, receivables.Closing));
        Assert.Equal(
            [
                new GlDetailLine(SequenceOf(kernel, E2().CommandId), 0, D(3, 10), "INV-1", null, 1240.00m, 1240.00m, C),
                new GlDetailLine(SequenceOf(kernel, E4().CommandId), 1, D(4, 2), "PAY-1", null, -1240.00m, 0m, C),
            ],
            receivables.Lines);
        Assert.Equal(SequenceOf(kernel, E5().CommandId), page.JournalPosition);
    }

    [Fact]
    public async Task R61_an_account_with_a_balance_but_no_lines_in_the_period_is_listed_without_lines()
    {
        var page = await Reports(WithEntries()).GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31)), Ct);

        Assert.Equal(["1000", "1200", "2100", "2410", "2900", "3000", "4000"], page.Accounts.Select(a => a.Account));
        var bank = page.Accounts[0];
        Assert.Equal((2500.00m, 0m, 0m, 2500.00m), (bank.Opening, bank.Debit, bank.Credit, bank.Closing));
        Assert.Empty(bank.Lines);
        Assert.Empty(page.Accounts.Single(a => a.Account == "2900").Lines);
    }

    [Fact]
    public async Task R61_lines_of_one_account_are_in_posting_date_order_even_when_committed_out_of_order()
    {
        var clock = new TestClock(SetupAt);
        var kernel = WithEntries(clock);
        clock.Now = CommitOf(40);
        Given(kernel, Entry(Fixed(300), D(3, 5), "LATE-1", new(Receivables, 10.00m), new(Revenue, -10.00m)));

        var page = await Reports(kernel).GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), "1200"), Ct);

        var lines = Assert.Single(page.Accounts).Lines;
        Assert.Equal(["LATE-1", "INV-1"], lines.Select(l => l.DocumentNo));
        Assert.Equal([10.00m, 1250.00m], lines.Select(l => l.Balance));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task R62_paging_gives_the_same_lines_and_totals_as_one_page(int limit)
    {
        var reports = Reports(WithEntries());
        var whole = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), Limit: 500), Ct);
        Assert.Null(whole.Next);

        var lines = new Dictionary<string, List<GlDetailLine>>(StringComparer.Ordinal);
        string? after = null;
        var pages = 0;
        do
        {
            var page = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), Limit: limit, After: after), Ct);
            Assert.True(page.Accounts.Sum(a => a.Lines.Count) <= limit, $"A page of {limit} listed {page.Accounts.Sum(a => a.Lines.Count)} lines.");
            foreach (var account in page.Accounts)
            {
                var full = whole.Accounts.Single(a => a.Account == account.Account);
                Assert.Equal((full.Opening, full.Debit, full.Credit, full.Closing), (account.Opening, account.Debit, account.Credit, account.Closing));
                if (!lines.TryGetValue(account.Account, out var list))
                {
                    lines[account.Account] = list = [];
                }

                list.AddRange(account.Lines);
            }

            after = page.Next;
            Assert.True(++pages < 100, "Paging did not end.");
        }
        while (after is not null);

        Assert.True(pages >= 10 / limit, $"{pages} pages of {limit} for 10 lines.");
        foreach (var account in whole.Accounts.Where(a => a.Lines.Count > 0))
        {
            Assert.Equal(Json(account.Lines), Json(lines[account.Account]));
        }

        Assert.Equal(whole.Accounts.Where(a => a.Lines.Count > 0).Select(a => a.Account), lines.Where(l => l.Value.Count > 0).Select(l => l.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task R63_known_at_and_dimension_filters_apply_to_the_detail()
    {
        var kernel = WithCorrection();
        var reports = Reports(kernel);

        var then = await reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), "1200", new DateTimeOffset(2026, 5, 1, 10, 0, 0, TimeSpan.Zero)), Ct);
        var account = Assert.Single(then.Accounts);
        Assert.Equal([SequenceOf(kernel, E2().CommandId)], account.Lines.Select(l => l.Sequence));
        Assert.Equal(1240.00m, account.Closing);

        var now = await reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), "1200"), Ct);
        Assert.Equal(3, Assert.Single(now.Accounts).Lines.Count);
        Assert.Equal(1116.00m, now.Accounts[0].Closing);

        var admin = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), Dimensions: [new DimensionFilter("DEPT", "ADMIN")]), Ct);
        Assert.Equal(["4000", "4100"], admin.Accounts.Select(a => a.Account));
    }

    [Fact]
    public async Task R64_invalid_requests_are_refused()
    {
        var reports = Reports(WithEntries());

        await AssertRefused(reports.GlDetailAsync(new GlDetailRequest(D(4, 1), D(3, 31)), Ct), ReportingErrors.PeriodInvalid, "from");
        await AssertRefused(reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), Limit: 0), Ct), ReportingErrors.PageInvalid, "limit");
        await AssertRefused(reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), Limit: 5001), Ct), ReportingErrors.PageInvalid, "limit");
        await AssertRefused(reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), After: "garbage"), Ct), ReportingErrors.PageInvalid, "after");
        await AssertRefused(reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), "1999..1000"), Ct), ReportingErrors.SelectorInvalid, "accounts");
    }

    private static async Task AssertRefused(Task<GlDetailPage> read, string code, string field)
    {
        var refused = await Assert.ThrowsAsync<ReportException>(() => read);
        Assert.Equal(field, SingleError(refused, code).Field);
    }
}
