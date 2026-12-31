using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>Whose mailbox a channel call is about: the company and its identifiers.</summary>
/// <param name="Tenant">The tenant.</param>
/// <param name="Company">The company.</param>
/// <param name="RegistrationNumber">The company's registration number, or null.</param>
/// <param name="VatNumber">The company's VAT number, or null.</param>
public sealed record EInvoiceChannelAccount(TenantId Tenant, CompanyId Company, string? RegistrationNumber, string? VatNumber);

/// <summary>An e-invoice handed to a channel.</summary>
/// <param name="Account">The sender.</param>
/// <param name="MessageKey">The attempt's key (<see cref="EInvoiceOutboundWorker.RecordCommandId(TenantId, RecordedEvent)"/>): the same attempt always has the same key and the same content, so a channel recognises it when it comes again (<see cref="IEInvoiceChannel"/>).</param>
/// <param name="FileId">The file id the format was given (at most 20 characters).</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Kind">Invoice or credit note.</param>
/// <param name="Format">The format's code.</param>
/// <param name="Content">The serialized e-invoice.</param>
/// <param name="FileName">Its file name, e.g. <c>SI-1.xml</c>.</param>
/// <param name="Pdf">The PDF of the document's latest rendered version, or null when none could be made.</param>
/// <param name="PdfFileName">The PDF's file name, or null.</param>
/// <param name="Buyer">The buyer, for the receiver register.</param>
public sealed record EInvoiceOutboundMessage(
    EInvoiceChannelAccount Account,
    Guid MessageKey,
    string FileId,
    string DocumentNo,
    EInvoiceKind Kind,
    string Format,
    ReadOnlyMemory<byte> Content,
    string FileName,
    ReadOnlyMemory<byte>? Pdf,
    string? PdfFileName,
    EInvoiceParty Buyer);

/// <summary>What a channel answered to a send: accepted (with its message id) or refused for good (with a typed reason).</summary>
/// <param name="Accepted">True when accepted.</param>
/// <param name="MessageId">The channel's message id, when accepted.</param>
/// <param name="AlreadySent">True when the channel already had this message (counts as accepted). This is also the answer when an operator refuses a message as a duplicate of the one with the same key: the buyer has it, or gets it.</param>
/// <param name="Error">The refusal, when not accepted; its code is one of <see cref="EInvoiceErrors"/> where one fits. Never that the channel has this message already.</param>
public sealed record EInvoiceSendResult(bool Accepted, string? MessageId, bool AlreadySent, EInvoiceProblem? Error)
{
    /// <summary>
    /// What the operator said when it accepted the message, in its own words, or null; it matters most when it already had it. Text
    /// from outside: the worker cleans and cuts it before it is kept.
    /// </summary>
    public string? Detail { get; init; }

    /// <summary>An acceptance.</summary>
    /// <param name="messageId">The channel's message id.</param>
    /// <param name="alreadySent">True when the channel already had it.</param>
    /// <param name="detail">What the operator said about it, in its own words, or null.</param>
    public static EInvoiceSendResult Ok(string messageId, bool alreadySent = false, string? detail = null) => new(true, messageId, alreadySent, null) { Detail = detail };

    /// <summary>A refusal for good.</summary>
    /// <param name="error">Why.</param>
    public static EInvoiceSendResult Refused(EInvoiceProblem error) => new(false, null, false, error);
}

/// <summary>A received e-invoice as a channel lists it.</summary>
/// <param name="MessageId">The channel's id of it; the same document keeps its id on every fetch.</param>
/// <param name="Content">The e-invoice file.</param>
/// <param name="Pdf">The PDF that came with it, or null.</param>
public sealed record EInvoiceInboundMessage(string MessageId, ReadOnlyMemory<byte> Content, ReadOnlyMemory<byte>? Pdf);

/// <summary>
/// The I/O side of an e-invoice channel. Only workers call it, never handlers. A transient failure throws
/// <see cref="EInvoiceChannelUnavailableException"/>; a refusal for good is a result.
/// <para>
/// When the worker does not know what became of a message, it sends the same one again under the same key. That the buyer gets
/// it once is therefore the channel's duty (spec e-invoice-channel-seams, decision 11):
/// </para>
/// <para>
/// It recognises a message key that comes again and answers <see cref="EInvoiceSendResult.AlreadySent"/>, also when the second
/// call begins before the first one has ended: a call the worker stopped waiting for may still go on, and a server that lost
/// its lease during a call has another one beside it that sends the same message. It recognises it for at least as long as a
/// message can be tried again. That is 24 hours after the first failure and then until the next try, which comes only when a
/// server runs: one that was off for a week tries again after a week. A channel whose operator forgets keys sooner has to ask
/// it for the document before it sends one again.
/// </para>
/// <para>
/// Each of its calls to an operator has a time limit of its own, well under the worker's
/// (<see cref="EInvoiceWorkerOptions.CallTimeout"/>, 3 minutes; <see cref="EInvoiceRegisterSync.ListTimeout"/>, 10 minutes for
/// the receiver list), and heeds the cancellation. When its own limit passes it throws
/// <see cref="EInvoiceChannelUnavailableException"/>: a library's own exception, such as the one an HTTP client throws then,
/// counts as an unexpected error, and after five of those sending is given up. The worker stops waiting at its own limit, but
/// it cannot stop the call.
/// </para>
/// </summary>
public interface IEInvoiceChannel
{
    /// <summary>The channel's code (as in its <see cref="EInvoiceChannelInfo"/>).</summary>
    string Code { get; }

    /// <summary>Sends one e-invoice; one that comes again under the same key is not sent a second time.</summary>
    /// <param name="message">The message.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default);

    /// <summary>The delivery status of a sent message, or null while nothing is known yet.</summary>
    /// <param name="account">The sender.</param>
    /// <param name="messageId">The channel's message id.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default);

    /// <summary>Whether the buyer receives e-invoices through this channel (the receiver register).</summary>
    /// <param name="account">The sender.</param>
    /// <param name="buyer">The buyer.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default);

    /// <summary>The e-invoices waiting for the company. A channel without "mark as read" lists the same documents again.</summary>
    /// <param name="account">The receiver.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default);

    /// <summary>
    /// The environment the channel talks to (<see cref="EInvoiceEnvironments"/>); <c>local</c> unless the channel says otherwise.
    /// It never changes while the server runs: the live guard asks it once, at start.
    /// </summary>
    string Environment => EInvoiceEnvironments.Local;

    /// <summary>Whether the channel reports deliveries; true unless the channel says otherwise.</summary>
    bool ReportsStatus => true;

    /// <summary>
    /// The id the channel wants the document to have in the file, or null for none; a blank one counts as none. Asked once per
    /// attempt, right before its file is written. Pure and without I/O: the answer depends only on the request, so a retry gives
    /// the same one. A channel that needs the id when it sends reads it from the file, because the stored file is what is sent
    /// again. An id the format cannot write, such as one with a control character in an XML file, is the channel's error: the
    /// attempt fails and nothing is sent. So is one longer than the format allows: nothing checks or cuts it (spec e-invoice-channel-seams, decision 27).
    /// </summary>
    /// <param name="request">The document.</param>
    string? DocumentId(EInvoiceDocumentIdRequest request) => null;
}

/// <summary>A delivery status a channel reports.</summary>
/// <param name="Status">The status.</param>
/// <param name="Detail">The channel's detail, or null.</param>
public sealed record EInvoiceDeliveryReport(EInvoiceDeliveryState Status, string? Detail);

/// <summary>
/// A channel cannot be reached now, or did not answer in time; nothing was recorded and the call can be repeated. Its message is
/// the cause: it is kept with a waiting send, shown on the document when sending is given up, and its first line is logged. So a
/// channel puts one short sentence there, such as "timeout after 120 s", and never credentials, headers or a request's address
/// with its query, nor anything of the invoice, such as a name, a registry code, an address or an amount.
/// <see cref="EInvoiceCause"/> cuts it and takes out what looks like a credential, but it cannot know what comes from an invoice.
/// </summary>
public sealed class EInvoiceChannelUnavailableException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoiceChannelUnavailableException()
        : this("The channel could not be reached.")
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoiceChannelUnavailableException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoiceChannelUnavailableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The document's PDF is not there yet: it is still being rendered, or it is not in the content store yet. The send waits in a
/// row from the first such try, and the log goes on (spec e-invoice-channel-seams, decision 14a as changed on 23 Dec 2026): it
/// is tried again 2 seconds later, twice as long after each further try, at most a minute (<see cref="EInvoicePdfWaits"/>), and
/// after <see cref="EInvoiceDeliveries.GiveUpAfter"/> it fails with <see cref="EInvoiceErrors.PdfRequired"/>. No second PDF is
/// asked for. Its subclass <see cref="EInvoicePdfMissingException"/> says that the PDF could not be made.
/// </summary>
public class EInvoicePdfNotReadyException : Exception
{
    /// <summary>Creates the exception.</summary>
    public EInvoicePdfNotReadyException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public EInvoicePdfNotReadyException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoicePdfNotReadyException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The document's PDF could not be made, or it was asked for again after that and is not made yet, for example because the
/// renderer cannot be reached (spec e-invoice-channel-seams, decisions 13 and 14a, #907). Nothing was sent and the channel was
/// not called now. The send waits as for a channel that cannot be reached: a row with the same pauses. After
/// <see cref="EInvoiceDeliveries.GiveUpAfter"/> it fails with <see cref="EInvoiceErrors.PdfRequired"/>.
/// </summary>
public sealed class EInvoicePdfMissingException : EInvoicePdfNotReadyException
{
    /// <summary>Creates the exception.</summary>
    public EInvoicePdfMissingException()
    {
    }

    /// <summary>Creates the exception with a message: why the PDF could not be made.</summary>
    /// <param name="message">The message.</param>
    public EInvoicePdfMissingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and a cause.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public EInvoicePdfMissingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>
    /// True when the PDF was asked for again and is not made yet; the waiting send keeps the reason it failed with. False when
    /// the PDF's last rendering failed, and the message says why.
    /// </summary>
    public bool Asked { get; init; }
}
