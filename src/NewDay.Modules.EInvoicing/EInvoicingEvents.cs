using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>An e-invoice was asked for (stream <see cref="EInvoicingStreams.Outbound"/>): the model checked and to be sent.</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt, 1 for the first, then 2, 3, …</param>
/// <param name="Channel">The channel to send through.</param>
/// <param name="Format">The format to send in.</param>
/// <param name="Reason">The resend's reason, or null.</param>
/// <param name="Invoice">The EN 16931 model built from the posted document.</param>
/// <param name="TimeZone">
/// The company's IANA time zone when the request was made (<c>UTC</c> when the company had none), a snapshot: the
/// file's date is the request's commit instant read in this zone, so a retry after a later zone change sends the same
/// bytes. Null on requests recorded before #316: their file date is the UTC date, as they were serialized then (spec
/// company-time-zone Z30-Z33, open question 15).
/// </param>
/// <param name="Environment">The environment it was asked in (<see cref="EInvoiceEnvironments"/>), the only one it is sent in; null on requests recorded before #925.</param>
[ContractName("e-invoice.send-requested")]
[Label("en", "E-invoice sending requested")]
[Label("et", "Elektroonilise arve saatmine taotletud")]
public sealed record EInvoiceSendRequested(
    string DocumentType,
    string DocumentNo,
    int Attempt,
    string Channel,
    string Format,
    [AgentVisible(TrustReasons.CompanyText)] string? Reason,
    EInvoice Invoice,
    string? TimeZone = null,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null) : Event;

/// <summary>The channel accepted an attempt.</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt.</param>
/// <param name="ContentSha256">The serialized e-invoice's SHA-256.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="FileName">Its file name.</param>
/// <param name="MessageId">The channel's message id.</param>
/// <param name="AlreadySent">True when the channel already had it.</param>
/// <param name="Environment">The environment of the channel that sent it (<see cref="EInvoiceEnvironments"/>); null when recorded before it was kept.</param>
/// <param name="Detail">What the operator said when it already had the message, cleaned and cut; null when it said nothing and when recorded before it was kept.</param>
[ContractName("e-invoice.sent")]
[Label("en", "E-invoice sent")]
[Label("et", "Elektrooniline arve saadetud")]
public sealed record EInvoiceSent(
    string DocumentType,
    string DocumentNo,
    int Attempt,
    string ContentSha256,
    long Length,
    [AgentVisible(TrustReasons.CompanyText)] string FileName,
    string MessageId,
    bool AlreadySent,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail = null) : Event;

/// <summary>An attempt failed for good.</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt.</param>
/// <param name="Code">The error code.</param>
/// <param name="Message">The error message.</param>
/// <param name="Field">The error's field, or null.</param>
/// <param name="Rule">The error's rule, or null.</param>
[ContractName("e-invoice.send-failed")]
[Label("en", "E-invoice sending failed")]
[Label("et", "Elektroonilise arve saatmine ebaõnnestus")]
public sealed record EInvoiceSendFailed(
    string DocumentType,
    string DocumentNo,
    int Attempt,
    string Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string Message,
    string? Field,
    string? Rule) : Event;

/// <summary>An automatic send was refused by the rules; nothing was sent.</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Problems">Why.</param>
[ContractName("e-invoice.auto-send-refused")]
[Label("en", "E-invoice automatic send refused")]
[Label("et", "Elektroonilise arve automaatne saatmine keelatud")]
public sealed record EInvoiceAutoSendRefused(string DocumentType, string DocumentNo, IReadOnlyList<EInvoiceProblem> Problems) : Event;

/// <summary>
/// A posted sales invoice or credit memo is to be e-invoiced automatically (spec N104–N111): added by the e-invoicing
/// module to the posting's own decision when the company's e-invoicing setup, as the posting read it, had
/// <c>autoSend</c> on (stream <see cref="EInvoicingStreams.AutoSend"/>). The outbound worker sends only postings that
/// carry it; the posting itself sends nothing.
/// </summary>
/// <param name="DocumentType">The document type (<see cref="EInvoiceDocumentTypes"/>).</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="SetupVersion">The version of the setup record the posting read (the one that had <c>autoSend</c> on).</param>
[ContractName("e-invoice.auto-send-requested")]
[Label("en", "E-invoice automatic send requested")]
[Label("et", "Elektroonilise arve automaatne saatmine tellitud")]
public sealed record EInvoiceAutoSendRequested(string DocumentType, string DocumentNo, long SetupVersion) : Event;

/// <summary>The channel reported a sent attempt's delivery status.</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt.</param>
/// <param name="Status">The status.</param>
/// <param name="Detail">The channel's detail, or null.</param>
[ContractName("e-invoice.delivery-status-recorded")]
[Label("en", "E-invoice delivery status recorded")]
[Label("et", "Elektroonilise arve kohaletoimetamise olek registreeritud")]
public sealed record EInvoiceDeliveryStatusRecorded(string DocumentType, string DocumentNo, int Attempt, EInvoiceDeliveryState Status, [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail) : Event;

/// <summary>
/// No delivery report of a sent attempt came within <paramref name="Days"/> of its sending, so the channel is no longer asked about
/// it (spec e-invoice-channel-seams, decision 53): the attempt, and the e-invoice, are <see cref="OutboundEInvoiceStatus.Unconfirmed"/>.
/// A later report of the attempt is still recorded.
/// </summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt.</param>
/// <param name="Days">The days after its sending that it waited for a report.</param>
[ContractName("e-invoice.delivery-unconfirmed")]
[Label("en", "E-invoice delivery not confirmed")]
[Label("et", "Elektroonilise arve kohaletoimetamine kinnitamata")]
public sealed record EInvoiceDeliveryUnconfirmed(
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "Days"), Label("et", "Päevi")] int Days) : Event;

/// <summary>An e-invoice was received (stream <see cref="EInvoicingStreams.Inbound"/>).</summary>
/// <param name="InboundId">Its id.</param>
/// <param name="Channel">The channel.</param>
/// <param name="MessageId">The channel's message id.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Length">The file's length.</param>
/// <param name="Format">The format, or null when unreadable.</param>
/// <param name="Invoice">The fields, or null when unreadable.</param>
/// <param name="Problems">The parser's problems and the broken EN 16931 rules; empty when none.</param>
/// <param name="PdfSha256">The PDF's SHA-256, or null.</param>
/// <param name="VendorId">The matched vendor, or null.</param>
/// <param name="SuggestedTaxCategories">Per line, the tax category the slot <see cref="EInvoiceSlots.PurchaseTaxCategory"/> suggests, or null; empty when unreadable.</param>
/// <param name="InboxItemId">The inbox item it was handed on from, or null (spec inbox-hand-on IN60).</param>
[ContractName("e-invoice.received")]
[Label("en", "E-invoice received")]
[Label("et", "Elektrooniline arve saabunud")]
public sealed record EInvoiceReceived(
    Guid InboundId,
    string Channel,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] string MessageId,
    string ContentSha256,
    long Length,
    string? Format,
    EInvoice? Invoice,
    IReadOnlyList<EInvoiceProblem> Problems,
    string? PdfSha256,
    Guid? VendorId,
    IReadOnlyList<string?> SuggestedTaxCategories,
    Guid? InboxItemId = null) : Event;

/// <summary>A person assigned the vendor of an inbound e-invoice.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="VendorId">The vendor.</param>
[ContractName("e-invoice.vendor-assigned")]
[Label("en", "Vendor assigned to inbound e-invoice")]
[Label("et", "Elektroonilisele arvele hankija määratud")]
public sealed record InboundEInvoiceVendorAssigned(Guid InboundId, Guid VendorId) : Event;

/// <summary>A proposal for posting an inbound e-invoice was recorded; a later one replaces it.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Lines">The proposal, in line order.</param>
[ContractName("e-invoice.purchase-invoice-proposed")]
[Label("et", "Elektroonilise arve põhjal ostuarve välja pakutud")]
public sealed record InboundPurchaseInvoiceProposed(Guid InboundId, IReadOnlyList<ProposedPurchaseLine> Lines) : Event;

/// <summary>A person set an inbound e-invoice aside.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Reason">Why.</param>
[ContractName("e-invoice.inbound-discarded")]
[Label("en", "Inbound e-invoice discarded")]
[Label("et", "Saabunud elektrooniline arve kõrvale pandud")]
public sealed record InboundEInvoiceDiscarded(Guid InboundId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>A person took a discarded inbound e-invoice back.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Reason">Why.</param>
[ContractName("e-invoice.inbound-reopened")]
[Label("en", "Inbound e-invoice reopened")]
[Label("et", "Saabunud elektrooniline arve taasavatud")]
public sealed record InboundEInvoiceReopened(Guid InboundId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>An inbound e-invoice was posted as a purchase invoice (contributed to <c>purchase.post-invoice</c>'s commit).</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="PurchaseInvoiceNo">The purchase invoice, e.g. <c>PI-1</c>.</param>
/// <param name="VendorId">The vendor it was posted for.</param>
[ContractName("e-invoice.inbound-converted")]
[Label("en", "Inbound e-invoice converted")]
[Label("et", "Saabunud elektrooniline arve kirjendatud")]
public sealed record InboundEInvoiceConverted(Guid InboundId, string PurchaseInvoiceNo, Guid VendorId) : Event;

/// <summary>
/// A received file repeats the seller's number another open inbound e-invoice holds (stream
/// <see cref="EInvoicingStreams.Inbound"/>, spec N80): recorded so people see it, with status <c>duplicate</c>.
/// </summary>
/// <param name="InboundId">Its id.</param>
/// <param name="Channel">The channel.</param>
/// <param name="MessageId">The channel's message id.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Length">The file's length.</param>
/// <param name="Format">The format.</param>
/// <param name="Invoice">The fields.</param>
/// <param name="Problems">The parser's problems and the broken EN 16931 rules; empty when none.</param>
/// <param name="PdfSha256">The PDF's SHA-256, or null.</param>
/// <param name="VendorId">The matched vendor, or null.</param>
/// <param name="SuggestedTaxCategories">Per line, the suggested tax category, or null.</param>
/// <param name="DuplicateOf">The inbound e-invoice that held the seller's number.</param>
[ContractName("e-invoice.duplicate-received")]
[Label("en", "Duplicate e-invoice received")]
[Label("et", "Topelt elektrooniline arve saabunud")]
public sealed record EInvoiceDuplicateReceived(
    Guid InboundId,
    string Channel,
    string MessageId,
    string ContentSha256,
    long Length,
    string Format,
    EInvoice Invoice,
    IReadOnlyList<EInvoiceProblem> Problems,
    string? PdfSha256,
    Guid? VendorId,
    IReadOnlyList<string?> SuggestedTaxCategories,
    Guid DuplicateOf) : Event;

/// <summary>A person received a duplicate anyway (spec N85): it now holds the seller's number.</summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Reason">Why.</param>
/// <param name="NumberRow">
/// The key of the seller number's row it now holds (<see cref="EInvoicingStreams.InboundByNumberCategory"/>, open
/// question 39), so the accept changes that row (and conflicts with a receive of the same number); a hash, never
/// received text. Null when the seller has no identifier.
/// </param>
[ContractName("e-invoice.duplicate-accepted")]
[Label("en", "Duplicate inbound e-invoice accepted")]
[Label("et", "Topelt elektrooniline arve siiski vastu võetud")]
public sealed record InboundEInvoiceDuplicateAccepted(Guid InboundId, [AgentVisible(TrustReasons.CompanyText)] string Reason, string? NumberRow = null) : Event;
