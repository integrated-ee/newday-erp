using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

// Spec docs/specs/bank-web.md §1–§3 (#370): posting a bank entry to G/L accounts, its reversal and rejecting a proposal.
// Public contract only: the handlers, folds and reads are not written yet (the tests of #370 fail until they are).

/// <summary>The number series of bank postings (spec bank-web BW1): <c>BP-1</c>, <c>BP-2</c>, …; a country pack creates it.</summary>
public static class BankNumberSeries
{
    /// <summary>Bank postings (<c>bank-entry.post-to-account</c>).</summary>
    public const string Posting = "BP";

    /// <summary>The document kind of a bank posting in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string PostingKind = "bank.posting";
}

/// <summary>One line of a bank entry's posting to G/L accounts (spec bank-web model).</summary>
/// <param name="Account">The contra G/L account: not a control or VAT account of the setup, open for direct posting.</param>
/// <param name="Amount">The line's part of the entry, signed like the entry (money in positive); VAT included for a normal tax category. Null only on a single line: the entry's amount.</param>
/// <param name="Description">The contra line's text in the ledger, at most 200 characters; null for "{no} {account name}".</param>
/// <param name="TaxCategory">The VAT category of a purchase with VAT (a card purchase), or null for none.</param>
/// <param name="Dimensions">The contra line's dimensions, or null.</param>
public sealed record BankEntryPostingLine(
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.PostingAccount)] string Account,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal? Amount = null,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Description"), Label("et", "Selgitus")] string? Description = null,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string? TaxCategory = null,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef>? Dimensions = null);

/// <summary>
/// Clears an open bank entry by posting it to one or more G/L accounts (spec bank-web BW2–BW19): a bank fee, a card
/// purchase with VAT, a salary payout, a tax payment, interest. One journal entry numbered from
/// <see cref="BankNumberSeries.Posting"/>, dated the entry's booking date. The compensating command is
/// <see cref="ReverseBankEntryPosting"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The open bank entry.</param>
/// <param name="Lines">The contra lines; their amounts sum to the entry's amount.</param>
/// <param name="CustomerId">Who the money came from or went to, when a customer; kept on the event, never on a journal line.</param>
/// <param name="VendorId">Who the money came from or went to, when a vendor; kept on the event, never on a journal line.</param>
/// <param name="VendorDocumentNo">The vendor's invoice or receipt number, at most 50 characters: what the VAT return's purchase annex lists instead of the posting's number.</param>
/// <param name="Currency">The currency the line amounts are in: the entry's, which the record prefills so the form shows amounts in it; another one is refused, left out it is the entry's.</param>
[ContractName("bank-entry.post-to-account")]
[Label("en", "Post bank entry to account")]
[Label("et", "Kirjenda pangakanne kontole")]
public sealed record PostBankEntryToAccount(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne")] Guid EntryId,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<BankEntryPostingLine> Lines,
    [Label("en", "Customer"), Label("et", "Klient"), Reference("customer")] Guid? CustomerId = null,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference("vendor")] Guid? VendorId = null,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency = null,
    [Label("en", "Vendor document no."), Label("et", "Hankija dokumendi nr")] string? VendorDocumentNo = null) : Command(CommandId);

/// <summary>
/// Reverses a bank entry's posting (spec bank-web BW20–BW25, design rule 4): the posting's journal entry negated on
/// <paramref name="PostingDate"/> under the same number; the entry is open again with its proposal.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The posted bank entry.</param>
/// <param name="PostingDate">The reversal's date (and tax date); not before the posting's date.</param>
[ContractName("bank-entry.reverse-posting")]
[RequiresReason]
[Label("en", "Reverse bank entry posting")]
[Label("et", "Tühista pangakande kirjendus")]
public sealed record ReverseBankEntryPosting(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne")] Guid EntryId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate) : Command(CommandId);

/// <summary>Rejects an open entry's proposal (spec bank-web BW30, BW31): the entry stays open without one.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="EntryId">The open bank entry with a proposal.</param>
/// <param name="Reason">Why, or null.</param>
[ContractName("bank-entry.reject-proposal")]
[Label("en", "Reject match proposal")]
[Label("et", "Lükka sobitamise ettepanek tagasi")]
public sealed record RejectBankEntryProposal(
    Guid CommandId,
    [Label("en", "Bank entry"), Label("et", "Pangakanne")] Guid EntryId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>One posted line of a bank entry's posting, in the entry's currency and sign.</summary>
/// <param name="Account">The contra account.</param>
/// <param name="Amount">The line's amount as given (VAT included for a normal category), signed like the entry.</param>
/// <param name="Net">The amount without VAT, signed like the entry; what the contra account gets, negated.</param>
/// <param name="Tax">The VAT within (normal) or on top of (reverse charge) the line, signed like the entry; 0 without.</param>
/// <param name="TaxCategory">The tax category, or null.</param>
/// <param name="TaxRate">The rate in percent; 0 without a category.</param>
/// <param name="Description">The line's text, or null.</param>
/// <param name="Dimensions">The line's dimensions, or null.</param>
public sealed record PostedBankEntryLine(
    string Account,
    decimal Amount,
    decimal Net,
    decimal Tax,
    string? TaxCategory,
    decimal TaxRate,
    [AgentVisible(TrustReasons.CompanyText)] string? Description,
    IReadOnlyList<DimensionValueRef>? Dimensions);

/// <summary>
/// One tax line of a bank entry's posting, per tax category and rate, in the purchase sense: positive for money out
/// (VAT to deduct), negative for money in.
/// </summary>
/// <param name="Category">The tax category.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Rate">The rate in percent.</param>
/// <param name="TaxDate">The tax date: the booking date (the reversal's date on a reversal).</param>
/// <param name="Base">The taxable amount in the entry's currency.</param>
/// <param name="Tax">The tax in the entry's currency (charged, or self-assessed for reverse charge).</param>
/// <param name="BaseAccounting">The base in the accounting currency.</param>
/// <param name="TaxAccounting">The tax in the accounting currency.</param>
/// <param name="DeductibleAccount">The deductible VAT account, or null when nothing was booked.</param>
/// <param name="ReverseChargeAccount">The self-assessed VAT account (reverse charge), or null.</param>
public sealed record PostedBankEntryTaxLine(
    string Category,
    TaxTreatment Treatment,
    [Label("en", "Tax rate (%)"), Label("et", "Maksumäär (%)")] decimal Rate,
    DateOnly TaxDate,
    decimal Base,
    decimal Tax,
    decimal BaseAccounting,
    decimal TaxAccounting,
    string? DeductibleAccount,
    string? ReverseChargeAccount);

/// <summary>A bank entry was posted to G/L accounts (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="PostingNo">The posting's number, e.g. <c>BP-1</c>.</param>
/// <param name="PostingDate">The entry's booking date.</param>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="GlAccount">The bank account's G/L account.</param>
/// <param name="Amount">The entry's signed amount.</param>
/// <param name="Currency">The entry's currency.</param>
/// <param name="ExchangeRate">Accounting currency per unit; 1 in the base currency.</param>
/// <param name="Party">The customer or vendor the command named, or null; never on a journal line.</param>
/// <param name="Lines">The lines as posted, in the command's order.</param>
/// <param name="TaxLines">The tax lines per category and rate, in order of first appearance.</param>
/// <param name="VendorId">The vendor the command named, or null (spec bank-web BW79).</param>
/// <param name="Vendor">The vendor's master data as at posting (a party snapshot, as purchase invoices keep), or null without a vendor.</param>
/// <param name="VendorVatTreatment">The vendor's VAT treatment as at posting, or null (without a vendor, or a vendor without one).</param>
/// <param name="VendorDocumentNo">The vendor's document number the command gave, or null.</param>
[ContractName("bank.entry-posted-to-account")]
[Label("et", "Pangakanne kirjendatud kontole")]
public sealed record BankEntryPostedToAccount(
    Guid EntryId,
    string PostingNo,
    DateOnly PostingDate,
    string BankAccount,
    string GlAccount,
    decimal Amount,
    string Currency,
    decimal ExchangeRate,
    PartyRef? Party,
    IReadOnlyList<PostedBankEntryLine> Lines,
    IReadOnlyList<PostedBankEntryTaxLine> TaxLines,
    Guid? VendorId = null,
    [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    PartyVatTreatment? VendorVatTreatment = null,
    string? VendorDocumentNo = null) : Event;

/// <summary>A bank entry's posting was reversed (stream <see cref="BankStreams.Entry"/>); the entry is open again.</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="PostingNo">The reversed posting's number.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="TaxLines">The posting's tax lines with the reversal's date as tax date, amounts as posted (a return counts them negative).</param>
/// <param name="ExchangeRate">The posting's exchange rate; 1 in the base currency.</param>
/// <param name="Lines">The posting's lines, or null.</param>
/// <param name="VendorId">The posting's vendor, or null.</param>
/// <param name="Vendor">The posting's vendor snapshot, so the return reverses the line under the same party.</param>
/// <param name="VendorVatTreatment">The posting's vendor VAT treatment, or null.</param>
/// <param name="VendorDocumentNo">The posting's vendor document number, or null.</param>
[ContractName("bank.entry-posting-reversed")]
[Label("et", "Pangakande kirjendus tühistatud")]
public sealed record BankEntryPostingReversed(
    Guid EntryId,
    string PostingNo,
    DateOnly PostingDate,
    IReadOnlyList<PostedBankEntryTaxLine> TaxLines,
    decimal ExchangeRate = 1m,
    IReadOnlyList<PostedBankEntryLine>? Lines = null,
    Guid? VendorId = null,
    [PersonalData("vendor", nameof(VendorId), Document = true)] PartySnapshot? Vendor = null,
    PartyVatTreatment? VendorVatTreatment = null,
    string? VendorDocumentNo = null) : Event;

/// <summary>An entry's proposal was rejected (stream <see cref="BankStreams.Entry"/>).</summary>
/// <param name="EntryId">The entry.</param>
/// <param name="Rule">The rule of the rejected proposal.</param>
/// <param name="Reason">Why, or null.</param>
[ContractName("bank.entry-proposal-rejected")]
[Label("et", "Sobitamise ettepanek tagasi lükatud")]
public sealed record BankEntryProposalRejected(Guid EntryId, string Rule, [AgentVisible(TrustReasons.CompanyText)] string? Reason) : Event;
