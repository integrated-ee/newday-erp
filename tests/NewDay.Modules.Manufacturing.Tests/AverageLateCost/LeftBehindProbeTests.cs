using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>Throwaway probe, never merged: what stays at a location without stock. Every test fails on purpose and prints its numbers.</summary>
public sealed class LeftBehindProbeTests
{
    private const string Item1 = "PIECES";

    [Theory]
    [InlineData(CostingMethod.Average, "none")]
    [InlineData(CostingMethod.Average, "before")]
    [InlineData(CostingMethod.Average, "after")]
    [InlineData(CostingMethod.Fifo, "none")]
    [InlineData(CostingMethod.Fifo, "before")]
    [InlineData(CostingMethod.Fifo, "after")]
    public void Move_two_issue_one_receive_one_send_the_two_back(CostingMethod method, string freight)
    {
        // 10 at 8.00 at PLANT. 2 go to SHOP, 1 is issued there, 1 more is received there at 5.00, and the 2 go back: SHOP is empty. Freight of 1.00
        // on the piece received at SHOP comes before the 2 go back, or after it.
        var h = NewHarness(
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Item1, "Pieces", "PCS", Goods, method),
            Po(V1, Nov(2), Plant, PoLine(Item1, 10m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 10m)),
        ]);
        var from = JournalOf(h).Count();
        var move = No(h.Run(Move(Plant, Shop, Nov(27), 2m, Item1)), "ST");
        h.Run(Issue(Nov(27), 1m, Shop, Item1));
        var order = No(h.Run(Po(V1, Nov(28), Shop, PoLine(Item1, 1m, 5.00m))), "PO");
        h.Run(IssuePo(order));
        var receipt = No(h.Run(Receive(order, Nov(28), RcLine(1, 1m))), "GR");
        if (freight == "before")
        {
            h.Run(ChargeInvoice(V4, "F-1", Nov(29), receipt, 1, 1.00m));
        }

        h.Run(Undo(move, Nov(29)));
        if (freight == "after")
        {
            h.Run(ChargeInvoice(V4, "F-1", Nov(29), receipt, 1, 1.00m));
        }

        var journal = JournalOf(h).Skip(from).ToArray();
        var log = h.Kernel.Log.Select(e => e.Event).OfType<CostApplied>().Where(a => a.ItemNo == Item1).ToArray();
        Assert.Fail(
            $"MEASURED {method}, freight {freight}: SHOP holds {Position(h.Kernel, Item1, Shop).Quantity:0} pieces and {Sum(JournalOf(h), InventoryAccount, new StockRef(Item1, Shop)):0.00}, "
            + $"PLANT {Position(h.Kernel, Item1, Plant).Quantity:0} and {Sum(JournalOf(h), InventoryAccount, new StockRef(Item1, Plant)):0.00}. Bookings: {string.Join("; ", Balances(journal))}. {log.Length} cost batches.");
    }

    [Theory]
    [InlineData(CostingMethod.Average, "none")]
    [InlineData(CostingMethod.Average, "before")]
    [InlineData(CostingMethod.Average, "after")]
    [InlineData(CostingMethod.Fifo, "none")]
    [InlineData(CostingMethod.Fifo, "before")]
    [InlineData(CostingMethod.Fifo, "after")]
    public void Return_one_issue_it_receive_one_reverse_the_return(CostingMethod method, string freight)
    {
        // 1 at 8.00 at PLANT is shipped and returned, then issued. 1 more is received at 5.00, and the return is reversed, which takes it: PLANT is empty.
        var h = NewHarness(
        [
            CreateV4(), LateCostRule(2, Nov(1)), Item(Item1, "Pieces", "PCS", Goods, method),
            Po(V1, Nov(2), Plant, PoLine(Item1, 1m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 1m)),
        ]);
        var from = JournalOf(h).Count();
        var sale = No(h.Run(new CreateSalesOrder(Id(), C1, Nov(27), Plant, [new SalesOrderLineInput(Item1, 1m, 100.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), sale));
        var shipment = No(h.Run(new PostSalesShipment(Id(), sale, Nov(27), [new SalesShipmentLineInput(1, 1m)])), "SH");
        var back = No(h.Run(new PostSalesReturnReceipt(Id(), C1, Nov(27), [new SalesReturnReceiptLineInput(shipment, 1, 1m)])), "SRT");
        h.Run(Issue(Nov(27), 1m, Plant, Item1));
        var order = No(h.Run(Po(V1, Nov(28), Plant, PoLine(Item1, 1m, 5.00m))), "PO");
        h.Run(IssuePo(order));
        var receipt = No(h.Run(Receive(order, Nov(28), RcLine(1, 1m))), "GR");
        if (freight == "before")
        {
            h.Run(ChargeInvoice(V4, "F-1", Nov(29), receipt, 1, 1.00m));
        }

        h.Run(new ReverseSalesReturnReceipt(Id(), back, Nov(29)));
        if (freight == "after")
        {
            h.Run(ChargeInvoice(V4, "F-1", Nov(29), receipt, 1, 1.00m));
        }

        var journal = JournalOf(h).Skip(from).ToArray();
        Assert.Fail(
            $"MEASURED return, {method}, freight {freight}: PLANT holds {Position(h.Kernel, Item1, Plant).Quantity:0} pieces and {Sum(JournalOf(h), InventoryAccount, new StockRef(Item1, Plant)):0.00}. "
            + $"Bookings: {string.Join("; ", Balances(journal))}.");
    }
}
