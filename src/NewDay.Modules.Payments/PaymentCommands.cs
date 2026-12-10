using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments;

/// <summary>
/// One open item a payment or credit memo is applied to.
/// </summary>
/// <param name="DocumentNo">The document number of the open item, e.g. <c>SI-1</c>.</param>
/// <param name="Amount">
/// How much to apply, in the item's currency, positive; null applies as much as the item has open and the
/// payment or credit memo still has available, in the order the applications are given.
/// </param>
/// <param name="WriteOffRemainder">
/// True to write off what is still open of the item after this application, in the same settlement, to the payment
/// setup's write-off account, within its write-off tolerance (spec docs/specs/fx-payments-write-off.md WO20-WO25);
/// false (the default) leaves it open.
/// </param>
public sealed record PaymentApplication(
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Reference(PaymentReadNames.OpenItem)] string DocumentNo,
    [Label("en", "Amount"), Label("et", "Summa"), Scale(4), Money("currency")] decimal? Amount = null,
    [Label("en", "Write off the rest"), Label("et", "Kanna jääk maha")] bool WriteOffRemainder = false);

/// <summary>
/// Records money received from a customer into a bank or cash account: draws the next number of series
/// <see cref="PaymentNumberSeries.Received"/>, posts the bank account debit and the customer's receivables
/// credit (naming the customer), opens the payment as an open item and, when <paramref name="Applications"/>
/// are given, applies it to them in the same transaction (one settlement whose id is this command's id).
/// A payment in a foreign currency posts at the exchange rate valid on the posting date. When the payment
/// carries a payment reference, the open items of the customer with that reference are proposed in the
/// event's suggestions; nothing is applied that the command does not name.
/// </summary>
/// <param name="CommandId">The idempotency key; also the id of the settlement it makes.</param>
/// <param name="CustomerId">The customer who paid.</param>
/// <param name="PostingDate">The date the money arrived; decides the period and the exchange rate.</param>
/// <param name="BankAccount">The G/L account of the bank or cash account; must allow direct posting.</param>
/// <param name="Amount">The amount received, positive, at the currency's precision.</param>
/// <param name="Currency">ISO 4217 code of the payment; null means the company's base currency.</param>
/// <param name="Reference">The payment reference the payer quoted (e.g. from the bank statement); optional.</param>
/// <param name="Applications">The open items to apply the payment to; null or empty leaves it unapplied.</param>
/// <param name="BankEntryId">
/// The bank statement entry this payment records, when it comes from a statement (spec docs/specs/slice-3/bank.md B30);
/// null otherwise. The payments module does not read it: the module that keeps bank entries checks the entry and marks
/// it matched in the same transaction.
/// </param>
/// <param name="BankAmount">
/// When <paramref name="Currency"/> is not the base currency and the money arrived on a base-currency account: the
/// amount actually credited to that account, in the base currency (spec docs/specs/fx-payments-write-off.md FX2). It is
/// the payment's base amount instead of a conversion at the rate table. Null converts at the rate valid on the posting date.
/// </param>
[ContractName("payment.record-received")]
[Keywords("en", "receipt", "incoming payment")]
[Keywords("et", "laekumine", "makse", "tasumine")]
[Label("en", "Record received payment")]
[Label("et", "Registreeri laekumine")]
public sealed record RecordReceivedPayment(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Bank or cash account"), Label("et", "Panga- või kassakonto"), Reference(PaymentReadNames.BankAccount)] string BankAccount,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference = null,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication>? Applications = null,
    [Label("en", "Bank statement entry"), Label("et", "Pangaväljavõtte kanne")] Guid? BankEntryId = null,
    [Label("en", "Amount in account currency"), Label("et", "Summa konto valuutas"), Money] decimal? BankAmount = null) : Command(CommandId);

/// <summary>
/// Records money paid to a vendor from a bank or cash account: draws the next number of series
/// <see cref="PaymentNumberSeries.Made"/>, posts the vendor's payables debit (naming the vendor) and the
/// bank account credit, opens the payment as an open item and applies it to <paramref name="Applications"/>
/// like <see cref="RecordReceivedPayment"/>. The vendor and its payables account come from the
/// <see cref="PaymentSlots.Parties"/> slot (the payments module answers for purchasing's vendors).
/// </summary>
/// <param name="CommandId">The idempotency key; also the id of the settlement it makes.</param>
/// <param name="VendorId">The vendor paid.</param>
/// <param name="PostingDate">The date the money left; decides the period and the exchange rate.</param>
/// <param name="BankAccount">The G/L account of the bank or cash account; must allow direct posting.</param>
/// <param name="Amount">The amount paid, positive, at the currency's precision.</param>
/// <param name="Currency">ISO 4217 code of the payment; null means the company's base currency.</param>
/// <param name="Reference">The payment reference quoted to the vendor (the vendor's reference on its invoice); optional.</param>
/// <param name="Applications">The open items to apply the payment to; null or empty leaves it unapplied.</param>
/// <param name="BankEntryId">
/// The bank statement entry this payment records, when it comes from a statement (spec docs/specs/slice-3/bank.md B31);
/// null otherwise. Checked by the module that keeps bank entries, not by payments.
/// </param>
/// <param name="BankAmount">
/// When <paramref name="Currency"/> is not the base currency and the money left a base-currency account (e.g. a USD
/// invoice paid by card from a EUR account): the amount actually debited, in the base currency (spec
/// docs/specs/fx-payments-write-off.md FX1). It is the payment's base amount instead of a conversion at the rate table.
/// Null converts at the rate valid on the posting date.
/// </param>
[ContractName("payment.record-made")]
[Keywords("en", "pay", "outgoing payment")]
[Keywords("et", "väljamakse", "makse", "tasumine")]
[Label("en", "Record payment made")]
[Label("et", "Registreeri tasumine")]
public sealed record RecordMadePayment(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Bank or cash account"), Label("et", "Panga- või kassakonto"), Reference(PaymentReadNames.BankAccount)] string BankAccount,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference = null,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication>? Applications = null,
    [Label("en", "Bank statement entry"), Label("et", "Pangaväljavõtte kanne")] Guid? BankEntryId = null,
    [Label("en", "Amount in account currency"), Label("et", "Summa konto valuutas"), Money] decimal? BankAmount = null) : Command(CommandId);

/// <summary>
/// Records money a vendor paid back into a bank or cash account (spec docs/specs/refunds.md RF1-RF14): a refund for a
/// credit note, or the return of an over-payment or prepayment. Draws the next number of series
/// <see cref="PaymentNumberSeries.Received"/> (money in), posts the bank account debit and the vendor's payables credit
/// (naming the vendor), opens the refund as an open item of kind <see cref="OpenItemKinds.VendorRefund"/> (role payment)
/// and, when <paramref name="Applications"/> are given, applies it to the vendor's debit items (a payment made still open,
/// a purchase credit memo still open) in the same transaction. Every rule of <see cref="RecordReceivedPayment"/> holds.
/// The compensating command is <see cref="ReversePayment"/>.
/// </summary>
/// <param name="CommandId">The idempotency key; also the id of the settlement it makes.</param>
/// <param name="VendorId">The vendor who paid the money back.</param>
/// <param name="PostingDate">The date the money arrived; decides the period and the exchange rate.</param>
/// <param name="BankAccount">The G/L account of the bank or cash account; must allow direct posting.</param>
/// <param name="Amount">The amount received, positive, at the currency's precision.</param>
/// <param name="Currency">ISO 4217 code of the refund; null means the company's base currency.</param>
/// <param name="Reference">The reference the vendor quoted (e.g. its credit note number); optional.</param>
/// <param name="Applications">The vendor's open items to apply the refund to; null or empty leaves it unapplied.</param>
/// <param name="BankEntryId">The money-in bank statement entry this refund records (bank.md B30, refunds RF40); null otherwise.</param>
/// <param name="BankAmount">As <see cref="RecordReceivedPayment.BankAmount"/>: the base-currency amount credited, for a foreign-currency refund on a base-currency account.</param>
[ContractName("payment.record-vendor-refund")]
[Keywords("en", "refund", "vendor refund", "credit note", "money back")]
[Keywords("et", "tagasimakse", "tagastus", "hankija tagasimakse")]
[Label("en", "Record refund from vendor")]
[Label("et", "Registreeri hankija tagasimakse")]
public sealed record RecordVendorRefund(
    Guid CommandId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Bank or cash account"), Label("et", "Panga- või kassakonto"), Reference(PaymentReadNames.BankAccount)] string BankAccount,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference = null,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication>? Applications = null,
    [Label("en", "Bank statement entry"), Label("et", "Pangaväljavõtte kanne")] Guid? BankEntryId = null,
    [Label("en", "Amount in account currency"), Label("et", "Summa konto valuutas"), Money] decimal? BankAmount = null) : Command(CommandId);

/// <summary>
/// Records money paid back to a customer from a bank or cash account (spec docs/specs/refunds.md RF20-RF26): a
/// customer's over-payment or a sales credit memo returned. Draws the next number of series
/// <see cref="PaymentNumberSeries.Made"/> (money out), posts the customer's receivables debit (naming the customer) and
/// the bank account credit, opens the refund as an open item of kind <see cref="OpenItemKinds.CustomerRefund"/> (role
/// payment) and, when <paramref name="Applications"/> are given, applies it to the customer's credit items (a payment
/// received still open, a sales credit memo still open). Every rule of <see cref="RecordMadePayment"/> holds. The
/// compensating command is <see cref="ReversePayment"/>.
/// </summary>
/// <param name="CommandId">The idempotency key; also the id of the settlement it makes.</param>
/// <param name="CustomerId">The customer paid back.</param>
/// <param name="PostingDate">The date the money left; decides the period and the exchange rate.</param>
/// <param name="BankAccount">The G/L account of the bank or cash account; must allow direct posting.</param>
/// <param name="Amount">The amount paid, positive, at the currency's precision.</param>
/// <param name="Currency">ISO 4217 code of the refund; null means the company's base currency.</param>
/// <param name="Reference">A payment reference quoted to the customer; optional.</param>
/// <param name="Applications">The customer's open items to apply the refund to; null or empty leaves it unapplied.</param>
/// <param name="BankEntryId">The money-out bank statement entry this refund records (refunds RF42); null otherwise.</param>
/// <param name="BankAmount">As <see cref="RecordMadePayment.BankAmount"/>: the base-currency amount debited, for a foreign-currency refund from a base-currency account.</param>
[ContractName("payment.record-customer-refund")]
[Keywords("en", "refund", "customer refund", "pay back")]
[Keywords("et", "tagasimakse", "tagastus", "kliendile tagasimakse")]
[Label("en", "Record refund to customer")]
[Label("et", "Registreeri tagasimakse kliendile")]
public sealed record RecordCustomerRefund(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Bank or cash account"), Label("et", "Panga- või kassakonto"), Reference(PaymentReadNames.BankAccount)] string BankAccount,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference = null,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication>? Applications = null,
    [Label("en", "Bank statement entry"), Label("et", "Pangaväljavõtte kanne")] Guid? BankEntryId = null,
    [Label("en", "Amount in account currency"), Label("et", "Summa konto valuutas"), Money] decimal? BankAmount = null) : Command(CommandId);

/// <summary>
/// Reverses a recorded payment that has nothing applied (the compensating command of
/// <see cref="RecordReceivedPayment"/>, <see cref="RecordMadePayment"/>, <see cref="RecordVendorRefund"/> and
/// <see cref="RecordCustomerRefund"/>): posts the payment's entry
/// reversed on <paramref name="PostingDate"/> and closes its open item as reversed.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="PaymentNo">The payment's number, e.g. <c>PR-1</c>.</param>
/// <param name="PostingDate">The date the reversal posts on; not before the payment.</param>
[ContractName("payment.reverse")]
[RequiresReason]
[Label("en", "Reverse payment")]
[Label("et", "Storneeri makse")]
public sealed record ReversePayment(
    Guid CommandId,
    [Label("en", "Payment no."), Label("et", "Makse nr"), Reference(PaymentReadNames.OpenItem)] string PaymentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>
/// Applies a recorded payment that is still open to open items of the same party, control account and
/// currency: one settlement whose id is this command's id. A realised exchange difference posts one entry.
/// </summary>
/// <param name="CommandId">The idempotency key; also the settlement's id.</param>
/// <param name="PaymentNo">The payment's number, e.g. <c>PR-1</c>.</param>
/// <param name="PostingDate">The settlement date: in an open period, not before any item's posting date.</param>
/// <param name="Applications">The open items to apply it to; at least one.</param>
[ContractName("settlement.apply-payment")]
[Label("en", "Apply payment")]
[Label("et", "Seo makse")]
public sealed record ApplyPayment(
    Guid CommandId,
    [Label("en", "Payment no."), Label("et", "Makse nr"), Reference(PaymentReadNames.OpenItem)] string PaymentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication> Applications) : Command(CommandId);

/// <summary>
/// Applies what is still open of a credit memo to open items of the same party, control account and
/// currency (a credit memo applies itself to its own invoice when it is posted; this applies the rest).
/// </summary>
/// <param name="CommandId">The idempotency key; also the settlement's id.</param>
/// <param name="CreditMemoNo">The credit memo's number, e.g. <c>SC-1</c>.</param>
/// <param name="PostingDate">The settlement date: in an open period, not before any item's posting date.</param>
/// <param name="Applications">The open items to apply it to; at least one.</param>
[ContractName("settlement.apply-credit-memo")]
[Label("en", "Apply credit memo")]
[Label("et", "Seo kreeditarve")]
public sealed record ApplyCreditMemo(
    Guid CommandId,
    [Label("en", "Credit memo no."), Label("et", "Kreeditarve nr"), Reference(PaymentReadNames.OpenItem)] string CreditMemoNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] IReadOnlyList<PaymentApplication> Applications) : Command(CommandId);

/// <summary>
/// Undoes a settlement (the compensating command of every application): gives each item back exactly the
/// amounts the settlement took, in the item currency and the base currency, and reverses the settlement's
/// exchange-difference entry on <paramref name="PostingDate"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="SettlementId">The settlement: the id of the command that applied it.</param>
/// <param name="PostingDate">The date of the unapplication: in an open period, not before the settlement.</param>
[ContractName("settlement.unapply")]
[Label("en", "Unapply")]
[Label("et", "Tühista sidumine")]
public sealed record UnapplySettlement(
    Guid CommandId,
    [Label("en", "Settlement"), Label("et", "Sidumine")] Guid SettlementId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>
/// Sets the company's payment setup (a versioned record): the payment reference scheme its sales invoices
/// use and the accounts realised exchange differences post to. Null keeps a value; an empty text clears an
/// account. A save that changes nothing saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ReferenceScheme">The code of an installed payment reference scheme, e.g. <c>RF</c>; null keeps it.</param>
/// <param name="RealizedGainsAccount">The account realised exchange gains are credited to; null keeps it, empty clears it.</param>
/// <param name="RealizedLossesAccount">The account realised exchange losses are debited to; null keeps it, empty clears it.</param>
/// <param name="WriteOffTolerance">
/// The largest amount, in the base currency, that <see cref="WriteOffOpenItem"/> and applications'
/// <see cref="PaymentApplication.WriteOffRemainder"/> may write off of one item in total (counting earlier write-offs of it
/// that still hold); 0 or more at the base currency's precision. 0 allows only remainders of 0.00 in the base currency
/// (an item-currency rest too small to convert). Null keeps it: once set, a tolerance cannot be removed, only set to 0.
/// </param>
/// <param name="WriteOffGainsAccount">The account a written-off credit remainder (one the company owed) is credited to; null keeps it, empty clears it.</param>
/// <param name="WriteOffLossesAccount">The account a written-off debit remainder (one the company was owed) is debited to; null keeps it, empty clears it.</param>
[ContractName("payment-setup.set")]
[RequiresReason]
[Label("en", "Set payment setup")]
[Label("et", "Määra maksete seadistus")]
public sealed record SetPaymentSetup(
    Guid CommandId,
    [Label("en", "Payment reference scheme"), Label("et", "Viitenumbri skeem")] string? ReferenceScheme = null,
    [Label("en", "Realised exchange gains account"), Label("et", "Realiseerunud kursikasumi konto")] string? RealizedGainsAccount = null,
    [Label("en", "Realised exchange losses account"), Label("et", "Realiseerunud kursikahjumi konto")] string? RealizedLossesAccount = null,
    [Label("en", "Write-off tolerance"), Label("et", "Mahakandmise lubatud piir"), Money] decimal? WriteOffTolerance = null,
    [Label("en", "Write-off gains account"), Label("et", "Mahakandmise tulu konto")] string? WriteOffGainsAccount = null,
    [Label("en", "Write-off losses account"), Label("et", "Mahakandmise kulu konto")] string? WriteOffLossesAccount = null) : Command(CommandId);

/// <summary>
/// Writes off what is still open of an open item (spec docs/specs/fx-payments-write-off.md WO2-WO13): a settlement of
/// its own (id = this command's id) that closes the item's remaining amount in its currency and the base currency and
/// posts the base remainder to the payment setup's write-off account (a debit remainder to the losses account, a credit
/// remainder to the gains account), only when the base remainder is within the setup's write-off tolerance.
/// <see cref="UnapplySettlement"/> is its compensating command.
/// </summary>
/// <param name="CommandId">The idempotency key; also the settlement's id.</param>
/// <param name="DocumentNo">The open item, e.g. <c>SI-1</c>.</param>
/// <param name="PostingDate">The write-off date: in an open period, not before the item's posting date.</param>
/// <param name="Reason">Why the remainder is written off, e.g. "Bank charges deducted by the payer"; required.</param>
[ContractName("settlement.write-off")]
[RequiresReason(Member = nameof(Reason))]
[Keywords("en", "write off", "tolerance", "rounding")]
[Keywords("et", "mahakandmine", "ümardus")]
[Label("en", "Write off remainder")]
[Label("et", "Kanna jääk maha")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record WriteOffOpenItem(
    Guid CommandId,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Reference(PaymentReadNames.OpenItem)] string DocumentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [AgentVisible("a reason a principal of the company typed")] [UnattributedPersonalData("a write-off reason is free text a person or agent types; it may name someone but belongs to no one subject (spec personal-data open question 6)")] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>The number series the payments module draws from. A country pack defines them per company.</summary>
public static class PaymentNumberSeries
{
    /// <summary>Received payments, e.g. <c>PR-1</c>.</summary>
    public const string Received = "PR";

    /// <summary>Payments made, e.g. <c>PM-1</c>.</summary>
    public const string Made = "PM";

    /// <summary>The document kind of money in (payments received, vendor refunds) in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string ReceivedKind = "payment.received";

    /// <summary>The document kind of money out (payments made, customer refunds) in <c>numbering.series</c>.</summary>
    public const string MadeKind = "payment.made";
}
