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
/// <param name="MessageKey">The attempt's key (<see cref="EInvoiceOutboundWorker.RecordCommandId(TenantId, RecordedEvent)"/>): the same attempt always has the same key, so a channel can answer "already sent".</param>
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
/// <param name="AlreadySent">True when the channel already had this message (counts as accepted).</param>
/// <param name="Error">The refusal, when not accepted; its code is one of <see cref="EInvoiceErrors"/> where one fits.</param>
public sealed record EInvoiceSendResult(bool Accepted, string? MessageId, bool AlreadySent, EInvoiceProblem? Error)
{
    /// <summary>An acceptance.</summary>
    /// <param name="messageId">The channel's message id.</param>
    /// <param name="alreadySent">True when the channel already had it.</param>
    public static EInvoiceSendResult Ok(string messageId, bool alreadySent = false) => new(true, messageId, alreadySent, null);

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
/// </summary>
public interface IEInvoiceChannel
{
    /// <summary>The channel's code (as in its <see cref="EInvoiceChannelInfo"/>).</summary>
    string Code { get; }

    /// <summary>Sends one e-invoice.</summary>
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

    /// <summary>The id the channel wants the document to have in the file, or null for none.</summary>
    /// <param name="request">The document.</param>
    string? DocumentId(EInvoiceDocumentIdRequest request) => null;
}

/// <summary>A delivery status a channel reports.</summary>
/// <param name="Status">The status.</param>
/// <param name="Detail">The channel's detail, or null.</param>
public sealed record EInvoiceDeliveryReport(EInvoiceDeliveryState Status, string? Detail);

/// <summary>
/// A channel cannot be reached now; nothing was recorded and the call can be repeated. Its message is the cause: it is kept
/// with a waiting send and shown on the document when sending is given up, so a channel puts one short sentence there, such as
/// "timeout after 120 s", and never credentials, headers or a request's address with its query. <see cref="EInvoiceCause"/>
/// cuts and cleans it all the same.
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

/// <summary>The document's PDF is still being rendered; the send is tried again on the next delivery (spec N28).</summary>
public sealed class EInvoicePdfNotReadyException : Exception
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
