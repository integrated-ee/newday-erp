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
  categories (`CostCloseRows`), 21 rows per company:
  - `inventory.cost-posted/{company}:{bucket}`, 12 rows: the last movement of each item and location, its version and
    posting date. Folded from `stock.movement-posted`.
  - `inventory.cost-reached/{company}:{bucket}`, 8 rows: the last movement costed, its version and date, and the items and
    locations with a forwarding page left. Folded from `cost.applied`. A notice run, a page and a cycle settlement cost no
    movement, so they leave the version alone.
  - `inventory.cost-notified/{company}`, 1 row: the items and locations with an unapplied cost notice, which come without a
    movement. A record projection of `inventory.cost-inbox`, written when an inbox gets its first unapplied notice and when
    its last one is applied. Only costing commands write a stock inbox.

  The bucket is the 64-bit FNV-1a hash of `{item}:{location}`, as in the other close rows. Cost pending stays derived: no
  row says that something is pending.
- *Listed is what moved past its last costed movement, on whatever date, or has a page or a notice.* Of those alone the close
  reads what it read of all before: cost stream, next movement row and inbox. What blocks, from which date, the texts, the
  arguments and the order stay the same. The worker's retry when a period opens finds its work the same way.
- *The posted rows are read by the answer they give, not by version.* A posting that commits while a close is decided makes it
  decide again only when it makes an item and location pending, not when it moves one that is pending already. A batch and a
  notice still do, as before.
- *The lists forget at the period close.* `period.closed` takes out the movements dated before the closed period's first day.
  They are costed: a period closes only when nothing dated on or before its last day is pending, and a hard blocker cannot be
  switched off. The event has no last day, so the period's own movements stay until the next close. Pages and notices stay
  until they are worked off. An item and location that was taken out comes back with its next movement. So the lists hold
  what moved since the first day of the last closed period, not the catalogue.
- *12 and 8 rows, one short text an entry.* A posting rewrites the posted row of each item and location it moves, and a batch
  the reached row of its own, so both get slower with the entries in a row. More rows would help, but each is one more name for
  every close, and a manufacturing close has room for 24 (MF333, below). Postings are what people wait for, so they have the
  larger share. An entry is stored as `FILTER:SHOP 3 2026-11-05`, half the size of an object with three members. The number of
  rows and this form are how existing databases hold them: changing either needs a refold.

**Alternatives rejected.**
- *One list of what is pending, written by postings and batches.* Built and measured first: exact, small, nothing to prune.
  But a posting and the batch of an unrelated item in the same row wait for each other, which the design doc rules out. The
  measurements below say how long.
- *The same list, kept by the worker alone.* A posting commits before the worker has seen it, and a close in between would
  miss it.
- *Rows per month.* Nothing to prune, but the names a close reads grow with every open month, and a manufacturing close is
  close to its limit already (MF333, below).
- *A posting that writes only when the item and location was costed.* It would have to read how far costing got, so every batch
  would make postings of its item decide again and wait. State-aware keys (ADR 0045) would also end the read-ahead of the
  projection rows of the two most frequent events (#786).
- *List indexes, or a higher limit.* As in ADR 0046: an index is not in a command's read set, so a posting between the decision
  and the commit of a close would be missed; a limit only postpones the refusal.

**Measured.** PostgreSQL 17 in a container on a laptop (Apple M5, 10 cores) that ran other builds at the same time, load 40 to
80. So read the differences, not the milliseconds. Each figure is the median and, after the slash, the lower quartile of 60
runs in ms, first without the rows and then with them, taken in turn.

| Items and locations in the lists | Largest posted and reached row | Issue of 1 line | Issue of 64 items | Cost batch of 1 movement |
|---|---|---|---|---|
| none | - | 18.1/15.0, 20.3/14.1 | 124/108, 118/103 | 12.2/8.5, 11.0/8.2 |
| 1,000 | 3 and 4 KB | 25.5/17.7, 24.8/16.6 | 188/123, 151/131 | 18.6/11.6, 16.2/11.0 |
| 10,000 | 27 and 39 KB | 21.7/16.6, 27.3/18.2 | 129/116, 145/130 | 11.1/9.1, 16.3/12.3 |
| 50,000 | 131 and 194 KB | 20.5/15.1, 26.8/21.0 | 116/104, 223/199 | 10.2/8.3, 25.9/21.1 |

- With 1,000 items and locations in the lists the rows cost nothing one can measure here. With 10,000 an issue of one line
  takes some 2 to 6 ms longer, a cost batch 3 to 5 ms, and an issue of 64 items, which rewrites nearly every posted row, about
  15 ms. The last line is a company that never closes, or one that moves 50,000 items and locations between two closes.
- While another server posted and costed without pause, a posting took 32.9/25.7 ms with 10,000 in the lists and 30.1/24.5
  without the rows, and was decided again as often (2 times in 240).
- Tried first with 16 and 4 rows and an object an entry, a cost batch went from 8.7/7.2 to 17.6/13.8 ms at 10,000 and from
  15.5/8.0 to 65.6/59.1 ms at 50,000, and the issue of 64 items at 50,000 from 133/99 to 330/249 ms.
- A company with 10,000 items, all received and costed: the blocker alone read for 5 to 8 seconds before; all close
  blockers together now take 28 to 44 ms, and 95 ms with 100 items pending. `period.close` took 64 ms and, a month later, 49.
  The first start built the rows from the event log in 0.4 s. They held 526 KB, and 5 KB after a month in which 100 items moved
  was closed.
- *The rejected single list*, in 16 rows: the commit of a posting took 47.6 ms behind a full batch of 500 lines in the same
  row, 4.5 ms beside one in another row (medians of 30, load 12 to 30). In one row for the company, postings that ran beside
  batches took 98 ms, against 33.5 without the list and 38.5 with 16 rows (medians, 5,000 pending).

**Consequences.**
- A close reads 22 names (the directory and the 21 rows) and about three for each listed item and location, instead of about
  three for every one that ever moved. MF333, which allows a manufacturing close 150 names, stands at 147: the next blocker
  that wants rows of its own has three left. With more than some 1,600 items and locations pending at the same time the close
  is still too large; it could not pass then either way, and the worker clears them without it.
- Postings of different items can wait for each other on a posted row for the length of a commit (one pair in 12). Stock
  documents did already, on their number series. A close writes all 20 rows, so it and a posting wait for each other, as they
  did before on the period calendar.
- *A company that never closes a period* keeps every item and location it ever moved in the lists.
- *Existing databases* build the rows from the event log on the first start with this version, in the kernel's first-use build
  (ADR 0015 item 4), without a migration or a manual step. The log has the period closes in their place, so only what moved
  since the last one is left in the rows.
- *Deploys.* As in ADR 0046: old and new servers must not run side by side, for an old one commits without folding the new
  rows, and a close would then miss what it posted. So this version must not be released to an environment with stock before
  [#826](https://github.com/integrated-ee/newday-erp/issues/826) is solved. Going back to an earlier version works: it drops
  the rows, and the next start with this version builds them again.
- *Limits of the pruning.* It relies on what the blocker relies on: movements of an item and location never go back in time
  (`stock.backdated`), and `cost.pending` is hard. Whoever makes it a soft blocker, or lets a period close in another way, must
  change the pruning too, or a pending item and location drops out of the lists and never blocks again. For the same reason
  something still pending in a period closed before the blocker existed (it came with costing, hours after the first stock
  postings of 3 Dec 2026) is not listed; the `cost.pending` list, which walks the directory, shows it.
- `CostingLocksTests` check the design doc's rule for every named lock of a commit, projection rows included; COST71 sees only
  what handlers read and write. They leave out the ledger's balance rows, which have no named lock: a posting and a batch that
  posts a CA entry both add to them, last in their commits (ADR 0029). That was so before and stays so.

**When to look at this again.** When a company moves so many items between two closes that its postings feel the posted rows
(the table has the cost per entry); when `period.closed` gets a last day, so that the closed period's own movements can go at
once; or when the design doc's rule changes: one shared list would then be the smaller one.
