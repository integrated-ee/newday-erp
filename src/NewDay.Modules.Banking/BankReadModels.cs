using NewDay.Kernel;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking;

// Spec docs/specs/bank-web.md §4 (#370): the bank's lists, records and views. Public contract only: nothing registers
// these reads yet (the tests of #370 fail until the implementer does).

/// <summary>The names of the bank's read surface (spec bank-web §4).</summary>
public static class BankReadNames
{
    /// <summary>
    /// The company bank account record (id: the code). Not <c>bank-account</c>: that entity is payments' lookup of bank and
    /// cash G/L accounts (<c>payment.record-*</c>'s <c>bankAccount</c>), whose ids are account numbers.
    /// </summary>
    public const string Account = "company-bank-account";

    /// <summary>The bank account list.</summary>
    public const string AccountList = "bank-account.list";

    /// <summary>The statement record (id: <c>{bank account}:{statement id}</c>).</summary>
    public const string Statement = "bank-statement";

    /// <summary>The statement list.</summary>
    public const string StatementList = "bank-statement.list";

    /// <summary>The bank entry record (id: the entry id).</summary>
    public const string Entry = "bank-entry";

    /// <summary>The bank entry list.</summary>
    public const string EntryList = "bank-entry.list";

    /// <summary>The open entries with a proposal; rows open the bank entry record.</summary>
    public const string ProposalList = "bank-proposal.list";

    /// <summary>The payment file record (id: the file id).</summary>
    public const string PaymentFile = "payment-file";

    /// <summary>The payment file list.</summary>
    public const string PaymentFileList = "payment-file.list";

    /// <summary>The web app page of the statement upload (the page view's <c>page</c>).</summary>
    public const string UploadPage = "bank-statement-upload";

    /// <summary>The id of a statement record: <c>{bank account}:{statement id}</c> (codes hold no colon).</summary>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="statementId">The statement id.</param>
    public static string StatementRecordId(string bankAccount, string statementId) => bankAccount + ":" + statementId;
}

/// <summary>An entry's status as lists and records show it (spec bank-web model).</summary>
public static class BankEntryListStatus
{
    /// <summary>Open, without a proposal.</summary>
    public const string Unmatched = "unmatched";

    /// <summary>Open, with a proposal.</summary>
    public const string Proposed = "proposed";

    /// <summary>Matched to a payment.</summary>
    public const string Matched = "matched";

    /// <summary>Posted to G/L accounts.</summary>
    public const string Posted = "posted";

    /// <summary>A duplicate of an earlier statement's entry.</summary>
    public const string Duplicate = "duplicate";

    /// <summary>Its statement was voided.</summary>
    public const string Void = "void";
}

/// <summary>A row of <c>bank-account.list</c>.</summary>
/// <param name="Id">The code (the record's id).</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Iban">The IBAN.</param>
/// <param name="Currency">The account's currency.</param>
/// <param name="GlAccount">Its G/L account.</param>
/// <param name="StatementDate">The <c>toDate</c> of its latest statement that is not void, or null.</param>
/// <param name="StatementBalance">That statement's closing balance, or null.</param>
/// <param name="LedgerBalance">The G/L account's balance on the statement date (on every date without a statement), in the base currency.</param>
/// <param name="Difference">Statement balance − ledger balance; null without a statement or for a foreign-currency account.</param>
/// <param name="UnclearedEntries">Its entries that are unmatched or proposed.</param>
/// <param name="Blocked">True when blocked.</param>
public sealed record BankAccountListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable] string Name,
    [Label("en", "IBAN"), Label("et", "IBAN"), Searchable] string Iban,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "G/L account"), Label("et", "Pearaamatu konto")] string GlAccount,
    [Label("en", "Statement date"), Label("et", "Väljavõtte kuupäev")] DateOnly? StatementDate,
    [Label("en", "Statement balance"), Label("et", "Väljavõtte saldo"), Money("currency")] decimal? StatementBalance,
    [Label("en", "Ledger balance"), Label("et", "Pearaamatu saldo"), Money] decimal LedgerBalance,
    [Label("en", "Difference"), Label("et", "Vahe"), Money("currency")] decimal? Difference,
    [Label("en", "Uncleared entries"), Label("et", "Sidumata kanded")] int UnclearedEntries,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked);

/// <summary>A row of <c>bank-statement.list</c>.</summary>
/// <param name="Id">The record id, <c>{bank account}:{statement id}</c>.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="LineCount">Number of lines.</param>
/// <param name="UnclearedEntries">Its entries that are unmatched or proposed.</param>
/// <param name="Status"><c>imported</c> or <c>void</c>.</param>
public sealed record BankStatementListRow(
    [Hidden] string Id,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Filter] string BankAccount,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus"), Searchable] string StatementId,
    [Label("en", "From"), Label("et", "Alates")] DateOnly FromDate,
    [Label("en", "To"), Label("et", "Kuni"), Sortable(SortOrder.Descending), RangeFilter] DateOnly ToDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Opening balance"), Label("et", "Algsaldo"), Money("currency")] decimal OpeningBalance,
    [Label("en", "Closing balance"), Label("et", "Lõppsaldo"), Money("currency")] decimal ClosingBalance,
    [Label("en", "Lines"), Label("et", "Ridu")] int LineCount,
    [Label("en", "Uncleared entries"), Label("et", "Sidumata kanded")] int UnclearedEntries,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("imported", "en", "Imported"), Option("imported", "et", "Imporditud"),
     Option("void", "en", "Void"), Option("void", "et", "Tühistatud")] string Status);

/// <summary>A row of <c>bank-entry.list</c>.</summary>
/// <param name="Id">The entry id.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="Statement">The statement's record id, <c>{bank account}:{statement id}</c>.</param>
/// <param name="Line">The line number in the statement.</param>
/// <param name="Amount">The signed amount.</param>
/// <param name="Currency">The currency.</param>
/// <param name="CounterpartyName">The counterparty as the bank names it (untrusted text, personal data: searched by scan, never a key).</param>
/// <param name="Reference">The structured reference.</param>
/// <param name="RemittanceText">The remittance text (untrusted text).</param>
/// <param name="BankReference">The bank's reference.</param>
/// <param name="Status">See <see cref="BankEntryListStatus"/>.</param>
/// <param name="ClearedBy">The payment (<c>PR-1</c>) or posting (<c>BP-1</c>) that cleared it, or null.</param>
public sealed record BankEntryListRow(
    [Hidden] string Id,
    [Label("en", "Booking date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly BookingDate,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Filter] string BankAccount,
    [Label("en", "Statement"), Label("et", "Väljavõte"), Filter] string Statement,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency"), Sortable, RangeFilter] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [UntrustedText("a bank file: the counterparty as the bank names it")] [Label("en", "Counterparty"), Label("et", "Vastaspool"), Searchable] string? CounterpartyName,
    [Label("en", "Payment reference"), Label("et", "Viitenumber"), Searchable] string? Reference,
    [UntrustedText("a bank file: the payer's unstructured remittance text")] [Label("en", "Description"), Label("et", "Selgitus"), Searchable] string? RemittanceText,
    [Label("en", "Bank reference"), Label("et", "Panga viide"), Searchable] string? BankReference,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("unmatched", "en", "Unmatched"), Option("unmatched", "et", "Sobitamata"),
     Option("proposed", "en", "Proposed"), Option("proposed", "et", "Ettepanekuga"),
     Option("matched", "en", "Matched"), Option("matched", "et", "Sobitatud"),
     Option("posted", "en", "Posted to account"), Option("posted", "et", "Kirjendatud kontole"),
     Option("duplicate", "en", "Duplicate"), Option("duplicate", "et", "Topelt"),
     Option("void", "en", "Void"), Option("void", "et", "Tühistatud"),
     FixedCodes(BankReads.OpenCode)] string Status,
    [Label("en", "Cleared by"), Label("et", "Sidumine")] string? ClearedBy);

/// <summary>A row of <c>bank-proposal.list</c>: an open entry with a proposal that was not rejected.</summary>
/// <param name="Id">The entry id (opens the bank entry record).</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="Amount">The signed amount.</param>
/// <param name="Currency">The currency.</param>
/// <param name="CounterpartyName">The counterparty as the bank names it.</param>
/// <param name="Rule">The rule that made the proposal.</param>
/// <param name="Kind">What accepting runs.</param>
/// <param name="PartyName">The proposed customer's or vendor's name, or null for a link.</param>
/// <param name="PaymentNo">The payment to link, or null.</param>
/// <param name="Applications">The open items to apply, e.g. <c>SI-2 124.00</c>, comma-separated; null for a link.</param>
/// <param name="ProposedBy">Who proposed: <c>Built-in rule</c>, the bound provider's title or <c>External: {source}</c> (docs/specs/bank-entry-rules.md).</param>
public sealed record BankProposalListRow(
    [Hidden] string Id,
    [Label("en", "Booking date"), Label("et", "Kande kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly BookingDate,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Filter] string BankAccount,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [UntrustedText("a bank file: the counterparty as the bank names it")] [Label("en", "Counterparty"), Label("et", "Vastaspool"), Searchable] string? CounterpartyName,
    [Label("en", "Rule"), Label("et", "Reegel"), Filter,
     Option("reference", "en", "Reference"), Option("reference", "et", "Viitenumber"),
     Option("remittance-reference", "en", "Reference in the description"), Option("remittance-reference", "et", "Viitenumber selgituses"),
     Option("end-to-end-id", "en", "End-to-end id"), Option("end-to-end-id", "et", "Maksja viide"),
     Option("vendor-iban", "en", "Vendor IBAN"), Option("vendor-iban", "et", "Hankija IBAN"),
     Option("custom", "en", "Other rule"), Option("custom", "et", "Muu reegel"),
     Option("external", "en", "External matcher"), Option("external", "et", "Väline sobitaja")] string Rule,
    [Label("en", "Proposal"), Label("et", "Ettepanek"),
     Option("record-received", "en", "Record payment received"), Option("record-received", "et", "Registreeri laekumine"),
     Option("record-made", "en", "Record payment made"), Option("record-made", "et", "Registreeri tasumine"),
     Option("link-payment", "en", "Link to payment"), Option("link-payment", "et", "Seo maksega")] string Kind,
    [AgentVisible("master data of the company's customer or vendor, or the company itself")] [Label("en", "Party"), Label("et", "Osapool")] string? PartyName,
    [Label("en", "Payment no."), Label("et", "Makse nr")] string? PaymentNo,
    [Label("en", "Applies to"), Label("et", "Seotud dokumendid")] string? Applications,
    [Label("en", "Proposed by"), Label("et", "Pakkuja")] string? ProposedBy = null);

/// <summary>A row of <c>payment-file.list</c>.</summary>
/// <param name="Id">The file id.</param>
/// <param name="MessageId">The current message id.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="ExecutionDate">The requested execution date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="TransactionCount">Number of transactions.</param>
/// <param name="ControlSum">Sum of the transactions.</param>
/// <param name="Status"><c>created</c>, <c>sent</c> or <c>cancelled</c>.</param>
/// <param name="Version">The current generation.</param>
public sealed record PaymentFileListRow(
    [Hidden] string Id,
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus"), Searchable] string MessageId,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Filter] string BankAccount,
    [Label("en", "Execution date"), Label("et", "Täitmise kuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly ExecutionDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Payments"), Label("et", "Makseid")] int TransactionCount,
    [Label("en", "Control sum"), Label("et", "Kontrollsumma"), Money("currency")] decimal ControlSum,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("created", "en", "Created"), Option("created", "et", "Loodud"),
     Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"),
     Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud")] string Status,
    [Label("en", "Version"), Label("et", "Versioon")] int Version);

/// <summary>The company bank account record (<c>GET /records/company-bank-account/{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Iban">The IBAN.</param>
/// <param name="Bic">The BIC, or null.</param>
/// <param name="Currency">The currency.</param>
/// <param name="GlAccount">The G/L account.</param>
/// <param name="Blocked">True when blocked.</param>
/// <param name="StatementDate">As <see cref="BankAccountListRow.StatementDate"/>.</param>
/// <param name="StatementBalance">As <see cref="BankAccountListRow.StatementBalance"/>.</param>
/// <param name="LedgerBalance">As <see cref="BankAccountListRow.LedgerBalance"/>.</param>
/// <param name="Difference">As <see cref="BankAccountListRow.Difference"/>.</param>
/// <param name="UnclearedEntries">As <see cref="BankAccountListRow.UnclearedEntries"/>.</param>
[Label("en", "Bank account"), Label("et", "Pangakonto")]
public sealed record BankAccountView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "G/L account"), Label("et", "Pearaamatu konto")] string GlAccount,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Statement date"), Label("et", "Väljavõtte kuupäev")] DateOnly? StatementDate,
    [Label("en", "Statement balance"), Label("et", "Väljavõtte saldo"), Money("currency")] decimal? StatementBalance,
    [Label("en", "Ledger balance"), Label("et", "Pearaamatu saldo"), Money] decimal LedgerBalance,
    [Label("en", "Difference"), Label("et", "Vahe"), Money("currency")] decimal? Difference,
    [Label("en", "Uncleared entries"), Label("et", "Sidumata kanded")] int UnclearedEntries);

/// <summary>The statement record (<c>GET /records/bank-statement/{bank account}:{statement id}</c>).</summary>
/// <param name="Title">"{bank account} {statement id}".</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="Iban">The IBAN.</param>
/// <param name="Currency">The currency.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="CreditTotal">Money in.</param>
/// <param name="DebitTotal">Money out, positive.</param>
/// <param name="LineCount">Number of lines.</param>
/// <param name="UnclearedEntries">Entries unmatched or proposed.</param>
/// <param name="Status"><c>imported</c> or <c>void</c>.</param>
/// <param name="ContentHash">The statement's content hash.</param>
[Label("en", "Bank statement"), Label("et", "Pangaväljavõte")]
public sealed record BankStatementView(
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Statement"), Label("et", "Väljavõte")] string Title,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Reference(BankReadNames.Account)] string BankAccount,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "From"), Label("et", "Alates")] DateOnly FromDate,
    [Label("en", "To"), Label("et", "Kuni")] DateOnly ToDate,
    [Label("en", "Opening balance"), Label("et", "Algsaldo"), Money("currency")] decimal OpeningBalance,
    [Label("en", "Closing balance"), Label("et", "Lõppsaldo"), Money("currency")] decimal ClosingBalance,
    [Label("en", "Money in"), Label("et", "Laekumised"), Money("currency")] decimal CreditTotal,
    [Label("en", "Money out"), Label("et", "Väljamaksed"), Money("currency")] decimal DebitTotal,
    [Label("en", "Lines"), Label("et", "Ridu")] int LineCount,
    [Label("en", "Uncleared entries"), Label("et", "Sidumata kanded")] int UnclearedEntries,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("imported", "en", "Imported"), Option("imported", "et", "Imporditud"),
     Option("void", "en", "Void"), Option("void", "et", "Tühistatud")] string Status,
    [Label("en", "Content hash"), Label("et", "Sisu räsi")] string ContentHash);

/// <summary>An open item a proposal applies a payment to, named as the payment commands' applications are (so the record action's prefill copies them).</summary>
/// <param name="DocumentNo">The open item's document number.</param>
/// <param name="Amount">The amount to apply.</param>
public sealed record BankProposalApplicationView(
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Amount"), Label("et", "Summa")] decimal? Amount);

/// <summary>The bank entry record (<c>GET /records/bank-entry/{id}</c>).</summary>
/// <param name="Title">"{bank account} {statement id} / {line}".</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="Line">The line number.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="ValueDate">The value date, or null.</param>
/// <param name="Amount">The signed amount.</param>
/// <param name="Currency">The currency.</param>
/// <param name="PaymentAmount">The amount as a payment command takes it: positive.</param>
/// <param name="GlAccount">The bank account's G/L account (what a payment for it posts to).</param>
/// <param name="BankReference">The bank's reference, or null.</param>
/// <param name="EndToEndId">The end-to-end id, or null.</param>
/// <param name="CounterpartyName">The counterparty as the bank names it (untrusted text, unattributed personal data).</param>
/// <param name="CounterpartyIban">The counterparty's IBAN (unattributed personal data).</param>
/// <param name="Reference">The structured reference, or null.</param>
/// <param name="RemittanceText">The remittance text (untrusted text), or null.</param>
/// <param name="Status">See <see cref="BankEntryListStatus"/>.</param>
/// <param name="DuplicateOf">The entry it duplicates, or null.</param>
/// <param name="ProposalKind"><c>record-received</c>, <c>record-made</c> or <c>link-payment</c>; null without a proposal (or after it was rejected or the entry cleared).</param>
/// <param name="ProposalRule">The rule of the proposal, or null.</param>
/// <param name="ProposalParty">The proposed customer or vendor with its name, or null.</param>
/// <param name="ProposalPaymentNo">The payment to link, or null.</param>
/// <param name="ProposalApplications">The open items to apply; empty for none.</param>
/// <param name="Payment">The payment that cleared it (a reference to the open item record), or null.</param>
/// <param name="PostingNo">The posting that cleared it (<c>BP-1</c>), or null; the record's journal is this number's.</param>
/// <param name="RefundKind">
/// Which refund the entry can record while it is open (proposed too, spec docs/specs/refunds.md RF52, open question 7):
/// <c>vendor-refund</c> for money in, <c>customer-refund</c> for money out; null once it is matched, posted, a duplicate or
/// void. Hidden: it only decides which refund action the record offers.
/// </param>
/// <param name="ProposedBy">Who proposed the current proposal: <c>Built-in rule</c>, the bound provider's title or <c>External: {source}</c>; null without one.</param>
/// <param name="ProposalExternalRef">An outside proposal's external reference (a label, plain text), or null.</param>
/// <param name="ProposedByActor">Who saved an outside proposal: the principal's id (the web shows its display name from <c>GET /principals/{id}</c>); null otherwise.</param>
[Label("en", "Bank entry"), Label("et", "Pangakanne")]
public sealed record BankEntryView(
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Bank entry"), Label("et", "Pangakanne")] string Title,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Reference(BankReadNames.Account)] string BankAccount,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [Label("en", "Line"), Label("et", "Rida")] int Line,
    [Label("en", "Booking date"), Label("et", "Kande kuupäev")] DateOnly BookingDate,
    [Label("en", "Value date"), Label("et", "Väärtuspäev")] DateOnly? ValueDate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Payment amount"), Label("et", "Makse summa"), Money("currency"), Hidden] decimal PaymentAmount,
    [Label("en", "G/L account"), Label("et", "Pearaamatu konto")] string GlAccount,
    [Label("en", "Bank reference"), Label("et", "Panga viide")] string? BankReference,
    [Label("en", "End-to-end id"), Label("et", "Maksja viide (end-to-end)")] string? EndToEndId,
    [UntrustedText("a bank file: the counterparty as the bank names it")] [Label("en", "Counterparty"), Label("et", "Vastaspool")] string? CounterpartyName,
    [AgentVisible("an IBAN validated at import; the vendor-iban rule and agents match by it (bank-entry-rules decision 3)")] [Label("en", "Counterparty IBAN"), Label("et", "Vastaspoole IBAN")] string? CounterpartyIban,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference,
    [UntrustedText("a bank file: the payer's unstructured remittance text")] [Label("en", "Description"), Label("et", "Selgitus")] string? RemittanceText,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("unmatched", "en", "Unmatched"), Option("unmatched", "et", "Sobitamata"),
     Option("proposed", "en", "Proposed"), Option("proposed", "et", "Ettepanekuga"),
     Option("matched", "en", "Matched"), Option("matched", "et", "Sobitatud"),
     Option("posted", "en", "Posted to account"), Option("posted", "et", "Kirjendatud kontole"),
     Option("duplicate", "en", "Duplicate"), Option("duplicate", "et", "Topelt"),
     Option("void", "en", "Void"), Option("void", "et", "Tühistatud")] string Status,
    [Label("en", "Duplicate of"), Label("et", "Topelt kandega"), Reference(BankReadNames.Entry)] string? DuplicateOf,
    [Label("en", "Proposal"), Label("et", "Ettepanek"),
     Option("record-received", "en", "Record payment received"), Option("record-received", "et", "Registreeri laekumine"),
     Option("record-made", "en", "Record payment made"), Option("record-made", "et", "Registreeri tasumine"),
     Option("link-payment", "en", "Link to payment"), Option("link-payment", "et", "Seo maksega")] string? ProposalKind,
    [Label("en", "Proposal rule"), Label("et", "Ettepaneku reegel")] string? ProposalRule,
    [AgentVisible("master data of the company's customer or vendor, or the company itself")] [Label("en", "Proposed party"), Label("et", "Pakutud osapool")] RecordRef? ProposalParty,
    [Label("en", "Proposed payment"), Label("et", "Pakutud makse")] string? ProposalPaymentNo,
    [Label("en", "Proposed applications"), Label("et", "Pakutud seosed")] IReadOnlyList<BankProposalApplicationView> ProposalApplications,
    [Label("en", "Payment"), Label("et", "Makse"), Reference("open-item")] RecordRef? Payment,
    [Label("en", "Posting no."), Label("et", "Kirjenduse nr")] string? PostingNo,
    [Label("en", "Refund"), Label("et", "Tagasimakse"), Hidden,
     Option(OpenItemKinds.VendorRefund, "en", "Refund from vendor"), Option(OpenItemKinds.VendorRefund, "et", "Hankija tagasimakse"),
     Option(OpenItemKinds.CustomerRefund, "en", "Refund to customer"), Option(OpenItemKinds.CustomerRefund, "et", "Tagasimakse kliendile")] string? RefundKind = null,
    [Label("en", "Proposed by"), Label("et", "Pakkuja")] string? ProposedBy = null,
    [Label("en", "External reference"), Label("et", "Väline viide")] string? ProposalExternalRef = null,
    [Label("en", "Saved by"), Label("et", "Salvestaja")] string? ProposedByActor = null);

/// <summary>One transaction of a payment file as its record shows it.</summary>
/// <param name="PaymentNo">The payment.</param>
/// <param name="Vendor">The vendor.</param>
/// <param name="Iban">The creditor IBAN.</param>
/// <param name="Bic">The creditor BIC, or null.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Reference">The structured reference, or null.</param>
/// <param name="RemittanceText">The remittance text, or null.</param>
public sealed record PaymentFileLineView(
    [Label("en", "Payment no."), Label("et", "Makse nr")] string PaymentNo,
    [AgentVisible("master data of the company's customer or vendor, or the company itself")] [Label("en", "Vendor"), Label("et", "Hankija"), Reference("vendor")] RecordRef Vendor,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic,
    [Label("en", "Amount"), Label("et", "Summa")] decimal Amount,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference,
    [AgentVisible("built by the system from the vendor invoice numbers the company recorded, or the payment number (bank.md B50)")] [Label("en", "Description"), Label("et", "Selgitus")] string? RemittanceText);

/// <summary>The payment file record (<c>GET /records/payment-file/{id}</c>).</summary>
/// <param name="MessageId">The current message id (the title).</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="DebtorName">The company's name.</param>
/// <param name="DebtorIban">The bank account's IBAN.</param>
/// <param name="ExecutionDate">The requested execution date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="TransactionCount">Number of transactions.</param>
/// <param name="ControlSum">Sum of the transactions.</param>
/// <param name="Status"><c>created</c>, <c>sent</c> or <c>cancelled</c>.</param>
/// <param name="Version">The current generation.</param>
/// <param name="Lines">The transactions.</param>
[Label("en", "Payment file"), Label("et", "Maksefail")]
public sealed record PaymentFileView(
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string MessageId,
    [Label("en", "Bank account"), Label("et", "Pangakonto"), Reference(BankReadNames.Account)] string BankAccount,
    [AgentVisible("master data of the company's customer or vendor, or the company itself")] [Label("en", "Payer"), Label("et", "Maksja")] string DebtorName,
    [Label("en", "Payer IBAN"), Label("et", "Maksja IBAN")] string DebtorIban,
    [Label("en", "Execution date"), Label("et", "Täitmise kuupäev")] DateOnly ExecutionDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Payments"), Label("et", "Makseid")] int TransactionCount,
    [Label("en", "Control sum"), Label("et", "Kontrollsumma"), Money("currency")] decimal ControlSum,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("created", "en", "Created"), Option("created", "et", "Loodud"),
     Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"),
     Option("cancelled", "en", "Cancelled"), Option("cancelled", "et", "Tühistatud")] string Status,
    [Label("en", "Version"), Label("et", "Versioon")] int Version,
    [Label("en", "Payments"), Label("et", "Maksed")] IReadOnlyList<PaymentFileLineView> Lines);
