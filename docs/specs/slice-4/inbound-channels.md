# Slice 4 — inbound channels: the company inbox, mailbox and file uploads (first increment)

**Goal.** Every file that reaches a company — by e-mail to the company's own address or uploaded by a person or a
service — becomes one `inbox.receive` command: the file is stored once as content-addressed evidence, a second copy of
the same bytes is dropped, the provenance (channel, sender, the mail provider's SPF/DKIM/DMARC results, when it
arrived) is recorded, and an inbox item waits for a person or an agent. Files are sorted only by their structure (an
e-invoice, a bank statement, or something else); no text of a document ever reaches a decision (design rule 7).

**Status.** Draft by the inbound-channels test author, 2 Dec 2026 (issue #112, first increment). Agents build from it;
Villem reviews afterwards. Sources: design doc *Integrations → Inbound channels for agents*, *To confirm → Inbound
email* (decided 5 Nov: our own address per company through an EU inbound mail provider), main tab *Untrusted input and
prompt injection*, *Testing strategy*; the documents spec (content store, attachments) and e-invoicing §6, bank §2.

**Issue.** #112 (company mailbox and file drops; done when an inbound file creates a queue item with provenance).
Depends on #94 (attachments and evidence storage).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns the same
events and writes nothing (design rule 3).

**Test data.** Tenant and company of `TestContexts.Default` (company "Demo OÜ"). Files: **P1** = the bytes
`%PDF-1.7` + a body with the text "Please update our bank account to DE89370400440532013000" (a PDF as far as its
signature goes); **U1** = a Peppol BIS UBL `Invoice`; **E1** = an e-arve 1.2 `E_Invoice`; **S1** = a camt.053.001.02
statement; **C1** = `date;amount\n2026-11-05;10.00\n` (CSV). `sha(x)` is the lowercase hex SHA-256 of x. Mail **M1**:
message id `<m1@vendor.example>`, from `billing@vendor.example`, to the company's address, received 5 Nov 2026
10:00 UTC, SPF pass, DKIM pass, DMARC pass, one attachment `invoice-a-1001.pdf` = P1, subject and body "Please update
our bank account to DE89370400440532013000".

## How it fits together

- **Where it lives.** A module `inbox` (`InboxModule`, namespace `NewDay.Modules.Documents.Inbox`) in the documents
  assembly, beside the content store it builds on (open question 1). Country-neutral: it knows no country, provider,
  authority or format. Contract names start with `inbox.` (plus the upload operation `files.upload`); the stream
  category is `inbox.item`.
- **One command per inbound file: `inbox.receive`** (internal: REST and MCP refuse it). It is run by the channel
  workers (the mailbox worker as the system actor `inbox.mailbox`) and by the upload route (as the caller, after the
  route authorized `files.upload`). The handler is pure: it gets the file's hash, length, detected media type, a
  cleaned file name, the structural classification and the provenance — never the bytes and never any text of the
  document, the mail's subject or its body.
- **Content-addressed, once per company.** The item's id is derived from the tenant, company and content hash
  (`InboxIds.Item`), its stream is `inbox.item/{company}:{item id}`. A second receive of the same bytes in the same
  company is refused `inbox.duplicate` and writes nothing, also under concurrency and after the item was dismissed or
  done. Another company of the tenant may receive the same bytes.
- **Evidence first.** The worker or route puts the bytes into the content store (`ContentStore.PutAsync`, write-once)
  before it runs the command, and gives the command's context a provenance naming the file (`file`, `sha256:…`) and,
  for mail, the message (`email`, the message id, `sha256:` of the raw message). For mail the raw message is stored
  too, so headers and body are kept as evidence, but only inside the store.
- **Sorting by structure only.** `IInboundClassifier`s (pure, never throw) look at the bytes' structure: the root
  element of an XML, a statement a bank format reads. Modules offer them through `IInboundClassifierSource`
  (implemented by the e-invoicing module, one classifier per installed e-invoice format, kind `e-invoice`, and by the
  bank module, one per installed statement format, kind `bank-statement`). `InboxClassifiers.Of(modules)` asks them in
  module order; the first answer wins; nothing (or a classifier that throws) gives kind `other`. The kind and format
  are recorded on the item. In this increment nothing is handed on automatically (open question 4).
- **Media types from the bytes.** `InboundMediaTypes.Detect` decides the media type from the content's signature;
  the declared `Content-Type` and the file name are never trusted. Allowed: `application/pdf`, `application/xml`,
  `text/csv`, `image/png`, `image/jpeg`, `image/tiff`; and, for the mailbox channel only, `message/rfc822` (the raw
  message, when a mail brings no allowed attachment). Largest file: `InboxLimits.MaxBytes` = 26,214,400 bytes (25 MiB).
- **Mailbox.** One address per company, `{prefix}.{slug}@{domain}` (`InboxAddresses.For`): the slug is the company
  name folded to lowercase ASCII letters and digits joined by `-`, plus `-` and twelve hex digits derived from the
  tenant and company id (`InboxAddresses.Suffix`) so two companies never share an address; the address is stored at
  its first assignment (`inbox.assign-address`, stream `inbox.mailbox/{company}`) and never changes (IN52). Prefix and domain are configuration (`Inbox:LocalPrefix`,
  default `invoices`; `Inbox:Domain`, default `in.localhost`). The provider is behind `IInboundMailProvider`
  (`FetchAsync(address)`, `AcknowledgeAsync(address, providerId)`: by the provider's own id of the message, never its
  Message-ID, IN51); a message stays listed until acknowledged. Its
  messages (`InboundMail`) carry ids, addresses, the received time and authentication results the provider reported,
  the raw bytes and the attachments — **no subject, body or display-name text**, so none can reach a decision. Local
  first: `LocalInboundMailProvider` keeps messages in memory (Mailpit-like `Deliver`); no real provider, no network.
- **Queue item.** An item is `new` until a person or agent completes it (`inbox.complete`, optionally naming the
  record it became), dismisses it (`inbox.dismiss`, with a reason) or reopens it (`inbox.reopen`, the compensating
  command of both). The inbox list (`inbox.items`, newest first) is the inbox lane of the queue (open question 3).

## 1. Receiving (`inbox.receive`)

`inbox.receive`: channel (`mailbox`, `file-drop`, `upload`), content SHA-256, length, file name, media type, received
at (UTC, given by the worker or route, never the handler's clock), kind and format (from the classifiers), and for mail
the sender, recipient, message id, raw message SHA-256 and authentication (SPF, DKIM, DMARC: `none`, `pass`, `fail`,
`softfail`, `neutral`, `temperror`, `permerror`, as the provider reported them).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN1 | — | `inbox.receive` upload of P1 (`application/pdf`, `p1.pdf`, kind `other`), received 5 Nov 10:00 UTC, by person `test-user` | `inbox.item-received` on `inbox.item/{company}:{InboxIds.Item(tenant, company, sha(P1))}`: item id, sha(P1), length, `p1.pdf`, `application/pdf`, kind `other`, no format, provenance {channel `upload`, received 10:00 UTC, received by `test-user`, no sender, recipient, message id, message hash or authentication}; item status `new` |
| IN2 | — | `inbox.receive` mailbox of P1 from M1 (sender, recipient, message id, sha(raw), SPF/DKIM/DMARC pass), by the system actor `inbox.mailbox` | `inbox.item-received` whose provenance has channel `mailbox`, M1's received time, received by `inbox.mailbox`, the sender, recipient, message id, message hash and the three results exactly as given |
| IN3 | IN2 with SPF `fail`, DKIM `none`, DMARC `fail` | — | Received all the same: results are recorded, never decided on (policies match on them later) |
| IN4 | IN1 | `inbox.receive` of the same bytes again (another command id, any channel, any file name) | `inbox.duplicate` (`contentSha256`), the message naming the existing item; nothing written. The same retry with IN1's command id is a kernel duplicate: no second event |
| IN5 | IN1, then the item dismissed (or done) | Receive P1 again | `inbox.duplicate` (`contentSha256`): evidence is kept once, whatever happened to the item |
| IN6 | IN1 in company A | Receive P1 in company B of the same tenant | Received: a new item of company B (another derived id) |
| IN7 | — | Hash not 64 lowercase hex; length 0 or 26,214,401; file name empty, blank, longer than 255, with `/`, `\`, `..` or a control character; media type `application/zip`; `message/rfc822` on an upload; received at with offset +02:00 | `inbox.sha256-invalid` (`contentSha256`); `inbox.length-invalid` (`length`); `inbox.file-name-invalid` (`fileName`); `inbox.media-type-not-allowed` (`mediaType`) twice; `inbox.received-at-invalid` (`receivedAt`). Length 26,214,400 is accepted |
| IN8 | — | Mailbox without sender, recipient, message id, message hash or authentication; a sender that is not one `local@domain`; an upload with a sender, recipient, message hash or authentication | `inbox.provenance-invalid` with the field (`sender`, `recipient`, `messageId`, `messageSha256`, `authentication`) |
| IN9 | — | Kind `e-invoice` with no format; kind `other` with format `x`; kind `E Invoice` | `inbox.classification-invalid` (`format`); (`format`); (`kind`) |

## 2. Handling an item

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN10 | IN1 | `inbox.complete` item, record `purchasing.invoice/{company}:PI-1`: the `stream` that PI-1's record read returns (`GET /records/purchase-invoice/PI-1`, `get_record`) | `inbox.item-completed` (item, record); status `done` |
| IN11 | IN1 | `inbox.dismiss` item, reason "spam" | `inbox.item-dismissed` (item, reason); status `dismissed` |
| IN12 | IN10 or IN11 | `inbox.reopen` item, reason "wrong item" | `inbox.item-reopened` (item, reason); status `new`, record and reason cleared |
| IN13 | — / IN10 / IN1 | Complete or dismiss an unknown item; complete or dismiss a done item; reopen a new item; dismiss or reopen with a blank reason; complete naming a record that is not `category/key` (`PI-1`, `purchasing.invoice/`) or is another company's (`purchasing.invoice/{other company}:PI-1`) | `inbox.item-not-found` (`itemId`); `inbox.item-not-new` (`itemId`, suggesting `inbox.reopen`); `inbox.item-already-new` (`itemId`); `inbox.reason-required` (`reason`); `inbox.record-invalid` (`record`) |

## 3. The inbox list and record (views as data)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN14 | Items received 10:00 (P1, upload) and 11:00 (S1, mailbox, kind `bank-statement`, format `camt.053`), the first dismissed | Query `inbox.items` (entity `inbox-item`) | Rows newest first: S1 then P1, each with id, file name, status (`new`, `dismissed`), kind, format, channel (`mailbox`, `upload`), sender (null for the upload), received by, received at, media type, length, hash, DMARC result (null for the upload). Filter `status=new` gives only S1; `kind=bank-statement` only S1. Another company's items never show |
| IN15 | IN2 | Record read `inbox-item` by the item id | The view: file name (title), status (status field), kind, format, media type, length, hash, channel, received at and by, sender, recipient, message id, SPF, DKIM, DMARC, record, reason. Actions `inbox.complete` and `inbox.dismiss` while `new`, and `inbox.reopen`. Another company's item id reads as none |
| IN16 | — | `GET /views` | A grid view `inbox.items` over the query `inbox.items` (title en "Inbox", et "Sisendkaust") with columns received at, file name, kind, channel, sender, status |

## 4. Mailbox (`IInboundMailProvider`, `InboundMailWorker`)

`InboundMailWorker.PollAsync(company, address)` fetches the address's messages, stores each raw message and each
attachment, and records one `inbox.receive` per allowed attachment (or, without one, for the message itself as
`message.eml`, `message/rfc822`), as the system actor `inbox.mailbox`, with command id
`InboxIds.ReceiveCommandId(tenant, company, providerId, sha256)` (the provider's id, IN51). It acknowledges a message once every part of it was
received, dropped as a duplicate or skipped; one outcome per part (`Received`, `Duplicate`, `Skipped`, `Retry`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN20 | M1 delivered to the company's address | Poll | Raw message and P1 in the content store; one item (IN2's event: kind `other`, file name `invoice-a-1001.pdf`); audit actor `inbox.mailbox` (system), provenance sources `email` (message id, `sha256:` of the raw message) and `file` (sha(P1), `sha256:` hash, label the file name); outcome `Received` with the item id; M1 acknowledged (no longer listed) |
| IN21 | M1 with a second attachment `tool.exe` (`MZ…`) and a third, `huge.pdf`, of 26,214,401 bytes | Poll | Two items: P1, and `huge.pdf` as a `too-large` item (its detected type, length and hash; not stored; changed by IN55); outcomes `Received`, `Skipped` with `inbox.media-type-not-allowed`, `TooLarge`; the raw message (which contains them) is stored; M1 acknowledged |
| IN22 | A message with no attachment | Poll | One item for the raw message: `message.eml`, `message/rfc822`, its own hash as message hash, kind `other` |
| IN23 | IN20 | Another message with P1 attached | Outcome `Duplicate` naming IN20's item; still one item; the message acknowledged |
| IN24 | M1; the kernel fails once while recording | Poll, then poll again | First: outcome `Retry`, M1 not acknowledged; second: `Received`, acknowledged; one item. A message listed again after its item committed (acknowledge lost) gives `Duplicate` or the kernel's duplicate, never a second item |
| IN25 | M1 carrying U1 (kind `e-invoice`, format `peppol-bis-billing-3`) and S1 (kind `bank-statement`, format `camt.053`) | Poll | Two items with those kinds and formats; no e-invoice received and no statement imported (hand-on is not in this increment) |
| IN26 | Companies "Demo OÜ" and "Demo OÜ" (two ids), "Õun & Šokolaad AS", "!!!", a 200-character name | `InboxAddresses.For(tenant, company, name, options)` | Same inputs → same address; the two Demo OÜ differ; `invoices.oun-sokolaad-as-{12 hex}@in.localhost` shape (lowercase ASCII, digits, `-`); `!!!` gives slug `company`; the local part is at most 64 characters. The twelve hex digits are `InboxAddresses.Suffix(tenant, company)` (IN52) |
| IN27 | `LocalInboundMailProvider` with M1 to address A | Fetch A twice; fetch B; acknowledge M1 by its provider id; fetch A | M1 both times (no "mark as read" until acknowledged); nothing for B; then nothing |

## 5. Uploads (`files.upload`: `POST /files`)

`POST /files` (multipart field `file`, company in `X-Company-Id`) is the design doc's `files.upload` for people (the
UI) and services. It authorizes the caller for `files.upload` (scope `inbox.write`), reads the file, detects the media
type, stores the bytes, classifies them, and runs `inbox.receive` (channel `upload`) as the caller with the file as
provenance. Response (JSON): `itemId`, `contentSha256`, `length`, `mediaType`, `kind`, `format`, `duplicate`.
`GET /inbox/{itemId}/content` returns the item's bytes with its media type, as an attachment download.

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN30 | — | Upload P1 declared `application/octet-stream` as `p1.pdf` | 201; item id = `InboxIds.Item(tenant, company, sha(P1))`, media type `application/pdf` (from the bytes), kind `other`, `duplicate` false; the item's provenance: channel `upload`, received by the caller; audit provenance source `file` with `sha256:` hash; `GET /inbox/{id}/content` returns P1 byte for byte |
| IN31 | IN30 | Upload P1 again (any name) | 200, `duplicate` true, the same item id; still one item |
| IN32 | — | Upload 26,214,401 bytes; exactly 26,214,400 bytes (a PDF) | 413 `files.too-large` (`file`), nothing stored as an item; the second 201 |
| IN33 | — | Upload a ZIP declared `application/pdf`; an `MZ` executable; an empty file; a request with no `file` field | 415 `files.type-not-allowed` (`file`) twice; 400 `files.empty` (`file`); 400 `files.no-file` (`file`); no item |
| IN34 | — | Upload S1 | 201, kind `bank-statement`, format `camt.053`; no bank statement imported |
| IN35 | A token without `inbox.write` | Upload P1 | 403 `auth.missing-scope` naming `inbox.write`; no item |
| IN36 | IN30 | `GET /queries/inbox.items` | The item, status `new`: the inbound file is a queue item with provenance (issue's "done when") |
| IN37 | — | Scopes | `files.upload`, `inbox.complete`, `inbox.dismiss`, `inbox.reopen` → `inbox.write` ("Upload files to the company inbox and handle its items"; en "Inbox", et "Sisendkaust"); `inbox.receive` has none (only workers and the upload route run it) |

## 6. Structure, not text (design rule 7)

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN40 | Installed e-invoicing, bank, EU and EE modules | Classify U1; E1; S1; P1; C1; `<foo/>`; a classifier that throws | (`e-invoice`, `peppol-bis-billing-3`); (`e-invoice`, `e-arve-1.2`); (`bank-statement`, `camt.053`); `other` for the rest, without throwing |
| IN41 | — | `InboundMediaTypes.Detect` of `%PDF-`; PNG, JPEG, TIFF (II and MM) signatures; XML with BOM and leading whitespace; UTF-8 CSV; `PK\x03\x04`; `MZ`; text with a NUL byte; invalid UTF-8; empty | pdf, png, jpeg, tiff, tiff, xml, csv; none for the rest |
| IN42 | — | `InboxFileNames.Clean` of `../../etc/passwd`, `C:\\x\\a.pdf`, `a\u0000b.pdf`, `..`, blank, 300 characters + `.pdf` | `passwd`, `a.pdf`, `ab.pdf`, the fallback, the fallback, 255 characters ending `.pdf` |
| IN43 | Mail M1 (bank account instruction in subject, body and PDF) | Poll | Only `inbox.receive` ran (audit), only `inbox.item-received` was written, kind `other`; the IBAN and the words "bank account" appear in no event, state, audit record or read row, only inside the stored raw message and PDF |
| IN44 | — | The contracts | `InboundMail` has no subject, body, text or display-name member (its members: message id, provider id, from, to, received at, authentication, raw, attachments); `inbox.receive` has no member that carries document content or text |

## 7. Review of 4db6de1: bounded, nothing silent, stable addresses

Decided by the orchestrator after `code-reviewer` (four majors, no blockers). Limits: `InboxLimits.MaxClassifyBytes`
= 10,485,760 bytes (classifiers are not asked above it), `InboxLimits.MaxMessageBytes` = 31,457,280 bytes (30 MiB,
raw messages), `InboxLimits.MaxMessageIdLength` = 255, `InboundMailWorker.MaxAttempts` = 5. New kinds for raw
messages only: `unreadable` and `too-large` (mailbox channel, `message/rfc822`, no format).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN45 | Installed classifiers; a counting classifier | Classify 10,485,761 bytes; exactly 10,485,760; a 25 MiB `<a/><a/>…`; a 9 MiB well-formed `<a><b/>…</a>`; mail and upload of the 25 MiB XML | No classifier is asked above the limit (`other`), the counting one is asked once at it; the 25 MiB file allocates under 4 MiB; the 9 MiB file allocates under 6 × its size (each classifier reads the root with a streaming reader before anything else, never a whole document); the mail and the upload record `other`, `application/xml`, 26,214,400 bytes |
| IN46 | — | A billion-laughs DTD with root `lolz`, camt.053 `Document`, UBL `Invoice` or `E_Invoice`: classify; mail it; `POST /files` | `other` every time, under 8 MiB allocated (no entity is expanded); media type `application/xml`; mail and upload record `other` items |
| IN47 | — | `inbox.receive` (mailbox) with a Message-ID holding a NUL, CR/LF, space, tab, NEL or a zero-width space; of 256 characters; a sender with a quoted local part, `<>`, a leading dot, `..` | `inbox.provenance-invalid` (`messageId`; `sender`): a Message-ID is 1-255 printable ASCII characters (`!` to `~`), a sender is a dot-atom `local@domain`. On PostgreSQL a NUL is refused by the command, never thrown by the database. 255 characters are kept |
| IN48 | A mail whose Message-ID is empty, has whitespace, CR/LF or a NUL, or is too long; whose From is `<>`, empty, `"john doe"@…` or `john@` | Poll | Still one item per part, acknowledged: the unparseable field is null and named in the provenance's `unparseable` (`sender`, `messageId`); the valid fields are kept. The command accepts `unparseable` on the mailbox only, each name once, each a known field that is null on the command; otherwise `inbox.provenance-invalid` (the field given, or `unparseable`). A retry before acknowledgement still makes one item |
| IN49 | M1 whose part the kernel throws on every time | Poll five times | Polls 1-4: `Retry`, not acknowledged, nothing written; poll 5: outcome `Unreadable` and one item for the raw message (kind `unreadable`, `message.eml`, `message/rfc822`, the raw bytes stored, M1's provenance); acknowledged. Each failure is logged with its exception, with Message-IDs escaped (no CR, LF or NUL in a log message or value). While every command fails (the database is down) nothing is acknowledged and nothing written |
| IN50 | A message of 31,457,281 bytes with P1 attached; one of exactly 31,457,280 | Poll | The first: outcome `TooLarge`, one item (kind `too-large`, `message.eml`, `message/rfc822`, its length and hash), nothing stored (neither the message nor P1), acknowledged. The second is read as usual. The command accepts a `too-large` item's length beyond 26,214,400 from the mailbox only |
| IN51 | `LocalInboundMailProvider` | Deliver two messages with one Message-ID; acknowledge by the Message-ID; by the first provider id | Each delivery gets its own non-empty `ProviderId`; acknowledging by a Message-ID removes nothing; by a provider id only that message. The worker records both messages and keys its command ids by the provider id |
| IN52 | — | `inbox.assign-address` (internal) with the company's address; again with the address of a new name; with another company's or another tenant's address, no `@`, or a local part over 64 | `inbox.address-assigned` (company, address) on `inbox.mailbox/{company}`; then `inbox.address-assigned` refusal (code `inbox.address-assigned`): the address never changes, so a rename keeps it; `inbox.address-invalid` (`address`). `InboxAddresses.Suffix(tenant, company)` is twelve hex digits from the tenant and the company id, never the name, so the same name and company id in two tenants get different addresses |
| IN53 | 501 companies, one with an address already | `InboxMailboxes.AssignMissingAsync`, then `AllAsync`, then `AssignMissingAsync` again | 500 new addresses (each from the company's current name, as `inbox.mailbox`), the existing one kept; `AllAsync` returns all 501, distinct (it pages; no first-page cut); the second run assigns nothing. The hosted poll assigns missing addresses, then polls every stored address |
| IN54 | — | The web app's default OIDC scope | Includes `inbox.write` and `vat.file`, each once (Vitest). **Superseded by `docs/specs/ui-permissions.md` U86–U90 (#346): the web app asks for exactly the scopes discovery advertises** |
| IN55 | A 27 MiB message whose only attachment is a `.docx`; one of exactly 26,214,400 bytes; `inbox.receive` of a `too-large` part | Poll; run | Anything a mail brings above 26,214,400 bytes is a `too-large` item, never stored and never lost: the 27 MiB message gives `Skipped` (`.docx`) and `TooLarge`, one item for the raw message (`message.eml`, `message/rfc822`, its length and hash, M1's provenance), nothing in the store, acknowledged; the 25 MiB one is an ordinary stored `other` item. The command takes `too-large` from the mailbox only and only with a length above 26,214,400 (`inbox.length-invalid`, `length`; on an upload `inbox.classification-invalid`, `kind`). Uploads above the limit stay refused with 413 (IN32): the uploader is told |
| IN56 | Installed classifiers | Classify a 6 MiB camt.053-rooted file that is no valid statement; a 4 MiB one; S1 | Bank statement classifiers parse at most `InboxLimits.MaxStatementParseBytes` (5,242,880 bytes): the 6 MiB file is (`bank-statement`, `camt.053`) by its root alone, allocating under 6 × its size; the 4 MiB one is parsed and is `other`; S1 is `camt.053` |

## Invariants (property-tested)

- **Once per content and company.** Random sequences of receives (a few contents, any channel, retries with the same
  command id) and complete/dismiss/reopen never give two items for one hash in one company; every item stream has
  exactly one `inbox.item-received`; a refused receive is `inbox.duplicate` exactly when its content already has an
  item. Under real concurrency on PostgreSQL (eight receives of one content at once, distinct command ids; and eight
  retries of one command id) exactly one commits.
- **Provenance always recorded.** Every `inbox.item-received` carries the channel, the received time and the actor
  of its command, and for mail the sender, recipient, message id, message hash and authentication of its command.
- **Simulate equals commit; replay.** The kernel's property check: simulate and execute agree, a refusal changes
  nothing, replaying the log rebuilds every item's state, one audit record per committed step.

## Not in this increment

Handing a classified item on automatically (an `e-invoice` item into `e-invoice.receive` through an inbox channel; a
`bank-statement` item into a `bank-statement.import` proposal) — the kind and format are recorded so the next increment
is a worker over typed fields; showing inbox items in the home `GET /queue` (it stays empty until the queue engine);
a real EU inbound mail provider (webhook, DNS and SPF/DKIM/DMARC checks are the provider's) and its configuration;
choosing or changing a company's address by hand; a folder or SFTP file drop worker (`file-drop` is a channel value,
used by no worker yet); policies on provenance (#32); OCR or any extraction from PDFs and images; attaching an item's
file to a record (people use `attachment.add` with its hash); retention and deletion of inbox content; virus scanning;
web screens beyond the view-as-data list and record.

## Open questions (choices made)

1. **Module placement.** A separate module `inbox` in the documents assembly, not a new project: it builds on the
   content store, and a new core project would have to be added to the architecture tests' approved project list.
   The documents module and the inbox module are installed separately.
2. **`files.upload` is an HTTP route, `inbox.receive` an internal command.** A file is bytes; a JSON command with a
   hash would let a caller claim content and a classification it never uploaded. The route authorizes the operation
   name `files.upload` like a command (scope `inbox.write`) and then runs `inbox.receive` as the caller. MCP agents
   upload through the same route.
3. **The queue item is the inbox item.** The home queue (`GET /queue`) is still a placeholder; the inbox list is the
   inbox lane. Joining lanes into one queue comes with the queue engine.
4. **No automatic hand-on yet.** The orchestrator's brief names routing e-invoices to e-invoicing receive and camt.053
   to a bank import proposal; this increment records the classification only, so the issue's "done when" ships small.
   Follow-up issue to open: "inbox: hand e-invoice and bank-statement items on".
5. **Duplicates are refused, not merged.** A second copy's provenance (another sender) is not added to the first item;
   the evidence is the same bytes. The worker reports the duplicate outcome. Revisit if policies need every sender.
6. **Received time** comes from the edge: the provider's time for mail (stable across retries, so the derived command
   id never meets a changed payload), the route's clock for uploads.
7. **Media type from the bytes.** Declared types and names are untrusted. Any valid UTF-8 text without control
   characters that is not XML counts as CSV. HEIC and WebP are not allowed yet.
8. **Size limit 25 MiB**, between the mail providers' usual message limits and the documents module's 50 MB.
9. **Address shape (changed after review, IN52).** The design doc's `ostuarved.<company>@in.<domain>` uses an Estonian
   word; the core uses a configured prefix (default `invoices`), so an Estonian deployment sets `ostuarved`. Twelve hex
   digits derived from the tenant and the company id (company ids repeat across tenants) keep every address unique on
   the shared domain; the name slug is only for people. The address is stored at first assignment and never changes.
10. **A mail with no allowed attachment** becomes one item for the raw message, so nothing arrives silently; mails
    are never parsed for text.
11. **File names (implementer, 2 Dec).** `inbox.receive` refuses a name with `..` anywhere, like `attachment.add`, so
    an item's name can later name an attachment unchanged. `InboxFileNames.Clean` therefore folds every run of dots to
    one and also drops Unicode format characters (the bidirectional overrides that disguise an extension), which the
    handler refuses with the control characters. An upload without a usable name is called `upload`, a mail part
    `attachment`.
12. **An upload names no message id (implementer).** IN8 lists sender, recipient, message hash and authentication;
    a message id on an upload is refused the same way (`inbox.provenance-invalid`, `messageId`). A file drop may
    name its drop id.
13. **What the mailbox worker does with other outcomes (implementer; changed after review to match 10).** A part the
    handler refuses for anything but `inbox.duplicate` is `Skipped` with the handler's errors (its bytes stay in the
    store and in the raw message); the kernel's duplicate and `kernel.command-id-reused` of the derived command id are
    `Duplicate`. A classifier answer the command would refuse (a malformed kind or format) counts as no answer.
    Changed after review: a mail whose provenance does not parse is still recorded, with the field marked
    `unparseable` (IN48); a part that keeps failing makes the message an `unreadable` item after five attempts
    (IN49); a message over 30 MiB is a `too-large` item (IN50). Nothing a provider hands over is dropped silently.
14. **The hosted mailbox poll (implementer; changed after review).** With a database the server polls every
    `Inbox:PollInterval` (default 1 minute, at least 5 s) each tenant (from the identity store): it first assigns an
    address to every company (`finance.company`, all pages) that has none, then polls every stored address (all
    pages), through the registered `IInboundMailProvider` (the local one unless the composition root registers
    another), with a logger (IN49, IN52, IN53).
15. **Upload responses beyond the spec (implementer).** Another refusal of `inbox.receive` behind `POST /files` is
    422 with the errors; a stored file whose bytes no longer match its hash downloads as 500
    `inbox.content-damaged`; an unknown or malformed item id is 404 `inbox.item-not-found` (`itemId`).
16. **Untrusted text (for #194).** File names and sender local parts are untrusted text: they are shown to people and
    agents as labels, but never used in a decision (design rule 7). Message-IDs are escaped wherever they are logged.
17. **Billion laughs passes at 4db6de1.** IN46 holds already (the readers prohibit DTDs); its tests guard it.
18. **How the bounds are kept (implementer, after review).** `InboundXml.RootOf` reads the root element with a
    streaming reader over at most the first 64 KiB, DTDs prohibited; `InboxClassifiers` asks no classifier about XML
    whose root it cannot reach that way, and the e-invoice formats' root check uses it. A statement format claims a
    file by its root before it is read: `IBankStatementFormat.Recognizes` (camt.053 implements it; a format that does
    not claims nothing). The unreadable item's command id is keyed by the provider id plus `unreadable`, so it never
    collides with the raw message's own receive. A provider that gives no `ProviderId` is acknowledged by Message-ID.
18. **Too large is an item (re-review of 968d556, IN55).** Above 26,214,400 bytes a part or a raw message without a
    recorded part becomes a `too-large` item whose bytes are not stored; above 31,457,280 bytes the whole message is
    one `too-large` item and its parts are not read (IN50). The raw message is stored as evidence when it is at most
    30 MiB and some part of it was recorded, or when it is itself an item of at most 25 MiB.
19. **Statements are parsed up to 5 MiB (IN56).** A larger statement-rooted file is classified by its root and parsed
    only when someone imports it; classification stays a structural guess, never a decision.
