# Documents and Inbox (`src/NewDay.Modules.Documents`)

> Turns posted sales documents into PDF/A-3b files, stores files, emails documents and takes in incoming files. The
> project holds two hosted modules. `documents` owns document templates, rendering (Fluid Liquid templates converted
> to PDF by Gotenberg), the issue snapshot that makes a document "as posted", attachments and uploads, the
> content-addressed content store and document email. `inbox` takes in files from mailboxes and uploads, classifies
> them and hands them on to the module that reads them (e-invoices, bank statements). Rendering and sending run in
> workers outside the command path. The commands only record what the workers did. Country-neutral: country templates
> come from localization modules through `ISystemTemplateSource`.

**Specs:** [slice-2/documents.md](../../specs/slice-2/documents.md) (D*),
[documents-as-posted.md](../../specs/documents-as-posted.md), [file-upload.md](../../specs/file-upload.md) (FU*),
[slice-4/email.md](../../specs/slice-4/email.md) (E*),
[slice-4/inbound-channels.md](../../specs/slice-4/inbound-channels.md) (IN*),
[slice-4/inbox-hand-on.md](../../specs/slice-4/inbox-hand-on.md),
[slice-4/seller-master-data.md](../../specs/slice-4/seller-master-data.md) (SM*),
[company-time-zone.md](../../specs/slice-4/company-time-zone.md) (Z42),
[standalone-credit-memos.md](../../specs/standalone-credit-memos.md) (SCM45),
[invoice-logo-and-address.md](../../specs/invoice-logo-and-address.md) (#503),
[provenance-and-activity-log.md](../../specs/provenance-and-activity-log.md),
[generated-module-routes.md](../../specs/generated-module-routes.md).
**Reference:** [documents](../reference/documents.md), [inbox](../reference/inbox.md) (generated).

## Concepts

- **Document type**: `sales-invoice` or `sales-credit-memo`. No other types render today. Languages are `en` and
  `et`. The template contract version is `1.0.0`.
- **Template**: a versioned record with code, name, document type, language, body (max 128 KiB), header and footer
  (max 16 KiB each). Code: 1–64 characters, lowercase letters, digits, `-` and `.`.
- **System template**: a built-in template from an `ISystemTemplateSource`. The module ships
  `system.sales-invoice.en` and `system.sales-credit-memo.en` (`NeutralTemplates`). `Localization.EE` adds country
  templates. All of them are built from `SalesDocumentLayout` and carry its `Version`, see
  [Shipped sales layout](#shipped-sales-layout).
- **Issue snapshot**: `documents.document-issued`, written in the same decision as the posting. It holds the seller
  and customer details as they were when the document was posted. The PDF is rendered from this snapshot, not from
  current master data (spec documents-as-posted).
- **Rendered version**: each render of a document is a numbered version with the SHA-256 of its HTML and the PDF stored
  as an attachment with source `Rendered`.
- **Attachment**: a file linked to a record, stored once per company by content hash. The record is named by its
  stream (`{category}/{key}`), exactly as its record read returns it in `stream`. Since #407 only a record that exists
  and whose record read takes attachments (see [Attachable records](#attachable-records-407)).
- **Inbox item**: one received file with its channel (`Mailbox`, `FileDrop`, `Upload`), kind (`e-invoice`,
  `bank-statement`, `other`, `unreadable`, `too-large`), provenance and status.

## Streams and state

| Stream / record | Kind | State |
|---|---|---|
| `documents.template/{company}:{code}` | versioned record (record version = template version) | `DocumentTemplateState` |
| `documents.template-selection/{company}:{type}:{lang}` | record | the company's template for a type and language |
| `documents.party-template/{company}:{customerId}:{type}` | record | the template pinned for one customer |
| `documents.company-profile/{company}` | record | default language, plus legacy seller fields (read only by the upgrade) |
| `documents.company-logo/{company}` | record | `CompanyLogoState`: the logo's SHA-256, length, media type, width and height, or null after a removal; the bytes are in the content store |
| `documents.document/{company}:{type}:{no}` | event stream | `DocumentRenderState`: versions, last failure, render requests, pending request |
| `documents.issued/{company}:{type}:{no}` | event stream | the `documents.document-issued` snapshot |
| `documents.attachments/{company}:{escaped record}` | event stream | attachments of one record |
| `email.message/{company}:{messageId}` | event stream | one outgoing message and its status |
| `email.daily/{company}:{yyyy-MM-dd}` | event stream | sends counted per UTC day |
| `email.address/{company}:{escaped normalized address}` | event stream | flags on a recipient address |
| `inbox.item/{company}:{itemId}` | event stream | one inbox item |
| `inbox.mailbox/{company}` | event stream | the company's assigned inbound address |

Read models: `documents.attachments` (by id), `documents.attachments-by-record` (key
`{companyN}|{record}|{ticks}|{id}`), `email.messages`, `email.open`, list index `inbox.item-list` (v2).

**Content store** (`ContentStore`): blob container `t-{tenantN}`, blob name `c-{companyN}/sha256/{2 hex}/{64 hex}`.
Write-once, deduplicated per company, the hash is checked again on read. Content source kind `file`, reference
`sha256:{hex}`. Blobs go through the platform `IBlobStore` (local implementation by default).

## Commands

The error codes per command are in the reference pages. The main rules:

| Command | What it does | Notable errors |
|---|---|---|
| `documents.define-template` | Checks the template (syntax, contract fields, limits) and saves the next version. | `template.syntax`, `template.unknown-field`, `template.limit-exceeded`, `template.filter-not-allowed`, `template.timestamp-not-allowed`, `template.too-large`, `template.code-invalid`, `template.name-required`, `template.body-required`, `template.unknown-document-type`, `template.language-unsupported`, `template.contract-version-unsupported` |
| `documents.activate-template-version` | Makes a template version the company's template for its type and language. | `template.not-found`, `template.version-not-found` |
| `documents.set-template-for-party` | Pins a template to one customer for a type. | `document.unknown-customer`, `template.wrong-document-type` |
| `documents.set-company-profile` | Sets the default document language. Needs a reason. | `document-profile.seller-moved` when legacy seller fields are sent (suggests `company.set-details`) |
| `documents.set-company-logo` (internal) | Makes a stored image the company's logo. Only `POST /documents/logo` runs it; its approver needs that route's operation (`ApproverOperation`). The current logo again saves nothing. | `company-logo.needs-person` (agent or plugin), then the bounds of a checked file |
| `documents.clear-company-logo` | Removes the logo; without one it saves nothing. Issued documents keep theirs. The way back is a new upload. | `company-logo.needs-person` |
| `documents.request-render` | Asks for a new rendered version of a posted document. | `document.unknown-document`, `document.credit-memo-not-issued` (standalone credit memo not posted), `document.render-pending`, `document.reason-required` (a version already exists) |
| `documents.record-rendering` (internal) | Records a finished render: `documents.document-rendered` plus `attachment.added` (source `Rendered`). | `document.already-rendered`, `attachment.sha256-invalid`, length over 50 MiB |
| `documents.record-render-failure` (internal) | Records a failed render. | |
| `attachment.add` | Links a stored file to a record that exists and takes attachments. The attachment id is the command id. | `attachment.sha256-invalid`, `.file-name-invalid`, `.media-type-invalid`, `.media-type-not-allowed`, `.length-invalid` (1 to 52,428,800 bytes), `.record-invalid`, `.source-reserved` (`Rendered`), then `.record-not-found` (rules `attachable-record`, `record-exists`, #407), then `.duplicate` |
| `attachment.remove` | Compensating command for `attachment.add`. | `attachment.not-found`, `attachment.rendered-document` |
| `email.send` | Queues a rendered document for email. Persons only. | `email.person-only`, `document.unknown-document`, `email.document-not-rendered`, `email.recipient-required`, `email.address-invalid`, `email.address-suppressed`, `email.message-too-long` (2000 characters) |
| `email.record-sent`, `email.record-failure`, `email.record-delivery-status` (internal) | Record what the email worker or a provider reported. | |
| `email.clear-address-flag` | Clears a flag on a recipient address. Needs a reason. | `email.address-not-flagged` |
| `inbox.receive` | Records a received file. The item id is derived from tenant, company and SHA-256. | `inbox.duplicate`, `inbox.sha256-invalid`, `.length-invalid`, `.file-name-invalid`, `.media-type-not-allowed`, `.received-at-invalid`, `.provenance-invalid`, `.classification-invalid` |
| `inbox.complete` | Marks the item done and links the record made from it. The record must be a stream of the company; it is not checked to exist (#846). | `inbox.record-invalid` (the message names no category, #407) |
| `inbox.dismiss` | Dismisses an item. Needs a reason. | |
| `inbox.reopen` | Compensating command for complete and dismiss. | `inbox.item-already-new` |
| `inbox.assign-address` | Sets the company's inbound address once. | `inbox.address-assigned` |
| `inbox.record-hand-on-refusal` (internal) | Records that the reading module refused the file. | `inbox.hand-on-mismatch`, `.hand-on-invalid`, `.content-missing`, `.content-damaged`, `.hand-on-failed` |

**Validators and contributors on Sales commands:**

- `IssueGuard` (validator on `sales.post-invoice` and `sales.post-credit-memo`) refuses with
  `documents.seller-details-required` while the legacy seller in the company profile has not been copied to the
  company details.
- `DocumentIssues.InvoiceIssue` and `CreditMemoIssue` (contributors) add `documents.document-issued` to the
  posting's own decision. The snapshot commits with the posting or not at all.
  It holds the seller, the tax texts and the logo in use, as a reference (`IssuedLogo`: SHA-256, length, media type),
  null without one; so every such posting reads the logo record.

No ledger postings.

## Events

| Event | Stream |
|---|---|
| `documents.document-issued` | `documents.issued/...` |
| `documents.render-requested`, `documents.document-rendered` (version, HTML SHA-256, time zone, ...), `documents.document-render-failed` | `documents.document/...` |
| `attachment.added`, `attachment.removed` | `documents.attachments/...` |
| `email.requested`, `email.sent`, `email.failed`, `email.delivery-status-recorded` | `email.message/...` |
| `email.send-counted` | `email.daily/...` |
| `email.address-flagged` (hard bounce, complaint or suppressed), `email.address-flag-cleared` | `email.address/...` |
| `inbox.item-received`, `inbox.item-completed`, `inbox.item-dismissed`, `inbox.item-reopened`, `inbox.hand-on-refused` | `inbox.item/...` |
| `inbox.address-assigned` | `inbox.mailbox/...` |

Email statuses: `requested`, `sent`, `delivered`, `soft-bounce`, `hard-bounce`, `complaint`, `suppressed`,
`failed`.

Consumers: the render worker reads `sales.invoice-posted`, `sales.credit-memo-posted` and
`documents.render-requested`. E-invoicing and Banking read inbox items through the hand-on service.

## Read side

`DocumentRoutes` declares the status, preview and content routes once (`EndpointContract`); `DocumentsServer` maps them
with `MapContract`, which checks the route operation first, and each is an MCP read tool that runs the route's own
handler (spec [mcp-parity](../../specs/mcp-parity.md) decision 6): `get_document_status`, `preview_document` and
`get_attachment_content` (the two file routes answer an embedded resource).

| Route | Operation / scope | What it does |
|---|---|---|
| `GET /documents/{type}/{no}` | member operation `documents.read` | render status and versions as a `DocumentStatusResponse` (pending: `status` and `versions` only; failed: also `error`; rendered: the latest version's fields, `reason` written even when null, times UTC in the round-trip format) |
| `POST /documents/{type}/{no}/preview` | `documents.preview` (scope `documents.write`, and a role whose patterns cover it: the seeded Bookkeeping set holds it); with `templateCode`, also `documents.admin` | body `DocumentPreviewRequest` (`format` pdf (default) or html, `templateCode`, `language`, `renderTime`); renders HTML or PDF without saving. An agent's HTML has no logo; its PDF has. 404 unknown document, 503 renderer unavailable, 422 otherwise |
| `POST /documents/logo` | `documents.upload-logo` (scope `documents.admin`); a person | see [Company logo](#company-logo) |
| `GET /documents/logo` | member operation `documents.read`; a person | the logo's bytes as the download `logo.png` or `logo.jpg`; 404 `company-logo.not-set`, 500 `company-logo.content-damaged` when they are missing or damaged |
| `GET /documents/logo/approvals/{approvalId}` | `documents.upload-logo` (scope `documents.admin`); a person | the picture of a logo change that waits for approval; see [The approver sees the picture](#the-approver-sees-the-picture) |
| `POST /attachments/content` | `attachment.upload`, `documents.write` | multipart upload, max 50 MiB. Media type is detected from the bytes (PDF, PNG, JPEG, TIFF, XML, CSV; never HTML or SVG). The file name is cleaned. 201 new, 200 duplicate |
| `GET /attachments/{id}/content` | member operation `documents.read` | file bytes; content not from the render worker is refused to agents (403 `read.untrusted-content`) |
| `POST /files` | `files.upload`, `inbox.write` | upload into the inbox (channel `Upload`) |
| `GET /inbox/{itemId}/content` | | the item's file |

A preview, an attachment's content, the logo and a waiting logo are written with `DocumentsServer.SafeDownload`:
`Content-Security-Policy: sandbox; default-src 'none'`, `X-Content-Type-Options: nosniff` and `Cache-Control: private,
no-store` (spec [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) CL47, #1011). So no cache, shared or the
browser's own, keeps a file that was read with the caller's rights of that moment.

`MultipartUpload` allows 4 concurrent uploads and waits up to 30 s for a slot, then answers 503 `upload.busy` with
`Retry-After: 10`. Banking's statement upload uses it too (`InternalsVisibleTo NewDay.Modules.Banking`).

`POST /files` (`InboxRoutes.UploadFile`, MCP tool `upload_inbox_file`, renamed from `upload_file`) and
`POST /attachments/content` (`DocumentRoutes.AttachmentContentUpload`, tool `upload_attachment_content`, no reason) are
declared `EndpointContract`s with an `Upload` and mapped with `MapContract` (#578): the endpoint filter checks the
operation before the body is read, which replaced the routes' own `MultipartUpload.Denied` check. So a caller who is
not a member of the company now gets the operation's refusal (403 from the access policy) before the read access
check that answered it before. An MCP tool call sends
them the same multipart body as REST (Contracts.md).

Queries and views: `attachment.list` (filter by record), `email.list`, query and view `inbox.items`, record view
`inbox-item`. `EmailQueueSource` (an `IQueueSource`) puts messages "not sent yet" after 30 minutes into the work
queue.

**Record existence probe (#745).** `inbox-item` says `GuidIds`: its read parses the id as a GUID and keys it in "D"
format, so the kernel's key-form probe (provenance sources, the activity log's record filter) finds the record by any
spelling of the GUID, from one state row, never running the full read.

## Extension points

| Slot / hook | Role |
|---|---|
| `ISystemTemplateSource` | Filled by `DocumentsModule` (neutral templates) and by localizations (`Localization.EE`). |
| `IInboundClassifierSource` | Filled by `BankModule` and `EInvoicingModule`. Decides an inbox item's kind. `InboundXml` reads the first 64 KiB with DTDs off. |
| `InboxHandOnService.Add` | E-invoicing registers subscriber `e-invoicing.inbox` → `e-invoice.receive`. Banking registers `bank.inbox` → `bank-import.propose`. The module's factory gets the question about the lease and hands it to its worker as `BeforeStep`. |
| `IPdfRenderer` | `GotenbergPdfRenderer`. |
| `IInboundMailProvider` | `LocalInboundMailProvider` (in memory). No real mailbox provider yet. |
| `IEmailTransport` | `SmtpEmailTransport` (MailKit, MIT): StartTls, Tls or None. |

**Template selection** (`TemplateSelector`, spec D9). L = the customer's language, else the profile default, else
`en`. D = the profile default, else `en`. First match wins:

1. The template pinned for the customer.
2. The company's template for (type, L), then (type, D).
3. System template (type, L, country), then (type, L, neutral).
4. System template (type, D, country), then (type, D, neutral).
5. System template (type, `en`, neutral).

**Template engine** (`TemplateEngine`, Fluid). Output is HTML-encoded. Filters: `money`, `price`, `number`,
`quantity`, `percent`, `date`. `raw` and filters that grow output are refused. `TemplateContractCheck` allows nesting
up to 100 and ranges up to 10,000. A render has 5 s and a 256 MiB allocation cap. The page's Content-Security-Policy
blocks scripts and network. Font: Roboto (Apache-2.0), which the PDF/A files do not use yet (Known limits, #805).

**The buyer's address (#503).** `document.customer.address` is the one text a document prints: the line composed at posting
(`PartySnapshot.PrintedAddress`, see [Modules.Finance](Modules.Finance.md)), else the address as entered. It is never
composed when rendering, so a document rendered again prints the same line. Beside it `document.customer.address_parts`
has `street`, `street2`, `postal_code`, `city`, `region` and `country_code`, for company templates and the e-invoice. It is
empty when the snapshot has no address value besides the street, and when any of the texts reads `[erased]`: after an
erasure the address prints as one `[erased]`. The contract version stays `1.0.0` (members were only added), and the
shipped templates did not change.

## Company logo

Spec [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) increment B (#503). The page is the view
`documents.company-logo` (Setup, scope `documents.admin`; Web.md).

**Upload** (`CompanyLogoServer`, `POST /documents/logo`, multipart field `file` and an optional `reason`, `?simulate=true`).
In this order: an agent or plugin is refused before the file is read (403 `company-logo.needs-person`); at most 256 KB (413);
the bytes are checked (415 or 422); they are stored in the company's content store and read back by hash, so a copy
damaged there earlier is found (500 `company-logo.content-damaged`, no command); `documents.set-company-logo` runs as
the caller with a new command id, the file as its provenance source. The answer says whether the logo `changed`. When
the policy makes the change wait: 202 (simulated: 200) with `changed: false` and the `approvalId`. A simulation stores nothing. The file name is only
a cleaned label in the provenance. The three logo routes are on `McpParity.AllowList`, so there is no tool. A person who
approves the change, or lacks the right to it, reads *Set company logo* and *Upload company logo* (`OperationLabels` of the
route, #116).

### The approver sees the picture

Spec CL39–CL47 (#920). `GET /documents/logo/approvals/{approvalId}` (`DocumentRoutes.WaitingLogo`) gives the picture that
approving would make the logo, so the person who approves it sees it first. `MapContract` checks the route operation
`documents.upload-logo` with the caller's rights of that moment, the same check an approver of the logo passes (erratum E2);
the person who uploaded it passes it too. In this order:

- An agent is refused (403 `read.untrusted-content`), whatever its rights.
- The approval is read from its stream `approval/{company}:{id}` in the caller's company. The answer is 404
  `approval.not-found` (field `approvalId`), the same body each time, when:
  - there is none, or none of its steps is `documents.set-company-logo`;
  - its id does not derive from the caller's tenant (`Approvals.Id` of tenant, company and plan), so it is another
    tenant's. Every tenant shares one kernel database in development and tests, and its reads do not filter by tenant
    (#266); CL41a;
  - the caller may not read it with the check the other reads of an approval use (`IReadAccessPolicy.CheckContents`); CL41b.

  So it does not say what else waits, or where. A plan that sets the logo twice shows the last picture.
- When it was approved or rejected: 404 `approval.not-pending`, with the argument `status`, as the kernel words it.
- The bytes are read by the hash of the stored command, never the logo in use, and the content store checks them against
  that hash. When they are missing or changed, or the stored command no longer reads as one (CL43a): 500
  `company-logo.content-damaged`.
- The answer has the same headers as `GET /documents/logo` (one helper writes both): the download `logo.png` or
  `logo.jpg` under the stored media type, sandboxed, not sniffed and kept in no cache.

The web app shows it in the queue and on the approval card (Web.md).

**The check** (`CompanyLogoImages.Check`) is pure and uses no image library. At most 2,000 pixels a side, read from the
header before any picture data is unpacked.

- **PNG:** every chunk is whole and has the right CRC; no unknown critical chunk; the header, palette and picture data are
  valid and in order; the data unpacks to exactly the size the header implies (interlaced or not) with its Adler-32
  checksum last; nothing follows `IEND`. Unpacking holds one row and stops one byte past that size. An animated PNG
  (chunk `acTL`) is refused as a type.
- **JPEG:** the segments are walked by their lengths up to the picture data: one frame header, baseline or progressive,
  8 bits, grey or three components; the file ends in `FF D9`. The picture data is not decoded: the upload page does that in
  the browser, a direct call of the route has no such check.

**On a document.** The render worker loads the bytes named by the issue snapshot and puts them into the model as a `data:`
URI, `document.company.logo` (null without one). When they are missing or damaged it renders nothing and records the
failure `document.logo-unavailable` (a preview answers it with 422); *Render again* retries. A document posted
before snapshots existed has no logo, and a later change of the logo changes no issued document. The e-invoice does not
carry it.

## Shipped sales layout

`SalesDocumentLayout` (style sheet and body) with the words of one language (`SalesDocumentLabels`) makes every shipped
sales invoice and credit memo template.

**Line table** (#503). Six columns: number, description, quantity, unit price, tax rate, amount. The browser sizes them.
Numbers and headings never wrap, the description takes what is left and wraps, and a word too long for it is broken.
Between the text of neighbouring numeric columns there are at least 12 pt, for quantities up to 9999.999, prices up to
999 999.999999 and amounts up to 9 999 999.99; the description never runs into its neighbours, but a line that fills it
can end closer than 12 pt to the quantity column. `SalesDocumentLineColumnTests` measures both on the PDF of the six
templates. The style sheet asks for more (20 pt, 30 pt after the description), because Gotenberg's PDF/A pass replaces
Roboto with a wider font (see Known limits, #805).

**Logo** (#503). An `<img>` above the seller's name, at most 48 pt high and 180 pt wide in its own proportions, never
enlarged. Its style is inline, and it stands inside `{% if document.company.logo %}` on the line of the seller's name, so a
page without a logo is the same, byte for byte, as before.

**Version.** `SalesDocumentLayout.Version` is the version of all these templates. It is raised with every change to the
layout or to a label of any of them, a country module's included, and recorded on each rendered version (`TemplateRef.Version`). 3 since the logo (#503). Only the current layout ships; the
code of an earlier version is not kept:

- A stored PDF never changes: it is the document as issued, and it still says which template version made it.
- `documents.request-render` makes a new version with the template that is current then (spec D24a, documents-as-posted
  decision 6), so with the newest layout. The facts it prints still come from the issue snapshot (current
  data for a document posted before snapshots existed, decision 7).
- A preview, and the first render of a document that was not rendered before an upgrade, use the current layout too.

## Workers and integrations

The waits of these workers, `Documents:PollInterval`, `Email:PollInterval`, `Inbox:PollInterval`, `Inbox:HandOnInterval` and
`Inbox:HandOnRetryDelay`, are at most a day; with a longer one the server does not start (#951, [Host](Host.md), *How long
the background services wait*).

**`DocumentsWorker`** (hosted service). Subscriber `documents.render` under a `SubscriberLease`, so one instance runs.
Polls every `Documents:PollInterval` (default 2 s). Does not start without `Gotenberg:Url` or without a
`PostgresKernel`. At start it runs `SellerDetailsUpgrade` (actor `seller-details-upgrade`), which copies a legacy
profile seller into `company.set-details`. Every server does that, without a lease: the command's id comes from the tenant
and the company, and it is refused once the company has details, so servers that start together save one version (SM73).

**The workers below ask for their lease** (#906, [Host](Host.md), *Subscriber leases*): rendering before the PDF is made, email
before a message goes out, the inbox hand-on before its command or its refusal. Each asks through `BeforeStep`, once
everything it needs was read, and never between a call and the record of its answer. When the lease is gone nothing is made,
sent or recorded and no attempt is counted; the work comes again, to whoever has the lease then.

**They follow the events of every tenant**, and find whose one is with `PostgresKernel.FindTenantAsync`; so do the search for
requested e-mails and `SellerDetailsUpgrade`. It does not restore the stored command, so one that this version cannot read holds
up no document, message or item (#998, WL28). When the command is not in the database, the event is left out with a warning
(4804, 4813, 4955), and so is a company by `SellerDetailsUpgrade` (4822).

**`DocumentRenderWorker`** (actor `documents.render`, system). For each trigger it builds the model from the issue
snapshot (or the current seller when no snapshot exists), selects the template, renders HTML at the commit time in the
company time zone, converts it to PDF and stores it in the content store, then sends `documents.record-rendering`.
Command ids are version-8 GUIDs derived from the trigger's stream and version, so redelivery cannot render twice.

**`RenderRetries`**: transient failures retry until they pass: the renderer cannot be reached, the database is away or too
busy, or a time limit ran out, but not that of a text pattern (`SubscriberFailures.Passes`, [Host](Host.md)). What the renderer itself
answered counts before its cause. A renderer rejection gets 2 attempts, other failures 5
(`Documents:MaxAttempts`), also an error that the database would give each time (#964). Then
`documents.record-render-failure` with `renderer.rejected` or `document.render-error`, without the character U+0000, which
the database cannot store. If that cannot be recorded either, the event comes again, with one attempt each time: a request that
is left out would stay pending and refuse every later one. Attempts are counted in memory.

**`GotenbergPdfRenderer`**: `POST /forms/chromium/convert/html` with `pdfa=PDF/A-3b`, A4. `GET /version` is the
health check.

**`DocumentEmailWorker`** (actor `documents.email`, subscriber `documents.email`). Sends `email.requested`
messages with the PDF attached. Limit 200 messages per company per UTC day; over the limit a message is held. The
Message-ID is `{id}@{sender domain}`.

**`EmailWorkerService`**: under the lease `documents.email` it follows the event log, and every minute it sweeps
`email.open`, also at once when it gets the lease. Deferred (4xx) and held messages retry with backoff, and so does a message
that fails for a reason of its own, also one whose record the database refuses (#964): it waits, at most 15 minutes between
two tries, and the others go on. After 5 attempts it fails (error 4817). A message that the mail server took never fails; its
record is tried until it is stored. The first attempt and the fifth are errors in the log (4815), the others warnings (4816).

The worker has an answer of the mail server that is not recorded in its memory alone: after a restart the message goes out
again, and the daily limit does not count it. So **while two answers wait for their record, nothing new is sent, for any tenant**
(error 4818), until one of them is recorded (4819). Two messages whose records are refused therefore stop the new e-mails of
everybody. That is on purpose: rather late than twice. A message that is held back has no attempt counted. When the worker gets
its lease again, every message that waits is due at once, and those with an answer come before the log. So an answer that another
server has recorded since stops nothing.

A requested message that the sweep cannot read stays requested (error 4820, once) and holds up no other. A sweep that cannot
search at all (error 4821) still tries the messages that wait, and searches again after a minute. The loop itself stops, and
tries again after a pause, only while the mail server cannot be used or the database is away or too busy. The mail server's
answers are stored without the character U+0000. Needs `Email:Smtp:Host` and `Email:From`. Without a host nothing is sent.

**`InboxMailboxService`** (every `Inbox:PollInterval`, default 1 min), for every tenant the host's `TenancyGuard`
returns (none while the one-tenant-per-database check fails, #449). Assigns addresses
`{prefix}.{slug}-{suffix}@{domain}` (defaults `invoices`, `in.localhost`). `InboundMailWorker` (actor
`inbox.mailbox`) turns each message attachment into `inbox.receive`. After 5 failed attempts it records the message
as an `unreadable` item. The mail subject and body are never read (design rule 7).

**`InboxHandOnService`**: per registered subscriber, under the lease of that name, hands new items of its kind to the reading
module's command. At most 10 attempts, backoff doubling up to 5 minutes, at most 50 recorded errors. A failure of the moment, such
as a database that is away, is no attempt (#1061); a content store that cannot be read is one, unless a time limit ran out. After the last attempt
it records `inbox.hand-on-failed` on the item and goes on. If the database cannot record that at the moment, or the server
stops or loses its lease just then, it does not go on: the event comes again (#906). The attempts are counted in memory, so
they still count while the server runs. An error that the database would give each time, such as a value it refuses, is
logged (event 4954) and the worker goes on, so that one item never holds those of all tenants behind it
(`SubscriberFailures.Passes` tells the two apart). The sender counts as authenticated when DMARC passed or a person uploaded
the file.

**Inbox limits**: file 25 MiB; classification reads up to 10 MiB; statement parsing up to 5 MiB; raw mail message up
to 30 MiB; message id up to 255 characters. `InboundMediaTypes` detects the type from the bytes; `message/rfc822` is
allowed for the mailbox channel only. `FileDrop` exists as a channel but has no worker.

## Invariants

| Invariant | Proved by |
|---|---|
| The document model equals the posting | `DocumentPropertyTests.Property_the_model_equals_the_posting` |
| Rendering is deterministic and encodes descriptions; the same content renders to the same hash | `DocumentPropertyTests`, `GoldenTests`, `TemplateEngineTests`, `InjectionTests` |
| The content hash is the SHA-256 of page, header and footer | `DocumentPropertyTests` |
| Each document renders exactly once however often events are redelivered | `DocumentPropertyTests`, `RenderWorkerTests` |
| Replay rebuilds documents and attachments | `DocumentPropertyTests` |
| A render depends only on the log up to the document's posting | `AsPostedPropertyTests.Property_a_render_depends_only_on_the_log_up_to_the_documents_posting`, `AsPostedGoldenTests` |
| Template selection follows the fallback order | `TemplateSelectionTests` |
| Content is write-once and verified on read | `ContentStoreTests` |
| Inbox duplicates are found by hash, exactly when the content already has an item; provenance is recorded | `InboxPropertyTests`, `InboxPostgresTests` |
| Hand-on happens at most once, in any order, simulate equals commit, never after a person completed the item | `HandOnPropertyTests`, `HandOnPostgresTests` |
| Email commands simulate as they commit; the worker sends each message once | `EmailPropertyTests`, the `Email/*` tests |
| A bad mail message ends as an unreadable item, never a stuck worker | `PoisonMailTests`, `MailboxTests` |

Other tests: `GotenbergRendererTests`, `AttachmentTests`, `AttachmentUpload*Tests`, `SellerDetailsUpgradeTests`,
`DatabaseFailureTests` (what rendering and e-mail do when the database fails, #964).

## Person texts in documents (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md).

- `DocumentLine.Description` is the display text of the posted line (`SalesLineText.Display`). A line with a person
  text also carries `ItemName` (the posted plaintext description) and `PersonText`, which the e-invoice builder uses;
  both are null otherwise, so models without person texts are unchanged.
- `ContentStore.PinAsync` / `PinnedAsync`: a write-once name to content pointer (`c-{company}/pins/{name}`), used by
  the e-invoice worker to resend an attempt's bytes.

## Untrusted file names and content (#576)

Spec [agent-redaction](../../specs/agent-redaction.md). Inbox file names, senders, recipients and message ids, the `ReceiveInboundFile` command, attachment file
names (`AttachmentInfo`, `AttachmentRow`, `AttachmentAdded`, `AddAttachment`) and delivery details are
`[UntrustedText]` (the row types' `FileName` became nullable). `GET` of an inbox item's content and of an attachment that
was not rendered by the system are refused for a redacted reader with 403 `read.untrusted-content` (`source` is the
channel: mailbox, file-drop or upload). Inbound mail and the hand-on store the e-mail source id via
`SourceIds.OfEmail`. `UploadedContent` is a public top-level record whose `FileName` is `[AgentVisible]`.

## Archived companies (#699)

[company-archive](../../specs/company-archive.md) CA42: `InboxMailboxService.PollAllAsync` does not read an archived company's mailbox, and
`InboxMailboxes.AssignMissingAsync` assigns no address to an archived company. Workers that follow events (rendering,
email, inbox hand-on) and the seller details upgrade run as the system and are not gated.

## Attachable records (#407)

Scenarios: issue [#407](https://github.com/integrated-ee/newday-erp/issues/407) (`AttachmentRecordExistsTests`,
`AttachmentRecordTests`, `AttachmentRecordPostgresTests`, `AttachmentRecordContractTests`). Before #407 `attachment.add`
linked a file to any stream of the company, so a guessed category (`purchase.invoice/...` for the stream
`purchasing.invoice/...`) committed a file nobody could see. After the field checks above, the handler checks the record
in this order and refuses with `attachment.record-not-found` on field `record`:

1. **`attachable-record`**: the record's category is one that a record read of an installed module marks
   `Attachments` (`IReadContext.TakesAttachments`, answered by `ModuleCatalog.TakesAttachments`). Each module sets it on
   its own record reads; Documents and the core hold no list. Today: customer, sales invoice and credit memo (Sales);
   vendor, purchase invoice and credit memo (Purchasing); general journal (Ledger); project entry (Projects); inbound
   e-invoice (E-invoicing). It is decided from the catalog before anything is read, so a stream of another category (a
   number index row, an open item, an attachment list) is never read and is refused the same whether it exists or not.
2. **`record-exists`**: the stream has state as the plan sees it (`IReadContext.Exists`). A record that an earlier step
   of the same plan creates or posts counts; a record whose state says archived counts. The read is a predicate (a
   `ValueRead` of "exists"), not the record's version, so a concurrent change to the record (a new event or version)
   does not conflict with the attach (`AttachmentRecordBetweenPhasesTests`: a credit memo of the invoice between the
   attach's phases, no rerun). A stream an earlier step of the plan wrote is recorded at its committed version, as
   `Use` does.

**Create and attach in one plan: only with a key the caller chooses.** The existence check says that the stream has
state, not which plan created it. Creating a record and attaching to it in one plan is safe when the caller chooses the
record's key: the id of a customer, vendor, project entry or inbound e-invoice. A document whose number its posting
draws (an invoice, a credit memo, a journal) is attached after the posting has committed, by the committed number or
the `stream` of its record read, as the web forms do (file-upload decision 4). In one plan the attach can only name the
number the caller expects. If another posting takes that number between the plan's phases, the plan is decided again,
its posting draws the next number, and the file lands on the other posting's document, which exists. The check cannot
tell, and this was possible before #407 too. The tests that post and attach in one plan
(`AttachmentRecordExistsTests.An_invoice_posted_by_an_earlier_step_of_the_same_plan_takes_the_attachment`,
`AttachmentRecordTests.Posting_the_invoice_and_attaching_its_file_in_one_plan_commits_both`,
`AttachmentRecordPostgresTests.Posting_and_attaching_in_one_plan_and_creating_a_vendor_and_attaching_in_one_plan_commit`)
hold for a single writer only. Plan-step references would close the gap (#856).

Both refusals tell where the name comes from (the `stream` of `GET /records/{entity}/{id}` or `get_record`) and carry
no suggestion (no command resolves them, explain-palette E28) and no record content. The `record` field's hint (en and
et) says the same and points at `attachments: true` in the record type's entry of `describe_read` (kind `record`) or
`GET /contracts`. `inbox.complete`'s `inbox.record-invalid` message no longer gives `purchase.invoice/...` as its
example (`ItemLifecycleTests` still uses it, #845); `inbox.complete` still does not check that the record exists
(#846). The design doc's Attachments row names the same record types and puts lines, partner records and quotes later
(#857).

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") is not a refusal of the command, so these workers
record nothing for it and throw `TransientResultException` (`ThrowIfTransient`):
- **Inbox hand-on** (`InboxHandOnRunner`, both the e-invoice and the bank worker): the hand-on command's answer and the
  `inbox.record-hand-on-refusal` that would record a refusal. No `InboxHandOnRefused`, the item stays new, and the
  hand-on service delivers the event again (no attempt of IN95, as a kernel conflict is none, #1061). The same answer to
  the `inbox.hand-on-failed` after the last attempt brings the event once more (#906).
- **Inbound mail** (`InboundMailWorker`): the receive of a part is a Retry, not Skipped; the message stays listed.
- **Rendering and email** (`DocumentRenderWorker`, `DocumentEmailWorker`): recording the PDF, the render failure or the
  email outcome throws it instead of an `InvalidOperationException`; `RenderRetries` and `EmailRetries` count it as transient
  (retried without an attempt limit, like `KernelConflictException`).

## Known limits and follow-ups

- Only sales invoices and credit memos render. Quotes, orders and purchase documents have no printable document.
- No provider delivery-report adapter or webhook exists. `email.record-delivery-status` is only callable directly.
- The PDFs do not use the embedded Roboto (seen with Gotenberg 8.40.0). Gotenberg makes PDF/A by opening Chromium's PDF
  in LibreOffice, which draws the text in Noto Sans because Roboto is not installed in the image. The text is a few
  percent wider than it was laid out, so right-aligned text ends a little to the right of its place.
- `FileDrop` has no worker; the only mailbox provider is the in-memory local one.
- Render attempts are counted in memory and restart from zero when the worker restarts.
- `documents.company-profile` still carries the legacy seller fields; they are read only by `SellerDetailsUpgrade`.

## Language-aware inbox file names (#327)

`inbox.item-list` (v3) keys its `fileName` sort in the company's collation ([list-usability-2 section 7](../../specs/list-usability-2.md)); a module that refines the slot
`company.collation` decides the order.
