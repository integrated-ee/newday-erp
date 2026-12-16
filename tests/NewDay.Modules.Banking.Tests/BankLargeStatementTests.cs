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
/// Since #787 (docs/specs/slice-3/bank.md decision 28, B113) one import takes at most 500 lines: the statement is split
/// by <see cref="BankStatementParts.Split"/> and its ten parts are imported one after another, each its own plan within a
/// plan footprint of 1,020 names, as <c>POST /bank/statements</c> imports them.
/// </summary>
public sealed class BankLargeStatementTests(BankLargePostgres postgres) : IClassFixture<BankLargePostgres>
{
    private const int Lines = 5000;

    [Fact]
    public async Task A_statement_of_5000_lines_imports_on_postgres()
    {
        // [SCENARIO] B113
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { MaxPlanFootprint = 1020 }, Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), NewLhv() })
        {
            Assert.True((await pg.ExecuteAsync(P, CommandPlan.Of(command), Ct)).Committed);
        }

        var lines = Enumerable.Range(1, Lines)
            .Select(i => new BankStatementLine(Nov1.AddDays(i % 30), i % 2 == 0 ? 1.00m : -0.50m, null, FormattableString.Invariant($"R{i}"), null, null, null, null, null))
            .ToArray();
        var statement = new BankStatementData(LhvIban, "LHV-BIG-1", Nov1, Nov30, Eur, 0m, lines.Sum(l => l.Amount), lines);
        var split = BankStatementParts.Split(statement, 2);
        Assert.Empty(split.Errors);
        Assert.Equal(10, split.Parts.Count);

        for (var j = 1; j <= split.Parts.Count; j++)
        {
            var part = split.Parts[j - 1];
            var result = await pg.ExecuteAsync(P, CommandPlan.Of(new ImportBankStatement(Id(), Lhv, part.Iban, part.StatementId, part.FromDate, part.ToDate, part.Currency, part.OpeningBalance, part.ClosingBalance, part.Lines)), Ct);

            Assert.True(result.Committed, Json(result.Errors));
            Assert.DoesNotContain(result.Errors, e => e.Code == KernelErrorCodes.PlanTooLarge);
            var imported = Assert.Single(result.Events.Select(e => e.Event).OfType<BankStatementImported>());
            Assert.Equal(
                (FormattableString.Invariant($"LHV-BIG-1~{j}"), 500, 125.00m * (j - 1), 125.00m * j, BankStatementHash.Of(part)),
                (imported.StatementId, imported.LineCount, imported.OpeningBalance, imported.ClosingBalance, imported.ContentHash));
            Assert.Equal(500, result.Events.Count(e => e.Event is BankEntryImported));
        }

        var last = await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, BankEntries.Id(Tenant, Company, Lhv, "LHV-BIG-1~10", 500)), Ct);
        Assert.Equal(BankEntryStatus.Open, Assert.IsType<BankEntryState>(last?.State).Status);
    }
}
