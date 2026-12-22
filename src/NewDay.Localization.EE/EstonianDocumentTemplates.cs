using NewDay.Modules.Documents;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian system templates of the sales invoice and the sales credit memo, in Estonian and English, for
/// companies whose country is EE (spec D34–D39). They print every field KMS §37(7) and RPS §7(3) require: number
/// and date; seller name, address, registry code and KMKR number; buyer name, address, registry code and VAT
/// number; per line description, quantity, unit price and amount; the taxable amount per rate with the rate; the
/// VAT (also in euros for a foreign currency); the supply date when it differs; the tax categories' notes (e.g.
/// "pöördmaksustamine"); due date and bank accounts; a credit memo names the invoice it credits (KMS §37(4)).
/// Drafts print "MUSTAND / DRAFT".
/// </summary>
public static class EstonianDocumentTemplates
{
    /// <summary>Code of the Estonian sales invoice template.</summary>
    public const string SalesInvoiceEt = "ee.sales-invoice.et";

    /// <summary>Code of the English sales invoice template for Estonian companies.</summary>
    public const string SalesInvoiceEn = "ee.sales-invoice.en";

    /// <summary>Code of the Estonian sales credit memo template.</summary>
    public const string SalesCreditMemoEt = "ee.sales-credit-memo.et";

    /// <summary>Code of the English sales credit memo template for Estonian companies.</summary>
    public const string SalesCreditMemoEn = "ee.sales-credit-memo.en";

    /// <summary>The four templates, each with country <see cref="EstonianLocalizationModule.PackCode"/>.</summary>
    public static IReadOnlyList<SystemTemplate> All { get; } =
    [
        new(SalesInvoiceEt, DocumentTypes.SalesInvoice, DocumentLanguages.Et, EstonianLocalizationModule.PackCode, SalesDocumentLayout.Version, SalesDocumentLayout.Invoice(Estonian)),
        new(SalesInvoiceEn, DocumentTypes.SalesInvoice, DocumentLanguages.En, EstonianLocalizationModule.PackCode, SalesDocumentLayout.Version, SalesDocumentLayout.Invoice(English)),
        new(SalesCreditMemoEt, DocumentTypes.SalesCreditMemo, DocumentLanguages.Et, EstonianLocalizationModule.PackCode, SalesDocumentLayout.Version, SalesDocumentLayout.CreditMemo(Estonian)),
        new(SalesCreditMemoEn, DocumentTypes.SalesCreditMemo, DocumentLanguages.En, EstonianLocalizationModule.PackCode, SalesDocumentLayout.Version, SalesDocumentLayout.CreditMemo(English)),
    ];

    /// <summary>The Estonian words, with the legal labels (registrikood, KMKR, viitenumber, käibemaks, kreeditarve).</summary>
    private static SalesDocumentLabels Estonian => new(
        InvoiceTitle: "Arve",
        CreditMemoTitle: "Kreeditarve",
        Draft: "MUSTAND / DRAFT",
        RegistrationNumber: "Registrikood",
        VatNumber: "KMKR",
        Address: "Aadress",
        Buyer: "Ostja",
        InvoiceDate: "Arve kuupäev",
        CreditMemoDate: "Kreeditarve kuupäev",
        SupplyDate: "Tarne kuupäev",
        DueDate: "Maksetähtaeg",
        CustomerReference: "Teie viide",
        PaymentReference: "Viitenumber",
        CreditedInvoice: "Krediteeritav arve",
        Currency: "Valuuta",
        ExchangeRate: "Valuutakurss",
        LineNo: "Nr",
        Description: "Kirjeldus",
        Quantity: "Kogus",
        UnitPrice: "Ühikuhind",
        TaxRate: "KM %",
        Amount: "Summa",
        TaxableAmount: "Maksustatav summa",
        Tax: "Käibemaks",
        Net: "Summa käibemaksuta",
        Total: "Kokku",
        PaymentDetails: "Makseandmed");

    /// <summary>The English words for Estonian companies ("Registry code", "Reference number" for the viitenumber).</summary>
    private static SalesDocumentLabels English => new(
        InvoiceTitle: "Invoice",
        CreditMemoTitle: "Credit memo",
        Draft: "MUSTAND / DRAFT",
        RegistrationNumber: "Registry code",
        VatNumber: "VAT number",
        Address: "Address",
        Buyer: "Bill to",
        InvoiceDate: "Invoice date",
        CreditMemoDate: "Credit memo date",
        SupplyDate: "Supply date",
        DueDate: "Due date",
        CustomerReference: "Your reference",
        PaymentReference: "Reference number",
        CreditedInvoice: "Credits invoice",
        Currency: "Currency",
        ExchangeRate: "Exchange rate",
        LineNo: "No.",
        Description: "Description",
        Quantity: "Quantity",
        UnitPrice: "Unit price",
        TaxRate: "VAT %",
        Amount: "Amount",
        TaxableAmount: "Taxable amount",
        Tax: "VAT",
        Net: "Total without VAT",
        Total: "Total",
        PaymentDetails: "Payment details");
}
