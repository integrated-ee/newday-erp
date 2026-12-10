using NewDay.Kernel;

namespace NewDay.Modules.Payments;

/// <summary>Asks who a party is and which control account its open items post to.</summary>
/// <param name="Party">The party, e.g. <c>customer:{id}</c> or <c>vendor:{id}</c>.</param>
public sealed record PartyRequest(PartyRef Party);

/// <summary>
/// The answer for a party a module knows: its name and control account, or the typed error that keeps it
/// from being paid (e.g. a posting group without a receivables account, passed on as is).
/// </summary>
/// <param name="Name">The party's name; null with an error.</param>
/// <param name="ControlAccount">The receivables or payables account; null with an error.</param>
/// <param name="Error">Why the party cannot be used, or null.</param>
public sealed record PartyLookup(string? Name, string? ControlAccount, TypedError? Error)
{
    /// <summary>True when the party can be used.</summary>
    public bool Found => Error is null && Name is not null && ControlAccount is not null;
}

/// <summary>Asks a localization for the payment setup a company gets when its country pack is applied.</summary>
/// <param name="PackCode">The pack applied, e.g. a country code.</param>
public sealed record PaymentPackSetupRequest(string PackCode);

/// <summary>The payment setup a country pack gives a company that has none.</summary>
/// <param name="ReferenceScheme">The payment reference scheme code; null for the core's default.</param>
/// <param name="RealizedGainsAccount">The realised exchange gains account, or null.</param>
/// <param name="RealizedLossesAccount">The realised exchange losses account, or null.</param>
public sealed record PaymentSetupDefaults(string? ReferenceScheme, string? RealizedGainsAccount, string? RealizedLossesAccount);

/// <summary>The provider slots the payments module declares.</summary>
public static class PaymentSlots
{
    /// <summary>
    /// Who a party is: chained, starting from null (nobody knows the party). The payments module answers for
    /// customers and for purchasing's vendors (from the payments side). A provider returns its answer for its own party kind and
    /// passes the previous result on otherwise. Null at the end refuses the command with
    /// <see cref="PaymentErrors.PartyNotFound"/>.
    /// </summary>
    public static readonly ProviderSlot<PartyRequest, PartyLookup?> Parties =
        ProviderSlot.Chained<PartyRequest, PartyLookup?>("payments.party", _ => null);

    /// <summary>
    /// The payment setup of a country pack: chained, starting from null (no defaults). When a pack is applied
    /// to a company without a payment setup, the payments module saves these defaults with <see cref="SetPaymentSetup"/>.
    /// </summary>
    public static readonly ProviderSlot<PaymentPackSetupRequest, PaymentSetupDefaults?> PackSetup =
        ProviderSlot.Chained<PaymentPackSetupRequest, PaymentSetupDefaults?>("payments.pack-setup", _ => null);
}

/// <summary>
/// Open items for other modules: a module that posts a receivable or payable document opens its item with
/// <see cref="Open"/> from a contributor on its posting command, so the item is opened in the same transaction
/// (purchases does this for purchase invoices). Pure helpers over <see cref="IReadContext"/>.
/// </summary>
public static class OpenItems
{
    /// <summary>
    /// What a contributor returns to open an item: the <see cref="OpenItemOpened"/> event in the item's stream
    /// (and its reference in the reference index), or <see cref="PaymentErrors.OpenItemExists"/> when an item
    /// with this document number already exists in the company.
    /// </summary>
    /// <param name="item">The item.</param>
    /// <param name="reads">The read context of the posting command.</param>
    public static Contribution Open(OpenItemOpened item, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(reads);
        var company = reads.Context.Company;
        if (string.IsNullOrWhiteSpace(item.DocumentNo))
        {
            return new Contribution([], [], [new TypedError(PaymentErrors.DocumentNotFound, "An open item needs a document number.", "documentNo", "document-no-required")]);
        }

        if (Find(company, item.DocumentNo, reads) is not null)
        {
            return new Contribution([], [], [new TypedError(
                PaymentErrors.OpenItemExists,
                $"An open item numbered {item.DocumentNo} already exists; document numbers identify open items across all modules.",
                "documentNo",
                "open-item-number-unique")]);
        }

        return new Contribution([new EmittedEvent(PaymentStreams.OpenItem(company, item.DocumentNo), item)], [], []);
    }

    /// <summary>The state of an open item, or null when there is none with this number (recorded as a read).</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentNo">The document number.</param>
    /// <param name="reads">The read context.</param>
    public static OpenItemState? Find(CompanyId company, string documentNo, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return string.IsNullOrWhiteSpace(documentNo) ? null : reads.Get<OpenItemState>(PaymentStreams.OpenItem(company, documentNo));
    }

    /// <summary>The document numbers of the company's items issued with this reference (normalised first); empty when none or when it is not letters and digits.</summary>
    /// <param name="company">The company.</param>
    /// <param name="reference">The reference as quoted.</param>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyList<string> FindByReference(CompanyId company, string reference, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        var normalized = reference is null ? "" : PaymentReferences.Normalize(reference);
        return PaymentReferences.IsLettersAndDigits(normalized)
            ? reads.Get<PaymentReferenceIndex>(PaymentStreams.Reference(company, normalized))?.DocumentNos ?? []
            : [];
    }
}
