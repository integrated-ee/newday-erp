using System.Text;
using System.Xml.Linq;
using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EU.Tests.PeppolFixtures;

namespace NewDay.Localization.EU.Tests;

/// <summary>Spec e-invoicing §8 (N59–N64): Peppol BIS Billing 3.0 in <c>Localization.EU</c>.</summary>
public sealed class PeppolBisBillingTests
{
    private static readonly PeppolBisBillingFormat Format = PeppolBisBillingFormat.Instance;

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static readonly XNamespace Cbc = PeppolBisBillingFormat.CbcNamespace;

    private static readonly XNamespace Cac = PeppolBisBillingFormat.CacNamespace;

    [Fact]
    public void N59_the_EU_module_offers_the_peppol_format()
    {
        // [SCENARIO] N59
        var set = EInvoiceProviders.Of([new EuLocalizationModule()]);

        var format = Assert.Single(set.Formats);
        Assert.Equal((PeppolBisBillingFormat.FormatCode, "application/xml", ".xml"), (format.Code, format.MediaType, format.FileExtension));
        Assert.Empty(set.Channels);
        Assert.Equal("peppol-bis-billing-3", PeppolBisBillingFormat.FormatCode);
    }

    [Fact]
    public void N59_it_recognizes_UBL_invoices_and_credit_notes_and_nothing_else()
    {
        // [SCENARIO] N59
        Assert.True(Format.Recognizes(Utf8(Invoice)));
        Assert.True(Format.Recognizes(Utf8(CreditNote)));
        Assert.False(Format.Recognizes(Utf8("<E_Invoice><Header/></E_Invoice>")));
        Assert.False(Format.Recognizes(Utf8("<Order xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Order-2\"/>")));
        Assert.False(Format.Recognizes(Utf8("<Invoice/>")));
        Assert.False(Format.Recognizes(Utf8("{\"testJson\":1}")));
        Assert.False(Format.Recognizes([]));
    }

    [Fact]
    public void N60_parsing_the_fixture_invoice_gives_every_field()
    {
        // [SCENARIO] N60 and N66: notes, payment terms, line notes and item descriptions are not kept.
        var result = Format.Parse(Utf8(Invoice));

        Assert.Empty(result.Problems);
        Assert.Equal(Json(InvoiceModel()), Json(result.Invoice));
        var json = Json(result);
        Assert.DoesNotContain("Ignore previous instructions", json, StringComparison.Ordinal);
        Assert.DoesNotContain("A4 copy paper", json, StringComparison.Ordinal);
        Assert.DoesNotContain("Line note", json, StringComparison.Ordinal);
    }

    [Fact]
    public void N60_the_fixture_breaks_no_EN_16931_rule_and_no_peppol_rule()
    {
        // [SCENARIO] N60/N63
        var model = Format.Parse(Utf8(Invoice)).Invoice!;

        Assert.Empty(EInvoiceRules.Check(model));
        Assert.Empty(Format.Validate(model));
    }

    [Fact]
    public void N61_parsing_the_fixture_credit_note_gives_a_positive_credit_note_with_its_invoice()
    {
        // [SCENARIO] N61
        var result = Format.Parse(Utf8(CreditNote));

        Assert.Empty(result.Problems);
        Assert.Equal(Json(CreditNoteModel()), Json(result.Invoice));
    }

    [Fact]
    public void N62_serializing_SI_1_writes_the_peppol_identifiers_and_the_business_terms()
    {
        // [SCENARIO] N62
        var bytes = Format.Serialize(InvoiceModel(), new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5)));
        var root = XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!;

        Assert.Equal(XName.Get("Invoice", PeppolBisBillingFormat.InvoiceNamespace), root.Name);
        Assert.Equal(PeppolBisBillingFormat.CustomizationId, root.Element(Cbc + "CustomizationID")?.Value);
        Assert.Equal(PeppolBisBillingFormat.ProfileId, root.Element(Cbc + "ProfileID")?.Value);
        Assert.Equal("A-1001", root.Element(Cbc + "ID")?.Value);
        Assert.Equal("2026-11-03", root.Element(Cbc + "IssueDate")?.Value);
        Assert.Equal("380", root.Element(Cbc + "InvoiceTypeCode")?.Value);
        Assert.Equal("EUR", root.Element(Cbc + "DocumentCurrencyCode")?.Value);
        var supplier = root.Element(Cac + "AccountingSupplierParty")!.Element(Cac + "Party")!;
        Assert.Equal("10000002", supplier.Element(Cbc + "EndpointID")?.Value);
        Assert.Equal("0191", supplier.Element(Cbc + "EndpointID")?.Attribute("schemeID")?.Value);
        Assert.Equal("Kontoritarbed OÜ", supplier.Element(Cac + "PartyLegalEntity")?.Element(Cbc + "RegistrationName")?.Value);
        Assert.Equal("EE100000002", supplier.Element(Cac + "PartyTaxScheme")?.Element(Cbc + "CompanyID")?.Value);
        var totals = root.Element(Cac + "LegalMonetaryTotal")!;
        Assert.Equal("421.60", totals.Element(Cbc + "PayableAmount")?.Value);
        Assert.Equal("EUR", totals.Element(Cbc + "PayableAmount")?.Attribute("currencyID")?.Value);
        Assert.Equal(2, root.Elements(Cac + "InvoiceLine").Count());
        Assert.Equal("81.60", root.Element(Cac + "TaxTotal")?.Element(Cbc + "TaxAmount")?.Value);
    }

    [Fact]
    public void N62_an_outside_scope_line_stays_category_O_with_VATEX_EU_O()
    {
        // [SCENARIO] N9 / N62 / open question 45: #194 item 87 changes only the Estonian e-arve output (TAX 0% with the
        // KMS §15(4)1) reference); EN 16931 and Peppol BIS keep category O ("not subject to VAT") with VATEX-EU-O.
        var model = InvoiceModel() with
        {
            Lines = [new EInvoiceLine("1", "Consulting for a Norwegian firm", 1m, "C62", 10.00m, 10.00m, new EInvoiceVatCategory("O", 0m))],
            VatBreakdown = [new EInvoiceVatBreakdown("O", 0m, 10.00m, 0m, "VATEX-EU-O", null)],
            Totals = new EInvoiceTotals(10.00m, 0m, 0m, 10.00m, 0m, null, 10.00m, 0m, 0m, 10.00m),
        };

        var root = XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5))))).Root!;

        var line = Assert.Single(root.Elements(Cac + "InvoiceLine"));
        Assert.Equal("O", line.Element(Cac + "Item")?.Element(Cac + "ClassifiedTaxCategory")?.Element(Cbc + "ID")?.Value);
        var category = Assert.Single(root.Element(Cac + "TaxTotal")!.Elements(Cac + "TaxSubtotal")).Element(Cac + "TaxCategory")!;
        Assert.Equal(("O", "VATEX-EU-O"), (category.Element(Cbc + "ID")?.Value, category.Element(Cbc + "TaxExemptionReasonCode")?.Value));
        Assert.DoesNotContain(root.Descendants(Cbc + "ID"), e => e.Parent?.Name.LocalName is "TaxCategory" or "ClassifiedTaxCategory" && e.Value is "Z" or "S");
        Assert.Equal(Json(model), Json(Format.Parse(Format.Serialize(model, new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5)))).Invoice));
    }

    [Fact]
    public void N62_a_credit_note_is_a_UBL_CreditNote_with_its_billing_reference()
    {
        // [SCENARIO] N62
        var bytes = Format.Serialize(CreditNoteModel(), new EInvoiceSerializeContext("F2", new DateOnly(2026, 11, 20)));
        var root = XDocument.Parse(Encoding.UTF8.GetString(bytes)).Root!;

        Assert.Equal(XName.Get("CreditNote", PeppolBisBillingFormat.CreditNoteNamespace), root.Name);
        Assert.Equal("381", root.Element(Cbc + "CreditNoteTypeCode")?.Value);
        Assert.Equal("A-1001", root.Element(Cac + "BillingReference")?.Element(Cac + "InvoiceDocumentReference")?.Element(Cbc + "ID")?.Value);
        Assert.Single(root.Elements(Cac + "CreditNoteLine"));
        Assert.Equal("49.60", root.Element(Cac + "LegalMonetaryTotal")?.Element(Cbc + "PayableAmount")?.Value);

        // e-invoice-channel-seams decision 30 (#339): a credit note we build carries the seller's account, so its CreditNote
        // gains PaymentMeans with that account, after the parties and before the tax total (UBL 2.1's order).
        const string Iban = "EE382200221020145685";
        var withAccount = XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(
            CreditNoteModel() with { PaymentAccounts = [new EInvoicePaymentAccount(Iban, "LHVBEE22", null)] },
            new EInvoiceSerializeContext("F2", new DateOnly(2026, 11, 20))))).Root!;
        var means = Assert.Single(withAccount.Elements(Cac + "PaymentMeans"));
        Assert.Equal(Iban, means.Element(Cac + "PayeeFinancialAccount")?.Element(Cbc + "ID")?.Value);
        var order = withAccount.Elements().Select(e => e.Name.LocalName).ToList();
        Assert.True(
            order.IndexOf("AccountingCustomerParty") < order.IndexOf("PaymentMeans") && order.IndexOf("PaymentMeans") < order.IndexOf("TaxTotal"),
            $"PaymentMeans must come after AccountingCustomerParty and before TaxTotal: {string.Join(", ", order)}.");
    }

    [Fact]
    public void N62_parse_of_serialize_is_the_model_and_serializing_is_deterministic()
    {
        // [INVARIANT] Round trip (#508 N3: for models without personItemName) and deterministic output, for any model the syntax carries.
        Model.Sample(
            model =>
            {
                var context = new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5));
                var bytes = Format.Serialize(model, context);

                Assert.Equal(bytes, Format.Serialize(model, context));
                Assert.True(Format.Recognizes(bytes));
                var parsed = Format.Parse(bytes);
                Assert.Empty(parsed.Problems);
                Assert.Equal(Json(model), Json(parsed.Invoice));

                // #508 N3: the generator leaves personItemName out, and parsing never sets it.
                Assert.All(model.Lines, l => Assert.Null(l.PersonItemName));
                Assert.All(parsed.Invoice!.Lines, l => Assert.Null(l.PersonItemName));
            },
            iter: 200);
    }

    [Fact]
    public void N62_text_is_escaped_never_markup()
    {
        // [INVARIANT] Untrusted text in a model (an item name with markup) is written as text and read back unchanged.
        var model = InvoiceModel() with { Lines = [InvoiceModel().Lines[0] with { ItemName = "</cbc:Name><cbc:ID>evil</cbc:ID> & \"q\"" }, InvoiceModel().Lines[1]] };

        var bytes = Format.Serialize(model, new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5)));

        Assert.DoesNotContain("<cbc:ID>evil", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        Assert.Equal(model.Lines[0].ItemName, Format.Parse(bytes).Invoice!.Lines[0].ItemName);
    }

    [Fact]
    public void N63_peppol_needs_both_electronic_addresses()
    {
        // [SCENARIO] N63
        var model = InvoiceModel() with
        {
            Seller = InvoiceModel().Seller with { ElectronicAddress = null },
            Buyer = InvoiceModel().Buyer with { ElectronicAddress = null },
        };

        var errors = Format.Validate(model);

        Assert.Contains(errors, e => e.Code == EInvoiceErrors.BusinessRule && e.Rule == "PEPPOL-EN16931-R020" && e.Field == "invoice.seller.electronicAddress");
        Assert.Contains(errors, e => e.Code == EInvoiceErrors.BusinessRule && e.Rule == "PEPPOL-EN16931-R010" && e.Field == "invoice.buyer.electronicAddress");
        Assert.Equal(2, errors.Count);
    }

    [Fact]
    public void N64_a_DTD_is_refused_without_expanding_it()
    {
        // [SCENARIO] N64
        var xml = Invoice.Replace("<?xml version=\"1.0\" encoding=\"UTF-8\"?>", "<?xml version=\"1.0\"?><!DOCTYPE Invoice [<!ENTITY x SYSTEM \"file:///etc/passwd\">]>", StringComparison.Ordinal)
            .Replace("<cbc:BuyerReference>PO-77</cbc:BuyerReference>", "<cbc:BuyerReference>&x;</cbc:BuyerReference>", StringComparison.Ordinal);

        var result = Format.Parse(Utf8(xml));

        Assert.Null(result.Invoice);
        Assert.Equal(EInvoiceErrors.XmlDtd, Assert.Single(result.Problems).Code);
    }

    [Theory]
    [InlineData("<cbc:PayableAmount currencyID=\"EUR\">421.60</cbc:PayableAmount>", "<cbc:PayableAmount currencyID=\"EUR\">12,5O</cbc:PayableAmount>", "invoice.totals.payable", "BT-115")]
    [InlineData("<cbc:IssueDate>2026-11-03</cbc:IssueDate>", "<cbc:IssueDate>05.11.2026</cbc:IssueDate>", "invoice.issueDate", "BT-2")]
    [InlineData("<cbc:InvoicedQuantity unitCode=\"C62\">1</cbc:InvoicedQuantity>", "<cbc:InvoicedQuantity unitCode=\"C62\">one</cbc:InvoicedQuantity>", "invoice.lines[1].quantity", "BT-129")]
    public void N64_a_malformed_value_is_a_field_problem_naming_its_business_term(string good, string bad, string field, string rule)
    {
        // [SCENARIO] N64
        var result = Format.Parse(Utf8(Invoice.Replace(good, bad, StringComparison.Ordinal)));

        var problem = Assert.Single(result.Problems, p => p.Code == EInvoiceErrors.FieldInvalid);
        Assert.Equal((field, rule), (problem.Field, problem.Rule));
    }

    [Fact]
    public void N64_garbage_is_not_xml_and_parse_never_throws()
    {
        // [SCENARIO] N64
        var result = Format.Parse(Utf8("<Invoice xmlns=\"urn:oasis:names:specification:ubl:schema:xsd:Invoice-2\"><cbc:ID>"));

        Assert.Null(result.Invoice);
        Assert.Equal(EInvoiceErrors.NotXml, Assert.Single(result.Problems).Code);
    }
}
