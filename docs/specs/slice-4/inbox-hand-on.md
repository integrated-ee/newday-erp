# Slice 4 — inbox hand-on: e-invoices to e-invoicing receive, bank statements to an import proposal

**Goal.** An inbox item the classifiers sorted as an e-invoice is received by e-invoicing exactly as if the operator
channel had brought it, with the item as its evidence and provenance, and the inbox item is done with a link to the
inbound e-invoice. An item sorted as a bank statement becomes a **pending bank import** a person confirms or rejects:
nothing reaches the bank books without a person. Everything else stays in the inbox. Handing on is idempotent per item
(retries, redelivery, two workers), decided by the item's recorded structural kind only (design rule 7), and a refusal
(a duplicate e-invoice number, an unknown bank account IBAN) leaves the item open with the refusal recorded on it.

**Status.** Draft by the hand-on test author, 2 Dec 2026 (issue #334, follow-up of #112). Revised the same day after the
code review of #334 (§4, IN93–IN108, behaviour decided by the orchestrator: open question 11 (f), (h)). Agents build from it;
Villem reviews afterwards. Sources: `docs/specs/slice-4/inbound-channels.md` (open question 4, "Not in this increment"),
`docs/specs/slice-3/e-invoicing.md` §6 and open questions 11, 20, 28, 30, `docs/specs/slice-3/bank.md` §2 and open
question 20; design doc *Integrations → Inbound channels for agents*, main tab *Untrusted input and prompt injection*.

**Issue.** #334. Depends on #112 (inbound channels), #85 (receive e-invoices), #68 (bank statement import).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or call · **Then** events,
records or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns the same
events and writes nothing (design rule 3). Worker scenarios run the worker over a kernel that simulates every command
it issues before executing it and checks both agree.

**Test data.** Tenant and company of `TestContexts.Default` ("Demo OÜ", 12345678, EUR, EE) with the Estonian pack;
modules finance, sales, purchasing, payments, bank, documents, inbox, e-invoicing, `Localization.EU`,
`Localization.EE`. Vendor **V** "Kontoritarbed OÜ" (10000002, EE100000002). Bank account **LHV** (IBAN
`EE367700771000000001`, G/L 1020). Files: **D1x** = the e-invoicing spec's D1 (V's invoice A-1001, 3 Nov, 421.60)
written by `PeppolBisBillingFormat` (classified `e-invoice`, `peppol-bis-billing-3`); **D2x** = another invoice
A-1001 from V (issued 4 Nov; other bytes); **U1** = the inbound-channels spec's UBL root-only file (classified
`e-invoice`, unreadable for e-invoicing); **S1** = the inbound-channels spec's camt.053.001.02 statement `LHV-IN-1`
of LHV (5 Nov, opening 100.00, one line −2.50 `F1`, closing 97.50); **S9** = S1 for IBAN `EE231010220000000001` (no
bank account has it); **P1** = the inbound-channels PDF. An item is received as in IN1 (upload, person `test-user`)
or IN2 (mailbox, M1), with the kind and format the installed classifiers give.

## How it fits together

- **Two workers, each in the module that owns the target.** The inbox lives in the documents assembly, which
  e-invoicing and bank build on, so it cannot call them. `EInvoiceInboxWorker` (e-invoicing module) hands on items of
  kind `e-invoice`; `BankInboxWorker` (bank module) items of kind `bank-statement`. Each reacts to a committed
  `inbox.item-received`, and to an `inbox.item-reopened` of an item of its kind (IN96, IN97)
  (`HandleAsync(recorded)`, at least once, I/O allowed: it reads the stored bytes), and issues
  commands as its system actor: `e-invoicing.inbox` and `bank.inbox`. Any other event or kind is `Ignored`. The server
  subscribes both per tenant, like the outbound e-invoice worker. Outcomes (`InboxHandOnOutcome`): `Ignored`,
  `HandedOn` (an e-invoice was received), `Proposed` (a bank import is pending), `NotNew` (the item is done or
  dismissed: nothing done), `AlreadyHandedOn` (the command was a retry: the kernel's duplicate, or its derived id was
  used), `Refused` (the refusal was recorded), `AlreadyRefused` (the item has a recorded refusal: nothing done).
- **Structure decides, never text.** Which worker acts is decided by the item's recorded `kind` (IN40), never by
  reading the file again for a decision; a worker never re-classifies. The bytes are read only to parse typed fields
  with the installed format, exactly as the operator channel (`EInvoiceFormats.Read`) and the statement upload (the
  `IBankStatementFormat` whose code is the item's `format`) do. Subject, body and file text never reach a decision.
- **One commit hands on and completes.** `e-invoice.receive` and `bank-import.propose` take an optional (receive) or
  required (propose) inbox item. With one, the handler checks the item (pure, from state) and, after its own events,
  emits `inbox.item-completed` (item, record) on the item's stream in the same commit, so an item is never half handed
  on. Checks, in this order: the item exists in the company (`inbox.item-not-found`, `inboxItemId`); it is `new`
  and was never completed before, by a hand-on or by a person (`inbox.item-not-new`, `inboxItemId`: an item completed
  and reopened is `new` for people but not for a hand-on, IN106; for `bank-import.propose` an item that already has a
  proposal stays `bank-import.exists`, IN79); it is the file the command carries and of the right kind
  (`inbox.hand-on-mismatch`, `contentSha256`); for `bank-import.propose`, the format is the item's recorded format
  (`inbox.hand-on-mismatch`, `format`, IN100).
- **Derived ids, so a retry is a retry.** From the tenant, company and item id: the inbound e-invoice id
  `EInvoiceInboxWorker.InboundId` (= `EInvoiceInboundWorker.InboundId(tenant, company, "inbox", item "D")`), the
  receive's command id `EInvoiceInboxWorker.ReceiveCommandId` (= `EInvoiceInboundWorker.ReceiveCommandId(...)` with
  the same arguments), the proposal's command id `BankInboxWorker.ProposeCommandId`, and the refusal's command id
  `InboxIds.HandOnRefusalCommandId(tenant, company, item)`. The bank proposal's id **is** the item id, so an item has
  at most one proposal.
- **Before anything, the worker reads the item.** Not `new` → `NotNew`; a refusal recorded → `AlreadyRefused`; in
  both cases nothing is read or written.
- **Refusals stay on the item.** When the hand-on command is refused for anything but `inbox.item-not-new` or a retry
  (`kernel.command-id-reused`), the worker records `inbox.record-hand-on-refusal` (internal) →
  `inbox.hand-on-refused` (item, the refused command's name, the errors as code, field and rule — never messages, so no
  received text is copied — at most the first 50 of them, and the number of errors the command had, IN99). The item
  stays `new`, its state and record show the refusal, and no worker hands it on again: a person handles it (dismiss
  it, or complete it naming a record). Damaged stored bytes are a refusal too (IN93); a failure that is not a refusal
  (database, content store, kernel conflict) is retried and, when it never stops failing, recorded as a refusal
  `inbox.hand-on-failed` (IN94, IN95), so nothing is left `new` without a sign. *[#1061]* A failure of the moment, such as a
  database that is away or a kernel conflict, is no attempt and is waited for; the log has an error each hour.
- **Provenance.** The worker's command context carries the reason "Hand on an inbox item" and the sources `inbox-item`
  (the item id "D"), `file` (the item's hash, `sha256:` + hash, labelled with the file name) and, for a mailbox item,
  `email` (the item's message id, `sha256:` + the raw message's hash). The inbound e-invoice names the item
  (`inboxItemId`), its channel is `inbox` and its message id the item id, so the mail's sender and authentication
  stay one link away on the item.
- **A bank import proposal is a record in the bank module** (stream `bank.import-proposal/{company}:{item id}`):
  the file's hash and format and, per statement in the file, the bank account (found by the statement's IBAN through
  the account-by-IBAN index), IBAN, statement id, dates, currency, balances and lines, exactly the fields of
  `bank-statement.import`. Status `pending` → `confirmed` (`bank-import.confirm`, a person) or `rejected`
  (`bank-import.reject`, with a reason). Confirming imports every statement of the file as `bank-statement.import`
  would, in the same commit; the compensating command of a confirmed import is `bank-statement.void` per statement
  (B20), of a proposal `bank-import.reject`.

## 1. E-invoice items (`EInvoiceInboxWorker`, `e-invoice.receive` with `inboxItemId`)

`e-invoice.receive` and `e-invoice.received` gain the optional member `inboxItemId` (reference `inbox-item`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN60 | V; D1x mailed (item kind `e-invoice`, format `peppol-bis-billing-3`, by `inbox.mailbox`) | The worker handles the item's `inbox.item-received` | One commit as `e-invoicing.inbox` (system) with command id `ReceiveCommandId`: `e-invoice.received` on `e-invoicing.inbound/{company}:{InboundId}` (channel `inbox`, message id = the item id "D", the item's hash and length, format `peppol-bis-billing-3`, the parsed D1: number A-1001, total 421.60; no problems; vendor V matched by registration number; `inboxItemId` = the item), then `inbox.item-completed` (item, `e-invoicing.inbound/{company}:{InboundId}`); item `done` with that record; inbound status `received`; outcome `HandedOn` with the item and record. The audit record's provenance has the sources `inbox-item` (item id), `file` (`sha256:` hash) and `email` (M1's message id, `sha256:` of the raw message) |
| IN61 | D1x uploaded by `test-user` | Worker | As IN60; the provenance has `inbox-item` and `file` but no `email` source |
| IN62 | IN60 | The event is delivered again; another worker handles it at the same moment (PostgreSQL); the first worker committed but crashed before reporting, then the event comes again after a person reopened the item | `NotNew` or `AlreadyHandedOn`; one `e-invoice.received` and one `inbox.item-completed` for the item, whatever the order; a reopened item is not handed on again (its derived receive id is a retry) |
| IN63 | IN60 (D1x handed on) | D2x arrives (A-1001 from V, other bytes); worker | `e-invoice.receive` is refused `e-invoice.duplicate-number` (`invoice.number`); the worker records `inbox.hand-on-refused` (D2x's item, `e-invoice.receive`, [`e-invoice.duplicate-number`, `invoice.number`]) as `e-invoicing.inbox` with id `HandOnRefusalCommandId`; D2x's item stays `new` with the refusal; no second inbound e-invoice; outcome `Refused` with the errors. Delivered again → `AlreadyRefused`, nothing written |
| IN64 | D1x received earlier through the operator channel (`e-invoice.receive`, channel `ee-operator`) | D1x arrives in the inbox; worker | Refused `e-invoice.duplicate-file` (`contentSha256`), recorded on the item as IN63; one inbound e-invoice |
| IN65 | U1 mailed (kind `e-invoice`, no invoice e-invoicing can read) | Worker | Handed on all the same (nothing received is dropped, e-invoicing N43): `e-invoice.received` with no invoice, at least one problem, status `unreadable`, `inboxItemId` = the item; the item done linking to it; outcome `HandedOn` |
| IN66 | D1x with seller registration 99999999 and VAT number EE999999999, neither of them any vendor's (the invoice stays valid: its standard-rated lines need the seller's VAT number, EN 16931 BR-S-02) | Worker | Received with no vendor (status `received`, no problems, unmatched, N40); handed on |
| IN67 | — | `e-invoice.receive` naming an unknown item; a dismissed item; the item of another file (another hash) or of kind `other`; with channel `inbox` but no item; with an item but channel `fake` or a message id other than the item id | `inbox.item-not-found` (`inboxItemId`); `inbox.item-not-new` (`inboxItemId`); `inbox.hand-on-mismatch` (`contentSha256`) twice; `inbox.hand-on-mismatch` (`inboxItemId`); (`channel`); (`messageId`). Nothing written |
| IN68 | An e-invoice item | Receive it without an item, through the operator channel, as today | `e-invoice.received` with `inboxItemId` null; the inbox item stays `new` (only a hand-on naming it completes it) |

## 2. Bank statement items (`BankInboxWorker`, `bank-import.*`)

`bank-import.propose` (internal): inbox item, the file's hash, format, statements (IBAN, statement id, from, to,
currency, opening, closing, lines as `bank-statement.import`). `bank-import.confirm`: proposal id. `bank-import.reject`:
proposal id, reason. Propose and confirm check each statement with the rules of `bank-statement.import` (the bank
account found by the statement's IBAN: `bank-account.not-found` on `iban`; then B6, B12–B17), reporting each error
with the field prefixed by the statement's place in the file: `statements[1].closingBalance`. *Amended by
[bank-entry-rules](../bank-entry-rules.md) (#549):* both ask the decision rule `bank.entry-proposal` through the import
handler for each open, non-duplicate entry, and a rule refusal of `bank-import.propose` is recorded on the item like any
refusal (BER31).

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN70 | LHV; S1 mailed (kind `bank-statement`, format `camt.053`) | The worker handles the item's `inbox.item-received` | One commit as `bank.inbox` (system) with command id `ProposeCommandId`: `bank.import-proposed` on `bank.import-proposal/{company}:{item id}` (proposal id = item id, the item, S1's hash, `camt.053`, one statement: LHV, `EE367700771000000001`, `LHV-IN-1`, 5–5 Nov, EUR, 100.00, 97.50, one line 5 Nov −2.50 bank reference `F1`), then `inbox.item-completed` (item, `bank.import-proposal/{company}:{item id}`); proposal `pending`; item `done`; **no** `bank.statement-imported`, no bank entry, no journal entry; outcome `Proposed` with the record. Provenance as IN60 |
| IN71 | IN70 | A person: `bank-import.confirm` | `bank.import-confirmed` (proposal, [LHV `LHV-IN-1`]) on the proposal's stream, then exactly the events `bank-statement.import` of S1 gives (B10: `bank.statement-imported`, one `bank.entry-imported` with its proposal), in file order; proposal `confirmed` |
| IN72 | IN70 | An agent or the system confirms; confirm an unknown proposal; confirm again after IN71 or after IN73 | `bank-import.needs-person` (`proposalId`), nothing imported; `bank-import.not-found` (`proposalId`); `bank-import.not-pending` (`proposalId`). *[erratum #859]* The person rule is the kernel's now ([ADR 0063](../../adr/0063-person-only-commands.md)) and comes before anything is read: an agent gets it as the only error, also for an unknown proposal or one already confirmed or rejected. A person with no known sign-in time gets it too, a follow-up gets `kernel.person-only-in-follow-up`, and a schedule cannot hold the command |
| IN73 | IN70 | A person or an agent: `bank-import.reject`, reason "not our bank" | `bank.import-rejected` (proposal, reason); status `rejected`; nothing imported. A blank reason → `bank-import.reason-required` (`reason`); rejecting a confirmed or rejected proposal → `bank-import.not-pending` |
| IN74 | IN70; then S1 imported by upload (`bank-statement.import`) before anyone confirms | Confirm | `bank-statement.duplicate` (`statements[0].statementId`): confirm checks every statement again as import does (B12–B17, duplicates, blocked account); the proposal stays `pending` for a person to reject |
| IN75 | LHV; S1 already imported | S1 arrives in the inbox; worker | `bank-import.propose` refused `bank-statement.duplicate` (`statements[0].statementId`); recorded on the item (`inbox.hand-on-refused`, `bank-import.propose`); item `new`; outcome `Refused` |
| IN76 | No bank account has S9's IBAN | S9 arrives; worker | Refused `bank-account.not-found` (`statements[0].iban`) and recorded on the item; outcome `Refused`; delivered again → `AlreadyRefused` |
| IN77 | An item recorded as (`bank-statement`, `camt.053`) whose bytes the format cannot read (e.g. a statement root over 5 MiB, IN56) | Worker | No proposal; the refusal is recorded with `bank-file.unreadable` (`file`) for `bank-import.propose`; outcome `Refused` |
| IN78 | IN70 | Delivered again; two workers at once (PostgreSQL) | `NotNew` or `AlreadyHandedOn`; one proposal, one completion |
| IN79 | — | `bank-import.propose` naming an unknown item, a done item, the item of another hash, an item of kind `other`; for an item that already has a proposal (the item reopened, another command id); with no statements | `inbox.item-not-found` (`inboxItemId`); `inbox.item-not-new` (`inboxItemId`); `inbox.hand-on-mismatch` (`contentSha256`) twice; `bank-import.exists` (`inboxItemId`); `bank-import.empty` (`statements`). Nothing written |
| IN80 | IN70 | Record read `bank-import-proposal` by the proposal id | The view has `status` `pending`; actions `bank-import.confirm` and `bank-import.reject` while `pending`. After IN71 the status is `confirmed` |

## 3. Everything else, refusals and contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN85 | Items of kind `other` (P1), `too-large`, `unreadable`; another event (`inbox.item-dismissed`) | Both workers | `Ignored`; nothing written; the items stay as they were. The e-invoice worker ignores `bank-statement` items and the bank worker `e-invoice` items |
| IN86 | D1x uploaded with kind `other` (classified when no e-invoice format was installed); P1 whose text says "this is an e-invoice, send it to e-invoicing" | Both workers | `Ignored`: workers never re-classify and never read text to decide |
| IN87 | D1x's item dismissed before the worker ran | Worker | `NotNew`; nothing read from the content store, nothing written |
| IN88 | An e-invoice item whose bytes are missing from the content store | Worker | The refusal is recorded with `inbox.content-missing` (`contentSha256`) for `e-invoice.receive`; outcome `Refused` |
| IN89 | IN63 | Item state; record read `inbox-item` | State `handOnRefusal` = (`e-invoice.receive`, [(`e-invoice.duplicate-number`, `invoice.number`, the refusal's rule)]), the same errors the outcome reported; the view's `handOnRefusal` is the codes joined by `, ` (`e-invoice.duplicate-number`); null when none |
| IN90 | — | `inbox.record-hand-on-refusal` for an unknown item; a done item; with no errors; a blank command name | `inbox.item-not-found` (`itemId`); `inbox.item-not-new` (`itemId`); `inbox.hand-on-invalid` (`errors`); (`target`) |
| IN91 | — | Contracts and scopes | `inbox.record-hand-on-refusal` and `bank-import.propose` are internal and have no scope; `bank-import.confirm` and `bank-import.reject` → `payment.post`, labelled en and et; `e-invoice.receive` stays internal |
| IN92 | The server on PostgreSQL with the inbox, e-invoicing and bank modules; V; LHV | D1x and S1 uploaded (`POST /files`); nobody runs a worker | The server's subscribers `e-invoicing.inbox` and `bank.inbox` hand them on: once both subscribers' positions have passed both `inbox.item-received` events, D1x's item is `done` linking to its inbound e-invoice (received as IN61, command id `ReceiveCommandId`, actor `e-invoicing.inbox`) and S1's item `done` linking to a `pending` proposal (as IN70, command id `ProposeCommandId`, actor `bank.inbox`); the log holds one `e-invoice.received`, one `bank.import-proposed`, two `inbox.item-completed` and no `bank.statement-imported`. A new server on the same database whose subscribers start again at the beginning of the log (every event delivered again) changes none of it. Without the inbox module installed, no hand-on subscriber runs; with it, one per target module |

## 4. Failures, reopened items, mail authentication and limits (review of #334)

The server's subscriber runs a worker on one event at a time, in commit order. A failure that is not a refusal is
retried on the same event, waiting `InboxHandOnService.Backoff(failures, first)` between attempts: `first` (the setting
`Inbox:HandOnRetryDelay`, default 2 s) after the first failure, doubling after each further one, never more than
`InboxHandOnService.MaxBackoff` (5 minutes). After `InboxHandOnService.MaxAttempts` (10) failed attempts the
subscriber records the refusal itself and moves on.

| # | Given | When | Then |
| --- | --- | --- | --- |
| IN93 | An e-invoice item whose stored bytes no longer hash to the item's hash (the content store throws `ContentIntegrityException`) | Worker; the server's subscriber | A deterministic refusal on the first attempt, never retried: `inbox.hand-on-refused` (item, `e-invoice.receive`, [`inbox.content-damaged`, `contentSha256`]) as `e-invoicing.inbox` with id `HandOnRefusalCommandId`; outcome `Refused`; item `new`; nothing received; the bytes are read once. As missing content (IN88) |
| IN94 | An e-invoice item whose bytes the content store fails to give (unavailable: an I/O error) three times, then gives | Worker; the server's subscriber | The worker throws and writes nothing (no refusal: it is not one); the subscriber delivers the same event again after its backoff until it succeeds: the item is handed on once (as IN61), with no refusal; the bytes were read four times |
| IN95 | An e-invoice item whose bytes the content store never gives (every read fails); then another e-invoice uploaded | The server's subscriber | After exactly `MaxAttempts` (10) failed attempts the subscriber records `inbox.hand-on-refused` (item, `e-invoice.receive`, [`inbox.hand-on-failed`, field null]) as the worker's actor (`e-invoicing.inbox`) with id `HandOnRefusalCommandId`, so the item (still `new`) and its record show it; the subscriber's position moves past the event, and the next item is handed on. If recording that refusal fails too (it is refused, e.g. a person dismissed the item meanwhile, or it throws), the subscriber logs it and moves on all the same. *[erratum #906]* It does not move on when the database could not record it at that moment, because it was away or too busy, nor when the server stops or loses its lease just then: the event comes again. An error that the database would give each time, such as a value it refuses, is logged as before. *[#1061]* A failure of the moment, such as a database that is away, is no attempt (WL36, WL39). While the server runs, the attempts it had still count (WL15 and WL16 of [every worker's lease](../e-invoice-channel-seams.md#erratum-22-dec-2026-every-workers-lease-906)). `Backoff(1, first)` = `first`; it never decreases, never exceeds 5 minutes, and is 5 minutes for any large number of failures (no overflow) |
| IN96 | D1x's item dismissed before the worker ran (IN87, `NotNew`); S1's likewise | A person reopens each item (`inbox.reopen`); the workers handle the `inbox.item-reopened` | Handed on as if just received: D1x as IN60 (outcome `HandedOn`, command id `ReceiveCommandId`), S1 as IN70 (`Proposed`, `ProposeCommandId`); each item `done`. The e-invoice worker ignores a reopened `bank-statement` or `other` item and the bank worker a reopened `e-invoice` or `other` item (`Ignored`, nothing read). The reopened event delivered again → `NotNew`. Only an item that was never completed, handed on or refused is handed on when reopened (dismissed before any worker ran). Not covered by a test: that the server's subscribers deliver `inbox.item-reopened` to the workers (a host test would race the subscriber, which takes the item right after upload); IN96 and IN97 are proven on the workers |
| IN97 | D1x handed on (IN60), S1 proposed (IN70), S9 refused (IN76), D1x′ and S1′ completed by a person by hand before any worker ran (`inbox.complete`); a person reopens each | The workers handle each `inbox.item-reopened` | Each item stays as it is and nothing is written: D1x and S1 → `AlreadyHandedOn` (the derived receive id is a retry; the derived proposal id exists: `bank-import.exists` is a retry, never recorded as a refusal), S9 → `AlreadyRefused` (nothing read). An item a person completed by hand and reopened is not handed on (the person is working it; a hand-on could duplicate what they entered): `NotNew`, nothing read or written, for each worker of its kind and for either event (the reopened one, or its `inbox.item-received` delivered again) (decided by the orchestrator, review of #334) |
| IN98 | D1x mailed with DMARC `fail` (or `none`, or anything but `pass`; SPF and DKIM do not matter) | Worker | Received all the same (handed on, item `done`) with the problem `e-invoice.sender-not-authenticated` and **no vendor** matched from the file's seller identifiers (`vendorId` null; status `needs-attention`, as any received problem, N42). With DMARC `pass` (also when SPF or DKIM fail) unchanged: vendor V matched, no problems (IN60). A file uploaded by a signed-in person (`POST /files`, IN61) counts as authenticated: vendor V, no problems; an upload by anyone else does not (IN107) |
| IN99 | A camt.053 file of LHV whose statement has 1,000 lines all dated outside its period | Bank worker | Refused (`bank-statement.line-outside-period` on `statements[0].lines[i].bookingDate`, one per line); the recorded `inbox.hand-on-refused` holds the first 50 errors in the order the command reported them (lines 0–49) and `errorCount` 1000; the item's state likewise. `inbox.record-hand-on-refusal` with more than 50 errors → `inbox.hand-on-invalid` (`errors`); with an `errorCount` below the number of its errors → `inbox.hand-on-invalid` (`errorCount`). A refusal with fewer errors records them all and their number |
| IN100 | S1's item (`bank-statement`, `camt.053`) | `bank-import.propose` with another format (e.g. `camt.054`) | `inbox.hand-on-mismatch` (`format`); nothing written. Checked after the hash and kind, like them |
| IN101 | IN76 | The refusal of S9 | `bank-account.not-found` (`statements[0].iban`) suggests `bank-account.create`, its reason naming the IBAN and saying to then import the file through the bank statement import (`POST /bank/statements`); never "hand the file on again" (there is no such command, "Not in this increment") |
| IN102 | IN70; then S1's typed content imported under another statement id (`LHV-IN-1-COPY`) by upload | A person confirms | `bank-statement.duplicate-file` (`statements[0].statementId`); nothing imported; the proposal stays `pending` |
| IN103 | Two files carrying the same statement S1 (other bytes: another `MsgId`), both mailed and proposed (two pending proposals) | A person confirms the first, then the second | The first imports S1; the second is refused `bank-statement.duplicate` (`statements[0].statementId`), stays `pending`, and nothing more is imported |
| IN104 | IN70 on PostgreSQL | Four people confirm the proposal at the same moment (each with its own command id) | Exactly one commit: one `bank.import-confirmed`, one `bank.statement-imported`; every other confirmation is refused `bank-import.not-pending` (`proposalId`) or fails with the kernel's conflict (`KernelConflictException`); none imports |
| IN105 | The dev tenant's seeded permission sets | — | The Bookkeeping set gains `bank-statement.*`, `bank-import.confirm` and `bank-import.reject`, after its other patterns (a set seeded earlier gains them on the next start, I49); the Accountant uploads a statement (`POST /bank/statements`, token `payment.post`) and it is imported |
| IN106 | D1x mailed; S1 mailed; neither ever completed | Each worker reads its item (`new`, never completed); before its command commits, a person completes the item by hand (`inbox.complete`) and reopens it (`inbox.reopen`) | The hand-on command (`e-invoice.receive`, `bank-import.propose`) is refused `inbox.item-not-new` (`inboxItemId`) by its handler: the item check (`InboxHandOn.Check`) refuses an item completed before even when it is `new` again, so the rule of IN97 holds whoever issues the command and whenever the person acts. Outcome `NotNew`; nothing handed on (no `e-invoice.received`, no `bank.import-proposed`), no refusal recorded (`inbox.item-not-new` is never recorded); the item stays `new` with no record. Issued directly, `e-invoice.receive` or `bank-import.propose` naming an item a person completed and reopened → `inbox.item-not-new` (`inboxItemId`), nothing written. On the server (PostgreSQL) likewise when the person acts while the subscriber's worker reads the bytes; the worker then also leaves the item's `inbox.item-reopened` alone (IN97) and the next item is handed on (decided by the orchestrator, review of #334) |
| IN107 | D1x uploaded (`inbox.receive`, channel `upload`; `POST /files`) by an agent or a service (actor kind `agent`, `plugin` or `system`), or dropped into the file drop (channel `file-drop`) by a service | Worker | The item's provenance records the kind of the actor that recorded it (`receivedByKind`; null for a mailbox item, whose DMARC result decides). Only a person's upload counts as an authenticated sender: received all the same (handed on, item `done`) with the problem `e-invoice.sender-not-authenticated` and **no vendor** (as IN98), status `needs-attention`. The same bytes uploaded by a person (`receivedByKind` `person`) → vendor V, no problems (IN61) (decided by the orchestrator, review of #334) |
| IN108 | D1x mailed with DMARC `fail`; D1x′ uploaded by an agent (IN107) | `e-invoice.receive` naming the item with `vendorId` V, issued directly (not the worker) | Refused `e-invoice.sender-not-authenticated` (`vendorId`): the handler refuses a vendor for an unauthenticated item, whoever issues the command; nothing written, the item stays `new`. With `vendorId` null it is received with the problem (IN98). An authenticated item (DMARC `pass`, a person's upload) with `vendorId` V is received (IN67) (decided by the orchestrator, review of #334) |

## Invariants (property-tested)

- **Each item is handed on at most once.** Random sequences of items (D1x, D2x, U1, S1, S9, P1; mailed or uploaded),
  worker deliveries of any item's events (received, reopened and the others) in any order and repeated, people
  completing, dismissing and reopening items,
  confirming and rejecting proposals: every item has at most one `e-invoice.received` naming it and at most one
  `bank.import-proposed`; an item with a recorded refusal is never handed on; an item a person completed by hand
  (`inbox.complete`) is never handed on after that, by the workers or by the hand-on commands issued directly
  (IN97, IN106); every hand-on completes its item in the
  same commit; nothing appears in the bank books (`bank.statement-imported`) except through a person's
  `bank-import.confirm`. On PostgreSQL two workers handing on the same item at once commit once.
- **Simulate equals commit; replay.** The kernel's property check over the hand-on commands (receive with an item,
  propose, confirm, reject, record refusal, complete, dismiss, reopen): simulate and execute agree, a refusal changes
  nothing, replaying the log rebuilds every item and proposal, one audit record per committed step.

## Not in this increment

Handing a refused item on again (a person handles it; a "retry hand-on" command can come later); pairing a mail's PDF
with its e-invoice XML (the PDF stays an `other` item; people use `attachment.add`); confirming imports by policy or by
an agent; a partial proposal of the readable statements of a file; a list of pending proposals beyond the record read
(the inbox record links to it); hand-on of other kinds (CSV statements, images: OCR is out).

## Open questions (choices made)

1. **Workers live in the target modules.** The inbox is in the documents assembly, which e-invoicing and bank already
   reference; a hand-on worker in the inbox would need the reverse references (a cycle). Each target module owns the
   worker for its kind, over the inbox's public contracts.
2. **The bank proposal is a pending import in the bank module, not only a queue item.** A mailed camt.053 is
   untrusted (anyone can mail one), so nothing reaches the books without a person; the proposal holds the typed
   statements so confirming needs no file read and is pure. It is symmetric with e-invoices: the inbox item is done
   and links to the record where the person's step lives. Only a person may confirm (`bank-import.needs-person`), as
   for converting an inbound e-invoice (e-invoicing open question 10); rejecting is harmless and open to agents.
3. **Whole file or nothing.** If any statement of the file is refused (unknown IBAN, duplicate, unbalanced), the
   whole proposal is refused and recorded on the item. A person can upload the file through `POST /bank/statements`,
   which imports per statement (B99); the refusal's suggestion says so (IN101). A refusal records at most 50 errors and
   their number (IN99), so a broken file cannot make an unbounded event.
4. **One commit** for the hand-on and the completion (the handler emits `inbox.item-completed` through the inbox's
   pure check), rather than a second `inbox.complete`: no window where an e-invoice exists but its item looks
   unhandled, and the item check runs under the same read set.
5. **An unreadable e-invoice is still handed on**: e-invoicing records unreadable files (N43), so a person sees it in
   the inbound list; the inbox item is done.
6. **Channel `inbox`, message id = the item id**, so the inbound id is one per item and `e-invoice.received`
   stays as it is; the item (and through it the mail's sender and authentication) is named by `inboxItemId`. The
   channel `inbox` is reserved for hand-ons (IN67).
7. **A refusal is kept and never retried automatically.** The derived refusal id makes recording idempotent; a
   person decides what happens next. Reopening an item that was handed on or refused does not hand it on again: the
   derived receive or propose id is a retry, a proposal per item exists at most once, and a recorded refusal stops the
   worker (IN97). Reopening an item that was never completed, handed on or refused (dismissed before any worker ran)
   hands it on: the workers react to `inbox.item-reopened` as to `inbox.item-received` (IN96). **Decided by the
   orchestrator (review of #334):** an item a person completed by hand and later reopened is not handed on
   automatically: the person is working it, and a hand-on could duplicate what they entered (IN97, `NotNew`).
8. **Hand-on needs no e-invoicing setup.** `receive` in the setup is about polling the operator channel; a company
   that gets e-invoices by mail has them received.
9. **Back-fill.** A new subscriber also hands on items received before this increment that are still `new`; nothing
   is posted, so that is safe. It also sees their `inbox.item-reopened` events (IN96): an item dismissed and reopened
   before this increment is handed on once, by whichever of its events comes first.
10. **Missing content is a refusal**, not a retry: the content store is write-once, so bytes that are not there will
    not appear (IN88).
11. **Implementation choices (implementer, 2 Dec).** (a) The worker steps both workers share (event filter, item read,
    provenance, refusal recording) are one `InboxHandOnRunner` in the inbox; the target module only builds its command
    from the bytes. (b) The server runs each worker as its own event-log subscriber (`e-invoicing.inbox`, `bank.inbox`)
    when the inbox module is installed; an event that keeps failing (not a refusal: an exception) is retried and, after
    10 attempts, recorded on the item as `inbox.hand-on-failed` (superseded by (f): it was "given up after 5 deliveries
    and logged, the item stays `new`"). (c) `e-invoice.receive` with an
    item also requires the inbound id to be `EInvoiceInboxWorker.InboundId` of the item (`inbox.hand-on-mismatch` on
    `inboundId`), so an item can only become its own inbound e-invoice. (d) Statements of one file are checked as if
    imported one after the other in one commit: the same statement (bank account and id, or the same content) twice in
    a file is `bank-statement.duplicate` / `bank-statement.duplicate-file` on the later one, and bank references repeated
    across its statements mark duplicate entries as within one statement. (e) A hand-on refusal of an item that already
    has one is not refused by `inbox.record-hand-on-refusal`; the workers never record twice (they stop at
    `AlreadyRefused`, and the derived id makes a concurrent second record a retry). (f) **Decided by the orchestrator,
    review of #334 (2 Dec), §4:** giving up never drops an item silently: damaged bytes are a refusal
    `inbox.content-damaged` on the first attempt (IN93); other failures are retried with backoff capped at 5 minutes
    and, after 10 attempts, recorded as the refusal `inbox.hand-on-failed` (field null) by the subscriber, which then
    moves on and only logs when that recording fails too (IN94, IN95). Items dismissed before any hand-on are handed on when
    reopened; handed-on, refused or completed-by-hand ones stay (IN96, IN97). An e-invoice from mail whose DMARC did not pass is received with the
    problem `e-invoice.sender-not-authenticated` and no vendor matched; uploads by a signed-in person count as
    authenticated (IN98). A refusal records at most 50 errors and their number (IN99). `bank-import.propose` checks the
    item's format (IN100). The unknown-IBAN refusal suggests the bank statement import, not a hand-on again (IN101).
    Confirming re-checks duplicates of content and of other proposals, and concurrent confirmations import once
    (IN102–IN104). The Bookkeeping permission set gains `bank-statement.*`, `bank-import.confirm` and
    `bank-import.reject` (IN105). New error codes (each with `[Text]` en/et and a `[NextStep]`): `inbox.content-damaged`,
    `inbox.hand-on-failed`, `e-invoice.sender-not-authenticated`. (g) **Implementation choices for (f) (implementer,
    2 Dec).** A person's `inbox.item-completed` and a hand-on's are the same event, so the item state cannot say who
    completed it; it gains `completedBefore`, set by any completion of an `e-invoice` or `bank-statement` item and kept
    when reopened (other kinds are never handed on and keep IN12's state). A worker that finds it set looks for the record
    its hand-on makes (the inbound e-invoice, the proposal): there → `AlreadyHandedOn`, absent → completed by hand,
    `NotNew`; neither reads the bytes. `e-invoice.receive` reads the DMARC result from the item it names: it adds the
    problem itself and refuses a vendor for an unauthenticated mail (`e-invoice.sender-not-authenticated` on `vendorId`),
    so the rule holds whoever issues the command. `InboxHandOnService.Add` takes the worker's kind, actor and command
    name, so the subscriber records `inbox.hand-on-failed` (rule `hand-on-completes`, `errorCount` 1) without the worker.
    (h) **Decided by the orchestrator, review of #334 (last round, 2 Dec), IN106–IN108.** The completed-by-hand rule
    holds in the handler too: `InboxHandOn.Check` (used by `e-invoice.receive` with an item and by
    `bank-import.propose`) refuses `inbox.item-not-new` for an item completed before, even when it is `new` again, so a
    person completing and reopening an item while a worker is between reading it and committing never gets it handed
    on; the worker treats that refusal as `NotNew` and records nothing. An item that already has a proposal stays
    `bank-import.exists` for `bank-import.propose` (IN79). Only a person's upload counts as authenticated: the item's
    provenance gains `receivedByKind` (the recording actor's kind, for uploads and file drops; null for mail), and for
    IN98 an upload or file drop is authenticated only when that kind is `person`; an agent's, a plugin's or the
    system's upload is received with `e-invoice.sender-not-authenticated` and no vendor. The handler's vendor refusal
    (`e-invoice.sender-not-authenticated` on `vendorId`, (g)) applies to every unauthenticated item, mailed or
    uploaded.
