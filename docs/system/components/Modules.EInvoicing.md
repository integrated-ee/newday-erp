# Modules.EInvoicing (`src/NewDay.Modules.EInvoicing`)

> Sends posted sales invoices and credit memos as e-invoices and receives e-invoices from vendors, in the formats and
> through the channels that localizations provide. The core is country-neutral: it holds an EN 16931 model
> (`EInvoice`), the EN 16931 business rules it checks itself (`EInvoiceRules`), the provider slots, the workers and the
> inbound record that a person turns into a purchase invoice. Formats (e-arve, Peppol BIS) and channels (the Estonian
> operator and its local fake) live in `Localization.EE` and `Localization.EU`. People send, assign, discard and
> book through the web; agents may propose a purchase invoice; two system workers send, receive and poll. Depends on
> Kernel, Host (poll lease table, content store), Modules.Finance, Sales, Purchasing, Documents (and its Inbox), Payments.

**Specs:** [slice-3/e-invoicing](../../specs/slice-3/e-invoicing.md) (N1–N123), [slice-4/inbound-channels](../../specs/slice-4/inbound-channels.md),
[slice-4/inbox-hand-on](../../specs/slice-4/inbox-hand-on.md), [slice-4/company-time-zone](../../specs/slice-4/company-time-zone.md),
[slice-4/seller-master-data](../../specs/slice-4/seller-master-data.md), [slice-4/period-close](../../specs/slice-4/period-close.md) (PC53–PC55; decisions 17 and 19, the open set, #773),
[documents-as-posted](../../specs/documents-as-posted.md), [issued-numbers-and-annex-warnings](../../specs/issued-numbers-and-annex-warnings.md) (IN26–IN28),
[standalone-credit-memos](../../specs/standalone-credit-memos.md) (SCM45), [annex-internal-pairs](../../specs/annex-internal-pairs.md) (decisions 3, 5),
[list-usability-2](../../specs/list-usability-2.md) (LV41, LV42), [e-invoice-channel-seams](../../specs/e-invoice-channel-seams.md) (decision 30, #339),
[invoice-logo-and-address](../../specs/invoice-logo-and-address.md) (decision A10, #503).
**ADRs:** [0016](../../adr/0016-ui-texts-as-code-attributes.md) (error texts as attributes),
[0018](../../adr/0018-multi-key-sync-projections.md), [0028](../../adr/0028-provenance-envelope-and-activity-log.md),
[0045](../../adr/0045-state-aware-projection-keys.md) (state-aware keys of the open set, #773).
**Reference:** [commands and events](../reference/e-invoicing.md) (generated; the internal commands below are not listed there).

## Concepts

- **Setup**: per company, one channel, one format, `autoSend` and `receive` flags.
- **Outbound e-invoice**: one per sales document (`sales-invoice` or `sales-credit-memo`); a list of **attempts**,
  each `requested`, then `sent` or `failed`, then possibly `delivered` or `receiver-rejected`. `refused` when an
  automatic send broke a rule before any attempt.
- **Auto-send marker**: `e-invoice.auto-send-requested`, written in the posting's own commit when the setup the
  posting read had `autoSend` on. Only a marked posting is ever sent automatically.
- **Inbound e-invoice**: a received file, stored by SHA-256, parsed into typed fields only. Status `received`,
  `needs-attention` (EN 16931 problems), `unreadable`, `duplicate`, `discarded`, `converted` (booked as a purchase
  invoice).
- **Seller number**: the seller's identifier (registration, else VAT number, normalized) plus the invoice number
  (BT-1). One open inbound e-invoice holds it; a later file with the same seller number is a **duplicate**.
- **Poll lease**: a row per tenant, company and kind in `e_invoicing.poll_lease`, so one instance at a time polls a
  company's channel and no more often than the operator allows.

## Streams and state

| Stream / row | Id pattern | State |
|---|---|---|
| Setup record | `e-invoicing.setup/{company}` | `EInvoicingSetup(Channel, Format, AutoSend, Receive, Version)` |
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
received time and status for the inbound list.

## Commands

| Command | Who | What it does | Main refusals |
|---|---|---|---|
| `e-invoice.set-up` | anyone (reason required) | Saves the setup; same values: no-op. | `e-invoice.channel-unknown`, `e-invoice.format-unknown`, `e-invoice.format-not-supported` (channel does not carry the format) |
| `e-invoice.send` | anyone; the outbound worker for auto-send | Builds the EN 16931 model from the posted document **as issued** (`documents.document-issued` seller and tax texts, else the current seller), runs `EInvoiceRules.Check` and the format's `Validate`, and emits `e-invoice.send-requested` (attempt n+1, channel, format, reason, model, the company's time zone). A resend needs a reason. | `e-invoice.unknown-document-type`, `e-invoice.not-set-up`, `e-invoice.credit-memo-not-issued`, `e-invoice.internal-correction-marked`, `e-invoice.unknown-document`, `e-invoice.issued-elsewhere`, `e-invoice.send-pending`, `e-invoice.reason-required`, `e-invoice.business-rule` (one per broken rule id, e.g. `BR-CO-15`) |
| `e-invoice.record-sent` | internal, outbound worker | Records the channel's acceptance (hash, size, file name, message id, already sent). | `e-invoice.attempt-not-pending` |
| `e-invoice.record-send-failure` | internal | Records a failed attempt (code, message, field, rule). | `e-invoice.attempt-not-pending` |
| `e-invoice.record-auto-send-refusal` | internal | Records the problems of an automatic send the rules refused (status `refused`). | `e-invoice.send-pending` if an attempt exists |
| `e-invoice.record-delivery-status` | internal | `delivered` or `receiver-rejected` for a sent attempt; same status and detail: no-op. | `e-invoice.attempt-not-sent` |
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
| Posting without the marker (setup absent or `autoSend` off when it posted) | allowed | ignored, whatever the setup says now |
| Buyer not a receiver on the channel | allowed (the channel decides) | nothing recorded (`NotAReceiver`) |
| Model breaks an EN 16931 or format rule | refused `e-invoice.business-rule` | refusal recorded, status `refused` |
| An attempt is pending | refused `e-invoice.send-pending` | ignored (an outbound state exists) |
| Sent before | needs a reason | ignored |

## Events

| Event | Consumers |
|---|---|
| `e-invoice.send-requested` | outbound worker (serialize, store, attach PDF, call the channel) |
| `sales.invoice-posted`, `sales.credit-memo-posted` (Sales) | outbound worker: auto-send when marked |
| `e-invoice.received`, `e-invoice.duplicate-received` | hash, number and month rows; the open set (with a parsed invoice); inbound order read model |
| `e-invoice.duplicate-accepted` | number row (names the row key it takes); not folded into the open set (an e-invoice with a parsed invoice is open before and after, one without is open neither time) |
| `e-invoice.inbound-discarded`, `e-invoice.inbound-reopened` | inbound state; the open set (it leaves, it comes back) |
| `e-invoice.inbound-converted` | inbound state; it leaves the open set, so the close warning stops listing it |
| others | this module's folds and read model only |

## Read side

| Name | Kind | Shows |
|---|---|---|
| `inbound-e-invoice` | record | Received e-invoice with history and attachments; actions: create purchase invoice (prefilled vendor, number, dates, currency, lines), assign vendor, propose, discard (while not converted), reopen (when discarded), receive duplicate anyway (when duplicate). |
| `e-invoice.inbound-list` | query + grid view | Newest or oldest received first, filter by status; from the `e-invoicing.inbound-order` read model, status checked on each row. |
| `outbound-e-invoice` | record | Attempts and status with history. |
| `e-invoice.outbound-list` | query | Outbound e-invoices of the company (in-memory filter over at most 5000 states). |
| Sales record extensions | `sales-invoice`, `sales-credit-memo` | Related list "E-invoice" and a "Send e-invoice" action (for a credit memo only when it credits an invoice). |

**Record existence probe (#745).** `inbound-e-invoice` says `GuidIds`: its read parses the id as a GUID and keys it in
"D" format, so the kernel's key-form probe (provenance sources, the activity log's record filter) finds the record by
any spelling of the GUID, from one state row, never running the full read.

## Extension points

Declared extension point `e-invoicing.format` (for the System and modules page). Provider slots, all chained:

| Slot | Request → answer | Default | Filled by |
|---|---|---|---|
| `e-invoicing.providers` | → `EInvoiceProviderSet` (formats, channel descriptions) | empty | `EInvoiceProviders.Register` from any `IEInvoiceProviderSource` module: `Localization.EE` (format e-arve, channel `ee-operator`), `Localization.EU` (format Peppol BIS Billing 3.0, no channel) |
| `e-invoicing.vat-code` | tax category, treatment, rate → UNCL5305 code and VATEX reason | S/Z by rate, AE, Z, E, O | `Localization.EE` (K, G, AE with VATEX codes) |
| `e-invoicing.electronic-address` | country, registration, VAT number → electronic address | none | `Localization.EE` |
| `e-invoicing.purchase-tax-category` | received VAT code and rate → tax category suggestion | none | `Localization.EE` |

A format implements `IEInvoiceFormat` (recognize, validate, serialize, parse); a channel's I/O implements
`IEInvoiceChannel` (send, delivery status, receiver check, fetch) and is registered in DI by the host. The module is
also an `IInboundClassifierSource`: each installed format classifies inbox files as kind `e-invoice`.

## Workers and integrations

Hosted by `EInvoicingServer` only with a PostgreSQL kernel.

| Worker | Trigger and schedule | Notes |
|---|---|---|
| Outbound send loop (`EInvoicingWorker`, subscriber `e-invoicing.send`, actor `e-invoicing.send`) | Event subscriber under a subscriber lease; interval `EInvoicing:SubscriberInterval` (default 2 s) | Handles `e-invoice.send-requested` and marked sales postings. Command ids and the channel's message key are derived from the triggering event, so a redelivery is a retry; the same request serializes to the same bytes (file date = request commit instant in the recorded time zone). Failures are redelivered with backoff; after `EInvoicing:MaxAttempts` (default 5; 30 while the PDF is not rendered yet) a request is recorded failed (`channel-unavailable` or `channel-rejected`); an auto-send is dropped. Without any channel registered, every request is recorded failed. |
| Poll loop | `PeriodicTimer`, `EInvoicing:PollInterval` (default 10 min, at least 2 min) over every tenant (from the host's `TenancyGuard`: none while the one-tenant-per-database check fails, #449) and every company with a setup | Inbound poll (`EInvoiceInboundWorker`, actor `e-invoicing.receive`) for setups with `receive`; delivery-status refresh for all. A failure of one company stops neither the other step nor other companies. |
| Inbound poll | Lease kind `inbound`: one instance per company, at most once per 2 min, lease 5 min renewed before each message | Stores file and PDF first, parses (a format that throws makes it `unreadable`), matches a vendor by registration then VAT number (never by name, only when unique and not contradicted), runs `e-invoice.receive`; a refused duplicate number becomes `e-invoice.record-duplicate`. A message already recorded is skipped (the channel has no "mark as read"). |
| Delivery-status refresh | Lease kind `delivery-status`, interval max(poll interval / 2, 2 min) | Asks only about sent attempts not final, or final within 30 days of their last status change; renews the lease before each question and after each answer, and drops an answer if the lease was lost. |
| Inbox hand-on (`EInvoiceInboxWorker`, subscriber `e-invoicing.inbox`, actor `e-invoicing.inbox`) | Inbox items of kind `e-invoice` (when the Inbox module is installed) | Parses the item and runs `e-invoice.receive` on channel `inbox`. |

Leases: `PostgresEInvoicePollLeases` grants with one `INSERT … ON CONFLICT DO UPDATE` on `e_invoicing.poll_lease`
(key tenant, company, kind) using the database clock; the table is created by `EInvoicePollLeaseSchema.MigrateAsync`
at host start (or by deployment migration). `InMemoryEInvoicePollLeases` serves single-process tests.

**Channels and their local fakes.** `LocalOperatorChannel` (`Localization.EE`, code `ee-operator`) keeps a receiver
register and one in-memory mailbox per tenant and registry code; the same message key twice answers "already sent".
`NewDay.Server` registers it only in Development or with `EInvoicing:UseLocalOperator=true` (set by `aspire run`),
with the demo company and customers as receivers. No real operator connection exists.

**Close blockers.** `EInvoicingCloseBlockers` fills `PeriodSlots.CloseBlockers`: each inbound e-invoice issued in the
period that is neither converted nor discarded gives a **warning** `e-invoice.not-posted` (args `inboundId`, `number`,
`date`; suggestion `purchase.post-invoice`), in ordinal order of the id. The period still closes. Since #773 it reads
the company's 16 `e-invoicing.inbound-open` rows and no inbound stream, so converted and discarded e-invoices cost the
close nothing; the rows are in the close's read set, so an e-invoice that enters or leaves the set while the close is
decided makes it rerun.

## Invariants

| Invariant | Proved by |
|---|---|
| The model equals the posting for random invoices and breaks no rule | `EInvoicingPropertyTests.Model_equals_posting_for_random_invoices_and_breaks_no_rule` |
| Never half sent: attempts gapless, at most one pending, each ends once | `EInvoicingPropertyTests.Never_half_sent_attempts_are_gapless_one_pending_at_most_and_each_ends_once` |
| Open inbound e-invoices unique per file and seller number; conversions match postings | `EInvoicingPropertyTests.Open_inbound_e_invoices_are_unique_per_file_and_per_seller_number_and_conversions_match_postings` |
| Polling any listing in any order records each number once | `EInvoicingPropertyTests.Polling_any_listing_in_any_order_records_each_number_once`, `DuplicatePropertyTests` |
| Retrying the whole outbound flow from the log changes nothing | `EInvoicingPropertyTests.Retrying_the_whole_outbound_flow_from_the_log_changes_nothing` |
| Auto-send decided at posting | `AutoSendAtPostingTests` (N104–N111) |
| Leases across instances | `PollingAcrossInstancesTests`, `PollLeaseRenewalTests`, `StatusRefreshAcrossInstancesTests`, `StatusRefreshPostgresTests` |
| Not sent: issued elsewhere, standalone credit memo | `IssuedElsewhereTests`, `StandaloneCreditMemoNotIssuedTests` |
| A credit note carries the seller's accounts printed on the credit memo's own snapshot; without any account an e-arve send is refused (simulated alike) and an automatic one records the refusal | `EArveAccountSendTests`, `EInvoiceModelTests` (N8) |
| Close warning | `PeriodCloseInboundTests` (PC53), `InboundCloseOpenSetTests` (PC53–PC55 on the open set) |
| The open set holds exactly the open inbound e-invoices, each once, as they leave it and come back; replay rebuilds it; the warning from it equals the full scan for any period; the close reads no converted, discarded, unreadable or out-of-period e-invoice; assigning a vendor or proposing lines writes no row (#773) | `InboundCloseOpenSetPropertyTests` (`The_open_set_equals_the_fold_over_all_events_and_the_close_reads_no_other_inbound_e_invoice`, `The_close_warning_equals_the_full_scan_for_any_period`); `InboundCloseOpenSetTests` |
| The close's footprint does not grow with closed e-invoices: 300 discarded add at most 2 names; on PostgreSQL a month with 200 discarded closes under a limit of 150 | `InboundCloseOpenSetTests.Three_hundred_discarded_e_invoices_in_the_period_add_nothing_to_the_close_footprint`; `InboundCloseOpenSetPostgresTests.A_month_with_hundreds_of_discarded_e_invoices_closes_under_a_small_footprint_limit` |
| On PostgreSQL the open set and the warnings are the in-memory kernel's; a database written without the open set gets it before its first command; an e-invoice received, converted, discarded or reopened between the close's phases makes it rerun | `InboundCloseOpenSetPostgresTests` |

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
status refresh, so the operator is not asked on their behalf. Sending, which follows a committed event, is not stopped.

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
is not Refused, and `EInvoiceRetries` delivers the posting again (counted as an attempt, as a kernel conflict is); the
redelivery sends under the same derived id. The other workers already throw on any unexpected refusal (recording a
send, receiving an inbound message, recording a duplicate) or record nothing (delivery status), so they need no change.

## Known limits and follow-ups

- Only the local fake operator exists; the real Estonian operator connection (signing, certificates, receiver sync)
  is not built. No Peppol access point: Peppol UBL is parsed and serialized but not sent.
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
