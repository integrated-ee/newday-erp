using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §9 Returns (O3), the purchase side: OR160–OR166. A return shipment (<c>PRT</c>) takes the goods
/// out at the receipt line's value (<c>fixed</c>, capped at V); its uninvoiced part debits GRNI by the receipt line's take
/// and its invoiced part debits GRNI by the invoiced cost, recorded as returned, not credited, until the vendor's
/// standalone credit memo matches the return line (S3). GRNI = receipts not invoiced − returns not credited.
/// </summary>
public sealed class PurchaseReturnTests
{
    private static Command[] Invoiced() => [.. GPr(), Or50()];

    // --- OR160 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR160_a_return_of_an_uninvoiced_receipt_line_takes_its_GRNI_share_out_at_the_receipt_value()
    {
        var result = Given(GPr()).When(Or160());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("PRT-1", No(result.Executed));
        Assert.Equal(Company.Value.ToString("D") + ":PRT-1", Prt("PRT-1").Key);

        // purchase.return-shipment-posted in purchase-return/{company}:PRT-1.
        var posted = Assert.IsType<PurchaseReturnShipmentPosted>(Assert.Single(result.Executed.Events, e => e.Stream == Prt("PRT-1")).Event);
        Assert.Equal(("PRT-1", V1, Nov(6)), (posted.No, posted.VendorId, posted.PostingDate));
        var line = Assert.Single(posted.Lines);
        Assert.Equal((1, "GR-2", 1, W, Main, (string?)A02, 1m, 12.50m), (line.LineNo, line.ReceiptNo, line.ReceiptLineNo, line.ItemNo, line.LocationCode, line.Bin, line.Quantity, line.Value));
        Assert.Equal((1m, 12.50m, 0m, 0.00m), (line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));

        // W/MAIN version 3: kind purchase-return, A-02 −1, round(50.00 × 1 / 4, 2) = 12.50, fixed to GR-2's line, party V1.
        var row = Movement(kernel, W, Main, 3);
        Assert.NotNull(row);
        Assert.Equal(("PRT-1", StockMovementKind.PurchaseReturn, Nov(6)), (row.DocumentNo, row.Kind, row.PostingDate));
        var out1 = Assert.Single(row.Lines);
        Assert.Equal(((string?)A02, -1m, -12.50m, StockValuation.Fixed), (out1.Bin, out1.Quantity, out1.Value, out1.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), out1.Paired);
        Assert.Equal((PartyRef?)Party(V1), out1.Party);
        Assert.Equal((9m, 112.50m), Position(kernel, W, Main));

        // Entry PRT-1 6 Nov: 2110 +12.50 (V1), 1500 −12.50.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("PRT-1", Nov(6)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(Grni, 12.50m), L(InventoryAccount, -12.50m, W, Main));
        Assert.Equal((PartyRef?)Party(V1), Assert.Single(entry.Lines, l => l.Account == Grni).Party);

        // GR-2 line 1: received 4, returned 1, uninvoiced 3 / 37.50. GRNI −152.50 = −(75.00 + 37.50 + 40.00).
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-2")).Lines, l => l.LineNo == 1);
        Assert.Equal((1m, 3m, 37.50m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));
        Assert.Equal(-152.50m, Balance(kernel, Grni));
        Assert.Equal(-152.50m, Balance(kernel, Grni, Party(V1)));
        var rows = await NotInvoiced(kernel);
        Assert.Equal(
            new[] { ("GR-1", 1, 6m, 75.00m), ("GR-2", 1, 3m, 37.50m), ("GR-2", 2, 4m, 40.00m) },
            rows.Select(r => (r.ReceiptNo, r.ReceiptLineNo, r.Quantity, r.Value)).OrderBy(r => r.ReceiptNo, StringComparer.Ordinal).ThenBy(r => r.ReceiptLineNo));

        // A return does not reopen the order (decision 7): PO-1 line 1 shows returned 1 and outstanding stays 0.
        var orderLine = Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1);
        Assert.Equal((10m, 1m, 0m), (orderLine.Received, orderLine.Returned, orderLine.Outstanding));
    }

    [Fact]
    public void OR160_a_retry_is_a_duplicate_and_the_series_is_not_advanced()
    {
        var kernel = NewKernel(GPr());
        var command = Or160();
        Run(kernel, command);
        var log = kernel.Log.Count;

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(retry.Duplicate);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(1L, kernel.LastSequence(Company, PurchaseReturnSeries));
        Assert.Equal((9m, 112.50m), Position(kernel, W, Main));
    }

    [Fact]
    public void OR160_the_stock_rules_apply_and_a_refusal_draws_no_number()
    {
        // GR-2 line 1 put 4 into A-02; an issue empties A-02, so the return has nothing to take there.
        var kernel = NewKernel([.. GPr(), StockIssue(Nov(5), Main, IssueLine(W, 4m, A02))]);

        var error = Error(Refuse(kernel, ReturnToVendor(V1, Nov(6), PrtLine("GR-2", 1, 1m, A02))), "stock.insufficient");
        Assert.Equal(0m, NumberArg(error, "available"));

        Error(Refuse(kernel, ReturnToVendor(V1, Oct31, PrtLine("GR-1", 1, 1m, A01))), "period.closed", "postingDate");
        Assert.Equal(0L, kernel.LastSequence(Company, PurchaseReturnSeries));
        Assert.Equal(-165.00m, Balance(kernel, Grni));
    }

    [Fact]
    public void OR160_a_returned_receipt_cannot_be_reversed_until_the_return_is()
    {
        var kernel = NewKernel([.. GPr(), Or160()]);

        Error(Refuse(kernel, ReverseReceipt("GR-2", Nov(7))), "purchase.receipt-returned");

        Run(kernel, ReverseReturnToVendor("PRT-1", Nov(7)));
        Run(kernel, ReverseReceipt("GR-2", Nov(7)));
        Assert.Equal(-75.00m, Balance(kernel, Grni));
    }

    [Fact]
    public void OR160_the_stock_value_is_capped_at_V_and_the_difference_goes_to_the_inventory_adjustment_account()
    {
        // As OR73: W/SHOP holds GR-1 (W 3 × 1.00 = 3.00) and GR-2 (W 1 × 100.00); an issue of 1 takes round(103.00 / 4, 2) =
        // 25.75, so V = 77.25. Returning GR-2's unit is fixed to 100.00 but capped at 77.25. GRNI is debited the full receipt
        // take, 100.00, so the receipt line's GRNI is zero.
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Shop, PoLine(W, 3m, 1.00m), PoLine(W, 1m, 100.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(2), RcLine(1, 3m)),
            Receive("PO-1", Nov(2), RcLine(2, 1m)),
            StockIssue(Nov(3), Shop, IssueLine(W, 1m)));
        Assert.Equal((3m, 77.25m), Position(kernel, W, Shop));

        var result = Run(kernel, ReturnToVendor(V1, Nov(4), PrtLine("GR-2", 1, 1m)));

        AssertLines(Assert.Single(result.JournalEntries), L(Grni, 100.00m), L(InventoryAccount, -77.25m, W, Shop), L(Adjustment, -22.75m));
        Assert.Equal((2m, 0.00m), Position(kernel, W, Shop));
        Assert.Equal(-3.00m, Balance(kernel, Grni));
    }

    // --- OR161 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR161_a_return_of_an_invoiced_receipt_line_debits_GRNI_at_its_invoiced_cost_as_returned_not_credited()
    {
        var result = Given(Invoiced()).When(Or161());
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("PRT-1", No(result.Executed));

        // The invoiced part 2 at round(78.00 × 2 / 6, 2) = 26.00 (C 75.00 + D 3.00 of the invoiced 6).
        var line = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(result.Executed)).Lines);
        Assert.Equal((2m, 0m, 0.00m, 2m, 26.00m), (line.Quantity, line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));

        // Entry PRT-1: 2110 +26.00 (V1), 1500 −26.00. The stock leaves at the invoiced cost, so no adjustment line.
        AssertNet(kernel, "PRT-1", Nov(6), L(Grni, 26.00m), L(InventoryAccount, -26.00m, W, Main));
        Assert.Equal((PartyRef?)Party(V1), Assert.Single(DocumentLines(kernel, "PRT-1"), l => l.Account == Grni).Party);
        var row = Movement(kernel, W, Main, 4);
        Assert.NotNull(row);
        Assert.Equal((StockMovementKind.PurchaseReturn, "PRT-1"), (row.Kind, row.DocumentNo));
        Assert.Equal((-2m, -26.00m, StockValuation.Fixed), (row.Lines[0].Quantity, row.Lines[0].Value, row.Lines[0].Valuation));
        Assert.Equal(new StockLineRef(W, Main, 1, 1), row.Lines[0].Paired);
        Assert.Equal((8m, 102.00m), Position(kernel, W, Main));

        // GR-1 stays fully invoiced; the return line shows on purchase.received-not-invoiced signed negative.
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 0m, 0.00m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));
        var rows = await NotInvoiced(kernel);
        // Review m4 (#194): the row is keyed by the receipt it returns against and names the return shipment.
        var returnRow = Assert.Single(rows, r => r.ReturnShipmentNo == "PRT-1");
        Assert.Equal(("GR-1", 1, -26.00m, 2m, V1), (returnRow.ReceiptNo, returnRow.ReceiptLineNo, returnRow.Value, Math.Abs(returnRow.Quantity), returnRow.VendorId));
        Assert.All(rows.Where(r => r != returnRow), r => Assert.Null(r.ReturnShipmentNo));

        // GRNI = receipts not invoiced − returns not credited = 90.00 − 26.00, per vendor and against the read model.
        Assert.Equal(-64.00m, Balance(kernel, Grni));
        Assert.Equal(-64.00m, Balance(kernel, Grni, Party(V1)));
        Assert.Equal(64.00m, rows.Sum(r => r.Value));
        Assert.Equal(64.00m, (await NotInvoiced(kernel, Filter(("vendorId", V1.ToString("D"))))).Sum(r => r.Value));
    }

    [Fact]
    public void OR161_the_uninvoiced_part_goes_first_and_the_rest_at_its_invoiced_cost()
    {
        // PI-1 invoices 3 of GR-1 line 1 at 13.00: A 39.00, C round(75.00 × 3 / 6, 2) = 37.50, D 1.50. Returning 4: the
        // uninvoiced 3 clear their GRNI take 37.50, the invoiced 1 is returned, not credited, at round(39.00 × 1 / 3, 2) = 13.00.
        var kernel = NewKernel([.. GPr(), Invoice(V1, "A-78", Nov(5), Matched("GR-1", 1, 3m, 13.00m))]);
        Assert.Equal(-127.50m, Balance(kernel, Grni));

        var result = Run(kernel, ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 4m, A01)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(result)).Lines);
        Assert.Equal((3m, 37.50m, 1m, 13.00m), (line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));
        Assert.Equal(50.50m, DocumentLines(kernel, "PRT-1").Where(l => l.Account == Grni).Sum(l => l.Amount.Amount));
        Assert.Equal(-77.00m, Balance(kernel, Grni));

        // The entry balances: what GRNI is debited, inventory (and any adjustment) is credited.
        Assert.Equal(-50.50m, DocumentLines(kernel, "PRT-1").Where(l => l.Account != Grni).Sum(l => l.Amount.Amount));
        Assert.Equal(StockBalance(kernel, W, Main), Position(kernel, W, Main).Value);
    }

    [Fact]
    public async Task OR161_reversing_a_return_of_invoiced_goods_follows_the_return_line_and_puts_GRNI_back()
    {
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        var result = Run(kernel, ReverseReturnToVendor("PRT-1", Nov(7)));

        Assert.Empty(result.Numbers);
        AssertNet(kernel, "PRT-1", Nov(7), L(Grni, -26.00m), L(InventoryAccount, 26.00m, W, Main));
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReturnShipmentNo == "PRT-1");
    }

    // --- OR162 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR162_the_vendor_credit_memo_matched_to_the_return_line_clears_its_GRNI()
    {
        var result = Given([.. Invoiced(), Or161()]).When(VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        var memo = No(result.Executed);
        Assert.StartsWith("PC-", memo, StringComparison.Ordinal);

        // PC-n: 2110 −26.00 (V1), VAT −6.24, 2100 +32.24; D 0, so no price-difference line.
        AssertNet(kernel, memo, Nov(8), L(Grni, -26.00m), L(VatDeductible, -6.24m), L(Payables, 32.24m));
        Assert.Equal((PartyRef?)Party(V1), Assert.Single(DocumentLines(kernel, memo), l => l.Account == Grni).Party);

        var credited = Assert.IsType<PurchaseReturnShipmentCredited>(Assert.Single(result.Executed.Events, e => e.Stream == Prt("PRT-1")).Event);
        Assert.Equal(("PRT-1", memo, Nov(8)), (credited.ReturnShipmentNo, credited.CreditMemoNo, credited.PostingDate));
        Assert.Equal(new[] { (1, 2m, 26.00m, 26.00m, 0.00m) }, credited.Lines.Select(l => (l.LineNo, l.Quantity, l.Cleared, l.Amount, l.Difference)));

        // The return line is credited: it drops off the read model and GRNI is the receipts not invoiced again.
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReturnShipmentNo == "PRT-1");
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        Assert.Empty(Emitted<StockMovementPosted>(result.Executed));
    }

    [Fact]
    public void OR162_a_lower_vendor_price_leaves_the_difference_on_the_price_difference_account()
    {
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        var result = Run(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 12.00m)));
        var memo = No(result);

        // A 24.00 against the not-credited 26.00: 2110 −26.00, 4020 +2.00, VAT −5.76, 2100 +29.76. No stock moves.
        AssertNet(kernel, memo, Nov(8), L(Grni, -26.00m), L(PriceDifference, 2.00m), L(VatDeductible, -5.76m), L(Payables, 29.76m));
        Assert.Equal((PartyRef?)Party(V1), Assert.Single(DocumentLines(kernel, memo), l => l.Account == PriceDifference).Party);
        var line = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentCredited>(result)).Lines);
        Assert.Equal((26.00m, 24.00m, -2.00m), (line.Cleared, line.Amount, line.Difference));
        Assert.Empty(Emitted<StockMovementPosted>(result));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((8m, 102.00m), Position(kernel, W, Main));
    }

    [Fact]
    public async Task OR162_a_partial_vendor_credit_takes_its_share_and_the_last_take_clears_the_rest_exactly()
    {
        // A return line of 3 not credited at round(78.00 × 3 / 6, 2) = 39.00 is credited 1 at a time: 13.00, 13.00, 13.00;
        // with 2 then 1: round(39.00 × 2 / 3, 2) = 26.00, then the last take 13.00.
        var kernel = NewKernel([.. Invoiced(), ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 3m, A01))]);
        Assert.Equal(-51.00m, Balance(kernel, Grni));

        var first = Run(kernel, VendorCredit(V1, "CN-1", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m)));
        Assert.Equal(26.00m, Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentCredited>(first)).Lines).Cleared);
        var row = Assert.Single(await NotInvoiced(kernel), r => r.ReturnShipmentNo == "PRT-1");
        Assert.Equal(("GR-1", 1), (row.ReceiptNo, row.ReceiptLineNo));
        Assert.Equal((-13.00m, 1m), (row.Value, Math.Abs(row.Quantity)));

        var last = Run(kernel, VendorCredit(V1, "CN-2", Nov(9), ForReturn("PRT-1", 1, 1m, 13.00m)));
        Assert.Equal(13.00m, Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentCredited>(last)).Lines).Cleared);
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReturnShipmentNo == "PRT-1");
    }

    [Fact]
    public async Task OR162_reversing_the_matched_vendor_credit_makes_the_return_line_not_credited_again()
    {
        // Reading: purchase.reverse-credit-memo is the compensating command of the matched standalone credit memo, so the
        // return line is not credited again and GRNI = receipts not invoiced − returns not credited still holds.
        var kernel = NewKernel([.. Invoiced(), Or161(), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 12.00m))]);
        var memo = "PC-" + kernel.LastSequence(Company, "PC");

        Run(kernel, ReverseCreditMemo(memo, Nov(9)));

        Assert.Equal(-64.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        var row = Assert.Single(await NotInvoiced(kernel), r => r.ReturnShipmentNo == "PRT-1");
        Assert.Equal(("GR-1", 1), (row.ReceiptNo, row.ReceiptLineNo));
        Assert.Equal(-26.00m, row.Value);

        // ... and the return can be reversed now.
        Run(kernel, ReverseReturnToVendor("PRT-1", Nov(10)));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
    }

    [Fact]
    public void OR162_a_return_line_reference_without_the_Orders_module_is_refused()
    {
        // Reading: the return line matches through the same slot (purchase.receipt-match), so without a provider the line
        // is refused as a receipt reference is (OR63).
        var kernel = EmptyKernel(ModulesWithoutOrders());
        foreach (var command in Books())
        {
            Run(kernel, command);
        }

        var result = Refuse(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m)));

        Error(result, "purchase.receipt-matching-unavailable", "lines[0].returnShipmentNo");
    }

    [Fact]
    public void OR162_a_purchase_invoice_line_cannot_name_a_return_line()
    {
        // Reading: the return reference belongs to vendor credit memos (S3); an invoice line naming one is refused on it.
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        var result = Refuse(kernel, Invoice(V1, "A-79", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m)));

        Assert.Contains(result.Errors, e => e.Field == "lines[0].returnShipmentNo");
        Assert.Equal(-64.00m, Balance(kernel, Grni));
    }

    // --- OR163 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR163_a_vendor_credit_must_fit_the_return_line_and_a_return_must_fit_the_receipt_line()
    {
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        var over = Error(Refuse(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 3m, 13.00m))), "purchase.return-over-credited", "lines[0].quantity");
        Assert.Equal(2m, NumberArg(over, "notCredited"));

        Error(Refuse(kernel, VendorCredit(V2, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))), "purchase.return-vendor-mismatch", "lines[0].returnShipmentNo");

        var overReturn = Error(Refuse(kernel, ReturnToVendor(V1, Nov(8), PrtLine("GR-1", 1, 5m, A01))), "purchase.over-return", "lines[0].quantity");
        Assert.Equal((6m, 2m, 5m), (NumberArg(overReturn, "received"), NumberArg(overReturn, "returned"), NumberArg(overReturn, "requested")));

        Assert.Equal(-64.00m, Balance(kernel, Grni));
        Assert.Equal(1L, kernel.LastSequence(Company, PurchaseReturnSeries));
    }

    [Fact]
    public void OR163_the_lines_of_one_return_add_up_and_so_do_the_lines_of_one_vendor_credit()
    {
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        // GR-1 line 1: 6 received, 2 returned, 4 left; two lines of 3 each.
        Error(Refuse(kernel, ReturnToVendor(V1, Nov(8), PrtLine("GR-1", 1, 3m, A01), PrtLine("GR-1", 1, 3m, A01))), "purchase.over-return", "lines[1].quantity");

        // PRT-1 line 1: 2 not credited; two lines of 1 and 2.
        var error = Error(Refuse(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m), ForReturn("PRT-1", 1, 2m, 13.00m))), "purchase.return-over-credited", "lines[1].quantity");
        Assert.Equal(1m, NumberArg(error, "notCredited"));
    }

    // --- OR164 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR164_a_credited_return_cannot_be_reversed()
    {
        var kernel = NewKernel([.. Invoiced(), Or161(), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))]);

        var error = Error(Refuse(kernel, ReverseReturnToVendor("PRT-1", Nov(9))), "purchase.return-credited", "returnShipmentNo");

        // Reading (see the report): "credit the credit memo first" is done by reversing the vendor's credit memo.
        Assert.Equal("purchase.reverse-credit-memo", error.Suggestion?.Command);
        Assert.Equal(-90.00m, Balance(kernel, Grni));
    }

    // --- review m1 and m4 (#194) -------------------------------------------------------------------------------------

    [Fact]
    public void M1_once_the_vendor_has_credited_the_return_the_invoice_can_be_credited_again()
    {
        // PI-1 invoices GR-1's 6; PRT-1 returns 2 of them (invoiced, not credited). The invoice's credit memo is refused
        // while a return of its receipt is not credited (purchase.receipt-returned) ...
        var kernel = NewKernel([.. Invoiced(), Or161()]);
        Assert.Contains(Refuse(kernel, CreditMemo("PI-1", Nov(8))).Errors, e => e.Code == "purchase.receipt-returned");

        // ... still while the vendor has credited only 1 of the 2 ...
        Run(kernel, VendorCredit(V1, "CN-8", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m)));
        Assert.Contains(Refuse(kernel, CreditMemo("PI-1", Nov(8))).Errors, e => e.Code == "purchase.receipt-returned");

        // ... and allowed once the return is fully credited: the check counts only returns not yet credited.
        Run(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m)));
        var result = Run(kernel, CreditMemo("PI-1", Nov(9)));
        Assert.Single(result.Numbers);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public async Task MJ1_crediting_the_invoice_after_a_credited_return_gives_back_only_the_kept_units()
    {
        // Re-review MJ1 (#194): GR-1 6 × 12.50, PI-1 invoices 6 (clears 75.00), PRT-1 returns 2 invoiced, CN-8 and CN-9
        // credit them. The credit memo of PI-1 gives back the invoice's take less the returned, invoiced 2 and their
        // cleared value: 4 / 50.00, not 6 / 75.00.
        var kernel = NewKernel([
            .. Invoiced(), Or161(),
            VendorCredit(V1, "CN-8", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m)),
            VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m))]);
        Assert.Equal(-90.00m, Balance(kernel, Grni));

        Run(kernel, CreditMemo("PI-1", Nov(9)));

        Assert.Equal(-140.00m, Balance(kernel, Grni)); // GR-2 90.00 + GR-1's 4 kept, 50.00
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        var row = Assert.Single(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        Assert.Equal((4m, 50.00m, (string?)null), (row.Quantity, row.Value, row.ReturnShipmentNo));

        // Re-invoicing all 6 is over-invoicing: only the 4 kept are left.
        Assert.Contains(Refuse(kernel, Invoice(V1, "A-90", Nov(10), Matched("GR-1", 1, 6m, 12.50m))).Errors, e => e.Code == "purchase.receipt-over-invoiced");

        // Re-invoicing the 4 matches them and clears GR-1 exactly: GRNI is back to GR-2's 90.00.
        Run(kernel, Invoice(V1, "A-91", Nov(10), Matched("GR-1", 1, 4m, 12.50m)));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((0m, 0.00m), (line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Empty(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public async Task M4_the_received_not_invoiced_filter_by_receipt_includes_that_receipts_return_rows()
    {
        // GR-1 6 × 12.50 invoiced (PI-1), PRT-1 returns 2 (−26.00 not credited); GR-2 is not invoiced (90.00).
        var kernel = NewKernel([.. Invoiced(), Or161()]);

        var gr1 = await NotInvoiced(kernel, Filter(("receiptNo", "GR-1")));

        var row = Assert.Single(gr1);
        Assert.Equal(("GR-1", "PRT-1", -26.00m), (row.ReceiptNo, row.ReturnShipmentNo, row.Value));
        var gr2 = await NotInvoiced(kernel, Filter(("receiptNo", "GR-2")));
        Assert.Equal(90.00m, gr2.Sum(r => r.Value));
        Assert.All(gr2, r => Assert.Null(r.ReturnShipmentNo));
    }

    // --- OR165 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR165_reversing_a_return_brings_the_stock_back_at_the_return_value_and_gives_GRNI_back()
    {
        var result = Given([.. GPr(), Or160()]).When(ReverseReturnToVendor("PRT-1", Nov(7)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Empty(result.Executed.Numbers);
        var reversed = Assert.IsType<PurchaseReturnShipmentReversed>(Assert.Single(result.Executed.Events, e => e.Stream == Prt("PRT-1")).Event);
        Assert.Equal(("PRT-1", Nov(7)), (reversed.ReturnShipmentNo, reversed.PostingDate));

        // W/MAIN version 4: A-02 +1 at 12.50, follows the return line (version 3 line 1), kind reversal, document PRT-1.
        var row = Movement(kernel, W, Main, 4);
        Assert.NotNull(row);
        Assert.Equal((StockMovementKind.Reversal, "PRT-1", Nov(7)), (row.Kind, row.DocumentNo, row.PostingDate));
        var back = Assert.Single(row.Lines);
        Assert.Equal(((string?)A02, 1m, 12.50m, StockValuation.Follows), (back.Bin, back.Quantity, back.Value, back.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 3, 1), back.Paired);

        // Entry PRT-1 dated 7 Nov: 2110 −12.50 (V1), 1500 +12.50.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("PRT-1", Nov(7)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(Grni, -12.50m), L(InventoryAccount, 12.50m, W, Main));

        // GR-2 line 1 uninvoiced 4 / 50.00 again; GRNI −165.00.
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-2")).Lines, l => l.LineNo == 1);
        Assert.Equal((0m, 4m, 50.00m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));
        Assert.Equal(-165.00m, Balance(kernel, Grni));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(0m, Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Returned);
    }

    [Fact]
    public void OR165_the_reversal_follows_the_return_value_even_after_the_average_moved_and_needs_a_reason()
    {
        // A dearer stock receipt after the return moves the average; the reversal still brings back exactly 12.50.
        var kernel = NewKernel([.. GPr(), Or160(), new PostStockReceipt(Id(), Nov(7), Main, [new StockReceiptLine(W, 1m, 40.00m, A01)])]);

        Error(Refuse(kernel, ReverseReturnToVendor("PRT-1", Nov(8)), TestContexts.WithoutReason()), "kernel.reason-required");
        var result = Run(kernel, ReverseReturnToVendor("PRT-1", Nov(8)));

        AssertLines(Assert.Single(result.JournalEntries), L(Grni, -12.50m), L(InventoryAccount, 12.50m, W, Main));
        Assert.Equal((11m, 165.00m), Position(kernel, W, Main));
    }

    // --- OR166 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR166_a_returned_serial_must_be_one_the_receipt_line_received()
    {
        // As OR35: PO-1 S 2 × 350.00 at MAIN; GR-1 3 Nov receives SN-1 and SN-2 into A-02.
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Main, PoLine(S, 2m, 350.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(3), RcLine(1, 2m, A02, serials: ["SN-1", "SN-2"])));

        Error(Refuse(kernel, ReturnToVendor(V1, Nov(4), PrtLine("GR-1", 1, 1m, A02, serials: ["SN-9"]))), "purchase.return-serial-not-received", "lines[0].serials[0]");

        var result = Run(kernel, ReturnToVendor(V1, Nov(4), PrtLine("GR-1", 1, 1m, A02, serials: ["SN-2"])));

        Assert.Equal(350.00m, Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(result)).Lines).Value);
        var serial = kernel.State<StockSerialState>(InventoryStreams.Serial(Company, S, "SN-2"));
        Assert.NotNull(serial);
        Assert.False(serial.InStock);
        Assert.Equal(-350.00m, Balance(kernel, Grni));
    }
}
