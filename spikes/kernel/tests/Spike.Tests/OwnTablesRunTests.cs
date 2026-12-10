using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths;
using Spike.Paths.OwnTables;

namespace Spike.Tests;

/// <summary>Every workload on the own-tables path passes every harness, store, subscriber and ledger check.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class OwnTablesRunTests(PostgresFixture pg)
{
    private async Task<(RunResult Result, string Db)> Run(string workload, TimeSpan? duration = null, int seed = 42, HotStreams hot = HotStreams.Optimistic,
        Action<OwnTablesPath>? inspect = null)
    {
        var db = await pg.Server.CreateDatabaseAsync("own");
        OwnTablesPath? path = null;
        var result = await WorkloadRunner.RunAsync(() => path = new OwnTablesPath(hot), db, Workloads.Get(workload, duration), seed);
        Assert.True(result.Verification.AllPassed, Report.ToText(result));
        inspect?.Invoke(path!);
        return (result, db);
    }

    private static Check CheckNamed(RunResult r, string name) => r.Verification.Checks.Single(c => c.Name == name);

    [Fact]
    public async Task Smoke_run_commits_every_command_and_the_subscriber_sees_every_event()
    {
        var (r, _) = await Run("smoke");
        Assert.Equal(50, r.Streams[0].Committed);
        Assert.Empty(r.Metrics.AttemptErrors);
        Assert.True(r.PathMetrics.SubscriberLagMs.Count >= 50, "the subscriber reports lag per event");
        Assert.Contains("50 events stored, 50 delivered", CheckNamed(r, "Subscriber saw every event exactly once").Detail, StringComparison.Ordinal);
    }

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
        var afterLost = r.Ledger.Commands.Values.SelectMany(c => c.ResubmitsAfterLostReply).ToList();
        Assert.Equal(lost, afterLost.Count);
        Assert.All(afterLost, a => Assert.True(a?.Duplicate));
    }

    [Theory]
    [InlineData(HotStreams.Optimistic)]
    [InlineData(HotStreams.LockFirst)]
    public async Task Hot_items_run_out_refusals_are_handled_and_every_stock_stream_stays_in_order(HotStreams hot)
    {
        var (r, _) = await Run("hot", TimeSpan.FromSeconds(10), hot: hot);
        Assert.True(r.Metrics.AttemptErrors.GetValueOrDefault("stock.insufficient") > 0, "expected some shipments to be refused");
        Assert.True(r.Streams[0].Committed > 500);
    }

    [Fact]
    public async Task Burst_posts_2000_gapless_invoices_delivered_in_number_order_while_costing_and_rates_contend()
    {
        var (r, db) = await Run("burst");
        Assert.Equal(2_000, r.Metrics.ByKind()["sales.post-invoice"].Service.Count);
        Assert.Contains("0 out of order", CheckNamed(r, "Subscriber saw each stream in version order and each series in number order").Detail, StringComparison.Ordinal);
        await using var conn = new NpgsqlConnection(db);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM event WHERE type = 'StockRevalued'", conn);
        Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0, "expected cost adjustments to revalue stock");
    }
}

/// <summary>
/// Q2 scenarios, one command at a time: something commits between a command's phase 1 and phase 2.
/// </summary>
[Collection("postgres")]
public class TwoPhaseScenarioTests(PostgresFixture pg)
{
    private static readonly SeedData Seed = SeedData.Create();
    private static readonly DateOnly Date = Seed.PostingDate;

    private async Task<OwnTablesPath> NewPath(HotStreams hot = HotStreams.Optimistic)
    {
        var path = new OwnTablesPath(hot);
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("twophase"), Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        return path;
    }

    /// <summary>Runs <paramref name="command"/>; the first time it reaches phase 2, <paramref name="between"/> commits first.</summary>
    private static async Task<CommandOutcome> WithCommitBetweenPhases(OwnTablesPath path, Command command, Command between)
    {
        var done = false;
        path.BetweenPhases = async c =>
        {
            if (c != command || done) return;
            done = true;
            Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(between, default)).Status);
        };
        var outcome = await path.ExecuteAsync(command, default);
        path.BetweenPhases = null;
        return outcome;
    }

    private static PostShipment Ship(decimal quantity) => new(Guid.NewGuid(), Seed.Items[0].Id, Seed.Locations[0].Id, quantity, Date);

    private static PostSalesInvoice Invoice(string currency) => new(Guid.NewGuid(), Seed.Customers[0].Id, SeedData.SalesSeries, Date, currency,
        [new InvoiceLine(Accounts.Revenue, 1, 100m, 0.24m, Dimensions.None)]);

    private static ImportExchangeRates UsdRate(decimal rate) => new(Guid.NewGuid(), Date, new Dictionary<string, decimal> { ["USD"] = rate });

    [Fact]
    public async Task Given_a_shipment_commits_between_the_phases_of_another_on_the_same_stock_then_the_second_reruns_and_both_count()
    {
        await using var path = await NewPath();
        var outcome = await WithCommitBetweenPhases(path, Ship(3), between: Ship(2));
        Assert.Equal(OutcomeStatus.Committed, outcome.Status);
        Assert.Equal(1, outcome.Retries);
        Assert.Equal(1, path.Conflicts.GetValueOrDefault(RowKind.Stock));
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        Assert.Contains(checks.Checks, c => c.Name == "Replaying the events rebuilds the projections and the ledger" && c.Passed);
    }

    [Fact]
    public async Task Given_a_rate_import_between_the_phases_then_only_an_invoice_that_used_that_rate_reruns()
    {
        await using var path = await NewPath();
        var usd = await WithCommitBetweenPhases(path, Invoice("USD"), between: UsdRate(0.95m));
        var eur = await WithCommitBetweenPhases(path, Invoice("EUR"), between: UsdRate(0.96m));
        var sek = await WithCommitBetweenPhases(path, Invoice("SEK"), between: UsdRate(0.97m));
        Assert.Equal((OutcomeStatus.Committed, 1), (usd.Status, usd.Retries));
        Assert.Equal((OutcomeStatus.Committed, 0), (eur.Status, eur.Retries));
        Assert.Equal((OutcomeStatus.Committed, 0), (sek.Status, sek.Retries));
        Assert.Equal(1, path.Conflicts.GetValueOrDefault(RowKind.Rate));
    }

    [Fact]
    public async Task Given_a_rate_import_that_leaves_the_used_rate_unchanged_then_nothing_reruns()
    {
        await using var path = await NewPath();
        var outcome = await WithCommitBetweenPhases(path, Invoice("USD"), between: UsdRate(Seed.Rates["USD"]));
        Assert.Equal((OutcomeStatus.Committed, 0), (outcome.Status, outcome.Retries));
    }

    [Fact]
    public async Task Given_a_cost_adjustment_between_the_phases_of_a_shipment_then_the_shipment_reruns_at_the_new_cost()
    {
        await using var path = await NewPath();
        var outcome = await WithCommitBetweenPhases(path, Ship(4), between: new RunCostAdjustment(Guid.NewGuid(), Seed.Items[0].Id, 12.5m, Date));
        Assert.Equal((OutcomeStatus.Committed, 1), (outcome.Status, outcome.Retries));
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        Assert.Contains(checks.Checks, c => c.Name == "Replaying the events rebuilds the projections and the ledger" && c.Passed);
    }

    [Fact]
    public async Task Given_a_stream_just_conflicted_when_lock_first_is_on_then_the_next_command_on_it_takes_its_locks_before_reading()
    {
        await using var path = await NewPath(HotStreams.LockFirst);
        var conflicted = await WithCommitBetweenPhases(path, Ship(1), between: Ship(1));
        Assert.Equal((OutcomeStatus.Committed, 1), (conflicted.Status, conflicted.Retries));
        Assert.Equal(1, path.LockFirstCommands);   // its own rerun already took the locks first
        Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(Ship(1), default)).Status);
        Assert.Equal(2, path.LockFirstCommands);
        var other = new PostShipment(Guid.NewGuid(), Seed.Items[5].Id, Seed.Locations[0].Id, 1, Date);
        Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(other, default)).Status);
        Assert.Equal(2, path.LockFirstCommands);   // a stream that never conflicted stays two-phase
    }
}

/// <summary>Each own-tables check fails on a path broken in the way it is meant to catch.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class OwnTablesBrokenPathTests(PostgresFixture pg)
{
    private async Task<RunResult> Run(Sabotage sabotage, string workload, TimeSpan? duration = null)
    {
        var db = await pg.Server.CreateDatabaseAsync("ownbroken");
        return await WorkloadRunner.RunAsync(() => new OwnTablesPath(HotStreams.Optimistic, sabotage), db, Workloads.Get(workload, duration));
    }

    private static List<string> Failing(RunResult r) => r.Verification.Checks.Where(c => !c.Passed).Select(c => c.Name).ToList();

    // The ordering guarantee rests on taking every lock before the first write. Claim first, and
    // burst writers queueing on the series lock get transaction ids out of number order.
    [Fact]
    public async Task Writing_before_taking_the_locks_breaks_delivery_order_and_is_caught()
    {
        var r = await Run(Sabotage.ClaimBeforeLocks, "burst");
        Assert.Contains("Subscriber saw each stream in version order and each series in number order", Failing(r));
        Assert.DoesNotContain("Subscriber saw every event exactly once", Failing(r));
    }

    [Fact]
    public async Task A_missing_outbox_message_is_caught()
    {
        var r = await Run(Sabotage.NoOutbox, "smoke");
        Assert.Equal(["Outbox holds one message per committed sales invoice"], Failing(r));
    }

    [Fact]
    public async Task An_event_whose_lines_differ_from_the_posting_is_caught()
    {
        var r = await Run(Sabotage.WrongEventLine, "smoke");
        Assert.Equal(
            ["Replaying the events rebuilds the projections and the ledger", "Every stored command appended its events, and they carry exactly the lines it posted"],
            Failing(r));
    }

    [Fact]
    public async Task A_state_change_without_its_event_is_caught()
    {
        var r = await Run(Sabotage.NoRenameEvents, "steady", TimeSpan.FromSeconds(10));
        Assert.Equal(
            ["Replaying the events rebuilds the projections and the ledger", "Every stored command appended its events, and they carry exactly the lines it posted"],
            Failing(r));
    }
}

/// <summary>The subscriber's high-water mark: an event that commits late is never skipped or delivered twice.</summary>
[Collection("postgres")]
public class SubscriberTests(PostgresFixture pg)
{
    [Fact]
    public async Task An_event_from_an_older_transaction_that_commits_late_is_delivered_once_and_not_skipped()
    {
        var seed = SeedData.Create();
        var db = await pg.Server.CreateDatabaseAsync("sub");
        await using var data = NpgsqlDataSource.Create(db);
        await using (var setup = await data.OpenConnectionAsync())
            await OwnTablesSchema.CreateAsync(setup, seed, default);
        var metrics = new PathMetrics();
        await using var subscriber = await EventSubscriber.StartAsync(data, metrics, default);

        // Given transaction A appends first and stays open, and transaction B appends after it and commits.
        await using var a = await data.OpenConnectionAsync();
        await using var txA = await a.BeginTransactionAsync();
        await AppendRename(a, txA, seed.Customers[0].Id);
        await using (var b = await data.OpenConnectionAsync())
        {
            await using var txB = await b.BeginTransactionAsync();
            await AppendRename(b, txB, seed.Customers[1].Id);
            await txB.CommitAsync();
        }

        // Then the subscriber holds B back while A, the older transaction, is in flight.
        await Task.Delay(EventSubscriber.PollInterval * 20);
        Assert.Equal(0, subscriber.Delivered);

        // When A commits, both are delivered, each once.
        await txA.CommitAsync();
        await WaitFor(() => subscriber.Delivered == 2);
        await using var verify = await data.OpenConnectionAsync();
        var checks = await subscriber.DrainAndVerifyAsync(verify, default);
        Assert.All(checks, c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Equal(2, metrics.SubscriberLagMs.Count);
    }

    private static async Task AppendRename(NpgsqlConnection conn, NpgsqlTransaction tx, Guid party)
    {
        var commandId = Guid.NewGuid();
        await using var batch = new NpgsqlBatch(conn, tx);
        void Add(string sql, params object[] args)
        {
            var c = new NpgsqlBatchCommand(sql);
            foreach (var a in args) c.Parameters.Add(new NpgsqlParameter { Value = a });
            batch.BatchCommands.Add(c);
        }
        Add("INSERT INTO command_log (command_id, kind) VALUES ($1, 'party.update')", commandId);
        Add("UPDATE party SET name = 'renamed', version = 2 WHERE id = $1", party);
        Add("""
            INSERT INTO event (stream_id, stream_version, type, data, command_id)
            VALUES ('party/' || $2, 2, 'PartyRenamed', jsonb_build_object('partyId', $2, 'name', 'renamed'), $1)
            """, commandId, party);
        await batch.ExecuteNonQueryAsync();
    }

    private static async Task WaitFor(Func<bool> condition)
    {
        for (var i = 0; i < 500 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition(), "timed out");
    }
}
