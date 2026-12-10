using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// #593: the reversal of a credit memo of a matched invoice whose invoiced units were partly returned and credited by the
/// vendor. docs/specs/orders.md, <i>Purchase credit memos, their reversal, and receipt reversal</i>: the credit memo gives
/// the receipt line back the take the receipt recorded, so GRNI equals receipts not invoiced (here less the returned,
/// credited units, review MJ1); <c>purchase.reverse-credit-memo</c> "matches the lines again", posts "the same events and
/// price-difference rule as the invoice, on the reversal's date", and is refused <c>purchase.receipt-over-invoiced</c> when
/// another invoice has since invoiced the quantity. The invariant <i>reverse is undo</i>: an invoice credited and the
/// credit memo reversed leaves quantities and GRNI as before and, when nothing else touched the stock, every account to
/// the cent.
/// <para>
/// The path: G-PR; OR50 (PI-1 invoices GR-1 line 1, W 6 × 13.00: C 75.00, D 3.00, share +3.00); OR161 (PRT-1 returns 2 of
/// the invoiced units at 26.00); OR162 (the vendor's CN-9 credits the return line, 2 × 13.00); then the credit memo of PI-1,
/// which leaves the 2 returned, credited units out and gives back 4 / 50.00; then its reversal, which takes back exactly that
/// give-back (4 / 50.00), not the invoice's 6 / 75.00.
/// </para>
/// </summary>
public sealed class CreditMemoReversalAfterReturnTests
{
    private static readonly DateOnly MemoDate = Nov(9);
    private static readonly DateOnly ReversalDate = Nov(10);

    private static StreamId Gr(string no) => OrderStreams.PurchaseReceipt(Company, no);

    /// <summary>G-PR, OR50, OR161 and OR162's vendor credit of the return (CN-9, 2 × 13.00, 8 Nov).</summary>
    private static Command[] ReturnedAndCredited() =>
        [.. GPr(), Or50(), Or161(), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))];

    /// <summary>Every account's balance per (account, stock reference, party), zero sums left out.</summary>
    private static (string Account, string? Stock, string? Party, decimal Amount)[] TrialBalance(InMemoryKernel kernel) =>
        [.. PrimaryLines(kernel)
            .GroupBy(l => (l.Account, Stock: l.Stock?.ToString(), Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Key.Stock, g.Key.Party, Amount: g.Sum(l => l.Amount.Amount)))
            .Where(x => x.Amount != 0m)
            .OrderBy(x => x.Account, StringComparer.Ordinal)
            .ThenBy(x => x.Stock, StringComparer.Ordinal)
            .ThenBy(x => x.Party, StringComparer.Ordinal)];

    /// <summary>The kernel after the credit memo of PI-1, its number and the memo's give-back line on GR-1.</summary>
    private static (InMemoryKernel Kernel, string Memo, ReceiptInvoicedLine GiveBack) Credited()
    {
        var kernel = NewKernel(ReturnedAndCredited());
        var memo = No(Run(kernel, CreditMemo("PI-1", MemoDate)));
        var credited = Assert.Single(kernel.Log.Select(e => e.Event).OfType<PurchaseReceiptInvoiceCredited>(), e => e.CreditMemoNo == memo);
        return (kernel, memo, Assert.Single(credited.Lines));
    }

    [Fact]
    public async Task Reversing_the_credit_memo_that_left_the_returned_units_out_takes_back_only_its_give_back()
    {
        var kernel = NewKernel(ReturnedAndCredited());
        Assert.Equal(-90.00m, Balance(kernel, Grni)); // GR-2's 90.00; GR-1 fully invoiced, its return credited
        Assert.Equal((8m, 102.00m), Position(kernel, W, Main));
        var beforeMemo = TrialBalance(kernel);
        var invoicedBeforeMemo = Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced;

        // --- the credit memo of PI-1 (given) --------------------------------------------------------------------------
        var memoSeq = LastEntrySequence(kernel);
        var memoResult = RunSimulated(kernel, CreditMemo("PI-1", MemoDate));
        var memo = No(memoResult);
        var credited = Assert.IsType<PurchaseReceiptInvoiceCredited>(Assert.Single(memoResult.Events, e => e.Stream == Gr("GR-1")).Event);
        Assert.Equal(("GR-1", "PI-1", memo, MemoDate), (credited.ReceiptNo, credited.InvoiceNo, credited.CreditMemoNo, credited.PostingDate));
        var giveBack = Assert.Single(credited.Lines);

        // The give-back leaves the 2 returned, credited units out: 4 / 50.00 (the take the receipt recorded for the kept
        // units), not the invoice's 6 / 75.00, so GRNI equals receipts not invoiced (90.00 + 50.00).
        Assert.Equal((1, 4m, 50.00m, 2m), (giveBack.LineNo, giveBack.Quantity, giveBack.Cleared, giveBack.ReturnedQuantity));

        // The share leaves stock with the opposite sign of the invoice's +3.00 and at most its magnitude:
        // round(−3.00 × min(8, q) / q, 2) = −3.00 for q 6 or 4 (Q 8 ≥ q), capped at 3.00 (spec: credit memos).
        Assert.Equal(-3.00m, giveBack.Share);
        Assert.Equal(-140.00m, Balance(kernel, Grni));
        Assert.Equal((8m, 99.00m), Position(kernel, W, Main));
        var memoNet = NetOn(kernel, MemoDate, memoSeq);
        Assert.Contains(L(Grni, -50.00m), memoNet);
        Assert.Contains(L(InventoryAccount, -3.00m, W, Main), memoNet);
        Assert.Contains(L(Payables, 96.72m), memoNet); // Purchasing credits the invoice's lines as today
        var memoLine = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (memoLine.Returned, memoLine.NotInvoicedQuantity, memoLine.NotInvoicedValue));

        // --- when: the reversal of that credit memo -------------------------------------------------------------------
        var reversalSeq = LastEntrySequence(kernel);
        var result = RunSimulated(kernel, ReverseCreditMemo(memo, ReversalDate));

        // "matches the lines again": purchase.receipt-invoiced in GR-1, the original invoice, on the reversal's date.
        var invoiced = Assert.IsType<PurchaseReceiptInvoiced>(Assert.Single(result.Events, e => e.Stream == Gr("GR-1")).Event);
        Assert.Equal(("GR-1", "PO-1", "PI-1", ReversalDate), (invoiced.ReceiptNo, invoiced.OrderNo, invoiced.InvoiceNo, invoiced.PostingDate));
        var take = Assert.Single(invoiced.Lines);

        // It takes back exactly the memo's give-back (4 / 50.00), not the returned units (6 / 75.00).
        Assert.Equal((1, 1, W, Main), (take.LineNo, take.OrderLineNo, take.ItemNo, take.LocationCode));
        Assert.Equal((giveBack.Quantity, giveBack.Cleared), (take.Quantity, take.Cleared));
        Assert.Equal((4m, 50.00m), (take.Quantity, take.Cleared));
        Assert.Equal(take.Amount - take.Cleared, take.Difference); // D = A − C

        // The share moved back into stock undoes exactly the share the memo moved out (+3.00), on Q 8.
        Assert.Equal(-giveBack.Share, take.Share);
        Assert.Equal(3.00m, take.Share);
        Assert.Equal(8m, take.OnHand);
        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((StockMovementKind.PriceDifference, ReversalDate), (movement.Kind, movement.PostingDate));
        var movementLine = Assert.Single(Movement(kernel, W, Main, movement.Version)!.Lines);
        Assert.Equal((0m, 3.00m, StockValuation.Revalue), (movementLine.Quantity, movementLine.Value, movementLine.Valuation));

        // No other order stream is touched: the return and the vendor's credit of it stay as they are.
        Assert.DoesNotContain(result.Events, e => e.Stream == Prt("PRT-1"));
        Assert.Empty(Emitted<PurchaseReceiptInvoiceCredited>(result));

        // Postings: the reversal's net on its date is the memo's net with the sign turned, line for line.
        var reversalNet = NetOn(kernel, ReversalDate, reversalSeq);
        Assert.Equal(Sorted(memoNet.Select(l => (l.Account, -l.Amount, l.Stock))), reversalNet);
        Assert.Contains(L(Grni, 50.00m), reversalNet);
        Assert.Contains(L(InventoryAccount, 3.00m, W, Main), reversalNet);
        Assert.Contains(L(Payables, -96.72m), reversalNet);
        Assert.Contains(L(VatDeductible, 18.72m), reversalNet);
        Assert.Equal(0m, reversalNet.Sum(l => l.Amount));

        // Reverse is undo: quantities, GRNI and (nothing else touched W/MAIN) every account as before the memo.
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal(-90.00m, Balance(kernel, Grni, Party(V1)));
        Assert.Equal((8m, 102.00m), Position(kernel, W, Main));
        Assert.Equal(102.00m, StockBalance(kernel, W, Main));
        Assert.Equal(beforeMemo, TrialBalance(kernel));
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 0m, 0.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Empty(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        Assert.Equal(90.00m, (await NotInvoiced(kernel)).Sum(r => r.Value));
        Assert.Equal(invoicedBeforeMemo, Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void After_the_reversal_nothing_of_GR_1_is_left_to_invoice()
    {
        // The reversal took the 4 kept units back: GR-1 line 1 is fully invoiced again, so even 1 more is over-invoicing.
        var (kernel, memo, _) = Credited();
        Run(kernel, ReverseCreditMemo(memo, ReversalDate));

        var error = Error(Refuse(kernel, Invoice(V1, "A-92", Nov(11), Matched("GR-1", 1, 1m, 12.50m))), "purchase.receipt-over-invoiced", "lines[0].quantity");
        Assert.Equal((0m, 1m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
    }

    [Fact]
    public async Task After_the_reversal_the_invoice_can_be_credited_again_with_the_same_give_back()
    {
        // Reverse is undo: the state is as before the first memo, so a new memo of PI-1 gives back the same 4 / 50.00 (the
        // take the receipt recorded for PI-1, which the reversal re-took as 4 / 50.00), leaves the same 2 returned units out
        // and moves the same −3.00 out of stock.
        var (kernel, memo, giveBack) = Credited();
        Run(kernel, ReverseCreditMemo(memo, ReversalDate));

        var again = Run(kernel, CreditMemo("PI-1", Nov(11)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiceCredited>(again)).Lines);
        Assert.Equal((giveBack.Quantity, giveBack.Cleared, giveBack.Share, giveBack.ReturnedQuantity), (line.Quantity, line.Cleared, line.Share, line.ReturnedQuantity));
        Assert.Equal(-140.00m, Balance(kernel, Grni));
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));

        // Only the 4 kept units can be invoiced again (received 6 − returned 2), as after the first memo (MJ1).
        Assert.Contains(Refuse(kernel, Invoice(V1, "A-93", Nov(12), Matched("GR-1", 1, 6m, 12.50m))).Errors, e => e.Code == "purchase.receipt-over-invoiced");
    }

    [Fact]
    public void Reversing_the_credit_memo_after_its_give_back_was_invoiced_again_is_refused_for_the_give_back_quantity()
    {
        // OR76 on this path: another invoice (A-91) has since invoiced the 4 the memo gave back. The reversal would take the
        // memo's give-back, 4, of 0 not invoiced; it is refused, and it asks for 4, not the invoice's 6.
        var (kernel, memo, _) = Credited();
        Run(kernel, Invoice(V1, "A-91", Nov(10), Matched("GR-1", 1, 4m, 12.50m)));
        Assert.Equal(-90.00m, Balance(kernel, Grni));

        var error = Error(Refuse(kernel, ReverseCreditMemo(memo, Nov(11))), "purchase.receipt-over-invoiced", "creditMemoNo");

        Assert.Equal(("GR-1", 1m, 0m, 4m), (Arg(error, "receipt"), NumberArg(error, "line"), NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
    }

    [Fact]
    public void Reversing_the_credit_memo_after_part_of_its_give_back_was_invoiced_again_is_refused()
    {
        // Boundary: A-91 invoices 3 of the 4 given back, so 1 is not invoiced and the reversal's 4 does not fit.
        var (kernel, memo, _) = Credited();
        Run(kernel, Invoice(V1, "A-91", Nov(10), Matched("GR-1", 1, 3m, 12.50m)));

        var error = Error(Refuse(kernel, ReverseCreditMemo(memo, Nov(11))), "purchase.receipt-over-invoiced", "creditMemoNo");

        Assert.Equal(("GR-1", 1m, 1m, 4m), (Arg(error, "receipt"), NumberArg(error, "line"), NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
    }

    [Fact]
    public void A_second_reversal_of_the_same_credit_memo_is_refused_and_posts_nothing()
    {
        var (kernel, memo, _) = Credited();
        Run(kernel, ReverseCreditMemo(memo, ReversalDate));
        var balances = TrialBalance(kernel);

        var result = Refuse(kernel, ReverseCreditMemo(memo, Nov(11)));

        // standalone-credit-memos.md SCM22 names the code for a credit memo reversed again (see the report).
        Error(result, "purchase-credit-memo.already-reversed", "creditMemoNo");
        Assert.DoesNotContain(result.Errors, e => e.Code == "purchase.receipt-over-invoiced");
        Assert.Equal(balances, TrialBalance(kernel));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
    }

    // --- review follow-ups (#593) --------------------------------------------------------------------------------------

    /// <summary>What a reader can see of GR-1 line 1, W/MAIN, PO-1 line 1, GRNI and every account balance.</summary>
    private static async Task<string> Observable(InMemoryKernel kernel)
    {
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        var rows = await NotInvoiced(kernel);
        return Json(new
        {
            receipt = new { line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue },
            invoiced = Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced,
            stock = Position(kernel, W, Main),
            notInvoiced = rows.Select(r => new { r.ReceiptNo, r.ReceiptLineNo, r.ReturnShipmentNo, r.Quantity, r.Value }).OrderBy(r => r.ReceiptNo, StringComparer.Ordinal).ThenBy(r => r.ReceiptLineNo).ThenBy(r => r.ReturnShipmentNo, StringComparer.Ordinal),
            balances = TrialBalance(kernel),
        });
    }

    /// <summary>The give-back lines a credit memo emitted in GR-1, as (line, quantity, cleared, share, returned quantity).</summary>
    private static (int LineNo, decimal Quantity, decimal Cleared, decimal Share, decimal Returned)[] GiveBacks(ExecutionResult result) =>
        [.. result.Events.Where(e => e.Stream == Gr("GR-1")).Select(e => e.Event).OfType<PurchaseReceiptInvoiceCredited>()
            .SelectMany(e => e.Lines).Select(l => (l.LineNo, l.Quantity, l.Cleared, l.Share, l.ReturnedQuantity))];

    /// <summary>GR-1 line 1 = W 6 for 75.00 is invoiced by PI-1 in two lines of 3 × 13.00 (C 37.50 + 37.50, D 1.50 + 1.50).</summary>
    private static PostPurchaseInvoice TwoLineInvoice() =>
        Invoice(V1, "A-80", Nov(5), Matched("GR-1", 1, 3m, 13.00m), Matched("GR-1", 1, 3m, 13.00m));

    /// <summary>
    /// G-PR; PI-1 by <see cref="TwoLineInvoice"/>; PRT-1 returns 4 invoiced units of GR-1 line 1 at their invoiced cost
    /// round(78.00 × 4 / 6, 2) = 52.00; the vendor's CN-9 credits them, 4 × 13.00. GR-1 keeps 2 invoiced units (26.00).
    /// </summary>
    private static Command[] TwoLinesReturnedAndCredited() =>
        [.. GPr(), TwoLineInvoice(), ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 4m, A01)), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 4m, 13.00m))];

    [Fact]
    public async Task Two_invoice_lines_on_one_receipt_line_the_reversal_restores_the_state_before_the_memo()
    {
        var kernel = NewKernel(TwoLinesReturnedAndCredited());
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((6m, 76.00m), Position(kernel, W, Main)); // 128.00 − 52.00
        var beforeMemo = await Observable(kernel);

        var memo = RunSimulated(kernel, CreditMemo("PI-1", MemoDate));
        var giveBacks = GiveBacks(memo);

        // The memo gives back only the 2 kept units, 25.00 of the receipt's take, and leaves the 4 returned units out.
        Assert.Equal((2m, 25.00m, 4m), (giveBacks.Sum(g => g.Quantity), giveBacks.Sum(g => g.Cleared), giveBacks.Sum(g => g.Returned)));
        Assert.All(giveBacks, g => Assert.Equal(1, g.LineNo));
        Assert.Equal(-115.00m, Balance(kernel, Grni)); // 90.00 + 25.00

        var reversal = RunSimulated(kernel, ReverseCreditMemo(No(memo), ReversalDate));

        // The reversal takes back exactly the memo's give-back, 2 / 25.00, and undoes its shares.
        var takes = Assert.Single(Emitted<PurchaseReceiptInvoiced>(reversal)).Lines;
        Assert.Equal((2m, 25.00m), (takes.Sum(t => t.Quantity), takes.Sum(t => t.Cleared)));
        Assert.Equal(-giveBacks.Sum(g => g.Share), takes.Sum(t => t.Share));
        Assert.Equal(beforeMemo, await Observable(kernel));
        Assert.Equal(StockBalance(kernel, W, Main), Position(kernel, W, Main).Value);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void Two_invoice_lines_on_one_receipt_line_a_second_memo_after_the_reversal_gives_back_what_the_first_did()
    {
        var kernel = NewKernel(TwoLinesReturnedAndCredited());
        var first = Run(kernel, CreditMemo("PI-1", MemoDate));
        Run(kernel, ReverseCreditMemo(No(first), ReversalDate));

        var second = Run(kernel, CreditMemo("PI-1", Nov(11)));

        Assert.Equal(GiveBacks(first), GiveBacks(second));
        Assert.Equal(2m, GiveBacks(second).Sum(g => g.Quantity));
        Assert.Equal(-115.00m, Balance(kernel, Grni));
        Assert.Contains(Refuse(kernel, Invoice(V1, "A-93", Nov(12), Matched("GR-1", 1, 3m, 12.50m))).Errors, e => e.Code == "purchase.receipt-over-invoiced");
    }

    [Fact]
    public async Task Two_invoice_lines_on_one_receipt_line_returning_the_kept_units_after_the_reversal_takes_them_at_their_invoiced_value()
    {
        // After the memo and its reversal, the 2 kept units are invoiced, not credited: a return takes them at their invoiced
        // cost, what the invoice still holds of GR-1 line 1, 78.00 − 52.00 = 26.00, not at 0 and not as uninvoiced.
        var kernel = NewKernel(TwoLinesReturnedAndCredited());
        var memo = No(Run(kernel, CreditMemo("PI-1", MemoDate)));
        Run(kernel, ReverseCreditMemo(memo, ReversalDate));

        var result = Run(kernel, ReturnToVendor(V1, Nov(11), PrtLine("GR-1", 1, 2m, A01)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(result)).Lines);
        Assert.Equal((2m, 0m, 0.00m, 2m, 26.00m), (line.Quantity, line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));
        Assert.Equal((4m, 50.00m), Position(kernel, W, Main)); // GR-2's 4 at 12.50
        Assert.Equal(50.00m, StockBalance(kernel, W, Main));

        // GRNI = receipts not invoiced (90.00) − returns not credited (the new 26.00).
        Assert.Equal(-64.00m, Balance(kernel, Grni));
        Assert.Equal(64.00m, (await NotInvoiced(kernel)).Sum(r => r.Value));
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((6m, 0m, 0.00m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));
        LedgerAssert.Balanced(kernel);
    }

    /// <summary>G-PR; OR50; PRT-1 returns all 6 of GR-1 line 1 (invoiced cost 78.00); the vendor's CN-9 credits them.</summary>
    private static Command[] AllReturnedAndCredited() =>
        [.. GPr(), Or50(), ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 6m, A01)), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 6m, 13.00m))];

    [Fact]
    public async Task All_invoiced_units_returned_and_credited_the_memo_its_reversal_and_a_second_memo_give_back_nothing()
    {
        var kernel = NewKernel(AllReturnedAndCredited());
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((4m, 50.00m), Position(kernel, W, Main)); // 128.00 − 78.00
        var beforeMemo = await Observable(kernel);

        var first = RunSimulated(kernel, CreditMemo("PI-1", MemoDate));

        // Nothing kept to give back: quantity 0, nothing cleared, the 6 returned units left out; GRNI does not move.
        var firstBacks = GiveBacks(first);
        Assert.Equal((0m, 0.00m, 6m), (firstBacks.Sum(g => g.Quantity), firstBacks.Sum(g => g.Cleared), firstBacks.Sum(g => g.Returned)));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        var afterMemo = await Observable(kernel);

        var reversal = RunSimulated(kernel, ReverseCreditMemo(No(first), ReversalDate));
        Assert.Equal(0m, Emitted<PurchaseReceiptInvoiced>(reversal).SelectMany(e => e.Lines).Sum(l => l.Quantity));
        Assert.Equal(beforeMemo, await Observable(kernel));

        var second = Run(kernel, CreditMemo("PI-1", Nov(11)));

        Assert.Equal(firstBacks, GiveBacks(second));
        Assert.Equal(afterMemo, await Observable(kernel));
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((6m, 0m, 0.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReceiptNo == "GR-1");

        // Nothing is left to invoice: not even 1 unit of GR-1 line 1.
        var error = Error(Refuse(kernel, Invoice(V1, "A-94", Nov(12), Matched("GR-1", 1, 1m, 12.50m))), "purchase.receipt-over-invoiced", "lines[0].quantity");
        Assert.Equal((0m, 1m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        LedgerAssert.Balanced(kernel);
    }
}
