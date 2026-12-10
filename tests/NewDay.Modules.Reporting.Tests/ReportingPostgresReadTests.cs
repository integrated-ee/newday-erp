using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// The PostgreSQL side of the review of #88 (needs Docker): the G/L detail's keyset cursor past the first page (R62),
/// one consistent read per run while another writer commits (R46, REPEATABLE READ), explaining a cell after a later
/// posting (R47), and a second company's isolation on every read (R87).
/// </summary>
public sealed class ReportingPostgresReadTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static readonly DateTimeOffset KnownAt = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    private sealed record Pg(PostgresKernel Kernel, TestClock Clock) : IAsyncDisposable
    {
        public ReportService Reports(CompanyId? company = null) =>
            new(new ReadScope(Tenant, company ?? Company, Kernel, Kernel.ReadModels, new ExplainService(Kernel.Catalog, Kernel)));

        public async Task GivenAsync(CommandContext context, params Command[] commands)
        {
            foreach (var command in commands)
            {
                var result = await Kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            }
        }

        public ValueTask DisposeAsync() => Kernel.DisposeAsync();
    }

    /// <summary>The framework chart and E1–E5 at their commit times, on a fresh database.</summary>
    private async Task<Pg> WithEntriesAsync(IModule[]? modules = null)
    {
        var clock = new TestClock(SetupAt);
        var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), modules ?? AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        var pg = new Pg(kernel, clock);
        await pg.GivenAsync(TestContexts.Default, Setup());
        var entries = Entries();
        for (var i = 0; i < entries.Length; i++)
        {
            clock.Now = CommitOf(i + 1);
            await pg.GivenAsync(TestContexts.Default, entries[i]);
        }

        return pg;
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task R62_on_postgres_the_cursor_pages_through_every_line_exactly_once(int limit)
    {
        await using var pg = await WithEntriesAsync();
        var reports = pg.Reports();
        var whole = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), KnownAt: KnownAt, Limit: 5000), Ct);

        var lines = new List<(string Account, GlDetailLine Line)>();
        string? after = null;
        var pages = 0;
        do
        {
            var page = await reports.GlDetailAsync(new GlDetailRequest(D(1, 1), D(4, 30), KnownAt: KnownAt, Limit: limit, After: after), Ct);
            Assert.True(page.Accounts.Sum(a => a.Lines.Count) <= limit);
            foreach (var account in page.Accounts)
            {
                var full = whole.Accounts.Single(a => a.Account == account.Account);
                Assert.Equal((full.Opening, full.Debit, full.Credit, full.Closing), (account.Opening, account.Debit, account.Credit, account.Closing));
                lines.AddRange(account.Lines.Select(l => (account.Account, l)));
            }

            after = page.Next;
            Assert.True(++pages < 100, "Paging did not end.");
        }
        while (after is not null);

        Assert.Equal(11, lines.Count);
        Assert.True(pages >= 11 / limit);
        Assert.Equal(
            Json(whole.Accounts.SelectMany(a => a.Lines.Select(l => (a.Account, l)))),
            Json(lines));
    }

    [Fact]
    public async Task R46_on_postgres_runs_hold_together_while_another_writer_commits()
    {
        await using var pg = await WithEntriesAsync();
        var reports = pg.Reports();

        // The writer's entries are stamped an hour before now, as a commit in flight is stamped before it commits:
        // only one snapshot per run (REPEATABLE READ) keeps a run from seeing some of them in one read and not another.
        pg.Clock.Now = DateTimeOffset.UtcNow.AddHours(-1);
        using var stop = new CancellationTokenSource();
        var written = 0;
        var writer = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                var date = written % 2 == 0 ? D(2, 15) : D(3, 15);
                await pg.GivenAsync(TestContexts.Default, Entry(Guid.NewGuid(), date, "W-" + written, new(Bank, 1.00m), new(Revenue, -1.00m)));
                Interlocked.Increment(ref written);
            }
        }, Ct);

        try
        {
            for (var run = 0; run < 40 || Volatile.Read(ref written) < 20; run++)
            {
                Assert.True(run < 2000, "The writer did not get going.");
                var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);
                foreach (var row in tb.Rows.Where(r => r.Parent == "ACCOUNTS"))
                {
                    Assert.Equal(Amount(tb, row.Code, "OPENING") + Amount(tb, row.Code, "NET"), Amount(tb, row.Code, "CLOSING"));
                    Assert.Equal(Amount(tb, row.Code, "DEBIT") - Amount(tb, row.Code, "CREDIT"), Amount(tb, row.Code, "NET"));
                }

                Assert.Equal(0m, Amount(tb, "ACCOUNTS", "CLOSING"));
                Assert.Equal(Amount(tb, "ACCOUNTS", "DEBIT"), Amount(tb, "ACCOUNTS", "CREDIT"));
            }
        }
        finally
        {
            await stop.CancelAsync();
            await writer;
        }
    }

    [Fact]
    public async Task R47_on_postgres_explaining_a_cell_after_a_later_posting_gives_the_cell_s_amount()
    {
        await using var pg = await WithEntriesAsync();
        var reports = pg.Reports();
        var tb = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);

        pg.Clock.Now = DateTimeOffset.UtcNow.AddMinutes(1);
        await pg.GivenAsync(TestContexts.Default, Entry(Guid.NewGuid(), D(3, 15), "LATE-MAR", new(Bank, 10.00m), new(Revenue, -10.00m)));

        var cell = Cell(tb, "ACCOUNTS:1000", "CLOSING");
        var explained = await reports.ExplainCellAsync(cell.Query, cancellationToken: Ct);
        Assert.Equal((2500.00m, 2500.00m), (cell.Amount, explained.Amount));
        Assert.DoesNotContain(explained.Lines, l => l.DocumentNo == "LATE-MAR");
    }

    [Fact]
    public async Task R87_on_postgres_another_company_changes_nothing_and_sees_only_its_own()
    {
        await using var pg = await WithEntriesAsync();
        var before = await pg.Reports().RunAsync(StandardReports.TrialBalance, March(KnownAt), Ct);
        pg.Clock.Now = CommitOf(30);
        await pg.GivenAsync(IsolationTests.InB, IsolationTests.CompanyBCommands());

        var a = await pg.Reports().RunAsync(StandardReports.TrialBalance, March(KnownAt), Ct);
        Assert.Equal(Text(Rows(before)), Text(Rows(a)));
        Assert.Equal(before.JournalPosition, a.JournalPosition);

        var b = pg.Reports(IsolationTests.CompanyB);
        var tbB = await b.RunAsync(StandardReports.TrialBalance, March(KnownAt), Ct);
        Assert.Equal(A(0m, 12.00m, 12.00m, 0m, 0m), Row(tbB, "ACCOUNTS").Cells.Select(c => c.Amount));
        Assert.True(tbB.JournalPosition > a.JournalPosition);

        var explainedInB = await b.ExplainCellAsync(Cell(a, "ACCOUNTS:1200", "CLOSING").Query, cancellationToken: Ct);
        Assert.Equal(5.00m, explainedInB.Amount);
        Assert.Equal(["B-2"], explainedInB.Lines.Select(l => l.DocumentNo));
        var explainedInA = await pg.Reports().ExplainCellAsync(Cell(a, "ACCOUNTS:1200", "CLOSING").Query, cancellationToken: Ct);
        Assert.Equal(["INV-1"], explainedInA.Lines.Select(l => l.DocumentNo));

        var detailA = await pg.Reports().GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: KnownAt, Limit: 2), Ct);
        var detailB = await b.GlDetailAsync(new GlDetailRequest(D(3, 1), D(3, 31), KnownAt: KnownAt), Ct);
        Assert.DoesNotContain(detailA.Accounts.SelectMany(x => x.Lines), l => l.DocumentNo is "B-1" or "B-2");
        Assert.Equal(["B-1", "B-2", "B-1", "B-2"], detailB.Accounts.SelectMany(x => x.Lines).Select(l => l.DocumentNo));
    }

    [Fact]
    public async Task R87_on_postgres_aged_reports_list_only_the_company_s_open_items()
    {
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AgedTestData.AllModules(), cancellationToken: Ct);
        var pg = new Pg(kernel, new TestClock(SetupAt));
        await pg.GivenAsync(TestContexts.Default, [.. AgedTestData.Setup(), .. AgedTestData.Documents()]);
        await pg.GivenAsync(
            IsolationTests.InB,
            new CreateCompany(Guid.NewGuid(), IsolationTests.CompanyB.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateCustomer(Guid.NewGuid(), AgedTestData.CustomerC, "Acme in B", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
            new PostSalesInvoice(Guid.NewGuid(), AgedTestData.CustomerC, AgedTestData.Nov(5), [AgedTestData.Line(10m, 100.00m)]));

        var a = await pg.Reports().AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30)), Ct);
        var b = await pg.Reports(IsolationTests.CompanyB).AgedAsync(new AgedRequest(AgedKind.Receivables, AgedTestData.Nov(30)), Ct);

        Assert.Equal((482.00m, 0m), (a.Total, Assert.Single(a.ControlAccounts).Difference));
        Assert.Equal(["Acme OÜ", "Beta AS"], a.Parties.Select(p => p.Name));
        Assert.Equal((1240.00m, 0m), (b.Total, Assert.Single(b.ControlAccounts).Difference));
        Assert.Equal("Acme in B", Assert.Single(b.Parties).Name);
    }
}
