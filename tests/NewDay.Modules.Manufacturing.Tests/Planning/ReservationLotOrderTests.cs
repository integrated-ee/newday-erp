using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Planning;

/// <summary>
/// The order of a reservation's lots (planning P3: an order's planned lots come first, then the part without a lot) is
/// display order only. A reservation stored before P3 lists the part without a lot first; a command that leaves it as it
/// is must not append <c>stock.reservation-changed</c> only to reorder it — neither a change of the order (the reservation
/// is set again) nor a count that cuts another order's reservation. On G-DOOR (COIL-1000 at PLANT: K-2 30 m, K-4 2 m).
/// </summary>
public sealed class ReservationLotOrderTests
{
    private static CreateProductionOrder Planned(decimal batches, params (int Line, string Lot, decimal Quantity)[] lots) =>
        CoOrder(Blank, batches, Dec(8), "B") with
        {
            DueDate = Dec(9),
            PlannedLots = lots.Length == 0 ? null : [.. lots.Select(l => new ProductionPlannedLot(l.Line, l.Lot, l.Quantity))],
        };

    private static string N(decimal value) => value.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    private static ReservationState? ReservationOf(InMemoryKernel kernel, string order) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, Coil1000, Plant, order, 1));

    private static string LotsText(IEnumerable<LotReservation> lots) => string.Join(", ", lots.Select(l => $"{l.Lot ?? "-"} {N(l.Quantity)}"));

    /// <summary>
    /// A released B order of 2 batches (line 1: COIL-1000 6 m) planning K-2 4, so it reserves K-2 4 and 2 without a lot;
    /// then its reservation is stored again in the order before P3 (no lot first), as an old log holds it.
    /// </summary>
    private static (ManufacturingHarness H, string Order) MixedLotReservationInTheOldOrder()
    {
        var h = DoorHarness();
        var order = OrderNo(h.Run(Planned(2m, (1, "K-2", 4m))));
        h.Run(Release(order, Dec(8)));
        var stored = ReservationOf(h.Kernel, order)!;
        Assert.Equal("K-2 4, - 2", LotsText(stored.Lots));

        h.Kernel.Seed(
            InventoryStreams.Stock(Company, Coil1000, Plant),
            new StockReservationChanged(Coil1000, Plant, order, 1, [new LotReservation(null, 2m), new LotReservation("K-2", 4m)], stored.CreationSequence));
        Assert.Equal("- 2, K-2 4", LotsText(ReservationOf(h.Kernel, order)!.Lots));
        return (h, order);
    }

    [Fact]
    public void Set_a_change_that_leaves_the_reservation_as_it_is_emits_no_reservation_change_for_a_reservation_in_the_old_order()
    {
        // [SCENARIO] Coordinator ruling (P3 review): Set compares with the stored reservation whatever the order of its lots.
        // A due date change and a change to the same number of batches both keep line 1 at 6 m with K-2 4 and 2 without a lot.
        var (h, order) = MixedLotReservationInTheOldOrder();

        var due = h.Run(new ChangeProductionOrder(Id(), order, Dec(8), DueDate: Dec(10)));
        var batches = h.Run(new ChangeProductionOrder(Id(), order, Dec(8), Batches: 2m));

        Assert.Empty(Emitted<StockReservationChanged>(due));
        Assert.Empty(Emitted<StockReservationChanged>(batches));
        var after = ReservationOf(h.Kernel, order)!;
        Assert.Equal(6m, after.Quantity);
        Assert.Equal(["- 2", "K-2 4"], after.Lots.Select(l => $"{l.Lot ?? "-"} {N(l.Quantity)}").Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Cuts_a_count_that_cuts_another_orders_reservation_emits_no_reservation_change_for_a_reservation_in_the_old_order()
    {
        // [SCENARIO] Coordinator ruling (P3 review) with manufacturing.md "a count is authoritative": cuts take the counted
        // lots' parts first, then the parts without a lot, newest first by creation sequence. A second order (8 batches,
        // 24 m without a lot) is newer; after 1 m of K-2 is issued, on hand is 31 m and 30 m are reserved. Counting K-4 at
        // 0 leaves 29 m, so 1 m is cut from the newer order's part without a lot and the first order is left as it is.
        var (h, first) = MixedLotReservationInTheOldOrder();
        var second = OrderNo(h.Run(Planned(8m)));
        h.Run(Release(second, Dec(8)));
        Assert.Equal("- 24", LotsText(ReservationOf(h.Kernel, second)!.Lots));
        h.Run(StockOut(Dec(8), Plant, ILine(Coil1000, 1m, "K-2")));

        var count = h.Run(new PostStockCount(Id(), Dec(9), Plant, Dec(9), [Members.Jaan], "Spot count", [new StockCountLine(Coil1000, 0m, Lot: "K-4")]));

        var cut = Assert.Single(Emitted<StockReservationChanged>(count));
        Assert.Equal((second, "- 23"), (cut.OrderNo, LotsText(cut.Lots)));
        Assert.Equal(6m, ReservationOf(h.Kernel, first)!.Quantity);
    }
}
