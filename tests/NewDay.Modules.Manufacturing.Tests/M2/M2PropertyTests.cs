using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M2 invariants over generated histories (CLAUDE.md "Invariants", spec section 15): every entry balances; WIP is
/// the value of open production orders (MF110, MF176, MF247); the attribution adds up to the order's cost to the cent;
/// inventory on 1530 equals the layers' value per stock reference (MF84); standard streams stay at round(Q × standard)
/// and the variance types add up (MF47, MF90); replay rebuilds identical state; running the cost workers again changes
/// nothing (MF166); the business values do not depend on when the workers run (MF76, MF94, MF114); fixed overhead is
/// absorbed at min(rate × H, F × H / max(H, N)) (MF247's sibling, section 15); reservations never exceed stock (I-M8).
/// </summary>
public sealed class M2PropertyTests
{
    private static readonly string[] Units = ["SN-1", "SN-2", "SN-3", "SN-4"];

    private const int Iterations = 12;

    // --- the generated history of an order of M (actual, serial) or MS (standard, serial) ----------------------------------

    private enum Step
    {
        Steel,
        Controller,
        Fit,
        Output,
        Ship,
        ToggleWorkers,
        Progress,
    }

    private sealed class Script(ManufacturingHarness h, string item, bool honourStops)
    {
        private int _day;
        private int _controllers;
        private ProductionSharing _sharing;
        private int _outputs;
        private int _shipped;
        private string _salesOrder = "";

        public ManufacturingHarness H { get; } = h;

        public string Order { get; private set; } = "";

        public decimal Steel { get; private set; }

        public decimal Hours { get; private set; }

        public int Outputs => _outputs;

        public int Controllers => _controllers;

        private DateOnly Next() => Nov(3).AddDays(_day++);

        public void Begin(ProductionSharing sharing)
        {
            _sharing = sharing;
            Order = OrderNo(H.Run(CreateOrder(item, 4m, Nov(2), sharing)));
            H.Run(Release(Order, Nov(2)));
            _salesOrder = No(H.Run(new CreateSalesOrder(Id(), C1, Nov(2), Plant, [new SalesOrderLineInput(item, 4m, 1500.00m)])), "SO");
            H.Run(new ReleaseSalesOrder(Id(), _salesOrder));
        }

        public void Apply(Step step)
        {
            switch (step)
            {
                case Step.Steel:
                    H.Run(Consume(Order, Next(), Comp(1, 1m)));
                    Steel += 1m;
                    break;
                case Step.Controller when _controllers < Units.Length:
                    H.Run(Consume(Order, Next(), Comp(2, 1m, serial: $"C-{_controllers + 1}", forUnit: Unit(item, Units[_controllers]))));
                    _controllers++;
                    break;
                case Step.Fit:
                    H.Run(Time(Order, Next(), Op(10, 3m)));
                    Hours += 3m;
                    break;
                case Step.Output when _outputs < _controllers:
                    H.Run(OutputSerial(Order, Next(), Units[_outputs]));
                    _outputs++;
                    break;
                case Step.Ship when _shipped < _outputs:
                    H.Run(new PostSalesShipment(Id(), _salesOrder, Next(), [new SalesShipmentLineInput(1, 1m, Serials: [Units[_shipped]])]));
                    _shipped++;
                    break;
                case Step.ToggleWorkers when honourStops:
                    if (H.CostingStopped)
                    {
                        H.Start();
                    }
                    else
                    {
                        H.Stop();
                    }

                    break;
                // Progress is only allowed on equivalent-units orders (production.progress-not-used, erratum E8).
                case Step.Progress when _outputs < 4 && _sharing == ProductionSharing.EquivalentUnits:
                    H.Run(Progress(Order, Next(), 0.5m));
                    break;
            }
        }

        public void Close()
        {
            H.Start();
            H.Run(CloseOrder(Order, Next()));
        }
    }

    private static Gen<Step[]> Steps => Gen.Int[0, 6].Select(i => (Step)i).Array[4, 18];

    private static Script RunScript(Step[] steps, string item = M, bool honourStops = true, ProductionSharing sharing = ProductionSharing.Planned, bool close = true, Action<Script>? afterEach = null)
    {
        var script = new Script(NewHarness(MTolerances()), item, honourStops);
        script.Begin(sharing);
        foreach (var step in steps)
        {
            script.Apply(step);
            afterEach?.Invoke(script);
        }

        if (close)
        {
            script.Close();
        }

        return script;
    }

    // --- checks -----------------------------------------------------------------------------------------------------------

    private static void EveryEntryBalances(InMemoryKernel kernel)
    {
        foreach (var entry in kernel.Journal)
        {
            Assert.True(entry.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount) == 0m, $"{entry.Entry.DocumentNo} does not balance.");
        }
    }

    /// <summary>MF247/MF110: charged = attributed + abnormal + WIP on the ledger, per order, once the workers are caught up.</summary>
    private static void WipIsTheValueOfTheOpenOrder(ManufacturingHarness h, string order)
    {
        var cost = CostOf(h.Kernel, order)!;
        var attributed = cost.Outputs.Sum(o => o.Attributed.Total);
        Assert.Equal(cost.Charged, attributed + cost.AbnormalLoss + WipOf(h.Kernel, order));
        Assert.Equal(cost.Outputs.Sum(o => o.Recognised), attributed);
    }

    /// <summary>MF84: every layer's R left = R − round(R × taken / in); 1530 per stock reference = Σ (base left + R left).</summary>
    private static void InventoryEqualsTheLayers(InMemoryKernel kernel, string item, string location)
    {
        var layers = kernel.Streams().Where(s => s.Key.Category == InventoryM2Streams.CostLayerCategory).Select(s => s.Value.State).OfType<CostLayerState>()
            .Where(l => l.ItemNo == item && l.LocationCode == location).ToArray();
        foreach (var layer in layers)
        {
            var taken = layer.QuantityIn - layer.QuantityLeft;
            Assert.Equal(layer.Revaluation - Round2(layer.Revaluation * taken / layer.QuantityIn), layer.RevaluationLeft);
        }

        Assert.Equal(layers.Sum(l => l.BaseLeft + l.RevaluationLeft), StockBalance(kernel, FinishedGoods, item, location));
    }

    private static void RerunningTheWorkersChangesNothing(ManufacturingHarness h)
    {
        var journal = h.Kernel.Journal.Count;
        var values = h.Values();
        h.Redeliver();
        h.Redeliver(freshWorkers: true);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(values, h.Values());
    }

    [Fact]
    public void Property_actual_cost_histories_keep_every_invariant()
    {
        Steps.Sample(
            steps =>
            {
                var script = RunScript(steps, afterEach: s =>
                {
                    EveryEntryBalances(s.H.Kernel);
                    if (!s.H.CostingStopped)
                    {
                        WipIsTheValueOfTheOpenOrder(s.H, s.Order);
                        InventoryEqualsTheLayers(s.H.Kernel, M, Plant);
                    }
                });
                var h = script.H;

                EveryEntryBalances(h.Kernel);
                WipIsTheValueOfTheOpenOrder(h, script.Order);
                InventoryEqualsTheLayers(h.Kernel, M, Plant);
                Assert.Equal(0m, WipOf(h.Kernel, script.Order));
                var cost = CostOf(h.Kernel, script.Order)!;
                // The attribution adds up to the order's cost to the cent; with no good output all of it is abnormal loss
                // (erratum MF105).
                Assert.Equal(cost.Charged, cost.Outputs.Sum(o => o.Attributed.Total) + cost.AbnormalLoss);
                if (script.Outputs == 0)
                {
                    Assert.Equal(cost.Charged, cost.AbnormalLoss);
                    Assert.Equal(cost.Charged, Balance(h.Kernel, AbnormalLoss));
                }
                // MF247: within the allowance there is no abnormal loss (STEEL 2 per unit at 0%, CTRL 1 at 50%, FIT 14 h at 10%).
                if (script.Outputs > 0 && script.Steel <= 2m * script.Outputs && script.Controllers <= 1.5m * script.Outputs && script.Hours <= 14m * 1.1m * script.Outputs)
                {
                    Assert.Equal(0m, cost.AbnormalLoss);
                }

                RerunningTheWorkersChangesNothing(h);
                ReplayAssert.RebuildsIdenticalState(h.Kernel);
            },
            iter: Iterations);
    }

    [Fact]
    public void Property_the_values_do_not_depend_on_when_the_workers_run()
    {
        // MF76, MF94, MF114: the same history with the workers stopped and started at random points, and always running.
        Steps.Sample(
            steps =>
            {
                var running = RunScript(steps, honourStops: false);
                var stopping = RunScript(steps, honourStops: true);

                Assert.Equal(running.H.Values(), stopping.H.Values());
                Assert.Equal(
                    CostOf(running.H.Kernel, running.Order)!.Outputs.Select(o => (o.Serial, o.Attributed)).ToArray(),
                    CostOf(stopping.H.Kernel, stopping.Order)!.Outputs.Select(o => (o.Serial, o.Attributed)).ToArray());
            },
            iter: Iterations);
    }

    [Fact]
    public void Property_equivalent_units_end_where_planned_sharing_ends()
    {
        // MF95's last sentence: once the order is complete D = S_n, so the sharing method does not change the end state.
        Steps.Sample(
            steps =>
            {
                var planned = RunScript(steps, honourStops: false);
                var equivalent = RunScript(steps, honourStops: false, sharing: ProductionSharing.EquivalentUnits);

                Assert.Equal(
                    CostOf(planned.H.Kernel, planned.Order)!.Outputs.Select(o => o.Attributed.Total).ToArray(),
                    CostOf(equivalent.H.Kernel, equivalent.Order)!.Outputs.Select(o => o.Attributed.Total).ToArray());
            },
            iter: Iterations);
    }

    [Fact]
    public void Property_standard_histories_stay_at_standard_and_the_variances_add_up()
    {
        // MF47 and MF90 on MS (standard 820.00).
        Steps.Sample(
            steps =>
            {
                var script = RunScript(steps, item: Ms, close: false, afterEach: s =>
                {
                    var stock = Stock(s.H.Kernel, Ms, Plant);
                    if (stock is not null)
                    {
                        Assert.Equal(Round2(stock.Quantity * 820.00m), stock.Value);
                        Assert.Equal(stock.Value, StockBalance(s.H.Kernel, FinishedGoods, Ms, Plant));
                    }
                });
                var h = script.H;
                h.Start();
                foreach (var line in CostOf(h.Kernel, script.Order)!.Outputs)
                {
                    Assert.Equal(line.Attributed.Total - line.StandardCredit!.Total, line.Variances.Sum(v => v.Amount));
                }

                // The worker may already have settled; settlement is idempotent, so a refusal with production.cost-up-to-date is
                // as good as a commit (erratum E8).
                var settled = h.Execute(SettleVariances(script.Order, Nov1));
                Assert.True(settled.Committed || settled.Errors.Any(e => e.Code == "production.cost-up-to-date"), $"settle-variances: {KernelJson.Canonical(settled.Errors)}");
                h.Execute(SettleVariances(script.Order, Dec1));
                // After the settlement WIP is the unfinished share.
                var cost = CostOf(h.Kernel, script.Order)!;
                Assert.Equal(cost.Charged - cost.Outputs.Sum(o => o.Attributed.Total) - cost.AbnormalLoss, WipOf(h.Kernel, script.Order));
                // The costing worker's adjustments on the standard stream are 0.00 (MF47).
                Assert.DoesNotContain(CaEntries(h.Kernel).SelectMany(e => e.Entry.Lines), l => l.Stock == new StockRef(Ms, Plant) && l.Amount.Amount != 0m && l.Account == FinishedGoods && l.CostObject is null);
                EveryEntryBalances(h.Kernel);
                ReplayAssert.RebuildsIdenticalState(h.Kernel);
            },
            iter: Iterations);
    }

    [Fact]
    public async Task Property_the_wip_read_and_the_reconciliation_agree_with_the_ledger()
    {
        // MF110, MF176 over the generated actual-cost histories, left open.
        var histories = new List<Script>();
        Steps.Sample(steps => histories.Add(RunScript(steps, honourStops: false, close: false)), iter: 4);

        foreach (var script in histories)
        {
            var rows = await All<WipReconciliationRow>(script.H.Kernel, ProductionReadNames.WipReconciliation);
            var row = Assert.Single(rows, r => r.OrderNo == script.Order);
            Assert.Equal((WipOf(script.H.Kernel, script.Order), 0m), (row.LedgerWip, row.Difference));
            var wip = Assert.Single(await All<ProductionWipRow>(script.H.Kernel, ProductionReadNames.Wip), r => r.OrderNo == script.Order);
            Assert.Equal(Balance(script.H.Kernel, Wip), wip.Wip);
        }
    }

    [Fact]
    public void Property_fixed_overhead_is_absorbed_at_most_at_actual_and_at_rate()
    {
        // Section 15 "Fixed overhead at normal capacity, capped at actual", with the excess spread by hours (MF243, MF249).
        Gen.Select(Gen.Int[1, 8].Array[1, 3], Gen.Int[0, 4000]).Sample(
            sample =>
            {
                var (hoursPerOrder, actual) = sample;
                var h = NewHarness(
                    new SetOverheadRule(Id(), OhCnc, Oct(1), OverheadBasis.WorkCenterHour, 20.00m, OverheadAbsorption, WorkCenterCode: Cnc).AsFixed(100m, [Depreciation]),
                    Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, Cnc, "Machining", RunHours: 6m)),
                    CertifyRouting(K, V1Code));
                var orders = new List<(string Order, decimal Hours)>();
                foreach (var units in hoursPerOrder)
                {
                    var order = OrderNo(h.Run(CreateOrder(K, units * 4m, Dec(2))));
                    h.Run(Release(order, Dec(2)));
                    var hours = units * 20m;
                    h.Run(Time(order, Dec(3), Op(10, hours)));
                    orders.Add((order, hours));
                }

                var total = orders.Sum(o => o.Hours);
                var f = (decimal)actual;
                var expected = Math.Min(Round2(20.00m * total), Round2(f * total / Math.Max(total, 100m)));

                var result = h.Run(new SettleFixedOverhead(Id(), OhCnc, Dec1, f));

                var settled = Assert.Single(Emitted<FixedOverheadSettled>(result));
                Assert.Equal(expected, settled.Absorbed);
                Assert.True(settled.Absorbed <= f, $"Absorbed {settled.Absorbed} must not exceed F_actual {f}.");
                Assert.Equal(Round2(20.00m * total) - settled.Absorbed, settled.Excess);
                Assert.Equal(settled.Excess, settled.Reductions.Sum(r => r.Amount));
                Assert.Equal(-settled.Excess, NetOf(result, Wip).Sum(l => l.Amount));
                if (settled.Excess > 0m)
                {
                    Assert.Equal(orders.Select(o => o.Order).ToArray(), settled.Reductions.Select(r => r.OrderNo).ToArray());
                }
                EveryEntryBalances(h.Kernel);
            },
            iter: Iterations);
    }

    [Fact]
    public void Property_reservations_never_exceed_stock_and_add_up_per_stream()
    {
        // I-M8: Σ reservation rows = the stream's reserved total ≤ on hand, after releases, consumptions, issues and counts.
        Gen.Int[0, 3].Array[3, 10].Sample(
            ops =>
            {
                var h = CoilHarness();
                var orders = new List<string>();
                var day = 2;
                foreach (var op in ops)
                {
                    var date = Dec(day++);
                    switch (op)
                    {
                        case 0:
                            var order = OrderNo(h.Run(CreateOrder(BlankB, 5m, date)));
                            h.Run(Release(order, date));
                            orders.Add(order);
                            break;
                        case 1 when orders.Count > 0:
                            h.Execute(Consume(orders[^1], date, Comp(1, 3m, lot: "K-2")));
                            break;
                        case 2:
                            h.Execute(StockOut(date, Plant, ILine(Coil1000, 1m, lot: "K-4")));
                            break;
                        case 3:
                            var k2 = h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Coil1000, "K-2"))?.Quantity ?? 0m;
                            if (k2 > 0m)
                            {
                                h.Run(new PostStockCount(Id(), date, Plant, date, [Members.Jaan], "count", [new StockCountLine(Coil1000, Math.Max(0m, k2 - 4m), Lot: "K-2")]));
                            }

                            break;
                    }

                    var stock = Stock(h.Kernel, Coil1000, Plant)!;
                    var rows = h.Kernel.Streams().Where(s => s.Key.Category == InventoryM2Streams.ReservationCategory).Select(s => s.Value.State).OfType<ReservationState>()
                        .Where(r => r.ItemNo == Coil1000 && r.LocationCode == Plant).ToArray();
                    Assert.Equal(rows.Sum(r => r.Quantity), stock.Reserved);
                    Assert.True(stock.Reserved <= stock.Quantity, $"Reserved {stock.Reserved} exceeds on hand {stock.Quantity}.");
                    Assert.All(rows, r => Assert.Equal(r.Quantity, r.Lots.Sum(l => l.Quantity)));
                }

                ReplayAssert.RebuildsIdenticalState(h.Kernel);
            },
            iter: Iterations);
    }
}
