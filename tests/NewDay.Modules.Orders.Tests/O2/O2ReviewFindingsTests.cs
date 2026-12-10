using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The review findings on PR #477 (orders O2), with the decisions logged on #194:
/// M1, an invoice's credit memo cannot be reversed while the invoice's issued number (sales) or vendor invoice number
/// (purchase) is held by another live invoice, so uniqueness (#423) holds at every moment;
/// M2, a credit memo marked as an internal correction cannot be reversed, and a reversed credit memo cannot be marked,
/// on both sides, so a live invoice never drops out of the KMD INF annex;
/// and the gaps: OR126 undoes the automatic settlement, a hand-applied settlement still refuses the reversal, and an
/// invoice can be credited again after its credit memo was reversed.
/// </summary>
public sealed class O2ReviewFindingsTests
{
    /// <summary>No existing code fits (decision on #194 named these); the same codes on the sales and purchase side.</summary>
    private const string MemoMarked = "credit-memo.marked-internal-correction";

    private const string MemoReversed = "internal-correction.memo-reversed";

    private static Command[] Shipped() => [.. GS(), Or103()];

    private static OpenItemState OpenItem(InMemoryKernel kernel, string documentNo)
    {
        var state = kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo));
        Assert.NotNull(state);
        return state;
    }

    private static void AssertNothingChanged(InMemoryKernel kernel, (int Log, int Journal) before) =>
        Assert.Equal(before, (kernel.Log.Count, kernel.Journal.Count));

    // --- M1: the issued number of the credited invoice -----------------------------------------------------------------

    [Fact]
    public void M1_reversing_the_credit_memo_of_a_matched_invoice_whose_issued_number_was_reused_is_refused()
    {
        // SI-1 is issued as A-100 and matched to SH-1; SC-1 credits it, which frees A-100 (IN7); SI-2 then takes A-100.
        var kernel = NewSalesKernel([
            .. Shipped(),
            Or120() with { IssuedNo = "A-100" },
            SalesCreditMemo("SI-1", Nov(10)),
            SalesInvoice(C1, Nov(10), PlainLine("Services", 1m, 10.00m, "SERVICES")) with { IssuedNo = "A-100" }]);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        var error = Error(Refuse(kernel, ReverseSalesMemo("SC-1", Nov(11))), SalesErrors.IssuedNoDuplicate, "creditMemoNo");

        // The holder is named, as every other issued-number refusal does (IN4, IN5).
        Assert.Equal("SI-2", Arg(error, "no"));
        AssertNothingChanged(kernel, before);
        Assert.Equal(62.50m, Balance(kernel, Sni));
        Assert.Equal(0.00m, Balance(kernel, Cogs));
    }

    [Fact]
    public void M1_once_the_reusing_invoice_is_credited_the_credit_memo_can_be_reversed_and_SI_1_holds_A_100_again()
    {
        var kernel = NewSalesKernel([
            .. Shipped(),
            Or120() with { IssuedNo = "A-100" },
            SalesCreditMemo("SI-1", Nov(10)),
            SalesInvoice(C1, Nov(10), PlainLine("Services", 1m, 10.00m, "SERVICES")) with { IssuedNo = "A-100" },
            SalesCreditMemo("SI-2", Nov(10))]);

        Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));

        // SI-1 is live again, so A-100 is taken by SI-1.
        var error = Error(Refuse(kernel, SalesInvoice(C1, Nov(12), PlainLine("Services", 1m, 10.00m, "SERVICES")) with { IssuedNo = "A-100" }), SalesErrors.IssuedNoDuplicate);
        Assert.Equal("SI-1", Arg(error, "no"));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
    }

    [Fact]
    public void M1_purchase_reversing_the_credit_memo_of_a_matched_invoice_whose_vendor_invoice_number_was_reused_is_refused()
    {
        // PI-1 is V1's A-77 matched to GR-1 (OR50); PC-1 credits it; V1's next invoice PI-2 reuses A-77.
        var kernel = NewKernel([
            .. GPr(),
            Or50(),
            CreditMemo("PI-1", Nov(10)),
            Invoice(V1, "A-77", Nov(10), Unmatched("Services", 1m, 100.00m, OtherExpense))]);
        var grni = Balance(kernel, Grni);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), PurchaseErrors.InvoiceDuplicateVendorInvoice, "creditMemoNo");

        AssertNothingChanged(kernel, before);
        Assert.Equal(grni, Balance(kernel, Grni));
    }

    // --- M2: internal corrections --------------------------------------------------------------------------------------

    [Fact]
    public void M2_a_credit_memo_marked_as_an_internal_correction_cannot_be_reversed_unmark_it_first()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10)), new MarkSalesInternalCorrection(Id(), "SC-1")]);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        var error = Error(Refuse(kernel, ReverseSalesMemo("SC-1", Nov(11))), MemoMarked, "creditMemoNo");

        Assert.Equal("sales.unmark-internal-correction", error.Suggestion?.Command);
        AssertNothingChanged(kernel, before);

        // Unmarked, the reversal matches SH-1 again (OR126).
        Run(kernel, new UnmarkSalesInternalCorrection(Id(), "SC-1"));
        Assert.Single(Emitted<SalesShipmentInvoiced>(Run(kernel, ReverseSalesMemo("SC-1", Nov(11)))));
    }

    [Fact]
    public void M2_a_reversed_credit_memo_cannot_be_marked_as_an_internal_correction()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10)), ReverseSalesMemo("SC-1", Nov(11))]);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        Error(Refuse(kernel, new MarkSalesInternalCorrection(Id(), "SC-1")), MemoReversed, "creditMemoNo");

        AssertNothingChanged(kernel, before);
        Assert.DoesNotContain(kernel.Log, e => e.Event is SalesInternalCorrectionMarked);
    }

    [Fact]
    public void M2_purchase_a_marked_credit_memo_cannot_be_reversed_unmark_it_first()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10)), new MarkPurchaseInternalCorrection(Id(), "PC-1")]);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        var error = Error(Refuse(kernel, ReverseCreditMemo("PC-1", Nov(11))), MemoMarked, "creditMemoNo");

        Assert.Equal("purchase.unmark-internal-correction", error.Suggestion?.Command);
        AssertNothingChanged(kernel, before);

        Run(kernel, new UnmarkPurchaseInternalCorrection(Id(), "PC-1"));
        Assert.Single(Emitted<PurchaseReceiptInvoiced>(Run(kernel, ReverseCreditMemo("PC-1", Nov(11)))));
    }

    [Fact]
    public void M2_purchase_a_reversed_credit_memo_cannot_be_marked_as_an_internal_correction()
    {
        var kernel = NewKernel([.. GPr(), Or50(), CreditMemo("PI-1", Nov(10)), ReverseCreditMemo("PC-1", Nov(11))]);
        var before = (kernel.Log.Count, kernel.Journal.Count);

        Error(Refuse(kernel, new MarkPurchaseInternalCorrection(Id(), "PC-1")), MemoReversed, "creditMemoNo");

        AssertNothingChanged(kernel, before);
        Assert.DoesNotContain(kernel.Log, e => e.Event is PurchaseInternalCorrectionMarked);
    }

    // --- OR126 with Payments' automatic settlement ---------------------------------------------------------------------

    [Fact]
    public void OR126_reversing_the_credit_memo_undoes_its_automatic_settlement_so_SI_1_is_open_at_124_again()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10))]);

        // SC-1 applied itself to SI-1 when it was posted: both items closed by one settlement.
        var settlement = Assert.Single(OpenItem(kernel, "SI-1").Settlements);
        Assert.Null(settlement.UnappliedOn);
        Assert.Equal((0m, 0m), (OpenItem(kernel, "SI-1").Remaining, OpenItem(kernel, "SC-1").Remaining));

        var result = Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));

        var unapplied = Assert.IsType<SettlementUnapplied>(Assert.Single(result.Events, e => e.Event is SettlementUnapplied).Event);
        Assert.Equal((settlement.SettlementId, Nov(11)), (unapplied.SettlementId, unapplied.PostingDate));
        var reversed = Assert.IsType<OpenItemReversed>(Assert.Single(result.Events, e => e.Event is OpenItemReversed && e.Stream == PaymentStreams.OpenItem(Company, "SC-1")).Event);
        Assert.Equal(("SC-1", Nov(11)), (reversed.DocumentNo, reversed.PostingDate));

        Assert.Equal(Nov(11), kernel.State<SettlementState>(PaymentStreams.Settlement(Company, settlement.SettlementId))!.UnappliedOn);
        Assert.Equal((124.00m, 124.00m), (OpenItem(kernel, "SI-1").Remaining, OpenItem(kernel, "SI-1").RemainingAccounting));
        Assert.Equal(Nov(11), OpenItem(kernel, "SC-1").ReversedOn);
        Assert.Equal(0m, OpenItem(kernel, "SC-1").Remaining);
        Assert.Equal(124.00m, Balance(kernel, Receivables, CustomerParty(C1)));

        // OR126 itself still holds.
        Assert.Single(Emitted<SalesShipmentInvoiced>(result));
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(62.50m, Balance(kernel, Cogs));
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public void OR126_a_settlement_applied_by_hand_like_the_automatic_one_still_refuses_the_reversal_open_item_applied()
    {
        // SI-1 is paid in full, so posting SC-1 makes no automatic settlement. The payment is unapplied and SC-1 is
        // applied to SI-1 by hand on its own date: the same items and amount as the automatic one, but the user's.
        var payment = new RecordReceivedPayment(Id(), C1, Nov(7), EstonianAccounts.Bank, 124.00m, Applications: [new PaymentApplication("SI-1")]);
        var kernel = NewSalesKernel([.. Shipped(), Or120(), payment, SalesCreditMemo("SI-1", Nov(10))]);
        Assert.Equal(0m, OpenItem(kernel, "SI-1").Remaining);
        Assert.Empty(OpenItem(kernel, "SC-1").Settlements);

        Run(kernel, new UnapplySettlement(Id(), payment.CommandId, Nov(10)));
        var byHand = new ApplyCreditMemo(Id(), "SC-1", Nov(10), [new PaymentApplication("SI-1")]);
        Run(kernel, byHand);
        Assert.Equal((0m, 0m), (OpenItem(kernel, "SI-1").Remaining, OpenItem(kernel, "SC-1").Remaining));
        var before = (kernel.Log.Count, kernel.Journal.Count);

        var error = Error(Refuse(kernel, ReverseSalesMemo("SC-1", Nov(11))), "open-item.applied");

        Assert.Equal("creditMemoNo", error.Field);
        Assert.Equal("settlement.unapply", error.Suggestion?.Command);
        Assert.Null(kernel.State<SettlementState>(PaymentStreams.Settlement(Company, byHand.CommandId))!.UnappliedOn);
        AssertNothingChanged(kernel, before);
        Assert.Equal(62.50m, Balance(kernel, Sni));
    }

    // --- credited again after the credit memo was reversed -------------------------------------------------------------

    [Fact]
    public async Task An_invoice_credited_again_after_its_credit_memo_was_reversed_gives_SH_1_back_its_take_once_more()
    {
        var kernel = NewSalesKernel([.. Shipped(), Or120(), SalesCreditMemo("SI-1", Nov(10)), ReverseSalesMemo("SC-1", Nov(11))]);
        Assert.Equal((0.00m, 62.50m), (Balance(kernel, Sni), Balance(kernel, Cogs)));

        var result = Run(kernel, SalesCreditMemo("SI-1", Nov(12)));

        Assert.Equal("SC-2", No(result));
        var credited = Assert.IsType<SalesShipmentInvoiceCredited>(Assert.Single(result.Events, e => e.Stream == Sh("SH-1")).Event);
        Assert.Equal(("SH-1", "SI-1", "SC-2", Nov(12)), (credited.ShipmentNo, credited.InvoiceNo, credited.CreditMemoNo, credited.PostingDate));
        Assert.Equal(new[] { (1, 5m, 62.50m) }, credited.Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));
        AssertNet(kernel, "SC-2", Nov(12),
            L(Receivables, -124.00m), L(Revenue, 100.00m), L(VatPayable, 24.00m), L(Sni, 62.50m), L(Cogs, -62.50m));

        Assert.Equal((62.50m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
        var row = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal(("SH-1", 5m, 62.50m), (row.ShipmentNo, row.Quantity, row.Value));

        // SC-2 settles SI-1 again, and a third credit is refused as for any credited invoice.
        Assert.Equal((0m, 0m), (OpenItem(kernel, "SI-1").Remaining, OpenItem(kernel, "SC-2").Remaining));
        Error(Refuse(kernel, SalesCreditMemo("SI-1", Nov(13))), SalesErrors.InvoiceAlreadyCredited);
        SalesPropertyTests.AllSalesInvariants(kernel);
        LedgerAssert.Balanced(kernel);
    }
}
