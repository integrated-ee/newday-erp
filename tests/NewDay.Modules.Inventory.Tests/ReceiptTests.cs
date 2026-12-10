using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §3 Receipts, part A1: INV20–INV31 (and the opening-offset line rule).</summary>
public sealed class ReceiptTests
{
    [Fact]
    public async Task INV20_a_receipt_posts_ST_1_its_movement_row_the_first_movement_rows_and_the_entry()
    {
        var command = Inv20();
        var result = Given().When(command);
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        // The document event in stock-document/{company}:ST-1.
        Assert.Equal(new[] { "ST-1" }, result.Executed.Numbers.Select(n => n.Value));
        var docStream = InventoryStreams.Document(Company, "ST-1");
        Assert.Equal(Company.Value.ToString("D") + ":ST-1", docStream.Key);
        var posted = Assert.IsType<StockReceiptPosted>(Assert.Single(result.Executed.Events, e => e.Stream == docStream).Event);
        Assert.Equal(("ST-1", Main, Nov(2), false), (posted.No, posted.LocationCode, posted.PostingDate, posted.Opening));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((W, 10m, 12.500000m, 125.00m, A01, Adjustment), (line.ItemNo, line.Quantity, line.UnitCost, line.Value, line.Bin, line.OffsetAccount));

        // stock.movement-posted version 1 in stock/{company}:WIDGET:MAIN.
        var stock = InventoryStreams.Stock(Company, W, Main);
        Assert.Equal(Company.Value.ToString("D") + ":WIDGET:MAIN", stock.Key);
        var movement = Assert.IsType<StockMovementPosted>(Assert.Single(result.Executed.Events, e => e.Stream == stock).Event);
        Assert.Equal((W, Main, "ST-1", StockMovementKind.Receipt, Nov(2), 1L, true, true),
            (movement.ItemNo, movement.LocationCode, movement.DocumentNo, movement.Kind, movement.PostingDate, movement.Version, movement.FirstOfStream, movement.FirstOfItem));
        Assert.Equal(1L, kernel.Load(stock).Version);

        // The row stock-movement/{company}:WIDGET:MAIN:1.
        Assert.Equal(Company.Value.ToString("D") + ":WIDGET:MAIN:1", InventoryStreams.Movement(Company, W, Main, 1).Key);
        var row = Movement(kernel, W, Main, 1);
        Assert.NotNull(row);
        Assert.Equal((Nov(2), "ST-1", StockMovementKind.Receipt), (row.PostingDate, row.DocumentNo, row.Kind));
        var rowLine = Assert.Single(row.Lines);
        Assert.Equal((A01, (string?)null, 10m, 125.00m, StockValuation.Stated, Adjustment),
            (rowLine.Bin, rowLine.Lot, rowLine.Quantity, rowLine.Value, rowLine.Valuation, rowLine.OffsetAccount));

        // item-moved is created, and the directory lists WIDGET/MAIN.
        Assert.NotNull(kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));
        var directory = kernel.State<StockDirectoryRow>(InventoryStreams.Directory(Company));
        Assert.NotNull(directory);
        Assert.Equal(new[] { (W, Main) }, directory.Entries.Select(e => (e.ItemNo, e.LocationCode)));

        // Entry ST-1, 2 Nov: 1500 +125.00 (stock WIDGET/MAIN, "ST-1 Widget"), 4000 −125.00 ("ST-1 Kaubad, materjal ja teenused").
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("ST-1", Nov(2)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, 125.00m, W, Main), L(Adjustment, -125.00m));
        var inv = Assert.Single(entry.Lines, l => l.Account == InventoryAccount);
        Assert.Equal(("ST-1 Widget", new StockRef(W, Main), Dimensions.None), (inv.Description, inv.Stock, inv.Dimensions));
        var offset = Assert.Single(entry.Lines, l => l.Account == Adjustment);
        Assert.Equal(("ST-1 Kaubad, materjal ja teenused", (StockRef?)null), (offset.Description, offset.Stock));

        // On hand and position.
        var onHand = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand);
        var oh = Assert.Single(onHand);
        Assert.Equal((W, Main, A01, 10m), (oh.ItemNo, oh.LocationCode, oh.Bin, oh.Quantity));
        var position = Assert.Single(await All<StockPositionRow>(kernel, InventoryReadNames.Position));
        Assert.Equal((W, Main, 10m, 125.00m, (decimal?)12.500000m), (position.ItemNo, position.LocationCode, position.Quantity, position.Value, position.UnitCost));
    }

    [Fact]
    public void INV21_one_document_with_two_lines_is_one_movement_with_two_lines_and_one_offset_line()
    {
        var result = Given().When(Inv21());
        var entry = Assert.Single(result.Executed.JournalEntries);
        AssertLines(entry, L(InventoryAccount, 125.00m, W, Main), L(InventoryAccount, 65.50m, W, Main), L(OpeningBalances, -190.50m));

        Assert.Equal(1L, result.Kernel.Load(InventoryStreams.Stock(Company, W, Main)).Version);
        Assert.Single(Emitted<StockMovementPosted>(result.Executed));
        var row = Movement(result.Kernel, W, Main, 1)!;
        Assert.Equal(new[] { (A01, 10m, 125.00m), (A02, 5m, 65.50m) }, row.Lines.Select(l => (l.Bin!, l.Quantity, l.Value)));

        var stock = Stock(result.Kernel, W, Main)!;
        Assert.Equal((15m, 190.50m), (stock.Quantity, stock.Value));
    }

    [Fact]
    public async Task INV21_the_position_unit_cost_has_6_decimals()
    {
        var kernel = NewKernel(Inv21());
        var position = Assert.Single(await All<StockPositionRow>(kernel, InventoryReadNames.Position, Filter(("itemNo", W))));
        Assert.Equal(12.700000m, position.UnitCost);
    }

    [Fact]
    public void INV22_the_value_is_rounded_at_currency_precision()
    {
        var result = Given().When(Inv22());
        Assert.Equal(10.00m, Assert.Single(Assert.Single(Emitted<StockReceiptPosted>(result.Executed)).Lines).Value);
        AssertLines(Assert.Single(result.Executed.JournalEntries), L(InventoryAccount, 10.00m, W, Shop), L(Adjustment, -10.00m));
    }

    [Fact]
    public void INV23_offset_lines_are_grouped_per_dimension_set_and_inventory_lines_carry_none()
    {
        var result = Given().When(Receipt(Nov(2), Shop,
            RLine(W, 2m, 10m, dimensions: DeptOf("SALES")),
            RLine(P, 3m, 5m, lot: "L-9", dimensions: DeptOf("OPS")),
            RLine(W, 1m, 10m, dimensions: DeptOf("SALES"))));

        var entry = Assert.Single(result.Executed.JournalEntries);
        var offsets = entry.Lines.Where(l => l.Account == Adjustment).ToArray();
        Assert.Equal(2, offsets.Length);
        var sales = DimensionSets.IdOf(DeptOf("SALES"));
        var ops = DimensionSets.IdOf(DeptOf("OPS"));
        Assert.Equal(-30.00m, Assert.Single(offsets, l => l.Dimensions.DimensionSetId == sales).Amount.Amount);
        Assert.Equal(-15.00m, Assert.Single(offsets, l => l.Dimensions.DimensionSetId == ops).Amount.Amount);
        Assert.All(entry.Lines.Where(l => l.Account == InventoryAccount), l => Assert.Equal(Dimensions.None, l.Dimensions));
    }

    [Fact]
    public async Task INV24_a_lot_is_created_with_its_expiry_and_on_hand_shows_it()
    {
        var result = Given().When(Inv24());
        Assert.Equal(new[] { "ST-1" }, result.Executed.Numbers.Select(n => n.Value));
        AssertLines(Assert.Single(result.Executed.JournalEntries), L(InventoryAccount, 84.00m, P, Shop), L(Adjustment, -84.00m));

        var lot = result.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, P, "L-1"));
        Assert.NotNull(lot);
        Assert.Equal(new DateOnly(2027, 6, 30), lot.Expiry);

        var row = Assert.Single(await All<StockOnHandRow>(result.Kernel, InventoryReadNames.OnHand));
        Assert.Equal((P, Shop, (string?)null, "L-1", (DateOnly?)new DateOnly(2027, 6, 30), 20m), (row.ItemNo, row.LocationCode, row.Bin, row.Lot, row.LotExpiry, row.Quantity));
    }

    [Fact]
    public void INV25_a_later_receipt_of_a_lot_may_leave_the_expiry_out_but_not_change_it()
    {
        var kernel = NewKernel(Inv24());

        Run(kernel, Receipt(Nov(3), Shop, RLine(P, 5m, 4.30m, lot: "L-1")));
        Assert.Equal(new DateOnly(2027, 6, 30), kernel.State<StockLotState>(InventoryStreams.Lot(Company, P, "L-1"))!.Expiry);
        Assert.Equal(25m, Bucket(kernel, P, Shop, null, "L-1"));

        var conflict = Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(P, 5m, 4.30m, lot: "L-1", lotExpiry: new DateOnly(2027, 12, 31)))), "stock.lot-expiry-conflict", "lines[0].lotExpiry");
        Assert.Equal("2027-06-30", Arg(conflict, "expiry"));

        Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(P, 5m, 4.30m))), "stock.lot-required", "lines[0].lot");
        Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(W, 5m, 4.30m, lot: "X"))), "stock.lot-not-used", "lines[0].lot");
    }

    [Fact]
    public async Task INV26_serials_live_in_their_own_streams_not_in_the_stock_stream()
    {
        var result = Given().When(Inv26());
        var kernel = result.Kernel;
        Assert.Equal(700.00m, Assert.Single(Assert.Single(Emitted<StockReceiptPosted>(result.Executed)).Lines).Value);

        foreach (var sn in new[] { "SN-1", "SN-2" })
        {
            var serial = Serial(kernel, S, sn);
            Assert.NotNull(serial);
            Assert.Equal((true, (string?)Main, (string?)A02), (serial.InStock, serial.LocationCode, serial.Bin));
        }

        var stock = Stock(kernel, S, Main)!;
        var bucket = Assert.Single(stock.Buckets);
        Assert.Equal((A02, 2m), (bucket.Bin, bucket.Quantity));
        Assert.DoesNotContain("SN-1", Json(stock), StringComparison.Ordinal);

        var rows = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand);
        Assert.Equal(new[] { ("SN-1", 1m), ("SN-2", 1m) }, rows.Select(r => (r.Serial!, r.Quantity)));
        Assert.All(rows, r => Assert.Equal((S, Main, A02), (r.ItemNo, r.LocationCode, r.Bin!)));
    }

    [Fact]
    public void INV27_serial_rules_on_receipts()
    {
        var kernel = NewKernel(Inv26());

        var inStock = Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 1m, 350m, serials: ["SN-1"]))), "stock.serial-in-stock", "lines[0].serials[0]");
        Assert.Equal(("SN-1", Main, A02), (Arg(inStock, "serial"), Arg(inStock, "location"), Arg(inStock, "bin")));

        var mismatch = Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 2m, 350m, serials: ["SN-3"]))), "stock.serial-count-mismatch", "lines[0].serials");
        Assert.Equal((2m, 1m), (NumberArg(mismatch, "quantity"), NumberArg(mismatch, "serials")));

        Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 1.5m, 350m, serials: ["SN-3", "SN-4"]))), "stock.quantity-invalid", "lines[0].quantity");
        Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 2m, 350m, serials: ["SN-4", "SN-4"]))), "stock.serial-duplicate", "lines[0].serials[1]");
        Error(Refuse(kernel, Receipt(Nov(3), Shop, RLine(W, 1m, 10m, serials: ["SN-5"]))), "stock.serials-not-used", "lines[0].serials");

        // The spec names no code for a serial item without serials (open question to the spec author); it is refused on
        // lines[0].serials either way.
        var none = Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 1m, 350m)));
        Assert.Contains(none.Errors, e => e.Field == "lines[0].serials" && e.Code is "stock.serials-required" or "stock.serial-count-mismatch");
    }

    [Fact]
    public void INV27_a_serial_named_on_two_lines_of_one_document_is_a_duplicate()
    {
        var kernel = NewKernel();
        var result = Refuse(kernel, Receipt(Nov(3), Shop, RLine(S, 1m, 350m, serials: ["SN-7"]), RLine(S, 1m, 350m, serials: ["SN-7"])));
        Assert.Contains(result.Errors, e => e.Code == "stock.serial-duplicate" && e.Field == "lines[1].serials[0]");
    }

    [Fact]
    public void INV28_no_lines_and_too_many_lines_are_refused()
    {
        var kernel = NewKernel();
        Error(Refuse(kernel, Receipt(Nov(2), Shop)), "stock.no-lines", "lines");
        Error(Refuse(kernel, Receipt(Nov(2), Shop, [.. Enumerable.Range(0, 501).Select(_ => RLine(W, 1m, 1m))])), "stock.too-many-lines", "lines");
        Run(kernel, Receipt(Nov(2), Shop, [.. Enumerable.Range(0, 500).Select(_ => RLine(W, 1m, 1m))]));
    }

    [Fact]
    public void INV28_every_line_error_of_one_receipt_is_reported_at_once_and_nothing_is_posted()
    {
        var kernel = NewKernel();
        StockReceiptLine Ok(decimal quantity = 1m, decimal? cost = 1m, string? bin = A01, string item = W, string? offset = null, IReadOnlyList<DimensionValueRef>? dims = null) =>
            RLine(item, quantity, cost, bin, offset: offset, dimensions: dims);

        var result = Refuse(kernel, Receipt(Nov(2), Main,
            Ok(quantity: 0m),
            Ok(quantity: -1m),
            Ok(quantity: 1.0000001m),
            Ok(cost: -0.01m),
            Ok(cost: 1.0000001m),
            Ok(cost: null),
            Ok(item: "NOPE"),
            Ok(bin: null),
            Ok(bin: "Z-9"),
            Ok(offset: InventoryAccount),
            Ok(offset: "9999"),
            Ok(dims: [new DimensionValueRef(Dept, "XYZ")])));

        var expected = new[]
        {
            ("stock.quantity-invalid", "lines[0].quantity"),
            ("stock.quantity-invalid", "lines[1].quantity"),
            ("stock.quantity-invalid", "lines[2].quantity"),
            ("stock.unit-cost-invalid", "lines[3].unitCost"),
            ("stock.unit-cost-invalid", "lines[4].unitCost"),
            ("stock.unit-cost-required", "lines[5].unitCost"),
            ("item.not-found", "lines[6].itemNo"),
            ("stock.bin-required", "lines[7].bin"),
            ("bin.not-found", "lines[8].bin"),
            ("stock.offset-is-inventory", "lines[9].offsetAccount"),
            ("account.not-found", "lines[10].offsetAccount"),
            ("dimension.value-not-found", "lines[11].dimensions[0]"),
        };
        Assert.Equal(expected.Order(), result.Errors.Select(e => (e.Code, e.Field!)).Order());
        var bin = Error(result, "bin.not-found");
        Assert.Equal((Main, "Z-9"), (Arg(bin, "location"), Arg(bin, "bin")));
        Assert.Empty(result.Numbers);
    }

    [Fact]
    public void INV28_a_bin_at_a_location_without_bins_and_an_unknown_location_are_refused()
    {
        var kernel = NewKernel();
        Error(Refuse(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 1m, A01))), "stock.bin-not-used", "lines[0].bin");
        Error(Refuse(kernel, Receipt(Nov(2), "NOPE", RLine(W, 1m, 1m))), "location.not-found", "locationCode");
    }

    [Fact]
    public void INV28_a_unit_cost_of_0_is_allowed_and_values_the_line_at_zero_without_a_zero_journal_line()
    {
        var result = Given().When(Receipt(Nov(2), Shop, RLine(W, 2m, 0m), RLine(W, 1m, 5m)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        AssertLines(Assert.Single(result.Executed.JournalEntries), L(InventoryAccount, 5.00m, W, Shop), L(Adjustment, -5.00m));
        Assert.Equal((3m, 5.00m), Position(result.Kernel, W, Shop));
    }

    [Fact]
    public void INV29_no_backdating_before_the_last_movement_same_date_is_fine_and_closed_periods_are_refused()
    {
        var kernel = NewKernel(Inv20());

        var backdated = Error(Refuse(kernel, Receipt(Nov(1), Main, RLine(W, 1m, 1m, A01))), "stock.backdated", "postingDate");
        Assert.Equal((W, Main, "2026-11-02"), (Arg(backdated, "item"), Arg(backdated, "location"), Arg(backdated, "lastDate")));

        Run(kernel, Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01)));
        Error(Refuse(kernel, Receipt(Oct31, Shop, RLine(W, 1m, 1m))), "period.closed", "postingDate");
    }

    [Fact]
    public void INV29_backdating_is_per_stream_another_location_may_post_earlier()
    {
        var kernel = NewKernel(Receipt(Nov(5), Main, RLine(W, 1m, 1m, A01)));
        Run(kernel, Receipt(Nov(2), Shop, RLine(W, 1m, 1m)));
        Assert.Equal(1m, Position(kernel, W, Shop).Quantity);
    }

    [Fact]
    public void INV30_simulating_a_receipt_shows_everything_writes_nothing_and_the_next_real_document_is_ST_1()
    {
        var kernel = NewKernel();
        var command = Inv20();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.False(simulated.Committed);
        Assert.Equal(new[] { "ST-1" }, simulated.Numbers.Select(n => n.Value));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(0L, kernel.LastSequence(Company, Series));
        Assert.Null(Stock(kernel, W, Main));
        Assert.Null(Movement(kernel, W, Main, 1));
        Assert.Null(kernel.State<ItemMovedRow>(InventoryStreams.ItemMoved(Company, W)));

        var executed = Run(kernel, command);
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        Assert.Equal(Json(simulated.JournalEntries), Json(executed.JournalEntries));
        Assert.Equal(new[] { "ST-1" }, executed.Numbers.Select(n => n.Value));
    }

    [Fact]
    public void INV31_a_retry_with_the_same_command_id_is_a_duplicate()
    {
        var kernel = NewKernel();
        var command = Inv20();
        Run(kernel, command);
        var retry = Run(kernel, command);

        Assert.True(retry.Duplicate);
        Assert.Single(Entries(kernel, "ST-1"));
        Assert.Equal(1L, kernel.Load(InventoryStreams.Stock(Company, W, Main)).Version);
        Assert.Equal(1L, kernel.LastSequence(Company, Series));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
    }

    [Fact]
    public void An_opening_receipt_line_may_not_name_an_offset()
    {
        var kernel = NewKernel();
        Error(Refuse(kernel, OpeningReceipt(Nov(2), Main, RLine(W, 1m, 1m, A01, offset: OpeningBalances))), "stock.opening-offset", "lines[0].offsetAccount");
    }

    [Fact]
    public async Task An_opening_receipt_without_a_legacy_balance_leaves_a_negative_unreferenced_balance_and_the_warning_shows_it()
    {
        var kernel = NewKernel(OpeningReceipt(Nov(2), Main, RLine(W, 2m, 10m, A01)));
        AssertLines(Assert.Single(Entries(kernel, "ST-1")).Entry, L(InventoryAccount, 20.00m, W, Main), L(InventoryAccount, -20.00m));

        var view = await View<InventoryPostingSetupView>(kernel, InventoryReadNames.PostingSetup, Goods);
        Assert.Equal(-20.00m, view.UnreferencedBalance);
        Assert.Equal(-20.00m, NumberArg(Assert.Single(view.Warnings, w => w.Code == "inventory.unreferenced-balance"), "balance"));
    }

    [Fact]
    public void A_receipt_of_a_serial_item_at_a_bin_location_without_a_bin_is_refused()
    {
        var kernel = NewKernel();
        Error(Refuse(kernel, Receipt(Nov(2), Main, RLine(S, 1m, 1m, serials: ["SN-1"]))), "stock.bin-required", "lines[0].bin");
    }
}
