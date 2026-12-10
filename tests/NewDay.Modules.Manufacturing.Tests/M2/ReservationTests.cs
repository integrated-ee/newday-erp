using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using W = NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Material reservations for production orders (section 7b, I-M8, O-M4): MF234–MF241. MO-80 is a BLANK order of 14
/// (21 m of COIL-2000), MO-85 and MO-86 BLANK-B orders of 10 (30 m of COIL-1000 each), stand-ins for M3's co-product and
/// alternative BOMs (choice C7). The concurrent forms of MF239 and MF240 run on PostgreSQL in ManufacturingM2PostgresTests.
/// </summary>
public sealed class ReservationTests
{
    private static ReservationState? ReservationOf(InMemoryKernel kernel, string item, string order, int line = 1) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, item, Plant, order, line));

    private static decimal Reserved(InMemoryKernel kernel, string item, string order) => ReservationOf(kernel, item, order)?.Quantity ?? 0m;

    private static async Task<ItemAvailabilityRow> Availability(InMemoryKernel kernel, string item) =>
        Assert.Single(await All<ItemAvailabilityRow>(kernel, OrderReadNames.Availability, limit: 200), r => r.ItemNo == item && r.LocationCode == Plant);

    private static (ManufacturingHarness H, string Mo80) Mo80()
    {
        var h = CoilHarness();
        var order = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        return (h, order);
    }

    [Fact]
    public async Task MF234_release_reserves_the_expected_quantity_of_any_lot_and_availability_shows_it()
    {
        // [SCENARIO] MF234
        var (h, order) = Mo80();

        var result = h.RunSimulated(Release(order, Dec(2)));

        var reserved = Assert.Single(Emitted<ProductionMaterialReserved>(result));
        Assert.Equal((order, 1, Coil2000, Plant, 21m, (string?)null, 0m), (reserved.OrderNo, reserved.ComponentLineNo, reserved.ItemNo, reserved.LocationCode, reserved.Quantity, reserved.Lot, reserved.Shortage));
        var state = ReservationOf(h.Kernel, Coil2000, order)!;
        Assert.Equal(21m, state.Quantity);
        Assert.Equal(21m, Stock(h.Kernel, Coil2000, Plant)!.Reserved);
        var row = await Availability(h.Kernel, Coil2000);
        Assert.Equal((60m, 21m, 39m), (row.OnHand, row.ReservedForProduction, row.Available));
        // A reservation is no money.
        Assert.Empty(result.JournalEntries);
    }

    [Fact]
    public void MF235_a_lot_reservation_names_the_lot_and_blocks_an_issue_beyond_the_unreserved_quantity()
    {
        // [SCENARIO] MF235
        var (h, order) = Mo80();
        h.Run(Release(order, Dec(2)));

        h.RunSimulated(new ReserveProductionMaterial(Id(), order, 1, 21m, Lot: "K-1"));

        var state = ReservationOf(h.Kernel, Coil2000, order)!;
        Assert.Equal(21m, state.Quantity);
        Assert.Equal(new (string?, decimal)[] { ("K-1", 21m) }, state.Lots.Select(l => (l.Lot, l.Quantity)).ToArray());
        Assert.Equal(21m, Stock(h.Kernel, Coil2000, Plant)!.Reserved);

        var issue = Error(h.Refuse(StockOut(Dec(3), Plant, ILine(Coil2000, 45m, lot: "K-1"))), "stock.reserved");
        Assert.Equal("lines[0].quantity", issue.Field);
        Assert.Equal(("60", "21", "39"), (Arg(issue, "onHand"), Arg(issue, "reserved"), Arg(issue, "available")));

        // Within the unreserved quantity the issue posts.
        h.Run(StockOut(Dec(3), Plant, ILine(Coil2000, 39m, lot: "K-1")));
    }

    [Fact]
    public async Task MF236_consumption_draws_the_reservation_down()
    {
        // [SCENARIO] MF236
        var (h, order) = Mo80();
        h.Run(Release(order, Dec(2)));
        h.Run(new ReserveProductionMaterial(Id(), order, 1, 21m, Lot: "K-1"));

        h.Run(Consume(order, Dec(3), Comp(1, 21m, lot: "K-1")));

        Assert.Equal(0m, Reserved(h.Kernel, Coil2000, order));
        Assert.Equal(0m, Stock(h.Kernel, Coil2000, Plant)!.Reserved);
        var row = await Availability(h.Kernel, Coil2000);
        Assert.Equal((39m, 0m, 39m), (row.OnHand, row.ReservedForProduction, row.Available));
    }

    [Fact]
    public void MF237_a_quantity_change_resizes_the_reservation_and_the_close_releases_it()
    {
        // [SCENARIO] MF237: "5 batches (15 m)" is BLANK 10 (choice C7).
        var (h, order) = Mo80();
        h.Run(Release(order, Dec(2)));

        h.Run(new ChangeProductionOrder(Id(), order, Dec(3), Quantity: 10m));
        Assert.Equal(15m, Reserved(h.Kernel, Coil2000, order));
        Assert.Equal(15m, Stock(h.Kernel, Coil2000, Plant)!.Reserved);

        h.Run(CloseOrder(order, Dec(4)));
        Assert.Equal(0m, Reserved(h.Kernel, Coil2000, order));
        Assert.Equal(0m, Stock(h.Kernel, Coil2000, Plant)!.Reserved);
    }

    [Fact]
    public void MF238_a_reservation_over_the_lines_open_quantity_is_refused()
    {
        // [SCENARIO] MF238
        var (h, order) = Mo80();
        h.Run(Release(order, Dec(2)));

        foreach (var quantity in new[] { 25m, 70m })
        {
            var error = Error(h.Refuse(new ReserveProductionMaterial(Id(), order, 1, quantity)), "reservation.over-expected");
            Assert.Equal("21", Arg(error, "open"));
        }

        Assert.Equal(21m, Reserved(h.Kernel, Coil2000, order));
    }

    [Fact]
    public void MF239_the_second_reservation_of_the_same_lot_is_refused_with_nothing_available()
    {
        // [SCENARIO] MF239 (serial form): both released before GR-80, so release reserved nothing.
        var h = CoilItemsHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(1))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(1))));
        h.Run(Release(mo85, Dec(1)));
        h.Run(Release(mo86, Dec(1)));
        foreach (var command in Gr80())
        {
            h.Run(command);
        }

        h.Run(new ReserveProductionMaterial(Id(), mo85, 1, 30m, Lot: "K-2"));
        var error = Error(h.Refuse(new ReserveProductionMaterial(Id(), mo86, 1, 30m, Lot: "K-2")), "reservation.unavailable");

        Assert.Equal("0", Arg(error, "available"));
        Assert.Equal(30m, Reserved(h.Kernel, Coil1000, mo85));
        Assert.Equal(0m, Reserved(h.Kernel, Coil1000, mo86));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MF240_releases_reserve_in_commit_order_the_second_gets_the_rest_and_a_shortage(bool mo86First)
    {
        // [SCENARIO] MF240 (serial form)
        var h = CoilHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var (first, second) = mo86First ? (mo86, mo85) : (mo85, mo86);

        h.Run(Release(first, Dec(2)));
        var released = h.Run(Release(second, Dec(2)));

        Assert.Equal(30m, Reserved(h.Kernel, Coil1000, first));
        Assert.Equal(2m, Reserved(h.Kernel, Coil1000, second));
        Assert.Equal(28m, Assert.Single(Emitted<ProductionMaterialReserved>(released)).Shortage);
        Assert.True(ReservationOf(h.Kernel, Coil1000, first)!.CreationSequence < ReservationOf(h.Kernel, Coil1000, second)!.CreationSequence);
        // The reshaped production-order view (production-web.md, #517) is read by wire name.
        var view = await W.RecordAsync(h.Kernel, ProductionReadNames.Order, second, Dec(2));
        var component = Assert.Single(W.Arr(view, "components"));
        Assert.Equal((2m, 28m), (W.Num(component, "reserved"), W.Num(component, "shortage")));
        var row = await Availability(h.Kernel, Coil1000);
        Assert.Equal((32m, 32m, 0m), (row.OnHand, row.ReservedForProduction, row.Available));
    }

    [Fact]
    public async Task MF241_a_shipment_into_reserved_stock_is_refused_and_a_count_shortfall_cuts_reservations_newest_first()
    {
        // [SCENARIO] MF241
        var h = CoilHarness();
        var mo85 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        var mo86 = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(2))));
        h.Run(Release(mo85, Dec(2)));
        h.Run(Release(mo86, Dec(2)));
        var so = No(h.Run(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Coil1000, 5m, 20.00m)])), "SO");
        h.Run(new ReleaseSalesOrder(Id(), so));

        var shipment = Error(h.Refuse(new PostSalesShipment(Id(), so, Dec(3), [new SalesShipmentLineInput(1, 5m, Lot: "K-2")])), "stock.reserved");
        Assert.Equal(("32", "32", "0"), (Arg(shipment, "onHand"), Arg(shipment, "reserved"), Arg(shipment, "available")));

        h.Run(new PostStockCount(Id(), Dec(4), Plant, Dec(4), [Members.Jaan], "count", [new StockCountLine(Coil1000, 20m, Lot: "K-2"), new StockCountLine(Coil1000, 2m, Lot: "K-4")]));

        Assert.Equal(0m, Reserved(h.Kernel, Coil1000, mo86));
        Assert.Equal(22m, Reserved(h.Kernel, Coil1000, mo85));
        var stock = Stock(h.Kernel, Coil1000, Plant)!;
        Assert.Equal((22m, 22m), (stock.Quantity, stock.Reserved));
        var v85 = await W.RecordAsync(h.Kernel, ProductionReadNames.Order, mo85, Dec(4));
        var v86 = await W.RecordAsync(h.Kernel, ProductionReadNames.Order, mo86, Dec(4));
        Assert.Equal(8m, W.Num(Assert.Single(W.Arr(v85, "components")), "shortage"));
        Assert.Equal(30m, W.Num(Assert.Single(W.Arr(v86, "components")), "shortage"));
        Assert.Contains(W.Arr(v85, "warnings"), w => W.Txt(w, "code") == "reservation.short");
        Assert.Contains(W.Arr(v86, "warnings"), w => W.Txt(w, "code") == "reservation.short");
    }
}
