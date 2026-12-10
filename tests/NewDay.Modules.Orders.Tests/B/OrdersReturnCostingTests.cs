using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.B;

/// <summary>
/// Costing part B over the O3 return movements: OR155 (the partial <c>follows</c> of a sales return, I7/C3: its actual
/// cost is a take of the followed shipment line's not-yet-followed (quantity, actual cost), and the adjustment goes to
/// COGS with the customer, never SNI) and OR188 extended to the return streams (no <c>cost.adjust</c> reads or writes a
/// purchase-return or sales-return stream).
/// </summary>
public sealed partial class OrdersCostingTests
{
    /// <summary>F at SHOP: ST-1 10 × 2.00 (L1), ST-2 10 × 3.00 (L2); SO-1 C1 F 15 × 5.00 DEPT SALES, released; SH-1 4 Nov ships 15.</summary>
    private static Command[] ShippedFifo() =>
    [
        StockIn(Nov(2), Shop, F, 10m, 2.00m),
        StockIn(Nov(3), Shop, F, 10m, 3.00m),
        CreateSo(C1, Nov(3), Shop, SoLine(F, 15m, 5.00m, dimensions: SalesDept)),
        Release("SO-1"),
        Ship("SO-1", Nov(4), ShLine(1, 15m)),
    ];

    // --- OR155 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR155_a_FIFO_return_follows_its_share_of_the_shipments_actual_cost_and_the_worker_adjusts_COGS()
    {
        // [SCENARIO] OR155. SH-1: provisional 37.50 (the average), actual 35.00 (L1 10 × 2.00 + L2 5 × 3.00); CA +2.50 / 4010.
        var costing = NewOrdersCosting(ShippedFifo());
        var shipment = LineAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((37.50m, 35.00m, 2.50m), (shipment.Provisional, shipment.Actual, shipment.Adjustment));
        var cas = Ca(costing.Kernel).Length;

        var result = costing.Run(ReturnFromCustomer(C1, Nov(5), SrtLine("SH-1", 1, 3m)));

        // Provisional round(37.50 × 3 / 15, 2) = 7.50, credited to SNI (the return is not invoiced).
        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, 7.50m, F, Shop), L(Sni, -7.50m));

        // Actual: a partial follows of SH-1's actual 35.00 for 3 of 15, round(35.00 × 3 / 15, 2) = 7.00.
        var back = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal((StockValuation.Follows, 7.50m, 7.00m, -0.50m), (back.Kind, back.Provisional, back.Actual, back.Adjustment));

        // The worker posts −0.50 to 1500 against 4010 (C1), never SNI.
        Assert.Equal(cas + 1, Ca(costing.Kernel).Length);
        var ca = Ca(costing.Kernel)[^1];
        Assert.Equal(Nov(5), ca.PostingDate);
        Assert.Equal(-0.50m, Assert.Single(ca.Lines, l => l.Account == InventoryAccount && l.Stock == new StockRef(F, Shop)).Amount.Amount);
        var cogs = Assert.Single(ca.Lines, l => l.Account == Cogs);
        Assert.Equal((0.50m, (PartyRef?)CustomerParty(C1)), (cogs.Amount.Amount, cogs.Party));
        Assert.DoesNotContain(ca.Lines, l => l.Account == Sni || l.Account == Adjustment);

        // Stock 50.00 − 35.00 + 7.00 = 22.00; SNI stays at the provisional value: 37.50 − 7.50.
        Assert.Equal(22.00m, StockBalance(costing.Kernel, F, Shop));
        Assert.Equal(30.00m, Balance(costing.Kernel, Sni));
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        CostingChecks.NothingPending(snapshot);
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
    }

    [Fact]
    public void OR155_the_last_return_of_a_line_follows_exactly_the_rest_of_its_actual_cost()
    {
        // I7: returns of 7, 7 and 1 take the not-yet-followed (quantity, actual cost) by the partial-take rule:
        // round(35.00 × 7 / 15, 2) = 16.33; round(18.67 × 7 / 8, 2) = 16.34 (a fresh round(35.00 × 7 / 15) would give 16.33
        // and strand a cent); the last 1 takes the rest, 2.33. The provisional takes are 17.50, 17.50 and 2.50, so the
        // adjustments −1.17, −1.16 and −0.17 together undo the shipment's +2.50 to the cent.
        var costing = NewOrdersCosting(ShippedFifo());

        costing.Run(ReturnFromCustomer(C1, Nov(5), SrtLine("SH-1", 1, 7m)));
        costing.Run(ReturnFromCustomer(C1, Nov(6), SrtLine("SH-1", 1, 7m)));
        costing.Run(ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m)));

        Assert.Equal(
            new[] { (17.50m, 16.33m, -1.17m), (17.50m, 16.34m, -1.16m), (2.50m, 2.33m, -0.17m) },
            new[] { 4L, 5L, 6L }.Select(v => LineAt(costing.Kernel, F, Shop, v)).Select(l => (l.Provisional, l.Actual, l.Adjustment)));

        // Everything is back: stock 50.00, the CA lines on COGS net to zero, SNI zero.
        Assert.Equal(50.00m, StockBalance(costing.Kernel, F, Shop));
        Assert.Equal(0.00m, Ca(costing.Kernel).SelectMany(e => e.Lines).Where(l => l.Account == Cogs).Sum(l => l.Amount.Amount));
        Assert.Equal(0.00m, Balance(costing.Kernel, Sni));
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
        CostingChecks.ValueNeverStranded(snapshot);
    }

    [Fact]
    public void OR155_reversing_a_FIFO_return_adjusts_the_same_COGS_group_back()
    {
        var costing = NewOrdersCosting([.. ShippedFifo(), ReturnFromCustomer(C1, Nov(5), SrtLine("SH-1", 1, 3m))]);

        costing.Run(ReverseReturnFromCustomer("SRT-1", Nov(6)));

        // The reversal is fixed to the return line: provisional 7.50 out, actual 7.00, so +0.50 back to COGS.
        var reversal = LineAt(costing.Kernel, F, Shop, 5);
        Assert.Equal((StockValuation.Fixed, 7.50m, 7.00m), (reversal.Kind, reversal.Provisional, reversal.Actual));
        var cogs = Assert.Single(Ca(costing.Kernel)[^1].Lines, l => l.Account == Cogs);
        Assert.Equal((-0.50m, (PartyRef?)CustomerParty(C1)), (cogs.Amount.Amount, cogs.Party));
        Assert.Equal(15.00m, StockBalance(costing.Kernel, F, Shop));
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(CostingChecks.Snapshot(costing.Kernel, Company));
    }

    // --- OR160 with the worker (review B1, #194) ----------------------------------------------------------------------

    [Fact]
    public void OR160_a_partial_return_of_an_average_item_is_costed_at_its_own_value_and_the_pool_keeps_its_average()
    {
        // G-PR with the costing worker: W/MAIN pool 10 / 125.00 (GR-1 6 × 12.50, GR-2 line 1 4 × 12.50).
        var costing = NewOrdersCosting(GPr());
        var before = costing.Cost(W, Main);
        Assert.NotNull(before);
        Assert.Equal((10m, 125.00m), (before.PoolQuantity, before.PoolValue));
        var cas = Ca(costing.Kernel).Length;

        // OR160: return 1 of GR-2 line 1 (4 × 12.50 = 50.00). The return is fixed to its own value 12.50, not the receipt
        // line's 50.00: min(provisional, pool value) (costing C2), so the average adjustment is 0.
        costing.Run(Or160());

        var back = LineAt(costing.Kernel, W, Main, 3);
        Assert.Equal((StockValuation.Fixed, 12.50m, 12.50m, 0.00m), (back.Kind, back.Provisional, back.Actual, back.Adjustment));
        var after = costing.Cost(W, Main);
        Assert.NotNull(after);
        Assert.Equal((9m, 112.50m), (after.PoolQuantity, after.PoolValue));
        Assert.Equal(before.AdjustmentTotal, after.AdjustmentTotal);
        Assert.Equal(cas, Ca(costing.Kernel).Length);
        Assert.Equal((9m, 112.50m), Position(costing.Kernel, W, Main));
        Assert.Equal(112.50m, StockBalance(costing.Kernel, W, Main));
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        CostingChecks.NothingPending(snapshot);
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
    }

    // --- OR188 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR188_every_cost_adjust_over_returns_stays_off_the_order_and_return_streams()
    {
        // [SCENARIO] OR188 (O3): the harness checks each cost.adjust against COST71 and the order categories, which now
        // include purchase-return and sales-return.
        var costing = NewOrdersCosting(
            [.. TwoReceipts(), StockIssue(Nov(4), Shop, IssueLine(F, 12m)), CreateSo(C1, Nov(4), Shop, SoLine(F, 3m, 5.00m)), Release("SO-1")]);
        costing.Run(Ship("SO-1", Nov(5), ShLine(1, 3m)));
        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-2", 1, 10m, 3.50m, "Filter")));
        costing.Run(ReturnFromCustomer(C1, Nov(6), SrtLine("SH-1", 1, 1m)));
        costing.Run(ReturnToVendor(V1, Nov(6), PrtLine("GR-2", 1, 2m)));
        costing.Run(ReverseReturnFromCustomer("SRT-1", Nov(7)));
        costing.Run(ReverseReturnToVendor("PRT-1", Nov(7)));

        var adjusts = costing.Kernel.Audit.Count(a => a.CommandName == "cost.adjust");
        Assert.True(adjusts >= 9, $"Only {adjusts} cost.adjust commits.");
        Assert.Equal(adjusts, costing.CheckedCostCommits);
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        CostingChecks.NothingPending(snapshot);
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
        CostingChecks.ValueNeverStranded(snapshot);
    }
}
