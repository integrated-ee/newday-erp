# Kernel spike

Throwaway code that answers the kernel questions by measurement. Plan: [`docs/spikes/kernel-spike.md`](../../docs/spikes/kernel-spike.md).
Only the harness and its property tests carry over into the real kernel.

## Run

Docker must be running. Without `--conn` a throwaway `postgres:17` container is started.

```
dotnet run --project src/Spike.Cli -c Release -- steady --duration 60
dotnet run --project src/Spike.Cli -c Release -- all                 # steady, hot, burst, faults at full length
dotnet run --project src/Spike.Cli -c Release -- burst --path baseline --conn "Host=...;Username=...;Password=..."
dotnet run --project src/Spike.Cli -c Release -- faults --path own-tables --conn "..." --no-network-faults   # server requires TLS (Azure)
dotnet run --project src/Spike.Cli -c Release -- q8 [--background]   # simulate latency (Q8)
dotnet test                                                         # fast, deterministic tests only (what CI runs)
dotnet test -p:RunLoadTests=true                                    # also the load and timing tests
```

`dotnet test` skips the tests tagged `[Trait("Category", "Load")]` (the Testcontainers workload
runs: `*RunTests`, `*BrokenPathTests` except Marten's, the balance-trigger measurement) and
`[Trait("Category", "Timing")]` (wall-clock bounds: the pacer, the slow-system runner test). Their
outcomes depend on machine load and contention, so they run on demand only, never per PR. The
default filter is set in `Spike.Tests.csproj`; `-p:RunLoadTests=true` (or the environment variable
`RunLoadTests=true`) removes it, and `--filter "Category=Load"` runs only the load tests.

Each run prints a metrics table and the invariant checks, writes JSON to `results/`, and exits 1 if a check fails.
`--seed` reproduces the commands every writer sends and which commands get faults (seeds are
mixed with a stable hash, and fault decisions depend on the command id and the harness attempt
number, not on thread timing or a path's internal retries).

## Layout

| Project | What it holds |
| --- | --- |
| `Spike.Model` | Commands, seed data and the pure posting rules every path shares |
| `Spike.Harness` | `IPostingPath`, the workloads, the paced runner, metrics, fault injection and the network fault proxy, PostgreSQL provisioning, reports |
| `Spike.Paths` | Posting paths. `BaselinePath` is the reference: one READ COMMITTED transaction with row locks. `OwnTables/` is the event-sourced two-phase path (Q1, Q2, Q4, Q5). `MartenStore/` is the same path on Marten (Q1). `SqlChecks` and `LedgerGuards` hold the store checks and ledger triggers |
| `Spike.Simulate` | Q8: the hooks (a trusted validator, the Rust Extism validator from `spikes/plugins`), the CEL policy engine from `spikes/plugins`, and the simulate bench |
| `Spike.Cli` | The load runner |
| `Spike.Tests` | Unit tests, runner tests on an in-memory path, Testcontainers runs of every workload, and deliberately broken paths that each check must catch |

## Workloads

| Name | Definition |
| --- | --- |
| `steady` | 10 writers × 5/s = 50 commands/s, exactly 30,000 commands (10 min at plan rate): 60% sales, 25% purchase, 10% payments, 5% master data |
| `hot` | 20 writers × 5/s shipping 1–5 units of the same 3 items at one location, 5 min. The hot items start with ~75% of the expected demand, so they run out and later shipments are refused (`stock.insufficient`) |
| `burst` | 2,000 sales invoices in one series from 10 unpaced writers, while shipments (4 × 10/s) and cost adjustment (10/s, revaluing at a changed unit cost) contend for the same 3 items and rate imports run every 2 s |
| `faults` | Steady mix for 2 min through the network fault proxy. 5% of invoice transactions fail after the number is drawn (real connection drop, constraint violation, backend kill) and are resubmitted once; 1% of commits succeed but lose their reply, and the resubmit must find them |
| `smoke` | 2 writers × 5/s for 5 s, for tests |
| `costing` | The `hot` shipments (20 × 5/s, 3 items, one location, 5 min) interleaved with receipts of the same items at ±20% of their seed cost (3 × 2/s, 10–80 units), so FIFO has many layers. Receipts cover ~90% of demand, the opening stock (10 units per second of duration) the rest on average, so items run out at times. Needs a costing path |
| `costing-burst` | 10,000 shipments of the 3 hot items at one location from 10 unpaced writers, while receipts arrive at 40/s; the opening stock covers 80% of demand, so shipments go on into receipt layers. Measures how far the costing worker falls behind and how long it takes to catch up. Needs a costing path |
| `costing-backlog` | 50,000 shipments of one item at one location from 10 unpaced writers plus receipts at 40/s (opening stock 60% of demand), for `own-tables-costing-hotlock-worker-after-load`: the worker starts only when the load stops, so the catch-up time is the time to cost 50,000 movements of one item and location (design doc target: under a minute) |

`all` runs `steady`, `hot`, `burst` and `faults`; the costing workloads run on their own.

**Pacing.** Paced writers are staggered (writer w of W starts at w / (W × rate)), so 50/s
arrives as one command every 20 ms, not bursts. A paced stream sends exactly rate × duration
commands, however long that takes: a system that falls behind runs longer and the report shows
planned vs issued. The pacer asks Windows for 1 ms timer resolution and yields for the last 2 ms,
and the report shows its accuracy as *send lateness*. Windows 11 ignores the timer request from a
process without a visible window, so the pacer first opts the process out of timer-resolution
power throttling; without that, headless runs sent 5–15 ms late and paced commands bunched up.

**Latency.** *Service* latency runs from sending a command's first attempt to its final reply
(resubmits included). *Incl. queueing* starts at the intended send time instead whenever the
writer was late because its previous command overran — that is backlog. Timer slop is in neither.
*All attempts* covers every attempt whatever its outcome, so failures and give-ups are not hidden.

**Lock waits.** The harness samples `pg_stat_activity` every 20 ms for sessions waiting on a lock,
the same way for every path. Paths also report the *hot-row statement time*: wall time of the
statement that writes the contended stock row, including any wait for its lock (an upper bound).

## Outcomes and resubmits

A path answers each attempt with Committed, Duplicate (already committed under this command id),
Failed (definitely not committed) or Unknown (the connection broke, or the server ended the
session, while COMMIT was in flight — e.g. a failover).
The harness resubmits Unknown outcomes always, and injected pre-commit failures once in the
`faults` workload. A command still Unknown at the end is resolved from the store by the checks:
committed if its command was logged, and then it must have exactly one commit's effects.

The fault workload routes path connections through `NetworkFaultProxy`, an in-process TCP proxy
that finds each connection by backend pid and can reset it (RST both ways) or let one request
through and drop the reply. It needs plaintext connections, so it does not work against a server
that requires TLS (e.g. Azure); without the proxy only constraint-violation and backend-kill
faults are injected.

## Checks after every run

From the harness, the same for every path:

- only the error codes the workload can produce occurred
- every stream committed at least its minimum share of planned commands (99%; hot 60%, faults 95%)
- `faults`: no attempt right after an injected pre-commit fault found the command committed; every attempt right after a lost reply did

From the store (`SqlChecks`), against what the harness sent:

- every journal entry sums to zero; no entry without lines
- each series gapless (uniqueness is also a UNIQUE constraint)
- committed commands stored exactly once
- each committed command posted exactly its journal entries: invoices, payments and shipments one, numbered in their series where they have one; cost adjustment zero or one; master data and rate imports none (catches double and lost postings)
- failed commands, and first attempts that hit an injected fault, left no trace
- stock quantity = opening − committed shipments + committed receipts; shipments refused only when stock was short (judged only where nothing was received, from the final stock, so this sees refusals the final stock would still have covered — not every wrong refusal)
- item unit cost = the last committed cost adjustment's; stock valued at that cost within half a cent per shipment (catches a shipment valued at a cost replaced while it ran, which the inventory account check cannot see; left out for the costing paths, which value stock at FIFO layers and check that themselves)
- party versions = 1 + committed renames
- stock never negative (also a CHECK constraint); inventory account = stock value (for the costing paths: value on hand)
- goods received not invoiced = committed receipts at their purchase cost

The `faults` workload sends the steady mix, so it does not exercise the stock and costing checks
under fault injection; `hot` and `burst` do, without faults.

`BrokenPathTests` proves each of these fails on a path broken in that one way.

## Paths

| `--path` | What it is |
| --- | --- |
| `baseline` | One READ COMMITTED transaction per command with row locks, no events |
| `own-tables` | Event store, outbox and projections on plain tables. Phase 1 decides on a REPEATABLE READ snapshot and keeps the rows it read; phase 2 takes advisory locks per stream in key order, re-reads and compares those rows (exchange rates by value), draws the number and commits; a changed row reruns the command. A subscriber delivers below the `pg_snapshot_xmin` high-water mark and rebuilds the projections from the events |
| `own-tables-hotlock` | `own-tables` plus the plan's fallback: a command touching a stream that conflicted in the last 10 s takes its locks before reading |
| `marten` | The `own-tables` model on Marten 9: events in Marten streams, inline self-aggregating documents as the validation projections, the same handlers and read-set check. The posting transaction is ours and handed to the Marten session; ledger, numbers, outbox and command log stay plain tables in it. A Marten subscription run by the async daemon (polling 10 ms) is the subscriber |

The own-tables path adds these checks: the subscriber saw every event exactly once, each stream in
version order and each series in number order; replaying the events rebuilds the projections and the
ledger; every command appended its events; one outbox row per sales invoice; ledger tables refuse
UPDATE, DELETE and TRUNCATE; unbalanced and empty entries are refused at commit. An always-passing
`Info` check reports read-set conflicts by row kind and phase 1 / phase 2 times.
Results: [`docs/spikes/results/q1-q2-q4-q5-own-tables.md`](../../docs/spikes/results/q1-q2-q4-q5-own-tables.md).

The Marten path runs the same checks. Stock, items, parties and rates are Marten documents there, so
views with the shared table names (and `event` over `mt_events`) let `SqlChecks` and the own-tables
checks run unchanged; the subscriber replays from the first seed event. It adds tests that phase 2 is
two round trips on our connection with one COMMIT (ours), that Marten's writes roll back when our
COMMIT is refused, and how the daemon treats a late commit and a rolled-back append.
Results: [`docs/spikes/results/q1-marten.md`](../../docs/spikes/results/q1-marten.md).

### Costing paths (Q3, `Spike.Paths/Costing/`)

The own-tables executor with FIFO costing: receipts (`PostReceipt`) create cost layers at their
purchase cost, shipments consume them, and stock is valued at the open layers. They run every
workload except `burst` (its cost adjustment at a set unit cost is not a FIFO concept).

| `--path` | What it is |
| --- | --- |
| `own-tables-costing` | **The costing split.** A shipment posts its quantity at a provisional cost (the stock row's moving average) under the item/location lock. A costing worker, polling every 100 ms during the run, sends one `ApplyCost` per item and location with cost pending (stock stream version past the costed version): it assigns FIFO layers, records what each shipment took (append-only), and posts the difference to COGS on the movement's date (or the first open period). It writes only costing rows, so it never takes the stock lock |
| `own-tables-costing-rowlock` | The split, but the worker also moves the stock row's value by each adjustment, under the stock lock |
| `own-tables-fifo-inline` | No split: a shipment consumes FIFO layers and posts their actual cost when it posts |
| `…-hotlock` | `own-tables-costing-hotlock`, `own-tables-fifo-inline-hotlock`: with the lock-first fallback, for unpaced bursts on hot rows |
| `own-tables-costing-hotlock-worker-after-load` | The worker starts only when the load stops (for `costing-backlog`) |

Periods are seeded (September closed, October to December open). Shipments and receipts read the
periods under a shared lock and are refused in a closed one; `ClosePeriod` takes it exclusively and
is refused while any cost is pending.

Their checks, after waiting for the worker to catch up: cost pending cleared; inventory account =
value on hand = value of the open FIFO layers, per item and location too; layers consumed = shipped
quantity, oldest layer first, never more than a layer held (replayed from the stored consumptions,
not by the engine); recosting every movement from the events in one pass gives the same takes and
layers to the cent; replaying the costing events rebuilds the layers and the cost state; and running cost adjustment again (every batch resent, the same movements in
other batches, a fresh worker pass, the harness's inventory commands resent) changes nothing. The
shared checks run too, with receipts counted. `CostingBrokenPathTests` proves each costing check
fails on a variant broken in that way. Results: [`docs/spikes/results/q3-costing-split.md`](../../docs/spikes/results/q3-costing-split.md).

## Q8, simulate

`q8` simulates one 3-line sales invoice at a time on the own-tables executor: phase 1 (the handler's
rows plus the customer the plugin reads), a trusted validator, the Rust validator plugin on a fresh
Extism instance (WASI off, default limits) reading through the snapshot, the CEL policy, the handler,
phase 2 with locks, number and writes, then `SET CONSTRAINTS ALL IMMEDIATE` and ROLLBACK. Each
simulate is followed by a commit of the same command, and the bench checks the commit posted what
the simulate predicted (a hash of every line and event, and the number). 100 more simulates are
never committed and must leave no row and give their number back. `--background` runs the steady
mix (50 commands/s) into the same database meanwhile. Results:
[`docs/spikes/kernel-spike-results.md`](../../docs/spikes/kernel-spike-results.md).

## Adding a path

Implement `IPostingPath` in `Spike.Paths` (its doc comment states the contract: idempotency,
outcomes, fault points, metrics), register it in `Spike.Cli/Program.cs`, and add a test class
like `BaselineRunTests`. Table-based paths reuse `SharedSchema` and `SqlChecks`.
