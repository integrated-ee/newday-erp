using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>Whether a vendor has a bank account change waiting, as the vendor record shows it.</summary>
public static class BankAccountChangeStatus
{
    /// <summary>Nothing is waiting.</summary>
    public const string None = "none";

    /// <summary>A change waits for a person to confirm or anyone to reject it.</summary>
    public const string Pending = "pending";
}

/// <summary>A vendor as its record shows it (<c>GET /records/vendor/{vendorId}</c>).</summary>
/// <param name="Id">The vendor id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="PostingGroup">The vendor posting group code.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="Balance">What the company owes the vendor, base currency, positive (minus the vendor's balance in the ledger; spec purchases open question 13).</param>
/// <param name="BankAccounts">The bank accounts in effect: what payments use.</param>
/// <param name="BankAccountChange"><c>pending</c> while a bank account change waits for confirmation, else <c>none</c>.</param>
/// <param name="PendingBankAccounts">The requested new list of bank accounts, or null when nothing is pending.</param>
/// <param name="VatTreatment">The VAT treatment: <c>domestic</c>, <c>eu</c> or <c>non-eu</c> (spec vat-from-item T30); null for a vendor stored before treatments existed (T35) or created by an agent until a person accepts its proposal.</param>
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
[Label("en", "Vendor")]
[Label("et", "Hankija")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorView(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood"), Importance(FieldImportance.Primary)] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber,
    [Label("en", "Address"), Label("et", "Aadress")] string? Address,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int PaymentTermsDays,
    [Label("en", "Owed"), Label("et", "Võlg"), Money, ExplainBalance(PurchaseStreams.VendorPartyKind), Importance(FieldImportance.Primary)] decimal Balance,
    [Label("en", "Bank accounts"), Label("et", "Pangakontod")] IReadOnlyList<VendorBankAccount> BankAccounts,
    [Label("en", "Bank account change"), Label("et", "Pangakonto muudatus"), Option(BankAccountChangeStatus.None, "en", "None"), Option(BankAccountChangeStatus.None, "et", "Puudub"), Option(BankAccountChangeStatus.Pending, "en", "Waiting for confirmation"), Option(BankAccountChangeStatus.Pending, "et", "Ootab kinnitamist")] string BankAccountChange,
    [Label("en", "Requested bank accounts"), Label("et", "Taotletud pangakontod")] IReadOnlyList<VendorBankAccount>? PendingBankAccounts,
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
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false);

/// <summary>One line of a posted purchase document as its record shows it.</summary>
/// <param name="LineNo">The line's position, from 1.</param>
/// <param name="Description">What was bought.</param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit, without tax, in the document's currency.</param>
/// <param name="Account">The account the line posted to.</param>
/// <param name="TaxCategory">The tax category.</param>
/// <param name="TaxRate">The tax rate in percent.</param>
/// <param name="Amount">Quantity × unit price, in the document's currency.</param>
/// <param name="TaxAmount">The tax the vendor charged on the line, in the document's currency.</param>
/// <param name="SelfAssessedTax">The tax self-assessed on a reverse-charged line, in the document's currency.</param>
[Label("en", "Line")]
[Label("et", "Rida")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseDocumentLineView(
    [Label("en", "Line"), Label("et", "Rida"), Hidden] int LineNo,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Money("currency")] decimal UnitPrice,
    [Label("en", "Account"), Label("et", "Konto")] string Account,
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string TaxCategory,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal TaxRate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal TaxAmount,
    [Label("en", "Self-assessed VAT"), Label("et", "Pöördmaksustatud käibemaks"), Money("currency")] decimal SelfAssessedTax);

/// <summary>A posted purchase invoice as its record shows it (<c>GET /records/purchase-invoice/{number}</c>).</summary>
/// <param name="Number">Our invoice number, e.g. PI-1.</param>
/// <param name="Status"><c>posted</c>, or <c>credited</c> once a credit memo credited it.</param>
/// <param name="CreditMemoNo">The credit memo that credited it, or null.</param>
/// <param name="Vendor">The vendor.</param>
/// <param name="VendorInvoiceNo">The vendor's own invoice number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The vendor's invoice date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the invoice currency.</param>
/// <param name="Lines">The lines.</param>
/// <param name="Net">The sum of the line amounts, in the invoice currency.</param>
/// <param name="Tax">The VAT the vendor charged, in the invoice currency.</param>
/// <param name="Total">What the company owes the vendor, in the invoice currency.</param>
/// <param name="TotalAccounting">The total in the base currency (the payables line).</param>
/// <param name="VendorRegistrationNumber">The vendor's registration number as the document names it (its party snapshot); null when it had none or the document was posted before snapshots (shown as "—").</param>
/// <param name="VendorVatNumber">The vendor's VAT number as the document names it; null when none or no snapshot.</param>
/// <param name="VendorAddress">The vendor's address as the document names it; null when none or no snapshot.</param>
/// <param name="VendorVersion">The vendor record's version the snapshot was taken from; null when no snapshot.</param>
/// <param name="VendorPostalCode">The vendor's postal code as the document names it (its party snapshot); null when none or no snapshot (spec slice-4/parties decision 6).</param>
/// <param name="VendorCity">The vendor's city as the document names it; null when none or no snapshot.</param>
/// <param name="VendorCountryCode">The vendor's country as the document names it; null when none or no snapshot.</param>
/// <param name="DueDateRule">The provider of <c>finance.due-date</c> that gave the due date, the posted event's <c>dueDateRule</c> (docs/specs/reservation-due-date-numbering-rules.md, #626); null for the built-in rule and when the due date was given. The web shows it as a marker under the due date.</param>
[Label("en", "Purchase invoice")]
[Label("et", "Ostuarve")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseInvoiceView(
    [Label("en", "Number"), Label("et", "Number")] string Number,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("credited", "en", "Credited"), Option("credited", "et", "Krediteeritud")] string Status,
    [Label("en", "Credit memo"), Label("et", "Kreeditarve")] string? CreditMemoNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor), Importance(FieldImportance.Primary)] RecordRef Vendor,
    [Label("en", "Vendor invoice no."), Label("et", "Hankija arve nr"), Importance(FieldImportance.Primary)] string VendorInvoiceNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Importance(FieldImportance.Primary)] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg"), Importance(FieldImportance.Primary)] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Exchange rate"), Label("et", "Valuutakurss"), Scale(10)] decimal ExchangeRate,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseDocumentLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas"), Money] decimal TotalAccounting,
    [Label("en", "Vendor registration number"), Label("et", "Hankija registrikood")] string? VendorRegistrationNumber = null,
    [Label("en", "Vendor VAT number"), Label("et", "Hankija KMKR number")] string? VendorVatNumber = null,
    [Label("en", "Vendor address"), Label("et", "Hankija aadress")] string? VendorAddress = null,
    [Label("en", "Vendor record version"), Label("et", "Hankija kirje versioon")] long? VendorVersion = null,
    [Label("en", "Vendor postal code"), Label("et", "Hankija postiindeks")] string? VendorPostalCode = null,
    [Label("en", "Vendor city"), Label("et", "Hankija linn")] string? VendorCity = null,
    [Label("en", "Vendor country"), Label("et", "Hankija riik")] string? VendorCountryCode = null,
    [Label("en", "Due date rule"), Label("et", "Maksetähtaja reegel"), Hidden] string? DueDateRule = null);

/// <summary>A posted purchase credit memo as its record shows it (<c>GET /records/purchase-credit-memo/{number}</c>).</summary>
/// <param name="Number">Our credit memo number, e.g. PC-1.</param>
/// <param name="Invoice">The invoice it credits; null on a standalone credit memo (its invoice is not in New Day, docs/specs/standalone-credit-memos.md SCM14).</param>
/// <param name="Vendor">The vendor.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number, or null.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DocumentDate">The credit memo date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Lines">The lines (the invoice's).</param>
/// <param name="Net">The sum of the line amounts.</param>
/// <param name="Tax">The VAT credited.</param>
/// <param name="Total">The total credited, in the currency.</param>
/// <param name="TotalAccounting">The total in the base currency.</param>
/// <param name="VendorRegistrationNumber">The vendor's registration number as the document names it (its party snapshot); null when it had none or the document was posted before snapshots (shown as "—").</param>
/// <param name="VendorVatNumber">The vendor's VAT number as the document names it; null when none or no snapshot.</param>
/// <param name="VendorAddress">The vendor's address as the document names it; null when none or no snapshot.</param>
/// <param name="VendorVersion">The vendor record's version the snapshot was taken from; null when no snapshot.</param>
/// <param name="VendorPostalCode">The vendor's postal code as the document names it (its party snapshot); null when none or no snapshot (spec slice-4/parties decision 6).</param>
/// <param name="VendorCity">The vendor's city as the document names it; null when none or no snapshot.</param>
/// <param name="VendorCountryCode">The vendor's country as the document names it; null when none or no snapshot.</param>
/// <param name="OriginalInvoiceNo">A standalone credit memo's original invoice number, as text; null otherwise.</param>
/// <param name="OriginalInvoiceDate">A standalone credit memo's original invoice date; null when not given.</param>
/// <param name="ReversedOn">The date a standalone credit memo was reversed; null while it holds.</param>
/// <param name="Status"><c>posted</c>, or <c>reversed</c> once a standalone credit memo is reversed.</param>
[Label("en", "Purchase credit memo")]
[Label("et", "Ostu kreeditarve")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseCreditMemoView(
    [Label("en", "Number"), Label("et", "Number")] string Number,
    [Label("en", "Invoice"), Label("et", "Arve"), Reference(PurchaseReadNames.Invoice), Importance(FieldImportance.Primary)] RecordRef? Invoice,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor), Importance(FieldImportance.Primary)] RecordRef Vendor,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr")] string? VendorCreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Importance(FieldImportance.Primary)] DateOnly PostingDate,
    [Label("en", "Document date"), Label("et", "Dokumendi kuupäev")] DateOnly DocumentDate,
    [Label("en", "VAT date"), Label("et", "Käibemaksu kuupäev")] DateOnly VatDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<PurchaseDocumentLineView> Lines,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number"), Importance(FieldImportance.Primary)] decimal Total,
    [Label("en", "Total in base currency"), Label("et", "Kokku põhivaluutas"), Money] decimal TotalAccounting,
    [Label("en", "Vendor registration number"), Label("et", "Hankija registrikood")] string? VendorRegistrationNumber = null,
    [Label("en", "Vendor VAT number"), Label("et", "Hankija KMKR number")] string? VendorVatNumber = null,
    [Label("en", "Vendor address"), Label("et", "Hankija aadress")] string? VendorAddress = null,
    [Label("en", "Vendor record version"), Label("et", "Hankija kirje versioon")] long? VendorVersion = null,
    [Label("en", "Vendor postal code"), Label("et", "Hankija postiindeks")] string? VendorPostalCode = null,
    [Label("en", "Vendor city"), Label("et", "Hankija linn")] string? VendorCity = null,
    [Label("en", "Vendor country"), Label("et", "Hankija riik")] string? VendorCountryCode = null,
    [Label("en", "Original invoice no."), Label("et", "Algse arve nr")] string? OriginalInvoiceNo = null,
    [Label("en", "Original invoice date"), Label("et", "Algse arve kuupäev")] DateOnly? OriginalInvoiceDate = null,
    [Label("en", "Reversed on"), Label("et", "Tühistatud")] DateOnly? ReversedOn = null,
    [Label("en", "Status"), Label("et", "Olek"), Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("reversed", "en", "Reversed"), Option("reversed", "et", "Tühistatud")] string Status = "posted");

/// <summary>A row of <see cref="PurchaseReadNames.VendorList"/>.</summary>
/// <param name="Id">The vendor id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="PostingGroup">The posting group.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="Balance">What the company owes the vendor, base currency, positive.</param>
/// <param name="Number">The party's number, or null for one stored before numbers existed (spec slice-4/parties decision 8).</param>
/// <param name="Blocked">True when no new invoices are accepted.</param>
/// <param name="CountryCode">The country, or null.</param>
/// <param name="UnknownCountry">True when the country stored is not a known code (<see cref="CountryCodes"/>): stored before the check, or restored (#903).</param>
[Label("en", "Vendors")]
[Label("et", "Hankijad")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorListRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable(SortOrder.Ascending)] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood"), Searchable] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number"), Searchable] string? VatNumber,
    [Label("en", "Posting group"), Label("et", "Konteerimisgrupp")] string PostingGroup,
    [Label("en", "Payment terms (days)"), Label("et", "Maksetähtaeg (päeva)")] int PaymentTermsDays,
    [Label("en", "Owed"), Label("et", "Võlg"), Money, ExplainBalance(PurchaseStreams.VendorPartyKind)] decimal Balance,
    [Label("en", "Number"), Label("et", "Number")] string? Number = null,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked = false,
    [Label("en", "Country"), Label("et", "Riik")] string? CountryCode = null,
    [Label("en", "Unknown country code"), Label("et", "Tundmatu riigikood"), Filter] bool UnknownCountry = false);

/// <summary>A row of <see cref="PurchaseReadNames.InvoiceList"/>.</summary>
/// <param name="Id">The invoice number (the record id).</param>
/// <param name="Number">Our invoice number.</param>
/// <param name="VendorId">The vendor id (filter).</param>
/// <param name="VendorName">The vendor's name on the invoice.</param>
/// <param name="VendorInvoiceNo">The vendor's own invoice number.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="Total">The total, in the invoice currency.</param>
/// <param name="Status"><c>posted</c> or <c>credited</c>.</param>
[Label("en", "Purchase invoices")]
[Label("et", "Ostuarved")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseInvoiceListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Vendor"), Label("et", "Hankija"), Hidden, Filter(Lookup = PurchaseReadNames.Vendor)] string VendorId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Searchable, Sortable] string VendorName,
    [Label("en", "Vendor invoice no."), Label("et", "Hankija arve nr"), Searchable] string VendorInvoiceNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg"), Sortable] DateOnly DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number")] decimal Total,
    [Label("en", "Status"), Label("et", "Olek"), Filter, Option("posted", "en", "Posted"), Option("posted", "et", "Kinnitatud"), Option("credited", "en", "Credited"), Option("credited", "et", "Krediteeritud")] string Status);

/// <summary>A row of <see cref="PurchaseReadNames.CreditMemoList"/>.</summary>
/// <param name="Id">The credit memo number (the record id).</param>
/// <param name="Number">Our credit memo number.</param>
/// <param name="InvoiceNo">The invoice it credits (filter); null on a standalone credit memo.</param>
/// <param name="VendorId">The vendor id (filter).</param>
/// <param name="VendorName">The vendor's name.</param>
/// <param name="VendorCreditMemoNo">The vendor's own credit memo number, or null.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Total">The total credited, in the currency.</param>
[Label("en", "Purchase credit memos")]
[Label("et", "Ostu kreeditarved")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PurchaseCreditMemoListRow(
    [Hidden] string Id,
    [Label("en", "Number"), Label("et", "Number"), Searchable, Sortable] string Number,
    [Label("en", "Invoice"), Label("et", "Arve"), Filter, Searchable] string? InvoiceNo,
    [Label("en", "Vendor"), Label("et", "Hankija"), Hidden, Filter(Lookup = PurchaseReadNames.Vendor)] string VendorId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Searchable, Sortable] string VendorName,
    [Label("en", "Vendor credit memo no."), Label("et", "Hankija kreeditarve nr"), Searchable] string? VendorCreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly PostingDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), ExplainDocument("number")] decimal Total);
