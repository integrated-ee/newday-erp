using NewDay.Kernel;
namespace NewDay.Modules.Purchasing;

/// <summary>
/// The stable error codes of the purchasing module. Never rename or reuse a shipped code. Every error also
/// carries the offending field (JSON path, camelCase), the rule and, where one exists, the command that fixes
/// it. Purchasing handlers also pass on the finance errors of the lookups they use (<c>company.not-found</c>,
/// <c>setup.*</c>, <c>account.*</c>, <c>tax.*</c>, <c>currency.*</c>, <c>dimension.*</c>) and the kernel's
/// (<c>period.*</c>, <c>kernel.unknown-number-series</c>).
/// </summary>
public static class PurchaseErrors
{
    /// <summary>The new vendor's id is empty.</summary>
    [Text("en", "The new vendor needs an id.")]
    [Text("et", "Uuel hankijal peab olema tunnus.")]
    public const string VendorIdRequired = "vendor.id-required";

    /// <summary>A vendor with this id already exists.</summary>
    [Text("en", "A vendor with this id already exists.")]
    [Text("et", "Selle tunnusega hankija on juba olemas.")]
    [NextStep("en", "Change the existing vendor instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat hankijat.")]
    public const string VendorExists = "vendor.exists";

    /// <summary>The vendor name is empty.</summary>
    [Text("en", "The vendor needs a name.")]
    [Text("et", "Hankijal peab olema nimi.")]
    public const string VendorNameRequired = "vendor.name-required";

    /// <summary>The vendor's VAT treatment is EU but it has no VAT number (spec vat-from-item T7).</summary>
    [Text("en", "A vendor with the EU VAT treatment needs a VAT number.")]
    [Text("et", "EL-i käibemaksukohtlemisega hankijal peab olema KMKR number.")]
    [NextStep("en", "Add the vendor's VAT number, or choose another VAT treatment.")]
    [NextStep("et", "Lisa hankija KMKR number või vali muu käibemaksukohtlemine.")]
    public const string VendorVatNumberRequired = "vendor.vat-number-required";

    /// <summary>
    /// A vendor is created without a VAT treatment, or a line without a tax category is for a vendor stored before
    /// treatments existed (spec vat-from-item decisions 5 and 11, T34, T39).
    /// </summary>
    [Text("en", "The vendor needs a VAT treatment: domestic, EU or outside the EU.")]
    [Text("et", "Hankijal peab olema käibemaksukohtlemine: kodumaine, EL või väljaspool EL-i.")]
    [NextStep("en", "Set the vendor's VAT treatment.")]
    [NextStep("et", "Määra hankija käibemaksukohtlemine.")]
    public const string VendorVatTreatmentRequired = "vendor.vat-treatment-required";

    /// <summary>
    /// An agent, a plugin or the system tried to change a vendor's VAT treatment in effect (update, restore) or to
    /// accept a proposal; only a person may (spec vat-treatment-person-only decisions 3 and 6). Rule <c>person-required</c>.
    /// </summary>
    [Text("en", "Only a person can change the vendor's VAT treatment.")]
    [Text("et", "Hankija käibemaksukohtlemist saab muuta ainult inimene.")]
    [NextStep("en", "Propose the VAT treatment; it takes effect once a person accepts it.")]
    [NextStep("et", "Paku käibemaksukohtlemine välja; see jõustub, kui inimene selle kinnitab.")]
    public const string VendorVatTreatmentNeedsPerson = "vendor.vat-treatment-needs-person";

    /// <summary>Another VAT treatment proposal is pending; accept or reject it first (spec vat-treatment-person-only decision 5).</summary>
    [Text("en", "Another VAT treatment proposal for the vendor is waiting.")]
    [Text("et", "Hankija kohta ootab juba teine käibemaksukohtlemise ettepanek.")]
    [NextStep("en", "Accept or reject the pending proposal first.")]
    [NextStep("et", "Kinnita või lükka kõigepealt ootel ettepanek tagasi.")]
    public const string VendorVatTreatmentProposalPending = "vendor.vat-treatment-proposal-pending";

    /// <summary>The vendor has no pending VAT treatment proposal to accept or reject (spec vat-treatment-person-only decision 7).</summary>
    [Text("en", "The vendor has no proposed VAT treatment.")]
    [Text("et", "Hankijal pole pakutud käibemaksukohtlemist.")]
    public const string VendorNoPendingVatTreatment = "vendor.no-pending-vat-treatment";

    /// <summary>The vendor posting group does not exist (or is not a valid code).</summary>
    [Text("en", "The vendor posting group does not exist.")]
    [Text("et", "Sellist hankija konteerimisgruppi pole.")]
    [NextStep("en", "Pick an existing vendor posting group, or create one.")]
    [NextStep("et", "Vali olemasolev hankija konteerimisgrupp või loo uus.")]
    public const string VendorPostingGroupNotFound = "vendor.posting-group-not-found";

    /// <summary>The payment terms are outside 0–999 days.</summary>
    [Text("en", "Payment terms are from 0 to 999 days.")]
    [Text("et", "Maksetingimus on 0–999 päeva.")]
    public const string VendorPaymentTermsInvalid = "vendor.payment-terms-invalid";

    /// <summary>The vendor does not exist.</summary>
    [Text("en", "The vendor does not exist.")]
    [Text("et", "Sellist hankijat pole.")]
    [NextStep("en", "Create the vendor first.")]
    [NextStep("et", "Loo kõigepealt hankija.")]
    public const string VendorNotFound = "vendor.not-found";

    /// <summary>The command expected another version of the vendor than the current one.</summary>
    [Text("en", "The vendor was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Hankijat on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string VendorVersionConflict = "vendor.version-conflict";

    /// <summary>The version to restore does not exist (below 1 or above the current version).</summary>
    [Text("en", "This version of the vendor does not exist.")]
    [Text("et", "Hankija sellist versiooni pole.")]
    public const string VendorVersionNotFound = "vendor.version-not-found";

    /// <summary>The kernel's generic <c>record.restore-version</c> was used on a vendor; vendors are set back with <c>vendor.restore-version</c>.</summary>
    [Text("en", "Restore a vendor's version with the vendor's own command.")]
    [Text("et", "Hankija versiooni taastamiseks kasuta hankija enda käsku.")]
    [NextStep("en", "Restore the vendor version with the vendor's own command.")]
    [NextStep("et", "Taasta hankija versioon hankija enda käsuga.")]
    public const string VendorRestoreThroughVendorCommand = "vendor.restore-through-vendor-command";

    /// <summary>A bank account change names no list of bank accounts (null); an empty list removes them all.</summary>
    [Text("en", "Give the list of bank accounts (an empty list removes them all).")]
    [Text("et", "Esita pangakontode loetelu (tühi loetelu eemaldab kõik).")]
    public const string VendorBankAccountsRequired = "vendor.bank-accounts-required";

    /// <summary>An IBAN is malformed or its check digits are wrong.</summary>
    [Text("en", "The IBAN is not valid.")]
    [Text("et", "IBAN ei sobi.")]
    public const string VendorIbanInvalid = "vendor.iban-invalid";

    /// <summary>A BIC is not 8 or 11 characters of the ISO 9362 form.</summary>
    [Text("en", "The BIC must be 8 or 11 characters.")]
    [Text("et", "BIC peab olema 8 või 11 märki.")]
    public const string VendorBicInvalid = "vendor.bic-invalid";

    /// <summary>The same IBAN appears twice in one list of bank accounts.</summary>
    [Text("en", "The same IBAN appears twice.")]
    [Text("et", "Sama IBAN esineb kaks korda.")]
    public const string VendorBankAccountDuplicate = "vendor.bank-account-duplicate";

    /// <summary>A bank account change is already pending; confirm or reject it first.</summary>
    [Text("en", "A bank account change is already waiting; confirm or reject it first.")]
    [Text("et", "Pangakonto muudatus juba ootab; kinnita või lükka see kõigepealt tagasi.")]
    [NextStep("en", "Reject the waiting change first, or have a person confirm it.")]
    [NextStep("et", "Lükka ootel muudatus tagasi või lase inimesel see kinnitada.")]
    public const string VendorBankAccountChangePending = "vendor.bank-account-change-pending";

    /// <summary>The vendor has no pending bank account change to confirm or reject.</summary>
    [Text("en", "The vendor has no bank account change waiting.")]
    [Text("et", "Hankijal pole ootel pangakonto muudatust.")]
    [NextStep("en", "Ask for the vendor's bank account change first.")]
    [NextStep("et", "Taotle kõigepealt hankija pangakonto muudatust.")]
    public const string VendorNoPendingBankAccountChange = "vendor.no-pending-bank-account-change";

    /// <summary>
    /// Someone other than a person signed in now confirms a bank account change (spec purchases P13): the kernel's refusal of
    /// <c>vendor.confirm-bank-account-change</c> (<see cref="RequiresSignedInPersonAttribute"/>, #859). No field, rule
    /// <c>confirm-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can confirm a bank account change.")]
    [Text("et", "Pangakonto muudatust saab kinnitada ainult sisse loginud inimene.")]
    public const string VendorBankAccountChangeNeedsPerson = "vendor.bank-account-change-needs-person";

    /// <summary>
    /// Someone other than a person signed in now sets a callback phone (spec bank B80): the kernel's refusal of
    /// <c>vendor.set-callback-phone</c> (<see cref="RequiresSignedInPersonAttribute"/>, #859). Field <c>phone</c>, rule
    /// <c>callback-phone-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can set the callback phone.")]
    [Text("et", "Tagasihelistamise telefoni saab määrata ainult sisse loginud inimene.")]
    public const string VendorCallbackPhoneNeedsPerson = "vendor.callback-phone-needs-person";

    /// <summary>The callback phone cannot change while a bank account change is pending (orchestrator decision on the #215 review).</summary>
    [Text("en", "The callback phone cannot change while a bank account change is pending.")]
    [Text("et", "Tagasihelistamise telefoni ei saa muuta, kuni pangakonto muudatus ootab.")]
    [NextStep("en", "Confirm or reject the pending bank account change first.")]
    [NextStep("et", "Kinnita või lükka kõigepealt ootel pangakonto muudatus tagasi.")]
    public const string VendorCallbackPhoneLockedWhilePending = "vendor.callback-phone-locked-while-pending";

    /// <summary>
    /// A warning of <c>vendor.set-callback-phone</c> while a bank account change waits in a company that needs no second person
    /// (spec second-person-setting decision 10). No args.
    /// </summary>
    [Text("en", "Use a number from your own records, not from the request or the invoice.")]
    [Text("et", "Kasuta numbrit oma andmetest, mitte taotlusest ega arvelt.")]
    public const string VendorCallbackPhoneSamePerson = "vendor.callback-phone-same-person";

    /// <summary>A phone number is not an optional '+' and 7 to 15 digits once spaces, dashes and brackets are removed.</summary>
    [Text("en", "The phone number is not valid.")]
    [Text("et", "Telefoninumber ei sobi.")]
    public const string VendorPhoneInvalid = "vendor.phone-invalid";

    /// <summary>
    /// Someone other than a person signed in now records a callback (spec bank B83): the kernel's refusal of
    /// <c>vendor.record-bank-account-callback</c> (<see cref="RequiresSignedInPersonAttribute"/>, #859). No field, rule
    /// <c>callback-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can record a callback.")]
    [Text("et", "Tagasihelistamist saab registreerida ainult sisse loginud inimene.")]
    public const string VendorCallbackNeedsPerson = "vendor.callback-needs-person";

    /// <summary>The number called is not the vendor's callback phone on file, or the callback phone changed since the call (spec bank B82, B91).</summary>
    [Text("en", "The number called is not the vendor's callback phone on file.")]
    [Text("et", "Helistatud number ei ole hankija registreeritud tagasihelistamise telefon.")]
    [NextStep("en", "Call the vendor on the callback phone on file.")]
    [NextStep("et", "Helista hankijale registreeritud tagasihelistamise numbril.")]
    public const string VendorCallbackNumberNotOnFile = "vendor.callback-number-not-on-file";

    /// <summary>No callback has been recorded for the pending change (spec bank B89).</summary>
    [Text("en", "No callback has been recorded for the pending bank account change.")]
    [Text("et", "Ootel pangakonto muudatuse kohta pole tagasihelistamist registreeritud.")]
    [NextStep("en", "Call the vendor back and record the callback first.")]
    [NextStep("et", "Helista hankijale tagasi ja registreeri kõigepealt tagasihelistamine.")]
    public const string VendorCallbackRequired = "vendor.callback-required";

    /// <summary>The latest callback for the pending change did not confirm it (spec bank B90).</summary>
    [Text("en", "The latest callback did not confirm the bank account change.")]
    [Text("et", "Viimane tagasihelistamine ei kinnitanud pangakonto muudatust.")]
    [NextStep("en", "Call the vendor back again, or reject the change.")]
    [NextStep("et", "Helista hankijale uuesti või lükka muudatus tagasi.")]
    public const string VendorCallbackNotConfirmed = "vendor.callback-not-confirmed";

    /// <summary>The confirmer is the person who requested the change or who recorded its callback (spec bank B85, B86, B88).</summary>
    [Text("en", "Another person must confirm the bank account change.")]
    [Text("et", "Pangakonto muudatuse peab kinnitama teine inimene.")]
    public const string VendorFourEyesSamePerson = "vendor.four-eyes-same-person";

    /// <summary>The invoice has no lines.</summary>
    [Text("en", "The invoice has no lines.")]
    [Text("et", "Arvel pole ridu.")]
    public const string InvoiceNoLines = "purchase-invoice.no-lines";

    /// <summary>A line of the invoice is missing (null).</summary>
    [Text("en", "A line of the invoice is empty.")]
    [Text("et", "Arve rida on tühi.")]
    public const string InvoiceLineRequired = "purchase-invoice.line-required";

    /// <summary>A line has no description.</summary>
    [Text("en", "Every line needs a description.")]
    [Text("et", "Igal real peab olema kirjeldus.")]
    public const string InvoiceDescriptionRequired = "purchase-invoice.description-required";

    /// <summary>A line's quantity is not greater than zero, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The quantity must be greater than 0 and less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string InvoiceQuantityInvalid = "purchase-invoice.quantity-invalid";

    /// <summary>A line's unit price is negative, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The unit price cannot be negative and must be less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Ühikuhind ei tohi olla negatiivne ja peab olema väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string InvoiceUnitPriceInvalid = "purchase-invoice.unit-price-invalid";

    /// <summary>The document's amounts (summed or converted to the base currency) are too large for a decimal.</summary>
    [Text("en", "The invoice amounts are too large.")]
    [Text("et", "Arve summad on liiga suured.")]
    public const string InvoiceAmountTooLarge = "purchase-invoice.amount-too-large";

    /// <summary>Every line amount is zero, so there is nothing to post.</summary>
    [Text("en", "Every line amount is zero, so there is nothing to post.")]
    [Text("et", "Kõigi ridade summa on null, seega pole midagi kinnitada.")]
    public const string InvoiceNothingToPost = "purchase-invoice.nothing-to-post";

    /// <summary>The due date is before the vendor's invoice date.</summary>
    [Text("en", "The due date is before the invoice date.")]
    [Text("et", "Maksetähtaeg on enne arve kuupäeva.")]
    public const string InvoiceDueDateBeforeDocumentDate = "purchase-invoice.due-date-before-document-date";

    /// <summary>The vendor's invoice number is empty.</summary>
    [Text("en", "Enter the vendor's invoice number.")]
    [Text("et", "Sisesta hankija arve number.")]
    public const string InvoiceVendorInvoiceNoRequired = "purchase-invoice.vendor-invoice-no-required";

    /// <summary>The vendor's invoice number is longer than <see cref="PurchaseRules.MaxVendorNumberLength"/> characters after trimming.</summary>
    [Text("en", "The vendor's invoice number is too long.")]
    [Text("et", "Hankija arve number on liiga pikk.")]
    public const string InvoiceVendorInvoiceNoTooLong = "purchase-invoice.vendor-invoice-no-too-long";

    /// <summary>The vendor's invoice number is already on a posted invoice of the same vendor that has not been credited.</summary>
    [Text("en", "The vendor's invoice number {vendorNo} is already entered, as {no}.")]
    [Text("et", "Hankija arve number {vendorNo} on juba sisestatud, arvel {no}.")]
    [NextStep("en", "If {no} is wrong, credit it first; otherwise this invoice is already entered.")]
    [NextStep("et", "Kui arve {no} on vale, tee sellele kõigepealt kreeditarve; muidu on see arve juba sisestatud.")]
    public const string InvoiceDuplicateVendorInvoice = "purchase-invoice.duplicate-vendor-invoice";

    /// <summary>No posted purchase invoice has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no posted purchase invoice[ with the number {no}].")]
    [Text("et", "Kinnitatud ostuarvet[ numbriga {no}] pole.")]
    public const string InvoiceNotFound = "purchase-invoice.not-found";

    /// <summary>The invoice has already been credited.</summary>
    [Text("en", "The invoice has already been credited.")]
    [Text("et", "Arvele on juba kreeditarve tehtud.")]
    public const string InvoiceAlreadyCredited = "purchase-invoice.already-credited";

    /// <summary>The credit memo's posting date, document date or tax date is before the invoice's.</summary>
    [Text("en", "The credit memo cannot be dated before the invoice.")]
    [Text("et", "Kreeditarve kuupäev ei saa olla enne arvet.")]
    public const string CreditMemoBeforeInvoice = "purchase-credit-memo.before-invoice";

    /// <summary>The vendor's credit memo number is longer than <see cref="PurchaseRules.MaxVendorNumberLength"/> characters after trimming.</summary>
    [Text("en", "The vendor's credit memo number is too long.")]
    [Text("et", "Hankija kreeditarve number on liiga pikk.")]
    public const string CreditMemoVendorCreditMemoNoTooLong = "purchase-credit-memo.vendor-credit-memo-no-too-long";

    /// <summary>The vendor's credit memo number is already on a posted credit memo of the same vendor.</summary>
    [Text("en", "The vendor's credit memo number {vendorNo} is already entered, as {no}.")]
    [Text("et", "Hankija kreeditarve number {vendorNo} on juba sisestatud, kreeditarvel {no}.")]
    public const string CreditMemoDuplicateVendorCreditMemo = "purchase-credit-memo.duplicate-vendor-credit-memo";

    // --- docs/specs/standalone-credit-memos.md (#405): credit memos whose invoice is not in New Day, and their reversal ---

    /// <summary>The credit memo has no lines (standalone credit memo).</summary>
    [Text("en", "The credit memo has no lines.")]
    [Text("et", "Kreeditarvel pole ridu.")]
    public const string CreditMemoNoLines = "purchase-credit-memo.no-lines";

    /// <summary>A line of the credit memo is missing (null) (standalone credit memo).</summary>
    [Text("en", "A line of the credit memo is empty.")]
    [Text("et", "Kreeditarve rida on tühi.")]
    public const string CreditMemoLineRequired = "purchase-credit-memo.line-required";

    /// <summary>A line has no description (standalone credit memo).</summary>
    [Text("en", "Every line needs a description.")]
    [Text("et", "Igal real peab olema kirjeldus.")]
    public const string CreditMemoDescriptionRequired = "purchase-credit-memo.description-required";

    /// <summary>A line's quantity is not greater than zero, is 1 000 000 000 000 or more, or has more than 6 decimals (standalone credit memo).</summary>
    [Text("en", "The quantity must be greater than 0 and less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string CreditMemoQuantityInvalid = "purchase-credit-memo.quantity-invalid";

    /// <summary>A line's unit price is negative, is 1 000 000 000 000 or more, or has more than 6 decimals (standalone credit memo).</summary>
    [Text("en", "The unit price cannot be negative and must be less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Ühikuhind ei tohi olla negatiivne ja peab olema väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string CreditMemoUnitPriceInvalid = "purchase-credit-memo.unit-price-invalid";

    /// <summary>The credit memo's amounts (summed or converted to the base currency) are too large for a decimal (standalone credit memo).</summary>
    [Text("en", "The credit memo amounts are too large.")]
    [Text("et", "Kreeditarve summad on liiga suured.")]
    public const string CreditMemoAmountTooLarge = "purchase-credit-memo.amount-too-large";

    /// <summary>Every line amount is zero, so there is nothing to post (standalone credit memo).</summary>
    [Text("en", "Every line amount is zero, so there is nothing to post.")]
    [Text("et", "Kõigi ridade summa on null, seega pole midagi kinnitada.")]
    public const string CreditMemoNothingToPost = "purchase-credit-memo.nothing-to-post";

    /// <summary>The vendor's credit memo number is empty (standalone credit memo).</summary>
    [Text("en", "Enter the vendor's credit memo number.")]
    [Text("et", "Sisesta hankija kreeditarve number.")]
    public const string CreditMemoVendorCreditMemoNoRequired = "purchase-credit-memo.vendor-credit-memo-no-required";

    /// <summary>The original invoice number is longer than <see cref="PurchaseRules.MaxVendorNumberLength"/> characters after trimming. Arg: <c>max</c>.</summary>
    [Text("en", "The original invoice number can be at most {max} characters long.")]
    [Text("et", "Algse arve number võib olla kuni {max} märki pikk.")]
    public const string CreditMemoOriginalInvoiceNoTooLong = "purchase-credit-memo.original-invoice-no-too-long";

    /// <summary>The original invoice date is after the credit memo's document date.</summary>
    [Text("en", "The original invoice cannot be dated after the credit memo.")]
    [Text("et", "Algse arve kuupäev ei saa olla hilisem kui kreeditarve kuupäev.")]
    public const string CreditMemoOriginalInvoiceAfterCreditMemo = "purchase-credit-memo.original-invoice-after-credit-memo";

    /// <summary>No posted purchase credit memo has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no posted purchase credit memo[ with the number {no}].")]
    [Text("et", "Kinnitatud ostu kreeditarvet[ numbriga {no}] pole.")]
    public const string CreditMemoNotFound = "purchase-credit-memo.not-found";

    /// <summary>The standalone credit memo has already been reversed.</summary>
    [Text("en", "The credit memo has already been reversed.")]
    [Text("et", "Kreeditarve on juba tühistatud.")]
    public const string CreditMemoAlreadyReversed = "purchase-credit-memo.already-reversed";

    /// <summary>
    /// Only a purchase credit memo of an invoice can be marked an internal correction; a standalone one cannot (spec
    /// annex-internal-pairs AP32). Field <c>creditMemoNo</c>, rule <c>internal-correction-of-invoice</c>. Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} is not a credit memo of a purchase invoice in New Day, so it cannot be marked an internal correction.")]
    [Text("et", "{no} ei ole New Day ostuarve kreeditarve, seega ei saa seda märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionStandalone = "purchase-credit-memo.internal-correction-standalone";

    /// <summary>
    /// The purchase credit memo is marked an internal correction: reversing it would make its invoice live again while
    /// the pair stays out of the tax return's annex (#194, O2 review M2; the same code as sales). Field
    /// <c>creditMemoNo</c>, rule <c>reverse-not-internal-correction</c>. Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} is marked an internal correction, so it cannot be reversed.")]
    [Text("et", "{no} on märgitud sisemiseks parandukseks, seega seda ei saa tühistada.")]
    [NextStep("en", "Take the internal-correction mark off first.")]
    [NextStep("et", "Eemalda kõigepealt sisemise paranduse märge.")]
    public const string CreditMemoMarkedInternalCorrection = "credit-memo.marked-internal-correction";

    /// <summary>
    /// The purchase credit memo was reversed, so its invoice is live again and the pair is no correction (#194, O2 review
    /// M2; the same code as sales). Field <c>creditMemoNo</c>, rule <c>internal-correction-not-reversed</c>. Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} was reversed, so it cannot be marked an internal correction.")]
    [Text("et", "{no} on tühistatud, seega ei saa seda märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionMemoReversed = "internal-correction.memo-reversed";

    /// <summary>
    /// The purchase credit memo has the vendor's credit memo number: the vendor issued a credit note (spec
    /// annex-internal-pairs AP31). Field <c>creditMemoNo</c>, rule <c>internal-correction-no-vendor-credit-memo</c>. Args:
    /// <c>no</c>, <c>vendorCreditMemoNo</c>.
    /// </summary>
    [Text("en", "{no} is the vendor's credit memo {vendorCreditMemoNo}, so it cannot be marked an internal correction.")]
    [Text("et", "{no} on hankija kreeditarve {vendorCreditMemoNo}, seega ei saa seda märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionVendorCreditMemo = "purchase-credit-memo.internal-correction-vendor-credit-memo";

    /// <summary>A line names a receipt, but no module matches invoices to receipts (docs/specs/orders.md OR63).</summary>
    [Text("en", "Invoice lines cannot be matched to receipts here.")]
    [Text("et", "Arve ridu ei saa siin kauba vastuvõttudega siduda.")]
    [NextStep("en", "Leave out the receipt and name the line's account, or credit the matched invoice.")]
    [NextStep("et", "Jäta vastuvõtt välja ja märgi rea konto või krediteeri seotud arve.")]
    public const string ReceiptMatchingUnavailable = "purchase.receipt-matching-unavailable";

    /// <summary>A line matched to a receipt names an account: its accounts come from the order posting setup.</summary>
    [Text("en", "A line matched to a receipt takes its accounts from the order posting setup; leave the account out.")]
    [Text("et", "Vastuvõtuga seotud rea kontod tulevad tellimuste konteerimisest; jäta konto tühjaks.")]
    public const string ReceiptLineAccount = "purchase.receipt-line-account";

    /// <summary>A line names more than one of a receipt, a return and a landed-cost charge (field <c>lines[n]</c>; manufacturing M3 review minor 4).</summary>
    [Text("en", "A line names either a receipt, a return or a charged receipt, not more than one.")]
    [Text("et", "Rida viitab kas vastuvõtule, tagastusele või lisakulu vastuvõtule, mitte mitmele korraga.")]
    [NextStep("en", "Split the line into one line per reference.")]
    [NextStep("et", "Jaga rida nii, et igal real on üks viide.")]
    public const string LineReferencesConflict = "purchase.line-references-conflict";

    /// <summary>A landed-cost charge on an invoice is not above 0 (field <c>lines[n].unitPrice</c>; manufacturing M3 review minor 5).</summary>
    [Text("en", "A landed-cost charge on an invoice is above 0.")]
    [Text("et", "Arve lisakulu peab olema suurem kui 0.")]
    [NextStep("en", "Credit a charge with the vendor's credit memo naming the receipt line.")]
    [NextStep("et", "Krediteeri lisakulu hankija kreeditarvega, mis viitab vastuvõtu reale.")]
    public const string ChargeNotPositive = "purchase.charge-not-positive";

    /// <summary>
    /// A line names a return to the vendor where it cannot: on an invoice, or beside a receipt (docs/specs/orders.md S3:
    /// only the vendor's credit memo credits a return line).
    /// </summary>
    [Text("en", "Only the vendor's credit memo credits a return line; leave the return out here.")]
    [Text("et", "Tagastuse rida krediteerib ainult hankija kreeditarve; jäta tagastus siin välja.")]
    [NextStep("en", "Post the vendor's credit memo with the return line.")]
    [NextStep("et", "Konteeri tagastuse reaga hankija kreeditarve.")]
    public const string ReturnLineNotAllowed = "purchase.return-line-not-allowed";

    /// <summary>A line not matched to a receipt names no account.</summary>
    [Text("en", "The line needs an account.")]
    [Text("et", "Real peab olema konto.")]
    public const string InvoiceAccountRequired = "purchase-invoice.account-required";

    /// <summary>The credit memo credits a posted invoice: only a standalone credit memo is reversed; one of an invoice is corrected by posting the invoice again.</summary>
    [Text("en", "The credit memo credits an invoice, so it cannot be reversed.")]
    [Text("et", "Kreeditarve krediteerib arvet, seega seda ei saa tühistada.")]
    [NextStep("en", "Post the invoice again if it was credited by mistake.")]
    [NextStep("et", "Kui arve krediteeriti ekslikult, kinnita arve uuesti.")]
    public const string CreditMemoCreditsAnInvoice = "purchase-credit-memo.credits-an-invoice";

    /// <summary>The reversal's posting date is before the credit memo's.</summary>
    [Text("en", "The reversal cannot be dated before the credit memo.")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne kreeditarvet.")]
    public const string CreditMemoReverseBeforeCreditMemo = "purchase-credit-memo.reverse-before-credit-memo";

    // --- spec slice-4/parties (#248): contact details, number formats, blocked, duplicate warnings -------------------

    /// <summary>The e-mail address is not one address of the form name@domain.tld (decision 2, rule <c>email-format</c>).</summary>
    [Text("en", "The e-mail address is not valid.")]
    [Text("et", "E-posti aadress ei sobi.")]
    [NextStep("en", "Enter one address, like name@example.com.")]
    [NextStep("et", "Sisesta üks aadress, näiteks nimi@example.com.")]
    public const string VendorInvalidEmail = "vendor.invalid-email";

    /// <summary>The country is not a code of ISO 3166-1 alpha-2 (rule <c>iso-3166-alpha-2</c>); arg <c>instead</c> is the code that is meant, when known (#903).</summary>
    [Text("en", "The country must be a two-letter code of ISO 3166.")]
    [Text("et", "Riik peab olema ISO 3166 kahetäheline kood.")]
    [NextStep("en", "Enter the country's two-letter code[: {instead}].")]
    [NextStep("et", "Sisesta riigi kahetäheline kood[: {instead}].")]
    public const string VendorInvalidCountryCode = "vendor.invalid-country-code";

    /// <summary>The language is not two letters (ISO 639-1, rule <c>iso-639-1</c>).</summary>
    [Text("en", "The language code must be two letters, like en.")]
    [Text("et", "Keelekood peab olema kaks tähte, näiteks en.")]
    [NextStep("en", "Enter the two-letter language code.")]
    [NextStep("et", "Sisesta kahetäheline keelekood.")]
    public const string VendorInvalidLanguageCode = "vendor.invalid-language-code";

    /// <summary>The registration number has no digit, or other characters than letters, digits, spaces and . - / (rule <c>number-shape</c>).</summary>
    [Text("en", "This is not a registration number.")]
    [Text("et", "See ei ole registrikood.")]
    [NextStep("en", "Enter the registration number from the business register.")]
    [NextStep("et", "Sisesta registrikood äriregistrist.")]
    public const string VendorInvalidRegistrationNumber = "vendor.invalid-registration-number";

    /// <summary>The VAT number has no digit, or other characters than letters, digits, spaces and . - / (rule <c>number-shape</c>).</summary>
    [Text("en", "This is not a VAT number.")]
    [Text("et", "See ei ole KMKR number.")]
    [NextStep("en", "Enter the VAT number as the tax authority issued it, with its country prefix.")]
    [NextStep("et", "Sisesta KMKR number nii, nagu maksuamet selle andis, koos riigi eesliitega.")]
    public const string VendorInvalidVatNumber = "vendor.invalid-vat-number";

    /// <summary>
    /// The vendor is blocked: no new purchase invoices (decision 5, rule <c>vendor-not-blocked</c>, field <c>vendorId</c>). Credit memos and
    /// payments are not refused.
    /// </summary>
    [Text("en", "The vendor is blocked.")]
    [Text("et", "Hankija on blokeeritud.")]
    [NextStep("en", "Unblock the vendor if new purchase invoices are allowed again.")]
    [NextStep("et", "Eemalda hankijalt blokeering, kui uued ostuarved on jälle lubatud.")]
    public const string VendorBlocked = "vendor.blocked";

    /// <summary>
    /// A warning, not a refusal (decision 4): another vendor has the same registration number. Args: <c>number</c> (the
    /// other vendor's number, left out when it has none) and <c>vendorId</c>; no name (review of #248).
    /// </summary>
    [Text("en", "Another vendor[ ({number})] already has this registration number.")]
    [Text("et", "Selle registrikoodiga hankija on juba olemas[: {number}].")]
    [NextStep("en", "Check that this is not the same vendor.")]
    [NextStep("et", "Kontrolli, et see pole sama hankija.")]
    public const string VendorDuplicateRegistrationNumber = "vendor.duplicate-registration-number";

    /// <summary>A warning, not a refusal (decision 4): another vendor has the same VAT number. Args as for the registration number.</summary>
    [Text("en", "Another vendor[ ({number})] already has this VAT number.")]
    [Text("et", "Selle KMKR numbriga hankija on juba olemas[: {number}].")]
    [NextStep("en", "Check that this is not the same vendor.")]
    [NextStep("et", "Kontrolli, et see pole sama hankija.")]
    public const string VendorDuplicateVatNumber = "vendor.duplicate-vat-number";

    /// <summary>
    /// The registration number is longer than 50 characters after trimming (spec slice-4/parties decision 3, review of
    /// #248): no register issues longer ones, and the number feeds the duplicate check. Rule <c>max-length</c>, arg <c>max</c>.
    /// </summary>
    [Text("en", "The registration number can be at most {max} characters long.")]
    [Text("et", "Registrikood võib olla kuni {max} märki pikk.")]
    [NextStep("en", "Enter the registration number without extra text.")]
    [NextStep("et", "Sisesta registrikood ilma lisatekstita.")]
    public const string VendorRegistrationNumberTooLong = "vendor.registration-number-too-long";

    /// <summary>The VAT number is longer than 50 characters after trimming. Rule <c>max-length</c>, arg <c>max</c>.</summary>
    [Text("en", "The VAT number can be at most {max} characters long.")]
    [Text("et", "KMKR number võib olla kuni {max} märki pikk.")]
    [NextStep("en", "Enter the VAT number without extra text.")]
    [NextStep("et", "Sisesta KMKR number ilma lisatekstita.")]
    public const string VendorVatNumberTooLong = "vendor.vat-number-too-long";

    /// <summary>
    /// An agent, a plugin or the system tried to unblock the vendor (<c>blocked</c> from true to false); only a person may
    /// (review of #248). Field <c>blocked</c>, rule <c>person-required</c>, no suggestion: only a person can resolve it.
    /// </summary>
    [Text("en", "Only a person can unblock the vendor.")]
    [Text("et", "Blokeeringu saab hankijalt eemaldada ainult inimene.")]
    [NextStep("en", "Ask a person to review the vendor and unblock it.")]
    [NextStep("et", "Palu inimesel hankija üle vaadata ja blokeering eemaldada.")]
    public const string VendorUnblockNeedsPerson = "vendor.unblock-needs-person";
}
