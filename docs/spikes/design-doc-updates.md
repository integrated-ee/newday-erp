# Design doc updates from the kernel spike

Issue #22. Results: [`kernel-spike-results.md`](kernel-spike-results.md). Design doc:
*New Day ERP — Architecture* (now in [`docs/design/`](../design/README.md); then a separate document), read at revision 95
(main tab) and revision 8 (*Integrations, testing, business*).

Each change gives the place, the current text and the replacement, so the orchestrator can apply it
as written. Quoted current text is copied from the doc; where a change adds text, the anchor is the
block it goes after.

Where the decisions come from: Q1 (own tables), #174 (Rust-class plugins with WASI off) and #177
(commit-order wording) are Villem's; a fresh instance per command is his 5 Nov decision as relayed in
the #22 comment. The costing worker rule and the grouping of adjustments are #194 items 10–11, and
lock-first by default is item 12. Keeping the shared lock on a used exchange rate is the
orchestrator's decision in #22. CEL is the plan's decision rule applied (#20).

**Two parts are pending Villem** (results doc, *For Villem* 2 and 3) and are marked
**[pending Villem]** below. Apply them only once he agrees; until then keep the current text for
those sentences:
- simulate reads the next number without the series lock (updates 3 and 4);
- three costing details from the #19 results (updates 3 and 5): cost pending derived from stream
  versions, batch ids from the version range with stale batches refused, provisional cost = moving
  average.

## 1. Main tab → Open questions and risks → Kernel decisions (table)

The section heading stays; the table records decisions now, not open questions.

**Row "Event store".** Replace the Decision and Why cells.

- Current Decision: "A two-week spike decides between our own Postgres tables and Marten. Either way,
  events, projections, journal and outbox commit in one transaction"
- New Decision: "Our own PostgreSQL tables (decided by Villem, 5 Nov 2026, #22). Events, validation
  projections, journal lines, the outbox, the command log and the invoice number commit in one
  transaction the kernel owns"
- Current Why: "Marten already solves commit ordering and supports projections inside the same
  transaction. Our own store gives full control of the posting transaction. A load test at
  month-end volume decides"
- New Why: "Both met every target in the spike (steady p95 3.7 vs 3.8 ms, 0 skipped events). Marten
  needed workarounds to share our transaction (retries off, our SQL disguised as batch queries,
  connection handling, append-only conflicting with its own features), was not less code (about 680
  vs 600 lines we own), was 20–30% slower per invoice series under contention, and stalls every
  subscriber for 3 s after a posting fails at COMMIT. The plan's tie-break assumed Marten meant less
  code to trust; that did not hold"

**Row "Partner hooks and the transaction".** Replace the Decision cell, keep Why.

- Current: "Two phases. Phase 1 runs the handler and all hooks on a consistent snapshot, outside any
  write transaction, and records what they read. Phase 2 opens a short transaction, checks those
  reads are unchanged, and appends. On a conflict the whole command reruns, which is safe because
  handlers and hooks are pure"
- New: "Two phases. Phase 1 runs the handler and all hooks on a consistent snapshot, outside any
  write transaction, and records what they read. Phase 2 opens a short transaction, takes advisory
  locks per stream and series in key order before its first write, checks those reads are
  unchanged, and appends. On a conflict the whole command reruns, which is safe because handlers and
  hooks are pure. Streams that conflicted in the last few seconds run lock-first (locks before
  reading), on by default: under machine stalls and bursts optimistic reruns cascaded to 17–29% on hot
  stock rows, lock-first held 0.1–0.4%"

**Row "Hook limits".** Replace the Decision and Why cells.

- Current Decision: "Each plugin call runs with a fuel limit. Memory and time limits are confirmed in
  the Extism spike. A validator that runs out fails the command with a typed error. A tenant can mark
  a validator as advisory, so it only warns"
- New Decision: "Each plugin call runs with a fuel limit (instructions), a memory cap (WebAssembly
  pages) and a wall-clock timeout, all enforced from .NET; cancellation works too. Every failure
  (fuel, memory, timeout, trap, bad output, a host function that throws) is a typed error and never
  stops the host. A validator that fails fails the command. A tenant can mark a validator as
  advisory, so it only warns. Partner plugins get a fresh instance per command"
- New Why: "Anything that can block a posting fails safe rather than letting the posting through.
  A reused instance keeps plugin state between calls and its fuel use depends on what ran before, so
  replay would not reproduce it; a fresh Rust instance costs 0.13–0.23 ms p95"

**Row "Authorization and policies".** Replace the Decision cell, keep Why.

- Current: "One table-driven model behind our own interface, with a standard expression language
  (CEL or JsonLogic) for conditions. It answers both who may run which command on which records, and
  whether a command needs approval: allow, require-approval(role) or deny. Cedar is deferred"
- New: "One table-driven model behind our own interface, with CEL for conditions (Cel.NET, pinned,
  behind our `IConditionLanguage`). Conditions are type-checked against the generated command
  schemas when a policy is saved; unknown fields, type mismatches and non-boolean conditions are
  refused. It answers both who may run which command on which records, and whether a command needs
  approval: allow, require-approval(role) or deny. A condition that fails at run time denies. Cedar
  is deferred"

**New row "Commit order"**, after "Event-sourcing boundary".

- Question: "Commit order"
- Decision: "Subscribers see every event exactly once; per stream, per number series and per
  setting in commit order (decided by Villem, #177). Two commands that share no written stream,
  series or setting may be delivered in transaction-id order rather than wall-clock commit order"
- Why: "Strict global commit order needs one lock held through every COMMIT or logical decoding,
  and serialises all commits. Every consumer (projections, numbering, outbox, costing) needs only the
  per-stream order, which the high-water mark gives as long as every transaction takes its locks
  before its first write"

**New row "Simulate latency"**, after "Hook limits".

- Question: "Simulate latency"
- Decision: "Simulating one 3-line sales invoice through hooks (one Rust plugin), policy and the
  posting path, then rolling back: p95 3.7–6.8 ms on Azure (5.3–7.9 ms with 50 commands/s posting
  into the same database) and 4.1 ms locally, against a 100 ms budget. The budget stands;
  re-simulation when the user leaves a field is affordable"
- Why: "Measured in the kernel spike (Q8)"

## 2. Main tab → Open questions and risks → Event store (bullets)

**Bullet 2.** Replace.

- Current: "Subscribers must read events in commit order. Database sequence numbers can commit out
  of order, which lets a subscriber skip an event. A single counter row per tenant would fix that,
  but it would serialize every commit, worst at month-end close. Instead, subscribers read only up
  to the oldest transaction still in flight (a high-water mark), the pattern Marten uses. The
  property tests must cover this."
- New: "Subscribers see every event exactly once, and per stream, series and setting in commit
  order. Database sequence numbers can commit out of order, which lets a subscriber skip an event,
  and a single counter row per tenant would serialize every commit. Instead each event carries its
  transaction id, and subscribers read in `(tx_id, seq)` order only below
  `pg_snapshot_xmin(pg_current_snapshot())`, the oldest transaction still in flight. That gives
  exactly once for free; it gives commit order for two commands with a common stream only because
  every kernel transaction takes its advisory locks before its first write (advisory locks assign no
  transaction id; row locks do), which the kernel asserts on every command. Property tests cover it
  (0 skipped or duplicated events in about 545,000 delivered across the spike: about 186,000 locally,
  359,103 on Azure)."

**New bullet 3**, after bullet 2.

- "The high-water mark is server-wide: a long or idle-in-transaction session in any database on the
  server holds back every tenant's subscribers. Set `idle_in_transaction_session_timeout` and
  statement timeouts for reporting sessions, and alert on subscriber lag."

**New bullet 4**, after the new bullet 3.

- "Ledger and event tables are append-only in the database: triggers refuse UPDATE, DELETE and
  TRUNCATE, and a deferred constraint trigger refuses any journal entry that does not sum to zero or
  has no lines, and closes the entry (lines only from the transaction that created it, until its
  check has run). Overhead 0.07 ms per 5-line commit. The application role must not own these
  tables, since an owner can disable triggers."

The existing bullet "Upcasters are needed only for …" stays, after these.

## 3. Main tab → Kernel: commands, events, ledger → Concurrency (bullets)

**Bullet 3** ("Posting never decides valuation."). Replace.

- Current: "Posting never decides valuation. It records quantity with a provisional cost, under a
  short row lock per item and location in phase 2. The costing engine assigns the actual cost
  afterwards (see Costing), so two shipments of the same item never fight over the same cost layers."
- New: "Posting never decides valuation. It records quantity with a provisional cost, under a short
  lock per item and location in phase 2. The costing engine
  assigns the actual cost afterwards and never writes the rows postings lock (see Costing), so two
  shipments of the same item never fight over the same cost layers and costing never waits for or
  delays a shipment."

**Bullet 6** ("Invoice numbers are drawn …"). Replace.

- Current: "Invoice numbers are drawn inside the phase-2 transaction under a row lock on the series,
  so a retried command never burns a number. Simulate shows the next number only as a hint."
- New: "Invoice numbers are drawn inside the phase-2 transaction under the series lock, taken with
  the other locks before the first write, so a retried command never burns a number. One series
  holds its lock for about two round trips plus COMMIT: about 600 invoices/s locally, 249–285 on
  Azure Database for PostgreSQL D2ds_v5; a tenant that needs more gets a series per writer. Simulate
  shows the next number only as a hint." **[pending Villem]** If he agrees, append: "It reads it
  without taking the series lock, so a simulate never waits for or delays a posting."

The pending sentence differs from the spike: the spike's simulate drew the number under the lock to
stay on exactly the commit path, and under load that was the one step where a simulate waited for
postings (phase 2 p95 0.75 → 2.9 ms on Azure).

## 4. Main tab → Kernel → Command lifecycle (ordered list)

**Item 5** ("Simulate or commit"). Replace.

- Current: "Simulate or commit: a simulation returns events and projected effects, then rolls back. A
  commit opens a short transaction, checks that nothing the command read has changed, then appends
  events, updates projections and writes the outbox."
- New: "Simulate or commit: both run the same code: the snapshot, hooks, policy, handler, and the
  phase-2 transaction with its read-set check and writes. A simulation then runs the deferred checks
  (`SET CONSTRAINTS ALL IMMEDIATE`, so an unbalanced entry is refused as at COMMIT) and rolls back,
  returning the events and projected effects. A commit commits." **[pending Villem]** If he agrees to
  the number hint, insert after the first sentence: "The one exception is the invoice number: a
  simulation reads the next number as a hint, without the series lock."

## 5. Main tab → Costing → Decisions (table)

**Row "Cost adjustment".** Replace the Rule cell.

- Current: "A background command, queued per item and location. It follows only the movements that
  consumed the changed cost and appends adjustment lines. Adjustments post on the original date if
  that period is open, otherwise in the first open period. Affected items show "cost pending", and
  month-end close is blocked until it clears. Pending adjustments are batched per item and location,
  in dependency order. Target: 50,000 movements of one item and location adjusted in under a minute"
- New: "A background command, queued per item and location. It follows only the movements that
  consumed the changed cost and appends adjustment lines. Adjustments post on the original date if
  that period is open, otherwise in the first open period. They post grouped by dimension set and
  party (customer or vendor) within each item and location batch, not as one net entry per batch, so
  COGS per customer, project and dimension is right in the journal and in reports; each shipment's
  exact cost stays in the append-only consumption records. Affected items show "cost pending", and
  month-end close is blocked until it clears. Pending adjustments are batched per item and location,
  in dependency order. Target: 50,000 movements of one item and location adjusted in under a minute
  (spike: 2.0 s locally, 3.9–4.1 s on Azure)"
- **[pending Villem]** If he adopts the #19 details, append to the same cell: "\"Cost pending\" is
  derived, never written: an item and location has cost pending while its stock stream version is
  past the version costing has reached. A batch's command id comes from its item, location and
  version range, and a batch that does not start where costing stands is refused, so running cost
  adjustment twice changes nothing."

**New row "Provisional cost and the costing worker"**, after "Cost adjustment".

- Topic: "Provisional cost and the costing worker"
- Rule: "Posting records quantity and a provisional cost under a short lock on the item and
  location. The costing engine assigns actual cost afterwards and
  appends adjustment lines. It writes only its own state (layers, consumptions, its position per
  item and location) and never the rows postings lock. Value on hand = provisional value + costing
  adjustments = the open layers. A partial take from a layer is valued from the layer's remaining
  value and quantity, and the take that empties a layer gets exactly what is left, so costs do not
  depend on how the worker batches"
- **[pending Villem]** If he adopts the #19 details, insert "(the item and location's moving
  average)" after "a provisional cost" in this rule and in Concurrency bullet 3 (update 3).

**Tests that … (list after the table).** Add one bullet at the end:

- "The costing worker never takes a lock a posting takes; inventory account = value on hand = open
  layers, per item and location, once the worker has caught up."

## 6. Main tab → Extension model → Runtime (bullets)

**Bullet "Sandbox."** Replace.

- Current: "Sandbox. WASI is off by default, so a plugin gets no clock, randomness, file system or
  network unless granted. Each call has a fuel limit (fuel = a count of instructions run), so a
  runaway plugin stops at the same point every time and simulate and replay stay deterministic.
  Memory and time limits are confirmed in a spike."
- New: "Sandbox. WASI is off, so a plugin gets no clock, randomness, file system or network.
  Plugins that need WASI are not accepted in release 1 (decided by Villem, #174). Each call has a
  fuel limit (fuel = a count of instructions run), so a runaway plugin stops at the same point every
  time and simulate and replay stay deterministic. Each call also has a memory cap (WebAssembly
  pages) and a wall-clock timeout, and can be cancelled; all are enforced from .NET (spike #20).
  Every partner plugin call gets a fresh instance, so no state survives between commands and fuel
  counts are reproducible (Rust: 0.13–0.23 ms p95 per call including instantiation). Host functions
  catch every exception, because one that crossed the native boundary would stop the process."

**Bullet "Partner languages."** Replace.

- Current: "Partner languages. Any language with an Extism plugin kit, including Rust, Go,
  TypeScript and C#. Partner-side types are generated from the JSON Schemas."
- New: "Partner languages. Release 1 accepts Rust and other languages whose Extism plugin kit
  compiles without WASI (Go and C# still to be checked). TypeScript follows once a deterministic WASI
  layer exists (#179): today's JS plugin kit imports WASI and would read the real clock. Partner-side
  types are generated from the JSON Schemas. Money reaches plugins as strings or minor units, never
  as JSON floats."

**New bullet after "Crash isolation."**

- "Errors from the .NET SDK are text only, so the host maps them to typed codes by message, and the
  SDK cannot report fuel used. The NuGet runtime package (1.13) lags the Extism runtime (1.41); we
  may package the native library ourselves (BSD-3-Clause). Both are tracked in #35."

## 7. Main tab → Policies, … → Policy model (bullets)

**Bullet 2.** Replace.

- Current: "Policies are data, not code: a small typed rule language, versioned and testable with
  `simulate`. Example: agent-submitted `purchase.post-invoice` with amount over €5,000, or a price
  variance over 2%, requires approval by the Purchasing lead."
- New: "Policies are data, not code: conditions in CEL, type-checked against the command's generated
  JSON Schema when the policy is saved, versioned and testable with `simulate`. Example:
  `actor.kind == 'agent' && (payload.amount > 5000.0 || payload.maxPriceVariancePct > 2.0)` on
  `purchase.post-invoice` requires approval by the Purchasing lead. The engine returns the most
  restrictive outcome of all matching policies, and a condition that fails at run time denies. Money
  is compared as a double in CEL, so the policy editor writes amounts with a decimal point."

## 8. Main tab → UI and UX → Data entry and core documents (bullets)

**Bullet "Latency budget".** Replace.

- Current: "Latency budget: simulating a single document returns in under 100 ms at the 95th
  percentile. Live re-simulation runs when the user leaves a field, not on every keystroke."
- New: "Latency budget: simulating a single document returns in under 100 ms at the 95th percentile.
  Measured for a 3-line sales invoice through hooks (one Rust plugin), policy and the posting path:
  p95 3.7–6.8 ms on Azure, 5.3–7.9 ms with 50 commands/s posting meanwhile (kernel spike Q8). Live
  re-simulation runs when the user leaves a field, not on every keystroke; the budget leaves room to
  re-simulate more often if the UI wants it."

## 9. Main tab → Releases → Release 1 (ordered list)

**Item 1** ("Kernel spike."). Replace the first two sentences, keep the links.

- Current: "Kernel spike. Concurrency, commit ordering, our own event store vs Marten, Extism limits
  and throughput. Done when a load test at month-end volume passes."
- New: "Kernel spike (done, 5 Nov 2026). Every target met locally and on Azure Database for
  PostgreSQL (General Purpose D2ds_v5, Sweden Central); results in `docs/spikes/kernel-spike-results.md`."

## 10. Integrations, testing, business tab → Invariant coverage (table)

**Row "Simulate returns exactly what commit writes".** Replace the Test cell.

- Current Test: "Property"
- New Test: "Property: simulate then commit the same command; compare outcome, a hash of every
  journal line and event, and the number (equal without concurrent postings; never lower with them)"

**Row "Subscribers never skip an event (high-water mark)".** Replace the Invariant cell.

- Current: "Subscribers never skip an event (high-water mark)"
- New: "Subscribers see every event exactly once; per stream, series and setting in commit order"

**New rows** (after "Running cost adjustment twice changes nothing"):

| Invariant | Test | Release |
| --- | --- | --- |
| Every kernel transaction holds its locks before its first write | Asserted on every command; broken-path test | 1 |
| Posted entries are closed: no line added after the entry's check | Database constraints tested directly | 1 |
| Value on hand = provisional value + costing adjustments = open layers | Property | 2 |
| The costing worker never takes a lock a posting takes | Scenario | 2 |
| A partner plugin call is deterministic: same input, same output and fuel, fresh instance | Plugin test on Windows and Linux | 1 |
| A policy condition that does not type-check against the command schema is refused at save | Scenario | 1 |
