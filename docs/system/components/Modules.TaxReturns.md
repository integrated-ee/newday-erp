# Tax returns (`src/NewDay.Modules.TaxReturns`)

> Tax periods and the returns filed for them. A return is not entered: it is computed from the tax lines of posted
> sales and purchase documents and bank postings, written to a file by a format, filed through a channel, and its
> result is posted to the ledger. The module is country-neutral and ships **no** return definition, format or
> electronic channel: a localization supplies them through provider slots. It does not post tax itself (Sales,
> Purchasing and Banking do), and it never talks to a tax authority from a handler: the filing worker does, after
> commit. People file through the web (VAT returns page) or the API. Agents may preview a filing by simulating it,
> but only a signed-in person files. Workers record the channel's answer. Depends on Finance (company, accounts,
> period calendar, tax slots), Sales, Purchasing and Banking (posted documents), and the host (subscriber, lease).

**Specs:** [slice-3/tax-returns.md](../../specs/slice-3/tax-returns.md) (K1–K57),
[slice-4/vat-settlement.md](../../specs/slice-4/vat-settlement.md) (V1–V25),
[durable-filing-answer.md](../../specs/durable-filing-answer.md) (DF1–DF41),
[vat-returns-web.md](../../specs/vat-returns-web.md) (VR1–VR41),
[slice-4/period-close.md](../../specs/slice-4/period-close.md) §4 (PC40–PC44),
[annex-internal-pairs.md](../../specs/annex-internal-pairs.md),
[issued-numbers-and-annex-warnings.md](../../specs/issued-numbers-and-annex-warnings.md) (IN20–IN44),
[registration-normalisation.md](../../specs/registration-normalisation.md) (decision 4),
[standalone-credit-memos.md](../../specs/standalone-credit-memos.md) (SCM56),
[bank-web.md](../../specs/bank-web.md) (BW75),
[slice-4/seller-master-data.md](../../specs/slice-4/seller-master-data.md) (decision 10),
[home-key-figures.md](../../specs/home-key-figures.md),
[vat-returns-history.md](../../specs/vat-returns-history.md) (VH1–VH80: definition versions, the first period, the
late-lines index),
[standard-reports.md](../../specs/standard-reports.md) section 5 (SR60–SR68, SR122, SR126, SR133, SRE1–SRE11: the
reconciliation over a range of periods).
**ADRs:** [0018 multi-key sync projections](../../adr/0018-multi-key-sync-projections.md).
**Reference:** [commands and events](../reference/tax-returns.md) (generated).

## Concepts

Terms: the Estonian labels, hints and messages call the vendor *hankija* (never *tarnija*), as every module does
(docs/specs/operations-web.md decision 11, review of #512).

- **Return definition** (`TaxReturnDefinition`) — a return as data: code (`^[A-Z0-9-]{1,20}$`), labels, period length
  in months (periods start on 1 January and every *n* months after), `ValidFrom`, format code, boxes, annexes, an
  optional due rule (`TaxReturnDueRule`: months after the period end, day of month) and `NilReturnRequired`.
- **Versions of a return** (`TaxReturnVersions`, spec vat-returns-history decisions 1–3) — the definitions slot may
  offer several definitions with one code: the versions of that return. A period uses the version with the greatest
  `ValidFrom` on or before its start (on a tie, the later in slot order); the return's **first period** is the earliest
  `ValidFrom`. `TaxReturnVersions.Returns` groups
  the slot's answer by code (first appearance order, versions oldest first); `TaxReturnVersions.Problems` is the
  conformance check (same period length, each `ValidFrom` a period start, no two versions on one date), used by tests,
  never at run time: a pack whose versions differ in length loads.
- **Periods of a return** (`TaxReturnVersions.Periods`, SRE10 of standard-reports and erratum #908 of
  vat-returns-history) — the one answer to which periods a return has, with each one's last day and version; `PeriodOf`
  and `StartProblem` ask it which period a day is in and whether one starts on a day. They are counted from the return's
  first period, and the day after one ends starts the next, so every day from then on is in exactly one. A period has the
  length of the version in force on its first day when that version has a period starting then; otherwise the old length
  goes on, as long as the period that just ended (#991): monthly, and quarterly from 1 August, has months until September.
  It is read with the version in force on its first day (boxes, labels, format, due rule) to its end; the definition it
  carries (`TaxReturnPeriod.Version`) has the period's length as `PeriodMonths`. A localization gets the period of a day from
  the public `TaxReturnVersions.PeriodOf(reads, company, code, date)`; it also gives the periods before the company's own
  first period, so ask `TaxReturnStarts.Effective` too. A version of 0 months ends the return: the running period ends and
  none begins while it is in force. The period list, the period page, filing and
  amending, the reconciliation, the home figure, the close warnings, setting the first period, late documents and marked
  corrections all use it. A day inside a longer period that is still running starts none and is refused
  `vat.period-start-invalid`.
- **Effective first period** (`TaxReturnStarts.Effective`, decisions 13–14) — per company and return: the last
  `vat.first-period-set`, else the `tax-returns.legacy-first-period` answer, else the return's first period; never
  earlier than the return's first period. A period before it without a counting filing of its own is treated as filed
  elsewhere: not listed, not in the home figure, no close warning, filed for a localization's late purchase rule. It
  can still be filed and amended by a person.
- **Box** (`TaxReturnBox`) — a *lines box* (rules: the sum of matching tax lines; each line counts once per box, the
  first matching rule picks base or tax) or a *formula box* (terms `box × factor`, summed, rounded once half away from
  zero to the currency's precision, then clamped: `None`, `PositivePart`, `NegativePart`). A box with neither is 0.
- **Line rule** (`TaxReturnLineRule`) — direction, measure (`Base` or `Tax`), and optional filters: treatments,
  category codes, rate, party treatments, excepted party treatments.
- **Annex** (`TaxReturnAnnexDefinition`) — lists documents. `PerDocument`: one row per document (or per document and
  rate with `RowPerRate`), only for parties whose covered net in the period reaches `Threshold` and whose
  registration number matches `RegistrationPattern`; `MixedDocumentCode` marks a document with uncovered lines or
  several rates. `PerParty`: one row per normalised VAT number with an amount per column.
  - `RegistrationForm`: `AsPosted` (default) or `Compact` (spaces and format characters removed, upper-cased).
  - `MissingIdentifier`: `Ignore` (default) or `Confirm` — a party over the threshold, not known to be a natural
    person, without a matching registration number is warned about and filing waits for confirmation.
  - `InternalPairs`: `List` (default) or `Omit` — an invoice and the credit memo that credits it in full in the same
    period, marked an internal correction, are left out and recorded in `TaxReturnAnnex.Omitted`
    (rule `internal-correction`).
- **Tax line** (`TaxReturnLine`) — one posted tax line in accounting currency, signed (credit memos and bank posting
  reversals negative), with the document's party snapshot, tax date, category, treatment, rate, base, tax, document
  net and total, and `PostingDate` (the document's own posting date; null on rows folded before #495, which count as
  not late). Document kinds (`TaxDocumentKinds`): `sales-invoice`, `sales-credit-memo`, `purchase-invoice`,
  `purchase-credit-memo`, `bank-posting`, `bank-posting-reversal`, `sales-credit-memo-reversal`,
  `purchase-credit-memo-reversal`.
- **Booked amount** (`TaxBookedAmount`) — the tax one tax line booked on one tax account; what a settlement clears.
- **Filing** (`TaxReturnFiling`) — one declaration of a period, never edited: number, kind (`Original`,
  `Amendment`), channel, status, reference, problems, the return as filed, the exact file, an amendment's difference.
- **Filing status** — `Pending` (electronic, no answer), `FiledByHand` (manual) and `Accepted` *count*; `Rejected` and
  `Failed` are *void*. The *counting filing* is the last filing that counts.
- **Period status** — `Open` (no counting filing), `Filed` (the counting filing is an original), `Amended`.
- **Late document** — a document posted into a period after its counting filing; the period needs an amendment.
- **Channel** — `manual` (always offered: the person uploads the file themselves) or an electronic channel a
  localization declares (`TaxFilingChannelInfo.Electronic`) with an `ITaxFilingChannel` implementation.
- **File** (`TaxReturnFile`) — file name, media type, UTF-8 text content and `sha256:<hex>` hash.
- **Settlement** — the journal entry that moves the booked tax of a counting filing to the authority account.

## Streams and state

| Stream / row | Kind | State | Fed by |
|---|---|---|---|
| `tax-returns.period/{company}:{returnCode}:{yyyy-MM-dd}` | event stream (projection `TaxReturnFolds.ApplyPeriod`) | `TaxPeriodState`: return code, start, end, status, filings, late documents, settlements | `vat.return-filed`, `vat.return-amended`, `vat.filing-result-recorded`, `vat.amendment-due`, `vat.amendment-not-needed`, `vat.return-settled`, `vat.settlement-reversal-pending`, `vat.settlement-reversed` |
| `tax-returns.sales-invoice-lines/{company}:{yyyy-MM}` and seven more categories (`TaxReturnStreams.LineCategories`) | sync projection by keys (ADR 0018) | `TaxReturnLineRow`: the month's tax lines and booked amounts, in commit order | `sales.invoice-posted`, `sales.credit-memo-posted`, `purchase.invoice-posted`, `purchase.credit-memo-posted`, `bank.entry-posted-to-account`, `bank.entry-posting-reversed`, `sales.credit-memo-reversed`, `purchase.credit-memo-reversed` |
| `tax-returns.pending-reversals/{company}` | sync projection | `TaxPendingReversals`: pending reversals in the order they became pending | `vat.settlement-reversal-pending` adds, `vat.settlement-reversed` removes |
| `tax-returns.filed/{company}` | sync projection | `TaxFiledPeriods`: the periods with a filing that counts, by first day then return | `vat.return-filed`, `vat.return-amended`, `vat.filing-result-recorded` |
| `tax-return-start/{company}:{returnCode}` | event stream (projection `TaxReturnStartHandlers.Apply`) | `TaxReturnStartState`: every `vat.first-period-set`, oldest first | `vat.first-period-set` |
| `tax-returns.late-lines/{company}:{yyyy-MM}` (posting month) | sync projection (`TaxLateLines`) | `TaxLateLinesRow`: every tax line whose tax-date month is before its posting month (kind `sale`, `reverse-charge` or `purchase`, document, party, tax date, posting date, category, treatment, signed base and VAT), and the opposite-sign row of a reversal of such a credit memo (original's tax date, `reverses` the original), in commit order | the five posted-document events (`sales.invoice-posted`, `sales.credit-memo-posted`, `purchase.invoice-posted`, `purchase.credit-memo-posted`, `bank.entry-posted-to-account`) and the two credit-memo reversals (`sales.credit-memo-reversed`, `purchase.credit-memo-reversed`) |

- One line row per company, month and document kind. A document whose lines fall in two months writes to both rows;
  `TaxReturnLine.DocumentTaxDates` keeps all its tax dates so a mixed-document code still sees the other month.
- A posted document whose stream key does not start with a company id throws in `LineKeys`, so the kernel refuses the
  posting (`projection-key-valid`) rather than lose its lines.
- Because a filing reads the month rows and a posting writes them, a filing and a posting into the same month
  conflict and one reruns (spec K30).
- The late-lines index holds facts only; whether a row is before a return's first period is decided when it is read,
  so a later `vat.set-first-period` changes the warnings without rewriting it. A reversal's row is keyed by the
  reversal's own posting month; the original's tax date comes from the credit memo state before the event
  (`SyncFoldInput.Before`). A reversal event of a credit memo with tax lines always writes its month's row (unchanged
  when nothing is late). As a new category, the index is folded from the event log on first use after deployment
  (ADR 0015 item 4); the existing line rows are not rebuilt (decision 18).
- The first period record read `tax-return-start` (`GET /records/tax-return-start/{returnCode}`) shows
  `TaxReturnStartView`: the effective first period, its source (`recorded`, `legacy`, `definition`) and every change
  with its previous value; null for a code that is not a return of the company.
- The tax period record read `tax-period` (`GET /records/tax-period/{returnCode}:{yyyy-MM-dd}`) shows the period
  state as `TaxPeriodView` with history; it is null for a period with no filing.

## Commands

| Command | What it does | Main errors | Writes |
|---|---|---|---|
| `vat.file-return` | Files the first counting declaration of a period. Resolves the company, definition, period and channel (`manual` when null). Computes the return from the period's line rows, writes the file with the definition's format, checks `expectedHash`, checks annex confirmations, then settles. Electronic → `Pending`; manual → `FiledByHand`. | `vat.person-required` (rule `file-by-person`: not a person signed in now; the kernel's refusal, #813), `finance.company-not-found`, `vat.return-unknown`, `vat.period-start-invalid`, `vat.period-before-definition`, `vat.channel-unknown`, `vat.return-already-filed` (suggests `vat.amend-return`), `vat.format-unknown` or the format's own errors, `vat.return-changed`, `vat.annex-identifier-unconfirmed` (one per party), settlement errors | `vat.return-filed`; `vat.return-settled` + journal entry when the return has a settlement setup |
| `vat.amend-return` | Files the whole new declaration for a filed period and its difference against the counting filing. With no change in any box or annex row: emits `vat.amendment-not-needed` when late documents were listed, else nothing. | as above, plus `vat.return-not-filed` (suggests `vat.file-return`), `vat.filing-pending` (rule `one-filing-at-a-time`) | `vat.return-amended` (with `coveredLateDocuments`); settlement of the difference |
| `vat.record-filing-result` (internal) | Records an electronic channel's answer to a pending filing. A void answer reverses that filing's settlement in the same command; with no open date, the reversal waits. | `vat.filing-result-system-only` (actor is not the system), `vat.filing-not-found`, `vat.filing-not-pending` | `vat.filing-result-recorded`; `vat.settlement-reversed` + reversing entry, or `vat.settlement-reversal-pending` |
| `vat.set-first-period` | Sets the company's first period of a return (decision 13): only a person signed in now, in simulate as in execute (decision 17; the kernel's check since #813); scope `vat.file`. Emits nothing when the value is already the effective one; a first period more than 5 years after the return's latest version is refused (`vat.period-start-invalid`, exactly 5 years is allowed). When the new first period is later, commits with the warning `vat.first-period-hides-periods` (field `firstPeriod`, args `returnCode`, `periods`): every period from the old first period up to the new one without a counting filing that would stop being due or warned on close (for a version without nil returns, only a period that declares something); no warning when none. Undone by setting the previous value again. | `vat.person-required` (rule `file-by-person`), `finance.company-not-found`, `vat.return-unknown` (`returnCode`), `vat.period-start-invalid`, `vat.period-before-definition` (both `firstPeriod`) | `vat.first-period-set` (`returnCode`, `firstPeriod`, `previous`, `source` `person`) |
| `vat.post-settlement-reversal` (internal) | Posts a pending reversal on the first date on or after the settlement's posting date the command may post on. | `vat.reversal-not-pending`, `vat.settlement-no-open-period` | `vat.settlement-reversed` + `JournalEntry.Reverse` of the settlement |

Warnings a committed filing carries (never refusals): `vat.bank-posting-without-vendor-document` (a bank posting is
listed in an annex under its own number), and the confirmed `vat.annex-identifier-missing` warnings. The filing event
records the confirmed keys in `confirmedWarnings` (null when none were needed). A confirm key is
`{annex}:r:{party kind}:{party id}` (partner grouped by registration number, naming the lowest party id) or
`{annex}:p:{party kind}:{party id}`; it never carries the number itself.

Since #324 ([command-warnings](../../specs/command-warnings.md) section 8) the annex warning and the unconfirmed
refusal name the party by `partyKind`, `partyId` and `partyNumber` (the customer's or vendor's number, read in
`Compute` through `TaxReturnHandlers.PartyRecord`; left out when the party has none), never by name, because stored
warnings outlive an erasure. `TaxReturnModel.AnnexWarning` builds the warning; its en/et texts read "A party (C-0001)
reaches …". `TaxReturnPreview.WarningParties` (`TaxWarningParty`: confirm key, party kind, id and its current name,
`[UnattributedPersonalData]`) lets the web show the name next to the warning without storing it.

The resolution of `vat.file-return`, `vat.amend-return` and the preview takes the period's version
(`TaxReturnHandlers.ResolveDefinition`): `vat.return-unknown` lists each code once, the period-start check uses the
period's version, and `vat.period-before-definition` names the return's first period.

Filing numbers count every filing of the period, void ones included (`filings.Count + 1`).

### Filing a void filing again

A void original (rejected or failed) leaves the period open: the next original covers every line, so the late
documents are cleared. A void amendment leaves the earlier filing counting, and its covered late documents become late
again (`TaxReturnFolds.Recorded`, spec K38, K40).

## Settlement (ledger postings)

Only when the localization answers `tax-returns.settlement` for the return code (`TaxSettlementSetup`: authority
account, rounding account, payable terms, reconciliation rules). Without a setup, filing posts nothing.

1. `declared` = Σ(payable term box × factor), rounded to the currency.
2. Target per account: each booked tax account gets minus its booked amount (output tax, a credit, is debited; input
   tax, a debit, is credited); the authority account gets −`declared` (credit when payable, debit when refundable);
   the rounding account gets `declared` + booked net.
3. Guard `vat.settlement-difference` (rule `declared-equals-booked`): |rounding| may not exceed one currency unit per
   taxed document line behind the booked amounts, two for a document in a foreign currency.
4. Minus every earlier settlement of the period that is neither reversed nor pending reversal: an amendment posts the
   difference only.
5. Lines in order: tax accounts by number (ordinal), then rounding, then authority. Zero lines dropped; nothing left →
   nothing posted.
6. Authority and rounding accounts must exist and not be blocked (`finance.account-not-found`,
   `finance.account-blocked`).
7. Posting date: the period's last day if the filing command may post there, else the first open date after it
   (`PeriodCalendar.Check`); none → `vat.settlement-no-open-period`. Every line carries the period's last day as tax
   date when the posting date differs.
8. Document number `{returnCode}-{yyyy-MM}-{filingNo}`, text `{returnCode} {yyyy-MM}`.

Reversal (`TaxSettlements.Reverse`): the same lines negated, same document number, on the first date on or after the
settlement's posting date that is in an open period, or in a soft-closed period that lists the reversing command
(`ReversalDateOf`); the settlement's own date when the company has no periods.

### Pending reversals

`vat.record-filing-result` always commits (spec DF1). When a void filing's settlement has no date to be reversed on,
it emits `vat.settlement-reversal-pending` and posts nothing; that settlement then counts as reversed for later
settlements of the period (DF8a). `PendingReversalReactor` (sync reactor on `period.opened`, `period.reopened` and
`period.soft-closed`) issues one `vat.post-settlement-reversal` per pending reversal whose date now exists, with id
`DerivedIds.For(tenant, "tax-settlement-reversal", company, returnCode, periodStart, filingNo)`. It reads the
pending-reversals row by version, so an opening and a concurrent answer conflict and no reversal is left pending
while a date exists (DF29a). A reversal that still has no date stays pending; the opening is never refused for it.

## Events

| Event | Consumed by |
|---|---|
| `vat.return-filed`, `vat.return-amended` | `TaxFilingService` (filing worker) when the filing is pending |
| `vat.settlement-reversal-pending`, `vat.settlement-reversed` | pending-reversals row |
| `vat.amendment-due` | period state (late documents); the period list and close warnings read it |
| Posted-document events of Sales, Purchasing and Banking | the eight line-row projections |
| `period.opened`, `period.reopened`, `period.soft-closed` (Finance) | `PendingReversalReactor` |
| `company.created` (Finance), in the same command | `FirstPeriodOnCompanyCreate` (contributor on `company.create`) adds one `vat.first-period-set` (`source` `company-created`, no `previous`) per return offered to the command's country, in `tax-return-start/{CreateCompany.CompanyId}:{code}`, valued the later of the return's first period and the period containing `FiscalYearStart` |
| `company.country-changed` (Finance), in the same command | `CompanyCountryRules` ([parties](../../specs/slice-4/parties.md) section 9): `company.set-country` is refused (`vat.country-return-filed`) while the company has a period in `tax-returns.filed/{company}`; otherwise one `vat.first-period-set` (`source` `company-country-changed`), valued as at creation, per return of the new country that has none recorded |
| `vat.first-period-set` | first period stream; read by every walk over periods and by the late-lines warnings |

## Read side

- `TaxReturnReader` (routes `GET /vat/periods` → `list_tax_periods`, `GET /vat/periods/{returnCode}/{periodStart}` →
  `get_tax_period`; scope `reporting.read`; an unknown return or company is 404, other refusals 400). Since
  [mcp-parity](../../specs/mcp-parity.md) (#578) both routes are declared as `EndpointContract`s (`TaxPeriodRoutes.Periods`
  answering a list of `TaxPeriodSummary`, `TaxPeriodRoutes.Period` answering `TaxPeriodDetail`; route operation
  `reporting.read`, agent-readable) and mapped with `MapContract`, which checks `reporting.read` before the handler: they
  are in the OpenAPI and are the MCP read tools `list_tax_periods` (the list as `{ items }`) and `get_tax_period`. REST
  answers are unchanged, but the order of refusals is now the route operation's first, then membership, as for
  `get_tax_first_period_change` and the report routes: a caller without `reporting.read` and without a company gets 403
  `auth.missing-scope` instead of 400 `auth.company-required`. The routes' own scope check is gone.
  - `PeriodsAsync`: every period of every offered return from the first month with a tax line or filing to the
    current period, newest first, one row per return and period, labelled by the period's version, as
    `TaxPeriodSummary` (due date, status, overdue, filing pending, late document count, last filing, ended). A period
    before the return's first period is never listed; one before the company's effective first period only with a
    counting filing of its own. A period of a version without nil returns that declares nothing and has no counting
    filing is left out.
  - `PeriodAsync`: `TaxPeriodDetail` with filings and a `TaxReturnPreview`, computed by `TaxReturnPreviews.Read`
    with the same code as the handlers (return, file, difference, next step `File`/`Amend`/`None`, the format's and
    settlement's refusals in handler order, channels with `manual` first, annex warnings). Its warnings also carry
    `vat.before-first-period` (field `lines`, args `returnCode`, `documentNo`, `taxDate`, `firstPeriod`, and `reverses`
    for a reversal that nets against nothing): one per document posted in the period whose tax date is before the
    company's effective first period and whose lines the version of their tax date reports (at any rate). It reads
    only the period's posting months of the late-lines index and nets rows per original document. A posting month
    whose own period is before the effective first period and has no counting filing (a migrated history) warns
    nothing. `vat.file-return` and `vat.amend-return` carry the same warnings for the same period, in simulate and
    execute.
    After all of these (annex warnings, `vat.before-first-period`, the reconciliation warnings) the reader appends the
    answer of `tax-returns.period-warnings`, asked with the company, its country, the period's definition version, the
    period start, the preview's next step and the reader's today (`ReadScope.Today`, the company's date). Only this read
    asks the slot: no command, simulation or close does, so what a localization adds there (for example an authority's
    correction deadline) is a warning on the read and never refuses or changes a filing
    ([vat-returns-history](../../specs/vat-returns-history.md) "EE pack v20", decision E2; #498).
  - Reconciliation checks per `TaxReconciliationRule`: declared (boxes) vs booked (line rows) within the settlement
    allowance (`vat.reconciliation-box-differs`), and booked vs the ledger on the rule's accounts for the period
    excluding the module's own settlements (`vat.reconciliation-ledger-differs`). Over the cap of journal lines
    (`TaxReturnReadOptions.MaxLedgerLines`, 100 000 unless the module is created with another) or a too-large read:
    `vat.reconciliation-unavailable`. Warnings only.
    The ledger side counts closing entries (`ClosingEntries.Include`, #71): the rules' accounts are balance sheet
    accounts in `Localization.EE`, which a year-end close never posts to. A localization whose rules named an income
    or expense account would need `Exclude` there ([year-end close](../../specs/year-end-close.md) decision 19).
  - `ReconciliationAsync(returnCode, from, to)` (route
    `GET /vat/reconciliation/{returnCode}?from=yyyy-MM-dd&to=yyyy-MM-dd` → `get_vat_reconciliation`, declared as an
    `EndpointContract` with query `VatReconciliationQuery`, route operation `reporting.read`, an MCP read tool): the
    same checks over a range of periods, as `VatReconciliationReport`
    ([standard-reports](../../specs/standard-reports.md) section 5, decision 9 and *Errata to increment F*).
    The report catalogue lists it while this module is installed ([Modules.Reporting](Modules.Reporting.md)), and the web
    shows it on the [VAT reconciliation page](Web.md#vat-reconciliation-page-95), with the texts and next steps of
    `TaxReturnErrors` for its warnings and refusals.
    - **Periods.** Those of the return whose first day is in [`from`, `to`], none before the definition's first
      period. The company's effective first period does not cut the range: earlier unfiled periods show as open, as
      `get_tax_period` shows them. They are counted from the definition's first period, so they do not depend on `from`,
      also when a later version has another period length (SRE10). At most 24, else `vat.reconciliation-range-too-long`
      (field `to`); a range that ends before it starts or starts before 1900 is `vat.reconciliation-range-invalid`
      (field `from`). The return is checked before the range. `from` and `to` in the answer are the request's.
    - **Per period and check** the figures of the period page, by the same code (`TaxReturnPreviews.Figures`,
      `LedgerSide`, `Checks`), plus `filed`: the check's boxes of the counting filing.
    - **`reconciles`** is true only when the ledger was read, at least one check was compared, every check of every
      period reconciles and no filed period needs an amendment (SRE9). `warnings` names each reason that no check's row
      shows, in this order: `vat.reconciliation-no-period` (alone: the lists are empty), `vat.reconciliation-no-checks` or
      `vat.reconciliation-unavailable` (over the cap), then per filed period, oldest first, `vat.amendment-pending` (late
      documents) or else `vat.reconciliation-filed-differs` (the return would be filed otherwise now), also while a
      filing waits for its answer.
    - **Per check's accounts**, by posting date from the first period's start to the last one's end: opening balance,
      movement, settlements (the module's own entries and their reversals, for any return and period) and closing
      balance, times the check's sign; the periods' ledger side, and `taxDateDifference` = movement − ledger.
    - **What it reads.** The two balances and the lines (from one year before the first period, no upper bound) in one
      `ReadJournalBatchAsync` call, so from one snapshot: opening + movement + settlements = closing also while others
      post. The lines are one page of cap + 1, along the index by account and date, so the read costs the accounts'
      own lines. When there are more than the cap, they are dropped before anything is added up: ledger, movement,
      settlements and both differences to the ledger are null, with `vat.reconciliation-unavailable`. Otherwise they are
      added up into sums per period at once; only those whose text is a settlement's wait for the period states.
      Then one scan of the company's period states, a few at a time, gives every settlement and the range's filings. Of a
      page only the returns that count are kept, without their files, while the documents' rows of the page's periods are
      loaded; both are forgotten before the next page.
    - **At most two at once per server** (`VatReconciliationSlots`, one per host): the two places are shared by all
      companies and tenants of the server, and by REST and MCP. A further read waits up to 30 seconds for one, then it is
      refused with 503 `vat.reconciliation-busy` and `Retry-After: 10`. Options `MaxConcurrentReconciliations` and
      `ReconciliationWait` of `TaxReturnReadOptions`. An unknown return, a refused range and a range without a period take
      no place.
  - `PeriodToFileAsync(asOf)`: the home page's VAT figure — the first (by code) offered return with a settlement setup,
    its oldest ended unfiled period from the effective first period on, else the current one; null when the current
    period is before the effective first period and unfiled.
  - `FirstPeriodChangeAsync(returnCode, firstPeriod)` (route `GET /tax-returns/{returnCode}/first-period-change?firstPeriod=yyyy-MM-dd`
    → `get_tax_first_period_change`, declared as an `EndpointContract` with query `TaxFirstPeriodChangeQuery`, route
    operation `reporting.read`, an MCP read tool): what `vat.set-first-period` would change, as `TaxFirstPeriodChange` (current
    value and source, proposed, `hidden` periods, `due` periods by the list's rules). The command's guards except the
    person check; writes nothing; for agents, who cannot run the command.
- View `tax-returns.vat-returns` (page `vat-returns`, Finance section, scope `reporting.read`); a localization adds
  keywords with `ViewKeywords`.
- Record reads `tax-period` and `tax-return-start` (above).

**Record existence probe (#745).** `tax-return-start` is the one record type whose existence probe may run its full read
(`RecordReadDefinition.LocatedByRead` with a state-row probe first). A return whose first period was recorded is located
from its state row alone. A return the company's localization defines but nobody changed (a company created before first
periods were recorded) has no row; for it the probe runs the read, which asks committed reads and the definitions slot,
so citing it as a provenance source costs that read, as before, and is accepted. A read that fails for its own
reason means "not located" (an unknown code is refused as before); a fault of the platform comes out (#1062). `tax-period` uses the kernel's key-form probe.

## Extension points

Declared extension points (shown on the System and modules page): `tax-returns.vat-return`,
`tax-returns.filing-channel`.

| Slot | Kind | Default | What a localization supplies |
|---|---|---|---|
| `tax-returns.definitions` | chained | none | the definitions offered to a company, by company and country |
| `tax-returns.format` | chained | none | `ITaxReturnFormat` by format code: pure, the same input gives the same bytes; returns typed errors instead of a file |
| `tax-returns.channels` | chained | `manual` for any format | channel descriptions; `Formats` null means any |
| `tax-returns.settlement` | chained | none (nothing posted) | `TaxSettlementSetup` per return code |
| `tax-returns.legacy-first-period` | chained | null | the first period of a return for a company that recorded none (a company created before #495) |
| `tax-returns.first-period-changes` | chained | none | answered by this module from `tax-return-start/{company}:{code}`; `TaxReturnStarts.Effective` reads the recorded changes through it, so a localization's rule that asks for the first period (EE's late purchase rule) works in a kernel without this module, falling back to the legacy answer or the return's first period |
| `tax-returns.period-warnings` | chained | none | `TaxPeriodWarningRequest` (company, country, definition, period start, next step, today) → warnings appended last to the period's preview; asked by `TaxReturnReader.PeriodAsync` only, never by a command or simulation |
| `tax-returns.period-status` | chained | `Open` | answered by this module from the period stream (a value read of the status only), for rules elsewhere (e.g. a localization's reporting-date rule), which get the period's first day from `TaxReturnVersions.PeriodOf`; a later provider keeps the status or gives a later one, so a filed period is not open again (#909) |

Filled from elsewhere: `period.close-blockers` (`TaxReturnCloseBlockers`), and contributors on `sales.post-invoice`,
`sales.post-credit-memo`, `purchase.post-invoice`, `purchase.post-credit-memo`,
`sales.post-standalone-credit-memo`, `purchase.post-standalone-credit-memo`, `sales.reverse-credit-memo`,
`purchase.reverse-credit-memo`, `bank-entry.post-to-account`, `bank-entry.reverse-posting` (`AmendmentDueContributor`:
only for lines the version of their period selects, into a period with a counting filing) and `sales.mark-internal-correction`,
`sales.unmark-internal-correction`, `purchase.mark-internal-correction`, `purchase.unmark-internal-correction`
(`InternalCorrectionAmendmentDueContributor`: only when both documents fall in one period of a return whose annex
omits pairs, in the version of that period), and `company.create` (`FirstPeriodOnCompanyCreate`, above). The posting
is never refused for it. `TaxReturnCloseBlockers` walks returns and periods with each period's version, skips periods
before the effective first period without a counting filing, and adds a `vat.before-first-period` warning (subject
`{code}:{documentKind}:{documentNo}`) per document posted in the accounting period and dated before the first
period (same exceptions as the preview). Reads `finance.party-vat-treatment` (Finance `TaxSlots.PartyTreatment`)
for a party whose lines recorded no treatment.

The channel's I/O is `ITaxFilingChannel`, registered as a service by the composition root (not by a localization):

- `SubmitAsync(submission)` — submit; pass `TaxFilingSubmission.SubmissionId` (derived from tenant, company, return,
  period, filing number) as the authority's idempotency key. Throw `TaxFilingSubmissionException` with
  `TaxFilingDelivery.NotReceived` only when the authority certainly did not receive it; any other failure counts as
  `Unknown`.
- `FindAsync(submission)` — what the authority knows: `TaxFilingLookup.Unknown`, `InProgress` or `Answered(receipt)`.
  Answers only when both the submission id and the file hash match; never matches on company or period; must see
  every submission the authority will act on; idempotent; files nothing; throws when the authority cannot be reached.

## Workers and integrations

`TaxFilingService` (hosted only with a database): subscriber `tax-returns.filing` over the event log, one instance at
a time (`SubscriberLease`), poll interval `TaxFiling:PollInterval` (default 2 s, at most a day), back-off interval × failures, at
most one minute. For each `vat.return-filed`/`vat.return-amended` it finds the tenant of the command that made
the event (`PostgresKernel.FindTenantAsync`, which does not restore the command, #998) and runs `TaxFilingWorker.HandleAsync`:

1. Skip unless the filing is still `Pending` in committed state (manual filings and redeliveries do nothing).
2. No channel implementation for the code → `Failed`, problem `channel-unavailable`.
3. `FindAsync` first. `Answered` → record that answer, submit nothing. `InProgress` or a failed query → defer.
4. Otherwise `SubmitAsync`. On failure, `FindAsync` again: `Answered` → record it; `InProgress` → defer;
   delivery `NotReceived` → `Failed`, problem `channel-error`; otherwise defer.
5. Record with `vat.record-filing-result` as actor `tax-returns.filing` (system) and a command id derived from the
   event's stream and version, so a retried record is a duplicate.

It asks through `TaxFilingWorker.BeforeStep` whether its server still has the lease: before step 2, and again before the
submission in step 4, because the authority can take its time with step 3. Not after that: what the authority answered, also
to the second `FindAsync` of step 4, is recorded, although the lease was lost meanwhile. Without the lease nothing is
submitted and the filing stays `Pending` for whoever has the lease next (#906, [Host](Host.md), *Subscriber leases*).

Deferring throws `TaxFilingDeferredException` (reason `QueryFailed`, `InProgress`, `UnknownDelivery`): nothing is
submitted or recorded, the filing stays pending, the event is delivered again. When that lasts for an hour the log has an
error ([Host](Host.md), `LongWait`), but not for `InProgress`: an authority that is at work asks for the wait. The worker keeps nothing in memory
between deliveries (DF31). Which channel implementations exist is decided by the server; see
[Localization.EE](Localization.EE.md) for the only one today (a local fake).

## Invariants

| Invariant | Proved by |
|---|---|
| Each box equals the sum of its tax lines; replay rebuilds the same state; amending twice changes nothing | `TaxReturnPropertyTests` |
| Standalone credit memos and their reversals keep the return equal to the documents and the books | `StandaloneCreditMemoReturnPropertyTests` |
| What was not declared stays on the tax accounts; each period settles exactly its counting filing | `Settlement/SettlementPropertyTests`, `CoreSettlementTests`, `SettlementPostgresTests` |
| Each filing is submitted at most once whatever crashes and restarts interleave | `DurableFilingAnswerPropertyTests.DF40_…`, `FilingRestartTests` (DF20–DF27) |
| The answer always commits; a void filing's reversal posts exactly once, as soon as a date is open | `DurableFilingAnswerPropertyTests.DF41_…`, `PendingReversalTests` (DF1–DF11) |
| Only marked full-credit pairs of one period are left out of an annex; nothing else changes | `AnnexInternalPairs/InternalPairsPropertyTests`, `CoreInternalPairsTests`, `MarkingTests` |
| Every partner over the threshold is listed, warned once, or a natural person; filing needs every key | `IssuedNumbers/AnnexWarningPropertyTests`, `AnnexWarningTests` |
| The preview equals the simulation; books reconcile except stray postings | `VatReturnsWeb/VatReturnsPropertyTests`, `ReconciliationTests`, `TaxPeriodPreviewTests` |
| Over a range: opening + movement + settlements = closing for each check's accounts, each period's figures equal its page's, totals are the sums, both kernels agree | `Reconciliation/RangeReconciliationPropertyTests` (SR122), `RangeReconciliationTests`, `RangeReconciliationPostgresTests` (SR126), `Estonia/Reconciliation/*` (SR60–SR68, SR133) |
| The same identity while a posting commits during the read | `Reconciliation/RangeReconciliationSnapshotPostgresTests` |
| `reconciles` over a range is true only when everything was compared and nothing needs an amendment; each reason has its warning | `Reconciliation/RangeReconciliationVerdictTests` (SRE9), `RangeReconciliationPropertyTests`, `Estonia/Reconciliation/VatReconciliationAmendmentTests` |
| The period list, the pages, filing and the reconciliation have the same periods, for any history of versions, and every day is in exactly one | `History/OnePeriodAnswerTests` (VH90–VH100) |
| The periods of a range do not depend on where it starts, also when their length changes | `Reconciliation/RangePeriodLengthTests` (SRE10) |
| A server reads at most two reconciliations over a range at once, for all tenants, REST and MCP; each place is freed whatever ends its read | `tests/NewDay.Host.Tests/VatReconciliationBusyTests`, `Reconciliation/RangeReconciliationLimitTests` (SRE11) |
| The files of filed periods are never all in memory; no read starts over per customer | `Reconciliation/RangeReconciliationStatesTests`, `Estonia/Reconciliation/VatReconciliationReadCostTests` (SR133) |
| The period-warnings answer comes last in the preview and is never asked by a command or simulation | `History/PeriodWarningsSlotTests` (KD10) |
| Unfiled periods and pending amendments warn on close, never refuse | `PeriodCloseVatTests` (PC40–PC44) |
| Each period resolves to exactly one version; versions of one code conform | `History/DefinitionVersionPropertyTests`, `DefinitionVersionTests` |
| The first period hides only periods without a filing; it is set by a person or the company's creation only | `History/FirstPeriodCoreTests`, `Estonia/History/EstonianFirstPeriodTests` |
| The late-lines index equals a fresh fold after an upgrade; documents before the first period warn once, netted | `History/LateLinesCoreTests`, `LateLinesPostgresTests` |
| Filing, amendment and filing-channel scenarios | `FilingTests`, `AmendmentTests`, `FilingChannelTests`, `TaxReturnPostgresTests` |

## Read-side view and decision rules (#549)

`TaxReturnReader`'s read-side view throws the kernel's shared `StreamNotLoadedException` (Kernel.Abstractions) for a
stream it has not loaded, instead of its own exception, so the same signal passes through decision-rule steps
(spec [rule bindings](../../specs/rule-bindings.md) decision 11). Behaviour is unchanged.

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") to `vat.record-filing-result` throws
`TransientResultException`, so the filing event is delivered again and the channel is asked again (the lookup comes
first, so an answer already given is reused); before, the result was dropped and the filing stayed pending.

## Person-only filing (#813, ADR 0063)

`vat.file-return`, `vat.amend-return` and `vat.set-first-period` are declared
`[RequiresSignedInPerson(TaxReturnErrors.PersonRequired, "file-by-person")]` and the handlers' own actor checks are
gone: the kernel refuses, in simulate and execute and before any hook, an agent, a plugin, the system, a person whose
sign-in time is not known (a schedule's run), a sync reactor's follow-up (`kernel.person-only-in-follow-up`) and an
approval not asked for and approved by persons signed in, with `vat.person-required` (rule `file-by-person`, no field,
no args). A schedule cannot hold these commands (`schedule.command-not-schedulable`, rule `signed-in-person`). The
contracts mark them `personOnly` (see [Contracts](Contracts.md)). The code's texts are unchanged.

## Known limits and follow-ups

- The core ships no definition, format or electronic channel; without a localization only the period list (empty) and
  the manual channel exist.
- Close warnings only: an unfiled period never refuses a period close (spec PC44, open question 2).
- The line rows folded before #495 have no `PostingDate`; a full `RebuildProjectionsAsync` fills it in.
- Annex rows keep party names and registration numbers as unattributed personal data (not sealed yet; see the
  `UnattributedPersonalData` notes on `TaxReturnAnnexRow` and `TaxReturnPartyRow`).
- A ledger line whose tax date is more than a year after its posting date is not counted in the reconciliation's
  ledger side.
- **Memory of the reads.** Opening one large state costs far more than the state: a month's tax lines or a filed period
  with its file. Period states and months of tax lines are therefore read four at a time, by every read of the module.
  The reconciliation over a range also holds all its journal lines while it adds them up, because no later page can be
  bound to the first one's snapshot (a paged scan inside one snapshot is #884). Measured in a container of 1 GiB with 1
  processor, where .NET takes at most 768 MiB for its heap: a company with 24 filed monthly periods of 4 000 documents and
  annex rows each, and 100 000 journal lines on the checks' accounts, each the richest a posting writes (foreign currency,
  own tax date, long texts):

  | | Largest heap | Largest process |
  |---|---|---|
  | Reconciliation of the 24 periods | 183–227 MiB | 282–301 MiB |
  | Two of them at once, the most a server reads | 272–342 MiB | 350–420 MiB |
  | One period's page | 209 MiB | 284 MiB |
  | The period list | 314 MiB | 387 MiB |
  | The home page's VAT figure | 158 MiB | 231 MiB |
  | Three of them at once | 242–329 MiB | 312–392 MiB |

  Two reconciliations also finish with the heap limited to 320 MiB. One takes 17–22 s of processor time, measured with one
  full processor; by calculation a server with half a processor needs about 34–44 s for one large read and 68–88 s for two
  at once, so a third caller then usually gets `vat.reconciliation-busy`.
  - The cap limits the journal lines, not the documents read.
  - Nothing limits how many period pages, period lists and home pages are read at once.
- The reconciliation over a range reads the filed returns and the documents after its journal snapshot, so one read can
  see what its journal part does not hold yet. A filing that commits in between shows its period as filed without its
  settlement in the accounts. A document posted in between is booked but not in the ledger: it shows as a ledger
  difference, or hides one of the same amount. The next read has both (SRE5).
