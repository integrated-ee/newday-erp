# Durable filing answers — the authority's answer is always recorded, a return is never submitted twice

**Goal.** Whatever the tax authority answers to an electronic filing is recorded in the event log as soon as the
filing worker has it, even when the settlement reversal of a void filing cannot post yet; and a restart of the worker
(or of the server), a lost answer or an unreachable authority never makes the worker submit a filing the authority
may already have.

**Why.** From the review of VAT settlement (#299): when `vat.record-filing-result` was refused because the void
filing's settlement reversal had no open accounting period (`vat.settlement-no-open-period`, vat-settlement V25), the
worker kept the channel's answer only in memory and retried (V26, open question 10). A restart lost the answer and the
next delivery submitted the return again: harmless with the local fake, a second KMD for the same period with the real
channel.

**Status.** Draft by the test author, 3 Dec 2026, from the orchestrator's decisions under Villem's delegation (#194).
Revised the same day after the spec review (orchestrator decisions I1–I6, M1–M7, logged on #194): the channel contract
is the one a real channel must meet (submission failures classified, a three-way query by the whole submission), the
pending reversals are a per-company row read with a version read, and the posting date follows the command's own
period rule.

**Issue.** #312. Amends `docs/specs/slice-4/vat-settlement.md` (V25 and V26 are replaced by DF1 and DF10, V40 gains
one event, one command and one error, open question 10 is replaced by decision 1 below) and
`docs/specs/slice-3/tax-returns.md` §4 (the channel contract gains a query and classified failures; K36–K39 keep their
outcomes).

Notation as in `docs/specs/slice-1.md`: **Given** · **When** · **Then** events, journal lines (account amount, debit
positive) or a typed error (`code`, field, rule). Test data: vat-settlement's (KMD November: settlement
`KMD-2026-11-1` of 30 Nov, lines 1310 −609.60, 2410 585.00, 2411 312.00, 1350 −287.40) and tax-returns' core test
definitions (TEST and TSET through the electronic channel `fake`). The fiscal year is 2026; accounting periods are
months.

## How it works

### The settlement side

- **The answer always commits.** `vat.record-filing-result` rejected or failed, for a filing whose settlement entry
  has no date to be reversed on, is no longer refused: it emits `vat.filing-result-recorded` and then
  **`vat.settlement-reversal-pending`** (return code, period start, filing no, the settlement's document number, the
  reversing lines) in the period's stream, and posts nothing. The filing is void at once (rejected / failed, the period
  is open again or back to its earlier counting filing, exactly as K38 / K40); the period's settlement of that filing
  is marked **reversal pending** (`TaxPeriodSettlement.ReversalPending` true, `Reversed` false).
- **Pending reversals are one row per company.** The synchronous projection `tax-returns.pending-reversals/{company}`
  (`TaxReturnStreams.PendingReversals`, state `TaxPendingReversals`) lists the company's pending reversals (return
  code, period start, filing no) in the order they became pending; `vat.settlement-reversal-pending` adds one,
  `vat.settlement-reversed` removes it. The reactor reads this row with a **version read**, so an opening that commits
  concurrently with a recorded answer conflicts with it (one of them is decided again) and no reversal is left pending
  while a date for it exists (DF29a).
- **The pending reversal posts once a date exists.** A synchronous reactor on `period.opened`, `period.reopened` and
  `period.soft-closed` (a soft-close that lists `vat.post-settlement-reversal` gives it a date) issues the internal command **`vat.post-settlement-reversal`** (return code, period start, filing no) for every
  pending reversal of the row that now has a posting date. It runs in the same plan as the opening command, so opening
  the period and posting the reversal commit together, and a simulation of the opening shows the reversal. It emits
  `vat.settlement-reversed` with exactly V21's event and journal entry, only the posting date being the one below; the
  tax-account lines keep the period's last day as tax date (V23a). A pending reversal without a posting date (an
  earlier period was opened) stays pending and the opening is not refused.
- **Posting date (one predicate).** The reversal posts on the first date on or after the settlement's posting date on
  which `vat.post-settlement-reversal` may post: an open period, or a soft-closed one that lists
  `vat.post-settlement-reversal` (`PostingDateOf` with that command name). The reactor and the command's handler use
  this same predicate, so the reactor never issues a command the handler would refuse for its date. The reversal made
  inside `vat.record-filing-result` uses the same rule with `vat.record-filing-result` as the command name (V21, V23).
- **Command id.** `vat.post-settlement-reversal`'s id is derived (`DerivedIds`) from the tenant, the company, the
  return code, the period start and the filing number, so the same reversal issued twice is a kernel duplicate.
- **Who.** The command runs as a step of the opener's plan and is audited as the person (or agent) who opened or
  reopened the period. It has no system-actor check (unlike `vat.record-filing-result`) and no scope: it is internal,
  so no surface offers it, and only the reactor (or a system caller) issues it.
- **Idempotent, and refused when there is nothing to do.** For a filing whose reversal is not pending (posted
  already, or never pending) it is refused with **`vat.reversal-not-pending`** (`filingNo`, rule
  `reversal-pending-only`) and changes nothing; with no posting date it is refused with `vat.settlement-no-open-period`.
  Reopening a period again issues nothing for a posted reversal. Like `vat.record-filing-result`, it checks no accounts
  (vat-settlement decision 8).
- **Step limit.** Each pending reversal is one more step of the opener's plan, which counts against the kernel's step
  limit per plan. A company has at most a few pending reversals (one per void filing while no period is open), so this
  is not expected to bite; if it does, the opening is refused by the kernel and nothing is lost.
- **Recovery.** A reversal that is still pending (for example after such a refusal, or a defect) is posted by closing
  and reopening any accounting period on or after the settlement's posting date, or by soft-closing one listing
  `vat.post-settlement-reversal`: either runs the reactor again.
- **Settlements of later filings** treat a pending reversal as reversed: the amendment difference (vat-settlement
  "Amendments post only the difference") counts only settlements that are neither reversed nor pending reversal
  (DF8a).

### The channel side

- **Contract.** `ITaxFilingChannel` (the real channel must meet it; the local fake does):
  - `Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission, CancellationToken)` passes
    `TaxFilingSubmission.SubmissionId` to the authority as the idempotency key. When it fails it throws
    **`TaxFilingSubmissionException`** with **`Delivery`**: **`NotReceived`** when the channel knows for certain that the
    authority did not receive the submission (the connection was refused before anything was sent), or **`Unknown`**
    otherwise (a timeout, a reset after sending). Any other exception counts as `Unknown`.
  - `Task<TaxFilingLookup> FindAsync(TaxFilingSubmission, CancellationToken)` asks the authority what it knows of that
    submission: **`Unknown`** (it does not know it), **`InProgress`** (received, no answer yet) or
    **`Answered(receipt)`**. It is idempotent and files nothing. It takes the whole submission (a real channel may need
    the company's codes to ask) but answers from a submission the authority holds **only when both its `SubmissionId`
    and its exact file hash match**, and `Unknown` otherwise; it never answers from another submission of the same
    company or period, never another submission's answer. **`FindAsync` must see every submission the authority will
    ever act on**: once the authority has received a submission, the query answers `InProgress` or `Answered` for it,
    so a submission it answers `Unknown` for is one the authority will never file. A query that cannot reach the
    authority throws.
- **The worker asks before it submits.** For a pending filing the worker first asks `FindAsync`: `Answered` → it
  records that answer and submits nothing; `InProgress` → it defers; `Unknown` → it submits.
- **When the submission throws:**
  - `NotReceived`: the worker may ask once more; `Answered` is recorded, `InProgress` defers, and otherwise (`Unknown`,
    or the query fails) the filing is recorded as **failed** with `channel-error` (K39 unchanged).
  - `Unknown`: the worker asks; `Answered` is recorded (a lost answer is recovered, DF23); anything else (`Unknown`,
    `InProgress`, or the query fails) **defers** — the filing stays pending, nothing is recorded, and the next delivery
    asks again before it would submit (DF23a).
- **Deferring** means the worker throws **`TaxFilingDeferredException`**: nothing is submitted or recorded in that
  delivery, the filing stays pending and the subscriber delivers the event again after its back-off. A query that
  throws before any submission defers too (DF25). No channel implementation registered: failed with
  `channel-unavailable` (K39 unchanged, nothing to ask).
- **Nothing in memory.** The worker keeps no answers between deliveries (no static or cached state): everything it
  needs is in the event log or at the authority. Exceptions from the kernel (a crash) propagate unchanged.
- **The local fake** (`LocalEmtaFilingChannel`) remembers the answer it gave per submission id for as long as the
  instance lives (the server registers one instance per process), with the file hash it received, answers `Answered`
  when the submission id and the hash match and `Unknown` for any other submission, even of the same company and
  period. Still no network.
- **The core stays country-neutral**: the reactor, the command, the event and the query know return codes and
  accounts only through the settlement setup; no country, authority or format is named.

## 1. The answer is always recorded

| # | Given | When | Then |
| --- | --- | --- | --- |
| DF1 | KMD November filed via `emta` (pending, settled on 30 Nov); then accounting periods December and November closed | `vat.record-filing-result` rejected (problems ["x"]); failed (system actor) | Commits: `vat.filing-result-recorded` (filing 1, the outcome, the problems), then `vat.settlement-reversal-pending` (KMD, 2026-11-01, filing 1, `KMD-2026-11-1`, lines 1310 609.60, 2410 −585.00, 2411 −312.00, 1350 287.40) in the period's stream; no journal entry. The filing is rejected / failed, the period open; its settlement has `ReversalPending` true and `Reversed` false; the company's pending-reversals row lists (KMD, 2026-11-01, 1); balances unchanged (1310, 2410, 2411 0.00, 1350 −287.40). Replaces V25 |
| DF2 | DF1 | `period.reopen` December | Same commit: `period.reopened`, then `vat.settlement-reversed` (filing 1, 2026-12-01, `KMD-2026-11-1`, DF1's lines) and its journal entry on 1 Dec with tax date 2026-11-30 on the tax-account lines; the settlement `Reversed` true, `ReversalPending` false; the pending-reversals row is empty; balances 1310 609.60, 2410 −585.00, 2411 −312.00, 1350 0.00 |
| DF3 | DF1 | `period.reopen` November (December stays closed) | The reversal posts on 2026-11-30 |
| DF3a | DF1's givens, but December soft-closed listing only `vat.post-settlement-reversal` before the answer | Record the rejection; then `period.reopen` October (closed before) | The answer leaves the reversal pending (December does not list `vat.record-filing-result`). Reopening October runs the reactor, which posts the reversal on 2026-12-01 (December lists the command). Also: in the same pending state, `vat.post-settlement-reversal` run directly by a **person** posts on 2026-12-01 (no system-actor check) |
| DF4 | DF1 | `company.open-fiscal-year` 2027-01-01 | Same commit: the year's periods are opened and the reversal posts on 2027-01-01 |
| DF5 | DF1, October also closed | `period.reopen` October | Commits; no `vat.settlement-reversed`, no entry; the reversal stays pending. Then reopening December posts it (DF2) |
| DF6 | DF1 | Simulate `period.reopen` December, then execute it | The simulation shows the same events and journal entry as the execution and writes nothing |
| DF7 | DF2 | Close December and reopen it again; `vat.post-settlement-reversal` filing 1 (system, new id); the same for filing 9 | Nothing more is posted (one reversal entry); `vat.reversal-not-pending` (`filingNo`, rule `reversal-pending-only`) twice, nothing written. In DF1 (still pending, nothing open on or after 30 Nov) the command is refused with `vat.settlement-no-open-period` (`periodStart`, rule `settlement-open-period`) and the reversal stays pending |
| DF8 | DF2 | `vat.file-return` KMD November | Filing 2 settles V1's lines in full (payable 287.40) on 2026-12-01; balances 1310, 2410, 2411 0.00, 1350 −287.40 |
| DF8a | KMD November via `emta` (settled); December closed, November soft-closed listing only `vat.file-return`; rejected (pending: neither 30 Nov nor a later date accepts `vat.record-filing-result`) | `vat.file-return` KMD November; then `period.reopen` December | Filing 2 settles in full (payable 287.40, the pending reversal counts as reversed) on 2026-11-30: 1350 −574.80 (filing 1's −287.40 not yet reversed plus filing 2's), 1310 −609.60, 2410 585.00, 2411 312.00. Reopening December posts filing 1's reversal on 2026-12-01: 1310, 2410, 2411 0.00, 1350 −287.40 |
| DF9 | V22's givens (filing 1 manual, amendment filing 2 via `emta` settled +120.00), then December and November closed | Rejected; then reopen December | `vat.filing-result-recorded`, `vat.settlement-reversal-pending` filing 2 (2410 −120.00, 1350 120.00); filing 1 counts (period filed). Reopening posts filing 2's reversal on 1 Dec; 1350 −287.40 |
| DF10 | TSET November filed via `fake` (settled on 30 Nov); December and November closed; the channel rejects | The filing worker handles the filing event; then `period.reopen` December | The worker records the rejection at once (outcome rejected, no exception): `vat.filing-result-recorded` and `vat.settlement-reversal-pending`, one submission. Reopening December posts the reversal on 2026-12-01; authority account 1300 is 0.00. Replaces V26 |
| DF11 | DF1, DF2 and DF8 | Replay | Identical state; every entry balances |

## 2. The worker asks the channel, and a restart does not submit again

Core: TEST November filed via `fake` (pending). "Crash" means the process stops at that point: nothing after it runs
and the worker's memory is lost; "restart" is a new worker instance (and, on PostgreSQL, a new kernel) handling the
redelivered filing event. The `fake` channel stands for the authority and outlives the worker.

| # | Given | When | Then |
| --- | --- | --- | --- |
| DF20 | The authority knows nothing of the filing; it accepts with R-1 | The worker handles the event | It asks the channel about the submission, then submits once (in that order), and records accepted R-1 (K36) |
| DF21 | The channel accepted with R-1, then the process crashed before `vat.record-filing-result` committed | Restart | The worker asks, gets R-1, records `vat.filing-result-recorded` accepted R-1 with the derived result command id; the authority received one submission in all |
| DF21a | Same, the authority rejected with ["period-closed"] | Restart | Recorded rejected with ["period-closed"]; one submission; the period is open again |
| DF22 | The result was recorded, then the process crashed before the delivery was acknowledged | Restart | Nothing submitted, nothing recorded again (K37) |
| DF23 | The authority received the file and accepted with R-1, but the call failed on the way back (`Unknown`) | The worker handles the event | Recorded accepted R-1, not failed; one submission |
| DF23a | Same, and every query after the authority received the submission fails | The worker handles the event; then the queries work again and the event is delivered again | First: `TaxFilingDeferredException`, nothing recorded, the filing pending, one submission. Second: accepted R-1 recorded; still one submission |
| DF23b | The authority received the file but has not answered yet: the call fails (`Unknown`) and the query answers `InProgress` | The worker handles the event; delivered again while still in progress; then the authority answers (accepted R-1) and the event is delivered again | First and second: `TaxFilingDeferredException`, nothing recorded, the filing pending, one submission. Third: accepted R-1 recorded; one submission |
| DF24 | The channel cannot reach the authority and says so (`NotReceived`); the authority knows nothing | The worker handles the event | Failed with `channel-error` (K39 unchanged); the authority received nothing |
| DF24a | The submission fails with `Unknown` and the authority knows nothing | The worker handles the event | `TaxFilingDeferredException`; nothing recorded, the filing pending (it is not failed: the authority might still act on it if the query could not see it) |
| DF25 | The channel's query throws (the authority cannot be asked) | The worker handles the event; then the channel is back and the event is delivered again | First: `TaxFilingDeferredException`, nothing submitted, nothing recorded, the filing stays pending. Second: one submission, accepted recorded |
| DF26 | KMD November via `emta`; the local fake accepted, then the process crashed before recording | Restart with the same local fake instance | Recorded accepted with the `LOCAL-…` reference; the fake received one submission |
| DF27 | The local fake | Ask about a submission it never received; submit K47's file and ask about it; submit a KMD5 file as filing 2 and ask; ask about filing 3 of the same company and period; ask a new instance | `Unknown`; `Answered` with the same accepted receipt; `Answered` with the same rejected receipt (`version`); `Unknown` (never by company or period); `Unknown`. Never any network |
| DF28 | PostgreSQL: TEST November filed via `fake`; the channel accepted, the process crashed before recording | Restart: a new PostgreSQL kernel on the same database and a new worker | One submission; exactly one `vat.filing-result-recorded` (accepted R-1) in the period's stream; the filing accepted |
| DF29 | PostgreSQL: DF1's givens | Record the rejection; reopen December | The answer commits with the pending reversal and no entry; reopening posts the reversal entry `KMD-2026-11-1` on 1 Dec; 1350 is 0.00 |
| DF29a | PostgreSQL, repeated on fresh databases: KMD November via `emta` with one sale, settled; December and November closed | The rejection is recorded and December is reopened **concurrently** | Both commit. At quiescence the pending-reversals row is empty, exactly one `vat.settlement-reversed` (on 2026-12-01) and two entries `KMD-2026-11-1` exist, 1350 is 0.00 |

## 3. Contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| DF30 | The catalog | — | Event `vat.settlement-reversal-pending` and internal command `vat.post-settlement-reversal` with English and Estonian labels (the command on every field too); **no scope** offers the command and no surface (UI metadata, MCP tools) lists it; `vat.reversal-not-pending` has en/et text and next step. V40's command list becomes `vat.amend-return`, `vat.file-return`, `vat.post-settlement-reversal`, `vat.record-filing-result`; the internal commands (IC1) gain `vat.post-settlement-reversal` |
| DF31 | `TaxFilingWorker` | Reflection | No static field that can change (only constants and read-only fields of immutable types): the worker keeps nothing between deliveries |

## Invariants (property-tested)

- **At most one submission per submission id, whatever crashes** (DF40): for random filings of several periods with
  random answers (accepted, rejected), delivered in a random interleaving with random crashes (before recording, after
  recording), lost answers, lost answers followed by failing queries, failing queries and random restarts, the
  authority receives at most one submission per submission id at every point; every delivery either completes or
  ends with the expected exception (`ProcessCrashedException` for a crash, `TaxFilingDeferredException` for a
  deferral); after a final delivery without faults every filing was submitted exactly once and carries exactly the
  authority's answer, recorded once.
- **The answer always commits, the reversal posts exactly once** (DF41): for a pending KMD filing, a random answer
  (accepted, rejected, failed), random closed periods (October to December) when it is recorded and a random order of
  opening periods: `vat.record-filing-result` always commits; a void filing's settlement is reversed exactly once (one
  `vat.settlement-reversed`, never more) as soon as an open date on or after 30 Nov exists, never before; the posting
  date is the first open date on or after 30 Nov at that moment; while it is pending the ledger is unchanged; at the
  end 1350 is 0.00 for a void filing with an open period after 30 Nov and −287.40 for an accepted one; every entry
  balances; simulate equals commit; replay rebuilds the state.

## Not in this slice

- Showing pending reversals to people (a work queue item or a close warning "a VAT settlement reversal waits for an
  open period"). The reversal posts by itself once a period opens.
- The real EMTA channel's query (X-tee): the contract is here; the implementation comes with the channel.
- **Deferred filings on their own track** (review M1 of #443): the filing subscriber delivers events in order for all
  tenants, so a filing that keeps deferring (the authority still processing, an unknown delivery, a query that keeps
  failing) holds the subscriber for every tenant while it backs off; each deferral is logged as a warning with tenant,
  company, return, period, filing and reason. Before the real channel ships, deferred filings must be parked off the
  subscriber's ordering, with a bounded deferral that ends in a visible needs-attention state (follow-up issue).
- Remembering the local fake's answers across process restarts (it is a development fake; a restarted server's fake
  answers `Unknown` and the worker submits to it again, which reaches no authority).

## Decisions (orchestrator under Villem's delegation, 3 Dec 2026; Villem may change them)

1. **Record first, reverse later** (replaces vat-settlement open question 10): the authority's answer is a fact and is
   recorded at once; only the ledger consequence waits for a posting date. Alternative rejected: refusing the record
   and keeping the answer in memory (lost on restart, #312).
2. **A synchronous reactor, not a worker**: opening or reopening a period posts the pending reversals in the same
   commit (deterministic, simulatable, no delivery to wait for). It reads the per-company pending-reversals row with a
   version read (I4), so a concurrent answer and opening cannot leave a reversal behind. The reversal checks no
   accounts, so it cannot refuse the opening for them.
3. **Query before every submission**, not only after a restart: the worker cannot know it restarted.
4. **Classified failures** (I1): only a failure the channel knows the authority never received (`NotReceived`)
   becomes a recorded failure; an `Unknown` delivery defers until the authority can say what it has. Recording failed
   for a submission the authority later files would let the person file again: a second return.
5. **`FindAsync` takes the whole submission** (I3, replaces the earlier "submission id only"): a real channel may need
   the company's codes to ask the authority; it answers only when both the submission id and the exact file hash
   match, and never by company or period. Its result is three-way (I2): `Unknown`, `InProgress`, `Answered`.
6. **One posting-date predicate** (M1) for the reactor and the handler: the first date on or after the settlement's
   posting date where `vat.post-settlement-reversal` may post.
