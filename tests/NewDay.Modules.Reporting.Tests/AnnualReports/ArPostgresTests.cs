using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Ledger;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md AR7 and decision 8 on the PostgreSQL kernel (needs Docker): the read's four legs come
/// from one journal batch at the read instant, so <c>knownAt</c> is honoured and the journal position is the batch's.
/// </summary>
public sealed class ArPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        }
    }

    private static ReadScope ScopeOf(PostgresKernel kernel) =>
        new(Tenant, Company, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel))
        {
            Committed = kernel,
            Rules = ReadSideRules.For(kernel.Catalog, kernel, TestContexts.Default),
            Today = On,
        };

    [Fact]
    public async Task AR7_on_postgres_known_at_before_a_posting_leaves_it_out_and_the_position_is_the_batchs()
    {
        // [SCENARIO] AR7 on PostgreSQL: the givens, then 31 Dec 2026: 4100 +50.00 (DEPT ADMIN) / 1000 −50.00 committed at T2.
        var clock = new TestClock(SetupAt);
        var setup = new ArSetup();
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), ArModules(setup), new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(kernel, SetupCommands(setup, TestContexts.Default));
        var entries = Entries();
        for (var i = 0; i < entries.Length; i++)
        {
            clock.Now = CommitOf(i + 1);
            await GivenAsync(kernel, entries[i]);
        }

        clock.Now = E7At;
        await GivenAsync(kernel, E7());
        clock.Now = PeriodsClosedAt;
        await GivenAsync(kernel, [.. YearEndLedgerData.CloseMonths(11), new SetLedgerSetup(Id(), YearEndResultAccount: Retained)]);
        clock.Now = T2;
        await GivenAsync(kernel, Entry(Id(), D(12, 31), "GJ-T2", new(Salaries, 50.00m, Dept: "ADMIN"), new(Bank, -50.00m)));
        var scope = ScopeOf(kernel);
        var reader = new AnnualReportReader(scope);

        var before = await reader.GetAsync(Definition, Y2026, On, T2.AddMinutes(-1), Ct);
        var now = await reader.GetAsync(Definition, Y2026, On, null, Ct);

        Assert.Equal(Expected(Ar1Current), CurrentText(before));
        Assert.Equal((-850.00m, 350.00m, 2890.00m, 350.00m), (Current(now, "STAFF"), Current(now, "PROFIT"), Current(now, "CASH"), Current(now, "RESULT")));
        var reports = new ReportService(scope);
        var tbBefore = await reports.RunAsync(StandardReports.TrialBalance, Period(null, D(12, 31), T2.AddMinutes(-1)), Ct);
        var tbNow = await reports.RunAsync(StandardReports.TrialBalance, Period(null, D(12, 31)), Ct);
        Assert.Equal(tbBefore.JournalPosition, before.JournalPosition);
        Assert.Equal(tbNow.JournalPosition, now.JournalPosition);
        Assert.True(now.JournalPosition > before.JournalPosition);

        // The legs explain on PostgreSQL to the amounts, at the read instant.
        var cash = Line(before, "CASH").Current!;
        var explained = 0m;
        foreach (var leg in cash.Legs)
        {
            Assert.Equal(before.ReadAt, leg.KnownAt);
            explained += (await reports.ExplainCellAsync(leg, 200, Ct)).Amount;
        }

        Assert.Equal(2940.00m, explained);
        var again = await reader.GetAsync(Definition, Y2026, On, T2.AddMinutes(-1), Ct);
        Assert.Equal(before.File!.Content, again.File!.Content);
    }
}
