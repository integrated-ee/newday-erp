using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Erratum E67 (found while building G-TRACE): G-TRACE ships T 4 of lot T-1 from PLANT (SH-11) after G-SUB, where MO-6
/// consumed its whole line (T 5) from SUB-V3. *Material reservations*: "A consumption for the order lowers its line's
/// reservation by the quantity consumed", with no condition on the location it takes from; a line has one location and
/// one reservation. On main the PLANT reservation of 5 stays, so SH-11 is refused <c>stock.reserved</c>. This test pins
/// the reading the spec's G-TRACE needs; the trace kit releases the reservation explicitly until it holds.
/// </summary>
public sealed class ReservationReadingTests
{
    [Fact]
    public void E67_a_consumption_from_another_location_still_releases_the_lines_reservation()
    {
        var h = NewHarness();
        GMo1(h);
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(6))));
        h.Run(Release(mo6, Nov(6)));
        Assert.Equal(5m, Stock(h.Kernel, T, Plant)!.Reserved);
        h.Run(new PostStockTransfer(Id(), Nov(6), Plant, SubV3, [new StockTransferLine(T, 5m, Lot: "T-1")]));

        h.Run(Consume(mo6, Nov(6), new ProductionConsumptionLine(5m, ComponentLineNo: 1, LocationCode: SubV3, Lot: "T-1")));

        Assert.Equal(0m, Stock(h.Kernel, T, Plant)!.Reserved);
        Assert.NotNull(M3Data.ShipLot(h, C1, T, 4m, "T-1", Nov(9)).Shipment);
    }
}
