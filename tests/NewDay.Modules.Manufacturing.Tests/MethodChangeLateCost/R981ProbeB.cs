#pragma warning disable
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

public sealed class R981ProbeB(ITestOutputHelper output)
{
    [Theory]
    [InlineData(OpeningValueBasis.Fifo, false)]
    [InlineData(OpeningValueBasis.Fifo, true)]
    [InlineData(OpeningValueBasis.Carrying, false)]
    [InlineData(OpeningValueBasis.Carrying, true)]
    public async Task P6_return_twice_cheaper_layer(OpeningValueBasis basis, bool freight)
    {
        var h = MethodChangeKit.Books(Widgets());
        Post(h, [StockIn(Nov(4), Plant, RLine(W, 10m, 6.00m)), .. Take("shipment", Plant, 20m, 4m, Nov(20)), new PostSalesReturnReceipt(Id(), C1, Nov(23), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]),
            ToFifo(Jan1, basis)]);
        void P(string s) => output.WriteLine($"{basis} freight={freight} {s}: COGS {Balance(h.Kernel, Cogs)} SNI {Balance(h.Kernel, ShippedNotInvoiced)} stock {StockBalance(h.Kernel, InventoryAccount, W, Plant)} 4000 {Balance(h.Kernel, Adjustment)}");
        P("changed");
        Post(h, [new ReverseSalesReturnReceipt(Id(), "SRT-1", Jan(5))]);
        P("reversed");
        if (freight) { Post(h, [Freight(Jan(6))]); P("freight"); }
        Post(h, [new PostSalesReturnReceipt(Id(), C1, Jan(7), [new SalesReturnReceiptLineInput("SH-1", 1, 4m)])]);
        P("returned all");
        await AssertSettledAsync(h, (W, Plant));
    }

    [Theory]
    [InlineData(490, 1000)]
    [InlineData(300, 1000)]
    public async Task P7_notice_footprint(int before, int after)
    {
        var h = NewHarness([CreateV4(), LateCostRule(2, Nov(1)), Po(V1, Nov(2), Plant, PoLine(W, 5000m, 8.00m)), IssuePo("PO-4"), Receive("PO-4", Nov(2), RcLine(1, 5000m)),
            Move(Plant, Shop, Nov(3), 5000m), new CreateSalesOrder(Id(), C1, Nov(3), Shop, [new SalesOrderLineInput(W, 4000m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1")]);
        for (var i = 0; i < before; i++) { h.Run(new PostSalesShipment(Id(), "SO-1", Nov(20), [new SalesShipmentLineInput(1, 1m)])); }
        h.Run(ToFifo(Nov(29)));
        for (var i = 0; i < after; i++) { h.Run(new PostSalesShipment(Id(), "SO-1", Dec(2), [new SalesShipmentLineInput(1, 1m)])); }
        h.Run(Freight(Dec(5), amount: 50.00m));
        output.WriteLine($"{before}/{after} stock {StockBalance(h.Kernel, InventoryAccount, W, Shop)} expected {(5000m - before - after) * 8.01m}");
        await AssertSettledAsync(h, (W, Plant), (W, Shop));
    }
}
