using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>One payment to put in a payment file.</summary>
/// <param name="PaymentNo">A payment made, e.g. <c>PM-1</c>.</param>
/// <param name="Iban">The vendor IBAN to pay to; must be in effect. Null when the vendor has exactly one account in effect.</param>
public sealed record PaymentFileLine(
    [Label("en", "Payment no."), Label("et", "Makse nr")] string PaymentNo,
    [Label("en", "IBAN"), Label("et", "IBAN")] string? Iban = null);

/// <summary>
/// Generates a payment file (spec docs/specs/slice-3/bank.md §5) from payments made from one bank account on one
/// execution date, each to a vendor bank account in effect (confirmed) now. Only a person signed in now (B59; the kernel
/// refuses anyone else, #859), with a sign-in within 15 minutes. The file id is the caller's; the message id is derived
/// from it.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FileId">The new file's id; unique in the company.</param>
/// <param name="BankAccount">The company bank account the money leaves from.</param>
/// <param name="ExecutionDate">The requested execution date; every payment's posting date.</param>
/// <param name="Lines">The payments, at least one.</param>
[ContractName("payment-file.create")]
[Keywords("en", "new payment file")]
[Keywords("et", "uus maksefail")]
[RequiresRecentSignIn]
[RequiresSignedInPerson(BankErrors.FileNeedsPerson, "payment-file-by-person")]
[Label("en", "Create payment file")]
[Label("et", "Loo maksefail")]
public sealed record CreatePaymentFile(
    Guid CommandId,
    [Label("en", "Payment file"), Label("et", "Maksefail"), NewId] Guid FileId,
    [Label("en", "Bank account"), Label("et", "Pangakonto")] string BankAccount,
    [Label("en", "Execution date"), Label("et", "Täitmise kuupäev")] DateOnly ExecutionDate,
    [Label("en", "Payments"), Label("et", "Maksed")] IReadOnlyList<PaymentFileLine> Lines) : Command(CommandId);

/// <summary>
/// Generates a payment file again with a new message id (spec B61, B62), e.g. after the bank refused an upload: the same
/// lines, each IBAN checked to be still in effect. Only a person signed in now (the kernel refuses anyone else, #859),
/// with a recent sign-in, and a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FileId">The file.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("payment-file.regenerate")]
[RequiresRecentSignIn]
[RequiresSignedInPerson(BankErrors.FileNeedsPerson, "payment-file-by-person")]
[Label("en", "Regenerate payment file")]
[Label("et", "Loo maksefail uuesti")]
public sealed record RegeneratePaymentFile(
    Guid CommandId,
    [Label("en", "Payment file"), Label("et", "Maksefail")] Guid FileId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>Records that the file was handed to the bank (spec B63).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FileId">The file.</param>
[ContractName("payment-file.mark-sent")]
[Label("en", "Mark payment file sent")]
[Label("et", "Märgi maksefail saadetuks")]
public sealed record MarkPaymentFileSent(
    Guid CommandId,
    [Label("en", "Payment file"), Label("et", "Maksefail")] Guid FileId) : Command(CommandId);

/// <summary>Cancels a file that was not sent (spec B64): its payments are free for another file or a reversal.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="FileId">The file.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("payment-file.cancel")]
[Label("en", "Cancel payment file")]
[Label("et", "Tühista maksefail")]
public sealed record CancelPaymentFile(
    Guid CommandId,
    [Label("en", "Payment file"), Label("et", "Maksefail")] Guid FileId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>One credit transfer of a payment file.</summary>
/// <param name="PaymentNo">The payment made.</param>
/// <param name="EndToEndId">The end-to-end id: the payment number.</param>
/// <param name="VendorId">The vendor.</param>
/// <param name="VendorName">The vendor's name when the file was generated.</param>
/// <param name="Iban">The vendor IBAN in effect when the file was generated.</param>
/// <param name="Bic">That account's BIC, or null.</param>
/// <param name="Amount">The amount, positive.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Reference">The payment's structured reference, or null.</param>
/// <param name="RemittanceText">When there is no reference: the vendor's invoice numbers of the invoices the payment settles, comma-separated, at most 140 characters, or the payment number.</param>
public sealed record PaymentFileTransaction(
    string PaymentNo,
    string EndToEndId,
    Guid VendorId,
    [AgentVisible(TrustReasons.CompanyText)] [PersonalData("vendor", nameof(VendorId), Document = true)] string VendorName,
    string Iban,
    string? Bic,
    decimal Amount,
    string Currency,
    string? Reference,
    [AgentVisible("built by the system from the vendor invoice numbers the company recorded, or the payment number (bank.md B50)")] string? RemittanceText);

/// <summary>A payment file was generated (stream <see cref="BankStreams.PaymentFile"/>).</summary>
/// <param name="FileId">The file.</param>
/// <param name="BankAccount">The company bank account's code.</param>
/// <param name="DebtorName">The company's name.</param>
/// <param name="DebtorIban">The bank account's IBAN.</param>
/// <param name="DebtorBic">The bank account's BIC, or null.</param>
/// <param name="Currency">The currency of every transaction.</param>
/// <param name="ExecutionDate">The requested execution date.</param>
/// <param name="MessageId">The message id: the file id in "N" format.</param>
/// <param name="Version">1.</param>
/// <param name="NumberOfTransactions">The number of transactions.</param>
/// <param name="ControlSum">The sum of the transactions' amounts.</param>
/// <param name="Transactions">The transactions, in the order of the command's lines.</param>
[ContractName("bank.payment-file-created")]
[Label("et", "Maksefail loodud")]
public sealed record PaymentFileCreated(
    Guid FileId,
    string BankAccount,
    [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company's own name as the payer of the file")] string DebtorName,
    string DebtorIban,
    string? DebtorBic,
    string Currency,
    DateOnly ExecutionDate,
    string MessageId,
    int Version,
    int NumberOfTransactions,
    decimal ControlSum,
    IReadOnlyList<PaymentFileTransaction> Transactions) : Event;

/// <summary>A payment file was generated again (stream <see cref="BankStreams.PaymentFile"/>).</summary>
/// <param name="FileId">The file.</param>
/// <param name="Version">The new version, from 2.</param>
/// <param name="MessageId">The new message id: <c>{file id N}-{version}</c>.</param>
/// <param name="Reason">Why.</param>
[ContractName("bank.payment-file-regenerated")]
[Label("et", "Maksefail uuesti koostatud")]
public sealed record PaymentFileRegenerated(Guid FileId, int Version, string MessageId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>A payment file was handed to the bank (stream <see cref="BankStreams.PaymentFile"/>).</summary>
/// <param name="FileId">The file.</param>
[ContractName("bank.payment-file-sent")]
[Label("et", "Maksefail saadetud")]
public sealed record PaymentFileSent(Guid FileId) : Event;

/// <summary>A payment file was cancelled (stream <see cref="BankStreams.PaymentFile"/>).</summary>
/// <param name="FileId">The file.</param>
/// <param name="Reason">Why.</param>
[ContractName("bank.payment-file-cancelled")]
[Label("et", "Maksefail tühistatud")]
public sealed record PaymentFileCancelled(Guid FileId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>Where a payment file stands.</summary>
public enum PaymentFileStatus
{
    /// <summary>Generated, not yet sent.</summary>
    Created,

    /// <summary>Handed to the bank.</summary>
    Sent,

    /// <summary>Cancelled before it was sent.</summary>
    Cancelled,
}

/// <summary>The state of a payment file (stream <see cref="BankStreams.PaymentFile"/>).</summary>
/// <param name="File">The file as first generated.</param>
/// <param name="Version">The current generation, from 1.</param>
/// <param name="MessageId">The current message id.</param>
/// <param name="Status">Where it stands.</param>
public sealed record PaymentFileState(PaymentFileCreated File, int Version, string MessageId, PaymentFileStatus Status);

/// <summary>A payment file as a format writes it: everything the bytes are made of.</summary>
/// <param name="MessageId">The message id.</param>
/// <param name="CreatedAt">The creation time (UTC): the generation's commit time.</param>
/// <param name="InitiatingParty">The company's name.</param>
/// <param name="DebtorName">The company's name.</param>
/// <param name="DebtorIban">The company's IBAN.</param>
/// <param name="DebtorBic">The company's BIC, or null.</param>
/// <param name="ExecutionDate">The requested execution date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Transactions">The credit transfers.</param>
public sealed record PaymentFileDocument(
    string MessageId,
    DateTimeOffset CreatedAt,
    string InitiatingParty,
    string DebtorName,
    string DebtorIban,
    string? DebtorBic,
    DateOnly ExecutionDate,
    string Currency,
    IReadOnlyList<PaymentFileTransaction> Transactions);

/// <summary>Payment file helpers.</summary>
public static class PaymentFiles
{
    /// <summary>The longest message id (ISO 20022 <c>Max35Text</c>).</summary>
    public const int MaxMessageIdLength = 35;

    /// <summary>
    /// The message id of a file's generation: the file id in "N" format, and <c>-{version}</c> from the second generation on;
    /// when that would exceed 35 characters (version 100 and above), the file id is shortened from the end so the version fits.
    /// </summary>
    /// <param name="fileId">The file.</param>
    /// <param name="version">The generation, from 1.</param>
    public static string MessageId(Guid fileId, int version)
    {
        var id = fileId.ToString("N");
        if (version <= 1)
        {
            return id;
        }

        var suffix = "-" + version.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return (id.Length + suffix.Length <= MaxMessageIdLength ? id : id[..(MaxMessageIdLength - suffix.Length)]) + suffix;
    }

    /// <summary>The document of the file's current generation, created at <paramref name="createdAt"/> (that generation's commit time).</summary>
    /// <param name="state">The file.</param>
    /// <param name="createdAt">The generation's commit time.</param>
    public static PaymentFileDocument Document(PaymentFileState state, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(state);
        var file = state.File;
        return new PaymentFileDocument(
            state.MessageId,
            createdAt.ToUniversalTime(),
            file.DebtorName,
            file.DebtorName,
            file.DebtorIban,
            file.DebtorBic,
            file.ExecutionDate,
            file.Currency,
            file.Transactions);
    }
}
