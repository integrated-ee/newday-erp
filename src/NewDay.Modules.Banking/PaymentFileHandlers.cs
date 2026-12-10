using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Banking;

/// <summary>
/// Handlers of payment files (spec docs/specs/slice-3/bank.md §5): built by a person from payments made from one bank
/// account on one execution date, each to a vendor bank account in effect when the file is generated; regenerated with a
/// reason (never to an account no longer in effect), marked sent, or cancelled. Files post nothing.
/// </summary>
internal static class PaymentFileHandlers
{
    /// <summary>The longest unstructured remittance text of a credit transfer (ISO 20022 <c>Ustrd</c>).</summary>
    public const int MaxRemittanceLength = 140;

    public static Decision Create(CreatePaymentFile c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(NeedsPerson());
        }

        if (BankRules.Company(reads) is not { } company)
        {
            return Decision.Refuse(BankRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var stream = BankStreams.PaymentFile(reads.Context.Company, c.FileId);
        if (c.FileId == Guid.Empty || reads.Get<PaymentFileState>(stream) is not null)
        {
            errors.Add(new TypedError(
                BankErrors.FileExists,
                c.FileId == Guid.Empty ? "A payment file needs an id." : $"Payment file {c.FileId:D} already exists.",
                "fileId",
                "file-id-unique"));
        }

        var account = BankRules.Account(c.BankAccount, reads);
        if (account is null)
        {
            errors.Add(BankRules.AccountNotFound(c.BankAccount, "bankAccount"));
        }
        else if (account.Blocked)
        {
            errors.Add(BankRules.AccountBlocked(account.Code, "bankAccount"));
        }

        var lines = c.Lines ?? [];
        if (lines.Count == 0)
        {
            errors.Add(new TypedError(BankErrors.FileNoLines, "A payment file needs at least one payment.", "lines", "file-has-lines"));
        }

        var transactions = new List<PaymentFileTransaction>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var field = BankRules.At("lines", i, "paymentNo");
            var payment = line is null || string.IsNullOrWhiteSpace(line.PaymentNo) ? null : reads.Get<PaymentState>(PaymentStreams.Payment(reads.Context.Company, line.PaymentNo));
            if (payment is null)
            {
                errors.Add(new TypedError(PaymentErrors.PaymentNotFound, $"No payment has the number '{line?.PaymentNo}'.", field, "payment-exists"));
                continue;
            }

            if (!seen.Add(payment.Payment.No))
            {
                errors.Add(new TypedError(BankErrors.FileDuplicatePayment, $"Payment {payment.Payment.No} is named twice.", field, "payment-once-per-file"));
                continue;
            }

            if (account is not null && Line(payment, line!, i, account, c.ExecutionDate, reads, errors) is { } transaction)
            {
                transactions.Add(transaction);
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var messageId = PaymentFiles.MessageId(c.FileId, 1);
        return Decision.Emit(stream, new PaymentFileCreated(
            c.FileId,
            account!.Code,
            company.Name,
            account.Iban,
            account.Bic,
            account.Currency,
            c.ExecutionDate,
            messageId,
            1,
            transactions.Count,
            transactions.Sum(t => t.Amount),
            transactions));
    }

    public static Decision Regenerate(RegeneratePaymentFile c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(NeedsPerson());
        }

        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(ReasonRequired());
        }

        var (state, refusal) = Find(c.FileId, reads);
        if (state is null)
        {
            return Decision.Refuse([.. errors, refusal!]);
        }

        if (NotChangeable(state) is { } closed)
        {
            errors.Add(closed);
        }

        // A regeneration never sends money to an account that is no longer in effect (B62): cancel and create a new file.
        var company = reads.Context.Company;
        for (var i = 0; i < state.File.Transactions.Count; i++)
        {
            var t = state.File.Transactions[i];
            var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, t.VendorId));
            if (vendor is null || !vendor.BankAccounts.Any(a => a.Iban == t.Iban))
            {
                errors.Add(new TypedError(
                    BankErrors.FileIbanNotConfirmed,
                    $"IBAN {t.Iban} of payment {t.PaymentNo} is no longer a bank account of the vendor in effect; cancel the file and create a new one.",
                    BankRules.At("lines", i, "iban"),
                    "iban-in-effect",
                    new SuggestedCommand(BankRules.Name<CancelPaymentFile>(), "Cancel this file and create a new one with the accounts now in effect.")));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var version = state.Version + 1;
        return Decision.Emit(
            BankStreams.PaymentFile(company, c.FileId),
            new PaymentFileRegenerated(c.FileId, version, PaymentFiles.MessageId(c.FileId, version), c.Reason.Trim()));
    }

    public static Decision MarkSent(MarkPaymentFileSent c, IReadContext reads)
    {
        var (state, refusal) = Find(c.FileId, reads);
        if (state is null)
        {
            return Decision.Refuse(refusal!);
        }

        return NotChangeable(state) is { } closed
            ? Decision.Refuse(closed)
            : Decision.Emit(BankStreams.PaymentFile(reads.Context.Company, c.FileId), new PaymentFileSent(c.FileId));
    }

    public static Decision Cancel(CancelPaymentFile c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(ReasonRequired());
        }

        var (state, refusal) = Find(c.FileId, reads);
        if (state is null)
        {
            return Decision.Refuse([.. errors, refusal!]);
        }

        if (NotChangeable(state) is { } closed)
        {
            errors.Add(closed);
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(BankStreams.PaymentFile(reads.Context.Company, c.FileId), new PaymentFileCancelled(c.FileId, c.Reason.Trim()));
    }

    /// <summary>
    /// The file that holds <paramref name="payment"/> and was not cancelled (with <paramref name="sentToo"/> false: neither
    /// sent), or null. Files of a payment are in the row of its posting date (a file's execution date is its payments' date).
    /// </summary>
    public static PaymentFileState? FileOf(PaymentRecorded payment, IReadContext reads, bool sentToo)
    {
        var company = reads.Context.Company;
        return (reads.Get<PaymentFileDayIndex>(BankStreams.PaymentFileDay(company, payment.PostingDate))?.Files ?? [])
            .Where(f => f.PaymentNos.Contains(payment.No, StringComparer.Ordinal))
            .Select(f => reads.Get<PaymentFileState>(BankStreams.PaymentFile(company, f.FileId)))
            .OfType<PaymentFileState>()
            .FirstOrDefault(f => f.Status == PaymentFileStatus.Created || (sentToo && f.Status == PaymentFileStatus.Sent));
    }

    /// <summary>The credit transfer of one line, or null with its errors added.</summary>
    private static PaymentFileTransaction? Line(PaymentState state, PaymentFileLine line, int i, BankAccountState account, DateOnly executionDate, IReadContext reads, List<TypedError> errors)
    {
        var payment = state.Payment;
        var field = BankRules.At("lines", i, "paymentNo");
        var before = errors.Count;
        if (payment.Direction != PaymentDirection.Made)
        {
            errors.Add(new TypedError(BankErrors.FileNotAPaymentMade, $"{payment.No} is money received, not a payment made.", field, "payments-made-only"));
            return null;
        }

        if (payment.Party.Kind != PaymentStreams.VendorPartyKind)
        {
            // A refund to a customer is money out, but customers have no confirmed bank accounts (spec docs/specs/refunds.md RF47).
            errors.Add(new TypedError(BankErrors.FileNotAVendorPayment, $"{payment.No} is a refund to a customer; only payments made to vendors can go in a payment file.", field, "payments-to-vendors-only"));
            return null;
        }

        if (state.ReversedOn is not null)
        {
            errors.Add(new TypedError(BankErrors.FilePaymentReversed, $"Payment {payment.No} was reversed.", field, "payment-not-reversed"));
        }

        if (payment.BankAccount != account.GlAccount)
        {
            errors.Add(new TypedError(
                BankErrors.FileBankAccountMismatch,
                $"Payment {payment.No} was made from account {payment.BankAccount}; bank account {account.Code} posts to {account.GlAccount}.",
                field,
                "payment-from-bank-account"));
        }

        if (payment.Currency != account.Currency)
        {
            errors.Add(new TypedError(
                BankErrors.FileCurrencyMismatch,
                $"Payment {payment.No} is in {payment.Currency}; bank account {account.Code} is in {account.Currency}.",
                field,
                "payment-in-account-currency"));
        }

        if (payment.PostingDate != executionDate)
        {
            errors.Add(new TypedError(
                BankErrors.FileDateMismatch,
                $"Payment {payment.No} is dated {BankRules.Text(payment.PostingDate)}; the file executes on {BankRules.Text(executionDate)}.",
                field,
                "payment-on-execution-date"));
        }

        if (payment.Reference is { Length: > PaymentFiles.MaxMessageIdLength } longReference)
        {
            errors.Add(new TypedError(
                BankErrors.FileReferenceTooLong,
                FormattableString.Invariant($"Payment {payment.No} quotes the reference '{longReference}' of {longReference.Length} characters; a payment file carries at most {PaymentFiles.MaxMessageIdLength}."),
                field,
                "reference-max-35"));
        }

        if (FileOf(payment, reads, sentToo: true) is { } file)
        {
            errors.Add(new TypedError(
                BankErrors.FilePaymentInFile,
                $"Payment {payment.No} is already in payment file {file.File.FileId:D}.",
                field,
                "payment-in-one-file",
                new SuggestedCommand(BankRules.Name<CancelPaymentFile>(), $"Cancel payment file {file.File.FileId:D} first if the payment belongs in this one.")));
        }

        var company = reads.Context.Company;
        var vendor = payment.Party.Kind == PurchaseStreams.VendorPartyKind && Guid.TryParse(payment.Party.Id, out var vendorId)
            ? reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendorId))
            : null;
        VendorBankAccount? creditor = null;
        if (vendor is null || vendor.BankAccounts.Count == 0)
        {
            errors.Add(new TypedError(
                BankErrors.FileVendorHasNoBankAccount,
                $"The vendor of payment {payment.No} has no bank account in effect; a pending account is never paid.",
                field,
                "vendor-account-in-effect",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(RequestVendorBankAccountChange))!, "Request the vendor's bank account and have it called back and confirmed.")));
        }
        else if (!string.IsNullOrWhiteSpace(line.Iban))
        {
            var iban = BankIdentifiers.Compact(line.Iban);
            creditor = vendor.BankAccounts.FirstOrDefault(a => a.Iban == iban);
            if (creditor is null)
            {
                errors.Add(new TypedError(
                    BankErrors.FileIbanNotConfirmed,
                    $"IBAN {iban} is not a bank account of vendor {vendor.Name} in effect; only confirmed accounts are paid.",
                    BankRules.At("lines", i, "iban"),
                    "iban-in-effect"));
            }
        }
        else if (vendor.BankAccounts.Count > 1)
        {
            errors.Add(new TypedError(
                BankErrors.FileIbanRequired,
                $"Vendor {vendor.Name} has {vendor.BankAccounts.Count} bank accounts in effect; name the IBAN to pay to.",
                BankRules.At("lines", i, "iban"),
                "iban-named"));
        }
        else
        {
            creditor = vendor.BankAccounts[0];
        }

        if (errors.Count > before)
        {
            return null;
        }

        var reference = payment.Reference;
        return new PaymentFileTransaction(
            payment.No,
            payment.No,
            vendor!.VendorId,
            vendor.Name,
            creditor!.Iban,
            creditor.Bic,
            payment.Amount,
            payment.Currency,
            reference,
            reference is null ? Remittance(payment, reads) : null);
    }

    /// <summary>The vendor's invoice numbers of the invoices the payment settles, in settlement order, at most 140 characters; or the payment number.</summary>
    private static string Remittance(PaymentRecorded payment, IReadContext reads)
    {
        var company = reads.Context.Company;
        var numbers = (OpenItems.Find(company, payment.No, reads)?.Settlements ?? [])
            .Where(s => s.UnappliedOn is null)
            .SelectMany(s => s.CounterDocuments)
            .Select(no => reads.Get<PurchaseInvoiceState>(PurchaseStreams.Invoice(company, no))?.Invoice.VendorInvoiceNo)
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var text = numbers.Length == 0 ? payment.No : string.Join(", ", numbers);
        return text.Length > MaxRemittanceLength ? text[..MaxRemittanceLength] : text;
    }

    private static (PaymentFileState? State, TypedError? Refusal) Find(Guid fileId, IReadContext reads)
    {
        var state = reads.Get<PaymentFileState>(BankStreams.PaymentFile(reads.Context.Company, fileId));
        return state is null
            ? (null, new TypedError(BankErrors.FileNotFound, $"No payment file has the id {fileId:D}.", "fileId", "file-exists"))
            : (state, null);
    }

    private static TypedError? NotChangeable(PaymentFileState state) => state.Status switch
    {
        PaymentFileStatus.Sent => new TypedError(BankErrors.FileAlreadySent, $"Payment file {state.File.FileId:D} was already sent to the bank.", "fileId", "file-not-sent"),
        PaymentFileStatus.Cancelled => new TypedError(BankErrors.FileCancelled, $"Payment file {state.File.FileId:D} was cancelled.", "fileId", "file-not-cancelled"),
        _ => null,
    };

    private static TypedError NeedsPerson() => new(
        BankErrors.FileNeedsPerson,
        "Only a signed-in person can generate a payment file; an agent, a plugin or the system cannot.",
        rule: "payment-file-by-person");

    private static TypedError ReasonRequired() =>
        new(BankErrors.FileReasonRequired, "A reason is required.", "reason", "reason-required");
}
