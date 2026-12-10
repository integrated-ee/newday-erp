using NewDay.Kernel;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>docs/specs/inventory.md §5 Transfers, part A2: INV50–INV53, and the line, date and location rules a transfer implies.</summary>
public sealed class TransferTests
{
    [Fact]
    public void INV50_a_transfer_moves_quantity_and_exactly_the_outbound_value_between_two_stock_streams()
    {
        var result = Given(Inv21()).When(Inv50());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        // ST-2, stock.transfer-posted in the document's stream.
        Assert.Equal(new[] { "ST-2" }, result.Executed.Numbers.Select(n => n.Value));
        var posted = Assert.IsType<StockTransferPosted>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Document(Company, "ST-2")).Event);
        Assert.Equal(("ST-2", Nov(5), Main, Shop), (posted.No, posted.PostingDate, posted.FromLocationCode, posted.ToLocationCode));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((W, 3m, 38.10m, (string?)A01, (string?)null), (line.ItemNo, line.Quantity, line.Value, line.FromBin, line.ToBin));

        // W/MAIN version 2 (transfer-out), W/SHOP version 1 (transfer-in); only the transfer-out could set firstOfItem.
        var main = MovementOf(result.Executed, W, Main);
        var shop = MovementOf(result.Executed, W, Shop);
        Assert.Equal((StockMovementKind.TransferOut, 2L, false, false, "ST-2"), (main.Kind, main.Version, main.FirstOfStream, main.FirstOfItem, main.DocumentNo));
        Assert.Equal((StockMovementKind.TransferIn, 1L, true, false, "ST-2"), (shop.Kind, shop.Version, shop.FirstOfStream, shop.FirstOfItem, shop.DocumentNo));

        // The rows: −3 / −38.10 outbound, paired with SHOP:1 line 1; +3 / +38.10 follows MAIN:2 line 1.
        var outRow = Movement(kernel, W, Main, 2)!;
        Assert.Equal(StockMovementKind.TransferOut, outRow.Kind);
        var outLine = Assert.Single(outRow.Lines);
        Assert.Equal(((string?)A01, -3m, -38.10m, StockValuation.Outbound), (outLine.Bin, outLine.Quantity, outLine.Value, outLine.Valuation));
        Assert.Equal(new StockLineRef(W, Shop, 1, 1), outLine.Paired);

        var inRow = Movement(kernel, W, Shop, 1)!;
        Assert.Equal(StockMovementKind.TransferIn, inRow.Kind);
        var inLine = Assert.Single(inRow.Lines);
        Assert.Equal(((string?)null, 3m, 38.10m, StockValuation.Follows), (inLine.Bin, inLine.Quantity, inLine.Value, inLine.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), inLine.Paired);

        // Entry ST-2: 1500 +38.10 (WIDGET/SHOP), 1500 −38.10 (WIDGET/MAIN); no offset line, texts "ST-2 Widget".
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("ST-2", Nov(5)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, 38.10m, W, Shop), L(InventoryAccount, -38.10m, W, Main));
        Assert.All(entry.Lines, l => Assert.Equal(("ST-2 Widget", Dimensions.None), (l.Description, l.Dimensions)));

        Assert.Equal((12m, 152.40m), Position(kernel, W, Main));
        Assert.Equal((3m, 38.10m), Position(kernel, W, Shop));
        Assert.Equal((7m, 5m, 3m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02), Bucket(kernel, W, Shop, null)));
        Assert.Equal((152.40m, 38.10m), (StockBalance(kernel, W, Main), StockBalance(kernel, W, Shop)));

        // The directory gains W/SHOP.
        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company))!;
        Assert.Equal(new[] { (W, Main), (W, Shop) }, directory.Entries.Select(e => (e.ItemNo, e.LocationCode)).Order());
    }

    [Fact]
    public void A_transfer_of_everything_takes_exactly_V_and_leaves_nothing_at_the_source()
    {
        // Line 2 takes the last unit: exactly what is left (190.50 − 127.00 = 63.50), and the destination gets both values.
        var kernel = NewKernel(Inv21());
        var result = Run(kernel, Transfer(Nov(5), Main, Shop, TLine(W, 10m, fromBin: A01), TLine(W, 5m, fromBin: A02)));

        Assert.Equal(new[] { 127.00m, 63.50m }, Assert.Single(Emitted<StockTransferPosted>(result)).Lines.Select(l => l.Value));
        AssertLines(Assert.Single(result.JournalEntries),
            L(InventoryAccount, 127.00m, W, Shop), L(InventoryAccount, 63.50m, W, Shop), L(InventoryAccount, -127.00m, W, Main), L(InventoryAccount, -63.50m, W, Main));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Main));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Shop));

        // One movement per stream, one line per document line, each in-line paired with its out-line.
        Assert.Equal(new[] { (A01, -10m, -127.00m), (A02, -5m, -63.50m) }, Movement(kernel, W, Main, 2)!.Lines.Select(l => (l.Bin!, l.Quantity, l.Value)));
        Assert.Equal(new[] { new StockLineRef(W, Main, 2, 1), new StockLineRef(W, Main, 2, 2) }, Movement(kernel, W, Shop, 1)!.Lines.Select(l => l.Paired));
        Assert.Equal(new[] { new StockLineRef(W, Shop, 1, 1), new StockLineRef(W, Shop, 1, 2) }, Movement(kernel, W, Main, 2)!.Lines.Select(l => l.Paired));
    }

    [Fact]
    public void A_transfer_rounds_its_outbound_value_away_from_zero_and_the_inbound_takes_the_same_cents()
    {
        // SHOP: W 3 for 10.00. One unit out is round(3.333…) = 3.33; MAIN receives 3.33, SHOP keeps 6.67.
        var kernel = NewKernel(Inv22());
        Run(kernel, Transfer(Nov(3), Shop, Main, TLine(W, 1m, toBin: A01)));
        Assert.Equal((2m, 6.67m), Position(kernel, W, Shop));
        Assert.Equal((1m, 3.33m), Position(kernel, W, Main));

        // round(6.67 / 2) = round(3.335) = 3.34, away from zero.
        var second = Run(kernel, Transfer(Nov(3), Shop, Main, TLine(W, 1m, toBin: A02)));
        Assert.Equal(3.34m, Assert.Single(Assert.Single(Emitted<StockTransferPosted>(second)).Lines).Value);
        Assert.Equal((2m, 6.67m), Position(kernel, W, Main));
    }

    // --- INV51 -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("same-location", "stock.same-location", "toLocationCode")]
    [InlineData("to-bin-at-shop", "stock.bin-not-used", "lines[0].toBin")]
    [InlineData("no-to-bin-at-main", "stock.bin-required", "lines[0].toBin")]
    [InlineData("too-many", "stock.insufficient", "lines[0].quantity")]
    [InlineData("unknown-to", "location.not-found", "toLocationCode")]
    public void INV51_transfer_refusals_post_nothing(string @case, string code, string field)
    {
        var kernel = NewKernel(Inv21());
        var command = @case switch
        {
            "same-location" => Transfer(Nov(5), Main, Main, TLine(W, 1m, fromBin: A01, toBin: A02)),
            "to-bin-at-shop" => Transfer(Nov(5), Main, Shop, TLine(W, 1m, fromBin: A01, toBin: A01)),
            "no-to-bin-at-main" => Transfer(Nov(5), Shop, Main, TLine(W, 1m)),
            "too-many" => Transfer(Nov(5), Main, Shop, TLine(W, 16m, fromBin: A01)),
            _ => Transfer(Nov(5), Main, "NOPE", TLine(W, 1m, fromBin: A01)),
        };

        Error(Refuse(kernel, command), code, field);
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal((0m, 0m), Position(kernel, W, Shop));
    }

    [Fact]
    public void INV51_a_transfer_beyond_the_source_bucket_names_it_and_what_is_available()
    {
        var kernel = NewKernel(Inv21());
        var error = Error(Refuse(kernel, Transfer(Nov(5), Main, Shop, TLine(W, 16m, fromBin: A01))), "stock.insufficient", "lines[0].quantity");
        Assert.Equal((W, Main, A01), (Arg(error, "item"), Arg(error, "location"), Arg(error, "bin")));
        Assert.Equal((10m, 16m), (NumberArg(error, "available"), NumberArg(error, "requested")));

        // Lines of one transfer against the same bucket add up.
        var two = Error(Refuse(kernel, Transfer(Nov(5), Main, Shop, TLine(W, 6m, fromBin: A01), TLine(W, 5m, fromBin: A01))), "stock.insufficient", "lines[1].quantity");
        Assert.Equal((4m, 5m), (NumberArg(two, "available"), NumberArg(two, "requested")));
    }

    [Theory]
    [InlineData("no-from-bin-at-main", "stock.bin-required", "lines[0].fromBin")]
    [InlineData("from-bin-at-shop", "stock.bin-not-used", "lines[0].fromBin")]
    [InlineData("unknown-to-bin", "bin.not-found", "lines[0].toBin")]
    [InlineData("unknown-from", "location.not-found", "fromLocationCode")]
    [InlineData("unknown-item", "item.not-found", "lines[0].itemNo")]
    [InlineData("quantity-zero", "stock.quantity-invalid", "lines[0].quantity")]
    [InlineData("quantity-seven-decimals", "stock.quantity-invalid", "lines[0].quantity")]
    [InlineData("no-lines", "stock.no-lines", "lines")]
    [InlineData("lot-on-plain-item", "stock.lot-not-used", "lines[0].lot")]
    [InlineData("serials-on-plain-item", "stock.serials-not-used", "lines[0].serials")]
    public void Transfer_line_rules_follow_the_receipt_and_issue_rules(string @case, string code, string field)
    {
        var kernel = NewKernel(Inv21(), Inv22());
        var command = @case switch
        {
            "no-from-bin-at-main" => Transfer(Nov(5), Main, Shop, TLine(W, 1m)),
            "from-bin-at-shop" => Transfer(Nov(5), Shop, Main, TLine(W, 1m, fromBin: A01, toBin: A01)),
            "unknown-to-bin" => Transfer(Nov(5), Shop, Main, TLine(W, 1m, toBin: "Z-9")),
            "unknown-from" => Transfer(Nov(5), "NOPE", Shop, TLine(W, 1m)),
            "unknown-item" => Transfer(Nov(5), Main, Shop, TLine("NOPE", 1m, fromBin: A01)),
            "quantity-zero" => Transfer(Nov(5), Main, Shop, TLine(W, 0m, fromBin: A01)),
            "quantity-seven-decimals" => Transfer(Nov(5), Main, Shop, TLine(W, 1.0000001m, fromBin: A01)),
            "no-lines" => Transfer(Nov(5), Main, Shop),
            "lot-on-plain-item" => Transfer(Nov(5), Main, Shop, TLine(W, 1m, fromBin: A01, lot: "L-1")),
            _ => Transfer(Nov(5), Main, Shop, TLine(W, 1m, fromBin: A01, serials: ["SN-1"])),
        };

        Error(Refuse(kernel, command), code, field);
    }

    [Fact]
    public void A_transfer_into_a_blocked_bin_or_location_is_refused_and_a_blocked_source_bin_can_still_send()
    {
        var kernel = NewKernel(Inv21(), Inv22(), new UpdateLocation(Id(), Main, BlockBins: [A02]));
        Error(Refuse(kernel, Transfer(Nov(5), Shop, Main, TLine(W, 1m, toBin: A02))), "bin.blocked", "lines[0].toBin");

        // Stock can leave a blocked bin.
        Run(kernel, Transfer(Nov(5), Main, Shop, TLine(W, 1m, fromBin: A02)));

        Run(kernel, new UpdateLocation(Id(), Shop, Blocked: true));
        Error(Refuse(kernel, Transfer(Nov(6), Main, Shop, TLine(W, 1m, fromBin: A01))), "location.blocked", "toLocationCode");
        Error(Refuse(kernel, Transfer(Nov(6), Shop, Main, TLine(W, 1m, toBin: A01))), "location.blocked", "fromLocationCode");
    }

    [Fact]
    public void A_blocked_item_cannot_be_transferred()
    {
        var kernel = NewKernel(Inv21(), new UpdateItem(Id(), W, Blocked: true));
        Error(Refuse(kernel, Inv50()), "item.blocked", "lines[0].itemNo");
    }

    [Fact]
    public void A_transfer_is_not_dated_before_the_latest_movement_of_either_stream()
    {
        // MAIN last moved 2 Nov, SHOP on 6 Nov: a transfer dated 5 Nov is backdated on the destination.
        var kernel = NewKernel(Inv21(), Receipt(Nov(6), Shop, RLine(W, 1m, 1m)));
        var error = Error(Refuse(kernel, Inv50()), "stock.backdated", "postingDate");
        Assert.Equal((W, Shop, "2026-11-06"), (Arg(error, "item"), Arg(error, "location"), Arg(error, "lastDate")));

        Run(kernel, Transfer(Nov(6), Main, Shop, TLine(W, 3m, fromBin: A01)));
    }

    [Fact]
    public void A_transfer_into_a_closed_period_is_refused()
    {
        // Part B (#141): November closes once its stock is costed (the close blocks on cost.pending).
        var kernel = NewKernel(Inv21(), new AdjustCost(Id(), W, Main), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));
        Error(Refuse(kernel, Transfer(Nov(30), Main, Shop, TLine(W, 1m, fromBin: A01))), "period.closed", "postingDate");
    }

    // --- INV52, INV53 ------------------------------------------------------------------------------------------------

    [Fact]
    public void INV52_a_serial_transfer_moves_the_serial_and_its_value_and_a_serial_that_is_not_there_is_refused()
    {
        var kernel = NewKernel(Inv26());

        Run(kernel, Transfer(Nov(3), Main, Shop, TLine(S, 1m, fromBin: A02, serials: ["SN-2"])));

        var sn2 = Serial(kernel, S, "SN-2")!;
        Assert.Equal((true, (string?)Shop, (string?)null), (sn2.InStock, sn2.LocationCode, sn2.Bin));
        var sn1 = Serial(kernel, S, "SN-1")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (sn1.InStock, sn1.LocationCode, sn1.Bin));
        Assert.Equal(-350.00m, Assert.Single(Movement(kernel, S, Main, 2)!.Lines).Value);
        Assert.Equal(350.00m, Assert.Single(Movement(kernel, S, Shop, 1)!.Lines).Value);
        Assert.Equal((1m, 350.00m), Position(kernel, S, Main));
        Assert.Equal((1m, 350.00m), Position(kernel, S, Shop));
        Assert.Equal(new[] { "SN-2" }, Assert.Single(Movement(kernel, S, Shop, 1)!.Lines).Serials ?? []);

        var again = Error(Refuse(kernel, Transfer(Nov(4), Main, Shop, TLine(S, 1m, fromBin: A02, serials: ["SN-2"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
        Assert.Equal(("SN-2", Shop), (Arg(again, "serial"), Arg(again, "location")));

        var wrongBin = Error(Refuse(kernel, Transfer(Nov(4), Main, Shop, TLine(S, 1m, fromBin: A01, serials: ["SN-1"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
        Assert.Equal(("SN-1", Main, A02), (Arg(wrongBin, "serial"), Arg(wrongBin, "location"), Arg(wrongBin, "bin")));
    }

    [Fact]
    public void A_serial_transfer_needs_one_serial_per_unit_and_whole_quantities()
    {
        var kernel = NewKernel(Inv26());
        Error(Refuse(kernel, Transfer(Nov(3), Main, Shop, TLine(S, 1m, fromBin: A02))), "stock.serial-count-mismatch", "lines[0].serials");
        Error(Refuse(kernel, Transfer(Nov(3), Main, Shop, TLine(S, 2m, fromBin: A02, serials: ["SN-1"]))), "stock.serial-count-mismatch", "lines[0].serials");
        Error(Refuse(kernel, Transfer(Nov(3), Main, Shop, TLine(S, 1.5m, fromBin: A02, serials: ["SN-1"]))), "stock.quantity-invalid", "lines[0].quantity");
        Error(Refuse(kernel, Transfer(Nov(3), Main, Shop, TLine(S, 1m, fromBin: A02, serials: ["SN-1"]), TLine(S, 1m, fromBin: A02, serials: ["SN-1"]))), "stock.serial-duplicate");
    }

    [Fact]
    public async Task INV53_a_lot_transfer_keeps_the_lot_and_its_expiry_and_needs_the_lot()
    {
        var kernel = NewKernel(Inv24());

        var result = Run(kernel, Transfer(Nov(3), Shop, Main, TLine(P, 5m, toBin: A01, lot: "L-1")));

        Assert.Equal(5m, Bucket(kernel, P, Main, A01, "L-1"));
        Assert.Equal(15m, Bucket(kernel, P, Shop, null, "L-1"));
        Assert.Equal(21.00m, Assert.Single(Assert.Single(Emitted<StockTransferPosted>(result)).Lines).Value);
        Assert.Equal((5m, 21.00m), Position(kernel, P, Main));
        Assert.Equal(new DateOnly(2027, 6, 30), kernel.State<StockLotState>(InventoryStreams.Lot(Company, P, "L-1"))!.Expiry);

        var onHand = Assert.Single(await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("itemNo", P), ("locationCode", Main))));
        Assert.Equal(((string?)A01, (string?)"L-1", (DateOnly?)new DateOnly(2027, 6, 30), 5m), (onHand.Bin, onHand.Lot, onHand.LotExpiry, onHand.Quantity));

        Error(Refuse(kernel, Transfer(Nov(4), Shop, Main, TLine(P, 5m, toBin: A01))), "stock.lot-required", "lines[0].lot");
    }
}
