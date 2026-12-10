using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.B;

/// <summary>
/// Costing part B over the order movements (docs/specs/costing.md "Movements from orders"; docs/specs/orders.md C1, C2,
/// OR170, OR171, OR188): purchase receipts are stated, receipt reversals adjust against the adjustment account, shipments
/// adjust COGS with the customer (never SNI), shipment reversals follow, and a FIFO price difference is costed as
/// <c>revalue</c> of the named receipt line's layer. Every <c>cost.adjust</c> here is checked against COST71 extended to
/// the order streams (OR188). FILTER is a FIFO item; the worker runs after every step (<see cref="CostingHarness"/>).
/// </summary>
public sealed partial class OrdersCostingTests
{
    private const string F = "FILTER";

    /// <summary>The order streams no cost.adjust may read or write (OR188), the O3 return streams included.</summary>
    private static readonly string[] OrderCategories =
    [
        OrderStreams.PostingSetupCategory, OrderStreams.AccountUsesCategory, OrderStreams.PurchaseOrderCategory, OrderStreams.PurchaseReceiptCategory,
        OrderStreams.PurchaseOrderInvoicedCategory, OrderStreams.SalesOrderCategory, OrderStreams.SalesShipmentCategory, OrderStreams.SalesOrderInvoicedCategory,
        OrderStreams.PurchaseReturnCategory, OrderStreams.SalesReturnCategory, // O3: the return streams (OR188)
    ];

    private static CostingHarness NewOrdersCosting(params Command[] more)
    {
        var kernel = EmptyKernel();
        foreach (var command in SalesGivens())
        {
            Run(kernel, command);
        }

        Run(kernel, new CreateItem(Id(), F, "Filter", "PCS", Goods, ItemTracking.None, CostingMethod.Fifo));
        var costing = new CostingHarness(kernel, Company, OrderCategories);
        foreach (var command in more)
        {
            costing.Run(command);
        }

        return costing;
    }

    /// <summary>PO-1 at SHOP from V1: line 1 F 10 × 2.00, line 2 F 10 × 3.00; GR-1 2 Nov line 1 (L1), GR-2 3 Nov line 2 (L2).</summary>
    private static Command[] TwoReceipts() =>
    [
        CreatePo(V1, Nov(1), Shop, PoLine(F, 10m, 2.00m), PoLine(F, 10m, 3.00m)),
        Issue("PO-1"),
        Receive("PO-1", Nov(2), RcLine(1, 10m)),
        Receive("PO-1", Nov(3), RcLine(2, 10m)),
    ];

    private static CostApplied[] Applied(InMemoryKernel kernel, string item, string location) =>
        [.. kernel.Log.Where(e => e.Stream == InventoryStreams.Cost(Company, item, location)).Select(e => e.Event).OfType<CostApplied>()];

    private static CostAppliedLine LineAt(InMemoryKernel kernel, string item, string location, long version) =>
        Assert.Single(Applied(kernel, item, location).SelectMany(a => a.Lines), l => l.Version == version);

    private static JournalEntry[] Ca(InMemoryKernel kernel) =>
        [.. kernel.Journal.Where(e => e.Entry.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true).OrderBy(e => e.Sequence).Select(e => e.Entry)];

    private static (long, int, decimal, decimal)[] Layers(CostingHarness costing, string item, string location) =>
        [.. (costing.Cost(item, location)?.Layers ?? []).Select(l => (l.Version, l.Line, l.QuantityLeft, l.ValueLeft))];

    [Fact]
    public void C1_purchase_receipts_are_stated_and_open_layers_at_the_order_price_with_no_entry()
    {
        var costing = NewOrdersCosting(TwoReceipts());

        var line = LineAt(costing.Kernel, F, Shop, 1);
        Assert.Equal((StockValuation.Stated, 20.00m, 20.00m, 0.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        Assert.Equal(new[] { (1L, 1, 10m, 20.00m), (2L, 1, 10m, 30.00m) }, Layers(costing, F, Shop));
        Assert.Equal(new[] { "GR-1", "GR-2" }, costing.Cost(F, Shop)!.Layers.Select(l => l.DocumentNo));
        Assert.Empty(Ca(costing.Kernel));
    }

    [Fact]
    public void OR170_a_price_difference_on_an_emptied_layer_is_costed_as_revalue_and_moves_back_to_the_price_difference_account()
    {
        // [SCENARIO] OR170
        var costing = NewOrdersCosting([.. TwoReceipts(), StockIssue(Nov(4), Shop, IssueLine(F, 12m))]);
        Assert.Single(Ca(costing.Kernel)); // the issue's own adjustment (actual 26.00 against 30.00)

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-1", 1, 10m, 2.50m, "Filter")));

        var revalue = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal((StockValuation.Revalue, 4.00m, 0.00m, -4.00m), (revalue.Kind, revalue.Provisional, revalue.Actual, revalue.Adjustment));
        var ca = Ca(costing.Kernel)[^1];
        Assert.Equal(Nov(5), ca.PostingDate);
        Assert.Equal(-4.00m, Assert.Single(ca.Lines, l => l.Account == InventoryAccount && l.Stock == new StockRef(F, Shop)).Amount.Amount);
        var priceDifference = Assert.Single(ca.Lines, l => l.Account == PriceDifference);
        Assert.Equal((4.00m, (PartyRef?)Party(V1)), (priceDifference.Amount.Amount, priceDifference.Party));
        Assert.Equal(new[] { (2L, 1, 8m, 24.00m) }, Layers(costing, F, Shop));
        Assert.Equal(5.00m, Balance(costing.Kernel, PriceDifference));
        Assert.Equal(24.00m, StockBalance(costing.Kernel, F, Shop));
    }

    [Fact]
    public void OR171_a_price_difference_on_a_layer_still_on_hand_adds_its_share_to_that_layer_with_no_adjustment()
    {
        // [SCENARIO] OR171
        var costing = NewOrdersCosting([.. TwoReceipts(), StockIssue(Nov(4), Shop, IssueLine(F, 12m))]);
        var cas = Ca(costing.Kernel).Length;

        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-2", 1, 10m, 3.50m, "Filter")));

        var revalue = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal((StockValuation.Revalue, 4.00m, 4.00m, 0.00m), (revalue.Kind, revalue.Provisional, revalue.Actual, revalue.Adjustment));
        Assert.Equal(new[] { (2L, 1, 8m, 28.00m) }, Layers(costing, F, Shop));
        Assert.Equal(cas, Ca(costing.Kernel).Length);
        Assert.Equal(28.00m, StockBalance(costing.Kernel, F, Shop));
    }

    [Fact]
    public void C2_a_price_difference_on_an_average_item_costs_its_provisional_share()
    {
        // C2: under average the actual equals the provisional, so average adjustments stay zero.
        var costing = NewOrdersCosting(
            CreatePo(V1, Nov(1), Shop, PoLine(W, 10m, 2.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(2), RcLine(1, 10m)),
            StockIssue(Nov(3), Shop, IssueLine(W, 4m)));

        costing.Run(Invoice(V1, "W-1", Nov(5), Matched("GR-1", 1, 10m, 2.50m)));

        var revalue = LineAt(costing.Kernel, W, Shop, 3);
        Assert.Equal(StockValuation.Revalue, revalue.Kind);
        Assert.Equal((revalue.Provisional, 0.00m), (revalue.Actual, revalue.Adjustment));
        Assert.Empty(Ca(costing.Kernel));
    }

    [Fact]
    public void C1_a_shipment_adjusts_COGS_with_the_customer_and_the_order_line_dimensions_never_SNI()
    {
        var costing = NewOrdersCosting(
            StockIn(Nov(2), Shop, F, 10m, 2.00m),
            StockIn(Nov(3), Shop, F, 10m, 3.00m),
            CreateSo(C1, Nov(3), Shop, SoLine(F, 15m, 5.00m, dimensions: SalesDept)),
            Release("SO-1"));

        costing.Run(Ship("SO-1", Nov(4), ShLine(1, 15m)));

        var line = LineAt(costing.Kernel, F, Shop, 3);
        Assert.Equal((StockValuation.Outbound, 37.50m, 35.00m, 2.50m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        var ca = Assert.Single(Ca(costing.Kernel));
        Assert.Equal(Nov(4), ca.PostingDate);
        Assert.Equal(2.50m, Assert.Single(ca.Lines, l => l.Account == InventoryAccount).Amount.Amount);
        var cogs = Assert.Single(ca.Lines, l => l.Account == Cogs);
        Assert.Equal((-2.50m, (PartyRef?)CustomerParty(C1), NewDay.Modules.Finance.DimensionSets.IdOf(SalesDept)), (cogs.Amount.Amount, cogs.Party, cogs.Dimensions.DimensionSetId));
        Assert.DoesNotContain(ca.Lines, l => l.Account == Sni || l.Account == Adjustment);
    }

    [Fact]
    public void C1_a_shipment_reversal_follows_the_shipment_and_adjusts_the_same_COGS_group_back()
    {
        var costing = NewOrdersCosting(
            StockIn(Nov(2), Shop, F, 10m, 2.00m),
            StockIn(Nov(3), Shop, F, 10m, 3.00m),
            CreateSo(C1, Nov(3), Shop, SoLine(F, 15m, 5.00m, dimensions: SalesDept)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 15m)));

        costing.Run(ReverseShipment("SH-1", Nov(5)));

        var line = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal((StockValuation.Follows, 37.50m, 35.00m, -2.50m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        var ca2 = Ca(costing.Kernel)[^1];
        var cogs = Assert.Single(ca2.Lines, l => l.Account == Cogs);
        Assert.Equal((2.50m, (PartyRef?)CustomerParty(C1)), (cogs.Amount.Amount, cogs.Party));
        Assert.Equal(0.00m, Ca(costing.Kernel).SelectMany(e => e.Lines).Where(l => l.Account == Cogs).Sum(l => l.Amount.Amount));
        Assert.Equal(50.00m, StockBalance(costing.Kernel, F, Shop));
    }

    [Fact]
    public void C1_a_receipt_reversal_adjusts_against_the_inventory_adjustment_account_not_GRNI()
    {
        // The revised reversal rule (orders.md C1): a fixed line reversing a stated purchase receipt line.
        var costing = NewOrdersCosting([.. TwoReceipts(), StockIssue(Nov(4), Shop, IssueLine(F, 5m))]);

        costing.Run(ReverseReceipt("GR-1", Nov(5)));

        var line = LineAt(costing.Kernel, F, Shop, 4);
        Assert.Equal((StockValuation.Fixed, 20.00m, 25.00m, -5.00m), (line.Kind, line.Provisional, line.Actual, line.Adjustment));
        var ca = Ca(costing.Kernel)[^1];
        AssertLines(ca, L(InventoryAccount, -5.00m, F, Shop), L(Adjustment, 5.00m));
        Assert.DoesNotContain(ca.Lines, l => l.Account == Grni || l.Account == PriceDifference);
        Assert.Equal(new[] { (2L, 1, 5m, 15.00m) }, Layers(costing, F, Shop));
    }

    [Fact]
    public void OR188_every_cost_adjust_in_the_order_flows_stays_off_the_order_streams()
    {
        // [SCENARIO] OR188: the harness checks each cost.adjust's reads and writes against COST71 and the order categories.
        var costing = NewOrdersCosting(
            [.. TwoReceipts(), StockIssue(Nov(4), Shop, IssueLine(F, 12m)), CreateSo(C1, Nov(4), Shop, SoLine(F, 3m, 5.00m)), Release("SO-1")]);
        costing.Run(Ship("SO-1", Nov(5), ShLine(1, 3m)));
        costing.Run(Invoice(V1, "F-1", Nov(5), Matched("GR-2", 1, 10m, 3.50m, "Filter")));
        costing.Run(ReverseShipment("SH-1", Nov(6)));

        var adjusts = costing.Kernel.Audit.Count(a => a.CommandName == "cost.adjust");
        Assert.True(adjusts >= 6, $"Only {adjusts} cost.adjust commits.");
        Assert.Equal(adjusts, costing.CheckedCostCommits);
        CostingChecks.NothingPending(CostingChecks.Snapshot(costing.Kernel, Company));
        CostingChecks.InventoryEqualsValueOnHandEqualsLayers(CostingChecks.Snapshot(costing.Kernel, Company));
    }
}
