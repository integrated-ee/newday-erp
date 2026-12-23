using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec §2 (N4–N11): the EN 16931 model of a posted document, through the send command and through the pure builder.</summary>
public sealed class EInvoiceModelTests
{
    [Fact]
    public void N4_the_model_of_SI_1_carries_every_business_term_as_posted()
    {
        // [SCENARIO] N4 (with N11's electronic addresses: the Estonian pack is installed).
        var result = WithCompany().GivenExecuted(SetUp(), Si1()).When(Send());

        var requested = OneEvent<EInvoiceSendRequested>(result.Executed);
        Assert.Equal(Json(Si1Model()), Json(requested.Invoice));
    }

    [Fact]
    public void N4a_the_seller_is_as_posted_not_the_current_document_profile()
    {
        // [SCENARIO] N4a (open question 16): needs #262's documents.document-issued seller snapshot; until #262 merges
        // this fails, because the only place left to read the seller is today's profile.
        // #282: the seller is the finance company details; "another bank account" is a second company bank account.
        var otherAccount = new CreateBankAccount(Id(), "OTHER", "Other", "EE471000001020145685", EstonianAccounts.Bank);
        var changedProfile = new SetCompanyDetails(Id(), CompanyName, CompanyRegNo, "EE100000999", new PostalAddress("Pärnu mnt 1", City: "Tallinn"), BankAccounts: ["EE471000001020145685"]);
        var result = WithCompany().As(TestContexts.SignedInNow).GivenExecuted(SetUp(), Si1(), otherAccount, changedProfile).When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(Json(Seller()), Json(model.Seller));
        Assert.Equal(Json(Si1Model().PaymentAccounts), Json(model.PaymentAccounts));
        Assert.DoesNotContain("Pärnu mnt 1", Json(result.Executed.Events), StringComparison.Ordinal);
    }

    [Fact]
    public void N5_the_buyer_is_the_snapshot_of_the_posting_not_the_customers_current_record()
    {
        // [SCENARIO] N5
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), CustomerMoves()).When(Send());

        var buyer = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice.Buyer;
        Assert.Equal(Json(Buyer()), Json(buyer));
        Assert.DoesNotContain("Acme Group", Json(result.Executed.Events), StringComparison.Ordinal);
        Assert.DoesNotContain("EE199999999", Json(result.Executed.Events), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("DE811569869", "EE", "DE")]
    [InlineData("de811569869", "EE", "DE")]
    [InlineData("EL094259216", "EE", "GR")]
    [InlineData(null, "EE", "EE")]
    [InlineData("   ", "LV", "LV")]
    [InlineData("12345", "FI", "FI")]
    public void N6_the_buyer_country_is_the_VAT_prefix_else_the_sellers_country(string? vat, string sellerCountry, string expected)
    {
        // [SCENARIO] N6 (open question 4): EL is Greece; a VAT number without a letter prefix says nothing.
        Assert.Equal(expected, EInvoiceBuilder.BuyerCountry(vat, sellerCountry));
    }

    [Fact]
    public void N7_a_foreign_currency_invoice_carries_the_VAT_in_the_accounting_currency()
    {
        // [SCENARIO] N7: USD at 0.92; 100.00 USD at 24% → VAT 24.00 USD, 22.08 EUR (BT-111, KMS §37(7)).
        var result = WithCompany()
            .GivenExecuted(new CreateCurrency(Id(), "USD", "US dollar", 2), new SetExchangeRate(Id(), "USD", Nov1, 0.92m), SetUp())
            .GivenExecuted(new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)], Currency: "USD"))
            .When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(("USD", "EUR"), (model.Currency, model.TaxCurrency));
        Assert.Equal(Json(new EInvoiceTotals(100.00m, 0m, 0m, 100.00m, 24.00m, 22.08m, 124.00m, 0m, 0m, 124.00m)), Json(model.Totals));
        Assert.Equal(Json(new EInvoiceVatBreakdown("S", 24m, 100.00m, 24.00m, null, null)), Json(Assert.Single(model.VatBreakdown)));
        Assert.Empty(EInvoiceRules.Check(model));
    }

    [Fact]
    public void N8_a_credit_memo_is_a_credit_note_with_positive_amounts_and_the_credited_invoice()
    {
        // [SCENARIO] N8
        var result = WithCompany().GivenExecuted(SetUp(), Si1(), CreditSi1()).When(Send("SC-1", Sc));

        result.ThenEventsIn(Outbound("SC-1", Sc), new EInvoiceSendRequested(Sc, "SC-1", 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Sc1Model(), "Europe/Tallinn", EInvoiceEnvironments.Local));
    }

    [Theory]
    [InlineData(TaxTreatment.Normal, 24, "S", null)]
    [InlineData(TaxTreatment.Normal, 0, "Z", null)]
    [InlineData(TaxTreatment.ReverseCharge, 0, "AE", "VATEX-EU-AE")]
    [InlineData(TaxTreatment.ZeroRated, 0, "Z", null)]
    [InlineData(TaxTreatment.Exempt, 0, "E", null)]
    [InlineData(TaxTreatment.OutsideScope, 0, "O", "VATEX-EU-O")]
    public void N9_the_cores_vat_code_follows_the_treatment(TaxTreatment treatment, int rate, string code, string? exemption)
    {
        // [SCENARIO] N9: the slot's initial value, which works without any localization.
        Assert.Equal(new EInvoiceVatCode(code, exemption), EInvoiceSlots.DefaultVatCode(new EInvoiceVatCodeRequest("ANY", treatment, rate)));
    }

    [Fact]
    public void N9_the_estonian_pack_refines_eu_goods_export_and_eu_services_and_the_reason_text_is_the_category_note()
    {
        // [SCENARIO] N9: EU-GOODS → K (VATEX-EU-IC), EXPORT → G (VATEX-EU-G), EU-SERVICES → AE (VATEX-EU-AE) with its
        // note "pöördmaksustamine" as BT-120 and as an invoice note; ZERO stays Z.
        var invoice = new PostSalesInvoice(Id(), CustomerC, Nov5,
        [
            Line(1m, 100.00m, "Goods to Finland", EstonianTaxCategories.EuGoods),
            Line(1m, 200.00m, "Goods to Norway", EstonianTaxCategories.Export),
            Line(1m, 300.00m, "Consulting for an EU firm", EstonianTaxCategories.EuServices),
            Line(1m, 400.00m, "Zero-rated", EstonianTaxCategories.Zero),
        ]);
        var result = WithCompany().GivenExecuted(SetUp(), invoice).When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(new[] { "K", "G", "AE", "Z" }, model.Lines.Select(l => l.Vat.Code));
        Assert.All(model.Lines, l => Assert.Equal(0m, l.Vat.Rate));
        Assert.Equal(
            Json(new[]
            {
                new EInvoiceVatBreakdown("K", 0m, 100.00m, 0m, "VATEX-EU-IC", null),
                new EInvoiceVatBreakdown("G", 0m, 200.00m, 0m, "VATEX-EU-G", null),
                new EInvoiceVatBreakdown("AE", 0m, 300.00m, 0m, "VATEX-EU-AE", "pöördmaksustamine"),
                new EInvoiceVatBreakdown("Z", 0m, 400.00m, 0m, null, null),
            }),
            Json(model.VatBreakdown));
        Assert.Equal(new[] { "pöördmaksustamine" }, model.Notes);
        Assert.Equal((1000.00m, 0m, 1000.00m), (model.Totals.TaxExclusive, model.Totals.TaxTotal, model.Totals.Payable));
    }

    [Fact]
    public void N9_an_estonian_outside_scope_line_stays_O_with_VATEX_EU_O_in_the_EN_16931_model()
    {
        // [SCENARIO] N9 / open question 45: #194 item 87 (TAX 0% with the KMS §15(4)1) reference) is the e-arve format's
        // business; the Estonian pack's OUTSIDE-SCOPE still becomes EN 16931 category O with VATEX-EU-O, so Peppol and
        // every other format see the same model as before.
        var invoice = new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 300.00m, "Consulting for a Norwegian firm", EstonianTaxCategories.OutsideScope)]);
        var result = WithCompany().GivenExecuted(SetUp(), invoice).When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal(new EInvoiceVatCategory("O", 0m), Assert.Single(model.Lines).Vat);
        var breakdown = Assert.Single(model.VatBreakdown);
        Assert.Equal(("O", 0m, 300.00m, 0m, "VATEX-EU-O"), (breakdown.CategoryCode, breakdown.Rate, breakdown.TaxableAmount, breakdown.TaxAmount, breakdown.ExemptionReasonCode));
    }

    [Fact]
    public void N10_a_supply_date_becomes_the_tax_point_date_and_the_customers_reference_the_buyer_reference()
    {
        // [SCENARIO] N10
        var oct30 = new DateOnly(2026, 10, 30);
        var result = WithCompany()
            .GivenExecuted(SetUp(), new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)], SupplyDate: oct30, Reference: "PO-77"))
            .When(Send());

        var model = OneEvent<EInvoiceSendRequested>(result.Executed).Invoice;
        Assert.Equal((oct30, "PO-77", Nov5), (model.TaxPointDate, model.BuyerReference, model.IssueDate));
    }

    [Fact]
    public void N4_the_builder_maps_the_document_model_of_SI_1_exactly()
    {
        // [SCENARIO] N4 through the pure builder: the documents module's model of SI-1 (built by hand, as in the
        // documents spec D10) and the slots' answers give exactly the N4 model.
        var model = EInvoiceBuilder.FromInvoice(V1Document(), Context());

        Assert.Equal(Json(Si1Model()), Json(model));
    }

    [Fact]
    public void N8_the_builder_turns_the_negative_credit_memo_document_into_a_positive_credit_note()
    {
        // [SCENARIO] N8 through the pure builder: the document model prints a credit memo negative; EN 16931 does not.
        var invoice = V1Document();
        var creditMemo = new SalesCreditMemoDocument(
            DocumentContract.Version, "SC-1", Nov6, Nov6, Nov6, "SI-1", Nov5, "EUR", "EUR", 1m, invoice.Company, invoice.Customer,
            [
                new DocumentLine(1, "Consulting", -3m, 100.00m, -300.00m, EstonianTaxCategories.Standard, 24m, -72.00m),
                new DocumentLine(2, "Travel", -1m, 50.00m, -50.00m, EstonianTaxCategories.Standard, 24m, -12.00m),
            ],
            [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, -350.00m, -84.00m, -84.00m, null)],
            new DocumentTotals(-350.00m, -84.00m, -434.00m, -84.00m, -434.00m),
            []);

        Assert.Equal(Json(Sc1Model()), Json(EInvoiceBuilder.FromCreditMemo(creditMemo, Context())));
    }

    [Fact]
    public void N11_without_electronic_addresses_from_a_slot_both_parties_have_none()
    {
        // [SCENARIO] N11: the core alone gives no electronic address.
        var model = EInvoiceBuilder.FromInvoice(V1Document(), Context() with { SellerAddress = null, BuyerAddress = null });

        Assert.Null(model.Seller.ElectronicAddress);
        Assert.Null(model.Buyer.ElectronicAddress);
        Assert.Equal("Demo OÜ", model.Seller.Name);
    }

    [Fact]
    public void N4_a_document_without_a_snapshot_has_a_buyer_with_its_posted_name_only()
    {
        // [SCENARIO] N4/N13: an invoice posted before party snapshots has no buyer address; the model says so (null),
        // and the rules then refuse it (BR-10), never inventing an address.
        var document = V1Document() with { Customer = new DocumentParty(CustomerC, "Acme OÜ", null, null, null, null) };

        var model = EInvoiceBuilder.FromInvoice(document, Context() with { BuyerAddress = null });

        Assert.Equal(Json(new EInvoiceParty("Acme OÜ", null, null, null, null)), Json(model.Buyer));
        Assert.Contains(EInvoiceRules.Check(model), e => e.Rule == "BR-10" && e.Field == "invoice.buyer.address");
    }

    internal static EInvoiceBuildContext Context() => new(
        "EE",
        new Dictionary<string, EInvoiceVatCode>(StringComparer.Ordinal) { [EstonianTaxCategories.Standard] = new("S", null) },
        new EInvoiceElectronicAddress("0191", CompanyRegNo),
        new EInvoiceElectronicAddress("0191", CustomerRegNo));

    /// <summary>The documents module's model of SI-1 (documents spec D10), built by hand.</summary>
    internal static SalesInvoiceDocument V1Document() => new(
        DocumentContract.Version,
        "SI-1",
        Nov5,
        Nov5,
        Nov5,
        null,
        Nov19,
        "EUR",
        "EUR",
        1m,
        null,
        "13",
        new DocumentCompany(CompanyName, CompanyRegNo, CompanyVatNo, CompanyAddress, "arved@demo.ee", "+372 600 0000", "demo.ee", [new DocumentBankAccount(Iban, "LHV Pank", Bic)]),
        new DocumentParty(CustomerC, CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, 1),
        [
            new DocumentLine(1, "Consulting", 3m, 100.00m, 300.00m, EstonianTaxCategories.Standard, 24m, 72.00m),
            new DocumentLine(2, "Travel", 1m, 50.00m, 50.00m, EstonianTaxCategories.Standard, 24m, 12.00m),
        ],
        [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatment.Normal, 24m, 350.00m, 84.00m, 84.00m, null)],
        new DocumentTotals(350.00m, 84.00m, 434.00m, 84.00m, 434.00m),
        []);
}
