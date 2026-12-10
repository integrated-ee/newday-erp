using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>docs/specs/costing.md §7 Read models and explain (COST60–COST64).</summary>
public sealed class CostReadModelTests
{
    /// <summary>COST10's postings with the worker stopped before ST-3: G10 costed, ST-3 pending.</summary>
    private static CostingHarness Cost10Before()
    {
        var costing = NewCosting(G10());
        costing.Stop();
        costing.Run(IssueF(Nov(4), 15m));
        return costing;
    }

    private static Dictionary<string, string> FilterShop() => Filter(("itemNo", F), ("locationCode", Shop));

    [Fact]
    public async Task COST60_the_position_shows_the_provisional_value_while_pending_and_the_actual_value_after()
    {
        // [SCENARIO] COST60
        var costing = Cost10Before();

        var before = Assert.Single(await All<StockPositionRow>(costing.Kernel, InventoryReadNames.Position, FilterShop()));
        Assert.Equal((5m, 12.50m, 2.500000m, true), (before.Quantity, before.Value, before.UnitCost, before.CostPending));

        costing.Start();

        var after = Assert.Single(await All<StockPositionRow>(costing.Kernel, InventoryReadNames.Position, FilterShop()));
        Assert.Equal((5m, 15.00m, 3.000000m, false), (after.Quantity, after.Value, after.UnitCost, after.CostPending));
    }

    [Fact]
    public async Task COST61_the_ledger_row_shows_cost_null_and_pending_then_the_signed_actual_cost_and_costed()
    {
        // [SCENARIO] COST61
        var costing = Cost10Before();

        var before = Assert.Single(await All<StockLedgerRow>(costing.Kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-3"))));
        Assert.Equal((-37.50m, (decimal?)null, CostStatus.Pending), (before.Value, before.Cost, before.CostStatus));

        costing.Start();

        var after = Assert.Single(await All<StockLedgerRow>(costing.Kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-3"))));
        Assert.Equal((-37.50m, (decimal?)-35.00m, CostStatus.Costed), (after.Value, after.Cost, after.CostStatus));
        var receipt = Assert.Single(await All<StockLedgerRow>(costing.Kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-2"))));
        Assert.Equal(((decimal?)30.00m, CostStatus.Costed), (receipt.Cost, receipt.CostStatus));
    }

    [Fact]
    public async Task COST62_the_layers_list_the_open_FIFO_layers_and_the_average_pool()
    {
        // [SCENARIO] COST62
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);

        var layer = Assert.Single(await All<CostLayerRow>(costing.Kernel, InventoryReadNames.CostLayers, FilterShop()));
        Assert.Equal(("ST-2", (DateOnly?)Nov(3), 10m, 30.00m, 5m, 15.00m, (decimal?)3.000000m), (layer.DocumentNo, layer.Date, layer.QuantityIn, layer.ValueIn, layer.QuantityLeft, layer.ValueLeft, layer.UnitCost));

        costing.Run(Receipt(Nov(2), Shop, RLine(W, 10m, 12.50m)));
        costing.Run(Receipt(Nov(2), Shop, RLine(W, 5m, 13.10m)));
        costing.Run(Issue(Nov(5), Shop, ILine(W, 4m)));
        var pool = Assert.Single(await All<CostLayerRow>(costing.Kernel, InventoryReadNames.CostLayers, Filter(("itemNo", W), ("locationCode", Shop))));
        Assert.Equal((11m, 139.70m, (decimal?)12.700000m), (pool.QuantityLeft, pool.ValueLeft, pool.UnitCost));
    }

    [Fact]
    public async Task COST62_the_layers_are_oldest_first()
    {
        var costing = NewCosting([.. G10(), Receipt(Nov(5), Shop, RLine(F, 1m, 7.00m))]);

        var layers = await All<CostLayerRow>(costing.Kernel, InventoryReadNames.CostLayers, FilterShop(), limit: 2);

        Assert.Equal(new[] { "ST-1", "ST-2", "ST-3" }, layers.Select(l => l.DocumentNo));
        Assert.Equal(new[] { 2.000000m, 3.000000m, 7.000000m }, layers.Select(l => l.UnitCost ?? 0m));
    }

    [Fact]
    public async Task COST63_explain_of_the_CA_line_shows_the_batch_the_movement_its_takes_and_the_worker()
    {
        // [SCENARIO] COST63
        var costing = NewCosting([.. G10(), IssueF(Nov(4), 15m)]);
        var ca1 = Assert.Single(Entries(costing.Kernel, "CA-1"));
        var index = ca1.Entry.Lines.ToList().FindIndex(l => l.Account == InventoryAccount);

        var explanation = await costing.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(ca1.Sequence, index)), Ct);

        var entry = Assert.Single(explanation!.Entries);
        Assert.Equal(("cost.adjust", WorkerActor), (entry.Command.CommandName, entry.Command.Actor));
        Assert.Equal(WorkerBatch(F, Shop, 3, 3).CommandId, entry.Command.CommandId);
        var line = Assert.Single(entry.Lines);
        var batch = Assert.Single(line.Facts, f => f.Code == CostLineFacts.Batch).Value;
        Assert.Contains(F, batch, StringComparison.Ordinal);
        Assert.Contains(Shop, batch, StringComparison.Ordinal);
        Assert.Contains("3", batch, StringComparison.Ordinal);
        var movement = Assert.Single(line.Facts, f => f.Code == CostLineFacts.Movement).Value;
        foreach (var token in new[] { "ST-3", "37.50", "35.00", "20.00", "15.00" })
        {
            Assert.Contains(token, movement, StringComparison.Ordinal);
        }

        Assert.All(line.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label)));
    }

    [Fact]
    public async Task COST63_explain_of_a_persons_CA_line_names_the_person()
    {
        var costing = Cost10Before();
        costing.Run(Adjust(F, Shop));
        var ca1 = Assert.Single(Entries(costing.Kernel, "CA-1"));
        var index = ca1.Entry.Lines.ToList().FindIndex(l => l.Account == InventoryAccount);

        var explanation = await costing.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new JournalLineTarget(ca1.Sequence, index)), Ct);

        Assert.Equal(TestContexts.Default.Actor, Assert.Single(explanation!.Entries).Command.Actor);
    }

    [Fact]
    public async Task COST64_the_inventory_balance_by_stock_reference_includes_the_CA_lines()
    {
        // [SCENARIO] COST64
        var costing = NewCosting([.. G40Main(), TransferF(Nov(4))]);

        var balances = await costing.Kernel.Explainer().StockBalancesAsync(TestContexts.Default, InventoryAccount, Ct);

        Assert.Equal(
            new[] { (new StockRef(F, Main), 15.00m), (new StockRef(F, Shop), 35.00m) },
            balances.ByStock.Select(b => (b.Stock, b.Amount)).OrderBy(b => b.Stock.Location, StringComparer.Ordinal));
        Assert.Equal(0.00m, balances.Unreferenced);

        var main = await costing.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(InventoryAccount, Stock: new StockRef(F, Main))), Ct);
        Assert.Equal(15.00m, main!.Amount);
        Assert.Equal(new[] { "CA-1", "ST-1", "ST-2", "ST-3" }, main.Entries.Select(e => e.DocumentNo).Order(StringComparer.Ordinal));
        var shop = await costing.Kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget(InventoryAccount, Stock: new StockRef(F, Shop))), Ct);
        Assert.Equal(35.00m, shop!.Amount);
        Assert.Equal(new[] { "CA-1", "ST-3" }, shop.Entries.Select(e => e.DocumentNo).Order(StringComparer.Ordinal));
    }
}
