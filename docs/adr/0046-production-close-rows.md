# ADR 0046: The period close reads only open and unfinished production orders

Status: accepted (issues #809 and #772; spec [manufacturing](../specs/manufacturing.md), "The period close", which asks
for O(open and pending orders)). Date: 2026-12-22. It builds on ADR 0023 (rows folded from record saves) and ADR 0045
(synchronous projection keys that read the stream's state).

**Problem.** The hard blockers `production.cost-pending` and `production.variance-unsettled` found their orders through
two record directories, `manufacturing.production-pending-directory` and
`manufacturing.production-variance-pending-directory`. A directory lists every key ever saved, so both named every order
ever released or costed. The close read five names for each of them, and a company with about 900 orders passed the
5,000 names a plan may touch: `period.close` was refused `kernel.plan-too-large`, about 270 names closer every month.

**Decision.**
- *Three rows kept by the kernel*, each in 16 buckets per company (`{company}:{bucket}`, the bucket a 64-bit FNV-1a hash
  of the order number, as the Projects close rows): `ProductionCloseRows`.
  - `manufacturing.production-open`: the released orders, and the closed or cancelled ones with a movement row that is
    not costed. A state-aware `SyncProjectionByKeys` over the order stream and the production cost stream.
  - `manufacturing.production-notified`: the orders with an unapplied cost notice. A record projection of
    `inventory.cost-inbox`, so every writer of notices is covered without knowing the row.
  - `manufacturing.production-unsettled`: the standard orders whose `production-variance-pending` row is pending. A
    record projection of that row.
- *The close reads the 48 rows and then only the orders they name*: for the first two the cost row, the next movement
  rows and the inbox (`PendingDate`, unchanged), for the third the cost row and the settlements. What blocks, the texts
  and their order stay the same. Open, caught-up orders are still read, so a posting that commits while a close is
  decided makes it decide again; so does any change of the 48 rows.
- *When an order leaves.* A close, a reopen and a subcontract invoice difference on a closed order record the version of
  the movement row they wrote; the cost batch that reaches it clears it, and an order that is not open leaves the row
  then. A cancelled order leaves at once unless an earlier close and reopen are not costed. A standard order leaves
  `production-unsettled` when it is settled, or when the batch of a reopen finds it without cost lines and standard outputs:
  the close that made it pending is undone, its variances are zero on every date, and no settlement would ever run. A late cost, a reopen or a new
  notice lists the order again.
- *A posting on an open order names no row.* The order is listed from its release and its postings change nothing the open
  row stores, so postings on different orders share no row here. What does rewrite one bucket:
  - open: release, close, reopen, cancel, a subcontract difference on a closed order, the cost batch of a closed order, and
    the batch of an order without cost lines yet (the row must know whether an order that can still be cancelled is costed);
  - notified: the save that gives an order its first unapplied notice, and the batch that applies the last one;
  - unsettled: the cost batch that first leaves an order's variances pending, and the settlement that clears them.

  Two of these on different orders of the same bucket now serialise (one pair in 16). Before, only an order's first release
  and a standard order's first cost batch wrote a shared row, but that was one row for the whole company. All but the
  notices are worker commands or once-per-order steps.
- *The directories go.* Their other readers use the new rows: the worker's retry when a period opens, its period-end
  pass without a state store, and the hosted pass's list of companies. The kernel drops the retired rows on first use.
  `production-variance-pending` and its list index stay as they are. The record `manufacturing.production-pending` has no
  reader left but is still saved as before: an earlier version can then rebuild its directory from it, and the golden read
  sets of release and reopen (RDN200) stay valid. It can go in a later change.

**Alternatives rejected.**
- *A higher limit.* It postpones the refusal; the close would still grow with every order ever released.
- *Take keys out of the directories.* A record directory only adds (ADR 0022), and one row per company would then be
  rewritten by every release and close.
- *List only uncosted orders, not open ones.* Every posting and every cost batch would add and remove its order, so
  postings on different orders would wait for each other on a bucket.
- *List indexes.* A command's reads are streams; an index is not in its read set, so a posting between the decision and
  the commit of a close would be missed.
- *Fold the notices from events.* Notices are records without an event of their own; the senders' events name the
  orders only in part.

**Consequences.**
- The close grows with the orders open at the time, by a few names each, plus 48. Row sizes are bounded by the same.
  Measured on the generated 24-month manufacturing company, names per `period.close`: 675 before and 489 after for December
  2024, 4,275 and 900 for December 2025, 5,057 (refused) and 900 for March 2026, 7,006 and 913 for October 2026. Of the last,
  150 are these blockers' (34 orders listed); most of the rest are bank entries and the inventory blocker. A small company pays
  the 48 rows: its first close went from 108 to 154. Postings of consumption, time and output name as many as before; a close of an
  order and a settlement name one more.
- *Existing databases* build the three categories from the event log and the record versions on the first start with this
  version, in the kernel's first-use build (ADR 0015 item 4), without a migration or a manual step; that start waits for
  the build. An order costed to the end before #515 (`manufacturing.production-cost`, no cost row events) stays listed
  until its next cost batch: the close then reads it needlessly but does not block on it. *Limit:* each such order costs
  the close about four names, so a database with about 1,200 of them would have its close refused again.
- *Deploys.* As for every synchronous projection (ADR 0022, ADR 0023 item 7), old and new servers must not run side by
  side: an old one commits without folding the new rows. An order it releases, closes or costs in that time can be missing
  from the rows, and a close would then not see it. Since [#826](https://github.com/integrated-ee/newday-erp/issues/826) the
  live release stops the old server first: it asks this version what its first start would build and is told these three
  categories ([infra/README.md](../../infra/README.md), live, "New projections": also what must be tried on Azure before
  that). Where this version is started in another way, also by the dev release (#877), stop the old server first, or run
  `NewDay.Server rebuild-projections` after the last old server has stopped. Going back to an earlier version works: it
  builds its directories again from `production-pending` and `production-variance-pending` on first use; there too the newer
  server stops first (`infra/live/release.sh --stop-old-server`).
- The kernel folds an order's or a cost row's states while it checks a decision with one of the folded events
  (ADR 0045), and loads those events' projection rows one by one (#786). Postings are not among them; cost batches are.
- The inventory blocker still reads three names per item and location ever stocked (#771; *ended by ADR 0064*).
