using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>
/// docs/specs/inventory.md INV83b, the transfer half (part A2): a transfer's two movements are in one command, so only
/// the transfer-out may set <c>firstOfItem</c>; the transfer-in into a new stream sets <c>firstOfStream</c> and adds the
/// stream to the directory once. The PostgreSQL run of the same scenario is in <see cref="InventoryA2PostgresTests"/>.
/// </summary>
public sealed class A2FirstMovementFlagTests
{
    [Fact]
    public void INV83b_receipts_then_a_transfer_set_the_first_movement_flags_and_the_directory_gains_each_stream_once()
    {
        var kernel = NewKernel();

        var w = Assert.Single(Emitted<StockMovementPosted>(Run(kernel, Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01)))));
        Assert.Equal((1L, true, true), (w.Version, w.FirstOfStream, w.FirstOfItem));
        var wShop = Assert.Single(Emitted<StockMovementPosted>(Run(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 1m)))));
        Assert.Equal((1L, true, false), (wShop.Version, wShop.FirstOfStream, wShop.FirstOfItem));
        var p = Assert.Single(Emitted<StockMovementPosted>(Run(kernel, Receipt(Nov(3), Main, RLine(P, 4m, 2m, A01, lot: "L-1")))));
        Assert.Equal((1L, true, true), (p.Version, p.FirstOfStream, p.FirstOfItem));
        var itemMoved = kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, P));
        Assert.NotNull(itemMoved);
        var itemMovedText = Json(itemMoved);

        var transfer = Run(kernel, Transfer(Nov(3), Main, Shop, TLine(P, 1m, fromBin: A01, lot: "L-1")));

        var @out = MovementOf(transfer, P, Main);
        var @in = MovementOf(transfer, P, Shop);
        Assert.Equal((StockMovementKind.TransferOut, 2L, false, false), (@out.Kind, @out.Version, @out.FirstOfStream, @out.FirstOfItem));
        Assert.Equal((StockMovementKind.TransferIn, 1L, true, false), (@in.Kind, @in.Version, @in.FirstOfStream, @in.FirstOfItem));

        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!;
        Assert.Equal(new[] { (P, Main), (P, Shop), (W, Main), (W, Shop) }, directory.Entries.Select(e => (e.ItemNo, e.LocationCode)).Order());
        Assert.Equal(itemMovedText, Json(kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, P))));

        // A second transfer into the now-known stream sets neither flag and leaves the directory as it is.
        var again = Run(kernel, Transfer(Nov(4), Main, Shop, TLine(P, 1m, fromBin: A01, lot: "L-1")));
        Assert.All(Emitted<StockMovementPosted>(again), m => Assert.False(m.FirstOfStream || m.FirstOfItem));
        Assert.Equal(4, kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!.Entries.Count);
    }

    [Fact]
    public void A_count_surplus_into_a_new_stream_of_a_new_item_sets_both_flags()
    {
        var kernel = NewKernelA2();
        var result = Run(kernel, Count(Nov30, Shop, CLine(W, 2m, unitCost: 5.00m)), AnnaPosts);
        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((1L, true, true), (movement.Version, movement.FirstOfStream, movement.FirstOfItem));
        Assert.NotNull(kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));
    }

    [Fact]
    public void A_bin_move_is_never_a_first()
    {
        var kernel = NewKernel(Inv21());
        var movement = Assert.Single(Emitted<StockMovementPosted>(Run(kernel, Inv54())));
        Assert.Equal((false, false), (movement.FirstOfStream, movement.FirstOfItem));
    }
}
