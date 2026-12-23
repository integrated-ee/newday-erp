using NewDay.Kernel;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking;

/// <summary>
/// The company bank account with an IBAN (versioned record <see cref="BankStreams.AccountIban"/>), saved with the bank
/// account: what makes an IBAN unique in the company (B4) and how an uploaded statement finds its bank account (B99).
/// An IBAN never changes, so the row never changes either.
/// </summary>
/// <param name="Iban">The IBAN, without spaces, upper case.</param>
/// <param name="BankAccount">The bank account's code.</param>
[Label("en", "Bank account IBAN"), Label("et", "Pangakonto IBAN")]
public sealed record BankAccountIbanState(string Iban, string BankAccount);

/// <summary>
/// The company bank accounts that post to one G/L account (synchronous record projection
/// <see cref="BankStreams.AccountGlCategory"/>, folded by the kernel from the saved versions of the bank account records):
/// how a payment command that names only the G/L account finds the currency of its bank account (spec
/// fx-payments-write-off FX25: a bank amount is for a base-currency account only).
/// </summary>
/// <param name="GlAccount">The G/L account.</param>
/// <param name="BankAccounts">The codes of the bank accounts posting to it, in the order they were set.</param>
public sealed record BankAccountGlState(string GlAccount, IReadOnlyList<string> BankAccounts);

/// <summary>The statements of a bank account imported with one content hash, in import order (synchronous projection of <see cref="BankStatementImported"/>).</summary>
/// <param name="StatementIds">The statement ids; a voided statement stays listed (read its state).</param>
public sealed record BankStatementHashIndex(IReadOnlyList<string> StatementIds);

/// <summary>The entries of a bank account imported with one bank reference, in import order (synchronous projection of <see cref="BankEntryImported"/>).</summary>
/// <param name="EntryIds">The entries; void and duplicate entries stay listed (read their state).</param>
public sealed record BankEntryReferenceIndex(IReadOnlyList<Guid> EntryIds);

/// <summary>The entries ever matched to one payment, in order (synchronous projection of <see cref="BankEntryMatched"/>).</summary>
/// <param name="EntryIds">The entries; an entry unmatched since stays listed (read its state).</param>
public sealed record BankPaymentEntryIndex(IReadOnlyList<Guid> EntryIds);

/// <summary>One payment file of an execution date.</summary>
/// <param name="FileId">The file.</param>
/// <param name="PaymentNos">Its payments.</param>
public sealed record PaymentFileDayEntry(Guid FileId, IReadOnlyList<string> PaymentNos);

/// <summary>
/// The payment files of one execution date (synchronous projection of <see cref="PaymentFileCreated"/>). A payment's
/// posting date is its file's execution date, so the files a payment can be in are all in the row of its date: what
/// keeps a payment in at most one file that is not cancelled, also under concurrency.
/// </summary>
/// <param name="Files">The files, in creation order; a cancelled file stays listed (read its state).</param>
public sealed record PaymentFileDayIndex(IReadOnlyList<PaymentFileDayEntry> Files);

/// <summary>
/// The entries of a company booked in one month, in import order (synchronous projection of <see cref="BankEntryImported"/>).
/// The period-close warning read it until #773; it now reads <see cref="BankOpenEntries"/>, and nothing reads this row.
/// It stays registered until a follow-up removes it.
/// </summary>
/// <param name="EntryIds">The entries; void, duplicate and cleared ones stay listed (read their state).</param>
public sealed record BankEntryMonthIndex(IReadOnlyList<Guid> EntryIds);

/// <summary>The statements of a bank account in import order (synchronous projection of <see cref="BankStatementImported"/>): a statement imported again moves to the end.</summary>
/// <param name="StatementIds">The statement ids; voided ones stay listed (read their state).</param>
public sealed record BankAccountStatementsIndex(IReadOnlyList<string> StatementIds);

/// <summary>The invoice open items of a vendor, in opening order (synchronous projection of <see cref="OpenItemOpened"/>), for the <c>vendor-iban</c> proposal.</summary>
/// <param name="DocumentNos">The items; closed ones stay listed (read their state).</param>
public sealed record VendorInvoiceIndex(IReadOnlyList<string> DocumentNos);

/// <summary>The pure folds of the bank module's projections.</summary>
internal static class BankFolds
{
    /// <summary>The G/L index rows a save of a bank account changes: the old and the new G/L account's, when it changed.</summary>
    public static IReadOnlyList<string> AccountGlKeys(StreamId record, BankAccountState? before, BankAccountState after)
    {
        var company = record.Key[..record.Key.IndexOf(':', StringComparison.Ordinal)];
        if (before is not null && before.GlAccount == after.GlAccount)
        {
            return [];
        }

        var keys = new List<string> { AccountGlKey(company, after.GlAccount) };
        if (before is not null)
        {
            keys.Add(AccountGlKey(company, before.GlAccount));
        }

        return keys;
    }

    /// <summary>One G/L index row after a save: the bank account is listed when it posts to the row's G/L account, otherwise not.</summary>
    public static BankAccountGlState? AccountGl(string key, BankAccountGlState? row, StreamId record, BankAccountState? before, BankAccountState after)
    {
        var company = record.Key[..record.Key.IndexOf(':', StringComparison.Ordinal)];
        var others = (row?.BankAccounts ?? []).Where(code => code != after.Code).ToList();
        if (key == AccountGlKey(company, after.GlAccount))
        {
            others.Add(after.Code);
        }

        return new BankAccountGlState(Uri.UnescapeDataString(key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..]), others);
    }

    private static string AccountGlKey(string company, string glAccount) => company + ":" + Uri.EscapeDataString(glAccount);

    public static BankStatementState? Statement(BankStatementState? state, Event e) => e switch
    {
        BankStatementImported imported => new BankStatementState(imported, false),
        BankStatementVoided when state is not null => state with { Voided = true },
        _ => state,
    };

    public static BankEntryState? Entry(BankEntryState? state, Event e) => e switch
    {
        BankEntryImported imported => new BankEntryState(imported, imported.DuplicateOf is null ? BankEntryStatus.Open : BankEntryStatus.Duplicate, null),
        BankEntryMatched matched when state is not null => state with { Status = BankEntryStatus.Matched, PaymentNo = matched.PaymentNo },
        BankEntryUnmatched when state is not null => state with { Status = BankEntryStatus.Open, PaymentNo = null },
        BankEntryVoided when state is not null => state with { Status = BankEntryStatus.Void, PaymentNo = null },
        BankEntryPostedToAccount posted when state is not null => state with { Status = BankEntryStatus.Posted, PostingNo = posted.PostingNo },
        BankEntryPostingReversed when state is not null => state with { Status = BankEntryStatus.Open, PostingNo = null },
        BankEntryProposalRejected when state is not null => state with { ProposalRejected = true },
        BankEntryProposed proposed when state is not null => state with { Replacement = proposed.Proposal, ReplacementBy = proposed.ProposedBy, ProposalRejected = false },
        _ => state,
    };

    /// <summary>The row key of a statement's bank account.</summary>
    public static string? AccountStatementsKey(StreamId stream, BankStatementImported e) =>
        BankStreams.CompanyOf(stream) is { } company ? company + ":" + Uri.EscapeDataString(e.BankAccount) : null;

    /// <summary>The fold: the statement moved to the end.</summary>
    public static BankAccountStatementsIndex AccountStatements(BankAccountStatementsIndex? row, BankStatementImported e) =>
        new([.. (row?.StatementIds ?? []).Where(s => s != e.StatementId), e.StatementId]);

    /// <summary>The row key of an imported entry's booking month.</summary>
    public static string? EntryMonthKey(StreamId stream, BankEntryImported e) =>
        BankStreams.CompanyOf(stream) is { } company ? BankStreams.EntryMonthKey(company, e.BookingDate) : null;

    /// <summary>The fold: the entry appended once.</summary>
    public static BankEntryMonthIndex EntryMonth(BankEntryMonthIndex? row, BankEntryImported e) =>
        row is not null && row.EntryIds.Contains(e.EntryId) ? row : new([.. row?.EntryIds ?? [], e.EntryId]);

    /// <summary>The row key of a company's setup codes: the company part of the setup stream's key.</summary>
    public static string? SetupCodesKey(StreamId stream) => BankStreams.CompanyOf(stream);

    /// <summary>The fold: the code appended once.</summary>
    public static BankSetupCodes SetupCodes(BankSetupCodes? row, string code) =>
        row is not null && row.Codes.Contains(code, StringComparer.Ordinal) ? row : new([.. row?.Codes ?? [], code]);

    public static PaymentFileState? PaymentFile(PaymentFileState? state, Event e) => e switch
    {
        PaymentFileCreated created => new PaymentFileState(created, created.Version, created.MessageId, PaymentFileStatus.Created),
        PaymentFileRegenerated regenerated when state is not null => state with { Version = regenerated.Version, MessageId = regenerated.MessageId },
        PaymentFileSent when state is not null => state with { Status = PaymentFileStatus.Sent },
        PaymentFileCancelled when state is not null => state with { Status = PaymentFileStatus.Cancelled },
        _ => state,
    };

    public static string? StatementHashKey(StreamId stream, BankStatementImported e) =>
        BankStreams.CompanyOf(stream) is { } company ? BankStreams.StatementHashKey(company, e.BankAccount, e.ContentHash) : null;

    public static BankStatementHashIndex StatementHash(BankStatementHashIndex? row, BankStatementImported e) =>
        new([.. (row?.StatementIds ?? []).Where(s => s != e.StatementId), e.StatementId]);

    public static string? EntryReferenceKey(StreamId stream, BankEntryImported e) =>
        e.BankReference is { Length: > 0 } reference && BankStreams.CompanyOf(stream) is { } company
            ? BankStreams.EntryReferenceKey(company, e.BankAccount, reference)
            : null;

    public static BankEntryReferenceIndex EntryReference(BankEntryReferenceIndex? row, BankEntryImported e) =>
        new([.. (row?.EntryIds ?? []).Where(id => id != e.EntryId), e.EntryId]);

    public static string? PaymentEntryKey(StreamId stream, BankEntryMatched e) =>
        BankStreams.CompanyOf(stream) is { } company ? company + ":" + Uri.EscapeDataString(e.PaymentNo) : null;

    public static BankPaymentEntryIndex PaymentEntry(BankPaymentEntryIndex? row, BankEntryMatched e) =>
        new([.. (row?.EntryIds ?? []).Where(id => id != e.EntryId), e.EntryId]);

    public static string? PaymentFileDayKey(StreamId stream, PaymentFileCreated e) =>
        BankStreams.CompanyOf(stream) is { } company
            ? company + ":" + e.ExecutionDate.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)
            : null;

    public static PaymentFileDayIndex PaymentFileDay(PaymentFileDayIndex? row, PaymentFileCreated e) =>
        new([.. row?.Files ?? [], new PaymentFileDayEntry(e.FileId, [.. e.Transactions.Select(t => t.PaymentNo)])]);

    public static string? VendorInvoiceKey(StreamId stream, OpenItemOpened e) =>
        e.Role == OpenItemRole.Invoice && e.Party.Kind == PaymentStreams.VendorPartyKind && Guid.TryParse(e.Party.Id, out var vendor) && BankStreams.CompanyOf(stream) is { } company
            ? company + ":" + vendor.ToString("D")
            : null;

    public static VendorInvoiceIndex VendorInvoice(VendorInvoiceIndex? row, OpenItemOpened e) =>
        new([.. row?.DocumentNos ?? [], e.DocumentNo]);
}
