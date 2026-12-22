using NewDay.Kernel;
namespace NewDay.Modules.Banking;

/// <summary>
/// The stable error codes of the bank module (spec docs/specs/slice-3/bank.md). Never rename or reuse a shipped code.
/// Bank handlers also pass on finance's <c>account.*</c> and <c>currency.*</c>, payments' <c>payment.not-found</c>, and
/// the kernel's codes.
/// </summary>
public static class BankErrors
{
    /// <summary>A bank account code is blank or not upper-case letters, digits and hyphens.</summary>
    [Text("en", "The bank account code must be upper-case letters, digits and hyphens.")]
    [Text("et", "Pangakonto kood peab koosnema suurtähtedest, numbritest ja sidekriipsudest.")]
    public const string AccountCodeInvalid = "bank-account.code-invalid";

    /// <summary>A bank account with this code already exists.</summary>
    [Text("en", "A bank account with this code already exists.")]
    [Text("et", "Selle koodiga pangakonto on juba olemas.")]
    [NextStep("en", "Change the existing bank account instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat pangakontot.")]
    public const string AccountExists = "bank-account.exists";

    /// <summary>No bank account has this code (or, for an upload, this IBAN).</summary>
    [Text("en", "The bank account does not exist.")]
    [Text("et", "Sellist pangakontot pole.")]
    [NextStep("en", "Create the bank account first.")]
    [NextStep("et", "Loo kõigepealt pangakonto.")]
    public const string AccountNotFound = "bank-account.not-found";

    /// <summary>The bank account's name is blank.</summary>
    [Text("en", "The bank account needs a name.")]
    [Text("et", "Pangakontol peab olema nimi.")]
    public const string AccountNameRequired = "bank-account.name-required";

    /// <summary>The IBAN is malformed or its check digits are wrong.</summary>
    [Text("en", "The IBAN is not valid.")]
    [Text("et", "IBAN ei sobi.")]
    public const string AccountIbanInvalid = "bank-account.iban-invalid";

    /// <summary>The BIC is not 8 or 11 characters of the ISO 9362 form.</summary>
    [Text("en", "The BIC is not valid.")]
    [Text("et", "BIC ei sobi.")]
    public const string AccountBicInvalid = "bank-account.bic-invalid";

    /// <summary>Another bank account of the company has this IBAN.</summary>
    [Text("en", "Another bank account of the company has this IBAN.")]
    [Text("et", "Ettevõtte teisel pangakontol on juba see IBAN.")]
    public const string AccountIbanInUse = "bank-account.iban-in-use";

    /// <summary>The command expected another version of the bank account.</summary>
    [Text("en", "The bank account was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Pangakontot on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string AccountVersionConflict = "bank-account.version-conflict";

    /// <summary>The kernel's generic <c>record.restore-version</c> was used on a bank account or its IBAN index; change it with <c>bank-account.update</c>.</summary>
    [Text("en", "A bank account cannot be restored to an earlier version.")]
    [Text("et", "Pangakontot ei saa varasemale versioonile taastada.")]
    [NextStep("en", "Change the bank account instead.")]
    [NextStep("et", "Muuda hoopis pangakontot.")]
    public const string AccountRestoreNotSupported = "bank-account.restore-not-supported";

    /// <summary>An agent or plugin tried to create or change a company bank account (spec seller-master-data decision 12). Rule <c>person-required</c>.</summary>
    [Text("en", "Only a person can create or change a company bank account.")]
    [Text("et", "Ettevõtte pangakontot saab luua või muuta ainult inimene.")]
    public const string AccountNeedsPerson = "bank-account.needs-person";

    /// <summary>The bank account is blocked.</summary>
    [Text("en", "The bank account is blocked.")]
    [Text("et", "Pangakonto on blokeeritud.")]
    [NextStep("en", "Unblock the bank account first.")]
    [NextStep("et", "Eemalda kõigepealt pangakontolt blokeering.")]
    public const string AccountBlocked = "bank-account.blocked";

    /// <summary>The statement is for another IBAN than the bank account's.</summary>
    [Text("en", "The statement is for another IBAN than the bank account's.")]
    [Text("et", "Väljavõte on teise IBAN-i kohta kui pangakonto oma.")]
    public const string StatementIbanMismatch = "bank-statement.iban-mismatch";

    /// <summary>The statement is in another currency than the bank account's.</summary>
    [Text("en", "The statement is in another currency than the bank account.")]
    [Text("et", "Väljavõte on teises valuutas kui pangakonto.")]
    public const string StatementCurrencyMismatch = "bank-statement.currency-mismatch";

    /// <summary>Opening balance plus the lines is not the closing balance.</summary>
    [Text("en", "The opening balance plus the lines is not the closing balance.")]
    [Text("et", "Algsaldo koos ridadega ei võrdu lõppsaldoga.")]
    public const string StatementUnbalanced = "bank-statement.unbalanced";

    /// <summary>A statement with this id was already imported for the bank account.</summary>
    [Text("en", "This statement was already imported for the bank account.")]
    [Text("et", "See väljavõte on pangakontole juba imporditud.")]
    [NextStep("en", "Open the statement already imported.")]
    [NextStep("et", "Ava juba imporditud väljavõte.")]
    public const string StatementDuplicate = "bank-statement.duplicate";

    /// <summary>A statement with the same content (<see cref="BankStatementHash"/>) was already imported for the bank account under another id; reported on <c>statementId</c>.</summary>
    [Text("en", "A statement with the same content was already imported for the bank account.")]
    [Text("et", "Sama sisuga väljavõte on pangakontole juba imporditud.")]
    [NextStep("en", "Open the statement already imported.")]
    [NextStep("et", "Ava juba imporditud väljavõte.")]
    public const string StatementDuplicateFile = "bank-statement.duplicate-file";

    /// <summary>The statement id is blank.</summary>
    [Text("en", "The statement needs an id.")]
    [Text("et", "Väljavõttel peab olema tunnus.")]
    public const string StatementIdRequired = "bank-statement.id-required";

    /// <summary>The statement's from date is after its to date.</summary>
    [Text("en", "The statement's start date is after its end date.")]
    [Text("et", "Väljavõtte alguskuupäev on pärast lõppkuupäeva.")]
    public const string StatementDatesInvalid = "bank-statement.dates-invalid";

    /// <summary>A line is booked outside the statement's dates.</summary>
    [Text("en", "A line is booked outside the statement's dates.")]
    [Text("et", "Rida on kirjendatud väljaspool väljavõtte kuupäevi.")]
    public const string StatementLineOutsidePeriod = "bank-statement.line-outside-period";

    /// <summary>A line's amount is zero or has more decimals than the currency.</summary>
    [Text("en", "A line's amount is zero or has more decimals than the currency allows.")]
    [Text("et", "Rea summa on null või sellel on rohkem komakohti, kui valuuta lubab.")]
    public const string StatementAmountInvalid = "bank-statement.amount-invalid";

    /// <summary>
    /// A statement imported in one command has more than <see cref="BankStatementParts.MaxLines"/> lines (spec bank.md
    /// decision 28, #787), or a file handed on from the inbox has more lines in total. The import's suggestion states the
    /// splitting rule; the upload (<c>POST /bank/statements</c>) splits a file into parts <c>{statement id}~{j}</c>.
    /// </summary>
    [Text("en", "Statement has too many lines.")]
    [Text("et", "Väljavõttel on liiga palju ridu.")]
    [NextStep("en", "Upload the file on the bank statement upload, which imports it in parts of at most 500 lines.")]
    [NextStep("et", "Laadi fail üles pangaväljavõtte üleslaadimisega, mis impordib selle kuni 500-realiste osadena.")]
    public const string StatementTooManyLines = "bank-statement.too-many-lines";

    /// <summary>No statement with this id was imported for the bank account.</summary>
    [Text("en", "The statement does not exist.")]
    [Text("et", "Sellist väljavõtet pole.")]
    public const string StatementNotFound = "bank-statement.not-found";

    /// <summary>The statement is already void.</summary>
    [Text("en", "The statement is already void.")]
    [Text("et", "Väljavõte on juba tühistatud.")]
    public const string StatementAlreadyVoid = "bank-statement.already-void";

    /// <summary>The statement has matched entries; unmatch them first.</summary>
    [Text("en", "The statement has matched entries.")]
    [Text("et", "Väljavõttel on sobitatud kandeid.")]
    [NextStep("en", "Unmatch its entries first.")]
    [NextStep("et", "Tühista kõigepealt kannete sobitamine.")]
    public const string StatementHasMatchedEntries = "bank-statement.has-matched-entries";

    /// <summary>A reason is required.</summary>
    [Text("en", "A reason is required.")]
    [Text("et", "Põhjus on kohustuslik.")]
    public const string StatementReasonRequired = "bank-statement.reason-required";

    /// <summary>No bank entry has this id.</summary>
    [Text("en", "The bank entry does not exist.")]
    [Text("et", "Sellist pangakannet pole.")]
    public const string EntryNotFound = "bank-entry.not-found";

    /// <summary>The entry is matched, posted to an account, a duplicate or void.</summary>
    [Text("en", "The bank entry is already matched or posted, a duplicate or void.")]
    [Text("et", "Pangakanne on juba sobitatud või kirjendatud, topelt või tühistatud.")]
    [NextStep("en", "Open the bank entry to see what became of it.")]
    [NextStep("et", "Ava pangakanne, et näha, mis sellega juhtus.")]
    public const string EntryNotOpen = "bank-entry.not-open";

    /// <summary>The entry is not matched.</summary>
    [Text("en", "The bank entry is not matched.")]
    [Text("et", "Pangakanne pole sobitatud.")]
    public const string EntryNotMatched = "bank-entry.not-matched";

    /// <summary>Money in recorded as a payment made, or money out as a payment received.</summary>
    [Text("en", "Money in cannot be a payment made, nor money out a payment received.")]
    [Text("et", "Laekumine ei saa olla tehtud makse ega väljamakse saadud makse.")]
    public const string EntryDirectionMismatch = "bank-entry.direction-mismatch";

    /// <summary>The payment's amount is not the entry's.</summary>
    [Text("en", "The payment's amount is not the bank entry's.")]
    [Text("et", "Makse summa ei ole sama mis pangakande oma.")]
    public const string EntryAmountMismatch = "bank-entry.amount-mismatch";

    /// <summary>The payment's or the posting's currency is not the entry's.</summary>
    [Text("en", "The currency is not the bank entry's.")]
    [Text("et", "Valuuta ei ole sama mis pangakande oma.")]
    public const string EntryCurrencyMismatch = "bank-entry.currency-mismatch";

    /// <summary>
    /// A payment gives an amount in the account currency (<c>bankAmount</c>, the base currency) but its bank account is in
    /// another currency (spec fx-payments-write-off, review of #372).
    /// </summary>
    [Text("en", "The amount in the account currency is for a base-currency bank account; bank account {bankAccount} is in {currency}.")]
    [Text("et", "Summa konto valuutas on põhivaluutas pangakonto jaoks; pangakonto {bankAccount} on valuutas {currency}.")]
    [NextStep("en", "Leave the amount in the account currency empty: the payment converts at the rate table, or record it in the account's currency.")]
    [NextStep("et", "Jäta summa konto valuutas tühjaks: makse arvestatakse kursitabeli järgi, või registreeri see konto valuutas.")]
    public const string AccountNotBaseCurrency = "bank-account.not-base-currency";

    /// <summary>The payment's posting date is not the entry's booking date.</summary>
    [Text("en", "The payment's posting date is not the bank entry's booking date.")]
    [Text("et", "Makse kande kuupäev ei ole pangakande kirjendamise kuupäev.")]
    public const string EntryDateMismatch = "bank-entry.date-mismatch";

    /// <summary>The payment's bank G/L account is not the bank account's.</summary>
    [Text("en", "The payment's bank account in the ledger is not this bank account's.")]
    [Text("et", "Makse pearaamatu pangakonto ei ole selle pangakonto oma.")]
    public const string EntryAccountMismatch = "bank-entry.account-mismatch";

    /// <summary>The payment is already matched to another entry.</summary>
    [Text("en", "The payment is already matched to another bank entry.")]
    [Text("et", "Makse on juba sobitatud teise pangakandega.")]
    [NextStep("en", "Unmatch the other bank entry first.")]
    [NextStep("et", "Tühista kõigepealt teise pangakande sobitamine.")]
    public const string EntryPaymentAlreadyMatched = "bank-entry.payment-already-matched";

    /// <summary>The payment was reversed.</summary>
    [Text("en", "The payment was reversed.")]
    [Text("et", "Makse on tühistatud.")]
    public const string EntryPaymentReversed = "bank-entry.payment-reversed";

    /// <summary>
    /// Someone other than a person signed in now creates or regenerates a payment file: the kernel's refusal of
    /// <c>payment-file.create</c> and <c>payment-file.regenerate</c> (<see cref="RequiresSignedInPersonAttribute"/>, #859).
    /// No field, rule <c>payment-file-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can create or regenerate a payment file.")]
    [Text("et", "Maksefaili saab luua või uuesti koostada ainult sisse loginud inimene.")]
    public const string FileNeedsPerson = "payment-file.needs-person";

    /// <summary>A payment file with this id already exists.</summary>
    [Text("en", "A payment file with this id already exists.")]
    [Text("et", "Selle tunnusega maksefail on juba olemas.")]
    public const string FileExists = "payment-file.exists";

    /// <summary>No payment file has this id.</summary>
    [Text("en", "The payment file does not exist.")]
    [Text("et", "Sellist maksefaili pole.")]
    public const string FileNotFound = "payment-file.not-found";

    /// <summary>The file names no payments.</summary>
    [Text("en", "The payment file needs at least one payment.")]
    [Text("et", "Maksefailis peab olema vähemalt üks makse.")]
    public const string FileNoLines = "payment-file.no-lines";

    /// <summary>The same payment is named twice.</summary>
    [Text("en", "The same payment appears twice.")]
    [Text("et", "Sama makse esineb kaks korda.")]
    public const string FileDuplicatePayment = "payment-file.duplicate-payment";

    /// <summary>The payment is not a payment made.</summary>
    [Text("en", "The payment is not a payment made.")]
    [Text("et", "See makse ei ole tehtud makse.")]
    public const string FileNotAPaymentMade = "payment-file.not-a-payment-made";

    /// <summary>The payment is a payment made to a customer (a refund, spec docs/specs/refunds.md RF47): payment files pay vendors only.</summary>
    [Text("en", "Only payments made to vendors can go in a payment file.")]
    [Text("et", "Maksefaili saab panna ainult hankijatele tehtud makseid.")]
    public const string FileNotAVendorPayment = "payment-file.not-a-vendor-payment";

    /// <summary>The payment was reversed.</summary>
    [Text("en", "The payment was reversed.")]
    [Text("et", "Makse on tühistatud.")]
    public const string FilePaymentReversed = "payment-file.payment-reversed";

    /// <summary>The payment was made from another G/L account than the bank account's.</summary>
    [Text("en", "The payment was made from another account than the bank account's.")]
    [Text("et", "Makse tehti teiselt kontolt kui pangakonto oma.")]
    public const string FileBankAccountMismatch = "payment-file.bank-account-mismatch";

    /// <summary>The payment's currency is not the bank account's.</summary>
    [Text("en", "The payment's currency is not the bank account's.")]
    [Text("et", "Makse valuuta ei ole pangakonto valuuta.")]
    public const string FileCurrencyMismatch = "payment-file.currency-mismatch";

    /// <summary>The payment's posting date is not the execution date.</summary>
    [Text("en", "The payment's posting date is not the execution date.")]
    [Text("et", "Makse kande kuupäev ei ole täitmise kuupäev.")]
    public const string FileDateMismatch = "payment-file.date-mismatch";

    /// <summary>The payment is in a file that is not cancelled (also refuses <c>payment.reverse</c> of a payment in an unsent file).</summary>
    [Text("en", "The payment is already in a payment file.")]
    [Text("et", "Makse on juba maksefailis.")]
    [NextStep("en", "Cancel that payment file first.")]
    [NextStep("et", "Tühista kõigepealt see maksefail.")]
    public const string FilePaymentInFile = "payment-file.payment-in-file";

    /// <summary>The IBAN is not one of the vendor's bank accounts in effect (a pending one never is).</summary>
    [Text("en", "The IBAN is not one of the vendor's confirmed bank accounts.")]
    [Text("et", "See IBAN ei ole hankija kinnitatud pangakonto.")]
    [NextStep("en", "Confirm the vendor's bank account change first.")]
    [NextStep("et", "Kinnita kõigepealt hankija pangakonto muudatus.")]
    public const string FileIbanNotConfirmed = "payment-file.iban-not-confirmed";

    /// <summary>The vendor has several bank accounts in effect; name the IBAN.</summary>
    [Text("en", "The vendor has several bank accounts; choose the IBAN.")]
    [Text("et", "Hankijal on mitu pangakontot; vali IBAN.")]
    public const string FileIbanRequired = "payment-file.iban-required";

    /// <summary>The vendor has no bank account in effect.</summary>
    [Text("en", "The vendor has no confirmed bank account.")]
    [Text("et", "Hankijal pole kinnitatud pangakontot.")]
    [NextStep("en", "Ask for the vendor's bank account and confirm it first.")]
    [NextStep("et", "Lisa hankija pangakonto ja kinnita see kõigepealt.")]
    public const string FileVendorHasNoBankAccount = "payment-file.vendor-has-no-bank-account";

    /// <summary>A reason is required.</summary>
    [Text("en", "A reason is required.")]
    [Text("et", "Põhjus on kohustuslik.")]
    public const string FileReasonRequired = "payment-file.reason-required";

    /// <summary>The payment's structured reference is longer than ISO 20022 allows (35 characters); it is never cut.</summary>
    [Text("en", "The payment's reference is longer than 35 characters.")]
    [Text("et", "Makse viitenumber on pikem kui 35 märki.")]
    public const string FileReferenceTooLong = "payment-file.reference-too-long";

    /// <summary>The file was cancelled.</summary>
    [Text("en", "The payment file was cancelled.")]
    [Text("et", "Maksefail on tühistatud.")]
    public const string FileCancelled = "payment-file.cancelled";

    /// <summary>The file was already sent.</summary>
    [Text("en", "The payment file was already sent.")]
    [Text("et", "Maksefail on juba saadetud.")]
    public const string FileAlreadySent = "payment-file.already-sent";

    /// <summary>
    /// Someone other than a person signed in now confirms a bank import (spec inbox-hand-on IN72): the kernel's refusal of
    /// <c>bank-import.confirm</c> (<see cref="RequiresSignedInPersonAttribute"/>, #859). Field <c>proposalId</c>, rule
    /// <c>import-confirmed-by-person</c>, no args.
    /// </summary>
    [Text("en", "Only a person who is signed in can confirm a bank statement import.")]
    [Text("et", "Pangaväljavõtte importi saab kinnitada ainult sisse loginud inimene.")]
    public const string ImportNeedsPerson = "bank-import.needs-person";

    /// <summary>No pending bank import has this id.</summary>
    [Text("en", "The bank statement import does not exist.")]
    [Text("et", "Sellist pangaväljavõtte importi pole.")]
    public const string ImportNotFound = "bank-import.not-found";

    /// <summary>The bank import was confirmed or rejected already.</summary>
    [Text("en", "The bank statement import was confirmed or rejected already.")]
    [Text("et", "Pangaväljavõtte import on juba kinnitatud või tagasi lükatud.")]
    public const string ImportNotPending = "bank-import.not-pending";

    /// <summary>The inbox item has a bank import already.</summary>
    [Text("en", "This file has a bank statement import already.")]
    [Text("et", "Sellel failil on pangaväljavõtte import juba olemas.")]
    public const string ImportExists = "bank-import.exists";

    /// <summary>The proposal has no statement.</summary>
    [Text("en", "The file has no bank statement to import.")]
    [Text("et", "Failis pole imporditavat pangaväljavõtet.")]
    public const string ImportEmpty = "bank-import.empty";

    /// <summary>Rejecting a bank import needs a reason.</summary>
    [Text("en", "Give a reason.")]
    [Text("et", "Lisa põhjus.")]
    public const string ImportReasonRequired = "bank-import.reason-required";

    // --- spec bank-web (#370): posting an entry to G/L accounts, its reversal, proposals and the close warning ---

    /// <summary>A posting of a bank entry has no lines.</summary>
    [Text("en", "Give at least one line to post the bank entry to.")]
    [Text("et", "Lisa vähemalt üks rida, kuhu pangakanne kirjendada.")]
    public const string EntryNoLines = "bank-entry.no-lines";

    /// <summary>The lines' amounts do not sum to the entry's amount (args <c>expected</c>, <c>actual</c>).</summary>
    [Text("en", "The lines must add up to the bank entry's amount.")]
    [Text("et", "Ridade summa peab võrduma pangakande summaga.")]
    public const string EntrySplitUnbalanced = "bank-entry.split-unbalanced";

    /// <summary>A posting of several lines has a line without an amount.</summary>
    [Text("en", "With several lines every line needs an amount.")]
    [Text("et", "Mitme rea puhul on igal real summa kohustuslik.")]
    public const string EntryLineAmountRequired = "bank-entry.line-amount-required";

    /// <summary>A line's amount is zero or has more decimals than the currency.</summary>
    [Text("en", "A line's amount must not be zero and must fit the currency's decimals.")]
    [Text("et", "Rea summa ei tohi olla null ja peab sobima valuuta komakohtadega.")]
    public const string EntryLineAmountInvalid = "bank-entry.line-amount-invalid";

    /// <summary>A line names a receivables, payables or VAT account of the setup (arg <c>account</c>).</summary>
    [Text("en", "Receivables, payables and VAT accounts take only documents' and payments' lines.")]
    [Text("et", "Nõuete, võlgade ja käibemaksu kontodele kirjendavad ainult dokumendid ja maksed.")]
    [NextStep("en", "Record the payment for the customer or vendor, or give the line a tax category.")]
    [NextStep("et", "Registreeri makse kliendile või hankijale või anna reale maksukategooria.")]
    public const string EntryControlAccount = "bank-entry.control-account";

    /// <summary>Both a customer and a vendor were given.</summary>
    [Text("en", "Name either a customer or a vendor, not both.")]
    [Text("et", "Märgi kas klient või hankija, mitte mõlemad.")]
    public const string EntryOneParty = "bank-entry.one-party";

    /// <summary>The entry is not posted to an account.</summary>
    [Text("en", "The bank entry is not posted to an account.")]
    [Text("et", "Pangakanne pole kontole kirjendatud.")]
    public const string EntryNotPosted = "bank-entry.not-posted";

    /// <summary>The reversal is dated before the posting.</summary>
    [Text("en", "The reversal cannot be dated before the posting.")]
    [Text("et", "Tühistus ei saa olla varasema kuupäevaga kui kirjendus.")]
    public const string EntryReversalBeforePosting = "bank-entry.reversal-before-posting";

    /// <summary>The entry has no proposal to reject.</summary>
    [Text("en", "The bank entry has no proposal.")]
    [Text("et", "Pangakandel pole ettepanekut.")]
    public const string EntryNoProposal = "bank-entry.no-proposal";

    /// <summary>A period-close warning: a bank account has entries in the period that are neither matched nor posted (args <c>bankAccount</c>, <c>count</c>, <c>firstDate</c>).</summary>
    [Text("en", "Bank entries of the period are not matched or posted.")]
    [Text("et", "Perioodi pangakanded on sobitamata või kirjendamata.")]
    [NextStep("en", "Match the entries to payments or post them to accounts.")]
    [NextStep("et", "Sobita kanded maksetega või kirjenda need kontodele.")]
    public const string EntryNotCleared = "bank-entry.not-cleared";

    /// <summary>A line names the G/L account of the entry's own bank account (spec bank-web BW10a, arg <c>account</c>).</summary>
    [Text("en", "A line cannot post to the bank account's own G/L account.")]
    [Text("et", "Rida ei saa kirjendada pangakonto enda pearaamatu kontole.")]
    [NextStep("en", "Pick the account the money was for; for a transfer, the other bank account's G/L account.")]
    [NextStep("et", "Vali konto, mille eest raha liikus; ülekande puhul teise pangakonto pearaamatu konto.")]
    public const string EntryOwnBankAccount = "bank-entry.own-bank-account";

    /// <summary>A line's description is longer than a posting takes (arg <c>max</c>).</summary>
    [Text("en", "A line's description is too long.")]
    [Text("et", "Rea selgitus on liiga pikk.")]
    [NextStep("en", "Shorten the description to at most {max} characters.")]
    [NextStep("et", "Lühenda selgitust kuni {max} märgini.")]
    public const string EntryDescriptionTooLong = "bank-entry.description-too-long";

    /// <summary>The vendor document number is longer than a posting takes (arg <c>max</c>).</summary>
    [Text("en", "The vendor document number is too long.")]
    [Text("et", "Hankija dokumendi number on liiga pikk.")]
    [NextStep("en", "Give the vendor's invoice number in at most {max} characters.")]
    [NextStep("et", "Sisesta hankija arve number kuni {max} märgiga.")]
    public const string EntryVendorDocumentNoTooLong = "bank-entry.vendor-document-no-too-long";

    /// <summary>
    /// A match given to <c>bank-entry.propose</c> does not fit the entry (docs/specs/bank-entry-rules.md, checks 1 and 3–6).
    /// Arg <c>problem</c>: the check's text.
    /// </summary>
    [Text("en", "The proposal does not fit the entry: {problem}")]
    [Text("et", "Ettepanek ei sobi kandega: {problem}")]
    public const string ProposalInvalid = "bank-entry.proposal-invalid";

    /// <summary>A proposed application names no open item of the company (args <c>application</c>, and <c>document</c> when it may be echoed).</summary>
    [Text("en", "{application}[ ({document})] is not an open item of this company.")]
    [Text("et", "{application}[ ({document})] ei ole selle ettevõtte avatud kirje.")]
    public const string ProposalDocumentNotOpen = "bank-entry.proposal-document-not-open";

    /// <summary>A proposed application's item is another party's, in another currency or on the other side (args <c>application</c>, and <c>document</c> when it may be echoed).</summary>
    [Text("en", "{application}[ ({document})] belongs to another party, is in another currency, or is on the other side of the entry.")]
    [Text("et", "{application}[ ({document})] kuulub teisele osapoolele, on teises valuutas või kande teisel poolel.")]
    public const string ProposalDocumentMismatch = "bank-entry.proposal-document-mismatch";

    /// <summary>A proposed application is more than its item has open (args <c>application</c>, <c>open</c>, and <c>document</c> when it may be echoed).</summary>
    [Text("en", "{application}[ ({document})] has only {open} open.")]
    [Text("et", "{application}[ ({document})]: avatud on ainult {open}.")]
    public const string ProposalAmountExceedsOpen = "bank-entry.proposal-amount-exceeds-open";

    /// <summary>A proposed payment on account names a customer or vendor that does not exist (arg <c>party</c> when it may be echoed).</summary>
    [Text("en", "No customer or vendor has the id[ {party}].")]
    [Text("et", "Ühelgi kliendil ega hankijal pole tunnust[ {party}].")]
    public const string ProposalPartyNotFound = "bank-entry.proposal-party-not-found";

    /// <summary><c>source</c> is not 1–50 letters, digits, dots, underscores or hyphens (arg <c>max</c>).</summary>
    [Text("en", "The source is 1–{max} letters, digits, dots, underscores or hyphens.")]
    [Text("et", "Lähtesüsteem on 1–{max} tähte, numbrit, punkti, alakriipsu või sidekriipsu.")]
    public const string ProposalSourceInvalid = "bank-entry.source-invalid";

    /// <summary><c>externalRef</c> is not 1–100 letters, digits or the characters <c>. _ : / # -</c> (arg <c>max</c>).</summary>
    [Text("en", "The external reference is 1–{max} letters, digits or the characters . _ : / # -.")]
    [Text("et", "Väline viide on 1–{max} tähte, numbrit või märki . _ : / # -.")]
    public const string ProposalExternalRefInvalid = "bank-entry.external-ref-invalid";
}
