using NewDay.Kernel;
namespace NewDay.Modules.Sales;

/// <summary>
/// The stable error codes of the sales module. Never rename or reuse a shipped code. Every error
/// also carries the offending field (JSON path, camelCase), the rule and, where one exists, the
/// command that fixes it. Sales handlers also pass on the finance errors of the lookups they use
/// (<c>company.not-found</c>, <c>setup.*</c>, <c>tax.*</c>, <c>currency.*</c>, <c>dimension.*</c>) and the
/// kernel's (<c>period.*</c>, <c>kernel.unknown-number-series</c>).
/// </summary>
public static class SalesErrors
{
    /// <summary>The new customer's id is empty.</summary>
    [Text("en", "The new customer needs an id.")]
    [Text("et", "Uuel kliendil peab olema tunnus.")]
    public const string CustomerIdRequired = "customer.id-required";

    /// <summary>A customer with this id already exists.</summary>
    [Text("en", "A customer with this id already exists.")]
    [Text("et", "Selle tunnusega klient on juba olemas.")]
    [NextStep("en", "Change the existing customer instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat klienti.")]
    public const string CustomerExists = "customer.exists";

    /// <summary>The customer name is empty.</summary>
    [Text("en", "The customer needs a name.")]
    [Text("et", "Kliendil peab olema nimi.")]
    public const string CustomerNameRequired = "customer.name-required";

    /// <summary>The customer's VAT treatment is EU but it has no VAT number (spec vat-from-item T5, T6).</summary>
    [Text("en", "A customer with the EU VAT treatment needs a VAT number.")]
    [Text("et", "EL-i käibemaksukohtlemisega kliendil peab olema KMKR number.")]
    [NextStep("en", "Add the customer's VAT number, or choose another VAT treatment.")]
    [NextStep("et", "Lisa kliendi KMKR number või vali muu käibemaksukohtlemine.")]
    public const string CustomerVatNumberRequired = "customer.vat-number-required";

    /// <summary>
    /// A customer is created without a VAT treatment, or a line without a tax category is for a customer stored before
    /// treatments existed (spec vat-from-item decisions 5 and 11, T34, T36).
    /// </summary>
    [Text("en", "The customer needs a VAT treatment: domestic, EU or outside the EU.")]
    [Text("et", "Kliendil peab olema käibemaksukohtlemine: kodumaine, EL või väljaspool EL-i.")]
    [NextStep("en", "Set the customer's VAT treatment.")]
    [NextStep("et", "Määra kliendi käibemaksukohtlemine.")]
    public const string CustomerVatTreatmentRequired = "customer.vat-treatment-required";

    /// <summary>
    /// An agent, a plugin or the system tried to change a customer's VAT treatment in effect (update, restore) or to
    /// accept a proposal; only a person may (spec vat-treatment-person-only decisions 3 and 6). Rule <c>person-required</c>.
    /// </summary>
    [Text("en", "Only a person can change the customer's VAT treatment.")]
    [Text("et", "Kliendi käibemaksukohtlemist saab muuta ainult inimene.")]
    [NextStep("en", "Propose the VAT treatment; it takes effect once a person accepts it.")]
    [NextStep("et", "Paku käibemaksukohtlemine välja; see jõustub, kui inimene selle kinnitab.")]
    public const string CustomerVatTreatmentNeedsPerson = "customer.vat-treatment-needs-person";

    /// <summary>Another VAT treatment proposal is pending; accept or reject it first (spec vat-treatment-person-only decision 5).</summary>
    [Text("en", "Another VAT treatment proposal for the customer is waiting.")]
    [Text("et", "Kliendi kohta ootab juba teine käibemaksukohtlemise ettepanek.")]
    [NextStep("en", "Accept or reject the pending proposal first.")]
    [NextStep("et", "Kinnita või lükka kõigepealt ootel ettepanek tagasi.")]
    public const string CustomerVatTreatmentProposalPending = "customer.vat-treatment-proposal-pending";

    /// <summary>The customer has no pending VAT treatment proposal to accept or reject (spec vat-treatment-person-only decision 7).</summary>
    [Text("en", "The customer has no proposed VAT treatment.")]
    [Text("et", "Kliendil pole pakutud käibemaksukohtlemist.")]
    public const string CustomerNoPendingVatTreatment = "customer.no-pending-vat-treatment";

    /// <summary>The customer posting group does not exist (or is not a valid code).</summary>
    [Text("en", "The customer posting group does not exist.")]
    [Text("et", "Sellist kliendi konteerimisgruppi pole.")]
    [NextStep("en", "Pick an existing customer posting group, or create one.")]
    [NextStep("et", "Vali olemasolev kliendi konteerimisgrupp või loo uus.")]
    public const string CustomerPostingGroupNotFound = "customer.posting-group-not-found";

    /// <summary>The payment terms are outside 0–999 days.</summary>
    [Text("en", "Payment terms are from 0 to 999 days.")]
    [Text("et", "Maksetingimus on 0–999 päeva.")]
    public const string CustomerPaymentTermsInvalid = "customer.payment-terms-invalid";

    /// <summary>The customer does not exist.</summary>
    [Text("en", "The customer does not exist.")]
    [Text("et", "Sellist klienti pole.")]
    [NextStep("en", "Create the customer first.")]
    [NextStep("et", "Loo kõigepealt klient.")]
    public const string CustomerNotFound = "customer.not-found";

    /// <summary>The command expected another version of the customer than the current one.</summary>
    [Text("en", "The customer was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Klienti on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string CustomerVersionConflict = "customer.version-conflict";

    /// <summary>The version to restore does not exist (below 1 or above the current version).</summary>
    [Text("en", "This version of the customer does not exist.")]
    [Text("et", "Kliendi sellist versiooni pole.")]
    public const string CustomerVersionNotFound = "customer.version-not-found";

    /// <summary>The invoice has no lines.</summary>
    [Text("en", "The invoice has no lines.")]
    [Text("et", "Arvel pole ridu.")]
    public const string InvoiceNoLines = "invoice.no-lines";

    /// <summary>A line of the invoice is missing (null).</summary>
    [Text("en", "A line of the invoice is empty.")]
    [Text("et", "Arve rida on tühi.")]
    public const string InvoiceLineRequired = "invoice.line-required";

    /// <summary>A line has no description.</summary>
    [Text("en", "Every line needs a description.")]
    [Text("et", "Igal real peab olema kirjeldus.")]
    public const string InvoiceDescriptionRequired = "invoice.description-required";

    /// <summary>A line's quantity is not greater than zero, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The quantity must be greater than 0 and less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string InvoiceQuantityInvalid = "invoice.quantity-invalid";

    /// <summary>A line's unit price is negative, is 1 000 000 000 000 or more, or has more than 6 decimals.</summary>
    [Text("en", "The unit price cannot be negative and must be less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Ühikuhind ei tohi olla negatiivne ja peab olema väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string InvoiceUnitPriceInvalid = "invoice.unit-price-invalid";

    /// <summary>The document's amounts (summed or converted to the base currency) are too large for a decimal.</summary>
    [Text("en", "The invoice amounts are too large.")]
    [Text("et", "Arve summad on liiga suured.")]
    public const string InvoiceAmountTooLarge = "invoice.amount-too-large";

    /// <summary>
    /// The kernel's generic <c>record.restore-version</c> was used on a customer; customers are set back with
    /// <c>customer.restore-version</c>, which keeps the customer's version number in step.
    /// </summary>
    [Text("en", "Restore a customer's version with the customer's own command.")]
    [Text("et", "Kliendi versiooni taastamiseks kasuta kliendi enda käsku.")]
    [NextStep("en", "Restore the customer version with the customer's own command.")]
    [NextStep("et", "Taasta kliendi versioon kliendi enda käsuga.")]
    public const string CustomerRestoreThroughCustomerCommand = "customer.restore-through-customer-command";

    /// <summary>Every line amount is zero, so there is nothing to post.</summary>
    [Text("en", "Every line amount is zero, so there is nothing to post.")]
    [Text("et", "Kõigi ridade summa on null, seega pole midagi kinnitada.")]
    public const string InvoiceNothingToPost = "invoice.nothing-to-post";

    /// <summary>The due date is before the document date.</summary>
    [Text("en", "The due date is before the invoice date.")]
    [Text("et", "Maksetähtaeg on enne arve kuupäeva.")]
    public const string InvoiceDueDateBeforeDocumentDate = "invoice.due-date-before-document-date";

    /// <summary>No posted invoice has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no posted invoice[ with the number {no}].")]
    [Text("et", "Kinnitatud arvet[ numbriga {no}] pole.")]
    public const string InvoiceNotFound = "invoice.not-found";

    /// <summary>The invoice has already been credited.</summary>
    [Text("en", "The invoice has already been credited.")]
    [Text("et", "Arvele on juba kreeditarve tehtud.")]
    public const string InvoiceAlreadyCredited = "invoice.already-credited";

    /// <summary>The credit memo's posting date, document date or tax date is before the invoice's.</summary>
    [Text("en", "The credit memo cannot be dated before the invoice.")]
    [Text("et", "Kreeditarve kuupäev ei saa olla enne arvet.")]
    public const string CreditMemoBeforeInvoice = "credit-memo.before-invoice";

    /// <summary>The credit memo's reason is longer than 250 characters (docs/specs/ui-polish.md U14).</summary>
    [Text("en", "The reason can be at most 250 characters long.")]
    [Text("et", "Põhjus võib olla kuni 250 märki pikk.")]
    public const string CreditMemoReasonTooLong = "credit-memo.reason-too-long";

    // --- spec issued-numbers-and-annex-warnings (#409): documents issued elsewhere keep their number ------------------

    /// <summary>
    /// The issued number is already the issued number of an invoice of the company that is not credited, or of a credit
    /// memo (trimmed, case-insensitive; spec issued-numbers-and-annex-warnings IN4, IN5). Field <c>issuedNo</c>, rule
    /// <c>issued-no-unique</c>, args <c>issuedNo</c> (as entered, trimmed) and <c>no</c> (our number of the document that has it).
    /// Suggests crediting the holder only when it is an invoice; a credit memo (also a standalone or reversed one, #423)
    /// holds its number for good, so then there is no suggestion and no next step.
    /// </summary>
    [Text("en", "The issued number {issuedNo} is already used, by {no}.")]
    [Text("et", "Väljastatud number {issuedNo} on juba kasutusel, dokumendil {no}.")]
    [NextStep("en", "If {no} is wrong, credit it first; otherwise this document is already entered.")]
    [NextStep("et", "Kui {no} on vale, tee sellele kõigepealt kreeditarve; muidu on see dokument juba sisestatud.")]
    public const string IssuedNoDuplicate = "sales.issued-no-duplicate";

    /// <summary>
    /// The issued number is one the company's own invoice or credit memo series can draw: the series' prefix followed by
    /// digits only, case-insensitive (spec IN6). Field <c>issuedNo</c>, rule <c>issued-no-not-series</c>, args
    /// <c>issuedNo</c> and <c>series</c> (the series code, e.g. <c>SI</c>).
    /// </summary>
    [Text("en", "{issuedNo} is a number of the company's own series {series}, so it cannot be an issued number.")]
    [Text("et", "{issuedNo} on ettevõtte enda numbriseeria {series} number, seega ei saa see olla väljastatud number.")]
    [NextStep("en", "Leave the issued number empty to issue the document under its own number.")]
    [NextStep("et", "Jäta väljastatud number tühjaks, et dokument väljastataks tema enda numbriga.")]
    public const string IssuedNoSeriesNumber = "sales.issued-no-series-number";

    /// <summary>The issued number is longer than 50 characters after trimming (spec IN3). Field <c>issuedNo</c>, rule <c>max-length</c>, arg <c>max</c>.</summary>
    [Text("en", "The issued number can be at most {max} characters long.")]
    [Text("et", "Väljastatud number võib olla kuni {max} märki pikk.")]
    public const string IssuedNoTooLong = "sales.issued-no-too-long";

    // --- docs/specs/standalone-credit-memos.md (#405): credit memos whose invoice is not in New Day, and their reversal ---

    /// <summary>The credit memo has no lines (standalone credit memo).</summary>
    [Text("en", "The credit memo has no lines.")]
    [Text("et", "Kreeditarvel pole ridu.")]
    public const string CreditMemoNoLines = "credit-memo.no-lines";

    /// <summary>A line of the credit memo is missing (null) (standalone credit memo).</summary>
    [Text("en", "A line of the credit memo is empty.")]
    [Text("et", "Kreeditarve rida on tühi.")]
    public const string CreditMemoLineRequired = "credit-memo.line-required";

    /// <summary>A line has no description (standalone credit memo).</summary>
    [Text("en", "Every line needs a description.")]
    [Text("et", "Igal real peab olema kirjeldus.")]
    public const string CreditMemoDescriptionRequired = "credit-memo.description-required";

    /// <summary>A line's quantity is not greater than zero, is 1 000 000 000 000 or more, or has more than 6 decimals (standalone credit memo).</summary>
    [Text("en", "The quantity must be greater than 0 and less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Kogus peab olema suurem kui 0 ja väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string CreditMemoQuantityInvalid = "credit-memo.quantity-invalid";

    /// <summary>A line's unit price is negative, is 1 000 000 000 000 or more, or has more than 6 decimals (standalone credit memo).</summary>
    [Text("en", "The unit price cannot be negative and must be less than 1 000 000 000 000, with at most 6 decimals.")]
    [Text("et", "Ühikuhind ei tohi olla negatiivne ja peab olema väiksem kui 1 000 000 000 000, kuni 6 komakohaga.")]
    public const string CreditMemoUnitPriceInvalid = "credit-memo.unit-price-invalid";

    /// <summary>The credit memo's amounts (summed or converted to the base currency) are too large for a decimal (standalone credit memo).</summary>
    [Text("en", "The credit memo amounts are too large.")]
    [Text("et", "Kreeditarve summad on liiga suured.")]
    public const string CreditMemoAmountTooLarge = "credit-memo.amount-too-large";

    /// <summary>Every line amount is zero, so there is nothing to post (standalone credit memo).</summary>
    [Text("en", "Every line amount is zero, so there is nothing to post.")]
    [Text("et", "Kõigi ridade summa on null, seega pole midagi kinnitada.")]
    public const string CreditMemoNothingToPost = "credit-memo.nothing-to-post";

    /// <summary>The original invoice number is empty: a credit memo the company issues names the invoice it corrects.</summary>
    [Text("en", "Enter the number of the invoice the credit memo corrects.")]
    [Text("et", "Sisesta arve number, mida kreeditarve parandab.")]
    public const string CreditMemoOriginalInvoiceNoRequired = "credit-memo.original-invoice-no-required";

    /// <summary>The original invoice number is longer than 50 characters after trimming. Arg: <c>max</c>.</summary>
    [Text("en", "The original invoice number can be at most {max} characters long.")]
    [Text("et", "Algse arve number võib olla kuni {max} märki pikk.")]
    public const string CreditMemoOriginalInvoiceNoTooLong = "credit-memo.original-invoice-no-too-long";

    /// <summary>The original invoice date is after the credit memo's document date.</summary>
    [Text("en", "The original invoice cannot be dated after the credit memo.")]
    [Text("et", "Algse arve kuupäev ei saa olla hilisem kui kreeditarve kuupäev.")]
    public const string CreditMemoOriginalInvoiceAfterCreditMemo = "credit-memo.original-invoice-after-credit-memo";

    /// <summary>No posted credit memo has this number. Args: <c>no</c>.</summary>
    [Text("en", "There is no posted credit memo[ with the number {no}].")]
    [Text("et", "Kinnitatud kreeditarvet[ numbriga {no}] pole.")]
    public const string CreditMemoNotFound = "credit-memo.not-found";

    /// <summary>The standalone credit memo has already been reversed.</summary>
    [Text("en", "The credit memo has already been reversed.")]
    [Text("et", "Kreeditarve on juba tühistatud.")]
    public const string CreditMemoAlreadyReversed = "credit-memo.already-reversed";

    /// <summary>
    /// Only a credit memo of an invoice (which credits it in full) can be marked an internal correction; a standalone
    /// credit memo cannot (spec annex-internal-pairs AP16). Field <c>creditMemoNo</c>, rule <c>internal-correction-of-invoice</c>.
    /// Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} is not a credit memo of an invoice in New Day, so it cannot be marked an internal correction.")]
    [Text("et", "{no} ei ole New Day arve kreeditarve, seega ei saa seda märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionStandalone = "credit-memo.internal-correction-standalone";

    /// <summary>
    /// The credit memo or its invoice was issued elsewhere (has an issued number), so the party received it (spec
    /// annex-internal-pairs AP10, AP11). Field <c>creditMemoNo</c>, rule <c>internal-correction-not-issued</c>. Args:
    /// <c>document</c> (our number), <c>issuedNo</c>.
    /// </summary>
    [Text("en", "{document} was issued as {issuedNo}, so the pair cannot be marked an internal correction.")]
    [Text("et", "{document} on väljastatud numbriga {issuedNo}, seega ei saa paari märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionIssuedElsewhere = "credit-memo.internal-correction-issued-elsewhere";

    /// <summary>
    /// The credit memo credits a posted invoice none of whose lines invoice a shipment: only a standalone credit memo, or
    /// the credit memo of an invoice matched to shipments (docs/specs/orders.md OR126), is reversed; any other credit
    /// memo of an invoice is corrected by posting the invoice again.
    /// </summary>
    [Text("en", "The credit memo credits an invoice that invoices no shipment, so it cannot be reversed.")]
    [Text("et", "Kreeditarve krediteerib arvet, mis ei arvelda ühtegi lähetust, seega seda ei saa tühistada.")]
    [NextStep("en", "Post the invoice again if it was credited by mistake.")]
    [NextStep("et", "Kui arve krediteeriti ekslikult, kinnita arve uuesti.")]
    public const string CreditMemoCreditsAnInvoice = "credit-memo.credits-an-invoice";

    /// <summary>
    /// The credit memo is marked an internal correction: reversing it would make its invoice live again while the pair
    /// stays out of the tax return's annex (#194, O2 review M2). Field <c>creditMemoNo</c>, rule
    /// <c>reverse-not-internal-correction</c>. Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} is marked an internal correction, so it cannot be reversed.")]
    [Text("et", "{no} on märgitud sisemiseks parandukseks, seega seda ei saa tühistada.")]
    [NextStep("en", "Take the internal-correction mark off first.")]
    [NextStep("et", "Eemalda kõigepealt sisemise paranduse märge.")]
    public const string CreditMemoMarkedInternalCorrection = "credit-memo.marked-internal-correction";

    /// <summary>
    /// The credit memo was reversed, so its invoice is live again and the pair is no correction (#194, O2 review M2).
    /// Field <c>creditMemoNo</c>, rule <c>internal-correction-not-reversed</c>. Args: <c>no</c>.
    /// </summary>
    [Text("en", "{no} was reversed, so it cannot be marked an internal correction.")]
    [Text("et", "{no} on tühistatud, seega ei saa seda märkida sisemiseks parandukseks.")]
    public const string InternalCorrectionMemoReversed = "internal-correction.memo-reversed";

    /// <summary>The reversal's posting date is before the credit memo's.</summary>
    [Text("en", "The reversal cannot be dated before the credit memo.")]
    [Text("et", "Tühistamise kuupäev ei saa olla enne kreeditarvet.")]
    public const string CreditMemoReverseBeforeCreditMemo = "credit-memo.reverse-before-credit-memo";

    // --- spec slice-4/parties (#248): contact details, number formats, blocked, duplicate warnings -------------------

    /// <summary>The e-mail address is not one address of the form name@domain.tld (decision 2, rule <c>email-format</c>).</summary>
    [Text("en", "The e-mail address is not valid.")]
    [Text("et", "E-posti aadress ei sobi.")]
    [NextStep("en", "Enter one address, like name@example.com.")]
    [NextStep("et", "Sisesta üks aadress, näiteks nimi@example.com.")]
    public const string CustomerInvalidEmail = "customer.invalid-email";

    /// <summary>The phone number has other characters than digits, spaces and + ( ) - . /, fewer than 5 digits or more than 30 characters (rule <c>phone-format</c>).</summary>
    [Text("en", "The phone number is not valid.")]
    [Text("et", "Telefoninumber ei sobi.")]
    [NextStep("en", "Enter digits, spaces and + ( ) - . / only, like +372 5123 4567.")]
    [NextStep("et", "Sisesta ainult numbrid, tühikud ja + ( ) - . /, näiteks +372 5123 4567.")]
    public const string CustomerInvalidPhone = "customer.invalid-phone";

    /// <summary>The country is not a code of ISO 3166-1 alpha-2 (rule <c>iso-3166-alpha-2</c>); arg <c>instead</c> is the code that is meant, when known (#903).</summary>
    [Text("en", "The country must be a two-letter code of ISO 3166.")]
    [Text("et", "Riik peab olema ISO 3166 kahetäheline kood.")]
    [NextStep("en", "Enter the country's two-letter code[: {instead}].")]
    [NextStep("et", "Sisesta riigi kahetäheline kood[: {instead}].")]
    public const string CustomerInvalidCountryCode = "customer.invalid-country-code";

    /// <summary>The language is not two letters (ISO 639-1, rule <c>iso-639-1</c>).</summary>
    [Text("en", "The language code must be two letters, like en.")]
    [Text("et", "Keelekood peab olema kaks tähte, näiteks en.")]
    [NextStep("en", "Enter the two-letter language code.")]
    [NextStep("et", "Sisesta kahetäheline keelekood.")]
    public const string CustomerInvalidLanguageCode = "customer.invalid-language-code";

    /// <summary>The registration number has no digit, or other characters than letters, digits, spaces and . - / (rule <c>number-shape</c>).</summary>
    [Text("en", "This is not a registration number.")]
    [Text("et", "See ei ole registrikood.")]
    [NextStep("en", "Enter the registration number from the business register.")]
    [NextStep("et", "Sisesta registrikood äriregistrist.")]
    public const string CustomerInvalidRegistrationNumber = "customer.invalid-registration-number";

    /// <summary>The VAT number has no digit, or other characters than letters, digits, spaces and . - / (rule <c>number-shape</c>).</summary>
    [Text("en", "This is not a VAT number.")]
    [Text("et", "See ei ole KMKR number.")]
    [NextStep("en", "Enter the VAT number as the tax authority issued it, with its country prefix.")]
    [NextStep("et", "Sisesta KMKR number nii, nagu maksuamet selle andis, koos riigi eesliitega.")]
    public const string CustomerInvalidVatNumber = "customer.invalid-vat-number";

    /// <summary>
    /// The customer is blocked: no new invoices (decision 5, rule <c>customer-not-blocked</c>, field <c>customerId</c>). Credit memos and
    /// payments are not refused.
    /// </summary>
    [Text("en", "The customer is blocked.")]
    [Text("et", "Klient on blokeeritud.")]
    [NextStep("en", "Unblock the customer if new invoices are allowed again.")]
    [NextStep("et", "Eemalda kliendilt blokeering, kui uued arved on jälle lubatud.")]
    public const string CustomerBlocked = "customer.blocked";

    /// <summary>
    /// A warning, not a refusal (decision 4): another customer has the same registration number. Args: <c>number</c> (the
    /// other customer's number, left out when it has none) and <c>customerId</c>; no name (review of #248).
    /// </summary>
    [Text("en", "Another customer[ ({number})] already has this registration number.")]
    [Text("et", "Selle registrikoodiga klient on juba olemas[: {number}].")]
    [NextStep("en", "Check that this is not the same customer.")]
    [NextStep("et", "Kontrolli, et see pole sama klient.")]
    public const string CustomerDuplicateRegistrationNumber = "customer.duplicate-registration-number";

    /// <summary>A warning, not a refusal (decision 4): another customer has the same VAT number. Args as for the registration number.</summary>
    [Text("en", "Another customer[ ({number})] already has this VAT number.")]
    [Text("et", "Selle KMKR numbriga klient on juba olemas[: {number}].")]
    [NextStep("en", "Check that this is not the same customer.")]
    [NextStep("et", "Kontrolli, et see pole sama klient.")]
    public const string CustomerDuplicateVatNumber = "customer.duplicate-vat-number";

    /// <summary>
    /// The registration number is longer than 50 characters after trimming (spec slice-4/parties decision 3, review of
    /// #248): no register issues longer ones, and the number feeds the duplicate check. Rule <c>max-length</c>, arg <c>max</c>.
    /// </summary>
    [Text("en", "The registration number can be at most {max} characters long.")]
    [Text("et", "Registrikood võib olla kuni {max} märki pikk.")]
    [NextStep("en", "Enter the registration number without extra text.")]
    [NextStep("et", "Sisesta registrikood ilma lisatekstita.")]
    public const string CustomerRegistrationNumberTooLong = "customer.registration-number-too-long";

    /// <summary>The VAT number is longer than 50 characters after trimming. Rule <c>max-length</c>, arg <c>max</c>.</summary>
    [Text("en", "The VAT number can be at most {max} characters long.")]
    [Text("et", "KMKR number võib olla kuni {max} märki pikk.")]
    [NextStep("en", "Enter the VAT number without extra text.")]
    [NextStep("et", "Sisesta KMKR number ilma lisatekstita.")]
    public const string CustomerVatNumberTooLong = "customer.vat-number-too-long";

    /// <summary>
    /// An agent, a plugin or the system tried to unblock the customer (<c>blocked</c> from true to false); only a person may
    /// (review of #248). Field <c>blocked</c>, rule <c>person-required</c>, no suggestion: only a person can resolve it.
    /// </summary>
    [Text("en", "Only a person can unblock the customer.")]
    [Text("et", "Blokeeringu saab kliendilt eemaldada ainult inimene.")]
    [NextStep("en", "Ask a person to review the customer and unblock it.")]
    [NextStep("et", "Palu inimesel klient üle vaadata ja blokeering eemaldada.")]
    public const string CustomerUnblockNeedsPerson = "customer.unblock-needs-person";

    /// <summary>A line names a shipment, but no module matches invoices to shipments (docs/specs/orders.md OR128).</summary>
    [Text("en", "Invoice lines cannot be matched to shipments here.")]
    [Text("et", "Arve ridu ei saa siin lähetustega siduda.")]
    [NextStep("en", "Leave out the shipment, or credit the invoice that was matched to it.")]
    [NextStep("et", "Jäta lähetus välja või krediteeri sellega seotud arve.")]
    public const string ShipmentMatchingUnavailable = "sales.shipment-matching-unavailable";

    /// <summary>
    /// A partial credit memo credits more of an invoice line than is not yet credited (docs/specs/orders.md decision 8, S4);
    /// the lines of one credit memo add up. Field <c>lines[i].quantity</c> (or <c>lines</c> when nothing is left), arg
    /// <c>notCredited</c>.
    /// </summary>
    [Text("en", "Only {notCredited} of the invoice line is not yet credited.")]
    [Text("et", "Arvereast on krediteerimata ainult {notCredited}.")]
    [NextStep("en", "Credit at most what is not yet credited.")]
    [NextStep("et", "Krediteeri kuni krediteerimata kogus.")]
    public const string CreditMemoOverCredited = "sales-credit-memo.over-credited";

    /// <summary>A partial credit memo names a line the invoice does not have. Field <c>lines[i].invoiceLineNo</c>, arg <c>line</c>.</summary>
    [Text("en", "The invoice has no line {line}.")]
    [Text("et", "Arvel pole rida {line}.")]
    public const string CreditMemoLineNotFound = "sales-credit-memo.line-not-found";

    /// <summary>
    /// A partial credit memo line names a return receipt, but its invoice line invoices no shipment (docs/specs/orders.md
    /// S4). Field <c>lines[i].returnReceiptNo</c>.
    /// </summary>
    [Text("en", "Only a line that invoiced a shipment can name a customer return.")]
    [Text("et", "Kliendi tagastust saab märkida ainult lähetusega seotud arvereal.")]
    [NextStep("en", "Leave the return out of the line.")]
    [NextStep("et", "Jäta tagastus realt välja.")]
    public const string CreditMemoReturnNotMatched = "sales-credit-memo.return-not-matched";

    /// <summary>
    /// A line's person text is not acceptable (spec invoice-line-person-names decision 9), on <c>sales.post-invoice</c> and
    /// <c>sales.post-standalone-credit-memo</c>. Field <c>lines[i].personText.subjectKind</c> (rule <c>person-kind-valid</c>),
    /// <c>.subjectId</c> (<c>person-subject-set</c> or <c>person-subject-known</c>) or <c>.text</c> (<c>person-text-set</c>).
    /// </summary>
    [Text("en", "The person's line text needs a known subject and a text.")]
    [Text("et", "Isikuga reatekstil peavad olema teadaolev andmesubjekt ja tekst.")]
    public const string PersonTextInvalid = "sales.person-text-invalid";

    /// <summary>The company has no such invoice draft. Field <c>draftId</c>, rule <c>draft-exists</c>.</summary>
    [Text("en", "The invoice draft does not exist.")]
    [Text("et", "Arve mustandit ei ole olemas.")]
    public const string InvoiceDraftNotFound = "sales.invoice-draft-not-found";

    /// <summary>
    /// The invoice draft was posted or discarded. Field <c>draftId</c>, rule <c>draft-open</c>, args <c>status</c> and, when
    /// posted, <c>invoiceNo</c>.
    /// </summary>
    [Text("en", "The draft is closed[: it was posted as {invoiceNo}].")]
    [Text("et", "Mustand on suletud[: see on kinnitatud arvena {invoiceNo}].")]
    [NextStep("en", "Save a new draft if you need one.")]
    [NextStep("et", "Vajadusel salvesta uus mustand.")]
    public const string InvoiceDraftClosed = "sales.invoice-draft-closed";

    /// <summary>A command names a draft without its version. Field <c>draftVersion</c>, rule <c>draft-version-given</c>.</summary>
    [Text("en", "Name the version of the draft you worked on.")]
    [Text("et", "Nimeta mustandi versioon, millega töötasid.")]
    public const string InvoiceDraftVersionRequired = "sales.invoice-draft-version-required";

    /// <summary>The draft changed since the caller read it. Field <c>draftVersion</c>, rule <c>draft-version-current</c>, arg <c>version</c>.</summary>
    [Text("en", "The draft is at version {version}; reload it and try again.")]
    [Text("et", "Mustand on versioonis {version}; laadi see uuesti ja proovi uuesti.")]
    public const string InvoiceDraftVersionConflict = "sales.invoice-draft-version-conflict";
}
