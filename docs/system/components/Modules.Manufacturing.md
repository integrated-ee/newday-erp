# Modules.Manufacturing (`src/NewDay.Modules.Manufacturing`)

> Manufacturing master data and the standard cost roll-up (increment M1, #150): work centers with versioned rates,
> overhead rules, BOMs and routings with versions and certification, the production graph with its cycles, the
> manufacturing posting setup and settings, and `standard-cost.roll-up`. It does not post to the ledger in M1:
> production orders, consumption, output and variances come with M2 and later. People use it through the generated
> pages, agents through MCP. It depends on Finance (accounts, dimensions, account uses), Inventory (items, the standard
> cost streams it writes through `StandardCosts.RolledUp`) and Orders/Purchasing (the subcontractor vendor). None of
> them depends on it. Country-neutral; `Localization.EE` adds its pack's accounts, setups and series (v17).

**Specs:** [manufacturing](../../specs/manufacturing.md) §2–§3 (MF1–MF32), "Localization". **ADRs:**
[0034](../../adr/0034-manufacturing.md) (manufacturing and standard cost), [0038](../../adr/0038-internal-records.md)
(internal records, the event-sourced cost row), [0039](../../adr/0039-explain-by-cost-object.md) (explain by cost object).
**Reference:** [commands and events](../reference/manufacturing.md) (generated).

## Concepts

- **Work center**: internal (labour and machine rates per hour, versioned by `validFrom`, append-only) or subcontract
  (a vendor, no rates). The rate on a date is the version with the greatest `validFrom` on or before it
  (`WorkCenterRates.On`).
- **Overhead rule**: versioned by `validFrom`. Its basis is `work-center-hour` (a rate per hour at one work center),
  `material-percent` (a % of material) or `per-unit` (a rate per unit). The last two are scoped to an item or a product
  group. Each rule names an absorption account.
- **BOM**: `bom/{company}:{item}:{alternative}` (alternative `1` in M1). Each version is `draft`, then `certified`
  (immutable and usable), then `closed`. A version is `standard` (quantities per unit) or `co-product` (per batch,
  with outputs: co-product, by-product with a fixed value, or returned, which gives back one of the inputs).
- **Routing**: `routing/{company}:{item}`, with versions like BOMs. Operations name a work center with setup hours
  per standard lot, run hours per unit and a crew size, or, at a subcontract work center, a price per unit.
- **Version used on a date**: the certified (not closed) version with the greatest `validFrom` on or before the date
  (`BomHandlers.Used`).
- **Production graph**: one row per item, with `MadeFrom` (the components of every BOM version ever certified),
  `UsedIn` and `Cycle`. Edges are append-only: closing or replacing a version never removes one, so a cycle once formed
  stays. A standard BOM's item is made from each component; in a co-product BOM each co-product is made from each input,
  a `returned` output only from the component it returns, and a by-product from nothing. A cycle is a strongly connected set of items that are not standard; a standard item cuts every loop
  through it (decision 40). The cycle key is the lowest member, and `FormedOn` is the valid-from of the BOM version
  that closed the loop.

## Streams and state

| Stream | State | Fold |
|---|---|---|
| `manufacturing.work-center/{company}:{code}` | `WorkCenterState` (record, versioned) | `Decision.Save` |
| `manufacturing.overhead-rule/{company}:{code}` | `OverheadRuleState`: versions sorted by `validFrom` (record) | `Decision.Save` |
| `manufacturing.posting-setup/{company}:{group}` | `ManufacturingPostingSetupState` (record) | `Decision.Save` |
| `manufacturing.settings/{company}` | `ManufacturingSettingsState` (record) | `Decision.Save` |
| `manufacturing.bom/{company}:{item}:{alternative}` | `BomState`: versions in first-saved order | `BomHandlers.Fold` |
| `manufacturing.routing/{company}:{item}` | `RoutingState` | `BomHandlers.Fold` |
| `manufacturing.production-graph-item/{company}:{item}` | `ProductionGraphItemRow` (record, saved by certify only; only rows that change, never an empty new row) | `Decision.Save` |
| `manufacturing.bom-where-used/{company}:{component}:{item}:{version}` | `BomWhereUsedState` (record: saved certified, saved again uncertified on close) | `Decision.Save` |

Derived rows: the record directory `manufacturing.overhead-rule-directory/{company}` (the rules' keys, which the
roll-up reads), and the record projection `manufacturing.account-uses/{company}` (every account a setup has named as
WIP, append-only). For Planning (#492) production orders also feed `manufacturing.production-open-components` and
`manufacturing.production-open-outputs` (`ProductionStreams.OpenComponentIndex`, `OpenOutputIndex`): one entry per
component line still to consume, and per output line still to report, of a draft or released order, partition
`{company}|{item}|{location}` (`OpenLinePartition`), the line number last in the key. The list indexes are `manufacturing.work-center-lookup` and `manufacturing.bom-where-used` (by
company, and by component).

## Commands

Master data (scope `manufacturing.setup`). None of these emits events: they are records.
- `work-center.create` / `work-center.update`: code, name, kind (fixed at creation), vendor (subcontract only:
  `work-center.vendor-required`, vendor not blocked), and rates (internal only: `work-center.rates-not-used`). Rates
  are the whole list: the stored versions are repeated unchanged and a new one is appended later
  (`work-center.rate-version-past` on `rates[i].validFrom`, `work-center.rate-invalid` on `rates[i].labourRate` or
  `.machineRate`). Dimensions are resolved through `DimensionSets.Resolve`.
- `overhead-rule.set`: appends a version. Like a work center's rates, versions are append-only: one that starts on or
  before the latest stored version, or changes a stored one, is refused `overhead-rule.version-past` (field
  `validFrom`, arg `lastValidFrom`). A stored version sent again unchanged does nothing; that check runs before the
  master-data checks, so a retry is a no-op even after the work center or the absorption account was blocked. It checks `overhead-rule.scope-required`
  and `overhead-rule.work-center-required`. The absorption account must have no other use (`account.in-use`), must
  exist, must not be blocked, and must allow direct posting.
- `manufacturing.set-posting-setup`: WIP plus nine variance accounts, the cost difference account and the abnormal loss
  account. WIP must exist, must not be blocked, and must allow no direct posting
  (`manufacturing.account-allows-direct-posting`, suggesting `account.update`). It may have no use other than
  Manufacturing's WIP. It is locked once set (`manufacturing.account-locked`). One WIP may serve several groups.
- `manufacturing.set-settings`: the applied labour and applied machine accounts (direct posting).

BOMs and routings (scope `manufacturing.setup`):
- `bom.save-version`: creates or replaces a draft. Refusals: `bom.lines-required`, `bom.quantity-invalid`
  (`lines[i].quantityPer`), `bom.scrap-invalid`, `item.not-found`, and `bom.version-certified` for a version that is no
  longer a draft. A co-product BOM's outputs are also checked: `bom.primary-output` (`outputs[0].itemNo` is the BOM's
  item), `bom.returned-component-invalid` (it names one of the inputs), `bom.fixed-value-required` (a by-product) and
  `bom.no-co-product`. Event `bom.version-saved`.
- `bom.certify`: draft only. A blocked component is refused (`item.blocked` on `lines[i].componentItemNo`). It adds
  the version's edges to the production graph (`ProductionGraph.Add`). A version that adds no new edge reads only its
  outputs' rows and changes nothing. Otherwise it walks only what the new edges reach along made-from edges of items
  that are not standard, and stops there unless a new edge's parent is reached; then it runs Tarjan over that set and
  the parents' old cycles. A cycle with a FIFO or specific member is refused (`bom.cycle-method`, args `item`, the
  lowest such member in ordinal order, and `path`, the same whatever the certify order). It saves the graph rows that
  change and the where-used records. Event `bom.version-certified` with `CertifiedBy` = the actor.
- `bom.close-version`: certified only (`bom.version-status-invalid`). The graph stays as it is; it marks the
  version's where-used records uncertified. Event `bom.version-closed`.
- `routing.save-version` / `routing.certify` / `routing.close-version`. Refusals: `routing.operations-required`,
  `routing.operation-no-invalid`, `routing.operation-duplicate`, and `routing.hours-not-used` /
  `routing.subcontract-price-not-used` on `operations[i]`. A work center must exist and not be blocked.
  `routing.version-certified` and `routing.not-found` both suggest `routing.save-version`.

Standard cost (scope `standard-cost.manage`):
- `standard-cost.roll-up` (`RollUp.Handle`), 1 to 500 items (`standard-cost.too-many-items`). It walks the BOM trees
  depth first, components first. An item is rolled when its standard BOM version is valid on the cost version's
  effective date and its entry was not set by hand. Per unit, each element is rounded once with `round6`:
  - material: Σ q·(1 + scrap%)·c;
  - material overhead: material × Σ `material-percent` rates / 100;
  - labour, machine and manufacturing overhead: per internal operation, with h = setup / lot + run;
  - subcontracting: the operation prices;
  - `per-unit` rules apply to the item or its product group.

  A component's cost c is, in order: its result in this run, else its entry in the version, else its active standard,
  else `standard-cost.component-cost-missing` (args `item` and `version`). The entry stores:
  - the single-level elements;
  - the rolled-up elements (the component's elements kept by kind);
  - the cost sheet: components with q including scrap and their unit cost; operations with hours, crew and rates.

  A loop of made items none of which is set by hand in the version is refused `standard-cost.rollup-loop` (field
  `itemNos`, arg `path`, for example `T → B → T`); an entry set by hand is used as it is and cuts the loop.
  `Unchanged` is set when the entry equals the stored rolled entry. A changed entry of the item's active version is
  refused `standard-cost.version-active`. The events are `standard-cost.rolled-up`, in Inventory's standard cost
  streams. Co-product BOMs are not rolled in M1.

`item.update` and `item.change-costing-method` get a validator from this module (`ProductionGraph.CycleMethodGuard`): a
cycle member cannot become FIFO or specific (`item.cycle-method` on `costingMethod`, or on `to` for the change, args `item`,
`cycle`; #979). With `item.update` a standard item with graph edges cannot leave standard either
(`item.standard-in-graph` on `costingMethod`), because the graph never checked the loops it cuts. A standard item in no
BOM may change.

`record.restore-version` is refused `manufacturing.restore-not-allowed` (field `record`, arg `category`) for graph rows,
where-used rows, posting setups, work centers and overhead rules (`ManufacturingModule.RestoreGuard`): they are derived
or append-only. The manufacturing settings stay restorable. Inventory refuses a restore of an item that would change
its costing method (`item.restore-costing-method`), so a restore cannot take a graph item off standard either.

## Production orders and postings (M2, #151, partial)

What is built of increment M2 (spec [manufacturing](../../specs/manufacturing.md) §6, §7, §8, §11, §12):

- **Orders** (`production-order/{company}:{no}`, series `MO`, scope `production.order`): `production.create-order`
  explodes the BOM and routing valid on the start date (components quantity per × (1 + scrap) × quantity at 6
  decimals, hours setup + run × quantity) and copies the BOM version's `overOutputTolerancePercent`;
  `production.change-order`, `production.release-order` (snapshots the posting setup and, for a standard item, the
  active cost sheet), `production.cancel-order` (`[RequiresReason]`, only without postings),
  `production.close-order` and `production.reopen-order` (scope `production.close`) and `production.report-progress`
  (equivalent units only). The order state is a projection of the order stream (`ProductionOrders.Fold`).
- **Postings** (series `MP`, `production-posting/{company}:{no}`, scope `production.post`): consumption (an outbound
  stock movement of kind `consumption` with the production reference on each line and WIP as the adjustment offset;
  material overhead from `material-percent` rules on planned lines; an unplanned component adds a graph edge and is
  checked for cycles; a component group with `productionConsumptionAccount` adds the by-nature pair against the
  settings' capitalisation account), time (labour, machine and work-center-hour overhead at the rates valid on the
  date), output (standard at the standard value rule split by element, else the provisional value of the attribution
  formula capped by posted WIP; per-unit overhead first; one stock line per serial; over-output beyond plan ×
  (1 + tolerance)) and `production.reverse-posting` (`[RequiresReason]`; consumption back as `follows`, time as exact
  opposites, output out as `fixed`; an output whose serial has left stock is refused `stock.insufficient` on
  `documentNo` with arg `serial`; when the fixed take's value V differs from the posted X, the difference X − V posts
  to WIP with the order's reference and is an extra cost line, no item and no output, on the reversal's movement row,
  so the order's WIP stays charged minus attributed: review M4, spec erratum E18; it is decided per line, so parts
  that add up to zero are posted too: a standard item's line differs only by its own rounding, which goes to the item's
  adjustment account (MF374); the row also says what
  each stock line took, `StockValues`, #910). The posting record keeps its non-inventory journal lines as `ProductionEntryLine`s
  (account, amount, dimensions, description, cost object) so the reversal negates them exactly. Each posting appends `production.posted` to the order stream, saves the posting
  record and the next **production movement row** (`production-movement/{company}:{order}:{version}`) and its
  `production-pending` row (no reader since #809, ADR 0046). It writes no production row that another order's posting writes,
  with two exceptions: the work center's absorption row of the month, and, for a time posting under a fixed overhead rule,
  that rule's `FixedOverheadHoursRow` of the month, which every order shares. Dates never go back within an order (`production.backdated`).
- **Production cost stream** (`manufacturing.production-cost-row/{company}:{order}`, an event stream written only by
  `production.adjust-cost` since #515 (erratum E87, ADR 0038): each batch appends `production.cost-row-changed`, the
  row's scalars plus only the unit pools, output lines, cost lines, period marks and progress reports that are new or
  changed, by index, with each list's length, and the order detail only when it changed; the fold merges them, so what
  a batch writes does not grow with the order's earlier batches, lot-based or serial; not master data, so
  `record.restore-version` refuses it. Rows saved before #515 stay as read-only internal records under
  `manufacturing.production-cost`; every reader goes through `ProductionCostRows.Get` (the stream, else that row), and
  an order's first batch after the upgrade starts its stream with the whole row as baseline. All other costing worker
  rows (`CostCycleState`, `CostCycleStreamState`, `CostCycleOrderRow`, `CostCycleLineState`, `ProductionMovementRow`,
  `ProductionPendingRow`, `ProductionVariancePendingRow`, `FixedOverheadHoursRow`, `WorkCenterAbsorptionRow`) are also
  registered as **internal records** (`InternalRecord`, ADR 0038, #539) so `record.restore-version` refuses them and
  their history exposes no master-data changes. Scope `cost.adjust`: applies the order's movement rows of one date, or a run of the notices in its cost inbox
  (`inventory.cost-inbox` / `inventory.cost-notice`, target `production:{order}`) of one date (a run given over several
  dates ends with its first), keeps every cost line at
  its current actual (posted value plus notice deltas), and recomputes each output's attributed value by the spec's
  formula (shared total first, split by element cumulatively; unit pools by cumulative quantity; a reversed output is
  frozen at the elements its reversal brings back, and the reversal's stock take is a cost line of the order, so the other
  outputs' attribution is unchanged and `Charged` leaves the frozen value out; what the units taken cost beyond that value
  is the *Reversal difference* below, never part of a pool; at close W_rem = 0 and the pools of units never output join
  the shared pool). Differences on actual-cost
  outputs post one `CA` entry per date (inventory against WIP with the production reference) and a notice to the output
  item's stream; an output's recognised value moves only with a change that posted, so one that could not post (no
  stock line or inventory setup) stays a change for the next batch. A notice that names a posting of the order not costed
  yet refuses the whole run, `production.posting-not-costed` (field `sources`, args `order`, `posting`, `notice`; #814).
  Its next step says both things to do, in the order that works: first the waiting notices numbered below that one, then
  the order's own postings (a run without `sources`). A notice line that names no stock line of the order at all is a
  bug and throws. What a notice line names, and which posting it waits for, is one definition (`PostedStockLine`,
  `ProductionCostSequence.WaitsFor`). A run without `sources` that finds every posting costed while notices wait is
  `production.cost-up-to-date` with the arg `notice` (the first that waits), and suggests the next notice run.
  **Abnormal loss** (IAS 2.16): per component line or operation with an `abnormalTolerancePercent`,
  consumption (hours) above quantityPer × (1 + tolerance) × (output so far + W_rem) (+ setup hours) is valued at the
  line's average consumed value and left out of the shared pool; each batch posts the change of the order's total
  abnormal loss from WIP to the posting setup's `abnormalLossAccount`, both lines with the production reference. An
  actual-cost order closed with no good output posts the rest of its WIP to abnormal loss (erratum E1); a standard
  order leaves it to the variance settlement. For every standard output line the stream also keeps its **variances by
  type**: material usage and labour and machine efficiency from the quantities and hours attributed like costs (shared
  lines by the `round6` cumulative share, a unit's own lines such as its serial's controller to that unit) against the
  cost sheet snapshot, material cost and the rate types as the rest per element, overhead as material plus
  manufacturing overhead, subcontracting. The state keeps per-month marks (the last row and notice applied, by date),
  the close date and the progress reports, so a settlement can compute "as of a period's end" (`ProductionCosting.AsOf`). Its event `production.cost-applied` goes to `manufacturing.production-cost-log/{company}:{order}`. Refusals:
  `production.stale-batch`, `production.cost-up-to-date`, `production.source-pending`, `production.posting-not-costed`, and `period.not-open` only when no
  period on or after a cost date accepts the command: like `cost.adjust`, each entry posts on its date or on the first
  later day a period (open, or soft-closed allowing it) accepts `production.adjust-cost`.
- **Reversal difference** (#910; spec *Reversal difference*). The units an output reversal takes out of stock need not be
  the ones that were put out, so they can cost something else than the value X the output was posted at. Before #910 that
  difference joined the order's shared pool and went to its other outputs. When the reversal had taken those very units,
  their new cost came back to the order on the reversal's stock line, and the two costing workers posted to each other
  without end; two orders of one item could do it between them. Now the difference never enters a pool:
  - `OutputReversals` (pure) is the one place that says which cost lines are kept apart. A reversal's cost line names the
    output it takes back (`ProductionCostLine.Reverses`), and `Taken` adds up what those lines cost now, later cost notices
    included. The costing (`ProductionCosting`), its view as of a month's end and the cycle settlement
    (`CycleSystem.BuildOrder`) all leave these lines and the frozen X out of the pool. The stock lines each took are on
    the movement row, so every output of a posting has its own difference.
  - A batch compares the order's total with what is booked (`ProductionCostState.ReversalDifferencePosted`) and posts only
    the change. While the order is open nothing is booked: the difference is in WIP. Closed with a good output, all of it
    goes from WIP to `costDifferenceAccount`, both lines with the production reference; a reopen brings it back. Closed
    with no good output, it is part of the abnormal loss (E1). The entry is dated the later of the batch's date and the
    close date, so one batch can post two entries with one document number: the outputs' change on the date of the cost
    notice, this one on the close date (MF358).
  - A standard output has none, and a reversed cycle output keeps the rules of the cycle settlement
    (`OutputReversals.HasDifference`).
  - **Orders costed before #910.** Their reversal lines name no output, and a posting of several outputs has one line for
    everything its takes cost beyond the posted values. `OutputReversals.Link` names them when the order is next costed, by
    item, line, date and value, and gives that one line to the posting's first output: the split between the outputs of
    one posting can then differ from a new order's, the order's total cannot (except with a cycle output in the same
    posting, whose part counts as difference too). A reversal posted before and costed after is treated the same (MF372).
    The order gets the new values with its next batch, also when it was going round at the moment the new version
    started. Nothing of it changes before that, and its reads show a difference of 0.00 until then (MF363, MF370). A cycle
    settled before #910 with such a reversal in it is stale in an open month, so the worker settles it again; a closed
    month keeps its settlement.
- **Fixed overhead at normal capacity** (IAS 2.13, decision 56): `overhead-rule.set` refuses two `fixed` rules that
  share an expense account unless both filter on the same dimension with different values
  (`overhead-rule.expense-accounts-invalid`, args `rule`); a set with the same `validFrom` as the latest version that
  changes only the fixed-rule fields (behaviour, normal capacity, expense accounts, filter) replaces that version
  instead of being refused as `overhead-rule.version-past`. Each time posting (and its reversal, negated) adds its
  hours and absorbed amount per fixed rule to `production-overhead-hours/{company}:{rule}:{yyyy-MM}` (per order, in
  ordinal order no. order; directory `production-overhead-hours-directory`; a reversal in a later month is a
  correction there instead, #623), and its hours, labour, machine and
  overhead per work center to `production-absorption/{company}:{yyyy-MM}:{workCenter}`.
  F_actual (the expense accounts' balance in the month, `ProductionReads.ActualAsync`) excludes closing entries
  (`ClosingEntries.Exclude`, [year-end close](../../specs/year-end-close.md), #71), so a year-end close posted in
  December does not change December's actual fixed overhead. The module's other ledger reads (WIP by cost object, the
  costing worker's reads by command) are left as they are: closing lines carry no cost object, and a re-read the close
  triggers changes nothing.
  `production.settle-fixed-overhead` (scope `cost.adjust`) computes A = min(rate × H, F_actual × H / max(H, N)),
  E = rate × H − A, spreads E over the orders by hours with the cumulative rule, and posts only the change from the
  previous settlement of the month: one `CA` entry on the month's last day, WIP per order (production reference)
  against the rule's absorption account. It reads no order or posting (MF165): each order's change goes to its cost
  inbox as a notice with source `overhead:{rule}:{yyyy-MM}`, which the cost stream adds as a shared manufacturing
  overhead line (a deviation from the spec's "movement row of kind overhead-reduction", which would need the order's
  movement counter). An order without a posting setup posts nothing, so the settlement records for it what it had
  recorded before, not the new share, so Sum(reductions) can be less than E and the rest stays unposted (erratum E20);
  the reductions are listed in ordinal order of the order number. `production.fixed-overhead-settled` goes to
  `manufacturing.production-fixed-overhead/{company}:{rule}:{yyyy-MM}`, whose fold is the settlement state. A second
  run on the same hours and F_actual is `production.cost-up-to-date`.
- **Variance settlement** (`production.settle-variances`, scope `cost.adjust`; spec §9 *Variances*): for a standard
  order and a month p, the variances of the standard outputs dated by p's end, as of p's end and cumulatively, less what
  the settlements of months ≤ p posted, in one `CA` entry dated the month's last day (variance accounts of the
  snapshotted posting setup against WIP, every line with the production reference). An order closed without good output
  settles its whole charge to the rest types by element (MF105). The settlement records the order's **fingerprint**
  (`{last row}:{last notice}` of the marks ≤ p); a second run on it is `production.cost-up-to-date`, and an earlier
  unsettled month refuses `production.variance-previous-unsettled` (args `period`, `order`). `production.variances-settled`
  goes to `manufacturing.production-variance/{company}:{order}`, whose fold is the settlement state. Every cost batch
  on a standard order marks it in `production-variance-pending/{company}:{order}`; the settlement on the current
  fingerprint clears it. It reads only the cost stream and its own settlements (MF165).
- **`ProductionCostingWorker`** (actor `manufacturing.costing`; hosted by `ProductionCostingService`, which
  `ManufacturingServer` registers through `IHostedModule` when the PostgreSQL kernel runs, the way the inventory
  costing worker is hosted: event subscriber and lease `manufacturing.costing`, `ProductionCosting:PollInterval`,
  default 100 ms, the kernel's explain service, a failure that passes and
  any other of the database get 3 attempts (`SubscriberFailures.PassesOrIsOfTheDatabase`, [Host](Host.md)), others are skipped and logged at the first; before every
  command it asks through `BeforeStep` whether its server still has the lease, and when that is gone it stops, also between
  two orders, until it has the lease again, #906; for every event of a company, whatever its kind, the service finds the tenant with
  `PostgresKernel.FindTenantAsync`, so a stored command that this version cannot restore holds up nothing, and an event whose
  command is not in the database is left out with a warning, 5409, #998): on every order event and on `cost.applied` that
  notified an order, sends `production.adjust-cost` with ids derived from the order and the range (rows) or the notice
  run, in the sequence below; on `production.fixed-overhead-settled` it runs the
  orders of the rule's month; on `period.opened`, `period.soft-closed` and `period.reopened` it runs every order with
  cost pending (a batch refused `period.not-open` may run now). When an event reaches several orders, one that throws does
  not leave the others uncosted: each has its turn, then the failures are thrown together, each naming its order (#879).
  The host logs what was sent for the others either way, refusals included. An order that fails just as the server stops or
  the lease is lost is no attempt: the others had no turn, so the event counts as not delivered, and whoever has the lease
  next gets it again (#906). Only a database that cannot be reached ends the work at once. Npgsql marks a command or lock
  timeout transient as well, just like a lost connection, so after a transient error the worker asks the database for
  nothing, and goes on while it answers. With its optional `Explain`
  service set, after every command outside manufacturing it
  re-reads `production.fixed-overhead-actual` and settles a settled month in an open period again when F_actual
  changed (decision 83; id derived from rule, month, H and F_actual, normalised, and the number of settlements so
  far, decision 96, so it never repeats after the inputs change and change back). A command is checked once, at its first
  event, and counts as checked only when that succeeded: an event delivered again after a failure checks it again. Since #515 (erratum E86) it re-reads only the
  (rule, month) pairs the command touched: per fixed-rule expense account, one explain of the lines that command
  posted there (`BalanceTarget.CommandId`, through the journal's command index; ADR 0039), and takes their months. It
  keeps no "newest line seen" mark, because entry ids are taken at insert while postings commit concurrently, so a line
  can commit behind one already seen (E93). `period.opened` / `period.soft-closed` / `period.reopened` check every
  settled month, as before. The fixed rules' expense accounts are read for every command handled, unless the host marks its
  passes with `BeginPass()` (#786, the demo tool): then once per company until the scope it returns is disposed, for events that
  are all committed before the pass, and always for the three period events. Only the list of accounts to look for (over
  every rule version) is remembered; which months a line touches is decided with the rules as they are then. So an account a
  new version drops makes no difference, with or without a pass. An account it adds is looked for from the next read of the
  rules, as by a worker without passes that handled the pass's commands just before the rule was set. A rule change alone
  never settles a month again, and neither does the next pass alone: that takes a command that posts in the month to an
  account the rules then name, a period event while the month is open, or a change of its hours, and it then reads the
  whole actual overhead. A command committed during a pass is outside this contract: its line on an account added in the
  same pass waits for one of those three. On `production.order-closed` it runs the order's
  cost batches and then settles its variances oldest month first up to the close month (ids derived from order, month
  and fingerprint), but only while the order is closed: a close that comes after the order was reopened (delivered again,
  or read by a worker that was behind) settles nothing, and the order's months wait for the period-end pass or its next
  close (#912).
- **The sequence of rows and notices** (`ProductionCostSequence`, pure; spec erratum E14, #879). Notices are numbered and
  applied in the order they were sent, not by date. They go before the order's next movement row while any of them is
  dated before it (rows go first on the same date). The exception: while the *next* notice names a posting that is not
  costed yet, none can be applied, so the rows go first, up to and including the last posting that notice names, and no
  further. Without it a later notice of an earlier date and the waiting posting held each other for good. The same object
  answers the worker's and the order page's next batch (`ProductionCostingWorker.NextBatch`; `nextFromVersion` and
  `nextSources` of the production-order record) and the command's `production.source-pending` guard, so the command accepts
  every batch that is offered (unless no period takes it). The worker ends its notice run before a notice that waits. A
  worker that was behind ends with the same totals per account and order as one that never was. Per month a rounding
  cent can differ, and more in two cases (#894, open): a late cost goes before a waiting reversal that no notice names, or
  one backlog reverses two actual-cost outputs of an order. Both are older than #879's fix.
- **The period-end variance pass** (#597, decision 91; spec *Amendment: month-end settlement and the WIP row*, A1).
  Workers have no clock, so `ProductionCostingWorker.SettleEndedPeriodsAsync(today)` is called by the host. For every
  company the worker has handled an event of (plus, from the host, every company with a
  `manufacturing.production-unsettled` row) and every order whose `production-variance-pending` row
  is pending, in ordinal order no. order, it sends `production.settle-variances` for every unsettled month whose last
  day is before `today`, oldest first, **released and closed orders alike**, under the close path's ids
  (`VarianceCommandId`). It stops for an order at a month the order is still cost-pending for: the same rule as the
  `production.cost-pending` blocker (`ProductionCloseBlockers.PendingDate`). An order, overhead rule or company that is
  refused or throws does not stop the pass (#879): the rest has its turn, and the failures are thrown at the end as on an
  event; the host logs them, and the settlements that were sent. `ProductionCostingService` runs it while
  it holds its lease, when it gets it and then every `ProductionCosting:PeriodEndPassInterval` (default 15 minutes; zero: no
  pass at all), with the host's `TimeProvider` and each company's today in its time zone (`CompanyTime`), for every
  tenant it serves (`TenancyGuard`) or has seen. So a long-running standard order no longer holds
  `production.variance-unsettled` on every month close until it closes. Demo-data test hosts run with the interval at
  zero; the demo engine drives the pass itself in every costing pass (#602).
  The interval is zero or from 100 ms to one day, and `ProductionCosting:PollInterval` is at most a day; with any other value
  the server does not start (#951, [Host](Host.md), *How long the background services wait*).
  The pending orders are read through the `manufacturing.production-variance-pending-open` list index
  (`IStateStore.ListIndexAsync`, partition `{company}`, pages of up to 500, holding only `Pending == true` rows so the
  pass reads O(pending) instead of scanning settled history, #631; falling back to `ListStatesAsync` only when a store
  lacks list-index support). The worker's internal `State` (for tests; it must be the same store as `Reads`) sets
  the store; when it is null the worker uses `Reads` if it is a state store (both kernels are), else it falls back to
  the `production-unsettled` rows (*Close rows* below). Today and the list are read separately; each settlement rereads the
  order and uses a derived id.
- **Fixed overhead in the period-end pass** (#601, decision 95; spec *Amendment: the first fixed overhead settlement
  in the period-end pass*). Before the variance settlements of a company, `SettleEndedPeriodsAsync` sends
  `production.settle-fixed-overhead` for every (rule, ended month) that `production.overhead-unsettled` would list
  (`FixedOverhead.UnsettledMonth`: hours and no settlement on them, so the first settlement and again on changed
  hours), from the `production-overhead-hours` directory, oldest month first then rule, skipping hard-closed months.
  F_actual is read from `production.fixed-overhead-actual` (`ProductionReads.ActualAsync`); no `Explain`, no fixed
  part. The id is `SettlementCommandId(…, hours, actual, count)` (decision 96; `FixedOverheadSettlementState.Count`).
  After a commit the pass runs the cost batches of the rule's orders, so the month's variance settlements include
  the reductions. When one of those batches fails or is refused, the month is settled but the order is not costed. So
  before anything new, each pass costs the orders that still have an unapplied notice of a fixed overhead settlement
  (`FixedOverhead.OrdersLeft`, from the `production-notified` rows; #879). Other orders with cost pending wait for
  their own events. The host also lists companies with a `manufacturing.production-overhead-hours-directory` state.
- **Corrections from later-month reversals** (#623, decision 97; spec *Amendment: fixed overhead on months with
  reversed or negative hours*). `production.reverse-posting` of a time posting nets its fixed hours into the month's
  row only when the reversal is in the posting's own month. A reversal of an earlier month's posting keeps its journal
  entry (dated the reversal, at the original rate) but is recorded on the reversal month's row as a
  `FixedOverheadCorrection` (`FixedOverheadHoursRow.Corrections`, per order and original month, positive hours and
  amount), outside that month's H and the split of its excess; the original month's row and settlement are not
  touched. `production.settle-fixed-overhead` for the reversal month computes per (order, original month) the return
  as a slice of one cumulative curve, f(C) − f(C_before) with f(x) = round(R × min(x, h_o) / h_o)
  (`FixedOverhead.Returns`: R and h_o the order's reduction and hours in the original month's
  `FixedOverheadSettlementState`, C_before its corrected hours of that original month in the months between, settled or
  not, C = C_before + this month's), so the months' returns add up to f(C_total) ≤ R whatever order they are settled
  in. It posts the change since the last settlement with its reductions in the one `CA` entry dated the settled
  month's last day (WIP +return per order; −return on the original month's version's absorption account, reductions
  on the month's own; a notice of manufacturing overhead to the order; the entry is period-checked and numbered whenever
  any line is non-zero, also when an order's WIP changes cancel; a change with no version's absorption account to post
  on is refused `production.overhead-rule-not-fixed`), and records them (`FixedOverheadSettled.Returns`,
  folded into `FixedOverheadSettlementState.Returns`). A month whose rule version is not `fixed` is still settled for
  its returns (H 0, no cap, the pass sends F_actual 0) instead of being refused `production.overhead-rule-not-fixed`.
  An order without a posting setup keeps its recorded return, and the comparisons use that
  (`FixedOverhead.KeepRecorded`), so it never keeps a month unsettled. The handler's `production.cost-up-to-date`,
  `FixedOverhead.UnsettledMonth` (the close blocker and the pass) and `production.absorption`'s `stale` status compare
  (H, per-order hours vector via `FixedOverhead.SameOrderHours` (#645), F_actual, current returns); a month with only
  corrections whose returns are all 0 needs no settlement. `FixedOverheadSettled` records `AbsorptionAccount` so undos
  and returns always post against the originally credited account (#651), and `production.reverse-posting` refuses
  dating a reversal before a closed month that already settled returns for the same order and original month
  (`production.reversal-before-closed-return-month`, #650). It looks only at months after the reversal's with hours of the
  posting's own rules, and reads two rows of each (#922). A re-settlement of the original month
  that changes a reduction makes the correction month stale, and its next settlement posts the difference in its own
  month. The pass and the worker's `production.fixed-overhead-settled` handler run the batches of the orders with
  corrections too. Legacy rows: `FixedOverhead.Hours` counts an order below 0 hours as 0 hours and 0 amount. F_actual
  below 0 stays refused (`production.fixed-overhead-actual-invalid`).
- **Late costs on closed orders** (#598, decision 93; spec *Amendment: late costs on closed orders*, B1). After its
  batch loop for an order, in every `HandleAsync` that runs one (also a redelivery, or the `production.cost-applied` of
  a person's `production.adjust-cost`, whether or not the call committed a batch), the worker checks the order: if it
  is **closed**, caught up (`ProductionCloseBlockers.PendingDate` is null) and has an unsettled month, it sends
  `production.settle-variances` for every unsettled month, oldest first, under `VarianceCommandId`. On
  `period.opened` / `soft-closed` / `reopened` it runs the same check for every closed order listed in
  `production-unsettled`, so a settlement refused by a period is retried. Released orders wait for the
  period-end pass. A settlement's period refusal (`period.not-open`, `period.soft-closed`, `period.closed`) is reported
  as `PeriodNotOpen`, its `production.cost-up-to-date` as `UpToDate` (cost batches still report only `period.not-open`
  as `PeriodNotOpen`). The check is made in the batch loop's last read and again in each settlement round's snapshot. The worker still costs everything pending on an order
  whenever any event of it wakes it, also on replay (decision 94).
- **Close blockers** (`period.close-blockers`): `production.cost-pending`, an order whose first unprocessed cost row
  (release, change and progress rows carry no cost) or earliest unapplied notice is dated in the period;
  `production.overhead-unsettled` (subject the rule, args `rule`, `period`), a fixed rule with hours or non-zero returns in a
  month of the period and no settlement on the current hours and returns; `production.variance-unsettled` (args `order`, `period`), a pending
  standard order with a month up to the period's end whose fingerprint its settlements have not seen.
- **Close rows** (`ProductionCloseRows`, #809, #772, [ADR 0046](../../adr/0046-production-close-rows.md)): the two
  production blockers read only the orders that three kernel-kept categories name, never every order ever released (the
  period-end pass reads the second one too, for the orders an overhead settlement left). Each has 16 rows per company, `{company}:{bucket}` (bucket = 64-bit FNV-1a of the order number modulo 16, `00` to `15`), orders
  in ordinal order:

  | Category | Row | Lists | Folded from |
  |---|---|---|---|
  | `manufacturing.production-open` | `ProductionOpenRow` | released orders; closed and cancelled ones with a movement row not costed yet (`Uncosted`, the version costing must reach) | order events released, cancelled, closed, reopened, subcontract-invoiced, and `production.cost-row-changed` (state-aware keys) |
  | `manufacturing.production-notified` | `ProductionOrdersRow` | orders with an unapplied cost notice | saves of `inventory.cost-inbox` with target `production:{order}` |
  | `manufacturing.production-unsettled` | `ProductionOrdersRow` | standard orders with variances pending | saves of `production-variance-pending` |

  A closed or cancelled order leaves when it is costed, its notices are applied and its variances are settled; a late
  cost, a reopen or a new notice lists it again. A posting on an open order writes none of these rows, so
  postings on different orders share none. One bucket is written by an order's release, close, reopen and cancel, by the
  cost batch of a closed order or of one without cost lines, by the first unapplied notice and the batch that applies the
  last, and by the batch that first leaves variances pending and the settlement that clears them. (A reopen costed before
  the close was settled clears them too, when the order has no cost line and no standard output: nothing is left to settle.) A close reads the 48
  rows, a few names per listed order (cost row, movement rows from the first not costed, inbox) and two per pending variance. The
  worker's retry on `period.opened` / `soft-closed` / `reopened` uses the same rows.

- **Reservations** (I-M8, `ProductionReservations.cs`). `production.release-order` and `production.reopen-order` reserve
  per planned component line with something open what the decision rule `manufacturing.reserve-material` answers
  (see *Material reservation rule* below; built-in: min(open, available), planned lots first, then any lot at its
  location), with `production.material-reserved` on the order carrying the shortage (never a refusal for want of
  stock). `production.reserve` sets a line's reservation (refused `reservation.over-expected` with `open`,
  `reservation.unavailable` with `available`); `production.release-reservation` sets it to 0. `production.change-order`
  lowers a line to its new open quantity (draw-down, no rule) and raises a line below it by the rule (trigger
  `change`); close and cancel release every line. A consumption may use its line's reservation and lowers it by what
  it consumed; the lines of one command are checked together, each drawing its own component line's reservation down
  in line order, accepted iff reserved ≤ on hand afterwards per lot and per item and location (erratum E88, #515); a consumption from another location releases the line's reservation at the line's own location
  (M5, E67). The quantities live on Inventory's stock streams (`StockReservations`).
- **Output lot attributes** (I-M7): a `production.post-output` line may state `lotAttributes` for the lot it creates
  (a remnant); it is passed to Inventory's inbound line, which checks it as for a receipt.

## Material reservation rule (#549)

Spec [reservation-due-date-numbering-rules](../../specs/reservation-due-date-numbering-rules.md) §1 (RDN1–RDN28,
RDN200–RDN202), [ADR 0041](../../adr/0041-replaceable-decision-rules.md) item 5. `ReservationRules.cs`.

- **The rule.** Manufacturing declares the decision rule `manufacturing.reserve-material` on
  `ManufacturingSlots.ReserveMaterial` (chained; request `manufacturing.reserve-material-request`, result
  `manufacturing.reserve-material-result`). It decides one component line's reservation by lot; it never touches
  another order's (first come, first served between orders stays, decision 21).
- **Where it is asked.** `Reservations.ReserveAll` (release, reopen; trigger `release`/`reopen`) for every planned line
  with something open, and `Reservations.Resize` (`production.change-order` of a released order; trigger `change`) for
  a line whose reservation is below its new open quantity. Per line in line order, so each request sees the free stock
  after the earlier lines of the same command (the one `StockReservations` instance). Not asked when a line is lowered
  (draw-down, count cuts), by `production.reserve` and `production.release-reservation`, by close and cancel, for
  unplanned lines, or for a line with nothing open.
- **The request** (`ReservationFacts.Gather`): the order (number, output item, start, due and posting dates), the line
  (item, location, expected, consumed, open), `Held` (the line's reservation; empty on release and reopen), the
  order's planned lots of the line, `Free` (`StockReservations.Available` with the line's own reservation counted
  back) and `Lots` (each lot on hand at the location, ordinal, with its on-hand and free). It reads nothing new: the
  stock stream is the one `StockReservations` reads, so the read set grows only by `rule-binding/{company}:manufacturing.reserve-material`.
- **The built-in rule** (`ReservationRules.BuiltIn`) is the old code: on release and reopen the planned lots first
  (each up to its quantity and the lot's free less what earlier entries of the lot took; a lot planned twice is one
  entry), then any lot up to min(open, free); on a change `Held` plus min(open − held, free − held) of any lot. Golden
  test RDN200 pins it to the pre-#549 events.
- **The check** (`ReservationRules.Check`, on a provider's answer): 1 each lot once, above 0, at most 6 decimals (also
  a null list or entry); 2 a named lot on hand at the location; 3 within the lot's free; 4 the sum within min(open,
  free); 5 on a change no lot below what the line held. A failure refuses the command `kernel.rule-result-invalid`.
- **The answer** replaces the line's reservation (`StockReservations.Set`). `production.material-reserved` gains the
  init member `Rule` (additive JSON): the bound provider's name when the rule was asked and the binding names one other
  than `built-in`; null otherwise and on `production.reserve`.
- **The marker on the record (#626).** The order's fold sets `ProductionReservationLine.Rule` from each
  `production.material-reserved` (null when its `rule` is null), so a line's rule is that of its last reservation
  event: release, reopen and a raising change with a bound rule set it; `production.reserve` and a lowering change
  (draw-down, `rule` null) clear it; a change that emits nothing for the line keeps it; release-reservation, close and
  cancel remove the line. Each component line of the `production-order` record (`ProductionOrderComponentView`) carries
  it as `reservedByRule` (`[Hidden]`, last member); the web shows *Reserved by rule: {title}* under the reserved
  quantity. Orders reserved before this change read null until projections are rebuilt
  ([spec](../../specs/reservation-due-date-numbering-rules.md) Model §4, RDN16b).
- **`manufacturing.reserve-none`** (`ReserveNoneProvider`, registered with `IModuleBuilder.Rule`): release and reopen
  reserve nothing (full shortage), a change keeps `Held`. For a company whose outside allocator sets reservations with
  `production.reserve`.
- **Skill.** `skill.md` (shipped with the module) tells an agent to release by the rule, to use `production.reserve`
  to set a line itself, and that changing the binding is a person's job.

## Planned lots and sourceRef (planning P3, #492)

Spec [planning](../../specs/planning.md) "Changes to other specs" (manufacturing.md, P3), errata PE33 and PE45.

- `production.create-order` takes `plannedLots` (`componentLineNo`, `lot`, `quantity`) and `sourceRef` (at most 50
  characters, `production.source-ref-invalid`, arg `max`). `PlannedLots.Check` refuses `production.planned-lot-invalid`
  (always on `plannedLots[i].lot`) when the line does not exist, the lot has no stock of the
  line's item at its location, the quantity is not above 0 with at most 6 decimals, or a line's planned lots add up to
  more than its expected quantity. The order's own item may not be blocked (`item.blocked`, field `itemNo`); its
  components are not checked for that (MRP73b, PE45).
- `production.change-order` keeps a line's planned lots when the line keeps its number and item, trims them from the
  last backwards to a lower expected quantity, and drops them when the line goes or its item changes. The handler
  decides this (`PlannedLots.Kept`) and writes the kept lots on `production.order-changed` (`PlannedLots`, PE50); the
  fold copies them and computes them only for events written before PE50, which lack the member.
- Release and reopen reserve a line's planned lots first (each lot up to what it has available), then the rest of
  the line without a lot. The record shows `sourceRef` and each line's planned lots; Planning's acceptance fills both
  (`PLN-n/P-k`).
- Planning's change proposals (spec [planning](../../specs/planning.md) C1, #610) change a draft order with
  `production.change-order` and detect a concurrent change by the order's stream version (the number of events the
  `production-order` stream holds), read with `IReadContext.GetWithVersion`. `ProductionOrderState` carries no version
  counter: one added to the fold later would be missing from states already stored, so the stored and the replayed
  states would differ (planning C1E2).

## Co-products, alternatives and landed cost (M3, #516)

What increment M3 adds (spec [manufacturing](../../specs/manufacturing.md) §4, §9, §13, errata E1–E41):

- **BOM alternatives.** `bom.save-version`, `bom.certify` and `bom.close-version` take `alternative` (default `1`);
  each alternative has its own version streams. An item's `defaultBomAlternative` (Inventory) picks the alternative
  when `production.create-order` names none; `bomAlternative` on the order overrides it (`production.bom-missing` on
  that field when it has no version valid on the date).
- **Co-product BOMs.** A version may carry an `allocation`: the method (physical, ratio or sales value), the weights
  per output and a dated sales-value price list; by-products carry a fixed value per unit. A co-product order is
  created per `batches` (components and hours scaled by the batches); release snapshots the outputs' weights
  (`production.order-released.outputWeights`; sales value uses the price list valid on the release date). The order's
  `allocation` override is checked as the BOM's is (weights at least 0 and naming outputs; error field under
  `allocation`). Release refuses a sales-value co-product with no price on the release date
  (`production.co-product-price-missing`, args `item`, `date`, `order`).
- **Changing a co-product order** (E39). `production.change-order` refuses `quantity` on a co-product order
  (`production.co-product-quantity` on `quantity`) and takes `batches` instead: every output's planned quantity, the
  planned components and the operations' hours are rescaled from the BOM and routing per batch, and
  `production.order-changed.batches` updates the order's batches, so the allowances and abnormal loss count in the new
  batches. `batches` on an order that is not a co-product order is `production.quantity-invalid`.
- **The joint cost.** The production cost stream's `Attribute` shares the joint cost (charged material less the
  by-products' fixed value) over the co-products by weight with the cumulative rule, total first and then split by
  element (MF95, E35). A by-product is posted at its fixed value; when the by-products exceed the joint cost the order
  carries the warning `production.byproduct-exceeds-joint`. Abnormal loss and the order-level usage and efficiency
  variances are counted in batches and shared like the joint cost. The output entry merges the outputs' WIP credits
  of one date into one WIP line.
- **Standard co-products.** `standard-cost.roll-up` of a co-product BOM computes each co-product's per-unit standard
  per element as round6(element × share ÷ quantity) from the per-batch joint cost less the by-product credit (E26)
  and writes the batch sheet for every co-product. Each standard co-product is valued at its own active standard; a
  later charge reaching the order becomes material cost variance per co-product, and
  `production.settle-variances` of a co-product order posts each co-product's own variances (its cumulative less what
  it already posted, recorded per item and type in `production.variances-settled.itemDeltas`) on the variance accounts
  of the manufacturing posting setup of that co-product's product group, the WIP line on the order's (MF130, E37, E53+;
  #528 refuses `manufacturing.setup-missing` with a `manufacturing.set-posting-setup` suggestion instead of falling back
  to the order's setup when a co-product's group has no setup).
  Changing a co-product order's `batches` refuses `bom.not-found` if the order's BOM version is missing (#528). In
  multi-month period-pooled orders with per-unit direct costs, earlier outputs' `Shared` comes off the shared pool and
  earlier outputs' `Direct` comes off each unit's pool so later outputs receive only the remaining direct cost (#528).
  The items are those active now and every item posted before, so a co-product whose outputs were all reversed takes
  its variances back; the per-type `posted` amounts are the sums of the item amounts, so the entry always balances, and
  the entry posts whenever an item amount changes. A settlement without `itemDeltas` (before M3) counts as the primary
  item's. The roll-up of a co-product BOM applies the order's overhead rules (the primary item's and its group's
  `material-percent` on the batch's material, `per-unit` on every output's quantity per batch) to the joint cost, as
  the postings do, and rolls a co-product used as a component with its primary item first when that item is in the run.
- **Landed cost through the chain.** A charge on a receipt (Orders, Inventory) revalues the receipt's layer; its
  consumed share reaches the order as a cost notice and goes on to the outputs' layers. The notes of the notices an
  order applies are carried on to its outputs' notices, so explain of a COGS line lists every hop back to the
  charge (MF125, E27; `CostNotes`). Only notice lines that changed a cost are sources; independent chains are joined by
  `CostNotes.ChainSeparator` (`; `) and each gets the output's hop, so `CostNotes.Chains` then `CostNotes.Hops` give
  one hop each; past `MaxLength` the oldest chains are dropped.

## Cyclic production (M3b, #522)

What increment M3b adds (spec [manufacturing](../../specs/manufacturing.md), "Cyclic production (M3b)", §13c MF210–MF229
and MF260–MF267, change C-M5, errata E58–E64). A cycle is a strongly connected part of the production graph among
average items (a standard item cuts every loop through it); its key is the lowest member.

- **Provisional values.** `bom.save-version` takes `provisionalUnitCost` on the version (the default) and on each
  output (wins); it is stored on the order's outputs at release. An output of a cycle member is a *cycle output*
  (`ProductionPostedLine.CycleOutput`, `ProductionOutputCost.Cycle`): a `returned` output is valued cumulatively at its
  component's unit value in the order so far; any other at the member stream's last settled unit cost (36 months back),
  else the provisional, else refused `production.provisional-cost-missing` (`lines[i]`, arg `item`). An average output
  is allowed for cycle members and for `returned` outputs (decision 62); an order may consume an item it returns.
- **Cycle order index.** Every member consumption, cycle output and output of a cycle order writes
  `inventory.cost-cycle-order-directory` keys `{company}:{memberItem}:{period}:{order}` (decisions 61 and 80);
  `manufacturing.production-graph-directory` lists the graph rows so the cycles of a company can be found.
- **Period pool** (decision 60, erratum E74). The production costing worker treats cycle outputs like by-products (fixed
  at their current value). In an order with a cycle output, the co-product outputs dated in a month before its latest line
  or output are valued as of that month's end: the order's lines, notice deltas and outputs dated by then, attributed by
  the same rule month by month (`ProductionCosting.AsOf`). The rest is shared over this month's outputs and W_rem. Later
  rows never change an earlier month's outputs, so the result does not depend on whether the worker ran before or after
  the earlier month's settlement.
- **Settlement** `cost.settle-cycle` (`CycleSettlement`, `CycleSystem`, scope `cost.adjust`). Per member stream
  (item and location) Q_s c_s = K_s + terms: receipts and charges are known values, cycle outputs, member transfers and
  follows lines are linear terms, a reversal of a period output cancels its source, and each cycle order's period pool
  is shared by the attribution formula, without the reversal difference of its other outputs (#910). Applied revaluation notices to a member stream dated inside the period count in
  its K (E77). The order's abnormal loss (which the costing worker posts to the abnormal-loss account) leaves its pool,
  so it is never capitalised or counted twice (E75). The abnormal loss, the close and the progress are read as of the
  period's end (`ProductionCosting.PeriodEnd`), so a later abnormal hour or close never changes the period's system. The system is solved once per fingerprint in exact fractions (`Rational`, a
  small BigInteger fraction type written for this; no floating point), pivoting on the first non-zero row, so the
  result does not depend on member order. Rounding happens once: outbound lines cumulatively per stream, then each
  order (returned outputs cumulatively, then sharing outputs), then the stream's closing value, whose rest goes to the
  adjustment account. Changes are posted against the lines' current values in one `CA` entry dated the month's last
  day, one entry per page (outbound lines are valued by their cumulative position, so the cents do not depend on page
  splits). In the final block the member streams' lines dated after the period are taken again once from the
  period-end pool plus the run's total change, as the costing worker takes them (average rule, a fixed line of its own
  stream capped at the pool, later revaluation notices in date order; a transfer-out keeps its value), and only the
  rest stays in the pool (MF226, E76).
- **Values only where they are inputs** (decision 98, #788, [spec amendment](../../specs/manufacturing.md)). The
  system is built in two passes: the lines are classified by quantity, valuation and pairing without their values,
  then `CycleSystem.ReadInputs` reads the current value (`cost-movement` plus `cost-cycle-line` row) of the external and
  `fixed` external lines (a line valued `none` counts 0 without a read), both lines of a cancelled pair and a dropped
  stream's outbound lines (the targets sourced from it fall back to them). A line before the period is read only when
  the stream has no previous `cost-cycle-stream` row; a line after it only by the re-take. `LineInput.Current` is read
  on first use, so outbound lines, member transfer-ins and follows lines, cycle outputs and charges enter by quantity
  and target only. The settlement, `cost.cycles`, `cost.cycle`, the close blocker and the worker's period-end pass all
  build it this way; the fingerprint hashes the same text as before (a line valued `none` as 0), so no settlement
  committed before goes stale. `CycleSettlementOptions.ReadAllLineValues` (a registration option for tests only, MF339)
  reads every value as the build before #788 did.
- **A line's current value and late costs** (`CycleSystem.ValueOf`, #923, COST135). The current value of goods that left is what they
  took out of the pool: as costed, plus what late costs changed on the line since (`CostLineState`), plus the late part a transfer-out or a
  transfer sent back passed on in a notice. Costing writes that part into the line's `CostLineState` too, so it is added only when that row was not read. `CostLineState` is read for the lines before the period when their values are, and otherwise only up to
  the stream's `CostState.ChangedTo`; such a line counts one name more in a page. A notice that names an arrival of the period from another
  member, or a cancelled one, is a part of that line's value and not of the stream's known value, because the late part is in the
  other line already. The re-take takes a reversed arrival at its own value plus its late part.
  *Goods sent back:* a transfer between member locations reversed in the same month enters no equation (role `SentBack` where the goods
  came from, `Cancelled` where they went). All four lines get the value the goods arrived with: if goods left the other location in between
  with a part of a late cost, that part goes back too, and neither location has a rest. One reversed in a later month comes back with its own cost and its late part, at most what is left of that there (of 2.00 on 20 of 30 pieces, 5 issued took 0.33: 41.67 of 42.00 come back), as an external arrival,
  not at `q × c` of the location it leaves; that location may have dropped out, and the value was then written off as a rest.
  *Books of before* (#995): an open month whose values come out differently is settled again. A closed month is not looked at, and
  its stored closing value starts the next one, so a difference to the account stays (COST137): compare `cost.cycle`'s closing value with the
  stock account at the month's end. A line of the settled month that a late cost changed before the upgrade is taken at its first cost,
  because `ChangedTo` does not name it.
- **Pages** (decision 99, replaces decision 67's 1,000 changes per run). The valued lines are the lines with a target
  (outbound lines, member transfer-ins and follows lines, cycle outputs and charges), streams in stream order and each
  stream's lines by (date, version, line). A run counts its base B, the distinct names it read before its first line
  (Inventory's `CountingReads` wraps the kernel's read context), and its budget is max(2,000 − B, 500) names, or
  `CycleSettlementOptions.PageBudget` when a test set one at registration. `CycleSettlement.Page` covers lines from the
  cursor while their names fit, counted exactly before any value is read (`PageNames`: 2 per line for its two rows, 1
  per sale for its COGS record, 1 per distinct production order for its notice plus its inbox when the base does not
  hold it), at least one line. A page reads the current values of its own lines only and posts target minus current; a
  page with no change commits the cursor without a `CA` number. The final block (the orders' fallback differences, the
  rests, the `cost-cycle-stream` rows and the re-take, whose names are its costed later lines' as a page's) goes on the
  page that covers the last valued line when it still fits, else on a page of its own; with no valued lines it is the
  first page. The cursor (`CostCycleState.Cursor`, `CostCycleSettled.Cursor`) is the number of valued lines covered,
  equal to their number while only the final block is left and null after it; a cursor stored before #788 counted
  changes and is clamped to the number of valued lines (MF335). A run of a period is refused
  `cost.cycle-previous-unsettled` while an earlier open period's settlement has a page left (status `posting`), also
  with `useFixedValues: true` (`CycleSettlement.Earlier`). A page refused by the plan footprint limit writes nothing and
  the next run continues from the same cursor.
- **Scan marks** (decision 100). Each `cost-cycle-stream` row also stores `ScanVersion` (the highest movement version its
  run read), `LaterVersions` (the versions up to it with a line dated after the period), `ScanNotice` and `LaterNotices`
  (the same for the stream's applied cost notices). The next period's build reads only the listed rows and notices and
  those above the marks; the rows it skips are dated in or before the previous period, so they count as due for the
  pending check and their values are in that row's closing. Without a previous row, or with one written before #788
  (marks null), it reads from version 1 and notice 1.
- **Footprints** (MF331–MF341, measured with the in-memory kernel). MF264's history (2,506 valued lines) settles in
  three pages of 2,003, 2,004 and 1,155 names with the product's budget (was one run of 5,069), and the December close
  touches 391 names (5,098 before #788), reading the line rows of GR-50 only: 256 of them are Inventory's rows of the last
  movements ([ADR 0064](../../adr/0064-cost-pending-close-rows.md)), and the other 135 have a limit of 150 (MF333). With twenty
  issue documents instead of five the close grows by the 15 more movement rows only. MF341 (the same 2,500 issues as
  single-line documents, a limit scenario) has a base of about 2,540 names, so its budget is the 500 floor: eleven pages of
  about 3,040 names and a close of 2,581 (measured with #788). A change on a sale's line (an outbound line with a party)
  also writes the `inventory.cogs-adjustment` record that `cogs.adjustments` lists, as the costing worker's forwarded shares
  do (E78). The settlement emits `cost.cycle-settled` (with `Equations`, the text of each stream's and cycle output's
  equation, for explain) on `inventory.cost-cycle-log`, saves `cost-cycle`, `cost-cycle-stream` and
  `inventory.cost-cycle-line` (the cumulative change per stock line), emits Inventory's `cost.applied` with no lines and
  a `PoolRevaluation` on each member stream (built by Inventory's `CycleCostEvents.PoolRevaluation`), and sends the cycle orders notices with source `cycle:{key}:{period}`
  (notes `cycle-consumption`, `cycle-output` and `cycle-difference`), which the production costing worker applies
  (it adjusts the orders named by the period's index rows when it sees `cost.cycle-settled`).
- **Fingerprint.** SHA-256 of the system's text (streams with start values, Q, K and terms; line roles and external
  values; orders' pools, D and outputs), the basis and the previous month's settlement fingerprint. The settlement's own
  effects never change it (MF214); a late posting, notice, a resettled earlier month or a basis change does.
- **Refusals**, in order: `cost.cycle-not-found`, period checks, `cost.cycle-history-too-long` (more than 24 open
  periods of the cycle before this one, args `months`, `period`; E79: older periods are never ignored),
  `cost.cycle-previous-unsettled` (for the fallback only while an earlier period has a page left), `cost.cycle-pending` (also while a member's long notice from before #1005 is applied in part, whatever its date: the re-take takes only whole notices back out of the pool; and while a late cost is passed on only in part in a member's stream, #943: its lines have only some of it), `cost.cycle-up-to-date`, then `cost.cycle-singular` or `cost.cycle-negative-cost`.
  With `useFixedValues: true` cycle outputs take fixed values (last settled unit cost, else provisional, else
  `cost.cycle-fixed-value-missing`), negative unit costs are floored at zero, an order with no other output sends what
  its pool leaves to the cost difference account, and the reason is `singular`, `negative`, `previous` or `requested`.
- **Close blocker** `cost.cycle-unsettled` (hard; reasons `not-run`, `stale`, `singular`, `negative`, `previous`,
  `posting`; a history over 24 open periods shows as `previous`). **Worker plans** (`InventorySlots.CyclePlans`): the
  oldest open month first (of the oldest 24), one plan per cycle; a fixed settlement made only because of an earlier
  month goes back to solved once that month is settled, and only when the solved system is regular and non-negative,
  so a run that would be refused is not sent again under the same id every pass.
  A plan also says how often its month was settled so far (`CyclePlan.Settlements`, the version of the month's `cost-cycle` record). It
  is part of the worker's command id, so inputs that return to earlier values are settled again (#1031).
- **Changed members** (`cost.cycle-changed-members`, #983): the members that an earlier version let become FIFO, by location, with the
  value on the account (`StockState.Value` + `CostState.AdjustmentTotal`) and that of the layers. A cycle settled after the change writes
  to a pool the item no longer has, so the two can differ. An item is listed also when they agree: goods issued since
  can have been charged too much. The read does not tell whether a period was settled after the change. While cost is pending
  (a movement, a notice or a forwarding not costed yet) the difference is empty and `costPending` is true: the account has a movement at once,
  the layers only when it is costed. While the item has not moved at any of its locations since the change, `item.reverse-costing-method-change`
  puts it right; the next movement takes that way out away (`item.moved-since-method-change`), and nothing corrects the item after that yet.
- **Reads** (`CycleReads`): `cost.cycles` (`?period`, default this month) lists each cycle with activity or a
  settlement and its status and basis; `cost.cycle` (`?key&period`) lists each member stream's equation, solution,
  start and closing value or `droppedOut`, and each cycle order's settled cycle-output values. For a key that is not a
  cycle but lies on a loop cut by standard items it shows, per standard item, the information-only actual unit cost
  (the loop solved with receipts at their stated values and outputs at their attributed actual), its standard and its
  variance (PPV plus its outputs' variances) (decision 40). Nothing posts from it.
- **Explain** (`CycleLineExplainer`): a line of a settlement entry names the cycle, the period and basis, the unit
  costs it uses (fraction and round6) and the stream's equation (Q_s and the quantities of its terms); a WIP line also
  the order's cycle outputs and their cost terms.
- **Placement.** The contract types (`SettleCostCycle`, `CostCycleSettled`, the records and read rows) live in
  Inventory (`CycleContracts.cs`); Manufacturing registers the handler, records, reads, close blocker, plan provider and
  explainer and answers `InventorySlots.CycleMembers`.
- Reversing an output whose stock lines have no standard item posts the take's difference to the order's WIP
  (errata E18, E63), also for an average returned output.

## Subcontracting (M4, #523)

What increment M4 adds (spec [manufacturing](../../specs/manufacturing.md) §14, MF140–MF149, MF169, MF192, MF193,
errata E43–E52 and E65). Code: `Subcontracting.cs`.

- **The link.** Provides Orders' chained slot `purchase.subcontract-link` (`OrderSlots.SubcontractLink`,
  `LinkProvider`); it keeps an earlier provider's refusals, so its checks always run. For the subcontract lines of `purchase.create-order` and `purchase.change-order` it checks that the
  production order exists (`production.order-not-found`) and is released (`production.order-not-released`, both on
  `lines[i].productionOrderNo`), that the operation exists and is at a subcontract work center
  (`production.operation-not-subcontracted` on `lines[i].operationNo`), and that the purchase order's vendor is the work
  center's (`production.subcontract-vendor-mismatch` on `vendorId`, arg `vendor`; a change checks unchanged lines only
  for this when the vendor changes, E44). For receipts and their reversals: the order is not closed
  (`production.order-closed`, suggesting `production.reopen-order`), the date not before the order's start or its last
  row (`production.posting-before-order`, `production.backdated`, E47), and a receipt line's `forUnit` names an output
  of the order with its tracking (`production.unit-invalid` on `lines[i].forUnit`, E43). The answer gives each line the
  order's output item and its product posting group (whose order posting setup gives GRNI and the price-difference
  account).
- **Contributors** (Contribution.Records, see Kernel.Abstractions), after Orders' own: on `purchase.post-receipt` each
  subcontract line puts its value into the order's WIP (the release snapshot's WIP account, the production order
  reference, no party) against the line's GRNI with the vendor (and the source amount in a foreign currency); on
  `purchase.reverse-receipt` the exact opposite on the reversal's date; on `purchase.post-invoice`,
  `purchase.post-credit-memo` and `purchase.reverse-credit-memo` the difference D of a matched subcontract receipt line
  (Orders' `purchase.receipt-invoiced` or, negated, `purchase.receipt-invoice-credited`) moves from the
  price-difference account (with the vendor, E50) into WIP, open or closed (MF142, MF143). With a capitalisation account
  in the manufacturing settings each of these also posts the by-nature pair: the price-difference account (services)
  against capitalisation (decision 73). One movement row per order and document, kind `subcontract`, holds a
  subcontracting cost line per receipt line (the receipt's `forUnit` as the line's unit; a reversal negated; a difference
  with quantity 0), and the order's `production-pending` row is saved. A difference on a closed order lists it in
  `production-open` again until the worker has costed it.
- **Events** in the order stream: `production.subcontract-received` (MF140, MF193),
  `production.subcontract-receipt-reversed` (E48; it also carries `forUnit`) and `production.subcontract-invoiced`
  (E65: the difference, the document and its date). The order's fold adds the quantity to the operation's
  `doneQuantity` (net of reversals) and the value to the order's posted pools, and moves `movements`, and `lastDate` for receipts and reversals only (a difference is dated by its invoice and never makes later postings backdated).
- **Costing.** The production cost stream reads a `subcontract` row as cost lines on the subcontracting element (like a
  time line with no hours); the standard output's variance on that element is the subcontracting variance (MF141). The
  worker runs `production.adjust-cost` on the new events; on a closed order its difference is then settled at once by
  the closed-order check, as every late cost is (MF143, #598).
- **Proposals.** Query `production.subcontract-proposals` (MF148, E49): one row per subcontract operation of a released
  order (`{orderNo}:{operationNo}`; item, work center, its vendor, quantity, the operation's subcontract price), where
  quantity = the order's planned quantity less the subcontract lines of purchase orders not cancelled (drafts count)
  naming the order and operation; rows with nothing left are left out. List index
  `manufacturing.subcontract-proposals` over the released orders' operations with a subcontract price (O(page)), and
  `manufacturing.subcontract-on-order` over the purchase orders, partitioned by the production order their subcontract
  lines name (O(purchase orders of that order) per row).

## Lot traceability (M5, #524)

Spec [manufacturing](../../specs/manufacturing.md) §15 (MF150–MF159, MF170, MF182). The trace edges and the
`lot.trace` read are Inventory's (Modules.Inventory, "Lot traceability"); they read the cost object
(`production-order`) that consumption and output lines carry, so production genealogy needs nothing more here.
Consumption's reservation draw-down follows erratum E67 (Reservations, above).

## Read side

- Lookup `work-center` (code, name).
- Records `bom` and `routing` (id = item no.): every version with status, valid-from, lines or operations, and who
  certified it. The `bom` record lists the versions of every alternative of the item (each with its `alternative`,
  alternative 1 first) and populates `RecordSnapshot.Streams` with every alternative's stream when there is more than
  one (#528); the `bom-version` lookup offers one option per alternative and version (the label names an alternative
  other than 1) and accepts an `alternative` filter alongside `itemNo` and `status` (#528).
- Query `bom.where-used` (filter `componentItemNo`, an item picker): one row per certified BOM version that uses the
  component, with the summed quantity; `openField` `itemNo` (a row opens the parent's BOM).
- Web lists (#504, `ManufacturingListReads.cs`, docs/specs/operations-web.md): `bom.list`, `routing.list` (current
  version, valid from, version count, `hasDraft`), `work-center.list` (kind, rates, subcontractor name; filters `kind`,
  `blocked`) and `overhead-rule.list` (filter `basis`), with `work-center` and `overhead-rule` records. The `bom` and
  `routing` records gain *Used in* (bom) and the version actions *Certify* / *Kinnita* (while a draft exists, hidden
  `HasDraft`) and *Close version* / *Sulge versioon* (while a certified version exists, hidden `HasCertified`), each
  prefilled with the item and picking the version in the form; lookups `bom-version` (filters `itemNo`, `status`, `alternative`) and `routing-version` (filters `itemNo`, `status`). Inventory's `cost-version`
  record gets *Roll up* (`standard-cost.roll-up`, `versionCode` prefilled), whose `itemNos` are item references.
  Views: the *Manufacturing* section (scope `manufacturing.setup`), each grid naming its bar filters; where-used says
  `create: false`. Reads and views only: no command or event changed.
- Record entities are `production-order` and `production-posting` (`ProductionReadNames.Order`/`Posting`): the
  kernel allows only lowercase letters, digits and `-` in an entity, so the spec's `production.order` cannot be one.
- Record `production-order` (`ProductionOrderReads`, MF175, MF182, MF240, MF241): header; components with expected,
  consumed, the value of the material consumed (the cost lines' material element, actual), reserved (the order's
  reservation rows on the stock streams) and shortage (open − reserved while released), with a `reservation.short`
  warning per short line; operations with expected and actual hours; the outputs of the cost stream (document, lot or
  serial, attributed by element, standard credit, variances by type); WIP by element (the cost lines, less the values
  reversed outputs were posted at, less what the outputs were attributed; unsettled standard variances stay on the outputs, `production.wip` has the ledger figure);
  the posting documents in order; the genealogy, inputs and outputs by item, lot and serial, net of reversals. It reads
  the order, its cost stream, its movement rows and its components' stock streams: O(lines of the order).
- Production in the web (#517, docs/specs/production-web.md; reads and views only, no command or event changed):
  - Query `production.order-list` (columns order no., item, description, location, status, start and due date,
    quantity, output quantity; search order no., item, description; newest first; filters `status`, `itemNo`
    (picker `item`), `locationCode` (picker `location`), range `startDate`): list index
    `manufacturing.production-order-list` (company, status and item partitions): O(page) (MF181).
  - Query `production.posting-list` (posting date desc, then number; filters `kind`, `orderNo` (picker
    `production-order`), `itemNo` (picker `item`), `reversed`, range `postingDate`): its own list index; opens the
    `production-posting` record.
  - Query `production.wip` (open orders; `closed=true` the closed and cancelled ones; filter `orderNo`). Since #596
    (decision 92) an order is listed **from its release on** (`ProductionWipEntryRow.Listed`: released or closed status, a cost
    stream, or `CancelledAfterRelease` for an order cancelled while released, so rows written before #596 rebuild to the
    same values, except an order cancelled while released, whose mark a rebuild sets). List index entries are written
    when the row is written, so an order released before #596 without a cost stream appears once its row is written
    again (when the worker applies its release row); none is lost after the worker has caught up, not from its first `production.adjust-cost`: an
    order without a cost stream shows charged, attributed and WIP 0.00 and `costPending` true until the worker applies
    its rows; a draft, and an order cancelled as a draft, is never listed. The projection
    `manufacturing.production-wip-entry` writes the order's WIP entry on every order event and on
    `production.cost-applied`, and adds up the variances each `production.variances-settled` posted, in a company
    partition and `closed:true/false` partitions: O(page), per row the cost stream and the pending reads (no read of
    the variance stream). Charged, attributed (actual-cost outputs at recognised value, standard outputs at posted value
    plus the settled variances on the entry, plus abnormal loss, plus the reversal difference that is booked) and WIP; a
    standard order closed without output therefore shows its settled variances as attributed and no WIP (PW53, MF105).
    `reversalDifference` is the order's *Reversal difference* as of its last batch: part of WIP while the order is open,
    of attributed once it is booked (#910, PW137).
  - Query `production.wip-reconciliation` (scope `cost.adjust`, filter `differenceOnly`): per order (the same orders as
    `production.wip`; one without a cost stream has charged and attributed 0.00, so its difference is its ledger WIP
    while it is pending), paged by order no. descending over the WIP index, the cost stream's WIP (attributed as `production.wip`, from the entry's settled
    variances) against the ledger's WIP lines with the production reference. Since #515 (errata E89, E90) the ledger side
    is read per order on the page, by its production reference (`BalanceTarget.CostObject`, ADR 0039), so a page reads
    O(its orders' entries) and WIP lines of other orders or without a reference are never read; an order with more
    referenced entries on an account than `MaxLedgerPages` (an injected option, default 1,000) explain pages is refused
    `production.wip-reconciliation-too-large` (args `order`, `account`). Alongside the page, `QueryPage.Summary` carries `WipReconciliationSummary` (#538): O(1) WIP account balance from `account_cost_object_balance`, Σ referenced ledger WIP, unreferenced difference, per-account `BalanceTarget(Account, WithoutCostObject: true)`, and `production.wip-unreferenced-balance` warnings when unreferenced WIP is non-zero.
    With `differenceOnly` the page cannot know which orders differ before it builds them, so it builds a row (the cost
    stream plus one ledger query per WIP account) for every order it scans until the page is full: with few differing
    orders that is one query per order of the company, not per order shown.
  - Query `production.unit-costs` (`orderNo` required, else `query.parameter-required`): per output line and unit, the
    document, posting date, serial or lot, direct, shared and attributed cost, standard credit, variance, recognised,
    whether on hand, the shipment and the customer's name; `openField` `documentNo` (MF177). A reversed output that leaves a
    reversal difference keeps its row, with `reversedOn` and `reversalDifference`, no cost and not on hand (#910, PW137);
    the other reversed outputs are not listed.
  - Query `production.absorption` (filters `workCenterCode` and `ruleCode` (pickers), range `period`, default the last
    12 months, at most 120): one row per work center and month (hours, labour, machine, overhead) and per fixed rule and
    month (normal capacity, F_actual, volume variance, `settlement`, plus `correctedHours`, `correctedOverhead`,
    `returnedReduction` and `returns` grouped by original month so the read reconciles to the month's postings on the
    expense and absorption accounts, #646), with `production.overhead-actual-changed` when
    F_actual moved after the settlement; `openField` `ruleCode`.
  - Query `production.fixed-overhead-actual` (filters `ruleCode`, `period` as `yyyy-MM` or a date): per expense account
    of the fixed rule, its net movement in the month and the F_actual the settlement used.
  - Query `stock.reservations` (registered here, entity `production-order`, `openField` `orderNo`): the reservation
    rows of an order (order partition, by line, location and lot) or of an item (item partition, by location, creation sequence,
    lot), pickers `item` and `location`.
  - Record `production-order` (`ProductionOrderView`): header, components (expected, consumed, reserved, shortage,
    open), operations, outputs (`produced`), inputs, cost by element, WIP, abnormal loss and reversal difference (the web app
    says under the last one when it is not booked yet), the posting documents and `[Warnings]`
    `reservation.short` per short line (its next step is *Reserve material*, `production.reserve`, opened with the
    order filled in). Its actions follow the status and the hidden flags: *Change* and *Change lines*, *Release*,
    *Cancel order*, *Post consumption* (open lines prefilled), *Post time*, *Report progress*, *Post output*, *Reserve
    material*, *Release reservation*, *Close*, *Reopen*, *Update cost* and *Settle variances*; related lists
    *Postings*, *Unit costs* and *Reservations*. A pending cost (the worker has not caught up) offers *Update cost*
    (`production.adjust-cost`, prefilled with the next cost version and sources). *Settle variances* is offered from
    `variancesUnsettledFrom`: the oldest unsettled month that has ended, or for a closed order any unsettled month
    (#598).
  - Record `production-posting`: kind, order, posting date, reversed on, lines; *Reverse* while not reversed and the
    order is open (hidden `orderOpen`: not closed and not cancelled). Both `production-order` and `production-posting`
    look up the raw route id before falling back to `Uri.UnescapeDataString` so literal `%` is never double-unescaped (#535).
  - Lookups `production-order`, `production-posting`, `production-component-line`, `production-operation`,
    `production-output-line` (filter `orderNo`; the line number as the id, matched exactly or by item / work center),
    `production-component-lot` (filters `orderNo`, `componentLineNo`; a lot's availability plus the line's own
    reservation), and `overhead-rule` all use language-neutral detail strings (item/quantity/location, dates, hours,
    rate/unit rather than English-only status/kind/basis prose, #535).
  - The `overhead-rule` record gains *Absorption by month* and *Settle fixed overhead* (fixed rules only, hidden
    `fixed`). The `item` record gains *Production orders* and *Reserved for production*.
  - Views: the five grids of the *Manufacturing* section (*Production orders* 10 with *New production order*,
    *Production postings* 20, *Work in progress* 30, *WIP reconciliation* 32 for `cost.adjust`, *Absorption* 35), each
    naming the filters its query can show (LV50), two `page` views (*Shop floor terminal* 15 → `/manufacturing/shop-floor`
    and *Planning board* 25 → `/manufacturing/planning-board`, spec [shop-floor-planning-board](../../specs/shop-floor-planning-board.md), #154), and thin form views for every production command with the
    line-number and lot pickers as field hints and, on `item.change-costing-method`, a query preview of
    `item.costing-method-change-effect`.
  - The M2 commands carry en/et labels on every member (nested ones too), references, options and hints;
    `production.change-order`'s `components` and `operations` are `[KeepWhenEmpty]` (an empty grid keeps the stored
    lines).

- Explain (`ProductionLineExplainer`, MF178): a variance line of `production.settle-variances` names the type, the
  order, its standard outputs' documents and the cost sheet's cost version, and per operation the hours and the actual
  rate against the sheet's (`production.variances-settled` carries this as `Basis`, `VarianceBasis`; the cost version
  comes from `production.order-released` `CostVersion` through the movement rows' detail).
- Explain (`ReversalDifferenceExplainer`, #910): the cost difference line of a `production.adjust-cost` batch names, per
  reversed output of the order, its posting, order, item and the day it was reversed (`production.reversed-output`), the
  value it was posted at (`production.reversed-output-posted`) and what the units its reversal took cost now
  (`production.reversed-output-cost`). When the line books only a change, `production.reversal-difference-before` says how
  much was booked before. All of it comes from the batch's own `production.cost-applied` (`Reversals`,
  `ReversalDifference`, `ReversalDifferencePosted`).

**Record existence probe (#745).** Three records declare `RecordReadDefinition.Locate`: `bom` (a multi-stream record
whose id is the item: alternative 1's stream, which the read puts first, by one row read; an item without alternative 1
costs a bounded scan of its alternatives, `BomAlternativesAsync`, which the read shares) and `production-order` and
`production-posting` (`GetByRouteIdAsync`, shared with the reads: the raw route id first, then unescaped). A provenance
source or the activity log's record filter therefore reads BOM and order state rows only, never the order's costs,
movements and stock. The other records use the kernel's key-form probe.

## Extension points

- Provides `purchase.subcontract-link` (Orders) and contributes to `purchase.post-receipt`, `purchase.reverse-receipt`,
  `purchase.post-invoice`, `purchase.post-credit-memo` and `purchase.reverse-credit-memo` (M4, above).
- Fills `finance.account-uses` with use `wip`, which allows no direct posting.
- Declares `manufacturing.registered` (chained, default false; this module answers true). A localization skips its
  manufacturing setup steps without it.
- Validates `item.update` and `record.restore-version` (above).
- Adds `production.cost-pending`, `production.overhead-unsettled`, `production.variance-unsettled` and
  `cost.cycle-unsettled` to `period.close-blockers`.
- Provides `inventory.cycle-members` and `inventory.cycle-plans` (M3b).
- Declares the decision rule `manufacturing.reserve-material` and registers its named provider
  `manufacturing.reserve-none` (#549, above).

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `production.create-order` (kind `production.order`, MO; start date, location), the three production postings (`production.posting`, MP) and the cost documents of `production.adjust-cost`, `production.settle-variances`, `production.settle-fixed-overhead` and `cost.settle-cycle` (`cost.adjustment`, CA; asked only when a number is drawn). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Invariants

- The graph rows equal an independent Tarjan oracle over the union of every certified version's edges in any
  certification order, cycles only among non-standard items; closing versions changes no row
  (`ProductionGraphPropertyTests`). Reads stay within what the new edges reach (`ReviewRulingsTests` R1). Replay rebuilds
  identical state.
- The production close blockers equal a scan of every order's movement rows, notices, cost row and settlements after every
  step of random histories, in memory and on PostgreSQL, also after a rebuild and on a database without the close rows;
  a close's footprint is the same with 50 and with 1,100 finished orders (`CloseFootprint/` tests, #809).
- A certified version never changes (MF11). The roll-up is deterministic: the same inputs give the same entries,
  marked unchanged (MF31). Simulate = commit (MF32).

## Archived companies (#699)

[company-archive](../../specs/company-archive.md) CA43: the period-end pass of `ProductionCostingWorker` leaves an archived company out (read in the same committed
read as its day). Production costing that follows a committed event is not stopped.

## Transient kernel answers (#318)

A `kernel.locks-exhausted` answer ([period close](../../specs/slice-4/period-close.md) decision 18, "as with a conflict") to any of `ProductionCostingWorker`'s commands
(the production cost batches, `production.settle-variances`, `production.settle-fixed-overhead`) is not a Refused
outcome: the worker throws `TransientResultException`, and the production costing service counts it as transient (the
event is delivered again up to `TransientAttempts`; the period-end pass logs it and runs again on its next tick).

## Known limits and follow-ups

- M4: a cost line shared over several outputs is split per output total first and then by element (MF95), so the
  subcontracting element summed over the outputs can differ from the subcontract cost by a cent per output.
- M2 (#151): production cost notices to output layers carry a note (order, unit, shared pool and attributed cost
  before and after) that the explain of a forwarded COGS line shows (MF179). Costing part C in the
  output items' layers is built (Modules.Inventory, "Costing part C"); `production.cost-applied` names the output
  streams it sent notices to (`ICostDependants`), and its notices to one stock stream are numbered together
  (`CostNotices.SendAll`).
- The worker sends fixed overhead settlements (the period-end pass's and decision 83's) only when the host gives it an
  explain service (the server's does). A month whose fixed-rule hours are all reversed after its settlement keeps
  its orders on the hours row with 0 h, so the blocker and the pass list it and the pass settles it on H 0 (untested).
  A reversal counts in its own month, so a January reversal of December hours gives January negative hours, which the
  pass now settles automatically (pre-existing handler behaviour for H < 0; follow-up). After a settlement the pass
  reads F_actual once more and settles again if a posting slipped in between.
- Changing a cycle member to standard does not recompute the graph: the cycle stays recorded.
- M3b limits: the cycle reads, the close blocker and the plan provider rebuild each open month's system, so their cost
  grows with the open history and the stock movement rows (review M2 of #531; follow-up issue). After #788 a cycle's
  plans no longer grow with the lines of a period but still with its movement rows (one name per document of a member
  stream dated in the period or posted since the previous period's mark), its external inbound lines (2 names each),
  its cycle orders (about 4 each), a period without a previous stream row (the members' whole history: a new cycle over
  long-history members, the first period after #788 is deployed, a period after one in which a member was dropped) and
  the re-take in the final block (2 names per costed later line; not paged); follow-up #792. A plan above the limit is refused
  `kernel.plan-too-large`, never a crash. The re-take keeps a later transfer-out's value, so a transfer between member
  streams dated after the period is valued differently when the costing worker costs it before the final block than
  after it (found by MF338; #793). Under the fallback, the fixed values a page reads from P−2's settlement can change
  between the pages of P when P−2 is settled again in between (pre-existing; #794). Abnormal loss on
  member consumptions is not a linear term; transfers to streams
  outside the cycle are external values; the settlement writes no `production-cost-row` state itself (concurrency with a
  worker batch on a cycle order is caught by the order's notices); the loop read handles purchase receipts of standard
  items (no charges on them).

## Accent-insensitive lookups (#327)

Spec [list-usability-2 section 7](../../specs/list-usability-2.md): lookup word keys are folded (`ListKeys.SearchFold`, marks off), so the work center, overhead rule, production order and production posting lookups raised their definition version to 2
and are rebuilt on the next start; a search without accents (`pohja`) finds accented options. Their sort keys are
unchanged (names in this module's lists keep the invariant order; a collated order can follow with the same overload).
