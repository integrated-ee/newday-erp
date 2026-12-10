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
        if (BankRules.Company(reads) is not { } company)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var account = BankRules.Account(c.BankAccount, reads);
        if (account is null)
        {
            return Decision.Refuse(BankRules.AccountNotFound(c.BankAccount, "bankAccount"));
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

        if (string.IsNullOrWhiteSpace(c.StatementId))
        {
            errors.Add(new TypedError(BankErrors.StatementIdRequired, "The statement needs the bank's statement id.", "statementId", "statement-id-required"));
        }

        if (c.FromDate > c.ToDate)
        {
            errors.Add(new TypedError(
                BankErrors.StatementDatesInvalid,
                $"The statement runs from {BankRules.Text(c.FromDate)} to {BankRules.Text(c.ToDate)}; the end is before the start.",
                "toDate",
                "statement-dates-ordered"));
        }

        var contentHash = BankStatementHash.Of(c);
        var decimals = BankRules.Decimals(account.Currency, company, reads) ?? 2;
        var lines = c.Lines ?? [];
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line is null)
            {
                errors.Add(new TypedError(BankErrors.StatementAmountInvalid, "A statement line is missing.", BankRules.At("lines", i, "amount"), "line-amount"));
                continue;
            }

            if (line.BookingDate < c.FromDate || line.BookingDate > c.ToDate)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementLineOutsidePeriod,
                    $"Line {i + 1} is booked on {BankRules.Text(line.BookingDate)}, outside the statement's {BankRules.Text(c.FromDate)}–{BankRules.Text(c.ToDate)}.",
                    BankRules.At("lines", i, "bookingDate"),
                    "line-in-statement-period"));
            }

            if (line.Amount == 0m || decimal.Round(line.Amount, decimals) != line.Amount || Math.Abs(line.Amount) >= MaxAmount)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementAmountInvalid,
                    FormattableString.Invariant($"Line {i + 1} has the amount {line.Amount}; a line is not zero and has at most {decimals} decimals ({account.Currency})."),
                    BankRules.At("lines", i, "amount"),
                    "line-amount"));
            }
        }

        if (errors.Count == 0)
        {
            var computed = c.OpeningBalance + lines.Sum(l => l.Amount);
            if (computed != c.ClosingBalance)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementUnbalanced,
                    $"Opening balance {BankRules.Text(c.OpeningBalance)} and the lines give {BankRules.Text(computed)}, not the closing balance {BankRules.Text(c.ClosingBalance)}.",
                    "closingBalance",
                    "statement-balances"));
            }

            var stream = BankStreams.Statement(reads.Context.Company, account.Code, c.StatementId);
            if (reads.Get<BankStatementState>(stream) is { Voided: false })
            {
                errors.Add(new TypedError(
                    BankErrors.StatementDuplicate,
                    $"Statement {c.StatementId} of bank account {account.Code} was already imported.",
                    "statementId",
                    "statement-imported-once",
                    new SuggestedCommand(BankRules.Name<VoidBankStatement>(), "Void the imported statement first if it was the wrong file.")));
            }
            else if (LiveStatementWithHash(account.Code, contentHash, c.StatementId, reads) is { } other)
            {
                errors.Add(new TypedError(
                    BankErrors.StatementDuplicateFile,
                    $"Statement {c.StatementId} has the same content as statement {other} already imported for bank account {account.Code}; it is the same statement under another id.",
                    "statementId",
                    "statement-content-imported-once",
                    new SuggestedCommand(BankRules.Name<VoidBankStatement>(), $"Void statement {other} first if it was imported under the wrong id.")));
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

    /// <summary>Statement amounts stay below this, like payment amounts.</summary>
    private const decimal MaxAmount = 1_000_000_000_000m;

    /// <summary>Another statement of the account, not voided, imported with the same content hash; or null.</summary>
    private static string? LiveStatementWithHash(string bankAccount, string contentHash, string statementId, IReadContext reads) =>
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
