# Kernel spike — results

Issue #22 closes the kernel spike. Plan: [`kernel-spike.md`](kernel-spike.md). Detailed results per
question: [own tables, Q1/Q2/Q4/Q5](results/q1-q2-q4-q5-own-tables.md) (#17),
[Marten, Q1](results/q1-marten.md) (#18), [costing split, Q3](results/q3-costing-split.md) (#19),
[Extism and policy language, Q6/Q7](results/q6-q7-extism-policy.md) (#20),
[custom-field overlay](results/custom-field-overlay.md) (#21). Text changes for the design doc:
[`design-doc-updates.md`](design-doc-updates.md).

## Summary

- **Every target in the plan is met, locally and on Azure Database for PostgreSQL** (General
  Purpose D2ds_v5, PostgreSQL 17, Sweden Central, the planned production SKU), on every workload
  and every path run there (baseline, own tables, own tables with lock-first; Marten ran locally
  only). Every invariant check passed on every run.
- **Q8, simulate latency:** one 3-line sales invoice through a trusted validator, the Rust validator
  plugin on a fresh Extism instance, the CEL policy and the own-tables posting path, then rolled
  back: **p95 3.7–6.8 ms on Azure** (5.3–7.9 ms with 50 commands/s posting into the same database,
  two passes) and 4.1 ms locally, against 100 ms. Each simulate was followed by a commit of the same
  command, and the commit always did what the simulate predicted (checked line by line and event by
  event locally and in the second Azure pass; by counts in the first).
- **On Azure, steady-state latency is close to the laptop's; what grows is the time a commit
  takes.** Steady p95 is 4.6 ms on own tables (3.2–3.7 ms locally). A commit holds its locks about
  3.4 ms instead of 2 ms, so one invoice series tops out at 249–285 invoices/s instead of 576–701,
  hot-row bursts run at 535–561 shipments/s instead of 983–1,363, and the costing worker clears a
  57,000-movement backlog in 3.9–4.1 s instead of 2.0 s. All of these stay far inside their limits.
- **0 skipped or duplicated events** in 359,103 events delivered on Azure (19 runs), on top of
  about 186,000 locally.
- **Every question is decided** (table below). Villem made three of the decisions: Q1 own tables,
  WASI-off plugins with a fresh instance per command, and the commit-order wording. The rest follow
  the plan's decision rules or are logged in #194 or #22, except two recommendations from this issue
  that need Villem (see *For Villem*).
- **Azure cost:** about US$0.63 at list prices (the server ran about 1.4 hours, the VM about 1.5).
  Every spike resource is deleted.

## Decisions

| Question | Decision | Decided by | Evidence |
| --- | --- | --- | --- |
| **Q1.** Event store: own tables or Marten | **Own PostgreSQL tables.** Events, projections, journal, outbox, command log and number in one transaction we own | **Villem**, 5 Nov (#22 comment). Marten also met every target but needed workarounds, was not less code (about 680 vs 600 lines) and was 20–30% slower per series under contention; the plan's tie-break assumed less code to trust, which did not hold | #17, #18 |
| **Q2.** Two-phase execution | **Keep it**: phase 1 on a snapshot with a row-by-row read set (read-mostly data by value used), phase 2 with advisory locks before the first write, a recheck and a rerun on conflict. **Lock-first for hot streams is on by default** | Plan rule (hot-item reruns under 5%: met, 0.003–0.54% paced). Lock-first default: Claude, #194 item 12, because optimistic reruns cascaded to 17–29% on hot rows under stalls and bursts, lock-first held 0.1–0.4%. Keeping the shared lock on the exchange rate a command used (a command reruns if its rate changes before commit): orchestrator, #22 comment | #17, #19, Azure runs below |
| **Q3.** Provisional cost at posting, actual cost afterwards | **Confirmed**, with two rules: the costing worker never writes the rows postings lock (value on hand = provisional value + costing adjustments = open layers), and adjustments post grouped by dimension set and party per item/location batch | Plan rule (confirms the split); the two rules: Claude, #194 items 10–11 | #19 |
| **Q4.** Gapless invoice numbers | **Confirmed**: drawn in phase 2 under the series lock, which is taken before the first write. 0 gaps, 0 duplicates after failure injection. One series tops out at about 600 invoices/s locally (249–285 invoices/s on Azure); series per writer is the answer if a tenant ever needs more | Plan rule | #17, Azure burst below |
| **Q5.** Balanced entry at commit | **Confirmed**: a deferred constraint trigger refuses unbalanced and empty entries and closes the entry; append-only triggers on ledger and event tables. 0.07 ms per 5-line commit | Plan rule | #17 |
| **Q6.** Extism from .NET | **Extism stays.** Fuel, memory, timeout and cancellation enforced; every failure typed. **WASI off; Rust-class plugins only in release 1; a fresh instance per command**; TypeScript after a deterministic WASI layer (#179) | Plan rule (p95 per call under 1 ms: Rust 20–26 µs reused, 134–228 µs fresh). WASI off and Rust-only: **Villem**, 5 Nov (#174); fresh instance per command: Villem's 5 Nov decisions as relayed in the #22 comment | #20, Q8 |
| **Q7.** Policy conditions | **CEL** (Cel.NET 2.3.1, Apache-2.0, pinned behind our interface), type-checked against the generated schemas when a policy is saved | Plan rule applied (the only type-checkable option; JsonLogic lets a misspelt field silently never fire), recorded by Claude in #20 | #20 |
| **Q8.** Simulate latency | **The 100 ms budget stands**, and re-simulating when the user leaves a field is cheap | Plan rule; Claude | This issue |
| Commit-order invariant | **"Every event exactly once; per stream, series and setting in commit order"** | **Villem**, 5 Nov (#177; CLAUDE.md in #180) | #17 |

## Every target, locally and on Azure

Local: Windows 11 laptop, PostgreSQL 17 in Docker, client and server on one machine (round trip
0.2–0.4 ms), numbers from #17–#20 unless marked. Azure: the setup below. Latencies in ms.

| Measure | Target | Local | Azure | |
| --- | --- | --- | --- | --- |
| Steady p95 commit latency | under 150 ms | own tables 3.2–3.7 (baseline 3.9–5.5) | own tables 4.6, with lock-first 4.4 (baseline 5.1) | met |
| Steady throughput | 50 commands/s, no growing backlog | 50.0/s in every 30 s bucket | 49.9–50.0/s in every 30 s bucket, no queueing | met |
| Hot-item retry rate | under 5% | 0.003–0.54% (lock-first 0.02%); costing workload 0.10%, under machine stalls up to 17% optimistic, 0.3–0.4% lock-first | 0.46% (lock-first 0.17%); costing workload 2.63% optimistic, 0.31% lock-first; costing burst 0.18–0.21% lock-first | met |
| Subscriber correctness | 0 skipped or duplicated | 0 of about 186,000 (#17, #18), plus every #19 run | 0 of 359,103 in 19 runs | met |
| Invoice numbers after failure injection | 0 gaps, 0 duplicates | 0 / 0 (drops, constraint, kill, lost replies) | 0 / 0 (constraint and kill only, see Faults) | met |
| Simulate one document | under 100 ms p95 | 4.1 (4.1 with load) | 3.7–6.8 (5.3–7.9 with load) | met |
| Extism call overhead | under 1 ms p95 | Rust 20–26 µs per call on a reused instance, 134–228 µs on a fresh one (#20) | Not measured alone. The whole plugin step in Q8 (serialise 1.1 KB, fresh instance, call, host read, parse) is 0.45–1.12 ms p95 | met on the local per-call measurement; Azure has only the whole step |
| Cost adjustment backlog (design doc) | 50,000 movements of one item and location in under a minute | 1.9–2.0 s | 3.9–4.1 s | met |
| Balanced-entry check overhead | measure | 0.07 ms per 5-line commit | not measured separately | – |

## Azure run

### Setup

| Item | Value |
| --- | --- |
| Database | Azure Database for PostgreSQL Flexible Server, PostgreSQL 17, General Purpose **Standard_D2ds_v5** (2 vCores, 8 GiB), 128 GiB Premium SSD (P10, 500 IOPS; the 32 GiB minimum is P4 with 120 IOPS, too few for commit-heavy load, and production storage is not decided yet), zone 1, no high availability, default server parameters, TLS required |
| Load generator | Linux VM Standard_D4s_v6 (4 vCPUs, 16 GiB), Ubuntu 24.04, zone 1, same VNet. D4s_v5 had no quota in the sponsorship subscription (0 cores), so the v6 size of the same class was used |
| Network | VNet `vnet-spike22`, PostgreSQL with private access (delegated subnet, private DNS zone), no public endpoint; SSH to the VM from one IP only. With a pre-created private DNS zone the CLI did not link the zone to the VNet, so the server name did not resolve until the link was added by hand; the production Bicep must create the link |
| Software | The spike CLI published self-contained for linux-x64 (.NET 10, Npgsql 10.0.3), seed 42, the same commands as locally |
| Runs | Sequential, one database per run. Paths alternate within each workload (baseline, own-tables, own-tables-hotlock), so they share whatever the server was doing |
| Password | Generated in memory, written only to a 0600 file on the VM (deleted with it); never in the repo or a local file |
| Tags | Every resource `purpose=spike-22` |

**Faults on Azure.** Azure requires TLS, and the fault workload's TCP proxy needs plaintext to cut a
connection or drop a commit reply. The Azure fault runs therefore use `--no-network-faults`: 5% of
invoice transactions still fail after the number is drawn, by **constraint violation and backend
kill only**. Connection drops and lost commit replies were tested locally only (#17); the check
"lost commit replies resolved as duplicates" passes on Azure with nothing to resolve, so it is not
evidence there.

Every check passed on every Azure run (29 measured runs). One `costing-backlog` run first failed to
start because the harness truncated its database name; it was fixed and rerun. Latencies in ms, committed commands, service
time.

**Steady** (30,000 commands, 50/s, 10 min):

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| p50 / p95 / p99 / max | 3.2 / 5.1 / 8.9 / 113 | 3.3 / **4.6** / 6.9 / 210 | 3.2 / 4.4 / 6.7 / 289 |
| Reruns | 0 | 0 | 0 |
| Lock hold p50 / p95 | – | 3.1 / 4.3 | – |
| Subscriber lag p95 | – | 12.0 | 11.9 |

**Hot items** (30,000 shipments on 3 items, 5 min; 22,470 committed, 7,530 refused for stock in
every path):

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| p50 / p95 / p99 | 3.1 / 4.5 / 7.1 | 3.6 / 5.7 / 12.2 | 3.4 / 5.0 / 8.3 |
| Commands with a rerun | 0 | **138 (0.46%)** | 52 (0.17%), 8,784 run lock-first |
| Sessions waiting on a lock, max | 8 | 13 | 10 |

Reruns are higher than locally (0.003–0.54%): the window between phase 1 and phase 2 is longer.

**Month-end burst** (2,000 invoices in one series from 10 unpaced writers, with shipments, cost
adjustment and rate imports; 3 runs):

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Invoices/s | 338 / 372 / 359 | 284 / 285 / 266 | 279 / 284 / 249 |
| Invoice p95 | 82.0 / 70.5 / 77.8 | **50.5 / 42.8 / 48.6** | 46.0 / 44.7 / 78.0 |
| Commands with a rerun | 0 | 1.3–1.7% | 0.4–0.5% |
| Lock wait p50 / lock hold p50 | – | 28–30 / 3.3–3.6 | 28–29 / 3.4–3.6 |
| SI gapless 1..2000 / delivered in number order | yes / – | yes / yes | yes / yes |

Locally the same burst ran at 576–701 invoices/s with a p95 of 16–20 ms. The series lock is held for
about 3.4 ms instead of 2 ms, because a commit on Azure storage takes longer, so one series manages
about half the throughput. The baseline draws its number late and holds the lock for less time, so it
is faster per series but its tail is longer, as locally.

**Failure injection** (steady mix, 2 min; 5% of invoice transactions fail after the number is drawn):

| | baseline | own-tables | own-tables-hotlock |
| --- | --- | --- | --- |
| Faults: constraint / backend kill | 136 / 139 | 136 / 139 | 136 / 139 |
| Committed (13 failed twice by design) | 5,987 | 5,987 | 5,987 |
| p50 / p95 / p99 | 3.1 / 40.3 / 62.2 | 3.5 / 69.2 / 148 | 3.5 / 65.1 / 127 |
| PI and SI gapless, no duplicates | yes | yes | yes |
| Subscriber exactly once, in order | – | 5,987 / 5,987 | 5,987 / 5,987 |

The p95 is much higher than locally (5.3 ms). The likely cause is the backend kills: each forces a
new connection, which on Azure is a TLS and SCRAM handshake of tens of milliseconds, and 2.3% of
commands carry one. Why own tables shows a higher p95 than the baseline under the same faults was not
investigated.

**Costing** (own-tables-costing, Q3 split; worker polls every 100 ms):

| | costing, optimistic | costing, lock-first | costing-burst, lock-first (3 runs) | costing-backlog (2 runs) |
| --- | --- | --- | --- | --- |
| Shipments committed / refused | 29,418 / 582 | 29,419 / 581 | 10,000 / 0 each | 50,000 / 0 each |
| Shipments/s | 98 (paced) | 98 (paced) | 551 / 535 / 561 | 275 / 267 (worker held back) |
| Commands with a rerun | 2.63%, no give-ups | 0.31% | 0.18–0.21% | 0.35% |
| Shipment p50 / p95 / p99 | 3.7 / 7.4 / 21.4 | 3.3 / 6.1 / 9.6 | p95 37.7–39.7 | p95 44–50 |
| Shipment lock wait p95 / hold p50 | 0.2 / 2.9 | 0.1 / 3.1 | 32–34 / 4.3–4.5 | 40–45 / 3.2 |
| Worker lag p95; cost pending cleared after the load | 117 ms; 110 ms | –; 110 ms | 132–135 ms; 23–108 ms | **57,264 and 57,492 movements costed in 4.1 and 3.9 s** |
| Costing invariants (value on hand = layers, FIFO order, replay to the cent, adjust twice changes nothing) | pass | pass | pass | pass |

Locally the costing burst ran at 983–1,363 shipments/s and the backlog took 1.9–2.0 s. On Azure the
optimistic costing run reran 2.63% of its commands and none gave up. The lock-first default keeps it
at 0.17–0.35%, as locally.

### Cost

| Resource | Ran | List price (Sweden Central) | Cost |
| --- | --- | --- | --- |
| PostgreSQL Flexible Server, D2ds_v5, 2 vCores | 16:38–18:02 UTC, about 1.4 h | US$0.094 per vCore-hour | about US$0.26 |
| PostgreSQL storage, 128 GiB | same | US$0.14 per GB-month | about US$0.03 |
| VM D4s_v6, 64 GiB Standard SSD, public IP | 16:35–18:00 UTC, about 1.5 h | US$0.21 per hour + disk and IP | about US$0.33 |
| VNet, private DNS zone, NSG | same | free or a few cents a month | under US$0.01 |
| **Total** | | | **about US$0.63** |

Prices are from the Azure retail price API, pay-as-you-go, before any sponsorship credit; the
estimate in the brief was $2–5. All 9 spike resources (VM, OS disk, NIC, public IP, NSG, VNet with its
two subnets, PostgreSQL server, private DNS zone and its VNet link) were deleted at 18:04 UTC;
`az resource list --tag purpose=spike-22` returns an empty list, and `rg-newdayerp-dev` holds only
its four original resources. The Key Vault was not used: the signed-in account has no data-plane role
on it, and granting one is a security choice, so the password stayed in memory and on the VM.

## Q8 — simulate one sales invoice

**What runs.** `SimulateAsync` on the own-tables executor (`spikes/kernel/src/Spike.Simulate/`):

1. Phase 1 reads the snapshot: the handler's rows plus the rows the hooks declare (here the
   customer, which the plugin reads).
2. Hooks, in order: a trusted .NET validator; the **Rust validator plugin** (`validator_rust.wasm`
   from #20) on a **fresh Extism instance**, WASI off, default limits (50 M fuel, 2 s, 16 MiB), with
   about 1.1 KB of JSON in; its `read_party` host function serves the customer from the snapshot, so
   the plugin's read is in the command's read set.
3. The **CEL policy engine** from #20, with two policies type-checked against a schema generated from
   the command record: "agent-submitted sales invoice over €5,000 needs the Sales lead" and the
   design doc's suggest-only default. About 28% of the invoices come back as require-approval.
4. The handler, then phase 2 exactly as for a commit: advisory locks, command-id claim, reads again,
   number draw, projection rows, journal entry, events, outbox.
5. `SET CONSTRAINTS ALL IMMEDIATE`, so the deferred balance check runs as at COMMIT, then ROLLBACK.

Each measured simulate is followed by a commit of the same command through the same stages. The
bench checks that the commit did what the simulate predicted: the same outcome, a hash of every
journal line and event, and the same number (without background load; under load, never a lower
one, since a posting may take the number in between). It also checks that 100 simulates that are
never committed leave no row and give their number back, and that the series stay gapless. A test proves the simulate refuses an
unbalanced entry through the deferred trigger rather than discarding it in the rollback.

**Results** (2,000 measured simulates after 200 warm-up; "with load" adds the steady mix at
50 commands/s into the same database while the simulates run):

p95 per step, in ms. Azure ran twice: the first pass at the start of the suite, with the bench as
first written; the second near the end, with the reviewed bench, right after the first
50,000-movement backlog run. The second pass is slower in every step, including the ones that run
only on the load generator (plugin, policy), so the cause is not only the server; it was not
investigated.

| Step | Local | Local, with load | Azure 1 | Azure 1, with load | Azure 2 | Azure 2, with load |
| --- | --- | --- | --- | --- | --- | --- |
| **Total (p50 / p95)** | 3.2 / **4.1** | 3.2 / **4.1** | 2.5 / **3.7** | 2.8 / **5.3** | 3.2 / **6.8** | 3.6 / **7.9** |
| Phase 1 read (snapshot incl. the customer) | 0.96 | 0.97 | 0.62 | 0.74 | 0.92 | 1.09 |
| Trusted validator | 0.002 | 0.002 | 0.003 | 0.003 | 0.004 | 0.005 |
| Plugin: fresh instance, 1.1 KB in, one host read | 0.45 | 0.46 | 0.51 | 0.45 | 1.04 | 1.12 |
| Policy: 2 CEL conditions | 0.05 | 0.06 | 0.10 | 0.08 | 0.15 | 0.14 |
| Hooks + policy + handler | 0.51 | 0.52 | 0.61 | 0.54 | 1.17 | 1.25 |
| Phase 2: locks, claim, reads, number | 0.87 | 0.93 | 0.75 | **2.86** | 1.20 | **3.11** |
| Writes | 1.08 | 1.04 | 1.15 | 1.23 | 1.56 | 1.65 |
| Deferred checks + rollback | 1.04 | 0.97 | 0.61 | 0.64 | 1.27 | 1.24 |
| Commit of the same command (p95) | 3.7 | 3.7 | 5.4 | 6.5 | 8.0 | 9.0 |

Local figures are from the reviewed bench. A first local pass (before the review, with the plugin
libraries accidentally built in Debug) gave 4.8 ms p95, and 8.0 ms with load.

The parts do not add up to the total: the total also includes opening a pooled connection and any
rerun. The plugin call (instantiate, 1.1 KB in, one host read, validate) costs about 0.3–0.5 ms, the
policy 0.03–0.1 ms; the rest is three round trips and the rollback.

All checks passed on every run. Locally and in Azure pass 2: 0 of 2,200 simulates differed from
their commit (hashed lines and events, number), 0 rows left by 100 simulate-only commands, numbers
given back. Azure pass 1 ran the bench as first written, which compared the outcome and the counts of
lines and events, and the number only without load; 0 of 2,200 differed there too.

## Surprises

1. **The `pg_snapshot_xmin` high-water mark gives commit order only if every transaction takes its
   locks before its first write** (#17). Row locks assign a transaction id; advisory locks do not.
   The posting path takes advisory locks and asserts on every command that it has no transaction id
   yet. This also led to Villem's rewording of the commit-order invariant (#177).
2. **Marten qualified by the letter of the plan's rule but lost on its premise** (#18): it was not
   less code to trust, it needed workarounds to share our transaction, and a failed COMMIT stalls
   every subscriber for 3 s.
3. **Simulate on exactly the commit path takes the series lock.** The spike's simulate draws the
   number like a commit does, so it holds the series lock for two round trips and the rollback. On
   Azure under load that was the one step where a simulate waited for postings (phase 2 p95 0.75 ms
   alone, 2.9 ms with 50 commands/s), and it can delay those postings in turn. The design doc already
   says simulate shows the number only as a hint. Reading it without the lock would be the one step
   where simulate leaves the commit path, so it is a question for Villem (see *For Villem*).
4. **Optimistic reruns cascade on hot rows when the machine stalls** (#19): up to 17% of commands on
   paced hot load and 29% in an unpaced burst, some giving up after 100 reruns. Lock-first for
   recently conflicting streams held 0.1–0.4%. Now the default.
5. **Windows 11 ignores a 1 ms timer request from a headless process** (#19), so paced load was up to
   15 ms late until the harness opted out of timer throttling. Linux (the Azure load generator) does
   not need this.
6. **Extism: JS plugins need WASI** and so read the real clock; a reused instance keeps state between
   calls; errors are text only; the NuGet runtime lags upstream by 28 versions (#20).
7. **CEL.NET parses `5000.0` in the current culture** (a parse error on an Estonian machine), and CEL
   has no decimal type (#20).
8. **JsonSchema.Net and JsonLogic 6.x ship binaries under a maintenance-fee EULA** (#20, #21); we use
   the .NET 10 schema exporter and stayed off them.
9. **On Azure, latency barely moved, but a commit takes longer.** Steady p95 went from 3.2–3.7 ms
   to 4.6 ms. Lock hold went from about 2 ms to 3.4 ms, which halves single-series and hot-row burst
   throughput. Reruns on hot rows rose from 0.003–0.54% to 0.46%, and to 2.63% on the costing
   workload, because the window between the phases is longer. Lock-first keeps them at 0.17–0.35%.
10. **A harness bug truncated long database names** so that the unique suffix was cut off; the second
    `costing-backlog` run on Azure collided with the first. Fixed and rerun.

## Open risks

| Risk | Why it matters | Mitigation or owner |
| --- | --- | --- |
| Server-wide high-water mark | One long or idle-in-transaction session on a server holds back every tenant's subscribers on it | `idle_in_transaction_session_timeout`, statement timeouts for reporting, lag alerts (#24 follow-up, design doc update 2) |
| Single-series throughput | One series serialises its invoices: about 600/s locally, 249–285 invoices/s on Azure | Ample at 50× SMB peak (about 1/s). Series per writer, or folding the writes into the first round trip, if ever needed |
| Cel.NET has one maintainer | The policy language rests on it | Pinned, behind `IConditionLanguage`, Apache-2.0 so forkable; run the cel-spec conformance suite in CI (#32) |
| Extism .NET SDK and runtime lag | Upstream runtime 1.41 vs NuGet 1.13; text-only errors; no fuel-used API | Package the native runtime ourselves if needed (BSD-3); ask upstream for structured errors (#35) |
| Fresh plugin instances do not scale across threads | Instantiation is serialised inside the runtime (about 8,000/s on 16 threads, #20) | Fine for one plugin per command at our volumes; measure with real plugin counts (#35) |
| Plugin host lock | `PluginHost` serialises calls per host; Q8 measured latency with one caller, not plugin throughput under concurrency | One host per plugin per worker, or a pool, in #35 |
| Costing corrections not built | Backdated receipts, landed cost and price differences need recosting from an earlier point | Append-only consumptions and the one-pass replay make it possible; #141 |
| Read sets that see new rows | A command reading "all stock rows of an item" would not see a location added later | Range reads in the kernel's read set (#25 follow-up) |
| Azure: one run, one load generator | Each Azure workload ran once (bursts three times); no long soak, no HA, no failover | Nightly load tests on Azure (#53) |
| Network faults on Azure | Connection drops and lost replies were only tested against local Docker | They exercise the client's handling, which does not change with the server; covered locally |

## Follow-ups already filed

| Issue | What |
| --- | --- |
| #179 | Deterministic WASI layer so TypeScript plugins can be accepted |
| #35 | Plugin host on Extism: fresh instance per command, limits, typed errors, packaging the runtime |
| #30 | Simulate: dry-run of commands and plans |
| #32 | Policy engine on CEL, type-checked conditions |
| #141 | Costing: FIFO, average, standard, specific; async adjustment with the worker rules from Q3 |
| #53 | Nightly load tests at month-end volume (the spike harness carries over) |
| #36 | Custom fields without code, from the overlay spike |
| #25 (comment) | Lock-first for hot streams on by default |
| #194 | Decisions log: items 10–13 from the costing spike |

## What carries over

The harness (`Spike.Harness`), its workloads, the store checks, the broken-path tests and the
property tests carry over into the kernel and the nightly load tests (#53). The spike's product
code does not.

## For Villem

1. **Review the design-doc text** in [`design-doc-updates.md`](design-doc-updates.md). It records your
   decisions (Q1, #174, #177) and the ones in #194 and #22. The two items below are marked there as
   pending your answer.
2. **Should simulate read the next invoice number without the series lock?** Design rule 3 says
   simulate and commit run the same code path. On that path a simulate holds the series lock while
   it runs, so under load it waits for postings and can delay them (Azure: phase 2 p95 0.75 ms alone,
   2.9 ms with 50 commands/s). The design doc already says simulate shows the number only as a hint.
   - **Recommendation:** yes. Read the number without the lock and keep every other step on the
     commit path. The number is then a hint that a concurrent posting may take, and the property
     "simulate returns exactly what commit writes" holds for everything except the number, which is
     never lower.
3. **Costing details from the #19 results.** #194 records the worker rule and the grouping of
   adjustments. Three further details come from the #19 write-up and are not yet logged:
   - "cost pending" is derived from stream versions, never written;
   - a batch's command id comes from its version range, and a batch that does not start where
     costing stands is refused;
   - provisional cost is the item and location's moving average.

   They change no behaviour the design doc states.
   - **Recommendation:** adopt them as written in update 5.
