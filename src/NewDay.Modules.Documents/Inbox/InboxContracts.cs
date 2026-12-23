using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>How an inbound file reached the company (spec docs/specs/slice-4/inbound-channels.md).</summary>
public enum InboundChannel
{
    /// <summary>By e-mail to the company's inbox address.</summary>
    Mailbox,

    /// <summary>Dropped by a service into the company's file drop (no worker yet).</summary>
    FileDrop,

    /// <summary>Uploaded by a person or a service through <c>files.upload</c> (<c>POST /files</c>).</summary>
    Upload,
}

/// <summary>An SPF, DKIM or DMARC result as the mail provider reported it (RFC 8601 result names).</summary>
public enum MailAuthResult
{
    /// <summary>No check was possible (no record, no signature).</summary>
    None,

    /// <summary>The check passed.</summary>
    Pass,

    /// <summary>The check failed.</summary>
    Fail,

    /// <summary>SPF soft fail.</summary>
    SoftFail,

    /// <summary>Neither pass nor fail.</summary>
    Neutral,

    /// <summary>A temporary error during the check.</summary>
    TempError,

    /// <summary>A permanent error during the check (a broken record).</summary>
    PermError,
}

/// <summary>The mail provider's authentication results of a message: provenance, never a decision.</summary>
/// <param name="Spf">The SPF result.</param>
/// <param name="Dkim">The DKIM result.</param>
/// <param name="Dmarc">The DMARC result.</param>
public sealed record MailAuthentication(
    [Label("en", "SPF"), Label("et", "SPF")] MailAuthResult Spf,
    [Label("en", "DKIM"), Label("et", "DKIM")] MailAuthResult Dkim,
    [Label("en", "DMARC"), Label("et", "DMARC")] MailAuthResult Dmarc);

/// <summary>The structural kinds of inbound files.</summary>
public static class InboundKinds
{
    /// <summary>A structured e-invoice an installed e-invoice format recognizes.</summary>
    public const string EInvoice = "e-invoice";

    /// <summary>A bank statement an installed statement format reads.</summary>
    public const string BankStatement = "bank-statement";

    /// <summary>Anything else: it waits for a person or an agent.</summary>
    public const string Other = "other";

    /// <summary>A raw message the mailbox could not record after <see cref="InboundMailWorker.MaxAttempts"/> attempts (spec IN49).</summary>
    public const string Unreadable = "unreadable";

    /// <summary>A raw message larger than <see cref="InboxLimits.MaxMessageBytes"/>: recorded, never stored (spec IN50).</summary>
    public const string TooLarge = "too-large";
}

/// <summary>Where an inbox item stands.</summary>
public enum InboxItemStatus
{
    /// <summary>Waiting for a person or an agent.</summary>
    New,

    /// <summary>Handled (it may name the record it became).</summary>
    Done,

    /// <summary>Set aside with a reason.</summary>
    Dismissed,
}

/// <summary>Limits of inbound files.</summary>
public static class InboxLimits
{
    /// <summary>The largest inbound file: 26,214,400 bytes (25 MiB).</summary>
    public const long MaxBytes = 26_214_400;

    /// <summary>Classifiers are not asked about content larger than this: 10,485,760 bytes (10 MiB, spec IN45).</summary>
    public const int MaxClassifyBytes = 10 * 1024 * 1024;

    /// <summary>
    /// Bank statement classifiers parse at most this much: 5,242,880 bytes (5 MiB). A larger file whose root is a
    /// statement format's is classified by its root alone, never parsed (spec IN56).
    /// </summary>
    public const int MaxStatementParseBytes = 5 * 1024 * 1024;

    /// <summary>The largest raw message stored: 31,457,280 bytes (30 MiB); a larger one is a <see cref="InboundKinds.TooLarge"/> item (spec IN50).</summary>
    public const long MaxMessageBytes = 30L * 1024 * 1024;

    /// <summary>The longest message id kept (spec IN47).</summary>
    public const int MaxMessageIdLength = 255;
}

/// <summary>Names of provenance fields the mail provider gave but the inbox could not parse (spec IN48).</summary>
public static class InboxProvenanceFields
{
    /// <summary>The sender address.</summary>
    public const string Sender = "sender";

    /// <summary>The message id.</summary>
    public const string MessageId = "messageId";
}

/// <summary>
/// Records one inbound file as an inbox item (spec IN1-IN9). Internal: run by the channel workers and by the upload
/// route, never over REST or MCP. The bytes are in the content store already; the command carries their hash, the
/// detected media type, a cleaned file name, the structural classification and the provenance, never any text of the
/// document. The item id is derived from the tenant, company and hash (<see cref="InboxIds.Item"/>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Channel">How it arrived.</param>
/// <param name="ContentSha256">Lowercase hex SHA-256 of the file.</param>
/// <param name="Length">The file's length in bytes, 1 to <see cref="InboxLimits.MaxBytes"/>.</param>
/// <param name="FileName">The cleaned file name (a label from outside).</param>
/// <param name="MediaType">The media type detected from the bytes (<see cref="InboundMediaTypes"/>).</param>
/// <param name="ReceivedAt">When it arrived (UTC), from the provider or the route, never the handler's clock.</param>
/// <param name="Kind">The structural kind (<see cref="InboundKinds"/>).</param>
/// <param name="Format">The format code of the classifier that recognized it; null for <see cref="InboundKinds.Other"/>.</param>
/// <param name="Sender">The mail's sender address (mailbox only).</param>
/// <param name="Recipient">The address it was sent to (mailbox only).</param>
/// <param name="MessageId">The mail's message id (mailbox; optional for a file drop).</param>
/// <param name="MessageSha256">The SHA-256 of the raw message (mailbox only).</param>
/// <param name="Authentication">The provider's SPF, DKIM and DMARC results (mailbox only).</param>
/// <param name="Unparseable">Mailbox only: the provenance fields the provider gave that could not be parsed (<see cref="InboxProvenanceFields"/>); each is null on the command. Null or empty when none.</param>
[ContractName("inbox.receive")]
[InternalCommand]
[Label("en", "Receive inbound file")]
[Label("et", "Võta sissetulev fail vastu")]
public sealed record ReceiveInboundFile(
    Guid CommandId,
    [Label("en", "Channel"), Label("et", "Kanal")] InboundChannel Channel,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Size (bytes)"), Label("et", "Suurus (baiti)")] long Length,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Received at"), Label("et", "Saabunud")] DateTimeOffset ReceivedAt,
    [Label("en", "Kind"), Label("et", "Liik")] string Kind = InboundKinds.Other,
    [Label("en", "Format"), Label("et", "Vorming")] string? Format = null,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [UnattributedPersonalData("the sender of an inbound message as the mail server reports it: not identified as a customer or vendor; provenance only, sealed in a later increment")] [Label("en", "Sender"), Label("et", "Saatja")] string? Sender = null,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [UnattributedPersonalData("the address an inbound message was sent to as the mail server reports it (usually the company inbox, but a forwarding person's address too): not identified as a customer or vendor; provenance only, sealed in a later increment (#349)")] [Label("en", "Recipient"), Label("et", "Saaja")] string? Recipient = null,
    [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string? MessageId = null,
    [Label("en", "Message SHA-256"), Label("et", "Sõnumi SHA-256")] string? MessageSha256 = null,
    [Label("en", "Authentication"), Label("et", "Autentimine")] MailAuthentication? Authentication = null,
    [Label("en", "Unparseable"), Label("et", "Loetamatud")] IReadOnlyList<string>? Unparseable = null) : Command(CommandId);

/// <summary>Marks an inbox item handled (spec IN10).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemId">The item.</param>
/// <param name="Record">The record it became, <c>category/{company}:…</c>; optional.</param>
[ContractName("inbox.complete")]
[Label("en", "Mark inbox item done")]
[Label("et", "Märgi sisendkausta kirje tehtuks")]
public sealed record CompleteInboxItem(
    Guid CommandId,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje")] Guid ItemId,
    [Label("en", "Record"), Label("et", "Kirje")] string? Record = null) : Command(CommandId);

/// <summary>Sets an inbox item aside (spec IN11).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemId">The item.</param>
/// <param name="Reason">Why, in plain text.</param>
[ContractName("inbox.dismiss")]
[Label("en", "Dismiss inbox item")]
[Label("et", "Jäta sisendkausta kirje kõrvale")]
public sealed record DismissInboxItem(
    Guid CommandId,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje")] Guid ItemId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>Takes a done or dismissed item back to new (spec IN12): the compensating command of complete and dismiss.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="ItemId">The item.</param>
/// <param name="Reason">Why, in plain text.</param>
[ContractName("inbox.reopen")]
[Label("en", "Reopen inbox item")]
[Label("et", "Ava sisendkausta kirje uuesti")]
public sealed record ReopenInboxItem(
    Guid CommandId,
    [Label("en", "Inbox item"), Label("et", "Sisendkausta kirje")] Guid ItemId,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string Reason) : Command(CommandId);

/// <summary>Where and how an inbound file arrived: recorded on every item, matched by policies, never decided on.</summary>
/// <param name="Channel">The channel.</param>
/// <param name="ReceivedAt">When it arrived (UTC).</param>
/// <param name="ReceivedBy">The id of the actor that recorded it (the uploader, or the mailbox worker).</param>
/// <param name="Sender">The mail's sender address, or null.</param>
/// <param name="Recipient">The address it was sent to, or null.</param>
/// <param name="MessageId">The message id, or null.</param>
/// <param name="MessageSha256">The raw message's SHA-256, or null.</param>
/// <param name="Authentication">The provider's SPF, DKIM and DMARC results, or null.</param>
/// <param name="Unparseable">The provenance fields the provider gave that could not be parsed, or null (spec IN48).</param>
/// <param name="ReceivedByKind">
/// The kind of the actor that recorded an uploaded or dropped file (<see cref="InboundChannel.Upload"/>,
/// <see cref="InboundChannel.FileDrop"/>), from the command's context; null for a mailbox item, whose sender is
/// authenticated by the mail's DMARC result instead. Only an upload by a <see cref="ActorKind.Person"/> counts as an
/// authenticated sender for the hand-on (spec inbox-hand-on IN107).
/// </param>
public sealed record InboundProvenance(
    [Label("en", "Channel"), Label("et", "Kanal")] InboundChannel Channel,
    DateTimeOffset ReceivedAt,
    string ReceivedBy,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [UnattributedPersonalData("the sender of an inbound message as the mail server reports it: not identified as a customer or vendor; provenance only, sealed in a later increment")] string? Sender,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [UnattributedPersonalData("the address an inbound message was sent to as the mail server reports it (usually the company inbox, but a forwarding person's address too): not identified as a customer or vendor; provenance only, sealed in a later increment (#349)")] string? Recipient,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] string? MessageId,
    string? MessageSha256,
    MailAuthentication? Authentication,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] IReadOnlyList<string>? Unparseable = null,
    ActorKind? ReceivedByKind = null);

/// <summary>An inbound file became an inbox item (stream <see cref="InboxStreams.Item"/>).</summary>
/// <param name="ItemId">The item id (<see cref="InboxIds.Item"/>).</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Length">Its length.</param>
/// <param name="FileName">Its cleaned file name.</param>
/// <param name="MediaType">Its detected media type.</param>
/// <param name="Kind">Its structural kind.</param>
/// <param name="Format">Its format code, or null.</param>
/// <param name="Provenance">Where and how it arrived.</param>
[ContractName("inbox.item-received")]
[Label("et", "Sisendkausta kirje saabunud")]
public sealed record InboxItemReceived(
    Guid ItemId,
    string ContentSha256,
    long Length,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] string FileName,
    string MediaType,
    string Kind,
    string? Format,
    InboundProvenance Provenance) : Event;

/// <summary>An inbox item was handled.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Record">The record it became, or null.</param>
[ContractName("inbox.item-completed")]
[Label("et", "Sisendkausta kirje tehtud")]
public sealed record InboxItemCompleted(Guid ItemId, string? Record) : Event;

/// <summary>An inbox item was set aside.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Reason">The reason.</param>
[ContractName("inbox.item-dismissed")]
[Label("et", "Sisendkausta kirje kõrvale jäetud")]
public sealed record InboxItemDismissed(Guid ItemId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>An inbox item was taken back to new.</summary>
/// <param name="ItemId">The item.</param>
/// <param name="Reason">The reason.</param>
[ContractName("inbox.item-reopened")]
[Label("et", "Sisendkausta kirje uuesti avatud")]
public sealed record InboxItemReopened(Guid ItemId, [AgentVisible(TrustReasons.CompanyText)] string Reason) : Event;

/// <summary>The state of one inbox item (stream <see cref="InboxStreams.Item"/>).</summary>
/// <param name="ItemId">The id.</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Length">Its length.</param>
/// <param name="FileName">Its file name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Format">Its format, or null.</param>
/// <param name="Provenance">Where and how it arrived.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Record">The record it became when done, or null.</param>
/// <param name="Reason">The dismissal reason when dismissed, or null.</param>
/// <param name="HandOnRefusal">Why handing the item on was refused, or null (spec inbox-hand-on IN89); kept once recorded.</param>
/// <param name="CompletedBefore">
/// True once an item of a kind that is handed on (<see cref="InboxHandOn.HandedOnKinds"/>) has been completed, by a
/// hand-on or by a person; kept when it is reopened, so the hand-on workers can tell an item completed and reopened (not
/// handed on again, spec inbox-hand-on IN97) from one dismissed before any hand-on and reopened (handed on, IN96).
/// Always false for other kinds, which are never handed on.
/// </param>
public sealed record InboxItemState(
    Guid ItemId,
    string ContentSha256,
    long Length,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] string FileName,
    string MediaType,
    string Kind,
    string? Format,
    InboundProvenance Provenance,
    InboxItemStatus Status,
    string? Record,
    [AgentVisible(TrustReasons.CompanyText)] string? Reason,
    InboxHandOnRefusal? HandOnRefusal = null,
    bool CompletedBefore = false);

/// <summary>The streams of the inbox module.</summary>
public static class InboxStreams
{
    /// <summary>Stream category of inbox items.</summary>
    public const string ItemCategory = "inbox.item";

    /// <summary><c>inbox.item/{company "D"}:{item id "D"}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The item.</param>
    public static StreamId Item(CompanyId company, Guid itemId) => StreamId.For(ItemCategory, $"{company.Value:D}:{itemId:D}");

    /// <summary>Stream category of company inbox addresses (spec IN52).</summary>
    public const string MailboxCategory = "inbox.mailbox";

    /// <summary><c>inbox.mailbox/{company "D"}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Mailbox(CompanyId company) => StreamId.For(MailboxCategory, company.Value);
}

/// <summary>The derived ids of the inbox (<see cref="DerivedIds"/>).</summary>
public static class InboxIds
{
    /// <summary>The id of the item a company's content becomes: one per tenant, company and SHA-256.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The content's SHA-256, lowercase hex.</param>
    public static Guid Item(TenantId tenant, CompanyId company, string sha256) =>
        DerivedIds.For(tenant, "inbox.item", company.ToString(), sha256 ?? throw new ArgumentNullException(nameof(sha256)));

    /// <summary>The id of the mailbox worker's <c>inbox.receive</c> of one part of one message.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="messageId">The message id.</param>
    /// <param name="sha256">The part's SHA-256.</param>
    public static Guid ReceiveCommandId(TenantId tenant, CompanyId company, string messageId, string sha256)
    {
        ArgumentNullException.ThrowIfNull(messageId);
        ArgumentNullException.ThrowIfNull(sha256);

        // A message id is text from outside (it may hold a line feed or any character): it enters the id as its hash.
        var message = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(messageId)));
        return DerivedIds.For(tenant, "inbox.receive", company.ToString(), message, sha256);
    }

    /// <summary>The id of the <c>inbox.record-hand-on-refusal</c> of one item (spec inbox-hand-on IN63).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="itemId">The item.</param>
    public static Guid HandOnRefusalCommandId(TenantId tenant, CompanyId company, Guid itemId) =>
        DerivedIds.For(tenant, "inbox.hand-on-refusal", company.ToString(), itemId.ToString("D"));
}

/// <summary>Names of the inbox's reads and views.</summary>
public static class InboxReadNames
{
    /// <summary>The list query of a company's inbox items, newest first (filters <c>status</c>, <c>kind</c>).</summary>
    public const string ItemsQuery = "inbox.items";

    /// <summary>The entity of inbox items (list rows and the record read).</summary>
    public const string ItemEntity = "inbox-item";

    /// <summary>The grid view of the inbox.</summary>
    public const string ItemsView = "inbox.items";
}

/// <summary>A row of <see cref="InboxReadNames.ItemsQuery"/>.</summary>
/// <param name="Id">The item id in "D" format.</param>
/// <param name="FileName">The file name.</param>
/// <param name="Status"><c>new</c>, <c>done</c> or <c>dismissed</c>.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Format">The format, or null.</param>
/// <param name="Channel"><c>mailbox</c>, <c>file-drop</c> or <c>upload</c>.</param>
/// <param name="Sender">The sender address, or null.</param>
/// <param name="ReceivedBy">Who recorded it.</param>
/// <param name="ReceivedAt">When it arrived.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Length">The length.</param>
/// <param name="ContentSha256">The SHA-256.</param>
/// <param name="Dmarc">The DMARC result in lowercase (<c>pass</c>, <c>fail</c>, …), or null.</param>
public sealed record InboxItemRow(
    [Hidden] string Id,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "File name"), Label("et", "Faili nimi"), Searchable, Sortable] string? FileName,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("new", "en", "New"), Option("new", "et", "Uus"),
     Option("done", "en", "Done"), Option("done", "et", "Valmis"),
     Option("dismissed", "en", "Dismissed"), Option("dismissed", "et", "Kõrvale jäetud")] string Status,
    [Label("en", "Kind"), Label("et", "Liik"), Filter,
     FixedCodes(InboundKinds.EInvoice, InboundKinds.BankStatement, InboundKinds.Other, InboundKinds.Unreadable, InboundKinds.TooLarge)] string Kind,
    [Label("en", "Format"), Label("et", "Vorming")] string? Format,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "Sender"), Label("et", "Saatja"), Searchable] string? Sender,
    [Label("en", "Received by"), Label("et", "Vastu võtnud")] string ReceivedBy,
    [Label("en", "Received at"), Label("et", "Saabunud"), Sortable(SortOrder.Descending)] DateTimeOffset ReceivedAt,
    [Label("en", "Type"), Label("et", "Tüüp")] string MediaType,
    [Label("en", "Size"), Label("et", "Suurus")] long Length,
    [Hidden] string ContentSha256,
    [Label("en", "DMARC"), Label("et", "DMARC")] string? Dmarc);

/// <summary>The record view of an inbox item (entity <see cref="InboxReadNames.ItemEntity"/>).</summary>
/// <param name="FileName">The file name (title).</param>
/// <param name="Status"><c>new</c>, <c>done</c> or <c>dismissed</c>.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Format">The format, or null.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Length">The length.</param>
/// <param name="ContentSha256">The SHA-256.</param>
/// <param name="Channel"><c>mailbox</c>, <c>file-drop</c> or <c>upload</c>.</param>
/// <param name="ReceivedAt">When it arrived.</param>
/// <param name="ReceivedBy">Who recorded it.</param>
/// <param name="Sender">The sender, or null.</param>
/// <param name="Recipient">The recipient address, or null.</param>
/// <param name="MessageId">The message id, or null.</param>
/// <param name="Spf">The SPF result in lowercase, or null.</param>
/// <param name="Dkim">The DKIM result in lowercase, or null.</param>
/// <param name="Dmarc">The DMARC result in lowercase, or null.</param>
/// <param name="Record">The record it became, or null.</param>
/// <param name="Reason">The dismissal reason, or null.</param>
/// <param name="HandOnRefusal">The codes of a recorded hand-on refusal joined by ", ", or null (spec inbox-hand-on IN89).</param>
[Label("en", "Inbox item"), Label("et", "Sisendkausta kirje")]
public sealed record InboxItemView(
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "File name"), Label("et", "Faili nimi")] string? FileName,
    [Label("en", "Status"), Label("et", "Olek")] string Status,
    [Label("en", "Kind"), Label("et", "Liik")] string Kind,
    [Label("en", "Format"), Label("et", "Vorming")] string? Format,
    [Label("en", "Type"), Label("et", "Tüüp")] string MediaType,
    [Label("en", "Size"), Label("et", "Suurus")] long Length,
    [Label("en", "SHA-256"), Label("et", "SHA-256")] string ContentSha256,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Received at"), Label("et", "Saabunud")] DateTimeOffset ReceivedAt,
    [Label("en", "Received by"), Label("et", "Vastu võtnud")] string ReceivedBy,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "Sender"), Label("et", "Saatja")] string? Sender,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "Recipient"), Label("et", "Saaja")] string? Recipient,
    [UntrustedText("an e-mail or upload: as the sender or uploader names it")] [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string? MessageId,
    [Label("en", "SPF"), Label("et", "SPF")] string? Spf,
    [Label("en", "DKIM"), Label("et", "DKIM")] string? Dkim,
    [Label("en", "DMARC"), Label("et", "DMARC")] string? Dmarc,
    [Label("en", "Record"), Label("et", "Kirje")] string? Record,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason,
    [Label("en", "Hand-on refused"), Label("et", "Edasisaatmisest keelduti")] string? HandOnRefusal = null);

/// <summary>Stable error codes of the upload route <c>POST /files</c> (<c>files.upload</c>, spec IN32, IN33); field <c>file</c>.</summary>
public static class FileUploadErrors
{
    /// <summary>The request has no file in the multipart field <c>file</c>. HTTP 400.</summary>
    [Text("en", "Choose a file to upload.")]
    [Text("et", "Vali üleslaaditav fail.")]
    public const string NoFile = "files.no-file";

    /// <summary>The file is empty. HTTP 400.</summary>
    [Text("en", "The file is empty.")]
    [Text("et", "Fail on tühi.")]
    public const string Empty = "files.empty";

    /// <summary>The file is larger than <see cref="InboxLimits.MaxBytes"/>. HTTP 413.</summary>
    [Text("en", "The file is larger than 25 MB.")]
    [Text("et", "Fail on suurem kui 25 MB.")]
    public const string TooLarge = "files.too-large";

    /// <summary>The bytes are none of the allowed types (<see cref="InboundMediaTypes.Allowed"/>). HTTP 415.</summary>
    [Text("en", "Upload a PDF, XML, CSV or image file.")]
    [Text("et", "Laadi üles PDF-, XML-, CSV- või pildifail.")]
    public const string TypeNotAllowed = "files.type-not-allowed";
}

/// <summary>Stable error codes of the inbox.</summary>
public static class InboxErrors
{
    /// <summary>The company already has an item with this content; nothing was written.</summary>
    [Text("en", "This file is already in the inbox.")]
    [Text("et", "See fail on juba sisendkaustas.")]
    public const string Duplicate = "inbox.duplicate";

    /// <summary>The hash is not 64 lowercase hex characters.</summary>
    [Text("en", "The SHA-256 must be 64 lowercase hexadecimal characters.")]
    [Text("et", "SHA-256 peab olema 64 väiketähelist kuueteistkümnendsümbolit.")]
    public const string Sha256Invalid = "inbox.sha256-invalid";

    /// <summary>The length is not 1 to <see cref="InboxLimits.MaxBytes"/>.</summary>
    [Text("en", "The file is empty or larger than 25 MB.")]
    [Text("et", "Fail on tühi või suurem kui 25 MB.")]
    public const string LengthInvalid = "inbox.length-invalid";

    /// <summary>The file name is empty, too long, a path or holds a control character.</summary>
    [Text("en", "The file name is not valid.")]
    [Text("et", "Faili nimi ei sobi.")]
    public const string FileNameInvalid = "inbox.file-name-invalid";

    /// <summary>The media type is not allowed (for this channel).</summary>
    [Text("en", "This type of file is not accepted.")]
    [Text("et", "Seda tüüpi faile vastu ei võeta.")]
    public const string MediaTypeNotAllowed = "inbox.media-type-not-allowed";

    /// <summary>The received time is not UTC.</summary>
    [Text("en", "The received time must be in UTC.")]
    [Text("et", "Saabumise aeg peab olema UTC-s.")]
    public const string ReceivedAtInvalid = "inbox.received-at-invalid";

    /// <summary>A provenance field is missing, malformed or not allowed for the channel; the field names it.</summary>
    [Text("en", "The file's origin is incomplete or does not fit its channel.")]
    [Text("et", "Faili päritolu andmed on puudulikud või ei sobi kanaliga.")]
    public const string ProvenanceInvalid = "inbox.provenance-invalid";

    /// <summary>The kind is malformed, or the format does not fit the kind.</summary>
    [Text("en", "The file's kind and format do not fit together.")]
    [Text("et", "Faili liik ja vorming ei sobi kokku.")]
    public const string ClassificationInvalid = "inbox.classification-invalid";

    /// <summary>No item of the company has this id.</summary>
    [Text("en", "The inbox item does not exist.")]
    [Text("et", "Sellist sisendkausta kirjet pole.")]
    public const string ItemNotFound = "inbox.item-not-found";

    /// <summary>The item is done or dismissed already.</summary>
    [Text("en", "The inbox item has been handled already.")]
    [Text("et", "See sisendkausta kirje on juba käsitletud.")]
    [NextStep("en", "Reopen the item first.")]
    [NextStep("et", "Ava kirje kõigepealt uuesti.")]
    public const string ItemNotNew = "inbox.item-not-new";

    /// <summary>The item is new already.</summary>
    [Text("en", "The inbox item is open already.")]
    [Text("et", "See sisendkausta kirje on juba avatud.")]
    public const string ItemAlreadyNew = "inbox.item-already-new";

    /// <summary>A reason is required.</summary>
    [Text("en", "Give a reason.")]
    [Text("et", "Lisa põhjus.")]
    public const string ReasonRequired = "inbox.reason-required";

    /// <summary>The record is not <c>category/key</c> of the company.</summary>
    [Text("en", "The record is not one of this company.")]
    [Text("et", "See kirje ei kuulu sellele ettevõttele.")]
    public const string RecordInvalid = "inbox.record-invalid";

    /// <summary>The address is not one address whose local part ends with the company's suffix (<see cref="InboxAddresses.Suffix"/>).</summary>
    [Text("en", "The inbox address is not valid for this company.")]
    [Text("et", "See sisendkausta aadress ei sobi sellele ettevõttele.")]
    public const string AddressInvalid = "inbox.address-invalid";

    /// <summary>The company has its inbox address already; it never changes.</summary>
    [Text("en", "The company already has its inbox address.")]
    [Text("et", "Ettevõttel on sisendkausta aadress juba olemas.")]
    public const string AddressAssigned = "inbox.address-assigned";

    /// <summary>A hand-on names an item of another file or kind, or a channel or message id that is not the item's (spec inbox-hand-on IN67, IN79).</summary>
    [Text("en", "The inbox item is not the file this command carries.")]
    [Text("et", "Sisendkausta kirje ei ole see fail, mida käsk kannab.")]
    public const string HandOnMismatch = "inbox.hand-on-mismatch";

    /// <summary>A hand-on refusal names no command or no error, more than 50 errors, or fewer errors in its count than it lists (spec inbox-hand-on IN90, IN99).</summary>
    [Text("en", "Name the refused command and at least one error.")]
    [Text("et", "Nimeta tagasi lükatud käsk ja vähemalt üks viga.")]
    public const string HandOnInvalid = "inbox.hand-on-invalid";

    /// <summary>The item's bytes are not in the content store (spec inbox-hand-on IN88).</summary>
    [Text("en", "The inbox item's file is missing from storage.")]
    [Text("et", "Sisendkausta kirje fail on hoidlast puudu.")]
    public const string ContentMissing = "inbox.content-missing";

    /// <summary>The item's stored bytes no longer hash to the item's SHA-256: changed or damaged outside the store (spec inbox-hand-on IN93).</summary>
    [Text("en", "The inbox item's stored file is damaged.")]
    [Text("et", "Sisendkausta kirje salvestatud fail on rikutud.")]
    [NextStep("en", "Get the file again from its sender and handle the item by hand, or dismiss it.")]
    [NextStep("et", "Küsi fail saatjalt uuesti ja käsitle kirjet käsitsi või jäta see kõrvale.")]
    public const string ContentDamaged = "inbox.content-damaged";

    /// <summary>Handing the item on kept failing (not a refusal: storage or database errors) and was given up (spec inbox-hand-on IN95).</summary>
    [Text("en", "Handing the inbox item on kept failing and was given up.")]
    [Text("et", "Sisendkausta kirje edasisaatmine ebaõnnestus korduvalt ja sellest loobuti.")]
    [NextStep("en", "Handle the item by hand: open its file, then complete or dismiss the item.")]
    [NextStep("et", "Käsitle kirjet käsitsi: ava selle fail ja märgi kirje tehtuks või jäta see kõrvale.")]
    public const string HandOnFailed = "inbox.hand-on-failed";
}

/// <summary>
/// Stores a company's inbox address at its first assignment (spec IN52): it never changes afterwards, so renaming the
/// company keeps it. Internal: run by the hosted mailbox poll (<see cref="InboxMailboxes.AssignMissingAsync"/>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Address">The address (<see cref="InboxAddresses.For(TenantId, CompanyId, string, InboxAddressOptions)"/>).</param>
[ContractName("inbox.assign-address")]
[InternalCommand]
[Label("en", "Assign inbox address")]
[Label("et", "Määra sisendkausta aadress")]
public sealed record AssignInboxAddress(
    Guid CommandId,
    [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company inbox's own address, derived from the tenant and company")] [Label("en", "Address"), Label("et", "Aadress")] string Address) : Command(CommandId);

/// <summary>A company's inbox address was assigned (stream <see cref="InboxStreams.Mailbox"/>).</summary>
/// <param name="Company">The company id.</param>
/// <param name="Address">The address.</param>
[ContractName("inbox.address-assigned")]
[Label("et", "Sisendkausta aadress määratud")]
public sealed record InboxAddressAssigned(Guid Company, [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company inbox's own address, derived from the tenant and company")] string Address) : Event;

/// <summary>A company's inbox address (stream <see cref="InboxStreams.Mailbox"/>).</summary>
/// <param name="Company">The company id.</param>
/// <param name="Address">The address.</param>
public sealed record InboxMailboxState(Guid Company, [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company inbox's own address, derived from the tenant and company")] string Address);
