# Kernel spike — Q3: provisional cost at posting, costing worker afterwards

Issue #19. Plan: [`docs/spikes/kernel-spike.md`](../kernel-spike.md) (Q3). Code:
`spikes/kernel/src/Spike.Paths/Costing/` and the FIFO engine in `spikes/kernel/src/Spike.Model/Costing.cs`.
Builds on the own-tables path from #17 ([results](q1-q2-q4-q5-own-tables.md)).

## Summary

- **Recommendation: confirm the costing split.** A shipment records quantity and a provisional
  cost under the short item/location lock, and a costing worker assigns FIFO layers afterwards.
  Add one rule to the design doc: the worker writes only its own rows, never the rows postings
  lock. See *What this means for the costing design*.
- **Lock wait on hot items, with vs without the split.** On the unchanged `hot` workload
  (100 shipments/s on 3 rows), the split's shipment lock wait (p95 0.1 ms) and hold (median 1.9–2.2
  ms) are the same as the #17 own-tables path, across 3 runs. FIFO at posting holds the lock longer
  in every run (median 2.4–2.6 ms). In a burst of 10,000 unpaced shipments the split posted 983–1,363
  shipments/s against 400–866 without it, with about half the lock wait (3 alternating runs each).
- **The worker keeps up.** Cost lag p95 is 105–117 ms, set by its 100 ms poll. Cost pending
  cleared within 0.15 s of every load stopping, including the bursts. A backlog of 50,000+
  movements of one item and location was costed in 1.9–2.0 s (3 runs), against the design doc's
  target of under a minute.
- **Every invariant held on every run:**
  - inventory account = value on hand = open FIFO layers after catch-up;
  - FIFO consumption = shipped quantity, oldest layer first;
  - recosting from the events in one pass gives the same costs to the cent;
  - the costing events rebuild the layers;
  - running cost adjustment again changes nothing;
  - no negative stock;
  - cost pending clears.

  Each check is proven to fail on a deliberately broken variant.
- **Two side findings.**
  1. On hot rows under machine stalls or unpaced bursts, optimistic two-phase reruns cascade: up
     to 17% (paced) and 29% (burst) of commands, with some giving up. The lock-first fallback
     contained it in every run, so it should be on for hot streams. That is a Q2 conclusion.
  2. A harness bug: Windows 11 ignored the 1 ms timer for the headless runner, so paced sends were
     up to 15 ms late until fixed.
- **Caveat.** Half the runs ran while six other agents built and tested on the machine. The
  variants were alternated so they share the noise, and the tables give each run. The noise moves
  the tails; it does not change the ordering above or any check.

## For Villem

1. **Design doc wording (Costing section).** Add that the costing engine never writes the rows
   postings lock, and that value on hand = provisional value + costing adjustments = open layers.
   Proposed text is under *What this means for the costing design*. **Recommendation:** adopt it.
   It refines the split rather than changing the decision, but it is a design doc change, so it is
   yours to approve.
2. **Adjustment entries: one net entry per batch, or one line pair per shipment?** The spike posts
   one entry per item, location and batch, with per-shipment cost kept in the consumption records.
   **Recommendation:** one entry per batch, with the consumptions as the audit trail, unless
   reporting needs COGS per customer or dimension in the journal itself. In that case use per
   shipment: the same cost, more lines.
3. **Disturbed window for #18.** For about 2.5 minutes (16:43:48–16:46:30 local time), my costing
   tests and the start of a hot run overlapped #18's Marten run (see *Setup*). If #18's numbers from
   that window matter, they should be rerun.

## Setup

- Same machine and harness as #17: Windows 11 laptop, Docker Desktop (WSL 2), `postgres:17` from
  Testcontainers with `max_connections=300, shared_buffers=512MB`, .NET 10, Npgsql 10.0.3, Release
  build, seed 42. Client and server on one machine, so a round trip is about 0.2–0.4 ms.
- Load runs held the shared bench lock (`ai_erp-bench.lock`) against the Marten agent (#18), with
  one exception: from 16:43:48 to about 16:46:30 local time my lock script misread #18's live lock
  as stale (it checked the creation time; #18 refreshes the mtime) and ran the costing tests plus
  20 s of a hot run during #18's run. Those runs were stopped and rerun. **#18's numbers from that
  window may be disturbed.**
- **Machine noise.** From about 17:05, six other agents built and tested on the machine while I held
  the lock (CPU at about 88%, 45 `dotnet` processes). The `costing`, `costing-burst` and
  `costing-backlog` runs and the repeat series below ran under that load; the full-length `hot` runs
  did not. Lock waits and latency tails from those runs are inflated; correctness checks and the
  relative comparison between variants run side by side are not affected.
- `dotnet run --project src/Spike.Cli -c Release -- <workload> --path <path>`, full length:
  `hot` and `costing` 5 min each, `costing-burst` about 10 s (3 runs per path, alternating),
  `costing-backlog` twice. Then a repeat series of 2-minute runs that alternates the variants
  (round 1 all variants, round 2 all variants), to show the spread.
- **Harness fix first.** The first runs showed *send lateness* p50 5.6 ms (it was ≤ 0.1 ms p95 in
  #17). Windows 11 ignores `timeBeginPeriod(1)` from a process without a visible window, and the
  runner now ran headless. The paced writers then woke on the 15.6 ms tick, commands bunched up,
  and even `own-tables` on the unchanged `hot` workload reran 10% of its commands (0.003% in #17).
  The pacer now opts the process out of timer-resolution power throttling
  (`SetProcessInformation(ProcessPowerThrottling, IGNORE_TIMER_RESOLUTION)`). After that, send
  lateness p95 is about 0.6 ms. Every number below is with the fix.

### What the costing paths do

FIFO costing on the own-tables executor (same two-phase model, advisory locks before the first
write, subscriber, checks):

- **Receipts** (`PostReceipt`, new) add quantity and their purchase value to the stock row and
  post inventory against goods received not invoiced. Each becomes a cost layer.
- **Shipments** post their quantity and a value, under the item/location stock lock in phase 2.
- **Cost layers** (`cost_layer`) hold each inbound quantity and its value, and what is left.
  What each shipment took from which layer is a settlement in `cost_consumption`, append-only.
  The opening stock is one layer per item and location.
- **Periods** are seeded (September closed, October to December open). Shipments and receipts read
  them under a shared lock and are refused in a closed period. `ClosePeriod` takes the lock
  exclusively and is refused while any cost is pending.

Three variants:

| Path | At posting | Afterwards |
| --- | --- | --- |
| `own-tables-costing` (**the split**) | Provisional cost: the stock row's moving average | The costing worker assigns FIFO layers and posts the difference. It writes only costing rows (`cost_state`, layers, consumptions) and keeps the adjustment to the value on hand in `cost_state`, so it never takes the stock lock |
| `own-tables-costing-rowlock` | Same | Same, but the worker also moves the stock row's value, so it takes the stock lock that shipments take |
| `own-tables-fifo-inline` (**no split**) | FIFO layers consumed in the shipment's own transaction; actual cost posted | Nothing |

**The costing worker** polls every 100 ms. "Cost pending" is not a flag anyone writes: it is an
item/location whose stock stream version is past the version costing has reached
(`cost_pending` view). For each such item and location the worker reads the movements from the
events in stream order and sends one `ApplyCost` command through the same executor:

- one batch per item, location and posting date, at most 1,000 movements;
- the command id is derived from the item, location and version range, so a batch sent twice is a
  duplicate;
- the handler refuses a batch that does not start where costing stands (`cost.stale-batch`), so
  the same movements in other batch boundaries change nothing;
- the adjustment posts on the movement's date if its period is open, otherwise on the first day of
  the first open period;
- the worker needs no high-water mark: a stock row's version commits with the event that bumped it,
  and one stream's versions commit in order under its lock.

The FIFO engine is one pure function (`Fifo.Apply`): open layers and movements in, takes, layer
changes and costs out. A partial take from a layer gets its remaining value × taken / remaining,
rounded to the cent; the take that empties a layer gets exactly what is left. That depends only on
the layer's state, so any split into batches gives the same cents. A property test checks this
over 8 random histories of 400 movements each.

### Workloads

`hot` is unchanged from #17, so `own-tables` and the costing variants run the same commands. Three
workloads are new; the existing ones are unchanged.

| Workload | Definition |
| --- | --- |
| `costing` | The `hot` shipments (20 writers × 5/s on 3 items at one location, 5 min) interleaved with receipts of the same items (3 writers × 2/s, 10–80 units at ±20% of the seed cost). Receipts bring ~90% of demand and the opening stock the rest on average, so items run out at times |
| `costing-burst` | 10,000 shipments of the 3 hot items at one location from 10 unpaced writers, with receipts at 40/s |
| `costing-backlog` | 50,000 shipments of one item at one location from 10 unpaced writers, with receipts at 40/s; the worker starts only when the load stops |

## Results

Latencies are in ms. *Lock wait* is the path's own measure of the shipment's advisory locks: from
request to grant on the server clock. *Hold* is from grant to the commit or rollback decision, so
it includes about one round trip. Worker batches and verification re-sends are counted separately,
not in these numbers (reviewer finding). *Session-s waiting* is the harness's `pg_stat_activity`
sample, the same for every path. *Lag* runs from a movement's event being appended to the commit of
the cost batch that costed it.

### Hot items, unchanged workload — with vs without the split (5 min, 30,000 shipments)

| | `own-tables` (#17 path) | `own-tables-costing` (split) | `-costing-rowlock` | `-fifo-inline` (no split) |
| --- | --- | --- | --- | --- |
| Committed / refused (stock out) | 22,470 / 7,530 | 22,470 / 7,530 | 22,470 / 7,530 | 22,470 / 7,530 |
| Shipment p50 / p95 / p99 | 3.3 / 4.6 / 5.7 | 3.6 / 4.6 / 5.3 | 3.8 / 4.8 / 5.6 | 4.4 / 5.6 / 6.9 |
| Commands with a rerun | 0.03% | 0.10% | 0.05% | 0.04% |
| **Shipment lock wait p50 / p95 / p99 / max** | 0.0 / 0.1 / – / 70.7 | **0.0 / 0.1 / 0.1 / 80.7** | 0.0 / 0.1 / 1.0 / 110.3 | 0.1 / 0.1 / 0.2 / 133.0 |
| **Shipment lock hold p50 / p95 / p99** | 1.9 / 2.7 / – | **2.0 / 2.7 / 3.3** | 2.1 / 2.8 / 3.3 | 2.6 / 3.9 / 13.0 |
| Session-s waiting on a lock | 0.3 | 0.7 | 4.0 | 2.9 |
| Worker: batches, movements per batch | – | 6,285, 3.6 | 6,269, 3.6 | – |
| Worker batch lock wait p95, hold p50 / p95 | – | 0.1, 2.2 / 2.9 | 0.5, 2.2 / 2.9 | – |
| Worker lag p50 / p95 / max | – | 58 / 106 / 164 | 59 / 105 / 144 | – |
| Cost pending when the load stopped; cleared after | – | 0; 4 ms | 0; 3 ms | never pending |

(`own-tables` reports no p99 for lock times: its per-kind statistics predate this issue. The
own-tables run is from the first session at 15:33, the others from 16:51 to 17:07, mostly before
the other agents' load started; the repeat series compares them side by side.)

At 100 shipments/s on 3 rows, the split costs the shipment nothing measurable: lock wait and hold
are the same as `own-tables`. The worker's batches don't touch the stock lock, so they never wait
for shipments or make them wait. When the worker also writes the stock row (`-rowlock`), its
batches queue behind shipments: batch lock wait p95 is 0.5 ms against 0.1 ms, the same in every
repeat. Shipments that used a value the worker changed rerun (46 in this run), and shipments queue
behind the worker (p99 1.0 ms here). The repeat series shows these tails are within the machine
noise at this rate. FIFO at posting holds the lock 0.6 ms longer at the median (in every repeat
too) and 10 ms longer at p99 in this run. It writes the cost state, layers and consumptions inside
the shipment's transaction and reads the open layers in phase 1.

### Costing workload: receipts and shipments interleaved (5 min, under the other agents' load)

| | `own-tables-costing` | `-costing-rowlock` | `-fifo-inline` |
| --- | --- | --- | --- |
| Shipments committed / refused | 29,134 / 712 | 29,418 / 579 | 29,403 / 588 |
| Commands with a rerun | 17.2% | 7.9% | 5.1% |
| Gave up after 100 reruns (`conflict.retries-exhausted`) | 174 | 3 | 11 |
| Shipment p95 / p99 | 381 / 1,570 | 13 / 203 | 13 / 161 |
| Shipment lock wait p50 / p95 / p99 | 17.0 / 50.5 / 117 | 0.1 / 24.2 / 54.1 | 0.1 / 26.9 / 48.6 |
| Shipment lock hold p50 / p95 / p99 | 2.0 / 7.9 / 19.5 | 2.3 / 6.4 / 14.7 | 2.9 / 6.7 / 15.6 |
| Worker lag p95 / max | 117 / 572 | 111 / 428 | – |
| Costing invariants | all pass | all pass | all pass |

All three runs failed the harness check "only expected errors" (and the first also "enough commands
committed") because of the give-ups. Every costing and ledger invariant passed. These runs went
one after another while the machine was at about 88% CPU, so they show how the **optimistic**
two-phase model behaves under machine stalls, not a ranking of the variants. The first run had the
worst stall. As #17 observed, when a stall builds a lock queue, every queued command's snapshot
goes stale and reruns, repeatedly. The repeat series below runs the same workload with and without
the lock-first fallback, alternating.

### Month-end burst for costing: 10,000 unpaced shipments on 3 rows (3 runs each, alternating)

With the lock-first fallback (`-hotlock`), because optimistic commands cannot cope with 10 unpaced
writers on 3 rows. One optimistic run of the split reran 29% of its commands, gave up on one, and
managed 171 shipments/s.

| Run | Split: shipments/s | p95 | lock wait p50 / p95 | hold p50 / p95 | No split: shipments/s | p95 | lock wait p50 / p95 | hold p50 / p95 |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 1 | 1,363 | 14.6 | 3.7 / 12.1 | 2.3 / 3.0 | 866 | 24.7 | 6.3 / 20.3 | 3.1 / 5.7 |
| 2 | 1,196 | 17.2 | 4.2 / 14.3 | 2.6 / 3.6 | 811 | 26.3 | 6.7 / 21.9 | 3.4 / 5.7 |
| 3 | 983 | 21.9 | 5.0 / 17.9 | 2.9 / 5.4 | 400 | 63.9 | 11.8 / 49.4 | 5.6 / 17.2 |

The split is 1.5–2.5× faster on hot rows under a burst because its critical section is shorter. The
worker kept up during the burst: 39–52 movements per batch, lag p95 112–116 ms, 66–99 movements
pending when the load stopped, all costed 24–47 ms later.

### 50,000 movements of one item and location (design doc target: adjusted in under a minute)

`costing-backlog` with the worker held back until the load stopped: 50,000 shipments of one item at
one location, plus receipts at 40/s, so the worker starts with the whole backlog.

| Run | Movements pending at the end | Layers | Costed in | Batch hold p95 |
| --- | --- | --- | --- | --- |
| Opening stock covering all demand | 53,528 | 1 opening + 3,528 receipts, only the opening consumed | 1.9 s | 24.4 ms |
| Opening stock at 60% of demand | 55,230 | 1 opening + 5,230 receipts, ~60,000 units from receipt layers | 2.0 s | 25.7 ms |

That is about 27,000 movements/s with batches of 1,000, **30× inside the target**, under the
other agents' load. Recosting the same 55,230 movements in memory in one pass (the replay check)
takes 82 ms. Writing the consumptions dominates, not the FIFO arithmetic.

### Repeat series: variants alternated, 2 rounds, 2 min each (under the other agents' load)

Each round runs every variant once, one after another, so all of them share whatever the machine
is doing. Values are round 1 / round 2.

**Hot items** (12,000 shipments per run):

| | `own-tables` | split | `-fifo-inline` | `-costing-rowlock` |
| --- | --- | --- | --- | --- |
| Commands with a rerun | 0.11% / 0.14% | 0.31% / 1.32% | 0.56% / 0.17% | 0.14% / 0.18% |
| Shipment p50 | 3.1 / 3.8 | 3.3 / 3.9 | 4.2 / 4.4 | 3.8 / 3.8 |
| Shipment p95 / p99 | 4.5 / 5.7 — 4.8 / 6.4 | 4.1 / 5.8 — 7.1 / 59.5 | 5.7 / 13.2 — 5.2 / 6.2 | 4.8 / 5.9 — 4.8 / 6.4 |
| Shipment lock wait p95 | 0.1 / 0.1 | 0.1 / 0.2 | 0.1 / 0.1 | 0.1 / 0.1 |
| Shipment lock wait p99 | – | 1.3 / 16.2 | 18.5 / 0.1 | 1.3 / 1.3 |
| **Shipment lock hold p50** | **1.8 / 2.1** | **1.9 / 2.2** | **2.4 / 2.5** | **2.2 / 2.2** |
| Shipment lock hold p95 | 2.7 / 2.9 | 2.5 / 5.0 | 3.5 / 3.2 | 2.9 / 2.9 |
| Session-s waiting on a lock | 0.4 / 1.0 | 1.2 / 6.9 | 8.5 / 1.3 | 1.6 / 1.5 |
| Worker lag p95 | – | 105 / 108 | – | 106 / 106 |

**Costing workload** (12,000 shipments and 720 receipts per run):

| | split, lock-first | no split, lock-first | split, optimistic | no split, optimistic |
| --- | --- | --- | --- | --- |
| Commands with a rerun | 0.32% / 0.40% | 0.37% / 0.39% | 1.33% / 2.76% | 2.20% / **12.56%** |
| Shipment p50 | 2.9 / 3.2 | 3.5 / 3.6 | 3.7 / 3.9 | 4.6 / 5.2 |
| Shipment p95 / p99 | 4.9 / 16.8 — 10.5 / 24.0 | 5.1 / 7.6 — 10.7 / 91.3 | 4.6 / 6.6 — 6.9 / 47.6 | 6.0 / 12.2 — 256 / 1,505 |
| **Shipment lock hold p50** | **2.6 / 2.9** | **3.2 / 3.3** | **2.2 / 2.3** | **2.8 / 2.2** |
| Shipment lock hold p95 | 4.2 / 9.6 | 4.2 / 8.9 | 2.8 / 4.9 | 3.7 / 4.9 |
| Worker lag p95; caught up after | 109 / 113; 25 / 109 ms | – | 107 / 108; 92 / 91 ms | – |
| Checks | pass / pass | pass / pass | pass / pass | pass / **fail** (gave up after 100 reruns) |

A third `costing-backlog` run in this series costed 54,409 movements in 2.0 s.

**What survives the noise.**
- The shipment's lock hold at the median orders the same way in every round: `own-tables` ≤ split
  ≤ row-lock < FIFO at posting. The one exception is the optimistic costing run that stormed,
  where many of the holds measured are reruns that found a changed row and rolled back at once.
- Every costing invariant passes on every run.
- The worker's lag (p95 about 105–115 ms, set by its 100 ms poll) and its catch-up after the load
  (under 0.15 s) are steady.
- Lock-first keeps reruns at 0.3–0.4% for both variants.

**What does not survive the noise.** The tails (p99, session-seconds waiting) and the optimistic
rerun rates jump in whichever run a stall lands. For example, the split's round 2 hot p99 was 59.5
and FIFO-inline's round 1 was 13.2; on the costing workload, FIFO-inline's optimistic round 2 hit
12.6% reruns. These numbers do not rank the variants.

## Invariants

Checked after every run, once the worker has caught up, on every costing variant. Every one of
them passed on every run above, including the runs that failed a harness check through give-ups.
Each new check has a deliberately broken variant (`Sabotage` flags) that must fail it, in
`CostingBrokenPathTests`.

| Invariant | How it is checked | Broken variant that fails it |
| --- | --- | --- |
| Inventory account = value of stock on hand, once the worker has caught up | The inventory account, the value on hand (stock rows plus the adjustments kept in the cost state) and the sum of the open FIFO layers are equal, in total and per item and location (quantity too) | Every adjustment one cent off the layers (`AdjustmentCentOff`); the shared "inventory account = stock value" check still passes it |
| FIFO consumption = shipped quantity | The stored consumptions, replayed against the movement events without the costing engine: every shipment took exactly its quantity, only from layers that existed, never more than they held, and never while an older layer had stock left | Newest layer first (`ConsumeNewestFirst`) |
| Replaying costs gives the same result to the cent | Every movement recosted from the events in one pass, from the opening layer, against every stored take and layer | Partial takes valued at a unit cost derived per batch (`BatchUnitCost`): internally consistent, fails only this check |
| Replaying events rebuilds identical state (costing) | Layers and cost state rebuilt from the costing events alone | The event leaves out the takes (`CostEventWithoutTakes`) |
| Running cost adjustment twice changes nothing | After the run: every worker batch re-sent (duplicate), the same movements in other batch boundaries (refused as stale), a fresh worker pass (finds nothing), 500 harness inventory commands re-sent (duplicate); a fingerprint of the ledger, events, layers, consumptions, cost state and stock must not change | No version guard on the cost batch (`NoCostVersionGuard`) |
| Cost pending clears | Pending movements reach zero within 120 s of the load stopping | Worker never costs one item (`WorkerSkipsHotItem`) |
| No negative stock | `CHECK (quantity >= 0)` on stock and on layer remaining quantities; the engine refuses to consume more than the layers hold | Shipments without their stock check (`ShipWithoutStockCheck`): the database refuses the row, nothing negative is stored |
| Goods received not invoiced | The GRNI account = committed receipts at quantity × purchase cost (from the harness's ledger) | Receipts posted one cent high (`ReceiptCentOff`) |
| Period close | Scenario tests: close is refused while cost dated in or before the period is pending, succeeds once the worker has caught up, and afterwards shipments and receipts dated in it are refused; pending cost dated in a later period does not block | – (scenario tests) |
| Adjustment date | Handler tests: an adjustment posts on the movement's date if its period is open, otherwise on the first day of the first open period, and is refused if none is open | – (handler tests) |

The shared checks from #17 also ran on every costing run, with receipts now counted. They cover
balanced and closed entries, append-only ledger tables, exactly-once in-order delivery, replay of
projections and ledger, and events carrying the lines they post. The pure FIFO engine has a
property test: 8 random histories of 400 movements, each split into random batches, give the same
takes, costs and layers as one pass.

Tests: `dotnet test` on the spike solution after merging main (with the Marten path from #18):
128 passed, 0 failed; `dotnet build` 0 warnings. 37 of them are new for Q3: engine and property
tests, handler tests, database scenarios, workload runs on every variant, and the broken variants.

## What this means for the costing design

**Confirm the split**, with three refinements for the design doc's Costing section.

1. **The split is what keeps the hot-item lock short.** On the paced hot workload the difference
   is small: the shipment's median lock hold is 1.9–2.2 ms with the split against 2.4–2.6 ms with
   FIFO at posting, in every run. Under a burst it decides throughput: 1.5–2.5× more shipments per second
   on the same 3 rows, with half the lock wait. FIFO at posting also cannot be the whole answer,
   because backdated receipts, landed costs and invoice price differences change costs after the
   shipment has posted. So the costing engine has to exist anyway, and with the split it is the
   only code that decides actual cost.
2. **The costing worker should not write the rows that postings lock.** Keep the value of stock on
   hand as the stock row's provisional value plus the costing engine's adjustments, the latter in
   the costing engine's own state, so the worker never takes the item/location lock. Inventory =
   value on hand still holds exactly, as the sum of the open FIFO layers. In the `-rowlock`
   variant, where the worker adjusts the stock row's value:
   - its batches wait behind shipments in every run;
   - shipments wait behind its batches;
   - a shipment that used the value reruns when a batch changes it.

   At 100 shipments/s that cost is within the noise, but it buys nothing. It is the kind of
   coupling that grows with load and with more workers (landed cost, revaluation) writing the
   same row. Proposed
   wording: *"Posting records quantity and a provisional cost (the item/location's moving average)
   under a short lock on the item and location. The costing engine assigns actual cost afterwards
   and appends adjustment lines. It writes only its own state (layers, consumptions, its position
   per item and location) and never the rows postings lock. Value on hand = provisional value +
   costing adjustments = the open layers."*
3. **"Cost pending" is derived, not written.** An item and location has cost pending when its
   stock stream version is past the version the costing engine has reached. Postings write
   nothing extra for it, and no flag can get out of step. Month-end close is refused while
   anything dated in or before the period is pending. It reads that under the period lock, which
   every posting into the period holds shared, so nothing can slip in between.

Confirmed as the design doc has them:

- **Adjustments post on the original date if its period is open, otherwise on the first open
  period.** This held, and is tested at handler level.
- **Batching per item and location.** At a 100 ms poll the worker's batches are ~4 movements on
  steady hot load and ~50 in a burst. Movements wait about 0.1 s for their actual cost. A backlog of
  50,000 movements on one item and location takes 2 s, against a 60 s target.
- **Running cost adjustment twice changes nothing.** This needs two guards, both cheap. A batch's
  command id is derived from its item, location and version range, so a repeat is a duplicate. A
  batch is refused unless it starts exactly where costing stands, so other boundaries change nothing.
- **Replaying costs gives the same result to the cent.** This holds because a partial take is
  valued from the layer's remaining value and quantity, and the take that empties a layer gets
  exactly what is left. The cents then do not depend on how the worker batches. Any rounding that
  derives a unit cost per batch breaks it (the `BatchUnitCost` variant).
- **Settlements append-only.** What each shipment took from each layer is append-only. Layers
  keep their quantity and value; their remaining quantity and value is a validation projection,
  rebuilt from the events by a check.

Also learned, for Q2 rather than Q3: on hot rows under machine stalls or unpaced bursts, optimistic
two-phase reruns cascade (up to 17% of commands on the paced costing workload and 29% in an unpaced
burst, some giving up after 100 reruns). The lock-first fallback contained it in every run
(0.1–0.4% reruns, no give-ups). The fallback should be on for hot streams, not optional. #17
reached this conclusion on a quiet machine; this is the same conclusion under realistic machine
noise.

## Risks and what is not covered

- **Azure.** Everything is local Docker. Longer round trips lengthen the lock hold of both variants
  and the worker's batch time; the ratio between them should hold, the absolute numbers will not.
- **One adjustment entry per batch.** The worker posts the batch's net difference as one journal
  entry (COGS against inventory). Per-shipment actual cost is traceable through the consumption
  records, not through journal lines. If reporting needs per-shipment, per-customer or
  per-dimension COGS lines, the entry gets one line pair per shipment. Cost stays the same; the
  entries grow.
- **Only FIFO.** Moving average, standard and specific costing were not built. Moving average and
  standard would post at their final cost at posting (no adjustment needed), unless a later
  correction applies. Specific costing needs the lot/serial on the movement. Cost elements (the
  material, landed cost, overhead split) are not modelled; each layer has one value.
- **Corrections after the fact** (backdated receipts, landed cost, invoice price differences)
  were not built: the worker only costs movements forward from where it stands. Recosting from an
  earlier point means reversing the consumptions from there and costing again. The append-only
  consumptions and the one-pass replay make that possible, but it is not measured.
- **Provisional cost is the moving average of the stock row's provisional value.** It drifts from
  FIFO by however much the worker has not yet applied. That is fine for posting, but margins shown
  before the worker catches up are provisional. The UI should show "cost pending" on them.
- **The worker is one process, 4 items/locations in parallel.** It is not partitioned across
  processes and has no leader election; two workers would race only into refused stale batches,
  not wrong costs. Its lag is bounded by its poll interval (100 ms); a tenant with thousands of
  active items needs the pending scan to be indexed rather than a scan of every stock row.
- **The periods lock is one lock for all periods**, taken shared by every inventory posting and
  every cost batch. Closing waits for every posting in flight (milliseconds here). Closing under
  load was not measured.
- **Machine noise.** Half the runs ran while six other agents built and tested on the machine.
  The repeat series alternates variants so they share the noise; absolute tails from those runs
  overstate what an idle machine shows.
