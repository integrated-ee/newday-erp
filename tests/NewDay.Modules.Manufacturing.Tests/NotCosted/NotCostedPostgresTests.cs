using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.NotCosted.NotCostedKit;

namespace NewDay.Modules.Manufacturing.Tests.NotCosted;

/// <summary>
/// #814 on PostgreSQL 17: the issue's steps, the same command after the postings are costed, and a person asking while the
/// worker works off its backlog on another app server. Every test makes its own database. Needs Docker.
/// </summary>
public sealed class NotCostedPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Task<PostgresKernel> StartAsync(string database) =>
        PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>Hands a worker every event from the first on, and what its own commits add, until none is left.</summary>
    private static async Task DeliverAsync(PostgresKernel pg, Func<RecordedEvent, Task> worker)
    {
        for (var (delivered, round) = (0, 1); ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                await worker(log[delivered]);
            }
        }
    }

    private static Task CostItemsAsync(PostgresKernel pg)
    {
        var worker = new CostingWorker(pg, pg, Ctx.Tenant);
        return DeliverAsync(pg, e => worker.HandleAsync(e, Ct));
    }

    private static async Task<List<ProductionCostBatchAttempt>> CostOrdersAsync(PostgresKernel pg)
    {
        var worker = new ProductionCostingWorker(pg, pg, Ctx.Tenant);
        var attempts = new List<ProductionCostBatchAttempt>();
        await DeliverAsync(pg, async e => attempts.AddRange(await worker.HandleAsync(e, Ct)));
        return attempts;
    }

    /// <summary>
    /// The issue's state: a K order of 10 consumed SCREW 100 and RESIN 5 of lot L-R1 on 3 Nov and put out 4 on 4 Nov; the
    /// items' costing worker has run and sent notice 1; the production costing worker has been given nothing.
    /// </summary>
    private static async Task<(string Order, string Posting)> ConsumeBehindTheWorkerAsync(PostgresKernel pg)
    {
        foreach (var command in Givens().Concat(GStockM2()))
        {
            await OkAsync(pg, command);
        }

        var order = OrderNo(await OkAsync(pg, CreateOrder(K, 10m, Nov(2))));
        await OkAsync(pg, Release(order, Nov(2)));
        var posting = PostingNo(await OkAsync(pg, Consume(order, Nov(3), Comp(1, 100m), Comp(2, 5m, lot: "L-R1"))));
        await OkAsync(pg, Output(order, Nov(4), 4m));
        await CostItemsAsync(pg);
        var notice = await StateAsync<CostNoticeState>(pg, InventoryM2Streams.CostNotice(Company, InventoryM2Streams.ProductionTarget(order), 1));
        Assert.Equal((Nov(3), -2.50m), (notice!.Date, Assert.Single(notice.Lines).Delta.Total));
        Assert.Null(await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, order)));
        return (order, posting);
    }

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class => (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))?.State as T;

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    /// <summary>Every stream, and how many events and journal entries there are.</summary>
    private static async Task<string> EverythingAsync(PostgresKernel pg) =>
        Json(new { log = (await pg.ReadLogAsync(Ct)).Count, journal = (await pg.ReadJournalAsync(Ct)).Count, streams = Canon(await pg.StreamsAsync(Ct)) });

    /// <summary>What an order has cost: each line's actual value, each output's attributed and recognised value, and how far it is.</summary>
    private static string CostText(ProductionCostState? cost) => Json(new
    {
        cost!.Position,
        cost.NoticesApplied,
        cost.Charged,
        lines = cost.Lines.Select(l => new { l.ItemNo, l.Actual }),
        outputs = cost.Outputs.Select(o => new { o.Version, o.Line, o.Attributed, o.Recognised }),
    });

    /// <summary>The order's cost in a company in memory with the same postings whose workers never stopped.</summary>
    private static string NeverStopped()
    {
        var h = NewHarness();
        var order = NewKitOrder(h);
        h.Run(Consume(order, Nov(3), Comp(1, 100m), Comp(2, 5m, lot: "L-R1")));
        h.Run(Output(order, Nov(4), 4m));
        Assert.Equal((50.00m, 20.00m), (CostOf(h.Kernel, order)!.Charged, OutputLine(h.Kernel, order).Attributed.Total));
        return CostText(CostOf(h.Kernel, order));
    }

    [Fact]
    public async Task On_PostgreSQL_the_notice_is_refused_as_in_memory_and_the_same_command_commits_once_the_posting_is_costed()
    {
        // [SCENARIO] #814 on PostgreSQL, from "Reproduce" to the applied notice.
        await using var pg = await StartAsync(await postgres.CreateDatabaseAsync());
        var (order, posting) = await ConsumeBehindTheWorkerAsync(pg);
        var command = Notices(order, 1, 1);
        var before = await EverythingAsync(pg);

        var simulated = await pg.SimulateAsync(Ctx, CommandPlan.Of(command), Ct);
        var executed = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);

        Assert.False(executed.Committed);
        Assert.Equal(Describe(simulated), Describe(executed));
        var error = Assert.Single(executed.Errors);
        AssertNotCosted(error, order, 1, posting);
        Assert.Equal(before, await EverythingAsync(pg));
        var h = NewHarness();
        var (sameOrder, samePosting) = ConsumeBehindTheWorker(h);
        Assert.Equal(Json(AssertRefused(h, Notices(sameOrder, 1, 1), samePosting, 1)), Json(error));

        // The suggestion, twice (2 Nov, 3 Nov); then the refused command itself, and a retry of it.
        await OkAsync(pg, OwnPostings(order));
        await OkAsync(pg, OwnPostings(order));
        var applied = await OkAsync(pg, command);
        var retry = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(retry.Duplicate);
        Assert.Equal(Describe(applied), Describe(retry));

        // The worker starts and costs what is left, the output of 4 Nov.
        await CostOrdersAsync(pg);
        Assert.Equal(NeverStopped(), CostText(await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, order))));
        Assert.Equal(Canon(await pg.ReplayAsync(Ct)), Canon(await pg.StreamsAsync(Ct)));
    }

    [Fact]
    public async Task On_PostgreSQL_a_person_asks_while_the_worker_catches_up_and_the_notice_is_applied_once()
    {
        // [SCENARIO] #814, concurrency: on one app server a person sends the same command again and again; on another the
        // worker works off its backlog. Each answer is the refusal, until either the command commits or the worker was first
        // and it is stale. Nothing throws, and the order costs what it would have cost with no one asking.
        var database = await postgres.CreateDatabaseAsync();
        await using var office = await StartAsync(database);
        await using var server = await StartAsync(database);
        var (order, posting) = await ConsumeBehindTheWorkerAsync(office);
        var command = Notices(order, 1, 1);
        var refusals = 0;
        async Task<string> AskAsync()
        {
            var result = await office.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            if (result.Committed)
            {
                return "committed";
            }

            var error = Assert.Single(result.Errors);
            if (error.Code == "production.stale-batch")
            {
                return "stale";
            }

            AssertNotCosted(error, order, 1, posting);
            refusals++;
            return "refused";
        }

        Assert.Equal("refused", await AskAsync());
        var person = Task.Run(
            async () =>
            {
                string answer;
                var until = DateTimeOffset.UtcNow + TimeSpan.FromMinutes(1);
                while ((answer = await AskAsync()) == "refused")
                {
                    // A worker that fails leaves the posting not costed, and the person would ask for ever.
                    Assert.True(DateTimeOffset.UtcNow < until, "The worker did not cost the posting within a minute.");
                }

                return answer;
            },
            Ct);
        var worker = Task.Run(() => CostOrdersAsync(server), Ct);
        await Task.WhenAll(person, worker);

        TestContext.Current.TestOutputHelper?.WriteLine($"Refused {refusals} times, then {await person}.");
        Assert.DoesNotContain(await worker, a => a.Error?.Code == Code);

        // Events are delivered at least once: again, to a new worker, for a batch the person was ahead of.
        await CostOrdersAsync(server);
        Assert.Equal(NeverStopped(), CostText(await StateAsync<ProductionCostState>(server, ProductionStreams.Cost(Company, order))));
        var inbox = await StateAsync<CostInboxState>(server, InventoryM2Streams.CostInbox(Company, InventoryM2Streams.ProductionTarget(order)));
        Assert.Equal((1L, 1L), (inbox!.Counter, inbox.Applied));
        Assert.Equal(Canon(await server.ReplayAsync(Ct)), Canon(await server.StreamsAsync(Ct)));
    }
}
