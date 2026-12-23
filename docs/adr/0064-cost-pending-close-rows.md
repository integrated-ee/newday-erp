# ADR 0064: The period close finds pending cost adjustments by comparing two lists of versions

Status: accepted (issue #771; spec [costing](../specs/costing.md), "Cost pending and the close block"). Date: 2026-12-22.
It builds on ADR 0017 (synchronous projections) and ADR 0023 (rows folded from record saves), and it ends "a pending index
is deferred" of ADR 0032, decision 10.

**Problem.** The hard blocker `cost.pending` walked the directory of every item and location that ever moved and read about
three names of each: the cost stream, the next movement row and the cost inbox. With some 1,600 items and locations that
passes the 5,000 names a plan may touch, and `period.close` is refused `kernel.plan-too-large`, however little is pending.

The answer of ADR 0046, one list of what is open, does not fit here. A posting makes an item and location pending and a cost
batch clears it, so both would write the list, and a command locks every row it writes until it has committed. The design
doc forbids that ([Architecture](../design/architecture.md), "Costing"): the costing engine "writes only its own state (...)
and never the rows postings lock", and "the costing worker never takes a lock a posting takes" is one of its tests that must
always pass. The costing spec asks for the same of this index (open question 8): "maintained without a row that both sides
write".

**Decision.**
- *Postings write what moved last, cost batches write how far they got, and the close compares.* The kernel keeps three
  categories (`CostCloseRows`), 265 rows per company:
  - `inventory.cost-posted/{company}:{bucket}`, 256 rows: the last movement of each item and location, its version and
    posting date. Folded from `stock.movement-posted`.
  - `inventory.cost-reached/{company}:{bucket}`, 8 rows: the last movement costed, its version and date, and the items and
    locations with a forwarding page left. Folded from `cost.applied`. A notice run, a page and a cycle settlement cost no
    movement, so they leave the version alone.
  - `inventory.cost-notified/{company}`, 1 row: the items and locations with an unapplied cost notice, which come without a
    movement. A record projection of `inventory.cost-inbox`, written when an inbox gets its first unapplied notice and when
    its last one is applied. Only costing commands write a stock inbox.

  The bucket is the 64-bit FNV-1a hash of `{item}:{location}`, as in the other close rows. Cost pending stays derived: no
  row says that something is pending.
- *Listed is what moved past its last costed movement, on whatever date, or has a page or a notice.* The close reads nothing of
  the others. Of each listed item and location it first reads one movement, the first past the last one the rows know to be
  costed, and of that only the date. Dates never go back within an item and location, so when that movement is dated after the
  period, and no page or notice is left, nothing there is pending in the period. Of the rest the close reads what it read of
  all before: cost stream, next movement row and, when a notice waits, the inbox. What blocks, from which date, the texts, the
  arguments and the order stay the same. The worker's retry when a period opens finds its work by the same rows.
- *The posted rows are read by the answer they give, not by version.* A posting that commits while a close is decided makes it
  decide again only when it makes an item and location pending, not when it moves one that is pending already. A batch and a
  notice still do, as before.
- *The lists forget at the period close.* `period.closed` takes out the movements dated before the closed period's first day.
  They are costed as long as `cost.pending` works: a period then closes only when nothing dated on or before its last day is
  pending. Nothing enforces that yet (see "Limits of the pruning" below). The event has no last day, so the period's own
  movements stay until the next close. Pages and notices stay until they are worked off. An item and location that was taken
  out comes back with its next movement. So the lists hold what moved since the first day of the last closed period, not the
  catalogue.
- *256 posted rows, so that postings of different items rarely wait for each other* (the decision lead, 22 Dec 2026). A posting
  rewrites the posted row of each item and location it moves and holds it until it has committed. Another posting that needs
  one of these rows waits until then; it is not decided again. With few rows, documents of several lines nearly always share
  one. The odds that two documents that move different items do:

  | Lines in each document | 12 rows | 64 rows | 128 rows | 256 rows |
  |---|---|---|---|---|
  | 1 | 8 % | 2 % | 1 % | 0.4 % |
  | 2 | 29 % | 6 % | 3 % | 2 % |
  | 5 | 88 % | 33 % | 18 % | 9 % |
  | 10 | 99.9 % | 79 % | 54 % | 32 % |

  A posting also gets slower with the entries in a row, and with more rows each has fewer. The price is a close that reads and
  writes 256 rows more, once a month. 12 rows were built first, to stay under the 150 names that MF333 allowed a manufacturing
  close; MF333 now counts the posted rows apart.
- *8 reached rows.* Only cost batches wait for them, and one worker runs those.
- *One short text an entry*, `FILTER:SHOP 3 2026-11-05`: half the size of an object with three members. This form and the
  numbers of rows are how existing databases hold the lists: changing any of them needs a refold.

**Alternatives rejected.**
- *One list of what is pending, written by postings and batches.* Built and measured first: exact, small, nothing to prune.
  But a posting and the batch of an unrelated item in the same row wait for each other, which the design doc rules out. The
  measurements below say how long.
- *The same list, kept by the worker alone.* A posting commits before the worker has seen it, and a close in between would
  miss it.
- *Rows per month.* Nothing to prune, but the names a close reads grow with every open month.
- *A posting that writes only when the item and location was costed.* It would have to read how far costing got, so every batch
  would make postings of its item decide again and wait. State-aware keys (ADR 0045) would also end the read-ahead of the
  projection rows of the two most frequent events (#786).
- *List indexes, or a higher limit.* As in ADR 0046: an index is not in a command's read set, so a posting between the decision
  and the commit of a close would be missed; a limit only postpones the refusal.

**Measured.** PostgreSQL 17 in a container on a laptop (Apple M5, 10 cores). The design doc's target for a commit is 250 ms at
p95 ([Platform](../design/platform.md)).

*How many posted rows.* 12, 128 and 256 rows and no lists at all (the module without the rows and the blocker) were taken in
turn in one process. Every commit was written to disk. The load was 10 to 21, mostly from the measurement itself.

Eight writers posted issues without pause, each with a location, items and a number series of its own, and 10,000 items and
locations were in the lists. Documents per second, the median of 16 rounds of 2 seconds; in brackets the share of "no lists",
first by these medians and then as the median of the comparisons within a round:

| Posted rows | 5 lines a document | 10 lines a document |
|---|---|---|
| no lists | 363 | 249 |
| 12 | 121 (33 %, 34 %) | 75 (30 %, 30 %) |
| 128 | 315 (87 %, 87 %) | 194 (78 %, 77 %) |
| 256 | 335 (92 %, 93 %) | 197 (79 %, 85 %) |

The limits set beforehand were 90 % at 5 lines and 80 % at 10. With 256 rows the two ways of counting fell on both sides of the
second one, so 10 lines were measured again in 30 rounds, with the rule fixed before it that the comparisons within a round
count (load 13 to 21):

| Posted rows | 10 lines a document |
|---|---|
| no lists | 254 |
| 256 | 226 (89 %, 87 %) |
| 512 | 238 (94 %, 95 %) |

So 256 rows hold the limits, and 128 do not. 512 would help postings a little more, for 256 more names in every close; its close
took 60 ms where that with 256 rows took 55. No document was decided again in either run.

One writer, with 50,000 items and locations in the lists: a company that never closes, or one that moves that many between two
closes. Median and p95 of 150 rounds in ms:

| Posted rows | Largest posted row | Issue of 1 line | Issue of 64 items |
|---|---|---|---|
| no lists | - | 7.0, 12.7 | 49, 60 |
| 12 | 133 KB | 12.1, 21.5 | 122, 140 |
| 128 | 13 KB | 7.3, 15.0 | 86, 104 |
| 256 | 7 KB | 7.3, 14.7 | 66, 77 |

With 10,000 in the lists the issue of 64 items took 47 ms without them, 60 with 12 rows and 52 with 256. On a busy machine (load
40 to 80) the one at 50,000 took 223 ms with 12 rows, close to the target.

The whole `period.close` with 10,000 items and locations that moved in the period took 57 ms with 256 rows, p95 68 (55 and 66 in
the second run). With 12 rows it took 52 and 72, without the lists and the blocker 6 and 11 (100 rounds).

*Earlier, with 12 posted rows*, on the same laptop while it ran other builds (load 40 to 80), so read the differences:
- A cost batch of one movement, which writes no posted row, took 16 ms instead of 11 with 10,000 items and locations in the
  lists and 26 instead of 10 with 50,000. With 4 reached rows and an object an entry it was 18 instead of 9 and 66 instead of
  16, which is why there are 8 and an entry is one text.
- While another server posted and costed without pause, a posting was decided again as often as without the rows (2 times in
  240).
- A company with 10,000 items, all received and costed: the blocker alone read for 5 to 8 seconds before; all close
  blockers together took 28 to 44 ms with the rows, and 95 ms with 100 items pending. The first start built the rows from the
  event log in 0.4 s. They held 526 KB, and 5 KB after a month in which 100 items moved was closed.
- *The rejected single list*, in 16 rows: the commit of a posting took 47.6 ms behind a full batch of 500 lines in the same
  row, 4.5 ms beside one in another row (medians of 30, load 12 to 30). In one row for the company, postings that ran beside
  batches took 98 ms, against 33.5 without the list and 38.5 with 16 rows (medians, 5,000 pending).

**Consequences.**
- A close reads 266 names (the directory and the 265 rows) and then only what is listed, instead of about three names for every
  item and location that ever moved: one name of what moved only after the period, two to four of the rest. MF333 allows a
  manufacturing close 150 names besides the 256 posted rows, and it stands at 135: the next blocker that wants rows of its own
  has 15 left.
- *What is pending after the period can still make a close too large.* Costs dated after the period do not block it, but the close
  has to look at them. The 5,000 names of a plan are enough for some 4,700 such items and locations, and for some 1,500 of
  those whose last costed movement is from before the last closed period, because their cost stream has to say how far they
  are costed. With more, `period.close` is refused `kernel.plan-too-large` until the worker has costed some of them.
- *A large stock document has up to 256 names more*, the posted rows it writes, and so has its reversal. That took the reversal
  of a transfer of about 474 to 499 different tracked items past the limit of 5,000 names, where before only one of 500 lines
  passed it, and also that of 500 serial items with 750 serial numbers.
  [#922](https://github.com/integrated-ee/newday-erp/issues/922) ended this on the same day: a reversal never needs more names
  than its posting, but for two cases ([inventory](../specs/inventory.md), "Reversal"), so what fits when it is posted goes back.
- *Postings of different items can wait for each other* on a posted row, for the length of a commit (the table above has the
  odds, "Measured" the price). Stock documents did already, on their number series; a series of its own for each location ends
  that wait but not this one. A close writes all 264 rows of the first two lists, so it and a posting wait for each other, as
  they did before on the period calendar.
- *A company that never closes a period* keeps every item and location it ever moved in the lists.
- *Existing databases* build the rows from the event log on the first start with this version, in the kernel's first-use build
  (ADR 0015 item 4), without a migration or a manual step. The log has the period closes in their place, so only what moved
  since the last one is left in the rows.
- *Deploys.* As in ADR 0046: old and new servers must not run side by side, for an old one commits without folding the new
  rows, and a close would then miss what it posted. Since [#826](https://github.com/integrated-ee/newday-erp/issues/826) the
  live release stops the old server first: it asks this version what its first start would build and is told these three
  categories ([infra/README.md](../../infra/README.md), "New projections"). Where this version is started in another way, also
  by the dev release ([#877](https://github.com/integrated-ee/newday-erp/issues/877)), stop the old server first, or run
  `NewDay.Server rebuild-projections` after the last old server has stopped.
- *Going back to an earlier version* needs the newer server stopped first (`infra/live/release.sh --stop-old-server`, #877): the
  earlier version drops the rows at its start, and a newer server that still runs would go on writing and comparing rows that
  start from nothing. The next start with this version builds them again.
- *Limits of the pruning.* It assumes two things. Movements of an item and location never go back in time: `stock.backdated`
  enforces that. And a period does not close over a pending cost: nothing enforces that. `cost.pending` is a hard blocker, but
  each provider of blockers gets the list so far and returns a new one, and the kernel takes what comes back. A provider that
  runs after the inventory module's, such as a plugin's, can leave `cost.pending` out
  ([#909](https://github.com/integrated-ee/newday-erp/issues/909), to be solved before a plugin may use the slot). Before, the
  cost then blocked the next close. Now the lists forget it once a period that began after its item and location last moved is
  closed: no close and no retry of the worker finds it again until the item moves there once more. The same happens if someone
  makes the blocker soft or lets a period close in another way, so whoever does that must change the pruning too. And something
  still pending in a period closed before the blocker existed (it came with costing, hours after the first stock postings of
  3 Dec 2026) is not listed. The `cost.pending` list, which walks the directory, shows all of these.
- `CostingLocksTests` check the design doc's rule for every named lock of a commit, projection rows included; COST71 sees only
  what handlers read and write. They leave out the ledger's balance rows, which have no named lock: a posting and a batch that
  posts a CA entry both add to them, last in their commits (ADR 0029). That was so before and stays so.

**When to look at this again.**
- When inbound movements may be backdated, which the [inventory spec](../specs/inventory.md) (decision 1) leaves for costing
  increment 2. The pruning and the single read of what moved after the period both rest on dates that never go back.
- When a company moves so many items between two closes that its postings feel the posted rows ("Measured" has the cost with
  50,000).
- When `period.closed` gets a last day, so that the closed period's own movements can go at once.
- When the design doc's rule changes: one shared list would then be the smaller one.
