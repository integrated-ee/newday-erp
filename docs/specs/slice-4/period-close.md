# Slice 4 — period close: close blockers, the close refusal and the preview (#70)

**Goal.** An accountant (or an agent preparing the close) sees, before closing a period, every close step that is not
done: revaluation not posted, project WIP not posted, VAT returns not filed, recurring journals missed, received
e-invoices not booked. `period.close` refuses while a **hard** blocker remains and lists them all; **warnings** are
shown and recorded on the close but do not stop it. Modules report their own blockers through one provider slot, so
the kernel stays country-neutral and a new module (inventory's "cost pending", later) adds its blocker without
touching the kernel.

**Status.** Draft by the period-close test author, 1 Dec 2026 (night-3 brief, stage 1). Agents build from it; Villem
reviews afterwards.

**Issues:** #70 (close steps as commands with previews and explicit blockers). Builds on the kernel's periods (#26:
open, soft-closed, closed), month-end (#63, #69: `docs/specs/slice-4/month-end.md`), tax returns
(`docs/specs/slice-3/tax-returns.md`), projects WIP (`docs/specs/slice-3/services.md` J53–J60) and inbound
e-invoices (`docs/specs/slice-3/e-invoicing.md` N37–N51).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command · **Then** events or a typed error
(`code`, field). Every scenario is also simulated: the simulation returns exactly what execute writes and writes
nothing (K3). Dates are 2026 unless stated; the company's periods are the months of 2026, all open, unless stated.

## Model

- **The slot.** The kernel declares one chained provider slot, `PeriodSlots.CloseBlockers`
  (`period.close-blockers`): request `CloseBlockersRequest(company, start, end)` (the period to close), result a list
  of `CloseBlocker(severity, subject, error)`. It starts empty; every module that knows a close step adds its own
  blockers to the list it is given (and keeps the ones before it). A blocker's `error` is a typed error owned by the
  module (code, English message, `field` `start`, a rule, a suggested command, args); `subject` names what it is about
  (a date, a project code, `{returnCode}:{periodStart}`, a template code, an inbound id) and only orders and tells
  blockers of one code apart. Providers are pure and read through the command's read context like handlers, so what
  they read is in the close's read set: a change committed between deciding and committing the close reruns it (K4).
- **Severity.** `Hard` blockers refuse `period.close`; `Warning`s do not. Which is which is decided by the module, per
  code, below (open question 2 says why).
- **`period.close`** (unchanged fields: `start`). In this order: no period starts on `start` → `period.not-found`;
  the period is closed → `period.already-closed` (blockers are not asked); then the kernel asks the slot with the
  period's start and end, and sorts the blockers by error code, then subject (ordinal), so the order never depends on
  module registration order.
  - **Any hard blocker** → refused. `errors[0]` is `period.close-blocked`: `field` `start`, `rule` and `suggestion` of
    the first hard blocker, args `from`, `to` (the period), `count` (number of hard blockers), `blockers` (their codes
    in order, joined with `,`, one entry per blocker, so a code repeats for two subjects) and `warnings` (the
    warnings' codes the same way; absent when there are none). Then every hard blocker's own error, in order. Nothing
    is written.
  - **Otherwise** → `period.closed` (`PeriodClosed`) with `warnings`: the warnings' errors in order, or **null** when
    there are none (so a close without warnings is the same event as before #70).
- **The preview is the simulation of `period.close`** (design rule 3): simulating shows exactly the refusal or the
  event (with its warnings) that executing would give, and writes nothing. There is no separate preview command
  (open question 1). The workbench and agents simulate `period.close` to list what is left.
- **Soft close stays as it is** (`period.soft-close` is never blocked): it is the step before the close steps that
  must still post (revaluation, WIP), listed as its allowed commands (month-end G42). `period.reopen` is unchanged.

### Blockers in this increment

| Code | Module | Severity | Raised for the period [start, end] when | Subject, args, suggestion |
| --- | --- | --- | --- | --- |
| `revaluation.not-posted` | ledger | Hard | The items `revaluation.post` on `end` would revalue now (every open invoice or credit memo in a currency other than the base currency whose currency has a usable rate on `end` and whose difference `round(open × rate, base decimals) − open base amount` is not zero, each with document, remaining, remaining in base currency, rate and difference) differ from the items of the revaluation that holds (not reversed) on `end`; with no holding revaluation, when that list is not empty. So a holding revaluation is stale, and blocks, when an item was posted, settled, credited or unapplied with a date on or before `end` after it, when it lists an item no longer open, or when the rate of `end` was corrected (decision 13) | subject `end`; args `date` = `end`, and `no` = the holding revaluation's number when one exists; suggestion `revaluation.post`, or `revaluation.reverse` when `no` is given |
| `revaluation.rate-missing` | ledger | Hard | An open invoice or credit memo on `end` is in a currency that has no usable rate on `end` (`currency.rate-outdated` or no rate): the revaluation cannot run (decision 14) | subject and arg `currency`; arg `date` = `end`; rule `rate-usable`; suggestion `currency.set-exchange-rate` |
| `project.wip-not-posted` | projects | Hard | `project.post-wip` for the project as of `end` would post a journal entry now (the company has a project posting setup, the project's last WIP as-of date is not after `end`, and the WIP or the WIP accounts changed: J54–J56, J55a) | subject and arg `project` (code); arg `date` = `end`; suggestion `project.post-wip` |
| `vat.period-not-filed` | tax-returns | Warning | A tax period of a return the company files (`TaxReturnSlots.Definitions`) ends on a day in [start, end], is not before the definition's first period, and has no counting filing (status open; a pending filing counts as filed, K35) | subject `{returnCode}:{periodStart}`; args `returnCode`, `periodStart`; suggestion `vat.file-return` |
| `vat.amendment-pending` | tax-returns | Warning | Such a tax period is filed or amended and lists late documents (K20) | subject as above; args `returnCode`, `periodStart`, `count` (late documents); suggestion `vat.amend-return` |
| `journal.recurring-not-posted` | ledger | Warning | A recurring template has a journal dated in the period just before this one (the calendar period ending on `start − 1`) that held at that period's end (not reversed, or reversed with a date after it: decision 15) and no holding journal dated in [start, end] | subject and arg `code`; arg `date` = the latest such posting date; suggestion `journal.post-recurring` |
| `e-invoice.not-posted` | e-invoicing | Warning | An inbound e-invoice with a parsed invoice dated (issue date) in [start, end] is neither converted to a purchase invoice nor discarded | subject and arg `inboundId`; args `number`, `date`; suggestion `purchase.post-invoice` |

The kernel error `period.close-blocked` and every code above have English and Estonian texts and a next step
(`[Text]`, `[NextStep]`, #272).

## 1. The close and the preview (kernel, any module)

Givens: periods October and November open; test modules A and B fill the slot from a test stream of raised
blockers dated in the period (A reports the ones raised as A's, B the ones raised as B's).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC1 | No blockers | `period.close` November | `period.closed` {start 1 Nov, warnings null}; the calendar has November closed |
| PC2 | A: hard `close-a.cost-pending` (subject `ITEM-1`, rule `cost-adjusted`, suggestion `cost.adjust`) dated 10 Nov | `period.close` November | Refused. `errors[0]`: `period.close-blocked`, field `start`, rule `cost-adjusted`, suggestion `cost.adjust`, args `from` 2026-11-01, `to` 2026-11-30, `count` 1, `blockers` `close-a.cost-pending`; `errors[1]`: A's error exactly. Nothing written, November still open |
| PC3 | A: hard `close-b.zeta` (subject Z); B: hard `close-a.alpha` (subject Y) and hard `close-a.alpha` (subject X); A: warning `close-a.note` | `period.close` November | Refused; `errors[0]` names the rule and suggestion of `close-a.alpha` X; args `count` 3, `blockers` `close-a.alpha,close-a.alpha,close-b.zeta`, `warnings` `close-a.note`; then the errors of X, Y, Z in that order. Registering B before A gives the same result |
| PC4 | A: warnings `close-a.note` (subject 2) and `close-a.memo` (subject 1) | `period.close` November | `period.closed` {start 1 Nov, warnings [memo, note]}: closes, and the event records the warnings |
| PC5 | PC2's blocker | Simulate `period.close` November | The same refusal as executing; nothing written (the preview). After A clears it: the simulation shows `period.closed` as PC1, then execute commits exactly that |
| PC6 | A: a hard blocker dated 10 Oct | `period.close` November; then October | November closes (the provider is asked for 1–30 Nov only); October is refused `period.close-blocked` |
| PC7 | PC2's blocker | `period.soft-close` November allowing `x.y`; `period.reopen` November | `period.soft-closed` and `period.reopened` as before: soft close is never blocked |
| PC8 | November closed (no blockers); then A raises a hard blocker dated 10 Nov | `period.close` November; `period.close` 15 Nov | `period.already-closed` (`start`), not `period.close-blocked`; `period.not-found` (`start`) |
| PC9 | A hard blocker raised and `period.close` November run concurrently (PostgreSQL, many rounds) | Both commit or one is refused | Never a committed close whose decision missed a blocker committed before it: if both commit, the blocker's event comes after the close in the log; otherwise the close is refused `period.close-blocked` |

## 2. Revaluation (ledger, hard)

Givens: month-end §4 — SI-1 to C 124.00 USD and PI-1 from V 1000.00 USD, posted 5 Nov at 0.92; USD 0.95 from
30 Nov (`docs/specs/slice-4/month-end.md`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC20 | §4 givens | `period.close` November | Refused `period.close-blocked` (rule `revaluation-posted`, suggestion `revaluation.post`, `count` 1); `errors[1]`: `revaluation.not-posted`, field `start`, args `date` 2026-11-30 |
| PC21 | §4 givens; `revaluation.post` 30 Nov (RV-1) | `period.close` November | `period.closed`, warnings null |
| PC22 | PC21, then `revaluation.reverse` RV-1 | `period.close` November | Refused `revaluation.not-posted` again: a reversed revaluation does not count |
| PC23 | USD 0.92 on 30 Nov (no 0.95); or SI of 1.00 USD with 0.921 on 30 Nov (rounds to the booked 0.92) | `period.close` November | Closes: nothing would be revalued (zero differences, as `revaluation.nothing-to-revalue`) |
| PC24 | Only EUR invoices; or only PR-1, 50.00 USD received from C and not applied | `period.close` November | Closes: base-currency items and payments are not revalued (month-end G35) |
| PC25 | SI-1 alone, paid in full on 20 Nov | `period.close` November | Closes: SI-1 is not open on 30 Nov |
| PC26 | §4 givens (items from 5 Nov) | `period.close` October | Closes: nothing was open on 31 Oct |
| PC27 | PC21, then SI-2 (50.00 USD net) to C posted 29 Nov at 0.92 (a 30 Nov posting would be booked at 0.95 with no difference, decision 12) | `period.close` November | Refused `revaluation.not-posted` with args `date` 2026-11-30 and `no` RV-1, suggestion `revaluation.reverse`: RV-1 does not cover SI-2. After reversing RV-1 and revaluing (RV-2): closes |
| PC28 | Month-end G46, USD only at 0.92 (no USD difference): SI-2 in GBP whose only rate is the ECB import of 5 Nov | `period.close` November | Refused; `errors[0]` rule `rate-usable`, suggestion `currency.set-exchange-rate`; `errors[1]`: `revaluation.rate-missing` (field `start`, args `currency` GBP, `date` 2026-11-30), not `revaluation.not-posted`: neither posting nor reversing a revaluation helps until the rate is there |
| PC60 | PC21 (RV-1 lists PI-1 and SI-1), then 62.00 USD received from C on 20 Nov and applied to SI-1, recorded after RV-1 | `period.close` November | Refused `revaluation.not-posted` (args `date` 2026-11-30, `no` RV-1; suggestion `revaluation.reverse`): SI-1's remaining changed. The same with 124.00 USD on 25 Nov (SI-1 no longer open but listed). After reversing RV-1 and revaluing (RV-2): closes |
| PC61 | PC21, then the credit memo of SI-1 posted 28 Nov | `period.close` November | Refused `revaluation.not-posted` (`no` RV-1): SI-1 is no longer open on 30 Nov |
| PC62 | §4 givens with SI-1 paid in full (PR-1 applied 20 Nov) before RV-1, so RV-1 lists PI-1 only; then that settlement unapplied on 29 Nov | `period.close` November | Refused `revaluation.not-posted` (`no` RV-1): SI-1 is open again on 30 Nov with a difference RV-1 does not list |
| PC63 | PC21, then the USD rate of 30 Nov corrected to 0.96 | `period.close` November | Refused `revaluation.not-posted` (`no` RV-1): RV-1 was computed at 0.95. A correction back to 0.95 closes again |
| PC29 | §4 givens; November soft-closed allowing only `revaluation.post` | `revaluation.post` 30 Nov, then `period.close` November | RV-1 posts into the soft-closed month; the close commits (the month-end workflow: soft close, close steps, close) |

## 3. Project WIP (projects, hard)

Givens: services J54 — WEB-1 with the month's entries approved (WIP 1529.65 as of 30 Nov), accounts 1250 and 3050.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC30 | The project posting setup (1250 / 3050); no WIP posted | `period.close` November | Refused `period.close-blocked` (rule `wip-posted`, suggestion `project.post-wip`); `errors[1]`: `project.wip-not-posted`, field `start`, args `project` WEB-1, `date` 2026-11-30 |
| PC31 | PC30, then `project.post-wip` WEB-1 as of 30 Nov | `period.close` November | Closes |
| PC32 | No project posting setup | `period.close` November | Closes: the company does not post WIP |
| PC33 | PC31, then the posting setup moved to 1260 / 3060 (J55a) | `period.close` November | Refused `project.wip-not-posted` (WEB-1): `project.post-wip` would move the WIP to the new accounts |
| PC34 | The setup; WIP posted as of 31 Dec (posting date 31 Dec), never as of 30 Nov | `period.close` November | Closes: WIP as of 30 Nov can no longer be posted (`project.wip-as-of-before-last`), so it cannot block |
| PC35 | The setup; WEB-1 and FIX-1 (F1 5000.00 dated 30 Nov, earned and unbilled, J58) both unposted | `period.close` November | Two blockers, FIX-1 then WEB-1 (`blockers` `project.wip-not-posted,project.wip-not-posted`, `count` 2) |

### Record directories (ADR 0022, PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC36 | A record directory grouping toy customers by first letter | 20 creates in group W run concurrently | All commit (reruns allowed); the row `W` lists the 20 keys in ordinal order at version 20 |
| PC37 | WEB-1 with WIP posted as of 30 Nov (no blocker) | `period.close` November, while another app server creates FIX-1 (F1 5000.00 dated 30 Nov) between the close's phases | The close reruns and is refused `project.wip-not-posted` (FIX-1); without FIX-1 it commits |
| PC38 | Toy customers in several groups, some updated | `RebuildProjectionsAsync` | Every directory row identical (keys and version) to what the commits wrote |

## 4. VAT returns (tax-returns, warning)

Givens: tax returns K1 — Demo OÜ (EE) with the returns TEST (monthly) and KMD (the EE pack) and the November documents.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC40 | Nothing filed | `period.close` November | `period.closed` with warnings `vat.period-not-filed` KMD:2026-11-01 then TEST:2026-11-01 (args `returnCode`, `periodStart` 2026-11-01; suggestion `vat.file-return`) |
| PC41 | TEST November filed by hand (K1); KMD not | `period.close` November | Closes with the KMD warning only. A pending electronic TEST filing (K35) counts as filed too |
| PC42 | TEST November filed; SI-9 posted 10 Dec with document date 28 Nov (K20: November's late documents [SI-9]) | `period.close` November | Closes with warnings `vat.amendment-pending` TEST:2026-11-01 (args `count` 1, suggestion `vat.amend-return`) and `vat.period-not-filed` KMD:2026-11-01 |
| PC43 | Nothing filed | `period.close` October | Warnings for the October tax periods only (KMD:2026-10-01, TEST:2026-10-01) |
| PC44 | K31: October closed in the books while TEST October is open | — | Still reachable: an unfiled VAT period never refuses a close |

## 5. Recurring journals and received e-invoices (warnings)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC50 | Template RENT; RENT posted 1 Oct (GJ-1); nothing in November | `period.close` November | Closes with the warning `journal.recurring-not-posted` (args `code` RENT, `date` 2026-10-01; suggestion `journal.post-recurring`) |
| PC51 | PC50, then RENT posted 1 Nov | `period.close` November | Closes, warnings null |
| PC56 | RENT posted 1 Oct (GJ-1) and reversed by hand on 5 Nov (`journal.reverse` GJ-1 dated 5 Nov) | `period.close` November | Closes with the warning `journal.recurring-not-posted` (`date` 2026-10-01): GJ-1 held at the end of October |
| PC52 | RENT posted 1 Oct and reversed in October (`journal.reverse` GJ-1 dated 1 Oct); or RENT never posted; or only a manual journal posted on 1 Oct | `period.close` November | Closes, warnings null: only a template's holding posting in the previous period makes it look due |
| PC53 | e-invoicing set up; D1 (A-1001, dated 3 Nov) received, not converted | `period.close` November | Closes with the warning `e-invoice.not-posted` (args `inboundId` D1, `number` A-1001, `date` 2026-11-03; suggestion `purchase.post-invoice`) |
| PC54 | D1 converted to PI-1 (N51); or D1 discarded | `period.close` November | Closes, warnings null |
| PC55 | D1 received | `period.close` October | Closes, warnings null (D1 is dated in November) |

## Invariants (property-tested)

- **Closing never succeeds while a hard blocker exists.** Random sequences of raising and clearing test blockers
  (hard and warning, dated in October or November), `period.close`, `period.soft-close` and `period.reopen` of either
  month: a close commits exactly when the blockers committed before it hold no hard one in its period, and then its
  `warnings` are exactly that period's warnings in order; otherwise it is refused `period.close-blocked` listing
  exactly the hard ones. In memory and on PostgreSQL.
- **The preview equals what close does.** In every sequence the simulation of each `period.close` returns the same
  events and errors as its execution right after (and writes nothing).
- **Revaluation stays current.** Random USD invoices, credit memos, payments applied to them, unapplications (all
  dated in November), rate corrections of 30 Nov, revaluations, their reversals, closes and reopens of November: a close
  commits exactly when posting the revaluation again would give the same items as the holding one (or, without one,
  when there is nothing to revalue); the oracle is `revaluation.reverse` of the holding revaluation then
  `revaluation.post` on 30 Nov, simulated before each close.
- Replay of the event log rebuilds identical state, including closes with warnings.

## Known limits (follow-up issue)

- **Read cost on big companies.** Each close reads, through the providers, every project of the company (the record
  directory), the invoice and credit memo rows of the revaluation months, the inbound e-invoices of the period and
  the template postings of two periods; a company with thousands of each makes the close slow and its read set large
  (any concurrent change reruns it). Fine for pilot sizes; indexes of only what is open are the follow-up.

## Not in this increment

- **Accruals** (a close step that posts accrued expenses from purchase orders or contracts): there are no purchase
  orders yet; manual accruals are reversing general journals (month-end G11). Follow-up.
- **A per-company close checklist** (custom steps, who signs off, per-company severities): not trivial (a versioned
  record, its own commands and a screen); follow-up. The blockers above are the checklist for now.
- **Cost pending** (design doc: month-end close is blocked until cost adjustment clears) comes with inventory; it will
  be a hard blocker through the same slot.
- **Unposted documents** beyond received e-invoices: sales and purchase documents have no drafts (they are posted
  directly), and quotes post nothing. Unmatched bank entries dated in the period (bank stream) and unreadable inbound
  files (no date) are follow-ups.
- **The close workbench screen.** The backend (simulate `period.close`) is what it reads; the designed screen is a
  follow-up.
- **Closing periods in order** (refusing to close November while October is open) and **year-end close** (income
  statement to retained earnings) are not part of #70's backend here. Year-end close is specified in `docs/specs/year-end-close.md` (#71).

## Open questions (decided)

1. **The preview is the simulation of `period.close`, not a separate `period.close-preview` command or read.** A
   read cannot ask providers (reads have no read context), and a second command would be a second code path that can
   disagree with the close; "preview equals what close refuses" then holds by construction (simulate equals
   execute). Cost: on a refusal the warnings are visible only as codes (`warnings` arg); their full errors appear in
   the simulation once the hard blockers are cleared, and on the `period.closed` event.
2. **Hard versus warning.** Hard = a computed period-end posting that must be dated in the period and can never be
   posted once it is closed, so the closed books would stay wrong: revaluation (IAS 21 at every reporting date; one
   agent-allowed command, reversed next day) and project WIP (the company opted in with a posting setup; one
   command). Warnings = obligations that do not post into the closed period or are corrected outside it: an unfiled
   VAT return is filed *from* the closed books (KMS §27(1): by the 20th of the next month; closing first freezes what
   is filed, and a later change raises `vat.amendment-due`), a pending amendment goes to the authority, a missed
   recurring journal can only be guessed (templates have no frequency; schedules are kernel records a module cannot
   list), and a late purchase invoice is booked in the current period (KMS §31(9)). The issue lists "unfiled VAT" as a
   blocker; it is a warning here for those reasons and so tax-returns K31 (October closed while its VAT period is open)
   stays valid. **Villem may want it hard**; it is one line in the tax-returns provider.
3. **One refusal error plus the blockers' own errors.** `period.close-blocked` carries the first blocker's field, rule
   and suggestion and all codes in args, as the brief asks; the blockers' own errors follow so an agent or the
   workbench gets each one's message, args and next command without parsing.
4. **Sorted by code, then subject**, by the kernel, so the "first blocker" does not depend on module order.
5. **Warnings recorded on `period.closed`** (`warnings`, null when none): the audit shows what the closer knowingly
   left open. Old events have no field and read as null; existing closes and their comparisons are unchanged.
6. **Revaluation coverage.** A holding revaluation on the period end clears the blocker only for the items it lists;
   an item posted (or back-dated) into the period after it blocks again, with `revaluation.reverse` as the next step
   (month-end decision 7: revaluing again needs the earlier run reversed). A currency without a usable rate blocks,
   because the revaluation cannot run.
7. **WIP blocks exactly when `project.post-wip` as of the period end would post**, so the blocker and its fix cannot
   disagree; a project whose WIP was already posted as of a later date does not block (it cannot be fixed).
8. **VAT periods checked are those ending in the accounting period**, so a quarterly return warns only when its
   quarter ends, and a yearly accounting period checks all its months. A company that is not VAT registered but is
   offered a return by its pack will see the warning; a registration flag is a follow-up.
9. **Existing tests whose givens close a period with a hard blocker** are rerouted to reach the same state without
   it: month-end G42 ("a closed November refuses the revaluation") closes November while the 30 Nov rate is still
   0.92 (nothing to revalue) and sets 0.95 afterwards; services J59 closes November before the WIP posting setup
   exists. The scenarios' meaning is unchanged.
10. **Migration** (design doc: periods before a cutover "close at once" after `migration.post-period-summary`) will
    need its own rule for blockers; not in this increment.
11. **How the projects provider finds every project (implementer, 1 Dec).** A project is a record and its creation emits
    no event (J11), so no event-folded row lists a company's projects, and a fixed-price project can have earned WIP
    without any event (PC35 FIX-1). The kernel gains record directories (ADR 0022): `projects.directory/{company}` lists
    the keys of the company's project records, written when a project's first version commits, rebuilt from the
    records, and read inside the close's read set, so a project created during a close reruns it.
12. **Revaluation coverage needs a non-zero difference (implementer, 1 Dec).** The blocker follows the table: an open
    item blocks only when its difference is not zero and the holding revaluation does not list it (or its currency has
    no usable rate). An item posted at the closing rate after the revaluation (PC27's SI-2 at 0.95 on 30 Nov) has a zero
    difference and does not block, since reversing and revaluing again would post the same revaluation; blocking it
    would also block forever an item booked at the closing rate before the revaluation (which never lists it). PC27 as
    written expects the block; it needs SI-2 at a different rate (e.g. posted 29 Nov at 0.92) to test the rule.
13. **A holding revaluation must equal posting it again** (code review, 1 Dec; replaces the coverage part of 6 and
    12). The blocker compares the holding revaluation's items (document, remaining, remaining in base currency, rate,
    difference) with what `revaluation.post` on the period end would compute now. Comparing document numbers alone
    let a settlement, credit memo or unapplication dated in the period, or a corrected period-end rate, recorded after
    the revaluation leave a closed period with wrong unrealised differences that can never be fixed. Items with a zero
    difference are in neither list (decision 12 still holds). The fix is always `revaluation.reverse` then
    `revaluation.post`.
14. **A missing rate is its own blocker, `revaluation.rate-missing`** (rule `rate-usable`, one per currency, suggestion
    `currency.set-exchange-rate`), because posting or reversing a revaluation cannot help until the rate exists.
    Currencies with a usable rate are still checked for `revaluation.not-posted`.
15. **A template posting reversed after the previous period still counts as posted in it** (code review, 1 Dec). The
    warning asks "was the template in use at the end of last period, and is it missing now?": a reversal dated after
    that period is a later correction and does not change that it was in use; a reversal dated in the period itself
    means the posting was a mistake and gives no evidence (PC52, PC56).
16. **Record directories and deployments** (ADR 0022). A directory is a synchronous projection: during a rolling
    deploy an old app server that does not know it would create records without updating the row, as with any new
    synchronous projection. Deploy the version that registers it before decisions rely on it, then rebuild
    (`RebuildProjectionsAsync`), which rebuilds directory rows from the records (PC38).
