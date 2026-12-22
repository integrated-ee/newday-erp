using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ReversedOutput;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReplayedClose;

/// <summary>
/// #912, point 1: the workers get every event at least once, so an old one can come again at any time. When every event is
/// delivered again, also the close of an order that was reopened since, nothing new is posted. A released order's month is settled by
/// the period-end pass or its next close (docs/specs/manufacturing.md, *When variances post*, B1), never by its old close. The
/// PostgreSQL half needs Docker.
/// </summary>
public sealed class ReplayedCloseTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static readonly string[] VarianceAccounts =
        [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance];

    /// <summary>What happens to MO-1 (standard T, 10 output on 5 Nov) after its output. Each hour booked costs money and changes what its month owes.</summary>
    private static Command[] Of(string history, string order) => history switch
    {
        "reopened, closed next month" => [CloseOrder(order, Nov(20)), ReopenOrder(order, Nov(25)), Hour(order, Nov(26)), CloseOrder(order, Dec(3))],
        "reopened next month, closed" => [CloseOrder(order, Nov(30)), ReopenOrder(order, Dec(3)), Hour(order, Dec(4)), CloseOrder(order, Dec(6))],
        "reopened, still open" => [CloseOrder(order, Nov(20)), ReopenOrder(order, Nov(25)), Hour(order, Nov(26))],
        "reopened, nothing booked" => [CloseOrder(order, Nov(20)), ReopenOrder(order, Nov(25))],
        "reopened next month, still open" => [CloseOrder(order, Nov(30)), ReopenOrder(order, Dec(3)), Hour(order, Dec(4))],
        "reopened twice, still open" =>
        [
            CloseOrder(order, Nov(10)), ReopenOrder(order, Nov(11)), Hour(order, Nov(12)), CloseOrder(order, Nov(14)), ReopenOrder(order, Nov(16)), Hour(order, Nov(17)),
        ],
        "reopened twice, closed next month" =>
        [
            CloseOrder(order, Nov(10)), ReopenOrder(order, Nov(11)), Hour(order, Nov(12)), CloseOrder(order, Nov(14)), ReopenOrder(order, Nov(16)), Hour(order, Nov(17)), CloseOrder(order, Dec(3)),
        ],
        "reopened in two months, still open" =>
        [
            CloseOrder(order, Nov(20)), ReopenOrder(order, Nov(25)), Hour(order, Nov(26)), CloseOrder(order, Dec(3)), ReopenOrder(order, Dec(5)), Hour(order, Dec(7)),
        ],
        _ => throw new ArgumentOutOfRangeException(nameof(history), history, null),
    };

    private static Command Hour(string order, DateOnly date) => Time(order, date, Op(20, 1m));

    public static TheoryData<string, bool> Histories => new(
        from history in new[]
        {
            "reopened, closed next month", "reopened next month, closed", "reopened, still open", "reopened, nothing booked", "reopened next month, still open",
            "reopened twice, still open", "reopened twice, closed next month", "reopened in two months, still open",
        }
        from behind in new[] { false, true }
        select (history, behind));

    [Theory]
    [MemberData(nameof(Histories))]
    public void Every_event_delivered_again_posts_nothing_new(string history, bool behind)
    {
        // [SCENARIO] #912 in memory: the workers keep up, or production costing gets the whole history at once. Then every event
        // again, to the same workers and to new ones (a restart).
        var h = NewHarness();
        var order = GMo1(h).Order;
        if (behind)
        {
            h.StopProduction();
        }

        foreach (var command in Of(history, order))
        {
            h.Run(command);
        }

        h.StartProduction();
        foreach (var fresh in new[] { false, true })
        {
            var (log, journal, values) = (h.Kernel.Log.Count, h.Kernel.Journal.Count, h.Values());
            h.Redeliver(fresh);
            AssertNothingNew([.. h.Kernel.Log.Skip(log)], h.Kernel.Journal.Count - journal);
            Assert.Equal(values, h.Values());
        }
    }

    [Theory]
    [InlineData("reopened, still open")]
    [InlineData("reopened, nothing booked")]
    [InlineData("reopened next month, still open")]
    [InlineData("reopened twice, still open")]
    [InlineData("reopened in two months, still open")]
    public void A_worker_that_was_behind_does_not_settle_an_order_that_is_open_again(string history)
    {
        // [SCENARIO] #912, the same event late instead of twice: production costing gets the close when the order is open again. It
        // settles nothing. The period-end pass does, and then every value is that of a worker that kept up.
        var (keptUp, late) = (StandardOrder(history, behind: false), StandardOrder(history, behind: true));
        Assert.Equal([], late.Kernel.Log.Select(e => e.Event).OfType<ProductionVariancesSettled>().Select(s => (s.Period, s.DocumentNo)));

        keptUp.SettleEndedPeriods(Jan(1));
        late.SettleEndedPeriods(Jan(1));
        Assert.Contains(late.Kernel.Log, e => e.Event is ProductionVariancesSettled);
        AssertSame(keptUp, late);
    }

    [Theory]
    [InlineData("reopened, closed next month")]
    [InlineData("reopened next month, closed")]
    [InlineData("reopened twice, closed next month")]
    public void A_worker_that_was_behind_settles_every_month_of_an_order_that_is_closed_in_the_end(string history)
    {
        // [SCENARIO] #912: production costing gets every close when the order is closed again. It settles every month at once, as a
        // worker that kept up, and leaves nothing in WIP and nothing for the period-end pass.
        var (keptUp, late) = (StandardOrder(history, behind: false), StandardOrder(history, behind: true));
        foreach (var h in new[] { keptUp, late })
        {
            var cost = CostOf(h.Kernel, "MO-1")!;
            var settlements = h.Kernel.State<ProductionVarianceState>(ProductionStreamsM2.Variance(Company, "MO-1"));
            var months = ProductionVariances.Months(cost, DateOnly.MaxValue).ToArray();
            Assert.Equal([Nov1, Dec1], months);
            Assert.DoesNotContain(months, m => ProductionVariances.Unsettled(cost, settlements, m));
            Assert.Equal(0m, Balance(h.Kernel, Wip));
        }

        AssertSame(keptUp, late);
        Assert.Empty(late.SettleEndedPeriods(Jan(1)));
    }

    [Theory]
    [MemberData(nameof(Histories))]
    public async Task On_PostgreSQL_every_event_delivered_again_posts_nothing_new(string history, bool behind)
    {
        // [SCENARIO] #912 on PostgreSQL: the same, the events again to new workers.
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        async Task<ExecutionResult> RunAsync(Command command)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            return result;
        }

        foreach (var command in (Command[])[.. Givens(), .. GStockM2()])
        {
            await RunAsync(command);
        }

        var order = No(await RunAsync(CreateOrder(T, 10m, Nov(2))), MoSeries);
        await RunAsync(Release(order, Nov(2)));
        await RunAsync(Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        await RunAsync(Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        await RunAsync(Output(order, Nov(5), 10m, lot: "T-1"));
        var workers = new Workers(kernel);
        await workers.DeliverAsync();
        foreach (var command in Of(history, order))
        {
            await RunAsync(command);
            if (!behind)
            {
                await workers.DeliverAsync();
            }
        }

        await workers.DeliverAsync();
        var (log, journal) = ((await kernel.ReadLogAsync(Ct)).Count, (await kernel.ReadJournalAsync(Ct)).Count);

        await new Workers(kernel).DeliverAsync();

        AssertNothingNew([.. (await kernel.ReadLogAsync(Ct)).Skip(log)], (await kernel.ReadJournalAsync(Ct)).Count - journal);
    }

    [Theory]
    [InlineData("reopened, closed next month")]
    [InlineData("reopened next month, closed")]
    [InlineData("reopened, still open")]
    [InlineData("reopened next month, still open")]
    public void An_order_at_actual_cost_has_the_same_values_when_its_close_is_read_late_or_again(string history)
    {
        // [SCENARIO] #912 for an order at actual cost, which has no variances to settle. Example B of #910: the first of two outputs is
        // reversed from the second, so the close posts a cost difference and the reopening takes it back. Both are rows of its cost.
        ManufacturingHarness Company(bool behind)
        {
            var h = ReversedOutputKit.Harness(Routing(K, V1Code, Nov(1), 1m, new RoutingOperation(20, Assy, "Assembly", RunHours: 0.5m)), CertifyRouting(K, V1Code));
            var order = ReversedOutputKit.ExampleB(h).Order;
            if (behind)
            {
                h.StopProduction();
            }

            foreach (var command in Of(history, order))
            {
                h.Run(command);
            }

            h.StartProduction();
            return h;
        }

        var (keptUp, late) = (Company(behind: false), Company(behind: true));
        Assert.Contains(PrimaryLines(keptUp.Kernel), l => l.Account == CostDifference);
        Assert.Equal(keptUp.Values(), late.Values());
        foreach (var h in new[] { keptUp, late })
        {
            var (log, journal) = (h.Kernel.Log.Count, h.Kernel.Journal.Count);
            h.Redeliver();
            h.Redeliver(freshWorkers: true);
            Assert.Empty(h.SettleEndedPeriods(Jan(1)));
            AssertNothingNew([.. h.Kernel.Log.Skip(log)], h.Kernel.Journal.Count - journal);
        }
    }

    /// <summary>Both costing workers, with their place in the log.</summary>
    private sealed class Workers(PostgresKernel kernel)
    {
        private readonly CostingWorker _costing = new(kernel, kernel, Ctx.Tenant);
        private readonly ProductionCostingWorker _production = new(kernel, kernel, Ctx.Tenant);
        private int _delivered;

        public async Task DeliverAsync()
        {
            for (var log = await kernel.ReadLogAsync(Ct); _delivered < log.Count; log = await kernel.ReadLogAsync(Ct))
            {
                for (; _delivered < log.Count; _delivered++)
                {
                    await _costing.HandleAsync(log[_delivered], Ct);
                    await _production.HandleAsync(log[_delivered], Ct);
                }
            }
        }
    }

    /// <summary>MO-1 (standard T) with its history. Production costing keeps up, or it is behind and gets everything after the output at once.</summary>
    private static ManufacturingHarness StandardOrder(string history, bool behind)
    {
        var h = NewHarness();
        var order = GMo1(h).Order;
        if (behind)
        {
            h.StopProduction();
        }

        foreach (var command in Of(history, order))
        {
            h.Run(command);
        }

        h.StartProduction();
        return h;
    }

    /// <summary>The same values, and the same variances in the same months: a settlement is dated the last day of its month.</summary>
    private static void AssertSame(ManufacturingHarness keptUp, ManufacturingHarness late)
    {
        Assert.NotEmpty(Variances(keptUp));
        Assert.Equal(Variances(keptUp), Variances(late));
        Assert.Equal(keptUp.Values(), late.Values());
    }

    private static (DateOnly Date, string Account, decimal Amount)[] Variances(ManufacturingHarness h) =>
    [
        .. h.Kernel.Journal
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null && VarianceAccounts.Contains(l.Account)).Select(l => (Date: e.Entry.PostingDate, l.Account, l.Amount.Amount)))
            .GroupBy(l => (l.Date, l.Account)).Select(g => (g.Key.Date, g.Key.Account, Amount: g.Sum(l => l.Amount))).Where(b => b.Amount != 0m)
            .OrderBy(b => b.Date).ThenBy(b => b.Account, StringComparer.Ordinal),
    ];

    private static void AssertNothingNew(RecordedEvent[] events, int entries) =>
        Assert.True(
            events.Length == 0 && entries == 0,
            $"Delivered again: {entries} new entries and {events.Length} new events: " + string.Join("; ", events.Select(e => $"{ContractNameAttribute.Of(e.Event.GetType())} {Json(e.Event)}")));
}
