using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md decision 8 and S4 (O3), as amended by review M1/M2 (#194): <c>sales.post-credit-memo</c> gains
/// optional <c>lines</c>, each with <c>invoiceLineNo</c>, <c>quantity</c> (≤ the invoiced quantity not yet credited on that
/// line, <c>sales-credit-memo.over-credited</c>) and a <c>returnReceiptNo</c> / <c>returnLineNo</c> that picks which return
/// lines are credited. It credits the named quantities at the invoice line's price, tax rate and exchange rate. An unnamed
/// credit on a shipment-matched line first credits the line's returned, invoiced units not yet credited, in return order,
/// moving no SNI or COGS; the rest of a partial memo is a price allowance (no SNI, no COGS, the goods stay invoiced), the
/// rest of a full memo goes back to SNI and can be invoiced again.
/// </summary>
public sealed class PartialCreditMemoTests
{
    private static Command[] Invoiced() => [.. GS(), Or103(), Or120()];

    // --- OR156 --------------------------------------------------------------------------------------------------------

    [Fact]
    public void OR156_a_partial_credit_memo_for_a_returned_unit_credits_revenue_and_VAT_and_leaves_SNI_and_COGS_alone()
    {
        Command[] given = [.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01))];
        var result = GivenSales(given).When(PartialCreditMemo("SI-1", Nov(10), CmLine(1, 1m, "SRT-1", 1)));
        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
        var kernel = result.Kernel;
        Assert.Equal("SC-1", No(result.Executed));

        // SC-1 credits 20.00 + VAT 4.80 at SI-1's price and rate, and refers to SI-1 (KMS §37).
        var memo = Assert.Single(Emitted<SalesCreditMemoPosted>(result.Executed));
        Assert.Equal("SI-1", memo.InvoiceNo);
        Assert.Equal((20.00m, 4.80m, 24.80m), (Math.Abs(memo.Net), Math.Abs(memo.Tax), Math.Abs(memo.Total)));
        var line = Assert.Single(memo.Lines);
        Assert.Equal((1m, 20.00m), (Math.Abs(line.Quantity), line.UnitPrice));
        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -24.80m), L(Revenue, 20.00m), L(VatPayable, 4.80m));

        // No SNI or COGS change: the return already credited COGS.
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result.Executed));
        Assert.DoesNotContain(DocumentLines(kernel, "SC-1"), l => l.Account == Sni || l.Account == Cogs);
        Assert.Equal(0.00m, Balance(kernel, Sni));
        Assert.Equal(50.00m, Balance(kernel, Cogs));
        Assert.Equal(99.20m, Balance(kernel, Receivables));
    }

    [Fact]
    public void OR156_the_invoice_is_credited_once_per_quantity()
    {
        var kernel = NewSalesKernel([.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01)), PartialCreditMemo("SI-1", Nov(10), CmLine(1, 1m, "SRT-1", 1))]);

        var error = Error(Refuse(kernel, PartialCreditMemo("SI-1", Nov(11), CmLine(1, 5m))), "sales-credit-memo.over-credited", "lines[0].quantity");

        Assert.Equal(4m, NumberArg(error, "notCredited"));
        Assert.Equal(1L, kernel.LastSequence(Company, SalesCreditMemoSeries));

        // The lines of one credit memo add up: 4 are left, two lines of 2 and 3.
        var addUp = Error(Refuse(kernel, PartialCreditMemo("SI-1", Nov(11), CmLine(1, 2m), CmLine(1, 3m))), "sales-credit-memo.over-credited", "lines[1].quantity");
        Assert.Equal(2m, NumberArg(addUp, "notCredited"));
    }

    // --- an unnamed credit (review M1/M2, #194: amends decision 8) ----------------------------------------------------------

    [Fact]
    public async Task M1_an_unnamed_partial_credit_without_returns_is_a_price_allowance_and_SNI_does_not_move()
    {
        // The reviewer's goodwill case: SI-1 invoiced all 5 of SH-1; nothing came back. A partial credit of 2 reduces
        // revenue and counts against the line, but the goods stay invoiced: no SNI, no COGS, nothing to invoice again.
        var kernel = NewSalesKernel(Invoiced());

        var result = Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(1, 2m)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -49.60m), L(Revenue, 40.00m), L(VatPayable, 9.60m));
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result));
        Assert.Empty(Emitted<SalesReturnReceiptCredited>(result));
        Assert.Equal((0.00m, 62.50m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
        Assert.Empty(await ShippedNotInvoiced(kernel));
        var shipmentLine = Assert.Single((await ShipmentOf(kernel, "SH-1")).Lines);
        Assert.Equal((0m, 0.00m), (shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue));

        // The customer cannot be billed for the 2 again: SH-1 has nothing left to invoice.
        Assert.Contains(Refuse(kernel, SalesInvoice(C1, Nov(11), FromShipment("SH-1", 1, 1m, 20.00m, SalesDept))).Errors, e => e.Code == "sales.shipment-over-invoiced");

        // The credited 2 count against the line: 3 are left to credit, and crediting them still moves no SNI.
        Assert.Equal(3m, NumberArg(Error(Refuse(kernel, PartialCreditMemo("SI-1", Nov(11), CmLine(1, 4m))), "sales-credit-memo.over-credited", "lines[0].quantity"), "notCredited"));
        Run(kernel, PartialCreditMemo("SI-1", Nov(11), CmLine(1, 3m)));
        Assert.Equal((0.00m, 62.50m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables)));
        Assert.Empty(await ShippedNotInvoiced(kernel));
    }

    [Fact]
    public void M1_an_unnamed_partial_credit_first_credits_the_returned_invoiced_units_and_moves_no_SNI()
    {
        // Return 2 of the 5 invoiced (OR151: COGS −25.00), then an unnamed partial credit of 2: it credits SRT-1's 2.
        var kernel = NewSalesKernel([.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 2m, A01))]);
        Assert.Equal(37.50m, Balance(kernel, Cogs));

        var result = Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(1, 2m)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -49.60m), L(Revenue, 40.00m), L(VatPayable, 9.60m));
        var credited = Assert.Single(Emitted<SalesReturnReceiptCredited>(result));
        Assert.Equal(("SRT-1", "SC-1"), (credited.ReturnReceiptNo, credited.CreditMemoNo));
        Assert.Equal(new[] { (1, 2m) }, credited.Lines.Select(l => (l.LineNo, l.Quantity)));
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result));
        Assert.Equal((0.00m, 37.50m), (Balance(kernel, Sni), Balance(kernel, Cogs)));

        // SRT-1 is credited now, so it cannot be reversed; the refusal names the credit memo (m2).
        var error = Error(Refuse(kernel, ReverseReturnFromCustomer("SRT-1", Nov(11))), "sales.return-credited", "returnReceiptNo");
        Assert.Contains("SC-1", Arg(error, "creditMemos"), StringComparison.Ordinal);
        Assert.Equal("sales.reverse-credit-memo", error.Suggestion?.Command);
    }

    [Fact]
    public void M1_an_unnamed_partial_credit_takes_the_returns_in_return_order_and_the_rest_is_an_allowance()
    {
        // SRT-1 returns 1, SRT-2 returns 2 (both invoiced). An unnamed credit of 4: SRT-1 1, SRT-2 2, then 1 allowance.
        var kernel = NewSalesKernel([
            .. Invoiced(),
            ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m, A01)),
            ReturnFromCustomer(C1, Nov(8), SrtLine("SH-1", 1, 2m, A01))]);
        Assert.Equal(25.00m, Balance(kernel, Cogs));

        var result = Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(1, 4m)));

        Assert.Equal(
            new[] { ("SRT-1", 1, 1m), ("SRT-2", 1, 2m) },
            Emitted<SalesReturnReceiptCredited>(result).SelectMany(c => c.Lines.Select(l => (c.ReturnReceiptNo, l.LineNo, l.Quantity))).OrderBy(x => x.ReturnReceiptNo, StringComparer.Ordinal));
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result));
        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -99.20m), L(Revenue, 80.00m), L(VatPayable, 19.20m));
        Assert.Equal((0.00m, 25.00m), (Balance(kernel, Sni), Balance(kernel, Cogs)));

        // Reversing SC-1 gives both returns their credit back, and then they can be reversed.
        var reversal = Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));
        Assert.Equal(new[] { "SRT-1", "SRT-2" }, Emitted<SalesReturnReceiptCreditReversed>(reversal).Select(r => r.ReturnReceiptNo).Order(StringComparer.Ordinal));
        Run(kernel, ReverseReturnFromCustomer("SRT-2", Nov(12)));
        Run(kernel, ReverseReturnFromCustomer("SRT-1", Nov(12)));
        Assert.Equal((0.00m, 62.50m, 124.00m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables)));
    }

    [Fact]
    public void M2_a_full_credit_after_a_full_return_posts_and_credits_the_return_lines()
    {
        // sales.credit-returned-goods is removed: all 5 came back on SRT-1 (COGS 0), then the whole of SI-1 is credited.
        var kernel = NewSalesKernel([.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 5m, A01))]);
        Assert.Equal(0.00m, Balance(kernel, Cogs));

        var result = Run(kernel, SalesCreditMemo("SI-1", Nov(10)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -124.00m), L(Revenue, 100.00m), L(VatPayable, 24.00m));
        var credited = Assert.Single(Emitted<SalesReturnReceiptCredited>(result));
        Assert.Equal("SRT-1", credited.ReturnReceiptNo);
        Assert.Equal(new[] { (1, 5m) }, credited.Lines.Select(l => (l.LineNo, l.Quantity)));
        Assert.DoesNotContain(Emitted<SalesShipmentInvoiceCredited>(result).SelectMany(c => c.Lines), l => l.Quantity != 0);
        Assert.Equal((0.00m, 0.00m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables)));
    }

    [Fact]
    public async Task M2_a_full_credit_after_a_partial_return_credits_the_return_and_puts_the_rest_back_on_SNI()
    {
        // Return 2 of the 5 invoiced (COGS 62.50 − 25.00 = 37.50). The full credit memo credits SRT-1's 2 and cancels
        // the invoice for the 3 kept: they go back to SNI at what SI-1 still holds of SH-1, 62.50 − 25.00 = 37.50.
        var kernel = NewSalesKernel([.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 2m, A01))]);

        var result = Run(kernel, SalesCreditMemo("SI-1", Nov(10)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -124.00m), L(Revenue, 100.00m), L(VatPayable, 24.00m), L(Sni, 37.50m), L(Cogs, -37.50m));
        Assert.Equal(new[] { (1, 2m) }, Assert.Single(Emitted<SalesReturnReceiptCredited>(result)).Lines.Select(l => (l.LineNo, l.Quantity)));
        Assert.Equal(new[] { (1, 3m, 37.50m) }, Assert.Single(Emitted<SalesShipmentInvoiceCredited>(result)).Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));
        Assert.Equal((37.50m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
        var sniRow = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal((3m, 37.50m), (sniRow.Quantity, sniRow.Value));

        // The 3 can be invoiced again; SNI is cleared exactly.
        Run(kernel, SalesInvoice(C1, Nov(11), FromShipment("SH-1", 1, 3m, 20.00m, SalesDept)));
        Assert.Equal((0.00m, 37.50m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
    }

    [Fact]
    public void M6_ship_4_at_10_01_return_and_credit_in_parts_leaves_COGS_and_SNI_exact_to_the_cent()
    {
        // W at SHOP: 4 × 2.5025 = 10.01. SH-1 ships all 4 (10.01), SI-1 invoices them (COGS 10.01). Returns of 2, 1 and 1
        // follow round(10.01 × 2 / 4, 2) = 5.01, round(5.00 × 1 / 2, 2) = 2.50 and the rest 2.50; each is credited by an
        // unnamed partial credit, which takes the return and moves no SNI. Everything ends at exactly 0.
        var kernel = NewSalesKernel(
            StockIn(Nov(2), Shop, W, 4m, 2.5025m),
            CreateSo(C1, Nov(3), Shop, SoLine(W, 4m, 10.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 4m)),
            SalesInvoice(C1, Nov(5), FromShipment("SH-1", 1, 4m, 10.00m)));
        Assert.Equal((0.00m, 10.01m), (Balance(kernel, Sni), Balance(kernel, Cogs)));

        Run(kernel, ReturnFromCustomer(C1, Nov(6), SrtLine("SH-1", 1, 2m)));
        Assert.Equal(5.00m, Balance(kernel, Cogs));
        Run(kernel, PartialCreditMemo("SI-1", Nov(6), CmLine(1, 2m)));
        Run(kernel, ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 1m)));
        Run(kernel, PartialCreditMemo("SI-1", Nov(7), CmLine(1, 1m)));
        Assert.Equal(2.50m, Balance(kernel, Cogs));
        Run(kernel, ReturnFromCustomer(C1, Nov(8), SrtLine("SH-1", 1, 1m)));
        Run(kernel, PartialCreditMemo("SI-1", Nov(8), CmLine(1, 1m)));

        Assert.Equal((0.00m, 0.00m, 0.00m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables), Balance(kernel, Revenue)));
        Assert.Equal((4m, 10.01m), Position(kernel, W, Shop));
    }

    [Fact]
    public async Task M6_ship_4_at_10_01_return_2_then_the_full_credit_puts_exactly_the_rest_on_SNI()
    {
        var kernel = NewSalesKernel(
            StockIn(Nov(2), Shop, W, 4m, 2.5025m),
            CreateSo(C1, Nov(3), Shop, SoLine(W, 4m, 10.00m)),
            Release("SO-1"),
            Ship("SO-1", Nov(4), ShLine(1, 4m)),
            SalesInvoice(C1, Nov(5), FromShipment("SH-1", 1, 4m, 10.00m)),
            ReturnFromCustomer(C1, Nov(6), SrtLine("SH-1", 1, 2m)));

        Run(kernel, SalesCreditMemo("SI-1", Nov(7)));

        // The take base excludes the returned units: SI-1 holds 10.01 − 5.01 = 5.00 for the 2 kept.
        Assert.Equal((5.00m, 0.00m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
        var sniRow = Assert.Single(await ShippedNotInvoiced(kernel));
        Assert.Equal((2m, 5.00m), (sniRow.Quantity, sniRow.Value));
        Run(kernel, SalesInvoice(C1, Nov(8), FromShipment("SH-1", 1, 2m, 10.00m)));
        Assert.Equal((0.00m, 5.00m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
    }

    [Fact]
    public void A_partial_credit_of_a_line_that_is_not_matched_credits_the_named_quantity_of_that_line_only()
    {
        var kernel = NewSalesKernel(SalesInvoice(C1, Nov(6), PlainLine("Service A", 2m, 10.00m, "SERVICES"), PlainLine("Service B", 3m, 5.00m, "SERVICES")));

        var result = Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(2, 1m)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -6.20m), L(Revenue, 5.00m), L(VatPayable, 1.20m));
        var line = Assert.Single(Assert.Single(Emitted<SalesCreditMemoPosted>(result)).Lines);
        Assert.Equal(("Service B", 5.00m), (line.Description, line.UnitPrice));
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result));
    }

    [Fact]
    public void A_partial_credit_uses_the_invoices_exchange_rate_not_the_credit_memos_date()
    {
        // SI-1 in USD on 20 Nov at 0.920000; a new rate 1.000000 from 25 Nov. Crediting 1 × 10.00 USD on 26 Nov credits
        // revenue round(10.00 × 0.920000, 2) = 9.20 EUR, not 10.00.
        var kernel = NewSalesKernel(
            new SetExchangeRate(Id(), Usd, Nov(25), 1.000000m),
            SalesInvoiceIn(Usd, C2, Nov(20), PlainLine("Service", 4m, 10.00m, "SERVICES")));

        Run(kernel, PartialCreditMemo("SI-1", Nov(26), CmLine(1, 1m)));

        Assert.Equal(9.20m, DocumentLines(kernel, "SC-1").Where(l => l.Account == Revenue).Sum(l => l.Amount.Amount));
        Assert.Equal(-36.80m + 9.20m, Balance(kernel, Revenue));
    }

    [Fact]
    public void M5_partial_credits_of_a_USD_invoice_bring_AR_revenue_and_VAT_to_exactly_zero_in_euros()
    {
        // SI-1 in USD at 0.920000: 3 × 3.33 = 9.99 USD, revenue round(9.99 × 0.92, 2) = 9.19 EUR. Three credits of 1 at
        // round(3.33 × 0.92, 2) = 3.06 each would leave a cent; the memo that fully credits the line takes the rest.
        var kernel = NewSalesKernel(SalesInvoiceIn(Usd, C2, Nov(20), PlainLine("Service", 3m, 3.33m, "SERVICES")));
        Assert.Equal(-9.19m, Balance(kernel, Revenue));

        Run(kernel, PartialCreditMemo("SI-1", Nov(21), CmLine(1, 1m)));
        Run(kernel, PartialCreditMemo("SI-1", Nov(22), CmLine(1, 1m)));
        Run(kernel, PartialCreditMemo("SI-1", Nov(23), CmLine(1, 1m)));

        Assert.Equal((0.00m, 0.00m, 0.00m), (Balance(kernel, Receivables), Balance(kernel, Revenue), Balance(kernel, VatPayable)));
        Assert.Equal(0.00m, Balance(kernel, Receivables, CustomerParty(C2)));
    }

    [Fact]
    public void Me_partial_credits_of_a_USD_invoice_add_up_to_the_invoices_tax_base_in_euros()
    {
        // Re-review m-e (#194): the accounting-currency tax base of each credit takes the same rest rule as amount and tax,
        // so three credits of 1 add up to SI-1's base exactly (9.19), not 3 × 3.06 = 9.18.
        var kernel = NewSalesKernel();
        var invoice = Assert.Single(Emitted<SalesInvoicePosted>(Run(kernel, SalesInvoiceIn(Usd, C2, Nov(20), PlainLine("Service", 3m, 3.33m, "SERVICES")))));

        var memos = new[] { Nov(21), Nov(22), Nov(23) }
            .Select(d => Assert.Single(Emitted<SalesCreditMemoPosted>(Run(kernel, PartialCreditMemo("SI-1", d, CmLine(1, 1m))))))
            .ToArray();

        var taxLines = memos.SelectMany(m => m.TaxLines).ToArray();
        Assert.Equal(invoice.TaxLines.Sum(t => Math.Abs(t.Base)), taxLines.Sum(t => Math.Abs(t.Base)));
        Assert.Equal(invoice.TaxLines.Sum(t => Math.Abs(t.BaseAccounting)), taxLines.Sum(t => Math.Abs(t.BaseAccounting)));
        Assert.Equal(invoice.TaxLines.Sum(t => Math.Abs(t.AmountAccounting)), taxLines.Sum(t => Math.Abs(t.AmountAccounting)));
        Assert.Equal(9.19m, invoice.TaxLines.Sum(t => Math.Abs(t.BaseAccounting)));
    }

    [Fact]
    public void Md_a_memo_line_naming_the_return_is_attributed_first_and_the_unnamed_line_is_an_allowance()
    {
        // Re-review m-d (#194): SRT-1 returns 2 invoiced. The memo lists the unnamed line first: {line 1, 2} then
        // {line 1, 2, SRT-1 line 1}. Named lines go first, so SRT-1's 2 are credited by the second line and the first is
        // an allowance; the memo posts (it would be refused if the unnamed line took SRT-1's 2 first).
        var kernel = NewSalesKernel([.. Invoiced(), ReturnFromCustomer(C1, Nov(7), SrtLine("SH-1", 1, 2m, A01))]);

        var result = Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(1, 2m), CmLine(1, 2m, "SRT-1", 1)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -99.20m), L(Revenue, 80.00m), L(VatPayable, 19.20m));
        Assert.Equal(
            new[] { ("SRT-1", 1, 2m) },
            Emitted<SalesReturnReceiptCredited>(result).SelectMany(c => c.Lines.Select(l => (c.ReturnReceiptNo, l.LineNo, l.Quantity))));
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(result));
        Assert.Equal((0.00m, 37.50m), (Balance(kernel, Sni), Balance(kernel, Cogs)));
        Assert.Equal(1m, NumberArg(Error(Refuse(kernel, PartialCreditMemo("SI-1", Nov(11), CmLine(1, 2m))), "sales-credit-memo.over-credited", "lines[0].quantity"), "notCredited"));
    }

    /// <summary>The COGS balance per (account, dimension set), on the accounts given.</summary>
    private static Dictionary<(string Account, long DimensionSetId), decimal> CogsByGroup(InMemoryKernel kernel, params string[] accounts) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && accounts.Contains(l.Account))
            .GroupBy(l => (l.Account, l.Dimensions.DimensionSetId))
            .Where(g => g.Sum(l => l.Amount.Amount) != 0)
            .ToDictionary(g => g.Key, g => g.Sum(l => l.Amount.Amount));

    /// <summary>SH-1 (W 5, 62.50) invoiced by SI-1 on two lines: 2 with DEPT SALES and 3 with DEPT OPS.</summary>
    private static Command[] InvoicedOnTwoLines() =>
    [
        .. GS(), Or103(),
        SalesInvoice(C1, Nov(6), FromShipment("SH-1", 1, 2m, 20.00m, SalesDept), FromShipment("SH-1", 1, 3m, 20.00m, DeptOf("OPS"))),
    ];

    [Fact]
    public void Mc_a_full_credit_and_its_reversal_put_COGS_back_per_account_and_dimension()
    {
        // Re-review m-c (#194): the credit records the COGS account and dimensions of each take it gives back, and its
        // reversal re-takes exactly those, so COGS per account and dimension is where it was (the split itself is the
        // implementation's: by the invoice lines' or the shipment line's dimensions).
        var kernel = NewSalesKernel(InvoicedOnTwoLines());
        var before = CogsByGroup(kernel, Cogs);
        Assert.Equal(62.50m, before.Values.Sum());

        Run(kernel, SalesCreditMemo("SI-1", Nov(10)));
        Assert.Empty(CogsByGroup(kernel, Cogs));

        Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));
        Assert.Equal(before.OrderBy(x => x.Key), CogsByGroup(kernel, Cogs).OrderBy(x => x.Key));
    }

    [Fact]
    public void Mc_the_reversal_re_takes_the_credits_COGS_account_even_after_the_setup_changed()
    {
        var kernel = NewSalesKernel(InvoicedOnTwoLines());
        var before = CogsByGroup(kernel, Cogs, OtherCogs);
        Assert.Equal(62.50m, before.Values.Sum());
        Run(kernel, SalesCreditMemo("SI-1", Nov(10)));

        // The GOODS order posting setup now points COGS at 4015; the reversal still re-takes 4010 with the old dimensions.
        Run(kernel, new CreateAccount(Id(), OtherCogs, "Müüdud kaupade kulu 2", AccountCategory.Expense));
        Run(kernel, Setup(Goods, Grni, Sni, OtherCogs, PriceDifference));
        Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));

        Assert.Equal(before.OrderBy(x => x.Key), CogsByGroup(kernel, Cogs, OtherCogs).OrderBy(x => x.Key));
        Assert.DoesNotContain(CogsByGroup(kernel, Cogs, OtherCogs).Keys, k => k.Account == OtherCogs);
    }

    private const string OtherCogs = "4015";

    [Fact]
    public void Without_lines_a_credit_memo_still_credits_the_whole_invoice()
    {
        // The contract is kept (S4): no lines, the whole invoice, as OR125.
        var kernel = NewSalesKernel(Invoiced());

        var result = Run(kernel, SalesCreditMemo("SI-1", Nov(10)));

        AssertNet(kernel, "SC-1", Nov(10), L(Receivables, -124.00m), L(Revenue, 100.00m), L(VatPayable, 24.00m), L(Sni, 62.50m), L(Cogs, -62.50m));
        Assert.Equal(new[] { (1, 5m, 62.50m) }, Assert.Single(Emitted<SalesShipmentInvoiceCredited>(result)).Lines.Select(l => (l.LineNo, l.Quantity, l.Value)));
    }

    [Fact]
    public void A_partial_credit_memo_of_a_shipment_invoice_is_reversed_as_today()
    {
        // "Its reversal works as today" (S4): the allowance of 2 moved no SNI, so its reversal moves none either and
        // gives the 2 back to the line's not-credited quantity.
        var kernel = NewSalesKernel([.. Invoiced(), PartialCreditMemo("SI-1", Nov(10), CmLine(1, 2m))]);
        Assert.Equal((0.00m, 62.50m, 74.40m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables)));

        var reversal = Run(kernel, ReverseSalesMemo("SC-1", Nov(11)));

        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(reversal));
        Assert.Equal((0.00m, 62.50m, 124.00m), (Balance(kernel, Sni), Balance(kernel, Cogs), Balance(kernel, Receivables)));

        // The 2 are not credited any more, so all 5 can be credited again.
        Run(kernel, PartialCreditMemo("SI-1", Nov(12), CmLine(1, 5m)));
        Assert.Equal(0.00m, Balance(kernel, Receivables));
    }

    [Fact]
    public void The_credit_memo_lines_keep_the_invoices_dimensions()
    {
        var kernel = NewSalesKernel(Invoiced());

        Run(kernel, PartialCreditMemo("SI-1", Nov(10), CmLine(1, 1m)));

        var revenue = Assert.Single(DocumentLines(kernel, "SC-1"), l => l.Account == Revenue);
        Assert.Equal((20.00m, DimensionSets.IdOf(SalesDept)), (revenue.Amount.Amount, revenue.Dimensions.DimensionSetId));
        Assert.Equal((PartyRef?)CustomerParty(C1), Assert.Single(DocumentLines(kernel, "SC-1"), l => l.Account == Receivables).Party);
    }
}
