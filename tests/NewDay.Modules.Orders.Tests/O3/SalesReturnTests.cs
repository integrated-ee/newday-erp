using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §9 Returns (O3), the sales side: OR150–OR154. A return receipt (<c>SRT</c>) brings the goods back
/// at a partial <c>follows</c> of the shipment line (I7); its uninvoiced part goes first and is credited to SNI, its
/// invoiced part to COGS with the customer. <c>sales.reverse-return-receipt</c> compensates it. A return does not reopen
/// the order (decision 7).
/// </summary>
public sealed class SalesReturnTests
{
    private static Command[] Shipped() => [.. GS(), Or103()];

    // --- OR150 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR150_a_return_of_uninvoiced_goods_follows_its_share_of_the_shipment_line_and_credits_SNI()
    {
        var result = GivenSales(Shipped()).When(Or150());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("SRT-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":SRT-1", Srt("SRT-1").Key);

        // sales.return-receipt-posted in sales-return/{company}:SRT-1.
        var posted = Assert.IsType<SalesReturnReceiptPosted>(Assert.Single(result.Executed.Events, e => e.Stream == Srt("SRT-1")).Event);
        Assert.Equal(("SRT-1", C1, Nov(7)), (posted.No, posted.CustomerId, posted.PostingDate));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((1, "SH-1", 1, W, Main, (string?)A01, 2m, 25.00m), (line.LineNo, line.ShipmentNo, line.ShipmentLineNo, line.ItemNo, line.LocationCode, line.Bin, line.Quantity, line.Value));
        Assert.Equal((2m, 25.00m, 0m, 0.00m), (line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));

        // W/MAIN version 3: inbound kind sales-return, A-01 +2, round(62.50 × 2 / 5, 2) = 25.00, follows SH-1's line for 2.
        var row = Movement(kernel, W, Main, 3);
        Assert.NotNull(row);
        Assert.Equal(("SRT-1", StockMovementKind.SalesReturn, Nov(7)), (row.DocumentNo, row.Kind, row.PostingDate));
        var back = Assert.Single(row.Lines);
        Assert.Equal(((string?)A01, 2m, 25.00m, StockValuation.Follows), (back.Bin, back.Quantity, back.Value, back.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), back.Paired);
        Assert.Equal((PartyRef?)CustomerParty(C1), back.Party);
        Assert.Equal((7m, 87.50m), Position(kernel, W, Main));

        // Entry SRT-1 7 Nov: 1500 +25.00 (W/MAIN), 1510 −25.00 (C1, DEPT SALES).
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SRT-1", Nov(7)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(InventoryAccount, 25.00m, W, Main), L(Sni, -25.00m));
        var sni = Assert.Single(entry.Lines, l => l.Account == Sni);
        Assert.Equal((PartyRef?)CustomerParty(C1), sni.Party);
        Assert.Equal(DimensionSets.IdOf(SalesDept), sni.Dimensions.DimensionSetId);

        // SH-1 line 1: shipped 5, returned 2, uninvoiced 3 / 37.50.
        var shipmentLine = Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines);
        Assert.Equal((5m, 2m, 3m, 37.50m), (shipmentLine.Quantity, shipmentLine.Returned, shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue));
        var sniRow = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal(("SH-1", 3m, 37.50m), (sniRow.ShipmentNo, sniRow.Quantity, sniRow.Value));
        Assert.Equal(37.50m, Balance(kernel, Sni));
        Assert.Equal(37.50m, Balance(kernel, Sni, CustomerParty(C1)));
        Assert.Equal(0.00m, Balance(kernel, Cogs));

        // SO-1 line 1 shows returned 2; outstanding unchanged (3): a return does not reopen the order (decision 7).
        var orderLine = SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1);
        Assert.Equal((5m, 2m, 3m), (orderLine.Shipped, orderLine.Returned, orderLine.Outstanding));
        Assert.Equal(3m, (await AvailabilityOf(kernel, W, Main)).OnSalesOrders);
    }

    [Fact]
    public void OR150_a_retry_is_a_duplicate_and_the_series_is_not_advanced()
    {
        var kernel = NewSalesKernel(Shipped());
        var command = Or150();
        Run(kernel, command);
        var log = kernel.Log.Count;

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Duplicate);

        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(1L, kernel.LastSequence(Company, SalesReturnSeries));
        Assert.Equal(37.50m, Balance(kernel, Sni));
    }

    [Fact]
    public async Task OR150_returns_take_the_shipment_line_by_the_partial_take_rule_and_the_last_return_brings_back_exactly_the_rest()
    {
        // As OR121: SH-1 ships W 3 from SHOP valued 10.00. Three returns of 1 follow 3.33, 3.34, 3.33.
        var kernel = NewSalesKernel(
            StockIn(Nov(2), Shop, W, 3m, 3.333333m),
            CreateSo(C1, Nov(3), Shop, SoLine(W, 3m, 5.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 3m)));

        var values = new List<decimal>();
        for (var day = 5; day <= 7; day++)
        {
            var result = Run(kernel, ReturnFromCustomer(C1, Nov(day), SrtLine("SH-1", 1, 1m)));
            values.Add(Assert.Single(Assert.Single(Emitted<SalesReturnReceiptPosted>(result)).Lines).Value);
        }

        Assert.Equal(new[] { 3.33m, 3.34m, 3.33m }, values);
        Assert.Equal((3m, 10.00m), Position(kernel, W, Shop));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Empty(await ShippedNotInvoiced(kernel));
    }

    [Fact]
    public void OR150_a_returned_shipment_cannot_be_reversed()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or150()]);

        Error(Refuse(kernel, ReverseShipment("SH-1", Nov(8))), "sales.shipment-returned");
    }

    // --- OR151 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR151_a_return_of_invoiced_goods_credits_COGS_with_the_customer_and_leaves_the_customers_credit_to_a_credit_memo()
    {
        var result = GivenSales([.. Shipped(), Or120()]).When(ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        var line = Assert.Single(Assert.Single(Emitted<SalesReturnReceiptPosted>(result.Executed)).Lines);
        Assert.Equal((12.50m, 0m, 0.00m, 1m, 12.50m), (line.Value, line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));

        // Entry: 1500 +12.50, 4010 −12.50 (C1, DEPT SALES). No SNI, no receivables: the customer's credit is a credit memo.
        var entry = Assert.Single(result.Executed.JournalEntries);
        AssertLines(entry, L(InventoryAccount, 12.50m, W, Main), L(Cogs, -12.50m));
        var cogs = Assert.Single(entry.Lines, l => l.Account == Cogs);
        Assert.Equal((PartyRef?)CustomerParty(C1), cogs.Party);
        Assert.Equal(DimensionSets.IdOf(SalesDept), cogs.Dimensions.DimensionSetId);

        Assert.Equal(50.00m, Balance(kernel, Cogs));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(124.00m, Balance(kernel, Receivables));
        Assert.Equal((6m, 75.00m), Position(kernel, W, Main));
    }

    // --- OR152 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR152_the_uninvoiced_part_goes_first_to_SNI_and_the_invoiced_rest_to_COGS()
    {
        // SI-1 invoices 3 of SH-1 line 1: SNI take round(62.50 × 3 / 5, 2) = 37.50, leaving 2 / 25.00.
        var kernel = NewSalesKernel([.. Shipped(), SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 3m, 20.00m, SalesDept))]);
        Assert.Equal(25.00m, Balance(kernel, Sni));

        var result = Run(kernel, ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 4m, A01)));

        var line = Assert.Single(Assert.Single(Emitted<SalesReturnReceiptPosted>(result)).Lines);
        Assert.Equal((50.00m, 2m, 25.00m, 2m, 25.00m), (line.Value, line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));
        AssertLines(Assert.Single(result.JournalEntries), L(InventoryAccount, 50.00m, W, Main), L(Sni, -25.00m), L(Cogs, -25.00m));

        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(12.50m, Balance(kernel, Cogs));
        Assert.Empty(await ShippedNotInvoiced(kernel));
        var shipmentLine = Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines);
        Assert.Equal((4m, 0m, 0.00m), (shipmentLine.Returned, shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue));
    }

    // --- OR153 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR153_a_return_must_fit_the_shipment_line_and_its_customer()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or150()]);

        var over = Error(Refuse(kernel, ReturnFromCustomer(C1, Nov(8), SrtLine("SH-1", 1, 4m, A01))), "sales.over-return", "lines[0].quantity");
        Assert.Equal((5m, 2m, 4m), (NumberArg(over, "shipped"), NumberArg(over, "returned"), NumberArg(over, "requested")));

        // The lines of one return add up: 3 are left, two lines of 2.
        Error(Refuse(kernel, ReturnFromCustomer(C1, Nov(8), SrtLine("SH-1", 1, 2m, A01), SrtLine("SH-1", 1, 2m, A01))), "sales.over-return", "lines[1].quantity");

        Error(Refuse(kernel, ReturnFromCustomer(C2, Nov(8), SrtLine("SH-1", 1, 1m, A01))), "sales.return-customer-mismatch", "lines[0].shipmentNo");

        Assert.Equal(37.50m, Balance(kernel, Sni));
        Assert.Equal(1L, kernel.LastSequence(Company, SalesReturnSeries));
    }

    [Fact]
    public void OR153_a_returned_serial_must_be_one_this_shipment_line_shipped()
    {
        // S at SHOP: SN-1 and SN-2; SO-1 ships SN-2 only. Returning SN-1 is refused; returning SN-2 brings it back.
        var kernel = NewSalesKernel(
            StockIn(Nov(2), Shop, S, 2m, 350.00m, serials: ["SN-1", "SN-2"]),
            CreateSo(C1, Nov(3), Shop, SoLine(S, 1m, 500.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 1m, serials: ["SN-2"])));

        Error(Refuse(kernel, ReturnFromCustomer(C1, Nov(5), SrtLine("SH-1", 1, 1m, serials: ["SN-1"]))), "sales.return-serial-not-shipped", "lines[0].serials[0]");

        Run(kernel, ReturnFromCustomer(C1, Nov(5), SrtLine("SH-1", 1, 1m, serials: ["SN-2"])));
        var serial = kernel.State<StockSerialState>(InventoryStreams.Serial(Company, S, "SN-2"));
        Assert.NotNull(serial);
        Assert.Equal((true, (string?)Shop), (serial.InStock, serial.LocationCode));
        Assert.Equal((2m, 700.00m), Position(kernel, S, Shop));
    }

    // --- OR154 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR154_reversing_a_return_takes_the_goods_out_again_fixed_to_the_return_line_and_restores_SNI()
    {
        var result = GivenSales([.. Shipped(), Or150()]).When(ReverseReturnFromCustomer("SRT-1", Nov(8)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Empty(result.Executed.Numbers);
        var reversed = Assert.IsType<SalesReturnReceiptReversed>(Assert.Single(result.Executed.Events, e => e.Stream == Srt("SRT-1")).Event);
        Assert.Equal(("SRT-1", Nov(8)), (reversed.ReturnReceiptNo, reversed.PostingDate));

        // W/MAIN version 4: A-01 −2 at 25.00, fixed to the return line (version 3 line 1), kind reversal, document SRT-1.
        var row = Movement(kernel, W, Main, 4);
        Assert.NotNull(row);
        Assert.Equal((StockMovementKind.Reversal, "SRT-1", Nov(8)), (row.Kind, row.DocumentNo, row.PostingDate));
        var out1 = Assert.Single(row.Lines);
        Assert.Equal(((string?)A01, -2m, -25.00m, StockValuation.Fixed), (out1.Bin, out1.Quantity, out1.Value, out1.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 3, 1), out1.Paired);

        // Entry SRT-1 8 Nov: 1510 +25.00 (C1, DEPT SALES), 1500 −25.00.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("SRT-1", Nov(8)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(Sni, 25.00m), L(InventoryAccount, -25.00m, W, Main));
        Assert.Equal(DimensionSets.IdOf(SalesDept), Assert.Single(entry.Lines, l => l.Account == Sni).Dimensions.DimensionSetId);

        // SH-1 line 1 returned 0, uninvoiced 5 / 62.50 again.
        var shipmentLine = Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines);
        Assert.Equal((0m, 5m, 62.50m), (shipmentLine.Returned, shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue));
        Assert.Equal(62.50m, Balance(kernel, Sni));
        Assert.Equal((5m, 62.50m), Position(kernel, W, Main));
        Assert.Equal(0m, SoLineOf(await SalesOrderOf(kernel, "SO-1"), 1).Returned);
    }

    [Fact]
    public void OR154_reversing_a_return_of_invoiced_goods_debits_COGS_back_and_needs_a_reason()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01))]);

        Error(Refuse(kernel, ReverseReturnFromCustomer("SRT-1", Nov(8)), TestContexts.WithoutReason()), "kernel.reason-required");
        var result = Run(kernel, ReverseReturnFromCustomer("SRT-1", Nov(8)));

        AssertLines(Assert.Single(result.JournalEntries), L(Cogs, 12.50m), L(InventoryAccount, -12.50m, W, Main));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal((5m, 62.50m), Position(kernel, W, Main));
    }

    [Fact]
    public void OR154_the_reversal_takes_the_return_value_even_after_the_average_moved()
    {
        // A dearer receipt after the return moves the average; the reversal still takes out exactly 25.00.
        var kernel = NewSalesKernel([.. Shipped(), Or150(), StockIn(Nov(8), Main, W, 3m, 20.00m, A02)]);
        Assert.Equal((10m, 147.50m), Position(kernel, W, Main));

        var result = Run(kernel, ReverseReturnFromCustomer("SRT-1", Nov(9)));

        AssertLines(Assert.Single(result.JournalEntries), L(Sni, 25.00m), L(InventoryAccount, -25.00m, W, Main));
        Assert.Equal((8m, 122.50m), Position(kernel, W, Main));
    }
}
