using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Sales;

/// <summary>
/// The records and event streams of the sales module. Every key starts with the company id, because the kernel's
/// streams are per tenant and customers and documents are per company.
/// </summary>
public static class SalesStreams
{
    /// <summary>Record category of customers (versioned master data).</summary>
    public const string CustomerCategory = "sales.customer";

    /// <summary>
    /// Category of the rows that list the customers per registration or VAT number key (a record projection of
    /// <see cref="CustomerCategory"/>, ADR 0023): what the duplicate warning of spec slice-4/parties decision 4 reads.
    /// </summary>
    public const string CustomerNumberIndexCategory = "sales.customer-number-index";

    /// <summary>Category of posted sales invoice streams.</summary>
    public const string InvoiceCategory = "sales.invoice";

    /// <summary>Category of posted sales credit memo streams.</summary>
    public const string CreditMemoCategory = "sales.credit-memo";

    /// <summary>
    /// Category of the rows that list the documents per company and issued number (a synchronous projection of
    /// <see cref="SalesInvoicePosted"/> and <see cref="SalesCreditMemoPosted"/>, spec issued-numbers-and-annex-warnings
    /// decision 3): what makes an issued number unique among the company's invoices that are not credited and its credit
    /// memos, also under concurrency, since two postings of one issued number change the same row.
    /// </summary>
    public const string IssuedNoCategory = "sales.issued-no";

    /// <summary>Category of sales invoice draft streams (docs/specs/sales-invoice-drafts.md).</summary>
    public const string InvoiceDraftCategory = "sales.invoice-draft";

    /// <summary>The party kind of a customer on journal lines.</summary>
    public const string CustomerPartyKind = "customer";

    /// <summary>A customer's record; its change log is the customer's version history.</summary>
    /// <param name="company">The company.</param>
    /// <param name="customerId">The customer.</param>
    public static StreamId Customer(CompanyId company, Guid customerId) =>
        StreamId.For(CustomerCategory, Key(company, customerId.ToString("D")));

    /// <summary>A posted invoice's stream, keyed by its number (escaped as a URI data string, so <c>SI-1</c> stays <c>SI-1</c>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="invoiceNo">The invoice number, e.g. <c>SI-1</c>.</param>
    public static StreamId Invoice(CompanyId company, string invoiceNo) => StreamId.For(InvoiceCategory, Key(company, DocumentKey(invoiceNo)));

    /// <summary>A posted credit memo's stream, keyed by its number (escaped like an invoice's).</summary>
    /// <param name="company">The company.</param>
    /// <param name="creditMemoNo">The credit memo number, e.g. <c>SC-1</c>.</param>
    public static StreamId CreditMemo(CompanyId company, string creditMemoNo) => StreamId.For(CreditMemoCategory, Key(company, DocumentKey(creditMemoNo)));

    /// <summary>A sales invoice draft's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="draftId">The draft.</param>
    public static StreamId InvoiceDraft(CompanyId company, Guid draftId) => StreamId.For(InvoiceDraftCategory, Key(company, draftId.ToString("D")));

    /// <summary>The party a customer's journal lines name, e.g. on the receivables line: kind <c>customer</c>, the id in "D" format.</summary>
    /// <param name="customerId">The customer.</param>
    public static PartyRef Party(Guid customerId) => new(CustomerPartyKind, customerId.ToString("D"));

    /// <summary>The row of an issued number of a company (<see cref="IssuedNoCategory"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="issuedNo">The issued number as entered.</param>
    public static StreamId IssuedNo(CompanyId company, string issuedNo) => StreamId.For(IssuedNoCategory, IssuedNoKey(company.Value.ToString("D"), issuedNo));

    /// <summary>
    /// The row key of an issued number: the company and the SHA-256 (lowercase hex) of the number trimmed and in upper
    /// case (<see cref="IssuedNumbers.Key"/>), so the key's length never depends on the text.
    /// </summary>
    /// <param name="company">The company id in "D" format.</param>
    /// <param name="issuedNo">The issued number as entered.</param>
    internal static string IssuedNoKey(string company, string issuedNo) =>
        company + ":" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(IssuedNumbers.Key(issuedNo))));

    /// <summary>The company part ("D" format) of a document stream's key (<c>{company}:{number}</c>).</summary>
    internal static string CompanyOf(StreamId stream) => stream.Key![..stream.Key!.IndexOf(':', StringComparison.Ordinal)];

    /// <summary>A document number as a stream key: escaped, because numbers may contain '/' (e.g. prefix <c>2026/</c>), which a key may not.</summary>
    private static string DocumentKey(string no) => Uri.EscapeDataString(no);

    private static string Key(CompanyId company, params string[] parts) => company.Value.ToString("D") + ":" + string.Join(':', parts);
}
