using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>docs/specs/inventory.md §4 Issues, part A1: INV35–INV47. G4 is INV21 (W/MAIN: A-01 10, A-02 5, 190.50).</summary>
public sealed class IssueTests
{
    private static Scenario G4(params Command[] more) => Given([Inv21(), .. more]);

    private static decimal[] IssuedValues(ExecutionResult result) =>
        [.. Assert.Single(Emitted<StockIssuePosted>(result)).Lines.Select(l => l.Value)];

    [Fact]
    public void INV35_an_issue_takes_the_partial_value_round_V_q_over_Q()
    {
        var result = G4().When(Inv35());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        Assert.Equal(new[] { "ST-2" }, result.Executed.Numbers.Select(n => n.Value));

        var posted = Assert.Single(Emitted<StockIssuePosted>(result.Executed));
        Assert.Equal(("ST-2", Main, Nov(5)), (posted.No, posted.LocationCode, posted.PostingDate));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((W, 4m, 50.80m, A01, Adjustment), (line.ItemNo, line.Quantity, line.Value, line.Bin, line.OffsetAccount));

        var movement = Assert.Single(Emitted<StockMovementPosted>(result.Executed));
        Assert.Equal((StockMovementKind.Issue, 2L, false, false), (movement.Kind, movement.Version, movement.FirstOfStream, movement.FirstOfItem));
        var rowLine = Assert.Single(Movement(result.Kernel, W, Main, 2)!.Lines);
        Assert.Equal((A01, -4m, -50.80m, StockValuation.Outbound), (rowLine.Bin!, rowLine.Quantity, rowLine.Value, rowLine.Valuation));

        AssertLines(Assert.Single(result.Executed.JournalEntries), L(Adjustment, 50.80m), L(InventoryAccount, -50.80m, W, Main));
        Assert.Equal((11m, 139.70m), Position(result.Kernel, W, Main));
        Assert.Equal(6m, Bucket(result.Kernel, W, Main, A01));
    }

    [Fact]
    public async Task INV36_the_line_that_takes_the_last_unit_gets_exactly_what_is_left()
    {
        var result = G4(Inv35()).When(Issue(Nov(6), Main, ILine(W, 6m, A01), ILine(W, 5m, A02)));

        Assert.Equal(new[] { 76.20m, 63.50m }, IssuedValues(result.Executed));
        AssertLines(Assert.Single(result.Executed.JournalEntries), L(Adjustment, 139.70m), L(InventoryAccount, -76.20m, W, Main), L(InventoryAccount, -63.50m, W, Main));
        Assert.Equal((0m, 0.00m), Position(result.Kernel, W, Main));
        Assert.Empty(await All<StockOnHandRow>(result.Kernel, InventoryReadNames.OnHand, Filter(("itemNo", W), ("locationCode", Main))));
    }

    [Fact]
    public void INV37_three_single_issues_of_10_00_over_3_units_are_3_33_3_34_3_33()
    {
        var kernel = NewKernel(Inv22());
        var values = Enumerable.Range(0, 3).Select(_ => IssuedValues(Run(kernel, Issue(Nov(3), Shop, ILine(W, 1m))))[0]).ToArray();

        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, values);
        Assert.Equal((0m, 0.00m), Position(kernel, W, Shop));
        Assert.Equal(0.00m, StockBalance(kernel, W, Shop));
    }

    [Fact]
    public void INV38_an_issue_beyond_the_bucket_is_refused_and_lines_of_one_document_add_up()
    {
        var kernel = NewKernel(Inv21(), Inv35());

        var one = Error(Refuse(kernel, Issue(Nov(6), Main, ILine(W, 7m, A01))), "stock.insufficient", "lines[0].quantity");
        Assert.Equal((W, Main, A01), (Arg(one, "item"), Arg(one, "location"), Arg(one, "bin")));
        Assert.Equal((6m, 7m), (NumberArg(one, "available"), NumberArg(one, "requested")));

        var two = Refuse(kernel, Issue(Nov(6), Main, ILine(W, 4m, A01), ILine(W, 3m, A01)));
        var error = Error(two, "stock.insufficient", "lines[1].quantity");
        Assert.Equal((2m, 3m), (NumberArg(error, "available"), NumberArg(error, "requested")));
        Assert.DoesNotContain(two.Errors, e => e.Field == "lines[0].quantity");
    }

    [Fact]
    public void INV38_stock_in_another_bin_does_not_count()
    {
        // A-02 holds 5, but the line names A-01, which holds 6.
        var kernel = NewKernel(Inv21(), Inv35());
        Error(Refuse(kernel, Issue(Nov(6), Main, ILine(W, 7m, A01))), "stock.insufficient");
        Run(kernel, Issue(Nov(6), Main, ILine(W, 5m, A02)));
    }

    [Fact]
    public void INV39_an_item_never_received_at_the_location_has_nothing_available()
    {
        var kernel = NewKernel();
        var error = Error(Refuse(kernel, Issue(Nov(2), Main, ILine(P, 1m, A01, lot: "L-1"))), "stock.insufficient", "lines[0].quantity");
        Assert.Equal(0m, NumberArg(error, "available"));
    }

    [Fact]
    public void INV40_lot_items_are_issued_per_lot()
    {
        var kernel = NewKernel(Inv24());

        Error(Refuse(kernel, Issue(Nov(3), Shop, ILine(P, 5m))), "stock.lot-required", "lines[0].lot");
        var l2 = Error(Refuse(kernel, Issue(Nov(3), Shop, ILine(P, 5m, lot: "L-2"))), "stock.insufficient");
        Assert.Equal(("L-2", 0m), (Arg(l2, "lot"), NumberArg(l2, "available")));
        var l1 = Error(Refuse(kernel, Issue(Nov(3), Shop, ILine(P, 25m, lot: "L-1"))), "stock.insufficient");
        Assert.Equal(("L-1", 20m), (Arg(l1, "lot"), NumberArg(l1, "available")));

        Run(kernel, Issue(Nov(3), Shop, ILine(P, 20m, lot: "L-1")));
        Assert.Equal((0m, 0.00m), Position(kernel, P, Shop));
    }

    [Fact]
    public void INV41_a_serial_issue_with_its_own_offset_and_dimension()
    {
        var result = Given(Inv26()).When(Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"], offset: OtherExpense, dimensions: DeptOf("SALES"))));

        Assert.Equal(new[] { 350.00m }, IssuedValues(result.Executed));
        var entry = Assert.Single(result.Executed.JournalEntries);
        AssertLines(entry, L(OtherExpense, 350.00m), L(InventoryAccount, -350.00m, S, Main));
        Assert.Equal(DimensionSets.IdOf(DeptOf("SALES")), Assert.Single(entry.Lines, l => l.Account == OtherExpense).Dimensions.DimensionSetId);
        Assert.Equal(Dimensions.None, Assert.Single(entry.Lines, l => l.Account == InventoryAccount).Dimensions);

        Assert.False(Serial(result.Kernel, S, "SN-1")!.InStock);
        Assert.True(Serial(result.Kernel, S, "SN-2")!.InStock);
        Assert.Equal(1m, Bucket(result.Kernel, S, Main, A02));
    }

    [Fact]
    public void INV42_issuing_a_serial_that_is_not_there_is_refused_and_names_where_it_is()
    {
        var kernel = NewKernel(Inv26(), Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"])));

        var gone = Error(Refuse(kernel, Issue(Nov(4), Main, ILine(S, 1m, A02, serials: ["SN-1"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
        Assert.Equal("SN-1", Arg(gone, "serial"));

        var elsewhere = Error(Refuse(kernel, Issue(Nov(4), Main, ILine(S, 1m, A01, serials: ["SN-2"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
        Assert.Equal(("SN-2", Main, A02), (Arg(elsewhere, "serial"), Arg(elsewhere, "location"), Arg(elsewhere, "bin")));

        Error(Refuse(kernel, Issue(Nov(4), Main, ILine(S, 1m, A02, serials: ["SN-9"]))), "stock.serial-not-in-stock", "lines[0].serials[0]");
    }

    [Fact]
    public void INV43_a_serial_that_left_stock_can_come_back()
    {
        var kernel = NewKernel(Inv26(), Issue(Nov(3), Main, ILine(S, 1m, A02, serials: ["SN-1"])));
        Run(kernel, Receipt(Nov(4), Shop, RLine(S, 1m, 340m, serials: ["SN-1"])));
        var serial = Serial(kernel, S, "SN-1")!;
        Assert.Equal((true, (string?)Shop, (string?)null), (serial.InStock, serial.LocationCode, serial.Bin));
    }

    [Fact]
    public void INV44_an_issue_is_never_backdated()
    {
        var kernel = NewKernel(Inv21());
        var error = Error(Refuse(kernel, Issue(Nov(1), Main, ILine(W, 4m, A01))), "stock.backdated", "postingDate");
        Assert.Equal("2026-11-02", Arg(error, "lastDate"));
    }

    [Fact]
    public void INV45_simulating_an_issue_shows_ST_2_writes_nothing_and_its_retry_is_a_duplicate()
    {
        var kernel = NewKernel(Inv21());
        var command = Inv35();
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        Assert.Equal(new[] { "ST-2" }, simulated.Numbers.Select(n => n.Value));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal((15m, 190.50m), Position(kernel, W, Main));

        var executed = Run(kernel, command);
        Assert.Equal(Json(simulated.Events), Json(executed.Events));
        Assert.Equal(Json(simulated.JournalEntries), Json(executed.JournalEntries));

        var retry = Run(kernel, command);
        Assert.True(retry.Duplicate);
        Assert.Equal((11m, 139.70m), Position(kernel, W, Main));
        Assert.Equal(2L, kernel.LastSequence(Company, Series));
    }

    [Fact]
    public void INV46_midpoints_round_away_from_zero_not_to_even()
    {
        var kernel = NewKernel(Receipt(Nov(2), Shop, RLine(W, 2m, 0.125m)));
        Assert.Equal((2m, 0.25m), Position(kernel, W, Shop));

        Assert.Equal(0.13m, IssuedValues(Run(kernel, Issue(Nov(3), Shop, ILine(W, 1m))))[0]);
        Assert.Equal(0.12m, IssuedValues(Run(kernel, Issue(Nov(3), Shop, ILine(W, 1m))))[0]);
        Assert.Equal((0m, 0.00m), Position(kernel, W, Shop));
    }

    [Theory]
    [InlineData("offset-inventory", "stock.offset-is-inventory", "lines[0].offsetAccount")]
    [InlineData("offset-no-direct", "account.no-direct-posting", "lines[0].offsetAccount")]
    [InlineData("dimension", "dimension.value-not-found", "lines[0].dimensions[0]")]
    [InlineData("location", "location.not-found", "locationCode")]
    public void INV47_issue_refusals_post_nothing(string @case, string code, string field)
    {
        var kernel = NewKernel(Inv20());
        var command = @case switch
        {
            "offset-inventory" => Issue(Nov(3), Main, ILine(W, 1m, A01, offset: InventoryAccount)),
            "offset-no-direct" => Issue(Nov(3), Main, ILine(W, 1m, A01, offset: NoDirectPosting)),
            "dimension" => Issue(Nov(3), Main, ILine(W, 1m, A01, dimensions: [new DimensionValueRef(Dept, "XYZ")])),
            _ => Issue(Nov(3), "NOPE", ILine(W, 1m, A01)),
        };

        Error(Refuse(kernel, command), code, field);
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
    }

    [Fact]
    public void An_issue_quantity_with_more_than_6_decimals_or_not_whole_for_a_serial_item_is_refused()
    {
        var kernel = NewKernel(Inv20(), Inv26());
        Error(Refuse(kernel, Issue(Nov(3), Main, ILine(W, 0.0000001m, A01))), "stock.quantity-invalid", "lines[0].quantity");
        Error(Refuse(kernel, Issue(Nov(3), Main, ILine(S, 0.5m, A02, serials: ["SN-1"]))), "stock.quantity-invalid", "lines[0].quantity");
    }

    [Fact]
    public void A_fractional_quantity_with_6_decimals_is_issued_and_valued()
    {
        var kernel = NewKernel(Receipt(Nov(2), Shop, RLine(W, 3m, 10m)));
        var value = IssuedValues(Run(kernel, Issue(Nov(3), Shop, ILine(W, 0.333333m))))[0];
        Assert.Equal(decimal.Round(30.00m * 0.333333m / 3m, 2, MidpointRounding.AwayFromZero), value);
        Assert.Equal(2.666667m, Position(kernel, W, Shop).Quantity);
    }
}
