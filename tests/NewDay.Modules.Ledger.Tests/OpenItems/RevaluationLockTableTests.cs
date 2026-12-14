using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;
using static NewDay.Modules.Ledger.Tests.OpenItemsKit;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// A PostgreSQL 17 server of its own with the server's default lock settings (<c>max_locks_per_transaction</c> 64,
/// <c>max_connections</c> 100: a lock table of about 6,400), not the shared server's 1,000 connections, whose lock table
/// would hide the failure G65 is about.
/// </summary>
public sealed class DefaultLocksPostgres : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;
}

/// <summary>
/// Spec month-end §6, G65 (heavy: about 20,000 USD items seeded through commands on PostgreSQL and in memory). Before
/// #301 the revaluation and the close blocker read every invoice and credit memo since the first period, each a shared
/// advisory lock in phase 2, and failed with SQLSTATE 53200 (out of shared memory) instead of a typed refusal.
/// </summary>
public sealed class RevaluationLockTableTests(DefaultLocksPostgres postgres) : IClassFixture<DefaultLocksPostgres>
{
    /// <summary>
    /// G62's large company: 200 open, 19,800 closed before November. The spec's smaller alternative (6,800 closed, 7,000 reads)
    /// did not exhaust the lock table of postgres:17 with default settings: the release before read 7,038 streams and still
    /// committed, so it would not show the failure (spec question in the report).
    /// </summary>
    private const int ClosedBeforeNovember = 19_800;

    private static string Describe(ExecutionResult result) =>
        Json(result.Steps.Select(s => new { s.Events, s.JournalEntries, s.Numbers, s.Errors }).ToArray());

    [Fact]
    public async Task G65_with_20000_items_the_close_is_refused_typed_the_revaluation_commits_on_its_first_decision_and_the_close_then_commits()
    {
        // [SCENARIO] G65
        var database = await postgres.CreateDatabaseAsync();
        Assert.Equal(("64", "100"), (await ShowAsync(database, "max_locks_per_transaction"), await ShowAsync(database, "max_connections")));

        // The company in memory first; every plan that committed there is replayed on PostgreSQL.
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        var plans = new List<Command[]>();
        ExecutionResult InMemory(Command[] plan)
        {
            var result = memory.Execute(TestContexts.Default, CommandPlan.Of(plan));
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
            plans.Add(plan);
            return result;
        }

        foreach (var command in ScaleScript.Givens())
        {
            _ = InMemory([command]);
        }

        var (open, _) = ScaleScript.OpenAndNovember(command => InMemory([command]), novemberClosures: false);
        var closed = ScaleScript.History(ClosedBeforeNovember, creditMemos: true, InMemory);
        Assert.Equal((200, ClosedBeforeNovember), (open.Length, closed.Length));

        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        foreach (var plan in plans)
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(plan), Ct);
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        }

        // The close, preview then execute: refused with the typed blocker, not SQLSTATE 53200.
        var close = new ClosePeriod(Id(), Nov(1));
        foreach (var refused in new[] { await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(close), Ct), await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct) })
        {
            Assert.False(refused.Committed);
            Assert.Equal(PeriodErrorCodes.CloseBlocked, refused.Errors[0].Code);
            var blocker = Assert.Single(refused.Errors.Skip(1));
            Assert.Equal(LedgerErrors.RevaluationNotPosted, blocker.Code);
            Assert.Equal("2026-11-30", blocker.Args?["date"]);
        }

        // The revaluation, simulated then executed: on its first decision, equal to the in-memory result.
        var revaluation = new PostRevaluation(Id(), Nov30);
        var reruns = pg.Reruns;
        var simulated = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(revaluation), Ct);
        var executed = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(revaluation), Ct);
        Assert.True(executed.Committed && executed.Succeeded, Json(executed.Errors));
        Assert.Equal(reruns, pg.Reruns);
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(Describe(memory.Execute(TestContexts.Default, CommandPlan.Of(revaluation))), Describe(executed));
        Assert.Equal(200, Assert.Single(executed.Events.Select(e => e.Event).OfType<RevaluationPosted>()).Items.Count);

        // What phase 2 locks: at most 16 open rows, 16 activity rows, the 200 items and 20 fixed reads.
        var reads = ReadStreams(executed);
        Assert.True(reads.Length <= 16 + 16 + 200 + 20, $"{reads.Length} streams read: {string.Join(", ", reads.Take(60))}");
        Assert.DoesNotContain(reads, r => closed.Any(no => r == Payments.PaymentStreams.OpenItem(Company, no).ToString()));

        // The second close commits: its foreign-currency check reads the same rows (decision 28).
        var again = new ClosePeriod(Id(), Nov(1));
        var preview = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(again), Ct);
        Assert.True(preview.Succeeded, Json(preview.Errors));
        var committed = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(again), Ct);
        Assert.True(committed.Committed && committed.Succeeded, Json(committed.Errors));
        Assert.Equal(Nov(1), Assert.Single(committed.Events.Select(e => e.Event).OfType<PeriodClosed>()).Start);
    }

    private static async Task<string> ShowAsync(string database, string setting)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(setting == "max_connections" ? "SHOW max_connections" : "SHOW max_locks_per_transaction", connection);
        return (string)(await command.ExecuteScalarAsync(Ct))!;
    }
}
