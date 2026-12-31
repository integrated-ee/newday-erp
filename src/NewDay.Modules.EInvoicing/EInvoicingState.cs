using NewDay.Kernel;

namespace NewDay.Modules.EInvoicing;

/// <summary>The company's e-invoicing setup (record <see cref="EInvoicingStreams.Setup"/>).</summary>
/// <param name="Channel">The channel's code.</param>
/// <param name="Format">The format's code.</param>
/// <param name="AutoSend">Whether postings are sent automatically.</param>
/// <param name="Receive">Whether the channel is polled for received e-invoices.</param>
/// <param name="Version">1 after the first save, plus one per change.</param>
[Label("en", "E-invoicing setup"), Label("et", "Elektrooniliste arvete seadistus")]
public sealed record EInvoicingSetup(string Channel, string Format, bool AutoSend, bool Receive, long Version);

/// <summary>Where an outgoing e-invoice stands.</summary>
public enum OutboundEInvoiceStatus
{
    /// <summary>An attempt is requested and not recorded yet.</summary>
    Requested,

    /// <summary>The channel accepted the latest attempt.</summary>
    Sent,

    /// <summary>The latest attempt failed.</summary>
    Failed,

    /// <summary>The latest attempt reached the buyer's mailbox.</summary>
    Delivered,

    /// <summary>The buyer's side refused the latest attempt.</summary>
    ReceiverRejected,

    /// <summary>An automatic send was refused by the rules; no attempt was made.</summary>
    Refused,

    /// <summary>
    /// The latest attempt was sent, and no delivery report came within <see cref="EInvoiceWorkerOptions.SentWindow"/> of its
    /// sending, so the channel is no longer asked about it (spec e-invoice-channel-seams, decision 53). It does not say that the
    /// e-invoice did not arrive.
    /// </summary>
    Unconfirmed,
}

/// <summary>One attempt to send an e-invoice.</summary>
/// <param name="Attempt">The attempt, from 1.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Format">The format.</param>
/// <param name="Reason">The resend's reason, or null.</param>
/// <param name="Status">Where this attempt stands.</param>
/// <param name="ContentSha256">The sent file's SHA-256, once sent.</param>
/// <param name="MessageId">The channel's message id, once sent.</param>
/// <param name="Error">The failure, when failed.</param>
/// <param name="Detail">The latest delivery report's detail; without one, <paramref name="SendDetail"/>.</param>
/// <param name="Environment">
/// The environment of the channel it is for (<see cref="EInvoiceEnvironments"/>): the one it was asked in from its request on,
/// then the one it was sent to; null when recorded before it was kept.
/// </param>
/// <param name="AlreadySent">True when the operator already had the message: normally after a crash, but it can also be another system's invoice with the same number.</param>
/// <param name="SendDetail">What the operator said when it accepted the message, or null; kept apart, so a report without a detail shows it again.</param>
public sealed record OutboundEInvoiceAttempt(
    int Attempt,
    string Channel,
    string Format,
    [AgentVisible(TrustReasons.CompanyText)] string? Reason,
    OutboundEInvoiceStatus Status,
    string? ContentSha256,
    string? MessageId,
    EInvoiceProblem? Error,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail,
    string? Environment = null,
    bool AlreadySent = false,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string? SendDetail = null);

/// <summary>The e-invoice of one posted document (stream <see cref="EInvoicingStreams.Outbound"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Status">The latest attempt's status, or <see cref="OutboundEInvoiceStatus.Refused"/> after a refused automatic send with no attempt since.</param>
/// <param name="Attempts">Every attempt, oldest first.</param>
/// <param name="Refusal">The last refused automatic send's problems while no attempt followed; empty otherwise.</param>
/// <param name="Invoice">The latest attempt's model, or null.</param>
public sealed record OutboundEInvoiceState(
    string DocumentType,
    string DocumentNo,
    OutboundEInvoiceStatus Status,
    IReadOnlyList<OutboundEInvoiceAttempt> Attempts,
    IReadOnlyList<EInvoiceProblem> Refusal,
    EInvoice? Invoice);

/// <summary>Where a received e-invoice stands.</summary>
public enum InboundEInvoiceStatus
{
    /// <summary>Read, no problems.</summary>
    Received,

    /// <summary>Read, but it breaks EN 16931 rules; a person looks at it.</summary>
    NeedsAttention,

    /// <summary>Not readable (unknown format, unsafe or too large, malformed).</summary>
    Unreadable,

    /// <summary>Posted as a purchase invoice.</summary>
    Converted,

    /// <summary>Set aside by a person.</summary>
    Discarded,

    /// <summary>Repeats the seller's number another inbound e-invoice holds (<see cref="InboundEInvoiceState.DuplicateOf"/>); a person discards or accepts it (spec N80–N85).</summary>
    Duplicate,
}

/// <summary>A received e-invoice (stream <see cref="EInvoicingStreams.Inbound"/>).</summary>
/// <param name="InboundId">Its id.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Received">What was received.</param>
/// <param name="VendorId">The vendor (matched or assigned), or null.</param>
/// <param name="Proposal">The latest proposal, or null.</param>
/// <param name="PurchaseInvoiceNo">The purchase invoice it became, or null.</param>
/// <param name="DiscardReason">The reason it was set aside, while discarded.</param>
/// <param name="DuplicateOf">While it is a duplicate (also when discarded as one), the inbound e-invoice that held the seller's number; null otherwise.</param>
public sealed record InboundEInvoiceState(
    Guid InboundId,
    InboundEInvoiceStatus Status,
    EInvoiceReceived Received,
    Guid? VendorId,
    IReadOnlyList<ProposedPurchaseLine>? Proposal,
    string? PurchaseInvoiceNo,
    [AgentVisible("a reason a principal of the company typed when discarding")] string? DiscardReason,
    Guid? DuplicateOf = null);

/// <summary>A row of the duplicate indexes (<see cref="EInvoicingStreams.InboundByHash"/>, <see cref="EInvoicingStreams.InboundByNumberCategory"/>).</summary>
/// <param name="InboundId">The inbound e-invoice that received the hash or, for a number, the latest one that took it (received, or a duplicate accepted; it holds the number unless discarded).</param>
/// <param name="Others">Number rows only: the earlier inbound e-invoices that took the number (received, or a duplicate accepted), or null; recorded duplicates are never listed (open question 39).</param>
public sealed record InboundIndexRow(Guid? InboundId, IReadOnlyList<Guid>? Others = null)
{
    /// <summary>Every inbound e-invoice the row names, the latest receiver first.</summary>
    public IEnumerable<Guid> Listed() => (InboundId is { } id ? [id] : Array.Empty<Guid>()).Concat(Others ?? []).Distinct();
}

/// <summary>Stream categories and keys of the e-invoicing module.</summary>
public static class EInvoicingStreams
{
    /// <summary>The setup record category.</summary>
    public const string SetupCategory = "e-invoicing.setup";

    /// <summary>The outgoing e-invoices' category.</summary>
    public const string OutboundCategory = "e-invoicing.outbound";

    /// <summary>The auto-send markers' category: one stream per posted document decided at posting to be sent automatically.</summary>
    public const string AutoSendCategory = "e-invoicing.auto-send";

    /// <summary>The received e-invoices' category.</summary>
    public const string InboundCategory = "e-invoicing.inbound";

    /// <summary>The synchronous projection of received file hashes.</summary>
    public const string InboundByHashCategory = "e-invoicing.inbound-by-hash";

    /// <summary>The synchronous projection of received sellers' invoice numbers.</summary>
    public const string InboundByNumberCategory = "e-invoicing.inbound-by-number";

    /// <summary>The category of a company's connections to channels (<see cref="Connection"/>).</summary>
    public const string ConnectionCategory = "e-invoicing.connection";

    /// <summary>The company's setup record.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Setup(CompanyId company) => StreamId.For(SetupCategory, company.Value.ToString("D"));

    /// <summary>The outgoing e-invoice of a posted document.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The document number (URI-escaped in the key).</param>
    public static StreamId Outbound(CompanyId company, string documentType, string documentNo) =>
        StreamId.For(OutboundCategory, $"{company.Value:D}:{documentType}:{Uri.EscapeDataString(documentNo)}");

    /// <summary>The auto-send marker of a posted document (<see cref="EInvoiceAutoSendRequested"/>, spec N104).</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The document number (URI-escaped in the key).</param>
    public static StreamId AutoSend(CompanyId company, string documentType, string documentNo) =>
        StreamId.For(AutoSendCategory, $"{company.Value:D}:{documentType}:{Uri.EscapeDataString(documentNo)}");

    /// <summary>A received e-invoice.</summary>
    /// <param name="company">The company.</param>
    /// <param name="inboundId">Its id.</param>
    public static StreamId Inbound(CompanyId company, Guid inboundId) => StreamId.For(InboundCategory, $"{company.Value:D}:{inboundId:D}");

    /// <summary><c>e-invoicing.connection/{company}:{channel}</c>: the company's connection to a channel's operator (decision 24).</summary>
    /// <param name="company">The company.</param>
    /// <param name="channel">The channel's code.</param>
    public static StreamId Connection(CompanyId company, string channel) => StreamId.For(ConnectionCategory, $"{company.Value:D}:{channel}");

    /// <summary>The duplicate-index row of a received file's hash.</summary>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The file's SHA-256, lowercase hex.</param>
    public static StreamId InboundByHash(CompanyId company, string sha256) => StreamId.For(InboundByHashCategory, InboundByHashKey(company, sha256));

    /// <summary>
    /// The duplicate-index row of a seller's invoice number (open question 11): the seller by its registration number,
    /// else its VAT number (<see cref="VendorMatcher.Normalize"/>), and the number trimmed in upper case, hashed so the key
    /// never depends on received text. Null when the seller has no identifier or the number is blank.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="seller">The seller.</param>
    /// <param name="number">The seller's invoice number.</param>
    public static StreamId? InboundByNumber(CompanyId company, EInvoiceParty seller, string number) =>
        InboundByNumberKey(company, seller, number) is { } key ? StreamId.For(InboundByNumberCategory, key) : null;

    /// <summary>A document number as duplicates and links compare it: trimmed, in upper case.</summary>
    /// <param name="number">The number.</param>
    public static string NumberKey(string? number) => (number ?? "").Trim().ToUpperInvariant();

    /// <summary>The row key of <see cref="InboundByHash"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The file's SHA-256.</param>
    internal static string InboundByHashKey(CompanyId company, string sha256) => $"{company.Value:D}:{sha256}";

    /// <summary>The row key of <see cref="InboundByNumber"/>, or null.</summary>
    /// <param name="company">The company.</param>
    /// <param name="seller">The seller.</param>
    /// <param name="number">The seller's invoice number.</param>
    internal static string? InboundByNumberKey(CompanyId company, EInvoiceParty seller, string number)
    {
        var sellerKey = VendorMatcher.Normalize(seller.RegistrationNumber) is { } registration
            ? "reg:" + registration
            : VendorMatcher.Normalize(seller.VatNumber) is { } vat ? "vat:" + vat : null;
        if (sellerKey is null || string.IsNullOrWhiteSpace(number))
        {
            return null;
        }

        var hash = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sellerKey + "\n" + NumberKey(number))));
        return $"{company.Value:D}:{hash}";
    }

    /// <summary>The company a stream key of this module starts with, or null.</summary>
    /// <param name="key">The stream key.</param>
    internal static CompanyId? CompanyOf(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var head = colon < 0 ? key : key[..colon];
        return head.Length == 36 && Guid.TryParseExact(head, "D", out var id) ? new CompanyId(id) : null;
    }
}

/// <summary>The record, query and lookup names of the e-invoicing module.</summary>
public static class EInvoicingReadNames
{
    /// <summary>The inbound e-invoice record (<c>GET /records/inbound-e-invoice/{id}</c>).</summary>
    public const string Inbound = "inbound-e-invoice";

    /// <summary>The list of inbound e-invoices, newest first.</summary>
    public const string InboundList = "e-invoice.inbound-list";

    /// <summary>The e-invoice attempts of posted documents (on the sales invoice and credit memo records).</summary>
    public const string OutboundList = "e-invoice.outbound-list";

    /// <summary>The entity of an outgoing e-invoice attempt (the rows of <see cref="OutboundList"/>).</summary>
    public const string Outbound = "outbound-e-invoice";

    /// <summary>The read model that orders inbound e-invoices newest first.</summary>
    public const string InboundOrderModel = "e-invoicing.inbound-order";

    /// <summary>
    /// The read model of the open deliveries the status refresh asks about (spec e-invoice-channel-seams, decision 51): the sent
    /// attempts without a report and the recorded reports, each with its time (<see cref="EInvoiceOpenDelivery"/>).
    /// </summary>
    public const string OpenDeliveries = "e-invoicing.open-deliveries";

    /// <summary>The query of the company's e-invoice channel: its connection, its receiver list and what waits (ES91).</summary>
    public const string ChannelStatus = "e-invoice.channel-status";

    /// <summary>The entity of <see cref="ChannelStatus"/>.</summary>
    public const string Channel = "e-invoice-channel";
}

/// <summary>The document types e-invoices are made from.</summary>
public static class EInvoiceDocumentTypes
{
    /// <summary>A posted sales invoice.</summary>
    public const string SalesInvoice = "sales-invoice";

    /// <summary>A posted sales credit memo.</summary>
    public const string SalesCreditMemo = "sales-credit-memo";
}

/// <summary>Error codes of the e-invoicing module (spec docs/specs/slice-3/e-invoicing.md).</summary>
public static class EInvoiceErrors
{
    /// <summary>
    /// Close warning (spec period-close PC53–PC55): an inbound e-invoice dated in the period is neither converted nor
    /// discarded. Field <c>start</c>, rule <c>inbound-booked</c>. Args: <c>inboundId</c>, <c>number</c>, <c>date</c>. Suggests
    /// <c>purchase.post-invoice</c>.
    /// </summary>
    [Text("en", "The received e-invoice {number} of {date:date} is not posted as a purchase invoice.")]
    [Text("et", "Saabunud elektrooniline arve {number} kuupäevaga {date:date} on ostuarvena kirjendamata.")]
    [NextStep("en", "Post it as a purchase invoice, or discard it if it is not the company's.")]
    [NextStep("et", "Kirjenda see ostuarvena või jäta kõrvale, kui see pole ettevõtte arve.")]
    public const string NotPosted = "e-invoice.not-posted";

    /// <summary>The channel code is not an installed channel.</summary>
    [Text("en", "The channel is not installed.")]
    [Text("et", "See kanal pole paigaldatud.")]
    public const string ChannelUnknown = "e-invoice.channel-unknown";

    /// <summary>The format code is not an installed format.</summary>
    [Text("en", "The format is not installed.")]
    [Text("et", "See vorming pole paigaldatud.")]
    [NextStep("en", "Choose an installed format.")]
    [NextStep("et", "Vali paigaldatud vorming.")]
    public const string FormatUnknown = "e-invoice.format-unknown";

    /// <summary>The channel does not carry the format.</summary>
    [Text("en", "The channel does not carry this format.")]
    [Text("et", "See kanal ei edasta seda vormingut.")]
    public const string FormatNotSupported = "e-invoice.format-not-supported";

    /// <summary>The company has not set e-invoicing up.</summary>
    [Text("en", "The company has not set up electronic invoicing.")]
    [Text("et", "Ettevõte pole elektroonilisi arveid seadistanud.")]
    [NextStep("en", "Set up electronic invoicing first.")]
    [NextStep("et", "Seadista kõigepealt elektroonilised arved.")]
    public const string NotSetUp = "e-invoice.not-set-up";

    /// <summary>Not a document type e-invoices are made from.</summary>
    [Text("en", "Electronic invoices are not made from this document type.")]
    [Text("et", "Sellest dokumendiliigist elektroonilisi arveid ei koostata.")]
    public const string UnknownDocumentType = "e-invoice.unknown-document-type";

    /// <summary>No posted document with that number.</summary>
    [Text("en", "No posted document has this number.")]
    [Text("et", "Selle numbriga kinnitatud dokumenti pole.")]
    public const string UnknownDocument = "e-invoice.unknown-document";

    /// <summary>
    /// The document was issued elsewhere under another number (its <c>issuedNo</c>, spec issued-numbers-and-annex-warnings,
    /// "Not in this change"): New Day does not send its e-invoice, since the customer already received the document from
    /// the system that issued it. Field <c>documentNo</c>, rule <c>issued-here</c>. Args: <c>documentNo</c>, <c>issuedNo</c>.
    /// </summary>
    [Text("en", "{documentNo} was issued elsewhere as {issuedNo}, so New Day does not send it as an e-invoice.")]
    [Text("et", "{documentNo} on väljastatud mujal numbriga {issuedNo}, seega New Day seda elektroonilise arvena ei saada.")]
    [NextStep("en", "Send the e-invoice from the system that issued the document.")]
    [NextStep("et", "Saada elektrooniline arve süsteemist, mis dokumendi väljastas.")]
    public const string IssuedElsewhere = "e-invoice.issued-elsewhere";

    /// <summary>
    /// Refuses <c>sales.mark-internal-correction</c> (a validator of this module, which owns the outbound streams): the
    /// credit memo or its invoice was e-invoiced (sent, a send pending, or an automatic send pending), so the party
    /// received it (spec annex-internal-pairs AP12, AP13). Field <c>creditMemoNo</c>, rule
    /// <c>internal-correction-not-e-invoiced</c>. Args: <c>document</c>.
    /// </summary>
    [Text("en", "{document} was sent or is being sent as an e-invoice, so the pair cannot be marked an internal correction.")]
    [Text("et", "{document} on saadetud või saadetakse elektroonilise arvena, seega ei saa paari märkida sisemiseks parandukseks.")]
    [NextStep("en", "Leave the pair listed: the customer received the document. Mark only pairs that were never issued.")]
    [NextStep("et", "Jäta paar loetellu: klient sai dokumendi kätte. Märgi ainult paare, mida pole kunagi väljastatud.")]
    public const string InternalCorrectionEInvoiced = "e-invoice.internal-correction-e-invoiced";

    /// <summary>
    /// <c>e-invoice.send</c> of a document of a pair marked an internal correction (spec annex-internal-pairs AP8): it was
    /// never issued to the party. Field <c>documentNo</c>, rule <c>not-internal-correction</c>. Args: <c>documentNo</c>,
    /// <c>creditMemoNo</c>.
    /// </summary>
    [Text("en", "{documentNo} is marked an internal correction ({creditMemoNo}), so it is not sent.")]
    [Text("et", "{documentNo} on märgitud sisemiseks parandukseks ({creditMemoNo}), seega seda ei saadeta.")]
    [NextStep("en", "Unmark the internal correction first if the party should receive it.")]
    [NextStep("et", "Kui osapool peab selle saama, eemalda enne sisemise paranduse märge.")]
    public const string InternalCorrectionMarked = "e-invoice.internal-correction-marked";

    /// <summary>
    /// A standalone sales credit memo (its invoice is not in New Day) is posted but not issued from New Day, so it is not
    /// sent as an e-invoice (docs/specs/standalone-credit-memos.md SCM45, open question 8).
    /// </summary>
    [Text("en", "A credit memo of an invoice that is not in New Day is not issued from New Day, so it is not sent as an electronic invoice.")]
    [Text("et", "Kreeditarvet arvele, mida New Days pole, New Dayst ei väljastata, seega seda elektroonilise arvena ei saadeta.")]
    [NextStep("en", "Send the credit memo to the customer from the system that issued the original invoice.")]
    [NextStep("et", "Saada kreeditarve kliendile süsteemist, kus algne arve väljastati.")]
    public const string CreditMemoNotIssued = "e-invoice.credit-memo-not-issued";

    /// <summary>An attempt is still pending.</summary>
    [Text("en", "A sending attempt is still pending.")]
    [Text("et", "Saatmiskatse on veel pooleli.")]
    public const string SendPending = "e-invoice.send-pending";

    /// <summary>A reason is required.</summary>
    [Text("en", "A reason is required.")]
    [Text("et", "Põhjus on kohustuslik.")]
    public const string ReasonRequired = "e-invoice.reason-required";

    /// <summary>An EN 16931 or format rule is broken; the rule says which.</summary>
    [Text("en", "The electronic invoice breaks a rule of its standard or format.")]
    [Text("et", "Elektrooniline arve rikub oma standardi või vormingu reeglit.")]
    [NextStep("en", "Correct the document or its parties' data, then send again.")]
    [NextStep("et", "Paranda dokumenti või osapoolte andmeid ja saada uuesti.")]
    public const string BusinessRule = "e-invoice.business-rule";

    /// <summary>The attempt is not the pending one.</summary>
    [Text("en", "The attempt is not the pending one.")]
    [Text("et", "See katse ei ole pooleliolev katse.")]
    public const string AttemptNotPending = "e-invoice.attempt-not-pending";

    /// <summary>The attempt was never sent.</summary>
    [Text("en", "The attempt was never sent.")]
    [Text("et", "Seda katset pole saadetud.")]
    public const string AttemptNotSent = "e-invoice.attempt-not-sent";

    /// <summary>
    /// The error of an attempt marked <see cref="OutboundEInvoiceStatus.Unconfirmed"/> (spec e-invoice-channel-seams, decision
    /// 53): no delivery report came within <c>days</c> of its sending. Args: <c>days</c>.
    /// </summary>
    [Text("en", "No delivery report came within {days} days of sending, so the channel is no longer asked about it. Ask the customer whether the e-invoice arrived; if it did not, send it again with a reason.")]
    [Text("et", "Kohaletoimetamise teadet ei tulnud {days} päeva jooksul pärast saatmist, seega kanalilt seda enam ei küsita. Küsi kliendilt, kas elektrooniline arve jõudis kohale; kui ei jõudnud, saada see põhjusega uuesti.")]
    public const string DeliveryUnconfirmed = "e-invoice.delivery-unconfirmed";

    /// <summary>
    /// Refuses <c>e-invoice.record-delivery-unconfirmed</c> (spec e-invoice-channel-seams, decision 53): the attempt is not the
    /// e-invoice's latest, or it is not sent without a report. Field <c>attempt</c>, rule <c>attempt-awaits-report</c>.
    /// </summary>
    [Text("en", "The attempt is not the latest one sent without a delivery report.")]
    [Text("et", "See katse ei ole viimane saadetud katse, millel pole kohaletoimetamise teadet.")]
    public const string NotAwaitingReport = "e-invoice.attempt-not-awaiting-report";

    /// <summary>The same file was received before.</summary>
    [Text("en", "The same file was received before.")]
    [Text("et", "Sama fail on juba varem saabunud.")]
    public const string DuplicateFile = "e-invoice.duplicate-file";

    /// <summary>An inbound e-invoice with that id exists already (a different message under a reused id).</summary>
    [Text("en", "A received electronic invoice with this id already exists.")]
    [Text("et", "Selle tunnusega saabunud elektrooniline arve on juba olemas.")]
    public const string InboundExists = "e-invoice.inbound-exists";

    /// <summary>The same seller's invoice number was received before.</summary>
    [Text("en", "The same seller's invoice with this number was received before.")]
    [Text("et", "Sama müüja selle numbriga arve on juba varem saabunud.")]
    [NextStep("en", "Set aside the received electronic invoice that holds the number first.")]
    [NextStep("et", "Pane kõigepealt kõrvale saabunud elektrooniline arve, millel see number on.")]
    public const string DuplicateNumber = "e-invoice.duplicate-number";

    /// <summary>No such vendor.</summary>
    [Text("en", "The vendor does not exist.")]
    [Text("et", "Sellist hankijat pole.")]
    public const string VendorNotFound = "e-invoice.vendor-not-found";

    /// <summary>The vendor's identifiers contradict the seller's.</summary>
    [Text("en", "The vendor's identifiers contradict the seller's.")]
    [Text("et", "Hankija tunnused ei ühti müüja omadega.")]
    public const string VendorMismatch = "e-invoice.vendor-mismatch";

    /// <summary>
    /// The e-invoice's sender is not authenticated: it came by mail whose DMARC result was not <c>pass</c>, or was uploaded
    /// by an agent, plugin or the system rather than a person. Anyone could have sent it, so no vendor is matched from its
    /// seller identifiers (spec inbox-hand-on IN98, IN107). A problem of the received e-invoice, or the refusal of a
    /// receive of such an item that names a vendor (IN108).
    /// </summary>
    [Text("en", "The sender of this electronic invoice is not authenticated: a mail that did not pass DMARC, or a file uploaded by an agent or service rather than a person.")]
    [Text("et", "Selle elektroonilise arve saatja ei ole autenditud: DMARC-kontrolli mitte läbinud kiri või agendi või teenuse, mitte inimese üles laaditud fail.")]
    [NextStep("en", "Check it with the seller before booking it, and assign the vendor yourself.")]
    [NextStep("et", "Enne kirjendamist kontrolli arve müüjalt üle ja määra hankija ise.")]
    public const string SenderNotAuthenticated = "e-invoice.sender-not-authenticated";

    /// <summary>No such inbound e-invoice.</summary>
    [Text("en", "The received electronic invoice does not exist.")]
    [Text("et", "Sellist saabunud elektroonilist arvet pole.")]
    public const string InboundNotFound = "e-invoice.inbound-not-found";

    /// <summary>Only a signed-in person may do this.</summary>
    [Text("en", "Only a signed-in person can do this.")]
    [Text("et", "Seda saab teha ainult sisse loginud inimene.")]
    public const string NeedsPerson = "e-invoice.needs-person";

    /// <summary>The inbound e-invoice is converted or discarded.</summary>
    [Text("en", "The received electronic invoice is already booked or set aside.")]
    [Text("et", "Saabunud elektrooniline arve on juba kirjendatud või kõrvale pandud.")]
    [NextStep("en", "Open the received electronic invoice to see what became of it.")]
    [NextStep("et", "Ava saabunud elektrooniline arve, et näha, mis sellega juhtus.")]
    public const string InboundClosed = "e-invoice.inbound-closed";

    /// <summary>The inbound e-invoice is not discarded.</summary>
    [Text("en", "The received electronic invoice is not set aside.")]
    [Text("et", "Saabunud elektrooniline arve ei ole kõrvale pandud.")]
    public const string NotDiscarded = "e-invoice.not-discarded";

    /// <summary>The inbound e-invoice is a credit note.</summary>
    [Text("en", "The received electronic invoice is a credit note.")]
    [Text("et", "Saabunud elektrooniline arve on kreeditarve.")]
    public const string InboundNotAnInvoice = "e-invoice.inbound-not-an-invoice";

    /// <summary>The inbound e-invoice could not be read.</summary>
    [Text("en", "The received electronic invoice could not be read.")]
    [Text("et", "Saabunud elektroonilist arvet ei õnnestunud lugeda.")]
    public const string InboundUnreadable = "e-invoice.inbound-unreadable";

    /// <summary>The purchase invoice's vendor is not the inbound e-invoice's.</summary>
    [Text("en", "The purchase invoice's vendor is not the received electronic invoice's.")]
    [Text("et", "Ostuarve hankija ei ole saabunud elektroonilise arve oma.")]
    public const string InboundVendorMismatch = "e-invoice.inbound-vendor-mismatch";

    /// <summary>The purchase invoice's vendor invoice number is not the inbound e-invoice's.</summary>
    [Text("en", "The purchase invoice's vendor invoice number is not the received electronic invoice's.")]
    [Text("et", "Ostuarve hankija arve number ei ole saabunud elektroonilise arve oma.")]
    public const string InboundNumberMismatch = "e-invoice.inbound-number-mismatch";

    /// <summary>The purchase invoice's total is not the inbound e-invoice's.</summary>
    [Text("en", "The purchase invoice's total is not the received electronic invoice's.")]
    [Text("et", "Ostuarve kogusumma ei ole saabunud elektroonilise arve oma.")]
    public const string InboundTotalMismatch = "e-invoice.inbound-total-mismatch";

    /// <summary>The purchase invoice's currency is not the inbound e-invoice's.</summary>
    [Text("en", "The purchase invoice's currency is not the received electronic invoice's.")]
    [Text("et", "Ostuarve valuuta ei ole saabunud elektroonilise arve oma.")]
    public const string InboundCurrencyMismatch = "e-invoice.inbound-currency-mismatch";

    /// <summary>No open inbound e-invoice holds the seller's number (record it as received), or the inbound e-invoice is not a duplicate.</summary>
    [Text("en", "The received electronic invoice is not a duplicate.")]
    [Text("et", "Saabunud elektrooniline arve ei ole topelt.")]
    [NextStep("en", "Record it as a received electronic invoice, or reopen it first if it is set aside.")]
    [NextStep("et", "Salvesta see saabunud elektroonilise arvena või ava see kõigepealt uuesti, kui see on kõrvale pandud.")]
    public const string NotADuplicate = "e-invoice.not-a-duplicate";

    /// <summary>The inbound e-invoice is a duplicate; a person accepts it first.</summary>
    [Text("en", "The received electronic invoice repeats an invoice number received before.")]
    [Text("et", "Saabunud elektroonilise arve number on juba varem saabunud.")]
    [NextStep("en", "Set the other received electronic invoice aside, then receive this one anyway.")]
    [NextStep("et", "Pane teine saabunud elektrooniline arve kõrvale ja võta see arve siiski vastu.")]
    public const string InboundDuplicate = "e-invoice.inbound-duplicate";

    /// <summary>A proposal must name each received line exactly once.</summary>
    [Text("en", "The proposal must name each received line exactly once.")]
    [Text("et", "Ettepanek peab nimetama iga saabunud rida täpselt üks kord.")]
    public const string ProposalLinesInvalid = "e-invoice.proposal-lines-invalid";

    /// <summary>The bytes are not a format any installed module recognizes.</summary>
    [Text("en", "The file is not in a format any installed module recognizes.")]
    [Text("et", "Fail ei ole üheski paigaldatud moodulile tuntud vormingus.")]
    public const string UnknownFormat = "e-invoice.unknown-format";

    /// <summary>The XML has a DTD or an entity declaration.</summary>
    [Text("en", "The XML has a DTD or an entity declaration.")]
    [Text("et", "XML sisaldab DTD-d või olemi deklaratsiooni.")]
    public const string XmlDtd = "e-invoice.xml-dtd";

    /// <summary>The file is larger than <see cref="EInvoiceXml.MaxBytes"/>.</summary>
    [Text("en", "The file is too large.")]
    [Text("et", "Fail on liiga suur.")]
    public const string TooLarge = "e-invoice.too-large";

    /// <summary>The bytes are not well-formed XML.</summary>
    [Text("en", "The file is not well-formed XML.")]
    [Text("et", "Fail ei ole korrektne XML.")]
    public const string NotXml = "e-invoice.not-xml";

    /// <summary>A field's value is malformed (the rule names the business term).</summary>
    [Text("en", "A field's value is not valid.")]
    [Text("et", "Välja väärtus ei sobi.")]
    public const string FieldInvalid = "e-invoice.field-invalid";

    /// <summary>One file holds more than one invoice.</summary>
    [Text("en", "The file holds more than one invoice.")]
    [Text("et", "Failis on rohkem kui üks arve.")]
    public const string MultipleInvoices = "e-invoice.multiple-invoices";

    /// <summary>The channel does not know the buyer as a receiver.</summary>
    [Text("en", "The channel does not know the buyer as a receiver.")]
    [Text("et", "Kanal ei tunne ostjat vastuvõtjana.")]
    public const string ReceiverNotRegistered = "e-invoice.receiver-not-registered";

    /// <summary>
    /// The e-invoice is not sent without its PDF: the channel needs one with it, or the PDF could not be made within 24 hours
    /// (spec e-invoice-channel-seams, decision 14a, #907).
    /// </summary>
    [Text("en", "The electronic invoice is not sent without its PDF.")]
    [Text("et", "Elektroonilist arvet ei saadeta ilma PDF-ita.")]
    public const string PdfRequired = "e-invoice.pdf-required";

    /// <summary>The channel stayed unreachable; the attempt was given up.</summary>
    [Text("en", "The channel could not be reached; the request was given up.")]
    [Text("et", "Kanalit ei õnnestunud tabada; taotlusest loobuti.")]
    public const string ChannelUnavailable = "e-invoice.channel-unavailable";

    /// <summary>
    /// The bytes pinned for this send attempt are no longer in the content store (#508 ILE3): the attempt cannot resend
    /// what it sent before, so it is recorded as failed and a new attempt builds new bytes under a new key.
    /// </summary>
    [Text("en", "The stored file of this sending attempt is missing; send the electronic invoice again.")]
    [Text("et", "Selle saatmiskatse salvestatud fail puudub; saada elektrooniline arve uuesti.")]
    public const string AttemptContentMissing = "e-invoice.attempt-content-missing";

    /// <summary>The channel refused for another reason.</summary>
    [Text("en", "The channel refused the request.")]
    [Text("et", "Kanal lükkas taotluse tagasi.")]
    public const string ChannelRejected = "e-invoice.channel-rejected";

    /// <summary>
    /// The buyer's country is unknown: the posted snapshot has no country of two capital letters and the VAT number no prefix
    /// (spec e-invoice-channel-seams, decisions 9 and 9a). The reason of a refused automatic send on a channel with a receiver
    /// register, and a warning when a person sends the e-invoice (field <c>documentNo</c>, rule <c>buyer-country</c>, no args).
    /// </summary>
    [Text("en", EInvoiceTexts.BuyerCountryMissing)]
    [Text("et", "Kliendil puudub riik ja registrikood võib kuuluda mõne teise riigi ettevõttele. Kontrolli enne ise saatmist, kes klient on.")]
    public const string BuyerCountryMissing = "e-invoice.buyer-country-missing";

    /// <summary>
    /// A posting waited 24 hours for the channel to say whether the buyer is a receiver (spec e-invoice-channel-seams, decision
    /// 12): the reason of a refused automatic send. A person can send the e-invoice without giving a reason.
    /// </summary>
    [Text("en", EInvoiceTexts.ReceiverCheckUnavailable)]
    [Text("et", "Operaatori vastuvõtjate nimekirja ei saanud 24 tunni jooksul lugeda, seetõttu arvet automaatselt ei saadetud.")]
    public const string ReceiverCheckUnavailable = "e-invoice.receiver-check-unavailable";

    /// <summary>A sync of the receiver register got a list without a number; nothing was replaced (spec e-invoice-channel-seams, decision 6).</summary>
    [Text("en", EInvoiceTexts.RegisterEmpty)]
    [Text("et", "Kanali vastuvõtjate nimekiri oli tühi; varasem nimekiri jäi alles.")]
    public const string RegisterEmpty = "e-invoice.register-empty";

    /// <summary>
    /// A sync of the receiver register got less than half of a copy of at least 1,000 numbers; nothing was replaced (spec
    /// e-invoice-channel-seams, decision 6). When the list really halved, the server setting
    /// <see cref="EInvoiceRegisterSync.SmallestRegisterKey"/> accepts it.
    /// </summary>
    [Text("en", EInvoiceTexts.RegisterIncomplete)]
    [Text("et", "Kanali vastuvõtjate nimekiri oli alla poole varasemast; varasem nimekiri jäi alles.")]
    public const string RegisterIncomplete = "e-invoice.register-incomplete";

    /// <summary>
    /// A sync of the receiver register got a list that could not be stored, or one that is too long
    /// (<see cref="EInvoiceRegisterSync.LongestList"/>); nothing was replaced (spec e-invoice-channel-seams, decision 6).
    /// </summary>
    [Text("en", "The channel's receiver list could not be stored; the earlier list is kept.")]
    [Text("et", "Kanali vastuvõtjate nimekirja ei saanud salvestada; varasem nimekiri jäi alles.")]
    public const string RegisterNotStored = "e-invoice.register-not-stored";

    /// <summary>The channel has no agreement to make (spec e-invoice-channel-seams, ES54).</summary>
    [Text("en", "This channel needs no connection.")]
    [Text("et", "See kanal ei vaja ühendamist.")]
    public const string ConnectionNotNeeded = "e-invoice.connection-not-needed";

    /// <summary>The company's last connection request has no answer yet (ES54).</summary>
    [Text("en", "A connection request is still pending.")]
    [Text("et", "Ühendamise taotlus on veel pooleli.")]
    public const string ConnectionPending = "e-invoice.connection-pending";

    /// <summary>An answer to a connection request that nobody waits for (ES57).</summary>
    [Text("en", "No connection request is pending.")]
    [Text("et", "Ühtegi ühendamise taotlust pole pooleli.")]
    public const string ConnectionNotPending = "e-invoice.connection-not-pending";

    /// <summary>A connection request names another environment than the channel has, or none on a live channel (spec e-invoice-channel-seams, 24a).</summary>
    [Text("en", "The request does not name the environment that the channel has now.")]
    [Text("et", "Taotlus ei nimeta keskkonda, mis kanalil praegu on.")]
    public const string EnvironmentNotConfirmed = "e-invoice.environment-not-confirmed";

    /// <summary>A connection request names another registration number than the company card has, or none on a live channel (24i).</summary>
    [Text("en", "The request does not name the registration number that the company has now.")]
    [Text("et", "Taotlus ei nimeta registrikoodi, mis ettevõttel praegu on.")]
    public const string RegistrationNumberNotConfirmed = "e-invoice.registration-number-not-confirmed";

    /// <summary>A connection request of a company without a registration number (24i).</summary>
    [Text("en", "The company has no registration number.")]
    [Text("et", "Ettevõttel pole registrikoodi.")]
    [NextStep("en", "Enter the registration number in the company details.")]
    [NextStep("et", "Sisesta registrikood ettevõtte andmetesse.")]
    public const string RegistrationNumberMissing = "e-invoice.registration-number-missing";

    /// <summary>A connection for receiving on a channel that cannot receive (24g).</summary>
    [Text("en", "This channel cannot receive e-invoices.")]
    [Text("et", "Selle kanali kaudu ei saa elektroonilisi arveid vastu võtta.")]
    [NextStep("en", "Connect the company for sending only.")]
    [NextStep("et", "Ühenda ettevõte ainult saatmiseks.")]
    public const string ReceivingNotSupported = "e-invoice.receiving-not-supported";
}

/// <summary>The approved English texts of codes that are also recorded with a document or a sync, said once.</summary>
internal static class EInvoiceTexts
{
    /// <summary>Of <see cref="EInvoiceErrors.BuyerCountryMissing"/>.</summary>
    public const string BuyerCountryMissing = "The customer has no country, and the registration number may belong to a company in another country. Check who the customer is before you send it yourself.";

    /// <summary>Of <see cref="EInvoiceErrors.ReceiverCheckUnavailable"/>.</summary>
    public const string ReceiverCheckUnavailable = "The operator's receiver list could not be read for 24 hours, so the invoice was not sent automatically.";

    /// <summary>Of <see cref="EInvoiceErrors.RegisterEmpty"/>.</summary>
    public const string RegisterEmpty = "The channel's receiver list was empty; the earlier list is kept.";

    /// <summary>Of <see cref="EInvoiceErrors.RegisterIncomplete"/>.</summary>
    public const string RegisterIncomplete = "The channel's receiver list was less than half of the earlier one; the earlier list is kept.";

    /// <summary>Of <see cref="EInvoiceErrors.DeliveryUnconfirmed"/>, with the days of the event that marked the attempt.</summary>
    /// <param name="days">The days after its sending that the attempt waited for a report.</param>
    public static string DeliveryUnconfirmed(int days) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"No delivery report came within {days} {(days == 1 ? "day" : "days")} of sending, so the channel is no longer asked about it. Ask the customer whether the e-invoice arrived; if it did not, send it again with a reason.");
}
