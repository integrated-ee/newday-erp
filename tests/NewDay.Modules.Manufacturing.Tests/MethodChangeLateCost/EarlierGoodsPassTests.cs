using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>#932, written with the implementation: passes of more than 500 lines with the worker, and a cycle settled after the change.</summary>
public sealed class EarlierGoodsPassTests
{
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

    [Fact]
    public async Task What_a_cycle_settled_after_the_change_gives_is_shared_and_keeps_the_change_from_being_reversed()
    {
        // G-CYC: SPENT is an average member of a cycle, and 64 l are on hand. It becomes FIFO before December's cycle is settled; the
        // settlement's notices name the outputs of before the change, and SPENT itself does not move.
        var earlier = CycHarness();
        Cyc(earlier);
        earlier.Run(Settle(Solvent, Dec26));
        earlier.Run(ToFifo(Jan1, item: Spent));

        var h = CycHarness();
        Cyc(h);
        h.Run(ToFifo(Jan1, item: Spent));
        var before = StockBalance(h.Kernel, InventoryAccount, Spent, Plant);
        h.Run(Settle(Solvent, Dec26));

        Assert.NotEqual(before, StockBalance(h.Kernel, InventoryAccount, Spent, Plant));
        Assert.Equal(Balances(JournalOf(earlier)), Balances(JournalOf(h)));
        Error(h.Refuse(new ReverseCostingMethodChange(Id(), Spent, Jan(8))), "item.moved-since-method-change");
        await AssertSettledAsync(h, (Spent, Plant), (Solvent, Plant));
    }
}
