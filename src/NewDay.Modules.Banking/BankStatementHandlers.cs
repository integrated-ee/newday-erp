using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Banking;

/// <summary>
/// Handlers of statements (spec docs/specs/slice-3/bank.md §2): a statement is checked against its bank account and its
/// own balances, imported once per statement id and content hash, and each line becomes a bank entry with a
/// proposal of the company's rule <c>bank.entry-proposal</c> (<see cref="BankEntryProposing"/>). Importing posts nothing; voiding is its compensating command.
/// </summary>
internal static class BankStatementHandlers
{
    public static Decision Import(ImportBankStatement c, IReadContext reads) => Import(c, reads, []);

    /// <summary>
    /// <see cref="Import(ImportBankStatement, IReadContext)"/> of one statement of a file whose earlier statements are
    /// imported in the same commit (spec inbox-hand-on IN71): <paramref name="earlier"/> holds the entries those
    /// statements gave per bank account and bank reference, so a reference repeated across them marks a duplicate as it
    /// does within one statement. Updated with this statement's entries.
    /// </summary>
    internal static Decision Import(ImportBankStatement c, IReadContext reads, Dictionary<(string BankAccount, string Reference), Guid> earlier)
    {
        var (account, errors) = Check(c, reads);
        if (account is null)
        {
            return Decision.Refuse(errors);
        }

        var contentHash = BankStatementHash.Of(c);
        var lines = c.Lines ?? [];
        if (errors.Count == 0)
        {
            if (Unbalanced(c.OpeningBalance, lines, c.ClosingBalance) is { } unbalanced)
            {
                errors.Add(unbalanced);
            }

            if (DuplicateOf(account.Code, c.StatementId, contentHash, reads) is { } duplicate)
            {
                errors.Add(duplicate);
            }

            // The line cap (bank.md decision 28, #787): the last check, so it is reported only when every other passed and
            // no per-line read has run. It bounds the plan's footprint; a longer statement is imported in parts.
            if (errors.Count == 0 && lines.Count > BankStatementParts.MaxLines)
            {
                errors.Add(BankStatementParts.TooManyLines(c.StatementId));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var credits = lines.Where(l => l.Amount > 0).Sum(l => l.Amount);
        var debits = -lines.Where(l => l.Amount < 0).Sum(l => l.Amount);
        var decision = Decision.Emit(
            BankStreams.Statement(reads.Context.Company, account.Code, c.StatementId),
            new BankStatementImported(account.Code, c.StatementId, account.Iban, account.Currency, c.FromDate, c.ToDate, c.OpeningBalance, c.ClosingBalance, credits, debits, lines.Count, contentHash));
        BankProposalFacts.Prefetch(account.Code, lines, reads);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var id = BankEntries.Id(reads.Context.Tenant, reads.Context.Company, account.Code, c.StatementId, i + 1);
            var reference = Text(line.BankReference);
            Guid? duplicateOf = null;
            if (reference is not null)
            {
                duplicateOf = earlier.TryGetValue((account.Code, reference), out var first) ? first : LiveEntryWithReference(account.Code, reference, id, reads);
                earlier.TryAdd((account.Code, reference), id);
            }

            var entry = new BankEntryImported(
                id,
                account.Code,
                c.StatementId,
                i + 1,
                line.BookingDate,
                line.ValueDate,
                line.Amount,
                account.Currency,
                reference,
                Text(line.EndToEndId),
                Text(line.CounterpartyName),
                Text(line.CounterpartyIban) is { } iban ? BankIdentifiers.Compact(iban) : null,
                Text(line.Reference),
                Text(line.RemittanceText),
                duplicateOf,
                null);
            if (duplicateOf is null)
            {
                // The company's rule bank.entry-proposal (docs/specs/bank-entry-rules.md decision 1); a duplicate is not asked.
                entry = entry with { Proposal = BankEntryProposing.AtImport(entry, account, reads, out var refusal) };
                if (refusal is not null)
                {
                    return Decision.Refuse(refusal);
                }
            }

            decision = decision.AndEmit(BankStreams.Entry(reads.Context.Company, id), entry);
        }

        return decision;
    }

    public static Decision Void(VoidBankStatement c, IReadContext reads)
    {
        if (BankRules.Company(reads) is null)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(new TypedError(BankErrors.StatementReasonRequired, "Voiding a statement needs a reason.", "reason", "reason-required"));
        }

        var stream = string.IsNullOrWhiteSpace(c.BankAccount) || string.IsNullOrWhiteSpace(c.StatementId)
            ? (StreamId?)null
            : BankStreams.Statement(reads.Context.Company, c.BankAccount, c.StatementId);
        var state = stream is { } s ? reads.Get<BankStatementState>(s) : null;
        if (state is null)
        {
            errors.Add(new TypedError(
                BankErrors.StatementNotFound,
                $"Bank account {c.BankAccount} has no imported statement {c.StatementId}.",
                "statementId",
                "statement-exists"));
            return Decision.Refuse(errors);
        }

        if (state.Voided)
        {
            errors.Add(new TypedError(BankErrors.StatementAlreadyVoid, $"Statement {c.StatementId} is already void.", "statementId", "void-once"));
            return Decision.Refuse(errors);
        }

        var statement = state.Statement;
        var entries = Enumerable.Range(1, statement.LineCount)
            .Select(line => BankEntries.Id(reads.Context.Tenant, reads.Context.Company, statement.BankAccount, statement.StatementId, line))
            .Select(id => (Id: id, State: reads.Get<BankEntryState>(BankStreams.Entry(reads.Context.Company, id))))
            .ToArray();
        var matched = entries.Where(e => e.State?.Status == BankEntryStatus.Matched).ToArray();
        var posted = entries.Where(e => e.State?.Status == BankEntryStatus.Posted).ToArray();
        if (matched.Length > 0)
        {
            errors.Add(new TypedError(
                BankErrors.StatementHasMatchedEntries,
                $"Statement {statement.StatementId} has entries matched to payments ({string.Join(", ", matched.Select(m => m.State!.PaymentNo))}); unmatch them first.",
                "statementId",
                "void-unmatched-only",
                new SuggestedCommand(BankRules.Name<UnmatchBankEntry>(), "Unmatch every matched entry of the statement, then void it.")));
        }
        else if (posted.Length > 0)
        {
            // A posted entry is cleared like a matched one (spec bank-web BW25): reverse its posting first.
            errors.Add(new TypedError(
                BankErrors.StatementHasMatchedEntries,
                $"Statement {statement.StatementId} has entries posted to accounts ({string.Join(", ", posted.Select(m => m.State!.PostingNo))}); reverse the postings first.",
                "statementId",
                "void-unmatched-only",
                new SuggestedCommand(BankRules.Name<ReverseBankEntryPosting>(), "Reverse every posting of the statement's entries, then void it.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision.Emit(stream!.Value, new BankStatementVoided(statement.BankAccount, statement.StatementId, c.Reason.Trim()));
        return entries.Aggregate(decision, (d, e) => d.AndEmit(BankStreams.Entry(reads.Context.Company, e.Id), new BankEntryVoided(e.Id)));
    }

    /// <summary>
    /// The checks of <c>bank-statement.import</c> that read no per-line state (B16, B17 and a blocked account): the
    /// company and bank account, then the account's IBAN and currency and the statement's own content
    /// (<see cref="CheckContent"/>). The account is null when the command is refused before any other check (no company,
    /// no account); the errors are then that refusal.
    /// </summary>
    internal static (BankAccountState? Account, List<TypedError> Errors) Check(ImportBankStatement c, IReadContext reads)
    {
        if (BankRules.Company(reads) is not { } company)
        {
            return (null, [BankRules.CompanyNotFound()]);
        }

        var account = BankRules.Account(c.BankAccount, reads);
        if (account is null)
        {
            return (null, [BankRules.AccountNotFound(c.BankAccount, "bankAccount")]);
        }

        var errors = new List<TypedError>();
        if (account.Blocked)
        {
            errors.Add(BankRules.AccountBlocked(account.Code, "bankAccount"));
        }

        if (BankIdentifiers.Compact(c.Iban) != account.Iban)
        {
            errors.Add(new TypedError(
                BankErrors.StatementIbanMismatch,
                $"The statement is for IBAN {c.Iban}; bank account {account.Code} is {account.Iban}.",
                "iban",
                "statement-iban-matches"));
        }

        if (c.Currency != account.Currency)
        {
            errors.Add(new TypedError(
                BankErrors.StatementCurrencyMismatch,
                $"The statement is in {c.Currency}; bank account {account.Code} is in {account.Currency}.",
                "currency",
                "statement-currency-matches"));
        }

        CheckContent(c.StatementId, c.FromDate, c.ToDate, c.Lines, BankRules.Decimals(account.Currency, company, reads) ?? 2, account.Currency, errors);
        return (account, errors);
    }

    /// <summary>
    /// The checks of a statement's own content, which read no state (B17): a statement id, the dates in order, and each
    /// line inside the period with a non-zero amount of at most <paramref name="decimals"/> decimals. Shared by the import
    /// and <see cref="BankStatementParts.Split"/>, so both judge a statement alike.
    /// </summary>
    internal static void CheckContent(string? statementId, DateOnly from, DateOnly to, IReadOnlyList<BankStatementLine>? lines, int decimals, string? currency, List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(statementId))
        {
            errors.Add(new TypedError(BankErrors.StatementIdRequired, "The statement needs the bank's statement id.", "statementId", "statement-id-required"));
        }

        if (from > to)
        {
            errors.Add(new TypedError(
                BankErrors.StatementDatesInvalid,
                $"The statement runs from {BankRules.Text(from)} to {BankRules.Text(to)}; the end is before the start.",
                "toDate",
                "statement-dates-ordered"));
        }

        lines ??= [];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line is null)
            {
                errors.Add(new TypedError(BankErrors.StatementAmountInvalid, "A statement line is missing.", BankRules.At("lines", i, "amount"), "line-amount"));
                continue;
            }

            if (line.BookingDate < from || line.BookingDate > to)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementLineOutsidePeriod,
                    $"Line {i + 1} is booked on {BankRules.Text(line.BookingDate)}, outside the statement's {BankRules.Text(from)}–{BankRules.Text(to)}.",
                    BankRules.At("lines", i, "bookingDate"),
                    "line-in-statement-period"));
            }

            if (line.Amount == 0m || decimal.Round(line.Amount, decimals) != line.Amount || Math.Abs(line.Amount) >= MaxAmount)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementAmountInvalid,
                    FormattableString.Invariant($"Line {i + 1} has the amount {line.Amount}; a line is not zero and has at most {decimals} decimals ({currency})."),
                    BankRules.At("lines", i, "amount"),
                    "line-amount"));
            }
        }
    }

    /// <summary><c>bank-statement.unbalanced</c> when opening plus the lines is not the closing balance (B12); otherwise null.</summary>
    internal static TypedError? Unbalanced(decimal opening, IReadOnlyList<BankStatementLine> lines, decimal closing)
    {
        var computed = opening + lines.Sum(l => l.Amount);
        return computed == closing
            ? null
            : new TypedError(
                BankErrors.StatementUnbalanced,
                $"Opening balance {BankRules.Text(opening)} and the lines give {BankRules.Text(computed)}, not the closing balance {BankRules.Text(closing)}.",
                "closingBalance",
                "statement-balances");
    }

    /// <summary><c>bank-statement.duplicate</c>: a statement of the account under this id is imported and not void (B13).</summary>
    internal static TypedError Duplicate(string statementId, string bankAccount) => new(
        BankErrors.StatementDuplicate,
        $"Statement {statementId} of bank account {bankAccount} was already imported.",
        "statementId",
        "statement-imported-once",
        new SuggestedCommand(BankRules.Name<VoidBankStatement>(), "Void the imported statement first if it was the wrong file."));

    /// <summary><c>bank-statement.duplicate-file</c>: statement <paramref name="other"/> of the account has the same content and is not void (B14).</summary>
    internal static TypedError DuplicateFile(string statementId, string other, string bankAccount) => new(
        BankErrors.StatementDuplicateFile,
        $"Statement {statementId} has the same content as statement {other} already imported for bank account {bankAccount}; it is the same statement under another id.",
        "statementId",
        "statement-content-imported-once",
        new SuggestedCommand(BankRules.Name<VoidBankStatement>(), $"Void statement {other} first if it was imported under the wrong id."));

    /// <summary>Statement amounts stay below this, like payment amounts.</summary>
    private const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>
    /// <c>bank-statement.duplicate</c> when the account has a statement <paramref name="statementId"/> that is not void
    /// (B13), else <c>bank-statement.duplicate-file</c> when another one, not void, has <paramref name="contentHash"/>
    /// (B14); otherwise null. The import's check, also run by the upload on a whole statement over the cap before it is
    /// split (bank.md decision 28), through a read of committed state.
    /// </summary>
    internal static TypedError? DuplicateOf(string bankAccount, string statementId, string contentHash, IReadContext reads)
    {
        if (!string.IsNullOrWhiteSpace(statementId) && LiveStatement(bankAccount, statementId, reads) is not null)
        {
            return Duplicate(statementId, bankAccount);
        }

        return LiveStatementWithHash(bankAccount, contentHash, statementId, reads) is { } other
            ? DuplicateFile(statementId, other, bankAccount)
            : null;
    }

    /// <summary>The account's statement <paramref name="statementId"/> when it is imported and not void; otherwise null.</summary>
    internal static BankStatementState? LiveStatement(string bankAccount, string statementId, IReadContext reads) =>
        reads.Get<BankStatementState>(BankStreams.Statement(reads.Context.Company, bankAccount, statementId)) is { Voided: false } live ? live : null;

    /// <summary>Another statement of the account, not voided, imported with the same content hash; or null.</summary>
    internal static string? LiveStatementWithHash(string bankAccount, string contentHash, string statementId, IReadContext reads) =>
        (reads.Get<BankStatementHashIndex>(BankStreams.StatementHash(reads.Context.Company, bankAccount, contentHash))?.StatementIds ?? [])
            .Where(id => id != statementId)
            .FirstOrDefault(id => reads.Get<BankStatementState>(BankStreams.Statement(reads.Context.Company, bankAccount, id)) is { Voided: false });

    /// <summary>The first entry of the account with the bank reference that is neither void nor itself a duplicate (and not <paramref name="self"/>); or null.</summary>
    private static Guid? LiveEntryWithReference(string bankAccount, string reference, Guid self, IReadContext reads) =>
        (reads.Get<BankEntryReferenceIndex>(BankStreams.EntryReference(reads.Context.Company, bankAccount, reference))?.EntryIds ?? [])
            .Where(id => id != self)
            .Select(id => (Guid?)id)
            .FirstOrDefault(id => reads.Get<BankEntryState>(BankStreams.Entry(reads.Context.Company, id!.Value)) is { Status: BankEntryStatus.Open or BankEntryStatus.Matched or BankEntryStatus.Posted });

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
