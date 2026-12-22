# Slice 4 — email: send a posted invoice or credit memo, bounces become a visible failure

**Goal.** A person sends the PDF of a posted sales invoice or credit memo by email to an address they type. The
message is a record in our database (who asked, what was sent, to whom, its status); the provider is only a pipe.
Release 1's pipe is SMTP through MailKit; locally and in tests it is a mail catcher container (Mailpit). A recipient
the server refuses, or a provider's bounce, complaint or suppression, becomes a visible failure: on the document's
email list, as a flag on the address and as an item in the home queue.

**Status.** Draft by the email test author, 1 Dec 2026 (night of 1–2 Dec, decisions logged on #194). From the design
doc's *Document output → Email* (Documents, reporting, migration tab). Agents build from it; Villem reviews afterwards.

**Issues.** #93 (email sending, bounces). Sender domain verification (SPF/DKIM per tenant) and Azure Communication
Services are not in this slice (they cost money or touch production). The recipient is typed by the person until
customers have an e-mail (#248).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error (`code`, field). Givens as in `docs/specs/slice-2/documents.md`: company "Demo OÜ"
(12345678, EUR, EE) with the Estonian pack, the modules finance, sales, payments, documents; document profile with
default language `et` and e-mail `arved@demo.ee`; customer C "Acme OÜ"; SI-1 = spec V1 (posted 5 Nov 2026, due
19 Nov, total 434.00 EUR) **rendered** as version 1 with `ee.sales-invoice.et` (attachment `SI-1.pdf`). SC-1 credits
SI-1 in full on 6 Nov. The host's sender is `invoices@newday.test` (configuration `Email:From`).

## How it fits together

- **In the documents module** (`NewDay.Modules.Documents`, core, country-neutral), next to rendering. Contract names
  start with `email.` (the thing, not the module, as `attachment.*` does): `email.send` (people only, its own scope
  `email.send`, E45–E48) and `email.clear-address-flag` (scope `documents.write`); `email.record-sent`, `email.record-failure`, `email.record-delivery-status`
  (no scope: only the email worker or a provider adapter runs them, as the system actor `documents.email`).
- **A message is a stream** `email.message/{company}:{message id}`; the message id is the `email.send` command id.
  `email.requested` holds everything that will be sent: recipient, reply-to, sender name, language, subject, body
  and the PDF (attachment id, SHA-256, length, file name, version). Later events record what happened:
  `email.sent`, `email.failed`, `email.delivery-status-recorded`. The state (`EmailMessageState`) has the status:
  `requested`, `sent`, `delivered`, `soft-bounce`, `hard-bounce`, `complaint`, `suppressed` or `failed`.
- **The handler is pure.** It reads the posted document (`SalesInvoiceState` / `SalesCreditMemoState`), the
  document's rendering state (the latest rendered version), the company (name), the document profile (e-mail as
  Reply-To) and the address flag, and writes the subject and body itself (texts below). Nothing is sent in the
  command's transaction.
- **The email worker** (`DocumentEmailWorker`, run by the host as subscriber `documents.email` of the event log, like
  the render worker) handles `email.requested`: reads the message, reads the PDF from the content store, hands an
  `OutgoingEmail` to `IEmailTransport` and records the outcome with a command whose id is derived from the triggering
  event. Delivery is at-least-once: a message whose outcome is recorded is never handed to the transport again; a
  crash between the transport accepting a message and the outcome being recorded can send it twice, with the same
  `Message-ID` header both times.
- **`IEmailTransport`** has one implementation in this slice, `SmtpEmailTransport` (MailKit, MIT). Configuration:
  `Email:Smtp:Host` (none: no transport, no worker; messages stay `requested`), `Email:Smtp:Port` (default 25),
  `Email:Smtp:Security` (`StartTls` default, `Tls`, `None`), `Email:Smtp:UserName`, `Email:Smtp:Password`,
  `Email:From` (required when a host is set), `Email:PollInterval` (default 2 s), `Email:MaxAttempts` (default 5).
  The AppHost runs Mailpit (`axllent/mailpit`, MIT) and points the server at it with `Security=None`.
- **From and Reply-To.** The message is sent from the host's address (`Email:From`) with the company's name as the
  display name, and Reply-To = the seller's e-mail: the company details' since #282, else a legacy document
  profile's (none without one): the design doc's "until then we send
  from our domain with the tenant's address as Reply-To".
- **Language.** The subject and body are in the language of the PDF being sent (its template's language), so the
  mail and the attachment never disagree.
- **Address flags.** A hard bounce, complaint or suppression flags the address for the company
  (`email.address/{company}:{address}`, event `email.address-flagged`). Sending to a flagged address is refused
  until a person clears the flag (`email.clear-address-flag`, with a reason): a corrected address is a
  consequence-class change and never runs by itself.
- **Queue.** `GET /queue` collects items from every registered `IQueueSource` (new, in `NewDay.Contracts`). The
  documents module's `EmailQueueSource` lists messages that ended `hard-bounce`, `complaint`, `suppressed` or
  `failed`, until a later message of the same document is `sent` or `delivered`.

### Subject and body

Amounts are printed as the templates' `money` filter prints them in that language (document currency, en `1,234.50`,
et `1 234,50` with U+00A0), dates as the `date` filter (en `5 Nov 2026`, et `05.11.2026`); credit memos print the
negative total as their PDF does. Lines end with `\n`. The optional message is trimmed, its line breaks are kept
(`\r\n` becomes `\n`), and it is a paragraph of its own before the signature; a blank message is no message.

| Document, language | Subject | Body (without a message) |
| --- | --- | --- |
| Invoice, en | `Invoice SI-1 from Demo OÜ` | `Hello,\n\nPlease find attached invoice SI-1 of 5 Nov 2026 for 434.00 EUR, due 19 Nov 2026.\n\nDemo OÜ` |
| Invoice, et | `Arve SI-1 – Demo OÜ` (U+2013) | `Tere!\n\nSaadame arve SI-1 (05.11.2026) summas 434,00 EUR, maksetähtaeg 19.11.2026.\n\nDemo OÜ` |
| Credit memo, en | `Credit memo SC-1 from Demo OÜ` | `Hello,\n\nPlease find attached credit memo SC-1 of 6 Nov 2026 for -434.00 EUR, crediting invoice SI-1.\n\nDemo OÜ` |
| Credit memo, et | `Kreeditarve SC-1 – Demo OÜ` | `Tere!\n\nSaadame kreeditarve SC-1 (06.11.2026) summas -434,00 EUR arvele SI-1.\n\nDemo OÜ` |

With the message "Thank you for your order.": `…due 19 Nov 2026.\n\nThank you for your order.\n\nDemo OÜ`.

### Addresses

An address is trimmed and lowercased, then valid when: exactly one `@`; a local part of 1–64 characters from
letters, digits and ``!#$%&'*+/=?^_`{|}~.-`` not starting or ending with `.` and without `..`; a domain of at most
253 characters made of at least two dot-separated labels of letters, digits and `-` (1–63 characters, not starting or
ending with `-`); at most 254 characters in all. No display names, lists, spaces or control characters.

## 1. Sending (`email.send`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E1 | SI-1 rendered | `email.send` `sales-invoice` SI-1 to `arved@acme.ee` | `email.requested` on `email.message/{company}:{command id}`: message id = command id, `sales-invoice`, SI-1, to `arved@acme.ee`, reply-to `arved@demo.ee`, from name `Demo OÜ`, language `et`, the et invoice subject and body, attachment = version 1's (attachment id, SHA-256, length, `SI-1.pdf`, `application/pdf`, version 1). Nothing else; no journal lines. Simulate equals commit. State `requested` |
| E2 | Profile default language `en`, so SI-1 is rendered with `ee.sales-invoice.en` | Send | Language `en`, the en subject and body |
| E3 | SI-1 rendered | Send with message `"  Thank you for your order.  "`; with `"   "`; with 2,001 characters | The body has the message paragraph; the blank message gives the body without one; refused `email.message-too-long` (`message`) |
| E4 | SC-1 rendered (et; and en) | Send `sales-credit-memo` SC-1 | The credit memo subject and body; attachment `SC-1.pdf` |
| E5 | SI-1 rendered | Send to `"  Arved@ACME.ee "` | To `arved@acme.ee` |
| E6 | SI-1 rendered | Send to `""` or blanks; to `acme.ee`, `a@b@acme.ee`, `a b@acme.ee`, `arved@acme`, `Arved <arved@acme.ee>`, `a@acme.ee;b@acme.ee`, `a@acme.ee,b@acme.ee`, `a@-acme.ee`, `.a@acme.ee`, `a..b@acme.ee`, a 65-character local part, `a@acme.ee\r\nBcc: x@evil.ee` | `email.recipient-required` (`to`); each of the others `email.address-invalid` (`to`). `first.last+tag@sub.acme.co.uk` is accepted |
| E7 | SI-1 posted, not rendered (or its render failed) | Send | Refused `email.document-not-rendered` (`documentNo`) suggesting `documents.request-render`. SI-9 (not posted) or document type `purchase-order` → `document.unknown-document` (`documentNo`) |
| E8 | SI-1 rendered twice (version 2 "Corrected layout") | Send | The attachment is version 2's (`SI-1 (2).pdf`, version 2) |
| E9 | Profile without an e-mail | Send | Reply-to null |
| E10 | `arved@acme.ee` flagged by a hard bounce | Send to `arved@acme.ee` (or `ARVED@acme.ee`) | Refused `email.address-suppressed` (`to`) suggesting `email.clear-address-flag`. A flag in another company does not refuse |
| E11 | E1 committed | The same command (same id) again | Duplicate: the original result, still one `email.requested` |

## 2. The email worker

`FakeEmailTransport` (tests) records every `OutgoingEmail` and answers as told. Sender `invoices@newday.test`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| E12 | E1 committed | The worker handles `email.requested` | The transport got: Message-ID `{message id "D"}@newday.test`, from `invoices@newday.test` named `Demo OÜ`, reply-to `arved@demo.ee`, to [`arved@acme.ee`], the event's subject and body, one attachment `SI-1.pdf` `application/pdf` with exactly the stored bytes. Then `email.sent` (message id, transport `fake`, provider message id as answered); state `sent`. The record command runs as system actor `documents.email` in the message's company. Outcome `Sent` |
| E13 | Any other event | Worker | Outcome `Ignored`; the transport is not called |
| E14 | E12 done | The same event again; a second worker | Outcome `AlreadyHandled`; the transport was called once; one `email.sent` |
| E15 | The transport refuses the recipient permanently (550 `5.1.0 Requested action not taken: mailbox unavailable`) | Worker | `email.delivery-status-recorded` (`hard-bounce`, recipient `arved@acme.ee`, detail `550 5.1.0 Requested action not taken: mailbox unavailable`) and `email.address-flagged` (`arved@acme.ee`, `hard-bounce`, the message id, the detail); no `email.sent`; state `hard-bounce`. Outcome `Bounced` |
| E16 | The transport cannot be reached (`EmailTransportException`, connection failure) | Worker; `EmailRetries` | The exception propagates and nothing is recorded; `EmailRetries` rethrows it on every attempt and never gives up; once the transport is back the next delivery sends |
| E17 | The transport defers (a 4xx for the recipient or the message) every time | `EmailRetries` | Superseded by E51: retried by time, not count |
| E18 | The server refuses the message permanently (554 or 552) | Worker | `email.failed` code `email.rejected-by-server` at the first attempt, the code and text in the message; no address flag; outcome `Failed` |
| E19 | The PDF's bytes are not in the content store; or a newer version is rendered after the request | Worker | `email.failed` code `email.attachment-missing` and the transport is not called; the newer version does not change what is sent (the request names its PDF) |

## 3. Provider delivery events (`email.record-delivery-status`)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E20 | E12 (sent) | Record `delivered` | `email.delivery-status-recorded` (`delivered`); state `delivered`; no flag |
| E21 | E12 | Record `soft-bounce` "mailbox full", then `delivered` | States `soft-bounce`, then `delivered`; no flag |
| E22 | E12 | Record `hard-bounce` "user unknown"; (another message) `complaint`; (another) `suppressed` | The status, and `email.address-flagged` with that reason |
| E23 | E12, `hard-bounce` recorded | Record `delivered` | The event is recorded, the state stays `hard-bounce`. After `delivered`, a `complaint` makes it `complaint` |
| E24 | E12, `delivered` recorded | Record `delivered` again | Nothing (no event) |
| E25 | `arved@acme.ee` flagged by message 1 | Message 2 to it bounces hard (flag cleared in between so it could be sent) | Its status and a new `email.address-flagged`; while flagged, a second hard bounce of another message adds no second `email.address-flagged` |
| E26 | — | Record for an unknown message; for a `failed` message | `email.unknown-message` (`messageId`); `email.already-recorded` (`messageId`) |

## 4. Recording outcomes

| # | Given | When | Then |
| --- | --- | --- | --- |
| E27 | — | `email.record-sent` / `email.record-failure` for an unknown message | `email.unknown-message` (`messageId`) |
| E28 | E12 (sent); a failed message; a message that bounced at sending | `email.record-sent` or `email.record-failure` again | `email.already-recorded` (`messageId`). Simulate equals commit |

## 5. Address flags

| # | Given | When | Then |
| --- | --- | --- | --- |
| E29 | `arved@acme.ee` flagged | `email.clear-address-flag` `Arved@acme.ee`, reason "Customer confirmed the address" | `email.address-flag-cleared` (`arved@acme.ee`, the reason); E10's send is accepted afterwards |
| E30 | — | Clear with a blank reason; an address not flagged; an invalid address | `email.reason-required` (`reason`); `email.address-not-flagged` (`address`); `email.address-invalid` (`address`) |

## 6. Lists and the queue

| # | Given | When | Then |
| --- | --- | --- | --- |
| E31 | SI-1 sent to a@acme.ee, then bounced to b@bounce.test; SI-2 sent | Query `email.list` with `documentType=sales-invoice`, `documentNo=SI-1` | Two rows in the order requested: id, to, subject, status (`sent`, `hard-bounce`), detail (null, the 550 text), requested by (the person), requested at, updated at (the last event's commit time). Without filters: the company's three. Another company sees none |
| E32 | SI-1's message bounced hard at 10:05 | `EmailQueueSource.ItemsAsync` | One item: id `email:{message id}`, title `Email of SI-1 to b@bounce.test bounced`, command `email.send`, actor (`system`, `Email`), created at 10:05, status `waiting`. Complaint: `… was marked as spam`; suppressed: `… was not sent: the address is blocked`; failed: `Email of SI-1 to … could not be sent`. Sent, delivered, requested and soft-bounce messages have no item. Newest first |
| E33 | E32 | A later message of SI-1 is sent (or delivered) | The item is gone. A later message of another document does not close it; another company never sees it |
| E34 | A host with the shipped modules | `GET /queue` | The items of every `IQueueSource` for the caller's company, newest first (still `[]` with none) |

## 7. SMTP transport (Docker: Mailpit, recipients outside `@acme.ee` refused)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E35 | Mailpit | `SmtpEmailTransport.SendAsync` (Security `None`) | Accepted. Mailpit has one message: Message-ID as given, from `invoices@newday.test` named `Demo OÜ`, reply-to, to, subject with `Ü` and `–` intact, the text body, one attachment `SI-1.pdf` `application/pdf` with identical bytes. `Name` is `smtp` |
| E36 | Mailpit | Send to `nobody@bounce.test`; to [`x@acme.ee`, `nobody@bounce.test`]; then a good message on the same transport | `RecipientRejected`, permanent, code 550, the recipient and the server's text; Mailpit received nothing for either; the next message is accepted |
| E37 | A port nothing listens on; Mailpit (no TLS) with Security `StartTls` | Send | `EmailTransportException` with `IsConnectionFailure` true; with `StartTls` nothing is sent in clear text |

## 8. Host, API and web

| # | Given | When | Then |
| --- | --- | --- | --- |
| E38 | — | Scopes | `email.send` → its own scope `email.send` (E46); `email.clear-address-flag` → `documents.write`; `email.record-sent`, `email.record-failure`, `email.record-delivery-status` → none (REST and MCP refuse them `auth.unknown-command`) |
| E39 | Configuration | `Email:Smtp:Host` set with `Email:From`; nothing; a host without `Email:From`; `Email:Smtp:Security=Bogus` | `SmtpEmailTransport` and the sender; no transport; start-up fails naming `Email:From`; start-up fails naming `Email:Smtp:Security` |
| E40 | AppHost | Build the model | A `mailpit` container (`axllent/mailpit`) besides PostgreSQL, Gotenberg and the server |
| E41 | Host with PostgreSQL, a fake PDF renderer and Mailpit; SI-1 rendered | `POST /commands/email.send` to `arved@acme.ee` | Within 30 s Mailpit has the message with the PDF of `GET /attachments/{id}/content`; `GET /queries/email.list?documentType=sales-invoice&documentNo=SI-1` shows `sent` |
| E42 | Same | Send to `nobody@bounce.test`; then again | The list shows `hard-bounce` with the 550 text; `GET /queue` has its item; the second send is refused (422) `email.address-suppressed`; `POST /commands/email.record-sent` is refused `auth.unknown-command` |
| E43 | Invoice page with a rendered PDF | Open it | The PDF section offers "Send by email" (et "Saada e-postiga"), which opens `email.send` prefilled with the document type and number (the recipient is typed in the form); not offered while pending or failed |
| E44 | Invoice page | Open it | An "Emails" section (et "E-kirjad") lists `email.list` for the document: recipient, status ("Sent", "Bounced", … et "Saadetud", "Tagasi põrkunud", …) and time; a bounced or failed row shows its detail as an alert; "No emails yet." (et "E-kirju pole saadetud.") |

Status labels: `requested` Waiting to be sent / Ootab saatmist; `sent` Sent / Saadetud; `delivered` Delivered / Kohale
toimetatud; `soft-bounce` Delivery delayed / Edastamine viibib; `hard-bounce` Bounced / Tagasi põrkunud; `complaint`
Marked as spam / Märgitud rämpspostiks; `suppressed` Not sent (address blocked) / Saatmata (aadress blokeeritud);
`failed` Failed / Ebaõnnestus.

## 9. Review findings (code-reviewer, decisions by the orchestrator, #194)

| # | Given | When | Then |
| --- | --- | --- | --- |
| E45 | SI-1 rendered | `email.send` by an agent (actor kind Agent, on behalf of a person) | Refused `email.person-only` suggesting nothing to run; nothing written. The same command by the person is accepted. Agents may draft; a person sends (until the autonomy ladder, #32), as #273 and #295 do for their person-only commands |
| E46 | — | Scopes | `email.send` has its own scope `email.send` (label "Send email" / "E-kirjade saatmine"); the seeded Bookkeeping permission set covers it, so the accountant's token carries it when asked; the web app asks for it by default. **Superseded by `docs/specs/ui-permissions.md` U86–U90 (#346): the web app asks for exactly the scopes discovery advertises** |
| E47 | The worker sent 200 messages of the company today (UTC day of the worker's clock) | A 201st request | `email.send` is never refused for the limit. The worker holds it (outcome `Held`; it stays `requested`, nothing recorded) and sends it from the next UTC day on. While held it is a queue item `Email of SI-1 to … held: daily sending limit reached` (reason code `email.daily-limit-reached`, en/et text), not a stuck item; gone once sent. The count survives a restarted worker; another company's messages do not count. `EmailLimits.SendsPerCompanyPerDay` = 200 |
| E48 | — | Which day | The UTC date of the worker's clock (a fake clock in tests); handlers stay clock-free (open question 10) |
| E49 | — | `company.set-details` with e-mail `not an email` (since #282 the seller's e-mail is in the company details; integration of 2 Dec) | Refused `company.email-invalid` (`email`); a valid address is accepted |
| E50 | SI-1 posted; then a profile saved before E49 with e-mail `not an email`, no company details | `email.send` | Accepted with Reply-To null (the Reply-To is the company details' e-mail, else a legacy profile's) |
| E51 | The server defers the message (4xx) every time | `EmailRetries` with the worker's clock | Retried with a wait doubling from the poll interval up to 15 minutes (`EmailRetries.Backoff`), with no attempt limit; `email.send-failed` (the server's text) only once 24 hours have passed since the request's commit time. Unexpected errors keep the attempt limit (5), and so does an error that the database would give each time. The message waits in the same way then, and the others go on (#964, [e-invoice-channel-seams](../e-invoice-channel-seams.md) WL22) |
| E52 | The transport accepted the message, then recording `email.sent` fails (database down) | The same worker handles the request again | Only the recording is retried: the transport is not called again; `email.sent` carries the provider id of the first acceptance |
| E53 | A message still `requested` 30 minutes after its request (the transport is down or misconfigured) | Queue | An item `Email of SI-1 to a@acme.ee not sent yet: check the mail server settings`, no command, created at the request time + 30 min; none before; gone once the message is sent |
| E54 | — | Queue | Items come from an open-problems index keyed by company and document, maintained as messages fail, bounce, are sent or delivered; the source reads only that index. E32, E33 hold as written, newest first |
| E55 | `Email:Smtp:Security=None` with a user name or password | Start-up outside the Development environment | Fails naming `Email:Smtp:Security`; in Development it is allowed. `SmtpOptions.ToString()` never shows the password |
| E56 | — | `GET /queries/email.list?documentNo=SI-1` (no `documentType`) | 400 `email.list-document-type-required` (`documentType`); the query throws `QueryRefusedException` with that error |
| E57 | Mailpit | A company name, subject or attachment file name with CR/LF and header text (`Demo\r\nBcc: evil@acme.ee`) | The message has no extra header and no extra recipient; the text stays in the field (line breaks become spaces) |
| E58 | The transport accepted the message; recording `email.sent` is refused (not a transient error) | The worker and its retries, any number of attempts | The record is retried until it commits; `email.failed` is never recorded for an accepted message (giving up records nothing) and the transport is not called again. While two messages wait for their record, nothing new is sent (#964, [e-invoice-channel-seams](../e-invoice-channel-seams.md) WL24) |
| E59 | Message 1 and then message 2 of SI-1 are requested; message 2 is sent (or delivered) before message 1's bounce or failure arrives | Queue | No item for message 1: a message of the same document requested after it and sent or delivered closes or prevents its item, whatever order the outcomes arrive in |

## Invariants (property tests)

- **Simulate equals commit** for every email command; simulate writes nothing.
- **Replay:** replaying the log rebuilds identical message and address-flag state.
- **Exactly one outcome per message:** for random sequences of requests and redeliveries (duplicates, out of order
  with other events), the transport is called once per message and each message has exactly one `email.sent` or
  `email.failed` or send-time bounce.
- **Flags follow the events:** an address is flagged exactly when its last flag event is `email.address-flagged`, and
  only hard bounces, complaints and suppressions flag.
- **No ledger effect:** email commands never post journal lines.

## Not in this slice

Azure Communication Services and other providers' adapters and webhooks; reading bounce reports (DSN mail) from an
inbound mailbox; sender domain verification (SPF/DKIM per tenant) and sending from the tenant's domain; Liquid
templates for subject and body (fixed texts per language here); customer e-mail addresses on the customer record and
defaulting the recipient (#248); Cc/Bcc and several recipients per message; sending quotes, statements, reminders and
purchase orders; scheduled report mail; HTML bodies; the autonomy ladder for agents sending mail; queue items in the
reader's language (the queue response has one title); the queue's snooze.

## Open questions (choices made)

1. **Contract names `email.*`, not `documents.*`.** The design doc names the event `documents.delivery-status-recorded`.
   The slice-2 rule names contracts after the thing (`attachment.add` lives in the documents module), and the
   approved test D45 pins the list of `documents.*` commands. **Choice:** `email.send`, `email.record-*`,
   `email.delivery-status-recorded`, in the documents module.
2. **One recipient per message.** The person types one address (customers have none yet, #248). Several recipients
   mean partial acceptance by the server; that comes with customer contacts. The transport takes a list and is
   all-or-nothing: a refused recipient means nothing was sent.
3. **SMTP outcomes.** A permanent refusal of the recipient (5xx at `RCPT TO`) is a hard bounce. A permanent refusal of
   the message (5xx at `MAIL FROM` or after `DATA`) is a failure (`email.rejected-by-server`), not a bounce: it says
   nothing about the address. 4xx answers are retried, then `email.send-failed`. An unreachable server or a failed
   login is retried until it works, like an unreachable Gotenberg.
4. **Status after a hard bounce.** A later `delivered` or `soft-bounce` is recorded but does not hide the bounce; a
   complaint after delivery shows `complaint`.
5. **Flags per company, cleared by a person.** Flags live in the company that sent; clearing needs a reason and the
   `documents.write` scope. Agents may propose it but the design doc says it never auto-runs (the autonomy policy
   comes later).
6. **Queue source.** The queue was a fixed empty list. **Choice:** `IQueueSource` in `NewDay.Contracts`; modules
   register sources through `IHostedModule.AddServices`; titles are English until the queue has languages.
7. **TLS.** `Email:Smtp:Security` defaults to `StartTls` (required); only the local catcher runs with `None`.
8. **Message-ID.** `{message id}@{domain of Email:From}`, so a message sent twice after a crash has the same id.
9. **Language.** The PDF's language; no separate choice in the command.
10. **The daily limit (E47, E48)** (orchestrator, 2 Dec): handlers stay clock-free, so the limit lives in the worker,
    by the UTC day of its clock. `email.send` is never refused for it; held messages are sent from the next day and
    shown in the queue meanwhile.
11. **Person-only sending (E45)** as #273/#295: an actor of kind Agent is refused in the handler, whatever its scopes.
12. **Deferred mail (E51)** is given up by time (24 h after the request), not by count; the backoff cap is 15 min.
13. **Stuck mail (E53)** becomes a queue item after 30 minutes; it has no suggested command (resending would be stuck too).
14. **Line breaks in header fields (E57)** become spaces; nothing is refused for them.

Implementation choices (implementer, 1 Dec 2026):

10. **Requested by.** `email.requested` does not carry the actor (E1 pins the event), so `email.list` fills
    `requestedBy` from the audit record of the `email.send` command (the message id is the command id).
11. **Addresses are ASCII.** Letters in the address rules are ASCII letters; internationalized addresses (IDN
    domains, UTF-8 local parts) need SMTPUTF8 and punycode and come later.
12. **One SMTP connection per message**, closed after it: a refusal never leaves a half-finished transaction behind
    (E36) and nothing is pooled across tenants.
13. **Provider message id over SMTP** is the server's final answer to the message (e.g. `2.0.0 Ok: queued as …`),
    which names the server's queue id.
14. **Same status again (E24)** compares with the message's last recorded delivery status
    (`EmailMessageState.LastDeliveryStatus`), not with the shown status, so a `delivered` after a hard bounce is
    recorded once.
15. **Queue items** are read from the message read model (`email.messages`) of the company, at most 10,000 rows;
    an item's time is the row's last change.
