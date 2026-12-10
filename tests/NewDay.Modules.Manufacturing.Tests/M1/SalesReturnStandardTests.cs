using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md MF49 (§5) and the value rule's row "Sales return (O3): the shipment's value for the returned
/// share (follows); Δ to the inventory adjustment account".
/// <para>
/// G-MO1 is the stand-in (T/PLANT 10 / 674.70). SH-7 ships T 4 lot T-1 to C1 and is invoiced, because the spec's entry
/// credits COGS 4010; an uninvoiced shipment's return would credit SNI 1510 (orders.md OR150). The shipment number is the
/// one drawn here (SH-1).
/// </para>
/// </summary>
public sealed class SalesReturnStandardTests
{
    private static (string Account, decimal Amount, string? Stock, string? Party)[] NetOf(ExecutionResult result) =>
        Sorted(result.JournalEntries
            .SelectMany(e => e.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => (l.Account, Stock: l.Stock is { } s ? s.Item + "/" + s.Location : null, Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Sum(l => l.Amount.Amount), g.Key.Stock, g.Key.Party))
            .Where(x => x.Item2 != 0m));

    /// <summary>G-STOCK and G-MO1, SO for C1 T 4 × 150.00, released, shipped 4 lot T-1 on 6 Nov and invoiced on 6 Nov.</summary>
    private static (InMemoryKernel Kernel, string ShipmentNo) Shipped(params Command[] before)
    {
        var kernel = NewKernel([.. GStock(), .. GMo1StandIn(), .. before]);
        var orderNo = No(Run(kernel, new CreateSalesOrder(Id(), C1, Nov(6), Plant, [new SalesOrderLineInput(T, 4m, 150.00m)])), "SO");
        Run(kernel, new ReleaseSalesOrder(Id(), orderNo));
        var shipment = Run(kernel, new PostSalesShipment(Id(), orderNo, Nov(6), [new SalesShipmentLineInput(1, 4m, Lot: "T-1")]));
        var shipmentNo = No(shipment, "SH");
        Run(kernel, new PostSalesInvoice(Id(), C1, Nov(6), [new SalesLine("Table", 4m, 150.00m, Products, null, null, ShipmentNo: shipmentNo, ShipmentLineNo: 1)]));
        return (kernel, shipmentNo);
    }

    [Fact]
    public void MF49_a_sales_return_follows_the_shipment_and_the_rule_gives_the_same_value()
    {
        var (kernel, shipmentNo) = Shipped();
        Assert.Equal(269.88m, 674.70m - Round2(6m * 67.47m));
        Assert.Equal((6m, 404.82m), Position(kernel, T, Plant));
        Assert.Equal(269.88m, Balance(kernel, Cogs, Customer(C1)));

        var ret = RunSimulated(kernel, new PostSalesReturnReceipt(Id(), C1, Nov(7), [new SalesReturnReceiptLineInput(shipmentNo, 1, 1m, Lot: "T-1")]));

        Assert.Equal(67.47m, Round2(269.88m * 1m / 4m));
        Assert.Equal(67.47m, Round2(7m * 67.47m) - 404.82m);
        Assert.Equal(Sorted([L(FinishedGoods, 67.47m, T, Plant), L(Cogs, -67.47m, party: Customer(C1))]), NetOf(ret));
        var line = Assert.Single(Movement(kernel, T, Plant, StockVersion(kernel, T, Plant))!.Lines);
        Assert.Equal((1m, 67.47m), (line.Quantity, line.Value));
        Assert.Equal((7m, 472.29m), Position(kernel, T, Plant));
        Assert.Equal(472.29m, StockBalance(kernel, FinishedGoods, T, Plant));
    }

    [Fact]
    public void A_sales_return_after_a_new_standard_puts_the_rule_difference_on_the_adjustment_account()
    {
        // STD-2027 T 68.31 active from 1 Dec: T/PLANT 6 / 409.86. Return 1 on 2 Dec: follows 67.47 (COGS), the rule
        // round(7 × 68.31) − 409.86 = 68.31, Δ 0.84 to 4000.
        var (kernel, shipmentNo) = Shipped();
        Run(kernel, CostVersion(Std2027, Dec(1)));
        Run(kernel, Set(Std2027, T, new CostElements(22.20m, 1.11m, 24.00m, 15.00m, 6.00m)));
        Run(kernel, Activate(T, Std2027, Dec(1)));
        Assert.Equal((6m, 409.86m), Position(kernel, T, Plant));

        var ret = Run(kernel, new PostSalesReturnReceipt(Id(), C1, Dec(2), [new SalesReturnReceiptLineInput(shipmentNo, 1, 1m, Lot: "T-1")]));

        Assert.Equal(68.31m, Round2(7m * 68.31m) - 409.86m);
        Assert.Equal(
            Sorted([L(FinishedGoods, 68.31m, T, Plant), L(Cogs, -67.47m, party: Customer(C1)), L(Adjustment, -0.84m)]),
            NetOf(ret));
        Assert.Equal((7m, 478.17m), Position(kernel, T, Plant));
    }
}
