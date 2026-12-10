using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>docs/specs/inventory.md §9 Read models, part A2: INV92, and the A2 documents on the document record and list.</summary>
public sealed class A2ReadModelTests
{
    /// <summary>INV21, INV35, then a transfer like INV50 as ST-3: round(139.70 × 3 / 11) = 38.10.</summary>
    private static InMemoryKernel Inv92Kernel() => NewKernel(Inv21(), Inv35(), Transfer(Nov(5), Main, Shop, TLine(W, 3m, fromBin: A01)));

    [Fact]
    public async Task INV92_the_stock_ledger_lists_both_halves_of_a_transfer_newest_first()
    {
        var kernel = Inv92Kernel();

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("itemNo", W)));

        Assert.Equal(
            new (string, StockMovementKind, string, string?, decimal, decimal)[]
            {
                ("ST-3", StockMovementKind.TransferIn, Shop, null, 3m, 38.10m),
                ("ST-3", StockMovementKind.TransferOut, Main, A01, -3m, -38.10m),
                ("ST-2", StockMovementKind.Issue, Main, A01, -4m, -50.80m),
                ("ST-1", StockMovementKind.Receipt, Main, A02, 5m, 65.50m),
                ("ST-1", StockMovementKind.Receipt, Main, A01, 10m, 125.00m),
            },
            rows.Select(r => (r.DocumentNo, r.Kind, r.LocationCode, r.Bin, r.Quantity, r.Value)));
        Assert.Equal(new long[] { 1, 3, 2, 1, 1 }, rows.Select(r => r.Version));

        var st1 = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-1")));
        Assert.Equal(new[] { (A02, 5m), (A01, 10m) }, st1.Select(r => (r.Bin!, r.Quantity)));

        var shop = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("itemNo", W), ("locationCode", Shop)));
        Assert.Equal(StockMovementKind.TransferIn, Assert.Single(shop).Kind);
    }

    [Fact]
    public async Task A_transfer_shows_on_the_position_on_hand_and_document_reads()
    {
        var kernel = Inv92Kernel();

        var positions = await All<StockPositionRow>(kernel, InventoryReadNames.Position, Filter(("itemNo", W)));
        Assert.Equal(
            new[] { (Main, 8m, 101.60m, (decimal?)12.700000m), (Shop, 3m, 38.10m, (decimal?)12.700000m) },
            positions.Select(r => (r.LocationCode, r.Quantity, r.Value, r.UnitCost)).OrderBy(r => r.LocationCode, StringComparer.Ordinal));

        var onHand = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("itemNo", W)));
        Assert.Equal(new[] { (Main, (string?)A01, 3m), (Main, (string?)A02, 5m), (Shop, (string?)null, 3m) }, onHand.Select(r => (r.LocationCode, r.Bin, r.Quantity)));

        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-3");
        Assert.Equal(("ST-3", StockDocumentKind.Transfer, Nov(5), (string?)Main, (string?)Shop), (view.No, view.Kind, view.PostingDate, view.LocationCode, view.ToLocationCode));
        var line = Assert.Single(view.Lines);
        Assert.Equal((W, 3m, 38.10m), (line.ItemNo, line.Quantity, line.Value));

        var transfers = await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("kind", "transfer")));
        Assert.Equal(new[] { "ST-3" }, transfers.Select(r => r.No));
    }

    [Fact]
    public async Task Bin_moves_and_counts_are_listed_by_kind()
    {
        var kernel = NewKernelA2(Inv21(), Inv54(), Count(Nov30, Main, CLine(W, 5m, A01)));

        Assert.Equal(new[] { "ST-2" }, (await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("kind", "bin-move")))).Select(r => r.No));
        Assert.Equal(new[] { "ST-3" }, (await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList, Filter(("kind", "count")))).Select(r => r.No));
        Assert.Equal(new[] { "ST-3", "ST-2", "ST-1" }, (await All<StockDocumentListRow>(kernel, InventoryReadNames.StockDocumentList)).Select(r => r.No));

        var move = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-2");
        Assert.Equal((StockDocumentKind.BinMove, (string?)Main), (move.Kind, move.LocationCode));
    }

    [Fact]
    public async Task The_stock_ledger_shows_a_reversal_of_a_transfer_as_reversal_rows_in_both_streams()
    {
        var kernel = NewKernel(Inv21(), Inv50(), Reverse("ST-2", Nov(6)));

        var rows = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-2")));

        Assert.Equal(
            new[] { (StockMovementKind.TransferOut, Main, -3m, -38.10m), (StockMovementKind.TransferIn, Shop, 3m, 38.10m), (StockMovementKind.Reversal, Main, 3m, 38.10m), (StockMovementKind.Reversal, Shop, -3m, -38.10m) },
            rows.Select(r => (r.Kind, r.LocationCode, r.Quantity, r.Value)).OrderBy(r => r.Kind).ThenBy(r => r.LocationCode, StringComparer.Ordinal));
        Assert.Equal(Nov(6), rows[0].PostingDate);
    }
}
