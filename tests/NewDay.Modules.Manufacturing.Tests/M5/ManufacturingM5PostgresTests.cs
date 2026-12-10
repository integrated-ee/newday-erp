using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M5Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Lot traceability on PostgreSQL 17 (Testcontainers; every test makes its own database; needs Docker): MF159, the trace
/// rows of a database from before M5 built on the kernel's first start; MF170, concurrent consumption, output and
/// shipment of the same lots, where every committed movement has its edge and no refused one has; and the pages and
/// cursors of <c>lot.trace</c>, which equal the in-memory kernel's and stay within the O(page) bound.
/// </summary>
public sealed class ManufacturingM5PostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Rounds = 3;
    private const string Klient = "Klient AS";

    private static readonly CommandContext Ctx = TestContexts.Default;

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private async Task<(PostgresKernel Kernel, string Database)> KernelAsync(params Command[] more)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(GStockM2()).Append(CreateC2()).Concat(more))
        {
            await OkAsync(pg, command);
        }

        return (pg, database);
    }

    private static QueryDefinition TraceQueryOf(PostgresKernel pg) =>
        pg.Catalog.Queries.SingleOrDefault(q => q.Name == InventoryTraceReadNames.Trace)
            ?? throw new InvalidOperationException("No query lot.trace (I-M6): Inventory must register it.");

    /// <summary>One page of a trace on PostgreSQL, through a counting store, and the states it read.</summary>
    private static async Task<(LotTraceRow[] Rows, string? Next, int StatesRead)> PgPageAsync(PostgresKernel pg, Dictionary<string, string> filters, string? after, int limit)
    {
        var store = new CountingStateStore(pg);
        var scope = new ReadScope(Ctx.Tenant, Company, store, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Committed = pg };
        var page = await TraceQueryOf(pg).Read(scope, new QueryRequest(filters, after, limit), Ct);
        return ([.. page.Rows.Cast<LotTraceRow>()], page.Next, store.StatesRead);
    }

    /// <summary>Every row of a trace on PostgreSQL, each page held to the spec's bound.</summary>
    private static async Task<List<LotTraceRow>> PgTraceAsync(PostgresKernel pg, string item, string? lot = null, string? serial = null, string direction = Forward, int? maxDepth = null, bool includeReversed = false, int limit = QueryDefinition.MaxLimit)
    {
        var filters = TraceFilters(item, lot, serial, direction, maxDepth, includeReversed);
        var rows = new List<LotTraceRow>();
        string? after = null;
        for (var guard = 0; guard < 10_000; guard++)
        {
            var (page, next, read) = await PgPageAsync(pg, filters, after, limit);
            Assert.True(read <= TraceBound(limit, maxDepth ?? DefaultMaxDepth), $"A page of {limit} read {read} states on PostgreSQL.");
            rows.AddRange(page);
            if (next is null)
            {
                return rows;
            }

            after = next;
        }

        throw new InvalidOperationException("lot.trace did not end.");
    }

    private static readonly (string Item, string Lot, string Direction)[] GTraceNodes =
    [
        (R, "L-R1", Forward), (R, "L-R1", Backward), (T, "T-1", Forward), (T, "T-1", Backward), (Tp, "TP-1", Forward), (Tp, "TP-1", Backward),
    ];

    [Fact]
    public async Task MF159_a_database_from_before_M5_gets_its_trace_rows_on_the_first_start_the_same_as_built_live()
    {
        // [SCENARIO] MF159 (ADR 0015 item 4, ADR 0018: a synchronous projection never folded is folded from the event log on
        // the kernel's first start, and its list indexes are built)
        var (pg, database) = await KernelAsync();
        string live;
        await using (pg)
        {
            await GTraceAsync(c => OkAsync(pg, c));
            live = string.Join("\n---\n", await Task.WhenAll(GTraceNodes.Select(async n => Outline(await PgTraceAsync(pg, n.Item, n.Lot, direction: n.Direction)))));
        }

        // The database as a deploy before M5 left it: no trace rows, no index entries, and no record that they were built.
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var forget = new NpgsqlBatch(connection)
            {
                BatchCommands =
                {
                    new NpgsqlBatchCommand("DELETE FROM list_index_entry WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } },
                    new NpgsqlBatchCommand("DELETE FROM list_index WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } },
                    new NpgsqlBatchCommand("DELETE FROM stream WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } },
                    new NpgsqlBatchCommand("DELETE FROM sync_projection WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } },
                },
            };
            await forget.ExecuteNonQueryAsync(Ct);
            await using var left = new NpgsqlCommand("SELECT count(*) FROM stream WHERE category = $1", connection) { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } };
            Assert.Equal(0L, (long)(await left.ExecuteScalarAsync(Ct))!);
        }

        await using var after = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var rebuilt = string.Join("\n---\n", await Task.WhenAll(GTraceNodes.Select(async n => Outline(await PgTraceAsync(after, n.Item, n.Lot, direction: n.Direction)))));

        Assert.Equal(live, rebuilt);
        Assert.Contains("Shipment TABLE-P TP-1 2", rebuilt, StringComparison.Ordinal);
        await using (var connection = new NpgsqlConnection(database))
        {
            await connection.OpenAsync(Ct);
            await using var count = new NpgsqlCommand("SELECT count(*) FROM stream WHERE category = $1", connection) { Parameters = { new NpgsqlParameter { Value = InventoryTraceStreams.EdgeCategory } } };
            Assert.True((long)(await count.ExecuteScalarAsync(Ct))! > 0, "The first start folds the trace rows from the log.");
        }
    }

    [Fact]
    public async Task MF170_concurrent_consumption_output_and_shipment_of_the_same_lots_leave_an_edge_for_every_committed_movement_and_none_for_a_refused_one()
    {
        // [SCENARIO] MF170
        var (pg, database) = await KernelAsync();
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var soR = No(await OkAsync(pg, new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(R, 1000m, 20.00m)])), "SO");
        await OkAsync(pg, new ReleaseSalesOrder(Id(), soR));
        var soT = No(await OkAsync(pg, new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(T, 1000m, 100.00m)])), "SO");
        await OkAsync(pg, new ReleaseSalesOrder(Id(), soT));
        var refusals = 0;

        for (var round = 1; round <= Rounds; round++)
        {
            var date = Nov(2 + round);
            var resinLot = $"LC-{round}";
            var tableLot = $"TC-{round}";
            await OkAsync(pg, StockIn(date, Plant, new StockReceiptLine(R, 10m, 8.00m, Lot: resinLot)));
            await OkAsync(pg, StockIn(date, Plant, new StockReceiptLine(T, 3m, null, Lot: tableLot)));
            var a = No(await OkAsync(pg, CreateOrder(T, 2m, date)), MoSeries);
            await OkAsync(pg, Release(a, date));
            var b = No(await OkAsync(pg, CreateOrder(T, 2m, date)), MoSeries);
            await OkAsync(pg, Release(b, date));

            // Ten of the resin lot, three takers of four each; three of the table lot, two outputs of one and a shipment of four.
            (string Name, Command Command)[] race =
            [
                ("consume a", Consume(a, date, Comp(3, 4m, lot: resinLot))),
                ("consume b", Consume(b, date, Comp(3, 4m, lot: resinLot))),
                ("ship resin", Shipment(soR, date, 4m, lot: resinLot)),
                ("output a", Output(a, date, 1m, lot: tableLot)),
                ("output b", Output(b, date, 1m, lot: tableLot)),
                ("ship table", Shipment(soT, date, 4m, lot: tableLot)),
            ];
            var results = await Task.WhenAll(race.Select((r, i) => Task.Run(() => (i % 2 == 0 ? pg : other).ExecuteAsync(Ctx, CommandPlan.Of(r.Command), Ct), Ct)));
            var outcome = race.Select((r, i) => (r.Name, Result: results[i])).ToDictionary(x => x.Name, x => x.Result, StringComparer.Ordinal);
            foreach (var (name, result) in outcome.Where(o => !o.Value.Committed))
            {
                refusals++;
                Assert.True(result.Errors.Any(e => e.Code is "stock.insufficient" or "stock.reserved"), $"{name} was refused with {Json(result.Errors)}; a typed stock refusal is expected.");
                Assert.Empty(result.Numbers);
            }

            // At most ten of the resin lot went out; the table shipment needed an output before it.
            Assert.True(new[] { "consume a", "consume b", "ship resin" }.Count(n => outcome[n].Committed) <= 2, "Twelve of a lot of ten cannot all commit.");
            Assert.True(outcome["output a"].Committed && outcome["output b"].Committed, "Outputs need no stock and commit.");

            string Doc(string name, string series) => No(outcome[name], series);
            var resinUses = new List<string>();
            if (outcome["consume a"].Committed)
            {
                resinUses.Add($"1 Consumption RESIN {resinLot} 4 order {a}");
            }

            if (outcome["consume b"].Committed)
            {
                resinUses.Add($"1 Consumption RESIN {resinLot} 4 order {b}");
            }

            if (outcome["ship resin"].Committed)
            {
                resinUses.Add($"1 Shipment RESIN {resinLot} 4 doc {Doc("ship resin", "SH")} {Klient}");
            }

            Assert.Equal(resinUses.Order(StringComparer.Ordinal), (await PgTraceAsync(pg, R, resinLot, maxDepth: 1)).Select(Describe).Order(StringComparer.Ordinal));
            var tableSources = (await PgTraceAsync(pg, T, tableLot, direction: Backward, maxDepth: 1)).Select(Describe).ToArray();
            Assert.Equal(
                new[] { $"1 Output TABLE {tableLot} 1 order {a}", $"1 Output TABLE {tableLot} 1 order {b}" }.Order(StringComparer.Ordinal),
                tableSources.Where(r => r.Contains(" Output ", StringComparison.Ordinal)).Order(StringComparer.Ordinal));
            Assert.Single(tableSources, r => r.StartsWith($"1 StockReceipt TABLE {tableLot} 3 doc ", StringComparison.Ordinal));
            Assert.Equal(3, tableSources.Length);
            Assert.Equal(
                outcome["ship table"].Committed ? [$"1 Shipment TABLE {tableLot} 4 doc {Doc("ship table", "SH")} {Klient}"] : Array.Empty<string>(),
                (await PgTraceAsync(pg, T, tableLot, maxDepth: 1)).Select(Describe).ToArray());
        }

        Assert.True(refusals >= Rounds, $"Every round over-asks the resin lot, so at least one taker per round is refused ({refusals} refusals).");
    }

    [Fact]
    public async Task The_pages_and_cursors_of_a_trace_on_PostgreSQL_equal_the_in_memory_kernels()
    {
        // "Order is code point order" (ADR 0015 item 5): both kernels give identical pages and cursors.
        var (pg, _) = await KernelAsync();
        await using var __ = pg;
        await GTraceAsync(c => OkAsync(pg, c));
        var memory = ClockedKernel([.. Givens(), .. GStockM2(), CreateC2()]);
        await GTraceAsync(c => Task.FromResult(Run(memory, c)));

        foreach (var (item, lot, direction) in GTraceNodes)
        {
            var filters = TraceFilters(item, lot, null, direction, null, false);
            string? pgAfter = null;
            string? memoryAfter = null;
            do
            {
                var (pgRows, pgNext, read) = await PgPageAsync(pg, filters, pgAfter, 2);
                var page = await TraceQuery(memory).Read(PagedReadProbe.Scope(memory, memory), new QueryRequest(filters, memoryAfter, 2), Ct);
                Assert.True(read <= TraceBound(2, DefaultMaxDepth), $"A page of 2 read {read} states on PostgreSQL.");
                Assert.Equal(Outline(page.Rows.Cast<LotTraceRow>().ToArray()), Outline(pgRows));
                Assert.Equal(page.Next, pgNext);
                pgAfter = pgNext;
                memoryAfter = page.Next;
            }
            while (pgAfter is not null);
        }
    }
}
