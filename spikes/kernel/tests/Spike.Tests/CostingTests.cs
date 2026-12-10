using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths.Costing;
using Spike.Paths.OwnTables;

namespace Spike.Tests;

/// <summary>The FIFO engine and the adjustment-date rule, without a database.</summary>
public class FifoEngineTests
{
    private static readonly DateOnly Oct31 = new(2026, 10, 31);

    private static StockMovement In(long v, decimal q, decimal value) => new(v, true, q, value, Oct31);
    private static StockMovement Out(long v, decimal q, decimal provisional = 0) => new(v, false, q, provisional, Oct31);

    [Fact]
    public void A_shipment_takes_the_oldest_layers_first_and_the_last_take_of_a_layer_gets_what_is_left()
    {
        // Given an opening layer of 3 units at 10.00 (value 30.00 does not divide evenly by 3 units at 3.333…)
        var opening = new CostLayer(0, 3, 10.00m, 3, 10.00m, 1);
        var r = Fifo.Apply([opening], 1, [In(2, 10, 120.00m), Out(3, 1, 4.00m), Out(4, 4, 12.00m)]);

        Assert.Equal(
            [new LayerTake(3, 0, 1, 3.33m), new LayerTake(4, 0, 2, 6.67m), new LayerTake(4, 1, 2, 24.00m)],
            r.Takes);
        Assert.Equal([new OutboundCost(3, 1, 4.00m, 3.33m), new OutboundCost(4, 4, 12.00m, 30.67m)], r.Outbound);
        Assert.Equal(3.33m - 4.00m + 30.67m - 12.00m, r.NetAdjustment);
        Assert.Equal([new CostLayer(1, 10, 120.00m, 8, 96.00m, 2)], r.NewLayers);
        Assert.Equal([new CostLayer(0, 3, 10.00m, 0, 0.00m, 1)], r.ChangedLayers);
        Assert.Equal(2, r.NextLayerNo);
    }

    [Fact]
    public void Shipping_more_than_the_layers_hold_is_refused_by_the_engine()
    {
        var e = Assert.Throws<CostingException>(() => Fifo.Apply([new CostLayer(0, 2, 20m, 2, 20m, 1)], 1, [Out(2, 3)]));
        Assert.Equal("cost.layers-exhausted", e.Code);
    }

    // Property: costing the same movements in any split into batches gives the same takes and layers
    // to the cent as one pass. This is what lets the worker batch freely and the replay check
    // recompute everything in one pass.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Any_split_into_batches_gives_the_same_costs_as_one_pass(int seed)
    {
        var rnd = new Random(seed);
        var opening = new CostLayer(0, 50, 517.37m, 50, 517.37m, 1);
        var movements = new List<StockMovement>();
        decimal onHand = 50;
        for (long v = 2; v < 400; v++)
        {
            if (onHand < 5 || rnd.NextDouble() < 0.3)
            {
                var q = 1 + rnd.Next(60);
                movements.Add(In(v, q, Posting.Round(q * (5m + (decimal)rnd.NextDouble() * 20m))));
                onHand += q;
            }
            else
            {
                var q = Math.Min(onHand, 1 + rnd.Next(25)) / (rnd.NextDouble() < 0.2 ? 3m : 1m);
                q = Math.Round(q, 6);
                movements.Add(Out(v, q, Posting.Round(q * 9.5m)));
                onHand -= q;
            }
        }
        var single = Fifo.Apply([opening], 1, movements);

        var layers = new Dictionary<long, CostLayer> { [0] = opening };
        var takes = new List<LayerTake>();
        var outbound = new List<OutboundCost>();
        long next = 1;
        for (var i = 0; i < movements.Count;)
        {
            var size = 1 + rnd.Next(40);
            var batch = movements.Skip(i).Take(size).ToList();
            i += batch.Count;
            var r = Fifo.Apply(layers.Values.Where(l => l.RemainingQuantity > 0).OrderBy(l => l.LayerNo).ToList(), next, batch);
            foreach (var l in r.NewLayers.Concat(r.ChangedLayers)) layers[l.LayerNo] = l;
            takes.AddRange(r.Takes);
            outbound.AddRange(r.Outbound);
            next = r.NextLayerNo;
        }

        Assert.Equal(single.Takes, takes);
        Assert.Equal(single.Outbound, outbound);
        var singleLayers = single.NewLayers.Concat(single.ChangedLayers).Append(opening).GroupBy(l => l.LayerNo).Select(g => g.First()).OrderBy(l => l.LayerNo);
        Assert.Equal(singleLayers, layers.Values.OrderBy(l => l.LayerNo));
        Assert.Equal(movements.Where(m => m.Inbound).Sum(m => m.Value) + opening.Value - takes.Sum(t => t.Value), layers.Values.Sum(l => l.RemainingValue));
    }

    [Fact]
    public void An_adjustment_posts_on_the_movement_date_if_its_period_is_open_otherwise_on_the_first_open_period()
    {
        (DateOnly, bool)[] octOpen = [(new(2026, 9, 1), true), (new(2026, 10, 1), false), (new(2026, 11, 1), false)];
        (DateOnly, bool)[] octClosed = [(new(2026, 9, 1), true), (new(2026, 10, 1), true), (new(2026, 11, 1), false)];
        (DateOnly, bool)[] allClosed = [(new(2026, 10, 1), true)];
        Assert.Equal(Oct31, Periods.AdjustmentDate(Oct31, octOpen));
        Assert.Equal(new DateOnly(2026, 11, 1), Periods.AdjustmentDate(Oct31, octClosed));
        Assert.Equal(new DateOnly(2026, 10, 1), Periods.AdjustmentDate(new DateOnly(2026, 9, 15), octOpen));
        Assert.Null(Periods.AdjustmentDate(Oct31, allClosed));
    }
}

/// <summary>The costing worker's handler, given a snapshot, without a database.</summary>
public class CostApplyHandlerTests
{
    private static readonly Guid Item = Guid.NewGuid(), Location = Guid.NewGuid();
    private static readonly DateOnly Oct31 = new(2026, 10, 31);

    /// <summary>Costing stands at stock version 1 with one opening layer of 10 units worth 100.00.</summary>
    private static Snapshot State(string periods) => new([
        new ReadResult(Read.CostState(Item, Location, forWrite: true), [0L, 1L, 1L, "[[0, 10, 100.00, 10, 100.00, 1]]"]),
        new ReadResult(Read.Periods(forWrite: false), [periods]),
    ]);

    private static ApplyCost Ship4At38(long from = 1) =>
        new(Guid.NewGuid(), Item, Location, from, [new StockMovement(from + 1, false, 4, 38.00m, Oct31)]);

    [Fact]
    public void Given_october_is_open_then_the_adjustment_posts_on_the_shipment_date()
    {
        var d = new CostingHandlers(CostingMode.Deferred, Sabotage.None).Decide(Ship4At38(), State("2026-10-01=open,2026-11-01=open"));
        Assert.Null(d.Refusal);
        Assert.Equal(Oct31, d.PostingDate);
        // FIFO cost 40.00 against 38.00 provisional: 2.00 more cost of goods sold.
        Assert.Equal([new JournalLine(Accounts.Cogs, 2.00m, Dimensions.None), new JournalLine(Accounts.Inventory, -2.00m, Dimensions.None)], d.Lines);
    }

    [Fact]
    public void Given_october_is_closed_then_the_adjustment_posts_on_the_first_day_of_the_first_open_period()
    {
        var d = new CostingHandlers(CostingMode.Deferred, Sabotage.None).Decide(Ship4At38(), State("2026-10-01=closed,2026-11-01=open"));
        Assert.Null(d.Refusal);
        Assert.Equal(new DateOnly(2026, 11, 1), d.PostingDate);
    }

    [Fact]
    public void Given_no_open_period_then_the_batch_is_refused()
    {
        var d = new CostingHandlers(CostingMode.Deferred, Sabotage.None).Decide(Ship4At38(), State("2026-10-01=closed"));
        Assert.Equal("period.none-open", d.Refusal);
    }

    /// <summary>5 units worth 50.00 on hand at stock version 3, October open.</summary>
    private static Snapshot FiveOnHand() => new([
        new ReadResult(Read.Stock(Item, Location, forWrite: true), [3L, 5m, 50.00m]),
        new ReadResult(Read.Periods(forWrite: false), ["2026-10-01=open"]),
    ]);

    [Theory]
    [InlineData(5, null, 50.00)]   // all of it: the whole value, nothing left behind
    [InlineData(2, null, 20.00)]   // part of it: at the moving average
    [InlineData(6, "stock.insufficient", 0)]
    public void A_shipment_posts_at_the_moving_average_up_to_the_stock_on_hand_and_is_refused_beyond_it(int quantity, string? refusal, decimal provisional)
    {
        var d = new CostingHandlers(CostingMode.Deferred, Sabotage.None).Decide(new PostShipment(Guid.NewGuid(), Item, Location, quantity, Oct31), FiveOnHand());
        Assert.Equal(refusal, d.Refusal);
        if (refusal is null) Assert.Equal([new JournalLine(Accounts.Cogs, provisional, Dimensions.None), new JournalLine(Accounts.Inventory, -provisional, Dimensions.None)], d.Lines);
    }

    [Fact]
    public void Given_costing_stands_elsewhere_then_the_batch_is_refused_as_stale()
    {
        var d = new CostingHandlers(CostingMode.Deferred, Sabotage.None).Decide(Ship4At38(from: 2), State("2026-10-01=open"));
        Assert.Equal("cost.stale-batch", d.Refusal);
    }
}

/// <summary>Q3 scenarios on a database, one command at a time, with the worker driven by hand.</summary>
[Collection("postgres")]
public class CostingScenarioTests(PostgresFixture pg)
{
    // The first 3 items start with 10 units at each location, at their seed cost.
    private static readonly SeedData Seed = SeedData.Create() with { HotItemOpeningQuantity = 10m };
    private static readonly Item Item = Seed.HotItems[0];
    private static readonly Guid Location = Seed.Locations[0].Id;
    private static readonly DateOnly Oct31 = Seed.PostingDate;

    private async Task<(CostingPath Path, string Db)> NewPath(CostingMode mode = CostingMode.Deferred)
    {
        var db = await pg.Server.CreateDatabaseAsync("costing");
        var path = new CostingPath(mode, Sabotage.None, workerPollInterval: TimeSpan.FromHours(1));
        await path.InitializeAsync(db, Seed, new RunContext(NoFaults.Instance, new PathMetrics()), default);
        return (path, db);
    }

    private static PostReceipt Receive(decimal quantity, decimal unitCost) => new(Guid.NewGuid(), Item.Id, Location, quantity, unitCost, Oct31);
    private static PostShipment Ship(decimal quantity, DateOnly? date = null) => new(Guid.NewGuid(), Item.Id, Location, quantity, date ?? Oct31);

    private static async Task<CommandOutcome> Run(CostingPath path, Command c) => await path.ExecuteAsync(c, default);

    private static async Task<T> Scalar<T>(string db, string sql, params object[] args)
    {
        await using var conn = new NpgsqlConnection(db);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return (T)(await cmd.ExecuteScalarAsync())!;
    }

    [Fact]
    public async Task Given_receipts_at_two_costs_when_a_shipment_spans_three_layers_then_the_worker_posts_its_FIFO_cost_and_cost_pending_clears()
    {
        var (path, db) = await NewPath();
        await using var _ = path;
        var opening = Posting.Round(10 * Item.UnitCost);

        Assert.Equal(OutcomeStatus.Committed, (await Run(path, Receive(10, 12m))).Status);
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, Receive(10, 15m))).Status);
        var ship = Ship(25);
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, ship)).Status);
        var provisional = Posting.Round((opening + 270m) * 25 / 30);
        Assert.Equal(provisional, await Scalar<decimal>(db, "SELECT sum(amount) FROM journal_line WHERE account = '4000'"));
        Assert.Equal(3, await path.PendingMovementsAsync(default));

        await path.Worker!.PassAsync(default);

        // FIFO: the opening layer, all of the 12.00 layer and half of the 15.00 layer.
        var actual = opening + 120.00m + 75.00m;
        Assert.Equal(0, await path.PendingMovementsAsync(default));
        Assert.Equal(actual, await Scalar<decimal>(db, "SELECT sum(amount) FROM journal_line WHERE account = '4000'"));
        // The shipment is the third movement after the opening: stock stream version 4.
        Assert.Equal(3L, await Scalar<long>(db, "SELECT count(*) FROM cost_consumption WHERE item_id = $1 AND location_id = $2 AND movement_version = 4", Item.Id, Location));
        Assert.Equal(75.00m, await Scalar<decimal>(db, "SELECT s.value + c.value_adjustment FROM stock s JOIN cost_state c USING (item_id, location_id) WHERE item_id = $1 AND location_id = $2", Item.Id, Location));
        var checks = await path.VerifyAsync(new RunLedger(new Dictionary<Guid, CommandRecord>()), default);
        foreach (var name in new[] { CostingPath.PendingCleared, CostingChecks.Inventory, CostingChecks.Consumption, CostingChecks.Replay, CostingChecks.CostEvents, CostingPath.Idempotent,
                     "Replaying the events rebuilds the projections and the ledger", "Every stored command appended its events, and they carry exactly the lines it posted" })
            Assert.True(checks.Checks.Single(c => c.Name == name).Passed, string.Join("\n", checks.Checks.Select(c => $"{c.Name}: {c.Detail}")));
    }

    [Fact]
    public async Task Fifo_inline_posts_the_actual_cost_with_the_shipment_and_nothing_is_ever_pending()
    {
        var (path, db) = await NewPath(CostingMode.Inline);
        await using var _ = path;
        var opening = Posting.Round(10 * Item.UnitCost);
        await Run(path, Receive(10, 12m));
        await Run(path, Receive(10, 15m));
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, Ship(25))).Status);
        Assert.Equal(0, await path.PendingMovementsAsync(default));
        Assert.Equal(opening + 195.00m, await Scalar<decimal>(db, "SELECT sum(amount) FROM journal_line WHERE account = '4000'"));
    }

    [Fact]
    public async Task Given_cost_pending_then_the_period_cannot_close_until_the_worker_catches_up_and_then_nothing_posts_into_it()
    {
        var (path, _) = await NewPath();
        await using var __ = path;
        await Run(path, Ship(5));
        var close = new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1));

        Assert.Equal("period.cost-pending", (await Run(path, close)).ErrorCode);
        await path.Worker!.PassAsync(default);
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, close)).Status);

        Assert.Equal("period.closed", (await Run(path, Ship(1))).ErrorCode);
        Assert.Equal("period.closed", (await Run(path, Receive(1, 10m))).ErrorCode);
        Assert.Equal("period.closed", (await Run(path, new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1)))).ErrorCode);
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, Ship(1, new DateOnly(2026, 11, 2)))).Status);
    }

    [Fact]
    public async Task Cost_pending_in_a_later_period_does_not_block_closing_an_earlier_one()
    {
        var (path, _) = await NewPath();
        await using var __ = path;
        await Run(path, Ship(1, new DateOnly(2026, 11, 2)));
        Assert.Equal(1, await path.PendingMovementsAsync(default));
        Assert.Equal(OutcomeStatus.Committed, (await Run(path, new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 10, 1)))).Status);
        Assert.Equal("period.cost-pending", (await Run(path, new ClosePeriod(Guid.NewGuid(), new DateOnly(2026, 11, 1)))).ErrorCode);
    }

    [Fact]
    public async Task Running_a_cost_batch_again_is_a_duplicate_and_the_same_movements_in_another_batch_are_refused_as_stale()
    {
        var (path, db) = await NewPath();
        await using var _ = path;
        await Run(path, Receive(10, 12m));
        await Run(path, Ship(4));
        await path.Worker!.PassAsync(default);
        var batch = Assert.Single(path.Worker.Committed);
        Assert.Equal(2, batch.Movements.Count);
        var before = await Scalar<string>(db, "SELECT string_agg(layer_no || ':' || remaining_quantity || ':' || remaining_value, ',' ORDER BY layer_no) FROM cost_layer WHERE item_id = $1 AND location_id = $2", Item.Id, Location);

        Assert.Equal(OutcomeStatus.Duplicate, (await Run(path, batch)).Status);
        var shorter = batch with { CommandId = Guid.NewGuid(), Movements = batch.Movements.Take(1).ToList() };
        Assert.Equal("cost.stale-batch", (await Run(path, shorter)).ErrorCode);
        Assert.Equal("cost.stale-batch", (await Run(path, batch with { CommandId = Guid.NewGuid() })).ErrorCode);

        Assert.Equal(before, await Scalar<string>(db, "SELECT string_agg(layer_no || ':' || remaining_quantity || ':' || remaining_value, ',' ORDER BY layer_no) FROM cost_layer WHERE item_id = $1 AND location_id = $2", Item.Id, Location));
    }
}

/// <summary>The costing workloads on each costing variant pass every check.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class CostingRunTests(PostgresFixture pg)
{
    private async Task<RunResult> Run(string workload, CostingMode mode, TimeSpan? duration = null, HotStreams hot = HotStreams.Optimistic)
    {
        var db = await pg.Server.CreateDatabaseAsync("costrun");
        var result = await WorkloadRunner.RunAsync(() => new CostingPath(mode, hot), db, Workloads.Get(workload, duration));
        Assert.True(result.Verification.AllPassed, Report.ToText(result));
        return result;
    }

    private static string Detail(RunResult r, string name) => r.Verification.Checks.Single(c => c.Name == name).Detail;

    [Theory]
    [InlineData(CostingMode.Deferred)]
    [InlineData(CostingMode.DeferredOnStockRow)]
    [InlineData(CostingMode.Inline)]
    public async Task Receipts_and_shipments_interleave_on_hot_items_and_every_costing_invariant_holds(CostingMode mode)
    {
        var r = await Run("costing", mode, TimeSpan.FromSeconds(8));
        Assert.True(r.Streams.Single(s => s.Name == "receipts").Committed > 30);
        Assert.True(r.Metrics.AttemptErrors.GetValueOrDefault("stock.insufficient") > 0, "expected the hot items to run out at times");
        // The consumption check saw every committed shipment.
        var consumption = Detail(r, CostingChecks.Consumption);
        Assert.Equal(r.Streams.Single(s => s.Name == "hot-shipments").Committed, long.Parse(consumption.Split(' ')[0], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task The_hot_items_workload_runs_unchanged_on_the_costing_split()
    {
        var r = await Run("hot", CostingMode.Deferred, TimeSpan.FromSeconds(8));
        Assert.True(r.Metrics.AttemptErrors.GetValueOrDefault("stock.insufficient") > 0);
    }

    // Unpaced writers on 3 rows rerun optimistic commands many times over; the burst runs on the
    // plan's lock-first fallback for hot streams, as a tenant with such bursts would.
    [Fact]
    public async Task After_a_burst_of_shipments_the_worker_catches_up_and_every_costing_invariant_holds()
    {
        var r = await Run("costing-burst", CostingMode.Deferred, hot: HotStreams.LockFirst);
        Assert.Equal(10_000, r.Streams.Single(s => s.Name == "shipments").Issued);
        Assert.Contains("ms later", Detail(r, "Info: costing statistics"), StringComparison.Ordinal);
        Assert.DoesNotContain("NOT caught up", Detail(r, "Info: costing statistics"), StringComparison.Ordinal);
    }
}

/// <summary>Each costing check fails on a costing split broken in the way it is meant to catch.</summary>
[Collection("postgres")]
[Trait("Category", "Load")]
public class CostingBrokenPathTests(PostgresFixture pg)
{
    private async Task<List<string>> Failing(Sabotage sabotage, TimeSpan? catchUp = null)
    {
        var db = await pg.Server.CreateDatabaseAsync("costbroken");
        var r = await WorkloadRunner.RunAsync(() => new CostingPath(CostingMode.Deferred, sabotage, catchUp), db, Workloads.Get("costing", TimeSpan.FromSeconds(8)));
        return r.Verification.Checks.Where(c => !c.Passed).Select(c => c.Name).ToList();
    }

    [Fact]
    public async Task A_worker_that_never_costs_an_item_leaves_cost_pending_and_is_caught()
    {
        var failing = await Failing(Sabotage.WorkerSkipsHotItem, TimeSpan.FromSeconds(2));
        Assert.Contains(CostingPath.PendingCleared, failing);
        Assert.Contains(CostingChecks.Consumption, failing);
    }

    [Fact]
    public async Task Consuming_the_newest_layer_first_is_caught()
    {
        var failing = await Failing(Sabotage.ConsumeNewestFirst);
        Assert.Contains(CostingChecks.Consumption, failing);
        Assert.Contains(CostingChecks.Replay, failing);
        Assert.DoesNotContain(CostingChecks.Inventory, failing);
    }

    // Internally consistent (inventory = layers, FIFO order, quantities, events), but the cents differ
    // from recosting every movement in one pass. The sabotage derives unit costs per batch, so its
    // cents depend on where batches split; the property test shows the real valuation does not, so
    // any difference from the one-pass recosting is a defect.
    [Fact]
    public async Task Costs_that_differ_from_recosting_in_one_pass_are_caught_only_by_the_replay()
    {
        Assert.Equal([CostingChecks.Replay], await Failing(Sabotage.BatchUnitCost));
    }

    [Fact]
    public async Task Costing_events_that_do_not_rebuild_the_layers_are_caught()
    {
        Assert.Equal([CostingChecks.CostEvents], await Failing(Sabotage.CostEventWithoutTakes));
    }

    [Fact]
    public async Task Receipts_posted_at_other_than_their_purchase_cost_are_caught()
    {
        Assert.Equal(["Goods received not invoiced = committed receipts at purchase cost"], await Failing(Sabotage.ReceiptCentOff));
    }

    // The ledger and the value on hand agree with each other, so the shared check passes; the layers do not.
    [Fact]
    public async Task An_adjustment_that_does_not_match_the_layers_is_caught()
    {
        Assert.Equal([CostingChecks.Inventory], await Failing(Sabotage.AdjustmentCentOff));
    }

    [Fact]
    public async Task Cost_adjustment_without_its_version_guard_changes_things_when_run_again_and_is_caught()
    {
        Assert.Equal([CostingPath.Idempotent], await Failing(Sabotage.NoCostVersionGuard));
    }

    // No negative stock does not rest on the handler: the database refuses the row.
    [Fact]
    public async Task A_shipment_without_its_stock_check_is_refused_by_the_database()
    {
        var failing = await Failing(Sabotage.ShipWithoutStockCheck);
        Assert.Contains("Only expected errors occurred", failing);
        Assert.DoesNotContain("Stock never negative (also a CHECK constraint)", failing);
        Assert.DoesNotContain(CostingChecks.Inventory, failing);
    }
}
