using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>#932, written with the implementation: passes of more than 500 lines with the worker, and a late cost that only a notice brings.</summary>
public sealed class EarlierGoodsPassTests
{
    private const string Coat = AverageLateCost.AverageLateCostKit.Coat;

    /// <summary>1,200 WIDGET at 8.00, at PLANT or moved to SHOP in two transfers; 1,100 issued on three documents; FIFO; 50 more issued.</summary>
    private static ManufacturingHarness Issued(string location, OpeningValueBasis basis, int rule = 2) => NewHarness(
        [CreateV4(), LateCostRule(rule, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 1200m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1200m)),
        .. location == Shop ? (NewDay.Kernel.Command[])[Move(Plant, Shop, Nov(28), 700m), Move(Plant, Shop, Nov(28), 500m)] : [],
        .. new[] { 400, 400, 300 }.Select(lines => StockOut(Dec(5), location, [.. Enumerable.Repeat(ILine(W, 1m), lines)])), ToFifo(Jan1, basis), Issue(Jan(2), 50m, location)]);

    [Theory]
    [InlineData(Plant, OpeningValueBasis.Carrying)]
    [InlineData(Plant, OpeningValueBasis.Fifo)]
    [InlineData(Shop, OpeningValueBasis.Carrying)]
    [InlineData(Shop, OpeningValueBasis.Fifo)]
    public async Task The_worker_goes_through_a_long_history_to_the_end_twice(string location, OpeningValueBasis basis)
    {
        // Freight of 12.00 is 0.01 a piece, and a second one of 24.00 is 0.02. With two transfers the location has two late costs at once,
        // so with the FIFO opening the second pass reads the movements of the first again.
        var h = Issued(location, basis);
        var adjustment = Balance(h.Kernel, Adjustment);

        h.Run(Freight(Jan(5), amount: 12.00m));
        Assert.Equal((11.50m, 400.50m), (Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, location)));

        h.Run(Freight(Jan(6), "F-2", 24.00m));
        Assert.Equal((34.50m, 401.50m), (Balance(h.Kernel, Adjustment) - adjustment, StockBalance(h.Kernel, InventoryAccount, W, location)));
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }

    [Theory]
    [InlineData(true, 1.00, 0.50)]
    [InlineData(false, 0.50, 0)]
    public async Task Under_rule_1_a_long_history_before_the_change_gets_nothing(bool freight, double kept, double issued)
    {
        // 12.00 for the 1,200: 11.00 is for goods that had left before the change. Of the 1.00 for the 100 in the layer, freight gives the
        // 50 issued since their half, and a price difference leaves it where it was booked.
        var h = Issued(Plant, OpeningValueBasis.Carrying, rule: 1);
        var (adjustment, difference) = (Balance(h.Kernel, Adjustment), Balance(h.Kernel, PriceDifference));

        h.Run(freight ? Freight(Jan(5), amount: 12.00m) : MatchInvoice(V1, "V1-9", Jan(5), Receipt, 1, 1200m, 8.01m));

        Assert.Equal(
            ((decimal)issued, 12.00m - (decimal)kept, 400.50m),
            (Balance(h.Kernel, Adjustment) - adjustment, Balance(h.Kernel, PriceDifference) - difference, StockBalance(h.Kernel, InventoryAccount, W, Plant)));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Fact]
    public async Task What_is_booked_by_hand_while_a_pass_is_not_done_changes_no_amount()
    {
        // As above at PLANT, but after the first lines the pass waits, and an issue of 20 and a return of 100 pieces are costed first.
        var h = Issued(Plant, OpeningValueBasis.Fifo);
        var adjustment = Balance(h.Kernel, Adjustment);
        var issue = No(h.Run(Issue(Jan(3), 10m, Plant)), "ST");
        h.StopCosting();
        h.Run(Freight(Jan(5), amount: 12.00m));
        h.Run(new AdjustCost(Id(), W, Plant));
        Assert.NotEmpty(h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Plant))!.Forwarding);

        h.Run(Issue(Jan(6), 20m, Plant));
        h.Run(Undo(issue, Jan(6)));
        var position = h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, Plant))!.Position;
        h.Run(new AdjustCost(Id(), W, Plant, position + 1, position + 1));
        h.Run(new AdjustCost(Id(), W, Plant, position + 2, position + 2));
        h.StartCosting();

        // 1,170 pieces are out at 8.01, 50 of them at 8.00 before.
        Assert.Equal((30m * 8.01m, (20m * 8.01m) + 11.50m), (StockBalance(h.Kernel, InventoryAccount, W, Plant), Balance(h.Kernel, Adjustment) - adjustment));
        await AssertSettledAsync(h, (W, Plant));
    }

    [Theory]
    [InlineData(OpeningValueBasis.Carrying)]
    [InlineData(OpeningValueBasis.Fifo)]
    public async Task A_late_cost_that_only_an_orders_notice_brings_is_shared_and_keeps_the_change_from_being_reversed(OpeningValueBasis basis)
    {
        // COAT-F uses 10 SOLVENT per batch and gives back 4 SPENT at what the SOLVENT costs. SPENT becomes FIFO after 1 of them is issued. Then
        // freight on the SOLVENT: the order's notice names the output of before the change, and SPENT itself never moves.
        ManufacturingHarness Books(params NewDay.Kernel.Command[] last) => NewHarness(
            [.. Widgets(), Item(Solvent, "Solvent", "L", Goods, CostingMethod.Average), Item(Spent, "Spent solvent", "L", Goods, CostingMethod.Average), Item(Coat, "Coat", "PCS", Products, CostingMethod.Fifo),
            CoBom(Coat, V1Code, Oct(1), [Line(Solvent, 10m)], [new BomOutput(Coat, 1m), ReturnedOutput(Spent, 4m, Solvent, null)], new BomAllocation(AllocationMethod.Physical)), Certify(Coat, V1Code),
            Po(V1, Nov(3), Shop, PoLine(Solvent, 10m, 1.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 10m)),
            new CreateProductionOrder(Id(), Coat, Shop, Nov(20), 0m).WithBatches(1m), Release("MO-2", Nov(20)), Consume("MO-2", Nov(27), Comp(1, 10m)), OutputLines("MO-2", Dec(1), OutLine(2, 4m)),
            Issue(Dec(5), 1m, item: Spent), .. last]);
        var earlier = Books(ChargeInvoice(V4, "F-1", Dec(20), "GR-6", 1, 5.00m), ToFifo(Jan1, basis, Spent));
        var h = Books(ToFifo(Jan1, basis, Spent));
        Assert.Equal(3.00m, StockBalance(h.Kernel, InventoryAccount, Spent, Shop));

        h.Run(ChargeInvoice(V4, "F-1", Jan(5), "GR-6", 1, 5.00m));

        Assert.Equal(4.50m, StockBalance(h.Kernel, InventoryAccount, Spent, Shop));
        Assert.Equal(Balances(JournalOf(earlier)), Balances(JournalOf(h)));
        Error(h.Refuse(new ReverseCostingMethodChange(Id(), Spent, Jan(8))), "item.moved-since-method-change");
        await AssertSettledAsync(h, (Spent, Shop), (Solvent, Shop));
    }
}
