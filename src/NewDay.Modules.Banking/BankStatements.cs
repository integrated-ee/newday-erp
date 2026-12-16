using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking;

/// <summary>
/// One line of a bank statement as a format read it: typed fields only (design rule 7). Amounts are signed: positive
/// money in (credit), negative money out (debit), at the currency's precision.
/// </summary>
/// <param name="BookingDate">The booking date.</param>
/// <param name="Amount">The signed amount; not zero.</param>
/// <param name="ValueDate">The value date, or null.</param>
/// <param name="BankReference">The bank's own reference of the entry (camt <c>AcctSvcrRef</c>); what de-duplicates entries across statements.</param>
/// <param name="EndToEndId">The end-to-end id the payer gave (camt <c>EndToEndId</c>; <c>NOTPROVIDED</c> is null).</param>
/// <param name="CounterpartyName">The other party's name as the bank shows it. Untrusted text: shown to people, never used for matching.</param>
/// <param name="CounterpartyIban">The other party's IBAN, or null.</param>
/// <param name="Reference">The structured creditor reference (camt <c>Strd/CdtrRefInf/Ref</c>), or null.</param>
/// <param name="RemittanceText">The unstructured remittance text. Untrusted text: only tokens that pass a reference scheme's check digits are used.</param>
public sealed record BankStatementLine(
    [Label("en", "Booking date"), Label("et", "Kande kuupäev")] DateOnly BookingDate,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Value date"), Label("et", "Väärtuspäev")] DateOnly? ValueDate = null,
    [Label("en", "Bank reference"), Label("et", "Panga viide")] string? BankReference = null,
    [Label("en", "End-to-end id"), Label("et", "Maksja viide (end-to-end)")] string? EndToEndId = null,
    [UntrustedText("a bank file: the counterparty as the bank names it")] [UnattributedPersonalData("a bank statement's counterparty as the bank names it: not identified as a customer or vendor yet (spec personal-data open question 6)")] [Label("en", "Counterparty"), Label("et", "Vastaspool")] string? CounterpartyName = null,
    [AgentVisible("an IBAN validated at import; the vendor-iban rule and agents match by it (bank-entry-rules decision 3)")] [UnattributedPersonalData("a bank statement's counterparty account as the bank names it: not identified as a customer or vendor yet (spec bank-web BW58)")] [Label("en", "Counterparty IBAN"), Label("et", "Vastaspoole IBAN")] string? CounterpartyIban = null,
    [Label("en", "Payment reference"), Label("et", "Viitenumber")] string? Reference = null,
    [UntrustedText("a bank file: the payer's unstructured remittance text")] [Label("en", "Description"), Label("et", "Selgitus")] string? RemittanceText = null);

/// <summary>
/// Imports one bank statement (spec docs/specs/slice-3/bank.md §2): checks it against the bank account (IBAN,
/// currency), checks that it balances (opening + lines = closing), refuses a statement id or file already imported for
/// the account, and turns each line into a bank entry with a proposal (§3). Posts nothing. One import takes at most 500
/// lines (bank.md decision 28): a longer statement is refused <c>bank-statement.too-many-lines</c>, whose suggestion
/// states how to import it in parts, or is uploaded with <c>POST /bank/statements</c>, which splits it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="BankAccount">The company bank account's code.</param>
/// <param name="Iban">The IBAN the statement is for, as the file states it.</param>
/// <param name="StatementId">The bank's statement id (camt <c>Stmt/Id</c>).</param>
/// <param name="FromDate">The first day the statement covers.</param>
/// <param name="ToDate">The last day the statement covers.</param>
/// <param name="Currency">The statement currency.</param>
/// <param name="OpeningBalance">The opening booked balance, signed.</param>
/// <param name="ClosingBalance">The closing booked balance, signed.</param>
/// <param name="Lines">The lines in the file's order; may be empty.</param>
[ContractName("bank-statement.import")]
[Label("en", "Import bank statement")]
[Label("et", "Impordi pangaväljavõte")]
public sealed record ImportBankStatement(
    Guid CommandId,
    [Label("en", "Bank account"), Label("et", "Pangakonto")] string BankAccount,
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [Label("en", "From"), Label("et", "Alates")] DateOnly FromDate,
    [Label("en", "To"), Label("et", "Kuni")] DateOnly ToDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string Currency,
    [Label("en", "Opening balance"), Label("et", "Algsaldo"), Money("currency")] decimal OpeningBalance,
    [Label("en", "Closing balance"), Label("et", "Lõppsaldo"), Money("currency")] decimal ClosingBalance,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BankStatementLine> Lines) : Command(CommandId);

/// <summary>
/// Voids an imported statement that has no matched entry (the compensating command of <see cref="ImportBankStatement"/>,
/// spec B20, B21): its entries become void and the statement can be imported again.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("bank-statement.void")]
[Label("en", "Void bank statement")]
[Label("et", "Tühista pangaväljavõte")]
public sealed record VoidBankStatement(
    Guid CommandId,
    [Label("en", "Bank account"), Label("et", "Pangakonto")] string BankAccount,
    [Label("en", "Statement id"), Label("et", "Väljavõtte tunnus")] string StatementId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>A statement was imported (stream <see cref="BankStreams.Statement"/>).</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="Iban">The account's IBAN.</param>
/// <param name="Currency">The currency.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="OpeningBalance">Opening balance.</param>
/// <param name="ClosingBalance">Closing balance.</param>
/// <param name="CreditTotal">The sum of the positive lines.</param>
/// <param name="DebitTotal">The sum of the negative lines, as a positive amount.</param>
/// <param name="LineCount">The number of lines.</param>
/// <param name="ContentHash">The statement's content hash (<see cref="BankStatementHash"/>), computed by the import.</param>
[ContractName("bank.statement-imported")]
[Label("et", "Pangaväljavõte imporditud")]
public sealed record BankStatementImported(
    string BankAccount,
    string StatementId,
    string Iban,
    string Currency,
    DateOnly FromDate,
    DateOnly ToDate,
    decimal OpeningBalance,
    decimal ClosingBalance,
    decimal CreditTotal,
    decimal DebitTotal,
    int LineCount,
    string ContentHash) : Event;

/// <summary>A statement was voided (stream <see cref="BankStreams.Statement"/>).</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement id.</param>
/// <param name="Reason">Why.</param>
[ContractName("bank.statement-voided")]
[Label("et", "Pangaväljavõte tühistatud")]
public sealed record BankStatementVoided(string BankAccount, string StatementId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>What a proposal suggests running.</summary>
public enum BankProposalKind
{
    /// <summary><c>payment.record-received</c> from the proposal's party with its applications.</summary>
    RecordReceived,

    /// <summary><c>payment.record-made</c> to the proposal's party with its applications.</summary>
    RecordMade,

    /// <summary><c>bank-entry.match-payment</c> with the proposal's payment.</summary>
    LinkPayment,
}

/// <summary>A proposal for a bank entry: never applied by itself.</summary>
/// <param name="Kind">What to run.</param>
/// <param name="Rule">The rule that made it (<see cref="BankProposalRules"/>): a built-in code, <c>custom</c> or <c>external</c>.</param>
/// <param name="Party">The customer or vendor for a payment to record; null for a link.</param>
/// <param name="PaymentNo">The payment to link; null otherwise.</param>
/// <param name="Applications">The open items to apply a recorded payment to, with amounts; empty for a link.</param>
/// <param name="Provider">
/// The bound provider of <c>bank.entry-proposal</c> when the import asked the rule and the company's binding named one
/// other than <c>built-in</c>; null otherwise (docs/specs/bank-entry-rules.md decision 8).
/// </param>
/// <param name="Source">The outside system that proposed it with <c>bank-entry.propose</c>; null otherwise. A label only.</param>
/// <param name="ExternalRef">That system's run or item id, or null. A label only.</param>
public sealed record BankEntryProposal(
    BankProposalKind Kind,
    string Rule,
    PartyRef? Party,
    string? PaymentNo,
    IReadOnlyList<PaymentApplication> Applications,
    string? Provider = null,
    string? Source = null,
    string? ExternalRef = null);

/// <summary>A statement line became a bank entry (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry's id (<see cref="BankEntries.Id"/>).</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="StatementId">The statement.</param>
/// <param name="Line">The line number in the statement, from 1.</param>
/// <param name="BookingDate">The booking date.</param>
/// <param name="ValueDate">The value date, or null.</param>
/// <param name="Amount">The signed amount.</param>
/// <param name="Currency">The currency.</param>
/// <param name="BankReference">The bank's reference, or null.</param>
/// <param name="EndToEndId">The end-to-end id, or null.</param>
/// <param name="CounterpartyName">The counterparty's name (untrusted text), or null.</param>
/// <param name="CounterpartyIban">The counterparty's IBAN, or null.</param>
/// <param name="Reference">The structured reference, or null.</param>
/// <param name="RemittanceText">The remittance text (untrusted text), or null.</param>
/// <param name="DuplicateOf">The entry of an earlier statement with the same bank reference, or null.</param>
/// <param name="Proposal">The proposal, or null.</param>
[ContractName("bank.entry-imported")]
[Label("et", "Pangakanne imporditud")]
public sealed record BankEntryImported(
    Guid EntryId,
    string BankAccount,
    string StatementId,
    int Line,
    DateOnly BookingDate,
    DateOnly? ValueDate,
    decimal Amount,
    string Currency,
    string? BankReference,
    string? EndToEndId,
    [UntrustedText("a bank file: the counterparty as the bank names it")] [UnattributedPersonalData("a bank statement's counterparty as the bank names it: not identified as a customer or vendor yet (spec personal-data open question 6)")] string? CounterpartyName,
    [AgentVisible("an IBAN validated at import; the vendor-iban rule and agents match by it (bank-entry-rules decision 3)")] [UnattributedPersonalData("a bank statement's counterparty account as the bank names it: not identified as a customer or vendor yet (spec bank-web BW58)")] string? CounterpartyIban,
    string? Reference,
    [UntrustedText("a bank file: the payer's unstructured remittance text")] string? RemittanceText,
    Guid? DuplicateOf,
    BankEntryProposal? Proposal) : Event;

/// <summary>How an entry was matched.</summary>
public enum BankMatchKind
{
    /// <summary>A payment was recorded for the entry (<c>bankEntryId</c> on a payment command).</summary>
    Recorded,

    /// <summary>An existing payment was linked (<c>bank-entry.match-payment</c>).</summary>
    Linked,
}

/// <summary>Why an entry was unmatched.</summary>
public enum BankUnmatchReason
{
    /// <summary><c>bank-entry.unmatch</c>.</summary>
    Unmatched,

    /// <summary>The payment was reversed (<c>payment.reverse</c>).</summary>
    PaymentReversed,
}

/// <summary>An entry was matched to a payment (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="PaymentNo">The payment, e.g. <c>PR-1</c>.</param>
/// <param name="Kind">Recorded for it or linked.</param>
[ContractName("bank.entry-matched")]
[Label("et", "Pangakanne sobitatud")]
public sealed record BankEntryMatched(Guid EntryId, string PaymentNo, BankMatchKind Kind) : Event;

/// <summary>An entry's match was undone (stream <see cref="BankStreams.Entry"/>); the entry is open again.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="PaymentNo">The payment it was matched to.</param>
/// <param name="Reason">Why.</param>
[ContractName("bank.entry-unmatched")]
[Label("et", "Pangakande sobitamine tühistatud")]
public sealed record BankEntryUnmatched(Guid EntryId, string PaymentNo, BankUnmatchReason Reason) : Event;

/// <summary>An entry's statement was voided (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry.</param>
[ContractName("bank.entry-voided")]
[Label("et", "Pangakanne tühistatud")]
public sealed record BankEntryVoided(Guid EntryId) : Event;

/// <summary>Where a bank entry stands.</summary>
public enum BankEntryStatus
{
    /// <summary>Waiting for a person to decide.</summary>
    Open,

    /// <summary>Matched to one payment.</summary>
    Matched,

    /// <summary>Its bank reference was already imported for the account; never matched.</summary>
    Duplicate,

    /// <summary>Its statement was voided.</summary>
    Void,

    /// <summary>Posted to G/L accounts (<c>bank-entry.post-to-account</c>, spec bank-web); cleared like a matched entry.</summary>
    Posted,
}

/// <summary>The state of a bank entry (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="Entry">The entry as imported.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="PaymentNo">The payment it is matched to, or null.</param>
/// <param name="PostingNo">The posting that cleared it (<c>BP-1</c>, spec bank-web), or null.</param>
/// <param name="ProposalRejected">True once its current proposal was rejected (spec bank-web BW30).</param>
/// <param name="Replacement">The latest outside proposal (<c>bank-entry.propose</c>), which replaces the imported one; null when none.</param>
/// <param name="ReplacementBy">Who saved <paramref name="Replacement"/>; null when none.</param>
public sealed record BankEntryState(
    BankEntryImported Entry,
    BankEntryStatus Status,
    string? PaymentNo,
    string? PostingNo = null,
    bool ProposalRejected = false,
    BankEntryProposal? Replacement = null,
    Actor? ReplacementBy = null);

/// <summary>The state of a statement (stream <see cref="BankStreams.Statement"/>).</summary>
/// <param name="Statement">The statement as imported (the latest import when it was voided and imported again).</param>
/// <param name="Voided">True when voided.</param>
public sealed record BankStatementState(BankStatementImported Statement, bool Voided);

/// <summary>Links a bank entry to a payment already recorded (spec B34, B35); posts nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The open bank entry.</param>
/// <param name="PaymentNo">The payment: same direction, amount, currency, bank G/L account and date as the entry; not reversed or linked.</param>
[ContractName("bank-entry.match-payment")]
[Label("en", "Match bank entry to payment")]
[Label("et", "Seo pangakanne maksega")]
public sealed record MatchBankEntryToPayment(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne")] Guid EntryId,
    [Label("en", "Payment no."), Label("et", "Makse nr")] string PaymentNo) : Command(CommandId);

/// <summary>Undoes a bank entry's match (spec B36): the entry is open again; the payment stays as it is.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The matched bank entry.</param>
[ContractName("bank-entry.unmatch")]
[Label("en", "Unmatch bank entry")]
[Label("et", "Tühista pangakande sidumine")]
public sealed record UnmatchBankEntry(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne")] Guid EntryId) : Command(CommandId);

/// <summary>Bank entry ids.</summary>
public static class BankEntries
{
    /// <summary>
    /// The id of line <paramref name="line"/> of statement <paramref name="statementId"/> of bank account
    /// <paramref name="bankAccount"/>: a derived id (<see cref="DerivedIds"/>, kind <c>bank-entry</c>) of the company,
    /// the bank account code, the statement id and the line number, so a line has one id forever.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="statementId">The statement id.</param>
    /// <param name="line">The line number, from 1.</param>
    public static Guid Id(TenantId tenant, CompanyId company, string bankAccount, string statementId, int line) =>
        DerivedIds.For(tenant, "bank-entry", company.Value.ToString("D"), bankAccount, statementId, line.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// The entry's current proposal (docs/specs/bank-entry-rules.md *Model*): the latest outside proposal, else the one
    /// decided at import; null when there is none.
    /// </summary>
    /// <param name="state">The entry.</param>
    public static BankEntryProposal? ProposalOf(BankEntryState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return state.Replacement ?? state.Entry.Proposal;
    }
}
