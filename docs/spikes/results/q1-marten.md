# Kernel spike — Q1 on Marten, and the comparison

Issue #18. Plan: [`docs/spikes/kernel-spike.md`](../kernel-spike.md), Q1. Own-tables results (the bar):
[`q1-q2-q4-q5-own-tables.md`](q1-q2-q4-q5-own-tables.md). Code: `spikes/kernel/src/Spike.Paths/MartenStore/`.
**Q1 is decided in #22.** This records the Marten half, the three-way comparison and a recommendation.

## Summary

- **Marten meets every target, and it lets us own the posting transaction.** Steady p95 is 3.8 ms
  (own tables 3.7 ms, baseline 5.5 ms, target 150 ms). Hot-item reruns are 1.25% (target 5%). The
  subscriber skipped or duplicated 0 events across about 72,000 delivered (65,000 excluding the seed events). Numbers stay gapless
  after failure injection. Every harness, store, subscriber and ledger check passes, the same checks
  as own tables.
- **The one transaction is ours, through a documented API.** Marten joins our transaction and never
  begins, commits or rolls it back. Phase 2 stays at two round trips plus our COMMIT, as in own
  tables. Tests prove both from Npgsql's own log and from a refused COMMIT.
- **What it took:**
  - switching Marten's retry policies off;
  - unwrapping its exceptions;
  - passing our locks, claim and number draw through its batched query as text-returning SQL;
  - working around `ForConnection` disposing our connection.

  These are frictions, not a second transaction. Locks, the read-set check, gapless numbers,
  idempotency, the outbox and the ledger guards are our code in both paths.
- **But Marten is slower where it matters and saves no code:**
  - Under contention it is slower: single-series burst throughput is 418–539 invoices/s against
    576–653 for own tables, and the invoice p95 is 22–30 ms against 18–20 ms.
  - The cause is that it holds the series lock about 0.5 ms longer per invoice (p50 2.2–2.8 ms
    against 1.8–2.1 ms). The round trips are the same; Marten does more client-side work while the
    lock is held.
  - Subscriber lag p95 is 16–19 ms against 11–12 ms at the same 10 ms polling.
  - Code we own is about 680 lines against about 600.
- **One behaviour is worse:** a posting that fails after its events are written (for example at
  COMMIT) leaves a sequence gap. That stalls every subscriber for `StaleSequenceThreshold`, 3 s by
  default. Own tables has no such stall.
- **Recommendation: own tables** (see the last section). By the letter of the decision rule, Marten
  qualifies. But the tie-break assumes Marten means less code to trust, and the measurement shows the
  opposite. This needs Villem's call in #22.

## Setup

Same machine and harness as #17:

- **Machine:** Windows 11 laptop, Docker Desktop (WSL 2), `postgres:17` from Testcontainers with
  `max_connections=300, shared_buffers=512MB`, .NET 10, Npgsql 10.0.3, Release build, seed 42.
- **Packages:** Marten 9.57.0 (MIT), with JasperFx and JasperFx.Events 2.98.0 and Weasel 9.48.0.
- **Session:** baseline, own-tables and marten ran back to back in one bench-lock session (15:58–16:51
  local, commit `f83a79d`), each through `all`, which is steady 10 min, hot 5 min, burst and faults
  2 min. Burst ran twice more per path. Each CLI run started its own container.
- **Noise:** another agent shares the machine, but held off its load runs during the session. Today's
  baseline steady p95 (5.5 ms) is higher than in #17 (3.9 ms), so compare the three paths with each
  other, not with the #17 tables.
- **Marten configuration:**
  - append mode `QuickWithServerTimestamps` (Marten 9's default), string stream keys;
  - `CorrelationId` metadata on;
  - inline snapshots for the four projections;
  - retry policies off;
  - daemon polling 10 ms, `StaleSequenceThreshold` 3 s (Marten's default).

### What the Marten path does

It runs the same commands, the same pure handlers (`OwnTables/Handlers.cs`) and the same read-set
types as own tables. Only storage and coordination differ.

- **Events** are Marten events in string-keyed streams with the same names as own tables
  (`item/…`, `stock/…/…`, `party/…`, `rate/USD`, `SalesInvoicePosted/<command>`). The command id is
  the event's correlation id.
- **Validation projections** are Marten *inline self-aggregating documents* (`StockLevel`,
  `ItemCost`, `PartyState`, `CurrencyRates`). Marten applies each appended event to the stream's
  document in the posting transaction. Master data is seeded as the first event of each stream, so
  every document is a fold of its events.
- **Ledger, numbers, command log, outbox** stay plain tables, written in the same transaction, with
  the same `LedgerGuards` as own tables, plus append-only on `mt_events`.

Each command:

1. **Phase 1.** One Marten batched query: `FetchForWriting` for every stream the handler reads
   (stream version from `mt_streams` plus the document) and the rates document. Several reads share
   a REPEATABLE READ snapshot; a single read runs without a transaction, as in own tables. The
   handler decides on rows built from those; rates are compared by the value used.
2. **Phase 2, first round trip.** We open a READ COMMITTED transaction and hand it to a Marten session
   (`SessionOptions.ForTransaction(tx)`). One Marten batched query carries, in order: our advisory
   locks in key order, our command-id claim, `FetchForWriting` of the same streams, the rates, and
   the next number of the series. A changed version or used value reruns the command.
3. **Phase 2, second round trip.** `SaveChangesAsync`: Marten's appends (`mt_quick_append_events`,
   which also checks the stream version we fetched), the inline document upserts, and our journal
   entry, lines and outbox row queued into the same batch with `QueueSqlCommand`. Then **our** COMMIT;
   the deferred balance trigger runs there.
4. **Subscriber.** A Marten subscription run by the async daemon, polling every 10 ms (Marten's
   defaults are 250 ms busy, 1 s idle). It rebuilds stock, item costs, parties, account totals and
   rates from the events, from the first seed event on, and the run compares that with the store.

`MartenTransactionTests` shows from Npgsql's own log that phase 2 is exactly those two batches on our
connection followed by one COMMIT, and that when our COMMIT is refused Marten's events and documents
roll back with it.

## Results

Latencies are in ms: the harness's service time for committed commands, path reruns included. All
checks passed on every run of every path.

### Steady — 50 commands/s for 10 min (30,000 commands)

| | baseline | own-tables | marten |
| --- | --- | --- | --- |
| Committed | 30,000 | 30,000 | 30,000 |
| Throughput per 30 s bucket | 50.0 flat | 50.0 flat | 50.0 flat |
| p50 / p95 / p99 / max | 3.6 / 5.5 / 9.8 / 381.9 | 2.5 / **3.7** / 6.5 / 150.5 | 2.6 / **3.8** / 4.9 / 73.9 |
| Sales invoice p95 | 5.6 | 3.8 | 3.8 |
| Path reruns | 0 | 0 | 0 |
| Lock hold p50 / p95 | – | 2.3 / 3.3 | 2.4 / 3.3 |
| Subscriber lag p50 / p95 / max | – | 6.4 / 11.2 / 192.5 | 11.0 / 18.5 / 90.2 |
| Events delivered exactly once, in order | – | 30,000 / 30,000 | 31,104 / 31,104 (1,104 seed) |

### Hot items — 20 writers × 5/s on 3 items, 5 min (30,000 shipments)

| | baseline | own-tables | marten |
| --- | --- | --- | --- |
| Committed / refused (stock out) | 22,470 / 7,530 | 22,470 / 7,530 | 22,470 / 7,530 |
| p50 / p95 / p99 / max | 3.6 / 5.8 / 7.6 / 65.3 | 3.0 / 4.2 / 7.1 / 320.3 | 3.7 / 5.7 / 11.5 / 2,013.6 |
| **Commands with a rerun** | 0 | **161 (0.54%)** | **374 (1.25%)** |
| Read-set conflicts | – | 299 (stock) | 1,556 (stock) |
| Sessions waiting on a lock, max | 1 | 11 | 15 |
| Lock hold p50 / p95 | – | 1.8 / 2.4 | 2.2 / 3.4 |
| Subscriber lag p95 | – | 11.9 | 17.0 |

Both two-phase paths rerun more today than own tables did in #17 (1 command). The extra machine
noise lengthens the window between the phases, and conflicts cluster in stalls. One stall of about
2 s shows up in Marten's maximum and its 1,556 conflicts; it was not investigated.

### Month-end burst — 2,000 invoices, one series, 10 unpaced writers, with shipments, costing and rate imports (3 runs each)

| | baseline | own-tables | marten |
| --- | --- | --- | --- |
| Invoices/s (runs 1–3) | 675 / 610 / 616 | 653 / 577 / 576 | **539 / 432 / 418** |
| Invoice p50 | 11.1 / 11.8 / 11.5 | 14.7 / 16.5 / 16.3 | 17.8 / 21.9 / 23.0 |
| Invoice p95 | 34.0 / 41.7 / 39.4 | **17.9 / 19.8 / 19.4** | **21.5 / 29.3 / 29.5** |
| Commands with a rerun | 0 / 0 / 0 | 18 / 22 / 20 | 19 / 28 / 23 |
| Lock wait p50 | – | 12.7 / 14.1 / 14.0 | 15.4 / 18.7 / 19.4 |
| Lock hold p50 / p95 (run 1) | – | 1.8 / 2.3 | 2.2 / 3.0 |
| Subscriber lag p95 | – | 11.4 / 11.6 / 11.6 | 15.7 / 17.4 / 17.7 |
| Gapless SI 1..2000, delivered in number order | yes | yes, 0 out of order | yes, 0 out of order |

The series lock limits a single series, so throughput follows lock hold: about 2.1 ms on own tables
against 2.7 ms on Marten in runs 2–3.

Both paths make the same two round trips while holding it. The difference is client work under the
lock:

- serialising events and documents;
- building Marten's batch;
- deserialising the fetched documents;
- Marten's larger statements (`mt_quick_append_events`, the document upserts).

### Failure injection — steady mix for 2 min, 5% of invoice transactions fail after the number is drawn, 1% lose the commit reply

| | baseline | own-tables | marten |
| --- | --- | --- | --- |
| Faults: drop / constraint / kill / reply lost | 93 / 92 / 90 / 63 | 93 / 92 / 90 / 63 | 93 / 92 / 90 / 63 |
| Lost replies resolved as duplicates | 63 / 63 | 63 / 63 | 63 / 63 |
| Committed (13 failed twice by design) | 5,987 | 5,987 | 5,987 |
| p50 / p95 / p99 | 3.2 / 5.4 / 11.6 | 2.7 / 5.5 / 12.8 | 2.9 / 9.4 / 15.4 |
| PI and SI series gapless, no duplicates | yes (1..1543, 1..3561) | yes | yes |
| Subscriber: exactly once, in order | – | 5,987 / 5,987 | 7,091 / 7,091 (1,104 seed) |
| Sequence gaps the daemon had to skip | – | – | 0 |

Marten's p95 under faults is higher (9.4 ms against 5.5 ms); not investigated.

## Targets

| Target | own tables | marten | |
| --- | --- | --- | --- |
| Steady p95 commit < 150 ms | 3.7 ms | 3.8 ms | both met |
| Steady 50/s sustained, no growing backlog | 50.0/s every bucket | 50.0/s every bucket | both met |
| Hot-item retry rate < 5% | 0.54% | 1.25% | both met |
| 0 skipped or duplicated events | 0 / 0 (65,269) | 0 / 0 (72,156 incl. seed) | both met |
| 0 number gaps, 0 duplicates after failure injection | 0 / 0 | 0 / 0 | both met |

## Where Marten needed a workaround to keep one posting transaction we own

Checked against the bar the own-tables results set for Marten.

**1. One transaction we own: no workaround.** `SessionOptions.ForTransaction(tx)` is a documented
API. With it Marten never begins, commits or rolls back the transaction. Two tests show it:

- Npgsql's log of a posting has two batches on our connection, then one COMMIT, which is ours.
- When our COMMIT is refused by the balance trigger, Marten's events, stream version and inline
  document all roll back with our ledger rows.

`QueueSqlCommand` puts our journal entry, lines and outbox row into Marten's SaveChanges batch, so
they cost no extra round trip.

Two settings and one quirk come with handing Marten our transaction:

- **Retry policies have to be switched off.** Marten's default Polly policies retry a failed batch,
  for example on a deadlock. Inside our transaction the error has already aborted it, so the retry
  fails with "current transaction is aborted" and the real error is lost.
  `ConfigurePolly(_ => {})` and `ConfigureWritePolly(_ => {})` turn them off; the path owns retries,
  as in own tables.
- **Errors arrive wrapped.** Marten wraps database errors, sometimes several levels deep, so the path
  unwraps the whole exception chain to classify deadlocks and commit-time refusals.
- **`SessionOptions.ForConnection(openConnection)` disposes the caller's connection** when the session
  is disposed. So a phase-1 read that needs no transaction runs in a plain session on a pooled
  connection of Marten's own, not on ours. No extra round trip, but it is not the connection we hold.

**2. Locks, claim and number before the first write: our SQL inside Marten's batch, with two
frictions.**

- Marten has no API for "take these stream and series locks, in this order, before reading".
  `FetchForExclusiveWriting` takes a `FOR UPDATE` row lock on one stream at a time; Marten's docs
  say not to take several at once. So the advisory locks, the claim and the number draw are our SQL,
  as in own tables. We pass them through Marten's batched query (`batch.Query<T>(sql)`) so they
  share the first round trip with the stream fetches.
- That API accepts only reference types, so our scalars come back as text and are parsed.
- The claim and number draw are data-modifying statements dressed as queries
  (`with c as (insert … returning 1) select count(*)::text from c`), because the batch only runs
  `select` and `with … select`.

Both are cosmetic, but they are relying on how Marten treats user SQL in a batch, not on a
contract for it.

**3. Read-set check: ours, as in own tables.**

- Marten's optimistic check covers only streams the command appends to, by stream version.
  `AlwaysEnforceConsistency` extends it to one read-only stream at a time, still by version.
- The plan needs every row the handler read, and for read-mostly data the value it used. A rate
  import that leaves the rate unchanged must not rerun an invoice. So the comparison with phase 1
  is our code, shared with own tables.
- Marten's own check still runs inside `mt_quick_append_events` and never fires, because the
  advisory locks keep the streams still between fetch and save.
- If it does fire, a lock is missing, so the path fails the command loudly rather than rerunning it.
  `MartenBrokenPathTests` takes the locks out and lets a shipment commit between another's read and
  its save, and the path throws.
- Phase 2 also asserts, as own tables does, that the transaction has no id before the locks are
  held.

**4. Ordering: no "locks before first write" rule needed.**

- Marten delivers in `seq_id` order. `seq_id` is drawn by `nextval` inside
  `mt_quick_append_events`, during SaveChanges, after our lock batch.
- So for two commands on a common stream or series, the later one draws its sequence numbers after
  the earlier one committed. That is the same guarantee as own tables: commit order for conflicting
  commands, sequence order otherwise.
- Own tables needs the extra rule that no write precedes the locks, because it orders by
  transaction id. Marten does not.

**5. Gaps: correct, but a rolled-back append stalls every subscriber.**

- Marten's high-water mark waits at a sequence gap. Since 9.23 it skips a gap only when it has been
  stuck for `StaleSequenceThreshold` (default 3 s) *and* `pg_locks`, `pg_stat_activity` and
  `pg_current_snapshot()` show no live transaction that could still fill it.
- So a slow transaction is waited out, never skipped. `MartenSubscriberTests` holds one open three
  times the threshold and its event is delivered once.
- Before 9.23 it would have been skipped after the threshold, which is the failure the own-tables
  results warned about.
- A transaction that drew sequence numbers and then rolled back leaves a gap nothing will fill.
  Every later event waits the full threshold before the daemon skips it (the test measures it with
  a 1 s threshold).
- That happens whenever a posting fails after SaveChanges: a refusal at COMMIT, a connection lost in
  the second round trip, or a kill. Marten writes "tombstones" to close such gaps only when *its*
  SaveChanges fails, not when our COMMIT does.
- Own tables has no such stall: its `pg_snapshot_xmin` mark moves as soon as the failed transaction
  ends.
- In the fault workload the injected failures happen before SaveChanges (after the number is drawn,
  as the plan specifies), so they leave no gaps. The stall is not in the run numbers below; it would
  be under real commit-time failures.

**6. Everything else the posting needs is ours either way.** Marten provides none of these, so they
are plain tables in the same transaction, identical to own tables:

- gapless numbers;
- idempotency (the command log);
- the outbox;
- the ledger and its guards.

We added the append-only trigger to `mt_events`. Marten's own features that update or delete events
would then be refused: archiving, stream compacting, event skipping, hard-deleting a stream,
`DeleteAllEventDataAsync`. Not using them is a constraint we would carry.

**7. Daemon cost at 10 ms polling.**

- To match own tables' lag, the daemon polls every 10 ms.
- Each poll is a statistics query plus two single-row writes to `mt_event_progression` (the
  allocation fence and a freshness stamp), even when idle. That is about 200 small write
  transactions a second per database.
- At Marten's default polling it is about two a second, with lag of roughly 0.25–1 s.

So Marten lets us own the transaction. What it took:

- two settings (no retry policies) and exception unwrapping;
- our SQL carried through its batch in a form it does not formally support;
- one connection quirk.

Points 2, 3 and 6 are code we write in both paths. Point 5 is a behaviour difference under
failures, and point 6 also limits which Marten features we could use.

## Lines of code we own

Non-blank lines including doc comments, counted the same way for both paths on this branch. The own-tables results quoted
about 860 lines; this count splits the files differently, so compare the two columns, not
those figures.

| Part | Own tables | Marten |
| --- | --- | --- |
| Executor: two-phase, locks, claim, number, writes, outcomes (incl. test hooks) | 254 | 339 |
| Store setup: Marten configuration | – | (in the executor row: 39) |
| Read set (`Read`, `Snapshot`, lock keys) | 135 | 135 (shared) |
| Event table, outbox, ledger guards DDL | 48 + 74 | 34 + 74 |
| Projection writes: own tables writes rows; Marten folds events into documents | 27 (SQL in `Handlers`) | 70 (aggregate classes and seed events) |
| Seed as events | – (rows from `SharedSchema`) | 26 |
| Subscriber cursor and high-water mark | 62 | 0 (Marten's daemon) |
| **Kernel-relevant subtotal** | **about 600** | **about 680** |
| Handlers, pure decisions (shared) | 122 | 122 (shared) |
| Subscriber replay check and statistics (test code in both) | 185 + 49 | 172 + 38 |
| Views so the shared checks read Marten documents (test code) | – | 17 |

What Marten removes is small:

- the event table and its insert;
- the projection `UPDATE`s;
- the subscriber's polling loop and high-water query, about 90 lines.

What it adds is about as much:

- aggregate classes for every projection;
- master data seeded as events;
- adapting `FetchForWriting` results to the shared `Snapshot`;
- the store and daemon configuration.

Everything that makes the posting path *ours* sits on top of Marten unchanged: two-phase execution,
the read-set check, lock ordering, gapless numbers, idempotency, the ledger guards and the outbox.

The library we would trust instead is large and moving fast:

- Marten 9.57 plus JasperFx, JasperFx.Events, Weasel, Polly, FastExpressionCompiler,
  NetTopologySuite and others; every licence is MIT, BSD-3, Apache-2.0 or PostgreSQL.
- Its high-water detector alone is about 1,350 lines.
- Gap handling has been changed by a series of numbered fixes in the 9.x line (#4953, #5091, #5108,
  #5109, #5125, #5605).
- The behaviour our invariant relies on, waiting at a gap while its transaction lives, has been the
  default only since 9.23.

## Recommendation for Q1

The plan's rule: *Marten wins if it meets the targets and lets us own the posting transaction
without workarounds. Otherwise our own tables. A tie goes to Marten (less code to trust).*

Applied to what was measured:

1. **Targets: met by both.**
2. **Owning the transaction: yes, with frictions.**
   - Read strictly, switching off Marten's retry policies and passing our SQL through its batch are
     workarounds, and the rule gives own tables.
   - Read generously, they are configuration, and the paths tie on the rule's two conditions.
3. **The tie-break's premise does not hold.**
   - Marten does not mean less code to trust. We own about as much code (about 680 lines against
     about 600), because the parts that make the path ours are the same in both.
   - We would also trust a large, fast-moving library for the guarantee our invariant rests on.
     Its gap handling only became safe for slow transactions in 9.23.
4. **Measured against own tables, Marten is:**
   - 20–30% slower per series under contention, with the burst p95 up from about 19 ms to 22–30 ms;
   - slower on subscriber lag (p95 16–19 ms against about 11 ms);
   - exposed to a 3 s stall of every subscriber whenever a posting fails after its events are
     written.

   What Marten offers that we would otherwise build later is not used by this path:

   - projection rebuilds;
   - async projections;
   - a subscription framework with rewind and dead letters;
   - event upcasting.

   Some of it would also conflict with an append-only `mt_events`.

**Recommendation: keep our own tables for the event store (Q1).** This departs from the literal
tie-break, so it needs Villem's explicit decision in #22.

If Marten is chosen instead, this path shows the shape to use:

- hand Marten our transaction with `ForTransaction`;
- keep the advisory locks, read-set check, numbers, command log, outbox and ledger as our tables;
- switch off its retry policies;
- set `idle_in_transaction_session_timeout`, and keep commit-time refusals rare, because each one
  stalls subscribers for the stale threshold.

## Not covered

- **Azure.** All numbers are local Docker, as for own tables. Longer round trips lengthen lock hold
  in both paths equally (both are two round trips plus COMMIT).
- **Commit-time failures under load.** The plan's fault workload injects its failures before the
  writes, so no run produced a dead sequence gap. The stall it causes is shown by a test, not
  measured under load.
- **Marten's default polling.** The runs use 10 ms polling for a like-for-like lag comparison; the
  defaults (250 ms / 1 s) were not run.
- **Other Marten modes.** Only `QuickWithServerTimestamps` (Marten 9's default append mode), inline
  self-aggregating snapshots and a subscription were tried. Rich appends, async projections,
  `FetchForExclusiveWriting` instead of advisory locks, and LISTEN/NOTIFY wake-ups
  (`UseListenNotifyForEventAppends`) were not.
- **Upgrades.** Whether Weasel's schema migrations leave our triggers on `mt_events` alone across
  Marten upgrades was not tested.
- **Multi-tenancy.** One database per tenant on one server: own tables' `pg_snapshot_xmin` mark is
  server-wide, while Marten's gap evidence is per database. Not measured for either.
