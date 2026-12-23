# Modules.Sales (`src/NewDay.Modules.Sales`)

> Customers (versioned master data), invoice drafts (saved, not posted) and posted sales documents: invoices, credit
> memos of an invoice, standalone credit memos (for an invoice that is not in New Day) and their reversals. Every document posts one journal entry
> through the kernel; accounts come from the finance posting setup, tax from the finance tax engine, numbers from the
> module's series (SI, SC, C), defined per company by the setup pack. It is not where documents are rendered (Documents), sent (EInvoicing), paid
> (Payments) or reported to the tax authority (TaxReturns): those modules read its events and states. People use it
> through the web, agents through MCP; CRM, Contracts and Projects issue `sales.post-invoice` for quotes and billing.
> Depends on Kernel and Modules.Finance.

**Specs:** [slice-1](../../specs/slice-1.md), [slice-1-hardening](../../specs/slice-1-hardening.md),
[slice-4/parties](../../specs/slice-4/parties.md), [slice-4/custom-fields](../../specs/slice-4/custom-fields.md),
[slice-4/personal-data](../../specs/slice-4/personal-data.md), [vat-from-item](../../specs/vat-from-item.md),
[vat-treatment-person-only](../../specs/vat-treatment-person-only.md),
[registration-normalisation](../../specs/registration-normalisation.md), [party-snapshot](../../specs/party-snapshot.md),
[invoice-logo-and-address](../../specs/invoice-logo-and-address.md) (increment A, #503),
[issued-numbers-and-annex-warnings](../../specs/issued-numbers-and-annex-warnings.md),
[standalone-credit-memos](../../specs/standalone-credit-memos.md), [annex-internal-pairs](../../specs/annex-internal-pairs.md),
[ui-polish](../../specs/ui-polish.md), [list-usability-2](../../specs/list-usability-2.md),
[reservation-due-date-numbering-rules](../../specs/reservation-due-date-numbering-rules.md) (#549, the due-date rule),
[sales-invoice-drafts](../../specs/sales-invoice-drafts.md) (#350).
**ADRs:** [0007](../../adr/0007-customers-and-sales-invoices.md), [0009](../../adr/0009-slice1-polish.md),
[0015](../../adr/0015-list-indexes.md), [0018](../../adr/0018-multi-key-sync-projections.md),
[0023](../../adr/0023-kernel-warnings.md), [0024](../../adr/0024-personal-data-crypto-shredding.md).
**Reference:** [commands and events](../reference/sales.md) (generated).

## Concepts

- **Customer**: a versioned record per company. Every save is a new version in the kernel's change log (its history).
- **Customer number**: drawn from series `C` at creation (e.g. `C-0001`); never changes.
- **VAT treatment** (`domestic`, `eu`, `non-eu`): decides the tax category a line without one gets. Only a person
  puts one in effect; anyone else's create or change becomes a **pending proposal**.
- **Blocked**: a blocked customer gets no new invoices; credit memos and payments still work.
- **Invoice** (series `SI`), **credit memo** (series `SC`). A credit memo either credits one posted invoice in full,
  or is **standalone**: its own lines, naming an original invoice that is not in New Day.
- **Issued number**: the number a document was already issued under elsewhere (migration, import). The document
  still draws its own number, which stays its key; the issued number is what the customer received.
- **Internal correction mark**: a person asserts that an invoice and its credit memo were never issued to the
  customer, so the tax return annexes leave the pair out.
- **Customer address**: `address` (the street line, or an old address in one text), `street2`, `postalCode`, `city`,
  `region`, `countryCode`; all optional, none required by another. The hint of `address` on `customer.create` and
  `customer.update` says that it is the street only and that postal code, city and region have their own fields.
- **Party snapshot**: the customer's name, numbers and address as they were when the document posted, with the address
  line the document prints.
- **Invoice draft**: the content of an invoice saved without posting it (#350): only the customer is required. It is
  `draft` until it is posted (through `sales.post-invoice`) or discarded; both ends are final.

## Streams and state

| Stream / row | Id pattern | State | Notes |
|---|---|---|---|
| Customer record | `sales.customer/{company}:{customerId}` | `CustomerState` | Versioned record; `GetVersion` reads history. |
| Customer number index | `sales.customer-number-index/…` | party-number rows | Record projection (`PartyNumberIndex`) by registration and VAT number key; feeds duplicate warnings. |
| Invoice | `sales.invoice/{company}:{escaped no}` | `SalesInvoiceState(Invoice, CreditMemoNo, Credits)` | Folded by `InvoiceHandlers.ApplyInvoice` from `SalesInvoicePosted`, `SalesInvoiceCredited`, `SalesInvoiceCreditReversed`. `Credits` holds what partial credit memos credited per line (orders S4); `CreditMemoNo` is set only once the invoice is credited in full (by the last partial memo when they add up), so the status, lookups and issued-number rules treat a partly credited invoice as posted. |
| Credit memo | `sales.credit-memo/{company}:{escaped no}` | `SalesCreditMemoState(CreditMemo, ReversedOn, InternalCorrection, InternalCorrectionVersion)` | Folded by `ApplyCreditMemo` from posted, reversed, marked, unmarked. |
| Invoice draft | `sales.invoice-draft/{company}:{draftId:D}` | `SalesInvoiceDraftState(Content, Status, InvoiceNo)` | Folded by `InvoiceHandlers.ApplyDraft`: `SalesInvoiceDraftSaved` replaces the content (status `Draft`), `SalesInvoiceDraftDiscarded` and `SalesInvoiceDraftPosted` close it and keep the last content. See *Invoice drafts* below. |
| Issued number row | `sales.issued-no/{company}:{sha256(upper(trim(no)))}` | `IssuedNoDocuments` (kind, no) | Sync projection of `SalesInvoicePosted`/`SalesCreditMemoPosted` with an issued number; two postings of one number touch the same row, so they conflict under concurrency. |

Document numbers are escaped with `Uri.EscapeDataString` in the key (a prefix like `2026/` is allowed).

List indexes (ADR 0015): `sales.customer-list` (by name), `sales.customer-lookup`, `sales.invoice-list` (v2, by
posting date, partitions per customer and status), `sales.invoice-lookup` (only invoices not credited),
`sales.credit-memo-list` (v2, partitions per invoice and customer), `sales.credit-memo-lookup` (only standalone
credit memos not reversed), `sales.invoice-draft-list` (v1, open drafts only: by saving date per company and per
customer, and the customer name's sort key). Customer names are indexed as personal text.

## Commands

### Customers

| Command | What it does | Main refusals |
|---|---|---|
| `customer.create` | Version 1 of the record; draws a number from series `C`. Payment terms default to 14 days (`SalesDefaults`). Created by a person, the VAT treatment is in effect; by anyone else it is stored as `PendingVatTreatment`. | `customer.id-required`, `customer.name-required`, `customer.payment-terms-invalid` (0–999), `customer.posting-group-not-found`, `customer.vat-treatment-required` (no silent domestic), `customer.vat-number-required` (EU needs a VAT number), contact and number format codes (`customer.invalid-*`, `*-too-long`), `customer.exists` |
| `customer.update` | Left out keeps, null or blank clears (`Optional<T>`). A change that changes nothing saves nothing. | as create, plus `customer.version-conflict`, `customer.not-found`, `customer.unblock-needs-person`, `customer.vat-treatment-needs-person` (a non-person changing the treatment: the whole update is refused) |
| `customer.restore-version` | Old data as a new version; keeps the number, the blocked flag and the current proposal. No format check, no duplicate warning. | `customer.version-not-found`, `customer.vat-treatment-required` (restoring a version without a treatment), `customer.vat-treatment-needs-person` |
| `customer.propose-vat-treatment` | Sets `PendingVatTreatment`; one at a time. Same as pending or in effect: no-op. | `customer.vat-treatment-proposal-pending`, `customer.vat-number-required` |
| `customer.accept-vat-treatment` | A person makes the proposal the treatment in effect (checked again against the current VAT number). | `customer.vat-treatment-needs-person`, `customer.no-pending-vat-treatment`, `customer.version-conflict` |
| `customer.reject-vat-treatment` | Drops the proposal (anyone). | `customer.no-pending-vat-treatment` |

Create and update return **warnings** (ADR 0023), not refusals, when another customer that is not a natural person
has the same registration or VAT number (`customer.duplicate-registration-number`, `customer.duplicate-vat-number`).
Registration numbers are stored in the form the localization's slot returns (registration-normalisation).
The validator `CustomerHandlers.GenericRestoreGuard` refuses the kernel's generic `record.restore-version` on a
customer record (`customer.restore-through-customer-command`).

### Invoices and credit memos

All four post one balanced journal entry through `Decision.AndPost`, draw their number through `Decision.WithNumber`
(gapless, previewed by a simulation), and emit any dimension registrations the lines needed.

| Command | Compensated by | What it does |
|---|---|---|
| `sales.post-invoice` | `sales.post-credit-memo` | Lines: quantity (> 0, 6 decimals), unit price (≥ 0, 6 decimals), product group, optional tax category and dimensions. Amount = quantity × price rounded half away from zero to the currency's precision. Tax per line by `TaxEngine`; category from the line or `TaxCategoryDefaults.Resolve` (product group default switched by the customer's VAT treatment). Due date = given, else the company's `finance.due-date` rule (#549; built-in: document date + customer's payment terms), asked after the validations and before the number is drawn; `sales.invoice-posted` records `paymentTermsDays` as before and the new member `dueDateRule` (the bound provider, null for the built-in rule or a given date). Optional `quoteId` (carried only; CRM checks it), `issuedNo`, custom fields. A line may name `shipmentNo` and `shipmentLineNo` (orders O2): Sales asks `SalesSlots.ShipmentMatch` and records the match on the posted line (`PostedSalesLine.Shipment`); without a provider the line is refused `sales.shipment-matching-unavailable`. A line's own `supplyDate` goes ahead of the invoice's; a matched line without one takes the shipment's posting date. The three matching members are `[Importance(FieldImportance.Tertiary)]` (#478), so forms show them behind the lines grid's "More line fields" toggle. |
| `sales.post-credit-memo` | `sales.reverse-credit-memo` only when the invoice's lines invoice shipments (OR126); otherwise none (each invoiced quantity is credited once, and again only after such a reversal) | Credits a posted invoice in full: the invoice's lines, rates, tax amounts, treatments, accounts and exchange rate. Only the tax date is its own (`TaxReporting.CreditMemoDates`). Emits `SalesInvoiceCredited` into the invoice's stream. Optional reason (≤ 250) and issued number. Allowed for a blocked customer. Orders O3 (#139, spec orders decision 8, S4): optional `lines` (`SalesCreditMemoLine`: `invoiceLineNo`, `quantity`, optional `returnReceiptNo`/`returnLineNo`) credit named quantities at the invoice line's price, tax rate, exchange rate, account and dimensions; amount and tax are the take round(v × q / Q) of what the line has not yet credited, exactly the rest at the last unit. Refusals: `sales-credit-memo.line-not-found` (`lines[i].invoiceLineNo`), `sales-credit-memo.over-credited` (`lines[i].quantity`, arg `notCredited`; the memo's lines add up), `credit-memo.quantity-invalid`, `sales-credit-memo.return-not-matched` (a return named on a line that invoiced no shipment). Without lines after partial credits it credits what is left of each line (`sales-credit-memo.over-credited` on `lines` when nothing is). Credit memo lines are numbered 1, 2, … in the memo's order; `SalesInvoiceCredited.Lines` records the invoice line each credits with its amount and tax in the accounting currency; the credit that takes a line's last unit takes the rest of the line's accounting share, so AR, revenue and tax end at exactly 0 (review m5); the tax base in the accounting currency (`BaseAccounting`, on the tax line) follows the same rest rule (review m-e). `PostedShipmentMatch` carries the named return. The reversal of a partial memo posts its entry negated with exactly the accounting amounts it posted and gives the quantities back to the invoice lines; Orders undoes what the memo did on shipments and returns; a whole-invoice O2 memo on a shipment row stored before O3 and never rebuilt has no such record, so Orders takes all its lines again. |
| `sales.post-standalone-credit-memo` | `sales.reverse-credit-memo` | Own lines like an invoice, posted negated. Requires `originalInvoiceNo` (≤ 50); `originalInvoiceDate`, when given, is the rate date of the tax engine and must not be after the credit memo. Rate of its own posting date for a foreign currency. Optional `issuedNo`, validated and unique like a credit memo's (#423). |
| `sales.reverse-credit-memo` | none | A standalone credit memo, or (orders OR126) the credit memo of an invoice whose lines invoice shipments; once, not before it. The latter also emits `sales.invoice-credit-reversed` into the invoice's stream, so the invoice is no longer credited, and orders' contributor matches the shipments again. Posts its entry negated under the same number on the given date; tax lines carry the reversal date as tax date. Emits `SalesCreditMemoReversed` (with the memo's `issuedNo`) into the credit memo's stream; the issued number stays taken. Refused `credit-memo.marked-internal-correction` (suggesting `sales.unmark-internal-correction`) while the memo is marked, and `sales.issued-no-duplicate` on `creditMemoNo` (arg `no`, the holder) when another live document now holds the credited invoice's issued number (#194, O2 review M1, M2). |

Main refusals: `invoice.no-lines`, `invoice.line-required`, `invoice.description-required`, `invoice.quantity-invalid`,
`invoice.unit-price-invalid`, `invoice.amount-too-large` (overflow), `invoice.nothing-to-post` (all lines zero),
`invoice.due-date-before-document-date`, `customer.not-found`, `customer.blocked` (suggests unblocking only to a
person), `invoice.not-found`, `invoice.already-credited`, `credit-memo.before-invoice` (posting date, document date or
a line's tax point before the invoice's), `credit-memo.reason-too-long`, the `credit-memo.*` line codes for standalone
credit memos (a standalone line that names a shipment is refused `sales.shipment-matching-unavailable`, #194 O2
decision 8), `credit-memo.original-invoice-no-required`, `-too-long`, `credit-memo.original-invoice-after-credit-memo`,
`credit-memo.not-found`, `credit-memo.credits-an-invoice`, `credit-memo.already-reversed`,
`credit-memo.reverse-before-credit-memo`, plus finance's codes for currency, accounts, tax and dimensions.
`sales.post-credit-memo` and `sales.reverse-credit-memo` require a reason (`[RequiresReason]`).

**Issued numbers** (`IssuedNumbers`): normalized to NFC, Unicode format characters removed, trimmed; empty is none;
at most 50 characters (`sales.issued-no-too-long`); never a number the company's own `SI` or `SC` series could draw
(prefix followed by digits only: `sales.issued-no-series-number`); unique, case-insensitive, among the company's
invoices that are not credited and its credit memos, standalone ones included, reversed or not
(`sales.issued-no-duplicate`, naming the holder; the next step "credit it first" is offered only when the holder is
an invoice). A credit memo cannot take the issued number of the invoice it credits. Spec:
[issued-numbers-and-annex-warnings](../../specs/issued-numbers-and-annex-warnings.md) sections 2 and 2b.

**Ledger posting** (`InvoiceHandlers.Build`). Line 0 is always the receivables line; revenue lines are grouped by
(sales account, dimensions); tax lines by (tax account, category, rate, tax date).

| Document | Receivables (customer group) | Revenue (customer group × product group) | Output tax (category's payable account) |
|---|---|---|---|
| Invoice | debit total, party `customer/{id}` | credit net | credit tax |
| Credit memo, standalone credit memo | credit total, party | debit net | debit tax |
| Reversal of a standalone credit memo | debit total, party | credit net | credit tax |

Only `Normal` treatment posts tax to an account; zero-rated, exempt and reverse-charge lines carry a tax line with no
account. In a foreign currency each line keeps its source amount and is posted at the rate (document rate for an
invoice and standalone credit memo, the invoice's rate for a credit memo, the memo's rate for a reversal), rounded per
line; the receivables line balances the entry. A tax line whose tax date differs from the posting date carries that
date. The receivables line names the customer by party reference only, never by name (ADR 0024).

### Internal correction marks

| Command | What it does | Refusals |
|---|---|---|
| `sales.mark-internal-correction` | Emits `SalesInternalCorrectionMarked(creditMemoNo, invoiceNo, version)` into the credit memo's stream. Already marked: no-op. | `credit-memo.not-found`, `credit-memo.internal-correction-standalone`, `internal-correction.memo-reversed` (a reversed memo), `credit-memo.internal-correction-issued-elsewhere` (the invoice or the memo has an issued number); EInvoicing adds `e-invoice.internal-correction-e-invoiced` |
| `sales.unmark-internal-correction` | Emits `SalesInternalCorrectionUnmarked`. Not marked: no-op. | `credit-memo.not-found` |

Both require a reason. They post nothing.

## Events

| Event | Consumers |
|---|---|
| `sales.invoice-posted` | Payments (`SalesItems`: open items), Documents (render, `documents.document-issued`), EInvoicing (auto-send contributor and outbound worker), TaxReturns (tax lines), CRM, Contracts and Projects billing; this module's issued-number projection |
| `sales.credit-memo-posted` | Payments, Documents, EInvoicing (auto-send only for a credit memo of an invoice), TaxReturns; issued-number projection |
| `sales.credit-memo-reversed` | Payments, TaxReturns |
| `sales.invoice-credited` | this module's invoice state only |
| `sales.invoice-draft-saved`, `-discarded`, `-posted` | this module's draft state and list only; a partner's WebAssembly contributor of `sales.post-invoice` sees the closing event among the decision's events |
| `sales.internal-correction-marked` / `-unmarked` | TaxReturns (`TaxReturnHandlers`: pairs left out of per-document annexes, and re-checks of filed periods) |

## Read side

| Name | Kind | Shows |
|---|---|---|
| `customer` | record | Customer with history, attachments, related invoices and credit memos; actions: new invoice, new standalone credit memo, edit, accept and reject VAT treatment (shown while a proposal is pending), restore version. |
| `sales-invoice` | record | Invoice with history, journal, attachments, related credit memos; action "Credit" while status is `posted`. Status `posted` or `credited`. |
| `sales-credit-memo` | record | Credit memo with history and journal; action "Reverse" only for a standalone one that is `posted` (not `reversed`). |
| `customer.list` | query | Customers by name; search over name, registration and VAT number; each row's balance from the ledger (`BalancesAsync` on the customer party), so anything posted to the customer counts. A row has the country and `unknownCountry`, true for a stored code that is not known (`CountryCodes`, #903); filter `unknownCountry`. The customer forms pick the country from Finance's lookup `country` (#1014). |
| `sales.invoice-list` | query | Filters customer, status, posting-date range; search over number, customer name, issued number. |
| `sales.credit-memo-list` | query | Filters customer, invoice, posting-date range; search adds the invoice number. |
| `sales-invoice-draft` | record | An invoice draft with history (no journal, attachments or document); actions *Open in the invoice form* and *Discard draft* while `status` is `draft`. See *Invoice drafts*. |
| `sales.invoice-draft-list` | query | Open drafts, newest save first; filter customer (no picker); search over customer name and reference. |
| lookups | `customer`, `sales-invoice` (not credited), `sales-credit-memo` (reversible) | Pickers for forms. |

Views (forms and grids) are JSON in `SalesViews`. The two customer forms have two sections, the command's other fields and
then *Address* / *Aadress* (#503). A form with sections hides an optional field that it does not place, so a new member of
`customer.create` or `customer.update` needs a place there; `CustomerFormViewTests` fails until it has one. The *Edit*
action of `customer` takes its prefill from a list in `SalesReads`, which a new member has to join too.

**Record existence probe (#745).** `customer` says `GuidIds`: its read parses the id as a GUID and keys it in "D"
format, so the kernel's key-form probe (provenance sources, the activity log's record filter) finds the record by any
spelling of the GUID, from one state row, never running the full read.

## The buyer's address on a document (#503)

Spec [invoice-logo-and-address](../../specs/invoice-logo-and-address.md), increment A.

- `sales.post-invoice` and `sales.post-standalone-credit-memo` put the six address values into the party snapshot, and
  `PrintedAddress`, the line the document prints (`BuyerAddresses.Printed`, see [Modules.Finance](Modules.Finance.md)).
  The company's country, which decides whether the buyer's is printed, comes from the company's state.
- `sales.post-credit-memo` and `sales.reverse-credit-memo` copy the snapshot of the document they are about, so they
  carry the same line after the customer has moved.
- `street2` and `region` are personal data like `city`: sealed in the commands, the customer's record and the snapshot
  (`PrintedAddress` with it), part of the export, and `[erased]` after an erasure. The country is not personal data: it
  stays on the customer's record, but in the snapshot, which is sealed as a whole, it reads `[erased]` too.
- An erasure does not reach the copies outside this module, and the export does not list them: the buyer that a sent
  e-invoice keeps in plain text (#897, [Modules.EInvoicing](Modules.EInvoicing.md), *Known limits and follow-ups*), and
  stored PDFs ([personal-data](../../specs/slice-4/personal-data.md), *Not in this increment*).
- `customer.create` leaves `street2` and `region` out of its JSON while they are null, so a command without them keeps its
  canonical JSON and fingerprint.
- Nothing was migrated. An event stored before #503 reads without a line and prints its `address` alone, as it did, also
  when its snapshot has a city.
- The records show the parts: `street2` and `region` on the customer, `customerStreet2` and `customerRegion` on the
  invoice and the credit memo.

## Extension points

- Fills `PersonalDataSlots.Subjects` (`CustomerPersonalData`): a customer is a natural person when marked so, or,
  unmarked, when it has neither a registration nor a VAT number, or when a module before it said so, whose linked subjects
  stay (#909).
- Three line explainers: `TaxLineExplainer` (category, treatment, rate, rate valid from, tax date, base, default
  source), `PartyLineExplainer` (the party snapshot on the receivables line), `PostingLineExplainer` (posting group,
  due date, payment terms and, when a bound rule gave the due date, `document.due-date-rule` with the provider's title on the receivables line; source lines and setups on revenue lines; currency facts).
- Reads finance's slots through `PartyDetails` (registration number form and format checks per country) and
  `TaxCategoryDefaults` / `TaxEngine` (rates, tax point, reporting date). A localization changes these, not this module.
- Other modules hook its commands: EInvoicing adds a validator to `sales.mark-internal-correction` and contributors to
  `sales.post-invoice` and `sales.post-credit-memo`; CRM validates and fills `quoteId`; Orders adds contributors to
  `sales.post-invoice`, `sales.post-credit-memo` and `sales.reverse-credit-memo` (cost of goods sold against shipped
  not invoiced).
- The `sales-invoice` record (`SalesInvoiceView`) carries `dueDateRule` (`[Hidden]`, last member), the posted event's
  `dueDateRule`, so the web shows *Due date rule: {title}* under the due date without a second call
  ([spec](../../specs/reservation-due-date-numbering-rules.md) Model §4, RDN58b, #626).
- Declares `SalesSlots.ShipmentMatch` (chained from null; Orders provides it, a later provider keeps its errors, #909) and the lookup names
  `sales-shipment-to-invoice` and `sales-shipment-line-to-invoice`, which Orders registers.

- Asks Finance's decision rule `finance.due-date` (`DueDates.Decide`) for an invoice posted without a due date (#549).
  `skill.md` (shipped with the module) tells an agent to leave `dueDate` out unless the person or the document states
  it, and that changing the binding is a person's job.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `sales.post-invoice` (kind `sales.invoice`, default SI; document date = `documentDate ?? postingDate`, the posting date, the customer, the document currency), `sales.post-credit-memo` and `sales.post-standalone-credit-memo` (`sales.credit-memo`, SC) and `customer.create` (`customer`, C; no dates). The issued-number check (`IssuedNumbers.CheckForm`) also refuses an issued number in the form of a family member of SI or SC (a `member` or `legacy` entry of the prefixes record), so it reads that record. Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

None. The module has no worker and no external channel.

## Invariants

| Invariant | Proved by |
|---|---|
| Every entry balances; replay rebuilds identical state; the receivables line is the invoice total in the base currency; each customer's receivables balance is the total of its uncredited invoices; every credit memo is its invoice's entry negated line by line; `SI` and `SC` have no gaps | `SalesPropertyTests.Random_invoices_and_credit_memos_keep_the_sales_ledger_invariants` |
| No two documents that are not credited invoices share an issued number; refusals name the holder; retries are duplicates | `IssuedNumberPropertyTests`, `IssuedNumberPostgresTests` (concurrency) |
| Only a person changes a customer's treatment in effect; simulate equals commit at every step; a customer created by a non-person has no treatment until a person acts | `VatTreatmentPersonOnlyPropertyTests` |
| Standalone credit memos and reversals | `StandaloneSalesCreditMemoTests` (SCM40–SCM44, SCM60, SCM71–SCM72) |
| Simulate and commit run the same path | `SalesKernelParityTests` |
| A one-text customer's snapshot has the values it had before #503; any other's has the expected line or none; no later change of the customer changes a posted snapshot; replay and simulate agree | `BuyerAddressPropertyTests` |
| After an erasure every text of a customer's address reads `[erased]` in its record, which keeps the country, and in the snapshots of its posted documents; on PostgreSQL no table holds the second line or the region in plain text, before or after. Not covered: the copies in a sent e-invoice (#897) and in stored files | `BuyerAddressPersonalDataTests` |
| Internal correction marks and their effect on annexes | `NewDay.Modules.TaxReturns.Tests/AnnexInternalPairs` (`MarkingTests`, `InternalPairsPropertyTests`) |
| Invoice drafts DR100–DR107: at most one posting per draft, in the step of exactly one invoice; saves and discards touch nothing else; a draft adds only its closing event and its stream to a posting; the net is the sum of the rounded lines; a record sent back unchanged changes nothing; replay and PostgreSQL agree with the in-memory kernel | `InvoiceDrafts/InvoiceDraftPropertyTests`, `InvoiceDrafts/InvoiceDraftPostgresTests` (concurrent posts, saves and discards of one draft) |

## Person text on sales lines (#508)

Spec [invoice-line-person-names](../../specs/invoice-line-person-names.md).

- `SalesLine` and `PostedSalesLine` carry `personText` (`LinePersonText`: `subjectKind`, `subjectId`, `text`). `text` is
  `[PersonalData(Document = true)]` with `KindMember`: sealed `pd1:d:` with the subject's document key, kept for the
  retention period, `[erased]` after erasure. `description` stays plaintext.
- `sales.post-invoice` and `sales.post-standalone-credit-memo` check each person text before the kernel seals:
  `sales.person-text-invalid` at `lines[i].personText.subjectKind` (a valid kind), `.subjectId` (set, and known to
  `PersonalDataSlots.Subjects`) or `.text` (set).
- `sales.post-credit-memo` checks nothing of its own: it copies the invoice's person texts, and a line whose text is
  erased loses it (`personText` null).
- Display rule `SalesLineText.Display(description, personText)`: the person text unless null or erased, else the
  description. The invoice and credit memo records, their lists and the document model show it.

## Invoice drafts (#350)

Spec [sales-invoice-drafts](../../specs/sales-invoice-drafts.md). Code: `InvoiceDrafts.cs` (contracts),
`InvoiceDraftHandlers.cs` (handlers, part of `InvoiceHandlers`), `InvoiceDraftReads.cs` (record, list, index).

- **`sales.save-invoice-draft`** (`SaveSalesInvoiceDraft`). Without `draftId` it creates a draft whose id is the
  command's own; with it, it replaces the open draft's content, and `draftVersion` must be the stream's current version.
  Checked in this order: the company; with a `draftId` the *draft check*, alone; then together the customer
  (`customer.not-found`), each given line (`invoice.line-required` for a null line; a given quantity or unit price has
  the posting's limits, `invoice.quantity-invalid` / `invoice.unit-price-invalid`) and a given currency, which must
  exist (`currency.not-found`; no exchange rate is needed). Nothing else is checked until posting (product groups, tax
  categories, dimensions, shipments, dates, quote, issued number). Blank texts are stored as null, everything else as
  typed; a null currency stays null ("decide at posting"). `Net` is the sum of quantity × price per line that has both,
  each rounded half away from zero to the decimals of `NetCurrency` (the given currency, else the base currency);
  `invoice.amount-too-large` when the sum overflows. Custom values use the `sales-invoice` entity with a partial slot
  (`[CustomFields(..., Partial = true)]`): a key left out keeps the stored value, null clears it
  (`CustomFields.Apply`). The saving date is the kernel's UTC date (`[ServerFilled, ClockDate] On`). A save whose
  content equals the stored one (saving date and name aside; amounts by value, so 3.00 is 3; no dimensions and an empty
  list alike) emits nothing. Lines take no person text.
- **`sales.discard-invoice-draft`** (`DiscardSalesInvoiceDraft`): the company, the draft check, one
  `sales.invoice-draft-discarded`.
- **`sales.post-invoice` with `draftId` and `draftVersion`**: right after the company check it runs the draft check, a
  failure returned alone; the rest of the handler is unchanged (the invoice is posted from the command's content, not
  the draft's), and an accepted posting also emits `sales.invoice-draft-posted(draftId, invoiceNo)` to the draft's
  stream, after `sales.invoice-posted` and any dimension registrations. Both members are `[Hidden]` and
  `JsonIgnore(WhenWritingNull)`, so a posting without a draft keeps its canonical JSON and fingerprint.
- **Draft check** (`InvoiceHandlers.OpenDraft`), first failure only: `sales.invoice-draft-not-found` (`draftId`),
  `sales.invoice-draft-closed` (`draftId`, args `status` and, when posted, `invoiceNo`; suggests
  `sales.save-invoice-draft`), `sales.invoice-draft-version-required` (`draftVersion`),
  `sales.invoice-draft-version-conflict` (`draftVersion`, arg `version`). The draft is read with
  `IReadContext.GetWithVersion`, so the read is in the step's read set: of two postings, or a posting and a save or
  discard, of one draft only one commits (K7).
- **Personal data.** `SalesInvoiceDraftSaved.CustomerName` is `[PersonalData("customer", nameof(CustomerId))]`, sealed
  under the customer's master key. The kernel refuses (`personal-data.subject-erased`) a step that would store an erased
  customer again (a changed save, a posting); discarding, a save that changes nothing and a save that moves the draft to
  another customer are accepted.
- **Reads** (`InvoiceDraftReads`). Record `sales-invoice-draft` (`SalesInvoiceDraftView`, `GuidIds`, title the
  customer, status `draft` / `posted` / `discarded`, history): the content as stored, `netCurrency` hidden, each line's
  `amount` when it has a quantity and a price (rounded as the net), `quoteId` as a reference to the `sales-quote`
  record (as on `sales.post-invoice`), `invoiceNo` once posted (a reference to the `sales-invoice`), and `custom` (`[Hidden]`,
  contract type `custom`) without the values of fields the company has removed since, so the content can be sent back.
  Actions while `draft`: `sales.post-invoice` (*Open in the invoice form*, prefilled `draftId` from `$self`,
  `draftVersion` from `$version` and every content member) and `sales.discard-invoice-draft`. Query
  `sales.invoice-draft-list` over list index `sales.invoice-draft-list` (v1): only open drafts have entries, so a closed
  draft leaves the list. Partitions: the company and `customer` by `ListKeys.Date(savedOn)`, and `sort:customerName` by
  the name's collated prefix (`ListKeys.PersonalText`). Rows are ordered by the sort key, then by the draft id in the
  sort's direction (newest first by default, so ties come in descending id order).
- **Scope.** Both commands fall under `sales.post` (pattern `sales.*`); no decision rule is added (ADR 0041).
- Test-author decisions taken over (issue #350): a missing company is refused alone first; blank line texts, product
  groups and tax categories are stored as null, other texts as typed; the record's `invoiceNo` is a reference to the
  `sales-invoice`; no limit beyond the posting's; a retry after a lost answer reuses the command id; optional members
  may be absent or null. One was changed: the test author chose ties in the list by id ascending, but here they follow
  the sort's direction, as on every document list (`ListIndexReads.DocumentScan`). DR50 allows either, and only this
  way is a descending sort the exact reverse of the ascending one; the default, newest first, is `savedOn` descending.

## Known limits and follow-ups

- Sales setup per company does not exist yet: payment terms default to 14 days in code (ADR 0009 item 6).
- A credit memo credits a posted invoice in full only; partial credit of a New Day invoice is not built
  (standalone-credit-memos open question 7).
- A standalone credit memo is never issued from New Day (no PDF, e-mail or e-invoice; open question 8).
- An issued number cannot be changed after posting; payment matching by issued number comes later.
- Custom field values are not reached by personal-data erasure and export yet.
- Vendors have no second address line or region: no document of ours prints a vendor's address.
- `naturalPerson` is not in the *Edit* prefill or the customer's record view, so the form opens it empty; left empty, it
  is not sent and keeps its value.
- Invoice drafts: a renamed customer's draft shows the old name until a save changes something; a required custom field
  that has a value in a draft cannot be emptied again (`schema.value-required`); the draft list's customer filter is not
  a picker (not in the table of spec filter-pickers).

## Language-aware lists (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md) (LV94, LV95, LV98–LV101). `sales.customer-list` (v2) keys the name's three-character prefix in the
company's collation; `sales.customer-lookup` (v3) displays in that order and folds its word keys; the `customerName`
sort partitions of `sales.invoice-list` (v3) and `sales.credit-memo-list` (v3) are collated; `sales.invoice-lookup` (v4)
and `sales.credit-memo-lookup` (v2) fold their word keys. Search on the lists and lookups is accent-insensitive
(`pohja` finds *Põhja Puit OÜ*). In an Estonian company customers sort Š, Z, Ž before T and Õ, Ä, Ö, Ü after W.

**Reads ahead (#786, [ADR 0047](../../adr/0047-prefetch-hint.md)).** `sales.post-invoice` names the company, the customer and the customer's personal data subject before it reads them, so they are loaded together. A hint only: the reads recorded and every outcome are the same.

## Global search (#122)

Spec [global-search](../../specs/global-search.md). The module declares the search source `customer` (`SalesReads.CustomerCard`, list index
`search.customer`, see [Kernel](Kernel.md#search-indexes-122)). A hit's title is the name and its detail the number and the
registration number (`C-0001 · 10000001`). It is found by its number (whole, from its start or from a later word start) and, as
personal terms, by name, registration number, VAT number and e-mail. A registration or VAT number typed whole, in any
spelling `PartyDetails.Key` treats as the same, is also read from the party number index (`sales.customer-number-index`), which
holds no natural person's numbers; a natural person is found by theirs through the three-character group of the text; the source declares
`PersonalTerms` for it. An erased customer
is found by nothing. Raise `CustomerSearchVersion` when the card changes.
Proved by `PartySearchTests`, `PartySearchPropertyTests`, `SearchGroupTests` and `SearchReadBoundTests`.
