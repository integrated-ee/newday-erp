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

## Added for #318 (the close reads only what can still block; a plan footprint limit)

**Status.** Draft by the #318 spec author, 14 Dec 2026, from the orchestrator's decisions after an architect review;
revised the same day after the `code-reviewer` spec review (B1, M1–M5, minors 1–13) and its re-review. Waits for `villem-approved` like
the rest of this spec.

**The bug.** `period.close` crashes on a big company. Reproduced on the PostgreSQL kernel with every shipped module, on
a server with default settings (100 connections, `max_locks_per_transaction` 64): a company with 3,000 projects and
2,000 open USD invoices previews fine (`period.closed`, 7.6 s), and executing it throws `PostgresException` SQLSTATE
53200 "out of shared memory" after 7.9 s (read set 14,041, peak advisory locks 12,392). It is a crash, not a typed
refusal, and the preview does not show it. Phase 2 takes one advisory lock per stream read (`LockSet`), and the
providers read everything that ever existed: four streams for every project ever created (`projects.project`,
`.ledger`, `.unbilled`, `.wip-accounts`), even one with no events, and one `payments.open-item` stream for every
foreign-currency invoice or credit memo since the first period. A 320-project company already needs 1,521 locks
against 131 for a 20-project one.

**The fix, in two parts.** A kernel limit turns any plan too large for the database into a typed refusal that the
preview shows too (decisions 17 and 18), and the two providers that read history read only the subjects that can
still block (decisions 19 to 21). The per-subject rules of §2 and §3 do not change; only which subjects are visited.
The decisions continue the numbering of "Open questions (decided)" at the end of this spec.

17. **The plan footprint and its limit (kernel).**
    - **What is counted.** The footprint of a plan is the number of distinct names in the union of: every stream its
      steps read (event streams, records, synchronous projection rows, record directories, ledger balance reads), every
      stream it appends an event to, every record it saves, every synchronous projection row it writes, every number
      series it draws from (company and series), and the company's period calendar when a step posts a journal entry.
      These are exactly the keys `LockSet.For` turns into advisory locks on PostgreSQL. The footprint counts names, not
      lock hashes, so both kernels count the same and a hash collision never changes it.
    - **Over the whole plan.** Every step counts, reactor follow-ups and the steps of an approval run included, and so
      do the reads of handlers, validators, contributors, providers, defaulters, decision rules (rule bindings) and
      partner (Wasm) hooks alike: whatever the steps' recorded reads hold. A name read by two steps, or read and
      written, counts once. What `PlanPolicy` adds after the steps (its policy reads, approval-queue and notice events
      and rows) counts too: the runner checks the footprint again after the policy and refuses the plan the same way
      when the policy's additions take it over the limit (`command` is then the plan's last step's contract name).
    - **The refusal.** `PlanRunner` refuses a plan whose footprint exceeds `MaxPlanFootprint`, as it refuses one over
      `MaxSteps`: the step during which the footprint first exceeds the limit is refused, the plan stops there and
      nothing is written. The error is `kernel.plan-too-large`: field null, rule `plan-footprint`, no suggested
      command, args `limit` (the limit) and `command` (the refused step's contract name). It has English and Estonian
      texts and a next step (`[Text]`, `[NextStep]`, #272), for example "{command} needs more than {limit} records at
      once, the most one plan may touch. Nothing was saved." / "{command} vajab korraga rohkem kui {limit} kirjet,
      rohkem kui üks plaan tohib puudutada. Midagi ei salvestatud."; next step "Ask an administrator about the plan
      footprint limit (`Kernel:MaxPlanFootprint`)." / "Palu administraatoril plaani mahupiirang
      (`Kernel:MaxPlanFootprint`) üle vaadata."
    - **Early.** One counter per plan is shared by every `RecordingReadContext` the runner creates for it (the step's,
      the subject reads', the policy facts' and the reactors'); on PostgreSQL it is reset on each pass of the keyring
      loop, so a pass counts its own plan only. It counts the plan's distinct names as reads are served: the reads and
      writes of earlier steps and the reads so far. The read that would make the count `limit + 1` is not served: it
      throws the footprint abort, and the runner turns the abort into the refusal above (the refused step records no
      reads). So a failing preview costs at most `limit` reads, not the whole read set. Writes are counted once the
      step has decided; a step whose writes take the footprint over the limit is refused the same way.
    - **The abort passes through every kernel guard,** as `StreamNotLoadedException` does. This extends
      rule-bindings decision 11 (`docs/specs/rule-bindings.md`): the abort is added to the exceptions that pass through
      a provider step untouched (`RuleEngine.PassesThrough`, never `kernel.rule-provider-failed`), to those the policy
      facts derivation lets through (`PlanRunner`'s facts outcome, never `kernel.policy-facts-failed`) and to those the
      Wasm host passes through from a host read (`WasmPluginHost.RecordFailure`, never `plugin.host-function-failed`).
      Module code never catches it (handlers and providers do not catch exceptions they do not own).
    - **Deterministic.** The same plan on the same state gives the same footprint and the same outcome on both kernels,
      in simulate and in execute, whatever the PostgreSQL settings and whatever other transactions do. On PostgreSQL a
      plan refused for its footprint is answered from phase 1 and takes no advisory lock, also when it touches a hot
      stream (lock-first never runs for it). A plan re-decided in phase 2 (after a conflict) that now exceeds the
      limit is refused and rolled back without taking more locks.
    - **Configuration.** `PostgresKernelOptions.MaxPlanFootprint` and the same option on the in-memory kernel; the host
      reads `Kernel:MaxPlanFootprint` as it reads `Kernel:MaxSteps`. `IPlanLimits` gains `MaxPlanFootprint` with a
      default interface implementation that returns `CommandPlan.DefaultMaxPlanFootprint`, so other implementers do
      not change. It is not added to the UI metadata (no client sizes a plan by it). The generated contracts change only
      by the two new error codes (`kernel.plan-too-large`, decision 18's `kernel.locks-exhausted`) and their texts;
      the implementation PR regenerates them.
    - **The default is 5,000** (`CommandPlan.DefaultMaxPlanFootprint`). Before fixing it, the implementer measures the
      largest footprint of:
      - every plan in the test suites on `main` before #318 (both kernels), excluding the `Category=Performance` tests;
      - on the demo company (the generated 24-month company): `period.close`, `revaluation.post`, the year-end close and
        the cost adjustment;
      - the migration tool's largest plans, only if they can be replayed locally, never against production.

      It is measured with decisions 19 and 20 in place (the close and the revaluation as they read after #318). The
      tests added by #318 are not part of the measurement: the limit tests (PC70–PC76, PC91, PC92) set their own limit,
      and the performance scenarios are bounded on their own (PC95 is expected near 2,600 names; its absolute lock
      bound covers it, not the twice-the-maximum rule). The figures go in the PR and in
      `docs/system/components/Kernel.md`. The default must stay at least twice the largest measured footprint. If twice the maximum is above 5,000, the implementer stops and the issue gets
      `needs-villem` with the figures; no test is changed to fit under the default. The default is never raised above
      7,800, the number of locks a default server's lock table is sized for (64 per transaction × its 122 backend
      slots).
    - **Why a limit.** It is the safety net, not the fix: decisions 19 to 21 fix the close. A default server's shared
      lock table is shared by all sessions (the reproduction overflowed at about 12,400 advisory locks), and a plan
      whose locks do not fit throws 53200 at an arbitrary point. The limit bounds what any command, present or future
      or partner, can ask for, and makes the worst case a typed refusal that the preview shows.
18. **A raw 53200 never escapes a command.** A plan under the limit can still find the shared lock table full: other
    transactions hold many locks at that moment, or the server is configured smaller than the default. The PostgreSQL
    kernel catches SQLSTATE 53200 only where a plan's advisory locks are taken (the lock batches of `LockAndReadAsync`
    and `TryLockAsync`), or elsewhere in the plan's transaction when the error's hint names
    `max_locks_per_transaction`; any other out-of-memory error surfaces as today. It rolls the transaction back and
    refuses the plan with `kernel.locks-exhausted`: field null, rule `lock-table-full`, no suggested command, args
    `command` (the plan's first step's contract name) and `locks` (the number of locks the plan needed), with English
    and Estonian texts and a next step ("The database could not lock everything {command} needs at this moment.
    Nothing was saved." / "Andmebaas ei saanud praegu lukustada kõike, mida {command} vajab. Midagi ei salvestatud.";
    next step "Try again with the same command id; if it keeps failing, ask an administrator." / "Proovi sama
    käsutunnusega uuesti; kui see ikka ei õnnestu, pöördu administraatori poole."). The kernel logs a warning with the
    footprint. The refusal is not stored as the plan's result, so a retry with the same ids runs the plan again. Unlike
    decision 17 this outcome depends on other transactions, so the simulation can differ from it, as with a conflict.
    The kernel does not retry by itself.
19. **Projects: the close reads only candidate projects.**
    - **When a project can block at E** (the period end). `project.wip-not-posted` is raised when `WipHandlers.Change`
      gives a WIP as of E other than the posted WIP, or moved WIP accounts (§3). Moved accounts need posted WIP other
      than 0. With posted WIP 0 the project needs WIP as of E other than 0: for time and materials an approved billable
      entry dated on or before E that was not invoiced as of E, so it is either unbilled now or on an invoice posted
      after E (an invoice credited after E leaves its entries unbilled now); for fixed price and milestones a plan line
      due or completed by E that was not invoiced as of E, so it is uninvoiced now or invoiced after E. So a project can
      block at E only if at least one of these holds:
      - (a) its posted WIP is not 0;
      - (b) its unbilled row is not empty;
      - (c) it has an invoice posted after E;
      - (d) it is fixed-price or milestone-billed and a line of its billing plan is not invoiced now.

      These are the candidates. A project that meets none (an idle project with no entries, a time-and-materials
      project invoiced in full before E with no WIP posted, a fixed-price project invoiced in full) is never read. (The
      first draft's separate condition "a completed milestone is not invoiced" is implied by (d) and is dropped; folded
      on its own it would also have kept projects listed for ever.)
    - **New rows.** Pure folds, no reads and no clock. Rows hold project codes, plan line codes, counts, flags and
      dates only, in ordinal order of the code, never a name or an amount. The implementer may rename the categories
      and logs it on #194.
      - `projects.wip-open/{company}:{bucket}`: per project of the bucket, `UnbilledEntries` (a count) and `WipPosted`
        (a flag). The events that write it are the approval of a billable entry, an entry's reversal, an entry invoiced
        or credited, and a WIP posting that changes the flag; a rejection never does (a rejected entry was never
        unbilled). Each entry event adds `IsUnbilled(After) − IsUnbilled(Before)` of that entry to its project's count
        (`IsUnbilled` is the test the `projects.unbilled` fold applies), so the count always equals the number of
        entries in the project's `projects.unbilled` row. `WipPosted` is "posted WIP is not 0", taken from the project
        ledger's state after the WIP posting. A project is listed
        while its count is not 0 or its flag is set, and leaves the row when both are clear. This gives (a) and (b).
      - `projects.invoiced-month/{company}:{yyyy-MM}:{bucket}`: per project of the bucket with an invoice posted in that
        month, the latest posting date of its invoices in that month. Never shrinks: a credit memo does not remove a
        project. This gives (c): only entries dated after E are candidates.
      - `projects.invoiced-months/{company}:{bucket}`: the months for which an `invoiced-month` row of the bucket
        exists. Never shrinks. Its key is emitted on a project's first invoice in a month, which the project ledger's
        state before the event shows (no invoice of that project posted in that month yet). The kernel then rewrites
        the row and bumps its version even when its content does not change (another project of the bucket already
        listed the month), so such an invoice takes an exclusive lock on the bucket's index row.
      - `projects.billing-plans/{company}:{bucket}`, a record projection (ADR 0023) of the project records: for each
        fixed-price or milestone project of the bucket, the codes of its billing plan lines in its current version. A
        project changed to time and materials, or whose plan becomes empty, leaves the row.
      - `projects.plan-invoiced/{company}:{bucket}`: per project of the bucket, the plan line codes that the project
        ledger's state after the event shows as invoiced (`PlanLineProgress.InvoiceNo` not null). (d) holds for a
        project with a code in `billing-plans` that is not in `plan-invoiced`.
      - **Buckets.** 16 per company: the unsigned 64-bit FNV-1a hash of the project code's UTF-16 code units (offset
        basis 14695981039346656037, prime 1099511628211, as `LockSet`), modulo 16, written as two digits `00` to `15`.
        Stable across processes and versions; never `string.GetHashCode`. Changing the hash or the bucket count is a
        refold.
      - **State-aware keys.** `wip-open`, `invoiced-month`, `invoiced-months` and `plan-invoiced` are registered with
        decision 20's state-aware key overload (the key function sees the states before and after the event).
      - **No key without a change.** For the content rows (`wip-open`, `invoiced-month`, `plan-invoiced`, and decision
        20's `fx-open` and `fx-closed`) a key function returns no key for an event that changes neither a row's
        membership nor anything the row stores (a count, a flag, a latest date, a code list), so such an event writes
        no row and takes no lock on one. The month index rows follow their own rule (above and in decision 20): a row
        that is keyed is always rewritten and its version bumped, even when its content stays the same.
    - **The provider.** `WipCloseBlockers` reads the company's posting setup and accounting currency as today, then the
      16 `wip-open` rows, the 16 `invoiced-months` rows and, for each bucket, the `invoiced-month` rows of the months it
      lists from month(E) on, and the 16 `billing-plans` and 16 `plan-invoiced` rows. The candidates are the projects
      listed in `wip-open`, those listed in an `invoiced-month` row with a latest date after E, and those meeting (d),
      without repeats, in ordinal order. Reading the months from the index (not up to the calendar's last period) also
      covers postings dated outside the calendar, which `CheckPeriods` allows while a company has no calendar. For
      each candidate it reads the project and its ledger, skips it when its last WIP as of date is after E
      (`BeforeLast`, as today), and decides with `WipHandlers.Change`. `Change` gains a `readHeld` parameter: the
      provider passes false for a candidate whose posted WIP is 0, so `projects.wip-accounts` is not read (moved
      accounts need posted WIP); `project.post-wip` (`Post`) passes true and reads it unconditionally, as today. The
      close no longer reads `projects.directory`; the directory stays for its other uses (ADR 0022).
    - **Cost.** A fixed set of about 70 rows (16 each of `wip-open`, `invoiced-months`, `billing-plans` and
      `plan-invoiced`, and the setup) plus the `invoiced-month` rows that exist from month(E) on (at most 16 per
      month), and per candidate at most 4 streams (project, ledger, unbilled, WIP accounts) plus, through
      `WipHandlers.Wip` (WipHandlers.cs:158-166), one invoice link per invoice posted after E and one entry stream per
      entry on those invoices (k entries invoiced after E cost k reads), and the invoice links of invoices posted on or
      before E and credited after it. Nothing grows with projects that cannot block.
    - **Concurrency.** Every row the candidates come from is in the close's read set, and a change that makes a project
      a candidate writes one of them (an approval writes `wip-open`, a new fixed-price project writes
      `billing-plans`, an invoice writes `invoiced-month`). So a close decided before such a change commits reruns
      (K4), as in PC9 and PC37. The cost on the write side: the approval of a billable entry, an entry's reversal, an
      invoice or credit memo of entries, and a WIP posting that changes the flag now also take an exclusive lock on
      one of 16 `wip-open` rows per company, and a project invoice on one of 16 `invoiced-month` rows of its month
      (and, on the project's first invoice in that month, the bucket's `invoiced-months` row), so two such commands
      on projects of the same bucket serialise on that row.
20. **Revaluation reads only items open at E.**
    - **Which items can be open at E.** Today `Revaluations.OpenItemsOn` reads every invoice and credit memo of the
      currency ever posted, month by month from the first period, through the append-only `ledger.currency-items`. An
      item that is not open now but was open at E differs between the two dates only by a settlement dated after E, an
      unapplication dated after E (of a settlement dated on or before E) or a reversal dated after E; so the latest of
      its settlement, unapplication and reversal dates is after E. The candidates for E are therefore the items open
      now plus the items not open now whose latest such date is after E.
    - **New rows** (no personal data: never `PartyName`, which is personal data (`docs/specs/slice-4/personal-data.md`);
      if a row ever needs the party it stores the `PartyRef`):
      - `ledger.fx-open/{company}:{currency}:{bucket}`: the document numbers of the invoices and credit memos (role not
        payment) in that currency that are open now (not reversed, remaining not 0). Bucket as in decision 19, of the
        document number.
      - `ledger.fx-closed/{company}:{currency}:{yyyy-MM}:{bucket}`: the ones not open now, as `(documentNo, latest
        date)`, the latest date being the latest of the item's settlement posting dates, unapplication dates and
        reversal date, and the month that date's month. An item with none of these dates (never open) is in no row.
      - `ledger.fx-closed-months/{company}:{currency}:{bucket}`: the months for which an `fx-closed` row of the bucket
        exists. Never shrinks. Its key is emitted whenever an item enters an `fx-closed` month row; the row is then
        rewritten and its version bumped even when the month was already listed.

      An event that changes an item's open state or its latest date moves it, in the same fold, out of its old row and
      into its new one; an event that changes neither gives no key for `fx-open` or `fx-closed` (decision 19, no key
      without a change). Items in
      the base currency are listed too, as in `ledger.currency-items` (the fold does not know the base currency);
      revaluation never reads their rows.
    - **The read.** `OpenItemsOn` reads, per foreign currency, the 16 `fx-open` rows, the 16 `fx-closed-months` rows
      and, for each bucket, the `fx-closed` rows of the months it lists from month(E) on; the candidates are the items
      in `fx-open` and those in `fx-closed` with a latest date after E. Then it reads each candidate's open item and
      applies today's as-of test unchanged (posted on or before E, not reversed on or before E, remaining as of E not
      0). It also keeps today's calendar filter, so the result equals the full scan exactly: a company without a
      period calendar has no items to revalue, and an item posted before the first day of the month in which the
      calendar's first period starts is skipped (today's month loop starts there). Reading the months from the index
      also covers settlement dates outside the calendar (decision 19). `Compute` is
      unchanged, so this applies to `revaluation.post` and to both revaluation blockers (`revaluation.not-posted`,
      `revaluation.rate-missing`) alike. `ledger.currency-items` is no longer read; it is removed when nothing else
      reads it.
    - **The kernel API this needs (additive).** The settle, unsettle and reverse events of an open item carry no
      currency, so the row key depends on the item's state. The kernel gains a multi-event synchronous projection
      overload whose key function receives the `SyncFoldInput` (stream, event, the stream's state before and after the
      event) and returns zero or more row keys, and whose fold receives the key and the input; so one event can take an
      item out of one row and into another. Same guarantees as the other synchronous projections: written in the commit
      transaction, in the read set of whoever reads the row, rebuilt identically by replay. Decision 19's `wip-open`,
      `invoiced-month`, `invoiced-months` and `plan-invoiced` use the same overload. The call sites that today assume a
      row key follows from the stream and the event alone pass the states before and after the event too:
      `ModuleCatalog.SyncProjectionRowsOf`, as `PlanRunner` calls it for the list index check (PlanRunner.cs:909) and
      `KernelHistory` for its folds (KernelHistory.cs:611). It gets an ADR, the next free number in `docs/adr` (0044 at
      the time of writing), written with the implementation, which covers those call sites.
    - **Cost.** Per created foreign currency 32 rows (16 `fx-open`, 16 `fx-closed-months`), even with no items, plus
      the `fx-closed` rows that exist from month(E) on (at most 16 per month), and one stream per candidate. Items
      settled before month(E) are never read, and those settled in month(E) on or before E cost only their row.
    - **Concurrency.** A settlement, unapplication or reversal takes an exclusive lock on the item's `fx-open` bucket
      row and on one of 16 `fx-closed` bucket rows of its currency and month (and that bucket's `fx-closed-months`
      row); posting an invoice or credit memo takes one on an `fx-open` bucket row. This holds for the base currency
      too, because the fold cannot know which currency is the base: two settlements of items in the same currency and
      bucket serialise on that row. Today every invoice of a currency and month writes one `ledger.currency-items` row;
      the new rows spread the writes over 16.
21. **Deployment and rebuild.** A schema migration marks the new categories for a refold
    (`sync_projection.built_at = '-infinity'`), as schemas 16 and 17 did, so the kernel folds them on first use
    (`BuildOnFirstUseAsync`) before it serves a command and the first close after the deploy reads complete rows; it
    is not an operator step. The migration takes the next free schema number at implementation time: #763 and #764
    both claim 19 today. As with schema 16, every instance of the earlier release is stopped before the upgrade, since
    an old instance that commits after the refold would not update the rows (decision 16). `RebuildProjectionsAsync`
    and replay rebuild the rows identical to what the commits wrote.
22. **Equivalence is what makes this safe.** A missed candidate would let a period close with a hard blocker, and the
    closed books would stay wrong until someone reopens it. So the candidate-based blockers and `Compute` are
    property-tested against the full scan (the #70 code paths, kept in the tests only as the oracle) on random
    histories and random period ends (PC81, PC87), and the rows are rebuilt and compared (PC83).

**Not changed by #318 (follow-up issues the orchestrator opens).** Inventory's cost blocker (`CostCloseBlockers`, about
3 reads per item and location ever; *ended by #771, ADR 0064*), manufacturing's pending directory, the close warnings of
banking and e-invoicing, which read every bank entry and inbound e-invoice of the period (per-period volume, not history;
since #773 they read open sets instead, see Known limits), lock escalation (fewer locks per plan: changes `docs/design/architecture.md`
"Partner hooks and the transaction", `needs-villem`) and raising `max_locks_per_transaction` in `live` (production,
`needs-villem`).

**The implementation PR also updates** `docs/system/components/Kernel.md` (the footprint, its option and default with
the measured figures, the shared counter and the abort, the 53200 refusal, the schema migration),
`Kernel.Abstractions.md` (`IPlanLimits.MaxPlanFootprint`, the two error codes, the keyed `SyncFoldInput` overload),
`Plugins.md` (the abort passes the Wasm host), `Host.md` (`Kernel:MaxPlanFootprint`), `Modules.Projects.md` (the
candidate rows, the provider, `readHeld`) and `Modules.Ledger.md` (the FX rows, `OpenItemsOn`), the rule-bindings spec
note under its decision 11, and the generated contracts and reference.

### 6. Plan footprint (kernel, both kernels unless stated)

Givens: a toy module with `toy.read-many` (reads `toy.s/1` … `toy.s/n` and appends one event to `toy.out/{command id}`),
`toy.write-many` (appends one event to each of `toy.w/1` … `toy.w/n`) and a sync reactor that follows `toy.chain` with
`toy.read-many`; the limit set to 20 in the kernel options.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC70 | Limit 20 | `toy.read-many` with n chosen so the footprint is 20 (n = 19 when the kernel records no read of its own for the step; any it records counts), then one more | The first commits. The second is refused `kernel.plan-too-large`: field null, rule `plan-footprint`, no suggestion, args `limit` 20, `command` `toy.read-many`; nothing written. Simulating each gives exactly the same result |
| PC71 | Limit 20 | `toy.read-many` reading `toy.s/1` 30 times; a toy command that reads `toy.s/1…20` and appends an event to each of them; `toy.write-many` n = 21; a toy command drawing 25 numbers from one series; in a company without a period calendar (so any date posts, and the calendar's name still counts), a toy posting whose footprint without the calendar is 20, and one whose footprint without it is 19 | The first two commit (a name counts once, read or written). `toy.write-many` is refused `kernel.plan-too-large`. The series counts once (commits). The first posting is refused (the calendar makes 21), the second commits |
| PC72 | Limit 20 | A plan of two `toy.read-many` steps reading `toy.s/1…12` and `toy.s/13…24`; the same plan with both reading `toy.s/1…12`; `toy.chain` whose follow-up reads `toy.s/1…25` | The first plan is refused at its second step (`command` `toy.read-many`, the second step's) and the first step's event is not written. The second plan commits (footprint 14). `toy.chain` is refused with `command` `toy.read-many` (the follow-up) |
| PC73 | Limit 20; a counting state view (test hook) | `toy.read-many` n = 10,000 | Refused as PC70; at most 20 distinct `toy.s/*` streams were loaded for the plan: the 21st aborted the step. Simulate the same |
| PC74 | No option set; an in-memory host (or simulate only) with `Kernel:MaxPlanFootprint` 7,000 | Read `IPlanLimits.MaxPlanFootprint`; `toy.read-many` n = 6,000 and n = 7,000 | 5,000 without the option and 7,000 on the host; on the host n = 6,000 succeeds and n = 7,000 is refused with `limit` 7,000 |
| PC75 | PostgreSQL, limit 20; servers with `max_locks_per_transaction` 64 and 1,000; also with `toy.s/1` hot (lock-first) | `toy.read-many` n = 20 | The same refusal on every server; the `BetweenPhases` and `BeforeCommit` hooks never run for it, and no advisory lock is held for it while the call runs (the `pg_locks` sampler, or a lock counter, sees none); the next command commits normally |
| PC76 | PostgreSQL server of its own whose shared lock table is smaller than the plan needs (for example `max_locks_per_transaction` 10 and `max_connections` 20, with the test's connection pool sized to fit 20); default limit; control: a plain transaction taking 3,000 advisory locks on that server fails with 53200 | `toy.read-many` n = 3,000 (under the limit) | Refused `kernel.locks-exhausted` (field null, rule `lock-table-full`, args `command` `toy.read-many`, `locks` the plan's lock count); nothing written; nothing thrown; executing it again with the same ids runs again (gets the same refusal); a small command then commits |
| PC92 | Limit 20; (i) a toy decision rule (rule binding) whose provider reads `toy.s/1…25`, bound to a toy command; (ii) a Wasm validator test fixture (the existing `TestHooksWasm` if it can make 25 host reads of given names, otherwise a new one) on a toy command, reading `toy.s/1…25` | Execute and simulate each toy command | Both refused `kernel.plan-too-large` (rule `plan-footprint`, `limit` 20, `command` the step's contract name), never `kernel.rule-provider-failed`, `kernel.policy-facts-failed` or `plugin.host-function-failed`; nothing written |

### 7. Projects: only candidates are read

Givens: §3's posting setup (1250 / 3050), customer C, resource R1; projects time and materials unless stated; periods
the months of 2026, open.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC77 | P-1 idle (no entries); P-2 with time approved on 2 Oct and invoiced in full on 20 Oct, no WIP posted; P-3 fixed price with F1 1000.00 dated 15 Oct, invoiced 20 Oct; P-4 with time approved on 3 Nov and WIP posted as of 30 Nov | `period.close` November | Closes, warnings as without P-1 to P-3. The close's recorded reads hold P-4's `projects.project`, `.ledger`, `.unbilled` and `.wip-accounts` streams and none of P-1's, P-2's or P-3's, and no `projects.directory` row |
| PC78 | Each condition alone: (a) P-1 time approved 2 Oct, WIP posted as of 5 Oct, invoiced in full 10 Oct (WIP as of 30 Nov is 0, posted WIP is not); (b) P-2 time dated 12 Nov, approved, nothing posted; (c) P-3 time dated 12 Nov, approved, invoiced 3 Dec, no WIP posted (unbilled empty now); (d) P-4 milestone-billed, M1 (2000.00) completed 20 Nov, not invoiced, and P-5 fixed price, F1 5000.00 dated 30 Nov, never invoiced, no event at all | `period.close` November | Refused `period.close-blocked`, `count` 5, `blockers` `project.wip-not-posted` five times, the errors for P-1 to P-5 in that order; exactly what the full scan (the #70 provider) gives |
| PC79 | PC78's givens; then F1 of P-5 invoiced 1 Dec; then that invoice credited 2 Dec | Read the rows after each step | Before: `wip-open` lists P-1 (`UnbilledEntries` 0, `WipPosted` set) and P-2 (`UnbilledEntries` 1, `WipPosted` clear), each in its bucket (the unsigned FNV-1a hash of the code modulo 16), and each count equals the entries of the project's `projects.unbilled` row; `invoiced-month` 2026-10 lists P-1 (10 Oct) and 2026-12 lists P-3 (3 Dec), and the `invoiced-months` rows of their buckets list those months; `billing-plans` lists P-4 [M1] and P-5 [F1]; `plan-invoiced` lists nothing. After the invoice, `plan-invoiced` lists P-5 [F1] (P-5 no longer meets (d)) and 2026-12 also lists P-5 (1 Dec); after the credit memo P-5 leaves `plan-invoiced`. No row holds a name or an amount |
| PC80 | PC78's (c) and P-5 only | `period.close` October | Closes: P-3's time (dated 12 Nov, approved) and P-5's F1 are dated in November, so neither blocks at 31 Oct although both are candidates (the per-project rule decides, as in the full scan) |
| PC81 | Property, in memory: random sequences of creating projects of the three billing methods, changing their billing plans and methods, recording, approving, rejecting and reversing time and expenses, completing milestones, invoicing time and expenses and billing plans, crediting those invoices, posting WIP as of random dates and moving the posting setup, all dated September to December | After each sequence, simulate `period.close` for every month end of September to December (each blockers call also directly, with the request's dates) | The candidate-based blockers equal the full scan's exactly (codes, subjects, args, order), for every period end; every `UnbilledEntries` count equals its project's unbilled entries |
| PC82 | PostgreSQL: P-1 with WIP posted as of 30 Nov; P-2 idle (not a candidate) with time recorded on 12 Nov, not approved | `period.close` November, while another app server between the close's phases (a) approves P-2's time, or (b) creates P-3 fixed price with F1 5000.00 dated 30 Nov | The close reruns and is refused `project.wip-not-posted` for P-2 in (a) and P-3 in (b); without the change it commits |
| PC83 | PostgreSQL and in memory: PC78's givens, PC85's givens and a random history of PC81 and PC87 | `RebuildProjectionsAsync` (PostgreSQL) and replay (in memory); then, on PostgreSQL, a database written without the new categories (their rows removed and the categories marked for a refold by the schema migration, as one written by the previous version) started with the new modules | Every row of `projects.wip-open`, `.invoiced-month`, `.invoiced-months`, `.billing-plans`, `.plan-invoiced`, `ledger.fx-open`, `.fx-closed` and `.fx-closed-months` identical (key, content, version) to what the commits wrote; the restarted kernel builds them before its first command, and `period.close` November then gives the full scan's result |
| PC93 | Company K without a period calendar, with the WIP posting setup, the ledger setup and USD rates (0.92 on 1 Nov, 0.95 on 30 Nov): SI-1 (120.00 USD) posted 5 Nov at 0.92 and paid in full by a payment dated 10 Feb 2027; P-1 time dated 12 Nov, approved, invoiced on 15 Feb 2027 (any date posts without a calendar); then the calendar of 2026 (its months) is created | Simulate `revaluation.post` 30 Nov; `period.close` November | The revaluation lists SI-1 (remaining 120.00 as of 30 Nov). The close is refused with `project.wip-not-posted` P-1 and `revaluation.not-posted`, as the full scan: both candidates are found through the months indexes, which list 2027-02 although no period covers it |

### 8. Revaluation: only items open at E are read

Givens: §2's (month-end §4: SI-1 to C 124.00 USD and PI-1 from V 1000.00 USD, posted 5 Nov at 0.92; USD 0.95 from
30 Nov); EUR is the base currency.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC84 | Also SI-2 (50.00 USD) posted 5 Oct and paid in full on 20 Oct, and SI-3 (80.00 EUR) posted 5 Nov | `revaluation.post` 30 Nov; then `period.close` November | RV-1 lists PI-1 and SI-1 only, as today; its recorded reads hold the open items of SI-1 and PI-1 and not SI-2's, and no `ledger.currency-items` or EUR row. `fx-open` USD lists SI-1 and PI-1; `fx-closed` USD 2026-10 (SI-2's bucket) lists (SI-2, 20 Oct), and that bucket's `fx-closed-months` lists 2026-10. The close commits |
| PC85 | §2's givens; SI-1 paid in full by a payment dated 10 Dec (December open) | `revaluation.post` 30 Nov | Lists SI-1 (remaining 124.00 as of 30 Nov) and PI-1, as the full scan: SI-1 is in `fx-closed` USD 2026-12 as (SI-1, 10 Dec) and so a candidate. After the settlement is unapplied on 12 Dec, SI-1 is in `fx-open` again and no longer in `fx-closed` |
| PC86 | PC60, PC61, PC62 and PC63 givens | As those scenarios | Unchanged results: a settlement or credit memo dated in November recorded after RV-1 still makes it stale. SI-1 settled by 30 Nov is in `fx-closed` USD 2026-11 with a date not after E, so it is no longer a candidate, and RV-1 lists an item the computation no longer gives |
| PC87 | Property, in memory: random USD and EUR invoices and credit memos, payments, applications of payments and credit memos, unapplications, payment reversals, credit memo reversals and USD rate corrections, all dated September to December | After each sequence, `Compute` for every day of September to December | The candidate-based `Compute` equals the full scan's (items, figures and missing currencies), so `revaluation.post` and the revaluation blockers do too |
| PC96 | Company K without a period calendar, with the ledger setup and USD rates: SI-9 (100.00 USD) posted 5 Nov 2025 at 0.92 to C, never paid; USD 0.95 on 30 Nov 2026 | Simulate `revaluation.post` 30 Nov 2026 before the calendar exists; create the calendar of 2026 (its months); simulate `revaluation.post` 30 Nov 2026 again | Both give what the full scan gives today: before the calendar `revaluation.nothing-to-revalue` (no calendar, no items), and after it SI-9 is not revalued, because it was posted before the month of the calendar's first period. SI-9 is still in `fx-open` USD |
| PC88 | `PersonalDataInventory` and PC84's rows | — | The `fx-open`, `fx-closed` and `fx-closed-months` row types hold no personal-data member; no row holds C's or V's name |

### 9. Scale guard on PostgreSQL (the #318 test)

Givens: a PostgreSQL 17 server of its own with default settings (`max_connections` 100, `max_locks_per_transaction`
64), every shipped module, one database. Each company: created, pack applied, customer C, calendar 2026, R1, the WIP
posting setup, USD at 0.92 on 1 Nov and 30 Nov. **Active** projects: time and materials, time approved in November, WIP
posted as of 30 Nov. **Open** USD invoices: posted 5 Nov at 0.92 (no revaluation difference). **History** only in the
big company: idle time-and-materials projects (no entries); time-and-materials projects with time in October invoiced in
full in October, no WIP posted; time-and-materials projects with time in early November invoiced in full on 15 Nov, no
WIP posted; fixed-price projects with plan lines dated in October, invoiced in full in October; USD invoices posted
5 Oct and paid in full on 20 Oct; USD invoices posted 5 Nov and paid in full on 20 Nov. The test measures the advisory
locks the close's commit transaction holds (the `BeforeCommit` hook) and the peak (the `pg_locks` sampler). **Fixed**
is the locks at commit of a company with the same set-up and no projects or invoices, measured in the same run.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC89 | Small S: 20 active, 10 open. Big B: the same plus history of 100 idle, 100 time-and-materials invoiced in October, 50 invoiced on 15 Nov and 100 invoiced fixed-price projects, 200 USD invoices paid in October and 50 paid on 20 Nov. Performance run (`NEWDAY_PERFORMANCE=1`, `Category=Performance`): S 100 active and 20 open; B the same plus 1,000 idle, 900 invoiced in October, 100 invoiced on 15 Nov and 900 invoiced fixed-price projects (3,000 projects), 2,000 USD invoices paid in October and 200 paid on 20 Nov | Simulate, then execute `period.close` November for S and for B | Both commit `period.closed` with the same warnings; for each the preview equals the execution (events and errors); nothing is thrown; B's locks at commit are at most S's + 64 (the November rows of the indexes B has and S has not stay within the slack) |
| PC90 | L1: 20 active, 10 open; L2: 60 active, 50 open; no history | Simulate, then execute `period.close` November for each | Both commit and each preview equals its execution; locks(L2) − locks(L1) ≤ 4 × 40 + 1 × 40 + 64 (4 per active project, 1 per open item, the slack) |
| PC91 | B of PC89 (correctness size); the kernel's limit set to 100 | Simulate, then execute `period.close` November for B; also in memory with the same limit and a company of 40 active projects | Both return `kernel.plan-too-large` (`limit` 100, `command` `period.close`); nothing is thrown; the close's `BetweenPhases` and `BeforeCommit` hooks never run and no advisory lock is held for it while the call runs (the `pg_locks` sampler, or a lock counter, sees none); November is still open. The in-memory kernel gives the same refusal |
| PC94 | L1 of PC90 with 3 time entries per active project (60 entries); L3 the same, but each project's November time invoiced on 3 Dec after its WIP was posted as of 30 Nov (20 invoices, k = 60 entries invoiced after E) | Simulate, then execute `period.close` November for each | Both commit (L3's WIP as of 30 Nov equals its posted WIP) and each preview equals its execution; locks(L3) − locks(L1) ≤ k + 20 + 64 (one entry read per entry invoiced after E, one invoice link per invoice, the slack) |
| PC95 | Performance run, exactly the issue's reproduction: one company with 100 active projects, 2,900 idle projects and 2,000 open USD invoices | Simulate, then execute `period.close` November | Commits `period.closed`; the preview equals the execution; nothing is thrown; locks at commit ≤ fixed + 4 × 100 + 1 × 2,000 + 64 |

### Tests changed

No approved test on `main` changes: PC20–PC38 and PC60–PC63 keep their givens and assertions and must pass as they
are (PC37 now reruns because of `projects.billing-plans` rather than the directory; the outcome is the same). The
reproduction test on this branch (`tests/NewDay.Modules.Projects.Tests/PeriodCloseScalePostgresTests.cs`, commit
cd3e8bc4, written before this spec) is rewritten to PC89–PC91, PC94 and PC95. In PC89 its big company's extra **open**
USD invoices become USD invoices paid in October or on 20 Nov (open items cost one lock each by design, decision 20, so
190 more open items cannot fit in 64 locks of slack), and it gains the invoiced time-and-materials and fixed-price
projects; its bound (at most the small company's locks + 64) stays. The reproduction as it is (open items included)
moves to PC95, with an absolute bound.

### Erratum after #301 (14 Dec 2026)

#301 (month-end §6, decisions 21–28, scenarios G56–G66) was approved and merged after this section. It already makes
`revaluation.post` and the revaluation blockers read only the foreign-currency items that are open now or that have an
event dated from month(E) on, through its own rows `ledger.open-items` and `ledger.item-activity`. These replace
`ledger.currency-items` and `ledger.currencies`. It also decides that an item posted before the first period is
revalued like any other (G56, decision 27). So #301 is the ledger half of #318, and this section changes as follows.
References to decision 20's ledger rows anywhere in this section are void.

1. **§8 and decision 20's ledger rows are withdrawn.** There are no `ledger.fx-open`, `ledger.fx-closed` or
   `ledger.fx-closed-months` rows. Revaluation candidates are #301's.
   - Decision 20's new overload of `SyncProjectionByKeys` stays, the one whose key function takes `SyncFoldInput`
     (the states before and after). §7's rows use it.
2. **What still holds, and where it is covered:**
   - **PC84** keeps what RV-1 lists, that SI-2's open item is not read, that no `ledger.currency-items` row is read,
     and that the close commits. It no longer says that no EUR row is read: every open row is read, and it holds EUR
     entries too.
   - **PC85** keeps its behaviour. The row assertions of PC84 and PC85 are covered by #301's scenarios:
     - G59: the rows, including an unapplication putting an item back in its open row;
     - G57 (first case), G62 and G63: what is not read;
     - G33 and G57 (second case): an item settled after E is still revalued.
   - **PC86 and PC87** are covered by #301's scenarios and its property.
   - **PC88** applies to #301's row types, which hold no personal-data member.
   - **PC93** keeps its result: the revaluation half finds SI-1 through its open row's `Months` entry and that month's
     activity row.
   - **PC83** checks only §7's `projects.*` rows, and its givens are PC78's and PC81's.
3. **PC96 is withdrawn.** G56 governs: an item posted before the first period is revalued.
4. **PC89's bound counts November's own settlements apart from history.**
   - Let a be the number of foreign-currency items that are not open now, were posted on or before E, and have an
     event dated from month(E) on. The test takes a from its givens rather than measuring it: B has 50 (200 in the
     performance run), S has 0.
   - #301 reads each such item once, as it reads each open item. The bound becomes: B's locks at commit ≤ S's + a + 64.
     The 64 then covers the November rows of §7's indexes and #301's activity rows.
   - PC95's bound likewise gains one lock per item that is not open now and has an event from month(E) on (none in that
     reproduction: its 2,000 invoices are open and already counted once each).
5. **The cost model and the Known limits follow #301.**
   - A foreign-currency item with an event dated from month(E) on costs one read, open or not. Under decision 20, an
     item settled in month(E) on or before E would have cost only its row.
   - The ledger part of a close therefore reads:
     - the 16 open rows;
     - the activity rows of the months from month(E) on (at most 16 per month);
     - one stream per item open now or with an event from month(E) on.
   - The Known limits' figures change accordingly:
     - the "1 per foreign-currency item open now or closed after the period end" becomes the line above;
     - "32 row reads per currency" becomes 16 open rows for all currencies plus up to 16 activity rows per month;
     - the base currency's `fx-open` rows and "the fx-closed rows of every month since" no longer exist;
     - the settlement bucket writes are #301's, not a #318 cost;
     - the limit is reached by open items plus the items with activity in month(E), not by 4,900 open items alone.
   - Decision 17's measurement is with decision 19 and #301 in place.
   - The implementation PR leaves `Modules.Ledger.md` unchanged.
6. **No schema migration (decision 21).** The kernel folds a registered synchronous category that `sync_projection`
   does not yet list before the first command (`PostgresKernel`'s pending build, as #301 decision 26 relies on). So the
   new `projects.*` categories need no migration and take no schema number. PC83's restarted database is one whose
   rows are missing or marked for a refold.

Clarifications from writing the tests (no change of intent):

7. **The kernel's own read counts.**
   - When the gate checks the archive (a company is set, the actor is not System, and the command is not allowed in an
     archived company), the plan reads `company-archive/{company}` (#699). That is one name for the whole plan.
   - PC71 and PC72 therefore take n = limit minus the kernel's own names, and PC72's plan has footprint 15, not 14.
8. **PC81** varies billing plans, not billing methods. `project.update` keeps the billing method a project was created
   with, so decision 19's "changed to time and materials" case cannot arise.
9. **PC92 (ii)** uses the existing Wasm fixture `validate_deposit` on a plan of 25 deposits into 25 accounts:
   `TestHooksWasm` cannot read 25 given names, and there is no Rust toolchain to build a new fixture.
   - The read that takes the plan over the limit is the Wasm host read of step 20's account, because validators run
     before the handler. The test checks that the refused step is step 20.
10. **PC74's host check** runs on the PostgreSQL kernel with simulate only, since the host builds only that kernel.
11. **§9's givens** also have USD at 0.92 from 1 Oct, since they post and pay USD invoices in October.
12. **Months in §7's row keys** are `yyyy-MM` strings.

### Erratum #909 (22 Dec 2026): a provider keeps what the others reported

A chained provider gets the answer so far and returns a new one. For most slots replacing it is the point: a decision is an
extension point another module may answer differently. The blockers are not a decision but what several modules each report,
so none may take back another's.

- **The rule.** After every provider's step the kernel compares the list the provider was given with the list it returned. A
  blocker is identified by its error code and subject. Each must still be there, as many times as before, and a `Hard` one
  must still be `Hard`. A provider may add blockers, reorder them, make a `Warning` `Hard`, and change a blocker's text.
- **The refusal.** `kernel.provider-dropped-answer`, rule `earlier-answers-kept`, no field, args `slot`, `provider` (the
  module) and `problem` (names the code and subject). It is the only error: the list is not known, so no
  `period.close-blocked` is given. Simulate and execute answer the same and nothing is written. It is checked step by step,
  so a later provider that puts the blocker back does not help, and against the list as it was before the step, so changing
  that list in place is found too. A missing list (null) counts as an empty one. It holds wherever the slot is asked.
- **An answer that cannot be used** (a list with nothing in one place, a blocker without its error) is refused as clearly:
  `kernel.provider-answer-invalid`, rule `provider-answer-valid`, no field, args `slot` and `provider`. A plugin's answer is
  checked as it is read, in every slot and also when it is the only provider: `plugin.invalid-output`, args `plugin` and
  `function`.
- **Other chained slots.** The same guard (`ProviderSlot.Chained(..., keeps)`) is on a slot only where dropping an answer
  would hide a protection:

  | Slot | A provider must keep |
  | --- | --- |
  | `account.uses` | every use (account, use, owner), and its `NoDirectPosting`: it protects accounts from direct posting |
  | `finance.party-numbers` | every problem (number, code): each refuses the command |
  | `tax-returns.period-status` | the status or a later one (open, filed, amended): a filed period is not open again |
  | `person-data.subjects` | that the subject is a natural person, and every linked subject: an erasure must reach them |
  | `company.member` | that a membership is revoked: it does not become active |
  | `inventory.document-sources` | the command given: a source document is reversed through its source |
  | `purchase.receipt-match`, `sales.shipment-match`, `purchase.subcontract-link` | every error of the answer: each refuses the line |

  In every other chained slot a provider may replace the answer. They are decisions (prices, due dates, series, dates,
  codes, planning), content another module may supply (packs, formats, channels, calendars), names and links for display,
  and whether a module is installed. `tax-returns.period-warnings` is one of them: it only adds to a preview and never
  refuses. A test lists all chained slots, so a new one has to be put on one side.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PC100 | A reports a hard blocker (and a warning); C, after A, drops one of them, returns only its own, returns null, or removes it from the list in place | `period.close`, simulated and executed | `kernel.provider-dropped-answer` naming C and the blocker; November open, nothing written |
| PC101 | C turns A's `Hard` into `Warning` | as PC100 | as PC100 |
| PC102 | A reports two blockers of one code; C drops one; or C drops the one of two with the same code and subject | as PC100 | as PC100 |
| PC103 | C drops A's blocker; D puts it back | as PC100 | as PC100, naming C |
| PC104 | C reorders, adds a warning, makes a warning hard, changes a text | as PC100 | decided by the list C returned |
| PC105 | C registers by the slot's name, as a plugin's adapter does, and drops A's blocker | as PC100 | as PC100 |
| PC106 | C answers what the slot cannot use, after A or as the only provider | as PC100 | refused naming C: `kernel.provider-answer-invalid`, or `plugin.invalid-output` when C is a plugin; November open, nothing written |

## Known limits (follow-up issue)

- **Read cost on big companies (after #318).** The close's read set, and so its advisory locks, grows with the work
  that can still block, not with history: at most 4 streams per candidate project (decision 19) and 1 per foreign-
  currency item open now or closed after the period end (decision 20), plus fixed rows and the month rows that exist
  from the period on. What remains:
  - A project candidate because of invoices posted after the period end also costs one read per entry on those
    invoices and one per invoice (`WipHandlers.Wip`): closing a month late, after much of it was invoiced, costs
    entries, not projects.
  - Every created foreign currency costs 32 row reads (`fx-open`, `fx-closed-months`), even with no items.
  - The base currency's `fx-open` rows hold every open base-currency invoice and credit memo (the fold cannot know the
    base currency), so they grow with all open EUR items, and every EUR invoice and every settlement that closes one
    rewrites one of their 16 rows (and the matching `fx-closed` and `fx-closed-months` rows). Revaluation never reads
    them; the cost is on the write side.
  - Inventory's cost blocker reads about 3 streams per item and location ever (*since #771, ADR 0064: 265 rows, and one to
    four streams per item and location with costing work left*), and manufacturing's pending directory grows with each
    period's volume; recurring journals read the template postings of two periods (follow-ups).
  - The open sets that banking and e-invoicing read (#773) grow with what is open now, not with the period's volume:
    e-invoicing's 16 rows per company hold the inbound e-invoices that are open; banking's one row per company holds how
    many entries each bank account has open on each booking date (`bank.open-entry-counts`, #867), so it grows with the
    booking dates that have open entries, not with the entries.
  - `projects.billing-plans` and `.plan-invoiced` keep every fixed-price and milestone project ever: the bytes read
    grow with history, the locks do not.
  - Closing (or revaluing) a period long ago reads the `invoiced-month` and `fx-closed` rows of every month since (at
    most 16 per month each), and the projects invoiced and items closed after it.
  - Entry approvals, project invoices and settlements now also write a bucket row (one of 16 per company, or per
    currency and month) and serialise with other writers of that bucket (decisions 19 and 20, concurrency).
  - A company whose open work alone passes the footprint limit (at 5,000, about 1,200 candidate projects or 4,900
    open foreign-currency items) gets `kernel.plan-too-large` from the close: a typed refusal the preview shows, not a
    crash. Lock escalation (fewer locks per plan, a design doc change) and raising `max_locks_per_transaction` in
    `live` are follow-ups for Villem.
  - Plans of roughly 5,000 to 7,800 names that commit today on an idle server are refused once the limit exists
    (decision 17's measurement is meant to show none exists in our suites and the demo company).
  - The shared lock table of a default server is shared by every session; two big plans at once can still fill it.
    Decision 18 makes that a typed refusal (`kernel.locks-exhausted`), not a crash.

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
