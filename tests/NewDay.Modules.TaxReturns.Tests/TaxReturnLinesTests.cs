using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec "Tax lines": <see cref="TaxReturnLines.From"/> turns each posted tax line of a sales or purchase document into a
/// return line, in the accounting currency, negative on credit memos, with the document's party as posted.
/// </summary>
public sealed class TaxReturnLinesTests
{
    private static IReadOnlyList<TaxReturnLine> LinesOf(ExecutionResult result) =>
        [.. result.Events.SelectMany(e => TaxReturnLines.From(e.Stream, e.Event))];

    private static readonly TaxReturnParty C = new("customer", CustomerC.ToString("D"), "Acme OÜ", "10000001", "EE100000001", PartyVatTreatment.Domestic);

    [Fact]
    public void A_sales_invoice_gives_one_line_per_posted_tax_line_with_the_documents_totals_and_party()
    {
        var kernel = CoreKernel();

        var lines = LinesOf(Run(kernel, Sale(CustomerC, Nov(12), Services(1m, 1500.00m), Services(1m, 100.00m, EstonianTaxCategories.Reduced9, "Books"))));

        Assert.Equal(
            new[]
            {
                new TaxReturnLine(TaxDocumentKinds.SalesInvoice, "SI-1", Nov(12), null, TaxDirection.Sales, Nov(12), "STANDARD", TaxTreatment.Normal, 24m, 1500.00m, 360.00m, 1600.00m, 1969.00m, C, PostingDate: Nov(12)),
                new TaxReturnLine(TaxDocumentKinds.SalesInvoice, "SI-1", Nov(12), null, TaxDirection.Sales, Nov(12), "REDUCED-9", TaxTreatment.Normal, 9m, 100.00m, 9.00m, 1600.00m, 1969.00m, C, PostingDate: Nov(12)),
            }.Select(Json).Order(StringComparer.Ordinal),
            lines.Select(Json).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void A_sales_credit_memo_counts_negative_and_keeps_the_invoices_party()
    {
        var kernel = CoreKernel(Sale(CustomerC, Nov(5), Services(3m, 100.00m), Services(1m, 50.00m)));

        var line = Assert.Single(LinesOf(Run(kernel, SalesCredit("SI-1", Nov(26)))));

        Assert.Equal(
            Json(new TaxReturnLine(TaxDocumentKinds.SalesCreditMemo, "SC-1", Nov(26), null, TaxDirection.Sales, Nov(26), "STANDARD", TaxTreatment.Normal, 24m, -350.00m, -84.00m, -350.00m, -434.00m, C, PostingDate: Nov(26))),
            Json(line));
    }

    [Fact]
    public void A_party_that_named_its_categories_has_no_posted_treatment()
    {
        var kernel = CoreKernel();

        var line = Assert.Single(LinesOf(Run(kernel, Sale(CustomerC, Nov(5), Services(1m, 100.00m, EstonianTaxCategories.Standard)))));

        Assert.Null(line.Party!.PostedTreatment);
        Assert.Equal(("10000001", "EE100000001"), (line.Party.RegistrationNumber, line.Party.VatNumber));
    }

    [Fact]
    public void Purchase_lines_carry_the_vendors_number_the_deducted_or_self_assessed_tax_and_the_total_owed()
    {
        var kernel = CoreKernel();

        var invoice = Assert.Single(LinesOf(Run(kernel, Purchase(VendorV, "A-1001", Nov(3), Nov(5), Bought(2m, 150.00m), Bought(1m, 40.00m, "4100")))));
        var reverse = Assert.Single(LinesOf(Run(kernel, Purchase(VendorW, "IE-77", Nov(2), Nov(5), Bought(1m, 200.00m, "4100", EstonianTaxCategories.ReverseChargePurchase)))));
        var defaulted = Assert.Single(LinesOf(Run(kernel, Purchase(VendorZ, "G-15", Nov(9), Nov(10), Bought(1m, 100.00m, "4100", category: null, productGroup: EstonianPostingGroups.Services)))));

        var v = new TaxReturnParty("vendor", VendorV.ToString("D"), "Kontoritarbed OÜ", "10000002", "EE100000002", null);
        Assert.Equal(
            Json(new TaxReturnLine(TaxDocumentKinds.PurchaseInvoice, "PI-1", Nov(3), "A-1001", TaxDirection.Purchase, Nov(3), "STANDARD", TaxTreatment.Normal, 24m, 340.00m, 81.60m, 340.00m, 421.60m, v, PostingDate: Nov(5))),
            Json(invoice));
        Assert.Equal((200.00m, 48.00m, 200.00m, 200.00m, "IE-77"), (reverse.Base, reverse.Tax, reverse.DocumentNet, reverse.DocumentTotal, reverse.PartyDocumentNo));
        Assert.Equal((TaxTreatment.ReverseCharge, "IE6388047V", (PartyVatTreatment?)null), (reverse.Treatment, reverse.Party!.VatNumber, reverse.Party.PostedTreatment));
        Assert.Equal((EstonianTaxCategories.ReverseChargePurchase, (PartyVatTreatment?)PartyVatTreatment.NonEu), (defaulted.Category, defaulted.Party!.PostedTreatment));
    }

    [Fact]
    public void A_purchase_credit_memo_counts_negative_and_lists_the_vendors_credit_memo_number()
    {
        var kernel = CoreKernel(Purchase(VendorV, "A-1001", Nov(3), Nov(5), Bought(1m, 100.00m)));

        var line = Assert.Single(LinesOf(Run(kernel, PurchaseCredit("PI-1", Nov(20), Nov(19), "CR-7"))));

        Assert.Equal((TaxDocumentKinds.PurchaseCreditMemo, "PC-1", "CR-7", Nov(19)), (line.DocumentKind, line.DocumentNo, line.PartyDocumentNo, line.DocumentDate));
        Assert.Equal((-100.00m, -24.00m, -100.00m, -124.00m), (line.Base, line.Tax, line.DocumentNet, line.DocumentTotal));
    }

    [Fact]
    public void Foreign_currency_documents_give_accounting_currency_amounts()
    {
        var kernel = CoreKernel(new CreateCurrency(Id(), "USD", "US dollar", 2), new SetExchangeRate(Id(), "USD", Nov(1), 0.92m));

        var line = Assert.Single(LinesOf(Run(kernel, new PostSalesInvoice(Id(), CustomerC, Nov(5), [Services(1m, 100.00m, EstonianTaxCategories.Standard)], Currency: "USD"))));

        Assert.Equal((92.00m, 22.08m, 92.00m, 114.08m), (line.Base, line.Tax, line.DocumentNet, line.DocumentTotal));
    }

    [Fact]
    public void Other_events_give_no_lines()
    {
        var stream = TaxReturnStreams.Period(Company, Test, November);

        Assert.Empty(TaxReturnLines.From(stream, new SalesInvoiceCredited("SI-1", "SC-1")));
        Assert.Empty(TaxReturnLines.From(stream, new TaxReturnAmendmentDue(Test, November, new TaxDocumentRef(TaxDocumentKinds.SalesInvoice, "SI-1"))));
    }
}
