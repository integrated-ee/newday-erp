using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// THE ONE SEAM TO PURCHASES (#66). Every payments test that needs a vendor or a posted purchase invoice gets it
/// here, and nowhere else (spec "Model", open question 1).
/// <para>
/// Vendors and purchase invoices come from the purchasing module (#66, on main): <c>vendor.create</c> (posting
/// group DOMESTIC from the Estonian pack, payables 2100, 14 days) and <c>purchase.post-invoice</c> with one line whose
/// total on 2100 is <c>total</c> (to 4000 at the exempt tax category, so no VAT). Payments wires purchasing from its
/// own side (<see cref="PurchasePaymentsModule"/>): it contributes the item to <c>purchase.post-invoice</c> and answers
/// <c>payments.party</c> for vendors.
/// #66's purchase invoice has no payment reference, so the item has none (spec open question 17).
/// </para>
/// <para>
/// The numbers stay: tests post purchase invoices in order PI-1, PI-2, …, which is what series PI gives, and pass
/// that number as <c>no</c> (the real command ignores it; it is only the vendor's invoice number here).
/// <see cref="TestPayablesModule"/> itself stays: Y4 and the <see cref="OpenItems.Open"/> API test use it as "some
/// other module that opens items".
/// </para>
/// </summary>
public static class PurchasesGiven
{
    /// <summary>The payables account of every vendor in these tests (the Estonian pack's 2100).</summary>
    public const string PayablesAccount = EstonianAccounts.Payables;

    /// <summary>The open item kind of a purchase invoice.</summary>
    public const string InvoiceKind = OpenItemKinds.PurchaseInvoice;

    /// <summary>The purchases-side modules: purchasing and payments' wiring to it (<see cref="PurchasePaymentsModule"/>).</summary>
    public static IModule[] Modules() => [new PurchasingModule(), new PurchasePaymentsModule()];

    /// <summary>The party of a vendor on journal lines and open items.</summary>
    /// <param name="vendorId">The vendor.</param>
    public static PartyRef Party(Guid vendorId) => PurchaseStreams.Party(vendorId);

    /// <summary>Creates vendor <paramref name="vendorId"/> named <paramref name="name"/>, paid through 2100.</summary>
    /// <param name="vendorId">The vendor's id.</param>
    /// <param name="name">The vendor's name.</param>
    /// <param name="commandId">The command id; new when null.</param>
    public static Command Vendor(Guid vendorId, string name, Guid? commandId = null) =>
        new CreateVendor(commandId ?? Guid.NewGuid(), vendorId, name, EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>
    /// Posts a purchase invoice of <paramref name="vendorId"/> whose total, credited to 2100, is
    /// <paramref name="total"/> (in <paramref name="currency"/> at the rate of <paramref name="postingDate"/>).
    /// </summary>
    /// <param name="no">The number series PI gives it (PI-1 for the first, PI-2 for the second, …); used as the vendor's invoice number.</param>
    /// <param name="vendorId">The vendor.</param>
    /// <param name="total">The invoice total, positive.</param>
    /// <param name="postingDate">The posting date (also the document date).</param>
    /// <param name="currency">The currency; null for the base currency.</param>
    /// <param name="commandId">The command id; new when null.</param>
    public static Command Invoice(string no, Guid vendorId, decimal total, DateOnly postingDate, string? currency = null, Guid? commandId = null) =>
        new PostPurchaseInvoice(
            commandId ?? Guid.NewGuid(),
            vendorId,
            "V-" + no,
            postingDate,
            postingDate,
            [new PurchaseLine("Goods", 1m, total, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)],
            Currency: currency);
}
