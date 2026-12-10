using NewDay.Kernel;
using NewDay.Modules.Payments;

namespace NewDay.Modules.Banking;

/// <summary>
/// Matching bank entries to payments (spec docs/specs/slice-3/bank.md §4). A payment recorded with a
/// <c>bankEntryId</c> matches the entry in the same transaction (a contributor of the payment commands); an existing
/// payment is linked with <c>bank-entry.match-payment</c>; <c>bank-entry.unmatch</c> and <c>payment.reverse</c> undo a
/// match. The bank module never posts: the payment commands do.
/// </summary>
internal static class BankMatching
{
    /// <summary>
    /// Why <paramref name="payment"/> cannot record or be linked to <paramref name="entry"/>: direction (on
    /// <paramref name="directionField"/>), amount, posting date, bank G/L account and currency. Empty when it fits.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="payment">The payment.</param>
    /// <param name="glAccount">The G/L account of the entry's bank account.</param>
    /// <param name="directionField">The field of the direction error; for a link, every error is on it.</param>
    /// <param name="baseCurrency">
    /// The company's base currency: a payment recorded with a bank amount is compared in it, with its bank amount (spec
    /// fx-payments-write-off FX23); every other payment in its own currency and amount (B32).
    /// </param>
    /// <param name="linking">True for a link: every error names <paramref name="directionField"/>.</param>
    public static IReadOnlyList<TypedError> Mismatches(BankEntryImported entry, PaymentRecorded payment, string glAccount, string directionField, string baseCurrency, bool linking = true)
    {
        ArgumentNullException.ThrowIfNull(payment);
        var facts = payment.BankAmount is { } bankAmount
            ? new PaymentFacts(payment.Direction, bankAmount, payment.PostingDate, payment.BankAccount, baseCurrency, "bankAmount")
            : new PaymentFacts(payment.Direction, payment.Amount, payment.PostingDate, payment.BankAccount, payment.Currency);
        return Mismatches(entry, facts, glAccount, directionField, linking);
    }

    /// <summary>The same checks on the facts of a payment command not yet decided.</summary>
    public static IReadOnlyList<TypedError> Mismatches(BankEntryImported entry, PaymentFacts payment, string glAccount, string directionField, bool linking)
    {
        var errors = new List<TypedError>();
        var moneyIn = entry.Amount > 0m;
        if (moneyIn != (payment.Direction == PaymentDirection.Received))
        {
            errors.Add(new TypedError(
                BankErrors.EntryDirectionMismatch,
                moneyIn
                    ? $"The bank entry is money in ({BankRules.Text(entry.Amount)}); record it as a payment received or a refund from a vendor, not as money paid out."
                    : $"The bank entry is money out ({BankRules.Text(entry.Amount)}); record it as a payment made or a refund to a customer, not as money received.",
                directionField,
                "entry-direction"));
            return errors;
        }

        if (payment.Amount != Math.Abs(entry.Amount))
        {
            errors.Add(new TypedError(
                BankErrors.EntryAmountMismatch,
                $"The payment is {BankRules.Text(payment.Amount)}; the bank entry is {BankRules.Text(Math.Abs(entry.Amount))}.",
                linking ? directionField : payment.AmountField,
                "entry-amount"));
        }

        if (payment.PostingDate != entry.BookingDate)
        {
            errors.Add(new TypedError(
                BankErrors.EntryDateMismatch,
                $"The payment is dated {BankRules.Text(payment.PostingDate)}; the bank booked the entry on {BankRules.Text(entry.BookingDate)}.",
                linking ? directionField : "postingDate",
                "entry-date"));
        }

        if (payment.BankAccount != glAccount)
        {
            errors.Add(new TypedError(
                BankErrors.EntryAccountMismatch,
                $"The payment posts to account {payment.BankAccount}; bank account {entry.BankAccount} posts to {glAccount}.",
                linking ? directionField : "bankAccount",
                "entry-account"));
        }

        if (payment.Currency != entry.Currency)
        {
            errors.Add(new TypedError(
                BankErrors.EntryCurrencyMismatch,
                $"The payment is in {payment.Currency}; the bank entry is in {entry.Currency}.",
                linking ? directionField : payment.AmountField == "bankAmount" ? "bankAmount" : "currency",
                "entry-currency"));
        }

        return errors;
    }

    /// <summary>The entry the payment is matched to now, or null (reads the payment's index row and its entries).</summary>
    public static Guid? MatchedEntryOf(string paymentNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        return (reads.Get<BankPaymentEntryIndex>(BankStreams.PaymentEntry(company, paymentNo))?.EntryIds ?? [])
            .Select(id => (Guid?)id)
            .FirstOrDefault(id => reads.Get<BankEntryState>(BankStreams.Entry(company, id!.Value)) is { Status: BankEntryStatus.Matched } s && s.PaymentNo == paymentNo);
    }

    public static Decision Match(MatchBankEntryToPayment c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var entry = reads.Get<BankEntryState>(BankStreams.Entry(company, c.EntryId));
        var errors = new List<TypedError>();
        if (entry is null)
        {
            return Decision.Refuse(EntryNotFound(c.EntryId, "entryId"));
        }

        if (entry.Status != BankEntryStatus.Open)
        {
            errors.Add(EntryNotOpen(entry, "entryId"));
        }

        errors.AddRange(LinkErrors(entry.Entry, c.PaymentNo, () => BankRules.Account(entry.Entry.BankAccount, reads)?.GlAccount ?? "", reads, out var payment));
        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(BankStreams.Entry(company, c.EntryId), new BankEntryMatched(c.EntryId, payment!.Payment.No, BankMatchKind.Linked));
    }

    /// <summary>
    /// Why the payment <paramref name="paymentNo"/> cannot be linked to the open <paramref name="entry"/> (B35, FX23, FX24),
    /// every error on <c>paymentNo</c>: not found (alone), reversed, the direction, amount, date, account and currency
    /// mismatches, and matched to another entry. Empty when it can. <c>bank-entry.match-payment</c> and the state check of
    /// a proposal to link (docs/specs/bank-entry-rules.md decision 6) share it.
    /// </summary>
    /// <param name="entry">The entry.</param>
    /// <param name="paymentNo">The payment's number.</param>
    /// <param name="glAccount">The G/L account of the entry's bank account, read after the payment.</param>
    /// <param name="reads">The read context.</param>
    /// <param name="payment">The payment, or null when there is none.</param>
    internal static IReadOnlyList<TypedError> LinkErrors(BankEntryImported entry, string? paymentNo, Func<string> glAccount, IReadContext reads, out PaymentState? payment)
    {
        var company = reads.Context.Company;
        payment = string.IsNullOrWhiteSpace(paymentNo) ? null : reads.Get<PaymentState>(PaymentStreams.Payment(company, paymentNo));
        if (payment is null)
        {
            return [new TypedError(PaymentErrors.PaymentNotFound, $"No payment has the number '{paymentNo}'.", "paymentNo", "payment-exists")];
        }

        var errors = new List<TypedError>();
        if (payment.ReversedOn is not null)
        {
            errors.Add(new TypedError(
                BankErrors.EntryPaymentReversed,
                $"Payment {payment.Payment.No} was reversed; a reversed payment matches no bank entry.",
                "paymentNo",
                "payment-not-reversed"));
        }

        errors.AddRange(Mismatches(entry, payment.Payment, glAccount(), "paymentNo", BankRules.Company(reads)?.BaseCurrency ?? ""));
        if (MatchedEntryOf(payment.Payment.No, reads) is { } other && other != entry.EntryId)
        {
            errors.Add(new TypedError(
                BankErrors.EntryPaymentAlreadyMatched,
                $"Payment {payment.Payment.No} is already matched to bank entry {other:D}.",
                "paymentNo",
                "payment-matched-once",
                new SuggestedCommand(BankRules.Name<UnmatchBankEntry>(), "Unmatch the other entry first if it was matched wrongly.")));
        }

        return errors;
    }

    public static Decision Unmatch(UnmatchBankEntry c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var entry = reads.Get<BankEntryState>(BankStreams.Entry(company, c.EntryId));
        if (entry is null)
        {
            return Decision.Refuse(EntryNotFound(c.EntryId, "entryId"));
        }

        return entry is { Status: BankEntryStatus.Matched, PaymentNo: { } paymentNo }
            ? Decision.Emit(BankStreams.Entry(company, c.EntryId), new BankEntryUnmatched(c.EntryId, paymentNo, BankUnmatchReason.Unmatched))
            : Decision.Refuse(new TypedError(BankErrors.EntryNotMatched, $"Bank entry {c.EntryId:D} is not matched to a payment.", "entryId", "entry-matched"));
    }

    private static TypedError EntryNotFound(Guid entryId, string field) =>
        new(BankErrors.EntryNotFound, $"No bank entry has the id {entryId:D}.", field, "entry-exists");

    private static TypedError EntryNotOpen(BankEntryState entry, string field) => BankPostingHandlers.EntryNotOpen(entry, field);

    /// <summary>
    /// The entry named by a payment command's <c>bankEntryId</c> (B30–B33): before the payment is decided, the entry must
    /// exist, be open and fit the command (direction, amount, date, G/L account, currency); once the payment is decided,
    /// the entry is matched to it, an event after the payment's, in the same transaction. Without the field nothing happens.
    /// </summary>
    internal sealed class RecordedPayment :
        ICommandValidator<RecordReceivedPayment>,
        ICommandValidator<RecordMadePayment>,
        ICommandValidator<RecordVendorRefund>,
        ICommandValidator<RecordCustomerRefund>,
        IContributor<RecordReceivedPayment>,
        IContributor<RecordMadePayment>,
        IContributor<RecordVendorRefund>,
        IContributor<RecordCustomerRefund>
    {
        public IEnumerable<TypedError> Validate(RecordReceivedPayment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.BankEntryId, PaymentDirection.Received, command.Amount, command.PostingDate, command.BankAccount, command.Currency, command.BankAmount, reads);
        }

        public IEnumerable<TypedError> Validate(RecordMadePayment command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.BankEntryId, PaymentDirection.Made, command.Amount, command.PostingDate, command.BankAccount, command.Currency, command.BankAmount, reads);
        }

        /// <summary>A refund from a vendor is money in (spec docs/specs/refunds.md RF40-RF41).</summary>
        public IEnumerable<TypedError> Validate(RecordVendorRefund command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.BankEntryId, PaymentDirection.Received, command.Amount, command.PostingDate, command.BankAccount, command.Currency, command.BankAmount, reads);
        }

        /// <summary>A refund to a customer is money out (spec docs/specs/refunds.md RF42).</summary>
        public IEnumerable<TypedError> Validate(RecordCustomerRefund command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Check(command.BankEntryId, PaymentDirection.Made, command.Amount, command.PostingDate, command.BankAccount, command.Currency, command.BankAmount, reads);
        }

        public Contribution Contribute(RecordVendorRefund command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Match(command.BankEntryId, decision, reads);
        }

        public Contribution Contribute(RecordCustomerRefund command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Match(command.BankEntryId, decision, reads);
        }

        public Contribution Contribute(RecordReceivedPayment command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Match(command.BankEntryId, decision, reads);
        }

        public Contribution Contribute(RecordMadePayment command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            return Match(command.BankEntryId, decision, reads);
        }

        private static IReadOnlyList<TypedError> Check(Guid? entryId, PaymentDirection direction, decimal amount, DateOnly postingDate, string bankAccount, string? currency, decimal? bankAmount, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(reads);
            if (bankAmount is not null && NotInBaseCurrency(bankAccount, entryId, reads) is { } foreignAccount)
            {
                return [foreignAccount];
            }

            if (entryId is not { } id)
            {
                return [];
            }

            var entry = reads.Get<BankEntryState>(BankStreams.Entry(reads.Context.Company, id));
            if (entry is null)
            {
                return [EntryNotFound(id, "bankEntryId")];
            }

            if (entry.Status != BankEntryStatus.Open)
            {
                return [EntryNotOpen(entry, "bankEntryId")];
            }

            var account = BankRules.Account(entry.Entry.BankAccount, reads);
            var baseCurrency = BankRules.Company(reads)?.BaseCurrency ?? "";
            var paymentCurrency = string.IsNullOrWhiteSpace(currency) ? baseCurrency : currency;
            // With a bank amount (spec fx-payments-write-off FX20-FX22) the bank moved that amount in the base currency.
            var facts = bankAmount is { } moved
                ? new PaymentFacts(direction, moved, postingDate, bankAccount, baseCurrency, "bankAmount")
                : new PaymentFacts(direction, amount, postingDate, bankAccount, paymentCurrency);
            return Mismatches(entry.Entry, facts, account?.GlAccount ?? "", "bankEntryId", linking: false);
        }

        /// <summary>
        /// A bank amount is the base currency (spec fx-payments-write-off, review of #372): refused when the bank account
        /// the money moved on is in another currency, the entry's bank account when the command names one, and every
        /// company bank account posting to the payment's G/L account. Null when none is.
        /// </summary>
        private static TypedError? NotInBaseCurrency(string glAccount, Guid? entryId, IReadContext reads)
        {
            var company = reads.Context.Company;
            if (BankRules.Company(reads)?.BaseCurrency is not { } baseCurrency)
            {
                return null;
            }

            var codes = new List<string>();
            if (entryId is { } id && reads.Get<BankEntryState>(BankStreams.Entry(company, id)) is { } entry)
            {
                codes.Add(entry.Entry.BankAccount);
            }

            if (!string.IsNullOrWhiteSpace(glAccount))
            {
                codes.AddRange(reads.Get<BankAccountGlState>(BankStreams.AccountGl(company, glAccount))?.BankAccounts ?? []);
            }

            foreach (var code in codes.Distinct(StringComparer.Ordinal))
            {
                if (BankRules.Account(code, reads) is { } account && account.Currency != baseCurrency)
                {
                    return new TypedError(
                        BankErrors.AccountNotBaseCurrency,
                        $"The amount in the account currency is in {baseCurrency}, but bank account {account.Code} is in {account.Currency}.",
                        "bankAmount",
                        "bank-amount-base-currency-account",
                        args: ErrorArgs.Of(("bankAccount", account.Code), ("currency", account.Currency)));
                }
            }

            return null;
        }

        private static Contribution Match(Guid? entryId, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return entryId is { } id && decision.Events.Select(e => e.Event).OfType<PaymentRecorded>().FirstOrDefault() is { } payment
                ? new Contribution([new EmittedEvent(BankStreams.Entry(reads.Context.Company, id), new BankEntryMatched(id, payment.No, BankMatchKind.Recorded))], [], [])
                : Contribution.None;
        }
    }

    /// <summary>
    /// What a payment reversal means to the bank module (B37, B65): a payment in a payment file that was neither sent nor
    /// cancelled is not reversed (cancel the file first); a reversed payment's bank entry is open again.
    /// </summary>
    internal sealed class ReversedPayment : IContributor<ReversePayment>
    {
        public Contribution Contribute(ReversePayment command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PaymentReversed>().FirstOrDefault() is not { } reversed
                || reads.Get<PaymentState>(PaymentStreams.Payment(reads.Context.Company, reversed.No)) is not { } payment)
            {
                return Contribution.None;
            }

            if (PaymentFileHandlers.FileOf(payment.Payment, reads, sentToo: false) is { } file)
            {
                return new Contribution([], [], [new TypedError(
                    BankErrors.FilePaymentInFile,
                    $"Payment {reversed.No} is in payment file {file.File.FileId:D}, which was not sent; cancel the file before reversing the payment.",
                    "paymentNo",
                    "payment-not-in-unsent-file",
                    new SuggestedCommand(BankRules.Name<CancelPaymentFile>(), $"Cancel payment file {file.File.FileId:D}, then reverse {reversed.No}."))]);
            }

            return MatchedEntryOf(reversed.No, reads) is { } entry
                ? new Contribution([new EmittedEvent(BankStreams.Entry(reads.Context.Company, entry), new BankEntryUnmatched(entry, reversed.No, BankUnmatchReason.PaymentReversed))], [], [])
                : Contribution.None;
        }
    }
}

/// <summary>What the bank module compares of a payment with a bank entry.</summary>
/// <param name="Direction">Received or made.</param>
/// <param name="Amount">The amount the bank moved, positive: the payment's amount, or its bank amount when it has one.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="BankAccount">The G/L account the payment posts to.</param>
/// <param name="Currency">The currency of <paramref name="Amount"/>: the payment's, or the base currency with a bank amount.</param>
/// <param name="AmountField">The command field an amount mismatch names when recording.</param>
internal sealed record PaymentFacts(PaymentDirection Direction, decimal Amount, DateOnly PostingDate, string BankAccount, string Currency, string AmountField = "amount");
