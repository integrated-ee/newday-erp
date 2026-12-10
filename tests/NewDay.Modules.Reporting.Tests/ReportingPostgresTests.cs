using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class ReportingPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Reports on the PostgreSQL kernel (needs Docker) give the same numbers as in memory for the same commands at the same
/// commit times: the trial balance now and as known at 1 May (R40, R41), a cell explanation (R50, R56), the G/L detail
/// (R60) and a saved definition (R29).
/// </summary>
public sealed class ReportingPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static readonly DateTimeOffset MayFirstTen = new(2026, 5, 1, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Section 3's script, with the commit time of each command.</summary>
    private static (DateTimeOffset At, Command Command)[] Script() =>
    [
        .. Setup().Select(c => (SetupAt, c)),
        .. Entries().Select((e, i) => (CommitOf(i + 1), (Command)e)),
        (ReversalAt, E2Reversal()),
        (CorrectionAt, E2b()),
        (CorrectionAt.AddMinutes(1), Pl(Fixed(400))),
    ];

    private static async Task PlayAsync(IKernel kernel, TestClock clock)
    {
        foreach (var (at, command) in Script())
        {
            clock.Now = at;
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static async Task<string> ReadAllAsync(ReportService reports)
    {
        var then = await reports.RunAsync(StandardReports.TrialBalance, March(MayFirstTen), Ct);
        var now = await reports.RunAsync(StandardReports.TrialBalance, March(), Ct);
        var pl = await reports.RunAsync("PL", March(), Ct);
        var bs = await reports.RunAsync(StandardReports.BalanceSheet, Period(null, D(4, 30), MayFirstTen), Ct);
        var cellThen = await reports.ExplainCellAsync(Cell(then, "ACCOUNTS:1200", "CLOSING").Query, cancellationToken: Ct);
        var cellNow = await reports.ExplainCellAsync(Cell(now, "ACCOUNTS:1200", "DEBIT").Query, cancellationToken: Ct);
        var detail = await reports.GlDetailAsync(new GlDetailRequest(D(3, 1), D(4, 30), "1*,3*", Limit: 3), Ct);

        Assert.True(then.JournalPosition > 0 && then.JournalPosition < now.JournalPosition, $"Positions {then.JournalPosition} and {now.JournalPosition}.");
        return string.Join(
            Environment.NewLine,
            Text(Rows(then)),
            Text(Rows(now)),
            Text(Rows(pl)),
            Text(Rows(bs)),
            Json(bs.Checks),
            $"{cellThen.Amount} {Json(cellThen.Accounts)} {Json(cellThen.Lines.Select(l => (l.PostingDate, l.DocumentNo, l.Account, l.Amount)))}",
            $"{cellNow.Amount} {Json(cellNow.Accounts)} {Json(cellNow.Lines.Select(l => (l.PostingDate, l.DocumentNo, l.Account, l.Amount)))}",
            Json(detail.Accounts.Select(a => (a.Account, a.Opening, a.Debit, a.Credit, a.Closing, Lines: a.Lines.Select(l => (l.PostingDate, l.DocumentNo, l.Amount, l.Balance))))),
            detail.Next is null ? "last" : "more");
    }

    [Fact]
    public async Task Reports_on_postgres_equal_reports_in_memory()
    {
        var memoryClock = new TestClock(SetupAt);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), memoryClock);
        await PlayAsync(memory, memoryClock);

        var pgClock = new TestClock(SetupAt);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = pgClock }, Ct);
        await PlayAsync(pg, pgClock);

        var inMemory = await ReadAllAsync(Reports(memory));
        var onPostgres = await ReadAllAsync(new ReportService(new ReadScope(Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg))));

        Assert.Equal(inMemory, onPostgres);
        // The comparison must not be between two empty outcomes: the original and corrected 1200 both appear.
        Assert.Contains("ACCOUNTS:1200: 0, 1240, 0, 1240, 1240", inMemory, StringComparison.Ordinal);
        Assert.Contains("ACCOUNTS:1200: 0, 2356, 1240, 1116, 1116", inMemory, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Known_at_on_postgres_uses_the_commit_time_of_the_command()
    {
        var clock = new TestClock(SetupAt);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        await PlayAsync(pg, clock);
        var reports = new ReportService(new ReadScope(Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)));

        var at = await reports.RunAsync(StandardReports.TrialBalance, March(CommitOf(3)), Ct);
        var before = await reports.RunAsync(StandardReports.TrialBalance, March(CommitOf(3).AddTicks(-10)), Ct);

        Assert.Equal(300.00m, Amount(at, "ACCOUNTS:4000", "CLOSING"));
        Assert.DoesNotContain(before.Rows, r => r.Code == "ACCOUNTS:4000");
    }
}
