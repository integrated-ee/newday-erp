using Npgsql;
using Spike.Harness;
using Spike.Paths;

namespace Spike.Tests;

/// <summary>One PostgreSQL 17 container for every database test; each run gets a fresh database.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public PostgresServer Server { get; private set; } = null!;
    public async Task InitializeAsync() => Server = await PostgresServer.StartAsync(null);
    public async Task DisposeAsync() => await Server.DisposeAsync();
}

/// <summary>Database tests share one container and run one at a time, so timings are not skewed by each other.</summary>
[CollectionDefinition("postgres")]
public sealed class PostgresTests : ICollectionFixture<PostgresFixture>;

[Collection("postgres")]
[Trait("Category", "Load")]
public class BaselineRunTests(PostgresFixture pg)
{
    private async Task<(RunResult Result, string Db)> Run(string workload, TimeSpan? duration = null, int seed = 42)
    {
        var db = await pg.Server.CreateDatabaseAsync("test");
        var result = await WorkloadRunner.RunAsync(() => new BaselinePath(), db, Workloads.Get(workload, duration), seed);
        Assert.True(result.Verification.AllPassed, Report.ToText(result));
        return (result, db);
    }

    [Fact]
    public async Task Smoke_run_commits_exactly_the_planned_commands_and_passes_every_check()
    {
        var (r, _) = await Run("smoke");
        Assert.Equal(50, r.Streams[0].Issued);
        Assert.Equal(50, r.Streams[0].Committed);
        Assert.Empty(r.Metrics.AttemptErrors);
    }

    // Seed 2 also produces a fault, then a commit whose reply is lost, then a resubmit that finds it.
    [Theory]
    [InlineData(42)]
    [InlineData(2)]
    public async Task Injected_faults_leave_no_trace_and_lost_replies_resolve_as_duplicates(int seed)
    {
        var (r, _) = await Run("faults", TimeSpan.FromSeconds(15), seed);
        Assert.True(r.FaultsInjected.GetValueOrDefault(FaultKind.ConnectionDrop) > 0, "expected real connection drops");
        Assert.True(r.FaultsInjected.GetValueOrDefault(FaultKind.BackendKill) > 0, "expected backend kills");
        Assert.True(r.FaultsInjected.GetValueOrDefault(FaultKind.ConstraintViolation) > 0, "expected constraint violations");
        var lost = r.FaultsInjected.GetValueOrDefault(FaultKind.CommitReplyLost);
        Assert.True(lost > 0, "expected lost commit replies");
        Assert.Equal(r.FaultsInjected.Values.Sum(), r.Metrics.AttemptErrors.Where(e => e.Key.StartsWith(CommandOutcome.InjectedPrefix, StringComparison.Ordinal)).Sum(e => e.Value));
        // Every lost reply, on whichever attempt, is followed by a resubmit that finds the commit.
        var afterLost = r.Ledger.Commands.Values.SelectMany(c => c.ResubmitsAfterLostReply).ToList();
        Assert.Equal(lost, afterLost.Count);
        Assert.All(afterLost, a => Assert.True(a?.Duplicate));
    }

    [Fact]
    public async Task Hot_items_run_out_and_refusals_are_handled()
    {
        var (r, _) = await Run("hot", TimeSpan.FromSeconds(10));
        Assert.True(r.Metrics.AttemptErrors.GetValueOrDefault("stock.insufficient") > 0, "expected some shipments to be refused");
        Assert.True(r.Streams[0].Committed > 500);
    }

    [Fact]
    public async Task Burst_posts_2000_gapless_invoices_while_cost_adjustment_revalues_contended_stock()
    {
        var (r, db) = await Run("burst");
        Assert.Equal(2_000, r.Metrics.ByKind()["sales.post-invoice"].Service.Count);
        Assert.True(r.Streams.Single(s => s.Name == "shipments").Committed > 0);
        await using var conn = new NpgsqlConnection(db);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM journal_entry e JOIN command_log c USING (command_id) WHERE c.kind = 'costing.adjust'", conn);
        Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0, "expected cost adjustments to post revaluations");
    }
}

/// <summary>Each broken path must fail exactly the checks meant to catch its defect, and no others.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class BrokenPathTests(PostgresFixture pg)
{
    private async Task<RunResult> Run(Func<IPostingPath> path, string workload, TimeSpan? duration = null)
    {
        var db = await pg.Server.CreateDatabaseAsync("broken");
        return await WorkloadRunner.RunAsync(path, db, Workloads.Get(workload, duration));
    }

    private static void AssertFailsExactly(RunResult r, params string[] checks)
    {
        var failing = r.Verification.Checks.Where(c => !c.Passed).Select(c => c.Name).Order(StringComparer.Ordinal).ToList();
        Assert.True(failing.SequenceEqual(checks.Order(StringComparer.Ordinal)),
            $"expected to fail: {string.Join(" | ", checks)}\n\n{Report.ToText(r)}");
    }

    [Fact]
    public async Task Double_posting_one_invoice_is_caught()
    {
        var r = await Run(() => new DoublePostingPath(), "smoke");
        AssertFailsExactly(r, "Each committed command posted exactly its journal entries");
    }

    [Fact]
    public async Task A_lost_posting_is_caught()
    {
        var r = await Run(() => new LosingPostingsPath(), "smoke");
        AssertFailsExactly(r, "Each committed command posted exactly its journal entries");
    }

    [Fact]
    public async Task An_injected_failure_that_committed_anyway_is_caught()
    {
        var r = await Run(() => new CommitsDespiteFaultPath(), "faults", TimeSpan.FromSeconds(5));
        AssertFailsExactly(r, "Injected pre-commit faults never committed");
    }

    [Fact]
    public async Task An_injected_failure_that_left_its_entry_behind_is_caught()
    {
        var r = await Run(() => new LeavesTraceAfterFaultPath(), "faults", TimeSpan.FromSeconds(5));
        AssertFailsExactly(r, "Failed commands and injected failures left no trace", "Each committed command posted exactly its journal entries");
    }

    [Fact]
    public async Task A_resubmit_after_a_lost_reply_that_posts_again_is_caught()
    {
        var r = await Run(() => new NotIdempotentAfterLostReplyPath(), "faults", TimeSpan.FromSeconds(10));
        Assert.True(r.FaultsInjected.GetValueOrDefault(FaultKind.CommitReplyLost) > 0, "the run must lose some replies");
        // With seed 42 one lost reply is a rename, which the second execution applies again.
        AssertFailsExactly(r, "Lost commit replies resolved as duplicates", "Committed commands stored exactly once", "Party versions = 1 + committed renames");
    }

    [Fact]
    public async Task A_path_that_fails_everything_is_caught()
    {
        var r = await Run(() => new FailsEverythingPath(), "smoke");
        AssertFailsExactly(r, "Only expected errors occurred", "Enough commands committed");
    }

    [Fact]
    public async Task Refusing_shipments_while_stock_is_available_is_caught()
    {
        var r = await Run(() => new FalseRefusalPath(), "hot", TimeSpan.FromSeconds(5));
        AssertFailsExactly(r, "Shipments refused only when stock was short");
    }

    [Fact]
    public async Task A_cost_adjustment_that_leaves_the_old_unit_cost_is_caught()
    {
        var r = await Run(() => new RevertsUnitCostPath(), "burst");
        AssertFailsExactly(r, "Item unit cost = last committed cost adjustment", "Stock valued at the item's current unit cost (within rounding)");
    }

    [Fact]
    public async Task A_rename_applied_twice_is_caught()
    {
        var r = await Run(() => new DoubleRenamePath(), "smoke");
        AssertFailsExactly(r, "Party versions = 1 + committed renames");
    }

    [Fact]
    public async Task Genuinely_ambiguous_commits_are_resolved_from_the_store_and_pass()
    {
        var r = await Run(() => new AmbiguousCommitPath(), "steady", TimeSpan.FromSeconds(10));
        var unknown = r.Ledger.With(CommandStatus.Unknown).ToList();
        Assert.Equal(2, unknown.Count);
        Assert.Contains("1 of 2 unknown outcomes found in the store", r.Verification.Checks.Single(c => c.Name == "Committed commands stored exactly once").Detail, StringComparison.Ordinal);
        Assert.True(r.Verification.AllPassed, Report.ToText(r));
    }
}
