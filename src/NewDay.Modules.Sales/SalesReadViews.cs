using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>Names of the sales module's read surface: record entities, queries, lookups and read models.</summary>
public static class SalesReadNames
{
    /// <summary>The customer record (<c>/records/customer/{customerId}</c>) and lookup.</summary>
    public const string Customer = "customer";

    /// <summary>The posted sales invoice record (<c>/records/sales-invoice/{number}</c>) and lookup.</summary>
    public const string Invoice = "sales-invoice";

    /// <summary>The posted sales credit memo record (<c>/records/sales-credit-memo/{number}</c>).</summary>
    public const string CreditMemo = "sales-credit-memo";

    /// <summary>The customers of the company, by name; rows <see cref="CustomerListRow"/>.</summary>
    public const string CustomerList = "customer.list";

    /// <summary>The posted invoices of the company, newest first (posting date, then number, descending); rows <see cref="SalesInvoiceListRow"/>, filter <c>customerId</c>.</summary>
    public const string InvoiceList = "sales.invoice-list";

    /// <summary>The posted credit memos of the company, newest first (posting date, then number, descending); rows <see cref="SalesCreditMemoListRow"/>, filters <c>customerId</c>, <c>invoiceNo</c>.</summary>
    public const string CreditMemoList = "sales.credit-memo-list";

    /// <summary>
    /// The lookup of shipments with lines not yet invoiced (filter <c>customerId</c>), which a sales invoice line names in
    /// <c>shipmentNo</c>; the orders module provides it (docs/specs/orders.md, "Contracts and web").
    /// </summary>
    public const string ShipmentToInvoice = "sales-shipment-to-invoice";

    /// <summary>The lookup of a shipment's lines not yet invoiced (filter <c>shipmentNo</c>); the orders module provides it.</summary>
    public const string ShipmentLineToInvoice = "sales-shipment-line-to-invoice";

    /// <summary>The sales invoice draft record (<c>/records/sales-invoice-draft/{draftId}</c>).</summary>
    public const string InvoiceDraft = "sales-invoice-draft";

    /// <summary>The open sales invoice drafts of the company, newest first (saving date, descending); rows <see cref="SalesInvoiceDraftListRow"/>, filter <c>customerId</c>.</summary>
    public const string InvoiceDraftList = "sales.invoice-draft-list";
}

/// <summary>A customer as its record shows it (<c>GET /records/customer/{customerId}</c>).</summary>
/// <param name="Id">The customer id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="PostingGroup">The customer posting group code.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="Balance">What the customer owes: its balance in the company's ledger, base currency, debit positive.</param>
/// <param name="VatTreatment">The VAT treatment: <c>domestic</c>, <c>eu</c> or <c>non-eu</c> (spec vat-from-item T30); null for a customer stored before treatments existed (T35) or created by an agent until a person accepts its proposal.</param>
/// <param name="VatTreatmentProposal"><c>pending</c> while a VAT treatment proposal waits for a person, else <c>none</c> (spec vat-treatment-person-only decision 10).</param>
/// <param name="PendingVatTreatment">The proposed VAT treatment, or null when nothing is pending; not in effect until a person accepts it.</param>
/// <param name="Number">The party's number (e.g. C-0001), or null for one stored before numbers existed (spec slice-4/parties decision 8).</param>
/// <param name="Email">The e-mail address, or null.</param>
/// <param name="Phone">The phone number, or null.</param>
/// <param name="ContactName">The contact person, or null.</param>
/// <param name="PostalCode">The postal code, or null.</param>
/// <param name="City">The city, or null.</param>
/// <param name="CountryCode">The country (ISO 3166-1 alpha-2), or null.</param>
/// <param name="LanguageCode">The language (ISO 639-1), or null.</param>
/// <param name="Blocked">True when no new invoices are accepted.</param>
/// <param name="Street2">The second address line, or null.</param>
/// <param name="Region">The region, or null.</param>
[Label("en", "Customer")]
[Label("et", "Klient")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerView(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood"), Importance(FieldImportance.Primary)] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber,
    [Label("en", "Address"), Label("et", "Aadress")] string? Address,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int PaymentTermsDays,
    [Label("en", "Balance"), Label("et", "Saldo"), Money, ExplainBalance(SalesStreams.CustomerPartyKind), Importance(FieldImportance.Primary)] decimal Balance,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine"),
     Option("domestic", "en", "Domestic"), Option("domestic", "et", "Kodumaine"),
     Option("eu", "en", "EU"), Option("eu", "et", "EL"),
     Option("non-eu", "en", "Outside the EU"), Option("non-eu", "et", "Väljaspool EL-i")] string? VatTreatment,
    [Label("en", "VAT treatment proposal"), Label("et", "Käibemaksukohtlemise ettepanek"),
     Option(VatTreatmentProposalStatus.None, "en", "None"), Option(VatTreatmentProposalStatus.None, "et", "Puudub"),
     Option(VatTreatmentProposalStatus.Pending, "en", "Waiting for a person"), Option(VatTreatmentProposalStatus.Pending, "et", "Ootab kinnitamist")] string VatTreatmentProposal,
    [Label("en", "Proposed VAT treatment"), Label("et", "Pakutud käibemaksukohtlemine"),
     Option("domestic", "en", "Domestic"), Option("domestic", "et", "Kodumaine"),
     Option("eu", "en", "EU"), Option("eu", "et", "EL"),
     Option("non-eu", "en", "Outside the EU"), Option("non-eu", "et", "Väljaspool EL-i")] string? PendingVatTreatment,
    [Label("en", "Number"), Label("et", "Number"), Importance(FieldImportance.Primary)] string? Number = null,
    [Label("en", "E-mail"), Label("et", "E-post")] string? Email = null,
    [Label("en", "Phone"), Label("et", "Telefon")] string? Phone = null,
    [Label("en", "Contact person"), Label("et", "Kontaktisik")] string? ContactName = null,
    [Label("en", "Postal code"), Label("et", "Postiindeks")] string? PostalCode = null,
    [Label("en", "City"), Label("et", "Linn")] string? City = null,
    [Label("en", "Country"), Label("et", "Riik")] string? CountryCode = null,
    [Label("en", "Language"), Label("et", "Keel")] string? LanguageCode = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false,
    [Label("en", "Address line 2"), Label("et", "Aadressi 2. rida")] string? Street2 = null,
    [Label("en", "Region"), Label("et", "Maakond")] string? Region = null);

/// <summary>One line of a posted sales document as its record shows it.</summary>
/// <param name="LineNo">The line's position, from 1.</param>
/// <param name="Description">What was sold.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the document's currency.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="TaxCategory">The tax category.</param>
/// <param name="TaxRate">The tax rate in percent.</param>
/// <param name="Amount">Quantity × unit price, in the document's currency.</param>
/// <param name="TaxAmount">The line's tax, in the document's currency.</param>
[Label("en", "Line")]
[Label("et", "Rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesDocumentLineView(
    [Label("en", "Line"), Label("et", "Rida"), Hidden] int LineNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Money("currency")] decimal UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string TaxCategory,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal TaxRate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Tax"), Label("et", "Maks"), Money("currency")] decimal TaxAmount);

/// <summary>A posted sales invoice as its record shows it (<c>GET /records/sales-invoice/{number}</c>).</summary>
/// <param name="Number">The invoice number, e.g. SI-1.</param>
/// <param name="Status"><c>posted</c>, or <c>credited</c> once a credit memo credited it.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
/// <param name="Customer">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The invoice date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the invoice currency.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Net">The sum of the line amounts, in the invoice currency.</param>
/// <param name="Tax">The tax, in the invoice currency.</param>
/// <param name="Total">What the customer owes, in the invoice currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the receivables line).</param>
/// <param name="CustomerRegistrationNumber">The customer's registration number as the document names it (its party snapshot); null when it had none or the document was posted before snapshots (shown as "—").</param>
/// <param name="CustomerVatNumber">The customer's VAT number as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerAddress">The customer's address (the street line, or the whole address as one text) as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerVersion">The customer record's version the snapshot was taken from; null when no snapshot.</param>
/// <param name="CustomerPostalCode">The customer's postal code as the document names it (its party snapshot); null when none or no snapshot (spec slice-4/parties decision 6).</param>
/// <param name="CustomerCity">The customer's city as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerCountryCode">The customer's country as the document names it; null when none or no snapshot.</param>
/// <param name="IssuedNo">The number the invoice was issued under elsewhere (spec issued-numbers-and-annex-warnings IN12); null when it is issued under <paramref name="Number"/> (shown as "—").</param>
/// <param name="DueDateRule">The provider of <c>finance.due-date</c> that gave the due date, the posted event's <c>dueDateRule</c> (docs/specs/reservation-due-date-numbering-rules.md, #626); null for the built-in rule and when the due date was given. The web shows it as a marker under the due date.</param>
/// <param name="CustomerStreet2">The customer's second address line as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerRegion">The customer's region as the document names it; null when none or no snapshot.</param>
[Label("en", "Sales invoice")]
[Label("et", "Müügiarve")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceView(
    [Label("en", "Number"), Label("et", "Number")] string Number,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("credited", "en", "Credited"), Option("credited", "et", "Krediteeritud")] string Status,
    [Label("en", "Credit memo"), Label("et", "Kreeditarve"), Reference(SalesReadNames.CreditMemo)] string? CreditMemoNo,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer), Importance(FieldImportance.Primary)] RecordRef Customer,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Importance(FieldImportance.Primary)] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg"), Importance(FieldImportance.Primary)] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss"), Scale(10)] decimal ExchangeRate,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesDocumentLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas"), Money] decimal TotalAccounting,
    [Label("en", "Customer registration number"), Label("et", "Kliendi registrikood")] string? CustomerRegistrationNumber = null,
    [Label("en", "Customer VAT number"), Label("et", "Kliendi KMKR number")] string? CustomerVatNumber = null,
    [Label("en", "Customer address"), Label("et", "Kliendi aadress")] string? CustomerAddress = null,
    [Label("en", "Customer record version"), Label("et", "Kliendi kirje versioon")] long? CustomerVersion = null,
    [Label("en", "Customer postal code"), Label("et", "Kliendi postiindeks")] string? CustomerPostalCode = null,
    [Label("en", "Customer city"), Label("et", "Kliendi linn")] string? CustomerCity = null,
    [Label("en", "Customer country"), Label("et", "Kliendi riik")] string? CustomerCountryCode = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Importance(FieldImportance.Primary)] string? IssuedNo = null,
    [Label("en", "Due date rule"), Label("et", "Maksetähtaja reegel"), Hidden] string? DueDateRule = null,
    [Label("en", "Customer address line 2"), Label("et", "Kliendi aadressi 2. rida")] string? CustomerStreet2 = null,
    [Label("en", "Customer region"), Label("et", "Kliendi maakond")] string? CustomerRegion = null);

/// <summary>A posted sales credit memo as its record shows it (<c>GET /records/sales-credit-memo/{number}</c>).</summary>
/// <param name="Number">The credit memo number, e.g. SC-1.</param>
/// <param name="Invoice">The invoice it credits; null on a standalone credit memo (its invoice is not in New Day, docs/specs/standalone-credit-memos.md).</param>
/// <param name="Customer">The customer.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The credit memo date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Lines">The lines (the invoice's).</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The tax credited.</param>
/// <param name="Total">The total credited, in the currency.</param>
/// <param name="TotalAccounting">The total in the base currency.</param>
/// <param name="CustomerRegistrationNumber">The customer's registration number as the document names it (its party snapshot); null when it had none or the document was posted before snapshots (shown as "—").</param>
/// <param name="CustomerVatNumber">The customer's VAT number as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerAddress">The customer's address (the street line, or the whole address as one text) as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerVersion">The customer record's version the snapshot was taken from; null when no snapshot.</param>
/// <param name="Status"><c>posted</c>, or <c>reversed</c> once a standalone credit memo is reversed: the record's status tag (docs/specs/ui-polish.md U16).</param>
/// <param name="Reason">Why the invoice was credited, as given with the command; null when none (U13).</param>
/// <param name="CustomerPostalCode">The customer's postal code as the document names it (its party snapshot); null when none or no snapshot (spec slice-4/parties decision 6).</param>
/// <param name="CustomerCity">The customer's city as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerCountryCode">The customer's country as the document names it; null when none or no snapshot.</param>
/// <param name="IssuedNo">The number the credit memo was issued under elsewhere; null when it is issued under <paramref name="Number"/>.</param>
/// <param name="InvoiceIssuedNo">The number the credited invoice was issued under elsewhere, or null (spec IN12).</param>
/// <param name="OriginalInvoiceNo">A standalone credit memo's original invoice number, as text; null otherwise.</param>
/// <param name="OriginalInvoiceDate">A standalone credit memo's original invoice date; null when not given.</param>
/// <param name="ReversedOn">The date a standalone credit memo was reversed; null while it holds.</param>
/// <param name="CustomerStreet2">The customer's second address line as the document names it; null when none or no snapshot.</param>
/// <param name="CustomerRegion">The customer's region as the document names it; null when none or no snapshot.</param>
[Label("en", "Credit memo")]
[Label("et", "Kreeditarve")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesCreditMemoView(
    [Label("en", "Number"), Label("et", "Number")] string Number,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice), Importance(FieldImportance.Primary)] RecordRef? Invoice,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer), Importance(FieldImportance.Primary)] RecordRef Customer,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Importance(FieldImportance.Primary)] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesDocumentLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas"), Money] decimal TotalAccounting,
    [Label("en", "Customer registration number"), Label("et", "Kliendi registrikood")] string? CustomerRegistrationNumber = null,
    [Label("en", "Customer VAT number"), Label("et", "Kliendi KMKR number")] string? CustomerVatNumber = null,
    [Label("en", "Customer address"), Label("et", "Kliendi aadress")] string? CustomerAddress = null,
    [Label("en", "Customer record version"), Label("et", "Kliendi kirje versioon")] long? CustomerVersion = null,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status = "posted",
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null,
    [Label("en", "Customer postal code"), Label("et", "Kliendi postiindeks")] string? CustomerPostalCode = null,
    [Label("en", "Customer city"), Label("et", "Kliendi linn")] string? CustomerCity = null,
    [Label("en", "Customer country"), Label("et", "Kliendi riik")] string? CustomerCountryCode = null,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Importance(FieldImportance.Primary)] string? IssuedNo = null,
    [Label("en", "Invoice issued no."), Label("et", "Arve väljastatud nr")] string? InvoiceIssuedNo = null,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string? OriginalInvoiceNo = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn = null,
    [Label("en", "Customer address line 2"), Label("et", "Kliendi aadressi 2. rida")] string? CustomerStreet2 = null,
    [Label("en", "Customer region"), Label("et", "Kliendi maakond")] string? CustomerRegion = null);

/// <summary>A row of <see cref="SalesReadNames.CustomerList"/>.</summary>
/// <param name="Id">The customer id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="PostingGroup">The posting group.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="Balance">The customer's balance (receivables), base currency.</param>
/// <param name="Number">The party's number, or null for one stored before numbers existed (spec slice-4/parties decision 8).</param>
/// <param name="Blocked">True when no new invoices are accepted.</param>
/// <param name="CountryCode">The country, or null.</param>
/// <param name="UnknownCountry">True when the country stored is not a known code (<see cref="CountryCodes"/>): stored before the check, or restored (#903).</param>
[Label("en", "Customers")]
[Label("et", "Kliendid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerListRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood"), Searchable] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number"), Searchable] string? VatNumber,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int PaymentTermsDays,
    [Label("en", "Balance"), Label("et", "Saldo"), Money, ExplainBalance(SalesStreams.CustomerPartyKind)] decimal Balance,
    [Label("en", "Number"), Label("et", "Number")] string? Number = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false,
    [Label("en", "Country"), Label("et", "Riik")] string? CountryCode = null,
    [Label("en", "Unknown country code"), Label("et", "Tundmatu riigikood"), Filter] bool UnknownCountry = false);

/// <summary>A row of <see cref="SalesReadNames.InvoiceList"/>.</summary>
/// <param name="Id">The invoice number (the record id).</param>
/// <param name="Number">The invoice number.</param>
/// <param name="CustomerId">The customer id (filter).</param>
/// <param name="CustomerName">The customer's name on the invoice.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="Total">The total, in the invoice currency.</param>
/// <param name="Status"><c>posted</c> or <c>credited</c>.</param>
/// <param name="IssuedNo">The number the invoice was issued under elsewhere, or null (spec issued-numbers-and-annex-warnings IN13; searchable).</param>
[Label("en", "Sales invoices")]
[Label("et", "Müügiarved")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = SalesReadNames.Customer)] string CustomerId,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable, Sortable] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg"), Sortable] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number")] decimal Total,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("credited", "en", "Credited"), Option("credited", "et", "Krediteeritud")] string Status,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Searchable] string? IssuedNo = null);

/// <summary>A row of <see cref="SalesReadNames.CreditMemoList"/>.</summary>
/// <param name="Id">The credit memo number (the record id).</param>
/// <param name="Number">The credit memo number.</param>
/// <param name="InvoiceNo">The invoice it credits (filter); null on a standalone credit memo.</param>
/// <param name="CustomerId">The customer id (filter).</param>
/// <param name="CustomerName">The customer's name.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Total">The total credited, in the currency.</param>
/// <param name="IssuedNo">The number the credit memo was issued under elsewhere, or null (spec IN13; searchable).</param>
[Label("en", "Credit memos")]
[Label("et", "Kreeditarved")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesCreditMemoListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Invoice"), Label("et", "Arve"), Filter, Searchable] string? InvoiceNo,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter(Lookup = SalesReadNames.Customer)] string CustomerId,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable, Sortable] string CustomerName,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number")] decimal Total,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr"), Searchable] string? IssuedNo = null);

/// <summary>One line of a sales invoice draft as its record shows it: the draft line's members, as saved, and its amount.</summary>
/// <param name="Description">What is sold, or null.</param>
/// <param name="Quantity">How many, or null.</param>
/// <param name="UnitPrice">Price of one unit, without tax, or null.</param>
/// <param name="ProductGroup">The product posting group, or null.</param>
/// <param name="TaxCategory">The tax category, or null.</param>
/// <param name="Dimensions">Dimension values, or null.</param>
/// <param name="ShipmentNo">The shipment the line invoices, or null.</param>
/// <param name="ShipmentLineNo">The shipment line the line invoices, or null.</param>
/// <param name="SupplyDate">The line's own delivery date, or null.</param>
/// <param name="Amount">Quantity × unit price, rounded to the draft's net currency; null unless both are given (never 0 for "not yet").</param>
[Label("en", "Line")]
[Label("et", "Rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftLineView(
    [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal? Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Money("netCurrency")] decimal? UnitPrice,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ProductGroup,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string? TaxCategory,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions,
    [Label("en", "Shipment no."), Label("et", "Lähetuse nr")] string? ShipmentNo,
    [Label("en", "Shipment line no."), Label("et", "Lähetuse rea nr")] int? ShipmentLineNo,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("netCurrency")] decimal? Amount);

/// <summary>
/// A sales invoice draft as its record shows it (<c>GET /records/sales-invoice-draft/{draftId}</c>,
/// docs/specs/sales-invoice-drafts.md "Reads"): the content as saved, so what the record returns can be sent back as it
/// is (DR107), and no VAT or total, which do not exist before posting.
/// </summary>
/// <param name="Id">The draft id.</param>
/// <param name="Status"><c>draft</c> while open, then <c>posted</c> or <c>discarded</c>.</param>
/// <param name="Customer">The customer, with the name stored at the last save that changed something (decision 14).</param>
/// <param name="SavedOn">The UTC date of that save.</param>
/// <param name="PostingDate">The posting date the person set, or null: decided at posting.</param>
/// <param name="DocumentDate">The invoice date, or null.</param>
/// <param name="SupplyDate">The delivery or service date, or null.</param>
/// <param name="DueDate">The due date, or null.</param>
/// <param name="Currency">The currency as saved; null when none was given (decided at posting, decision 17).</param>
/// <param name="NetCurrency">The currency the amounts are rounded and shown in: <paramref name="Currency"/> or the base currency.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="QuoteId">The quote the invoice comes from, or null.</param>
/// <param name="IssuedNo">The number the invoice was issued under elsewhere, or null.</param>
/// <param name="Custom">The custom field values, without those of fields the company has removed since (decision 9); not shown, a source for the invoice form only.</param>
/// <param name="Lines">The lines as saved, each with its amount.</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="InvoiceNo">The invoice the draft became, once posted; null otherwise.</param>
[Label("en", "Invoice draft")]
[Label("et", "Arve mustand")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftView(
    [Hidden] string Id,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("draft", "en", "Draft"), Option("draft", "et", "Mustand"),
     Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"),
     Option("discarded", "en", "Discarded"), Option("discarded", "et", "Loobutud")] string Status,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer), Importance(FieldImportance.Primary)] RecordRef Customer,
    [Label("en", "Saved on"), Label("et", "Salvestatud"), Importance(FieldImportance.Primary)] DateOnly SavedOn,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly? DocumentDate,
    [Label("en", "Supply date"), Label("et", "Tarne kuupäev")] DateOnly? SupplyDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Net currency"), Label("et", "Netosumma valuuta"), Hidden] string NetCurrency,
    [Label("en", "Reference"), Label("et", "Viide")] string? Reference,
    [Label("en", "Quote"), Label("et", "Pakkumine"), Reference("sales-quote")] string? QuoteId,
    [Label("en", "Issued no."), Label("et", "Väljastatud nr")] string? IssuedNo,
    [AgentVisible("custom field values a principal of the company entered")] [Label("en", "Custom fields"), Label("et", "Lisaväljad"), Hidden] CustomValues? Custom,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<SalesInvoiceDraftLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("netCurrency"), Importance(FieldImportance.Primary)] decimal Net,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(SalesReadNames.Invoice)] RecordRef? InvoiceNo);

/// <summary>A row of <see cref="SalesReadNames.InvoiceDraftList"/>: an open draft.</summary>
/// <param name="Id">The draft id (the record id).</param>
/// <param name="CustomerId">The customer id (filter).</param>
/// <param name="CustomerName">The customer's name stored with the draft.</param>
/// <param name="SavedOn">The UTC date of the last save that changed something.</param>
/// <param name="PostingDate">The posting date the person set, or null.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="Currency">The currency of the net: the draft's, or the base currency when it has none (never empty).</param>
/// <param name="Net">The sum of the line amounts.</param>
[Label("en", "Invoice drafts")]
[Label("et", "Arvete mustandid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesInvoiceDraftListRow(
    [Hidden] string Id,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter] string CustomerId,
    [Label("en", "Customer"), Label("et", "Klient"), Searchable, Sortable] string CustomerName,
    [Label("en", "Saved on"), Label("et", "Salvestatud"), Sortable(SortOrder.Descending)] DateOnly SavedOn,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly? PostingDate,
    [Label("en", "Reference"), Label("et", "Viide"), Searchable] string? Reference,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net);
