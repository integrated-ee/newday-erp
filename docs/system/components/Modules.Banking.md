# Banking (`src/NewDay.Modules.Banking`)

> The bank module (`bank`): company bank accounts, bank statement import into bank entries with deterministic
> proposals, matching entries to payments, posting entries straight to G/L accounts, and payment files to vendor bank
> accounts in effect. It never posts a payment itself: matching runs through the payments commands, and its only
> ledger postings are `bank-entry.post-to-account` and its reversal. People use it through the web (lists, records,
> the statement upload page, the post-to-account form), agents through MCP (except the commands reserved for persons),
> the inbox hand-on worker turns mailed statements into pending imports. Depends on Finance (company, currencies,
> G/L accounts, posting groups, tax categories, tax engine, exchange rates, dimensions), Payments (payments, open
> items, reference schemes), Purchasing (vendors and their bank accounts in effect), Sales (customers), Documents
> (inbox hand-on, content store) and the Host (HTTP edge). Country-neutral: file formats come from a localization
> (`Localization.EU` ships camt.053 and pain.001). Payments, sales and purchasing do not know it.

**Specs:** [slice-3/bank.md](../../specs/slice-3/bank.md) (B1–B99; decision 28 and B110–B128, the line cap and
files split into parts, #787),
[bank-web.md](../../specs/bank-web.md) (BW1–BW82: postings, reversal, rejecting proposals, lists, upload page, close
warning), [slice-4/inbox-hand-on.md](../../specs/slice-4/inbox-hand-on.md) §2 (IN70–IN80, pending imports),
[slice-4/inbound-channels.md](../../specs/slice-4/inbound-channels.md) (IN40, IN45, IN56: statement classifier),
[fx-payments-write-off.md](../../specs/fx-payments-write-off.md) (FX20–FX25: matching with a bank amount),
[refunds.md](../../specs/refunds.md) (RF40–RF52), [home-key-figures.md](../../specs/home-key-figures.md) (uncleared
counts), [slice-4/seller-master-data.md](../../specs/slice-4/seller-master-data.md) (decisions 4 and 12),
[provenance-and-activity-log.md](../../specs/provenance-and-activity-log.md) (source kind `bank-entry`),
[bank-entry-rules.md](../../specs/bank-entry-rules.md) (BER1–BER109: the decision rule `bank.entry-proposal` and
`bank-entry.propose`, #549), [slice-4/period-close.md](../../specs/slice-4/period-close.md) (decisions 17 and 19: the
footprint and open sets the close reads, #773).
**ADRs:** [0011 payments and settlements](../../adr/0011-payments-and-settlements.md),
[0027 bank postings and amount ranges](../../adr/0027-bank-postings-and-amount-ranges.md),
[0030 home key figures read models](../../adr/0030-home-key-figures-read-models.md),
[0041 replaceable decision rules](../../adr/0041-replaceable-decision-rules.md),
[0017 multi-event projections](../../adr/0017-multi-event-projections-and-follow-up-retries.md),
[0045 state-aware projection keys](../../adr/0045-state-aware-projection-keys.md) (the open set, #773) and
[0063 person-only commands](../../adr/0063-person-only-commands.md) (#859).
**Reference:** [commands and events](../reference/bank.md) (generated).

## Concepts

Terms: the Estonian labels, hints and messages call the vendor *hankija* (never *tarnija*), as every module does
(docs/specs/operations-web.md decision 11, review of #512).

- **Company bank account** — versioned record: code (`^[A-Z0-9][A-Z0-9-]{0,19}$`), name, IBAN (ISO 13616, compacted,
  upper case), optional BIC (ISO 9362), currency (base currency when not given), G/L account, blocked. IBAN and
  currency never change.
- **Statement** — one bank statement of one account: statement id, period, currency, opening and closing balance, lines.
  Must balance: opening + Σ lines = closing.
- **Content hash** — `sha256:` over the statement's typed content (dates, currency, balances, lines in order; not the
  statement id, IBAN or account code), computed by the import itself (`BankStatementHash`). Detects the same statement
  under another id.
- **Bank entry** — one statement line. Id derived from tenant, company, account code, statement id and line number
  (`BankEntries.Id`, kind `bank-entry`), so a line has one id forever. Amount signed: + money in, − money out.
- **Entry status** — `Open`, `Matched` (one payment), `Posted` (to G/L accounts, number `BP-n`), `Duplicate` (its bank
  reference was already imported for the account), `Void` (statement voided). Lists split `Open` into `unmatched` and
  `proposed`.
- **Proposal** — a suggestion stored on the entry (`BankEntryProposal`: kind, rule, party, payment no., applications,
  and since #549 `Provider` (the bound rule provider, null for the built-in rule), `Source` and `ExternalRef` (an
  outside proposal's labels)). Decided at import by the company's decision rule `bank.entry-proposal`, or saved later
  by `bank-entry.propose`. The entry's **current proposal** (`BankEntries.ProposalOf`) is the latest outside one
  (`BankEntryState.Replacement`, saved by `ReplacementBy`) or else the import's. Never applied by itself; accepting it
  runs the command it pre-fills.
- **Bank posting** — clearing an open entry by posting it to G/L accounts (fees, card purchases with VAT, salaries,
  taxes, interest, transfers). Numbered from series `BP` (a country pack creates the series).
- **Payment file** — a set of credit transfers for payments made from one bank account on one execution date, each to a
  vendor bank account in effect. Rendered by an `IPaymentFileFormat`; message id = file id `N` format (+ `-{version}`).
- **Pending import** — a statement file that arrived through the inbox, checked and waiting for a person to confirm or
  reject it.

## Streams and state

Every key starts with the company id (`D` format); codes, statement ids and payment numbers are URI-escaped.

| Stream / record | Kind | State | Notes |
|---|---|---|---|
| `bank.account/{company}:{code}` | versioned record | `BankAccountState` | `Version` 1 on create, +1 per change |
| `bank.account-iban/{company}:{iban}` | versioned record | `BankAccountIbanState` | saved with the account; IBAN uniqueness, account lookup by IBAN |
| `bank.account-gl/{company}:{glAccount}` | record projection of `bank.account` | `BankAccountGlState` | bank accounts per G/L account (FX25) |
| `bank.statement/{company}:{code}:{statementId}` | event stream | `BankStatementState` (statement, voided) | a voided statement can be imported again into the same stream |
| `bank.entry/{company}:{entryId}` | event stream | `BankEntryState` (entry, status, payment no., posting no., proposal rejected, replacement proposal and who saved it) | |
| `bank.posting/{company}:{BP-n}` | versioned record | `BankPostingJournal` | the journal lines and tax lines a posting posted; what its reversal negates (ADR 0027) |
| `bank.payment-file/{company}:{fileId}` | event stream | `PaymentFileState` (first file, version, message id, status) | |
| `bank.import-proposal/{company}:{itemId}` | event stream | `BankImportProposalState` | proposal id = inbox item id |

Synchronous projections (updated in the commit of their event):

| Category | Key | Row | From | Used by |
|---|---|---|---|---|
| `bank.statement-hash` | company:account:hash | `BankStatementHashIndex` | `BankStatementImported` | duplicate-file check |
| `bank.entry-reference` | company:account:bankReference | `BankEntryReferenceIndex` | `BankEntryImported` | duplicate entries |
| `bank.payment-entry` | company:paymentNo | `BankPaymentEntryIndex` | `BankEntryMatched` | one entry per payment |
| `bank.payment-file-day` | company:executionDate | `PaymentFileDayIndex` | `PaymentFileCreated` | one open file per payment |
| `bank.vendor-invoices` | company:vendorId | `VendorInvoiceIndex` | payments' `OpenItemOpened` (vendor invoices) | `vendor-iban` proposal |
| `bank.entry-month` | company:yyyy-MM | `BankEntryMonthIndex` | `BankEntryImported` | nothing since #773 (the close warning read it); still registered, removal is a follow-up |
| `bank.account-statements` | company:account | `BankAccountStatementsIndex` | `BankStatementImported` | "imported last" tie-break |
| `bank.account-uncleared` | company | `BankUnclearedState` (per account: open count, proposed count) | every entry event (before/after fold) | home key figures |
| `bank.open-entry-counts` | company | `BankOpenCountsRow`: per bank account and booking date with open entries, how many are open (`BankOpenCount`, never below one), by bank account (ordinal) and date | the entry events that set its status: imported (not a duplicate), matched, unmatched, voided, posted, posting reversed (before/after fold) | period-close warning (#773, #867) |
| `bank.customer-group-codes`, `bank.vendor-group-codes`, `bank.tax-category-codes` | company | `BankSetupCodes` | finance's creation events | control-account check of postings |

**The open set (#773, #867).** `bank.open-entry-counts` holds how many entries each bank account has open now on
each booking date, and nothing else, so the period-close warning reads one row instead of every entry booked in the
period: per bank account it adds up the counts of the period's dates and takes the first of them. The row grows with
the booking dates that have open entries, not with the entries (#867; #773's row held every open entry, 98 bytes of
JSON each, and every bank-entry command rewrote it). The fold takes one off the count of the bank account and booking
date the entry had when it was open before the event, and puts one on those it has when it is open after; a count that
reaches zero leaves the row, so no count is below one. It follows ADR 0045's rule "no key without a change": the
proposal events are not registered and a duplicate import gives no key (it lands only on a new or void entry, which is
not open before or after). Only the void of a duplicate entry keys the row without changing it: the void event does
not say the entry was never open, so the row's version moves by one and no count changes. Two choices differ from the
projects' close rows (period-close decision 19):

- **One row per company, not 16 buckets.** Decision 19 buckets a row where one row per company would be a hot spot.
  Here it is not: every bank-entry command already writes the company's one `bank.account-uncleared` row, so the open
  set adds no lock those commands do not already take. Buckets would add up to 16 names to every plan of many entries,
  and the line cap (bank.md decision 28) is measured against those plans: a 500-line import is 1,010 names with the
  open set (1,009 before) under B110's limit of 1,020, and B124 holds the inbox's 500-line confirmation to 1,030.
- **The ADR 0017 key, not ADR 0045's state-aware keys.** The key comes from the entry's stream (its company) and the
  event; the fold still sees the entry's state before and after. A bank-entry event is also routed by stream and
  event alone (`ModuleCatalog.SyncProjectionRowsOf(stream, event)`, as Reporting's `KeyFiguresProjectionGuardTests`
  routes every entry event to `bank.account-uncleared`), and that routing refuses a state-aware registration.

The fold keeps the counts as an immutable list by bank account and date, built once from the row as read and handed
from fold to fold within the plan: an entry entering or leaving costs a binary search and one change of a count. The
row is read and written whole once per plan; it holds one count per bank account and booking date with open entries
(Known limits).

**Entries an old server imports or clears.** An app server of the previous release that still runs beside this one
during a rolling deploy (ADR 0023 item 7, #826) commits without writing the counts: an entry it imports is not counted,
and an entry it clears is not taken off. Clearing here an entry the row never counted still commits. Counts do not tell
entries apart: if its bank account has a count for its date, the fold takes one off it, and at one the date leaves the
row (`BankOpenCountsEdgeTests`); if not, nothing changes (`BankOpenCountsTests`). No count goes below one and no other
count changes. So until `RebuildProjectionsAsync` folds the row again from the log, as for every projection, a count
can be too low or too high, also after such an entry is cleared here: the close warns about fewer or more entries than
are open, or not at all for a bank account with open entries (`BankOpenCountsEdgePostgresTests`).

**Upgrade (#867).** The counts have a category name of their own, `bank.open-entry-counts`, not #773's
`bank.open-entries`. A database of that release lists `bank.open-entries` as folded, so under that name the counts
would never be folded from the log, and its row of entries could not be read as counts. Under the new name the kernel
folds the counts on first use, before the first command or read (a category not listed in `sync_projection`), and
forgets `bank.open-entries` and its rows, which no module registers any more. No migration and no manual step. A
version that adds a projection category must be released as #826 says. An old server that still commits after the new
one built the row leaves counts too low or too high, for the entries it imports and for those it clears, and writes a
`bank.open-entries` row again that only old servers read, until `RebuildProjectionsAsync` folds every row again as the
catalog has them. A #773 server still running also loses its own close warnings once the new one has started, because
the new one removed the `bank.open-entries` rows it reads (#826).

List indexes (`BankReads`): `bank.entry-list` (v2; by booking date per company, status, bank account, statement; by
amount; open entries per statement and per account), `bank.proposal-list` (open entries with a standing proposal, per
account and rule), `bank.statement-list` (by end date, per account and status), `bank.payment-file-list` (by execution
date, per account and status).

## Commands

### Bank accounts

| Command | Rules (error codes) | Writes |
|---|---|---|
| `bank-account.create` | person only, signed in within 15 min (`bank-account.needs-person`, kernel step-up refusal); `code-invalid`, `name-required`, `iban-invalid`, `bic-invalid`, `finance.currency-not-found`, G/L account exists / direct posting / not blocked (finance codes), `exists`, `iban-in-use` | saves account v1 and IBAN row |
| `bank-account.update` | same person rule; `not-found`, `name-required`, `bic-invalid`, G/L checks if changed, `version-conflict` on `expectedVersion` | saves next version; no-op change saves nothing |

Both carry `ConsequenceClass.BankAccount` (policy engine). The kernel's generic `record.restore-version` is refused for
`bank.account`, `bank.account-iban` and `bank.posting` (`bank-account.restore-not-supported`, `GenericRestoreGuard`).
Master data: no compensating command, versions are kept.

### Statements

`bank-statement.import` (`BankStatementHandlers.Import`). Checks: account exists and is not blocked; IBAN and currency
equal the account's (`bank-statement.iban-mismatch`, `currency-mismatch`); `id-required`; `dates-invalid`; each line
inside the period (`line-outside-period`), non-zero, at the currency's decimals, below 10^12 (`amount-invalid`); then
balance (`unbalanced`), statement id not imported and live (`duplicate`), content hash not live under another id
(`duplicate-file`), and last the line cap: more than 500 lines (`BankStatementParts.MaxLines`, a module constant, not a
rule slot) is refused `bank-statement.too-many-lines` (`lines`, rule `document-max-lines`, args `max` 500), suggesting
`bank-statement.import` with the splitting rule and the statement's own id filled in, or the upload. Being last, it is
reported only when every other check passed and before any per-line read, so it is always the only error and keeps
the plan small (#787). Writes `bank.statement-imported` (with credit/debit totals and the computed hash) and one
`bank.entry-imported` per line. When a statement's IBAN names no company account (statement upload and `bank-import.propose`,
`bank-account.not-found`), the suggestion to run `bank-account.create` quotes that IBAN only when its check digits are
correct (`BankRules.CreateAccountReason`), else it says "the statement's IBAN": the suggestion is agent-visible (#740
review). A line whose bank reference matches a live (open, matched or posted) entry of the
account, or an earlier line of the same file, gets `DuplicateOf` and no proposal. Posts nothing; importing into a
closed period is allowed (B19). Before the lines are read, `BankProposalFacts.Prefetch` names the rows their text leads to
(bank reference, structured reference, payment, counterparty IBAN), and a vendor's open items are named before they are
read, so they are loaded together (#786, [ADR 0047](../../adr/0047-prefetch-hint.md)); the reads recorded are the same.

**Statements in parts (#787, bank.md decision 28).** `BankStatementParts.Split(statement, decimals)` is pure. It first
runs the import's checks of the statement's own content (`BankStatementHandlers.CheckContent`: `id-required`,
`dates-invalid`, `line-outside-period`, `amount-invalid`, then `Unbalanced`), the same code the import runs, under the
whole statement's line indices; on any error it forms no part. At most 500 lines it returns the statement itself. A
longer one becomes k = ⌈n / 500⌉ ordinary statements: part j has lines 500(j − 1) + 1 to 500j renumbered from 1, the id
`{statement id}~{j}` (`PartId`; `~` survives `Uri.EscapeDataString`, so stream keys and record ids round-trip), the
file's IBAN and currency, opening the previous part's closing (the file's for part 1), closing its opening plus its
lines; part 1 starts on the file's from date, the last ends on its to date, every other boundary is the part's earliest
or latest booking date. Each part is imported and de-duplicated as any statement (by its id and its own content hash),
and voided on its own with `bank-statement.void` (505 names for 500 entries). `PartOf(id)` recognises a part id:
a last `~` followed by `[1-9][0-9]*` to the end.

Measured plan footprints (in-memory kernel, smallest `MaxPlanFootprint` that commits, 22 Dec 2026): a 500-line import
whose lines read nothing for proposals 1,010 names; a 500-line import where every credit proposes an invoice by its
structured reference 2,010; the void of a 500-line part 505. Each is one name more than before #773: the company's
open-set row (`bank.open-entry-counts` since #867, the same one name). Time per 500-line part on the PostgreSQL kernel (Testcontainers, PostgreSQL 17, developer
laptop, 16 Dec 2026): 0.7–1.1 s, so a 5,000-line file uploads in about 8 s and a 50,000-line file in about 80 s,
holding its upload slot meanwhile. Each part also reads and rewrites the company's open-set row once; since #867 that
row holds counts per bank account and booking date, so its size grows with the booking dates that have open entries,
not with the entries. Imported straight into the kernel (Release build, 22 Dec 2026), 50,000 lines took 16.9 s with the
row and 16.4 s without it (Known limits).

`bank-statement.void` — compensating command. Needs a reason (`reason-required`); refuses `not-found`,
`already-void`, and statements with matched or posted entries (`has-matched-entries`, suggests unmatch or reverse).
Writes `bank.statement-voided` and `bank.entry-voided` for every line.

### Proposals: the decision rule `bank.entry-proposal` (spec bank-entry-rules, ADR 0041)

`BankSlots.EntryProposal` is a decision rule (`IModuleBuilder.DecisionRule`, title *Bank match proposal*). The import
handler asks it once per open, non-duplicate entry (`BankEntryProposing.AtImport`), so `bank-statement.import`, its
simulation (the upload preview), `bank-import.propose` and `bank-import.confirm` all ask it. Three parts:

- **Gatherer** (`BankProposalFacts.Gather(entry, account, reads)`) reads, eagerly for the entry's direction only, what
  today's matcher reads and returns the request (`bank.entry-proposal-request`): money in, the structured reference's
  candidate and the setup scheme's valid tokens among the first 20 distinct remittance tokens, each with its kept open
  items; money out, the end-to-end payment (fits, reversed, already matched) and the IBAN's vendors with their open
  vendor invoices. Items are kept when they exist, are not reversed and have something remaining.
- **Built-in rule** (`BankProposalRules.BuiltIn`) is today's matcher over that request, pure and total; its `Check`
  (`Problems`, checks 1–6: kind fits direction, rule code, party fits kind, link names a payment, applications valid
  (each amount positive, at currency precision and at most the entry's, so the sum cannot overflow), applications within
  the entry) runs after every non-built-in step.
- **State validator** (`BankProposalValidator.Check`) checks every answer against state before it is stored, the
  built-in rule's included: a link as `bank-entry.match-payment` would (`BankMatching.LinkErrors`, the payment number
  as given, untrimmed), the party exists, each application names an open document of that party in the entry's
  currency and direction within its open amount. Its messages name an application by index (`applications[i]`) and
  echo a provider's document number, party id or payment number only when it is at most 50 characters of
  `[A-Za-z0-9._/-]` (`BankProposalValidator.Echoable`), so a provider's text never reaches a stored refusal unbounded.
  A failure refuses the import with `kernel.rule-result-invalid` (args slot, provider, problem, statement id, line)
  suggesting `rule-binding.set`.

The proposal stored names the bound provider in `Provider`. A binding change never reproposes an imported entry.
The built-in rule's order, from typed fields only (design rule 7; names and free text decide nothing):

| Order | Rule | Applies to | Proposes |
|---|---|---|---|
| 1 | `reference` | money in | structured reference names open invoice items of exactly one party in the entry's currency → `RecordReceived`, applied in opening order up to the amount |
| 2 | `remittance-reference` | money in | first of ≤ 20 distinct alphanumeric tokens of the remittance text that passes RF or the company scheme's check digits and names such items |
| 3 | `end-to-end-id` | money out | end-to-end id is an unreversed, unlinked payment fitting the entry → `LinkPayment` |
| 4 | `vendor-iban` | money out | counterparty IBAN in effect for exactly one vendor with exactly one open invoice of that amount → `RecordMade` |

`bank-entry.propose` (`ProposeBankEntryMatch`, scope `payment.post`): an outside matcher, agent or person proposes
the match of one open entry (kind, party, payment no., applications) with `source` (1–50 id characters) and optional
`externalRef` (1–100), both labels only. Checks in order: company; source and external ref shape
(`bank-entry.source-invalid`, `bank-entry.external-ref-invalid`); entry exists and is open; the shape checks of
`Problems` (`bank-entry.proposal-invalid`, one error per problem); the state validator
(`bank-entry.proposal-document-not-open`, `-document-mismatch`, `-amount-exceeds-open`, `-party-not-found`, and the
link errors of `bank-entry.match-payment`). Proposing the current match again is a no-op when it comes from the same
source or the person rejected it. Otherwise writes `bank.entry-proposed` (rule `external`, source, external ref, the
actor), which replaces the current proposal and clears a rejection. Posts nothing.

### Pending imports (inbox)

| Command | Who | Rules | Writes |
|---|---|---|---|
| `bank-import.propose` (internal, `[InternalCommand]`) | `BankInboxWorker` (system actor `bank.inbox`) | one proposal per item (`bank-import.exists`), inbox item checks (`InboxHandOn.Check`), `empty`, IBAN names a company account (`bank-account.not-found`), the line cap, every statement checked exactly as an import, duplicates within the file; errors under `statements[i]` | `bank.import-proposed` + the inbox item's completion, same commit |
| `bank-import.confirm` | only a person signed in now (`needs-person` on `proposalId`, the kernel's check: [below](#only-a-person-signed-in-now-859-adr-0063)) | `not-found`, `not-pending`, the line cap, every statement re-checked as an import | `bank.import-confirmed` + all import events |
| `bank-import.reject` | any | `not-pending`, `reason-required` | `bank.import-rejected` (compensates propose) |

The whole file imports or nothing. **Line cap (#787, B124, B125):** when the file has more than 500 lines in total and
every statement passes the checks that read nothing per line (`BankStatementHandlers.Check` and `Unbalanced`: account,
blocked, IBAN, currency, id, dates, lines, balance), propose and confirm refuse `bank-statement.too-many-lines` on
`statements` (rule `document-max-lines`, args `max` 500) with no per-statement import. Propose suggests
`bank-statement.import` ("Upload the file with POST /bank/statements, which splits it."; it is the handler's own
error, so `ImportAll`'s dropping of import suggestions does not touch it); confirm, which meets this only for a
proposal recorded before the cap, suggests `bank-import.reject`. When any of those checks fails, the file is refused
with today's errors instead (IN99 keeps its 1,000 line errors). At most 500 lines in total, nothing changes.

### Matching

- **Recording a payment for an entry.** `payment.record-received`, `payment.record-made`, `payment.record-vendor-refund`
  and `payment.record-customer-refund` take an optional `bankEntryId`. The bank module's validator
  (`BankMatching.RecordedPayment`) checks the entry exists and is open and fits: direction (refund from a vendor is
  money in, refund to a customer money out), amount, posting date = booking date, G/L account = the bank account's,
  currency (`bank-entry.direction-mismatch`, `amount-mismatch`, `date-mismatch`, `account-mismatch`,
  `currency-mismatch`). With `bankAmount` the comparison is in the base currency, and a bank account in another
  currency refuses it (`bank-account.not-base-currency`, FX20–FX25). Its contributor adds `bank.entry-matched` (kind
  `Recorded`) in the same transaction. The payment posts; the bank does not.
- `bank-entry.match-payment` — links an open entry to an existing payment: payment exists, not reversed
  (`payment-reversed`), same checks (all on `paymentNo`), not matched to another entry (`payment-already-matched`).
  Writes `bank.entry-matched` (kind `Linked`).
- `bank-entry.unmatch` — compensating: entry must be matched (`not-matched`); writes `bank.entry-unmatched`
  (`Unmatched`). The payment stays.
- `payment.reverse` — contributor `BankMatching.ReversedPayment`: refuses when the payment is in a payment file that is
  neither sent nor cancelled (`payment-file.payment-in-file`); otherwise unmatches its entry
  (`bank.entry-unmatched`, reason `PaymentReversed`).

### Posting to G/L accounts (spec bank-web §1–§3, ADR 0027)

`bank-entry.post-to-account` (`BankPostingHandlers.Post`). Rules: entry open (`not-open`); account not blocked;
exchange rate on the booking date; `currency` if given equals the entry's (`currency-mismatch`);
`vendor-document-no-too-long` (50); either customer or vendor (`one-party`), which must exist; at least one line
(`no-lines`); one line may omit its amount (= entry amount), otherwise `line-amount-required`; `line-amount-invalid`;
lines sum to the entry (`split-unbalanced`); per line: not the bank account's own G/L account (`own-bank-account`),
not a receivables, payables or VAT account of the current setup (`control-account`, suggests the payment or refund
command by sign), a direct-posting account; description ≤ 200 (`description-too-long`); dimensions resolve; tax
category through the tax engine, always in the purchase direction.

Draws `BP-n`, writes `bank.entry-posted-to-account` (lines, tax lines, exchange rate, party, vendor snapshot and VAT
treatment, vendor document no.), saves `bank.posting/{BP-n}`, and posts one journal entry dated the booking date
(debit positive, accounting currency; source amounts when foreign):

| Line | Amount |
|---|---|
| bank account's G/L account | + entry amount (debit for money in, credit for money out) |
| each contra account | − line net (net = amount − VAT for a normal category; = amount for reverse charge) |
| deductible VAT account, per category and rate | − Σ tax (debit for money out) |
| reverse-charge payable account (reverse charge only) | + Σ tax |

In a foreign currency each line is converted on its own; the rounding difference goes to the contra line with the
largest net (first on a tie). Tax lines' accounting base is the converted contra amounts after that cent.

`bank-entry.reverse-posting` — compensating, `[RequiresReason]`: entry posted (`not-posted`), date not before the
posting (`reversal-before-posting`). Negates exactly the stored journal lines on its own date under the same number;
writes `bank.entry-posting-reversed` with the stored tax lines re-dated, vendor snapshot and lines. The entry is open
again with its proposal.

`bank-entry.reject-proposal` — open entry with a standing proposal (`no-proposal`); writes
`bank.entry-proposal-rejected`. The entry stays open, now `unmatched`.

### Payment files (spec bank.md §5)

| Command | Rules | Writes |
|---|---|---|
| `payment-file.create` | `[RequiresRecentSignIn]`, then only a person signed in now (`payment-file.needs-person`), both the kernel's checks ([below](#only-a-person-signed-in-now-859-adr-0063)); file id new and non-empty (`exists`); account exists, not blocked; `no-lines`; per line: payment exists, once (`duplicate-payment`), made (`not-a-payment-made`), to a vendor (`not-a-vendor-payment`), not reversed, from the account's G/L account and currency, dated the execution date (`bank-account-mismatch`, `currency-mismatch`, `date-mismatch`), reference ≤ 35 (`reference-too-long`), not in another sent or open file (`payment-in-file`), vendor has an account in effect (`vendor-has-no-bank-account`), named IBAN in effect (`iban-not-confirmed`) or the only one (`iban-required`) | `bank.payment-file-created` (debtor = company name and account IBAN/BIC, control sum, transactions; end-to-end id = payment no.; remittance = reference, else vendor invoice numbers ≤ 140, else payment no.) |
| `payment-file.regenerate` | recent sign-in and person as `payment-file.create`; reason; file not sent or cancelled; every IBAN still in effect (`iban-not-confirmed`) | `bank.payment-file-regenerated` (version+1, new message id) |
| `payment-file.mark-sent` | not sent or cancelled (`already-sent`, `cancelled`) | `bank.payment-file-sent` |
| `payment-file.cancel` | reason; not sent or cancelled | `bank.payment-file-cancelled` (compensates create; frees its payments) |

Payment files post nothing.

### Only a person signed in now (#859, ADR 0063)

`payment-file.create`, `payment-file.regenerate` and `bank-import.confirm` are declared `[RequiresSignedInPerson]` with
the codes above, and their handlers no longer check it. The kernel refuses, in simulate and execute and before anything
is read:

- an agent, a plugin, the system, and an approval that no person signed in asked for, with the command's own code. It is
  the only error, also when the file, account or proposal named does not exist;
- a person whose sign-in time is not known, an approver too: `bank-import.needs-person`, and for the payment file
  commands `kernel.recent-sign-in-required`, because step-up answers first;
- a sync reactor's follow-up: `kernel.person-only-in-follow-up`, and for the payment file commands
  `kernel.step-up-in-follow-up`.

A schedule cannot hold any of the three (`schedule.command-not-schedulable`, rule `signed-in-person`).
`bank-account.create` and `bank-account.update` keep the module's own check.

## Events

- `bank.entry-posted-to-account` and `bank.entry-posting-reversed` feed the tax returns module's
  `TaxReturnLineRow` projections (the VAT return's purchase lines, BW79; a reversal counts negative as kind
  `bank-posting-reversal`); TaxReturns also contributes "amendment due" checks to both commands.
- Every entry event feeds `bank.account-uncleared`; `BankAccountFigures` and `BankStatementImported` are read by
  Reporting's key figures (home page cash card and work counts).
- An entry event that opens or clears an entry (imported, matched, unmatched, voided, posted, posting reversed) feeds
  `bank.open-entry-counts`, the period-close warning's open set.
- `bank.import-proposed` completes the inbox item in the same commit.
- `bank.entry-proposed` sets the entry's current proposal; it feeds `bank.proposal-list` and the uncleared figures like
  every entry event.
- A bank entry can be named as a provenance source (source kind `bank-entry`).
- No other module reacts to bank events; there are no async reactors in this module.

## Read side

Queries (navigation section `banking`, "Banking and inbox", `BankViews`):

| Query / view | Shows | Data |
|---|---|---|
| `bank-account.list` | accounts with latest statement date and closing balance (see the tie-break below), G/L balance on that date, difference (base-currency accounts only), uncleared count | all `bank.account` states (cap 1000), statement index, ledger balances, open-entry partition |
| `bank-statement.list` | statements by end date with uncleared count | `bank.statement-list` |
| `bank-entry.list` | entries by booking date or amount; filters status, account, statement, date and amount ranges, search by scan | `bank.entry-list` |
| `bank-proposal.list` (view `bank-entry.proposals`) | open entries with a standing current proposal, rule (filter gains `custom` and `external`), proposed party name, `proposedBy` (*Built-in rule*, the provider's title, or *External: {source}*) | `bank.proposal-list` |
| `payment-file.list` | files by execution date | `bank.payment-file-list` |
| page `bank-statement-upload` | the upload page | `POST /bank/statements` |
| form `bank-entry.post-to-account` | the posting form | — |
| form `bank-entry.propose` | *Propose match*: entry, kind, party, payment no., source, external ref, and *Applies to*; no preview (it posts nothing). The *Applies to* picker is `lookupFilter { partyId: "$partyId" }`, so it offers only the proposed party's open items ([ui-polish U39e](../../specs/ui-polish.md), #267) | — |

Records: `company-bank-account` (related statements and entries), `bank-statement` (void action while imported),
`bank-entry` (journal shown; actions by status: accept proposal → record received / record made / match payment,
reject proposal, post to account, record refund from vendor or to customer, unmatch, reverse posting),
`payment-file` (mark sent, cancel, regenerate while created; download while not cancelled), `bank-import-proposal`
(confirm, reject while pending; history). The `bank-entry` record also shows `proposedBy`, and for an outside proposal
`proposalExternalRef` and `proposedByActor` (the actor id; the web names it through `GET /principals/{id}`); the upload
preview's lines carry `proposedBy`. Provider titles come from the catalog's `SlotDescription.RuleProviderTitles`.
Counterparty names and IBANs are never index keys (personal data, BW55,
BW58).

**Statement balance tie-break (#787).** `bank-account.list`, the bank account record (`BankReads.BalancesAsync`) and
the home key figures (`BankAccountFigures.LatestStatementAsync`) take the account's latest statement that is not void by
end date, reading the newest 20; among those of that end date, the one imported last (the account's statement order
row, `BankReads.LastImportedAsync`). If that one is a part (`BankStatementParts.PartOf`), they take instead the part of
the same base with the highest number among them, so voiding part 3 of a split file and uploading the file again keeps
the last part's closing. Exact for files of up to 20 parts ending the same day.

**Record existence probe (#745).** `company-bank-account` and `bank-statement` declare `RecordReadDefinition.Locate`
(`LocateRows`): their keys escape the code (and the statement id) as sent and the reads never unescape the id first,
which the kernel's key-form probe does not reproduce for an escaped spelling. `StatementStream` is shared by the
statement read and its probe. `bank-entry`, `payment-file` and `bank-import-proposal` say `GuidIds`: their reads parse
the id as a GUID, so the key-form probe finds them by any spelling of it, in "D" form.

## Extension points

- **Declares** the decision rule `bank.entry-proposal` (`BankSlots.EntryProposal`; request
  `bank.entry-proposal-request`, result `bank.entry-proposal-result`; built-in `BankProposalRules.BuiltIn`, check
  `BankProposalRules.Check`). A module registers a named provider with `IModuleBuilder.Rule`; a company binds it with
  `rule-binding.set`. The agent skill `skill.md` (shipped with the module) tells agents how to use proposals.
- **Declares** extension point `bank.file-format` and the interfaces `IBankFileFormats` (a module ships
  `IBankStatementFormat`s and `IPaymentFileFormat`s), `IBankStatementFormat` (`Read`: bytes → typed statements, never
  partial; `Recognizes`: structural sniff) and `IPaymentFileFormat` (`Write`: deterministic bytes). Localization.EU
  implements them in `IsoBankFiles.cs`.
- **Fills** finance's `CompanyBankAccounts.Slot` (company bank account by IBAN, for documents) and
  `PeriodSlots.CloseBlockers` (`BankCloseWarnings`: per bank account, the entries booked in the period that are
  neither matched nor posted, a warning `bank-entry.not-cleared`, spec bank-web BW70–BW73). Since #773 it reads the
  company's open-set row (`bank.open-entry-counts`, counts per bank account and booking date since #867) and no entry
  stream, so cleared entries cost the close nothing; the row is in the close's read set, so an entry opened or cleared
  while the close is decided makes it rerun.
- **Validators and contributors** on the four payment-recording commands and `payment.reverse` (see Matching).
- **Reads** payments' `PaymentReferences.Schemes` provider for the company's reference scheme (`remittance-reference`
  rule; RF is always accepted).
- **Inbox classifiers**: one per installed statement format (kind `bank-statement`); files up to
  `InboxLimits.MaxStatementParseBytes` are read to confirm, larger ones classified by their root alone.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `bank-entry.post-to-account` (kind `bank.posting`, default BP; the entry's booking date). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

- **`BankInboxWorker`** — subscriber `bank.inbox` (registered through `InboxHandOnService` only with a database and the
  inbox module installed). On a committed `inbox.item-received` / `inbox.item-reopened` of kind `bank-statement` it
  reads the stored bytes with the format the classifier named and runs `bank-import.propose`; read failures are
  recorded on the item (`bank-file.unreadable`). Command id derived from tenant, company and item. No schedule. One server
  does it at a time, under the lease `bank.inbox`: the worker asks through `BeforeStep` before the proposal, or the refusal of
  an item, whether its server still has it, and stops when it does not (#906, [Host](Host.md), *Subscriber leases*).
- **HTTP edge (`BankServer`)**, under the host's signed-in group:
  - `POST /bank/statements` (multipart `file`, ≤ 50 MiB, optional `reason`; `?simulate=true|false`, anything else
    `bank-file.invalid-parameter`). Access as for `bank-statement.import`. Tries every installed statement format, finds
    each statement's account by IBAN and issues one `bank-statement.import` per statement (per part, below) as the
    caller, with the file hash as provenance and the sender's file name, cut to 200 characters, as the source's label, with any U+0000 in it
    shown as U+FFFD (`ProvenanceText.WithoutNul`, #201), so a NUL in a file name never fails the import; simulate returns
    a preview of entries and proposals (BW60). Returns per statement (per part tried): statement or part id, account,
    command id, committed, errors, content hash.
    **Statements over 500 lines (#787).** In file order, per statement: account by IBAN; for more than 500 lines a
    pre-check that runs the import's own rules on committed state outside a plan (`ICommittedReads.ReadCommittedAsync`
    with `BankStatementHandlers.DuplicateOf` and `BankRules.AccountDecimals`), catching a statement imported whole
    before the cap (its own id live: `bank-statement.duplicate`; its whole content hash live under another id:
    `duplicate-file`); then `BankStatementParts.Split` with the account currency's decimals as the import reads them. A
    pre-check or split refusal gives one result under the file's statement id with `commandId` null, the whole
    statement's hash and no preview, also when simulating. Otherwise the parts are imported one after another, each its
    own plan, with command ids derived from the tenant, company, the statement's new command id and j
    (`DerivedIds.For(…, "bank.statement-upload-part", …)`); a statement within the cap keeps one result and one new
    command id as before. A refused part is listed; the statement goes on only when that part is in the books already:
    refused `duplicate-file`, or `duplicate` while the committed statement under the part id
    (`BankStatementHandlers.LiveStatement`, read after the refusal through `ReadCommittedAsync`) has the part's content
    hash. Any other refusal, or a different hash (a statement re-issued under its id,
    B128), stops that statement: later parts are not tried or listed, and the file's next statement goes on. A transient
    exception while running a part (`KernelConflictException` after the kernel's retries, `TransientResultException`,
    `TimeoutException`, any `NpgsqlException`, also wrapped: `SubscriberFailures.PassesOrIsOfTheDatabase`, [Host](Host.md)) is logged at Warning and listed as `bank-file.import-failed` on `statementId` ("may
    not have been written"; upload the file again), and stops that statement (B127), or, when simulating, does not stop
    the next part. Any other exception is not caught: the request fails with a server error and the committed parts
    stay. The route checks `RequestAborted` before
    every part and stops entirely when the request was aborted; the part in flight commits or not, whole. Uploading the
    same file again finishes a stopped file (the committed parts come back as duplicates). With `?simulate=true` every
    part is simulated alone against committed state with its own preview, and no refusal stops the next part (BW60a: a
    bank reference repeated across parts previews as not a duplicate). An internal test seam,
    `IStatementUploadPartHook` (resolved from the request's services; none registered in production), is called after
    each part's import or simulation. Declared as `BankRoutes.UploadStatement` (MCP tool
    `upload_bank_statement`, authorized by the `bank-statement.import` command, #578) and mapped with `MapContract`, so
    a caller who may not import is refused before the body is read with exactly the refusal of
    `POST /commands/bank-statement.import`: 403 from the access policy or when the command's feature is off, 404
    `contract.unknown-command` when the command is not among the caller's commands. The body goes through
    `MultipartUpload` (request limit 50 MiB + 64 KiB, one of the upload slots: 503 `upload.busy` with `Retry-After: 10`
    when none is free within 30 s). Order after the command check: `simulate`, a non-multipart body
    (`bank-file.unreadable`), a malformed multipart body (400 `contract.invalid-payload`), the reason (checked once the form
    is read, so before a missing or empty file), then a missing, empty or over-50-MiB file (`bank-file.unreadable`).
  - `GET /bank/payment-files/{id}` — declared in `BankRoutes.DownloadPaymentFile` and mapped with `MapContract`, which
    checks the command `payment-file.create` first (role, scope, an agent's allow-list); the MCP tool
    `download_payment_file` answers the file as an embedded resource (spec [mcp-parity](../../specs/mcp-parity.md)
    decision 6). Renders the current generation with the first installed payment file format, creation time = the
    generation's commit time, so every download is byte-identical; cancelled files return 409.
- **No bank connection** and no fake of one: statements come in by upload, the typed command or the inbox; payment files
  go out by download. Direct bank connections are out of scope (spec bank.md "Not in this slice").

## Invariants

| Invariant | Proved by |
|---|---|
| Every imported statement balances; a statement id and a content hash import once per account; an entry matches at most one payment and a payment at most one entry; duplicate and void entries never match | `BankPropertyTests.Statements_balance_import_once_and_entries_and_payments_match_one_to_one`; `BankPostgres` races (`Two_imports_of_the_same_statement_racing_import_it_once`, `Two_payments_racing_for_the_same_entry_match_it_once`); `StatementImportTests`, `MatchingTests` (B9–B39) |
| A payment file never names a vendor account not in effect | `BankPropertyTests.A_payment_file_never_names_a_vendor_account_that_is_not_in_effect_when_it_is_generated`; `PaymentFileTests` (B50–B66) |
| A payment is in at most one unsent, uncancelled file (also under concurrency) | `BankPostgres.Two_payment_files_racing_for_the_same_payment_take_it_once`; `PaymentFileTests` |
| A statement is split into parts of at most 500 lines that balance one after the other, together are the statement, keep every line inside its part's period, and are the same every time; an unbalanced statement forms no part | `BankStatementPartsTests` (B111, B112 and the two property tests) |
| An upload commits each part at most once, also when two uploads of one file race; a part is skipped only when its content is in the books | `BankUploadPartsTests` (B115–B123, B128), `BankUploadFailureTests`, `BankLineCapHostTests.B127_…` (PostgreSQL) |
| An entry is cleared (matched or posted) at most once at any time | `PostToAccountPropertyTests.An_entry_is_cleared_at_most_once_at_any_time` |
| A posting followed by its reversal restores the entry and every balance | `PostToAccountPropertyTests.A_posting_followed_by_its_reversal_restores_the_entry_and_every_balance`; `ReversePostingAndProposalTests` (BW20–BW31) |
| Once every entry is cleared, the bank G/L balance equals the last statement's closing balance | `PostToAccountPropertyTests.Once_every_entry_is_cleared_the_bank_ledger_balance_is_the_last_statements_closing_balance` |
| Retries of committed commands return the stored result and change nothing (also after the sign-in window) | `BankPropertyTests.Retrying_*`, `PostToAccountPropertyTests.Retrying_*` |
| The uncleared row equals what the lists show as unmatched and proposed (also with parallel commands) | `BankUnclearedPropertyTests`; `BankPostgres.Parallel_matches_postings_unmatches_and_reversals_on_two_bank_accounts_keep_the_uncleared_row_exact` |
| Postgres and in-memory kernels agree | `BankPostgres.Import_matching_and_payment_files_agree_on_postgres_and_in_memory` |
| The open set holds exactly the open entries, counted per bank account and booking date (#867), as they leave it and come back; replay rebuilds it; the close warning from it equals the full scan for any period; the close reads no matched, posted, void, duplicate or out-of-period entry; an event that moves no entry writes no row (#773) | `BankCloseOpenSetPropertyTests` (`The_open_set_equals_the_fold_over_all_events_and_the_close_reads_no_other_entry`, `The_close_warning_equals_the_full_scan_for_any_period`); `BankCloseOpenSetTests` |
| The close's footprint does not grow with cleared entries: 500 add at most 2 names; on PostgreSQL a month with a 500-line statement voided and 40 entries posted closes under a limit of 150 | `BankCloseOpenSetTests.Five_hundred_cleared_entries_in_the_period_add_nothing_to_the_close_footprint`; `BankCloseOpenSetPostgresTests.A_month_with_hundreds_of_cleared_entries_closes_under_a_small_footprint_limit` |
| On PostgreSQL the open set and the warning are the in-memory kernel's; a database written without the open set gets it before its first command; an entry opened or cleared between the close's phases makes it rerun | `BankCloseOpenSetPostgresTests` |
| No count below one and no other count moved: a date keeps its count while one of its entries is open; voiding a statement takes nothing off for a duplicate on the same date; an entry imported again on another date takes nothing off its old date; clearing an entry the row never counted commits and changes no count when its bank account has none for its date; counts are per company | `BankOpenCountsTests` |
| Clearing an entry the row never counted takes one off the count its bank account has for its date (at one the date leaves the row); no count goes below one and no other count changes | `BankOpenCountsEdgeTests` |
| The row's version moves once for each entry that opens or clears (plus at most one per voided duplicate) and for nothing else; retries move nothing; 1,000 more entries on the same 28 dates leave 28 counts; footprints stay at 1,010, 2,010 and 505 | `BankOpenCountsTests`; `BankOpenCountsPropertyTests` (random histories crowded on two dates) |
| A database of the #773 release, with its row of entries, has the counts before its first command, the same warnings and no `bank.open-entries` rows; posts and reversals of one date's entries in parallel on two servers each move its count by one | `BankOpenCountsPostgresTests` |
| On PostgreSQL: the rows of entries of two companies become each company's own counts, with no old row left; voided duplicates take nothing off and an entry imported again on another date moves its count (the full scan's counts and warning, the version bound, replay); counts an old server left too low or too high stay so until `RebuildProjectionsAsync` | `BankOpenCountsEdgePostgresTests` |
| A statement whose every line is a duplicate leaves the open-set row's version as it was; an entry voided and imported again in another month of a two-month period is counted once by that period's close (the month rows read before #773 counted it twice) | `BankOpenSetEdgeTests` |
| Person-only and step-up rules | `BankAccountPersonOnlyTests`, `BankPostgres.Step_up_is_checked_on_postgres_too`; every route of the three commands of #859: `CreatePaymentFilePersonOnlyTests`, `RegeneratePaymentFilePersonOnlyTests`, `BankImportConfirmPersonOnlyTests` (inbox tests) |

Bank entry rules (BER1–BER109): `ProposalRules/*` in the banking tests (built-in, gatherer, validator, refusals,
`bank-entry.propose`, properties, the BER100 golden of today's import on 300 seeded worlds, PostgreSQL reruns),
`BankEntryRulesContractTests`, `BankEntryRulesHostTests`, `BankRuleHandOnTests` (inbox).

Other tests: `ProposalTests` (B22–B29), `FxMatchingTests`, `RefundMatchingTests`, `PostToAccountTests` /
`PostToAccountReviewTests` (BW1–BW19, BW79), `BankCloseWarningTests` (BW70–BW73), `BankCloseOpenSet*` and
`BankOpenSetEdgeTests` (#773), `BankOpenCounts*` (#867), `BankReadTests` (BW40–BW58),
`BankPersonalDataTests`, `BankSurfaceTests`, `BankWebSurfaceTests`; host tests `BankHostTests`,
`BankUploadSimulationTests`, `BankDownloadTests`, `BankWebHostTests`, `InboxHandOnHostTests`; format tests in
`NewDay.Localization.EU.Tests`.

## Untrusted statement text (#576)

Spec [agent-redaction](../../specs/agent-redaction.md). A statement line's `CounterpartyName` and `RemittanceText` are `[UntrustedText]` in rows, records and
events, so an agent or MCP reader gets them as null and cannot search or sort by them. A statement reader failure is
refused with `QuotesOutsideText()`, and the upload answer goes through `ContractEndpoints.ReadJson`. The skill
(`skill.md`, "Match proposals") tells an agent to match on amounts, dates, references and IBANs only.

## Known limits and follow-ups

- Not built (spec bank.md "Not in this slice"): camt.054 / camt.052, direct bank connections, folder-watching drop,
  statement continuity check (opening = previous closing), re-running the company's rule on open entries after new
  invoices (an outside matcher can use `bank-entry.propose`), payment
  proposals and approval queues, batch booking, SEPA instant / urgent / non-SEPA, XSD validation in CI.
- Not built (spec bank-web.md "Not in this change"): posting rules for recurring entries (needs `BkTxCd` as a typed
  field), one-command own-account transfers, batch posting, a reconciliation report, a pending-import screen (the
  `bank-import-proposal` record exists), the ledger's "ever named" control accounts (the bank checks the current setup).
- The control-account check reads the setup as it is now, not every account ever used as a control account.
- A reversal copies the vendor snapshot kept by the posting; after erasure both hold the placeholder (ADR 0027).
- Only the first installed payment file format is used for downloads.
- `bank.open-entry-counts` is one row per company, so every plan that opens or clears an entry reads and rewrites it
  whole. It holds one count per bank account and booking date with open entries, so it grows with the open booking
  dates, not with the entries: 1,000 more entries on the same 28 dates make its JSON at most 56 characters longer
  (`BankOpenCountsTests`).
- What the counts row costs was measured on 22 Dec 2026: PostgreSQL kernel, Testcontainers PostgreSQL 17, Release
  build, developer laptop with other agents' builds and tests running (load 16–29). Fee lines on 30 booking dates were
  imported in 500-line parts, then 20 single `bank-entry.post` commands; "without" is the same build with the row not
  registered.
  - A single post (the 19 after a first, warm-up one) took 8–15 ms at 20,000 open entries and 8–14 ms at 50,000,
    against 7–12 ms without; the median was 9 ms in all four runs.
  - Importing 20,000 lines took 5.4 s, against 5.6 s without; 50,000 lines took 16.9 s, against 16.4 s.
  - The differences are within the runs' noise. The row held 30 counts: 1,842 characters of JSON at 20,000 open
    entries and 1,872 at 50,000.
  - In the 50,000-line runs of both builds, a 500-line part took 110–215 ms over the first 20,000 lines and 180–235 ms
    over the last 10,000, so that growth is not this row's.
  - #773's row of entries grew by 98 bytes an entry, and a single post took about 4 ms more per 1,000 open entries.
- `bank.entry-month` is no longer read since #773; it stays registered until a follow-up removes it.
