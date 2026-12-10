# Kernel spike — plan

**Goal:** answer the kernel questions the design doc leaves to measurement, before any product
code is written. Two weeks. The code is throwaway and lives in `spikes/kernel/`; the outputs are
numbers, a results write-up and updated decisions in the design doc.

Design doc sections this spike tests: *Kernel: commands, events, ledger* (lifecycle, concurrency),
*Open questions and risks → Kernel decisions* and *Event store*, *Extension model → Runtime*,
*UI and UX → Data entry and core documents* (latency budget).

## The workload ("month-end volume")

A realistic Estonian SMB posts a few thousand documents a month. We test at roughly **50×** that
peak so the answer holds for larger tenants and for agents that work in bursts.

| Workload | Definition |
| --- | --- |
| **Steady** | 50 commands/s for 10 minutes against one tenant database: 60% sales invoice posting (3 lines, 2 dimensions), 25% purchase invoice posting, 10% payments, 5% master data updates |
| **Hot items** | 20 concurrent writers posting shipments of the same 3 items at one location, 5 commands/s each; stock covers about 75% of the demand, so the items run out and refusals are exercised |
| **Month-end burst** | 2,000 sales invoices in one series posted as fast as possible from 10 writers, while a cost adjustment batch (revaluing at changed unit costs) and shipments contend for the same items and a rate import runs |
| **Failure injection** | 5% of commits forced to fail after the invoice number is drawn (network drop, constraint violation, process kill), plus 1% of commits that succeed but lose their reply, so the client cannot tell and must resubmit |

Each run happens on local Docker (PostgreSQL 17) first, then once on **Azure Database for
PostgreSQL Flexible Server in Sweden Central**, on the SKU we plan to use in production.

## Questions, how we measure them, and what decides

### Q1. Event store: our own tables or Marten?

- **Build:** the same minimal posting path twice. A command appends events, updates a validation
  projection, writes balanced journal lines and an outbox row, all in one transaction. Once on
  plain Npgsql tables, once on Marten.
- **Subscriber ordering:** a subscriber reads up to the oldest in-flight transaction (high-water
  mark) and must see every event exactly once, in commit order, under the steady and burst loads.
- **Measure:** commits/s, p50/p95/p99 commit latency, subscriber lag, lines of code we own, how
  naturally each fits the two-phase model (Q2) and the commit-time read-set check.
- **Decides:** Marten wins if it meets the targets below **and** lets us own the posting
  transaction without workarounds. Otherwise our own tables. A tie goes to Marten (less code to
  trust).

### Q2. Two-phase execution: snapshot reads and read-set validation

- **Build:** phase 1 runs the handler on a REPEATABLE READ snapshot outside any write
  transaction and records what it read, row by row. Phase 2 opens a short transaction, checks
  those rows are unchanged, appends and commits. A conflict reruns the whole command.
- **Read-mostly data:** exchange rates, periods and settings invalidate a command only if the
  specific value it used changed. Prove a rate import mid-burst causes no mass retries.
- **Measure:** retry rate per workload, p95 latency including retries, time locks are held.
- **Decides:** keep the model if hot-item retries stay under 5% and p95 under target. Otherwise
  fall back to taking the per-item lock in phase 1 for hot streams only.

### Q3. Provisional cost at posting, actual cost afterwards

- **Build:** a shipment records quantity and a provisional cost under a short row lock per item
  and location. A separate costing worker assigns FIFO layers and appends adjustment lines.
- **Measure:** lock wait time on hot items; whether the inventory balance invariant
  (inventory account = value on hand) holds after the costing worker catches up.
- **Decides:** confirms or changes the costing split in the design doc.

### Q4. Gapless invoice numbers

- **Build:** numbers drawn inside the phase-2 transaction under a row lock on the series.
- **Measure:** after the burst with failure injection, numbers per series are contiguous with no
  duplicates; throughput cost of the series lock.
- **Decides:** confirms the approach, or splits series per writer if the lock limits throughput.

### Q5. Balanced-entry check at commit

- **Build:** a deferred constraint trigger that refuses any journal entry not summing to zero,
  plus the single posting function.
- **Measure:** overhead per commit; a property test that random unbalanced writes are always
  refused.

### Q6. Extism from .NET

- **Build:** a validator plugin in Rust and one in TypeScript, called from the .NET host SDK with a
  2 KB JSON input and one host function for reads (which the host records for Q2).
- **Measure:** calls/s and p95 overhead per call; that a fuel limit stops a runaway loop at the same
  point every time; whether memory and time limits are available and enforced from .NET; that a
  plugin trap returns a typed error and never stops the host process.
- **Decides:** Extism stays if per-call overhead is under 1 ms p95 and limits work. Otherwise we
  record what is missing and choose between a worker process or out-of-process services.

### Q7. Policy conditions: CEL or JsonLogic

- **Build:** the policy examples in the design doc (e.g. agent-submitted purchase invoice over
  €5,000 or price variance over 2% needs the purchasing lead) in both languages, evaluated
  against the generated command schemas.
- **Measure:** maturity and licence of the .NET implementations, evaluation time, whether
  conditions can be type-checked against the schema, how readable a rule is to Villem.
- **Decides:** the more mature, type-checkable option; readability breaks a tie.

### Q8. Simulate latency

- **Measure:** simulating one sales invoice (3 lines) through policy, hooks (including one
  plugin) and the posting path, then rolling back.
- **Decides:** confirms the latency budget in the design doc or changes when re-simulation runs.

## Targets

| Measure | Target |
| --- | --- |
| Steady load p95 commit latency | under 150 ms |
| Steady load throughput | 50 commands/s sustained, no growing backlog |
| Hot-item retry rate | under 5% |
| Subscriber correctness | 0 skipped or duplicated events across all runs |
| Invoice numbers | 0 gaps, 0 duplicates after failure injection |
| Simulate one document | under 100 ms p95 |
| Extism call overhead | under 1 ms p95 |

## Schedule

| Days | Work |
| --- | --- |
| 1–2 | Load generator, metrics, test harness (Testcontainers), shared posting model |
| 3–5 | Q1 own tables, Q2, Q4, Q5 |
| 6–7 | Q1 on Marten, comparison runs |
| 8 | Q3 costing split |
| 9 | Q6 Extism, Q7 policy languages |
| 10 | Q8, the Azure run, results write-up, design doc updates |

## Outputs

1. `docs/spikes/kernel-spike-results.md`: every measure against its target, the decision for each
   question, and anything that surprised us.
2. Updates to the design doc's kernel decisions (event store, Extism limits, policy language,
   latency budget).
3. The test harness and property tests carry over into the real kernel; the spike's product code
   does not.

## Not in scope

UI, modules beyond the minimal posting model, identity, deployment pipelines.
