using NewDay.Kernel;

namespace NewDay.Modules.Payments;

/// <summary>
/// The records and streams of the payments module. Every key starts with the company id; document numbers
/// are escaped as URI data strings, so a number with '/' (e.g. prefix <c>2026/</c>) is a valid key.
/// </summary>
public static class PaymentStreams
{
    /// <summary>Category of open item streams.</summary>
    public const string OpenItemCategory = "payments.open-item";

    /// <summary>Category of settlement streams.</summary>
    public const string SettlementCategory = "payments.settlement";

    /// <summary>Category of payment streams.</summary>
    public const string PaymentCategory = "payments.payment";

    /// <summary>Synchronous projection of open items by payment reference.</summary>
    public const string ReferenceCategory = "payments.reference";

    /// <summary>Record category of the company's payment setup.</summary>
    public const string SetupCategory = "payments.setup";

    /// <summary>The party kind of a vendor on journal lines and open items.</summary>
    public const string VendorPartyKind = "vendor";

    /// <summary>An open item's stream, keyed by its document number.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentNo">The document number, e.g. <c>SI-1</c>.</param>
    public static StreamId OpenItem(CompanyId company, string documentNo) => StreamId.For(OpenItemCategory, Key(company, Uri.EscapeDataString(documentNo)));

    /// <summary>A settlement's stream, keyed by its id.</summary>
    /// <param name="company">The company.</param>
    /// <param name="settlementId">The settlement: the id of the command that applied it.</param>
    public static StreamId Settlement(CompanyId company, Guid settlementId) => StreamId.For(SettlementCategory, Key(company, settlementId.ToString("D")));

    /// <summary>A payment's stream, keyed by its number.</summary>
    /// <param name="company">The company.</param>
    /// <param name="paymentNo">The payment number, e.g. <c>PR-1</c>.</param>
    public static StreamId Payment(CompanyId company, string paymentNo) => StreamId.For(PaymentCategory, Key(company, Uri.EscapeDataString(paymentNo)));

    /// <summary>The index row of one payment reference, keyed by the reference as issued.</summary>
    /// <param name="company">The company.</param>
    /// <param name="reference">The reference, normalised (<see cref="PaymentReferences.Normalize"/>); letters and digits only.</param>
    public static StreamId Reference(CompanyId company, string reference) => StreamId.For(ReferenceCategory, Key(company, reference));

    /// <summary>The company's payment setup record.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Setup(CompanyId company) => StreamId.For(SetupCategory, company.Value);

    /// <summary>The party a vendor's lines and items name: kind <c>vendor</c>, the id in "D" format.</summary>
    /// <param name="vendorId">The vendor.</param>
    public static PartyRef Vendor(Guid vendorId) => new(VendorPartyKind, vendorId.ToString("D"));

    private static string Key(CompanyId company, string part) => company.Value.ToString("D") + ":" + part;
}
