using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>docs/specs/inventory.md §5 Bin moves, part A2: INV54–INV56 (INV56 also covers the transfer of INV50).</summary>
public sealed class BinMoveTests
{
    [Fact]
    public async Task INV54_a_bin_move_is_one_movement_with_two_zero_value_lines_and_no_journal_entry()
    {
        var result = Given(Inv21()).When(Inv54());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        var journal = kernel.Journal.Count;

        Assert.Equal(new[] { "ST-2" }, result.Executed.Numbers.Select(n => n.Value));
        var moved = Assert.IsType<StockBinsMoved>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Document(Company, "ST-2")).Event);
        Assert.Equal(("ST-2", Nov(5), Main), (moved.No, moved.PostingDate, moved.LocationCode));
        var line = Assert.Single(moved.Lines);
        Assert.Equal((W, 4m, A01, A02), (line.ItemNo, line.Quantity, line.FromBin, line.ToBin));

        var movement = Assert.Single(Emitted<StockMovementPosted>(result.Executed));
        Assert.Equal((W, Main, 2L, "ST-2", false, false), (movement.ItemNo, movement.LocationCode, movement.Version, movement.DocumentNo, movement.FirstOfStream, movement.FirstOfItem));
        Assert.Equal((StockMovementKind.BinMove, StockMovementKind.BinMove), (movement.Kind, Movement(kernel, W, Main, 2)!.Kind));
        Assert.Equal(
            new (string?, string?, decimal, decimal, StockValuation)[] { (A01, null, -4m, 0.00m, StockValuation.None), (A02, null, 4m, 0.00m, StockValuation.None) },
            RowLines(kernel, W, Main, 2));

        // No journal entry: not in the result, not in the journal under ST-2.
        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(Entries(kernel, "ST-2"));
        Assert.Equal(journal, kernel.Journal.Count);

        Assert.Equal((6m, 9m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal(190.50m, StockBalance(kernel, W, Main));

        var onHand = await All<StockOnHandRow>(kernel, InventoryReadNames.OnHand, Filter(("itemNo", W)));
        Assert.Equal(new[] { ((string?)A01, 6m), ((string?)A02, 9m) }, onHand.Select(r => (r.Bin, r.Quantity)));

        var ledger = await All<StockLedgerRow>(kernel, InventoryReadNames.Ledger, Filter(("documentNo", "ST-2")));
        Assert.Equal(
            new[] { (StockMovementKind.BinMoveOut, A01, -4m, 0.00m), (StockMovementKind.BinMoveIn, A02, 4m, 0.00m) },
            ledger.Select(r => (r.Kind, r.Bin!, r.Quantity, r.Value)).OrderBy(r => r.Item3));
    }

    [Fact]
    public void A_bin_move_of_a_serial_moves_the_serial_and_of_a_lot_keeps_the_lot()
    {
        var kernel = NewKernel(Inv26(), Receipt(Nov(2), Main, RLine(P, 8m, 2.00m, A01, lot: "L-1")));

        Run(kernel, Move(Nov(3), Main, MLine(S, 1m, A02, A01, serials: ["SN-1"]), MLine(P, 3m, A01, A02, lot: "L-1")));

        var sn1 = Serial(kernel, S, "SN-1")!;
        Assert.Equal((true, (string?)Main, (string?)A01), (sn1.InStock, sn1.LocationCode, sn1.Bin));
        Assert.Equal((1m, 1m), (Bucket(kernel, S, Main, A01), Bucket(kernel, S, Main, A02)));
        Assert.Equal((5m, 3m), (Bucket(kernel, P, Main, A01, "L-1"), Bucket(kernel, P, Main, A02, "L-1")));
        Assert.Equal((2m, 700.00m), Position(kernel, S, Main));
        Assert.Equal((8m, 16.00m), Position(kernel, P, Main));
    }

    [Fact]
    public void A_bin_move_is_not_backdated_and_not_into_a_closed_period()
    {
        var kernel = NewKernel(Inv21());
        var error = Error(Refuse(kernel, Move(Nov(1), Main, MLine(W, 1m, A01, A02))), "stock.backdated", "postingDate");
        Assert.Equal("2026-11-02", Arg(error, "lastDate"));

        Run(kernel, new AdjustCost(Id(), W, Main)); // part B (#141): the close blocks on cost.pending
        Run(kernel, new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));
        Error(Refuse(kernel, Move(Nov(30), Main, MLine(W, 1m, A01, A02))), "period.closed", "postingDate");
    }

    // --- INV55 -------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("same-bin", "stock.same-bin", "lines[0].toBin")]
    [InlineData("at-shop", "stock.bin-not-used", "locationCode")]
    [InlineData("too-many", "stock.insufficient", "lines[0].quantity")]
    [InlineData("into-blocked", "bin.blocked", "lines[0].toBin")]
    [InlineData("lot-item-without-lot", "stock.lot-required", "lines[0].lot")]
    [InlineData("serial-not-in-from-bin", "stock.serial-not-in-stock", "lines[0].serials[0]")]
    public void INV55_bin_move_refusals_post_nothing(string @case, string code, string field)
    {
        var kernel = NewKernel(
            Inv21(),
            Inv26(),
            Receipt(Nov(2), Main, RLine(P, 4m, 1.00m, A01, lot: "L-1")),
            new UpdateLocation(Id(), Main, BlockBins: [A02]));
        var command = @case switch
        {
            "same-bin" => Move(Nov(5), Main, MLine(W, 1m, A01, A01)),
            "at-shop" => Move(Nov(5), Shop, MLine(W, 1m, A01, A02)),
            "too-many" => Move(Nov(5), Main, MLine(W, 11m, A01, A02)),
            "into-blocked" => Move(Nov(5), Main, MLine(W, 1m, A01, A02)),
            "lot-item-without-lot" => Move(Nov(5), Main, MLine(P, 1m, A01, A02)),
            _ => Move(Nov(5), Main, MLine(S, 1m, A01, A02, serials: ["SN-1"])),
        };

        var error = Error(Refuse(kernel, command), code, field);
        Assert.Equal((10m, 5m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));

        if (@case == "too-many")
        {
            Assert.Equal((10m, 11m), (NumberArg(error, "available"), NumberArg(error, "requested")));
        }

        if (@case == "serial-not-in-from-bin")
        {
            Assert.Equal(("SN-1", Main, A02), (Arg(error, "serial"), Arg(error, "location"), Arg(error, "bin")));
        }
    }

    [Fact]
    public void INV55_stock_can_leave_a_blocked_bin_by_a_bin_move()
    {
        var kernel = NewKernel(Inv21(), new UpdateLocation(Id(), Main, BlockBins: [A02]));
        Run(kernel, Move(Nov(5), Main, MLine(W, 5m, A02, A01)));
        Assert.Equal((15m, 0m), (Bucket(kernel, W, Main, A01), Bucket(kernel, W, Main, A02)));
    }

    [Fact]
    public void A_bin_move_to_an_unknown_bin_or_at_an_unknown_location_is_refused()
    {
        var kernel = NewKernel(Inv21());
        Error(Refuse(kernel, Move(Nov(5), Main, MLine(W, 1m, A01, "Z-9"))), "bin.not-found", "lines[0].toBin");
        Error(Refuse(kernel, Move(Nov(5), "NOPE", MLine(W, 1m, A01, A02))), "location.not-found", "locationCode");
    }

    // --- INV56 -------------------------------------------------------------------------------------------------------

    public static TheoryData<string> Inv56Cases => new() { "transfer", "bin-move" };

    [Theory]
    [MemberData(nameof(Inv56Cases))]
    public void INV56_simulating_a_transfer_or_bin_move_equals_executing_it_writes_nothing_and_a_retry_is_a_duplicate(string @case)
    {
        var kernel = NewKernel(Inv21());
        Command command = @case == "transfer" ? Inv50() : Inv54();
        var (log, journal) = (kernel.Log.Count, kernel.Journal.Count);
        var states = Json(kernel.Streams().Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal(new[] { "ST-2" }, simulated.Numbers.Select(n => n.Value));
        Assert.Equal((log, journal, 1L), (kernel.Log.Count, kernel.Journal.Count, kernel.LastSequence(Company, Series)));
        Assert.Equal(states, Json(kernel.Streams().Keys.Select(k => k.ToString()).Order(StringComparer.Ordinal)));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal(1L, StreamVersion(kernel, W, Main));

        var executed = Run(kernel, command);
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        Assert.Equal(Json(simulated.JournalEntries), Json(executed.JournalEntries));
        Assert.Equal(Json(simulated.Numbers), Json(executed.Numbers));
        var after = (Position(kernel, W, Main), Position(kernel, W, Shop), kernel.Log.Count, kernel.Journal.Count);

        var retry = Run(kernel, command);
        Assert.True(retry.Duplicate);
        Assert.Equal(after, (Position(kernel, W, Main), Position(kernel, W, Shop), kernel.Log.Count, kernel.Journal.Count));
        Assert.Equal(2L, kernel.LastSequence(Company, Series));
    }
}
