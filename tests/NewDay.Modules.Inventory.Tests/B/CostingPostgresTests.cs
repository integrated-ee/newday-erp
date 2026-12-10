using System.Diagnostics;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md on PostgreSQL (Testcontainers): COST37 (two workers), COST38 (a person's open-ended batch reruns
/// when a posting adds a row), COST56 (close, posting and batch race) and the COST50 concurrency rule, and the COST72
/// load scenario (performance-gated).
/// </summary>
public sealed partial class CostingPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = InventoryA2TestData.AnnaPosts;

    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    private async Task<(PostgresKernel Kernel, string Database)> KernelAsync(PostgresKernelOptions? options = null, params Command[] more)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, CostingModules(), options ?? new PostgresKernelOptions(), Ct);
        foreach (var command in CostingGivens().Concat(more))
        {
            await OkAsync(pg, command);
        }

        return (pg, database);
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command, CommandContext? context = null)
    {
        var result = await pg.ExecuteAsync(context ?? Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>Delivers every event of the log to the worker, in order, re-reading the log until nothing new is left.</summary>
    private static async Task<List<CostBatchAttempt>> DrainAsync(PostgresKernel pg, CostingWorker worker, int from = 0)
    {
        var attempts = new List<CostBatchAttempt>();
        var delivered = from;
        while (true)
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return attempts;
            }

            for (; delivered < log.Count; delivered++)
            {
                attempts.AddRange(await worker.HandleAsync(log[delivered], Ct));
            }
        }
    }

    /// <summary>
    /// The business fingerprint (COST37): the events (stream, version, payload) sorted by stream and version, the journal
    /// entries (number, date, lines) sorted, and the state of every stock, cost and cost movement stream. CA numbers are
    /// masked: which item draws CA-1 depends on which worker wins a race between two streams; their gaplessness is
    /// checked apart.
    /// </summary>
    private static async Task<string> FingerprintAsync(PostgresKernel pg)
    {
        var log = await pg.ReadLogAsync(Ct);
        var journal = await pg.ReadJournalAsync(Ct);
        var states = await pg.StreamsAsync(Ct);
        var text = KernelJson.Canonical(new
        {
            events = log.OrderBy(e => e.Stream.ToString(), StringComparer.Ordinal).ThenBy(e => e.Version)
                .Select(e => new { stream = e.Stream.ToString(), e.Version, e.ContractName, e.Event }).ToArray(),
            journal = journal.Select(e => KernelJson.Canonical(new { e.Entry.DocumentNo, e.Entry.PostingDate, e.Entry.Lines })).Select(Mask).Order(StringComparer.Ordinal).ToArray(),
            states = states.Where(s => s.Key.Category is InventoryStreams.StockCategory or InventoryStreams.CostCategory or InventoryStreams.CostMovementCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
        });
        return Mask(text);
    }

    private static string Mask(string text) => CaNumber().Replace(text, "CA-#");

    [GeneratedRegex(@"CA-\d+")]
    private static partial Regex CaNumber();

    private static async Task<string[]> CaNumbersAsync(PostgresKernel pg) =>
        [.. (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry.DocumentNo).OfType<string>().Where(n => n.StartsWith("CA-", StringComparison.Ordinal)).Order(StringComparer.Ordinal)];

    /// <summary>COST40 and COST10 together, plus P and W, so several streams draw CA numbers.</summary>
    private static Command[] History() =>
    [
        .. G40Main(),
        TransferF(Nov(4)),
        Receipt(Nov(4), Shop, RLine(F, 10m, 4.00m)),
        IssueF(Nov(5), 8m),
        Receipt(Nov(2), Shop, RLine(P, 10m, 4.00m, lot: "L-1")),
        Receipt(Nov(3), Shop, RLine(P, 10m, 5.00m, lot: "L-2")),
        Issue(Nov(4), Shop, ILine(P, 5m, lot: "L-2")),
        Receipt(Nov(2), Main, RLine(W, 10m, 12.50m, A01)),
        Issue(Nov(5), Main, ILine(W, 4m, A01)),
        Reverse("ST-3", Nov(6)),
    ];

    [Fact]
    public async Task COST37_two_workers_on_two_app_servers_commit_every_batch_once_and_match_one_workers_fingerprint()
    {
        // [SCENARIO] COST37
        var (single, _) = await KernelAsync(more: History());
        await DrainAsync(single, new CostingWorker(single, single, TestContexts.Default.Tenant));
        var expected = await FingerprintAsync(single);
        var singleAdjusts = (await single.ReadLogAsync(Ct)).Count(e => e.Event is CostApplied);

        var (first, database) = await KernelAsync(more: History());
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        var workers = await Task.WhenAll(
            Task.Run(() => DrainAsync(first, new CostingWorker(first, first, TestContexts.Default.Tenant)), Ct),
            Task.Run(() => DrainAsync(second, new CostingWorker(second, second, TestContexts.Default.Tenant)), Ct));

        Assert.Equal(expected, await FingerprintAsync(first));
        Assert.Equal(singleAdjusts, (await first.ReadLogAsync(Ct)).Count(e => e.Event is CostApplied));
        var cas = await CaNumbersAsync(first);
        Assert.Equal(Enumerable.Range(1, cas.Length).Select(i => "CA-" + i).Order(StringComparer.Ordinal), cas);
        Assert.Equal(await CaNumbersAsync(single), cas);
        var outcomes = workers.SelectMany(w => w).ToArray();
        Assert.All(outcomes, a => Assert.Contains(a.Outcome, new[] { CostBatchOutcome.Committed, CostBatchOutcome.Duplicate, CostBatchOutcome.Stale, CostBatchOutcome.UpToDate, CostBatchOutcome.SourcePending }));
        Assert.All(outcomes, a => Assert.True(a.FromVersion <= a.ToVersion));

        // A third pass finds nothing to do.
        var third = await DrainAsync(first, new CostingWorker(first, first, TestContexts.Default.Tenant));
        Assert.DoesNotContain(third, a => a.Outcome == CostBatchOutcome.Committed);
        Assert.Equal(expected, await FingerprintAsync(first));
    }

    [Fact]
    public async Task COST38_a_persons_open_ended_batch_reruns_when_a_posting_adds_the_next_row_between_its_phases()
    {
        // [SCENARIO] COST38
        var attempts = new List<int>();
        PostgresKernel? other = null;
        var adjust = Adjust(F, Shop);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != adjust.CommandId)
                {
                    return;
                }

                attempts.Add(attempt);
                if (attempt == 0)
                {
                    var posted = await other!.ExecuteAsync(Ctx, CommandPlan.Of(IssueF(Nov(4), 1m)), ct);
                    Assert.True(posted.Committed, Json(posted.Errors));
                }
            },
        };
        var (pg, database) = await KernelAsync(new PostgresKernelOptions { Hooks = hooks }, [.. G10()]);
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        other = second;
        await OkAsync(pg, Adjust(F, Shop, toVersion: 1));
        await OkAsync(pg, Adjust(F, Shop, toVersion: 2));
        await OkAsync(pg, IssueF(Nov(4), 15m));
        var reruns = pg.Reruns;

        var result = await OkAsync(pg, adjust, TestContexts.Default);

        // The kernel re-decides under its locks within the same attempt (the hook runs once); Reruns counts it.
        Assert.Equal(0, attempts[0]);
        Assert.True(pg.Reruns > reruns, "The batch must be decided again: row 4's absence was in its read set.");
        var applied = Assert.Single(result.Events.Select(e => e.Event).OfType<CostApplied>());
        Assert.Equal((3L, 4L), (applied.FromVersion, applied.ToVersion));
        Assert.Equal(4L, (await pg.StateAsync<CostState>(InventoryStreams.Cost(Company, F, Shop), Ct))!.Position);
    }

    [Fact]
    public async Task COST50_a_posting_to_an_already_pending_stream_never_makes_the_close_rerun()
    {
        // [SCENARIO] COST50 / "Concurrency": the close reads row p + 1 only, which no ordinary posting writes again. A
        // refused close never reaches phase 2, so this is a close that commits: FILTER/SHOP is costed through November and
        // pending from 2 Dec (row 3, which does not block); between the close's phases a posting adds row 4 on 3 Dec.
        var attempts = new List<int>();
        PostgresKernel? other = null;
        var close = new ClosePeriod(Id(), Nov(1));
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == close.CommandId)
                {
                    attempts.Add(attempt);
                    if (attempt == 0)
                    {
                        Assert.True((await other!.ExecuteAsync(Ctx, CommandPlan.Of(IssueF(December(3), 1m)), ct)).Committed);
                    }
                }
            },
        };
        var (pg, database) = await KernelAsync(new PostgresKernelOptions { Hooks = hooks }, [.. G10()]);
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        other = second;
        await OkAsync(pg, Adjust(F, Shop, toVersion: 1));
        await OkAsync(pg, Adjust(F, Shop, toVersion: 2));
        await OkAsync(pg, IssueF(December(2), 15m));
        var reruns = pg.Reruns;

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(new[] { 0 }, attempts);
        Assert.Equal(reruns, pg.Reruns);
        Assert.Equal(4L, (await pg.LoadAsync(InventoryStreams.Stock(Company, F, Shop), Ct)).Version);
    }

    [Fact]
    public async Task COST50_a_first_movement_of_a_new_item_and_location_makes_the_close_rerun_and_block()
    {
        // [SCENARIO] COST50 / "Concurrency": the directory changes, so the close reruns and sees the new pending stream.
        var attempts = new List<int>();
        PostgresKernel? other = null;
        var close = new ClosePeriod(Id(), Nov(1));
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == close.CommandId)
                {
                    attempts.Add(attempt);
                    if (attempt == 0)
                    {
                        Assert.True((await other!.ExecuteAsync(Ctx, CommandPlan.Of(Receipt(Nov(29), Main, RLine(F, 1m, 1.00m, A01))), ct)).Committed);
                    }
                }
            },
        };
        var (pg, database) = await KernelAsync(new PostgresKernelOptions { Hooks = hooks });
        await using var second = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        other = second;
        var reruns = pg.Reruns;

        var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct);

        Assert.False(result.Committed);
        Assert.Equal(0, attempts[0]);
        Assert.True(pg.Reruns > reruns, "The directory changed, so the close must be decided again.");
        var blocker = Assert.Single(result.Errors, e => e.Code == "cost.pending");
        Assert.Equal((F, Main), (Arg(blocker, "item"), Arg(blocker, "location")));
    }

    [Fact]
    public async Task COST56_a_committed_close_never_missed_a_movement_or_batch_committed_before_it()
    {
        // [SCENARIO] COST56: rounds of a posting dated 30 Nov, a cost.adjust and period.close November, concurrently.
        for (var round = 0; round < 10; round++)
        {
            var (pg, database) = await KernelAsync(more: [.. G10()]);
            await using var b = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
            await using var c = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
            await OkAsync(pg, Adjust(F, Shop, toVersion: 1));
            await OkAsync(pg, Adjust(F, Shop, toVersion: 2));
            var posting = IssueF(Nov(30), 1m + (round % 3));
            var adjust = Adjust(F, Shop);
            var close = new ClosePeriod(Id(), Nov(1));

            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(posting), Ct), Ct),
                Task.Run(() => b.ExecuteAsync(TestContexts.Default, CommandPlan.Of(adjust), Ct), Ct),
                Task.Run(() => c.ExecuteAsync(TestContexts.Default, CommandPlan.Of(close), Ct), Ct));
            var (posted, adjusted, closed) = (results[0], results[1], results[2]);

            var log = await pg.ReadLogAsync(Ct);
            long PositionOf(Guid command) => log.First(e => e.CommandId == command).Position;
            if (!posted.Committed)
            {
                Assert.Equal(PeriodErrorCodes.Closed, posted.Errors[0].Code);
                Assert.True(closed.Committed);
            }

            if (closed.Committed && posted.Committed)
            {
                // The posting committed before the close, so the batch must have costed it before the close too.
                Assert.True(PositionOf(posting.CommandId) < PositionOf(close.CommandId));
                Assert.True(adjusted.Committed, "The close committed over a pending movement.");
                Assert.True(PositionOf(adjust.CommandId) < PositionOf(close.CommandId));
                Assert.Equal(3L, log.Where(e => e.CommandId == adjust.CommandId).Select(e => e.Event).OfType<CostApplied>().Single().ToVersion);
            }

            if (!closed.Committed)
            {
                Assert.Contains(closed.Errors, e => e.Code == "cost.pending");
                Assert.True(posted.Committed);
            }

            if (!adjusted.Committed)
            {
                Assert.Contains(adjusted.Errors, e => e.Code is "cost.up-to-date" or PeriodErrorCodes.NotOpen);
            }
        }
    }

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task COST72_under_load_postings_never_rerun_because_of_costing_and_pending_clears_within_5_seconds()
    {
        // [SCENARIO] COST72. Postings run one at a time at 100 a second on one app server, so any rerun of theirs can only
        // come from the worker on the other; the spec says there is none.
        var (posting, database) = await KernelAsync(more: [Receipt(Nov(2), Shop, RLine(F, 100_000m, 2.00m))]);
        await using var costingKernel = await PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions(), Ct);
        var worker = new CostingWorker(costingKernel, costingKernel, TestContexts.Default.Tenant);
        using var stop = new CancellationTokenSource();
        var delivered = 0;
        var workerLoop = Task.Run(
            async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    var log = await costingKernel.ReadLogAsync(Ct);
                    for (; delivered < log.Count; delivered++)
                    {
                        await worker.HandleAsync(log[delivered], Ct);
                    }

                    await Task.Delay(100, Ct);
                }
            },
            Ct);

        var clock = Stopwatch.StartNew();
        var i = 0;
        while (clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            Command command = i % 20 == 19 ? Receipt(Nov(3), Shop, RLine(F, 10m, 2.00m + (i % 7))) : IssueF(Nov(3), 1m);
            await OkAsync(posting, command);
            i++;
            var due = TimeSpan.FromMilliseconds(i * 10);
            if (clock.Elapsed < due)
            {
                await Task.Delay(due - clock.Elapsed, Ct);
            }
        }

        var loadEnd = Stopwatch.StartNew();
        while (loadEnd.Elapsed < TimeSpan.FromSeconds(5)
            && (await costingKernel.StateAsync<CostState>(InventoryStreams.Cost(Company, F, Shop), Ct))?.Position != (await posting.LoadAsync(InventoryStreams.Stock(Company, F, Shop), Ct)).Version)
        {
            await Task.Delay(50, Ct);
        }

        await stop.CancelAsync();
        await workerLoop;
        Assert.Equal(0L, posting.Reruns);
        Assert.True(loadEnd.Elapsed < TimeSpan.FromSeconds(5), "Cost pending did not clear within 5 s of the load stopping.");
    }
}
