# Modules.Inventory (`src/NewDay.Modules.Inventory`)

> Items, locations and bins, the inventory posting setup, and stock documents without orders: receipts (also the
> opening receipt), issues, transfers between locations, bin moves, counts and their reversal, at a provisional value
> (moving average), and their costing (part B, #141): every movement's actual cost by moving average or FIFO, posted
> asynchronously as cost adjustments by the costing worker, with cost pending blocking the close. Every inventory line of the
> ledger carries a stock reference (item, location), so the inventory account reconciles to the stock on hand. People
> use it through the generated web pages, agents through MCP; it depends on Finance (accounts, product posting groups,
> dimensions, periods), the kernel and, for the costing worker's hosted service, the host. Purchase and sales orders are in
> [Modules.Orders](Modules.Orders.md) (ADR 0033).

**Specs:** [inventory](../../specs/inventory.md) (parts A1 and A2), [costing](../../specs/costing.md) (part B),
[manufacturing](../../specs/manufacturing.md) §4 and "Changes to other specs" (standard cost, M1). **ADRs:** [0032 inventory and costing, increment
1](../../adr/0032-inventory-and-costing-increment-1.md), [0034 manufacturing](../../adr/0034-manufacturing.md), [0064 the close
rows of cost pending](../../adr/0064-cost-pending-close-rows.md).
**Reference:** [commands and events](../reference/inventory.md) (generated).

## Concepts

- **Item** — a stocked thing: number, description, unit, product posting group, tracking (`none`, `lot`, `serial`) and
  costing method (`average` or `fifo`; part B lifted the refusal of `fifo`; manufacturing M1 adds `standard`, and
  `specific` for an item tracked by lot or serial only, `item.specific-needs-tracking`). Unit, group, tracking and costing method lock after the
  item's first movement (`item.locked-after-movements`).
- **Location** and **bin** — where stock is. A location may require bins; bins are never deleted, only blocked (a
  blocked bin takes nothing in).
- **Bucket** — the quantity of one item at one location, bin and lot. Serials are tracked per serial on top.
- **Stock stream** — one per item and location: its buckets, quantity and provisional value. Every movement appends
  one `stock.movement-posted` to it.
- **Provisional value** — receipts at their unit cost; issues at the running average of the stock stream, the last unit
  taking the remaining value. The cost adjustment corrects it to the actual cost.
- **Cost stream** — one per item and location (`inventory.cost`), written only by `cost.adjust`: the cost position (the
  last stock version costed), an average item's pool (quantity, value) or a FIFO item's open layers, and the adjustment
  total. Stock value on hand = provisional value + adjustment total.
- **Cost pending** — derived, never stored: an item and location has cost pending while the movement row after its cost
  position exists. Pending dated on or before a period's end blocks `period.close`, which finds it by comparing two lists of
  versions, the last movement and the last one costed (the close rows, under *Close and pending*).
- **Stock reference** — `JournalLine.Stock` (`StockRef(item, location)`) on every line of an inventory account.
- **Inventory posting setup** — per product posting group: the inventory account (fixed once set) and the adjustment
  account (the default offset).

## Streams and state

| Stream | State | Fold |
|---|---|---|
| `inventory.item/{company}:{no}` | `ItemState` (record, versioned) | `Decision.Save` |
| `inventory.location/{company}:{code}` | `LocationState` with `BinState`s (record) | `Decision.Save` |
| `inventory.posting-setup/{company}:{group}` | `InventoryPostingSetupState` (record) | `Decision.Save` |
| `inventory.stock/{company}:{item}:{location}` | `StockState`: buckets (zero ones dropped, sorted by bin then lot), quantity, value, latest date, version | `InventoryFolds.Stock`; a negative bucket throws (a bug guard) |
| `inventory.cost/{company}:{item}:{location}` | `CostState`: position and its date, pool quantity and value (average), open `CostLayer`s oldest first (FIFO), adjustment total | `CostFolds.Cost` over `cost.applied`: takes leave their layers, a FIFO `revalue` share is added to its layer, opened layers are appended, other lines move the pool |
| `inventory.document/{company}:{no}` | `StockDocumentState`: kind, date, location (and `ToLocationCode` of a transfer), opening, lines (with `ToBin`, `ToVersion`/`ToLine` of the paired line, a count's `BookQuantity`/`CountedQuantity`, and `MovedValue` of a standard item's receipt line), a count's `CountDate`, `CountedBy`, `ApprovedBy`, `Reason`, and `ReversedOn` | `InventoryFolds.Document` |

Synchronous rows (written in the posting's own commit):

| Row | Key | Content |
|---|---|---|
| `inventory.movement` | `{stock stream key}:{version}` | `StockMovementRow`, written once: the movement's lines (feeds the stock ledger) |
| `inventory.directory` | `{company}` | every item/location pair that has moved (first movement of a stream) |
| `inventory.item-moved` | `{company}:{item}` | written at the item's first movement; read by `item.update` for the lock |
| `inventory.serial` | `{company}:{item}:{serial}` | where a serial is (in stock, location, bin, lot) |
| `inventory.lot` | `{company}:{item}:{lot}` | the lot's expiry (from its first receipt) and quantity on hand everywhere |
| `inventory.on-hand` | `{company}:{item}:{location}:{bin}:{lot}:{serial}` | one row per bucket, and per serial of a serial item |
| `inventory.cost-movement` | `{cost stream key}:{version}:{line}` | `CostMovementRow`, written once by the batch that costed the line: kind, quantity, provisional and actual cost, adjustment, takes, batch range, document (feeds the stock ledger's `cost` and `costStatus`) |
| `inventory.cost-posted` | `{company}:{bucket}`, 256 rows | `CostPostedRow`: the last movement (version, posting date) of each item and location. Written by every stock movement; `period.closed` takes out those dated before the closed period's first day |
| `inventory.cost-reached` | `{company}:{bucket}`, 8 rows | `CostReachedRow`: the last movement costed (version, posting date) of each item and location, and those with a forwarding page left. Written by every cost batch; `period.closed` takes out the movements as above, never a page |
| `inventory.cost-notified` | `{company}` | `CostNotifiedRow`: the items and locations with an unapplied cost notice (record projection of `inventory.cost-inbox`, written with the first notice that waits and the batch that applies the last) |
| `inventory.account-uses` | `{company}` | every account a setup has named as inventory account, append-only (record projection of the setups) |

List indexes: item and location lists and lookups, the lot lookup (lots on hand, per company and per item), the
document list (per company, kind, location and item; newest first; a transfer is listed under both locations; index
version 2) and lookup, on-hand (per company, item and location), position (per company, item and location) and the
stock ledger (one entry per movement line, per company, item, location, item+location and document; key date, series
number, a "follows" flag, version, line; newest first, so a document's later lines come first and a transfer-in sorts
before its transfer-out; index version 2). Raising an index version rebuilds it on the next start.
The lot lookup's display keys join item and lot with `ListKeys.Join` (#752), so a lot number holding a control
character (a GS1 group separator U+001D, a tab) is keyed with a space (`L␝01` → `L 01`) and the receipt commits; the
keys' dates and document numbers carry the kernel's fixed-format marks ([Kernel.Abstractions](Kernel.Abstractions.md#fixed-format-key-segments-752)).

## Commands

### Master data

- **`item.create`** / **`item.update`** — `item.no-invalid`, `item.no-taken`, `item.description-required`,
  `item.unit-invalid`, `posting.group-not-found`, `item.costing-method-not-available` (`fifo`),
  `item.tracking-not-available`, `item.locked-after-movements`. A version of the record each.
- **`location.create`** / **`location.update`** — code, name, bins required, bins (add, block, unblock); refusals
  `location.code-invalid`, `location.code-taken`, `location.name-required`, `location.bins-not-used`,
  `location.bin-duplicate`, `bin.code-invalid`, `bin.not-found`.
- **`inventory.set-posting-setup`** — product group, inventory account, adjustment account. The inventory account must
  exist, not be blocked, allow **no** direct posting (`inventory.account-allows-direct-posting`, suggests
  `account.update`), have no other use in `account.uses` (`account.in-use`), and never change once set
  (`inventory.account-locked`). The adjustment account may not be an inventory account
  (`inventory.adjustment-is-inventory`) and must allow direct posting.

### Stock documents (number series `ST`)

- **`stock.post-receipt`** — at most 500 lines; per line item, quantity (> 0, at most 6 decimals, whole for serial
  items), unit cost (≥ 0, 6 decimals), bin, lot (+ expiry), serials, offset account, dimensions. `opening: true` takes
  no offset: the offset is the inventory account itself **without** a stock reference, so the entry turns a legacy
  balance into stock-referenced value. Posts inventory debit (with `StockRef`) against the offset (default: the
  adjustment account), offsets grouped by account and dimensions. Writes `stock.receipt-posted` on the document and one
  `stock.movement-posted` per touched stock stream.
- **`stock.post-issue`** — takes from the named buckets (`stock.insufficient`, `stock.serial-not-in-stock`); values each
  line at the running average (`round(V·q/Q)`, the last unit takes `V`). Posts offset debit against inventory credit.
- **`stock.post-transfer`** (#140 A2, INV50–53, INV56) — from one location to another (`stock.same-location` on
  `toLocationCode`; location refusals on `fromLocationCode`/`toLocationCode`); per line item, quantity, `fromBin`,
  `toBin`, lot, serials. The out-line leaves at the running average of the source stream (valuation `outbound`), the
  in-line arrives at exactly that value (`follows`) and keeps the lot's expiry; each line names the other (`Paired`).
  Posts the inventory account of the destination against that of the source, both lines with their stock reference,
  so the entry nets to zero per account but moves value between stock references. Event `stock.transfer-posted`;
  movement kinds `transfer-out` and `transfer-in`.
- **`stock.move-bins`** (INV54–56) — within one location that uses bins (`stock.bin-not-used`); per line item,
  quantity, `fromBin`, `toBin` (`stock.same-bin`), lot, serials. One movement of kind `bin-move` per stream with an out
  and an in line, value 0 (valuation `none`); no journal entry. Event `stock.bins-moved`; ledger rows `bin-move-out` and
  `bin-move-in`.
- **`stock.post-count`** (INV60–68) — a location's physical count: `countDate` (on or before the posting
  date, `count.date-after-posting`; the period check applies to the posting date only), `countedBy` (person ids,
  at least one, each an active member of the company through `KernelSlots.CompanyMember`, else
  `count.person-not-member`; stored and compared in canonical form, a GUID as lower-case `D`; a counter named twice
  is `count.counter-duplicate`), a reason (required, no length limit), and lines with item, counted quantity, bin, lot,
  serial (0 or 1 for a serial), optional expected quantity, unit cost and dimensions. A line names a bucket once
  (`count.duplicate-line`), and a serial appears on one line only, whatever the bin (`stock.serial-duplicate` on
  `lines[i].serial`). The approver is the person behind the posting (the actor, or the person it acts on behalf
  of; `count.needs-person` otherwise). The difference against the book (`count.book-changed` when an expected quantity
  no longer matches) is a shortage, valued like an issue (`outbound`), or a surplus at the stated unit cost, else the
  stream's average (`count.unit-cost-required` when there is neither). Posts against the adjustment account with the
  line's dimensions. Event `stock.count-posted`; one movement of kind `count` per stream with differences; ledger rows
  `count-shortage` and `count-surplus`. A count with no differences still draws a number and posts nothing else. When
  the approver also counted, the command and `StockDocumentView.Warnings` carry `count.approver-is-counter`.
- **`stock.reverse`** (requires a reason; A2 reversals INV75–78, concurrency INV81) — reverses a posted receipt, issue, transfer, bin move or count on a later or equal date
  (`stock.document-not-found`, `stock.already-reversed`, `stock.reverse-before-document`); a receipt line takes back
  at most what is left of its value (valuation `fixed`), the difference going to the adjustment account; an issue
  line puts the stock back at its original value (`follows`). A transfer comes back from the destination at most at
  what is left there (`fixed`, paired with the transfer-in) and arrives at the source at that value (`follows`, paired
  with the destination's reversal line); a bin move moves back, with no entry and so without reading a posting setup; a
  count's surplus leaves `fixed` (the cap difference to the adjustment account) and its shortage comes back `follows`; a
  count with no differences reverses with no movement. Insufficient stock and serial refusals of a reversal go on
  `documentNo`. Each line's `Paired` names the reversed line. Draws no number. It touches no more names than the posting
  did, but for two cases (see *Invariants*).

Common refusals: `stock.no-lines`, `stock.too-many-lines`, `location.not-found`/`blocked`, `item.not-found`/`blocked`,
`stock.quantity-invalid`, `inventory.setup-missing` (suggests `inventory.set-posting-setup`), `stock.bin-not-used`,
`stock.bin-required`, `bin.not-found`, `bin.blocked` (inbound), `stock.lot-required`, `stock.lot-not-used`,
`stock.lot-expiry-conflict`, `stock.serial-count-mismatch` (also a serial line with no serials),
`stock.serial-duplicate`, `stock.serial-in-stock`, `stock.serials-not-used`, `stock.offset-is-inventory`,
`stock.opening-offset`, `stock.backdated` (before the stream's latest movement), the period checks (`period.closed`,
`period.not-open`) on `postingDate`, and the dimension refusals.

Handlers are pure; simulate and commit run the same code. Every movement pins the stock stream's version, so two
postings of the same item and location serialise.

### Costing (number series `CA`, part B)

- **`cost.adjust`** (scope `cost.adjust`; `itemNo`, `locationCode`, optional `fromVersion`, `toVersion`) — costs the
  next batch of one item and location: from the cost position + 1, movements of the same posting date, at most 500
  lines (`CostAdjustment.MaxBatchLines`; the first movement always, so a 500-line document is a batch of its own; was
  1,000 before [manufacturing decision 101](../../specs/manufacturing.md), #788, so a batch touches about 2,000 names
  and stays under half the plan footprint limit; the worker's `toVersion` is at most `fromVersion` + 499), up to `toVersion` or, without it, until a movement row is missing. It ends
  earlier before a movement for which there may be too few names left (`CostWork.HasRoomFor`: 11 for each of its lines and 600 for the rest of the batch, #943; since #1020 also 2 for each further layer its goods can leave or were taken from, the movements that opened the layers of an item with lots or serial numbers, and with a late cost the halving for a take and the source's other followers; a movement with a `revalue` line joins only up to `ForwardFootprint`). Each line is
  valued by the item's method: average from the pool (a same-stream `fixed` line capped at its paired line's actual
  cost), FIFO by takes from the oldest layers (a `fixed` line first from its own layer); `stated` lines open a layer or
  add to the pool; a cross-stream `follows` line takes its source line's actual cost from the source's cost movement
  row; a same-stream `follows` line for part of its source (a sales return, orders OR155) takes round(A × q / Q) of
  the source line's not-yet-followed (quantity, base cost), recorded as `CostFollowed` deltas on the applied line and
  folded into `CostState.Followed`, and with it what later costs gave the goods (*Goods that come back*, below, #911); a
  `fixed` line reversing such a line gives its share back; a `revalue` line's actual share is its provisional share (average) or round(D × left / in) of its receipt
  line's layer (FIFO; D from `StockMovementLine.Difference`). The adjustments post as one `CA` entry: inventory
  (with the stock reference) against the movement's adjustment or offset account (with its dimensions and party), the
  item's adjustment account for a `fixed` reversal, or the other stream's inventory for a cross-stream line (a
  transfer). The entry date is the batch's date, or the start of the first open (or soft-closed, allowing
  `cost.adjust`) period after it. Refusals `item.not-found`, `location.not-found`, `cost.stale-batch` (`fromVersion` is
  not the position + 1), `cost.version-invalid`, `cost.up-to-date`, `cost.source-pending` (rule
  `source-costed`: a cross-stream source, or a movement a notice of the run names, is not costed yet; rule `notices-first`:
  movements were given while the notices go first, see *The sequence of movements and notices*), `period.not-open` (suggests `period.open`). A batch with no adjustment emits `cost.applied` without an
  entry or a number. It reads the cost streams, cost movement rows, stock movement rows, the item, the setup, the
  period calendar and the series, never a stock stream, so it never makes a posting rerun. Its `CA` entry still takes
  the ledger's `account_period_balance` row locks, so it can wait briefly on a posting to the same accounts and period.

## Standard cost (manufacturing M1, #150)

- **Cost version** `inventory.cost-version/{company}:{code}` (`standard-cost.create-version`: code, description,
  effective date; `standard-cost.version-exists`). Lookup `cost-version`.
- **Standard cost** `inventory.standard-cost/{company}:{item}`: one entry per version (single-level elements,
  rolled-up elements, cost sheet, source `set` or `roll-up`) and the active version. `standard-cost.set` writes an entry
  by hand (`standard-cost.elements-invalid`, at most 6 decimals); Manufacturing's `standard-cost.roll-up` writes
  `standard-cost.rolled-up` through `StandardCosts.RolledUp`. The active version's entry never changes
  (`standard-cost.version-active`).
- **`standard-cost.activate`** (scope `standard-cost.activate`, `StockPosting.ActivateStandard`): a standard item only
  (`standard-cost.not-standard-item`). The entry's total becomes the value standard s, and every stock stream of the
  item is revalued to round(Q × s) with a value-only `standard-revaluation` movement in one `SV` entry against the
  setup's standard revaluation account.
- **Value rule.** A standard stream always holds round(Q × s): in, round((Q + q) × s) − V; out, V − round((Q − q) × s)
  (`StreamWork.InValue` / `OutValue`). A line's stated value that differs goes out as `PostedStockLine.Difference`:
  the caller books it (the purchase price variance account with the vendor for a purchase, the adjustment account
  otherwise). A receipt line of a standard item may leave the unit cost out; a count line of one names none
  (`count.unit-cost-standard`), and only a surplus takes a unit cost at all (`count.unit-cost-not-used`). A reversal
  gives back the original line's moved value and difference exactly. The line of `stock.receipt-posted` keeps the moved value
  (`MovedValue`, #922). A line posted before it did has none, and the receipt's movement row is read for it. Costing confirms a standard line and adjusts
  nothing: a standard item has no cost layers (no FIFO or average layer is opened or taken), and a price difference
  never moves into its stock (`StockPostings.Revalue` skips a standard item; Orders posts it as a purchase price
  variance).
- `record.restore-version` of an item is refused `item.restore-costing-method` (field `record`, args `item`, `from`,
  `to`) when the restored version has another costing method (`ItemHandlers.GenericRestoreGuard`): the method changes
  only through `item.update` and its checks (the lock after movements, specific needs tracking, Manufacturing's
  production-graph guards). A restore that keeps the method still commits.
- A standard item posts only with an active standard (`item.standard-cost-missing`, suggests `standard-cost.activate`)
  and a posting setup that names `purchasePriceVarianceAccount` and `standardRevaluationAccount`
  (`inventory.standard-accounts-missing`). `inventory.set-posting-setup` takes both, checked like the adjustment account.
- Fix in the same increment: reversing a transfer puts each line's value back into its source stream, keyed by the
  document line's item and its original movement version and line. It was keyed by version and line only, so two lines
  of different items whose movements had the same version and line number overwrote each other's value (found by
  `InventoryA2PropertyTests.Reverse_is_undo`). A standard item's source stream takes the value rule's value back, not
  the value that left it.

## Manufacturing M2 (#151, partial)

- Movement kinds `consumption`, `output` and `method-change`; every stock line and `StockPostings` input line may carry
  a **cost object** (`CostObjectRef`, kind `production-order`), copied to the movement line.
- `cost.adjust` puts the cost object on the offset line of a line that has one, so WIP adjustments carry the
  production reference, and sends the production order a **cost notice** (`CostNotices.SendAll`, one per date and 500
  lines in a batch): the notice row `inventory.cost-notice/{company}:{target}:{n}` and the inbox
  `inventory.cost-inbox/{company}:{target}` (counter, applied number, earliest unapplied date, and the lines applied of a
  long notice). `cost.applied` lists the inboxes it notified (`Notified`).
- **Specific costing's provisional values** (spec manufacturing.md, "Costing part C"): `stock.movement-posted` carries
  `specific` for a specific item, and the stock fold then keeps `StockState.Units`, the quantity and base value of each
  lot and serial on hand (an inbound serial line's value split over its serials by the cumulative rule; bin moves
  change nothing). An outbound line of a specific item that names a lot or serials is valued at that unit's own value,
  round(V_unit × q / Q_unit), the last unit taking V_unit (`StreamWork.OutProvisional`, used by issues, transfers,
  count shortages and `StockPostings` outbound lines); any other line takes the stream average. So CTRL C-1 is consumed
  at 200.00, not the average 230.00.
- `inventory.set-posting-setup` keeps `productionConsumptionAccount` (the by-nature account of consumption).
- **Costing part C** (spec manufacturing.md, "Costing part C"; `CostAdjustment.CostWork`). FIFO and specific streams
  keep one row per layer, `inventory.cost-layer/{company}:{item}:{location}:{version}:{line}` (`CostLayerState`: in,
  base left, R, R left = R − round(R × T / in), takes, quantity taken, forwarding cursor), one row per take,
  `inventory.cost-take/...:{n}` (`CostTakeState`: the outbound line, quantity, cumulative quantity, base value, share
  forwarded), and one row per costed line, `inventory.cost-line/...:{version}:{line}` (`CostLineState`: actual = base
  + R, and `Followers`, the `follows` lines that brought it back: same-stream returns, and for a destination's
  transfer-reversal line the source's line that brought it back; since #911 also the lines that undo those, and on average
  what came after the line was costed, `Later`). A layer opened before part C gets its row
  from the open layer on first use. All costing worker rows — inbox, notice, layer, take, line and COGS adjustment
  (`CostInboxState`, `CostNoticeState`, `CostLayerState`, `CostTakeState`, `CostLineState`, `CogsAdjustmentState`) — are
  **internal records** (`InternalRecord`, ADR 0038; manufacturing.md E87, #515, #539): saved like records, but
  `record.restore-version` refuses them `record.not-a-record` and their history lists no versions.
  - **Takes.** A take's share of its layer's R is round(R × T_j / in) − round(R × T_{j−1} / in), so a take made after
    a revaluation gets base + share at once and one made before gets the same cents later by forwarding (MF76). A
    specific item's outbound line that names a lot or serials takes first from the layers whose opening line carries
    them.
  - **Notices.** A stock stream's inbox (`stock:{item}:{location}`) receives notices from a production order's costing
    (the output layers) and from another stock stream (a transfer-in layer). `cost.adjust` with `sources`
    (`CostNoticeRun`: from and to notice number; refused `cost.stale-batch` unless it starts at the inbox's next, and
    `cost.up-to-date` when the stream has no inbox or nothing unapplied in it, MF273) or
    with no versions applies the unapplied notices of one date, with at most 500 lines (the same limit): each line's delta is R on the named layer (the sender
    already posted it to this stream's inventory; a notice naming no layer is a bug and throws, unless its line is of before a
    change of the costing method), or, for an average stream, goes to the pool's
    late part (*Late costs on average*, below). Which goes first, movements or notices, is the next point.
  - **The sequence of movements and notices** (`ItemCostSequence`, pure; costing.md, erratum of 22 Dec 2026, #889). Notices
    are applied in the order they were sent, not by date. They go before the next movement while any of them is dated before
    it; movements go first on the same date. The exception: a notice *waits* while it names a movement that is not costed yet
    (one that names several waits for the last). While the *next* notice waits and one is dated before the movements, the
    movements go first, up to and including the one it names; a batch that would go further ends there. Without it the
    movement and the notice held each other for good. The worker's next batch, the check of `cost.adjust` with versions and
    `cost.adjust` with neither versions nor `sources` all ask this one class, so the last form, which the close blocker
    suggests, always finds the next step. The worker and that form end a run of notices before the first that waits. By hand, `sources` with a
    notice that waits in its first date is refused whole, `cost.source-pending` with rule `source-costed`; movements while
    the notices go first are refused `cost.source-pending` with rule `notices-first`. The rule reads one notice at most to
    choose between the two, however many movements and notices are left. An item that a version before #889 left stuck
    continues by itself when the server starts: the pass over the pending items costs it (#924, COST121).
  - **Forwarding.** A layer whose R changed forwards the change d of each take's share, one line pair per take, dated
    max(notice, take): a transfer-out to the paired stream's inventory with a notice to its transfer-in; a destination's
    transfer-reversal line to the source's inventory with a notice to the source's `follows` line that brought it back
    (review M2, MF269). That line, when costed, reads the reversal's cost line (base + R) and joins its `Followers` in
    the source's batch; both batches read the row by version, so a share is either in that actual or noticed, never
    both. A shipment to COGS with the
    customer (flagged `earlierSale` when the sale is before the entry date's accounting period, or its calendar month when
    the company has no period there; MF185, MF274); a consumption, or an output reversal,
    to WIP with the production reference and a notice to the order; any other issue to its offset. The part of a share
    that a same-stream follower (a return or shipment reversal) brought back, round(share × returned / taken)
    cumulative over the followers, becomes R on the follower's layer and is forwarded from there (MF83, MF111); when the
    take was a consumption, its follower (the consumption's reversal) takes that part out of WIP and the order hears it
    as a notice on the reversal's line (review M3, MF270). A follower's part is dated no earlier than the follower's own
    posting date, so the order never hears of a line before it costed it (review N1). Followers are listed also when
    they were reversed: one that a listed line reverses no longer counts as back (`Split`). At
    most 1,000 takes per batch, over all its layers (`CostAdjustment.MaxForwardTakes`), and no more once the batch has touched
    2,500 names (`ForwardFootprint`, half of what a plan may; at least 500 of them for the forwarding, `MinForwardNames`; #1005).
    The names are counted, not estimated: what was read (`CountingReads`, a public wrapper of the kernel's read context that
    the cycle settlement uses too) plus the rows the batch writes without reading them. (`CostingOptions.PageBudget`, a registration
    option for tests only, sets another number of names, so that a short history has many pages.) The rest waits in
    `CostState.Forwarding`, a layer the batch did not get to as well, and the next `cost.adjust` with no versions continues it
    first. The note of a layer that waits (`CostForwarding.Note`) goes with it, for explain. A batch given by hand, with versions or sources, leaves what waits in the state (#976);
    when it brings a waiting layer another late cost, the pages start again at its first take and the takes left get what
    they have not had yet, dated no earlier than either late cost.
    *An average item where it was received* (late cost rule 2, #943; `CostWork.ShareCharges`, `ShareOut`): the lines after the
    receipt get their shares within the same limits. Until all have theirs the late cost waits in `CostState.Forwarding` too, with
    `Sharing`: the line to go on with and how much of the received quantity has its share. The pool holds the whole late cost less
    the shares that are out, so no later movement of the item and location is costed meanwhile: the costing loop ends there, and a
    `cost.adjust` with versions goes on with the late cost and answers with the warning `cost.late-cost-first`. Notices given
    by hand are applied, since they change the late part only.
    *A reversed transfer or customer return* takes its own goods back, so it is no take of the receipt. But when some of them have left,
    it takes others, and these can be the receipt's (costing.md, erratum #1069; COST144–COST149). `CostWork.TakenOfReceipt` therefore counts the location's
    other goods in the order of the bookings (`Sharing.Others`, a `CostOtherGoods`): `Since` came after the receipt, `Before` was there before it.
    The second is read only when the first runs out. In books of before #923 it has to be searched for, at most 500 lines a batch (`Search`,
    `CostWork.OnHandBefore`, the same search as the pass has). What is missing then is the receipt's, and the line gets its part of the late cost: for a transfer
    a notice brings it to the location the goods went back to, for a return it is on the item's adjustment account. If that location
    costs the goods only afterwards, it reads the part from the reversal's line and counts it as late part, as the notice would
    (`CostWork.CrossActual`). Two cases keep the part where the goods were received: a transfer whose reversal was costed before #911, because it does not
    name the line that brought the goods back, and a sharing begun before #1069 (`Sharing.Others` is null).
    `cost.applied` carries `fromNotice`/`toNotice`, `revaluation` (added to the
    adjustment total), `poolRevaluation` and `forwarding`.
  - **Goods that come back** (costing.md, erratum of 22 Dec 2026, #911; COST83–COST95). A same-stream `follows` line (the
    reversal of an issue, count shortage, shipment, consumption or purchase return, or a customer's return) costs base +
    share: its part of the base cost taken, and what was forwarded to those goods while they were out, credits included.
    The share is the same split as in *Forwarding*, taken per take of the source and rounded per take, so it does not
    matter whether a late cost comes before or after (`CostWork.Follow`). It is part of the line's adjustment, so it
    posts in the batch's `CA` entry on the batch's date, out of the account, party, dimensions and cost object of the line
    that took the goods, and an order hears of it once, in the notice of that adjustment.
    `CostAppliedLine.Share` records it; null on a line costed before #911.
    - *FIFO and specific:* the opened layer's value is base cost only and the share is its R, also a share the goods had
      when they were taken. A take is found in its layer's rows by halving, and not at all while the layer has no R.
    - *Average:* base and share go into the pool. A pool forwards only to goods that are out, so the share
      is their part of what the line has left (`CostLineState.Later` − `CostFollowed.Share`). A late cost notes on a
      customer return's line what its goods got in the pool, and a notice on a transfer-in's line; the `fixed` line that
      reverses either takes that out with the goods. A notice that comes after the transfer-in was reversed goes on to the
      source location in the same batch. A customer return's note stands beside its actual cost, not in it, so the
      method-change effect read counts it once.
      The late part of a pool (#923) has its own rule, next point.
    - *After a method change from average to FIFO* a line costed on average still has `CostLineState.Later` set, so its goods
      come back into a layer once, at what they cost then and got later (COST92).
    - *A reversed transfer on FIFO* comes back at one amount, base and share together.
    - *Books of before #911.* Nothing is corrected: shares that stayed in an expense, cost of goods sold or work in progress
      stay until a person moves them (the spec says how), and a later late cost brings back only its own share. Old events
      and rows are read as they are: `CostFollowed.Share` null means its `Actual` includes a part of the source's early share, and
      an average outbound line's row without `Later` holds only what came later.
      A reversed transfer and a reversed return are not listed with the average line they undo, so a late cost
      looks for them among the movements between the receipt and the charge (`CostWork.ShareOut`, COST93). It normally
      stops where the received goods are used up. For a transfer-out with nothing listed, or a return of before #911, it first
      looks the movements through from the receipt on (`CostWork.ListBack`), but only to `CostState.BackListedFrom`: the first version costed since
      #911, so books begun after #911 are never looked through. What it finds is listed with the lines it undoes. At the end `BackListedFrom` moves
      down to the receipt, so each old movement is read for this once per item and location (COST95). When a batch has its number of
      names, `CostSharing.Listing` says where the next one goes on (#943), and the sharing goes on when all of them are looked through.
      Average items have two limits, because the old rows do not say more: when a part of a shipment was returned
      before #911 without its share, the return of the rest brings that share too; and a customer return that got a late
      cost in the pool before #911 is reversed without it.
  - **Late costs on average** (costing.md, erratum #923; COST100–COST109, COST122). An average pool has two parts: the *base*,
    from the movements, and the *late part*, from notices (`CostState.PoolLate`, included in `PoolValue`). The late part follows
    the movements in the order they were booked, so the balances do not depend on whether costing ran before or after a
    movement (`CostWork.TakeLate`, `LateBroughtBack`):
    - goods in add what notices gave that line; goods out take round(late × quantity / on hand), the last unit all of it;
    - goods brought back bring what they took, by quantity and cumulative;
    - the reversal of an arrival takes that line's late part, at most what is left, and the last unit all of it;
    - a transfer, also one sent back, passes its late part on in a notice, never inside its base cost.
    `CostAppliedLine` and `CostMovementRow` record `Late`, `PoolLate` and `OnHand` of each line; `CostLineState.Late` and
    `PoolLate` hold the later values. A late cost at the receipt's own location (decision 26) stays base value and is shared out as
    *Forwarding* says.
    - *The pass* (`CostWork.ShareLate`). A notice changes the late part of the line it names, and the lines from there on are worked
      out again until the late part is what it was. Each changed line is one entry in `Shares`, posted against its own
      account and dated max(notice, movement). At most 500 lines per batch, and no more once it has touched 2,500 names (as in
      *Forwarding*; a line of an order costs five); the next line waits in `CostState.Forwarding`, and the item is pending
      until it is done. A movement or notice given by hand meanwhile joins the pass.
    - *A reversed customer return* gives the shipment's account its cost and share; only what it takes beyond that, as the
      last goods in stock, goes to the item's adjustment account (`CostLineState.LateBeyond`, #929). The same holds after a change to FIFO (next point).
    - *Unchanged:* late cost rule 1, standard items, and members of a production cycle, whose settlement works out
      their pools with notices as base value.
    - *Books of before #923.* Nothing is corrected. The value in a pool is base, and a missing member means no late part. For a
      line without `OnHand` the quantity is worked out from the next line that has it, or from the pool (`CostWork.Before`).
      The lines read for that count towards the batch's 500: the search waits in the pass (`CostForwarding.Search`) and goes on in
      the next batch, and the quantity found stays in it (`CostForwarding.OnHand`). The next late cost on such a receipt searches again.
    - *A line changed after it was costed.* `CostState.ChangedTo` is the last movement with such a line, so that the cycle settlement
      reads `CostLineState` only up to there. Null for changes made before #923.
  - **Late costs for goods of before a change to FIFO** (costing.md, erratum #932; COST124–COST134, COST139–COST143; a known limit of the `fifo` opening value is #1075). A line costed on average opened no
    layer. A late cost that names one, by its revalue line or by a notice, is shared up to the change as for an average item, and
    what the goods on hand had of it goes to the change's layer as R (`CostWork.AddToChangedLayer`), from where *Forwarding*
    takes it on. The change is found in `inventory.method-change` (`MethodChangeState`); only such a late cost, or the
    reversal of a return of before the change, reads it.
    - *A notice, `openingValue` `carrying`:* the pass of the point above, which now ends at the change's line.
    - *A receipt at its own location, and every late cost with `openingValue` `fifo`:* the oldest takings after the goods,
      each by what was still out at the change (`CostWork.Give`). With `carrying` up to the quantity received. With `fifo` only up to the
      units the opening value did not count, so the movements are first read back from the change (`CostWork.ReadBack`).
      Goods that came back count as if they had never left, and takings of goods that a purchase receipt, transfer-in or output
      brought earlier are passed over: those left first (`CostEarlierGoods.Ahead`). To know them, the movements before the goods are
      read too, until a point where no more can be ahead.
    - *Goods that come back after the change* bring their part to their own layer, whether the late cost is costed before or after
      them (`CostWork.LateBroughtBack`, `BringBackAgain`). `CostLineState.SinceChange` holds what a line got since the change.
    - *Late-cost rule 1:* the takings of before the change get nothing. The revalue line costs what it was posted at, and when it is
      known how much had left, the batch corrects that against the line's own account: freight for the whole layer, a
      price difference for what is left of it (`CostApplied.LayerValues`).
    - *Where nothing was on hand at the change,* what no taking had goes to the item's adjustment account.
    - *Batches:* at most 500 lines, a movement never split. The rest waits in `CostState.Forwarding` with `CostForwarding.Earlier`, and
      the movements after a revalue line wait for it. The lines read back and the search for a quantity on hand share that limit
      (`CostWork.MayRead`). The names are those of *Forwarding*, one budget for all that a batch passes on: a movement for which too few
      are left waits for the next batch. A batch that costed nothing else reads one movement at least. Receipts whose late cost is still
      being shared out (#943, `Sharing`) go first; the change itself waits for them, as it does for all pending costs.
    - *By hand,* `cost.adjust` for the next movements is refused, `cost.source-pending`, while a price difference under rule 1 waits: the
      layer gets it for what was left when it was booked. `cost.adjust` without versions goes on with the pass.
    - *A customer's return of before the change that is reversed after it:* its goods leave from a layer. The shipment's account gets what
      the return cost at the change and what the layer gave those units since, at most what they cost; the item's
      adjustment account gets the rest (`CostWork.OffsetEarlierReturnReversal`).
      `CostLineState.TookAgain` on the shipment's line notes the layer's part, so that the same goods bring it back when the
      customer returns them again.
    - *The change's reversal* is refused, `item.moved-since-method-change`, after such a late cost: its revalue line is a
      movement of the item after the change.
    - *Known limit (#983):* books in which a member of a production cycle became FIFO before #979 refused that. A settlement of the
      cycle after the change puts its amount into the item's average pool, which is empty then. The stock account gets it and the
      layers do not, so the two differ by that amount.
    - *Books of before #932:* such a late cost stayed on the price-difference account, and nothing is corrected. A credit of it
      booked now is shared, so the stock is then too low by the credit; the spec says how a person corrects it.
  - **Notice numbering.** Several notices to one inbox in one command (one per date and 500 lines, #1005) are numbered
    together (`CostNotices.SendAll`); production costing uses it too, so two output dates no longer share a number.
    `CostNotices.Send` writes one notice of any length: only to an order, which reads nothing for a line.
  - **A long notice from before #1005** is applied in parts of 500 lines. It is a run of its own, and `CostInboxState.AppliedLines`
    says how many lines are in; it is null otherwise and then not stored, so other rows are as before. `Applied` moves on with
    the last part. The notice itself is not changed, and later ones are numbered behind it.
- **Close and pending.** `cost.pending` also blocks for an unapplied notice in the stream's inbox (args `item`,
  `location`, `date` of `pendingMinDate`, `notice`, the first unapplied notice of that date; MF109) and for a pending
  forwarding page; the `cost.pending` read shows the earliest of the next row, the inbox's `pendingMinDate` and the
  forwarding date.
- **The close rows** (`CostCloseRows`, #771, [ADR 0064](../../adr/0064-cost-pending-close-rows.md)). The close blocker reads
  the directory and 265 rows, `inventory.cost-posted`, `inventory.cost-reached` and `inventory.cost-notified`, and then only the
  items and locations they list: moved past their last costed movement on any date, or with a page or a notice left. Of each it
  reads the first movement past what the rows know to be costed, by its date, and nothing more when that is dated after the
  period and no page or notice is left. Of the others it reads the cost stream, the next movement row and, when a notice waits,
  the inbox. None of the rows is written by both postings and costing, so neither waits for the other. Two postings that move
  different items do wait for each other when they share an `inventory.cost-posted` row: 9 % of pairs of documents of 5 lines,
  32 % of 10 lines. A period close takes the movements dated before its first day out of the rows. They are costed as long as
  `cost.pending` works; nothing enforces yet that a later provider, such as a plugin's, keeps that blocker
  ([#909](https://github.com/integrated-ee/newday-erp/issues/909)). The next movement of an item and location brings it back. The
  worker's retry when a period opens, reopens or is soft-closed finds its work by the same rows.
- **Lot attributes** (spec manufacturing.md, "Lot dimensions", I-M7). `item.create` and `item.update` keep
  `lotAttributes` (width, thickness, length, weight; only for lot tracking, `item.lot-attributes-need-lots`) and
  `lengthIsQuantity`. The inbound line that creates a lot of such an item (stock receipt, purchase receipt, output, and
  every `StockPostings.Inbound` caller through `InboundStockLine.LotAttributes`) states every attribute, ≥ 0 with 6
  decimals and a width with at most 3 (`lot.attributes-required` with `missing`, `lot.attributes-invalid`); a later
  line of the lot leaves them out or repeats them exactly (`lot.attributes-conflict`). The movement line carries
  `lotAttributes` and the movement `lengthIsQuantity`.
- **The lot row** `inventory.lot/{company}:{item}:{lot}` (`StockLotState`) is a synchronous projection of
  `stock.movement-posted` and `lot.attributes-corrected` that **keeps its versions** (ADR 0036): movements fold into it
  without a version read (INV83 holds), and `LoadVersion` returns an earlier version. It keeps the attributes, the
  quantity per location (`Locations`) and the remaining length (the quantity on hand when `lengthIsQuantity`, else the
  length).
- **`lot.correct-attributes`** (`CorrectLotAttributes`, reason required, `lot.not-found`) emits
  `lot.attributes-corrected` on `inventory.lot-correction/{company}:{item}:{lot}`; the lot row folds it as its next
  version (version 1 is kept, MF233). No entry, no value change.
- **`stock.lots`** (`LotReads`): `itemNo` required (`query.parameter-required`), a comma-separated list of up to 20
  (`query.parameter-invalid`, args `max`), with `locationCode`, `widthMin/Max`, `thicknessMin/Max`, `lengthMin`,
  `weightMin/Max`, `availableOnly`. The list index `inventory.lot-width` has one entry per lot and location with stock,
  in the item's partition, keyed by the width in micrometres (12 digits), the lot and the location; a correction moves
  the entry in its commit. Since #492 (planning P2) a row also carries `unitCost`: for a `specific` item round6(the lot's own
  layer value ÷ its quantity), otherwise the stock stream's value ÷ quantity, null with nothing on hand; it is computed
  at read time from the stock stream by `LotCosts.UnitCost` (shared with Planning), so no event or replay changes; shown under
  the lot list's own read, as `stock.position` shows value and unit cost without a stricter scope (PE32). A page merges the items' partitions by that key (then item), reads at most 10 × limit
  entries, filters while scanning and continues from where it stopped. `lengthMin` compares the remaining length (with
  `availableOnly` on a `lengthIsQuantity` item, the available quantity). Since #517 the query's entity is `stock-lot` (`openField` `lotId`), `itemNo` may be left out when `locationCode` is given (the index also writes a `{company}|location:{code}` partition keyed by item, width and lot), and a row's reserved and available come from the stock stream: available = max(0, min(the lot's quantity at the location − the reservations of that lot, the stream's stock − everything reserved on the stream)) and reserved = the lot's quantity − available. A reservation without a lot is charged to no one lot, but it lowers the stream's unreserved stock, the cap of every lot, so it lowers a lot's available once the lot holds more than the stream has unreserved (PW86). By location alone the read pages that partition: with no other filter it reads one page of entries and builds only that page's rows (O(page), PW121); a width, thickness, length, weight or availability filter makes it a filtering scan within the scan budget (LU14).
- **Material reservations** (spec manufacturing.md, "Material reservations", I-M8). `stock.reservation-changed`
  (`StockReservationChanged`: item, location, order, component line, its lots, creation sequence) is appended to the
  stock stream, so a reservation change reads and writes the stream with a version read and serialises with movements.
  The stock fold keeps `Reservations` (one entry per order line with its lots), `Reserved`, `ReservedByLot` and
  `ReservationSequence`; it does not change `Version` (the movement count). The row
  `inventory.reservation/{company}:{item}:{location}:{order}:{line}` (`ReservationState`) is a synchronous projection of
  the event. A reservation lists its lots by lot, then the part without a lot (planning P3: an order's planned lots
  come first). `Set` and `Cuts` compare a reservation with the stored one whatever the order of its lots, so a
  reservation stored in the order before P3 (no lot first) gets no `StockReservationChanged` only to reorder it.
  `StockReservations` is the API the owning module uses: `Available` (on hand − reserved, in total and of a
  lot, plus the line's own), `Set`, `DrawDown` (the consumed lot, then no lot, then other lots in ordinal order) and
  `AddTo`.
  - Every outbound line (issue, transfer, and `StockPostings.Outbound`: shipments, purchase returns, consumptions) takes
    only what is available, `stock.reserved` (args `onHand`, `reserved`, `available`, the binding figures of the total or
    the lot); a consumption line passes `OutboundStockLine.OwnReservation`, its component line's reservation, which it
    may use too, and `OwnReservationKey` (order and component line; required with `OwnReservation`, planning throws
    `ArgumentException` without it). `StreamWork.CheckReserved` checks a command's lines
    in order: each draws its own reservation down by use (the consumed lot's part, then no lot, then other lots), lines
    with the same key share one reservation, and a line is accepted iff afterwards reserved ≤ on hand for the stream and
    for its lot (I-M8; manufacturing.md erratum E88, #515). The first `stock.reserved` names the first line past the
    bound.
  - A count is authoritative: when the counted stream's on hand falls below what is reserved (per lot or in total), the
    same commit cuts reservations, the counted lots first, then no lot, then any other, each newest first by creation
    sequence (`StockReservations.Cuts`).
- **Costing method change** (spec manufacturing.md section 7, I-M6, MF67–MF69; `CostingMethodChange.cs`).
  `item.change-costing-method` supports only `average` → `fifo` (else `item.method-change-not-supported`).
  [Manufacturing](Modules.Manufacturing.md) refuses it for a member of a production cycle (`item.cycle-method` on `to`). It needs
  every stream of the item (from the stock directory, also one at zero stock) settled, else `cost.pending` (field
  `itemNo`, args `item`, `location`): no movement after the cost position and no forwarding or inbox notice left
  (review M5, MF272); and no stream moved after the date. A sold-out stream whose pool still holds a value (a late cost
  after the last unit left) is settled: its `method-change` line restates that residue to the item's adjustment
  account instead (inventory against adjustment, `MethodChangeLocation.Residue`), so it starts FIFO with no layer at 0,
  and the reversal gives it back (review N2, erratum E19). With
  `openingValue` `carrying` the layer opens at the carrying amount and nothing posts; with `fifo` the date must be the
  first day of a financial year (`item.restatement-date-invalid`, args `date` and `yearStart`) and
  `restatementAccount` an equity account (`item.restatement-account-required` / `-invalid`). Per stream (zero-stock
  streams included) it posts a
  `method-change` movement (one line, quantity 0, valuation `MethodChange`, value = FIFO value − carrying) and, when
  that is not 0, an entry inventory (with the stock ref) against the restatement account; `CostingMethodChanged` goes
  to `inventory.method-change/{company}:{item}` (`MethodChangeState`, which records each stream's version and
  restatement), and the item is saved with the new method. Costing (`CostWork.ChangeMethod`, `CostFolds.Cost`) turns
  the pool plus the line's value into one layer of the line; reversed, the layers plus the line's value become the
  pool and their rows close. `item.reverse-costing-method-change` posts the negated restatement and returns to
  `average`, refused with `item.moved-since-method-change` (`itemNo`) once any stream moved, or got a late cost for earlier goods, after the change.
  Comparatives are not restated.
- **`item.costing-method-change-effect`** (`MethodChangeReads`, `?itemNo&date`, both required): per stream of the item,
  the quantity, carrying amount (actual cost on hand), FIFO value (the newest inbound lines covering on hand at their
  current actual cost, price differences included) and the difference, from the same `MethodChangeValues.At` the
  command uses.
- **`standard-cost.version-items`** (`VersionItemReads`, `?versionCode` required, MF180): list index
  `inventory.standard-cost-version-items`, one entry per item and cost version in the version's partition; per item
  its current standard (the active version's), the version's, and per location the revaluation activation would post,
  round(quantity × new standard) − the stream's value, as `standard-cost.activate` computes it. O(page) items plus the
  directory and each item's stock streams.
- **`cogs.adjustments`** (`CogsAdjustmentReads`, filters `from`, `to`, `itemNo`, `customerId`, MF185): when
  `cost.adjust` forwards a layer revaluation's share to a sale (an outbound take whose line names a party), it writes
  `inventory.cogs-adjustment/{company}:{CA no.}:{n}` (`CogsAdjustmentState`, once) with the entry date, account,
  amount, item, the shipment (the take's document and date), the customer and `earlierSale` as the journal line
  carries it. List index `inventory.cogs-adjustment-date` by posting date: O(page). Part-B adjustments of a sale's own
  outbound line (grouped offsets) are not listed.
- **Explain of forwarded shares** (MF179): `cost.applied` carries `Shares` (`CostForwardedShare`: the layer and the
  document that opened it, the take with its document and date, the amount and the source note), and
  `CostLineExplainer` adds a `cost.forwarded` fact per share. A notice line may carry a `Note` (`CostNoticeLine.Note`):
  production cost notices name the order, the output unit, the shared pool before and after and the output's
  attributed cost before and after.
- The read `stock.reservations` is not built yet.

## Late-cost rule and landed cost (manufacturing M3, #516)

Spec [manufacturing](../../specs/manufacturing.md) §8 and §13 (MF117, MF118, MF123–MF126, MF134, MF168, MF279,
errata E22, E29, E30, E34), decision 64.

- **`inventory.set-late-cost-rule`** (scope `inventory.setup`, `[RequiresReason]`) records a dated version of the
  company's late-cost rule in `inventory-late-cost-rule/{company}` (`LateCostRuleState`; no version means rule 1). A
  version starts after the last closed period and after the latest `price-difference` or `landed-cost` movement
  (sync row `inventory.late-cost-latest`), else `inventory.late-cost-rule-past` on `validFrom`; a rule other than 1 or 2
  is `inventory.late-cost-rule-invalid` on `rule`.
- **`StockPostings.Revalue`** takes `RevalueRequest.LandedCost`. A landed-cost request makes the movement kind
  `landed-cost` (new `StockMovementKind`, in the stock ledger's kind list); on FIFO or specific its provisional share
  is 0 and the line is always written. Under rule 2 a price-difference or landed-cost line is written even when
  nothing is on hand or the share is 0. The movement records `rule` when the company has a rule record. Each line
  records its own `landedCost` and `rule`: one `PlanRevalue` per document covers the matched takes and the charges,
  and a stream with both gets a `price-difference` row and then a `landed-cost` row (E36). A compensating request
  carries the original's rule (`RevalueRequest.Rule`; a charge or match recorded without one is rule 1), so a credit
  memo dated under rule 2 undoes a rule-1 invoice the rule-1 way (E40). `StockPostings.Revalue` returns, per request,
  the rule it followed on the movement date, also for a request that wrote no line.
- **Costing.** `CostWork.Revalue`: a landed-cost or rule-2 line on FIFO or specific adds the whole D to the receipt
  layer's R and forwards it to the layer's takes in the same batch (the movement batch now runs `ForwardAll`); its
  adjustment D − provisional posts against the line's price-difference account and vendor. On average under rule 2
  the receipt's units are a virtual layer: the stream's outbound and fixed lines after the receipt, cumulative up to
  the received quantity, net of what was brought back (a reversed shipment or, since #911, a reversed transfer gets no
  share; the goods of a reversed customer return count as out with their shipment again), are its takes (`ShareOut`; since #1069 also a
  reversed transfer or return for the units of the receipt it took), each forwarded round(D × T_j / q) − round(D × T_{j−1} / q) (COGS, WIP with a
  notice, or a transfer's destination), in several batches when there are many (*Forwarding*); the rest stays in the pool. A share forwarded to a sold-out average destination
  stays as that pool's residue (E30). Rule 1 on average keeps the on-hand share only, as before.
- **One entry per date.** A cost batch's forwarded shares dated on the batch's own date join its movement entry, so
  each `CA` number posts one entry per date (MF168).
- **Explain.** Forwarded shares carry the chains of what revalued the layer (`CostNotes`: hops separated by ` ⟶ `,
  independent chains by `; `, the oldest chains dropped past 2000 characters); the CA line explainer shows each chain's
  earlier hops (once each) as `cost.source` facts before the `cost.forwarded` fact (MF125, E42).
- **Method-change residue.** `CostingMethodChanged.streams[].residue` is the pool value the sold-out stream held
  (positive, as the spec says), for the change and its reversal alike (MF279); the reversal gives back the movement
  line's own value, so a negative residue is restated and reversed with its sign (E41); if the movement row is absent,
  the fallback preserves the recorded residue's sign rather than assuming positive (#528).
- **Items.** `inventory.create-item` and `inventory.update-item` take `defaultBomAlternative` (Manufacturing).

## Lot traceability (manufacturing M5, #524)

What increment M5 adds (spec [manufacturing](../../specs/manufacturing.md) §15, MF150–MF159, MF170, MF182, §17
lot-trace read model, errata E66–E72; code `LotTrace.cs`, `LotTraceReads.cs`).

- **Edges.** A sync projection `inventory.trace-edge` (`TraceEdgeRow`) folded in the commit from
  `stock.movement-posted` and `stock.receipt-posted`; nothing else writes it, and replay rebuilds it (simulate writes
  none). Every movement line with a lot or serial gives an edge from its node (item + lot, or item + serial, each serial
  ±1) to a target: the production order (the line's cost object `production-order`) for consumption and output, the
  document otherwise (E68). Kinds: in = purchase receipt, stock receipt, opening receipt, count surplus, sales return,
  output; out = shipment, purchase return, issue, count shortage, consumption. Transfers, bin moves and subcontract
  receipts make no edge (E69), and the reversal of a transfer or bin move, known by having no offset account, asks for none
  (#922). A consumption or output line without a lot or serial makes an untracked edge to the
  order, so genealogy stays at order level. A reversal (same document number, opposite sign) adds to the edge it
  undoes and never creates one; quantity is summed, first date is the earliest and last date the latest, so a
  reversed edge (quantity 0) has the reversal as its last date (E72). The party (customer, vendor) is kept.
- **Index.** List index `inventory.trace-edges`, sorted by first date: each tracked edge in its node's partition (in or
  out), each production edge in its order's partition (the other direction), in an `all` set and, while its quantity
  is not 0, a `live` set.
- **Read `lot.trace`** (query on `LotTraceRow`, record link `item`). Filters `itemNo`, `lot` or `serial`, and the hidden
  `direction` (`forward`, the default, or `backward`), `maxDepth` (1–20, default 10) and `includeReversed`. Forward
  walks the out edges of the node; at a production order it lists the order's outputs and expands each output lot
  (backward: in edges, and at an order its consumptions). A node met again in the walk is listed with `repeat` and
  not expanded; a node that is its own ancestor with `cycle` (MF154). Reversed edges are left out unless
  `includeReversed`; untracked and reversed rows are never expanded. Party names come from the chained slot
  `inventory.party-names` (`InventorySlots.PartyNames`) over committed reads. Refusals: `trace.item-not-tracked` on
  `itemNo` (unknown item or tracking none), `trace.lot-not-found` on `lot` (or on `serial` for an unknown serial, or
  on `lot` when neither is given), `trace.depth-invalid` on `maxDepth`, `query.parameter-invalid` on `direction`.
- **Paging (E71).** Depth-first over a stack of index cursors. The page cursor (`t1.` + a hash of the request + the
  deflated stack and the expanded nodes that can be reached again) resumes exactly, so pages of any size put together
  are the whole trace with the same marks. A second projection, `inventory.trace-degree` (`TraceDegreeRow`, folded from
  `stock.movement-posted`), records per node whether it went into or came out of more than one order, and per order
  whether it consumed or output more than one tracked node; a node reached through one order with one such counterpart
  is reached only once, so it never enters the cursor (MF155's cursor stays under 2 KB). A cursor over 6 KB is not given:
  the read is refused `trace.cursor-too-large` on `maxDepth`.
- **The cursor is input.** Each frame's partition must equal the one rebuilt from the caller's company, the request and
  the node or order it names (only the rebuilt one is read, so a cursor cannot reach another company's edges); frames
  alternate node and order from the start node with depths 1..k, k ≤ `maxDepth`, each naming a node or order of the
  caller's company, owner rows in walk order; the row count is at most 2^31−1; the expanded set is distinct, in order
  and bounded (4,096 nodes, 64 K characters); the text is capped at 6 KB and its inflated body at 256 KB. Anything else, and a cursor of another request, is refused
  `trace.cursor-invalid` on `after` (400, never a 500).
- **Read bound.** A page of n rows reads at most 4×(n+1)+20+2×maxDepth states: the item and lot or serial, index rows in
  chunks of 1, 2, 4, … per frame (never more than the page still needs plus one), and at most two degree rows per
  expanded node (an order's once per page).
- **Fold.** Each event's contributions are computed once and grouped by row, so a posting of many lines folds in linear
  time. A production row's `documentNo` is its order (E68).
## Cyclic production contracts (manufacturing M3b, #522)

Spec [manufacturing](../../specs/manufacturing.md), "Cyclic production (M3b)", decisions 57–80, errata E58–E64.

- **Contracts** (`CycleContracts.cs`): the command `cost.settle-cycle` (`SettleCostCycle`: `cycleKey`, `period` as the
  month's first day, optional `useFixedValues`; scope `cost.adjust`), the event `cost.cycle-settled` (`CostCycleSettled`,
  with `Equations` for explain), the records `cost-cycle/{company}:{key}:{yyyy-MM}` (`CostCycleState`),
  `cost-cycle-stream/{company}:{item}:{location}:{yyyy-MM}` (`CostCycleStreamState`, with the scan marks
  `ScanVersion`, `LaterVersions`, `ScanNotice` and `LaterNotices` of decision 100, #788: where its run's scan of
  movement rows and applied notices ended, so the next period's build starts there; null on a row written before #788)
  and
  `cost-cycle-order/{company}:{member}:{yyyy-MM}:{order}` (`CostCycleOrderRow`), the read rows `CycleChangedMemberRow` (`cost.cycle-changed-members`, #983; Manufacturing fills it), `CostCycleRow` and
  `CostCycleSystemRow`, the error codes (`CycleErrors`, en and et texts) and the notice conventions (source
  `cycle:{key}:{period}`, notes `{kind}@{item}|{location}`). Manufacturing registers the handler, records and reads.
- **Slots.** `inventory.cycle-members` (`InventorySlots.CycleMembers`, chained, default false): is an item a member of a
  production cycle. `inventory.cycle-plans` (`InventorySlots.CyclePlans`, chained, default none): the settlements the
  costing worker's period-end pass sends.
- **Members' late costs** (decision 59). `StockPostings.PlanRevalue` always writes the revalue line of a cycle member
  (even with nothing on hand), and a line whose movement is dated later than the charge carries `ChargeDate` (new
  `StockMovementLine.ChargeDate`), so the settlement counts it in the charge's month. `CostWork.Revalue` does not
  forward rule 2's share of a member: the row's actual equals its provisional and the settlement takes the whole amount
  into K.
- **Worker.** `CostingWorker.SettleCyclesAsync(today)`: for each company the worker has seen (from the
  `stock.movement-posted` and `cost.applied` events it handled) it asks `inventory.cycle-plans` and sends each
  `cost.settle-cycle` with a command id derived from company, key, period, fingerprint, cursor and the number of
  settlements so far (`CyclePlan.Settlements`), so a redelivery is a duplicate and inputs that return to earlier values are settled again (#1031); it returns a `CycleSettlementAttempt` per plan (committed, duplicate, up to date or refused). The worker has
  no clock: an internal overload takes the host's instant and works out each company's today in its time zone
  (`CompanyTime.Zone`, `CompanyTime.Today`), and takes more companies to settle.
- **`CycleCostEvents.PoolRevaluation`** builds the `cost.applied` a cycle settlement emits on a member stream (no lines,
  position unchanged, `PoolRevaluation` and `Revaluation` = the pool's change, pending forwarding kept), so Manufacturing
  never builds Inventory's event by hand. `cost.cycle-history-too-long` (E79) is one of `CycleErrors`.
- **Hosted pass.** While `CostingService` holds the `inventory.costing` lease it runs the cycle pass next to its event loop,
  when it gets the lease and then every `Costing:CyclePassInterval` (default 15 minutes; zero turns it off; for its bounds
  see *The pass over the pending items*): for each tenant the `TenancyGuard` serves and each tenant it has seen, it finds
  the companies with a `inventory.cost-cycle-order` index row
  (one read per company, so a restart forgets none) and calls the pass with `TimeProvider`'s now. Outcomes are logged
  (5306 settled or duplicate, 5307 refused, e.g. singular or negative, which leaves the close blocked; 5308 a failed
  pass, retried on the next tick). Test: `CycleSettlementHostTests` (Host.Tests).

## Events

`stock.receipt-posted`, `stock.issue-posted`, `stock.transfer-posted`, `stock.bins-moved`, `stock.count-posted` and
`stock.document-reversed` on the document stream;
`stock.movement-posted` (signed lines, `FirstOfStream`, `FirstOfItem`, `Version`) on the stock stream; a `revalue`
line carries `Difference` (D, part B). `cost.applied` (range, movement and entry date, `CA` number, one
`CostAppliedLine` per movement line with its document, `LayersOpened`, `Dependants` to wake) on the cost stream. The
costing worker consumes `stock.movement-posted`, `cost.applied`, any other event that names stock streams to wake
(`ICostDependants`, such as `production.cost-applied`) and the period events.

## Read side

| Read | Kind | Source |
|---|---|---|
| `item` | record + lookup | item record with `lotAttributes`, `lengthIsQuantity` and `methodChangedOn` (from the costing method change state); related lists on-hand, stock ledger, *Lots* (`stock.lots`) and, from Manufacturing, *Production orders* and *Reserved for production*; actions Edit (`item.update`, prefilled with `lotAttributes` too), *Change costing method* (average items: posting date today, to FIFO) and *Reverse costing method change* (while `methodChangedOn` is set) (#517) |
| `item.list` | query | item list index; search `no`, `description`; sort `no`; filters `tracking`, `costingMethod`, `blocked` |
| `location`, `location.list` | record + lookup, query | location record (with bins, action Edit, related list *Lots* by `locationCode`, #517), list index; filter `blocked` |
| `stock-lot` | record, id = `{item}:{lot}` | a lot: its attributes (version history), per location on hand, reserved and available; action *Correct dimensions* (`lot.correct-attributes`) while the item has lot attributes (#517); looks up the raw route id before falling back to `Uri.UnescapeDataString` so literal `%` in a lot id is not double-unescaped while `%2F` still resolves (#535) |
| `bin` | lookup, filter `locationCode` | the location's unblocked bins |
| `lot` | lookup, filter `itemNo` | lot lookup index (lots on hand) |
| `stock-document` | record + lookup | document stream; action Reverse while posted; journal shown; a transfer's destination and `ToBin`, a count's date, counters, approver, reason, book and counted quantities, and the hidden `[Warnings]` member (`count.approver-is-counter`), shown by the web as a notice (#517) |
| `stock.document-list` | query, newest first | filters `kind`, `locationCode` (either location of a transfer), `itemNo`, `reversed`; range `postingDate` |
| `stock.on-hand` | query | on-hand rows with the item description; search `itemNo`, `description`; filters `itemNo`, `locationCode`, `bin`, `lot`, `serial`; `openField` `itemNo` (a row opens the item) |
| `stock.position` | query | stock streams: quantity, value (provisional + adjustment total), unit cost (6 decimals, empty at 0), `costPending`; `openField` `itemNo` |
| `stock.ledger` | query | movement rows, newest first or (`sort=postingDate`) oldest first; search; filters `itemNo`, `locationCode`, `documentNo`; range `postingDate` (the old hidden `from`/`to` are gone); `cost` (signed actual cost, empty while pending) and `costStatus`; `documentNo` is a `[Link]` to the document's record and the `openField`: from the kind for stock documents, receipts, shipments and returns; a reversal or price difference is resolved at read time through the chained slot `inventory.document-records`, once per distinct number of a page (a reversal: the first of stock document, receipt, shipment, purchase return, sales return that exists; a price difference: the purchase invoice or credit memo; none: no link). The page cursor is bound to partition, direction, range, search and filters (`ListIndexReads.PageAsync`) |
| `inventory-posting-setup.list` | query | posting setups by product group, action Edit on the record |
| `cost-version.list` | query, newest effective date first | the company's cost versions: code, description, effective date (search code and description) |
| `cost-version` | record | the version with its entries; related list `standard-cost.version-items`; actions *Activate all* (an `Each` action: one plan of `standard-cost.activate`, one step per row of `standard-cost.version-items?versionCode=$self&costingMethod=standard&active=false`) and, from Manufacturing, *Roll up* |
| `standard-cost.list` | query | items with a standard (or planned) cost: active version, from and total; filters `costingMethod`, `activeVersion` (picker `cost-version`) |
| `standard-cost.version-items` | query, `versionCode` required | the version's entries with the active standard, on-hand quantity and the revaluation activating would post; refuses a request without `versionCode` (`query.invalid-filter`); an unknown version is an empty list |
| `standard-cost` | record, id = item no. | the item's entries per version (single-level and rolled-up elements, cost sheet); actions *Set standard cost*, *Activate* |
| `cost.layers` | query, `itemNo` and `locationCode` | a FIFO item's open layers oldest first, each with its base value and, from the page's layer rows, the later costs left (R); an average item's pool as one row |
| `cost.pending` | query | from the directory: each item and location with cost pending, its first pending version and date (the close workbench's list) |
| `inventory-posting-setup` | record, id = product group | setup record, its `UnreferencedBalance` from `IExplainService.StockBalancesAsync` and the warning `inventory.unreferenced-balance` (a `[Hidden, Warnings]` member, shown as a notice since #517) |
| `inventory.setup-warnings` | query | `inventory.setup-not-applied` for each pack setup (`InventorySlots.PackSetups`) the company lacks, read over committed state (`ReadScope.Committed`, else a state store or host service that is the kernel; the query fails rather than answers empty when the host has none). The warning names the adjustment account when it is unusable (missing, blocked or without direct posting), else the inventory account |

Every list page reads O(page) states. The `inventory-posting-setup` record is the exception by design: each view
totals its inventory account by stock reference (`StockBalancesAsync`) to show the unreferenced part, so its cost grows
with the account's lines (one aggregate query on PostgreSQL); it is a setup page, opened rarely. The standard-cost and cost-version lists are list indexes partitioned by company and by
`activeVersion`/version (`InventoryOperationsReads.cs`); *Activate all* runs as one plan, so its size is bounded by the
kernel's plan limit (`limits.planMaxSteps`). Views (`InventoryViews.cs`): the *Inventory* section's grids in
navigation order, each naming the filters its bar shows, and thin form views (generated layout) for receipts, posting
setup, cost versions and standard costs; on-hand, position and ledger say `create: false`
(docs/specs/operations-web.md). Explain: `InventoryLineExplainer` adds `stock.item`, `stock.location`,
`stock.document` and `stock.kind` to every line with a stock reference; `CostLineExplainer` adds to a `CA` line the
batch (`cost.batch`) and each movement with a nonzero adjustment, its provisional and actual cost and takes
(`cost.movement`).

**Record existence probe (#745).** `stock-lot` declares `RecordReadDefinition.Locate`: it finds the lot row the way the
read does (`FindLotAsync`, shared by both: the id `{item}:{lot}` as sent, then unescaped), so a provenance source or the
activity log's record filter that names a lot reads that one row, never the full read. The other inventory records use
the kernel's key-form probe (their ids are codes or numbers in the key form).

## Extension points

| Slot | Declared by | Default | Filled by |
|---|---|---|---|
| `account.uses` (`FinanceSlots.AccountUses`) | finance | none | Inventory: every inventory account, use `inventory`, `NoDirectPosting` true |
| `inventory.pack-setups` (`InventorySlots.PackSetups`, chained) | inventory | none | Localization.EE: GOODS → 1500 / 4000 from pack version 12 |
| `inventory.registered` (`InventorySlots.Registered`, chained) | inventory | false | Inventory: true. A pack skips its inventory steps without the module |
| `company.member` (`KernelSlots.CompanyMember`, chained) | kernel | null | Host identity: active or revoked membership. Read by `stock.post-count` for `countedBy` |
| `period.close-blockers` (`PeriodSlots.CloseBlockers`, chained) | kernel | none | Inventory: a hard `cost.pending` blocker per item and location whose first pending movement is dated on or before the period's end (subject `{item}:{location}`, suggests `cost.adjust`). It finds them by the close rows (ADR 0064). It reads by version the directory, the costing's own rows and, unless a listed item and location moved only after the period, its cost stream and inbox; it reads by value what postings write (which items and locations are pending, and the date of the first pending movement). So a batch, a new stream or a posting that makes an item and location pending reruns the close, and a posting to one that is pending already does not |
| `inventory.document-sources` (`InventorySlots.DocumentSources`, chained) | inventory | null | Orders: a purchase receipt number → `purchase.reverse-receipt`, a shipment number → `sales.reverse-shipment` (O2). `stock.reverse` of such a number is refused `stock.reverse-through-source` (args `no`, `command`). A later provider keeps the command (#909) |
| `inventory.document-records` (`InventorySlots.DocumentRecords`, chained, `StockDocumentRecordRequest`) | inventory | null | Inventory first: a reversal of an existing stock document → `stock-document`; then Orders (`LedgerDocumentRecords`): a reversal → `purchase-receipt`, `sales-shipment`, `purchase-return` or `sales-return`, a price difference → `purchase-invoice` or `purchase-credit-memo`, whichever stream exists. Asked by the stock ledger over committed reads (spec operations-web, erratum M1) |
| `inventory.party-names` (`InventorySlots.PartyNames`, chained, `StockPartyNameRequest`) | inventory | null | Orders (`TracePartyNames`): a customer or vendor name for `lot.trace` rows (M5) |

**Posting API for other modules (#139, spec orders I1–I5).** `StockPostings` lets a module that owns its own document
post stock in its own command, with the same checks and folds as a stock document: `Inbound` (receipt lines with
party and adjustment account; movement kind `purchase-receipt`), `ReverseInbound` (fixed to the original lines; for the
difference of a standard item's line the caller gives what the line moved as `ReversedStockLine.MovedValue`, otherwise its
movement row is read; a caller that needs no difference says so and nothing is read, #922) and
`Revalue` (value-only lines of quantity 0, kind `price-difference` / line kind `revalue`, naming the inbound line they
revalue; each share is round(D × min(Q, q) / q, 2), where Q is what the call's earlier requests left of the stream's
units on hand, never below −value; an optional `Limit` caps it at the magnitude and sign of the share it undoes; dated
the later of the document date and the stream's last movement, and refused with the typed period error when that date
is in a closed period). Each returns the events and the inventory journal lines (`PostedStockLine.InventoryLine`)
for the caller's entry. O2 added `Outbound` (`OutboundStockLine`: item, location, quantity, bin/lot/serials, the offset account and
dimensions, party, the JSON path of the document line and the field item, location and setup errors name, and an
optional adjustment account; valued at the stream's average in line order, the line that takes the last unit takes
what is left; valuation `outbound`, movement kind `shipment`, `stock.insufficient` on the line's quantity) and
`ReverseOutbound` (each original line back at its own value, valuation `follows` paired to it, errors on the caller's
field). The line facts know the document kind `shipment`. O3 (#139): `Inbound` lines may name `Follows` (a sales
return: valuation `follows` paired to the shipment's line, movement kind `sales-return`), and `OutboundFixed`
(`FixedOutboundStockLine`) takes stock out `fixed` to a paired line at a given value, capped at what the stream holds
(a purchase return, kind `purchase-return`). `StockMovementKind` gained `PurchaseReturn` and `SalesReturn` (line facts
"purchase-return", "sales-return"). `StockMovementLine` gained `Party` and `AdjustmentAccount`. The stock fold writes a zero
quantity or value as `0` (not `0.00`), so replaying gives identical state text.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: every stock document (kind `stock.movement`, ST: receipt, issue, transfer from its from-location, bin move, count on its count date, costing-method change and its reversal), `cost.adjust` (`cost.adjustment`, CA) and `standard-cost.activate` (`standard-cost.revaluation`, SV), through the helper `InventoryNumberSeries.For` that Manufacturing uses too. Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

**Costing worker** (`CostingWorker`, run by the hosted `CostingService` that `InventoryServer` registers through
`IHostedModule` when the PostgreSQL kernel runs). An `EventSubscriber` named `inventory.costing`, one instance at a time
under the `SubscriberLease` of the same name, polls the log (`Costing:PollInterval`, default 100 ms) and hands each
event to the worker of the tenant whose command committed it (`PostgresKernel.FindTenantAsync`, which does not restore the
command, so one that this version cannot read holds up nothing, #998). For `stock.movement-posted` past
the position it costs that item and location; for `cost.applied` it continues it and wakes its dependants; for
`period.opened`, `period.soft-closed` and `period.reopened` it retries every pending item and location. Each batch is
`cost.adjust(position + 1, newest row, at most + 999)` under a derived id
(`DerivedIds.For(tenant, "inventory.cost-batch", company, item, location, from, to)`), sent as the system actor
`inventory.costing`; it continues on committed, duplicate and `cost.stale-batch`, and stops on any other refusal
(logged; the item stays pending). Part C: before the rows it sends a pending forwarding page (`cost.adjust` with no
versions, id from `inventory.cost-forward` and the version of the item's cost stream), then the inbox's next run of notices when
`ItemCostSequence` puts it before the next row or no row is left (`cost.adjust` with `sources`, id from
`inventory.cost-notices`, the run, which ends with its date and before a notice that waits for a movement, and the same version).
Every batch is one more event of the item's cost, so that version tells a batch from the one before, also when it goes on at the
same place: a layer that waits again at the same take (#976), an average item's pass that still searches for the quantity on hand
(#923), the next 500 lines of a long notice (#1005). An event that
implements `ICostDependants` (a `production.cost-applied` that sent notices to output streams) wakes the streams it
names. It reads committed state only and takes no locks; redelivery, a second worker or a
crash end only in skips, duplicates and stale refusals.

**One server costs (#906).** Before every command, once what it needs was read, the worker asks through
`CostingWorker.BeforeStep` whether its server still has the lease; the service sets it. When the lease is gone, the event
loop and both passes stop, and all three start again under the next lease ([Host](Host.md), *Subscriber leases*). That is
no failed attempt. The event that was not finished comes again, and its batches go on where they stopped.

**Reads per batch (#786).** `cost.adjust`, the worker's own read and `CostCloseBlockers.Pending` name the streams they
nearly always read ahead (`IReadContext.Prefetch`, [ADR 0047](../../adr/0047-prefetch-hint.md)): company, item, location,
cost stream, cost inbox, period calendar and the batch's first movement rows; the blocker its close rows and the directory,
then the items and locations they list, 200 at a time.
`StockPostings.Prefetch` does the same for the items, locations and stock streams of a posting. After a committed batch of
movements that left nothing to cost (it reached the newest movement the worker's read found, below the 500th; that read
found no notice and no forwarding page; the batch left no forwarding page and sent its own stream no notice), the worker
does not read the item and location again, and it does not read when that batch's own `cost.applied` arrives (spec costing.md, erratum of 22 Dec 2026). This is safe
because everything that can give it new work (a movement, a notice, a period event) commits an event of its own, which
the subscriber delivers after the batch and which is read for. The one exception is an event skipped after a failure
(*Failures*). The memory is one command id per item and location, in the process only: after a restart, or for any other
`cost.applied`, the worker reads as before. The pass over the pending items shares it with the events and always reads; in
whatever order the two act on an item the memory stays true, because it speaks of one batch. `ForgetCaughtUp(result)` drops it for the streams a committed result sent
notices to, for a host that needs the next event of such a stream, whichever it is, to find a notice another worker just
sent (the demo tool). `StockPostings.Prefetch` names at most the first 500 items and locations of a posting.

**The pass over the pending items (#924, spec costing.md, erratum of 22 Dec 2026, *Pending items are tried again*).** Events
alone leave an item behind when its event has passed: after a failure, or when an earlier version did not go on. So
`CostingWorker.CostPendingAsync(companies, attempts)` tries every item and location that the close rows list as pending
(`CostCloseBlockers.Pending`), on whatever date, with the same loop, batches and ids as after an event; the amounts do not
depend on which of the two costed an item. `CostingService` runs it while it holds the lease, at the start and then every
`Costing:PendingPassInterval` (default 15 minutes; zero: no pass at all, also not at the start), beside its event loop and
with the same worker per tenant. This interval and that of the cycle pass are zero or from 100 ms to one day, and
`Costing:PollInterval` is at most a day. They are read when the host makes the service, and with any other value the server
does not start; the failure names the setting (a number alone counts days, so `60` is 60 days). The lease is given back when
the event loop and both passes have ended.

The companies of a pass are those with a close row `inventory.cost-posted` (one read per company, so a restart forgets
none), archived ones too; each one's tenant is that of the command that created it (found the same way), and only the tenants that
`TenancyGuard` serves have their turn. A company whose creation has no audit record is left out with a warning (event 5312). To find a company and its tenant takes three small reads. Its list is one more, also when nothing is pending; then
each listed item costs one, and one after each batch that may have left something. An item that waits for a period or for
another item's cost takes one look: its refusal is neither stored nor logged above Debug. The log names what a pass costed
(5311) and every item that failed, with its location and company (5309); when the pass itself fails, for example because
the database is away, that is event 5310. A failed pass is not repeated before the next one. A server that has lost its
lease ends its pass before the next batch (#906). A batch that was under way can meet the same one of the next server: the
derived ids and the version check still cost each movement once (COST120).

**Failures (review of PR #480, M1).** A `cost.adjust` that throws never holds the subscriber. `CostingService`
counts failed attempts per event (stream and version, in memory, like the documents worker's `RenderRetries`): a
failure that passes, or any other of the database (`SubscriberFailures.PassesOrIsOfTheDatabase`, [Host](Host.md): a conflict, a
time limit, an error of the database; also wrapped), is delivered again after a backoff, at most 3 attempts; any other failure
gets 1. Then the event is skipped and logged at Error (EventId 5305), once for every
item and location that failed on it, with the company, the event and its log position. Such an item stays cost pending, so the
`cost.pending` blocker still shows it, and the next pass over the pending items, its next movement or a period event tries
it again. That holds also for a dependant whose own re-read was left out because its last batch had left nothing (#786): the
read could have found the notice, so without it the notice waits for one of the three. `cost.pending` counts unapplied
notices, so the close stays blocked until then.

One that fails does not hold the others (#927). A pass, a period event's list, a `cost.applied`'s own item and dependants,
and the notices of a production event each give every item and location its turn; what failed is thrown at the end, one
failure as its `CostingFailedException`, several as an `AggregateException` of these. The event is delivered again when any
of them may pass, and the attempts sent are logged also when something failed. Only three things end the work at once: a
server that stops, a lease that is lost (#906), and a database that cannot be reached. A command or a lock that timed out is
that item's own failure, but the database's client calls it transient as it does a lost connection, so after such an error
the worker asks the database with an empty read and goes on while it answers. What fails as the server stops or as the lease
is lost is no attempt: the event counts as not delivered, and the next server gets it again.

A pool emptied below what a line takes, or a FIFO stream without a layer to take from, is a bug guard
(`InvalidOperationException`), handled as such a failure.

**First catch-up.** A new subscriber starts from the beginning of the log, so it replays every historical
`period.opened`, `period.soft-closed` and `period.reopened` and reads the close rows each time: O(period events × items and
locations with cost pending) committed reads, once. The pass at the start runs beside it over the same items; what both
send has the same ids, so the second is a duplicate or stale and the loop goes on.

## Invariants

- Inventory account balance with a stock reference = value of the stock on hand, per stock reference; every inventory
  line has one (`InventoryPropertyTests`).
- Replaying the events rebuilds identical stock, document and on-hand state; a bucket never goes negative.
- Quantities and values sum per stock stream to the movements; the issue values of a stream sum to what left it.
- A transfer or bin move changes no company total of quantity or value; a transfer's in-line equals its out-line; a
  bin move leaves every stream's value unchanged; a count's difference posts exactly its value against the adjustment
  account; reversing any document restores the quantities (A2 property tests).
- Everything that can be posted can be reversed: the reversal of a document that moves goods or production touches at most as
  many names as its posting, so it fits under the same plan limit ([inventory](../../specs/inventory.md), *Reversal*, #922).
  `ReversalFitsTests` and `ReversalFitsPostgresTests` hold it for every kind of document, tracking and costing method, and fail
  for a new `StockMovementKind` that has no row there. Two reversals need more (`ReversalReadsTests`). One that posts a
  difference its posting did not have (a changed standard, or stock that no longer holds the value) reads the name of each
  adjustment account it goes to; without a difference the name is not read (`JournalLines.Offset`). One of time with fixed
  overhead hours reads two rows of each later month with hours of the same rule. A plugin or decision rule that reads more at a
  reversal is outside it.
- An inventory account allows no direct posting and cannot be turned back (INV32, `account.in-use`).
- Costing (part B): once the worker has caught up, inventory balance per stock reference = provisional value +
  adjustment total = the cost stream's pool or layers; running it twice changes nothing; replaying the cost events
  rebuilds identical cost state; average adjustments of `revalue` lines are zero (`CostingPropertyTests`).
- `cost.adjust` never reads or writes a stock, serial, lot or document stream (COST71), nor an order or posting
  record (MF165).
- A batch of the costing worker takes no named lock that a posting takes, the kernel's projection rows included
  (`CostingLocksTests`; on PostgreSQL by the locks each commit holds). The only rows both write are the ledger's account
  balances, last in a commit and without a named lock (ADR 0029); there a batch that posts a `CA` entry and a posting can wait
  for each other.
- The close rows find exactly the items and locations that a scan of every one that ever moved finds pending, after postings,
  reversals, transfers, batches, notices, pages, closes and reopens in any order, a rebuild and a first start
  (`CostCloseRowsTests`, `CostCloseRowsPostgresTests`, `CostPendingOpenSet*`, and with production `CostCloseRowsNotice*`).
- Costing (part C): every layer's R left = R − round(R × taken / in); inventory per stock reference = Σ (base left +
  R left); the values do not depend on when the workers run (MF84, MF76, MF114; `M2PropertyTests`).

The scenarios are INV1–INV104 of parts A1 and A2 in `tests/NewDay.Modules.Inventory.Tests` (A2 under `A2/`),
INV110–INV117 (#922) in `tests/NewDay.Modules.Manufacturing.Tests/ReversalFits`, where orders and production are at hand, and
COST1–COST74 of part B (under `B/`). The host scenarios, COST75 (the hosted worker posts `CA-1` with nobody sending
`cost.adjust`) and M1 (a throwing `cost.adjust` is logged and skipped), are in `tests/NewDay.Host.Tests/CostingHostTests.cs`.
COST110–COST120 (pending items are tried again; `B/PendingRetry*Tests.cs`, with `B/PendingPass*Tests.cs` for the pass beside
the events of the same worker and `B/PassIntervalTests.cs` for the bounds of the intervals) are here too; what the hosted
pass logs, which tenants it serves and what a stop leaves to the next server is in
`tests/NewDay.Host.Tests/PendingPassHostTests.cs`, and COST121 (a database an earlier version left stuck) in
`tests/NewDay.Modules.Manufacturing.Tests/ItemNotice/StuckItemUpgradePostgresTests.cs`.

## Archived companies (#699)

[company-archive](../../specs/company-archive.md) CA43: the cycle pass of `CostingWorker` (cyclic production contracts settled when their cycle ends) leaves an
archived company out: its cycle plans are not asked for. Costing that follows a committed movement is not stopped (CA46),
whether its event or the pass over the pending items finds it (COST110).

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") to `cost.adjust` is not a Refused outcome (which
would leave the item and location pending until something else tries it, and period close blocked): `CostingWorker` throws
`TransientResultException`, wrapped in `CostingFailedException` like any failure of the loop, and the costing service
counts it as transient (delivered again up to `TransientAttempts`). In the pass over the pending items it is that item's
failure, for the next pass to try again. The cycle settlement pass throws it the same way for `cost.settle-cycle`, so the
pass runs again on its next tick.

## Known limits and follow-ups

- Costing has no month-end default list of commands allowed in a soft-closed period (costing.md open question 6); a
  `CA` entry dates into the next open period unless the soft close allows `cost.adjust`.
- A company that never closes a period keeps every item and location it ever moved in the close rows, and its postings get
  slower with them (ADR 0064 has the figures). The `cost.pending` list still walks the directory.
- Costs pending after a period do not block its close, but the close reads the date of one movement of each such item and
  location. With more than some 4,700 of them it is refused `kernel.plan-too-large` until the worker has costed some.
- A document posted before #922 (22 Dec 2026) can still be too large to reverse: a receipt of standard items close to the
  limit, or any document from before the limit came (16 Dec 2026). So can a document close to the limit in the two cases named
  under *Invariants*. `stock.reverse` is then refused `kernel.plan-too-large` and
  writes nothing. The operator raises `Kernel:MaxPlanFootprint` for that one reversal, to 7,800 at most, and sets it back. The
  goods of a transfer can also go back with two ordinary transfers.
- The bin pickers of a transfer line filter by the form's `locationCode`, which a transfer does not have; they are not
  yet bound to `fromLocationCode`/`toLocationCode`.
- The list filters have no picker lookups yet (the filter-pickers contract pins which lists have them).
- With every shipped module, creating a company and applying the Estonian pack version 12 in one plan takes 102
  steps; the plan limit is 250 since ADR 0032 (consequences).
- M5 (#524): a trace with many nodes reachable by several paths (a wide lattice) can hit the 6 KB cursor limit and is
  refused `trace.cursor-too-large`; read it with a smaller `maxDepth`. Bin moves and transfers are not traced (E69).

## Accent-insensitive lookups (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the item, location, lot, document and cost version lookups raised their definition version to 2
and are rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).
