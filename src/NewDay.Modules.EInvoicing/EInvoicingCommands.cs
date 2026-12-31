using NewDay.Kernel;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// Sets up e-invoicing for the company (record <see cref="EInvoicingStreams.Setup"/>, versioned): the channel to send
/// and receive through and the format to send in (spec N1–N3). Saving the same values again saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Channel">An installed channel's code.</param>
/// <param name="Format">An installed format's code that the channel carries.</param>
/// <param name="AutoSend">Send every invoice and credit memo posted while it is on (decided at posting, spec §5a) whose buyer the channel can reach; default true.</param>
/// <param name="Receive">Fetch received e-invoices from the channel; default true.</param>
[ContractName("e-invoice.set-up")]
[RequiresReason]
[Label("en", "Set up e-invoicing")]
[Label("et", "Seadista elektroonilised arved")]
public sealed record SetUpEInvoicing(
    Guid CommandId,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Format"), Label("et", "Vorming")] string Format,
    [Label("en", "Send automatically"), Label("et", "Saada automaatselt")] bool AutoSend = true,
    [Label("en", "Receive"), Label("et", "Võta vastu")] bool Receive = true) : Command(CommandId);

/// <summary>
/// Sends a posted sales invoice or credit memo as an e-invoice (spec N20–N29): builds the EN 16931 model from the
/// posted document, checks the EN 16931 rules and the format's own, and emits <see cref="EInvoiceSendRequested"/>
/// carrying the model; the outbound worker does the I/O. Refused, nothing is written. A resend (after an attempt was
/// sent, failed or rejected) needs a reason.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType"><c>sales-invoice</c> or <c>sales-credit-memo</c>.</param>
/// <param name="DocumentNo">The posted document's number.</param>
/// <param name="Reason">Why it is sent again; required once an attempt exists.</param>
[ContractName("e-invoice.send")]
[Label("en", "Send e-invoice")]
[Label("et", "Saada elektrooniline arve")]
public sealed record SendEInvoice(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary>Records that the channel accepted an attempt (spec N23–N25). Only the outbound worker runs it.</summary>
/// <param name="CommandId">The idempotency key (<see cref="EInvoiceOutboundWorker.RecordCommandId(TenantId, RecordedEvent)"/>).</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The attempt, from 1; must be the pending one.</param>
/// <param name="ContentSha256">The SHA-256 of the serialized e-invoice, lowercase hex.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="FileName">Its file name, e.g. <c>SI-1.xml</c>.</param>
/// <param name="MessageId">The channel's id of the message.</param>
/// <param name="AlreadySent">True when the channel answered that it already had this message.</param>
/// <param name="Environment">The environment of the channel that sent it (<see cref="EInvoiceEnvironments"/>); null when recorded before it was kept.</param>
/// <param name="Detail">What the operator said when it already had the message, cleaned and cut; null when it said nothing and when recorded before it was kept.</param>
[ContractName("e-invoice.record-sent")]
[InternalCommand]
[Label("en", "Record e-invoice sent")]
[Label("et", "Salvesta elektroonilise arve saatmine")]
public sealed record RecordEInvoiceSent(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string MessageId,
    [Label("en", "Already sent"), Label("et", "Juba saadetud")] bool AlreadySent = false,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail = null) : Command(CommandId);

/// <summary>Records that an attempt failed for good (spec N26, N27). Only the outbound worker runs it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The pending attempt.</param>
/// <param name="Code">The error code, e.g. <c>e-invoice.receiver-not-registered</c>.</param>
/// <param name="Message">The error message.</param>
/// <param name="Field">The error's field, or null.</param>
/// <param name="Rule">The error's rule, or null.</param>
[ContractName("e-invoice.record-send-failure")]
[InternalCommand]
[Label("en", "Record e-invoice failure")]
[Label("et", "Salvesta elektroonilise arve saatmise viga")]
public sealed record RecordEInvoiceSendFailure(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Message"), Label("et", "Teade")] string Message,
    [Label("en", "Field"), Label("et", "Väli")] string? Field = null,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule = null) : Command(CommandId);

/// <summary>Records that an automatic send was refused by the rules (spec N35). Only the outbound worker runs it.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Problems">The refusal's errors.</param>
[ContractName("e-invoice.record-auto-send-refusal")]
[InternalCommand]
[Label("en", "Record refused automatic e-invoice")]
[Label("et", "Salvesta tagasi lükatud automaatne elektrooniline arve")]
public sealed record RecordEInvoiceAutoSendRefusal(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<EInvoiceProblem> Problems) : Command(CommandId);

/// <summary>How the channel says a sent e-invoice fared.</summary>
public enum EInvoiceDeliveryState
{
    /// <summary>The buyer's mailbox has it.</summary>
    Delivered,

    /// <summary>The buyer or its operator refused it.</summary>
    ReceiverRejected,
}

/// <summary>Records a sent attempt's delivery status (spec N31, N32). Only the outbound worker runs it; the same status again records nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">A sent attempt.</param>
/// <param name="Status">The status.</param>
/// <param name="Detail">The channel's detail, or null.</param>
[ContractName("e-invoice.record-delivery-status")]
[InternalCommand]
[Label("en", "Record e-invoice delivery")]
[Label("et", "Salvesta elektroonilise arve kohaletoimetamine")]
public sealed record RecordEInvoiceDeliveryStatus(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "Status"), Label("et", "Olek")] EInvoiceDeliveryState Status,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail = null) : Command(CommandId);

/// <summary>
/// Marks a sent attempt without a delivery report <see cref="OutboundEInvoiceStatus.Unconfirmed"/> (spec e-invoice-channel-seams,
/// decision 53): the channel is no longer asked about it. Only the outbound worker runs it, and only once
/// <see cref="EInvoiceWorkerOptions.SentWindow"/> has passed since the sending: when the channel still knows nothing at the
/// attempt's last question, when the channel did not answer in that refresh, or without a call for an attempt sent to another
/// environment of its channel or without a message id. An attempt through a channel the server has no connection for is never
/// marked. An attempt that is not the latest one, or not sent, is refused (<see cref="EInvoiceErrors.NotAwaitingReport"/>); one
/// marked already records nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Attempt">The latest attempt, sent without a report.</param>
/// <param name="Days">The days after its sending that it waited for a report.</param>
[ContractName("e-invoice.record-delivery-unconfirmed")]
[InternalCommand]
[Label("en", "Record unconfirmed e-invoice delivery")]
[Label("et", "Salvesta elektroonilise arve kinnitamata kohaletoimetamine")]
public sealed record RecordEInvoiceDeliveryUnconfirmed(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "Days"), Label("et", "Päevi")] int Days) : Command(CommandId);

/// <summary>
/// Records a received e-invoice (spec N37–N48). Only the inbound worker runs it, with the file already stored and
/// parsed: the command carries typed fields only. The handler checks the EN 16931 rules on them, refuses the same
/// file twice (<c>e-invoice.duplicate-file</c>) and the same seller and number twice (<c>e-invoice.duplicate-number</c>),
/// and checks a proposed vendor against the seller's identifiers.
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="EInvoiceInboundWorker.ReceiveCommandId"/>).</param>
/// <param name="InboundId">The inbound e-invoice's id (<see cref="EInvoiceInboundWorker.InboundId"/>).</param>
/// <param name="Channel">The channel it came through.</param>
/// <param name="MessageId">The channel's message id.</param>
/// <param name="ContentSha256">The SHA-256 of the received file, lowercase hex.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="Format">The detected format's code, or null when none recognized it.</param>
/// <param name="Invoice">The parsed fields, or null when the file could not be read.</param>
/// <param name="ParseProblems">Why it could not be read, or the parser's field problems.</param>
/// <param name="PdfSha256">The SHA-256 of the PDF that came with it, or null.</param>
/// <param name="VendorId">The vendor the worker matched by identifiers, or null.</param>
/// <param name="InboxItemId">
/// The inbox item handed on (spec docs/specs/slice-4/inbox-hand-on.md IN60-IN68), or null for a channel's message. With
/// an item the channel is <c>inbox</c>, the message id the item id, and the item is completed in the same commit.
/// </param>
[ContractName("e-invoice.receive")]
[InternalCommand]
[Label("en", "Receive e-invoice")]
[Label("et", "Võta elektrooniline arve vastu")]
public sealed record ReceiveEInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve")] Guid InboundId,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string MessageId,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [Label("en", "Format"), Label("et", "Vorming")] string? Format,
    [Label("en", "Invoice"), Label("et", "Arve")] EInvoice? Invoice,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<EInvoiceProblem> ParseProblems,
    [Label("en", "PDF SHA-256"), Label("et", "PDF-i SHA-256")] string? PdfSha256 = null,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid? VendorId = null,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje"), Reference(InboxReadNames.ItemEntity)] Guid? InboxItemId = null) : Command(CommandId);

/// <summary>A person names the vendor of an inbound e-invoice (spec N49).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="VendorId">The vendor; its registration and VAT numbers must not contradict the seller's.</param>
[ContractName("e-invoice.assign-vendor")]
[Label("en", "Assign vendor")]
[Label("et", "Määra hankija")]
public sealed record AssignInboundEInvoiceVendor(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference(EInvoicingReadNames.Inbound)] Guid InboundId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid VendorId) : Command(CommandId);

/// <summary>The account and tax category proposed for one received line.</summary>
/// <param name="LineNo">The received line's position, from 1.</param>
/// <param name="Account">The G/L account the line should post to.</param>
/// <param name="TaxCategory">The tax category.</param>
public sealed record ProposedPurchaseLine(
    [Label("en", "Line"), Label("et", "Rida")] int LineNo,
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.PostingAccount)] string Account,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string TaxCategory);

/// <summary>
/// Records a proposal for posting an inbound e-invoice (spec N50): an account and tax category per received line. Agents
/// may propose; the person who posts sees it prefilled.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Lines">One entry per received line, each line number once.</param>
[ContractName("e-invoice.propose-purchase-invoice")]
[Label("en", "Propose purchase invoice")]
[Label("et", "Paku ostuarve")]
public sealed record ProposeInboundPurchaseInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference(EInvoicingReadNames.Inbound)] Guid InboundId,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<ProposedPurchaseLine> Lines) : Command(CommandId);

/// <summary>A person sets an inbound e-invoice aside (spec N56), e.g. because it was entered by hand. Reversed by <see cref="ReopenInboundEInvoice"/>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("e-invoice.discard-inbound")]
[Label("en", "Discard inbound e-invoice")]
[Label("et", "Jäta saabunud elektrooniline arve kõrvale")]
public sealed record DiscardInboundEInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference(EInvoicingReadNames.Inbound)] Guid InboundId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>A person takes a discarded inbound e-invoice back (spec N56): the compensating command of <see cref="DiscardInboundEInvoice"/>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("e-invoice.reopen-inbound")]
[Label("en", "Reopen inbound e-invoice")]
[Label("et", "Ava saabunud elektrooniline arve uuesti")]
public sealed record ReopenInboundEInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference(EInvoicingReadNames.Inbound)] Guid InboundId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>
/// Records a received file whose seller and number another open inbound e-invoice holds (spec N80–N82, #289): the
/// inbound worker runs it after <see cref="ReceiveEInvoice"/> was refused with <c>e-invoice.duplicate-number</c>, so
/// people see the file as a <c>duplicate</c> pointing at the holder. The handler finds the holder itself; it refuses a
/// number nobody holds (<c>e-invoice.not-a-duplicate</c>), an existing inbound id and a file hash received before.
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="EInvoiceInboundWorker.DuplicateCommandId"/>).</param>
/// <param name="InboundId">The inbound e-invoice's id (<see cref="EInvoiceInboundWorker.InboundId"/>).</param>
/// <param name="Channel">The channel it came through.</param>
/// <param name="MessageId">The channel's message id.</param>
/// <param name="ContentSha256">The SHA-256 of the received file, lowercase hex.</param>
/// <param name="Length">Its length in bytes.</param>
/// <param name="Format">The detected format's code.</param>
/// <param name="Invoice">The parsed fields.</param>
/// <param name="ParseProblems">The parser's field problems.</param>
/// <param name="PdfSha256">The SHA-256 of the PDF that came with it, or null.</param>
/// <param name="VendorId">The vendor the worker matched by identifiers, or null.</param>
[ContractName("e-invoice.record-duplicate")]
[InternalCommand]
[Label("en", "Record duplicate e-invoice")]
[Label("et", "Salvesta topelt elektrooniline arve")]
public sealed record RecordDuplicateEInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve")] Guid InboundId,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string MessageId,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [Label("en", "Format"), Label("et", "Vorming")] string Format,
    [Label("en", "Invoice"), Label("et", "Arve")] EInvoice Invoice,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<EInvoiceProblem> ParseProblems,
    [Label("en", "PDF SHA-256"), Label("et", "PDF-i SHA-256")] string? PdfSha256 = null,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] Guid? VendorId = null) : Command(CommandId);

/// <summary>
/// A person receives a duplicate anyway after review (spec N85, #289): it becomes a received inbound e-invoice and takes
/// the seller's number. Refused while another open inbound e-invoice holds the number (discard that one first).
/// Reversed by <see cref="DiscardInboundEInvoice"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InboundId">The duplicate inbound e-invoice.</param>
/// <param name="Reason">Why; required.</param>
[ContractName("e-invoice.accept-duplicate")]
[Label("en", "Receive duplicate anyway")]
[Label("et", "Võta topelt arve siiski vastu")]
public sealed record AcceptDuplicateEInvoice(
    Guid CommandId,
    [Label("en", "Inbound e-invoice"), Label("et", "Saabunud elektrooniline arve"), Reference(EInvoicingReadNames.Inbound)] Guid InboundId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);
