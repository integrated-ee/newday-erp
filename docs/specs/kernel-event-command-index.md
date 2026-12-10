# Kernel: index the event log by command and position

**Goal.** The source of an account's journal line (general-journal-ui §4, GJU50) is the first event of the posting
command whose stream belongs to a record type. On PostgreSQL that lookup is, per command,
`WHERE command_id = … AND category = ANY(…) ORDER BY position LIMIT 1`. Today it goes through
`event_command (command_id)` and sorts every matching event of the command, so a command with thousands of events (a
revaluation) costs thousands of index entries and heap rows on every account-line page. With an index on
`event (command_id, position)` the lookup walks the command's events in position order and stops at the first
record-type one: it costs the events it skips, not the size of the command.

**Status.** Draft by the test author, 3 Dec 2026. The orchestrator accepted the decisions below as proposed, including
`INCLUDE (category, key)` and dropping `event_command` (#194, item 109); awaiting Villem's approval.

**Issues.** #378 (follow-up to #363's re-review of `FindRecordStreamsAsync`). Builds on ADR 0003 (PostgreSQL kernel),
ADR 0025 (general journal UI: `FindRecordStreamsAsync`) and `docs/specs/general-journal-ui.md` §4.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** rows, values or
a typed error. Default test tenant and company.

## What changes

- **Kernel schema migration 9** creates a b-tree index on `event (command_id, position)` (key columns exactly these
  two, in this order; no predicate, no expression; INCLUDE columns allowed, and `INCLUDE (category, key)` proposed:
  decision 4) and drops `event_command (command_id)` (decision 1). `KernelSchema.CurrentVersion` becomes 9. Like every
  kernel migration it runs in the migration transaction (not `CONCURRENTLY`), so a large tenant pays one index build at
  upgrade.
- **The source lookup** ("the first record-type event of a command") is, per command `c` and the record categories
  `cats`: `SELECT category, key FROM event WHERE command_id = c AND category = ANY(cats) ORDER BY position LIMIT 1`; a
  page asks for many commands at once (one row per command: `unnest` of the commands, `LATERAL` the lookup). Its
  result does not change; only its plan does.
- Nothing else changes: no contract, no event, no read model. `FindRecordStreamsAsync`'s preferred-key branch (the
  event on the stream whose key is the query's document number) is not touched (decision 3).

### Users of `event_command` (grep, integration/2026-12-03)

Every statement that filters `event` by `command_id` leads with an equality (or `= ANY`) on `command_id`, which
`(command_id, position)` serves as well as `(command_id)` did; none needs `(command_id)` alone:

| Where | Statement | With `(command_id, position)` |
| --- | --- | --- |
| `EventStore.ReadByCommandsAsync` (`IKernelHistory.FindEventsAsync`) | `WHERE command_id = ANY($1) ORDER BY position` | Same index, leading column; each command's events come in position order |
| `PostgresKernel.FindActivityAsync` (records a command touched) | `FROM event WHERE command_id = ANY($1)` | Same index, leading column |
| `PostgresKernel.FindRecordStreamsAsync`, first by position | `WHERE e.command_id = w.command_id AND e.category = ANY($3)`, first by position | Ordered scan, no sort: this issue |
| `PostgresKernel.FindRecordStreamsAsync`, preferred key | `e.category = ANY($3) AND e.key = w.preferred AND e.command_id = w.command_id` | The planner may lead with either index. Measured at implementation on books shaped like EC4's (preferred key the 4 983rd event of R): before, `event_command` plus a sort (113 buffers); after, an index-only scan of `(command_id, position)` with key and category as a filter, no sort (44 buffers). No worse than before; its cost bound stays out of scope (decision 3) |

No other code (src, tools, migrations) reads `event` by `command_id`; the remaining `event` reads go by position,
`(tx_id, position)`, `(category, key)` or payload text. Test code reads `event` only by count and delivery order.

## Scenarios

The **revaluation books** (EC4–EC6): first a command S of 50 events, then 300 commands of 50 events each (15 000
events), then a revaluation command R of 5 000 events. S and R have the same shape: their events go to non-record
streams (`ec-test.line`, the revaluation's lines) except every tenth event from the third on (indexes 2, 12, 22, …),
which alternates between the record categories `ec-test.invoice` (keys INV-0, INV-1, …) and `ec-test.memo` (MEMO-0,
MEMO-1, …). So the first record-type event of S and of R is their third event (invoice INV-0), two non-record events
after their first. Each background command's first event is an invoice of its own, then 49 lines. The books are as
autovacuum leaves an insert-only table: statistics fresh and every page all-visible (`VACUUM ANALYZE` until
`relallvisible` reaches `relpages`). "The record categories" are `ec-test.invoice` and `ec-test.memo`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EC1 | A database at kernel schema 8 (#368's activity log indexes, #303's balance projection) holding events of three commands | `KernelSchema.MigrateToAsync(…, 9)` | Schema version 9; `event` has a valid index whose key columns are `(command_id, position)`; the activity log indexes and the balance projection tables are still there; the events are still there |
| EC2 | A database at kernel schema 7 (#368 only) | `KernelSchema.MigrateAsync` | Schema version `CurrentVersion` (at least 9) with the `(command_id, position)` index, every activity log index and the balance projection tables and indexes |
| EC3 | A database at schema 9 | Read `event`'s indexes | No index whose key is `command_id` alone (`event_command` is dropped, decision 1); the primary key `(position)`, `UNIQUE (category, key, version)` and `event_delivery (tx_id, position)` are still there |
| EC4 | The revaluation books | `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` the source lookup for R alone | No `Sort` or `Incremental Sort` node; every scan of `event` is an `Index Scan` or `Index Only Scan` using the `(command_id, position)` index; it reads at most 3 entries (rows returned plus rows removed by filter, over its loops); at most 12 shared buffers in all. Today: thousands of rows (sorted, or scanned in position order through the background) and hundreds of buffers |
| EC5 | The revaluation books | `EXPLAIN (ANALYZE, BUFFERS, FORMAT JSON)` the page form (`unnest` of R, S and a background command, `LATERAL` the lookup) | No `Sort` or `Incremental Sort` node; the scan of `event` uses the `(command_id, position)` index, 3 loops, at most 3 entries per loop; the rows are (R: invoice INV-0), (S: invoice INV-0), (the background command: its invoice) |
| EC6 | The revaluation books, `pg_stat_statements` | `FindRecordStreamsAsync` for R alone (no preferred key, the record categories); the same for S alone; measured after one warm-up | Both find `ec-test.invoice/INV-0`; R's read touches at most S's buffers + 16, whatever SQL the kernel runs: the cost does not follow the size of the command. Today R touches hundreds more |
| EC7 | Command A appends, in order: line L-1, line X-1, memo MEMO-1, invoice INV-1, line L-2, invoice INV-2, memo MEMO-2. Command B appends lines only. Command C (after A) appends invoice INV-1 again, then memo MEMO-3. The same commands on the in-memory and the PostgreSQL kernel | `FindRecordStreamsAsync` with record categories (invoice, memo) for: (A, none), (A, preferred INV-2), (A, preferred INV-9), (A, preferred X-1), (B, none), (C, none), (C, preferred MEMO-3), an unknown command; then with categories (invoice) only for (A, none); with (journal) only for (A, none) | memo/MEMO-1; invoice/INV-2; memo/MEMO-1 (no such key: first by position); memo/MEMO-1 (X-1 is not a record category); left out; invoice/INV-1 (C's own first, though the stream was A's first); memo/MEMO-3; left out. Invoice only: invoice/INV-1. Journal only: left out. Each query alone gives the same as in the batch. Both kernels give exactly this, and so does `RecordStreamQuery.Choose` over each kernel's log |
| EC8 | A command whose first record-type event (invoice INV-LATE) is its 3 001st, after 3 000 lines, then 20 events interleaved; the same on both kernels | `FindRecordStreamsAsync` (record categories, no preferred key) | invoice/INV-LATE on both: the index changes the plan, never the answer (its cost is the 3 000 skipped lines: decision 2) |

## Invariants touched

- Replay and parity: both kernels answer the source lookup the same, and as `RecordStreamQuery.Choose` over the log
  (EC7, EC8).
- The ledger and event tables stay append-only; the migration adds and drops an index only (EC1, EC3).
- Bounded reads: an account-line page's source lookup costs O(1) index entries per command when the command's first
  record-type event is near its start (EC4–EC6).

## Decisions (proposed)

1. **Drop `event_command`.** `(command_id, position)` serves every `command_id =` and `= ANY` lookup listed above, and
   one index fewer is cheaper on every event insert. Alternative: keep both (no benefit found).
2. **Skipped events still cost.** The scan stops at the first record-type event, so a command that appends thousands
   of non-record events before its first record-type one still reads them (EC8 checks the answer, not the cost).
   Posting commands append their document's event first, so this is the rare case. An index on
   `(command_id, category, position)` would bound it too, but needs one probe per record category and a merge; not
   proposed.
3. **The preferred-key branch** keeps its plan (led by `(category, key, version)`); a document stream with thousands
   of versions is out of scope.
4. **`INCLUDE (category, key)`.** Measured by the test author on the revaluation books (PostgreSQL 17, default cost
   settings), by adding the index by hand: with a plain `(command_id, position)` index the planner does not use it.
   For R alone it walks the primary key in position order (it expects a record-type event of R within a few rows; R is
   last, so it reads 15 000 rows, 646 buffers); for the page form it ANDs bitmaps of `(command_id, position)` and
   `(category, key, version)` and sorts; `FindRecordStreamsAsync` for R still costs ~240 buffers against 15 for S. Its
   estimate of the heap fetches is the reason (`command_id`'s physical correlation is near zero). With
   `(command_id, position) INCLUDE (category, key)` the lookup is an index-only scan reading 3 entries and 4 buffers,
   and EC4, EC5 and EC6 pass. The cost is a wider index (category and key on every event). The scenarios state the plan
   and the cost, not the index definition, so another design that meets them is fine.

## Not in this change

- Cost bounds for the preferred-key branch, for `FindEventsAsync` (which reads every event of the commands by design)
  and for `FindActivityAsync`.
- Building the index `CONCURRENTLY` outside the migration transaction. Migration 9 builds it in the migration transaction, which
  blocks writes to `event` for the length of the build; fine for today's development databases. A production tenant with a
  large event log would want `CREATE INDEX CONCURRENTLY` (and `DROP INDEX CONCURRENTLY event_command`) run as its own
  statements outside the transaction, before the migration records version 9, with a check that the index came out valid.
