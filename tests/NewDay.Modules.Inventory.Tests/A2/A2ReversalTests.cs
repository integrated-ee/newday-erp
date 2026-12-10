using NewDay.Kernel;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>docs/specs/inventory.md §7 Reversal, part A2: INV75–INV78 (transfers, bin moves and counts reversed).</summary>
public sealed class A2ReversalTests
{
    [Fact]
    public void INV75_a_transfer_is_reversed_as_the_transfer_back_at_the_same_value()
    {
        var kernel = NewKernel(Inv21(), Inv50());

        var result = Run(kernel, Reverse("ST-2", Nov(6)));

        var reversed = Assert.IsType<StockDocumentReversed>(Assert.Single(result.Events, e => e.Stream == InventoryStreams.Document(Company, "ST-2")).Event);
        Assert.Equal(("ST-2", Nov(6)), (reversed.No, reversed.PostingDate));
        Assert.Empty(result.Numbers);
        Assert.Equal(2L, kernel.LastSequence(Company, Series));

        var shop = MovementOf(result, W, Shop);
        var main = MovementOf(result, W, Main);
        Assert.Equal((StockMovementKind.Reversal, 2L, "ST-2"), (shop.Kind, shop.Version, shop.DocumentNo));
        Assert.Equal((StockMovementKind.Reversal, 3L, "ST-2"), (main.Kind, main.Version, main.DocumentNo));
        Assert.Equal((false, false, false, false), (shop.FirstOfStream, shop.FirstOfItem, main.FirstOfStream, main.FirstOfItem));

        // SHOP −3 fixed to its transfer-in; MAIN A-01 +3 follows the SHOP reversal line. Values 38.10.
        var shopLine = Assert.Single(Movement(kernel, W, Shop, 2)!.Lines);
        Assert.Equal(((string?)null, -3m, -38.10m, StockValuation.Fixed), (shopLine.Bin, shopLine.Quantity, shopLine.Value, shopLine.Valuation));
        Assert.Equal(new StockLineRef(W, Shop, 1, 1), shopLine.Paired);
        var mainLine = Assert.Single(Movement(kernel, W, Main, 3)!.Lines);
        Assert.Equal(((string?)A01, 3m, 38.10m, StockValuation.Follows), (mainLine.Bin, mainLine.Quantity, mainLine.Value, mainLine.Valuation));
        Assert.Equal(new StockLineRef(W, Shop, 2, 1), mainLine.Paired);

        // Entry ST-2 dated 6 Nov: 1500 +38.10 (W/MAIN), 1500 −38.10 (W/SHOP).
        var entries = Entries(kernel, "ST-2");
        Assert.Equal(2, entries.Length);
        Assert.Equal(Nov(6), entries[1].Entry.PostingDate);
        AssertLines(entries[1].Entry, L(InventoryAccount, 38.10m, W, Main), L(InventoryAccount, -38.10m, W, Shop));

        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Shop));
        Assert.Equal((10m, 5m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Equal((190.50m, 0.00m), (StockBalance(kernel, W, Main), StockBalance(kernel, W, Shop)));
    }

    [Fact]
    public void INV75_a_transfer_whose_units_left_the_destination_cannot_be_reversed()
    {
        var kernel = NewKernel(Inv21(), Inv50(), Issue(Nov(6), Shop, ILine(W, 1m)));
        var error = Error(Refuse(kernel, Reverse("ST-2", Nov(7))), "stock.insufficient", "documentNo");
        Assert.Equal((Shop, 2m, 3m), (Arg(error, "location"), NumberArg(error, "available"), NumberArg(error, "requested")));
    }

    [Fact]
    public void A_transfer_reversal_after_the_source_average_changed_still_moves_the_transferred_value_back()
    {
        // MAIN receives more at another cost after the transfer; reversing still sends 38.10 back, so value is conserved.
        var kernel = NewKernel(Inv21(), Inv50(), Receipt(Nov(6), Main, RLine(W, 1m, 50.00m, A01)));
        Run(kernel, Reverse("ST-2", Nov(7)));
        Assert.Equal((16m, 240.50m), Position(kernel, W, Main));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Shop));
        AssertLines(Entries(kernel, "ST-2")[1].Entry, L(InventoryAccount, 38.10m, W, Main), L(InventoryAccount, -38.10m, W, Shop));
    }

    [Fact]
    public void A_serial_transfer_reversal_brings_the_serial_back_to_its_bin()
    {
        var kernel = NewKernel(Inv26(), Transfer(Nov(3), Main, Shop, TLine(S, 1m, fromBin: A02, serials: ["SN-2"])));
        Run(kernel, Reverse("ST-2", Nov(4)));
        var sn2 = Serial(kernel, S, "SN-2")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (sn2.InStock, sn2.LocationCode, sn2.Bin));
        Assert.Equal((2m, 700.00m), Position(kernel, S, Main));
        Assert.Equal((0m, 0.00m), Position(kernel, S, Shop));
    }

    [Fact]
    public void INV76_a_bin_move_is_reversed_as_the_move_back_with_no_entry()
    {
        var kernel = NewKernel(Inv21(), Inv54());
        var journal = kernel.Journal.Count;

        var result = Run(kernel, Reverse("ST-2", Nov(6)));

        Assert.Empty(result.JournalEntries);
        Assert.Empty(Entries(kernel, "ST-2"));
        Assert.Equal(journal, kernel.Journal.Count);
        var movement = MovementOf(result, W, Main);
        Assert.Equal((StockMovementKind.Reversal, 3L), (movement.Kind, movement.Version));
        Assert.Equal(new[] { (A02, -4m, 0.00m), (A01, 4m, 0.00m) }, Movement(kernel, W, Main, 3)!.Lines.Select(l => (l.Bin!, l.Quantity, l.Value)).OrderBy(l => l.Item2));
        Assert.Equal((10m, 5m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal(Nov(6), kernel.State<StockDocumentState>(InventoryStreams.Document(Company, "ST-2"))!.ReversedOn);
    }

    [Fact]
    public void INV76_a_bin_move_whose_units_left_the_destination_bin_cannot_be_reversed()
    {
        var kernel = NewKernel(Inv21(), Inv54(), Issue(Nov(6), Main, ILine(W, 6m, A02)));
        var error = Error(Refuse(kernel, Reverse("ST-2", Nov(7))), "stock.insufficient", "documentNo");
        Assert.Equal((A02, 3m, 4m), (Arg(error, "bin"), NumberArg(error, "available"), NumberArg(error, "requested")));
    }

    [Fact]
    public async Task INV77_a_count_is_reversed_as_the_opposite_of_each_difference()
    {
        var kernel = NewKernelA2(Inv21(), Inv35(), Inv60());
        var adjustmentBefore = Balance(kernel, Adjustment) - Assert.Single(Entries(kernel, "ST-3")).Entry.Lines.Where(l => l.Account == Adjustment).Sum(l => l.Amount.Amount);

        Run(kernel, Reverse("ST-3", Nov30), AnnaPosts);

        // A-01 +1 at 12.70 follows the shortage; A-02 −2 at 25.40 fixed to the surplus, no difference line.
        var lines = Movement(kernel, W, Main, 4)!.Lines;
        Assert.Equal(
            new (string?, decimal, decimal, StockValuation, StockLineRef?)[]
            {
                (A01, 1m, 12.70m, StockValuation.Follows, new StockLineRef(W, Main, 3, 1)),
                (A02, -2m, -25.40m, StockValuation.Fixed, new StockLineRef(W, Main, 3, 2)),
            },
            lines.Select(l => (l.Bin, l.Quantity, l.Value, l.Valuation, l.Paired)).OrderBy(l => l.Bin, StringComparer.Ordinal));

        var reversal = Entries(kernel, "ST-3")[1].Entry;
        AssertLines(reversal, L(InventoryAccount, 12.70m, W, Main), L(InventoryAccount, -25.40m, W, Main), L(Adjustment, 12.70m));
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));
        Assert.Equal((6m, 5m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Equal(adjustmentBefore, Balance(kernel, Adjustment));

        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-3");
        Assert.Equal(Nov30, view.ReversedOn);
    }

    [Fact]
    public void INV77_a_count_surplus_whose_units_left_cannot_be_reversed()
    {
        var kernel = NewKernelA2(Inv21(), Inv35(), Inv60(), Issue(Nov30, Main, ILine(W, 6m, A02)));
        var error = Error(Refuse(kernel, Reverse("ST-3", Nov30), AnnaPosts), "stock.insufficient", "documentNo");
        Assert.Equal((A02, 1m, 2m), (Arg(error, "bin"), NumberArg(error, "available"), NumberArg(error, "requested")));
    }

    [Fact]
    public void A_count_without_differences_can_be_reversed_and_moves_nothing()
    {
        var kernel = NewKernelA2(Inv21(), Inv35(), Count(Nov30, Main, CLine(W, 6m, A01)));
        var result = Run(kernel, Reverse("ST-3", Nov30), AnnaPosts);
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Empty(result.JournalEntries);
        Assert.Equal(Nov30, kernel.State<StockDocumentState>(InventoryStreams.Document(Company, "ST-3"))!.ReversedOn);
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));
    }

    [Fact]
    public void INV78_a_reversal_needs_every_serial_where_the_document_left_it()
    {
        var kernel = NewKernel(
            Inv26(),
            Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"], offset: OtherExpense, dimensions: DeptOf("SALES"))),
            Move(Nov(4), Main, MLine(S, 1m, A02, A01, serials: ["SN-2"])));

        // Reverse ST-2 (the issue of SN-1): SN-1 is back at MAIN A-02.
        Run(kernel, Reverse("ST-2", Nov(5)));
        var sn1 = Serial(kernel, S, "SN-1")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (sn1.InStock, sn1.LocationCode, sn1.Bin));

        // ST-1 received SN-1 and SN-2 into A-02; SN-2 is now in A-01.
        var refused = Refuse(kernel, Reverse("ST-1", Nov(5)));
        Assert.Contains(refused.Errors, e => e.Code == "stock.serial-not-in-stock" && e.Args is { } a && a.TryGetValue("serial", out var sn) && sn == "SN-2");

        // Moving SN-2 back by reversing the bin move (ST-3) makes ST-1's reversal possible.
        Run(kernel, Reverse("ST-3", Nov(5)));
        var sn2 = Serial(kernel, S, "SN-2")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (sn2.InStock, sn2.LocationCode, sn2.Bin));
        Run(kernel, Reverse("ST-1", Nov(5)));
        Assert.False(Serial(kernel, S, "SN-1")!.InStock);
        Assert.False(Serial(kernel, S, "SN-2")!.InStock);
        Assert.Equal((0m, 0.00m), Position(kernel, S, Main));
    }

    [Fact]
    public void A2_documents_are_reversed_once()
    {
        var kernel = NewKernel(Inv21(), Inv50(), Reverse("ST-2", Nov(6)));
        Error(Refuse(kernel, Reverse("ST-2", Nov(7))), "stock.already-reversed", "documentNo");
    }

    [Fact]
    public void A_transfer_reversal_into_a_blocked_location_still_posts()
    {
        // A blocked item or location does not stop a reversal.
        var kernel = NewKernel(Inv21(), Inv50(), new UpdateLocation(Id(), Main, Blocked: true), new UpdateItem(Id(), W, Blocked: true));
        Run(kernel, Reverse("ST-2", Nov(6)));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
    }
}
