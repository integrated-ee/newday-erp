using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>What an open item is, for the commands that apply items.</summary>
public enum OpenItemRole
{
    /// <summary>An invoice (sales or purchase) or another document that is paid.</summary>
    Invoice,

    /// <summary>A credit memo: applied to invoices with <see cref="ApplyCreditMemo"/>.</summary>
    CreditMemo,

    /// <summary>A payment: applied to invoices with <see cref="ApplyPayment"/>.</summary>
    Payment,
}

/// <summary>Whether money came in or went out.</summary>
public enum PaymentDirection
{
    /// <summary>Money in: received from a customer, or a refund from a vendor (spec docs/specs/refunds.md).</summary>
    Received,

    /// <summary>Money out: paid to a vendor, or a refund to a customer (spec docs/specs/refunds.md).</summary>
    Made,
}

/// <summary>The kinds of open item the payments module opens itself; other modules opening items through <see cref="OpenItems.Open"/> name their own.</summary>
public static class OpenItemKinds
{
    /// <summary>A posted sales invoice.</summary>
    public const string SalesInvoice = "sales-invoice";

    /// <summary>A posted sales credit memo.</summary>
    public const string SalesCreditMemo = "sales-credit-memo";

    /// <summary>A recorded payment, received or made.</summary>
    public const string Payment = "payment";

    /// <summary>A posted purchase invoice (wired from the payments side).</summary>
    public const string PurchaseInvoice = "purchase-invoice";

    /// <summary>A posted purchase credit memo (wired from the payments side).</summary>
    public const string PurchaseCreditMemo = "purchase-credit-memo";

    /// <summary>Money a vendor paid back (<see cref="RecordVendorRefund"/>, spec docs/specs/refunds.md): a credit on the vendor, role payment.</summary>
    public const string VendorRefund = "vendor-refund";

    /// <summary>Money paid back to a customer (<see cref="RecordCustomerRefund"/>, spec docs/specs/refunds.md): a debit on the customer, role payment.</summary>
    public const string CustomerRefund = "customer-refund";
}

/// <summary>
/// An open item was opened (stream <see cref="PaymentStreams.OpenItem"/>), in the transaction that posted its
/// document. Amounts are signed as on the control account: a receivable or a payment made is positive, a
/// payable, a sales credit memo or a payment received negative.
/// </summary>
/// <param name="DocumentNo">The document number; unique per company across all item sources.</param>
/// <param name="Kind">What the document is, e.g. <c>sales-invoice</c>.</param>
/// <param name="Role">How settlement commands treat it.</param>
/// <param name="Party">The customer or vendor.</param>
/// <param name="PartyName">The party's name when the document was posted.</param>
/// <param name="Account">The control account (receivables or payables) the document posted to.</param>
/// <param name="PostingDate">The document's posting date.</param>
/// <param name="DocumentDate">The document date.</param>
/// <param name="DueDate">The due date (the document date for credit memos and payments).</param>
/// <param name="Currency">The item currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the item currency; 1 in the base currency.</param>
/// <param name="Amount">The original amount in the item currency, signed.</param>
/// <param name="AmountAccounting">The original amount in the base currency, signed: the control account line.</param>
/// <param name="PaymentReference">The payment reference the company issued for the document (sales invoices), or null.</param>
[ContractName("payments.item-opened")]
[Label("et", "Avatud kanne loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record OpenItemOpened(
    string DocumentNo,
    string Kind,
    OpenItemRole Role,
    PartyRef Party,
    [PersonalData(PartySubjects.DefaultKind, nameof(OpenItemOpened.PartySubjectId), KindMember = nameof(OpenItemOpened.PartySubjectKind), Document = true)] string PartyName,
    string Account,
    DateOnly PostingDate,
    DateOnly DocumentDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly DueDate,
    string Currency,
    decimal ExchangeRate,
    decimal Amount,
    decimal AmountAccounting,
    string? PaymentReference) : Event
{
    /// <summary>The kind of the personal-data subject <see cref="PartyName"/> belongs to: the party's kind (spec personal-data PD52).</summary>
    [Label("en", "Party subject kind"), Label("et", "Osapoole andmesubjekti liik")]
    public string PartySubjectKind => Party.Kind;

    /// <summary>The id of the personal-data subject <see cref="PartyName"/> belongs to: the party's id; null when it is not one.</summary>
    [Label("en", "Party subject"), Label("et", "Osapoole andmesubjekt")]
    public Guid? PartySubjectId => PartySubjects.Id(Party);
}

/// <summary>
/// A settlement took part of an open item (stream <see cref="PaymentStreams.OpenItem"/>): the remaining amounts
/// become remaining − <paramref name="Amount"/> and remaining accounting − <paramref name="AmountAccounting"/>.
/// The amounts carry the item's sign.
/// </summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="SettlementId">The settlement.</param>
/// <param name="PostingDate">The settlement date.</param>
/// <param name="Amount">The part settled, in the item currency, signed like the item.</param>
/// <param name="AmountAccounting">The part settled, in the base currency, signed like the item.</param>
/// <param name="CounterDocuments">The other items of the settlement this item was applied with, in settlement order.</param>
[ContractName("payments.item-settled")]
[Label("et", "Avatud kanne tasutud")]
public sealed record OpenItemSettled(
    string DocumentNo,
    Guid SettlementId,
    DateOnly PostingDate,
    decimal Amount,
    decimal AmountAccounting,
    IReadOnlyList<string> CounterDocuments) : Event;

/// <summary>A settlement was unapplied: the item gets back exactly what <see cref="OpenItemSettled"/> took.</summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="SettlementId">The settlement.</param>
/// <param name="PostingDate">The date of the unapplication.</param>
/// <param name="Amount">The amount given back, in the item currency, signed like the item.</param>
/// <param name="AmountAccounting">The amount given back, in the base currency, signed like the item.</param>
[ContractName("payments.item-unsettled")]
[Label("et", "Avatud kande tasumine tühistatud")]
public sealed record OpenItemUnsettled(
    string DocumentNo,
    Guid SettlementId,
    DateOnly PostingDate,
    decimal Amount,
    decimal AmountAccounting) : Event;

/// <summary>The document behind an open item was reversed (a payment): nothing is open any more.</summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="PostingDate">The reversal's posting date.</param>
[ContractName("payments.item-reversed")]
[Label("et", "Avatud kanne storneeritud")]
public sealed record OpenItemReversed(string DocumentNo, DateOnly PostingDate) : Event;

/// <summary>One item's part in a settlement, signed like the item.</summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="Amount">The part in the item currency.</param>
/// <param name="AmountAccounting">The part in the base currency.</param>
public sealed record SettlementLine(string DocumentNo, decimal Amount, decimal AmountAccounting);

/// <summary>
/// A settlement was applied (stream <see cref="PaymentStreams.Settlement"/>). The lines' <c>Amount</c>s sum to
/// zero; their <c>AmountAccounting</c>s sum to D, and the realised exchange difference is −D (a gain when positive).
/// </summary>
/// <param name="SettlementId">The settlement's id: the id of the command that applied it.</param>
/// <param name="DocumentNo">The payment or credit memo applied (the first line's item).</param>
/// <param name="Party">The party of every item.</param>
/// <param name="Account">The control account of every item.</param>
/// <param name="Currency">The currency of every item.</param>
/// <param name="PostingDate">The settlement date.</param>
/// <param name="Lines">The applied item first, then the items it was applied to, in the order given.</param>
/// <param name="RealizedGainLoss">The realised exchange difference in the base currency: positive a gain, negative a loss, 0 when none.</param>
/// <param name="GainLossAccount">The account the difference posted to; null when it is 0.</param>
/// <param name="WriteOffs">
/// The parts of the lines that were written off rather than paid (spec docs/specs/fx-payments-write-off.md), or null when
/// none. With write-offs the lines' <c>Amount</c>s sum to the write-offs' <c>Amount</c>s, and D is the lines'
/// <c>AmountAccounting</c>s minus the write-offs' <c>AmountAccounting</c>s.
/// </param>
/// <param name="Reason">The reason given to <see cref="WriteOffOpenItem"/>; null for every other settlement.</param>
/// <param name="OnPosting">
/// True when posting a credit memo applied it to the invoice it credits, in the same commit; false for every settlement
/// a command applies on its own (and for every event written before the flag existed). Reversing such a credit memo
/// undoes only this settlement (orders review B2 on PR #464).
/// </param>
[ContractName("payments.settlement-applied")]
[Label("et", "Sidumine tehtud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SettlementApplied(
    Guid SettlementId,
    string DocumentNo,
    PartyRef Party,
    string Account,
    string Currency,
    DateOnly PostingDate,
    IReadOnlyList<SettlementLine> Lines,
    decimal RealizedGainLoss,
    string? GainLossAccount,
    IReadOnlyList<SettlementWriteOff>? WriteOffs = null,
    [AgentVisible("a reason a principal of the company typed")] [UnattributedPersonalData("a write-off reason is free text a person or agent types; it may name someone but belongs to no one subject (spec personal-data open question 6)")] string? Reason = null,
    bool OnPosting = false) : Event;

/// <summary>
/// The part of one settlement line that was written off (spec docs/specs/fx-payments-write-off.md), signed like the item:
/// the control account line for it is minus <paramref name="AmountAccounting"/> (naming the party) and
/// <paramref name="Account"/> gets <paramref name="AmountAccounting"/>.
/// </summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="Amount">The part written off, in the item currency, signed like the item.</param>
/// <param name="AmountAccounting">The part written off, in the base currency, signed like the item.</param>
/// <param name="Account">The write-off account it posted to: the losses account for a debit, the gains account for a credit.</param>
public sealed record SettlementWriteOff(string DocumentNo, decimal Amount, decimal AmountAccounting, string Account);

/// <summary>A settlement was unapplied (stream <see cref="PaymentStreams.Settlement"/>).</summary>
/// <param name="SettlementId">The settlement.</param>
/// <param name="PostingDate">The date of the unapplication.</param>
[ContractName("payments.settlement-unapplied")]
[Label("et", "Sidumine tühistatud")]
public sealed record SettlementUnapplied(Guid SettlementId, DateOnly PostingDate) : Event;

/// <summary>An open item of the payment's party that carries the payment's reference.</summary>
/// <param name="DocumentNo">The item.</param>
/// <param name="OpenAmount">What is open of it, in its currency, as a positive amount.</param>
public sealed record PaymentSuggestion(string DocumentNo, decimal OpenAmount);

/// <summary>A payment was recorded (stream <see cref="PaymentStreams.Payment"/>). Amounts are positive.</summary>
/// <param name="No">The payment number, e.g. <c>PR-1</c>.</param>
/// <param name="Direction">
/// Money in (<see cref="PaymentDirection.Received"/>: a payment from a customer or a refund from a vendor) or money out
/// (<see cref="PaymentDirection.Made"/>: a payment to a vendor or a refund to a customer); <paramref name="Party"/> says whose
/// money it is (spec docs/specs/refunds.md, open question 3).
/// </param>
/// <param name="Party">The customer or vendor.</param>
/// <param name="PartyName">The party's name at recording.</param>
/// <param name="BankAccount">The bank or cash account.</param>
/// <param name="ControlAccount">The party's receivables or payables account.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="Currency">The payment currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the payment currency; 1 in the base currency.</param>
/// <param name="Amount">The amount, in the payment currency.</param>
/// <param name="AmountAccounting">The amount in the base currency: <paramref name="Amount"/> × rate, rounded half away from zero.</param>
/// <param name="Reference">The payment reference quoted, trimmed; null when none.</param>
/// <param name="Suggestions">Open items of the party with that reference that the command did not apply; empty when none.</param>
/// <param name="BankAmount">
/// The amount the command gave as debited or credited to the base-currency bank or cash account (spec
/// docs/specs/fx-payments-write-off.md FX1), or null. When given, <paramref name="AmountAccounting"/> equals it and
/// <paramref name="ExchangeRate"/> is it divided by <paramref name="Amount"/>, rounded half away from zero to 10 decimals.
/// </param>
[ContractName("payments.payment-recorded")]
[Label("et", "Makse registreeritud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record PaymentRecorded(
    string No,
    PaymentDirection Direction,
    PartyRef Party,
    [PersonalData(PartySubjects.DefaultKind, nameof(PaymentRecorded.PartySubjectId), KindMember = nameof(PaymentRecorded.PartySubjectKind), Document = true)] string PartyName,
    string BankAccount,
    string ControlAccount,
    DateOnly PostingDate,
    string Currency,
    decimal ExchangeRate,
    decimal Amount,
    decimal AmountAccounting,
    string? Reference,
    IReadOnlyList<PaymentSuggestion> Suggestions,
    decimal? BankAmount = null) : Event
{
    /// <summary>The kind of the personal-data subject <see cref="PartyName"/> belongs to: the party's kind (spec personal-data PD52).</summary>
    [Label("en", "Party subject kind"), Label("et", "Osapoole andmesubjekti liik")]
    public string PartySubjectKind => Party.Kind;

    /// <summary>The id of the personal-data subject <see cref="PartyName"/> belongs to: the party's id; null when it is not one.</summary>
    [Label("en", "Party subject"), Label("et", "Osapoole andmesubjekt")]
    public Guid? PartySubjectId => PartySubjects.Id(Party);
}

/// <summary>
/// The personal-data subject of a payment's or an open item's party name (spec personal-data PD52, open question 12 (i)):
/// the party itself, a customer or a vendor. The name is document data, kept with the posted document for the retention
/// period, and reads as the placeholder once the party is erased.
/// </summary>
public static class PartySubjects
{
    /// <summary>The usual subject kind of a party name (a customer); the party reference's kind decides.</summary>
    public const string DefaultKind = SalesStreams.CustomerPartyKind;

    /// <summary>The party's id as a subject id; null when it is not a Guid.</summary>
    /// <param name="party">The party.</param>
    public static Guid? Id(PartyRef party) =>
        party is not null && Guid.TryParse(party.Id, out var id) && id != Guid.Empty ? id : null;
}

/// <summary>A payment was reversed (stream <see cref="PaymentStreams.Payment"/>).</summary>
/// <param name="No">The payment.</param>
/// <param name="PostingDate">The reversal's posting date.</param>
[ContractName("payments.payment-reversed")]
[Label("et", "Makse storneeritud")]
public sealed record PaymentReversed(string No, DateOnly PostingDate) : Event;

/// <summary>One settlement as an open item remembers it.</summary>
/// <param name="SettlementId">The settlement.</param>
/// <param name="PostingDate">The settlement date.</param>
/// <param name="Amount">The part settled, in the item currency, signed like the item.</param>
/// <param name="AmountAccounting">The part settled, in the base currency, signed like the item.</param>
/// <param name="CounterDocuments">The other items of the settlement.</param>
/// <param name="UnappliedOn">The date it was unapplied, or null while it holds.</param>
public sealed record ItemSettlement(
    Guid SettlementId,
    DateOnly PostingDate,
    decimal Amount,
    decimal AmountAccounting,
    IReadOnlyList<string> CounterDocuments,
    DateOnly? UnappliedOn);

/// <summary>
/// The state of an open item (stream <see cref="PaymentStreams.OpenItem"/>): what was opened, what is still
/// open, and its settlements in order.
/// </summary>
/// <param name="Item">The item as opened.</param>
/// <param name="Remaining">What is open, in the item currency, signed like the item; 0 when closed.</param>
/// <param name="RemainingAccounting">What is open in the base currency, signed like the item.</param>
/// <param name="Settlements">Every settlement that touched it, in order; unapplied ones stay listed.</param>
/// <param name="ReversedOn">The date its document was reversed, or null.</param>
public sealed record OpenItemState(
    OpenItemOpened Item,
    decimal Remaining,
    decimal RemainingAccounting,
    IReadOnlyList<ItemSettlement> Settlements,
    DateOnly? ReversedOn)
{
    /// <summary>True while something is open.</summary>
    public bool IsOpen => Remaining != 0;
}

/// <summary>The state of a settlement (stream <see cref="PaymentStreams.Settlement"/>).</summary>
/// <param name="Settlement">The settlement as applied.</param>
/// <param name="UnappliedOn">The date it was unapplied, or null while it holds.</param>
public sealed record SettlementState(SettlementApplied Settlement, DateOnly? UnappliedOn);

/// <summary>The state of a payment (stream <see cref="PaymentStreams.Payment"/>).</summary>
/// <param name="Payment">The payment as recorded.</param>
/// <param name="ReversedOn">The date it was reversed, or null.</param>
public sealed record PaymentState(PaymentRecorded Payment, DateOnly? ReversedOn);

/// <summary>The open items that carry one payment reference (synchronous projection <see cref="PaymentStreams.ReferenceCategory"/>).</summary>
/// <param name="DocumentNos">The items, in the order they were opened.</param>
public sealed record PaymentReferenceIndex(IReadOnlyList<string> DocumentNos);

/// <summary>The company's payment setup (versioned record <see cref="PaymentStreams.Setup"/>).</summary>
/// <param name="ReferenceScheme">The payment reference scheme of its sales invoices.</param>
/// <param name="RealizedGainsAccount">The realised exchange gains account, or null.</param>
/// <param name="RealizedLossesAccount">The realised exchange losses account, or null.</param>
/// <param name="WriteOffTolerance">
/// The largest base-currency amount write-offs may close of one item in total; null when none is set (nothing can be
/// written off); 0 allows only remainders of 0.00 in the base currency.
/// </param>
/// <param name="WriteOffGainsAccount">The account written-off credit remainders post to, or null.</param>
/// <param name="WriteOffLossesAccount">The account written-off debit remainders post to, or null.</param>
[Label("en", "Payment setup"), Label("et", "Maksete seadistus")]
public sealed record PaymentSetupState(
    string ReferenceScheme,
    string? RealizedGainsAccount,
    string? RealizedLossesAccount,
    decimal? WriteOffTolerance = null,
    string? WriteOffGainsAccount = null,
    string? WriteOffLossesAccount = null);
