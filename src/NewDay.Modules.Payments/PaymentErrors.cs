using NewDay.Kernel;
namespace NewDay.Modules.Payments;

/// <summary>
/// The stable error codes of the payments module. Never rename or reuse a shipped code. Every error carries
/// the offending field (JSON path, camelCase), the rule and, where one exists, the command that fixes it.
/// Payment handlers also pass on the errors of the lookups they use: <c>customer.not-found</c>, finance's
/// <c>account.*</c>, <c>currency.*</c>, <c>setup.missing-account</c>, and the kernel's <c>period.*</c> and
/// <c>kernel.unknown-number-series</c>.
/// </summary>
public static class PaymentErrors
{
    /// <summary>The payment amount is not above zero or has more decimals than its currency.</summary>
    [Text("en", "The payment amount must be above 0, with no more decimals than its currency.")]
    [Text("et", "Makse summa peab olema suurem kui 0 ega tohi sisaldada rohkem komakohti, kui valuuta lubab.")]
    public const string AmountInvalid = "payment.amount-invalid";

    /// <summary>An account payments posts to directly (bank or cash, realised exchange gains or losses) does not allow direct posting (e.g. a receivables control account).</summary>
    [Text("en", "The account does not allow direct posting.")]
    [Text("et", "Konto ei luba otsekonteerimist.")]
    [NextStep("en", "Allow direct posting on the account if it is a bank or cash account.")]
    [NextStep("et", "Luba kontol otsekonteerimine, kui see on panga- või kassakonto.")]
    public const string AccountNotDirect = "payment.account-not-direct";

    /// <summary>
    /// The bank or cash account of a payment or refund is not an asset account (spec payments Y23, refunds RF15, field
    /// <c>bankAccount</c>): the bank line holds money, so its account must be an asset.
    /// </summary>
    [Text("en", "The bank or cash account must be an asset account.")]
    [Text("et", "Panga- või kassakonto peab olema varade konto.")]
    [NextStep("en", "Choose an asset account, or change the account's category to asset if it is a bank or cash account.")]
    [NextStep("et", "Vali varade konto või muuda konto kategooriaks vara, kui see on panga- või kassakonto.")]
    public const string BankAccountNotAsset = "payment.bank-account-not-asset";

    /// <summary>No installed module knows the party (e.g. a vendor without the purchases module).</summary>
    [Text("en", "The customer or vendor does not exist.")]
    [Text("et", "Sellist klienti ega hankijat pole.")]
    public const string PartyNotFound = "payment.party-not-found";

    /// <summary>No payment has this number.</summary>
    [Text("en", "There is no payment[ with the number {no}].")]
    [Text("et", "Makset[ numbriga {no}] pole.")]
    public const string PaymentNotFound = "payment.not-found";

    /// <summary>The payment has settlements that hold; unapply them first.</summary>
    [Text("en", "The payment is applied to documents; unapply it first.")]
    [Text("et", "Makse on dokumentidega seotud; tühista kõigepealt sidumised.")]
    [NextStep("en", "Unapply every settlement of the payment, then reverse it.")]
    [NextStep("et", "Tühista makse kõik sidumised ja seejärel storneeri makse.")]
    public const string PaymentApplied = "payment.applied";

    /// <summary>The payment has already been reversed.</summary>
    [Text("en", "The payment has already been reversed.")]
    [Text("et", "Makse on juba storneeritud.")]
    public const string PaymentAlreadyReversed = "payment.already-reversed";

    /// <summary>The reversal is dated before the payment.</summary>
    [Text("en", "The reversal cannot be dated before the payment.")]
    [Text("et", "Storneerimise kuupäev ei saa olla enne makset.")]
    public const string ReverseBeforePayment = "payment.reverse-before-payment";

    /// <summary>An open item with this document number already exists in the company.</summary>
    [Text("en", "An open item with this document number already exists.")]
    [Text("et", "Selle dokumendinumbriga avatud kanne on juba olemas.")]
    public const string OpenItemExists = "open-item.exists";

    /// <summary>
    /// A standalone credit memo's open item has settlements that hold, so the credit memo cannot be reversed
    /// (docs/specs/standalone-credit-memos.md SCM35, field <c>creditMemoNo</c>); unapply them first.
    /// </summary>
    [Text("en", "The credit memo is applied to other documents; unapply it first.")]
    [Text("et", "Kreeditarve on seotud teiste dokumentidega; tühista enne sidumine.")]
    [NextStep("en", "Unapply every settlement of the credit memo, then reverse it.")]
    [NextStep("et", "Tühista kreeditarve kõik sidumised ja seejärel tühista kreeditarve.")]
    public const string OpenItemApplied = "open-item.applied";

    /// <summary>No open item has this document number.</summary>
    [Text("en", "There is no open item[ with the document number {no}].")]
    [Text("et", "Avatud kannet[ dokumendinumbriga {no}] pole.")]
    public const string DocumentNotFound = "settlement.document-not-found";

    /// <summary>The document is not of the kind the command applies (a payment for apply-payment, a credit memo for apply-credit-memo).</summary>
    [Text("en", "The document is not of the kind this command applies.")]
    [Text("et", "Dokument pole seda liiki, mida see käsk seob.")]
    public const string WrongDocumentKind = "settlement.wrong-document-kind";

    /// <summary>Nothing is open of the item.</summary>
    [Text("en", "Nothing is open on this document.")]
    [Text("et", "Sellel dokumendil pole midagi avatud.")]
    public const string ItemClosed = "settlement.item-closed";

    /// <summary>The item belongs to another party.</summary>
    [Text("en", "The document belongs to another customer or vendor.")]
    [Text("et", "Dokument kuulub teisele kliendile või hankijale.")]
    public const string PartyMismatch = "settlement.party-mismatch";

    /// <summary>The item is in another currency.</summary>
    [Text("en", "The document is in another currency.")]
    [Text("et", "Dokument on teises valuutas.")]
    public const string CurrencyMismatch = "settlement.currency-mismatch";

    /// <summary>The item is on another control account.</summary>
    [Text("en", "The document is on another control account.")]
    [Text("et", "Dokument on teisel koondkontol.")]
    public const string AccountMismatch = "settlement.account-mismatch";

    /// <summary>The item has the same sign as the payment or credit memo (e.g. a payment applied to a payment).</summary>
    [Text("en", "The document is on the same side as the payment or credit memo, so they cannot settle each other.")]
    [Text("et", "Dokument on maksega või kreeditarvega samal poolel, seega ei saa neid omavahel tasaarveldada.")]
    public const string NotOpposite = "settlement.not-opposite";

    /// <summary>An application amount is not above zero or has more decimals than the item's currency.</summary>
    [Text("en", "The amount to apply must be above 0, with no more decimals than the currency.")]
    [Text("et", "Seotav summa peab olema suurem kui 0 ega tohi sisaldada rohkem komakohti, kui valuuta lubab.")]
    public const string ApplicationAmountInvalid = "settlement.amount-invalid";

    /// <summary>An application asks for more than the item has open.</summary>
    [Text("en", "The amount is more than is open on the document.")]
    [Text("et", "Summa on suurem kui dokumendi avatud summa.")]
    public const string AmountExceedsOpen = "settlement.amount-exceeds-open";

    /// <summary>The applications ask for more than the payment or credit memo has available, or one would get nothing.</summary>
    [Text("en", "The amounts are more than the payment or credit memo has available.")]
    [Text("et", "Summad on suuremad kui makse või kreeditarve kasutamata summa.")]
    public const string AmountExceedsAvailable = "settlement.amount-exceeds-available";

    /// <summary>The same item is named twice.</summary>
    [Text("en", "The same document is named twice.")]
    [Text("et", "Sama dokument on märgitud kaks korda.")]
    public const string DuplicateDocument = "settlement.duplicate-document";

    /// <summary>The command names no applications.</summary>
    [Text("en", "Name at least one document to apply.")]
    [Text("et", "Märgi vähemalt üks seotav dokument.")]
    public const string NoApplications = "settlement.no-applications";

    /// <summary>The settlement is dated before the posting date of one of its items.</summary>
    [Text("en", "The settlement is dated before one of its documents.")]
    [Text("et", "Sidumise kuupäev on enne ühe dokumendi kuupäeva.")]
    public const string BeforeItem = "settlement.before-item";

    /// <summary>No settlement has this id.</summary>
    [Text("en", "The settlement does not exist.")]
    [Text("et", "Sellist sidumist pole.")]
    public const string SettlementNotFound = "settlement.not-found";

    /// <summary>The settlement has already been unapplied.</summary>
    [Text("en", "The settlement has already been unapplied.")]
    [Text("et", "Sidumine on juba tühistatud.")]
    public const string AlreadyUnapplied = "settlement.already-unapplied";

    /// <summary>The unapplication is dated before the settlement.</summary>
    [Text("en", "The unapplication cannot be dated before the settlement.")]
    [Text("et", "Sidumise tühistamise kuupäev ei saa olla enne sidumist.")]
    public const string UnapplyBeforeApply = "settlement.unapply-before-apply";

    /// <summary>No installed module supplies the payment reference scheme.</summary>
    [Text("en", "No installed module supplies this payment reference scheme.")]
    [Text("et", "Ükski paigaldatud moodul ei paku seda viitenumbri skeemi.")]
    public const string UnknownScheme = "payment-setup.unknown-scheme";

    /// <summary>The amount in the account currency is not above zero or has more decimals than the base currency (spec fx-payments-write-off FX7).</summary>
    [Text("en", "The amount in the account currency must be above 0, with no more decimals than the base currency.")]
    [Text("et", "Summa konto valuutas peab olema suurem kui 0 ega tohi sisaldada rohkem komakohti, kui põhivaluuta lubab.")]
    public const string BankAmountInvalid = "payment.bank-amount-invalid";

    /// <summary>
    /// A warning, not a refusal (spec fx-payments-write-off, review of #372): the rate the bank amount implies differs from
    /// the rate table's rate for the posting date by more than 10 %, which usually means a mistyped amount.
    /// </summary>
    [Text("en", "The amount in the account currency implies a rate of {rate}, more than 10% away from the rate {tableRate} valid on the posting date; check the amount.")]
    [Text("et", "Summa konto valuutas annab kursiks {rate}, mis erineb kande kuupäeval kehtivast kursist {tableRate} rohkem kui 10%; kontrolli summat.")]
    public const string BankRateDeviates = "payment.bank-rate-deviates";

    /// <summary>An amount in the account currency was given for a payment in the base currency (spec fx-payments-write-off FX7).</summary>
    [Text("en", "The amount in the account currency is only for a payment in another currency.")]
    [Text("et", "Summa konto valuutas on ainult teises valuutas makse jaoks.")]
    [NextStep("en", "Leave the amount in the account currency empty, or record the payment in the currency of the document it pays.")]
    [NextStep("et", "Jäta summa konto valuutas tühjaks või registreeri makse selle dokumendi valuutas, mida see tasub.")]
    public const string BankAmountSameCurrency = "payment.bank-amount-same-currency";

    /// <summary>The base-currency remainder to write off is above the company's write-off tolerance (spec fx-payments-write-off WO6, WO22).</summary>
    [Text("en", "{remaining} is more than the write-off tolerance of {tolerance}.")]
    [Text("et", "{remaining} on suurem kui mahakandmise lubatud piir {tolerance}.")]
    [NextStep("en", "Record the missing payment or a credit memo, or raise the write-off tolerance in the payment setup.")]
    [NextStep("et", "Registreeri puuduv makse või kreeditarve või tõsta maksete seadistuses mahakandmise lubatud piiri.")]
    public const string WriteOffOverTolerance = "settlement.write-off-over-tolerance";

    /// <summary>A write-off needs a reason (spec fx-payments-write-off WO9).</summary>
    [Text("en", "Give the reason for the write-off.")]
    [Text("et", "Märgi mahakandmise põhjus.")]
    public const string ReasonRequired = "settlement.reason-required";

    /// <summary>The write-off tolerance is negative or has more decimals than the base currency (spec fx-payments-write-off WO1).</summary>
    [Text("en", "The write-off tolerance must be 0 or more, with no more decimals than the base currency.")]
    [Text("et", "Mahakandmise lubatud piir peab olema 0 või suurem ega tohi sisaldada rohkem komakohti, kui põhivaluuta lubab.")]
    public const string ToleranceInvalid = "payment-setup.tolerance-invalid";
}
