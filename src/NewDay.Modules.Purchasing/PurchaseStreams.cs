using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// The records and event streams of the purchasing module. Every key starts with the company id, because the
/// kernel's streams are per tenant and vendors and documents are per company.
/// </summary>
public static class PurchaseStreams
{
    /// <summary>Record category of vendors (versioned master data).</summary>
    public const string VendorCategory = "purchasing.vendor";

    /// <summary>
    /// Category of the rows that list the vendors per registration or VAT number key (a record projection of
    /// <see cref="VendorCategory"/>, ADR 0023): what the duplicate warning of spec slice-4/parties decision 4 reads.
    /// </summary>
    public const string VendorNumberIndexCategory = "purchasing.vendor-number-index";

    /// <summary>Record category of a vendor's bank control record: callback phone and four-eyes data (spec docs/specs/slice-3/bank.md §6).</summary>
    public const string VendorBankAccountControlCategory = "purchasing.vendor-bank-control";

    /// <summary>
    /// Record category of the index of vendor bank accounts in effect by IBAN (<see cref="VendorIbanIndexState"/>): which
    /// vendors have an IBAN in effect, saved by <c>vendor.confirm-bank-account-change</c> beside the vendor so the bank
    /// module can find the vendor of a statement line (spec docs/specs/slice-3/bank.md B28). Pending accounts are never in it.
    /// </summary>
    public const string VendorIbanCategory = "purchasing.vendor-iban";

    /// <summary>Record category of who last set a vendor's callback phone (<see cref="VendorCallbackPhoneSetterState"/>).</summary>
    public const string VendorCallbackPhoneSetterCategory = "purchasing.vendor-callback-phone-setter";

    /// <summary>Category of posted purchase invoice streams.</summary>
    public const string InvoiceCategory = "purchasing.invoice";

    /// <summary>Category of posted purchase credit memo streams.</summary>
    public const string CreditMemoCategory = "purchasing.credit-memo";

    /// <summary>
    /// Category of the rows that list our invoices per vendor and vendor invoice number (a synchronous projection of
    /// <see cref="PurchaseInvoicePosted"/>): what makes a vendor's invoice number unique among its uncredited
    /// invoices, also under concurrency, since two postings of one number change the same row.
    /// </summary>
    public const string VendorInvoiceNoCategory = "purchasing.vendor-invoice-no";

    /// <summary>Category of the rows that list our credit memos per vendor and vendor credit memo number (a synchronous projection of <see cref="PurchaseCreditMemoPosted"/>).</summary>
    public const string VendorCreditMemoNoCategory = "purchasing.vendor-credit-memo-no";

    /// <summary>The party kind of a vendor on journal lines.</summary>
    public const string VendorPartyKind = "vendor";

    /// <summary>A vendor's record; its change log is the vendor's version history.</summary>
    /// <param name="company">The company.</param>
    /// <param name="vendorId">The vendor.</param>
    public static StreamId Vendor(CompanyId company, Guid vendorId) =>
        StreamId.For(VendorCategory, Key(company, vendorId.ToString("D")));

    /// <summary>A vendor's bank control record (<see cref="VendorBankAccountControlState"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="vendorId">The vendor.</param>
    public static StreamId VendorBankAccountControl(CompanyId company, Guid vendorId) =>
        StreamId.For(VendorBankAccountControlCategory, Key(company, vendorId.ToString("D")));

    /// <summary>Who last set a vendor's callback phone (<see cref="VendorCallbackPhoneSetterState"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="vendorId">The vendor.</param>
    public static StreamId VendorCallbackPhoneSetter(CompanyId company, Guid vendorId) =>
        StreamId.For(VendorCallbackPhoneSetterCategory, Key(company, vendorId.ToString("D")));

    /// <summary>The index row of one IBAN (<see cref="VendorIbanIndexState"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="iban">The IBAN, without spaces, upper case.</param>
    public static StreamId VendorIban(CompanyId company, string iban) =>
        StreamId.For(VendorIbanCategory, Key(company, Uri.EscapeDataString(iban)));

    /// <summary>A posted purchase invoice's stream, keyed by our number (escaped as a URI data string, so <c>PI-1</c> stays <c>PI-1</c>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="invoiceNo">The invoice number, e.g. <c>PI-1</c>.</param>
    public static StreamId Invoice(CompanyId company, string invoiceNo) => StreamId.For(InvoiceCategory, Key(company, Uri.EscapeDataString(invoiceNo)));

    /// <summary>A posted purchase credit memo's stream, keyed by our number (escaped like an invoice's).</summary>
    /// <param name="company">The company.</param>
    /// <param name="creditMemoNo">The credit memo number, e.g. <c>PC-1</c>.</param>
    public static StreamId CreditMemo(CompanyId company, string creditMemoNo) => StreamId.For(CreditMemoCategory, Key(company, Uri.EscapeDataString(creditMemoNo)));

    /// <summary>The party a vendor's journal lines name, e.g. on the payables line: kind <c>vendor</c>, the id in "D" format.</summary>
    /// <param name="vendorId">The vendor.</param>
    public static PartyRef Party(Guid vendorId) => new(VendorPartyKind, vendorId.ToString("D"));

    /// <summary>
    /// The row key of a vendor's own document number: the vendor and the SHA-256 (lowercase hex) of the number trimmed
    /// and in upper case, so the key's length never depends on the text. Events carry no company, so the key has none;
    /// a row may list documents of several companies, and readers check each document in their own company.
    /// </summary>
    /// <param name="vendorId">The vendor.</param>
    /// <param name="vendorDocumentNo">The vendor's invoice or credit memo number as entered.</param>
    public static string VendorNumberKey(Guid vendorId, string vendorDocumentNo) =>
        vendorId.ToString("D") + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(PurchaseRules.VendorNumberKey(vendorDocumentNo))));

    private static string Key(CompanyId company, params string[] parts) => company.Value.ToString("D") + ":" + string.Join(':', parts);
}
