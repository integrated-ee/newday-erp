using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>Where a sent message stands (spec docs/specs/slice-4/email.md). On the wire in kebab case: <c>requested</c>, <c>sent</c>, <c>delivered</c>, <c>soft-bounce</c>, <c>hard-bounce</c>, <c>complaint</c>, <c>suppressed</c>, <c>failed</c>.</summary>
public enum EmailStatus
{
    /// <summary>Asked for; the worker has not handed it to the transport yet (or the transport is down).</summary>
    Requested,

    /// <summary>The transport accepted it.</summary>
    Sent,

    /// <summary>The provider reported delivery.</summary>
    Delivered,

    /// <summary>The provider reported a temporary delivery problem (mailbox full, greylisting).</summary>
    SoftBounce,

    /// <summary>The recipient does not exist or refused it permanently (at sending, or reported later).</summary>
    HardBounce,

    /// <summary>The recipient marked it as spam.</summary>
    Complaint,

    /// <summary>The provider did not send it because the address is on its suppression list.</summary>
    Suppressed,

    /// <summary>It could not be sent (the server refused the message, the PDF was missing, or the worker gave up).</summary>
    Failed,
}

/// <summary>A delivery event reported by a provider or found at sending (<see cref="RecordEmailDeliveryStatus"/>).</summary>
public enum EmailDeliveryStatus
{
    /// <summary>Delivered to the recipient's mailbox.</summary>
    Delivered,

    /// <summary>A temporary delivery problem.</summary>
    SoftBounce,

    /// <summary>A permanent delivery failure: flags the address.</summary>
    HardBounce,

    /// <summary>The recipient marked the message as spam: flags the address.</summary>
    Complaint,

    /// <summary>The provider suppressed the address: flags the address.</summary>
    Suppressed,
}

/// <summary>The PDF a message carries: a rendered version of the document, read from the content store when sending.</summary>
/// <param name="AttachmentId">The rendered version's attachment.</param>
/// <param name="Sha256">The PDF's SHA-256 (the content store key).</param>
/// <param name="Length">The PDF's length in bytes.</param>
/// <param name="FileName">The file name, e.g. <c>SI-1.pdf</c> or <c>SI-1 (2).pdf</c>.</param>
/// <param name="MediaType"><c>application/pdf</c>.</param>
/// <param name="Version">The rendered version (<see cref="DocumentRendered.Version"/>).</param>
public sealed record EmailAttachmentRef(
    [Label("en", "Attachment"), Label("et", "Manus")] Guid AttachmentId,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string Sha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Version"), Label("et", "Versioon")] int Version);

/// <summary>
/// Sends the latest rendered PDF of a posted sales invoice or credit memo to one address (spec E1–E11). Pure: writes
/// <see cref="DocumentEmailRequested"/> (subject, body, reply-to and the PDF reference) on
/// <see cref="EmailStreams.Message"/> with the command id as message id; the email worker sends it after commit.
/// Refused <c>document.unknown-document</c> (<c>documentNo</c>) for a document that is not posted,
/// <c>email.document-not-rendered</c> (<c>documentNo</c>) before its PDF exists, <c>email.recipient-required</c> and
/// <c>email.address-invalid</c> (<c>to</c>), <c>email.address-suppressed</c> (<c>to</c>) for a flagged address and
/// <c>email.message-too-long</c> (<c>message</c>).
/// </summary>
/// <param name="CommandId">The idempotency key; also the message id.</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="DocumentNo">The posted document's number.</param>
/// <param name="To">The recipient's address, typed by the person.</param>
/// <param name="Message">A short note added to the body, or null.</param>
[ContractName("email.send")]
[Label("en", "Send by email")]
[Label("et", "Saada e-postiga")]
public sealed record SendDocumentEmail(
    Guid CommandId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] [Label("en", "To"), Label("et", "Saaja")] string To,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Message"), Label("et", "Sõnum")] string? Message = null) : Command(CommandId);

/// <summary>A message was asked for (stream <see cref="EmailStreams.Message"/>): everything the worker will send.</summary>
/// <param name="MessageId">The message id (the <see cref="SendDocumentEmail"/> command id).</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="To">The normalized recipient address.</param>
/// <param name="ReplyTo">The seller's e-mail (company details, else a legacy document profile), or null.</param>
/// <param name="FromName">The sender's display name: the company's name.</param>
/// <param name="Language">The language of the subject and body: the PDF's template language.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Body">The plain-text body.</param>
/// <param name="Attachment">The PDF.</param>
[ContractName("email.requested")]
[Label("et", "E-kiri tellitud")]
public sealed record DocumentEmailRequested(
    Guid MessageId,
    string DocumentType,
    string DocumentNo,
    [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string To,
    [AgentVisible("the company's own reply address")] [UnattributedPersonalData("the reply-to address: the company's own e-mail (not personal data: the company is the controller) or, for a company without one, a legacy document profile's address, which can be a person's; listed, sealed with the other e-mail addresses in a later increment (#349)")] string? ReplyTo,
    [AgentVisible(TrustReasons.CompanyText)] string FromName,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)] string Subject,
    [AgentVisible(TrustReasons.CompanyText)] string Body,
    EmailAttachmentRef Attachment) : Event;

/// <summary>
/// Records that the transport accepted a message (spec E12). Only the email worker runs it (no scope). Emits
/// <see cref="EmailSent"/>. Refused <c>email.unknown-message</c> and <c>email.already-recorded</c> (<c>messageId</c>).
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="DocumentEmailWorker.SentCommandId"/>).</param>
/// <param name="MessageId">The message.</param>
/// <param name="Transport">The transport's name, e.g. <c>smtp</c>.</param>
/// <param name="ProviderMessageId">The provider's id of the message, or null.</param>
/// <param name="SentOn">
/// The UTC day of the worker's clock when the transport accepted it, or null: with a day, the message also counts
/// towards the company's daily sending limit (<see cref="EmailDailyCount"/>, spec E47). The worker's clock, not the
/// handler's: handlers stay clock-free.
/// </param>
[ContractName("email.record-sent")]
[InternalCommand]
[Label("en", "Record sent email")]
[Label("et", "Salvesta saadetud e-kiri")]
public sealed record RecordEmailSent(
    Guid CommandId,
    [Label("en", "Message"), Label("et", "Kiri")] Guid MessageId,
    [Label("en", "Transport"), Label("et", "Saatmisviis")] string Transport,
    [Label("en", "Provider message id"), Label("et", "Teenusepakkuja kirja tunnus")] string? ProviderMessageId = null,
    [Label("en", "Sent on"), Label("et", "Saatmise päev")] DateOnly? SentOn = null) : Command(CommandId);

/// <summary>A message sent on a day counts towards the company's daily sending limit (stream <see cref="EmailStreams.Daily"/>, spec E47).</summary>
/// <param name="Day">The UTC day of the worker's clock.</param>
/// <param name="MessageId">The message sent.</param>
[ContractName("email.send-counted")]
[Label("et", "E-kiri päeva saatmiste hulka arvatud")]
public sealed record EmailSendCounted(DateOnly Day, Guid MessageId) : Event;

/// <summary>How many messages the worker sent for a company on one UTC day (stream <see cref="EmailStreams.Daily"/>).</summary>
/// <param name="Day">The day.</param>
/// <param name="Sent">Messages sent that day.</param>
public sealed record EmailDailyCount(DateOnly Day, int Sent);

/// <summary>The transport accepted a message (stream <see cref="EmailStreams.Message"/>). When: the commit time.</summary>
/// <param name="MessageId">The message.</param>
/// <param name="Transport">The transport's name.</param>
/// <param name="ProviderMessageId">The provider's id, or null.</param>
[ContractName("email.sent")]
[Label("et", "E-kiri saadetud")]
public sealed record EmailSent(Guid MessageId, string Transport, string? ProviderMessageId) : Event;

/// <summary>
/// Records that a message could not be sent (spec E17–E19). Only the email worker runs it (no scope). Emits
/// <see cref="EmailFailed"/>. Refused <c>email.unknown-message</c> and <c>email.already-recorded</c> (<c>messageId</c>).
/// </summary>
/// <param name="CommandId">The idempotency key (<see cref="DocumentEmailWorker.FailureCommandId"/>).</param>
/// <param name="MessageId">The message.</param>
/// <param name="Code">The failure's code: <c>email.send-failed</c>, <c>email.rejected-by-server</c> or <c>email.attachment-missing</c>.</param>
/// <param name="Message">What went wrong, with the server's answer when there is one.</param>
[ContractName("email.record-failure")]
[InternalCommand]
[Label("en", "Record email failure")]
[Label("et", "Salvesta e-kirja saatmise viga")]
public sealed record RecordEmailFailure(
    Guid CommandId,
    [Label("en", "Message"), Label("et", "Kiri")] Guid MessageId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Text"), Label("et", "Tekst")] string Message) : Command(CommandId);

/// <summary>A message could not be sent (stream <see cref="EmailStreams.Message"/>).</summary>
/// <param name="MessageId">The message.</param>
/// <param name="Code">The failure's code.</param>
/// <param name="Message">What went wrong.</param>
[ContractName("email.failed")]
[Label("et", "E-kirja saatmine ebaõnnestus")]
public sealed record EmailFailed(Guid MessageId, string Code, [UntrustedText("a remote mail server's or e-invoice operator's response")] string Message) : Event;

/// <summary>
/// Records a delivery event of a message (spec E15, E20–E26): from the worker when the server refuses the recipient
/// at sending, or from a provider adapter later. No scope. Emits <see cref="EmailDeliveryStatusRecorded"/> (nothing
/// when the message's last recorded delivery status is the same); a hard bounce, complaint or suppression also flags
/// the address (<see cref="EmailAddressFlagged"/>) unless it is flagged already. Refused <c>email.unknown-message</c>
/// and, for a failed message, <c>email.already-recorded</c> (<c>messageId</c>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="MessageId">The message.</param>
/// <param name="Status">What happened.</param>
/// <param name="Detail">The server's or provider's text, e.g. <c>550 5.1.0 Requested action not taken: mailbox unavailable</c>.</param>
[ContractName("email.record-delivery-status")]
[InternalCommand]
[Label("en", "Record email delivery status")]
[Label("et", "Salvesta e-kirja kohaletoimetamise olek")]
public sealed record RecordEmailDeliveryStatus(
    Guid CommandId,
    [Label("en", "Message"), Label("et", "Kiri")] Guid MessageId,
    [Label("en", "Status"), Label("et", "Olek")] EmailDeliveryStatus Status,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Üksikasjad")] string? Detail = null) : Command(CommandId);

/// <summary>A delivery event of a message (stream <see cref="EmailStreams.Message"/>).</summary>
/// <param name="MessageId">The message.</param>
/// <param name="Status">What happened.</param>
/// <param name="Recipient">The message's recipient.</param>
/// <param name="Detail">The server's or provider's text, or null.</param>
[ContractName("email.delivery-status-recorded")]
[Label("et", "E-kirja kohaletoimetamise olek salvestatud")]
public sealed record EmailDeliveryStatusRecorded(Guid MessageId, EmailDeliveryStatus Status, [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string Recipient, [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail) : Event;

/// <summary>An address bounced hard, complained or was suppressed: sending to it is refused until a person clears the flag (stream <see cref="EmailStreams.Address"/>).</summary>
/// <param name="Address">The normalized address.</param>
/// <param name="Reason">The delivery status that flagged it.</param>
/// <param name="MessageId">The message that bounced.</param>
/// <param name="Detail">The server's or provider's text, or null.</param>
[ContractName("email.address-flagged")]
[Label("et", "E-posti aadress märgistatud")]
public sealed record EmailAddressFlagged([AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string Address, EmailDeliveryStatus Reason, Guid MessageId, [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail) : Event;

/// <summary>
/// Clears an address's flag after a person checked it (spec E29, E30); the compensating command of a flag. Emits
/// <see cref="EmailAddressFlagCleared"/>. Refused <c>email.address-invalid</c> and <c>email.address-not-flagged</c>
/// (<c>address</c>), <c>email.reason-required</c> (<c>reason</c>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Address">The address.</param>
/// <param name="Reason">Why it may be used again.</param>
[ContractName("email.clear-address-flag")]
[Label("en", "Allow email address again")]
[Label("et", "Luba e-posti aadress uuesti")]
public sealed record ClearEmailAddressFlag(
    Guid CommandId,
    [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] [Label("en", "Address"), Label("et", "Aadress")] string Address,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>An address's flag was cleared (stream <see cref="EmailStreams.Address"/>).</summary>
/// <param name="Address">The normalized address.</param>
/// <param name="Reason">The reason given.</param>
[ContractName("email.address-flag-cleared")]
[Label("et", "E-posti aadressi märgistus eemaldatud")]
public sealed record EmailAddressFlagCleared([AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string Address, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>A message (stream <see cref="EmailStreams.Message"/>).</summary>
/// <param name="Request">What was asked for.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Transport">The transport that accepted it, or null.</param>
/// <param name="ProviderMessageId">The provider's id, or null.</param>
/// <param name="Code">The failure's code for <see cref="EmailStatus.Failed"/>, else null.</param>
/// <param name="Detail">The text of the failure or delivery event that set <paramref name="Status"/>, or null.</param>
/// <param name="LastDeliveryStatus">The last delivery status recorded, or null: the same status again records nothing (spec E24).</param>
/// <remarks>A later <see cref="EmailDeliveryStatus.Delivered"/> or <see cref="EmailDeliveryStatus.SoftBounce"/> never replaces a hard bounce, complaint or suppression (spec E23).</remarks>
public sealed record EmailMessageState(
    DocumentEmailRequested Request,
    EmailStatus Status,
    string? Transport,
    string? ProviderMessageId,
    string? Code,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail,
    EmailDeliveryStatus? LastDeliveryStatus = null);

/// <summary>An address's flag (stream <see cref="EmailStreams.Address"/>).</summary>
/// <param name="Address">The normalized address.</param>
/// <param name="Flagged">True while sending to it is refused.</param>
/// <param name="Reason">The status that flagged it last, or null.</param>
/// <param name="MessageId">The message that flagged it last, or null.</param>
/// <param name="Detail">The text of the flagging event, or null.</param>
public sealed record EmailAddressState([AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] string Address, bool Flagged, EmailDeliveryStatus? Reason, Guid? MessageId, [UntrustedText("a remote mail server's or e-invoice operator's response")] string? Detail);

/// <summary>
/// A row of the query <see cref="EmailReadNames.MessagesQuery"/>: one message, filtered by document.
/// </summary>
/// <param name="Id">The message id in "D" format.</param>
/// <param name="DocumentType">The document type; a filter.</param>
/// <param name="DocumentNo">The document number; a filter.</param>
/// <param name="To">The recipient.</param>
/// <param name="Subject">The subject.</param>
/// <param name="Status">The status in kebab case (<see cref="EmailStatus"/>).</param>
/// <param name="Detail">The text of the failure or delivery event that set the status, or null.</param>
/// <param name="RequestedBy">The id of the actor who asked for it.</param>
/// <param name="RequestedAt">The commit time of the request.</param>
/// <param name="UpdatedAt">The commit time of the message's latest event.</param>
public sealed record EmailMessageRow(
    [Hidden] string Id,
    [Hidden, Filter] string DocumentType,
    [Hidden, Filter] string DocumentNo,
    [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("an e-mail address typed for one message or flagged by a bounce: it belongs to no identified customer or vendor, so it is not sealed yet; listed, sealed in a later increment (spec slice-4/personal-data, inventory)")] [Label("en", "To"), Label("et", "Saaja")] string To,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Subject"), Label("et", "Teema")] string Subject,
    [Label("en", "Status"), Label("et", "Olek"),
        Option("requested", "en", "Waiting to be sent"), Option("requested", "et", "Ootab saatmist"),
        Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"),
        Option("delivered", "en", "Delivered"), Option("delivered", "et", "Kohale toimetatud"),
        Option("soft-bounce", "en", "Delivery delayed"), Option("soft-bounce", "et", "Edastamine viibib"),
        Option("hard-bounce", "en", "Bounced"), Option("hard-bounce", "et", "Tagasi põrkunud"),
        Option("complaint", "en", "Marked as spam"), Option("complaint", "et", "Märgitud rämpspostiks"),
        Option("suppressed", "en", "Not sent (address blocked)"), Option("suppressed", "et", "Saatmata (aadress blokeeritud)"),
        Option("failed", "en", "Failed"), Option("failed", "et", "Ebaõnnestus")] string Status,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Üksikasjad")] string? Detail,
    [Label("en", "Requested by"), Label("et", "Saatja")] string RequestedBy,
    [Label("en", "Requested at"), Label("et", "Tellitud")] DateTimeOffset RequestedAt,
    [Label("en", "Updated at"), Label("et", "Muudetud")] DateTimeOffset UpdatedAt);

/// <summary>The streams of email. Keys start with the company id in "D" format and a colon.</summary>
public static class EmailStreams
{
    /// <summary>Stream category of messages.</summary>
    public const string MessageCategory = "email.message";

    /// <summary>Stream category of address flags.</summary>
    public const string AddressCategory = "email.address";

    /// <summary><c>email.message/{company}:{message id "D"}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="messageId">The message id.</param>
    public static StreamId Message(CompanyId company, Guid messageId) =>
        StreamId.For(MessageCategory, company.Value.ToString("D") + ":" + messageId.ToString("D"));

    /// <summary>Stream category of the daily send counts.</summary>
    public const string DailyCategory = "email.daily";

    /// <summary><c>email.daily/{company}:{yyyy-MM-dd}</c>: the messages sent for the company on a UTC day.</summary>
    /// <param name="company">The company.</param>
    /// <param name="day">The UTC day.</param>
    public static StreamId Daily(CompanyId company, DateOnly day) =>
        StreamId.For(DailyCategory, company.Value.ToString("D") + ":" + day.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary><c>email.address/{company}:{escaped normalized address}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="address">The address; normalized (trimmed, lowercase) here.</param>
    public static StreamId Address(CompanyId company, string address) =>
        StreamId.For(AddressCategory, company.Value.ToString("D") + ":" + Uri.EscapeDataString(EmailAddresses.Normalize(address)));
}

/// <summary>Names of the email reads.</summary>
public static class EmailReadNames
{
    /// <summary>The query listing messages (filters <c>documentType</c>, <c>documentNo</c>).</summary>
    public const string MessagesQuery = "email.list";

    /// <summary>The read model behind <see cref="MessagesQuery"/>.</summary>
    public const string MessagesModel = "email.messages";

    /// <summary>The read model of open problems (and messages not sent yet) behind the queue's email items (spec E54).</summary>
    public const string OpenModel = "email.open";

    /// <summary>The entity of message rows.</summary>
    public const string MessageEntity = "email";
}

/// <summary>Address rules of email (spec "Addresses").</summary>
public static class EmailAddresses
{
    /// <summary>Trimmed and lowercased (invariant culture); null becomes empty.</summary>
    /// <param name="address">The address as typed.</param>
    public static string Normalize(string? address) => (address ?? "").Trim().ToLowerInvariant();

    /// <summary>True when a normalized address follows the spec's rules.</summary>
    /// <param name="normalized">An address after <see cref="Normalize"/>.</param>
    public static bool IsValid(string normalized)
    {
        if (string.IsNullOrEmpty(normalized) || normalized.Length > 254)
        {
            return false;
        }

        var at = normalized.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0 || at != normalized.LastIndexOf('@'))
        {
            return false;
        }

        var local = normalized.AsSpan(0, at);
        var domain = normalized.AsSpan(at + 1);
        return IsLocalPart(local) && IsDomain(domain);
    }

    /// <summary>1–64 characters of letters, digits and the RFC 5322 atom specials, dot-separated without empty parts.</summary>
    private static bool IsLocalPart(ReadOnlySpan<char> local)
    {
        if (local.Length is < 1 or > 64 || local[0] == '.' || local[^1] == '.' || local.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var c in local)
        {
            if (!(IsAsciiLetterOrDigit(c) || c == '.' || "!#$%&'*+/=?^_`{|}~-".Contains(c, StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>At most 253 characters; at least two labels of 1–63 letters, digits and '-', not starting or ending with '-'.</summary>
    private static bool IsDomain(ReadOnlySpan<char> domain)
    {
        if (domain.Length is < 1 or > 253)
        {
            return false;
        }

        var labels = 0;
        foreach (var range in domain.Split('.'))
        {
            var label = domain[range];
            if (label.Length is < 1 or > 63 || label[0] == '-' || label[^1] == '-')
            {
                return false;
            }

            foreach (var c in label)
            {
                if (!(IsAsciiLetterOrDigit(c) || c == '-'))
                {
                    return false;
                }
            }

            labels++;
        }

        return labels >= 2;
    }

    private static bool IsAsciiLetterOrDigit(char c) => char.IsAsciiLetterOrDigit(c);
}

/// <summary>Stable error codes of email (spec docs/specs/slice-4/email.md).</summary>
public static class EmailErrors
{
    /// <summary>The document has no PDF yet.</summary>
    [Text("en", "The document has no PDF yet, so it cannot be sent.")]
    [Text("et", "Dokumendil pole veel PDF-i, seega ei saa seda saata.")]
    [NextStep("en", "Wait until the PDF is made, or render it again.")]
    [NextStep("et", "Oota, kuni PDF on koostatud, või koosta see uuesti.")]
    public const string DocumentNotRendered = "email.document-not-rendered";

    /// <summary>No recipient was given.</summary>
    [Text("en", "Enter the recipient's email address.")]
    [Text("et", "Sisesta saaja e-posti aadress.")]
    [NextStep("en", "Type the address the customer gave you.")]
    [NextStep("et", "Sisesta aadress, mille klient andis.")]
    public const string RecipientRequired = "email.recipient-required";

    /// <summary>The address does not follow the address rules.</summary>
    [Text("en", "This is not a valid email address.")]
    [Text("et", "See ei ole korrektne e-posti aadress.")]
    [NextStep("en", "Check the address: one address, like name@example.com.")]
    [NextStep("et", "Kontrolli aadressi: üks aadress, näiteks nimi@näide.ee.")]
    public const string AddressInvalid = "email.address-invalid";

    /// <summary>The address bounced hard, complained or was suppressed, and its flag was not cleared.</summary>
    [Text("en", "Email to this address bounced earlier, so it is not sent.")]
    [Text("et", "Sellele aadressile saadetud e-kiri põrkus varem tagasi, seega seda ei saadeta.")]
    [NextStep("en", "Check the address with the customer. If it is right, allow it again.")]
    [NextStep("et", "Kontrolli aadressi kliendiga. Kui see on õige, luba see uuesti.")]
    public const string AddressSuppressed = "email.address-suppressed";

    /// <summary>The message is longer than 2,000 characters.</summary>
    [Text("en", "The message is too long (at most 2,000 characters).")]
    [Text("et", "Sõnum on liiga pikk (kuni 2000 märki).")]
    [NextStep("en", "Shorten the message.")]
    [NextStep("et", "Lühenda sõnumit.")]
    public const string MessageTooLong = "email.message-too-long";

    /// <summary>No such message.</summary>
    [Text("en", "There is no such email.")]
    [Text("et", "Sellist e-kirja pole.")]
    [NextStep("en", "Check the message id.")]
    [NextStep("et", "Kontrolli kirja tunnust.")]
    public const string UnknownMessage = "email.unknown-message";

    /// <summary>The message's outcome is recorded already.</summary>
    [Text("en", "The outcome of this email is already recorded.")]
    [Text("et", "Selle e-kirja tulemus on juba salvestatud.")]
    [NextStep("en", "Nothing to do; send a new email if needed.")]
    [NextStep("et", "Midagi pole vaja teha; vajadusel saada uus e-kiri.")]
    public const string AlreadyRecorded = "email.already-recorded";

    /// <summary>Clearing a flag needs a reason.</summary>
    [Text("en", "Say why the address may be used again.")]
    [Text("et", "Kirjuta, miks aadressi võib uuesti kasutada.")]
    [NextStep("en", "Add a reason, e.g. that the customer confirmed the address.")]
    [NextStep("et", "Lisa põhjus, näiteks et klient kinnitas aadressi.")]
    public const string ReasonRequired = "email.reason-required";

    /// <summary>The address is not flagged.</summary>
    [Text("en", "This address is not blocked.")]
    [Text("et", "See aadress ei ole blokeeritud.")]
    [NextStep("en", "Nothing to do; email can be sent to it.")]
    [NextStep("et", "Midagi pole vaja teha; sellele aadressile saab saata.")]
    public const string AddressNotFlagged = "email.address-not-flagged";

    /// <summary>The worker gave up after the server kept deferring the message (a failure code of <see cref="EmailFailed"/>).</summary>
    [Text("en", "The email could not be sent: the mail server kept refusing it for now.")]
    [Text("et", "E-kirja ei õnnestunud saata: meiliserver lükkas selle korduvalt edasi.")]
    [NextStep("en", "Send it again later.")]
    [NextStep("et", "Saada see hiljem uuesti.")]
    public const string SendFailed = "email.send-failed";

    /// <summary>The server refused the message permanently (a failure code of <see cref="EmailFailed"/>).</summary>
    [Text("en", "The mail server refused the email.")]
    [Text("et", "Meiliserver keeldus e-kirjast.")]
    [NextStep("en", "Read the server's answer; fix the cause and send it again.")]
    [NextStep("et", "Loe serveri vastust; kõrvalda põhjus ja saada uuesti.")]
    public const string RejectedByServer = "email.rejected-by-server";

    /// <summary>The PDF's bytes were not in the content store (a failure code of <see cref="EmailFailed"/>).</summary>
    [Text("en", "The PDF to attach was not found.")]
    [Text("et", "Lisatavat PDF-i ei leitud.")]
    [NextStep("en", "Render the document again, then send it.")]
    [NextStep("et", "Koosta dokument uuesti ja saada see siis.")]
    public const string AttachmentMissing = "email.attachment-missing";

    /// <summary>An agent asked to send: only a person sends email until the autonomy ladder (#32) exists (spec E45).</summary>
    [Text("en", "Only a person can send email.")]
    [Text("et", "E-kirja saab saata ainult inimene.")]
    [NextStep("en", "Ask a person to send it.")]
    [NextStep("et", "Palu inimesel see saata.")]
    public const string PersonOnly = "email.person-only";

    /// <summary>
    /// The reason of a held message's queue item: the company sent <see cref="EmailLimits.SendsPerCompanyPerDay"/>
    /// messages today, so the worker sends it from the next UTC day on (spec E47). Never a refusal of <c>email.send</c>.
    /// </summary>
    [Text("en", "Daily sending limit reached; the email is sent tomorrow.")]
    [Text("et", "Päevane saatmispiir on täis; e-kiri saadetakse homme.")]
    [NextStep("en", "Nothing to do; it is sent automatically.")]
    [NextStep("et", "Midagi pole vaja teha; see saadetakse automaatselt.")]
    public const string DailyLimitReached = "email.daily-limit-reached";

    /// <summary>The email list was filtered by document number without a document type (spec E56).</summary>
    [Text("en", "Give the document type together with the document number.")]
    [Text("et", "Anna dokumendi numbri kõrval ka dokumendi liik.")]
    [NextStep("en", "Add the documentType filter.")]
    [NextStep("et", "Lisa filter documentType.")]
    public const string ListDocumentTypeRequired = "email.list-document-type-required";
}

/// <summary>Limits of email sending (spec E47).</summary>
public static class EmailLimits
{
    /// <summary>The most messages the email worker sends for one company per UTC day of its clock; <c>email.send</c> is never refused for it.</summary>
    public const int SendsPerCompanyPerDay = 200;
}
