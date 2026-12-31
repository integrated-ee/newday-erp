# Modules.EInvoicing (`src/NewDay.Modules.EInvoicing`)

> Sends posted sales invoices and credit memos as e-invoices and receives e-invoices from vendors, in the formats and
> through the channels that localizations provide. The core is country-neutral: it holds an EN 16931 model
> (`EInvoice`), the EN 16931 business rules it checks itself (`EInvoiceRules`), the provider slots, the workers and the
> inbound record that a person turns into a purchase invoice. Formats (e-arve, Peppol BIS) and channels (the Estonian
> operator and its local fake) live in `Localization.EE` and `Localization.EU`. People send, assign, discard and
> book through the web; agents may propose a purchase invoice; two system workers send, receive and poll. Depends on
> Kernel, Host (the `e_invoicing` tables, content store), Modules.Finance, Sales, Purchasing, Documents (and its Inbox), Payments.

**Specs:** [slice-3/e-invoicing](../../specs/slice-3/e-invoicing.md) (N1–N123), [slice-4/inbound-channels](../../specs/slice-4/inbound-channels.md),
[slice-4/inbox-hand-on](../../specs/slice-4/inbox-hand-on.md), [slice-4/company-time-zone](../../specs/slice-4/company-time-zone.md),
[slice-4/seller-master-data](../../specs/slice-4/seller-master-data.md), [slice-4/period-close](../../specs/slice-4/period-close.md) (PC53–PC55; decisions 17 and 19, the open set, #773),
[documents-as-posted](../../specs/documents-as-posted.md), [issued-numbers-and-annex-warnings](../../specs/issued-numbers-and-annex-warnings.md) (IN26–IN28),
[standalone-credit-memos](../../specs/standalone-credit-memos.md) (SCM45), [annex-internal-pairs](../../specs/annex-internal-pairs.md) (decisions 3, 5),
[list-usability-2](../../specs/list-usability-2.md) (LV41, LV42), [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md) (decisions 1–14, ES1–ES29u, #84; decision 30, #339; decision 37, ES106–ES115, #84),
[invoice-logo-and-address](../../specs/invoice-logo-and-address.md) (decision A10, #503); e-invoice-channel-seams amendment of
23 Dec 2026 (decisions 50–56, ES160–ES174, the open deliveries, #1028).
**ADRs:** [0016](../../adr/0016-ui-texts-as-code-attributes.md) (error texts as attributes),
[0018](../../adr/0018-multi-key-sync-projections.md), [0028](../../adr/0028-provenance-envelope-and-activity-log.md),
[0045](../../adr/0045-state-aware-projection-keys.md) (state-aware keys of the open set, #773),
[0066](../../adr/0066-connected-channel-names-its-environment.md) (whose description of a channel counts, #84).
**Reference:** [commands and events](../reference/e-invoicing.md) (generated; the internal commands below are not listed there).

## Concepts

- **Setup**: per company, one channel, one format, `autoSend` and `receive` flags.
- **Outbound e-invoice**: one per sales document (`sales-invoice` or `sales-credit-memo`); a list of **attempts**,
  each `requested`, then `sent` or `failed`, then possibly `delivered` or `receiver-rejected`, or `unconfirmed` when no
  delivery report came within 7 days of its sending (#1028; a later report still makes it `delivered` or
  `receiver-rejected`). `refused` when an automatic send ended without an attempt and the document says why (see "When a
  document is not sent").
- **Open delivery**: the latest attempt of an e-invoice while it is `sent`, or `delivered` or `receiver-rejected` within
  30 days of its last report: what the delivery-status refresh asks the channel about (#1028, below).
- **Auto-send marker**: `e-invoice.auto-send-requested`, written in the posting's own commit when the setup the
  posting read had `autoSend` on. Only a marked posting is ever sent automatically.
- **Inbound e-invoice**: a received file, stored by SHA-256, parsed into typed fields only. Status `received`,
  `needs-attention` (EN 16931 problems), `unreadable`, `duplicate`, `discarded`, `converted` (booked as a purchase
  invoice).
- **Seller number**: the seller's identifier (registration, else VAT number, normalized) plus the invoice number
  (BT-1). One open inbound e-invoice holds it; a later file with the same seller number is a **duplicate**.
- **Poll lease**: a row per tenant, company and kind in `e_invoicing.poll_lease`, so one instance at a time polls a
  company's channel and no more often than the operator allows.
- **Environment** of a channel: `local` (a stand-in that delivers nothing), `test` (an operator's test service) or `live`.
- **Receiver register**: the operator's list of the registration numbers a channel reaches. The server keeps a copy, and
  automatic sending asks the copy, not the operator.
- **Connection**: a company's agreement with its channel's operator, for a channel that needs one (`Onboards`). A person
  asks for it or ends it; the operator's answer is recorded. It is no gate: sending and receiving never look at it.
- **Waiting send**: a send request or a marked posting that could not be handled now: its channel could not be reached,
  its receiver register was never read, or the document's PDF could not be made (#907). It has a row in
  `e_invoicing.send_wait` until it ends, at most about 24 hours. An automatic send can wait that long twice, first as a
  posting and then as a request.

## Streams and state

| Stream / row | Id pattern | State |
|---|---|---|
| Setup record | `e-invoicing.setup/{company}` | `EInvoicingSetup(Channel, Format, AutoSend, Receive, Version)` |
| Connection | `e-invoicing.connection/{company}:{channel}` | `EInvoiceConnectionState` (connected, send only, environment, the pending request and its `PendingSendOnly`, the operator's detail, last day to confirm, error) |
| Outbound | `e-invoicing.outbound/{company}:{documentType}:{escaped no}` | `OutboundEInvoiceState` (status, attempts, auto-send refusal problems, the model last requested), folded by `FoldOutbound` |
| Auto-send marker | `e-invoicing.auto-send/{company}:{documentType}:{escaped no}` | the `EInvoiceAutoSendRequested` event itself |
| Inbound | `e-invoicing.inbound/{company}:{inboundId}` | `InboundEInvoiceState` (status, received event, vendor, proposal, purchase invoice no., discard reason, `DuplicateOf`), folded by `FoldInbound` |
| By file hash | `e-invoicing.inbound-by-hash/{company}:{sha256}` | `InboundIndexRow`: the inbound that received this file (received or duplicate) |
| By seller number | `e-invoicing.inbound-by-number/{company}:{sha256(seller key + number)}` | `InboundIndexRow`: e-invoices that took the number (received or accepted duplicate, never a recorded duplicate) |
| By month | `e-invoicing.inbound-by-month/{company}:{yyyy-MM}` | `InboundMonthRow`: inbound ids by invoice issue date; read by nothing since #773 (the close warning read it), still registered, removal is a follow-up |
| Open set | `e-invoicing.inbound-open/{company}:{bucket}` | `InboundOpenRow`: the bucket's open inbound e-invoices (id, issue date, number), in ordinal order of the id; for the close warning (#773) |

The three index rows are synchronous projections (ADR 0018): two receives of one file or one seller number change
the same row and conflict like one stream.

**The open set (#773).** `e-invoicing.inbound-open` holds the inbound e-invoices that are open now and nothing else:
a parsed invoice, status neither `converted` nor `discarded`. A file that needs attention, a credit note and a recorded
duplicate are open, as the close warning has always counted them; an unreadable file never is. It is a synchronous
projection with ADR 0045's state-aware keys: the key function sees the inbound state before and after the event and
gives the bucket's key only when the e-invoice enters or leaves the set or its date or number changes (received or
recorded as a duplicate with a parsed invoice, discarded, reopened, converted), so discarding an unreadable file
writes no row. Accepting a duplicate, assigning a vendor and proposing lines are not folded at all: none of them changes
whether an e-invoice is open or its date and number (a duplicate is accepted only while it is a duplicate, which is
open exactly when the accepted e-invoice is, with the same received invoice). 16 buckets per company, as the
projects' close rows (period-close decision 19): the unsigned 64-bit FNV-1a hash of the id's "D" text modulo 16, two
digits `00` to `15`; changing it is a refold. The fold keeps each row as an immutable list in id order, so within a
plan an e-invoice entering or leaving costs a binary search and one insert or removal, not a copy of the row. Buckets
rather than one row because a discard or a reopen locks only its inbound e-invoice today and a receive only its file,
number and month rows, so one company row would make them wait for each other; each such command touches one
e-invoice, so the open set adds one name to its plan. Existing databases
build the rows on first use (the kernel folds a category that is not yet built); no migration. Read model `e-invoicing.inbound-order` (v3) orders inbound e-invoices by
received time and status for the inbound list. Read model `e-invoicing.open-deliveries` (v1) is the index of open deliveries
the status refresh reads (#1028, "Open deliveries" below).

## Commands

| Command | Who | What it does | Main refusals |
|---|---|---|---|
| `e-invoice.set-up` | anyone (reason required) | Saves the setup; same values: no-op. | `e-invoice.channel-unknown`, `e-invoice.format-unknown`, `e-invoice.format-not-supported` (channel does not carry the format) |
| `e-invoice.connect-channel`, `e-invoice.disconnect-channel` | a signed-in person (`[RequiresSignedInPerson]`), reason; `setup.admin` | Record a request to the operator of the setup's channel; see "Connecting a company". | `e-invoice.needs-person`, `e-invoice.not-set-up`, `e-invoice.channel-unknown`, `e-invoice.connection-not-needed`, `e-invoice.connection-pending` |
| `e-invoice.record-connection-result` | internal, outbound worker | Records the operator's answer, or that the request was given up. | `e-invoice.connection-not-pending` |
| `e-invoice.send` | anyone; the outbound worker for auto-send | Builds the EN 16931 model from the posted document **as issued** (`documents.document-issued` seller and tax texts, else the current seller), runs `EInvoiceRules.Check` and the format's `Validate`, and emits `e-invoice.send-requested` (attempt n+1, channel, format, reason, model, the company's time zone). A resend needs a reason. When nobody knows the buyer's country, a person gets the warning `e-invoice.buyer-country-missing` (field `documentNo`) and an agent or a plugin is refused. | `e-invoice.unknown-document-type`, `e-invoice.not-set-up`, `e-invoice.credit-memo-not-issued`, `e-invoice.internal-correction-marked`, `e-invoice.unknown-document`, `e-invoice.issued-elsewhere`, `e-invoice.send-pending`, `e-invoice.reason-required`, `e-invoice.business-rule` (one per broken rule id, e.g. `BR-CO-15`), last `e-invoice.needs-person` (buyer's country unknown, not a person) |
| `e-invoice.record-sent` | internal, outbound worker | Records the channel's acceptance (hash, size, file name, message id, already sent, the channel's environment, what the operator said). | `e-invoice.attempt-not-pending` |
| `e-invoice.record-send-failure` | internal | Records a failed attempt (code, message, field, rule). | `e-invoice.attempt-not-pending` |
| `e-invoice.record-auto-send-refusal` | internal | Records why a marked posting was not sent automatically (status `refused`): the broken rules, or one problem from the table below. | `e-invoice.send-pending` if an attempt exists |
| `e-invoice.record-delivery-status` | internal | `delivered` or `receiver-rejected` for a sent attempt, also one marked `unconfirmed` (the report clears its error); same status and detail, or the same status without a detail when the attempt shows no earlier report's: no-op. | `e-invoice.attempt-not-sent` |
| `e-invoice.record-delivery-unconfirmed` | internal, outbound worker (#1028) | Marks the latest attempt, sent without a report, `unconfirmed` (event `e-invoice.delivery-unconfirmed`, attempt and days); the attempt's error `e-invoice.delivery-unconfirmed` says to ask the customer and to send it again with a reason if it did not arrive. Marked already: no-op. | `e-invoice.attempt-not-awaiting-report` (field `attempt`: not the latest attempt, or not `sent`) |
| `e-invoice.receive` | internal, inbound worker or inbox hand-on | Records a received file. Invoice notes are dropped (design rule 7). Computes problems and per-line suggested tax categories. A hand-on from the inbox uses channel `inbox`, the item's id as message id and a derived inbound id, and completes the inbox item in the same commit; an item whose sender is not authenticated gets no vendor and a `e-invoice.sender-not-authenticated` problem. | `e-invoice.field-invalid`, `e-invoice.inbound-exists`, `e-invoice.duplicate-file`, `e-invoice.duplicate-number`, `e-invoice.vendor-not-found`, `e-invoice.vendor-mismatch`, `e-invoice.sender-not-authenticated`, inbox hand-on mismatches |
| `e-invoice.record-duplicate` | internal | Records a file whose seller number another open inbound holds, status `duplicate`, `DuplicateOf` = the holder. | `e-invoice.not-a-duplicate`, `e-invoice.duplicate-file`, `e-invoice.inbound-exists` |
| `e-invoice.accept-duplicate` | person, reason | The duplicate becomes received and takes the seller number. | `e-invoice.needs-person`, `e-invoice.not-a-duplicate`, `e-invoice.duplicate-number` (holder still open: discard it first) |
| `e-invoice.assign-vendor` | person | Names the vendor. | `e-invoice.needs-person`, `e-invoice.inbound-closed`, `e-invoice.vendor-not-found`, `e-invoice.vendor-mismatch` (an identifier both have differs) |
| `e-invoice.propose-purchase-invoice` | anyone (agents too) | An account and tax category per received line, each line exactly once. | `e-invoice.proposal-lines-invalid`, account and tax category codes, `e-invoice.inbound-unreadable` |
| `e-invoice.discard-inbound` | person, reason | Sets it aside; it lets its seller number go. Compensated by reopen. | `e-invoice.inbound-closed` |
| `e-invoice.reopen-inbound` | person, reason | Back to its received status (or `duplicate`). | `e-invoice.not-discarded`, `e-invoice.duplicate-number` (the number was taken meanwhile) |

Nothing here posts to the ledger. A purchase invoice that books an inbound e-invoice is `purchase.post-invoice` with
`inboundEInvoiceId`, checked by hooks (below).

**Hooks on other modules' commands**

| Hook | On | Effect |
|---|---|---|
| `PurchaseInvoiceValidator` | `purchase.post-invoice` with `inboundEInvoiceId` | Only a person; the inbound exists, is open, not a duplicate, readable and an invoice (not a credit note); the vendor is the assigned one or agrees with the seller's identifiers; `vendorInvoiceNo` equals BT-1; currency equals BT-5. Codes `e-invoice.inbound-*`. |
| `PurchaseInvoiceContributor` | `purchase.post-invoice` | Refuses when the posted total is not BT-112 (`e-invoice.inbound-total-mismatch`); otherwise emits `e-invoice.inbound-converted` in the same commit. |
| `InvoiceAutoSendContributor`, `CreditMemoAutoSendContributor` | `sales.post-invoice`, `sales.post-credit-memo` | Emits the auto-send marker when the setup has `autoSend` and the document has no issued number. `sales.post-standalone-credit-memo` has no contributor. |
| `InternalCorrectionValidator` | `sales.mark-internal-correction` | Refused (`e-invoice.internal-correction-e-invoiced`) when the invoice or the credit memo has an attempt that did not fail. |

### When a document is not sent

| Case | Manual `e-invoice.send` | Automatic send |
|---|---|---|
| Standalone sales credit memo (no invoice in New Day) | refused `e-invoice.credit-memo-not-issued` | never marked; the worker ignores it |
| Document with an issued number (issued elsewhere) | refused `e-invoice.issued-elsewhere` | never marked |
| Invoice or credit memo of a pair marked an internal correction | refused `e-invoice.internal-correction-marked` | the worker's send is refused; nothing recorded |
| Any other refusal of `e-invoice.send`, also one by another module's validator | refused with that code | refusal recorded with that code |
| Posting without the marker (setup absent or `autoSend` off when it posted) | allowed | ignored, whatever the setup says now |
| Buyer not a receiver on the channel | allowed (the channel decides) | nothing recorded (`NotAReceiver`) |
| Buyer's country unknown: the posted customer has no country of two capital letters and the VAT number no prefix | a person is warned and sends; an agent or a plugin is refused `e-invoice.needs-person` | channel with a receiver register: refusal `e-invoice.buyer-country-missing` when the copy has the number, nothing recorded when it has not; other channels: sent |
| The channel's receiver register was never read | not asked | waits; after 24 hours refusal `e-invoice.receiver-check-unavailable` |
| The channel cannot be reached | the request waits; after 24 hours the attempt fails, `e-invoice.channel-unavailable` | channel without a register: waits, then the same refusal as above |
| No connection to the channel on this server | the attempt fails at once, `e-invoice.channel-unavailable` | refusal `e-invoice.channel-unavailable` |
| It waited, and the channel has another environment now (`test` became `live`, for example) | the attempt fails without a call, `e-invoice.channel-unavailable` | refusal `e-invoice.channel-unavailable`, without a call |
| The channel answered, and that could not be recorded | tried again under the same key until it is recorded; never given up | (an automatic send is a request by then) |
| The document's PDF could not be made (#907) | the request waits and the PDF is asked for again; after 24 hours the attempt fails, `e-invoice.pdf-required`, "not sent" (or "not known whether it arrived" after a try that may have reached the channel) | (an automatic send is a request by then) |
| The document's PDF is not there yet, for example because the renderer cannot be reached (#907, #971) | the request waits in a row from its first delivery and is looked for again within seconds; nothing is asked for; after 24 hours the attempt fails, `e-invoice.pdf-required`, as above | (an automatic send is a request by then) |
| It keeps failing for another reason (5 tries; a failure of the moment, such as a database that is away, is none, #1061) | the attempt fails, `e-invoice.channel-rejected` | refusal `e-invoice.channel-rejected` |
| Model breaks an EN 16931 or format rule, or the format is no longer installed | refused `e-invoice.business-rule`, `e-invoice.format-unknown` | refusal recorded, status `refused` |
| An attempt is pending | refused `e-invoice.send-pending` | ignored (an outbound state exists) |
| Sent before | needs a reason | ignored |

## Events

| Event | Consumers |
|---|---|
| `e-invoice.send-requested` | outbound worker (serialize, store, attach PDF, call the channel). Since #925 it records the environment the channel's module names (`Environment`; null on older requests) |
| `e-invoice.channel-connect-requested`, `e-invoice.channel-disconnect-requested` | outbound worker (asks the operator); connection state |
| `e-invoice.channel-connected`, `e-invoice.channel-disconnected`, `e-invoice.channel-connection-failed` | connection state |
| `sales.invoice-posted`, `sales.credit-memo-posted` (Sales) | outbound worker: auto-send when marked |
| `e-invoice.received`, `e-invoice.duplicate-received` | hash, number and month rows; the open set (with a parsed invoice); inbound order read model |
| `e-invoice.duplicate-accepted` | number row (names the row key it takes); not folded into the open set (an e-invoice with a parsed invoice is open before and after, one without is open neither time) |
| `e-invoice.inbound-discarded`, `e-invoice.inbound-reopened` | inbound state; the open set (it leaves, it comes back) |
| `e-invoice.inbound-converted` | inbound state; it leaves the open set, so the close warning stops listing it |
| `e-invoice.sent`, `e-invoice.delivery-status-recorded`, `e-invoice.delivery-unconfirmed`, `e-invoice.send-requested`, `e-invoice.send-failed` | outbound state; the open deliveries read model (#1028): a sending opens its `s|` row, a report of its attempt, a new request, a failure or the marking closes it, and each report adds a `c|` row |
| others | this module's folds and read models only |

## Read side

| Name | Kind | Shows |
|---|---|---|
| `inbound-e-invoice` | record | Received e-invoice with history and attachments; actions: create purchase invoice (prefilled vendor, number, dates, currency, lines), assign vendor, propose, discard (while not converted), reopen (when discarded), receive duplicate anyway (when duplicate). |
| `e-invoice.inbound-list` | query + grid view | Newest or oldest received first, filter by status; from the `e-invoicing.inbound-order` read model, status checked on each row. |
| `outbound-e-invoice` | record | Attempts and status with history. An attempt shows the environment it was asked in from its request on, so also while it is pending and after it failed, and then the one it was sent in (ES7a, #971); one recorded before #84 has none. `alreadySent` and `detail` say that the operator already had the message, and what it said (decision 29, below). Status `unconfirmed` reads "Delivery not confirmed" ("Kohaletoimetamine kinnitamata"), with the attempt's error as the error (#1028). |
| `e-invoice.outbound-list` | query | Outbound e-invoices of the company (in-memory filter over at most 5000 states). |
| `e-invoice.channel-status` | query + page view `e-invoice.channel` (`/setup/e-invoicing`, `setup.admin`) | One row for the channel of the company's setup, none without a setup (ES91, ES93): environment, connection, whether the confirmation is missing after its last day (ES59), whether the channel can receive and reports deliveries, how its receiver register's copy stands and whether the company is in it, and how many documents wait, since when and why. A waiting connection request is not counted. The operator's texts are untrusted, so an agent does not get them (ES92). The members about the mailbox are null until it is built. |
| Sales record extensions | `sales-invoice`, `sales-credit-memo` | Related list "E-invoice" and a "Send e-invoice" action (for a credit memo only when it credits an invoice). |

**Record existence probe (#745).** `inbound-e-invoice` says `GuidIds`: its read parses the id as a GUID and keys it in
"D" format, so the kernel's key-form probe (provenance sources, the activity log's record filter) finds the record by
any spelling of the GUID, from one state row, never running the full read.

## Extension points

Declared extension point `e-invoicing.format` (for the System and modules page). Provider slots, all chained:

| Slot | Request → answer | Default | Filled by |
|---|---|---|---|
| `e-invoicing.providers` | → `EInvoiceProviderSet` (formats, channel descriptions) | empty | `EInvoiceProviders.Register` from any `IEInvoiceProviderSource` module: `Localization.EE` (format e-arve, channel `ee-operator`), `Localization.EU` (format Peppol BIS Billing 3.0, no channel); a later module's description of a channel replaces an earlier one with the same code (ADR 0066, below) |
| `e-invoicing.vat-code` | tax category, treatment, rate → UNCL5305 code and VATEX reason | S/Z by rate, AE, Z, E, O | `Localization.EE` (K, G, AE with VATEX codes) |
| `e-invoicing.electronic-address` | country, registration, VAT number → electronic address | none | `Localization.EE` |
| `e-invoicing.purchase-tax-category` | received VAT code and rate → tax category suggestion | none | `Localization.EE` |

A format implements `IEInvoiceFormat` (recognize, validate, serialize, parse); a channel's I/O implements
`IEInvoiceChannel` (send, delivery status, receiver check, fetch) and is registered in DI by the host. The module is
also an `IInboundClassifierSource`: each installed format classifies inbox files as kind `e-invoice`.

A format whose schema takes only so many characters in a text field cuts the text with `EInvoiceText.Cut(text, length)`
(spec e-invoice-channel-seams decision 32, #900). It returns the first `length` UTF-16 characters. A character of two
halves (a surrogate pair) that the cut would split is left out whole, so the result may be one character shorter. Only the
file is cut: the model, the event and the printed document keep the full text. `EInvoiceCause` cuts what it keeps the same
way.

What a channel can say about itself, all with a default, so a channel written before #84 needs no change:

| Member | Default | Use |
|---|---|---|
| `IEInvoiceChannel.Environment` | `local` | see "Channels" below; fixed while the server runs |
| `IEInvoiceChannel.ReportsStatus` | true | shown in `e-invoice.channel-status`; the refresh does not read it yet (ES60, next increment of #84) |
| `IEInvoiceOnboarding` (a second interface on the channel) | not implemented | `ConnectAsync`, `DisconnectAsync`: see "Connecting a company"; the channel's description says `Onboards` |
| `IEInvoiceChannel.DocumentId(request)` | null | the document's id in the file (decision 27, below) |
| `IEInvoiceReceiverRegister` (a second interface on the channel) | not implemented | `ListReceiversAsync`: every number the channel reaches; `NumberOf(buyer)`: the number the list would have for this buyer, or null when the register cannot reach the buyer (pure) |

A channel's module describes it with `EInvoiceChannelInfo`, whose `Environment` is required and has no default (#971): a
request records it and is sent only there, so a module has to say it and cannot have a channel taken for a `local` one by
leaving it out.

**Whose description counts ([ADR 0066](../../adr/0066-connected-channel-names-its-environment.md)).** Each code is in the set
once, where it was described first, as it was described last, for handlers and workers alike. So a module that connects a channel
a localization already describes can name its environment. The workers read the descriptions when the server's services are first
used, so the module may learn the environment in its own `AddServices`; after that its descriptions do not change. How a
hoster's module does it is in [Server](Server.md).

**The document's id and the test mark (decisions 27 and 28, ES61 to ES63, ES65).** Right before the file of an attempt is written,
the worker asks the channel for an id (`DocumentId`: the account, kind, type, number and attempt) and gives it to the format in
`EInvoiceSerializeContext.DocumentId`, with `Test`: true for a channel in `test`, false for `live`, null for `local`. A format
writes them where it has a place: e-arve does, Peppol does not. The stored file is what every later delivery of the attempt sends,
so the channel is not asked again and its id stays; the next attempt asks anew. A channel that needs the id when it sends reads it
from the file.

- *Note on decision 27:* a blank id counts as none. An id the format cannot write, for example one with a control character in XML,
  is the channel's error, as is an exception from `DocumentId`: nothing is sent, and after `EInvoicing:MaxAttempts` tries the
  attempt fails with `e-invoice.channel-rejected`. It never holds up the log, not even when the exception looks like one of our own
  database. Only `EInvoiceChannelUnavailableException` waits, as for a send. The channel keeps
  to the format's length limit itself: nothing here checks or cuts an id.

**"The operator already had it" (decision 29, ES64, ES64a).** It normally follows a crash, but it can also mean that another system
sent the same number, and then the customer never got this invoice. `EInvoiceSendResult.AlreadySent` and `Detail`, the operator's
own words, are kept in `e-invoice.sent` and with the attempt. The words are text from outside: cleaned and cut like a delivery
detail (`EInvoiceCause.Part`), marked untrusted, and shown as plain text. The web warns ([Web](Web.md)). Notes on the decision:

- The warning is on the page of the sales invoice or credit memo and on the `outbound-e-invoice` record.
- With several attempts, the latest one that was sent decides; a failed or pending one after it changes nothing.
- The detail of a later delivery report replaces the operator's words, and a report without one leaves them (the state keeps them
  apart in `SendDetail`, so an earlier report's detail never stays beside a later status). `AlreadySent` stays in any case.
- What an operator says on an ordinary acceptance is kept too, without a warning. It is not shown as the record's error,
  unless the receiver rejected the e-invoice.
- Attempts sent before this change show no mark until the projections are rebuilt, although their events have it.

A channel throws `EInvoiceChannelUnavailableException` when it cannot be reached (nothing is recorded, the call is
repeated) and `EInvoiceChannelRefusedException` with the operator's code and text when the operator answered no. Their
messages are kept, shown and logged, so they hold no credentials, headers or addresses with a query. That of an
`EInvoiceChannelUnavailableException` holds nothing of the invoice either, because its first line is logged.

**What a channel owes.** When the worker does not know what became of a message, it sends the same one again under the same
key. So that the buyer gets it once,

- the channel recognises a message key that comes again and answers "already sent", also when the second call begins before
  the first one has ended: a call the worker stopped waiting for may still go on, and a server that lost its lease during a
  call has another one beside it;
- it recognises the key for at least as long as a request can be tried again: 24 hours after the first failure and then
  until the next try, which comes only when a server runs, so after a week for one that was off for a week. An operator that
  forgets keys sooner has to be asked for the document before it is sent again;
- when an operator refuses a message as a duplicate of the one with the same key, that is "already sent", not a refusal;
- each call to the operator has a time limit of the channel's own, well under the worker's, and heeds the cancellation. When
  that limit passes, the channel throws `EInvoiceChannelUnavailableException`; a library's own exception would count as an
  unexpected error, and after five of those sending is given up.

## Workers and integrations

Hosted by `EInvoicingServer` only with a PostgreSQL kernel.

| Worker | Trigger and schedule | Notes |
|---|---|---|
| Outbound send loop (`EInvoicingWorker`, subscriber `e-invoicing.send`, actor `e-invoicing.send`) | Event subscriber under a subscriber lease (`SubscriberLease.RunWhileHeldAsync`); interval `EInvoicing:SubscriberInterval` (default 2 s, at most a day) | Asks before every call whether this instance still has the lease; when it does not, the loop and the rounds stop until it has it again (below). Handles `e-invoice.send-requested` and marked sales postings, for the tenant of the command that made the event (`PostgresKernel.FindTenantAsync`: a stored command that this version cannot restore holds up nothing, and an event whose command is not in the database is left out with a warning, 4925, #998). Command ids and the channel's message key are derived from the triggering event, so a redelivery is a retry; the same request serializes to the same bytes (file date = request commit instant in the recorded time zone). What cannot be sent now waits in a table and the log goes on (below). Any other failure is redelivered with backoff; after `EInvoicing:MaxAttempts` (default 5) a request is recorded failed and a marked posting refused. A send whose PDF is not there yet waits in a row from its first delivery and is tried again within seconds (below). Each time it gets the lease it first delivers what the log has, then gives a pending request without a row one again (#925, below). |
| Rounds through the waiting sends (the same worker, under the same lease) | At the start, then a minute after the last round ended, by the server's clock (`TimeProvider`), looked at every second. In between, a short round as soon as the short wait of a send whose PDF is not there yet is over (`EInvoicePdfWaits`, by the time that really passes) | `EInvoiceDeliveries.RetryDueAsync` for every tenant with a waiting send, the one due longest first; the short round (`RetryPdfWaitsAsync`) tries only those rows, and only when they are due. Follows events, so like the send loop it is not held back by `TenancyGuard` and goes on for an archived company. |
| Poll loop | `PeriodicTimer`, `EInvoicing:PollInterval` (default 10 min, at least 2 min, at most a day: with a longer one the server does not start, #951) over every tenant (from the host's `TenancyGuard`: none while the one-tenant-per-database check fails, #449) and every company with a setup that is not archived | First the receiver registers that are due (`EInvoiceRegisterSync`), then the inbound poll (`EInvoiceInboundWorker`, actor `e-invoicing.receive`) for setups with `receive` and the delivery-status refresh for all. A failure of one register or company stops neither the other step nor the others. |
| Inbound poll | Lease kind `inbound`: one instance per company, at most once per 2 min, lease 5 min renewed before each message | Stores file and PDF first, parses (a format that throws makes it `unreadable`), matches a vendor by registration then VAT number (never by name, only when unique and not contradicted), runs `e-invoice.receive`; a refused duplicate number becomes `e-invoice.record-duplicate`. A message already recorded is skipped (the channel has no "mark as read"). |
| Delivery-status refresh | Lease kind `delivery-status`, interval max(poll interval / 2, 2 min) | Reads only the open deliveries and the states of those that are due, less often as they age; marks a sending without a report `unconfirmed` after 7 days ("Open deliveries" below, #1028). Takes the lease only when something can be asked; renews it before each question and after each answer, and drops an answer if the lease was lost. |
| Inbox hand-on (`EInvoiceInboxWorker`, subscriber `e-invoicing.inbox`, actor `e-invoicing.inbox`) | Inbox items of kind `e-invoice` (when the Inbox module is installed); under a lease of its own | Parses the item and runs `e-invoice.receive` on channel `inbox`. Asks before the command, or the refusal of an item, whether this instance still has the lease (#906). |

**Tables.** The module's tables are the host's (schema `e_invoicing`, no kernel migration, no business data).
`EInvoicePollLeaseSchema.MigrateAsync` creates them at host start or in the deployment migration, on a new database and on
one in use.

| Table | Key | Store |
|---|---|---|
| `poll_lease` | tenant, company, kind | `PostgresEInvoicePollLeases`: grants with one `INSERT … ON CONFLICT DO UPDATE`, using the database clock |
| `receiver` | channel, environment, registration number | `PostgresEInvoiceReceiverStore`: the copy of each receiver register. No tenant: the list is the operator's and the same for everybody |
| `receiver_sync` | channel, environment | the same store: last success, last attempt, number of receivers, last error |
| `send_wait` | tenant, stream, version (the event) | `PostgresEInvoiceWaitStore`: first failure, next try, number of failures, last cause, the channel's environment when the row was made, and whether the channel has answered already |

`InMemoryEInvoicePollLeases`, `InMemoryEInvoiceReceiverStore` and `InMemoryEInvoiceWaitStore` serve single-process tests.

**Channels and their local fakes.** `LocalOperatorChannel` (`Localization.EE`, code `ee-operator`, environment `local`)
keeps the numbers it knows as receivers and one in-memory mailbox per tenant and registry code; the same message key twice
answers "already sent". It is no `IEInvoiceReceiverRegister`, so it is asked about each buyer. `NewDay.Server` registers it
in Development unless `EInvoicing:UseLocalOperator=false`, and elsewhere only with `EInvoicing:UseLocalOperator=true` (set
by `aspire run`), with the demo company and customers as receivers. No real operator connection exists.

**Close blockers.** `EInvoicingCloseBlockers` fills `PeriodSlots.CloseBlockers`: each inbound e-invoice issued in the
period that is neither converted nor discarded gives a **warning** `e-invoice.not-posted` (args `inboundId`, `number`,
`date`; suggestion `purchase.post-invoice`), in ordinal order of the id. The period still closes. Since #773 it reads
the company's 16 `e-invoicing.inbound-open` rows and no inbound stream, so converted and discarded e-invoices cost the
close nothing; the rows are in the close's read set, so an e-invoice that enters or leaves the set while the close is
decided makes it rerun.

## Channels: environments, receiver registers and sends that wait (#84)

Spec [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md), decisions 1–14.

**Environment.** `e-invoice.sent` and the attempt keep the channel's environment, so an e-invoice that a test service
accepted never looks like one the buyer got. The delivery status is asked only for attempts of the channel's own environment
(one without counts as `local`). A message received through a `test` channel is stored under `test:{id}`, and its command and
inbound ids are derived from that, so it never hides a live message with the same id.

**A row that waits belongs to the environment it was made for.** When the channel has another one now, the row ends without a
call and the document names both.

**A request says which environment it was asked in** (decision 11, ES29w, #925). `e-invoice.send` records in
`e-invoice.send-requested` the environment that the channel's module names (`EInvoiceChannelInfo.Environment`), also in a
simulation and for an automatic send. The request goes by it from its first try on, and is sent in it (#971): a row made for
it keeps that one, never the one the channel has at that moment. Only an older request, which says none, goes by its row's. A request of another environment ends as a row of another one does, also when it was never
tried (ES29w4).

A request from before #925 says no environment, and nothing says where it was meant to go. When it has no row, it is not sent by
itself. It becomes `e-invoice.send-failed` with `e-invoice.channel-unavailable`, whether the log delivers it or the send loop
finds it at its start. The text says that the environment was not recorded and that it is not known whether the e-invoice
arrived. A person asks the operator or the buyer and sends again with a reason. One that has a row goes by the row (ES29w5).

An automatic send that was not requested yet still says no environment, so **no e-invoice may be pending when a database moves
to another server** ([infra/README](../../../infra/README.md), "Bring a database in from elsewhere").

**Start guard.** `EInvoicingWorker.StartingAsync` runs before every worker and the web server and calls no channel. The
start fails with an `InvalidOperationException` that names the cause when

- a channel names an environment other than the three;
- a channel is `live` and `EInvoicing:AllowLive` is not true, or the host environment is Development or Testing, whatever
  the setting says (`EInvoiceLiveGuard`);
- the channel's module names another environment than its connection (ES29w9, #925): every request would be recorded for one
  and offered to the other, so none would be sent. The message names the channel and both environments. A connection whose
  code no installed module describes is not compared;
- two connections have the same channel code;
- `EInvoicing:RegisterSyncAt` is no time of day or `EInvoicing:SmallestRegister` no whole number.

**Required channels** (decision 37). `EInvoiceRequiredChannels` reads `EInvoicing:RequiredChannels`, channel codes separated by
commas, and has the two checks that [Server](Server.md) (*A server with modules of your own*) runs. `CheckBuild`, in `migrate`
before the database is contacted: a module names every code in `IEInvoiceChannelModule.ConnectsChannels`. `CheckStart`, when
the server is built and so before the start guard: every code has a registered connection that counts, never a `local` one and
with `EInvoicing:AllowLive` only a `live` one. Both throw an `InvalidOperationException` that names the setting and the missing
codes. The setting must be given to the server **and** to the migration job; without it nothing is checked.

**Receiver register.** `EInvoiceRegisterSync` replaces the copy of a channel's list in one transaction, or leaves it as it is
and records a failed sync: the operator cannot be reached, does not send the list within 10 minutes or says no, the listing
throws anything else (`e-invoice.channel-rejected`), the list is empty (`e-invoice.register-empty`, whatever the settings
say), it has less than half of a copy of 1,000 or more numbers (`e-invoice.register-incomplete`), or it cannot be stored or
has more than 2,000,000 entries (`e-invoice.register-not-stored`). The whole list is held in memory while it is taken over,
about 250 MB for that many. An entry of more than 50 characters, the longest number a customer can have, is left out, and so
is one with a NUL character. `EInvoicing:SmallestRegister` accepts a list that really halved: one with at least that many
numbers. A copy belongs to a channel and an environment, so a test list never counts for a live channel.

The poll cycle syncs the channels that a company's setup names and that have a register; an archived company does not count.
Until the first success a sync is due in every cycle, but only 15 minutes after a list that could not be stored; then once a
day at `EInvoicing:RegisterSyncAt` (UTC, default 00:30), and one hour after a failure. A clock that was set back does not put
a sync off. An advisory lock per channel and environment (`SubscriberLease.TryAcquireAsync`) keeps two instances from
fetching one list at the same time.

**Automatic send on a channel with a register.** The copy decides; the operator is not asked. In this order: a document that
already has an attempt or a refusal is done; without a connection to the channel it is refused; `NumberOf(buyer)` gives the
number to look for (none: not a receiver); without a successful sync the posting waits; a number that is not in the copy is
no receiver; a listed buyer whose country nobody knows is refused, because the number may belong to a company in another
country; else `e-invoice.send` runs. The country is known (`EInvoiceBuilder.KnownBuyerCountry`) when the posted customer has
a country of two capital letters, or else a VAT number with a country prefix. The buyer's address in the e-invoice has that
country, or the company's own when it is unknown.

**Sends that wait.** `EInvoiceDeliveries` handles the subscriber's events. In these cases the event gets a row in
`send_wait` and counts as delivered, so one document does not hold up the others:

- the channel cannot be reached or is paused;
- its register was never read;
- the document's PDF could not be made, or is not there yet (below).

- A row is tried again 1, 2, 4, 8 and then every 15 minutes after a failure. The rounds and the event log take turns
  event by event, never both at once.
- An unreachable answer pauses the channel for a minute (`EInvoiceCallPause`, in memory, per channel) and ends the round for
  the rows of that channel; the rows of other channels go on. An outage costs one call a minute, however many documents
  wait. The pause is asked right before the call, so what needs no call still ends.
- A send, a receiver check or a question about a delivery that has no answer after 3 minutes
  (`EInvoiceWorkerOptions.CallTimeout`) counts as unreachable, whether or not the connector heeds the cancellation. Sends go
  one after the other over all channels, so an operator that hangs holds the others up for 3 minutes, and then its pause
  leaves them at least one.
- A row that has waited 24 hours is given up at its next failure, unless that is one of the moment that is ours (`EInvoiceRetries.IsOfTheMoment`), also when its channel is paused: a
  request as `e-invoice.channel-unavailable`, with a text that says it is not known whether the e-invoice arrived, so a
  resend needs a reason; a posting as `e-invoice.receiver-check-unavailable`.
- **Once the channel has answered,** yes or no, its row is never given up, whatever fails afterwards: storing the answer, the
  next try, or the operator for longer than a day. The same message goes again under the same key until the answer is
  recorded. The row says so (`answered`), so a restart does not forget it, and only the rounds try it.
- **A failure of the moment is no try** (`SubscriberFailures.Passes`, [Host](Host.md), #1061): the event comes again from the log,
  without a row, since a row needs the same database; a row moves to its next pause, and its 24 hours stay. What the channel's
  call throws is always a try, also a time limit of the connector's own (`EInvoiceCallFailedException`): it says nothing about our
  database, and waiting for one operator would hold up the sends of every tenant (WL38).
- An event that the log delivers again leaves its row as it is. A row whose event is not in the log is removed after 24 hours
  with an Error in the log (4917), for there is no document to show it on. When the log cannot be read, every row stays.
- A clock that was set back holds nothing up: a next try more than 30 minutes ahead is due, and a pause or a first failure
  that lies ahead counts from now.

**No e-invoice without its PDF** (spec e-invoice-channel-seams decisions 13 and 14a, ES29v–ES29v10, #907; N28 and ES29a changed with it). When
the worker attaches PDFs (`EInvoiceWorkerOptions.AttachPdf`), a request is sent only with the PDF of the document's latest
rendered version. That holds also when making a newer version failed. When there is no rendered version, the worker reads
the document's render state:

- **Its rendering failed.** The worker asks for the PDF again with `documents.request-render`, as its own actor, unless a
  request is open already. Then it throws `EInvoicePdfMissingException` with the reason, and the request waits in a row
  like one whose channel cannot be reached.
  - The command id comes from the version of the render state, so two servers that find the same failure ask once.
  - A refusal other than `document.render-pending` is logged (4920), and the next try asks again.
  - Nothing is called and no pause starts. The round goes on with the other rows.
- **It was asked for and nothing is made yet.** The same exception with `Asked`. The row waits on and keeps the reason the
  PDF failed with.
- **It is not there yet:** never rendered nor asked for, or rendered and not in the content store. The worker throws
  `EInvoicePdfNotReadyException`, and the request waits in a row from its first delivery, due at once, so the log goes on
  (ES29a, ES29a4, ES29v9; the review of #971 dropped the 30 deliveries of 22 Dec, which held the log up for some 25 minutes
  per invoice). Its 24 hours count from there. The row's reason only says that the PDF was not made, for nothing recorded
  why: a renderer that cannot be reached, for example. The worker asks for nothing then. The documents module is still
  trying, and a second request would make a second version.
  - Between the rounds the server looks again after 2, 4, 8, 16 and 32 seconds and then every minute (`EInvoicePdfWaits`,
    ES29a1, ES29a5), so a PDF that is a few seconds late is sent a few seconds late. The short waits are kept in memory per
    tenant, stream and version, and go by the time that really passes (`TimeProvider.System`), not the server's clock. They
    only bring forward the try of a row that is due by its own rule, never one that waits for its channel (ES29a2). A restart
    loses them and nothing else; the next round tries the row (ES29a3).

These waits count towards no limit of tries (`EInvoiceRetries` counts only unexpected failures), and a PDF that is not there
never makes a request fail before its 24 hours. Each try that finds a failed rendering asks again, so the documents module,
which gives a rendering only a few tries, tries again at every pause.

The try that gives up (24 hours) asks for nothing. A PDF made after it would sit on a document that says not sent. It
records `e-invoice.send-failed` with `e-invoice.pdf-required`, with the last reason, or that the PDF was not made when
nothing said why (ES29v10). The text says that the e-invoice was not sent only when no try of it can have reached the
channel: the attempt's file is pinned in the content store before its first call, and there is no pin. With a pin it says
that it is not known whether the e-invoice arrived (ES29v11, ES29v12, #971): a try whose answer was lost before the PDF left
the content store, or a try by an earlier version, which sent without the PDF. A row that got its PDF and then finds the
channel unreachable ends as decision 12 says. A person can send again with a reason.

**One instance sends.** The lease is a lock of a database connection, so it is gone when that connection is cut, by a network
fault or a failover, and another instance can take it. The worker asks over that connection before every call and in every
round of the loop and of the waiting sends, also when there is nothing to send (#906). When the lease is gone it stops both,
logs a warning (4918), and goes on once it has the lease again. A call that was under way when the connection was cut ends and
is recorded. Two instances can therefore have the same message in a call at one time, and the channel recognises the key.
When a machine or the network fails without closing the connection, PostgreSQL ends its session after about a minute, and
nobody sends until then.

**A pending request without a row gets one again** (decision 11a, ES29w1–ES29w9, #925). The log has passed the event of a
waiting send, so its row is all that leads to it. A row can be lost with its table, or was never written because an older
version ran for a while. So each time the send loop starts, that is when an instance gets the subscriber's lease,
`EInvoiceDeliveries.RecoverAsync` goes through the tenant's pending requests. It waits until the log has delivered what it had
at that moment, so a request the log has yet to come to is not taken for one that lost its row; a round follows at once. The
loop knows this when a poll finds nothing after every event the log had could be delivered
(`EventSubscriber.WaitUntilDeliverableAsync`, which it waits for the first time a poll finds nothing).

- It lists every outbound record whose latest attempt is `requested`, page by page to the end, keeping only the stream and
  the attempt of each (`EInvoiceStates.KeepAsync`), and reads that attempt's `e-invoice.send-requested` from the log. It still
  reads every outbound record; an index of the pending ones is #982.
- A request that has a row keeps it as it is, so starting again does not start the 24 hours again (ES29w3).
- One without a row gets the row of a first failure, due at once, under the request's own key, with the environment it was
  asked in. The round right after sends it, and the operator recognises the key (ES29w1). When its attempt is pinned, so that
  a try may have reached the channel, the row's 24 hours count from the request, not from now: no try comes later than one of
  a row that was never lost, which keeps within what a channel promises about keys (`IEInvoiceChannel`). Found 23 hours after
  the request, it is tried for an hour and then fails, and the text says that it is not known whether it arrived (ES29w1c).
  Without a pin they count from now.
- Except a request made more than 24 hours ago whose attempt is pinned, so that a try may have reached the channel: it is not
  sent again by itself but fails with `e-invoice.channel-unavailable`, and the text says that it is not known whether it
  arrived and that the operator or the buyer should be asked first (ES29w1a, #971). One without a pin gets its row at any age
  (ES29w1b).
- An older request without a row fails as above, without a call.
- **The log keeps the same limit** (`EInvoiceDeliveries.DeliverAsync`, #1061, WL41). A request that comes again from the log has no
  row when that could not be written. Before the call the worker looks whether its attempt is pinned: then it fails in the same way
  once it is 24 hours old, and a row that it gets later counts from the request. When the content store cannot say, that counts as
  pinned, for an old request after 5 tries; one that is away for the moment is waited for. A row that has waited 24 hours is left to
  the rounds.
- **After the 24 hours no call without a database that takes a row** (`EnsureWritableAsync`, WL41): the row is saved as it is right
  before the call. Else each round would call the channel anew, while it need not know the key any longer. What is left: the row can
  be stored and what became of the call can not. Then the channel is called at each pause until that is recorded (#1090). A row that is still
  there after its 24 hours is an error in the log each hour (4926).
- Each request is handled in turn with the log and the rounds. Before its row is written the worker asks again whether it has
  one and whether it is still pending. Two servers that start at once give each request one row (ES29w6).
- Only two requests are left out until the server starts again, each logged once (4924): one whose stream has no send
  request, and one whose stream holds an event no installed module registers (`EInvoiceDeliveries.IsOfAModuleNotInstalled`,
  which knows the kernel's event store's words for it, also inside another exception) (ES29w11).
- Any other failure to look at a request or give it its row, also one nobody foresaw, makes the recovery unfinished
  (`EInvoiceRecovery.Complete` false); the others get their rows (ES29w8, ES29w10, #971). It is logged the first time (4921)
  and not again until the request has been looked at.
- When the tenants, or the requests of a tenant, cannot be listed, that is logged the first time since that listing last
  worked (4922, naming the tenant or "any tenant"), also when the recovery was unfinished already
  (`EInvoicingWorker._notListedLogged`, ES29w14a).
- While the recovery is unfinished, the server runs it again after 1, 2, 4 and 8 minutes and then every 15
  (`EInvoiceDeliveries.Pause`), until it is finished (ES29w14).
- The recovery waits for the log (ES29w12) and runs again each time the server gets the lease, also in the same process
  (ES29w13). While one event cannot be delivered, the log goes no further and the recovery does not
  run; the rounds go on, and each failed delivery is logged (4902). The first failure before the recovery also says this
  once, in plain words (4923). An e-invoicing event is given up once its tries are used up (`EInvoiceRetries`), or waits in
  a row (ES29a), and the log goes on then. So this lasts only while an event cannot be delivered at all: the log
  cannot be read (its schema is not current), the database cannot be reached, or the give-up or the row cannot be recorded.
  No later request is sent then either. If that event never goes through, the recovery never runs.

The server does this for the tenants it serves (`TenancyGuard`, none while a production-like database holds more than one,
#449), those it has worked for since it started and those with waiting sends; a tenant that is none of these is not looked at
(a known limit). An automatic send that waited as a posting and lost its row is not
found: nothing tells it from a buyer who is not a receiver.

**What is kept of a cause.** A row, the register's status and the document keep one line of at most 200 characters
(`EInvoiceCause`), without control characters, credentials, header values or what an address holds after its host and port.
What the channel answers is cleaned in the same way: the text, code, field and rule of a refusal and the detail of a
delivery. Of a message id only the control characters go, and it is cut at 200 characters, because the channel is asked with
it. Of an exception nobody expected only the type is kept.

**The log** gets the same cleaned cause, and of an unexpected exception its types, PostgreSQL's error code and where it came
from, never a message. No exception object that a channel may have thrown is given to a logger, for a logger writes its
message and those of the exceptions inside it. Only 4902 can carry one: a copy of what the kernel itself says when the event
log cannot be read, such as "run the migration first".

## Invariants

| Invariant | Proved by |
|---|---|
| The model equals the posting for random invoices and breaks no rule | `EInvoicingPropertyTests.Model_equals_posting_for_random_invoices_and_breaks_no_rule` |
| Never half sent: attempts gapless, at most one pending, each ends once | `EInvoicingPropertyTests.Never_half_sent_attempts_are_gapless_one_pending_at_most_and_each_ends_once` |
| No e-invoice without its PDF: whatever renderings fail or succeed, outages and restarts, every file a channel gets has its PDF, and every request ends as sent or failed within the longest wait (#907) | `PdfRequiredTests.No_e_invoice_goes_out_without_its_pdf_and_every_request_ends` |
| Open inbound e-invoices unique per file and seller number; conversions match postings | `EInvoicingPropertyTests.Open_inbound_e_invoices_are_unique_per_file_and_per_seller_number_and_conversions_match_postings` |
| Polling any listing in any order records each number once | `EInvoicingPropertyTests.Polling_any_listing_in_any_order_records_each_number_once`, `DuplicatePropertyTests` |
| Retrying the whole outbound flow from the log changes nothing | `EInvoicingPropertyTests.Retrying_the_whole_outbound_flow_from_the_log_changes_nothing` |
| Auto-send decided at posting | `AutoSendAtPostingTests` (N104–N111) |
| No automatic send is lost and nothing blocks: for any history of postings, outages, syncs, hand sends, crashes and restarts a marked posting ends as requested, as no receiver or as a refusal, or it has a row; nothing waits longer than 24 hours, one pause and one round, unless the channel has answered or our own database fails each time; no document reaches the buyer twice, for a repeated call has the same key; an unreachable channel is left alone for a minute | `SendWaitPropertyTests.No_automatic_send_is_lost_and_nothing_blocks` (with and without a register), `SendWaitTests` (ES20–ES29h) |
| A row never goes to another environment than it was made for, and no delivery is asked about in another one | `SendReviewTests` (ES29k, ES29k1) |
| No request is left behind (#925): once the send loop has started, every pending request has a row or has failed on the document, and no request is offered to a channel of another environment than the one it was asked in | `SendRecoveryTests` (ES29w–ES29w8), `EInvoiceChannelSeamHostTests` (ES29w6, ES29w9) |
| Only the instance that has the lease calls: after its connection was cut nothing is called until it has the lease again, and two servers send every document in one call | `EInvoiceChannelSeamHostTests` (ES29l, ES29l1), `SubscriberLeaseTests` (ES29l2, ES29l3) |
| A document whose answer was lost or not recorded reaches the buyer once, on a channel that recognises the key, and is never called unsent; neither a hanging call, nor a missing event, nor a clock that was set back keeps one for ever | `SendReviewTests` (ES29m, ES29p–ES29s), `SendOpenPointTests` (ES29p2, ES29q1, ES29s1, ES29s2) |
| An outage ends a round for its own channel only; a redelivered event leaves its row as it is; companies and tenants wait apart | `ChannelOutageTests` (ES26a, ES29, ES29i, ES29j), `SendWaitStoreTests`, `ChannelSeamPostgresTests` (ES29b) |
| The copy of a register is exactly the last accepted list and is never seen half replaced; a failed sync changes nothing and is always recorded | `ReceiverRegisterTests.The_register_is_always_exactly_the_last_accepted_list`, `RegisterListingFaultTests` (ES12a, ES13b), `RegisterStorageFaultTests` (ES29t, ES29t1), `RegisterOpenPointTests` (ES29q2, ES29t2–ES29t4), `ChannelSeamPostgresTests.A_replaced_copy_is_never_seen_half_way` |
| No stranger: on a channel with a register no automatic send, and on any channel no agent's send, goes to a buyer whose country is unknown | `AutoSendFromRegisterTests.No_stranger_an_automatic_send_or_an_agents_send_never_goes_to_a_buyer_whose_country_is_unknown` |
| A file has the channel's id and the test mark, the same bytes at every delivery of the attempt; an id that cannot be used ends as a failed attempt | `ChannelDocumentIdTests` (ES61–ES63), `ChannelAnswerNotesTests`, `EArveDocumentIdTests`, `PeppolDocumentIdTests` (ES65) |
| An attempt says whether the operator already had it and what it said, through reports and replay | `AlreadySentDetailTests` (ES64), `ChannelAnswerNotesTests` |
| Each channel code is described once, where it came first, as it was said last | `ChannelDescriptionTests`, `ConnectedChannelEnvironmentTests` (Host.Tests, ADR 0066) |
| A test message never hides a live one; an attempt shows where it was sent | `ChannelEnvironmentTests` (ES1–ES7) |
| What is kept of a cause or of a channel's answer is one short line without secrets; nothing the server logs has one | `FailureCauseTests` (ES28b), `OperatorAnswerTests` (ES29o, ES29o1), `EInvoiceChannelSeamHostTests` (ES29u) |
| An automatic send that is refused shows on the document, whoever refuses it, and in the log with its code | `SendReviewTests` (ES29n), `EInvoiceChannelSeamHostTests` (ES29n1) |
| A server does not start with a channel or a setting it must not have, nor without the tables when it may not create them | `EInvoiceChannelSeamHostTests` (ES4, ES5, ES29w9), `EInvoiceServerStartTests` (ES4a, ES16a), `EInvoiceTablesMigrationTests` |
| Leases across instances | `PollingAcrossInstancesTests`, `PollLeaseRenewalTests`, `StatusRefreshAcrossInstancesTests`, `StatusRefreshPostgresTests` |
| The index is the open deliveries: for any history of sends, reports, failures and markings, a new worker's first refresh asks about exactly the open ones, each once; the rows are decision 51's; a rebuild from the log gives the same rows (#1028) | `OpenDeliveryPropertyTests`; `OpenDeliveryTests` (ES160–ES172a, ES166a, ES168a–ES168c, ES174a), `OpenDeliveryPostgresTests` (ES174, ES174b), `OpenDeliveryContractTests` (ES173) |
| Not sent: issued elsewhere, standalone credit memo | `IssuedElsewhereTests`, `StandaloneCreditMemoNotIssuedTests` |
| A credit note carries the seller's accounts printed on the credit memo's own snapshot; without any account an e-arve send is refused (simulated alike) and an automatic one records the refusal | `EArveAccountSendTests`, `EInvoiceModelTests` (N8) |
| Close warning | `PeriodCloseInboundTests` (PC53), `InboundCloseOpenSetTests` (PC53–PC55 on the open set) |
| The open set holds exactly the open inbound e-invoices, each once, as they leave it and come back; replay rebuilds it; the warning from it equals the full scan for any period; the close reads no converted, discarded, unreadable or out-of-period e-invoice; assigning a vendor or proposing lines writes no row (#773) | `InboundCloseOpenSetPropertyTests` (`The_open_set_equals_the_fold_over_all_events_and_the_close_reads_no_other_inbound_e_invoice`, `The_close_warning_equals_the_full_scan_for_any_period`); `InboundCloseOpenSetTests` |
| The close's footprint does not grow with closed e-invoices: 300 discarded add at most 2 names; on PostgreSQL a month with 200 discarded closes under a limit of 150 | `InboundCloseOpenSetTests.Three_hundred_discarded_e_invoices_in_the_period_add_nothing_to_the_close_footprint`; `InboundCloseOpenSetPostgresTests.A_month_with_hundreds_of_discarded_e_invoices_closes_under_a_small_footprint_limit` |
| On PostgreSQL the open set and the warnings are the in-memory kernel's; a database written without the open set gets it before its first command; an e-invoice received, converted, discarded or reopened between the close's phases makes it rerun | `InboundCloseOpenSetPostgresTests` |

## Open deliveries (#1028)

The delivery-status refresh used to read every outbound state of the company, and the events of each delivered or
rejected one, every few minutes. It now reads an index (spec e-invoice-channel-seams, decisions 50–56).

- **The index** is the asynchronous read model `e-invoicing.open-deliveries` (v1, `OpenDeliveries.Apply`), rows
  `EInvoiceOpenDelivery(DocumentType, DocumentNo, Attempt, Status, At)` with `At` the event's commit time:
  `s|{stream key}` for a latest attempt sent without a report (written by `e-invoice.sent`, removed by a report of the
  same attempt, a new request, a failure and `e-invoice.delivery-unconfirmed`), and `c|{company}|{time}|{stream key}|{version}`
  for each recorded report (UTC to the tick, so the keys sort by time; never removed). A read model and not a synchronous
  projection because only the log has the times, and so the commands that send and record lock nothing more. On PostgreSQL
  the worker reads it through `CatchUpReadModelStore`, caught up before every read; in memory, the kernel's.
- **The read has a time limit** (`EInvoiceWorkerOptions.IndexReadTimeout`, default 30 s, real time; review of #1077). A
  catch-up waits while a transaction elsewhere on the server holds the log's high-water mark back, and an event of a module
  that is no longer installed stops it. When the rows cannot be read within the limit, or at all, the refresh of the
  company logs a warning (event 4930), asks and marks nothing, and returns without failing, so the hosted poll goes on to
  the next company; it has not finished, so what was due stays due (ES174a, ES174b).
- **What is read.** The company's `s|` rows and its `c|` rows of the last `StatusWindow` (30 days), so a delivered
  e-invoice costs nothing once its last report is older. Of each e-invoice the row of its latest attempt, and of that
  attempt the latest time. Only the due ones' states are read; the state decides: an e-invoice whose latest attempt is
  another one, or no longer open, is skipped. No outbound stream is listed and no stream's events are read.
- **When it is asked** (decision 52), by its age since its last change (the sending, or the latest report): at every
  refresh under an hour; then when a full hour, and from a day on a full day, of its age has come since this worker last
  finished a refresh of the company. `EInvoiceOutboundWorker` keeps that time per company in memory (the time the refresh
  started), so a server that has just started asks about every open delivery once, and with several servers one may be
  asked twice in an hour or a day. A refresh that fails, is throttled or in progress elsewhere, loses its lease, cannot read
  the index or gets no answer from a channel has not finished: what was due stays due (ES168 to ES168c, ES174a). A refresh
  with nothing due takes no lease and calls nothing (N117).
- **A channel that does not answer** (unreachable, failing, or past the time limit of a question) is asked nothing more in
  that refresh, and its failure is logged as a warning (event 4931); the other channels' e-invoices are still asked about.
  At the end the refresh raises the first failure, as before (N116, N122, ES29q2), so the hosted worker still logs the
  refresh as failed (ES168c).
- **No report after 7 days** (decision 53, `EInvoiceWorkerOptions.SentWindow`): a sending without a report is due at every
  refresh once it is that old; it is asked once more, and when the channel still knows nothing the worker runs
  `e-invoice.record-delivery-unconfirmed` (one derived command id per attempt, so another instance's marking is a retry;
  outcome `DeliveryUnconfirmed`). An attempt sent to another environment of its channel, or without a message id, is never
  asked and is marked at the same point, without a call and without a lease. An attempt whose channel did not answer in
  that refresh is marked too, once its window has passed, with a warning that the channel did not answer (event 4932).
- **No connection for the channel** (review of #1077): the worker cannot tell a connection that was taken away from one
  whose settings are missing or unreadable, so such an attempt is never asked about and never marked. It stays due, and
  the worker logs how many due open deliveries of the company went through the channel, at most once a day per company and
  channel (event 4933, ES166a).
- **Why not a replaceable rule (#549):** the 7 days and the intervals say how often this server calls the operator and when
  it stops; they decide no amount, posting or document, and any later report changes the status they lead to. They are
  settings of the worker for the whole server.
- **Books from before the upgrade** (decision 55): the first start builds the read model from the whole log, with the
  times the events were committed; nothing is migrated. An e-invoice sent more than 7 days before without a report is
  asked about once at the first refresh and then marked; one whose last report is older than 30 days is not asked.

## Person item name (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md) (decision 9; e-invoicing M3, N1, N3).

- `EInvoiceLine` gains `personItemName` (`LinePersonText?`, sealed like the sales line's `personText`). `EInvoiceBuilder`
  puts the line's plaintext description in `itemName` and its person text in `personItemName`, and leaves it out when
  the text is erased.
- BT-153 is written by the outbound worker, not by the formats: the format gets a model whose `itemName` is the display
  text (the person text unless null or erased) and whose `personItemName` is null. Formats are unchanged and never see
  the sealed value. Inbound parsing never sets it.
- The worker stores an attempt's bytes in the content store and pins them under `e-invoice-attempt-{key}` before
  sending (`ContentStore.PinAsync`, write once). A redelivery of the same attempt sends the pinned bytes again, even
  after the subject's erasure; a new attempt after an erasure builds from the role text, so its bytes may differ.
  If the pin exists but its content is gone from the store, the attempt is recorded as failed with
  `e-invoice.attempt-content-missing` (never rebuilt, never retried forever); the next attempt has a new key.

## Untrusted e-invoice text (#576)

Spec [agent-redaction](../../specs/agent-redaction.md). The inbound e-invoice's seller, line descriptions, problem messages and the other members spec decision 8
lists are `[UntrustedText]` (`EInvoiceProblemView.Message` and `InboundEInvoiceLineView.Description` became nullable).
The record title and the duplicate-of label are the invoice number alone. The "Create purchase invoice" action is
`PersonOnly`: its prefill carries the seller's text, so only a person gets it. The outbound views' and list's
`Error` (the operator's or mail server's answer to a send) is untrusted too.

## Archived companies (#699)

[company-archive](../../specs/company-archive.md) CA42: `EInvoicingServer.PollAllAsync` leaves archived companies out of the poll for received e-invoices and of the
status refresh, so the operator is not asked on their behalf, and an archived company does not count as using a channel when
the receiver registers are synced (#84). Sending, which follows a committed event, is not stopped; that holds for a send
that waits as well.

## Credit notes carry the seller's accounts (#339)

Spec [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md) decision 30. `EInvoiceBuilder.FromCreditMemo` gives
a credit note the seller's bank accounts printed on the posted document (BG-17), in the same order and form as
`FromInvoice` gives an invoice; before, a credit note had none. A format that needs an account to pay to refuses a
document whose seller has none in its `Validate` (e-arve: `E-ARVE-02` on `invoice.paymentAccounts`, see
[Localization.EE](Localization.EE.md)), so `e-invoice.send` is refused with `e-invoice.business-rule`, and an automatic
send records the refusal (`e-invoice.auto-send-refused`, the document is refused with no attempt). A Peppol credit note
now has `cac:PaymentMeans` with the account. A send requested before this change keeps the model it was built with.

## The buyer's address (#503)

Spec [invoice-logo-and-address](../../specs/invoice-logo-and-address.md) decision A10. `EInvoiceBuilder` takes the
buyer's postal address (BG-8) from the document's `AddressParts`, for an invoice and a credit note alike:

- `Line1` = the street and the second line, those that have a value joined by ", "; null when neither has one.
- `City` and `PostalCode` from their own fields. `Region` has no place in the model.
- `CountryCode` = the customer's country when it is two capital letters, else the VAT number's prefix or the seller's
  country, as before. Either way it is the ISO 3166 code: `EL`, as Greece writes it in VAT numbers, is `GR`; no other code
  is translated. The electronic address still follows the VAT number.
- No address when street, second line, city and postal code are all empty: a country or a region alone is refused with
  BR-10.
- A customer with one address text and nothing else gives that text in `Line1` and no city, as before. After an erasure
  the document has no parts, so the address is one `[erased]`.

This also holds for a document posted before #503 whose snapshot has a city or postal code. A send requested earlier
keeps the model it was built with. Proved by `BuyerAddressEInvoiceTests` and `BuyerCountryCodeTests`, and in the files by
`EArveBuyerAddressTests` (Localization.EE) and `PeppolBuyerAddressTests` (Localization.EU).

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") is not a refusal of the command. The auto-send
worker (`EInvoiceOutboundWorker.AutoSendAsync`) throws `TransientResultException` when `e-invoice.send` or the
`e-invoice.record-auto-send-refusal` that would follow it gets such an answer: no `EInvoiceAutoSendRefused`, the document
is not Refused, and `EInvoiceRetries` delivers the posting again (no attempt, as a kernel conflict is none, #1061); the
redelivery sends under the same derived id. An operator's answer to a send that gets it is recorded at a later try ("Sends
that wait"). The other workers already throw on any unexpected refusal (receiving an inbound message, recording a duplicate)
or record nothing (delivery status), so they need no change.

## Connecting a company (#84)

Spec [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md), decision 24 (ES50-ES59, ES90-ES94).

- **The command only records a request.** The handler checks that the company has a setup, that its channel is installed and
  `Onboards`, that the command's `Environment` is the described one (it must be given on a `live` channel, else
  `e-invoice.environment-not-confirmed`), that a channel which cannot receive is asked for sending only
  (`e-invoice.receiving-not-supported`), and that no request is pending. Whether the company is connected does not matter: an agreement may exist from
  before New Day.
- **The outbound worker asks the operator** (`EInvoiceOutboundWorker.Connections.cs`), outside any transaction, and records the
  answer with a command id that comes from the request. After a crash the operator may be asked again. Only the pending request
  itself is asked: the stream's version must be the request's, so an old one never answers a newer one.
- **It waits like a send request:** a row in `send_wait`, the same pauses, 24 hours, 5 tries for another failure, and the
  recovery of a lost row (a request of more than 24 hours without a row is not asked again). A request that is given up fails
  with `e-invoice.channel-unavailable` or `e-invoice.channel-rejected`, and the text says that it is not known whether the
  operator carried it out.
- **Unlike a send, it ends after 24 hours without another call,** also when the operator has answered and that could not be
  recorded, for a pending request blocks the next one. Within the 24 hours the operator is asked again after each pause, without
  a key to know a repeat by. After them only the recording of the end is tried again, until the database takes it. The text says
  whether the operator had answered.
- **The row is written before the first call,** because a call leaves no other trace.
- **Never in another environment than the one it was made in.** The request event names the environment the channel is described
  in (`Environment`). The worker calls the operator only when its connection has the same one; otherwise, or when an event has
  none, the request fails without a call.
- **A connection counts only in the environment it was made in.** When the state has another one than the channel has now, or
  none, `e-invoice.channel-status` says not connected, without the operator's text and last day, and `connectedElsewhere` tells
  that the company was connected there. Connecting again is an ordinary request.
- **A channel described as `Onboards` whose connection does not implement `IEInvoiceOnboarding`** fails the request at once.
- A failure changes only the error, which stays until a request succeeds. After a disconnect there is no last day to confirm.
- **A request holds for one registration number** (24i), which its event records and the operator is asked with. The command
  names the company card's; on a `live` channel it must. A disconnect may also name the one that is connected in the present
  environment, so an agreement can be ended after the card was corrected. The refusals are
  `e-invoice.registration-number-not-confirmed` and `e-invoice.registration-number-missing`. A connect whose card has another
  number by the time of the call fails without a call; a disconnect keeps its number, and the card's VAT number is then not given.
- **The state keeps the number.** `e-invoice.channel-status` shows a connection for another number than the card's as not
  connected, with `connectedForAnotherNumber`. Ending the agreement of another number leaves the one that is connected.
- What the operator says is cleaned and cut like its other answers.

## Known limits and follow-ups

- The operator's answer to a connection request is not kept with the waiting row (#1090, needs a migration). When it cannot be
  recorded, the operator is asked again within the 24 hours, and after them the request ends as failed although the operator may
  have said yes.
- There is one connection state per channel. Connecting at the operator's other service, or for another registration number,
  replaces what the page shows of an earlier agreement, which may go on and cost money; the history keeps its number. For another
  number the page warns first and does not block. To end that agreement afterwards: set the old number in the company details, end
  the connection, and set the new number again. The new number stays connected meanwhile.
- A connect whose answer was lost was never recorded as connected. After the number is corrected, an agreement it may have made
  can only be ended the same way.
- Only the local fake operator exists, and it has no receiver register: the sync, and a posting that waits for the first
  list, happen only with a channel that has one. A real operator's connection is not part of this repository (spec
  e-invoice-channel-seams, amendment). No Peppol access point: Peppol UBL is parsed and serialized but not sent.
- Received messages do not show the channel's own message id and environment yet (next increment of #84).
- The pause after an unreachable answer is per server process, in memory: an instance that takes the lease over may call the
  channel before the minute is over. So are the short waits for a PDF: an instance that takes over tries such a row at its
  next round, within a minute.
- The requests without a row are looked for only in the tenants a server serves, has worked for since it started, or has
  waiting rows of; outside Development and Testing a database with more than one tenant serves none (#449). Finding them
  reads every outbound record of a tenant (#982).
- Receiving has no time limit yet: a fetch that hangs holds the poll cycle, which also reads the receiver lists (the mailbox
  increment of #84). Asking for deliveries costs at most 3 minutes per company and cycle when the operator hangs, and a
  receiver list that does not come 10 minutes.
- An automatic send that waited as a posting and lost its row is not found again when the send loop starts (decision 11a):
  nothing tells it from a buyer who is not a receiver. A request is found, and one from before #925 is recorded as failed.
- No XSD or Schematron validation against official artefacts at run time; the rules are the module's own check. The
  e-arve output is checked against the official XSD in tests only, when a local copy is given (Localization.EE, #840).
- A received credit note cannot be converted; an e-invoice with document-level allowances cannot be linked.
- E-mail delivery to buyers outside the receiver register (#93); the matching agent (#109).
- The seller's address is still one line, because the issue snapshot keeps it so; it goes into the first address line, as
  does a customer's address in one text. A format that needs the city separately (e-arve) leaves such an address out of the
  file. The seller's parts are the next step (e-invoice-channel-seams decision 25).
- **A sent e-invoice keeps its buyer in plain text** (`[UnattributedPersonalData]`), so for a natural person an erasure does
  not reach it and the export of the person's data does not list it (#897). It is the name, the registration and VAT
  numbers with the electronic address, the street and second line, the city, the postal code and the country, in three
  places: the `e-invoice.send-requested` event, the state row of the `e-invoicing.outbound` stream (the model last
  requested) and the stored file. The second line, the city and the postal code are there since #503.
- `e-invoicing.inbound-by-month` is no longer read since #773; it stays registered until a follow-up removes it.
- The status refresh's schedule is kept per server process (#1028): with more than one server an open delivery may be
  asked about twice in an hour or a day, and a server that starts asks about every open delivery once. The first start
  after #1028 builds `e-invoicing.open-deliveries` from the whole log. Nothing lets a person ask about an `unconfirmed`
  e-invoice again, and the period close does not warn about them (spec e-invoice-channel-seams, amendment of 23 Dec 2026).
