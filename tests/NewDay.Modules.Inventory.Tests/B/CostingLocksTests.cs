using System.Globalization;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>A committed command and the names it locked: true for exclusive, false for shared.</summary>
/// <param name="What">The command, for a failure's text.</param>
/// <param name="Costing">True for a batch of the costing worker, false for a posting.</param>
/// <param name="Locks">The names.</param>
public sealed record CommitLocks(string What, bool Costing, IReadOnlyDictionary<string, bool> Locks);

/// <summary>
/// "The costing worker never takes a lock a posting takes" (docs/design/architecture.md), for every lock of a commit. COST71
/// checks what a <c>cost.adjust</c> reads and the events, entries and numbers it writes; it does not see the rows the kernel
/// writes with them, its synchronous projections, and a commit locks those too (#771, ADR 0064).
/// </summary>
public static class CostingLocks
{
    /// <summary>
    /// Fails when a batch and a posting take the same name and one of them needs it exclusively. A batch may read what an
    /// earlier posting wrote, the movements it costs: that posting has committed, and no later one writes them again.
    /// </summary>
    public static void AssertCostingStaysOff(IReadOnlyList<CommitLocks> commits)
    {
        for (var b = 0; b < commits.Count; b++)
        {
            for (var p = 0; commits[b].Costing && p < commits.Count; p++)
            {
                var both = commits[p].Costing
                    ? []
                    : commits[b].Locks.Where(l => commits[p].Locks.TryGetValue(l.Key, out var exclusive) && (l.Value || (exclusive && p > b))).Select(l => l.Key).Order(StringComparer.Ordinal).ToArray();
                if (both.Length > 0)
                {
                    throw new ScenarioFailedException($"{commits[b].What} and {commits[p].What} both lock {string.Join(", ", both)}.");
                }
            }
        }
    }

    /// <summary>
    /// Every kind of stock document, on FIFO and average items, one item and location moved again and again. Costed in
    /// between by the worker, some batches draw a CA entry.
    /// </summary>
    public static IEnumerable<Command> Documents() =>
    [
        .. G10(),
        .. G40Main(),
        Receipt(Nov(3), Main, RLine(W, 10m, 12.50m, A01)),
        IssueF(Nov(4), 15m),
        TransferF(Nov(5)),
        Move(Nov(6), Main, MLine(W, 4m, A01, A02)),
        Issue(Nov(6), Main, ILine(W, 3m, A02)),
        Count(Nov(8), Shop, CLine(F, 30m)),
        Reverse("ST-6", Nov(9)),
        IssueF(December(1), 1m),
        Receipt(December(1), Shop, RLine(F, 5m, 4.00m)),
    ];
}

/// <summary><see cref="CostingLocks"/> on the in-memory kernel, which takes no lock: what it read stands for shared, and every stream, record and row it changed for exclusive.</summary>
public sealed class CostingLocksTests
{
    /// <summary>Notes the locks of every command that commits through it.</summary>
    private sealed class Recorder(InMemoryKernel kernel) : IKernel
    {
        public List<CommitLocks> Commits { get; } = [];

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            Task.FromResult(kernel.Simulate(context, plan));

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            var before = kernel.Streams().ToDictionary(s => s.Key, s => s.Value.Version);
            var result = kernel.Execute(context, plan);
            if (result.Committed)
            {
                var locks = new Dictionary<string, bool>(StringComparer.Ordinal);
                foreach (var read in result.Steps.SelectMany(s => s.Reads))
                {
                    locks[read.Stream.ToString()] = false;
                }

                foreach (var number in result.Numbers)
                {
                    locks["number " + number.Series] = true;
                }

                foreach (var (stream, snapshot) in kernel.Streams().Where(s => s.Value.Version != before.GetValueOrDefault(s.Key)))
                {
                    locks[stream.ToString()] = true;
                }

                Commits.Add(new CommitLocks(Name(plan), plan.Commands[0] is AdjustCost, locks));
            }

            return Task.FromResult(result);
        }
    }

    internal static string Name(CommandPlan plan) =>
        plan.Commands[0] is AdjustCost c
            ? string.Create(CultureInfo.InvariantCulture, $"cost.adjust {c.ItemNo}:{c.LocationCode} {c.FromVersion}-{c.ToVersion}")
            : ContractNameAttribute.Of(plan.Commands[0].GetType())!;

    /// <summary>Posts the documents; after each the worker works off what was committed.</summary>
    private static List<CommitLocks> Record(params IModule[] extra)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. CostingModules(), .. extra]));
        foreach (var command in CostingGivens())
        {
            Run(kernel, command, AnnaPosts);
        }

        var recorder = new Recorder(kernel);
        var worker = new CostingWorker(recorder, kernel, TestContexts.Default.Tenant);
        var delivered = kernel.Log.Count;
        foreach (var document in CostingLocks.Documents())
        {
            var result = recorder.ExecuteAsync(AnnaPosts, CommandPlan.Of(document), Ct).GetAwaiter().GetResult();
            Assert.True(result.Committed, Json(result.Errors));
            while (delivered < kernel.Log.Count)
            {
                worker.HandleAsync(kernel.Log[delivered++], Ct).GetAwaiter().GetResult();
            }
        }

        CostingChecks.NothingPending(CostingChecks.Snapshot(kernel, Company));
        Assert.Contains(kernel.Journal, e => e.Entry.DocumentNo!.StartsWith("CA-", StringComparison.Ordinal));
        return recorder.Commits;
    }

    [Fact]
    public void No_batch_of_the_worker_locks_what_a_posting_locks_its_projection_rows_included()
    {
        // [SCENARIO] Design doc, "Tests that must always pass": the costing worker never takes a lock a posting takes. Beside
        // COST71: here every row a commit changed counts, whatever wrote it.
        var commits = Record();

        CostingLocks.AssertCostingStaysOff(commits);

        // Not vacuous: both kinds wrote their own rows of the close (ADR 0064).
        Assert.True(commits.Count(c => c.Costing) >= 10);
        Assert.All(commits.Where(c => c.Costing), c => Assert.Contains(c.Locks, l => l.Value && l.Key.StartsWith(CostCloseRows.ReachedCategory + "/", StringComparison.Ordinal)));
        Assert.All(commits.Where(c => !c.Costing), c => Assert.Contains(c.Locks, l => l.Value && l.Key.StartsWith(CostCloseRows.PostedCategory + "/", StringComparison.Ordinal)));
    }

    /// <summary>A row that postings and batches both write, as a list of what is pending would be. Its state is the inventory's own row type.</summary>
    private sealed class SharedRowModule : IModule
    {
        public string Name => "test.shared-row";

        public void Register(IModuleBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.SyncProjectionByKeys<CostNotifiedRow>(
                "test.pending-costs",
                [typeof(StockMovementPosted), typeof(CostApplied)],
                (stream, _) => [stream.Key.Split(':')[0]],
                (_, row, e) => new CostNotifiedRow([.. row?.Pairs ?? [], e.GetType().Name]));
        }
    }

    [Fact]
    public void A_row_that_postings_and_batches_both_write_fails_the_check()
    {
        var shared = Assert.Throws<ScenarioFailedException>(() => CostingLocks.AssertCostingStaysOff(Record(new SharedRowModule())));

        Assert.Contains("both lock test.pending-costs/", shared.Message, StringComparison.Ordinal);
    }
}

/// <summary><see cref="CostingLocks"/> on PostgreSQL (Testcontainers; needs Docker): the advisory locks every commit really holds, and a commit that stands still with all of them.</summary>
public sealed class CostingLocksPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static async Task<ExecutionResult> OkAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(AnnaPosts, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>The kernel's lock key of a name (FNV-1a 64), as <c>LockSet</c> makes it.</summary>
    private static long Key(string name)
    {
        var hash = 14695981039346656037UL;
        foreach (var ch in name)
        {
            hash = (hash ^ ch) * 1099511628211UL;
        }

        return unchecked((long)hash);
    }

    /// <summary>The advisory locks held in the database now, true for exclusive.</summary>
    private static async Task<Dictionary<long, bool>> HeldAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            SELECT (classid::bigint << 32) | objid::bigint, mode = 'ExclusiveLock' FROM pg_locks
            WHERE locktype = 'advisory' AND granted AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var held = new Dictionary<long, bool>();
        while (await reader.ReadAsync(Ct))
        {
            held[reader.GetInt64(0)] = reader.GetBoolean(1);
        }

        return held;
    }

    [Fact]
    public async Task No_batch_of_the_worker_holds_a_lock_a_posting_holds()
    {
        // [SCENARIO] As on the in-memory kernel, with the locks PostgreSQL shows for each commit just before it ends. The rows
        // of the ledger's balances are left out: they have no advisory lock and are the commit's last write (ADR 0029).
        var database = await postgres.CreateDatabaseAsync();
        await using var db = NpgsqlDataSource.Create(database);
        var held = new List<(CommandPlan Plan, Dictionary<long, bool> Locks)>();
        await using var kernel = await PostgresKernel.CreateAsync(
            database,
            CostingModules(),
            new PostgresKernelOptions { Hooks = new KernelTestHooks { BeforeCommit = async (plan, _, _) => held.Add((plan, await HeldAsync(db))) } },
            Ct);
        foreach (var command in CostingGivens())
        {
            await OkAsync(kernel, command);
        }

        held.Clear();
        var worker = new CostingWorker(kernel, kernel, TestContexts.Default.Tenant);
        var delivered = (await kernel.ReadLogAsync(Ct)).Count;
        foreach (var document in CostingLocks.Documents())
        {
            await OkAsync(kernel, document);
            for (var log = await kernel.ReadLogAsync(Ct); delivered < log.Count; log = await kernel.ReadLogAsync(Ct))
            {
                await worker.HandleAsync(log[delivered++], Ct);
            }
        }

        var names = (await kernel.StreamsAsync(Ct)).Keys.Select(s => s.ToString()).ToDictionary(s => Key("s:" + s), s => s);
        var commits = held
            .Select(h => new CommitLocks(
                CostingLocksTests.Name(h.Plan),
                h.Plan.Commands[0] is AdjustCost,
                h.Locks.ToDictionary(l => names.GetValueOrDefault(l.Key) ?? l.Key.ToString("x", CultureInfo.InvariantCulture), l => l.Value, StringComparer.Ordinal)))
            .ToArray();

        CostingLocks.AssertCostingStaysOff(commits);

        Assert.True(commits.Count(c => c.Costing) >= 10);
        Assert.All(commits, c => Assert.Contains(c.Locks, l =>
            l.Value && l.Key.StartsWith((c.Costing ? CostCloseRows.ReachedCategory : CostCloseRows.PostedCategory) + "/", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task A_posting_and_the_batches_of_the_same_items_and_locations_never_wait_for_each_other(bool theBatchStandsStill, bool transfer)
    {
        // [SCENARIO] One commit stands still at its end, with every lock and row it takes; the other must commit meanwhile, on
        // another app server. The posting is an issue at SHOP, or a transfer from MAIN to SHOP; the batches cost the receipts
        // of both, which needs no CA entry.
        var posting = CommandPlan.Of(transfer ? TransferF(Nov(4), 4m) : IssueF(Nov(4), 1m));
        var batch = new CommandPlan(Id(), [Adjust(F, Shop, 1, 1), Adjust(F, Main, 1, 1)]);
        var (still, other) = theBatchStandsStill ? (batch, posting) : (posting, batch);
        var database = await postgres.CreateDatabaseAsync();
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in (Command[])[.. CostingGivens(), Receipt(Nov(2), Shop, RLine(F, 10m, 2.00m)), Receipt(Nov(2), Main, RLine(F, 10m, 2.00m, A01))])
        {
            await OkAsync(second, command);
        }

        var met = 0;
        await using var first = await PostgresKernel.CreateAsync(
            database,
            CostingModules(),
            new PostgresKernelOptions
            {
                Hooks = new KernelTestHooks
                {
                    BeforeCommit = async (plan, _, _) =>
                    {
                        if (plan.PlanId == still.PlanId)
                        {
                            var meanwhile = await second.ExecuteAsync(AnnaPosts, other, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);
                            Assert.True(meanwhile.Committed, Json(meanwhile.Errors));
                            met++;
                        }
                    },
                },
            },
            Ct);

        var result = await first.ExecuteAsync(AnnaPosts, still, Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(1, met);
        Assert.Equal(0, first.Reruns + second.Reruns);
        CostCloseRowsKit.AssertTheRowsAreTheScan(Company, await first.StreamsAsync(Ct), await first.ReadLogAsync(Ct));
        Assert.Equal(
            transfer ? ["FILTER:MAIN 1/2", "FILTER:SHOP 1/2"] : ["FILTER:MAIN 1/1", "FILTER:SHOP 1/2"],
            CostCloseRowsKit.Rows(Company, await first.StreamsAsync(Ct)));
    }
}
