using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The code review of PR #526 (#523): M1 (a landed-cost charge on a subcontract receipt line is refused for now), M2 (an
/// invoice difference does not move the order's last posting date), minor 3 (a changed subcontract line of a closed
/// order), minor 7 (an opening receipt with a subcontract line) and minor 9 (a late invoice dated in a month a closed
/// order's close already settled). Codes and fields as erratum E65.
/// </summary>
public sealed class ReviewFindingTests
{
    /// <summary>What a refused command must leave as it was: the log, the journal and the business values.</summary>
    private static (int Log, int Journal, string Values) Footprint(ManufacturingHarness h) => (h.Kernel.Log.Count, h.Kernel.Journal.Count, h.Values());

    /// <summary>An invoice from V3 whose last line is an 18.00 landed-cost charge on <paramref name="receiptNo"/> line 1.</summary>
    private static PostPurchaseInvoice ChargeOn(string receiptNo, DateOnly date, params PurchaseLine[] before) =>
        new(Id(), V3, "V3-" + Guid.NewGuid().ToString("N")[..12], date, date,
            [.. before, new PurchaseLine("Freight", 1m, 18.00m, Account: null) with { ChargeReceiptNo = receiptNo, ChargeReceiptLineNo = 1 }]);

    // ---- M1: no landed-cost charge on a subcontract receipt line -------------------------------------------------

    [Fact]
    public void M1_a_charge_on_a_subcontract_receipt_line_of_a_standard_order_is_refused_and_nothing_posts()
    {
        // [SCENARIO] Review M1 (E65): GR-6 line 1 is a subcontract line; it moved no stock, so a landed-cost charge on it
        // has nowhere to go. Refused purchase.charge-subcontract-line on lines[0].chargeReceiptNo, args receipt, line.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var before = Footprint(h);

        var refused = h.Refuse(ChargeOn(gr6, Nov(20)));

        var error = Error(refused, "purchase.charge-subcontract-line", "lines[0].chargeReceiptNo");
        Assert.Equal(gr6, Arg(error, "receipt"));
        Assert.Equal("1", Arg(error, "line"));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
        Assert.Equal(before, Footprint(h));
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
        Assert.Equal(ConsumedT + 62.50m, WipOf(h.Kernel, docs.Mo6));
    }

    [Fact]
    public void M1_the_charge_line_is_named_when_it_follows_the_subcontract_invoice_line_and_the_whole_invoice_is_refused()
    {
        // [SCENARIO] Review M1: PI-6 invoices GR-6 line 1 (line 0) and charges freight on it (line 1). The error names
        // lines[1]; the invoice line 0 does not post on its own (GRNI still owes 62.50, no WIP difference).
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var before = Footprint(h);
        var invoiceLine = new PurchaseLine("Painting", 5m, 13.00m, Account: null, ReceiptNo: gr6, ReceiptLineNo: 1);

        var refused = h.Refuse(ChargeOn(gr6, Nov(20), invoiceLine));

        Error(refused, "purchase.charge-subcontract-line", "lines[1].chargeReceiptNo");
        Assert.DoesNotContain(refused.Errors, e => e.Field == "lines[0].chargeReceiptNo");
        Assert.Equal(before, Footprint(h));
        Assert.Equal(-62.50m, GrniV3(h.Kernel));
    }

    [Fact]
    public void M1_a_charge_on_a_subcontract_receipt_line_of_a_non_standard_order_is_refused_and_nothing_posts()
    {
        // [SCENARIO] Review M1 on an actual-cost output: K (FIFO) gets a routing with SUBPAINT op 10 for this test, MO-K 2
        // released 7 Nov, PO from V3 (2 × 12.50) received 8 Nov. The charge is refused the same way: the rule is about
        // the receipt line, not about the output item's costing method.
        var h = NewHarness();
        GMo1(h);
        h.Run(Routing(K, V1Code, Oct(1), 1m, new RoutingOperation(10, SubPaint, "Painting", SubcontractPrice: 12.00m)));
        h.Run(CertifyRouting(K, V1Code));
        var moK = OrderNo(h.Run(CreateOrder(K, 2m, Nov(7))));
        h.Run(Release(moK, Nov(7)));
        var po = PoNo(h.Run(SubcontractPo(V3, Nov(7), SubcontractLine(moK, 10, 2m, 12.50m))));
        h.Run(IssuePo(po));
        var gr = GrNo(h.Run(Receive(po, Nov(8), RcLine(1, 2m))));
        Assert.Equal(25.00m, WipOf(h.Kernel, moK));
        var before = Footprint(h);

        var refused = h.Refuse(ChargeOn(gr, Nov(20)));

        var error = Error(refused, "purchase.charge-subcontract-line", "lines[0].chargeReceiptNo");
        Assert.Equal(gr, Arg(error, "receipt"));
        Assert.Equal("1", Arg(error, "line"));
        Assert.Equal(before, Footprint(h));
        Assert.Equal(25.00m, WipOf(h.Kernel, moK));
        Assert.Equal(-25.00m, GrniV3(h.Kernel));
    }

    [Fact]
    public void M1_a_simulated_charge_on_a_subcontract_receipt_line_is_refused_the_same_way()
    {
        // [INVARIANT] simulate equals commit: the simulation refuses with the same code and field.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        var charge = ChargeOn(gr6, Nov(20));

        var simulated = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(charge));

        Assert.False(simulated.Committed);
        Error(simulated, "purchase.charge-subcontract-line", "lines[0].chargeReceiptNo");
    }

    // ---- M2: an invoice difference does not move the order's last posting date --------------------------------------

    [Fact]
    public void M2_an_output_dated_before_a_later_invoice_difference_commits_and_the_order_reconciles_after_the_close()
    {
        // [SCENARIO] Review M2 (E65: "The difference does not move the order's last date"): GR-6 on 8 Nov, PI-6 at 13.00
        // on 25 Nov (difference 2.50 into WIP dated 25 Nov), then the output dated 20 Nov. E47 compares with the order's
        // last production row (8 Nov), not with the invoice, so the output commits. After the close on 30 Nov WIP is 0
        // and the variances add up to charged − standard: 337.35 + 65.00 − 397.35 = 5.00, all subcontracting.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        h.Run(SubInvoice(gr6, Nov(25), 5m, 13.00m));

        var output = h.Run(Output(docs.Mo6, Nov(20), 5m, lot: "TP-1"));

        Assert.True(output.Committed);
        Assert.All(output.JournalEntries, e => Assert.Equal(Nov(20), e.PostingDate));
        Assert.Equal(-397.35m, WipIn(output, docs.Mo6));

        h.Run(CloseOrder(docs.Mo6, Nov(30)));

        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal(ConsumedT + 65.00m, CostOf(h.Kernel, docs.Mo6)!.Charged);
        Assert.Equal(5.00m, VariancesOf(h.Kernel, docs.Mo6));
        Assert.Equal(5.00m, ByOrder(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(5.00m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
        Assert.Equal(0m, GrniV3(h.Kernel));
        Assert.Equal(0m, Balance(h.Kernel, PriceDifference));
    }

    [Fact]
    public void M2_a_later_receipt_is_not_backdated_by_an_earlier_invoice_difference()
    {
        // [SCENARIO] Review M2 (E65: "a later receipt or posting is not backdated by it"): PO-6 for 5, GR-6 for 3 on 8 Nov,
        // PI-6 for the 3 at 13.00 on 25 Nov, then a second receipt of 2 dated 20 Nov commits (8 Nov is the last row).
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 3m)));
        h.Run(SubInvoice(gr6, Nov(25), 3m, 13.00m));

        var second = h.Run(Gr6(docs.Po6!, Nov(20), 2m));

        Assert.True(second.Committed);
        Assert.Equal(25.00m, WipIn(second, docs.Mo6));
        Assert.All(second.JournalEntries, e => Assert.Equal(Nov(20), e.PostingDate));
        Assert.Equal(ConsumedT + 37.50m + 1.50m + 25.00m, WipOf(h.Kernel, docs.Mo6));
    }

    // ---- minor 3: a changed subcontract line of a closed order --------------------------------------------------

    [Theory]
    [InlineData(6, 12.50)]
    [InlineData(5, 13.00)]
    public void Minor3_change_order_raising_the_quantity_or_price_of_a_closed_orders_subcontract_line_is_refused(int quantity, double price)
    {
        // [SCENARIO] Review minor 3 (E44, E65): after MO-6 closes, PO-6 line 1 is changed (quantity 5 → 6, or price
        // 12.50 → 13.00). The changed line gets E44's full check: MO-6 is not released, refused
        // production.order-not-released on lines[0].productionOrderNo, and PO-6 keeps its line.
        var (h, docs) = GSubHarness();
        h.Run(CloseOrder(docs.Mo6, Nov(7)));
        var before = Footprint(h);

        var refused = h.Refuse(new ChangePurchaseOrder(Id(), docs.Po6!, [SubcontractLine(docs.Mo6, 10, quantity, (decimal)price).AsLine(1)]));

        Error(refused, "production.order-not-released", "lines[0].productionOrderNo");
        Assert.Equal(before, Footprint(h));
    }

    [Fact]
    public void Minor3_change_order_that_leaves_a_closed_orders_subcontract_line_as_it_is_still_commits()
    {
        // [SCENARIO] Review minor 3 control: E65's full check covers a subcontract line whose quantity or price changed.
        // Adding an item line next to the unchanged subcontract line of the closed MO-6 is not refused for MO-6.
        var (h, docs) = GSubHarness();
        h.Run(CloseOrder(docs.Mo6, Nov(7)));

        var changed = h.Run(new ChangePurchaseOrder(Id(), docs.Po6!, [SubcontractLine(docs.Mo6, 10, 5m, 12.50m).AsLine(1), PoLine(B, 1m, 4.00m)]));

        Assert.True(changed.Committed);
    }

    // ---- minor 7: an opening receipt with a subcontract line ------------------------------------------------------

    [Fact]
    public void Minor7_an_opening_receipt_naming_a_subcontract_line_is_refused_and_nothing_posts()
    {
        // [SCENARIO] Review minor 7 (E65): an opening receipt brings stock in at its opening value; a subcontract line
        // has no stock. Refused purchase.opening-receipt-subcontract-line on lines[0].orderLineNo, arg lineNo; no receipt
        // number, no WIP, no GRNI, the operation's done quantity stays 0.
        var (h, docs) = GSubHarness();
        var before = Footprint(h);

        var refused = h.Refuse(Gr6(docs.Po6!, Nov(8), 5m) with { Opening = true });

        var error = Error(refused, "purchase.opening-receipt-subcontract-line", "lines[0].orderLineNo");
        Assert.Equal("1", Arg(error, "lineNo"));
        Assert.StartsWith("purchase.", error.Code, StringComparison.Ordinal);
        Assert.Equal(before, Footprint(h));
        Assert.Equal(0m, Operation(h.Kernel, docs.Mo6, 10).DoneOf());
        Assert.Equal(ConsumedT, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal(0m, GrniV3(h.Kernel));
    }

    // ---- minor 9: a late invoice dated in a month the close already settled ---------------------------------------

    [Fact]
    public void Minor9_an_invoice_dated_in_a_month_before_the_close_month_resettles_that_month_oldest_first()
    {
        // [SCENARIO] Review minor 9 (section 9 "Oldest first", MF143, E65): GR-6 and the output on 8 Nov, MO-6 closed on
        // 2 Dec, so the close settles November (2.50) and December. Then PI-6 at 13.00 dated 25 Nov (November still open)
        // moves 2.50 into WIP on 25 Nov. November's fingerprint changes, so November is settled again before December:
        // 4058 +2.50 dated 30 Nov, nothing in December, WIP 0, variance 5.00.
        var (h, docs) = GSubHarness();
        var gr6 = GrNo(h.Run(Gr6(docs.Po6!, Nov(8), 5m)));
        h.Run(Output(docs.Mo6, Nov(8), 5m, lot: "TP-1"));
        h.Run(CloseOrder(docs.Mo6, Dec(2)));
        Assert.Equal(new[] { (Nov(30), 2.50m) }, CaOn(h.Kernel, SubcontractingVariance, docs.Mo6));
        var logBefore = h.Kernel.Log.Count;

        var invoice = h.Run(SubInvoice(gr6, Nov(25), 5m, 13.00m));

        Assert.Equal(2.50m, WipIn(invoice, docs.Mo6));
        Assert.All(invoice.JournalEntries, e => Assert.Equal(Nov(25), e.PostingDate));
        var settledAfter = h.Kernel.Log.Skip(logBefore)
            .Select(e => e.Event).OfType<ProductionVariancesSettled>()
            .Where(s => s.OrderNo == docs.Mo6)
            .Select(s => (s.Period.Year, s.Period.Month))
            .ToArray();
        Assert.NotEmpty(settledAfter);
        Assert.Equal((2026, 11), settledAfter[0]);
        Assert.Equal(settledAfter.OrderBy(p => p).ToArray(), settledAfter);
        // November now holds the whole 5.00 (2.50 at the close, 2.50 re-settled), both dated 30 Nov; December nothing.
        Assert.Equal(new[] { (Nov(30), 5.00m) }, CaOn(h.Kernel, SubcontractingVariance, docs.Mo6));
        Assert.Equal(new[] { (Nov(30), -5.00m) }, CaOn(h.Kernel, Wip, docs.Mo6));
        Assert.Equal(0m, WipOf(h.Kernel, docs.Mo6));
        Assert.Equal(5.00m, VariancesOf(h.Kernel, docs.Mo6));
        Assert.Equal(5.00m, Variance(OutputLine(h.Kernel, docs.Mo6), VarianceType.Subcontracting));
        Assert.Equal(0m, GrniV3(h.Kernel));
    }
}
