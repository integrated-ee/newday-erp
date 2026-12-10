using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec slice-3/tax-returns §1 (K1–K9): the test return TEST of November 2026 filled from the posted tax lines, every
/// box explained by its documents, lines chosen by tax date in the accounting currency, formula boxes rounded half away
/// from zero, annexes with their threshold and registration pattern.
/// </summary>
public sealed class ReturnCalculationTests
{
    private static TaxReturnFiled FileNovember(InMemoryKernel kernel) => Filed(Run(kernel, File(Test, November)));

    [Fact]
    public void K1_filing_November_records_the_return_the_file_and_moves_the_period_to_filed()
    {
        // [SCENARIO] K1: vat.file-return TEST, period 2026-11-01, channel manual.
        var kernel = NovemberKernel();

        var result = Run(kernel, File(Test, November));

        var emitted = Assert.Single(result.Events, e => e.Event is TaxReturnFiled);
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), emitted.Stream);
        var filed = (TaxReturnFiled)emitted.Event;
        Assert.Equal((Test, November, Nov(30), 1, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand), (filed.ReturnCode, filed.PeriodStart, filed.PeriodEnd, filed.FilingNo, filed.Channel, filed.Status));
        Assert.Equal(new TaxReturnFiler("Demo OÜ", "12345678", "EE", "EUR"), filed.Filer);
        Assert.Equal((Test, November, Nov(30)), (filed.Return.ReturnCode, filed.Return.Start, filed.Return.End));
        Assert.Equal(TestReturnModule.Definition.Boxes.Select(b => b.Code), filed.Return.Boxes.Select(b => b.Code));
        Assert.Equal(["TEST-A", "TEST-B"], filed.Return.Annexes.Select(a => a.Code));

        // The file is the format's output for exactly this return, with the hash of its UTF-8 bytes.
        var content = TestJsonFormat.Content(new TaxReturnFormatInput(TestReturnModule.Definition, filed.Return, filed.Filer));
        Assert.Equal(("TEST-2026-11.json", "application/json", content, Sha256(content)), (filed.File.FileName, filed.File.MediaType, filed.File.Content, filed.File.Hash));

        var period = Period(kernel, Test, November)!;
        Assert.Equal(TaxPeriodStatus.Filed, period.Status);
    }

    [Fact]
    public void K1a_every_box_of_the_November_return()
    {
        // [SCENARIO] K1a: S-STD = 350 + 1500 + 100 + 900 - 350 (SC-1); S-TAX = 84 + 369 + 216 - 84; S-ZERO = EU-SERVICES
        // 300 + EU-GOODS 1000 + EXPORT 1000 + OUTSIDE-SCOPE 300; P-TAX = 81.60 + 216 + 48 + 240 + 24 (charged and
        // self-assessed); P-RC = 200 + 1000 + 100; P-RC-EU = W's 200 (named RC-PURCHASE: the IE prefix decides) + 1000.
        var filed = FileNovember(NovemberKernel());

        Assert.Equal(
            new (string, decimal)[]
            {
                ("S-STD", 2500.00m), ("S-TAX", 585.00m), ("S-ZERO", 2600.00m), ("S-EXEMPT", 200.00m), ("P-TAX", 609.60m),
                ("P-RC", 1300.00m), ("P-RC-EU", 1200.00m), ("CHECK", 600.00m), ("CHECK9", 225.00m), ("PAYABLE", 0.00m), ("REFUND", 24.60m),
            },
            filed.Return.Boxes.Select(b => (b.Code, b.Amount)).ToArray());
    }

    [Fact]
    public void K2_every_lines_box_names_its_documents_and_their_contributions()
    {
        // [SCENARIO] K2: explain of a cell. One source per document, ordered by kind then number, summing to the box;
        // a formula box has none (its terms are in the definition).
        var filed = FileNovember(NovemberKernel());

        Assert.Equal(
            new[]
            {
                new TaxReturnSource(TaxDocumentKinds.SalesCreditMemo, "SC-1", -84.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 84.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-2", 369.00m),
                new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-3", 216.00m),
            },
            BoxValue(filed.Return, "S-TAX").Sources);
        Assert.Equal(
            new[]
            {
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-3", 200.00m),
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-4", 1000.00m),
                new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-5", 100.00m),
            },
            BoxValue(filed.Return, "P-RC").Sources);
        Assert.Equal(
            new[] { new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-3", 200.00m), new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-4", 1000.00m) },
            BoxValue(filed.Return, "P-RC-EU").Sources);

        var formulas = TestReturnModule.Definition.Boxes.Where(b => b.Formula is not null).Select(b => b.Code).ToHashSet(StringComparer.Ordinal);
        Assert.All(filed.Return.Boxes.Where(b => !formulas.Contains(b.Code)), b => Assert.Equal(b.Amount, b.Sources.Sum(s => s.Amount)));
        Assert.All(filed.Return.Boxes.Where(b => formulas.Contains(b.Code)), b => Assert.Empty(b.Sources));
    }

    [Fact]
    public void K3_a_document_with_lines_in_two_periods_contributes_to_each_with_its_own_lines()
    {
        // [SCENARIO] K3: dispatched/supplied 20 Oct, invoiced 20 Nov: the goods (RC-EU-GOODS, 15th of the following month)
        // fall in November, the service (RC-PURCHASE, supply date) in October.
        var kernel = CoreKernel(PurchaseSupplied(
            VendorW, "IE-90", Oct(20), Nov(20), Nov(21),
            Bought(1m, 1000.00m, category: EstonianTaxCategories.ReverseChargeEuGoods, description: "Servers"),
            Bought(1m, 300.00m, "4100", EstonianTaxCategories.ReverseChargePurchase, description: "Installation")));

        var october = Filed(Run(kernel, File(Test, October))).Return;
        var november = Filed(Run(kernel, File(Test, November))).Return;

        Assert.Equal((300.00m, 72.00m), (Box(october, "P-RC"), Box(october, "P-TAX")));
        Assert.Equal([new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-1", 300.00m)], BoxValue(october, "P-RC").Sources);
        Assert.Equal((1000.00m, 240.00m), (Box(november, "P-RC"), Box(november, "P-TAX")));
        Assert.Equal([new TaxReturnSource(TaxDocumentKinds.PurchaseInvoice, "PI-1", 1000.00m)], BoxValue(november, "P-RC").Sources);
    }

    [Fact]
    public void K4_amounts_are_in_the_accounting_currency_never_the_document_currency()
    {
        // [SCENARIO] K4: 100.00 USD at 0.92 (sales V7): base 92.00 EUR, tax 22.08 EUR.
        var kernel = CoreKernel(
            new CreateCurrency(Id(), "USD", "US dollar", 2),
            new SetExchangeRate(Id(), "USD", Nov(1), 0.92m),
            new PostSalesInvoice(Id(), CustomerC, Nov(5), [Services(1m, 100.00m, EstonianTaxCategories.Standard)], Currency: "USD"));

        var filed = FileNovember(kernel);

        Assert.Equal((92.00m, 22.08m), (Box(filed.Return, "S-STD"), Box(filed.Return, "S-TAX")));
        Assert.Equal([new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 22.08m)], BoxValue(filed.Return, "S-TAX").Sources);
    }

    [Fact]
    public void K5_formula_boxes_round_half_away_from_zero_on_both_signs()
    {
        // [SCENARIO] K5: 0.09 x 0.50 = 0.045 -> 0.05 (banker's rounding would give 0.04); the credit memo in December gives
        // -0.045 -> -0.05. The booked tax of 0.50 at 9% is 0.05 too.
        var kernel = CoreKernel(Sale(CustomerC, Nov(5), Services(1m, 0.50m, EstonianTaxCategories.Reduced9, "Book")), SalesCredit("SI-1", Dec(3)));

        var november = Filed(Run(kernel, File(Test, November))).Return;
        var december = Filed(Run(kernel, File(Test, December))).Return;

        Assert.Equal((0.50m, 0.05m, 0.05m, 0.12m), (Box(november, "S-STD"), Box(november, "S-TAX"), Box(november, "CHECK9"), Box(november, "CHECK")));
        Assert.Equal((0.05m, 0.00m), (Box(november, "PAYABLE"), Box(november, "REFUND")));
        Assert.Equal((-0.50m, -0.05m, -0.05m, -0.12m), (Box(december, "S-STD"), Box(december, "S-TAX"), Box(december, "CHECK9"), Box(december, "CHECK")));
        Assert.Equal((0.00m, 0.05m), (Box(december, "PAYABLE"), Box(december, "REFUND")));
    }

    [Fact]
    public void K6_lines_are_chosen_by_tax_date_not_by_posting_date()
    {
        // [SCENARIO] K6: posted 2 Dec, invoice dated 30 Nov: the tax date is 30 Nov, so the line belongs to November.
        var kernel = CoreKernel(SaleDated(CustomerC, Dec(2), Nov(30), Services(1m, 1000.00m)));

        var november = Filed(Run(kernel, File(Test, November))).Return;
        var december = Filed(Run(kernel, File(Test, December))).Return;

        Assert.Equal(1000.00m, Box(november, "S-STD"));
        Assert.Equal([new TaxReturnSource(TaxDocumentKinds.SalesInvoice, "SI-1", 1000.00m)], BoxValue(november, "S-STD").Sources);
        Assert.Equal(0.00m, Box(december, "S-STD"));
        Assert.Empty(BoxValue(december, "S-STD").Sources);
    }

    [Fact]
    public void K7_annexes_list_partners_at_or_above_the_threshold_per_document_and_rate_with_the_mixed_code()
    {
        // [SCENARIO] K7: C's documents with covered lines net 350 + 1600 - 350 = 1600 (SI-6 is exempt only, so not
        // covered); D's 900 is under 1000. SI-2 has two rates: both its rows get code M. V's purchases net 340 + 900.
        var filed = FileNovember(NovemberKernel());

        Assert.Equal(
            new[]
            {
                new TaxReturnAnnexRow(TaxDocumentKinds.SalesInvoice, "SI-1", "SI-1", Nov(5), "10000001", "Acme OÜ", 350.00m, 434.00m, 24m, 350.00m, 84.00m, []),
                new TaxReturnAnnexRow(TaxDocumentKinds.SalesInvoice, "SI-2", "SI-2", Nov(12), "10000001", "Acme OÜ", 1600.00m, 1969.00m, 24m, 1500.00m, 360.00m, ["M"]),
                new TaxReturnAnnexRow(TaxDocumentKinds.SalesInvoice, "SI-2", "SI-2", Nov(12), "10000001", "Acme OÜ", 1600.00m, 1969.00m, 9m, 100.00m, 9.00m, ["M"]),
                new TaxReturnAnnexRow(TaxDocumentKinds.SalesCreditMemo, "SC-1", "SC-1", Nov(26), "10000001", "Acme OÜ", -350.00m, -434.00m, 24m, -350.00m, -84.00m, []),
            }.Select(Json),
            Annex(filed.Return, "TEST-A").Rows.Select(Json));
        Assert.Equal(
            new[]
            {
                new TaxReturnAnnexRow(TaxDocumentKinds.PurchaseInvoice, "PI-1", "A-1001", Nov(3), "10000002", "Kontoritarbed OÜ", 340.00m, 421.60m, null, 340.00m, 81.60m, []),
                new TaxReturnAnnexRow(TaxDocumentKinds.PurchaseInvoice, "PI-2", "A-1002", Nov(16), "10000002", "Kontoritarbed OÜ", 900.00m, 1116.00m, null, 900.00m, 216.00m, []),
            }.Select(Json),
            Annex(filed.Return, "TEST-B").Rows.Select(Json));
    }

    [Fact]
    public void K7_a_document_with_an_uncovered_line_gets_the_mixed_code_even_at_one_rate()
    {
        // A 24% line next to an exempt line on one invoice: one row (24%) with code M; the exempt line counts in the
        // document's net, not in the row's base.
        var kernel = CoreKernel(Sale(CustomerC, Nov(5), Services(1m, 1200.00m), Services(1m, 300.00m, EstonianTaxCategories.Exempt, "Training")));

        var row = Assert.Single(Annex(FileNovember(kernel).Return, "TEST-A").Rows);

        Assert.Equal((24m, 1200.00m, 288.00m, 1500.00m, 1788.00m), (row.Rate, row.Base, row.Tax, row.DocumentNet, row.DocumentTotal));
        Assert.Equal(["M"], row.Codes);
    }

    [Fact]
    public void K8_the_threshold_is_on_amounts_excluding_tax_and_is_inclusive()
    {
        // [SCENARIO] K8 (bc4est defect 4): E's invoice is 900.00 + 216.00 tax = 1116.00; excluding tax it is under 1000,
        // so E is not listed. V's 1000.00 exactly and D's 1000.00 exactly are listed (at least the threshold).
        var kernel = CoreKernel(
            Purchase(VendorE, "V-1", Nov(4), Nov(5), Bought(1m, 900.00m)),
            Purchase(VendorV, "A-2001", Nov(4), Nov(5), Bought(1m, 1000.00m)),
            Sale(CustomerD, Nov(6), Services(1m, 1000.00m)),
            Sale(CustomerC, Nov(6), Services(1m, 999.99m)));

        var filed = FileNovember(kernel);

        Assert.Equal(["A-2001"], Annex(filed.Return, "TEST-B").Rows.Select(r => r.ListedNo));
        Assert.Equal(["10000003"], Annex(filed.Return, "TEST-A").Rows.Select(r => r.PartyRegistrationNumber));
    }

    [Fact]
    public void K9_a_party_whose_registration_number_does_not_match_the_pattern_is_not_listed()
    {
        // [SCENARIO] K9: X's registration C-4471901 is not an 8-digit code; X's 2000.00 at 24% still counts in S-STD.
        var kernel = CoreKernel(Sale(CustomerX, Nov(5), Services(1m, 2000.00m, EstonianTaxCategories.Standard)));

        var filed = FileNovember(kernel);

        Assert.Empty(Annex(filed.Return, "TEST-A").Rows);
        Assert.Equal(2000.00m, Box(filed.Return, "S-STD"));
    }
}
