using NewDay.Kernel;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// docs/specs/inventory.md, <c>stock.movement-posted</c> and ADR 0032 decision 13: the first-movement flags. INV83b's
/// receipt half (W at MAIN, then at SHOP; P's receipt) is A1; its transfer half waits for <c>stock.post-transfer</c> (A2).
/// </summary>
public sealed class FirstMovementFlagTests
{
    private static StockMovementPosted Movement(ExecutionResult result) => Assert.Single(Emitted<StockMovementPosted>(result));

    [Fact]
    public void INV83b_the_first_receipt_of_an_item_sets_both_flags_its_second_location_only_firstOfStream()
    {
        var kernel = NewKernel();

        var first = Movement(Run(kernel, Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01))));
        Assert.Equal((1L, true, true), (first.Version, first.FirstOfStream, first.FirstOfItem));

        var shop = Movement(Run(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 1m))));
        Assert.Equal((1L, true, false), (shop.Version, shop.FirstOfStream, shop.FirstOfItem));

        var again = Movement(Run(kernel, Receipt(Nov(3), Main, RLine(W, 1m, 1m, A01))));
        Assert.Equal((2L, false, false), (again.Version, again.FirstOfStream, again.FirstOfItem));

        var paint = Movement(Run(kernel, Receipt(Nov(3), Main, RLine(P, 1m, 1m, A01, lot: "L-1"))));
        Assert.Equal((1L, true, true), (paint.Version, paint.FirstOfStream, paint.FirstOfItem));

        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!;
        Assert.Equal(new[] { (P, Main), (W, Main), (W, Shop) }, directory.Entries.Select(e => (e.ItemNo, e.LocationCode)).Order());
    }

    [Fact]
    public void A_document_with_two_lines_of_a_new_item_sets_firstOfItem_once()
    {
        var result = Given().When(Inv21());
        var movement = Movement(result.Executed);
        Assert.Equal((true, true), (movement.FirstOfStream, movement.FirstOfItem));
        Assert.Single(result.Kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!.Entries);
    }

    [Fact]
    public void A_receipt_with_two_items_writes_the_directory_for_both_and_item_moved_for_both()
    {
        var result = Given().When(Receipt(Nov(2), Shop, RLine(W, 1m, 1m), RLine(P, 1m, 1m, lot: "L-1")));
        var movements = Emitted<StockMovementPosted>(result.Executed);
        Assert.Equal(2, movements.Length);
        Assert.All(movements, m => Assert.True(m.FirstOfStream && m.FirstOfItem));
        Assert.NotNull(result.Kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));
        Assert.NotNull(result.Kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, P)));
        Assert.Equal(2, result.Kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!.Entries.Count);
    }

    [Fact]
    public void A_reversal_movement_is_never_a_first()
    {
        var kernel = NewKernel(Inv20());
        var reversal = Movement(Run(kernel, Reverse("ST-1", Nov(3))));
        Assert.Equal((false, false), (reversal.FirstOfStream, reversal.FirstOfItem));
    }
}
