using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD103–DD105, DD108, DD110 and DD96 (memory) on the small manufacturing run on <c>memory</c> (docs/specs/demo-data.md 7,
/// 4b.8, 9.10): the checks V11–V19 of <c>verify</c>, and wherever the kernel lets a test see it, the invariant itself from
/// the kernel's own journal, log and audit trail (WIP equals open production, variances settled, costing by the workers only).
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingInvariantTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private void Passed(string id)
    {
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == id);
        Assert.True(check.Passed, $"{id}: {string.Join("; ", check.Findings)}");
    }

    private static IEnumerable<(PostedEntry Entry, JournalLine Line)> OrderLines(IEnumerable<PostedEntry> journal, string account, string order) =>
        TradingLedger.Lines(journal, account).Where(x => x.Line.CostObject is { } o && o.Kind == CostObjectKinds.ProductionOrder && o.Id == order);

    [Fact]
    public void Verify_after_generate_has_V1_to_V19_and_every_check_passes()
    {
        // 7, DD96: the small manufacturing run on memory asserts V5 and V11–V19.
        var ids = fixture.Verify.Checks.Select(c => c.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var id in new[] { "V1", "V2", "V3", "V4", "V5", "V6", "V7", "V9", "V10", "V11", "V12", "V13", "V14", "V15", "V16", "V17", "V18", "V19", "smoke", "key-figures" })
        {
            Assert.Contains(id, ids);
        }

        Assert.True(fixture.Verify.Passed, string.Join("; ", fixture.Verify.Checks.Where(c => !c.Passed).SelectMany(c => c.Findings.Select(f => $"{c.Id}: {f}"))));
        Assert.Equal(Demo.Canonical(fixture.Verify), Demo.Canonical(Run.Report.Verification));
    }

    [Fact]
    public void DD103_V16_WIP_on_1520_is_referenced_per_order_zero_for_every_closed_order_and_positive_at_Today()
    {
        // [SCENARIO] DD103.
        Passed("V16");
        var journal = Run.Kernel.Journal;
        var wip = TradingLedger.Lines(journal, Manufacturing.Wip).ToArray();
        Assert.NotEmpty(wip);
        Assert.All(wip, x => Assert.Equal(CostObjectKinds.ProductionOrder, x.Line.CostObject?.Kind));
        Assert.True(TradingLedger.Balance(journal, Manufacturing.Wip) > 0m, "1520 is 0 at Today, though the last Monday's orders are in progress (4b.10).");

        var book = ProductionBook.Of(Run.Kernel.Log);
        var closedOrders = book.Orders.Values.Where(o => o.ClosedOn is not null).ToArray();
        Assert.NotEmpty(closedOrders);
        Assert.All(closedOrders, o => Assert.Equal(0m, OrderLines(journal, Manufacturing.Wip, o.No).Sum(x => x.Line.Amount.Amount)));

        // Some open order carries WIP at Today: consumed, not yet output.
        Assert.Contains(book.Orders.Values.Where(o => o.ClosedOn is null), o => OrderLines(journal, Manufacturing.Wip, o.No).Sum(x => x.Line.Amount.Amount) > 0m);
    }

    [Fact]
    public void DD103_at_the_ends_of_September_and_October_some_order_consumed_by_then_and_output_after_and_1520_is_positive()
    {
        // [SCENARIO] DD103 (small), 4b.10 "WIP over a month end".
        var book = ProductionBook.Of(Run.Kernel.Log);
        foreach (var end in new[] { new DateOnly(2026, 9, 30), new DateOnly(2026, 10, 31) })
        {
            Assert.Contains(book.Orders.Values, o =>
                o.Live.Any(p => p.Kind == "consumption" && p.Date <= end)
                && !o.Live.Any(p => p.Kind == "output" && p.Date <= end));
            Assert.True(TradingLedger.Balance(Run.Kernel.Journal, Manufacturing.Wip, end) > 0m, $"1520 is not positive at {end}.");
        }
    }

    [Fact]
    public void DD104_V17_every_closed_order_is_settled_and_4050_per_order_equals_its_settled_variances()
    {
        // [SCENARIO] DD104.
        Passed("V17");
        var journal = Run.Kernel.Journal;
        var book = ProductionBook.Of(Run.Kernel.Log);
        var closedOrders = book.Orders.Values.Where(o => o.ClosedOn is not null).ToArray();
        Assert.NotEmpty(closedOrders);
        var signs = new HashSet<int>();
        foreach (var order in closedOrders)
        {
            Assert.NotEmpty(order.Settlements);
            Assert.All(order.Settlements, s => Assert.True(s.Date("period") <= Demo.MonthStart(order.ClosedOn!.Value)));
            var settled = order.Settlements.SelectMany(s => s.Arr("posted")).Sum(p => p.Dec("amount"));
            var onAccount = OrderLines(journal, Manufacturing.Variances, order.No).Sum(x => x.Line.Amount.Amount);
            Assert.Equal(Math.Abs(settled), Math.Abs(onAccount));
            if (settled != 0m)
            {
                signs.Add(Math.Sign(settled) * Math.Sign(onAccount));
            }
        }

        // One sign convention for every order.
        Assert.True(signs.Count <= 1, "4050 and the settled variances agree in sign for some orders and not for others.");

        // Usage, efficiency and material cost variances are each non-zero over the run (4b.10).
        var posted = closedOrders.SelectMany(o => o.Settlements).SelectMany(s => s.Arr("posted")).ToArray();
        decimal Sum(params string[] types) => posted.Where(p => types.Contains(p.Str("type"))).Sum(p => p.Dec("amount"));
        Assert.NotEqual(0m, Sum("material-usage"));
        Assert.NotEqual(0m, Sum("labour-efficiency", "machine-efficiency"));
        Assert.NotEqual(0m, Sum("material-cost"));

        // Every settlement is the worker's, as manufacturing.costing (decision 33).
        var settlers = Run.Kernel.Audit.Where(a => a.CommandName == "production.settle-variances").ToArray();
        Assert.NotEmpty(settlers);
        Assert.All(settlers, a => Assert.Equal(Manufacturing.CostingActor, a.Actor.Id));
    }

    [Fact]
    public void DD105_production_costing_only_by_manufacturing_costing_inventory_costing_only_by_inventory_costing_and_no_close_refused()
    {
        // [SCENARIO] DD105.
        Assert.DoesNotContain(Run.Plans.SelectMany(p => p.Plan.Commands), c => Trading.SystemCommands.Contains(Demo.ContractName(c)));
        var audit = Run.Kernel.Audit.Where(a => a.Company == Run.Report.Company).ToArray();
        var production = audit.Where(a => a.CommandName is "production.adjust-cost" or "production.settle-variances").ToArray();
        Assert.Contains(production, a => a.CommandName == "production.adjust-cost");
        Assert.Contains(production, a => a.CommandName == "production.settle-variances");
        Assert.All(production, a =>
        {
            Assert.Equal(new Actor(Manufacturing.CostingActor, ActorKind.System), a.Actor);
            Assert.DoesNotContain(a.PlanId, Run.PlanIds);
            Assert.DoesNotContain(a.Provenance.Sources, s => s.Kind == "demo");
        });
        var inventory = audit.Where(a => a.CommandName == "cost.adjust").ToArray();
        Assert.NotEmpty(inventory);
        Assert.All(inventory, a => Assert.Equal(new Actor(Trading.CostingActor, ActorKind.System), a.Actor));

        Passed("V14");
        Passed("V9");
        var closePlans = Run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")).ToArray();
        Assert.NotEmpty(closePlans);
        Assert.All(closePlans, s => Assert.True(s.Result.Committed, $"period.close plan {s.Plan.Key} was refused: {Demo.Canonical(s.Result.Steps.SelectMany(st => st.Errors))}"));
    }

    [Fact]
    public void DD108_V11_for_1500_and_1530_V12_V13_and_V15_with_reservations_hold()
    {
        // [SCENARIO] DD108.
        Passed("V11");
        Passed("V12");
        Passed("V13");
        Passed("V15");
        var journal = Run.Kernel.Journal;
        foreach (var account in new[] { "1500", Manufacturing.ProductsInventory })
        {
            var lines = TradingLedger.Lines(journal, account).ToArray();
            Assert.NotEmpty(lines);
            Assert.Equal(0m, lines.Where(x => x.Line.Stock is null).Sum(x => x.Line.Amount.Amount));
            Assert.True(TradingLedger.Balance(journal, account) > 0m, $"{account} is not positive at Today.");
        }

        // Made items are on 1530 only, bought items on 1500 only.
        var items = ManufacturingItems.Of(Run.Log);
        Assert.All(TradingLedger.Lines(journal, "1500"), x => Assert.DoesNotContain(x.Line.Stock!.Item, items.Made));
        Assert.All(TradingLedger.Lines(journal, Manufacturing.ProductsInventory), x => Assert.Contains(x.Line.Stock!.Item, items.Made));

        var replay = StockReplay.Of(Run.Kernel.Log);
        Assert.Empty(replay.Problems);
        Assert.Contains(replay.OnHand, kv => kv.Key.Location == Manufacturing.Plant && kv.Value > 0m);
    }

    [Fact]
    public void DD96_V5_on_memory_is_asserted_and_replay_rebuilds_identical_state()
    {
        // [SCENARIO] DD96 for the small manufacturing run, memory half (decision 35).
        Passed("V5");
        ReplayAssert.RebuildsIdenticalState(Run.Kernel);
        LedgerAssert.Balanced(Run.Kernel);
    }

    [Fact]
    public void DD110_the_smoke_list_with_D2_s_and_D3_s_additions_passes()
    {
        // [SCENARIO] DD110.
        Passed("smoke");
        Passed("key-figures");
        var kinds = Run.Events("stock.movement-posted").Select(Trading.Kind).ToHashSet(StringComparer.Ordinal);
        foreach (var kind in new[] { "receipt", "purchase-receipt", "shipment", "consumption", "output", "issue" })
        {
            Assert.Contains(kind, kinds);
        }

        var book = ProductionBook.Of(Run.Kernel.Log);
        // At Today the last weekly set's orders are released and in progress: consumed, their output still to come; no draft
        // order remains, as MRP starts every order on or after its asOf and M3 releases on the start date (erratum DME23).
        var cancelled = Run.Events("production.order-cancelled").Select(c => c.Str("orderNo")).ToHashSet(StringComparer.Ordinal);
        Assert.DoesNotContain(book.Orders.Values, o => o.ReleasedOn is null && !cancelled.Contains(o.No));
        Assert.Contains(book.Orders.Values, o =>
            o.ReleasedOn is not null && o.ReleasedOn <= Manufacturing.Today && o.ClosedOn is null
            && o.Live.Any(p => p.Kind == "consumption" && p.Date <= Manufacturing.Today)
            && !o.Live.Any(p => p.Kind == "output"));
        Assert.Contains(book.Orders.Values, o => o.ClosedOn is not null);
        Assert.Contains(Manufacturing.CostingAudit(Run), a => a.CommandName == "production.adjust-cost");
        Assert.NotEmpty(Run.Events("production.material-reserved"));
    }
}
