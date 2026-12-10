using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Subcontract receipts and their reversal (section 14): MF140, MF145, MF146, MF147, the by-nature pair of subcontract
/// services, the dates (erratum E47), <c>forUnit</c> (erratum E43) and retries.
/// </summary>
public sealed class SubcontractReceiptTests
{
    [Fact]
    public void MF140_the_receipt_moves_no_stock_and_puts_62_50_into_MO6s_WIP_against_V3s_GRNI()
    {
        // [SCENARIO] MF140
        var (h, docs) = GSubHarness();
        var tPlant = Position(h.Kernel, T, Plant);
        var tSub = Position(h.Kernel, T, SubV3);
        var wipBefore = WipOf(h.Kernel, docs.Mo6);

        var result = h.RunSimulated(Gr6(docs.Po6!, Nov(8), 5m));
        var gr6 = GrNo(result);

        // No stock movement: no event on a stock stream, no line with a stock reference, T and TP unchanged.
        Assert.DoesNotContain(result.Events, e => e.Stream.Category == InventoryStreams.StockCategory);
        Assert.DoesNotContain(result.JournalEntries.SelectMany(e => e.Lines), l => l.Stock is not null);
        Assert.Equal(tPlant, Position(h.Kernel, T, Plant));
        Assert.Equal(tSub, Position(h.Kernel, T, SubV3));
        Assert.Equal((0m, 0m), Position(h.Kernel, Tp, Plant));
        // 1520 +62.50 (MO-6), 2110 −62.50 (V3).
        Assert.Equal(Sorted([L(Wip, 62.50m), L(Grni, -62.50m, party: Vendor(V3))]), NetOf(result));
        var wip = Assert.Single(LinesOn(result, Wip));
        Assert.Equal(ProductionRef(docs.Mo6), wip.CostObject);
        Assert.Null(wip.Party);
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(8), e.PostingDate));
        Assert.Equal(wipBefore + 62.50m, WipOf(h.Kernel, docs.Mo6));
        // production.subcontract-received on MO-6; op 10 done 5.
        var received = Assert.Single(result.Events, e => e.Event is ProductionSubcontractReceived);
        Assert.Equal(ProductionStreams.Order(Company, docs.Mo6), received.Stream);
        var ev = (ProductionSubcontractReceived)received.Event;
        Assert.Equal((docs.Mo6, 10, gr6, 1, docs.Po6, V3, Nov(8), 5m, 62.50m), (ev.OrderNo, ev.OperationNo, ev.ReceiptNo, ev.ReceiptLineNo, ev.PurchaseOrderNo, ev.VendorId, ev.PostingDate, ev.Quantity, ev.Value));
        Assert.Null(ev.ForUnit);
        Assert.Equal(5m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        // The production cost stream has the cost line, on the subcontracting element, in the shared pool.
        var cost = CostOf(h.Kernel, docs.Mo6)!;
        Assert.Equal(ConsumedT + 62.50m, cost.Charged);
        Assert.Equal(new CostElements(Material: ConsumedT, Subcontracting: 62.50m), cost.SharedPool);
    }

    [Fact]
    public async Task MF140_received_not_invoiced_lists_GR6_line_1_at_62_50()
    {
        // [SCENARIO] MF140 (the read)
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));

        var rows = await All<ReceivedNotInvoicedRow>(h.Kernel, OrderReadNames.ReceivedNotInvoiced, F(("receiptNo", gr6)));

        var row = Assert.Single(rows);
        Assert.Equal((gr6, 1, docs.Po6, V3, 5m, 62.50m, 12.50m), (row.ReceiptNo, row.ReceiptLineNo, row.OrderNo, row.VendorId, row.Quantity, row.Value, row.UnitPrice));
        // Erratum E52: the order's output item, no location, and the production order and operation.
        Assert.Equal((Tp, ""), (row.ItemNo, row.LocationCode));
        Assert.Equal((docs.Mo6, (int?)10), (row.ProductionOrderNoOf(), row.OperationNoOf()));
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
        // On item lines (G-STOCK's receipts) the new columns are null.
        var itemRows = (await All<ReceivedNotInvoicedRow>(h.Kernel, OrderReadNames.ReceivedNotInvoiced)).Where(r => r.ReceiptNo != gr6).ToArray();
        Assert.NotEmpty(itemRows);
        Assert.All(itemRows, r => Assert.Equal(((string?)null, (int?)null), (r.ProductionOrderNoOf(), r.OperationNoOf())));
    }

    [Fact]
    public void MF145_a_closed_order_refuses_the_reversal_and_a_new_receipt_suggesting_reopen()
    {
        // [SCENARIO] MF145. GR-6 receives 3 of PO-6's 5 so a new receipt has something outstanding (erratum E46).
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 3m)));
        h.Run(CloseOrder(docs.Mo6, Nov(9)));
        var grni = GrniV3(h.Kernel);

        var reversal = h.Refuse(ReverseReceipt(gr6, Nov(10)));
        var receipt = h.Refuse(Gr6(docs.Po6!, Nov(10), 2m));

        foreach (var refused in new[] { reversal, receipt })
        {
            var error = Error(refused, "production.order-closed");
            Assert.Equal("production.reopen-order", error.Suggestion?.Command);
        }

        Assert.Equal(grni, GrniV3(h.Kernel));
        Assert.Equal(3m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
    }

    [Fact]
    public void MF145_after_reopening_the_new_receipt_and_the_reversal_commit()
    {
        // MF145's suggestion leads somewhere: production.reopen-order, then both commit.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 3m)));
        h.Run(CloseOrder(docs.Mo6, Nov(9)));
        h.Run(ReopenOrder(docs.Mo6, Nov(10)));

        var second = h.Run(Gr6(docs.Po6!, Nov(10), 2m));
        h.Run(ReverseReceipt(gr6, Nov(11)));

        Assert.Equal(25.00m, WipIn(second, docs.Mo6));
        Assert.Equal(2m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        Assert.Equal(-25.00m, GrniV3(h.Kernel));
    }

    [Fact]
    public void MF146_reversing_GR6_while_MO6_is_released_takes_62_50_back_out_of_WIP_and_op_10_done_is_0()
    {
        // [SCENARIO] MF146
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var wipBefore = WipOf(h.Kernel, docs.Mo6);

        var result = h.RunSimulated(ReverseReceipt(gr6, Nov(9)));

        Assert.Equal(Sorted([L(Wip, -62.50m), L(Grni, 62.50m, party: Vendor(V3))]), NetOf(result));
        Assert.Equal(-62.50m, WipIn(result, docs.Mo6));
        Assert.All(result.JournalEntries, e => Assert.Equal(Nov(9), e.PostingDate));
        Assert.DoesNotContain(result.Events, e => e.Stream.Category == InventoryStreams.StockCategory);
        Assert.Equal(0m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        Assert.Equal(wipBefore - 62.50m, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal(0m, GrniV3(h.Kernel));
        // The order stream records the reversal (erratum E48); the cost stream drops the cost line.
        var reversed = Assert.Single(Emitted<ProductionSubcontractReceiptReversed>(result));
        Assert.Equal((docs.Mo6, 10, gr6, 1, Nov(9), 5m, 62.50m), (reversed.OrderNo, reversed.OperationNo, reversed.ReceiptNo, reversed.ReceiptLineNo, reversed.PostingDate, reversed.Quantity, reversed.Value));
        var cost = CostOf(h.Kernel, docs.Mo6)!;
        Assert.Equal(ConsumedT, cost.Charged);
        Assert.Equal(0m, cost.SharedPool.Subcontracting);
    }

    [Fact]
    public async Task MF146_after_the_reversal_GR6_is_no_longer_received_not_invoiced_and_PO6_can_be_received_again()
    {
        // [SCENARIO] MF146 (what follows from "the exact opposite")
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        h.Run(ReverseReceipt(gr6, Nov(9)));

        Assert.Empty(await All<ReceivedNotInvoicedRow>(h.Kernel, OrderReadNames.ReceivedNotInvoiced, F(("receiptNo", gr6))));
        var again = h.Run(Gr6(docs.Po6!, Nov(10), 5m));
        Assert.Equal(62.50m, WipIn(again, docs.Mo6));
        Assert.Equal(5m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
    }

    [Fact]
    public void MF147_a_return_shipment_naming_a_subcontract_receipt_line_is_refused_return_line_not_allowed()
    {
        // [SCENARIO] MF147
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var before = h.Kernel.LastSequence(Company, OrderNumberSeries.PurchaseReturn);

        var refused = h.Refuse(new PostPurchaseReturnShipment(Id(), V3, Nov(9), [new PurchaseReturnShipmentLineInput(gr6, 1, 5m)]));

        Error(refused, "purchase.return-line-not-allowed");
        Assert.Equal(before, h.Kernel.LastSequence(Company, OrderNumberSeries.PurchaseReturn));
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
    }

    [Fact]
    public void With_a_capitalisation_account_the_receipt_also_posts_the_services_pair_on_the_price_difference_account()
    {
        // "Setup and accounts": a subcontract receipt also posts services (the order setup's price-difference account of
        // the line's product group, 4020 for PRODUCTS here) debit, capitalisation credit (decision 73).
        var (h, docs) = GSubHarness();
        h.Run(new SetManufacturingSettings(Id(), AppliedLabour, AppliedMachine).WithCapitalisationAccount(Capitalisation));

        var result = h.Run(Gr6(docs.Po6!, Nov(8), 5m));

        Assert.Equal(Sorted([L(Wip, 62.50m), L(Grni, -62.50m, party: Vendor(V3))]), NetOf(result, Wip, Grni));
        Assert.Equal((62.50m, -62.50m), (LinesOn(result, PriceDifference).Sum(l => l.Amount.Amount), LinesOn(result, Capitalisation).Sum(l => l.Amount.Amount)));
    }

    [Fact]
    public void With_a_capitalisation_account_the_receipts_reversal_takes_the_pair_back()
    {
        var (h, docs) = GSubHarness();
        h.Run(new SetManufacturingSettings(Id(), AppliedLabour, AppliedMachine).WithCapitalisationAccount(Capitalisation));
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));

        var result = h.Run(ReverseReceipt(gr6, Nov(9)));

        Assert.Equal(Sorted([L(Wip, -62.50m), L(Grni, 62.50m, party: Vendor(V3))]), NetOf(result, Wip, Grni));
        Assert.Equal((-62.50m, 62.50m), (LinesOn(result, PriceDifference).Sum(l => l.Amount.Amount), LinesOn(result, Capitalisation).Sum(l => l.Amount.Amount)));
        Assert.Equal(0m, Balance(h.Kernel, Capitalisation));
    }

    [Fact]
    public void A_receipt_dated_before_the_orders_last_row_is_refused_backdated()
    {
        // Erratum E47: the receipt appends a row to the order, so it may not go back before the order's last row.
        var (h, docs) = GSubHarness();
        h.Run(Output(docs.Mo6, Nov(9), 1m, lot: "TP-1"));

        var refused = h.Refuse(Gr6(docs.Po6!, Nov(8), 5m));

        var error = Error(refused, "production.backdated", "postingDate");
        Assert.Equal("2026-11-09", Arg(error, "lastDate"));
    }

    [Fact]
    public void A_receipt_reversal_dated_before_the_orders_last_row_is_refused_backdated()
    {
        // Erratum E47.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        h.Run(Output(docs.Mo6, Nov(10), 1m, lot: "TP-1"));

        var refused = h.Refuse(ReverseReceipt(gr6, Nov(9)));

        Error(refused, "production.backdated", "postingDate");
    }

    [Fact]
    public void The_receipt_names_a_unit_and_its_cost_goes_to_that_units_pool_before_the_unit_is_output()
    {
        // MF149's receipt: "the unit need not be output yet" (erratum E43).
        var (h, docs) = GSubHarness();

        var result = h.Run(Gr6(docs.Po6!, Nov(8), 5m, TpLot("TP-2")));

        var received = Assert.Single(Emitted<ProductionSubcontractReceived>(result));
        Assert.Equal(new ProductionUnit(Tp, Lot: "TP-2"), received.ForUnit);
        var cost = CostOf(h.Kernel, docs.Mo6)!;
        var pool = Assert.Single(cost.UnitPools);
        Assert.Equal((new ProductionUnit(Tp, Lot: "TP-2"), new CostElements(Subcontracting: 62.50m)), (pool.Unit, pool.Pool));
        Assert.Equal(new CostElements(Material: ConsumedT), cost.SharedPool);
    }

    [Theory]
    [InlineData(T, "T-1", null)]
    [InlineData(Tp, null, "SN-1")]
    public void A_unit_that_is_not_an_output_of_the_order_with_that_tracking_is_refused_unit_invalid(string item, string? lot, string? serial)
    {
        // "Any cost line may name a unit ... an output item of the order with that tracking (production.unit-invalid)".
        var (h, docs) = GSubHarness();

        var refused = h.Refuse(Gr6(docs.Po6!, Nov(8), 5m, new SubcontractUnit(item, lot, serial)));

        Error(refused, "production.unit-invalid", "lines[0].forUnit");
    }

    [Fact]
    public void A_retried_receipt_is_a_duplicate_and_posts_nothing_twice()
    {
        // The kernel harness: a retry is a duplicate.
        var (h, docs) = GSubHarness();
        var command = Gr6(docs.Po6!, Nov(8), 5m);
        h.Run(command);
        var journal = h.Kernel.Journal.Count;

        var again = h.Kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        h.Quiesce();

        Assert.True(again.Duplicate);
        Assert.Equal(journal, h.Kernel.Journal.Count);
        Assert.Equal(5m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
    }

    [Fact]
    public void A_partial_receipt_puts_its_own_value_into_WIP_and_the_rest_stays_on_order()
    {
        // Two receipts of 2 and 3: each its own round(q × 12.50); op 10 done adds up.
        var (h, docs) = GSubHarness();

        var first = h.Run(Gr6(docs.Po6!, Nov(8), 2m));
        var second = h.Run(Gr6(docs.Po6!, Nov(9), 3m));

        Assert.Equal((25.00m, 37.50m), (WipIn(first, docs.Mo6), WipIn(second, docs.Mo6)));
        Assert.Equal(5m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        Assert.Equal(ConsumedT + 62.50m, CostOf(h.Kernel, docs.Mo6)!.Charged);
    }
}
