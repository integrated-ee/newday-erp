using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// #605: a return reversed after a credit memo that left its units out was reversed. docs/specs/orders.md, <i>Purchase
/// credit memos, their reversal, and receipt reversal</i>: a credit memo of a matched invoice gives the receipt line back
/// the take the receipt recorded for the invoice, so GRNI equals receipts not invoiced at every step; units returned and
/// credited by the vendor are left out only while they are returned (review MJ1). The invariants <i>GRNI = receipts not
/// invoiced</i> and <i>reverse is undo</i>.
/// <para>
/// The path P: G-PR; OR50 (PI-1 invoices GR-1 line 1, W 6 × 13.00: C 75.00, D 3.00, share +3.00); OR161 (PRT-1 returns 2
/// of the invoiced units at 26.00); OR162 (the vendor's CN-9 credits them, 2 × 13.00); M1, the credit memo of PI-1, gives
/// back 4 / 50.00 and leaves the 2 returned units out; M1 is reversed; CN-9 is reversed; PRT-1 is reversed (OR164 allows it
/// once CN-9 is reversed). All 6 units are back in stock and invoiced by PI-1, nothing of GR-1 is returned.
/// </para>
/// </summary>
public sealed class ReturnReversalAfterCreditMemoReversalTests
{
    private static StreamId Gr(string no) => OrderStreams.PurchaseReceipt(Company, no);

    /// <summary>Every account's balance per (account, stock reference, party), zero sums left out.</summary>
    private static (string Account, string? Stock, string? Party, decimal Amount)[] TrialBalance(InMemoryKernel kernel) =>
        [.. PrimaryLines(kernel)
            .GroupBy(l => (l.Account, Stock: l.Stock?.ToString(), Party: l.Party?.ToString()))
            .Select(g => (g.Key.Account, g.Key.Stock, g.Key.Party, Amount: g.Sum(l => l.Amount.Amount)))
            .Where(x => x.Amount != 0m)
            .OrderBy(x => x.Account, StringComparer.Ordinal)
            .ThenBy(x => x.Stock, StringComparer.Ordinal)
            .ThenBy(x => x.Party, StringComparer.Ordinal)];

    /// <summary>What a reader can see of GR-1 line 1, W/MAIN, PO-1 line 1, the not-invoiced rows and every account balance.</summary>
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

    /// <summary>The takes an invoice (or a credit memo reversal) emitted in GR-1, as (line, quantity, cleared, share).</summary>
    private static (int LineNo, decimal Quantity, decimal Cleared, decimal Share)[] Takes(ExecutionResult result) =>
        [.. result.Events.Where(e => e.Stream == Gr("GR-1")).Select(e => e.Event).OfType<PurchaseReceiptInvoiced>()
            .SelectMany(e => e.Lines).Select(l => (l.LineNo, l.Quantity, l.Cleared, l.Share))];

    /// <summary>GRNI equals minus what <c>purchase.received-not-invoiced</c> shows, in total and for V1.</summary>
    private static async Task AssertGrniEqualsNotInvoiced(InMemoryKernel kernel, decimal expectedNotInvoiced)
    {
        Assert.Equal(expectedNotInvoiced, (await NotInvoiced(kernel)).Sum(r => r.Value));
        Assert.Equal(-expectedNotInvoiced, Balance(kernel, Grni));
        Assert.Equal(-expectedNotInvoiced, Balance(kernel, Grni, Party(V1)));
    }

    /// <summary>
    /// The path P. Each step must commit; the preconditions the issue names are pinned on the way (M1 leaves the 2 returned
    /// units out and gives back 4 / 50.00).
    /// </summary>
    private static InMemoryKernel PathP()
    {
        var kernel = NewKernel([.. GPr(), Or50(), Or161()]);
        var cn9 = No(Run(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))));

        var m1 = Run(kernel, CreditMemo("PI-1", Nov(9)));
        Assert.Equal([(1, 4m, 50.00m, -3.00m, 2m)], GiveBacks(m1));
        Run(kernel, ReverseCreditMemo(No(m1), Nov(10)));
        Run(kernel, ReverseCreditMemo(cn9, Nov(11)));
        Run(kernel, ReverseReturnToVendor("PRT-1", Nov(12)));
        return kernel;
    }

    /// <summary>P, then M2 (the new credit memo of PI-1, 13 Nov), simulated and executed; its result.</summary>
    private static (InMemoryKernel Kernel, ExecutionResult M2) PathPAndM2()
    {
        var kernel = PathP();
        return (kernel, RunSimulated(kernel, CreditMemo("PI-1", Nov(13))));
    }

    // --- scenario 1: after P --------------------------------------------------------------------------------------------

    [Fact]
    public async Task After_P_GR_1_is_fully_invoiced_nothing_is_returned_and_every_account_is_as_after_the_invoice()
    {
        var kernel = PathP();

        // Reverse is undo: PRT-1, CN-9 and M1 are each reversed, so everything a reader can see equals the state right
        // after PI-1 (G-PR and OR50): the receipt line, the order line, stock, the not-invoiced rows and every account.
        var reference = NewKernel([.. GPr(), Or50()]);
        Assert.Equal(await Observable(reference), await Observable(kernel));

        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((6m, 0m, 0m, 0.00m), (line.Quantity, line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Contains("PI-1", line.Invoices);
        Assert.Equal(6m, Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced);
        Assert.Empty(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReturnShipmentNo is not null);

        // GRNI = receipts not invoiced: only GR-2 (50.00 + 40.00) is open.
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);

        // Inventory = value on hand: W/MAIN 10 at 125.00 + PI-1's share 3.00.
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        Assert.Equal(128.00m, StockBalance(kernel, W, Main));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 2: M2 gives back all 6 at 75.00 -----------------------------------------------------------------------

    [Fact]
    public async Task After_P_a_new_credit_memo_of_PI_1_gives_back_all_6_at_the_full_receipt_value()
    {
        var kernel = PathP();
        var seq = LastEntrySequence(kernel);

        var m2 = RunSimulated(kernel, CreditMemo("PI-1", Nov(13)));

        // Nothing of GR-1 is returned any more, so nothing is left out: 6 / 75.00 (the take PI-1 holds), not 4 / 50.00.
        // The share leaves stock with the opposite sign of PI-1's +3.00 and at most its magnitude: Q 10 ≥ 6, so −3.00.
        Assert.Equal([(1, 6m, 75.00m, -3.00m, 0m)], GiveBacks(m2));

        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((0m, 6m, 75.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));

        // GRNI = receipts not invoiced: GR-2's 90.00 + GR-1's 75.00.
        await AssertGrniEqualsNotInvoiced(kernel, 165.00m);
        var row = Assert.Single(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        Assert.Equal((6m, 75.00m, (string?)null), (row.Quantity, row.Value, row.ReturnShipmentNo));

        // Exact postings of M2: Purchasing credits PI-1's lines (6 × 13.00 + VAT 24 %), GRNI gets back the full 75.00 and
        // the whole D 3.00 leaves stock, so nothing lands on the price-difference account (no 25.00 there).
        Assert.Equal(
            Sorted([L(Grni, -75.00m), L(InventoryAccount, -3.00m, W, Main), L(Payables, 96.72m), L(VatDeductible, -18.72m)]),
            NetOn(kernel, Nov(13), seq));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));

        // Inventory = value on hand: 10 at 128.00 − 3.00.
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(125.00m, StockBalance(kernel, W, Main));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public async Task After_P_and_M2_the_kernel_state_equals_crediting_PI_1_without_the_return_history()
    {
        // Returned invoiced quantity is 0 and never negative after M2: the state equals the plain path G-PR, OR50, credit
        // memo of PI-1 (where nothing was ever returned), every account and read included.
        var (kernel, _) = PathPAndM2();
        var reference = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(13))]);

        Assert.Equal(await Observable(reference), await Observable(kernel));
    }

    [Fact]
    public async Task After_P_and_M2_a_return_of_2_takes_them_as_not_invoiced_at_the_receipt_value()
    {
        // A negative returned invoiced quantity would show here: after M2 all 6 of GR-1 are not invoiced, so a return of 2
        // is wholly the uninvoiced part, at round(75.00 × 2 / 6, 2) = 25.00, and nothing of it is invoiced.
        var (kernel, _) = PathPAndM2();

        var result = Run(kernel, ReturnToVendor(V1, Nov(14), PrtLine("GR-1", 1, 2m, A01)));

        var line = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(result)).Lines);
        Assert.Equal((2m, 2m, 25.00m, 0m, 0.00m), (line.Quantity, line.UninvoicedQuantity, line.UninvoicedValue, line.InvoicedQuantity, line.InvoicedValue));
        var receiptLine = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (receiptLine.Returned, receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue));
        await AssertGrniEqualsNotInvoiced(kernel, 140.00m);
        Assert.Equal((8m, 100.00m), Position(kernel, W, Main));
        Assert.Equal(100.00m, StockBalance(kernel, W, Main));
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 3: a new invoice of 6 after M2 ------------------------------------------------------------------------

    [Fact]
    public async Task After_P_and_M2_a_new_invoice_of_all_6_is_accepted_and_clears_GR_1()
    {
        var (kernel, _) = PathPAndM2();

        var pi2 = RunSimulated(kernel, Invoice(V1, "A-95", Nov(14), Matched("GR-1", 1, 6m, 12.50m)));

        // The take is all of GR-1's not-invoiced 6 / 75.00, D 0, so no share.
        Assert.Equal([(1, 6m, 75.00m, 0.00m)], Takes(pi2));
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((0m, 0m, 0.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Empty(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));

        // ... and GR-1 is then fully invoiced: one more unit is over-invoicing.
        var error = Error(Refuse(kernel, Invoice(V1, "A-96", Nov(15), Matched("GR-1", 1, 1m, 12.50m))), "purchase.receipt-over-invoiced", "lines[0].quantity");
        Assert.Equal((0m, 1m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 4: reversing M2 is undo -------------------------------------------------------------------------------

    [Fact]
    public async Task After_P_reversing_M2_restores_every_balance_stock_value_and_receipt_line()
    {
        var kernel = PathP();
        var beforeM2 = await Observable(kernel);
        var m2 = RunSimulated(kernel, CreditMemo("PI-1", Nov(13)));

        var reversal = RunSimulated(kernel, ReverseCreditMemo(No(m2), Nov(14)));

        // It takes back exactly M2's give-back and undoes its share.
        var giveBack = Assert.Single(GiveBacks(m2));
        Assert.Equal([(1, giveBack.Quantity, giveBack.Cleared, -giveBack.Share)], Takes(reversal));
        Assert.Equal([(1, 6m, 75.00m, 3.00m)], Takes(reversal));

        Assert.Equal(beforeM2, await Observable(kernel));
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
        Assert.Equal(128.00m, StockBalance(kernel, W, Main));
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 5: one of two returns reversed ------------------------------------------------------------------------

    /// <summary>
    /// G-PR; OR50; PRT-1 and PRT-2 each return 1 invoiced unit of GR-1 line 1 at round(78.00 × 1 / 6, 2) = 13.00; the
    /// vendor's CN-9 and CN-10 credit them (1 × 13.00 each); M1 of PI-1 gives back 4 / 50.00 and leaves 2 out; M1 is
    /// reversed; CN-9 and PRT-1 are reversed. PRT-2 and CN-10 stand: 1 unit of GR-1 is still returned and credited.
    /// </summary>
    private static InMemoryKernel OneOfTwoReturnsReversed()
    {
        var kernel = NewKernel([.. GPr(), Or50()]);
        Assert.Equal("PRT-1", No(Run(kernel, ReturnToVendor(V1, Nov(6), PrtLine("GR-1", 1, 1m, A01)))));
        Assert.Equal("PRT-2", No(Run(kernel, ReturnToVendor(V1, Nov(7), PrtLine("GR-1", 1, 1m, A01)))));
        var cn9 = No(Run(kernel, VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 1m, 13.00m))));
        Run(kernel, VendorCredit(V1, "CN-10", Nov(8), ForReturn("PRT-2", 1, 1m, 13.00m)));

        var m1 = Run(kernel, CreditMemo("PI-1", Nov(9)));
        Assert.Equal([(1, 4m, 50.00m, -3.00m, 2m)], GiveBacks(m1));
        Run(kernel, ReverseCreditMemo(No(m1), Nov(10)));
        Run(kernel, ReverseCreditMemo(cn9, Nov(11)));
        Run(kernel, ReverseReturnToVendor("PRT-1", Nov(12)));
        return kernel;
    }

    [Fact]
    public async Task One_of_two_returns_reversed_a_new_credit_memo_gives_back_5_and_leaves_the_one_still_returned_unit_out()
    {
        var kernel = OneOfTwoReturnsReversed();

        // Before M2: GR-1 6 invoiced, 1 returned (PRT-2, credited by CN-10); W/MAIN 125.00 + 3.00 − 13.00 = 115.00.
        var before = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((1m, 0m, 0.00m), (before.Returned, before.NotInvoicedQuantity, before.NotInvoicedValue));
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);
        Assert.Equal((9m, 115.00m), Position(kernel, W, Main));

        var seq = LastEntrySequence(kernel);
        var m2 = RunSimulated(kernel, CreditMemo("PI-1", Nov(13)));

        // 5 kept units at round(75.00 × 5 / 6, 2) = 62.50; the 1 still-returned unit left out; share −3.00 (Q 9 ≥ q).
        Assert.Equal([(1, 5m, 62.50m, -3.00m, 1m)], GiveBacks(m2));
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((1m, 5m, 62.50m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));

        // GRNI = receipts not invoiced: 90.00 + 62.50; the credited return PRT-2 has no row.
        await AssertGrniEqualsNotInvoiced(kernel, 152.50m);
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReturnShipmentNo is not null);

        // Postings: PI-1's lines credited in full; GRNI −62.50; stock −3.00; the left-out unit's 12.50 of C (credited by
        // both CN-10 and M2) stays on the price-difference account, as for the 2 units on #593's path.
        Assert.Equal(
            Sorted([L(Grni, -62.50m), L(InventoryAccount, -3.00m, W, Main), L(Payables, 96.72m), L(PriceDifference, -12.50m), L(VatDeductible, -18.72m)]),
            NetOn(kernel, Nov(13), seq));
        Assert.Equal((9m, 112.00m), Position(kernel, W, Main));
        Assert.Equal(112.00m, StockBalance(kernel, W, Main));

        // Returned invoiced quantity is 0 after M2, not negative: exactly the 5 kept units can be invoiced again.
        var error = Error(Refuse(kernel, Invoice(V1, "A-97", Nov(14), Matched("GR-1", 1, 6m, 12.50m))), "purchase.receipt-over-invoiced", "lines[0].quantity");
        Assert.Equal((5m, 6m), (NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
        var pi2 = Run(kernel, Invoice(V1, "A-97", Nov(14), Matched("GR-1", 1, 5m, 12.50m)));
        Assert.Equal([(1, 5m, 62.50m, 0.00m)], Takes(pi2));
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 6: a new return after P -------------------------------------------------------------------------------

    [Fact]
    public async Task After_P_a_new_return_credited_by_the_vendor_is_left_out_by_a_new_credit_memo()
    {
        var kernel = PathP();

        // PRT-2 (the issue's PRT-3) returns 2 invoiced units at PI-1's cost round(78.00 × 2 / 6, 2) = 26.00; CN-11 credits them.
        var prt = Run(kernel, ReturnToVendor(V1, Nov(13), PrtLine("GR-1", 1, 2m, A01)));
        var prtNo = No(prt);
        var prtLine = Assert.Single(Assert.Single(Emitted<PurchaseReturnShipmentPosted>(prt)).Lines);
        Assert.Equal((0m, 0.00m, 2m, 26.00m), (prtLine.UninvoicedQuantity, prtLine.UninvoicedValue, prtLine.InvoicedQuantity, prtLine.InvoicedValue));
        Run(kernel, VendorCredit(V1, "CN-11", Nov(14), ForReturn(prtNo, 1, 2m, 13.00m)));
        await AssertGrniEqualsNotInvoiced(kernel, 90.00m);
        Assert.Equal((8m, 102.00m), Position(kernel, W, Main));

        var m2 = RunSimulated(kernel, CreditMemo("PI-1", Nov(15)));

        // As M1 on the same facts: 4 / 50.00 given back, the 2 returned units left out (not 4 left out, not 2 given back).
        Assert.Equal([(1, 4m, 50.00m, -3.00m, 2m)], GiveBacks(m2));
        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue));
        await AssertGrniEqualsNotInvoiced(kernel, 140.00m);
        Assert.Equal((8m, 99.00m), Position(kernel, W, Main));
        Assert.Equal(99.00m, StockBalance(kernel, W, Main));
        LedgerAssert.Balanced(kernel);
    }

    // --- scenario 7: a reversal event stored before #605 ----------------------------------------------------------------

    [Fact]
    public async Task A_reversal_event_stored_before_605_without_ReturnedCleared_still_gives_back_4_at_50_and_leaves_2_out()
    {
        // The reference: G-PR, OR50, PRT-1, CN-9, M1 and M1's reversal, all run as commands (the return stands).
        var reference = NewKernel([.. GPr(), Or50(), Or161(), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))]);
        var m1 = Run(reference, CreditMemo("PI-1", Nov(9)));
        Assert.Equal([(1, 4m, 50.00m, -3.00m, 2m)], GiveBacks(m1));
        var m1Net = NetOn(reference, Nov(9));
        var reversal = Run(reference, ReverseCreditMemo(No(m1), Nov(10)));
        var stored = Assert.Single(reversal.Events, e => e.Stream == Gr("GR-1") && e.Event is PurchaseReceiptInvoiced);
        Assert.Equal(2m, Assert.Single(((PurchaseReceiptInvoiced)stored.Event).Lines).ReturnedQuantity);

        // The legacy kernel: the same commands up to M1, then the reversal's events as stored before #605: the take of
        // GR-1 carries ReturnedQuantity 2 but no ReturnedCleared (0, the field's default). The harness seeds events only
        // (InMemoryKernel.Seed), so the reversal's journal entry is not in this kernel: balances are compared as M2's own
        // movements below.
        var kernel = NewKernel([.. GPr(), Or50(), Or161(), VendorCredit(V1, "CN-9", Nov(8), ForReturn("PRT-1", 1, 2m, 13.00m))]);
        Assert.Equal(GiveBacks(m1), GiveBacks(Run(kernel, CreditMemo("PI-1", Nov(9)))));
        foreach (var e in reversal.Events)
        {
            var legacy = e.Event is PurchaseReceiptInvoiced invoiced && e.Stream == Gr("GR-1")
                ? invoiced with { Lines = [.. invoiced.Lines.Select(l => l with { ReturnedCleared = 0m })] }
                : e.Event;
            kernel.Seed(e.Stream, legacy);
        }

        var receiptBefore = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 0m, 0.00m), (receiptBefore.Returned, receiptBefore.NotInvoicedQuantity, receiptBefore.NotInvoicedValue));
        var grniBefore = Balance(kernel, Grni);
        var priceDifferenceBefore = Balance(kernel, PriceDifference);
        var seq = LastEntrySequence(kernel);

        // When: M2 of PI-1.
        var m2 = RunSimulated(kernel, CreditMemo("PI-1", Nov(11)));

        // Then: exactly as on main before this change: 4 / 50.00 given back, the 2 returned units left out (not 4 / 33.33).
        Assert.Equal([(1, 4m, 50.00m, -3.00m, 2m)], GiveBacks(m2));
        var receipt = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((2m, 4m, 50.00m), (receipt.Returned, receipt.NotInvoicedQuantity, receipt.NotInvoicedValue));
        var row = Assert.Single(await NotInvoiced(kernel, Filter(("receiptNo", "GR-1"))));
        Assert.Equal((4m, 50.00m), (row.Quantity, row.Value));

        // GRNI moves by exactly what receipts not invoiced moved (50.00), and M2 posts what M1 posted on the same facts:
        // nothing extra lands on the price-difference account.
        Assert.Equal(-50.00m, Balance(kernel, Grni) - grniBefore);
        Assert.Equal(m1Net, NetOn(kernel, Nov(11), seq));
        Assert.Equal(m1Net.Where(l => l.Account == PriceDifference).Sum(l => l.Amount), Balance(kernel, PriceDifference) - priceDifferenceBefore);

        // And the same M2 on the reference kernel (the reversal as stored today) gives the same give-back.
        Assert.Equal(GiveBacks(m2), GiveBacks(Run(reference, CreditMemo("PI-1", Nov(11)))));
    }
}
