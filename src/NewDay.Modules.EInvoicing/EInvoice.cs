using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>Whether an e-invoice is an invoice or a credit note (EN 16931 BT-3: 380 or 381).</summary>
public enum EInvoiceKind
{
    /// <summary>A commercial invoice (UNCL1001 380).</summary>
    Invoice,

    /// <summary>A credit note (UNCL1001 381). Its amounts are positive; the kind makes it a credit.</summary>
    CreditNote,
}

/// <summary>
/// An e-invoice on the EN 16931-1 semantic model: the business terms (BT) and groups (BG) this slice carries
/// (spec docs/specs/slice-3/e-invoicing.md §2). One model for every format: a format serializes it and parses into it.
/// Built from a posted sales document by <see cref="EInvoiceBuilder"/>; parsed from received bytes by a format, which
/// returns fields only (design rule 7): invoice notes and payment terms text are never kept.
/// </summary>
/// <param name="Kind">Invoice or credit note (BT-3).</param>
/// <param name="Number">The invoice number (BT-1).</param>
/// <param name="IssueDate">The issue date (BT-2).</param>
/// <param name="DueDate">The payment due date (BT-9), or null.</param>
/// <param name="TaxPointDate">The VAT point date (BT-7) when it differs from the issue date, else null.</param>
/// <param name="Currency">The invoice currency (BT-5), ISO 4217.</param>
/// <param name="TaxCurrency">The VAT accounting currency (BT-6) when it differs from <paramref name="Currency"/>, else null.</param>
/// <param name="BuyerReference">The buyer's reference (BT-10), or null.</param>
/// <param name="PaymentReference">The remittance information / payment reference (BT-83), or null.</param>
/// <param name="PrecedingInvoice">The invoice a credit note refers to (BG-3), or null.</param>
/// <param name="Seller">The seller (BG-4).</param>
/// <param name="Buyer">The buyer (BG-7).</param>
/// <param name="PaymentAccounts">Credit transfer accounts (BG-17), in order.</param>
/// <param name="Lines">The lines (BG-25), in order.</param>
/// <param name="VatBreakdown">The VAT breakdown (BG-23) per VAT category code and rate, in order of first appearance.</param>
/// <param name="Totals">The document totals (BG-22).</param>
/// <param name="Notes">Invoice notes (BT-22) of an outgoing invoice (e.g. the legal basis of a reverse charge); always empty on a parsed one.</param>
public sealed record EInvoice(
    EInvoiceKind Kind,
    string Number,
    DateOnly IssueDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate,
    DateOnly? TaxPointDate,
    string Currency,
    string? TaxCurrency,
    [UntrustedText("an e-invoice: as the document states it")] string? BuyerReference,
    string? PaymentReference,
    EInvoicePrecedingInvoice? PrecedingInvoice,
    EInvoiceParty Seller,
    [UntrustedText("an e-invoice: as the document states it")] EInvoiceParty Buyer,
    IReadOnlyList<EInvoicePaymentAccount> PaymentAccounts,
    IReadOnlyList<EInvoiceLine> Lines,
    IReadOnlyList<EInvoiceVatBreakdown> VatBreakdown,
    EInvoiceTotals Totals,
    [UntrustedText("an e-invoice: as the document states it")] IReadOnlyList<string> Notes);

/// <summary>A party of an e-invoice (BG-4 seller, BG-7 buyer).</summary>
/// <param name="Name">The legal name (BT-27 / BT-44).</param>
/// <param name="RegistrationNumber">The legal registration identifier (BT-30 / BT-47), or null.</param>
/// <param name="VatNumber">The VAT identifier with its country prefix (BT-31 / BT-48), or null.</param>
/// <param name="Address">The postal address (BG-5 / BG-8), or null.</param>
/// <param name="ElectronicAddress">The electronic address (BT-34 / BT-49), or null.</param>
public sealed record EInvoiceParty(
    [Label("en", "Name"), Label("et", "Nimi")] [UntrustedText("an e-invoice: as the document states it")] [UnattributedPersonalData("an e-invoice party as the document names it, before it is matched to a customer or vendor; listed, sealed in a later increment")] string Name,
    [AgentVisible("a registration number: a typed code that matching uses")] [UnattributedPersonalData("an e-invoice party as the document names it, before it is matched to a customer or vendor; listed, sealed in a later increment")] string? RegistrationNumber,
    [AgentVisible("a VAT number: a typed code that matching uses")] [UnattributedPersonalData("an e-invoice party as the document names it, before it is matched to a customer or vendor; listed, sealed in a later increment")] string? VatNumber,
    [UntrustedText("an e-invoice: as the document states it")] [UnattributedPersonalData("an e-invoice party as the document names it, before it is matched to a customer or vendor; listed, sealed in a later increment")] EInvoiceAddress? Address,
    [AgentVisible("a record whose members are classified one by one (its value is untrusted, its scheme a code)")] [UnattributedPersonalData("an e-invoice party as the document names it, before it is matched to a customer or vendor; listed, sealed in a later increment")] EInvoiceElectronicAddress? ElectronicAddress);

/// <summary>
/// A postal address. The buyer's has the parts its document was posted with; the seller's, and that of a customer whose address
/// is one text, is that text in <paramref name="Line1"/>, without a city or a post code.
/// </summary>
/// <param name="Line1">The first address line (BT-35 / BT-50): both street lines, or the whole address as one text; or null.</param>
/// <param name="City">The city (BT-37 / BT-52), or null.</param>
/// <param name="PostalCode">The post code (BT-38 / BT-53), or null.</param>
/// <param name="CountryCode">The ISO 3166-1 alpha-2 country code (BT-40 / BT-55).</param>
public sealed record EInvoiceAddress(string? Line1, string? City, string? PostalCode, string CountryCode);

/// <summary>An electronic address with its scheme (the electronic address scheme code list of EN 16931), e.g. a scheme code and a registry code.</summary>
/// <param name="Scheme">The scheme identifier.</param>
/// <param name="Value">The address in that scheme.</param>
public sealed record EInvoiceElectronicAddress(string Scheme, [UntrustedText("an e-invoice: as the document states it")] string Value);

/// <summary>The invoice a credit note corrects (BG-3).</summary>
/// <param name="Number">Its number (BT-25).</param>
/// <param name="IssueDate">Its issue date (BT-26), or null.</param>
public sealed record EInvoicePrecedingInvoice(string Number, DateOnly? IssueDate);

/// <summary>An account to pay to by credit transfer (BG-17).</summary>
/// <param name="Iban">The account identifier (BT-84), an IBAN.</param>
/// <param name="Bic">The payment service provider (BT-86), or null.</param>
/// <param name="AccountName">The account name (BT-85), or null.</param>
public sealed record EInvoicePaymentAccount(string Iban, string? Bic, [UntrustedText("an e-invoice: as the document states it")] string? AccountName);

/// <summary>A VAT category code (UNCL5305: S, Z, E, AE, K, G, O) and rate in percent.</summary>
/// <param name="Code">The category code (BT-151 on a line, BT-118 in the breakdown).</param>
/// <param name="Rate">The rate in percent (BT-152 / BT-119); 0 for every code but S.</param>
public sealed record EInvoiceVatCategory(string Code, [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal Rate);

/// <summary>An invoice line (BG-25).</summary>
/// <param name="Id">The line identifier (BT-126), e.g. <c>1</c>.</param>
/// <param name="ItemName">The item name (BT-153): the line's description.</param>
/// <param name="Quantity">The invoiced quantity (BT-129).</param>
/// <param name="UnitCode">The unit of measure (BT-130, UN/ECE Recommendation 20); <c>C62</c> (one) when the document has no unit.</param>
/// <param name="NetPrice">The item net price (BT-146).</param>
/// <param name="NetAmount">The line net amount (BT-131).</param>
/// <param name="Vat">The line's VAT category and rate (BT-151, BT-152).</param>
/// <param name="PersonItemName">
/// The line as it names a person, sealed with the person's document key (spec invoice-line-person-names M3, N1), or null.
/// BT-153 is written at send time from the display rule: its text unless null or the erasure placeholder, else
/// <paramref name="ItemName"/>. Inbound parsing never sets it.
/// </param>
public sealed record EInvoiceLine(
    string Id,
    [UntrustedText("an e-invoice: as the document states it")] string ItemName,
    decimal Quantity,
    string UnitCode,
    decimal NetPrice,
    decimal NetAmount,
    EInvoiceVatCategory Vat,
    [NotPersonalData("the container of the sealed person text; its Text member is classified as personal data")] global::NewDay.Modules.Sales.LinePersonText? PersonItemName = null);

/// <summary>The VAT of one category code and rate (BG-23).</summary>
/// <param name="CategoryCode">The VAT category code (BT-118).</param>
/// <param name="Rate">The rate in percent (BT-119).</param>
/// <param name="TaxableAmount">The taxable amount (BT-116).</param>
/// <param name="TaxAmount">The VAT amount (BT-117).</param>
/// <param name="ExemptionReasonCode">The exemption reason code (BT-121, VATEX list), or null.</param>
/// <param name="ExemptionReason">The exemption reason text (BT-120), or null.</param>
public sealed record EInvoiceVatBreakdown(
    string CategoryCode,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal Rate,
    decimal TaxableAmount,
    decimal TaxAmount,
    string? ExemptionReasonCode,
    [UntrustedText("an e-invoice: as the document states it")] string? ExemptionReason);

/// <summary>The document totals (BG-22), in the invoice currency except <paramref name="TaxTotalInTaxCurrency"/>.</summary>
/// <param name="LineNetTotal">Sum of the line net amounts (BT-106).</param>
/// <param name="AllowanceTotal">Sum of document-level allowances (BT-107); 0 for none.</param>
/// <param name="ChargeTotal">Sum of document-level charges (BT-108); 0 for none.</param>
/// <param name="TaxExclusive">Total without VAT (BT-109).</param>
/// <param name="TaxTotal">Total VAT (BT-110).</param>
/// <param name="TaxTotalInTaxCurrency">Total VAT in the VAT accounting currency (BT-111), or null without one.</param>
/// <param name="TaxInclusive">Total with VAT (BT-112).</param>
/// <param name="Prepaid">Paid amount (BT-113); 0 for none.</param>
/// <param name="Rounding">Rounding amount (BT-114); 0 for none.</param>
/// <param name="Payable">Amount due for payment (BT-115).</param>
public sealed record EInvoiceTotals(
    decimal LineNetTotal,
    decimal AllowanceTotal,
    decimal ChargeTotal,
    decimal TaxExclusive,
    decimal TaxTotal,
    decimal? TaxTotalInTaxCurrency,
    decimal TaxInclusive,
    decimal Prepaid,
    decimal Rounding,
    decimal Payable);

/// <summary>
/// A problem found in an e-invoice, kept as data (in events and records): the shape of a <see cref="NewDay.Kernel.TypedError"/>
/// without the suggestion.
/// </summary>
/// <param name="Code">The stable code, e.g. <c>e-invoice.business-rule</c> or <c>e-invoice.xml-dtd</c>.</param>
/// <param name="Message">An English explanation.</param>
/// <param name="Field">The path in the model, e.g. <c>invoice.totals.payable</c>, or null.</param>
/// <param name="Rule">The rule, e.g. <c>BR-CO-15</c> or <c>BT-115</c>, or null.</param>
public sealed record EInvoiceProblem(string Code, [UntrustedText("a parser's message about an outside file, which quotes the file")] string Message, string? Field = null, string? Rule = null);
