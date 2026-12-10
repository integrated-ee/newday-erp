using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.B;

/// <summary>
/// Review of PR #480, m3: the FIFO <c>revalue</c> formula of docs/specs/costing.md C2 ("round(D × left / in) of the named
/// receipt line's layer ... never below −(left value) ... added to that layer"). Every case also checks that the inventory
/// account equals the value on hand equals the layers, and that the adjustment is actual − provisional.
/// </summary>
public sealed partial class OrdersCostingTests
{
    /// <summary>PO-1 at SHOP from V1: line 1 F <paramref name="firstQuantity"/> × <paramref name="firstPrice"/>, line 2 F 10 × 3.00; GR-1 2 Nov line 1, GR-2 3 Nov line 2.</summary>
    private static Command[] Layers2(decimal firstQuantity, decimal firstPrice) =>
    [
        CreatePo(V1, Nov(1), Shop, PoLine(F, firstQuantity, firstPrice), PoLine(F, 10m, 3.00m)),
        Issue("PO-1"),
        Receive("PO-1", Nov(2), RcLine(1, firstQuantity)),
        Receive("PO-1", Nov(3), RcLine(2, 10m)),
    ];

    private static void AssertRevalueConsistent(CostingHarness costing, CostAppliedLine revalue)
    {
        Assert.Equal(StockValuation.Revalue, revalue.Kind);
        Assert.Equal(revalue.Actual - revalue.Provisional, revalue.Adjustment);
        // A revalue moves no quantity: whatever it records against the named layer has quantity 0.
        Assert.All(revalue.Takes, t => Assert.Equal((1L, 1, 0m), (t.LayerVersion, t.LayerLine, t.Quantity)));
        var snapshot = CostingChecks.Snapshot(costing.Kernel, Company);
        CostingChecks.NothingPending(snapshot);
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(snapshot);
        CostingChecks.ValueNeverStranded(snapshot);
    }

    [Fact]
    public void M3a_a_partly_consumed_layer_gets_round_D_times_left_over_in_and_the_share_is_added_to_it()
    {
        // L1 = GR-1 F 7 × 2.00; an issue of 4 leaves 3 / 6.00. The invoice matches 3 at 2.11: D = 0.33.
        // Actual share round(0.33 × 3 / 7) = round(0.1414…) = 0.14, not 0.33 (D whole) nor 0.13 (D × left / matched).
        var costing = NewOrdersCosting([.. Layers2(7m, 2.00m), StockIssue(Nov(4), Shop, IssueLine(F, 4m))]);
        Assert.Equal(new[] { (1L, 1, 3m, 6.00m), (2L, 1, 10m, 30.00m) }, Layers(costing, F, Shop));

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 3m, 2.11m, "Filter")));

        var revalue = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal(0.14m, revalue.Actual);
        Assert.Equal(new[] { (1L, 1, 3m, 6.14m), (2L, 1, 10m, 30.00m) }, Layers(costing, F, Shop));
        AssertRevalueConsistent(costing, revalue);
    }

    [Fact]
    public void M3a_the_share_rounds_half_away_from_zero()
    {
        // L1 = GR-1 F 2 × 2.00; an issue of 1 leaves 1 / 2.00. The invoice matches 1 at 2.25: D = 0.25.
        // round(0.25 × 1 / 2) = round(0.125) = 0.13 (banker's rounding would give 0.12).
        var costing = NewOrdersCosting([.. Layers2(2m, 2.00m), StockIssue(Nov(4), Shop, IssueLine(F, 1m))]);

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 1m, 2.25m, "Filter")));

        var revalue = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal(0.13m, revalue.Actual);
        Assert.Equal((1L, 1, 1m, 2.13m), Layers(costing, F, Shop)[0]);
        AssertRevalueConsistent(costing, revalue);
    }

    [Fact]
    public void M3b_a_negative_share_never_takes_the_layer_below_zero()
    {
        // The floor −(left value) can only bite through rounding, since invoice prices are not negative: L1 = GR-1 F 3 ×
        // 0.666667 (2.00); two issues of 1 take 0.67 and round(1.33 / 2) = 0.67, leaving 1 / 0.66. The invoice matches all
        // 3 at 0.00 (with a freight line, so it has something to post): D = −2.00, and round(−2.00 × 1 / 3) = −0.67 is below −0.66, so the actual share is −0.66.
        var costing = NewOrdersCosting(
            [.. Layers2(3m, 0.666667m), StockIssue(Nov(4), Shop, IssueLine(F, 1m)), StockIssue(Nov(4), Shop, IssueLine(F, 1m))]);
        Assert.Equal((1L, 1, 1m, 0.66m), Layers(costing, F, Shop)[0]);

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 3m, 0.00m, "Filter"), Unmatched("Freight", 1m, 1.00m, OtherExpense)));

        var revalue = LineAt(costing.Kernel, F, Shop, 5);
        Assert.Equal(-0.66m, revalue.Actual);
        Assert.Equal(new[] { (1L, 1, 1m, 0.00m), (2L, 1, 10m, 30.00m) }, Layers(costing, F, Shop));
        AssertRevalueConsistent(costing, revalue);
    }

    [Fact]
    public void M3b_a_negative_share_within_the_floor_is_not_capped()
    {
        // L1 = GR-1 F 10 × 2.00; an issue of 8 leaves 2 / 4.00. The invoice matches 10 at 0.50: D = −15.00;
        // round(−15.00 × 2 / 10) = −3.00, above −4.00, so it stands.
        var costing = NewOrdersCosting([.. Layers2(10m, 2.00m), StockIssue(Nov(4), Shop, IssueLine(F, 8m))]);

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 10m, 0.50m, "Filter")));

        var revalue = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal(-3.00m, revalue.Actual);
        Assert.Equal((1L, 1, 2m, 1.00m), Layers(costing, F, Shop)[0]);
        AssertRevalueConsistent(costing, revalue);
    }

    [Fact]
    public void M3c_two_price_differences_on_one_layer_each_use_the_layer_as_it_stands_then()
    {
        // L1 = GR-1 F 10 × 2.00. Issue 4 (L1 6 / 12.00). Invoice A matches 4 at 2.50: D = 2.00, share round(2.00 × 6 / 10)
        // = 1.20 (L1 6 / 13.20). Issue 2 takes round(13.20 × 2 / 6) = 4.40 (L1 4 / 8.80). Invoice B matches the other 6 at
        // 3.00: D = 6.00, share round(6.00 × 4 / 10) = 2.40 (L1 4 / 11.20).
        var costing = NewOrdersCosting([.. Layers2(10m, 2.00m), StockIssue(Nov(4), Shop, IssueLine(F, 4m))]);

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 4m, 2.50m, "Filter")));
        var first = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal(1.20m, first.Actual);
        Assert.Equal((1L, 1, 6m, 13.20m), Layers(costing, F, Shop)[0]);
        AssertRevalueConsistent(costing, first);

        costing.Run(StockIssue(Nov(6), Shop, IssueLine(F, 2m)));
        Assert.Equal(4.40m, LineAt(costing.Kernel, F, Shop, 5).Actual);
        costing.Run(Invoice(V1, "F-2", Nov(7), Matched("GR-1", 1, 6m, 3.00m, "Filter")));

        var second = LineAt(costing.Kernel, F, Shop, 6);
        Assert.Equal(2.40m, second.Actual);
        Assert.Equal(new[] { (1L, 1, 4m, 11.20m), (2L, 1, 10m, 30.00m) }, Layers(costing, F, Shop));
        AssertRevalueConsistent(costing, second);

        // The price-difference account keeps what did not reach the layer: (2.00 − 1.20) + (6.00 − 2.40).
        Assert.Equal(4.40m, Balance(costing.Kernel, PriceDifference));
    }
}
