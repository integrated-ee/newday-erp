using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>A throwaway PostgreSQL 17 server for the large statement test (Testcontainers; needs Docker).</summary>
public sealed class BankLargePostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Review of #68: a busy account's monthly statement has thousands of lines. Importing one on the PostgreSQL kernel must
/// work within the server's lock table (every entry is its own stream, every bank reference its own index row).
/// </summary>
public sealed class BankLargeStatementTests(BankLargePostgres postgres) : IClassFixture<BankLargePostgres>
{
    private const int Lines = 5000;

    [Fact]
    public async Task A_statement_of_5000_lines_imports_on_postgres()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewLhv() })
        {
            Assert.True((await pg.ExecuteAsync(P, CommandPlan.Of(command), Ct)).Committed);
        }

        var lines = Enumerable.Range(1, Lines)
            .Select(i => new BankStatementLine(Nov1.AddDays(i % 30), i % 2 == 0 ? 1.00m : -0.50m, null, FormattableString.Invariant($"R{i}"), null, null, null, null, null))
            .ToArray();
        var statement = new ImportBankStatement(Id(), Lhv, LhvIban, "BIG-1", Nov1, Nov30, Eur, 0m, lines.Sum(l => l.Amount), lines);

        var result = await pg.ExecuteAsync(P, CommandPlan.Of(statement), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(Lines, result.Events.Count(e => e.Event is BankEntryImported));
        var last = await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, BankEntries.Id(Tenant, Company, Lhv, "BIG-1", Lines)), Ct);
        Assert.Equal(BankEntryStatus.Open, Assert.IsType<BankEntryState>(last?.State).Status);
    }
}
