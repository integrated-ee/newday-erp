using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Banking.Tests.BankPartsTestData;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>A throwaway PostgreSQL 17 server for the #787 line cap tests (Testcontainers; needs Docker).</summary>
public sealed class BankLineCapPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The #787 erratum of docs/specs/slice-3/bank.md on the PostgreSQL kernel with a small plan footprint limit: B110 with
/// <c>MaxPlanFootprint</c> 20 and B122's void within 520. The givens are committed with the default limit and the
/// database is then opened again with the small one (the limit is the kernel's option, read at start).
/// </summary>
public sealed class BankLineCapPostgresTests(BankLineCapPostgres postgres) : IClassFixture<BankLineCapPostgres>
{
    /// <summary>A database with the company, the pack and LHV (and <paramref name="more"/>), committed with the default limit.</summary>
    private async Task<string> GivenAsync(params Command[] more)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var setup = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        Command[] all = [NewCompany(), ApplyPack(), NewLhv(), .. more];
        foreach (var command in all)
        {
            var result = await setup.ExecuteAsync(P, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"Given {command.GetType().Name}: {Json(result.Errors)}");
        }

        return database;
    }

    private static Task<PostgresKernel> OpenAsync(string database, int limit) =>
        PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { MaxPlanFootprint = limit }, Ct);

    [Fact]
    public async Task B110_with_a_footprint_limit_of_20_BIG_is_refused_too_many_lines_not_plan_too_large_and_the_simulation_gives_the_same()
    {
        // [SCENARIO] B110
        await using var pg = await OpenAsync(await GivenAsync(), 20);

        var executed = await pg.ExecuteAsync(P, CommandPlan.Of(Import(Big())), Ct);
        var simulated = await pg.SimulateAsync(P, CommandPlan.Of(Import(Big())), Ct);

        Assert.False(executed.Committed);
        foreach (var result in new[] { executed, simulated })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((BankErrors.StatementTooManyLines, "lines", "document-max-lines"), (error.Code, error.Field, error.Rule));
            Assert.Equal("500", error.Args?["max"]);
            Assert.Equal("bank-statement.import", error.Suggestion?.Command);
        }

        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Null(await pg.GetStateAsync(Tenant, BankStreams.Statement(Company, Lhv, BigId), Ct));
        Assert.Null(await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, EntryId(BigId, 1)), Ct));
    }

    [Fact]
    public async Task B110_with_a_footprint_limit_of_20_BIG_unbalanced_or_outside_its_period_gets_only_those_errors()
    {
        await using var pg = await OpenAsync(await GivenAsync(), 20);

        var unbalanced = await pg.SimulateAsync(P, CommandPlan.Of(Import(Big(closing: 1250.01m))), Ct);
        var outside = await pg.SimulateAsync(P, CommandPlan.Of(Import(Big(change: (_, l) => l with { BookingDate = Dec1 }))), Ct);

        var u = Assert.Single(unbalanced.Errors);
        Assert.Equal((BankErrors.StatementUnbalanced, "closingBalance"), (u.Code, u.Field));
        Assert.Equal(5000, outside.Errors.Count);
        Assert.All(outside.Errors, e => Assert.Equal(BankErrors.StatementLineOutsidePeriod, e.Code));
        Assert.Null(await pg.GetStateAsync(Tenant, BankStreams.Statement(Company, Lhv, BigId), Ct));
    }

    [Fact]
    public async Task B122_voiding_a_part_of_500_entries_fits_a_footprint_of_520()
    {
        // [SCENARIO] B122: the void reads and appends to at most 500 entries, about 505 names.
        var parts = ExpectedParts(Big("LHV-V", 1000));
        var database = await GivenAsync([.. parts.Select(p => (Command)Import(p))]);
        await using var pg = await OpenAsync(database, 520);

        var voided = await pg.ExecuteAsync(P, CommandPlan.Of(new VoidBankStatement(Id(), Lhv, "LHV-V~2", "wrong file")), Ct);

        Assert.True(voided.Committed && voided.Succeeded, Json(voided.Errors));
        Assert.Single(voided.Events, e => e.Event is BankStatementVoided);
        Assert.Equal(500, voided.Events.Count(e => e.Event is BankEntryVoided));
        var first = await pg.GetStateAsync(Tenant, BankStreams.Statement(Company, Lhv, "LHV-V~1"), Ct);
        Assert.False(Assert.IsType<BankStatementState>(first?.State).Voided);
    }
}
