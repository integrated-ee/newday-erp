using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 16 on PostgreSQL 17 (Testcontainers; every test makes its own database): MF160–MF164, MF166, MF167, the
/// concurrent forms of MF239 and MF240, and replay of an M2 history. MF165 is checked by ManufacturingHarness on every
/// cost command of the in-memory suites. MF171 (the load test) is not covered (SCENARIOS.md). Needs Docker.
/// </summary>
public sealed partial class ManufacturingM2PostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Rounds = 3;

    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<(PostgresKernel Kernel, string Database)> KernelAsync(IEnumerable<Command> givens)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in givens)
        {
            await OkAsync(pg, command);
        }

        return (pg, database);
    }

    private static Command[] M2Givens(params Command[] more) => [.. Givens(), .. GStockM2(), .. more];

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static Task<ExecutionResult[]> RaceAsync(PostgresKernel a, PostgresKernel b, Command first, Command second) =>
        Task.WhenAll(
            Task.Run(() => a.ExecuteAsync(Ctx, CommandPlan.Of(first), Ct), Ct),
            Task.Run(() => b.ExecuteAsync(Ctx, CommandPlan.Of(second), Ct), Ct));

    private static (ExecutionResult Winner, ExecutionResult Loser) OneWins(ExecutionResult[] results)
    {
        var winner = Assert.Single(results, r => r.Committed);
        var loser = Assert.Single(results, r => !r.Committed);
        Assert.All(loser.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A loser gets a typed refusal, not {e.Code}."));
        Assert.Empty(loser.Numbers);
        return (winner, loser);
    }

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class => (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))?.State as T;

    /// <summary>Delivers the log to both workers, re-reading it until nothing new is left.</summary>
    private static async Task DrainAsync(PostgresKernel pg, CostingWorker costing, ProductionCostingWorker production)
    {
        var delivered = 0;
        for (var round = 1; ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    private static Task DrainAsync(PostgresKernel pg) =>
        DrainAsync(pg, new CostingWorker(pg, pg, Ctx.Tenant), new ProductionCostingWorker(pg, pg, Ctx.Tenant));

    private static async Task<string> FingerprintAsync(PostgresKernel pg)
    {
        string[] categories =
        [
            InventoryStreams.StockCategory, InventoryStreams.CostCategory, InventoryM2Streams.CostLayerCategory, ProductionStreams.CostCategory,
        ];
        var journal = await pg.ReadJournalAsync(Ct);
        var states = await pg.StreamsAsync(Ct);
        return CaNumber().Replace(
            KernelJson.Canonical(new
            {
                journal = journal.Select(e => KernelJson.Canonical(new { e.Entry.PostingDate, e.Entry.Lines })).Order(StringComparer.Ordinal).ToArray(),
                states = states.Where(s => categories.Contains(s.Key.Category)).OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                    .Select(s => new { stream = s.Key.ToString(), s.Value.State }).ToArray(),
            }),
            "CA-#");
    }

    /// <summary>The streams as canonical JSON, keyed by the stream id's text (System.Text.Json cannot key by <see cref="StreamId"/>).</summary>
    private static string CanonicalStreams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    [GeneratedRegex(@"CA-\d+")]
    private static partial Regex CaNumber();

    private static async Task<string> ReleasedOrderAsync(PostgresKernel pg, string item, decimal quantity, DateOnly date)
    {
        var order = No(await OkAsync(pg, CreateOrder(item, quantity, date)), MoSeries);
        await OkAsync(pg, Release(order, date));
        return order;
    }

    [Fact]
    public async Task MF160_two_consumptions_of_the_last_lot_quantity_one_commits_the_other_is_refused_stock_insufficient()
    {
        // [SCENARIO] MF160
        var (pg, database) = await KernelAsync(M2Givens(StockOut(Nov(1), Plant, ILine(R, 5m, lot: "L-R1"))));
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var mo1 = await ReleasedOrderAsync(pg, T, 10m, Nov(2));
        var mo2 = await ReleasedOrderAsync(pg, T, 10m, Nov(2));

        for (var round = 1; round <= Rounds; round++)
        {
            // Each round posts after the last (no backdating, erratum E10): round r receives on 2r Nov and consumes on 2r+1 Nov.
            var lot = round == 1 ? "L-R1" : $"L-X{round}";
            var consumed = Nov(2 * round + 1);
            if (round > 1)
            {
                await OkAsync(pg, StockIn(Nov(2 * round), Plant, RLine(R, 5m, 8.00m, lot: lot)));
            }

            var before = await pg.LastSequenceAsync(Company, MpSeries, Ct);
            var (winner, loser) = OneWins(await RaceAsync(pg, other, Consume(mo1, consumed, Comp(3, 5m, lot: lot)), Consume(mo2, consumed, Comp(3, 5m, lot: lot))));

            Assert.Contains(loser.Errors, e => e.Code == "stock.insufficient");
            Assert.Equal($"MP-{before + 1}", Assert.Single(winner.Numbers, n => n.Series == MpSeries).Value);
            Assert.Equal(before + 1, await pg.LastSequenceAsync(Company, MpSeries, Ct));
        }
    }

    [Fact]
    public async Task MF161_two_outputs_of_the_last_planned_unit_one_commits_the_other_is_refused_over_output()
    {
        // [SCENARIO] MF161
        var (pg, database) = await KernelAsync(M2Givens());
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);

        for (var round = 1; round <= Rounds; round++)
        {
            // Each round posts after the last (no backdating, erratum E10): round r runs from 3r-1 to 3r+1 Nov.
            var shift = 3 * (round - 1);
            var order = await ReleasedOrderAsync(pg, T, 10m, Nov(2 + shift));
            await OkAsync(pg, Output(order, Nov(3 + shift), 9m, lot: $"T-{round}"));

            var (_, loser) = OneWins(await RaceAsync(pg, other, Output(order, Nov(4 + shift), 1m, lot: $"T-{round}"), Output(order, Nov(4 + shift), 1m, lot: $"T-{round}")));

            Assert.Contains(loser.Errors, e => e.Code == "production.over-output");
            Assert.Equal(10m, Assert.Single((await StateAsync<ProductionOrderState>(pg, ProductionStreams.Order(Company, order)))!.Outputs).OutputQuantity);
        }
    }

    [Fact]
    public async Task MF162_close_and_consumption_concurrently_serialise_and_the_worker_attributes_every_committed_cost()
    {
        // [SCENARIO] MF162
        var (pg, database) = await KernelAsync(M2Givens());
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);

        for (var round = 1; round <= Rounds; round++)
        {
            // Each round posts after the last (no backdating, erratum E10): a consumption that won round r's race on
            // 3r+1 Nov would otherwise make round r+1's first consumption backdated (#568).
            var shift = 3 * (round - 1);
            var order = await ReleasedOrderAsync(pg, K, 10m, Nov(2 + shift));
            await OkAsync(pg, Consume(order, Nov(3 + shift), Comp(1, 10m)));

            var results = await RaceAsync(pg, other, CloseOrder(order, Nov(5 + shift)), Consume(order, Nov(4 + shift), Comp(1, 10m)));

            var close = results[0];
            var consumption = results[1];
            Assert.True(close.Committed, $"The close commits in either order: {Json(close.Errors)}");
            if (!consumption.Committed)
            {
                Assert.Contains(consumption.Errors, e => e.Code == "production.order-closed");
            }

            await DrainAsync(pg);
            var cost = (await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, order)))!;
            Assert.Equal(consumption.Committed ? 2.00m : 1.00m, cost.Charged);
            Assert.True(cost.Closed);
        }
    }

    [Fact]
    public async Task MF163_activation_and_receipt_of_a_standard_item_concurrently_value_at_the_standard_then_active()
    {
        // [SCENARIO] MF163
        var (pg, database) = await KernelAsync(M2Givens(CostVersion(Std2027, Dec(1)), Set(Std2027, B, 4.20m), Po(V1, Dec(1), Plant, PoLine(B, 10m, 4.10m)), IssuePo("PO-4")));
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);

        // Erratum E57: both on 2 Dec (the version is effective from 1 Dec), so neither is backdated behind the other and
        // both commit in either order.
        var results = await RaceAsync(pg, other, Activate(B, Std2027, Dec(2)), Receive("PO-4", Dec(2), RcLine(1, 10m)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var stock = (await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, B, Plant)))!;
        Assert.Equal((110m, Round2(110m * 4.20m)), (stock.Quantity, stock.Value));
        var lines = (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == InventoryAccount && l.Stock == new StockRef(B, Plant));
        Assert.Equal(stock.Value, lines.Sum(l => l.Amount.Amount));
    }

    [Fact]
    public async Task MF164_a_BOM_certification_and_a_consumption_that_together_make_a_cycle_one_commits()
    {
        // [SCENARIO] MF164
        var (pg, database) = await KernelAsync(M2Givens(Bom(Ctrl, V1Code, Oct(1), Line(K, 1m))));
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var mo2 = await ReleasedOrderAsync(pg, K, 10m, Nov(2));

        var (_, loser) = OneWins(await RaceAsync(pg, other, Certify(Ctrl, V1Code), Consume(mo2, Nov(3), new ProductionConsumptionLine(1m, ItemNo: Ctrl, Serials: ["C-1"]))));

        Assert.Contains(loser.Errors, e => e.Code is "bom.cycle-method" or "production.cycle-method");
    }

    /// <summary>G-V steps 1–9 on PostgreSQL with no worker running (provisional values only).</summary>
    private static async Task<string> GvAsync(PostgresKernel pg)
    {
        var order = await ReleasedOrderAsync(pg, M, 5m, Nov(2));
        var so = No(await OkAsync(pg, new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(M, 5m, 1500.00m)])), "SO");
        await OkAsync(pg, new ReleaseSalesOrder(Id(), so));
        await OkAsync(pg, Consume(order, Nov(3), Comp(1, 10m)));
        await OkAsync(pg, Time(order, Nov(10), Op(10, 20m)));
        await OkAsync(pg, Consume(order, Nov(12), Comp(2, 1m, serial: "C-1", forUnit: Unit(M, "SN-1"))));
        await OkAsync(pg, OutputSerial(order, Nov(20), "SN-1"));
        await OkAsync(pg, new PostSalesShipment(Id(), so, Nov(25), [new SalesShipmentLineInput(1, 1m, Serials: ["SN-1"])]));
        await OkAsync(pg, Time(order, Dec(10), Op(10, 20m)));
        await OkAsync(pg, Consume(order, Dec(12), Comp(2, 1m, serial: "C-2", forUnit: Unit(M, "SN-2"))));
        await OkAsync(pg, OutputSerial(order, Dec(15), "SN-2"));
        await OkAsync(pg, new PostSalesShipment(Id(), so, Dec(20), [new SalesShipmentLineInput(1, 1m, Serials: ["SN-2"])]));
        return order;
    }

    [Fact]
    public async Task MF166_both_workers_on_two_app_servers_match_a_single_workers_fingerprint()
    {
        // [SCENARIO] MF166
        var (single, _) = await KernelAsync(M2Givens(MTolerances()));
        await using var s = single;
        var order = await GvAsync(single);
        await DrainAsync(single);
        var expected = await FingerprintAsync(single);

        var (first, database) = await KernelAsync(M2Givens(MTolerances()));
        await using var f = first;
        await GvAsync(first);
        await using var second = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        await Task.WhenAll(Task.Run(() => DrainAsync(first), Ct), Task.Run(() => DrainAsync(second), Ct));
        await DrainAsync(first);

        Assert.Equal(expected, await FingerprintAsync(first));
        var cost = (await StateAsync<ProductionCostState>(first, ProductionStreams.Cost(Company, order)))!;
        Assert.Equal(new[] { 640.00m, 690.00m }, cost.Outputs.Select(o => o.Attributed.Total).ToArray());
        var cas = (await first.ReadJournalAsync(Ct)).Select(e => e.Entry.DocumentNo).OfType<string>().Where(n => n.StartsWith("CA-", StringComparison.Ordinal)).ToArray();
        Assert.Equal(cas.Length, cas.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(cas.Length, await first.LastSequenceAsync(Company, CaSeries, Ct));
        Assert.Equal(CanonicalStreams(await first.StreamsAsync(Ct)), CanonicalStreams(await first.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task MF167_two_item_streams_forwarding_to_one_order_at_once_both_notices_are_applied_once()
    {
        // [SCENARIO] MF167: R (L-R1 at 8.00 against the provisional 8.50) and R2 (lot A at 1.00 against 2.00) both
        // consumed into MO-20 and costed by two cost.adjust commands at once, on two servers.
        Command[] r2 =
        [
            Item("RESIN-2", "Resin 2", "KG", Goods, CostingMethod.Fifo, ItemTracking.Lot),
            StockIn(Nov(1), Plant, RLine("RESIN-2", 10m, 1.00m, lot: "A")),
            StockIn(Nov(1), Plant, RLine("RESIN-2", 10m, 3.00m, lot: "B")),
        ];

        async Task<(PostgresKernel Kernel, string Database, string Order)> SetupAsync()
        {
            var (pg, database) = await KernelAsync(M2Givens(r2));
            await DrainAsync(pg);
            var order = await ReleasedOrderAsync(pg, K, 10m, Nov(2));
            await OkAsync(pg, Consume(order, Nov(3), Comp(2, 5m, lot: "L-R1"), new ProductionConsumptionLine(1m, ItemNo: "RESIN-2", Lot: "A")));
            await OkAsync(pg, Output(order, Nov(4), 10m));
            return (pg, database, order);
        }

        var (serial, _, serialOrder) = await SetupAsync();
        await using var s = serial;
        await OkAsync(serial, new AdjustCost(Id(), R, Plant));
        await OkAsync(serial, new AdjustCost(Id(), "RESIN-2", Plant));
        await DrainAsync(serial);
        var expected = (await StateAsync<ProductionCostState>(serial, ProductionStreams.Cost(Company, serialOrder)))!;
        Assert.Equal(41.00m, expected.Charged);

        var (pg, database, order) = await SetupAsync();
        await using var p = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var target = InventoryM2Streams.ProductionTarget(order);
        var before = (await StateAsync<CostInboxState>(pg, InventoryM2Streams.CostInbox(Company, target)))?.Counter ?? 0L;

        var results = await RaceAsync(pg, other, new AdjustCost(Id(), R, Plant), new AdjustCost(Id(), "RESIN-2", Plant));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var inbox = (await StateAsync<CostInboxState>(pg, InventoryM2Streams.CostInbox(Company, target)))!;
        Assert.Equal(before + 2, inbox.Counter);
        await DrainAsync(pg);
        var cost = (await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, order)))!;
        Assert.Equal(inbox.Counter, (await StateAsync<CostInboxState>(pg, InventoryM2Streams.CostInbox(Company, target)))!.Applied);
        Assert.Equal(expected.Charged, cost.Charged);
        Assert.Equal(expected.Outputs.Select(o => o.Attributed).ToArray(), cost.Outputs.Select(o => o.Attributed).ToArray());
    }

    [Fact]
    public async Task MF239_concurrent_reservations_of_the_same_lot_exactly_one_commits()
    {
        // [SCENARIO] MF239
        var (pg, database) = await KernelAsync([.. Givens(), .. GStock(), .. CoilItems()]);
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var orders = new List<string>();
        for (var i = 0; i < 2 * Rounds; i++)
        {
            orders.Add(await ReleasedOrderAsync(pg, BlankB, 10m, Dec(1)));
        }

        foreach (var command in Gr80())
        {
            await OkAsync(pg, command);
        }

        for (var round = 0; round < Rounds; round++)
        {
            var lot = round == 0 ? "K-2" : $"K-{10 + round}";
            if (round > 0)
            {
                await OkAsync(pg, StockIn(Dec(2), Plant, RLine(Coil1000, 30m, 16.00m, lot: lot).WithLotAttributes(Coil(1000m, 30m, 471m))));
            }

            var (a, b) = (orders[2 * round], orders[(2 * round) + 1]);
            var (_, loser) = OneWins(await RaceAsync(pg, other, new ReserveProductionMaterial(Id(), a, 1, 30m, Lot: lot), new ReserveProductionMaterial(Id(), b, 1, 30m, Lot: lot)));

            var refused = Assert.Single(loser.Errors, e => e.Code == "reservation.unavailable");
            Assert.Equal("0", Arg(refused, "available"));
        }
    }

    [Fact]
    public async Task MF240_concurrent_releases_serialise_on_the_stock_stream_and_the_first_commit_reserves_first()
    {
        // [SCENARIO] MF240
        var (pg, database) = await KernelAsync([.. Givens(), .. GStock(), .. CoilItems(), .. Gr80()]);
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var mo85 = No(await OkAsync(pg, CreateOrder(BlankB, 10m, Dec(2))), MoSeries);
        var mo86 = No(await OkAsync(pg, CreateOrder(BlankB, 10m, Dec(2))), MoSeries);

        var results = await RaceAsync(pg, other, Release(mo85, Dec(2)), Release(mo86, Dec(2)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var r85 = (await StateAsync<ReservationState>(pg, InventoryM2Streams.Reservation(Company, Coil1000, Plant, mo85, 1)))!;
        var r86 = (await StateAsync<ReservationState>(pg, InventoryM2Streams.Reservation(Company, Coil1000, Plant, mo86, 1)))!;
        var (first, second) = r85.CreationSequence < r86.CreationSequence ? (r85, r86) : (r86, r85);
        Assert.Equal((30m, 2m), (first.Quantity, second.Quantity));
        var shortage = results.SelectMany(r => r.Events).Select(e => e.Event).OfType<ProductionMaterialReserved>().Single(e => e.OrderNo == second.OrderNo).Shortage;
        Assert.Equal(28m, shortage);
        Assert.Equal(32m, (await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, Coil1000, Plant)))!.Reserved);
    }
}
