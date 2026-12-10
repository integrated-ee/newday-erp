using System.Diagnostics;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths;
using Spike.Paths.MartenStore;
using Spike.Paths.OwnTables;

namespace Spike.Tests;

/// <summary>Every workload on the Marten path passes every harness, store, subscriber and ledger check.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class MartenRunTests(PostgresFixture pg)
{
    private async Task<(RunResult Result, string Db)> Run(string workload, TimeSpan? duration = null, int seed = 42)
    {
        var db = await pg.Server.CreateDatabaseAsync("marten");
        var result = await WorkloadRunner.RunAsync(() => new MartenPath(), db, Workloads.Get(workload, duration), seed);
        Assert.True(result.Verification.AllPassed, Report.ToText(result));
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
        Assert.Contains("0 never delivered, 0 delivered twice", CheckNamed(r, "Subscriber saw every event exactly once").Detail, StringComparison.Ordinal);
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

    [Fact]
    public async Task Hot_items_run_out_refusals_are_handled_and_every_stock_stream_stays_in_order()
    {
        var (r, _) = await Run("hot", TimeSpan.FromSeconds(10));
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
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM mt_events WHERE type = 'stock_revalued'", conn);
        Assert.True((long)(await cmd.ExecuteScalarAsync())! > 0, "expected cost adjustments to revalue stock");
    }
}

/// <summary>The checks catch a Marten path broken on purpose.</summary>
[Collection("postgres")]
public class MartenBrokenPathTests(PostgresFixture pg)
{
    // Without the advisory locks, a shipment can commit on a stock row between another shipment's
    // phase-2 read of it and that shipment's save. Marten's own version check then refuses the
    // second append. The path must fail that loudly (as own tables does when a versioned write
    // misses) instead of quietly rerunning and hiding the missing lock.
    [Fact]
    public async Task Leaving_out_the_locks_makes_Marten_version_check_fire_and_the_path_fails_loudly()
    {
        var seed = SeedData.Create();
        await using var path = new MartenPath { SkipLocks = true };
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("martenbroken"), seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        PostShipment Ship() => new(Guid.NewGuid(), seed.Items[0].Id, seed.Locations[0].Id, 1, seed.PostingDate);
        var first = Ship();
        path.BeforeSave = async c =>
        {
            if (c != first) return;
            path.BeforeSave = null;
            Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(Ship(), default)).Status);
        };
        var e = await Assert.ThrowsAsync<InvalidOperationException>(() => path.ExecuteAsync(first, default));
        Assert.Contains("stream-version check", e.Message, StringComparison.Ordinal);
    }
}

/// <summary>The Q2 scenarios of <see cref="TwoPhaseScenarioTests"/> on Marten: something commits between a command's phase 1 and phase 2.</summary>
[Collection("postgres")]
public class MartenTwoPhaseScenarioTests(PostgresFixture pg)
{
    private static readonly SeedData Seed = SeedData.Create();
    private static readonly DateOnly Date = Seed.PostingDate;

    private async Task<MartenPath> NewPath()
    {
        var path = new MartenPath();
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("martentwophase"), Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        return path;
    }

    private static async Task<CommandOutcome> WithCommitBetweenPhases(MartenPath path, Command command, Command between)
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

    private static async Task AssertReplayMatches(MartenPath path)
    {
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        Assert.Contains(checks.Checks, c => c.Name == "Replaying the events rebuilds the projections and the ledger" && c.Passed);
        Assert.Contains(checks.Checks, c => c.Name == "Subscriber saw every event exactly once" && c.Passed);
    }

    [Fact]
    public async Task Given_a_shipment_commits_between_the_phases_of_another_on_the_same_stock_then_the_second_reruns_and_both_count()
    {
        await using var path = await NewPath();
        var outcome = await WithCommitBetweenPhases(path, Ship(3), between: Ship(2));
        Assert.Equal((OutcomeStatus.Committed, 1), (outcome.Status, outcome.Retries));
        Assert.Equal(1, path.Conflicts.GetValueOrDefault(RowKind.Stock));
        await AssertReplayMatches(path);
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
        await AssertReplayMatches(path);
    }
}

/// <summary>
/// The Q1 question for Marten: do we own the posting transaction? What runs on the posting
/// connection, and whether Marten's writes commit and roll back with ours.
/// </summary>
[Collection("postgres")]
public class MartenTransactionTests(PostgresFixture pg)
{
    private static readonly SeedData Seed = SeedData.Create();

    [Theory]
    [InlineData("shipment")]
    [InlineData("usd-invoice")]
    [InlineData("rate-import")]
    public Task Phase_2_is_two_round_trips_on_our_connection_locks_first_and_the_only_commit_is_ours(string kind) => PostingTransaction(kind);

    private static Command Build(string kind) => kind switch
    {
        "shipment" => new PostShipment(Guid.NewGuid(), Seed.Items[0].Id, Seed.Locations[0].Id, 2, Seed.PostingDate),
        "usd-invoice" => new PostSalesInvoice(Guid.NewGuid(), Seed.Customers[0].Id, SeedData.SalesSeries, Seed.PostingDate, "USD",
            [new InvoiceLine(Accounts.Revenue, 1, 100m, 0.24m, Dimensions.None)]),
        _ => new ImportExchangeRates(Guid.NewGuid(), Seed.PostingDate, new Dictionary<string, decimal> { ["USD"] = 0.93m, ["SEK"] = 0.088m }),
    };

    private async Task PostingTransaction(string kind)
    {
        var capture = new SqlCapture();
        await using var path = new MartenPath { ConfigureDataSource = capture.Attach };
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("martentx"), Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        capture.Commands.Clear();
        Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(Build(kind), default)).Status);

        // The posting connection is held for the whole command, so nothing else runs on it from its
        // phase 1 read to its COMMIT. Look only up to the first COMMIT: afterwards the pool may lend
        // the connection to the daemon.
        var log = capture.Commands.ToList();
        bool Relevant((int Backend, string Message) c) => c.Message.StartsWith("Executing", StringComparison.Ordinal) || IsCommit(c.Message);
        var first = log.FindIndex(c => c.Message.StartsWith("Executing batch", StringComparison.Ordinal) && c.Message.Contains("pg_advisory_xact_lock", StringComparison.Ordinal));
        Assert.True(first >= 0, string.Join(Environment.NewLine, log.Select(c => $"[{c.Backend}] {c.Message}")));
        var connector = log[first].Backend;
        var phase2 = log.Skip(first).Where(c => c.Backend == connector && Relevant(c)).Select(c => c.Message).ToList();
        var commit = phase2.FindIndex(IsCommit);
        Assert.True(commit > 0, string.Join(Environment.NewLine, phase2));
        var trips = phase2.Take(commit).ToList();

        Assert.Equal(2, trips.Count);
        var batch1 = trips[0];
        var locked = batch1.IndexOf("pg_advisory_xact_lock", StringComparison.Ordinal);
        foreach (var later in new[] { "command_log", "mt_streams", "mt_doc_", "number_series" })
        {
            var at = batch1.IndexOf(later, StringComparison.Ordinal);
            Assert.True(at < 0 || at > locked, $"{later} comes before the locks in: {batch1}");
        }
        Assert.Contains("mt_quick_append_events", trips[1], StringComparison.Ordinal);    // Marten's append, and in the same round trip
        if (kind != "usd-invoice") Assert.Contains("insert into public.mt_doc_", trips[1], StringComparison.Ordinal); // the inline document (documents have none)
        if (kind != "rate-import") Assert.Contains("INSERT INTO journal_entry", trips[1], StringComparison.Ordinal);   // our journal

        // Phase 1: one round trip, and a single read needs no transaction (nothing to commit).
        var phase1 = log.Take(first).Where(c => c.Backend == connector && Relevant(c)).Select(c => c.Message).ToList();
        if (kind == "usd-invoice")
        {
            // A single read runs outside a transaction on a pooled connection: one statement, no COMMIT.
            Assert.Contains(log.Take(first), c => c.Message.StartsWith("Executing command", StringComparison.Ordinal) && c.Message.Contains("mt_doc_currency_rates", StringComparison.Ordinal));
        }
        else if (kind == "shipment")
        {
            Assert.Contains("mt_doc_stock_level", phase1[^2], StringComparison.Ordinal);   // the snapshot batch, then its COMMIT
            Assert.True(IsCommit(phase1[^1]), string.Join(Environment.NewLine, phase1));
        }
    }

    private static bool IsCommit(string message) => message.StartsWith("Committed transaction", StringComparison.Ordinal);

    [Fact]
    public async Task When_our_commit_is_refused_by_the_balance_trigger_then_Marten_events_and_documents_roll_back_with_it()
    {
        await using var path = new MartenPath();
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("martenrollback"), Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        var party = Seed.Customers[0].Id;

        await using var conn = await path.DataSource.OpenConnectionAsync();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            await using var session = path.Store.LightweightSession(Marten.Services.SessionOptions.ForTransaction(tx));
            var stream = await session.Events.FetchForWriting<PartyState>(Streams.Party(party));
            stream.AppendOne(new PartyRenamed(party, "never committed"));
            var id = Guid.NewGuid();
            session.QueueSqlCommand("INSERT INTO command_log (command_id, kind) VALUES (?, 'probe')", id);
            session.QueueSqlCommand("""
                WITH e AS (INSERT INTO journal_entry (command_id, posting_date) VALUES (?, '2026-10-31') RETURNING id)
                INSERT INTO journal_line (entry_id, line_no, account, amount) SELECT id, 1, '1020', 1.00 FROM e
                """, id);
            await session.SaveChangesAsync();
            var refused = await Assert.ThrowsAsync<PostgresException>(() => tx.CommitAsync());
            Assert.Equal(LedgerGuards.BalancedConstraint, refused.ConstraintName);
        }

        await using var cmd = new NpgsqlCommand("SELECT (SELECT count(*) FROM mt_events WHERE stream_id = $1), (SELECT name FROM party WHERE id = $2)", conn);
        cmd.Parameters.Add(new NpgsqlParameter { Value = Streams.Party(party) });
        cmd.Parameters.Add(new NpgsqlParameter { Value = party });
        await using var r = await cmd.ExecuteReaderAsync();
        Assert.True(await r.ReadAsync());
        Assert.Equal(1, r.GetInt64(0));                        // only the seed event
        Assert.Equal(Seed.Customers[0].Name, r.GetString(1));  // the inline document is unchanged
    }
}

/// <summary>
/// Marten's high-water mark. An event that commits late is never skipped while its transaction is
/// alive; a rolled-back append leaves a gap that holds every later event back for the stale threshold.
/// </summary>
[Collection("postgres")]
public class MartenSubscriberTests(PostgresFixture pg)
{
    private static readonly SeedData Seed = SeedData.Create();
    private static readonly TimeSpan Threshold = TimeSpan.FromSeconds(1);

    private async Task<(MartenPath Path, long Seeded)> NewPath()
    {
        var path = new MartenPath(new MartenSettings { StaleSequenceThreshold = Threshold });
        await path.InitializeAsync(await pg.Server.CreateDatabaseAsync("martensub"), Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        await using var conn = await path.DataSource.OpenConnectionAsync();
        await using var cmd = new NpgsqlCommand("SELECT count(*) FROM mt_events", conn);
        var seeded = (long)(await cmd.ExecuteScalarAsync())!;
        await WaitFor(() => path.Subscriber.Delivered == seeded);
        return (path, seeded);
    }

    /// <summary>Appends a rename in a transaction it leaves open; the caller commits or rolls back.</summary>
    private static async Task<(NpgsqlConnection Conn, NpgsqlTransaction Tx)> AppendAndHold(MartenPath path, Guid party)
    {
        var conn = await path.DataSource.OpenConnectionAsync();
        var tx = await conn.BeginTransactionAsync();
        await using var session = path.Store.LightweightSession(Marten.Services.SessionOptions.ForTransaction(tx));
        session.Events.Append(Streams.Party(party), new PartyRenamed(party, "held"));
        await session.SaveChangesAsync();
        return (conn, tx);
    }

    [Fact]
    public async Task An_event_from_an_older_transaction_that_commits_after_the_stale_threshold_is_delivered_once_and_not_skipped()
    {
        var (path, seeded) = await NewPath();
        await using var _ = path;

        // Given transaction A appends first and stays open, and a later command B commits.
        var (conn, tx) = await AppendAndHold(path, Seed.Customers[0].Id);
        Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(new UpdatePartyName(Guid.NewGuid(), Seed.Customers[1].Id, "B"), default)).Status);

        // Then the daemon holds B back behind A's gap, even well past the stale threshold, because A is alive.
        await Task.Delay(Threshold * 3);
        Assert.Equal(seeded, path.Subscriber.Delivered);

        // When A commits, both are delivered, each once, in sequence order.
        await tx.CommitAsync();
        await tx.DisposeAsync();
        await conn.DisposeAsync();
        await WaitFor(() => path.Subscriber.Delivered == seeded + 2);
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        Assert.All(checks.Checks.Where(c => c.Name.StartsWith("Subscriber", StringComparison.Ordinal)), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
    }

    [Fact]
    public async Task A_rolled_back_append_holds_every_later_event_back_for_the_stale_threshold_then_is_skipped()
    {
        var (path, seeded) = await NewPath();
        await using var _ = path;

        // Given transaction A draws sequence numbers and rolls back: a gap nothing will fill. The
        // daemon's clock for the gap can start as soon as A draws them.
        var started = Stopwatch.StartNew();
        var (conn, tx) = await AppendAndHold(path, Seed.Customers[0].Id);
        await tx.RollbackAsync();
        await tx.DisposeAsync();
        await conn.DisposeAsync();

        // When B commits after it.
        Assert.Equal(OutcomeStatus.Committed, (await path.ExecuteAsync(new UpdatePartyName(Guid.NewGuid(), Seed.Customers[1].Id, "B"), default)).Status);

        // Then B is delivered only once the gap has been stuck for the threshold, and exactly once.
        await WaitFor(() => path.Subscriber.Delivered == seeded + 1, TimeSpan.FromSeconds(30));
        Assert.True(started.Elapsed >= Threshold, $"B was delivered {started.Elapsed.TotalMilliseconds:0} ms after A drew its numbers, before the gap could be skipped");
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        Assert.All(checks.Checks.Where(c => c.Name.StartsWith("Subscriber", StringComparison.Ordinal)), c => Assert.True(c.Passed, $"{c.Name}: {c.Detail}"));
        Assert.Contains("1 sequence gaps passed", checks.Checks.Single(c => c.Name == "Subscriber saw every event exactly once").Detail, StringComparison.Ordinal);
    }

    private static async Task WaitFor(Func<bool> condition, TimeSpan? timeout = null)
    {
        var waited = Stopwatch.StartNew();
        while (!condition() && waited.Elapsed < (timeout ?? TimeSpan.FromSeconds(15))) await Task.Delay(10);
        Assert.True(condition(), "timed out");
    }
}
