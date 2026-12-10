# Kernel spike — Q1, Q2, Q4, Q5 on our own tables

Issue #17. Plan: [`docs/spikes/kernel-spike.md`](../kernel-spike.md). Code: `spikes/kernel/src/Spike.Paths/OwnTables/`.
This records the own-tables half of Q1. **Q1 is not decided here:** it is decided by comparing
these numbers with Marten (#18).

## Summary

- **Every target is met on local Docker, on every workload.** Steady p95 commit is 3.2 ms
  against a 150 ms target. Hot-item retries are 0.003% of commands against a 5% target. The
  subscriber skipped or duplicated 0 events across about 121,000 delivered (about 61,000 per
  own-tables variant, plus the repeated bursts). Number gaps and duplicates
  after failure injection are 0. The baseline's own checks pass too.
- **The two-phase model holds without the fallback.** Read-set conflicts are rare, because phase 1
  to phase 2 takes about 1 ms locally. The lock-first fallback works (it removes the reruns that do
  occur), but nothing on this workload needs it.
- **Three findings change or sharpen the design:**
  1. The `pg_snapshot_xmin` high-water mark gives *exactly once* for free. It gives *commit order*
     only if every transaction takes its locks before its first write. So the posting path takes
     advisory locks, not row locks; row locks assign a transaction id.
  2. The order this delivers is commit order for any two transactions that conflict, and
     transaction-id order otherwise. That is weaker than "commit order" in the invariant, though
     every consumer that needs order gets it.
  3. One series lock held for the whole commit transaction caps one series at about 600
     invoices/s locally. The burst p50 is higher than baseline (16 ms vs 11 ms) and the p95 lower
     (19 ms vs 35 ms).
- **Q5:** a deferred constraint trigger refuses unbalanced and empty entries, plus a rule that a
  posted entry is closed. Overhead is 0.07 ms per 5-line commit and 3.3 ms per 1,000-line commit.
  A property test (4 seeds × 400 random transactions) shows random unbalanced writes are always
  refused.

## Setup

- Windows 11 laptop, Docker Desktop 29.6 (WSL 2), `postgres:17` started by Testcontainers with
  `max_connections=300, shared_buffers=512MB`. Client and server on the same machine, so a round
  trip is about 0.2–0.4 ms. Azure numbers will differ; see *Not covered*.
- .NET 10, Npgsql 10.0.3, Release build, `dotnet run --project src/Spike.Cli -c Release -- all --path <name>`,
  seed 42. Every workload ran at full length: steady 10 min, hot 5 min, burst (~3 s, run 3 times
  per path), faults 2 min.
- Other agents were working on the same machine during the runs, so latencies carry some noise.
  The paced workloads kept exact pacing (send lateness p95 ≤ 0.1 ms).
- Commits measured: baseline at `4ebf8c5`, own-tables at `62f2d63`. After those runs, the ledger
  triggers were hardened (see Q5). That change adds one setting read per line and one setting
  write per entry, measured separately below. The posting path itself did not change.

### What the own-tables path does

Each command:

1. **Phase 1.** Reads its declared rows on a REPEATABLE READ snapshot, outside any write
   transaction, and runs the pure handler. The handler returns events, projection changes,
   journal lines and an outbox message, or a refusal. It keeps what it read, row by row: the row
   version, or for exchange rates the rate value it used. An EUR invoice reads nothing, so phase 1
   costs nothing for it.
2. **Phase 2, first round trip.** One short READ COMMITTED transaction, in one batch:
   - advisory locks per stream in key order: shared for rows read, exclusive for rows and series
     written;
   - an assertion that the transaction has no id yet;
   - the command-id claim (idempotency);
   - the same reads again;
   - the next number of the series.

   If any version or used value changed, the transaction rolls back and the whole command reruns.
3. **Phase 2, second round trip, then COMMIT.** Projection rows (versioned UPDATEs), the journal
   entry and its lines (one statement), the events, and the outbox row. The deferred trigger
   checks the balance at COMMIT.
4. **Subscriber.** Polls every 10 ms for events with `tx_id < pg_snapshot_xmin(pg_current_snapshot())`,
   ordered by `(tx_id, seq)`. It rebuilds stock, item costs, parties, account totals and rates
   from the events alone. After the run, that rebuilt state is compared with the tables.

Paths: `own-tables` is the model above. `own-tables-hotlock` adds the plan's fallback: a command
that touches a stream which had a conflict in the last 10 s takes its locks first and reads
inside the commit transaction.

## Results

Latencies are in ms, from the harness: service time from sending a command to its final reply,
committed commands only, path retries included. All checks passed on every run (harness,
`SqlChecks`, and the own-tables checks listed in `spikes/kernel/README.md`).

### Steady — 50 commands/s for 10 min (30,000 commands)

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Committed | 30,000 | 30,000 | 30,000 |
| Throughput per 30 s bucket | 50.0 flat | 50.0 flat | 50.0 flat |
| p50 / p95 / p99 / max | 2.9 / 3.9 / 5.0 / 48.4 | 2.3 / **3.2** / 3.8 / 102.8 | 2.3 / 3.0 / 3.4 / 96.2 |
| Sales invoice p95 | 4.0 | 3.2 | 3.1 |
| Path retries | 0 | 0 | 0 |
| Lock wait p95 / max (own measure) | – | 0.1 / 75.9 | 0.1 / 67.9 |
| Lock hold p50 / p95 | – | 2.1 / 2.8 | 2.1 / 2.6 |
| Subscriber lag p50 / p95 / max | – | 6.3 / 11.1 / 23.6 | 6.2 / 11.0 / 28.4 |
| Events delivered exactly once, in order | – | 30,000 / 30,000 | 30,000 / 30,000 |

### Hot items — 20 writers × 5/s on 3 items, 5 min (30,000 shipments)

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Committed / refused (stock out) | 22,470 / 7,530 | 22,470 / 7,530 | 22,470 / 7,530 |
| p50 / p95 / p99 / max | 3.0 / 3.7 / 5.9 / 646.2 | 2.9 / 3.5 / 4.1 / 14.6 | 2.9 / 3.5 / 4.0 / 83.7 |
| **Commands with a rerun** | 0 | **1 (0.003%)** | 6 (0.02%) |
| Read-set conflicts | – | 1 (stock) | 6 (stock) |
| Commands run lock-first | – | – | 1,332 |
| Hot-row statement p95 / max | 0.7 / 588.6 | 0.7 / 5.0 | 0.8 / 32.6 |
| Sessions waiting on a lock, max | 15 | 0 | 2 |
| Lock hold p50 / p95 | – | 1.7 / 2.1 | 1.7 / 2.2 |
| Subscriber lag p95 | – | 11.2 | 11.2 |

### Month-end burst — 2,000 invoices, one series, 10 unpaced writers, with shipments, costing and rate imports (3 runs each)

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Invoices/s (runs 1–3) | 678 / 644 / 638 | 686 / 584 / 605 | 701 / 592 / 604 |
| Invoice p50 | 11.1 / 11.9 / 11.5 | 14.1 / 16.4 / 15.6 | 13.8 / 16.2 / 15.7 |
| Invoice p95 | 34.4 / 35.1 / 38.9 | **16.5 / 19.1 / 18.8** | 16.4 / 18.8 / 19.4 |
| Commands with a rerun | 0 / 0 / 0 | 15 / 22 / 21 (0.7–1.0%) | 7 / 7 / 7 (0.3%) |
| Conflicts by cause (run 1) | – | item 3, stock 12, rate 3 | item 2, stock 5, rate 2 |
| Lock wait p50 / p95 (run 1) | – | 12.2 / 14.4 | 12.0 / 14.3 |
| Lock hold p50 / p95 (run 1) | – | 1.8 / 2.1 | 1.7 / 2.1 |
| Gapless SI 1..2000, delivered in number order | yes | yes, 0 out of order | yes, 0 out of order |

In the own-tables burst, nearly all latency is waiting for the series lock: 12–14 ms of the 16 ms.

### Failure injection — steady mix for 2 min, 5% of invoice transactions fail after the number is drawn, 1% lose the commit reply

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Faults: drop / constraint / kill / reply lost | 93 / 92 / 90 / 63 | 93 / 92 / 90 / 63 | 93 / 92 / 90 / 63 |
| Lost replies resolved as duplicates | 63 / 63 | 63 / 63 | 63 / 63 |
| Committed (13 failed twice by design) | 5,987 | 5,987 | 5,987 |
| p50 / p95 / p99 | 3.4 / 17.4 / 36.5 | 2.6 / 5.3 / 12.4 | 2.5 / 4.9 / 11.7 |
| PI and SI series gapless, no duplicates | yes (1..1543, 1..3561) | yes | yes |
| Subscriber: exactly once, in order | – | 5,987 / 5,987 | 5,987 / 5,987 |

### Q5 — balance check overhead

Measured by `LedgerGuardTests.Balance_trigger_overhead_per_commit`. One entry per transaction,
sequential, interleaved with a database that has no ledger triggers.

| Entry size | With triggers, mean | Without, mean | Overhead |
| --- | --- | --- | --- |
| 5 lines | 0.94 ms | 0.87 ms | **0.07 ms** |
| 1,000 lines | 8.1 ms | 4.7 ms | 3.3 ms |

The first version re-summed the entry for every line, which is quadratic: 93 ms extra at 1,000
lines. The current version checks once per entry and closes the entry. See *Observations* 5.
The figures above include the final hardening (a forced `tx_id` per entry and the watermark for
`SET CONSTRAINTS IMMEDIATE`).

## Targets

| Target | Result | |
| --- | --- | --- |
| Steady p95 commit < 150 ms | 3.2 ms (baseline 3.9 ms) | met |
| Steady 50/s sustained, no growing backlog | 50.0/s in every 30 s bucket, no queueing | met |
| Hot-item retry rate < 5% | 0.003% of commands (0.02% with fallback) | met |
| 0 skipped or duplicated events | 0 / 0 on every workload and variant (about 121,000 events) | met |
| 0 number gaps, 0 duplicates after failure injection | 0 / 0 | met |

## Observations

1. **The high-water mark rests on one rule: locks before the first write.** A transaction gets
   its id at its first write. PostgreSQL row locks (`FOR UPDATE`/`FOR SHARE`) are writes for this
   purpose, but advisory locks are not.

   So phase 2 takes advisory locks first, then makes its first write (the claim). Of two
   transactions that lock a common stream or series, at least one of them exclusively, the one
   that commits first then has the lower id. Every command asserts this
   (`pg_current_xact_id_if_assigned() IS NULL` after the locks).

   `OwnTablesBrokenPathTests` shows that writing before locking makes the burst deliver invoice
   numbers out of order, and the check catches it. Advisory locks protect rows only because
   nothing but the kernel writes them, which is design rule 1.

2. **"Commit order" means commit order for conflicting transactions.** Two transactions with no
   written stream in common can arrive in transaction-id order rather than wall-clock commit
   order. Neither can have read the other's writes, so per-stream order, number order and causal
   order all hold.

   Strict global commit order would need either one global lock held through every COMMIT (it
   serialises all commits) or logical decoding. **This is the one place where the design doc's
   invariant should be reworded or decided** (see *For Villem*).

3. **Optimistic two-phase is cheap because the window is short.** Locally, phase 1 to the locks is
   about 1 ms, so even 33 shipments/s on one stock row rarely conflict.

   Conflicts come in clusters when the machine stalls. In an exploratory 30 s hot run with other
   load on the machine, 1.5% of commands reran, about 5 times each. While a lock queue builds,
   each rerun's snapshot goes stale again before it gets the lock.

   That is when the lock-first fallback matters. In burst it cut reruns from about 1% to 0.3%.
   With Azure round trips the window grows, so the hot run must be repeated there before the
   fallback is dropped.

4. **Read-mostly data invalidates only on the value used.** In the burst, 6 USD/SEK invoices
   reran out of 2,000 during rate imports every 2 s. EUR invoices read no rate and never rerun.
   `TwoPhaseScenarioTests` proves this case by case: a rate import between the phases reruns a
   USD invoice, not an EUR or SEK one, and an import that leaves the rate unchanged reruns
   nothing.

5. **Closing a posted entry is what makes the balance check cheap and sound.** The deferred
   trigger checks each new entry once. Lines may be added only by the transaction that created the
   entry (a forced `xid8` column), and only until its check has run. A per-transaction watermark
   covers `SET CONSTRAINTS … IMMEDIATE`, which the reviewer showed would otherwise let a line in
   after the check. This also enforces "posted entries are immutable" in the database.

   The append-only triggers refuse UPDATE, DELETE and TRUNCATE on `journal_entry`, `journal_line`
   and `event`, checked on every run. The table owner or a superuser can still disable triggers,
   so the application role must not own the ledger tables.

6. **The series lock is the throughput limit for a single series.** The series lock is taken with
   the other locks at the start of phase 2. That is needed for observation 1: the number must be
   drawn after the lock, and the lock taken before the first write. So each invoice holds it for
   about 2 ms: two round trips plus COMMIT, measured as *lock hold*.

   The baseline draws the number late and holds the row lock for less time. Its throughput is
   about 10% higher, but its tail is twice as long. At 50× an SMB's peak, one series needs about
   1 invoice/s, so 600/s is ample.

   If a tenant ever needs more, the plan's answer (series per writer) works. Folding the writes
   into the first round trip would halve the hold.

7. **Faults behave the same as baseline.** Every injected fault leaves no trace. Every lost reply
   is found by its resubmit. No number is lost.

8. **Lines of code we own:** about 860 non-blank lines for the path, including doc comments. That
   breaks down as:

   | Part | Lines |
   | --- | --- |
   | Two-phase executor | 200 |
   | Read set | 120 |
   | Handlers and events | 135 |
   | Schema and triggers | 90 |
   | Subscriber with its replay check | 265 |
   | Store checks | 80 |

   The parts that would carry into a kernel (executor, read set, schema, subscriber cursor) are
   about 450 lines. That figure is for comparison with Marten.

## What this means for Q1 (for the comparison with Marten in #18)

The bar Marten has to match:

1. **One transaction we own:** events, projections, journal lines, outbox and invoice number in
   one transaction. The read-set check and the stream locks sit inside that transaction, before
   the first write.
2. **Advisory locks before any write.** Marten's append path must allow this. If it assigns a
   transaction id earlier (e.g. by writing its stream row or using `FOR UPDATE` row locks), the
   high-water mark no longer gives per-stream and per-series order.
3. **Its async daemon's high-water mark must give the same exactly-once, in-order result** under
   the same checks. That means no event skipped after a gap timeout.
4. **At least these numbers:** steady p95 ≈ 3 ms, burst p95 ≈ 19 ms, 0 skipped events.

This path meets every target with about 450 lines of kernel-relevant code, and its ordering
guarantee is now precise and tested. Per the plan, a tie goes to Marten.

## Not covered

- **Azure Database for PostgreSQL (Sweden Central).** All numbers are local Docker. Round trips
  will be longer, which lengthens lock hold and the conflict window. Repeat the hot and burst runs
  there.
- **Server-wide high-water mark.** `pg_snapshot_xmin` covers the whole server. A long or
  idle-in-transaction session in any database holds back every subscriber on that server, which
  matters with one database per tenant on one server. Not measured. Mitigations:
  `idle_in_transaction_session_timeout`, and statement timeouts for reporting sessions.
- **Lag** is measured from event insert to delivery, not from commit; commit adds about 1 ms
  locally. The 10 ms poll interval accounts for most of the 11 ms p95.
- **Read sets** in the spike's model are small: rates, items, stock and parties. Periods, settings
  and customer checks would add reads and more chances to conflict.
- **Cost adjustment** reads the stock rows of the seed's locations. A location added later would
  not be read or revalued. The kernel needs a read set that can detect new rows in a range.
- **Concurrent writers on the ledger guards.** The property test is single-session. The closed-entry
  rule makes cross-transaction line additions impossible, and a test covers it, but no test runs
  concurrent sessions on the guards.
- **Restores.** A data-only restore that loads `journal_line` in a different transaction from its
  entries will be refused by the closed-entry trigger. A full `pg_dump` restore creates triggers
  after the data, so it is fine.
- **Rate lock.** Every foreign-currency invoice takes a shared lock on its currency, so a rate
  import waits for the invoices in flight (at most a few ms here). The lock enforces that the rate
  used is still current at commit. It is optional for correctness; see *For Villem*.

## For Villem

1. **Commit-order invariant.** Keep "subscribers see every event exactly once, in commit order"
   as written? That needs a global commit lock or logical decoding. Or reword it to "exactly once,
   in commit order for any two commands that touch a common stream, series or setting", which this
   path proves.
   - **Recommendation:** reword. Every consumer we have (projections, numbering, outbox, costing)
     needs only that order, and the global version serialises all commits.
2. **Rate (and other read-mostly) locks.** Should a command fail if the rate it used changes
   between its decision and its commit (current behaviour, costs a shared lock), or only if it
   changed before its decision?
   - **Recommendation:** keep the current behaviour. The cost is negligible here and the
     semantics are simpler to explain.
