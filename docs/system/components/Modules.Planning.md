# Modules.Planning (`src/NewDay.Modules.Planning`)

> Material requirements planning, increments P1, P2 and P3 (#492): the item planning parameters, purchase sourcing and
> cutting pattern records, and
> the plan itself, which is a **read** computed from committed state on every request and never stored. For up to 20
> top items at one location it adds up the demand (production components, released sales lines, safety stock and the
> components of its own proposed production orders), sets the supply against it (reservations, lots on hand, open
> purchase and production orders), and proposes production and purchase orders with lot sizing, lead times and vendor
> choice. People see it in the Manufacturing section (Material requirements, Planned orders, Planning setup); agents
> read it through the queries and the MCP read tool `planning_plan`. It depends on the contracts of Inventory, Orders,
> Manufacturing, Purchasing and Finance; none of them depends on it. P2 cuts items from coils and remnants: a cut item
> is planned from lots, incoming coils and new purchases in a fixed class order, cheapest first, with first-fit
> decreasing, and its proposals show the cuts, areas, yield and costs. X1 (#549) makes four of the plan's choices
> replaceable decision rules: the vendor choice, the demand priority, the stock and receipt order and the lot size. X3
> adds a fifth, the cut step's coil choice, and has the cut step ask the vendor choice and the lot size too. A
> company keeps the built-in rule (today's planner) or binds one to an installed provider. P3 saves proposals as a
> numbered **proposal set** (an agent, a schedule or an external planner, X2), and a person accepts it; the acceptance
> creates the production and purchase orders in the same commit. Country-neutral, deterministic (no clock, no
> randomness, no LLM).

**Specs:** [planning](../../specs/planning.md) P1 (MRP1–MRP47, errata PE1–PE22), P2 (MRP50–MRP66, errata PE23–PE32),
P3 (MRP70–MRP89, errata PE33–PE47), [planning extensions](../../specs/planning-extensions.md) X1 (PX1–PX29,
PX100–PX104, errata PXE1–PXE21), X2 (PX30–PX44, errata PXE24–PXE33), X3 (PX45–PX69, PX106–PX108, errata
PXE34–PXE37), [filter-pickers](../../specs/filter-pickers.md)
§7 (FP70–FP74), [list-usability-2](../../specs/list-usability-2.md) §5–§6 (LV80–LV89), [price-rules](../../specs/price-rules.md)
(#549: `planning.sourcing-price`, decision 14). **ADRs:** none of its own (the
decisions are in the spec, logged on #194); X1 applies [ADR 0041](../../adr/0041-replaceable-decision-rules.md) and the
kernel's [rule bindings](../../specs/rule-bindings.md).
**Reference:** [commands and events](../reference/planning.md) (generated).

## Concepts

- **Scope**: the top items of a read and every item reached through the inputs of the default BOM alternative's
  certified versions that overlap the horizon, for items whose replenishment is production. Planned by **level** (the
  longest path from a top item), then item number.
- **Requirement**: one demand row of an item: a `production-component` (rank 1), `sales-line` (2),
  `planned-component` (3, an input of a proposal of this plan) or `safety-stock` (4). Ordered by date, rank, document
  number in number order (SO-2 before SO-10), line. Demand before `asOf` is dated `asOf` and marked past due.
- **Coverage**: phase 1 covers each requirement by its own reservation, then stock (lots by expiry, then key), then
  incoming orders by date. Phase 2 covers what is left first from an earlier proposal's excess, then from leftover
  stock and receipts, then by a new or joined proposal; what is left is uncovered. Reservations are taken in two
  passes: every lot-specific reserved part comes off its own lot first, then the reserved parts without a lot take
  what is left, in creation order and lot order, so no lot is handed out twice (erratum PE16). Its status is the worst that applies: uncovered > late > proposed > covered.
- **Proposal**: `P-n`, production (start = due − lead time, moved to `asOf` and marked late when earlier; the BOM
  version valid on the start date; with none, the warning `planning.no-bom-version` (field `itemNo`, args `item`,
  `date`) and its inputs are not planned, erratum PE21) or purchase (the cheapest on-time sourcing in base currency,
  then lead, vendor name, id and the version's valid-from; none on time: the earliest arrival). A proposal's inputs
  apply the scrap percentage for standard and co-product BOMs alike, as Manufacturing's production order does
  (erratum PE20). A proposal within the item's batching window of the previous one joins it.
  Lot sizing: minimum, then multiple, whole units for serial items, whole batches for co-product BOMs. A purchase with a
  chosen sourcing (P1's, and the cut step's purchased material) takes the larger of the sourcing's and the item's
  minimum, then the sourcing's multiple, else the item's (#600, decision 23); production proposals and purchases
  without a vendor use the item's parameters only. The batching window joins proposals of one read; for an item with `joinDraftOrders`
  a requirement no proposal takes may join a **draft order an acceptance created** (C1, #610, below). Its `excess` is what is left after every requirement it serves.
- **Change proposal** (C1, #610): a production or purchase proposal with `changesOrder` (and `changesLine` for a
  purchase line), `orderVersion` and `quantityBefore`; `quantity` is the order's new total. Phase 2 step 2b: when no
  proposal of the read joins, the qualifying drafts (created by a planning acceptance, per the sync projection below;
  production: default alternative, no batches, BOM lines unedited; purchase: the chosen vendor and currency, an item
  line at the location; not already changed in the read) are offered to `planning.draft-order-join` in due date,
  order number, line order. Sized by `planning.lot-size` with `Served` = `quantityBefore` + served, so its quantity
  = `quantityBefore` + pegging + excess. A production change explodes per BOM line the increase
  `production.change-order` will make from the order's own BOM version (`Planner.LineQuantity` copies
  Manufacturing's formula), dated the order's start. Issued, released and hand-made orders are never changed.
- **Cut item** (P2): an item replenished by production with at least one unblocked cutting pattern. Its scope
  follows the inputs of **every** BOM alternative (not only the default), so each pattern's coil item is planned too
  (erratum PE31(b): a blocked pattern adds no edge). Items of one level are planned cut items first, by their longest
  piece length ℓ descending, then item number; then the others by item number. Rows are still output by level, then
  item number.
- **Lot classes** (P2): a lot of a coil item is `remnant` (on hand < `remnantLength`, or narrower than
  `nominalWidth`), `opened` (on hand < its received length) or `new`. Open receipts are `incoming` virtual coils
  (split at `nominalLength`, `nominalWidth` wide, available on the receipt date). Supply the cut step creates is
  class 5 virtual coils, labelled "Planned supply" (wire `purchase`). Equal virtual coils are kept as one length with a count (PE32). The class uses the quantity
  on hand (PE25); the fit and batches use what is available. A virtual coil of an item with no `nominalWidth` fits
  nothing and warns `planning.nominal-width-missing` (PE32).
- **ℓ** (P2, PE32): the pattern's BOM line quantity per batch with its scrap, round6(quantityPer × (1 + scrap% ÷ 100)),
  as Manufacturing consumes it. It is used for the fit, the batches, `lengthUsed` and the material row. The areas use the
  geometric length (quantityPer × batches).
- **Cut step** (P2, phase 2 step 3 of a cut item): a cut item's step 2 takes only on-time receipts; its own late
  receipts are `incoming` candidates. The fitting candidates (alternative × coil: width ≥ the pattern's used width,
  length ≥ ℓ) are taken in the order `planning.cut-candidate-order` answers at stage `coils` (X3). Its built-in is
  class rank, then (class 4) date and an own receipt first, then cost per unit round6((m × ℓ − b + o) ÷ n), unknown
  last, available length, alternative, input item and coil key. Each takes min(⌈remaining ÷ n⌉, ⌊left ÷ ℓ⌋) whole
  batches from one coil into a cut proposal for (item, alternative). It joins the latest one within the batching window
  that starts on or after the coil's date. The pattern is checked against the BOM version valid on the start, where the
  planned item's pieces per batch must also equal its output per batch. A mismatch passes the candidate over with
  `planning.pattern-mismatch` (once per item, alternative and version). No version on that date warns
  `planning.no-bom-version`.
- **New supply** (P2, PE32): what is left gets new supply of a material, by the material's replenishment.
  - `purchase`: one offer per alternative, the version `planning.sourcing-choice` chooses among the fitting usable ones
    (X3; asked with `Cut`, each candidate's cut cost per unit on its own join and start). A declined alternative has
    no offer and warns `planning.cut-sourcing-declined` (args `item`, `provider`, `cutItem`).
  - `production`: a production proposal of the material by P1's dates; not when the material is itself a cut item
    (`planning.cut-chain-unsupported`). Only cut proposals are joined by cuts. Its cost is the material's stock average, or
    unknown.
  - `none`: no supply; the read warns `planning.replenishment-none`.
  The offers are ordered by `planning.cut-candidate-order` at stage `new-supply` and only the first is made (X3). Its
  built-in ranks by the cut's cost per unit on the start date the cut will actually use (on time first, else the
  earliest arrival). Only materials whose `nominalWidth` fits and whose `nominalLength` (when set) is at least ℓ are
  considered. The supply is created first and sized by `planning.lot-size` with `Cut` (X3), whose built-in is whole
  coils, ⌈batches ÷ ⌊L ÷ ℓ⌋⌉ × L, then the minimum and multiple. A supply that no batch is cut from is dropped. When
  no offer is left (no fitting usable sourcing, or every one declined, and no production offer), the first fitting
  alternative's purchased input gets a purchase with no vendor, dated as in P1 (the material's lead time), with
  `planning.no-sourcing` unless that material was declined (then only `planning.cut-sourcing-declined`) (PE31(e), X3 PX3-4). The cut's material, total and unit
  cost are then empty.
- **Cut proposal** (P2): its material is a `planned-component` row on the input item, already covered by the lots,
  receipts and supply proposals it cuts (with their class). It lists:
  - `cuts`, one per source: batches, length used, length left after the plan, `endPiece` (null for virtual coils and
    used-up lots; otherwise left < the shortest ℓ), areas in m², yield and scrap %;
  - `excessPieces`: co-product pieces of other items that no requirement took, including items outside the scope;
  - its costs: material − by-products + operations, per unit round6. An unknown material cost per length (no stock
    behind a production coil, no vendor) leaves material, total and unit cost empty.
  Pieces of another scope item are that item's supply from the due date in step 1, in proposal order (decision 10).
- **Basis**: SHA-256 of the read's parameters, the planner version (`planning-p3`) and every state read with its
  version. Every row of one read carries it; a page cursor of another basis is refused.

## Streams and state

| Stream | State | Fold |
|---|---|---|
| `planning-item/{company}:{item}:{location}` | `ItemPlanningParametersState` (record, each save a version) | `Decision.Save` |
| `planning-sourcing/{company}:{item}:{vendor}` | `SourcingState`: every version, `validFrom` ascending (record, append-only) | `Decision.Save` |
| `planning-cut-pattern/{company}:{item}:{alternative}` | `CutPatternState`: pieces, blocked, used width, piece length ℓ, input item, BOM version code (record, each save a version) | `Decision.Save` |
| `planning-proposal-set/{company}:{setId}` (P3) | `ProposalSetState`: the saved event, status (`saved`, `accepted`, `discarded`), accepted and declined ids, follow-ups, who accepted or discarded and why; `Origin` `plan` (saved with a scope) or `external` | `proposals-saved`, `proposals-accepted`, `proposals-discarded` |
| `planning-acceptance/{company}:{location}` (P3) | `AcceptanceState(Count)`: how many sets were accepted at the location (the acceptance version) | `acceptance-recorded` |
| `planning.acceptance-orders/{company}:{sha256(setNo)}` (C1, #680) | sync projection: the orders an acceptance's create follow-ups created in the same commit (from `proposals-accepted` and the `order-created` events); the set number is SHA-256 hashed so free-text `sourceRef` values never enter stream keys, locks or audit reads, and a hand-made order with a planning-like `sourceRef` is never in it. Read by the plan loader (in the basis), the save validator and the acceptance | kernel |
| `planning.cut-pattern-directory/{company}` (P3) | record keys of the company's cut patterns (`RecordDirectory`), so the save's validator finds them without a list read | kernel |

List indexes: `planning.item-parameters` (by company, item and location; key item, location) and
`planning.sourcing-versions` (one entry per version, by company and item; key item, vendor, valid-from) and
`planning.cut-patterns` (by company and item; key item, alternative). The plan
reads the indexes other modules keep: `inventory.on-hand`, `orders.sales-open-item-lines` (released sales lines of
the plan's item and location only, erratum PE18),
`orders.purchase-open-item-lines`, `manufacturing.production-open-components`,
`manufacturing.production-open-outputs` and `manufacturing.bom-where-used`.

## Commands

Scope `planning.setup`. Records, so no events and no postings; a new save is a new version (the kernel's
`record.restore-version` sets one back).
- `planning.set-item-parameters`: replenishment (`purchase`, `production`, `none`; null = production when the item has
  a certified BOM, else purchase), lead time 0–365 days, safety stock, minimum, multiple, batching window 0–90 days, and
  the nominal length, width and remnant length of a length item (P2). Refuses `item.not-found`, `item.blocked`,
  `location.not-found`, `planning.parameter-invalid` (args `min`, `max`) and `planning.nominal-needs-length-item`
  (the item's quantity is not a length, or its lots do not carry that dimension).
- `planning.set-sourcing`: appends a version (valid from, unit price > 0 with at most 6 decimals, currency, lead time,
  minimum, multiple, blocked). Refuses `vendor.not-found`, `vendor.blocked`, `currency.not-found`,
  `planning.parameter-invalid` and `planning.sourcing-version-past` (a version must start after the last one, arg
  `lastValidFrom`). It carries the consequence class `Price` (its unit price), so the command-warning rules treat
  a new sourcing price like any other price change.
- `planning.set-cut-pattern` (P2): the pieces (item, width in mm > 0 with at most 3 decimals, count ≥ 1) cut across
  one batch of an alternative, and blocked. The alternative must have a BOM (`planning.bom-alternative-unknown`,
  field `alternative`, PE32). Its latest certified version must be a co-product BOM with one input line, a lot-tracked
  length item whose lots carry width (`planning.pattern-input-invalid`, args `reason`). Every piece must be an output
  of that version and the planned item must be one of the pieces (`planning.pattern-output-unknown`). It also refuses
  `item.not-found` and `planning.parameter-invalid`. It saves the used width Σ width × count, the geometric piece length
  (the input's quantity per batch), the input item and the version code.

**Proposal sets (P3).** Scopes: `planning.propose` (save, discard) and `planning.approve` (accept; also needs a
person, `planning.accept-needs-person`).
- `planning.save-proposals` (setId optional: the command id in D format; `asOf`, `locationCode`, `proposals`, `scope`
  and `basis` for a set read from the plan, or `source` and `externalRef` for an external one, X2; `note`). The
  `ProposalValidator` checks every proposal against committed state the way the planner would make it: ids, kinds,
  quantity or whole batches, dates, vendor and price (the sourcing on the order date, else the base currency), and for
  a production proposal with cuts the pattern of its BOM alternative, each cut's lot, receipt or purchase proposal
  (wrong item, too narrow, over length, the batches of the pattern), and recomputes lengths, areas, yield and costs. A
  purchase without a vendor is skipped with the warning `planning.proposal-skipped` (`proposals[i]`, args `id`,
  `reason` `no-vendor`), and so is a proposal that draws only on skipped ones (`depends-on-skipped`); nothing left is
  `planning.proposals-required`. More than 500 proposals is `planning.proposal-set-too-large` (args `proposals`,
  `max` 500), checked before any proposal is read (PE51); more than 249 follow-ups is the same code (args `followUps`,
  `max` 249). Each proposal `id` is 1 to 30 characters of `[A-Za-z0-9._-]`, else `planning.proposal-id-invalid`
  (`proposals[i].id`, arg `max`; PE48), so `PLN-n/{id}` fits the 50 characters of a `sourceRef`. The set draws a number
  from series `PLN` (not gapless; the country pack defines it, EE v21) and records the location's acceptance version.
  Other refusals: `planning.set-id-invalid`, `planning.set-exists`, `planning.proposal-duplicate-id`,
  `planning.quantity-invalid`, `planning.date-invalid`, `planning.pattern-not-found`, `planning.cut-lot-not-found`,
  `planning.cut-lot-wrong-item`, `planning.cut-too-narrow`, `planning.cut-over-length`, `planning.cut-source-invalid`,
  `planning.scope-required`, `planning.source-invalid`, `planning.external-ref-invalid`, and the existing item, vendor,
  location and BOM codes. A purchase proposal sent without `unitPrice` gets the sourcing price (`PriceOf`) and is
  stored with `priceDefaulted` true (`SavedProposal.PriceDefaulted`, price-rules decision 14); a given price, no price
  or an older set has it null. The web's *Save proposals* and the scheduled save send no `unitPrice` on purchase
  proposals unless a person changed it, so the save fills it this way (the *Planned orders* list action no longer
  prefills `unitPrice`).
- `planning.accept-proposals` (`setId`, `proposalIds`; the MCP description says only a person may run it). The set
  must be `saved` (`planning.set-not-found`, `planning.set-not-open` with arg `status`); `proposalIds` left out
  accepts all, an empty list is `planning.proposals-required` (`proposalIds`, PE49); each id one of its proposals
  (`planning.proposal-not-found`), a cut's purchase proposal accepted too (`planning.proposal-depends`, arg `needs`),
  and no other set accepted at the location since the save (`planning.proposals-superseded`, args `savedAt`,
  `current`). It emits `planning.proposals-accepted` (with the follow-up ids) and `planning.acceptance-recorded`;
  `AcceptanceReactor` (an `ISyncReactor`) adds the follow-ups to the same plan: one `production.create-order` per
  accepted production proposal in proposal order (`plannedLots` from its lot cuts, `quantity` 0 when it has batches,
  `sourceRef` `PLN-n/P-k`), then one `purchase.create-order` per vendor, currency and order date, ordered by vendor
  name, id, currency and date (`sourceRef` `PLN-n`). C1 (#610): then one `production.change-order` per accepted
  production change proposal in proposal id order (`postingDate` the set's `asOf`, the new quantity), then one
  `purchase.change-order` per changed purchase order in order number order (every line as it is with an explicit
  unit price, changed lines at their new quantity, `expectedVersion` = `orderVersion`); ids
  `DerivedIds(…, setId, "production-change"|"purchase-change", orderNo)`; `AcceptanceFollowUp.OrderNo` names the
  order. Before that the handler re-reads each order and refuses `planning.order-not-draft` or
  `planning.order-changed`. The save checks change proposals (`planning.order-not-found`, `planning.change-mismatch`,
  `planning.order-not-draft`, `planning.order-changed`, `planning.change-duplicate`, `planning.quantity-invalid`
  rule `greater-than`); `planning.proposal-set-too-large` also counts changed purchase orders. For each purchase follow-up the reactor reads
  `rule-binding/{company}:purchase.price` (the read is in the acceptance step's read set); when it names a provider
  other than `built-in`, a proposal with `priceDefaulted` true is sent without `unitPrice`, so the bound rule prices it
  in the order's defaulter with its `priceRule`. Otherwise the saved price is sent, as before #549. Their ids are `DerivedIds` of the set and the proposal or vendor
  group. A refused follow-up refuses the whole acceptance (MRP73b).
- `planning.discard-proposals` (`[RequiresReason]`) discards a saved set.

## Events

P3: `planning.proposals-saved`, `planning.proposals-accepted`, `planning.acceptance-recorded`,
`planning.proposals-discarded` (the reference lists their members).

## Read side

- `PlanningReads.PlanAsync(scope, PlanRequest)` computes the whole plan once (`PlanLoader` reads, `Planner` plans) and
  returns the header, the requirement rows and the proposals. Purchase prices are converted with
  `ExchangeRates.Lookup` over a read context of the states the loader already read (the company and its currencies,
  all part of the basis); only the rate calendar provider comes from the host. When `ICommittedReads` is present, both
  hosting paths give the same plan (erratum PE19); without committed reads, no rate calendar is consulted (so the
  rate-outdated check is skipped). A currency without a usable rate skips its sourcings with the warning
  `planning.rate-missing`.
- `planning.requirements` and `planning.proposals` page over that plan with the cursor `p1.{offset}.{basis}`; a cursor
  of another basis is refused `planning.plan-changed` (field `after`), a malformed one is `query.invalid-paging`.
  Filters: `itemNo` (several, comma-separated, required), `locationCode` (required), `asOf` (default the company's
  today), `horizonDays` (1–366, default 90). Refusals: `query.parameter-required`, `query.parameter-invalid` (more
  than 20 items, horizon out of range), `item.not-found`, `location.not-found`, `planning.cycle-in-scope` (a BOM loop,
  args `items`), `planning.scope-too-large` (over 200 items, 2,000 rows of one item or 20,000 rows).
- **Rule session (X1, X3).** When the read scope has `Rules` (the host gives every scope one), `PlanAsync` opens a
  rule session for the five planning slots (`PlanningRules.Slots`) with `scaleItems` = the scope's item count (provider read cap 64 + 2 × items)
  and runs rule-bindings §3's passes around the planner: a discovery pass when a bound provider has a prefetch, one
  load, then real passes until no stream is missing; the loader's input is reused. A real pass that stops on the same
  stream as the one before (a stream the session cannot load) is rethrown at once instead of looping. The basis is computed after the
  last pass from the loader's reads and the session's `Reads` (existing bindings and every stream a provider read)
  together, sorted ordinal, so a binding change or a provider's record change moves the basis and refuses a stale
  cursor `planning.plan-changed`. With no binding record the session adds nothing and the basis is P2's byte for
  byte; with `Rules` null every rule is built-in. A `kernel.rule-*` refusal refuses `PlanAsync`,
  `planning.requirements`, `planning.proposals` and `planning.plan` as `QueryRefusedException` carrying the kernel's
  typed error unchanged (PXE2); a partial plan is never returned.
- **Overflow (X1 decision 8).** Any `OverflowException` in the planner refuses the read with
  `planning.amount-out-of-range` (field `itemNo`, arg `item`: the item being planned), bound or not.
- `planning.plan` (erratum PE13): one row, the header (scope with levels, `asOf`, horizon, status, warnings as code,
  field and args, basis), under the same filters and refusals; never a cursor. Warnings: `planning.partial-scope`
  (a certified BOM outside the scope uses a scope item; at most 6 where-used entries are read per item),
  `planning.replenishment-none`, `planning.no-sourcing`, `planning.rate-missing`, `planning.no-bom-version`,
  `planning.pattern-mismatch`, `planning.nominal-width-missing`, `planning.cut-chain-unsupported` (P2),
  `planning.sourcing-declined` (X1: the company's sourcing rule chose none of the candidates offered; args `item`,
  `provider`: the bound provider as the rule session loaded it (`IRuleSession.BoundProvider`), left out when none is
  bound and a refinement declined, so the text's optional part drops the name; the proposal has no vendor, as the no-sourcing path, and `planning.no-sourcing` is not given).
  `planning.cut-sourcing-declined` (X3 PX3-4): the cut step's sourcing rule chose none of a material's fitting
  vendors; field `itemNo`, args `item` = the material, `provider` (as above) and `cutItem`; "… so {item} is not bought
  for cutting {cutItem}." Once per material and provider. Its own code, so the catalogue has its own en/et text; X1's
  `planning.sourcing-declined` is unchanged.
- P2 columns: coverage parts carry `class` (`remnant`, `opened`, `new`, `incoming`, `purchase`) and `plannedLot`;
  proposals carry `excessPieces`, `cuts`, `materialCost`, `byProductValue`, `operationCost`, `totalCost`,
  `costPerUnit`. Material cost per length m: a specific item's lot unit value (`stock.lots` `unitCost`), else the
  stock's average; for an incoming coil the order line's price × the rate on `asOf`; for a purchase the sourcing cost.
- `planning.item-parameter-list`, `planning.sourcing-list` (one row per version, with the vendor's name) and
  `planning.cut-pattern-list` (P2): list index reads, O(page).
- **Sets (P3).** Read model `planning.accepted-orders` (`AcceptedOrderRow`, version 1, keyed by follow-up command id only): the order number each
  follow-up command id created (a C1 change follow-up names its order from the acceptance on), applied from `production.order-created` and `purchase.order-created` of accepted sets.
  List index `planning.proposal-sets` (partitions company, status, location, origin; newest number first) behind
  `planning.proposal-set-list` (filters `status`, `locationCode`, `origin`). Record `planning-proposal-set`
  (`ProposalSetView`): the set, each proposal with its status, the created orders (or *Being recorded* until the read
  model has applied them), and warnings: the save's skips, then while the set is saved `planning.proposals-superseded`,
  and with a basis `planning.proposals-stale` (the plan read again under the set's scope gives another basis) or
  `planning.stale-check-failed` (that read was refused; args `code`, `slot`, `provider`); an external set is checked by
  running the validator again. Actions *Accept* / *Kinnita* (prefill `setId`, `proposalIds`) and *Discard* / *Loobu*,
  both only while `saved`.
- **Scheduled input (P3).** `PlanningProposalsInput` (constructed by the host with a read-scope factory) fills a
  scheduled `planning.save-proposals` step's `asOf` (the occurrence's local date), `proposals` and `basis` from
  `planning.proposals` under the step's scope. Purchase proposals go without `unitPrice` (`ProposalValidator.ToInput`,
  price-rules decision 14), so the save marks their sourcing price `priceDefaulted`. No scope is refused `planning.scope-required`; a plan with no proposals
  returns `Nothing` with `planning.nothing-to-save`, which the scheduler records as `Skipped`.
- Views: Manufacturing entries 36 *Material requirements* and 37 *Planned orders* (no scope, no New, the item picker,
  location picker, and `asOf` single-date *Planning date* filter (#544); 37 offers the list action *Save proposals*, prefilled from its filters and every row, see
  [Web](Web.md) "List actions"), 38 *Planning proposals* (the set list, no scope, no New), 90 *Planning setup* (scope `planning.setup`, the parameter list, New opens
  `planning.set-item-parameters`), 91 *Sourcing* (scope `planning.setup`, the sourcing list, New opens
  `planning.set-sourcing`), 92 *Cutting patterns* (scope `planning.setup`, New opens `planning.set-cut-pattern`),
  and the six command forms; the *Save proposals* form lists the proposals the set would keep in its simulation panel
  (`previewLists` over `planning.proposals-saved.proposals`, MRP82, see [Web](Web.md) "Preview lists").
- Route `GET /planning/plan` (declared `EndpointContract`, operation `home.read`, agent-readable): the MCP read tool
  `planning_plan`, answering what `GET /queries/planning.plan` answers. Its 400 lists the argument refusals, `planning.amount-out-of-range`
  and the `kernel.rule-*` refusals.

## Extension points

Five **decision rules** (X1 and X3; `PlanningRules`, declared with `IModuleBuilder.DecisionRule`, so each is also an
extension point of that name; `PlanningRules.Slots` lists them, the cut rule fifth). Each is a chained slot whose
initial function is the built-in rule, exactly the planner's code before X1 (X3 for the cut step), so `PlannerVersion`
did not change; the PX106 golden data (pre-X3 output on 300 generated worlds) proves the cut defaults byte for byte. The planner asks them only through `IPlanningRules`
(`PlanningRuleAsks.BuiltIn` calls the initial functions directly; `PlanningRuleAsks.On(session)` asks the read's rule
session). A rule answers with an index, a permutation or a bounded quantity, never new data; a result that fails the
slot's check refuses the read `kernel.rule-result-invalid`. Requests list entries in a fixed canonical order; every
ranking is in the built-in rule.

| Rule (en / et) | Asked | Request, canonical order | Built-in rule | Check |
|---|---|---|---|---|
| `planning.sourcing-choice` Purchase vendor choice / Tarnija valik ostul | once per purchase need (also with no candidates); X3: once per cut-step new-supply attempt and purchased alternative with a fitting usable version | the usable sourcing versions with order date, arrival, on time, cost; by vendor id, valid-from. X3 `Cut` (`SourcingCutNeed`: cut item, alternative, cost per unit per candidate), null for a plain need | cheapest on time; none on time: earliest arrival, then cost; then lead time, name, vendor id, valid-from. With `Cut` the cut cost per unit replaces the cost (unknown last) | null or a candidate's index |
| `planning.demand-order` Demand priority / Vajaduste järjekord | once per item and phase (`firm`, `net`); not for an empty phase | the phase's demands (planning date, past due, quantity to cover; document without the line); by kind rank, document, line, date | date, kind rank, document number in number order, line | a permutation |
| `planning.supply-order` Stock and receipt order / Varude ja laekumiste järjekord | once per item before the reservations; not for an item with neither | lots on hand and open receipts; stock by lot then serial, receipts by order number then line | lots with an expiry first, by expiry, key, serial; then receipts by date, number, line | a permutation |
| `planning.lot-size` Order quantity (lot size) / Tellimiskogus (partii suurus) | once per sizing of a production or purchase proposal, new or joined; X3: also a cut-step supply at creation and on each resize (never the cut proposal itself) | served, the effective minimum and multiple (a sourced purchase: the larger minimum, the sourcing's multiple else the item's; otherwise the item's), for a change proposal (C1) `changesOrder` and `quantityBefore` with `Served` = before + served, and since #600 their sources `itemMinimumQuantity`, `itemOrderMultiple`, `sourcingMinimumQuantity`, `sourcingOrderMultiple` (the sourcing's null unless a purchase with a vendor), serial, output per batch of a co-product version. X3 `Cut` (`CutSupplySize`: coil length; at creation ℓ and batches; on a resize the floor = the quantity it has); its output per batch is the material's own, no fallback | whole batches; else the minimum, a whole multiple, whole units for serials. With `Cut`: whole coils (creation ⌈batches ÷ ⌊L ÷ ℓ⌋⌉ × L, resize ⌈served ÷ L⌉ × L), then minimum, multiple, whole batches; a resize below the floor is sized again from the floor | ≥ served (X3: an answer below the floor is not refused; the planner keeps the floor); ≤ 1000 × max(served, minimum, multiple, output per batch, built-in), no upper limit when that is not a `decimal` (PXE3); ≤ 6 decimals; whole for serials; whole batches ≥ 1 that make the quantity, and batches only for a co-product BOM |
| `planning.cut-candidate-order` Coil choice for cutting / Rulli valik lõikamisel (X3) | stage `coils`: once per cut requirement with a fitting candidate; stage `new-supply`: once per new-supply attempt with an offer | `CutCandidateOrderRequest`: the requirement (kind, document, line, needed on, remaining) and `CutCandidateEntry`s (source `lot`/`receipt`/`planned-supply`/`own-receipt`/`new-purchase`/`new-production`, class, pattern, key, coil group, width, length, dates, ℓ, n, m, cost per unit, `SupplyRank`, `Offer`). Coils: alternative, input, lots, receipts, planned supply by key and coil, own receipts last; new supply: alternative | coils: class, (incoming) date and own receipt first, cost per unit, length, alternative, input, source key, coil (`SupplyRank` not used, PX3-5); new supply: on time by cost per unit, else arrival then cost; lead time, purchase first, vendor name, id, valid-from, alternative | a permutation |
| `planning.draft-order-join` Joining draft orders / Mustandtellimustega liitmine (C1, #610) | in phase 2 step 2b, when no proposal of the read takes the requirement and at least one qualifying draft exists | item, kind, as-of, needed-on, quantity, window, `joinDraftOrders`, chosen vendor and currency; candidates (order, line, version, dates, quantity) by due date, order number, line | none unless `joinDraftOrders`; else the last candidate due in needed-on − window … needed-on | null or an index of a candidate |

**`planning.sourcing-price`** (price rules, #549; `SourcingPriceProvider`) is a named rule provider on Orders'
`purchase.price` (`IModuleBuilder.Rule`), not the default: a company binds it with `rule-binding.set`. It reads
`planning-sourcing/{company}:{item}:{vendor}` for the request's item and vendor (in the command's read set, version 0
when absent), takes the version with the latest `validFrom` on or before the order date, and answers its price in the
same currency, or round6(price × r_source ÷ r_order) with Finance's `ExchangeRates.Lookup` (1 for the base currency).
No version, a blocked version or a missing rate answers `previous`, the built-in stock cost.

The order rules change only the order within the fixed phase structure: netting and the reservations for no lot take
supplies in the supply rule's order (a provider may put a receipt before stock); a receipt after the demand is still
`late`. Rows are still listed in the built-in demand order (decision 5). A sourcing rule that declines every candidate
gives the no-vendor proposal with `planning.sourcing-declined`.

In the cut step (X3) fitting stays with the planner: the cut rule only orders what fits and cannot leave a candidate
out. At `new-supply` only the first offer is made; when it gives no batch the supply is dropped and the rest stays
uncovered. `SupplyRank` is the candidate's place in its item's supply-order answer (`ItemPlan.SupplyRank`), so a company
whose supply rule should govern cutting binds the cut rule to a provider that sorts by it; Planning ships none
(PX3-10). Lot order is not a slot of its own (PX3-6). A cut provider that reads one stream per lot can reach
`kernel.rule-reads-exceeded` on a coil-heavy plan (the cap counts streams; PX63). The plan uses Finance's exchange-rate lookup and the
other modules' list indexes as they are.

**Number series rule (#549, [reservation, due date and numbering rules](../../specs/reservation-due-date-numbering-rules.md) Model §3).** This module's numbering sites ask the kernel's decision rule `numbering.series` through `Numbering.SeriesFor` and draw from the `ChosenSeries` it returns: `planning.save-proposals` (kind `planning.proposal-set`, default PLN; the as-of date and location). Unbound, every site draws from its default series as before; a bound provider may answer a checked member of the default's family (`{default}.{suffix}`).

## Workers and integrations

The scheduled input `PlanningProposalsInput` (P3) lets an admin schedule `planning.save-proposals`; the provider
`planning.registered` (slot `PlanningSlots.Registered`) tells country packs the module is installed (EE v21 adds the
`PLN` series only then). The module skill `skill.md` (shipped with the module) tells an agent to read the plan,
improve a cut plan, simulate and save, and never to accept.

## Invariants

- Per requirement, reserved + stock + incoming + proposed + uncovered = quantity, and each source's parts add up to
  its column; per proposal, quantity = pegging + excess, and for a change proposal quantity = `quantityBefore` +
  pegging + excess (`PlanningPropertyTests`, MRP42; `DraftOrderPropertyTests`, MRP107: with `joinDraftOrders` off
  plans are unchanged, a change proposal names an acceptance draft at its current version with a larger quantity).
- The same state and parameters give the same plan and basis; a change of any state read changes the basis (MRP40,
  MRP41). No clock, randomness or LLM anywhere in the module (`PlanningArchitectureTests`).
- The read is bounded by the scope, not by the company: the states read do not grow with unrelated data or with a
  seventh where-used parent (`ReadBoundTests`, MRP44, MRP45c).
- A simulated command changes no plan, and a plan never sees another company's state (MRP47).
- Rules (X1, `PlanningRulePropertyTests`): with no binding record the read through a rule session equals the read
  with the initial functions called directly, basis included (PX2, PX100); every read either returns a plan or is
  refused with a `kernel.rule-*` code or `planning.amount-out-of-range`, and `kernel.rule-result-invalid` only for a
  result that differs from the built-in (PX101); under every valid provider conservation holds, no lot or receipt is
  taken twice, every vendor is a candidate and every lot size is within its bounds (PX102); the same state and
  bindings give the same rows and basis with or without prefetches (PX103); a binding or a provider read moves the
  basis of its own company only (PX104). Each built-in equals a reference written from the spec (`PlanningRuleBuiltInTests`).
- Cut rules (X3, `CutRuleGoldenTests`, `CutRulePropertyTests`, `CutRuleBuiltInTests`): with no binding every cut plan
  is byte-identical to the pre-X3 planner's golden output on 300 generated worlds, with and without a session (PX106);
  MRP61's fit properties hold under every valid provider, every cut supply has a cut and is at least the length it was
  sized for, every vendor is a candidate (PX107); the same state and bindings give the same plan with or without
  prefetches, and the cut binding moves only its own company's basis (PX108).
- Sets (P3, `ProposalPropertyTests`): a save simulates and commits the same events; a refused acceptance writes
  nothing; every accepted production proposal has exactly one order, keyed by its derived id; the acceptance version
  only grows; PLN numbers are unique under concurrent saves (`ProposalPostgresTests`).
- Cutting (MRP61, `CuttingPropertyTests`, `CuttingWorld`): every cut fits its coil, uses whole batches, never spans two
  coils and respects the class order; no lot is cut beyond what is on hand; length left and end pieces match; pieces
  made = pieces taken + excess pieces; costs are all empty or satisfy material − by-products + operations; the same
  plan in memory, replayed and on PostgreSQL.

## Known limits and follow-ups

- C1: a changed purchase line keeps its price (a price rule's quantity break is not re-applied), and
  `purchase.change-order` re-checks every line, so another line that became invalid fails the acceptance. A production
  change proposal's `orderVersion` is the order's stream version (`IReadContext.GetWithVersion` in the save and the
  acceptance, the list index row's version in the plan), so orders created before C1 need no rebuild (C1E2). Acceptances committed before C1 have no
  `planning.acceptance-orders` row, so their drafts are not change candidates (C1E1).
- C1: the loader looks for acceptance drafts of an item, and reads `planning.acceptance-orders`, only when the item's
  `joinDraftOrders` is on or `planning.draft-order-join` is bound to a provider other than built-in; otherwise plans
  and their basis are as before C1 (C1E3).
- C1: an order created by hand with a planning-like `sourceRef` writes no `planning.acceptance-orders` row (nothing-to-null folds write nothing, #627), and the row key hashes the `sourceRef` set prefix with SHA-256 (#680) so free text never enters stream keys, locks or audit reads.

- Accepting a set does not release its orders; a released order reserves its planned lots (Manufacturing).
- The web's *Save proposals* takes the read as it is; editing a cut plan in the browser is not offered (an agent
  changes it through the command).
- The cut step's structure is not bindable (X3 "Not covered"): the planning order of cut items, joining and the
  batching window, the lot-class thresholds, the fit test, "a batch never spans two coils" and slitting chains. A
  company that wants another structure saves an outside plan (X2).
- The phase structure cannot be bound, and the supply rule is asked once per item, not per demand.
- P2's open readings are settled by erratum PE32 (the #548 review rulings).
- A supply the cut step created (purchase or production) can grow when the material's own later demand joins it (P1's
  batching window). It is then resized by `planning.lot-size` with `Cut` (built-in: whole coils, then its minimum and
  multiple; when that comes out below what it has, it is sized again from what it has, as before X3), and never
  shrinks: the planner keeps what it has when a provider's answer is below that floor, so a provider that ignores `Cut`
  never refuses the read (PE32(o), X3 PX3-7, #569 review). Its
  virtual coils, and so the cuts' `lengthLeft`, count only what the cut step made.
- Slitting chains are not planned. When a cut item's material is itself a cut item, the cut step makes no supply of
  it; the part stays uncovered with `planning.cut-chain-unsupported` (PE32(n)).
- The total-rows cap stays as the spec has it (MRP45b).
- The MCP tool's route operation is the member read `home.read`, the same access every member has to
  `GET /queries/planning.plan`.

## Company collation in scheduled proposals (#327)

`PlanningProposalsInput` resolves the company's collation (`ReadScope.CollationAsync`) on the scope the host gives it,
so lists sorted in memory during a scheduled read order names as the company's indexes do ([list-usability-2 section 7](../../specs/list-usability-2.md)).
