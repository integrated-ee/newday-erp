using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>
/// The records and streams of the bank module. Every key starts with the company id; codes and statement ids are
/// escaped as URI data strings.
/// </summary>
public static class BankStreams
{
    /// <summary>Record category of company bank accounts.</summary>
    public const string AccountCategory = "bank.account";

    /// <summary>Category of statement streams.</summary>
    public const string StatementCategory = "bank.statement";

    /// <summary>Category of bank entry streams.</summary>
    public const string EntryCategory = "bank.entry";

    /// <summary>Category of payment file streams.</summary>
    public const string PaymentFileCategory = "bank.payment-file";

    /// <summary>Record category of the index of company bank accounts by IBAN (<see cref="BankAccountIbanState"/>).</summary>
    public const string AccountIbanCategory = "bank.account-iban";

    /// <summary>Record category of the index of company bank accounts by G/L account (<see cref="BankAccountGlState"/>).</summary>
    public const string AccountGlCategory = "bank.account-gl";

    /// <summary>Synchronous projection of imported statements by bank account and content hash (<see cref="BankStatementHashIndex"/>).</summary>
    public const string StatementHashCategory = "bank.statement-hash";

    /// <summary>Synchronous projection of imported entries by bank account and bank reference (<see cref="BankEntryReferenceIndex"/>).</summary>
    public const string EntryReferenceCategory = "bank.entry-reference";

    /// <summary>Synchronous projection of the entries ever matched to a payment (<see cref="BankPaymentEntryIndex"/>).</summary>
    public const string PaymentEntryCategory = "bank.payment-entry";

    /// <summary>Synchronous projection of the payment files of an execution date (<see cref="PaymentFileDayIndex"/>).</summary>
    public const string PaymentFileDayCategory = "bank.payment-file-day";

    /// <summary>Synchronous projection of a vendor's invoice open items (<see cref="VendorInvoiceIndex"/>), for the <c>vendor-iban</c> proposal.</summary>
    public const string VendorInvoiceCategory = "bank.vendor-invoices";

    /// <summary>Category of pending bank imports handed on from the inbox (<see cref="BankImportProposalState"/>, spec inbox-hand-on §2).</summary>
    public const string ImportProposalCategory = "bank.import-proposal";

    /// <summary>Record category of the journal entries bank postings posted (<see cref="BankPostingJournal"/>, spec bank-web), one per posting number.</summary>
    public const string PostingCategory = "bank.posting";

    /// <summary>Synchronous projection of the customer posting group codes a company created (<see cref="BankSetupCodes"/>).</summary>
    public const string CustomerGroupCodesCategory = "bank.customer-group-codes";

    /// <summary>Synchronous projection of the vendor posting group codes a company created (<see cref="BankSetupCodes"/>).</summary>
    public const string VendorGroupCodesCategory = "bank.vendor-group-codes";

    /// <summary>Synchronous projection of the tax category codes a company created (<see cref="BankSetupCodes"/>).</summary>
    public const string TaxCategoryCodesCategory = "bank.tax-category-codes";

    /// <summary>Synchronous projection of a company's entries by booking month (<see cref="BankEntryMonthIndex"/>); no longer read since #773 (the close reads <see cref="BankOpenEntries"/>).</summary>
    public const string EntryMonthCategory = "bank.entry-month";

    /// <summary>Synchronous projection of the statements of a bank account in import order (<see cref="BankAccountStatementsIndex"/>).</summary>
    public const string AccountStatementsCategory = "bank.account-statements";

    /// <summary>The row of a bank account's statements in import order.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    public static StreamId AccountStatements(CompanyId company, string bankAccount) => StreamId.For(AccountStatementsCategory, Key(company, Uri.EscapeDataString(bankAccount)));

    /// <summary>The journal a bank posting posted.</summary>
    /// <param name="company">The company.</param>
    /// <param name="postingNo">The posting number, e.g. <c>BP-1</c>.</param>
    public static StreamId Posting(CompanyId company, string postingNo) => StreamId.For(PostingCategory, Key(company, Uri.EscapeDataString(postingNo)));

    /// <summary>The row of a company's setup codes of one kind.</summary>
    /// <param name="category">One of the code categories, e.g. <see cref="CustomerGroupCodesCategory"/>.</param>
    /// <param name="company">The company.</param>
    public static StreamId SetupCodes(string category, CompanyId company) => StreamId.For(category, company.Value.ToString("D"));

    /// <summary>The row of a company's entries booked in one month.</summary>
    /// <param name="company">The company.</param>
    /// <param name="month">Any day of the month.</param>
    public static StreamId EntryMonth(CompanyId company, DateOnly month) => StreamId.For(EntryMonthCategory, EntryMonthKey(company.Value.ToString("D"), month));

    internal static string EntryMonthKey(string company, DateOnly month) =>
        company + ":" + month.ToString("yyyy-MM", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>A company bank account's record.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The bank account's code.</param>
    public static StreamId Account(CompanyId company, string code) => StreamId.For(AccountCategory, Key(company, Uri.EscapeDataString(code)));

    /// <summary>A statement's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="statementId">The statement id.</param>
    public static StreamId Statement(CompanyId company, string bankAccount, string statementId) =>
        StreamId.For(StatementCategory, Key(company, Uri.EscapeDataString(bankAccount) + ":" + Uri.EscapeDataString(statementId)));

    /// <summary>A bank entry's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="entryId">The entry id (<see cref="BankEntries.Id"/>).</param>
    public static StreamId Entry(CompanyId company, Guid entryId) => StreamId.For(EntryCategory, Key(company, entryId.ToString("D")));

    /// <summary>A payment file's stream.</summary>
    /// <param name="company">The company.</param>
    /// <param name="fileId">The file id.</param>
    public static StreamId PaymentFile(CompanyId company, Guid fileId) => StreamId.For(PaymentFileCategory, Key(company, fileId.ToString("D")));

    /// <summary>The index row of a company bank account IBAN.</summary>
    /// <param name="company">The company.</param>
    /// <param name="iban">The IBAN, without spaces, upper case.</param>
    public static StreamId AccountIban(CompanyId company, string iban) => StreamId.For(AccountIbanCategory, Key(company, Uri.EscapeDataString(iban)));

    /// <summary>The index row of the company bank accounts posting to one G/L account.</summary>
    /// <param name="company">The company.</param>
    /// <param name="glAccount">The G/L account number.</param>
    public static StreamId AccountGl(CompanyId company, string glAccount) => StreamId.For(AccountGlCategory, Key(company, Uri.EscapeDataString(glAccount)));

    /// <summary>The row of the statements of a bank account with one content hash.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="contentHash">The content hash, e.g. <c>sha256:…</c>.</param>
    public static StreamId StatementHash(CompanyId company, string bankAccount, string contentHash) =>
        StreamId.For(StatementHashCategory, StatementHashKey(company.Value.ToString("D"), bankAccount, contentHash));

    /// <summary>The row of the entries of a bank account with one bank reference.</summary>
    /// <param name="company">The company.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="bankReference">The bank's reference of the entry.</param>
    public static StreamId EntryReference(CompanyId company, string bankAccount, string bankReference) =>
        StreamId.For(EntryReferenceCategory, EntryReferenceKey(company.Value.ToString("D"), bankAccount, bankReference));

    /// <summary>The row of the entries matched to a payment.</summary>
    /// <param name="company">The company.</param>
    /// <param name="paymentNo">The payment number.</param>
    public static StreamId PaymentEntry(CompanyId company, string paymentNo) => StreamId.For(PaymentEntryCategory, Key(company, Uri.EscapeDataString(paymentNo)));

    /// <summary>The row of the payment files of an execution date.</summary>
    /// <param name="company">The company.</param>
    /// <param name="executionDate">The execution date.</param>
    public static StreamId PaymentFileDay(CompanyId company, DateOnly executionDate) =>
        StreamId.For(PaymentFileDayCategory, Key(company, executionDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The row of a vendor's invoice open items.</summary>
    /// <param name="company">The company.</param>
    /// <param name="vendorId">The vendor.</param>
    public static StreamId VendorInvoices(CompanyId company, Guid vendorId) => StreamId.For(VendorInvoiceCategory, Key(company, vendorId.ToString("D")));

    /// <summary>A pending bank import's stream, <c>bank.import-proposal/{company}:{proposal id "D"}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="proposalId">The proposal (the inbox item's id).</param>
    public static StreamId ImportProposal(CompanyId company, Guid proposalId) => StreamId.For(ImportProposalCategory, Key(company, proposalId.ToString("D")));

    internal static string StatementHashKey(string company, string bankAccount, string contentHash) =>
        company + ":" + Uri.EscapeDataString(bankAccount) + ":" + Uri.EscapeDataString(contentHash);

    internal static string EntryReferenceKey(string company, string bankAccount, string bankReference) =>
        company + ":" + Uri.EscapeDataString(bankAccount) + ":" + Uri.EscapeDataString(bankReference);

    /// <summary>The company part of a stream key <c>{company}:…</c>, or null.</summary>
    internal static string? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    private static string Key(CompanyId company, string part) => company.Value.ToString("D") + ":" + part;
}
