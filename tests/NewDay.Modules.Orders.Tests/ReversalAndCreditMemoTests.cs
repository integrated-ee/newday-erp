using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>docs/specs/orders.md §5 Reversal and credit memos on the purchase side (O1): OR70–OR79.</summary>
public sealed class ReversalAndCreditMemoTests
{
    private static StreamId Pr(string no) => OrderStreams.PurchaseReceipt(Company, no);

    private static StreamId Po(string no) => OrderStreams.PurchaseOrder(Company, no);

    // --- OR70 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR70_reversing_a_receipt_takes_the_stock_back_zeroes_its_GRNI_keeps_its_number_and_reopens_outstanding()
    {
        var result = Given(GPr()).When(ReverseReceipt("GR-2", Nov(5)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;

        Assert.Empty(result.Executed.Numbers);
        var reversed = Assert.IsType<PurchaseReceiptReversed>(Assert.Single(result.Executed.Events, e => e.Stream == Pr("GR-2")).Event);
        Assert.Equal(("GR-2", Nov(5)), (reversed.ReceiptNo, reversed.PostingDate));
        var orderEvent = Assert.IsType<PurchaseOrderReceiptReversed>(Assert.Single(result.Executed.Events, e => e.Stream == Po("PO-1")).Event);
        Assert.Equal(("PO-1", "GR-2"), (orderEvent.OrderNo, orderEvent.ReceiptNo));
        Assert.Equal(new[] { (1, 4m), (2, 4m) }, orderEvent.Lines.Select(l => (l.LineNo, Math.Abs(l.Quantity))).OrderBy(l => l.LineNo));

        // W/MAIN version 3: A-02 −4, −50.00, fixed to version 2 line 1; W/SHOP −4, −40.00.
        var main = Assert.Single(Movement(kernel, W, Main, 3)!.Lines);
        Assert.Equal(((string?)A02, -4m, -50.00m, StockValuation.Fixed), (main.Bin, main.Quantity, main.Value, main.Valuation));
        Assert.Equal(new StockLineRef(W, Main, 2, 1), main.Paired);
        Assert.Equal(StockMovementKind.Reversal, Movement(kernel, W, Main, 3)!.Kind);
        Assert.Equal("GR-2", Movement(kernel, W, Main, 3)!.DocumentNo);
        var shop = Assert.Single(Movement(kernel, W, Shop, 2)!.Lines);
        Assert.Equal((-4m, -40.00m), (shop.Quantity, shop.Value));
        Assert.Equal(new StockLineRef(W, Shop, 1, 1), shop.Paired);

        // Entry GR-2 dated 5 Nov.
        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal(("GR-2", Nov(5)), (entry.DocumentNo, entry.PostingDate));
        AssertLines(entry, L(Grni, 50.00m), L(Grni, 40.00m), L(InventoryAccount, -50.00m, W, Main), L(InventoryAccount, -40.00m, W, Shop));
        Assert.All(entry.Lines.Where(l => l.Account == Grni), l => Assert.Equal(Party(V1), l.Party));
        Assert.Equal(DimensionSets.IdOf(DeptOf("OPS")), Assert.Single(entry.Lines, l => l.Account == Grni && l.Amount.Amount == 40.00m).Dimensions.DimensionSetId);

        var order = await OrderView(kernel, "PO-1");
        Assert.Equal(new[] { 4m, 4m }, order.Lines.OrderBy(l => l.LineNo).Select(l => l.Outstanding));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReceiptNo == "GR-2");
        Assert.Equal(Nov(5), (await ReceiptView(kernel, "GR-2")).ReversedOn);
        Assert.Equal(-75.00m, Balance(kernel, Grni));
        Assert.Equal((6m, 75.00m), Position(kernel, W, Main));
        Assert.Equal((0m, 0.00m), Position(kernel, W, Shop));
    }

    // --- OR71 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR71_an_invoiced_receipt_cannot_be_reversed_credit_the_invoice_first()
    {
        var kernel = NewKernel([.. GPr(), Or50()]);
        var error = Error(Refuse(kernel, ReverseReceipt("GR-1", Nov(6))), "purchase.receipt-invoiced", "receiptNo");
        Assert.Equal("PI-1", Arg(error, "invoices"));
        Assert.Equal("purchase.post-credit-memo", error.Suggestion?.Command);
    }

    // --- OR72 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR72_reversal_refusals()
    {
        var kernel = NewKernel([.. GPr(), ReverseReceipt("GR-2", Nov(5))]);

        Error(Refuse(kernel, ReverseReceipt("GR-2", Nov(6))), "purchase.receipt-already-reversed");
        Error(Refuse(kernel, ReverseReceipt("GR-99", Nov(6))), "purchase.receipt-not-found");
        Error(Refuse(kernel, ReverseReceipt("GR-1", Nov(1))), "purchase.reverse-before-receipt", "postingDate");
        Error(Refuse(kernel, ReverseReceipt("GR-1", Nov(6)), TestContexts.WithoutReason()), "kernel.reason-required");

        Run(kernel, StockIssue(Nov(6), Main, IssueLine(W, 4m, A01)));
        var error = Error(Refuse(kernel, ReverseReceipt("GR-1", Nov(6))), "stock.insufficient", "receiptNo");
        Assert.Equal((A01, 2m, 6m), (Arg(error, "bin"), NumberArg(error, "available"), NumberArg(error, "requested")));
    }

    // --- OR73 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR73_a_capped_reversal_still_clears_the_full_GRNI_and_sends_the_difference_to_the_adjustment_account()
    {
        var kernel = NewKernel(
            CreatePo(V1, Nov(1), Shop, PoLine(W, 3m, 1.00m), PoLine(W, 1m, 100.00m)),
            Issue("PO-1"),
            Receive("PO-1", Nov(2), RcLine(1, 3m)),
            Receive("PO-1", Nov(3), RcLine(2, 1m)),
            StockIssue(Nov(4), Shop, IssueLine(W, 1m)));
        Assert.Equal((3m, 77.25m), Position(kernel, W, Shop));

        var result = Run(kernel, ReverseReceipt("GR-2", Nov(5)));

        AssertLines(Assert.Single(result.JournalEntries), L(Grni, 100.00m), L(InventoryAccount, -77.25m, W, Shop), L(Adjustment, -22.75m));
        Assert.Equal((2m, 0.00m), Position(kernel, W, Shop));
        Assert.Equal(-3.00m, Balance(kernel, Grni));
        Assert.Equal(3.00m, (await NotInvoiced(kernel)).Sum(r => r.Value));
    }

    // --- OR74 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR74_a_credit_memo_gives_the_receipt_line_back_its_uninvoiced_quantity_and_value_and_reverses_the_share()
    {
        var kernel = NewKernel([.. GPr(), Or50()]);
        var before = LastEntrySequence(kernel);

        var result = Run(kernel, CreditMemo("PI-1", Nov(10)));

        Assert.Equal("PC-1", No(result));
        var credited = Assert.IsType<PurchaseReceiptInvoiceCredited>(Assert.Single(result.Events, e => e.Stream == Pr("GR-1")).Event);
        Assert.Equal(("GR-1", "PI-1", "PC-1"), (credited.ReceiptNo, credited.InvoiceNo, credited.CreditMemoNo));
        var cl = Assert.Single(credited.Lines);
        Assert.Equal((1, 6m, 75.00m, -3.00m), (cl.LineNo, cl.Quantity, cl.Cleared, cl.Share));

        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((StockMovementKind.PriceDifference, Nov(10), "PC-1"), (movement.Kind, movement.PostingDate, movement.DocumentNo));
        Assert.Equal(-3.00m, Assert.Single(Movement(kernel, W, Main, movement.Version)!.Lines).Value);

        Assert.Equal(Sorted([L(Payables, 96.72m), L(Grni, -75.00m), L(VatDeductible, -18.72m), L(InventoryAccount, -3.00m, W, Main)]), NetOn(kernel, Nov(10), before));
        Assert.Equal(-165.00m, Balance(kernel, Grni));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
        Assert.Equal((10m, 125.00m), Position(kernel, W, Main));

        var line = Assert.Single((await ReceiptView(kernel, "GR-1")).Lines);
        Assert.Equal((6m, 75.00m), (line.NotInvoicedQuantity, line.NotInvoicedValue));
        Assert.Equal(0m, Assert.Single((await OrderView(kernel, "PO-1")).Lines, l => l.LineNo == 1).Invoiced);

        // GR-1 can be invoiced again.
        Run(kernel, Invoice(V1, "A-77b", Nov(10), Matched("GR-1", 1, 6m, 12.50m)));
        Assert.Equal(-90.00m, Balance(kernel, Grni));
    }

    // --- OR75, OR76 ---------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR75_reversing_the_credit_memo_matches_the_lines_again_on_its_own_date()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10))]);
        var before = LastEntrySequence(kernel);

        var result = Run(kernel, ReverseCreditMemo("PC-1", Nov(11)));

        Assert.Single(Emitted<PurchaseReceiptInvoiced>(result));
        var movement = Assert.Single(Emitted<StockMovementPosted>(result));
        Assert.Equal((StockMovementKind.PriceDifference, Nov(11)), (movement.Kind, movement.PostingDate));
        Assert.Equal(3.00m, Assert.Single(Movement(kernel, W, Main, movement.Version)!.Lines).Value);
        Assert.Equal(Sorted([L(Payables, -96.72m), L(Grni, 75.00m), L(VatDeductible, 18.72m), L(InventoryAccount, 3.00m, W, Main)]), NetOn(kernel, Nov(11), before));

        Assert.Equal(0m, Assert.Single((await ReceiptView(kernel, "GR-1")).Lines).NotInvoicedQuantity);
        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.Equal((10m, 128.00m), Position(kernel, W, Main));
    }

    [Fact]
    public void OR76_reversing_the_credit_memo_after_the_quantity_was_invoiced_again_is_refused()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10)), Invoice(V1, "A-90", Nov(10), Matched("GR-1", 1, 6m, 12.50m))]);

        var error = Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), "purchase.receipt-over-invoiced", "creditMemoNo");

        Assert.Equal(("GR-1", 1m, 0m, 6m), (Arg(error, "receipt"), NumberArg(error, "line"), NumberArg(error, "notInvoiced"), NumberArg(error, "requested")));
    }

    [Fact]
    public void OR76_reversing_the_credit_memo_of_a_receipt_since_reversed_is_refused()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10)), ReverseReceipt("GR-1", Nov(10))]);
        Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), "purchase.receipt-reversed");
    }

    // --- OR77 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR77_the_share_reversal_is_capped_by_what_is_on_hand_and_the_rest_stays_on_price_difference()
    {
        var kernel = NewKernel([.. GPr(), Or50(), StockIssue(Nov(6), Main, IssueLine(W, 6m, A01), IssueLine(W, 3m, A02))]);
        Assert.Equal((1m, 12.80m), Position(kernel, W, Main));

        var result = Run(kernel, CreditMemo("PI-1", Nov(10)));

        Assert.Equal(-0.50m, Assert.Single(Assert.Single(Emitted<PurchaseReceiptInvoiceCredited>(result)).Lines).Share);
        Assert.Equal((1m, 12.30m), Position(kernel, W, Main));
        Assert.Equal(12.30m, StockBalance(kernel, W, Main));
        Assert.Equal(-2.50m, Balance(kernel, PriceDifference));
        var row = Assert.Single(await NotInvoiced(kernel), r => r.ReceiptNo == "GR-1");
        Assert.Equal((6m, 75.00m), (row.Quantity, row.Value));
        Assert.Equal(-165.00m, Balance(kernel, Grni));
    }

    // --- OR78 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR78_once_the_invoice_is_credited_the_receipt_can_be_reversed_and_its_GRNI_goes_to_zero()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10))]);

        Run(kernel, ReverseReceipt("GR-1", Nov(10)));

        Assert.Equal(-90.00m, Balance(kernel, Grni));
        Assert.DoesNotContain(await NotInvoiced(kernel), r => r.ReceiptNo == "GR-1");
        Assert.Equal((4m, 50.00m), Position(kernel, W, Main));
        Assert.Equal(0.00m, Balance(kernel, PriceDifference));
    }

    // --- OR79 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR79_simulating_a_reversal_shows_what_execute_writes_and_writes_nothing()
    {
        var kernel = NewKernel([.. GPr(), ReverseReceipt("GR-2", Nov(5))]);
        var command = ReverseReceipt("GR-1", Nov(6));
        var log = kernel.Log.Count;
        var version = StockVersion(kernel, W, Main);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Single(Emitted<PurchaseReceiptReversed>(simulated));
        AssertLines(Assert.Single(simulated.JournalEntries), L(Grni, 75.00m), L(InventoryAccount, -75.00m, W, Main));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(version, StockVersion(kernel, W, Main));

        var executed = Run(kernel, command);
        Assert.Equal(Describe(simulated), Describe(executed));
    }
}
