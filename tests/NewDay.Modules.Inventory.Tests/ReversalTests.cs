using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §7 Reversal, part A1: INV70–INV74 and INV79.</summary>
public sealed class ReversalTests
{
    [Fact]
    public void INV70_reversing_a_receipt_keeps_its_number_and_takes_the_value_out()
    {
        var result = Given(Inv20()).When(Reverse("ST-1", Nov(3)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        var reversed = Assert.IsType<StockDocumentReversed>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Document(Company, "ST-1")).Event);
        Assert.Equal(("ST-1", Nov(3)), (reversed.No, reversed.PostingDate));

        var movement = Assert.IsType<StockMovementPosted>(Assert.Single(result.Executed.Events, e => e.Stream == InventoryStreams.Stock(Company, W, Main)).Event);
        Assert.Equal((StockMovementKind.Reversal, 2L, "ST-1", Nov(3)), (movement.Kind, movement.Version, movement.DocumentNo, movement.PostingDate));
        var line = Assert.Single(Movement(kernel, W, Main, 2)!.Lines);
        Assert.Equal((A01, -10m, -125.00m, StockValuation.Fixed), (line.Bin!, line.Quantity, line.Value, line.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 1, 1), line.Paired);

        Assert.Empty(result.Executed.Numbers);
        Assert.Equal(1L, kernel.LastSequence(Company, Series));
        var entries = Entries(kernel, "ST-1");
        Assert.Equal(2, entries.Length);
        Assert.Equal(Nov(3), entries[1].Entry.PostingDate);
        AssertLines(entries[1].Entry, L(InventoryAccount, -125.00m, W, Main), L(Adjustment, 125.00m));

        Assert.Equal((0m, 0.00m), Position(kernel, W, Main));
        Assert.Equal(0.00m, StockBalance(kernel, W, Main));
    }

    [Fact]
    public async Task INV70_the_document_record_shows_reversedOn()
    {
        var kernel = NewKernel(Inv20(), Reverse("ST-1", Nov(3)));
        var view = await View<StockDocumentView>(kernel, InventoryReadNames.StockDocument, "ST-1");
        Assert.Equal(Nov(3), view.ReversedOn);
    }

    [Fact]
    public void INV71_reversing_a_later_receipt_restores_the_state_before_it_to_the_cent()
    {
        var kernel = NewKernel(Receipt(Nov(2), Shop, RLine(W, 5m, 10.00m)), Receipt(Nov(3), Shop, RLine(W, 10m, 12.50m)));
        Assert.Equal((15m, 175.00m), Position(kernel, W, Shop));

        Run(kernel, Reverse("ST-2", Nov(4)));

        AssertLines(Entries(kernel, "ST-2")[1].Entry, L(InventoryAccount, -125.00m, W, Shop), L(Adjustment, 125.00m));
        Assert.Equal((5m, 50.00m), Position(kernel, W, Shop));
        Assert.Equal(-125.00m, Assert.Single(Movement(kernel, W, Shop, 3)!.Lines).Value);
    }

    [Fact]
    public void INV72_a_capped_receipt_reversal_reverses_the_offset_in_full_and_the_adjustment_account_takes_the_difference()
    {
        var kernel = NewKernel(
            Receipt(Nov(2), Shop, RLine(W, 3m, 1.00m)),
            Receipt(Nov(3), Shop, RLine(W, 1m, 100.00m, offset: OpeningBalances)),
            Issue(Nov(4), Shop, ILine(W, 1m)));
        Assert.Equal((3m, 77.25m), Position(kernel, W, Shop));

        Run(kernel, Reverse("ST-2", Nov(5)));

        AssertLines(Entries(kernel, "ST-2")[1].Entry, L(OpeningBalances, 100.00m), L(InventoryAccount, -77.25m, W, Shop), L(Adjustment, -22.75m));
        Assert.Equal((2m, 0.00m), Position(kernel, W, Shop));
        Assert.Equal(0.00m, Balance(kernel, OpeningBalances));
        Assert.Equal(0.00m, StockBalance(kernel, W, Shop));
        var line = Assert.Single(Movement(kernel, W, Shop, 4)!.Lines);
        Assert.Equal((-1m, -77.25m, StockValuation.Fixed), (line.Quantity, line.Value, line.Valuation));
    }

    [Fact]
    public void INV73_reversing_an_issue_brings_the_units_back_at_the_issued_value()
    {
        var kernel = NewKernel(Inv21(), Inv35());

        Run(kernel, Reverse("ST-2", Nov(6)));

        var line = Assert.Single(Movement(kernel, W, Main, 3)!.Lines);
        Assert.Equal((A01, 4m, 50.80m, StockValuation.Follows), (line.Bin!, line.Quantity, line.Value, line.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), line.Paired);
        var reversal = Entries(kernel, "ST-2")[1].Entry;
        Assert.Equal(Nov(6), reversal.PostingDate);
        AssertLines(reversal, L(InventoryAccount, 50.80m, W, Main), L(Adjustment, -50.80m));
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));
        Assert.Equal(10m, Bucket(kernel, W, Main, A01));
    }

    [Fact]
    public void INV73_reversing_an_issue_with_its_own_offset_and_dimension_credits_that_offset()
    {
        var kernel = NewKernel(Inv26(), Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"], offset: OtherExpense, dimensions: DeptOf("SALES"))));
        Run(kernel, Reverse("ST-2", Nov(4)));

        var reversal = Entries(kernel, "ST-2")[1].Entry;
        AssertLines(reversal, L(InventoryAccount, 350.00m, S, Main), L(OtherExpense, -350.00m));
        Assert.Equal(0.00m, Balance(kernel, OtherExpense));
        var serial = Serial(kernel, S, "SN-1")!;
        Assert.Equal((true, (string?)Main, (string?)A02), (serial.InStock, serial.LocationCode, serial.Bin));
    }

    [Fact]
    public void INV74_a_receipt_whose_units_left_its_bin_cannot_be_reversed()
    {
        var kernel = NewKernel(Inv21(), Inv35());
        var error = Error(Refuse(kernel, Reverse("ST-1", Nov(6))), "stock.insufficient", "documentNo");
        Assert.Equal(A01, Arg(error, "bin"));
        Assert.Equal((6m, 10m), (NumberArg(error, "available"), NumberArg(error, "requested")));
    }

    [Fact]
    public void INV74_a_serial_receipt_whose_serial_left_cannot_be_reversed()
    {
        var kernel = NewKernel(Inv26(), Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"])));
        var result = Refuse(kernel, Reverse("ST-1", Nov(4)));
        Assert.Contains(result.Errors, e => e.Code is "stock.serial-not-in-stock" or "stock.insufficient");
    }

    // --- INV79 -------------------------------------------------------------------------------------------------------

    /// <summary>INV70 (ST-1 reversed on 3 Nov), then ST-2: an unreversed W receipt at MAIN on 3 Nov.</summary>
    private static InMemoryKernel Inv79Kernel(params Command[] more) =>
        NewKernel([Inv20(), Reverse("ST-1", Nov(3)), Receipt(Nov(3), Main, RLine(W, 2m, 12.50m, A01)), .. more]);

    [Fact]
    public void INV79_a_document_is_reversed_once() =>
        Error(Refuse(Inv79Kernel(), Reverse("ST-1", Nov(4))), "stock.already-reversed", "documentNo");

    [Fact]
    public void INV79_an_unknown_document_is_refused() =>
        Error(Refuse(Inv79Kernel(), Reverse("ST-99", Nov(4))), "stock.document-not-found", "documentNo");

    [Fact]
    public void INV79_a_reversal_dated_before_its_document_is_refused()
    {
        var result = Refuse(Inv79Kernel(), Reverse("ST-2", Nov(1)));
        Assert.Contains(result.Errors, e => e.Code == "stock.reverse-before-document" && e.Field == "postingDate");
    }

    [Fact]
    public void INV79_a_reversal_dated_before_a_later_movement_of_the_stream_is_backdated()
    {
        var kernel = Inv79Kernel(Receipt(Nov(5), Main, RLine(W, 1m, 12.50m, A02)));
        var error = Error(Refuse(kernel, Reverse("ST-2", Nov(4))), "stock.backdated", "postingDate");
        Assert.Equal("2026-11-05", Arg(error, "lastDate"));
    }

    [Fact]
    public void INV79_a_reversal_needs_a_reason()
    {
        var kernel = Inv79Kernel();
        var result = Refuse(kernel, Reverse("ST-2", Nov(4)), TestContexts.WithoutReason());
        Assert.Contains(result.Errors, e => e.Code == "kernel.reason-required");
        Run(kernel, Reverse("ST-2", Nov(4)));
    }

    [Fact]
    public void A_reversal_into_a_closed_period_is_refused()
    {
        // Part B (#141): November closes once its stock is costed (the close blocks on cost.pending).
        var kernel = NewKernel(Inv20(), new AdjustCost(Id(), W, Main), new ClosePeriod(Id(), new DateOnly(2026, 11, 1)));
        Error(Refuse(kernel, Reverse("ST-1", new DateOnly(2026, 11, 30))), "period.closed", "postingDate");
    }

    [Fact]
    public void A_reversal_cannot_itself_be_reversed()
    {
        // The reversal keeps the document's number, so reversing "it" is reversing the document again.
        var kernel = NewKernel(Inv20(), Reverse("ST-1", Nov(3)));
        Error(Refuse(kernel, Reverse("ST-1", Nov(4))), "stock.already-reversed");
        Assert.Equal((0m, 0.00m), Position(kernel, W, Main));
    }

    [Fact]
    public void Reversing_a_two_line_receipt_reverses_both_lines_and_the_grouped_offset()
    {
        var kernel = NewKernel(Inv21());
        Run(kernel, Reverse("ST-1", Nov(3)));
        AssertLines(Entries(kernel, "ST-1")[1].Entry, L(InventoryAccount, -125.00m, W, Main), L(InventoryAccount, -65.50m, W, Main), L(OpeningBalances, 190.50m));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Main));
        Assert.Equal(new[] { new StockLineRef(W, Main, 1, 1), new StockLineRef(W, Main, 1, 2) }, Movement(kernel, W, Main, 2)!.Lines.Select(l => l.Paired));
    }
}
