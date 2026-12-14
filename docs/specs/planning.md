# Planning (MRP): material requirements, cutting from coils and remnants, purchase and production proposals

**Goal.** Villem, 4 Dec 2026, issue #492. A manufacturer cuts metal door blanks from coil stock. One blank can come
from several coil widths or from a remnant, and similar cuts should be cut in one order. The person running production
needs to know whether stock covers the demand, and what to cut and what to buy if it does not. Planning:
- adds up the demand over time: production order components, sales order lines and safety stock, exploded through
  the BOMs to intermediate items such as the blank;
- sets the supply over time against it: stock on hand less what is reserved, the lots with their dimensions, and open
  purchase and production orders by date;
- covers each demand in a fixed order: remnants, then opened coils, then new coils, then what is incoming, then a
  purchase;
- reports for each demand which lots cover it, which incoming order covers it and when, or how much is short and what
  is proposed;
- proposes batched cutting and production orders and draft purchase orders. A person accepts them, and the acceptance
  runs the existing create commands.

The same committed state and the same parameters always give the same plan, to the cent and the millimetre. Planning
reads; it writes nothing until a person accepts proposals.

## Decisions

The author made these decisions under Villem's delegation (5 Nov), and the orchestrator revised them after the spec
review of PR #537 (marked **[orchestrator]**). Each one gets logged on #194 with this spec's PR. The reasons are under
*Model*.

1. **The plan is a read, not a stored run.** `planning.requirements` and `planning.proposals` are pure queries over
   committed state. Each query takes an explicit `asOf` date, and the same state and parameters give the same rows. A
   stored planning run would need one command whose read set covers every lot and open line of the scope. That
   command would conflict with every stock posting of those items, and it would go stale the moment it committed. A
   read is always current, can never conflict, and needs nothing to simulate because it writes nothing. The design
   doc's "MRP runs" through the scheduler still work: a schedule saves a proposal set (decision 4).
2. **Planning has no clock, no randomness and no LLM.** `asOf` is a parameter. The kernel's query surface defaults it
   to `ReadScope.Today`, and the response echoes the date it used. The planner is a pure function from a loaded input
   snapshot to the plan. Every sort has a full tie-break that ends in a unique key. An architecture test bans
   `DateTime.Now`, `DateTimeOffset.UtcNow`, `TimeProvider`, `Random`, `Guid.NewGuid` and every LLM interface anywhere
   in the module, with no exemption. No Planning command reads a date that its payload does not give.
3. **[orchestrator] Accepting a set is one command, and the kernel's follow-up mechanism adds the orders.**
   `planning.accept-proposals` may be run by a person only, the same rule as `vat-treatment-person-only.md` (decision 1
   there), and it emits `planning.proposals-accepted`. A Planning sync reactor then adds, in the same plan, one
   `production.create-order` per accepted production proposal and one `purchase.create-order` per vendor group. This
   is how `countrypack.apply`'s `StepReactor` adds its steps. The ids are derived from (set, proposal or vendor
   group), and the whole set must fit the 249 follow-ups the kernel's plan limit leaves. The kernel runs the
   follow-ups in the same atomic unit as the root, so a refused follow-up refuses the acceptance. The set record finds
   the orders it created through Planning's own read model keyed by those ids, not through kernel internals. The orders are **drafts**,
   and the next plan counts them as supply. Planning never writes another module's rows (design rule 1). The kernel's
   approval queue is not used for agents, because an approval runs the stored plan as the agent that submitted it, so
   the person-only check could never pass.
4. **[orchestrator] A proposal set holds proposals that someone has given explicitly.** `planning.save-proposals`
   takes `proposals` and the `basis` they were read with; no handler runs the planner.
   - The web's *Save proposals* prefills both from `planning.proposals`.
   - A schedule saves the built-in plan through an `IScheduledInput` whose `Command` is `planning.save-proposals`, as `currency.import-rates` does. A run with
     nothing to save is recorded as skipped, not refused (*Changes to other specs*).
   - A purchase proposal without a vendor is skipped with a warning, and so is a cut that draws on it.
   - *Amended by planning-extensions X2 (#549):* an outside system saves its own plan through the same command,
     without a basis, with optional `source` and `externalRef` (untrusted, display-only). The set's origin is derived
     from whether a basis is present.
5. **Each agent-optimised cut plan is checked by one deterministic validator.** An agent may solve the cutting-stock
   problem any way it likes, outside the core. It submits the result as the cuts of `planning.save-proposals`, and the
   handler checks it: the pattern is valid for the BOM version on the proposal's start date, the lot is of the
   pattern's input item, the lot is wide enough, the cuts fit the lot's available length, the batches are whole, and a
   purchase-sourced cut fits its purchase proposal. The handler also computes the yield, scrap and cost of every cut.
   **Simulating** `planning.save-proposals` is the validation query, so validation needs no second contract (design
   rules 3 and 5).
6. **The coverage order is the built-in rule.** Within an item, firm demand goes before planned demand (fixed). Within
   each group, demands are taken by date, then kind, then document number in number order, then line: the built-in
   rule of slot `planning.demand-order`, and stock and receipts are taken in the built-in rule of slot
   `planning.supply-order` (planning-extensions, #549). A company may bind either slot to another provider. Phase 1 covers firm demand
   as *Netting* says. This decision orders **phase 2 only**. A requirement of a cut item is covered from, in order:
   1. the excess of earlier proposals and the pieces other cut proposals make (phase 2 step 1);
   2. the item's own stock and receipts that phase 1 left (step 2);
   3. the cut step (step 3), whose candidates are, by class rank: remnants, then opened coils, then new coils, then
      incoming material and the item's late receipts, then a purchase.

   Within a class the candidates are ordered by cost per unit, then the shortest available length, then the
   alternative code, then the item number, then the coil key (all ordinal). This order, and the ranking of new
   supply, is the built-in rule of slot `planning.cut-candidate-order` (planning-extensions X3, #549). A company may
   bind it to another provider, which reorders the fitting candidates but cannot add or drop one. The built-in keeps
   the coil key as its last tie-break; it does not use the material's `planning.supply-order` rank, which each
   candidate carries for a provider to use (X3 decision PX3-5). Plain items have no cut step: step 3 is a
   production or purchase proposal. **[orchestrator]** Taking an item's own stock (in phase 1 and in phase 2 step 2)
   always uses the order of `planning.supply-order` (built-in: the P1 lot order), never the class order. The class order applies only to the candidates of the cut step, so P2 cannot change
   a P1 result.
7. **The built-in cut heuristic is first-fit decreasing over that ordered candidate list.** The list is in the order
   `planning.cut-candidate-order` answers (built-in: decision 6). New material for the cut is chosen with
   `planning.sourcing-choice` per alternative and sized with `planning.lot-size` (X3). The heuristic itself, the fit
   test and the planning order of cut items stay fixed. Cut items on the same BOM
   level are planned before the other items of that level, in decreasing order of their longest piece length. A batch
   never spans two lots or two coils. The system works without an agent. An agent or an outside system can improve
   on it through decision 5 (an explicit plan, saved and validated), and a company can change the order through a
   bound `planning.cut-candidate-order` (planning-extensions X3).
8. **Lot classes come from the lot's own dimensions, so Inventory needs no new field.** A lot of a length item is a
   **remnant** when its remaining length is below the item's `remnantLength`, or its width is below the item's
   `nominalWidth`. It is **opened** when its remaining length is below its received length, and **new** otherwise.
9. **The cut patterns are a Planning record per BOM alternative.** Each record lists the piece widths across the coil.
   The BOM stays as it is: its versions are immutable, and the widths matter only to planning. A pattern is checked
   against the BOM version valid on each proposal's start date, never against "today".
10. **[orchestrator] Mixed-width coils.** When the pattern of a cut proposal has pieces of another item in the scope
    (a 900 mm blank next to a 1000 mm blank), those pieces are planned supply of that item. They are dated on the
    proposal's due date and taken by that item's requirements in demand order. Items are planned in a fixed order
    (decision 7), so the allocation goes in item order, then date order. Other planned outputs are **never** supply:
    by-products such as STRIP, co-products that are not pieces of the pattern, `returned` outputs, and pieces of items
    outside the scope. The ranking of a cut ignores the value of the other pieces: its cost per unit counts only the
    planned item. Villem to review.
11. **Sourcing is a Planning record per item and vendor.** It holds the price, currency, lead time, minimum and
    multiple, and its versions are dated by `validFrom`. "Cheapest suitable" compares base-currency cost per output
    unit. **[orchestrator]** The cost is round6(unitPrice × rate), where rate is base currency per unit (Finance's
    `ExchangeRates.Lookup`) on the order date. Any lookup error (`currency.no-rate`, `currency.rate-outdated`, …) skips
    that sourcing with a warning that names the error code. The rate states read are part of the basis. The choice
    among the usable versions is the built-in rule of slot `planning.sourcing-choice` (planning-extensions, #549).
12. **Lead times are in calendar days.** Working-day lead times on the company calendar are deferred.
13. **Planning works per location.** Each read plans one location. Transfers between locations are out of scope.
14. **Bounded scope.** A read names 1–20 top items. It plans them and every item below them: up to 200 items, 2,000
    rows per item and **[orchestrator]** 20,000 rows in total. It reads O(scope): the size of the scope, never the
    size of the company. A company-wide run with progress is deferred (open question 1).
15. **Draft production orders and draft purchase orders count as supply. Draft sales orders do not count as demand.**
    Accepted proposals create drafts, and counting them stops the next plan from proposing the same thing again. A
    draft sales order is not a customer commitment. **[orchestrator]** Orders gains an index of the open item lines of
    draft and issued purchase orders. The existing availability index stays as it is, because `item.availability`
    depends on it.
16. **[orchestrator] Cycles are detected on the graph the read follows**, not taken from Manufacturing's `Cycle`.
    That graph has an edge from each item to the inputs of its default alternative's versions and to its pattern
    inputs, and its strongly connected components are found with Tarjan's algorithm, sorted keys. A loop through a
    `standard` item is a cycle for planning, even though costing cuts it there.
17. **[orchestrator] An accepted set supersedes every set saved before it.** Every acceptance appends to
    `planning-acceptance/{company}:{location}`, and a set records that stream's version when it is saved. Accepting a
    set saved before the latest acceptance at its location is refused `planning.proposals-superseded`, so two sets
    read from the same plan can never both be accepted. The trade-off, for Villem to review: supersession is **per
    location, not per scope**. Accepting a DOOR set at PLANT also supersedes an older SHELF set at PLANT, even when
    the two share no item, and that set must be read and saved again. Per-scope supersession would need the sets'
    item graphs compared (scopes overlap through shared components and material), and a wrong "no overlap" would let
    two sets order the same coil. A refusal costs one re-read; a double order costs money.
22. **[orchestrator] Follow-ups need no scope of their own.** The person who accepts needs only `planning.approve`. The
    orders are created through the reactor's follow-ups, as `countrypack.apply` creates its setup, because the
    gateway checks the scopes of the submitted commands only. The acceptance is the decision to order; the follow-ups
    carry it out exactly as saved and simulated. Logged on #194.
18. **Lateness does not move up or down the BOM.** A late component shows on its own row. The parent's dates stay as
    computed, because rescheduling and capacity are out of scope.
19. **Planning cost ranks candidates and is shown; it never posts.** It is the material, less the by-product value,
    plus the run cost of the routing at the work center rates on the start date. Setup and overhead are left out.
    Specific-cost lots count at their own value.
20. **A co-product BOM is planned in whole batches.** A batch of a cut alternative is one cut across the coil.
21. **The create commands gain small optional members.**
    - `production.create-order` and `purchase.create-order` gain `sourceRef` (≤ 50 characters, for example
      `PLN-1/P-2`). It is display text for people and explain, and no read trusts it.
    - `production.create-order` gains **`plannedLots`**, which `production.release-order` reserves first.

    These, `unitCost` on `stock.lots`, and the scheduler's `Skipped` outcome are the only changes to other modules'
    and the kernel's contracts (*Changes to other specs*).
23. **[orchestrator, #600] The item's minimum and the sourcing's minimum both apply.** A purchase with a chosen sourcing
    is raised to the **larger** of the sourcing's `minimumQuantity` and the item's `minimumQuantity` at the location,
    then up to a whole multiple of the sourcing's `orderMultiple`, or the item's when the sourcing sets none. The
    sourcing's minimum is what the vendor will sell; the item's is what the company wants to order at least, for
    example to place fewer orders. Until #600 a sourcing minimum replaced the item's, so an item minimum on a sourced
    item had no effect (found by #583, DME30). The multiple stays the sourcing's because it is the vendor's pack, and a
    quantity raised to the larger minimum and then to that multiple satisfies both minimums. This applies wherever a
    purchase with a sourcing is sized: P1's purchase proposals and the cut step's purchased material (P2). Production
    proposals and purchases without a vendor keep the item's minimum and multiple, as before. The planner computes the
    effective minimum and multiple before it asks slot `planning.lot-size` (the built-in rule only consumes them, and
    must not apply the larger minimum a second time); the request also carries the item's and the sourcing's values
    separately, so a provider can combine them differently, for example letting the sourcing's minimum win again
    (planning-extensions, *#600*). `PlannerVersion` stays `planning-p3`, so the basis does not show the change: a set
    saved before #600 for an item with both minimums set keeps its smaller quantity and is not refused as stale when
    accepted after it. A saved set holds explicit quantities that a person accepts, and only such items plan
    differently; changing `PlannerVersion` would make every open set stale and edit an approved test (PX46).
24. **[orchestrator, #600; revised by #610] The batching window joins proposals of one read, and, for an item that
    opts in, draft orders.** A requirement joins the item's latest proposal of the same read (*Proposals*). Without
    more, once a set is accepted its proposals are orders that the next read counts as supply but never resizes, so a
    weekly run makes a new order for every week that brings new demand beyond the earlier orders' excess (#583,
    DME32). With the item parameter `joinDraftOrders`, a requirement that no proposal of the read takes may instead
    join a **draft** production order or draft purchase order line of the item: the plan makes a **change
    proposal** that raises the order's quantity, and acceptance runs `production.change-order` or
    `purchase.change-order` (*C1: change proposals for draft orders*, #610). Which draft order is joined is the
    built-in rule of slot `planning.draft-order-join`. Issued and released orders are never changed.
## Status, issues, design doc

**Status.** Draft for Villem's approval, 5 Dec 2026, written by the orchestrator's spec agent. It was revised after
the spec review of PR #537 (majors M1–M9 ruled by the orchestrator, minors fixed). No question was
escalated: nothing here costs money, binds legally or adds a dependency. The core needs no solver. If a solver is ever
wanted outside the core, the candidates with allowed licences are Google OR-Tools (Apache-2.0) and HiGHS (MIT). An
agent may use one in its own runtime (open question 4).

**Issue.** #492 (depends on manufacturing M2/M3 for reservations, lot dimensions and co-product cutting orders, all on
main).

**Design doc** (main tab, read on 5 Dec 2026). The passages that apply:
- *Purpose*: "Matching, MRP, bank reconciliation and policies are deterministic and still produce proposals".
- *UI, Purchaser*: "MRP's planned POs arrive grouped by vendor. Routine ones are bulk-approved and the four flagged
  ones reviewed one by one".
- *Scenarios*: "accepting MRP proposals for one item group" is "a named plan simulated as a whole".
- *Scale*: "Large simulations such as MRP and revaluation run on the server and show progress".
- *Scheduled jobs*: "MRP runs … use it".
- *Releases*: "MRP" in release 3.

This spec follows them. Purchase proposals become one draft purchase order per vendor, currency and order date. An
acceptance is one plan, simulated as a whole. A schedule can save the built-in plan's proposals. Progress for a
company-wide run is deferred (decision 14, open question 1). That narrows a design doc capability without changing a
decision, so no design doc change is needed. On approval, the design doc gets one line under *Releases* pointing to
this spec.

**Notation** as in `manufacturing.md`: **Given** state · **When** command or read · **Then** rows, events or a typed
error (`code`, field). Amounts are in EUR. Quantities and lengths have up to 6 decimals and widths 3 (mm). Unit costs
have 6 decimals and amounts 2. `round6`, `round3` and `round2` are `MidpointRounding.AwayFromZero`. Dates are 2026 unless a
year is given. Every command scenario is also simulated: the simulation returns exactly what execute writes, and
writes nothing.
"Reads O(scope)" means the states a read takes from the state store (`CountingStateStore`) are at most
4 × (R + I + 1) + 50:
- I is the number of items in the scope;
- R is the rows read for them: open order lines, lots, reservations, and the BOM, routing, work center, pattern,
  sourcing, vendor, currency and exchange-rate states.

The bound holds whatever the rest of the company holds. It is a smoke test like `PagedReadProbe.Bound`, not a time
budget.

## Increments

| Increment | Content | Needs | Scenarios |
| --- | --- | --- | --- |
| **P1: demand, supply, coverage, proposals as data** | The `NewDay.Modules.Planning` module; item planning parameters and sourcing (records); the scope and its BOM levels; demand and supply; reservations; two-phase netting; lot sizing, lead times and the batching window; production and purchase proposals in the read, with the vendor chosen; the basis fingerprint; `planning.requirements` and `planning.proposals`; Manufacturing's open component and output indexes; Orders' open purchase line index; read bounds; the two grids | Manufacturing M2–M5, orders O1–O3 (on main) | MRP1–MRP47 |
| **P2: cut patterns and remnants** | `planning.set-cut-pattern`; cut items; lot classes; candidates per class with cost, yield and scrap; first-fit decreasing; cut batching; mixed-width patterns supplying other scope items; incoming and purchased material as virtual coils; the cheapest suitable material and vendor; the cut columns | P1 | MRP50–MRP62 |
| **P3: proposal sets and acceptance** | `planning.save-proposals` (the cut validator; skipped vendorless proposals; the acceptance version), `planning.accept-proposals` (a person) and its follow-up reactor, `planning.discard-proposals`; the scheduled input; `sourceRef` and `plannedLots` on the create commands; release reserving planned lots; the set list and record; MCP and the module skill | P2 | MRP70–MRP89 |
| **C1: change proposals for draft orders** (#610) | `joinDraftOrders`; phase 2 step 2b; slot `planning.draft-order-join`; change proposals in the read, the save and the acceptance (`production.change-order`, `purchase.change-order` follow-ups) | P3, X3, #600 | MRP90–MRP103, PX109–PX114 |

Each increment is one implementation PR. A P1 test given never declares a cut pattern, so P2 cannot change a P1
result.

## Model

### Module

**`NewDay.Modules.Planning`** depends on the contracts of Inventory (items, lots, stock, reservations), Orders
(sales and purchase orders), Manufacturing (BOMs, routings, work centers, production orders), Purchasing (vendors)
and Finance (currencies and rates). None of them depends on it. It is country-neutral, and the architecture test
(MRP84) covers it. Scopes:
- `planning.setup`: the item parameters, sourcing and cut patterns;
- `planning.propose`: saving and discarding proposal sets;
- `planning.approve`: accepting them.

The reads need no scope beyond company membership.

### Planning records (P1, P2)

Each record is master data with a version history (design rule 4). Nothing in them posts.

**`planning.set-item-parameters`** (`SetItemPlanningParameters`, scope `planning.setup`) writes the record
`planning-item/{company}:{item}:{location}` as a new version. Its fields:

| Field | Rule | Default without a record |
| --- | --- | --- |
| `itemNo`, `locationCode` | exist; the item is not blocked | — |
| `replenishment` | `purchase`, `production` or `none` | `production` when the item has a certified BOM, else `purchase` |
| `leadTimeDays` | whole, 0–365: production lead time, or the purchase fallback when no sourcing gives one | 0 |
| `safetyStock` | ≥ 0, 6 decimals | 0 |
| `minimumQuantity`, `orderMultiple` | ≥ 0, 6 decimals; 0 means none (production proposals) | 0 |
| `batchWindowDays` | whole, 0–90 | 0 |
| `nominalLength`, `nominalWidth`, `remnantLength` | ≥ 0; **only for a `lengthIsQuantity` item with those lot attributes** (`planning.nominal-needs-length-item`, on the field) | none |

Out-of-range values are refused `planning.parameter-invalid` (the field, args `min`, `max`).

**`planning.set-sourcing`** (`SetSourcing`, scope `planning.setup`) appends a version to
`planning-sourcing/{company}:{item}:{vendor}`. Its fields:
- `itemNo`, `vendorId`;
- `validFrom`;
- `unitPrice` (> 0, 6 decimals, in `currency`);
- `currency`;
- `leadTimeDays` (0–365);
- `minimumQuantity` and `orderMultiple` (≥ 0);
- `blocked`.

A version that starts on or before the last one is refused `planning.sourcing-version-past` (`validFrom`, args
`lastValidFrom`). Other refusals:
- `vendor.not-found` and `vendor.blocked` (the existing codes);
- `currency.not-found`;
- `planning.parameter-invalid`.

**Which version applies.** Versions can differ in lead time, so the version is chosen together with its order date.
For a requirement needed on date d, each version v gives an order date o_v = max(`asOf`, d − lead_v, validFrom_v).
The version is usable when o_v is before the next version's `validFrom` (or there is no next version). Every usable
version of every sourcing is a candidate (*Purchase proposals*).

**`planning.set-cut-pattern`** (P2, `SetCutPattern`, scope `planning.setup`) writes
`planning-cut-pattern/{company}:{item}:{alternative}` as a new version. It takes `itemNo`, `alternative`, `pieces`
(each with `itemNo`, `width` in mm with 3 decimals and > 0, and `count`, a whole number ≥ 1) and `blocked`. Checks:
- the BOM alternative's **latest certified version that is not closed** is a `co-product` BOM with **exactly one
  input**, and that input is a lot-tracked `lengthIsQuantity` item with the `width` attribute
  (`planning.pattern-input-invalid`, args `reason` `kind`, `inputs`, `not-length` or `no-width`);
- every piece item is an output of that version (`planning.pattern-output-unknown`, `pieces[i].itemNo`);
- the planned item is one of the pieces (`planning.pattern-output-unknown`, `itemNo`).

From the record:
- the **used width** u = Σ width × count;
- the **piece length** ℓ = the BOM input's quantity per batch, the length of coil one batch uses.

The command reads no date (decision 2). The planner, and `planning.save-proposals`, check the pattern again against the
BOM version valid on each proposal's **start date**, with the same three rules. When the pattern does not match it, the
pattern is not used for that proposal: the planner warns `planning.pattern-mismatch` (args `item`, `alternative`,
`version`; one warning per item, alternative and version), and `planning.save-proposals` refuses the proposal with
that code. In the planner, the start date checked is that of the proposal the batches would go into: a joined
proposal keeps its dates (*Proposals*), so batches that join are checked against the joined proposal's start date,
and batches that start a new proposal against the new start date. A candidate whose pattern does not match on that
date is passed over, and the next candidate is tried.

An item with at least one pattern that is not blocked is a **cut item** (P2). Its patterns are its alternatives for
planning.

### The scope

`planning.requirements` and `planning.proposals` take:
- `locationCode` (required);
- `itemNo` (required, 1–20 items);
- `asOf` (default today; the response echoes it);
- `horizonDays` (1–366, default 90);
- `limit` (1–500, default 100) and `after`.

The **scope** is the top items plus every item reachable down from them. Each step goes from an item to:
- for an item planned by `production`: the inputs of every certified, not closed version of its **default BOM
  alternative** whose validity overlaps `asOf` … horizon end. Such a version starts on or before the horizon end, and
  the next such version starts after `asOf`. A proposal explodes through the version valid on its own start date
  (MRP14).
- for a cut item (P2): the input of every pattern alternative, from the same versions.

Only inputs are followed. Outputs are never followed down: by-products, co-products, and M3b `returned` outputs,
which give back part of an input. Each item's **level** is the longest path to it from a top item, starting at 0.

**Cycles** (decision 16) are the strongly connected components of exactly this graph. They are found with Tarjan's
algorithm, nodes sorted by item number and each node's edges sorted by item number. A component of two or more items,
or an item with an edge to itself, is refused `planning.cycle-in-scope` (field `itemNo`, args `items` sorted). Cycles
are detected before anything is planned. Because only inputs are followed, a `returned` output never closes a cycle
here. A loop through a `standard` item (which Manufacturing's costing graph cuts) is still a cycle (MRP16). Each
other item is planned once, at its level.

Other refusals:
- `query.parameter-required` (`itemNo`, `locationCode`);
- `query.parameter-invalid` (`itemNo`, args `max` 20; `horizonDays`, args `min` 1, `max` 366);
- `item.not-found` (`itemNo`, args `item`) for an unknown top item, and `location.not-found` (`locationCode`);
- **`planning.scope-too-large`** (field `itemNo`), in three cases:
  - the scope has more than 200 items (args `items`, `max` 200);
  - one item has more than 2,000 open lines, lots and reservations at the location (args `item`, `rows`, `max` 2000);
  - the scope has more than 20,000 such rows in total (args `rows`, `max` 20000).

**Partial scope.** For each scope item, the read takes at most **6** entries of `bom.where-used`. When a certified BOM
of an item outside the scope uses it, the result carries the warning **`planning.partial-scope`** (args `item`,
`usedBy`: the first 5 such items ordinal, and `more: true` when there is a sixth). The plan does not see the planned orders of those parents; their existing orders'
components are counted, because they are demand rows of the item itself.

### Demand (P1)

All demand is at the read's location, within `asOf` … `asOf + horizonDays`. Earlier demand is **past due** and dated
`asOf` with `pastDue: true`.

| Kind (rank) | From | Quantity | Date |
| --- | --- | --- | --- |
| `production-component` (1) | each component line of a `draft` or `released` production order whose line location is the read's location | expected − consumed, when > 0 | the order's `startDate` |
| `sales-line` (2) | each line of a `released` sales order at the location | ordered − shipped − closed, when > 0 | the order's `requestedDate`, else its `orderDate` |
| `planned-component` (3) | each input of a proposal of the plan (phase 2) | exploded: quantityPer × (1 + scrap%) × quantity, round6, for a standard BOM; input per batch × batches for a co-product BOM | the proposal's start date |
| `safety-stock` (4) | the item's `safetyStock` when > 0 | safetyStock | `asOf` |

The **demand order** is: date, then rank, then document number in number order (series text, then number, so SO-2
comes before SO-10), then line number. A safety-stock row has no document.

A production component line's **reservation** (M2) covers it first. The part reserved for a lot is covered by that
lot (`reserved`, the lot named). The part reserved for no lot is covered from the item's available lots in the **P1
lot order** below, before any other demand of the item. Only the rest is netted.

### Supply (P1)

**Stock.** The supply of each lot is its quantity on hand less the quantity reserved for that lot. The reservations
for no lot are taken from the item's lots, in lot order, before netting (as above), so on hand − reserved always
holds. For serial items each serial is a unit. The **lot order** is:
1. expiry date ascending, lots without one last;
2. then the lot or serial number, ordinal.

It is the same in every increment. Wherever an item's own stock covers a demand (phase 1, phase 2 step 2, reservations
for no lot), this order is used. The lot classes of P2 order only the candidates of the cut step (decision 6).

**Receipts** (scheduled receipts):
- **Purchase:** each line of a `draft` or `issued` purchase order of kind `item` at the location, with outstanding
  = quantity − received > 0. A closed or cancelled order offers nothing. The lines come from Orders' new index of open
  purchase item lines (*Changes to other specs*). It is dated by the line's `expectedDate`, else the order's `expectedDate`, else
  its `orderDate`.
- **Production:** each output line of a `draft` or `released` production order whose location is the read's
  location, with open = planned − output > 0. It is dated by the order's `dueDate`, else its `startDate`. The
  outputs of an **existing** order are real supply, by-products, co-products and `returned` outputs included. The
  planned outputs of a **proposal** are supply only as *Netting* and *Cutting* say (decision 10).

Receipts are taken in date order, then document number in number order, then line.

### Netting (P1)

1. **Phase 1, firm demand.** For each scope item, the firm demand (`production-component`, `sales-line`,
   `safety-stock`) is taken in demand order. Each demand is covered from:
   1. the reservation of its own line;
   2. available stock (lots in lot order);
   3. receipts due on or before its date (`incoming`);
   4. receipts due after its date (`incoming`, `late: true`).

   What remains is the demand's **net requirement**.
2. **Phase 2, by level.** Items are planned by level ascending. Within a level, cut items (P2) come first, in
   decreasing order of their longest piece length ℓ, then item number. The other items follow by item number. An item's requirements are its
   phase 1 net requirements plus its `planned-component` demand from the proposals of the levels above, all in demand
   order. They are covered from:
   1. the excess of the item's earlier proposals, and (P2) the pieces of the item that cut proposals of other items
      produce (decision 10). Each is available from its proposal's due date. They are taken in proposal id order, and
      only by requirements dated on or after that date (`proposed`, the proposal named);
   2. any stock and receipts phase 1 left over, in the phase 1 order;
   3. a proposal.

   The kind of proposal depends on replenishment:
   - `production`: a production proposal (below; for a cut item in P2, *Cutting*);
   - `purchase`: a purchase proposal;
   - `none`: nothing. The quantity is **uncovered** and the result carries the warning `planning.replenishment-none`.

   Once every requirement of the item is covered, its proposals are exploded into `planned-component` demand of
   their inputs. A proposal's planned outputs are supply only of its own item, and, for a cut proposal, of the
   pattern's pieces whose item is in the scope. No other planned output is ever supply: not by-products such as
   STRIP, not co-products outside the pattern, not `returned` outputs, not pieces of items outside the scope.

A safety-stock requirement is dated `asOf`, so every proposal for it is due after its date. A shortfall of safety
stock is therefore always covered late: by a late receipt (MRP23) or by a `late` proposal, unless the lead time is 0.

Firm demand goes before planned demand even when the planned demand is dated earlier (MRP24). A plan should not take
stock already promised to a firm order for an order that does not exist yet.

### Proposals, lot sizing and dates (P1)

A requirement of quantity q needed on date d is taken in this order:
1. **The excess of the item's earlier proposals.** Excess is what a proposal makes beyond what it was sized for.
2. **Joining.** The requirement joins the item's latest proposal (the one with the highest id) of the same kind, and for a co-product BOM the same
   alternative (for a purchase, the vendor is chosen first, as below, and the proposal must have that vendor), when that proposal's **due date ≥ d − `batchWindowDays`** and its
   material is available by its start date (P2). The proposal is then resized to cover the total it serves; its dates
   stay.
3. **A new proposal.** Otherwise a new proposal is made. Its dates:
   - due = d;
   - start (production) or order date (purchase) = due − lead time;
   - when that is before `asOf`, it becomes `asOf`, due becomes `asOf` + lead time, and the proposal is
     **`late: true`** (due > d).

**Sizing** (the built-in rule of slot `planning.lot-size`, planning-extensions):
- For a standard BOM, the quantity is the total served, raised to `minimumQuantity` and then up to a whole multiple
  of `orderMultiple`. Serial items are rounded up to whole units.
- For a co-product BOM it is in whole batches: batches = ⌈total ÷ the planned item's output per batch⌉. The planned
  item's quantity is batches × output per batch.
- The difference between the sized quantity and what the proposal serves is its **excess**.

The production lead time is the item's `leadTimeDays`.

**Purchase proposals.** For a purchased item needed on date d, each usable sourcing version s (*Planning records*)
is a candidate:
- order date o_s = max(`asOf`, d − lead_s, validFrom_s);
- arrival a_s = o_s + lead_s;
- on time when a_s ≤ d.

The cost is round6(unitPrice_s × rate), where rate is `ExchangeRates.Lookup` of the sourcing's currency on o_s, in
base currency per unit (1 for the base currency). Any lookup error skips the version, and the result warns
**`planning.rate-missing`** (field `itemNo`; args `currency`, `date`, `error`: the lookup's code, such as
`currency.no-rate` or `currency.rate-outdated`, and `item`: the first item, in planning order, whose lookup failed).
The result has one such warning per (currency, date), however many sourcings or candidates hit it. The rate rows read are part of the basis. The choice is the built-in rule of slot `planning.sourcing-choice`
(planning-extensions):
1. among the candidates on time, the lowest cost, then the shortest lead time, then vendor name
   (`ToUpperInvariant`, then ordinal), then vendor id;
2. when none is on time, the earliest arrival, then the same order (`late: true`).

The quantity is raised to the larger of the chosen sourcing's minimum and the item's minimum, then up to a whole
multiple of the sourcing's multiple, or the item's when the sourcing sets none (decision 23, #600).
With no sourcing (or every sourcing blocked), the proposal has **no vendor**: it is sized from the item parameters,
dated with the item's `leadTimeDays`, and warns **`planning.no-sourcing`** (args `item`). `planning.save-proposals`
skips such a proposal with a warning (MRP72).

**Proposal ids** are `P-1`, `P-2`, … in the order the plan creates them. A proposal is created when a requirement
first needs it, so ids are stable for the same state (decision 2).

### Cutting (P2)

For a **cut item**, step 3 of phase 2 becomes the cut step.

**Lot classes** of a length item (decision 8). They order the cut step's candidates and nothing else. Let r be the lot's remaining length (its available quantity, since
`lengthIsQuantity`), L its received `length` attribute, and W its width:

| Class | Rank | When |
| --- | --- | --- |
| `remnant` | 1 | r < `remnantLength`, or W < `nominalWidth` (each when set) |
| `opened` | 2 | not a remnant and r < L |
| `new` | 3 | not a remnant and r = L |
| `incoming` | 4 | a virtual coil of a receipt of the material item: the outstanding quantity split into coils of `nominalLength` (the last one shorter; one coil when `nominalLength` is not set), width `nominalWidth`, available on the receipt's date |
| `purchase` | 5 | first a virtual coil of a purchase proposal already in the plan, then a new purchase (below) |

A **candidate** is a pair of an alternative a of the cut item and a coil c of a's input item. It fits when:
- c's width ≥ a's used width u;
- c's available length ≥ ℓ_a;
- its availability date ≤ the requirement's start (classes 1–3: always; class 4: else the cut starts on the
  arrival date and may be late).

For each fitting candidate:
- **cost per unit** = round6((m × ℓ_a − b + o) ÷ n), where:
  - m is the material cost per length:
    - classes 1–3: for a `specific` item, the lot's own remaining value ÷ its remaining quantity, round6 (the lot's
      layer, the new `stock.lots` column `unitCost`); for other methods, the item's stock value ÷ quantity on hand
      at the location, round6;
    - class 4: the order line's unit price × the rate of the order's currency on `asOf`, round6. On a lookup error
      the candidate is skipped and `planning.rate-missing` warns, as for sourcing;
    - class 5: the sourcing cost;
  - b is the by-product value per batch (fixed value × output per batch, summed);
  - o is the run cost per batch: Σ over the routing's operations of run hours × (labour rate × crew + machine rate),
    at the work center version valid on the start date;
  - n is the planned item's output per batch;
- **areas** of a cut of k batches, in m², each round3 of the exact product (widths in mm ÷ 1000, lengths in m):
  - input W × k × ℓ;
  - the planned item's pieces Σ width × count × k × ℓ;
  - other pieces (other scope items, by-products, other co-products) likewise;
  - width scrap (W − u) × k × ℓ;
- **yield** = the planned item's area ÷ input area, and **scrap** = width scrap ÷ input area. Both are computed
  from the exact areas, × 100, round2.

Ranking uses only the planned item's cost per unit. Pieces of other scope items give no credit in the ranking; they
become supply of their item afterwards (decision 10).

For a cut item, phase 2's step 2 takes only its leftover stock and on-time receipts. Its late receipts become class 4
candidates (a receipt of the item itself fits with no width or length test), ordered with the material's virtual
coils by date.

**The cut step** (first-fit decreasing, decision 7):
- Cut items of one level are planned first, in decreasing order of their longest ℓ, then item number (*Netting*).
- For each requirement, in demand order, the fitting candidates are ordered by the built-in rule of
  `planning.cut-candidate-order` (stage `coils`; planning-extensions X3), which is:
  1. class rank;
  2. within class 4, the availability date, then the cut item's own late receipt before a material coil (PE32(5));
  3. cost per unit, unknown last;
  4. available length ascending;
  5. alternative code, then input item number (ordinal);
  6. for two own receipts, the order number in number order, then the line;
  7. coil key: the lot (ordinal), or the order number in number order, the line and the coil index, or the proposal
     id in number order and the coil index.
- Each candidate in turn takes min(the batches still needed, ⌊available ÷ ℓ⌋) batches. A batch never spans two coils.
- Batches still needed = ⌈quantity still needed ÷ n⌉. A candidate's last batch may make more than needed; that is
  excess.
- Each candidate's batches go into a **cut proposal** for (item, alternative). They join the latest such proposal
  (the highest id) as
  in *Proposals*: due ≥ d − window, and its start ≥ the coil's availability date. Otherwise they start a new one. A
  cut proposal holds **cuts**, one per coil source with its batches summed.
- A requirement still uncovered after classes 1–4 goes to **a new purchase**. The material is needed on the cut's
  start s = d − the cut item's lead time. For each pair (alternative a, usable sourcing version v of a's input item),
  the purchase formulas of *Purchase proposals* apply **with s in place of d**:
  - o_v = max(`asOf`, s − lead_v, validFrom_v);
  - arrival a_v = o_v + lead_v;
  - on time when a_v ≤ s;
  - m = v's cost.

  For each alternative, the vendor version is chosen by `planning.sourcing-choice` among the versions that fit
  (`NeededOn` = s; the request names the cut item and the alternative and carries each version's cut cost per unit,
  computed on that version's own join and start). With `Cut` set, the built-in rule ranks by that cut cost per unit
  (unknown last) where it otherwise ranks by cost, with the same on-time and arrival split, so it picks the version
  today's ranking of the pairs picks for that alternative. The offers of the alternatives (and production offers, PE32 M3) are then ordered
  by `planning.cut-candidate-order` (stage `new-supply`), whose built-in rule ranks them by the cut's cost per unit and
  then as in *Purchase proposals*; the first is made. A declined choice leaves that alternative without a purchase and
  warns `planning.cut-sourcing-declined` (item = the material, `provider`, `cutItem`). With no offer left, the vendorless purchase
  of PE31(e) is made for the first alternative whose purchased input fits, as before; it warns `planning.no-sourcing`
  only when its material was not itself declined. The cut starts
  on max(s, a_v) and is due one lead time later. The purchase proposal of the input item (created first, so it gets the lower
  id) is sized by `planning.lot-size` with the cut-supply member `Cut` (planning-extensions X3). Its built-in rule
  sizes it to the batches × ℓ in whole coils (PE32(2)), then its minimum and multiple. It becomes `nominalLength` virtual coils of class 5,
  and the cut proposal draws on them. What they do not use is planned material for later requirements.
- The cut proposal's material is shown as `planned-component` rows on its input item, covered by the lots, receipts
  or purchase proposals it draws on. These rows are **already covered**: phase 2 of the material item does not net
  them again.
- **Pieces of other scope items** (decision 10). When the chosen pattern has pieces of another item in the scope,
  the cut proposal makes count × batches of them. They are planned supply of that item, available from the
  proposal's due date (*Netting*, phase 2 step 1). Items are planned in a fixed order, so the pieces are
  allocated in item order, then date order. If that item was planned before the cut item (it comes earlier in the
  planning order), the pieces are excess pieces. Pieces no requirement takes are the proposal's **excess
  pieces**. They are shown on it and are supply for nothing else.
- A coil's **end piece** is the length left on it after the plan, when it is shorter than the shortest ℓ of any
  pattern that uses its item. It is shown on the cut, and it stays in stock as the lot.

**Planned lots** (P3). A `production-component` line of a draft order with `plannedLots` is covered in phase 1 from
those lots first (`stock`, `plannedLot: true`), then in lot order like any other line.

### Result

**`planning.requirements`** returns one row per demand, in the order level, then item number, then demand order.
Each row has:
- `itemNo`, `level`, `kind`;
- `document`: `MO-1/1`, `SO-1/1`, `P-2/1` or empty;
- `date`, `pastDue`, `quantity`;
- the quantities covered by `reserved`, `stock`, `incoming` and `proposed`, and the quantity **`uncovered`**;
- `status`: `covered`, `late`, `proposed` or `uncovered`, the worst that applies, with `uncovered` the worst and
  `covered` the best;
- **`coverage`**: the parts, each with:
  - `source` (`reserved`, `stock`, `incoming`, `proposed`);
  - the lot or serials;
  - P2: the lot class, and `plannedLot`;
  - the order and line, or the proposal;
  - its date;
  - `late`;
  - the quantity.

The response header holds:
- `asOf`, `horizonEnd` and `locationCode`;
- the scope items with their levels;
- the warnings;
- **`basis`**: the lowercase hex SHA-256 of the canonical text of the read's parameters, the planner version, and
  every state the plan read as `category/key@version`, sorted ordinal. That covers the item, lot, stock, reservation
  and order states, and also the BOM, routing, work center, pattern, sourcing, vendor, currency and exchange-rate
  states.

The same basis always gives the same rows and proposals (MRP41).

**`planning.proposals`** takes the same parameters and returns one row per proposal, in id order. Each row has:
- `id` and `kind` (`production` or `purchase`);
- `itemNo`, `alternative`;
- `vendorId` and `vendorName`, `currency`, `unitPrice` (purchase);
- `quantity`, `batches`, `excess`, and `excessPieces` (item and count; P2);
- `startDate` or `orderDate`, `dueDate`, `late`;
- the demands it serves (`pegging`: document and quantity).

For P2 cut proposals it also has:
- **`cuts`**: each cut with its source, class, batches, length used, the coil's length left, `endPiece`, input area,
  planned item area, other areas, width scrap, yield % and scrap %;
- `materialCost`, `byProductValue`, `operationCost`, `totalCost` (2 decimals) and `costPerUnit` (6 decimals).

**Paging.** Both reads compute the whole plan for the scope, then return one page of rows. The cursor carries the
basis. If the basis has changed when the next page is read, the read is refused **`planning.plan-changed`**. The
whole-plan computation is the named exception to O(page): it is O(scope) (decision 14).

### Proposal sets and acceptance (P3)

**`planning.save-proposals`** (`SaveProposals`, scope `planning.propose`, any actor) takes:
- `setId` (optional; at most 50 characters of `[A-Za-z0-9._-]`; it defaults to the command id in `D` format);
- `locationCode`, `asOf`;
- `scope` (`itemNo` list and `horizonDays`: the parameters of the plan the proposals were read from; required with
  `basis`, optional without, `planning.scope-required`);
- `source` (optional, 1–50 characters of `[A-Za-z0-9._-]`), `externalRef` (optional, ≤ 100 printable characters):
  who made an outside plan and its run (planning-extensions X2). They are untrusted display-only text, as `note` is;
- `basis` (optional), `note` (optional);
- **`proposals`** (1–500). Each proposal has:
  - `id`, `kind`, `itemNo`;
  - for `purchase`: `vendorId` (may be empty, see below), `quantity`, `unitPrice` (optional; defaults to the
    sourcing price on `orderDate`), `currency` (optional), `orderDate`, `dueDate`;
  - for `production`: `bomAlternative`, `quantity` or `batches`, `startDate`, `dueDate`, and for a cut item `cuts`,
    each with `batches` and one source: `lot` (stock at the location), `receipt` (`orderNo`, `lineNo`), or
    `purchaseProposal` (the id of a purchase proposal of this set).

No handler runs the planner (decision 4). The proposals and the basis come from whoever read the plan:
- the web's *Save proposals* prefills them from `planning.proposals`;
- an agent may change them first;
- a schedule fills them through **`PlanningProposalsInput`**, an `IScheduledInput` whose `Command` is
  `planning.save-proposals`, registered in `NewDay.Server` (`ServerApp.cs`) like `ExchangeRateImportInput`. On a
  step that gives `locationCode` and `scope`, it reads `planning.proposals` for the occurrence's local date as
  `asOf`, every page. It fills `asOf`, `proposals` and `basis`. If the plan has no proposals, it returns
  `ScheduledInputResult.Nothing` with the reason **`planning.nothing-to-save`** (field `scope`): the occurrence is
  recorded as `Skipped`, nothing is saved and no number is drawn (*Changes to other specs*, MRP79b).

**Skipped proposals.** A purchase proposal with no vendor is not stored, and neither is a cut proposal whose cuts draw
only on skipped purchase proposals. A cut whose other cuts remain keeps them. Each skipped proposal gives the command
warning **`planning.proposal-skipped`** (`proposals[i]`, args `id`, `reason` `no-vendor` or `depends-on-skipped`). If
nothing is left, the command is refused `planning.proposals-required`.

It draws a number from series **`PLN`** (not gapless). It appends `planning.proposals-saved` to
`planning-proposal-set/{company}:{setId}`. The event holds:
- every stored proposal, and for each cut proposal the figures the read shows;
- the follow-up count;
- **`acceptanceVersion`**: the version of `planning-acceptance/{company}:{locationCode}` read when the set was saved
  (0 when no set was ever accepted there);
- `source` and `externalRef`, null when not given (planning-extensions X2). The origin (*Based on plan read* / *External*; what the saver declared, not proof) is
  derived from whether `basis` is present, not stored.

Refusals (each with a next step in *Errors*):

| Code | Field | When |
| --- | --- | --- |
| `planning.set-id-invalid` | `setId` | more than 50 characters, or a character outside `[A-Za-z0-9._-]` (args `max` 50) |
| `planning.set-exists` | `setId` | the set already exists (a retry with the same command id is the kernel's duplicate, not this) |
| `planning.proposals-required` | `proposals` | none given, or none left after skipping |
| `planning.proposal-duplicate-id` | `proposals[i].id` | two proposals share an id |
| `planning.proposal-set-too-large` | `proposals` | the stored proposals would need more than 249 follow-ups: production proposals + purchase groups (args `followUps`, `max` 249) |
| `vendor.not-found`, `vendor.blocked`, `item.not-found`, `item.blocked` | the field | as elsewhere |
| `planning.quantity-invalid` | `proposals[i].quantity` / `.batches` / `.cuts[j].batches` | ≤ 0; batches not whole |
| `planning.date-invalid` | `proposals[i].dueDate` | due before start or order date |
| `planning.pattern-not-found` | `proposals[i].bomAlternative` | a cut item's alternative without an active pattern |
| `planning.pattern-mismatch` | `proposals[i].bomAlternative` | the pattern does not match the BOM version valid on `startDate` (args `version`) |
| `planning.cut-lot-not-found` | `proposals[i].cuts[j].lot` | no such lot with stock at the location |
| `planning.cut-lot-wrong-item` | `proposals[i].cuts[j].lot` | the lot is not of the pattern's input item (args `lot`, `item`, `expected`) |
| `planning.cut-too-narrow` | `proposals[i].cuts[j].lot` | lot width < used width (args `width`, `usedWidth`) |
| `planning.cut-over-length` | `proposals[i].cuts[j].batches` | the set's cuts on that lot, counted in order up to this one, need more than its available length, which is on hand − reserved (args `lot`, `available`, `needed`) |
| `planning.cut-source-invalid` | `proposals[i].cuts[j]` | a receipt or purchase proposal of another item, or one over its outstanding or proposed length (args `available`, `needed`) |

The handler reads master data, the lots and receipts its cuts name, sourcing, and the acceptance stream, so its read
set stays small. Saving changes no plan: a set is not supply.

**`planning.accept-proposals`** (`AcceptProposals`, scope `planning.approve`) takes `setId`, `proposalIds` (default
all) and `reason` (optional). Refusals:
- an actor that is not a **person** (`planning.accept-needs-person`, rule `person-required`);
- `planning.set-not-found`;
- a set that is not `saved` (`planning.set-not-open`, args `status`);
- an unknown id (`planning.proposal-not-found`, `proposalIds[i]`);
- a cut proposal accepted without the purchase proposal it draws on (`planning.proposal-depends`, args `needs`);
- a set saved before another set's acceptance at its location: the acceptance stream's version is no longer the
  set's `acceptanceVersion` (**`planning.proposals-superseded`**, field `setId`, args `savedAt`, `current`;
  decision 17).

It appends `planning.proposals-accepted` to the set, listing the accepted ids and the **`followUps`**: for each
follow-up below, its command id, kind (`production` or `purchase`) and proposal ids, in step order. The handler
computes the ids with the same `DerivedIds.For` calls as the reactor (both are pure), so the event names every order
command the acceptance runs. The other proposals become `declined`, and the set's status becomes `accepted`. It also appends `planning.acceptance-recorded` (set id and number) to
`planning-acceptance/{company}:{locationCode}`, with a version read, so two acceptances at one location serialise.

**The follow-ups** (decision 3). The sync reactor **`AcceptanceReactor`** reacts to `planning.proposals-accepted`. It
adds these commands to the same plan, after the root, as the same actor:
1. One `production.create-order` per accepted production proposal, in id order. Its members:
   - `itemNo`, `locationCode`, `startDate`, `dueDate`, `bomAlternative`, `sourceRef` `PLN-n/P-k`;
   - a standard BOM gives `quantity`; a co-product BOM gives **`batches`** and `quantity` 0 (manufacturing E24);
   - **`plannedLots`**: one per stock cut, with component line 1, the lot, and batches × ℓ.

   The command id is `DerivedIds.For(tenant, "planning-accept", company, setId, "production", proposalId)`.
2. One `purchase.create-order` per **vendor group** (vendor, currency, order date), in this order: vendor name
   (`ToUpperInvariant`, ordinal), vendor id, currency, order date. Its members:
   - the vendor, currency, order date, the set's location, and `sourceRef` `PLN-n`;
   - the lines: the group's accepted purchase proposals in id order, each with `itemNo`, `quantity`, `unitPrice` and
     `expectedDate` = due date.

   The command id is `DerivedIds.For(tenant, "planning-accept", company, setId, "purchase", vendorId, currency,
   orderDate)`.

   The parts are text: `company` and `vendorId` are the Guids in `D` format (lowercase, with hyphens), `setId` and
   `proposalId` as stored, `currency` the ISO code as stored (upper case), and `orderDate` `yyyy-MM-dd` (invariant
   culture).

The orders are **drafts**. The reactor adds exactly the commands the event's `followUps` names, with those ids. The
whole plan, root and follow-ups, commits or fails together, and a refused follow-up refuses the acceptance: the
kernel runs a sync reactor's follow-ups "as further steps of the same atomic unit" (`ISyncReactor`,
`src/NewDay.Kernel.Abstractions/Hooks.cs`), and `PlanRunner` stops at the first refused step and commits nothing
(`src/NewDay.Kernel/PlanRunner.cs`), as for `countrypack.apply`'s `StepReactor`. The follow-ups need no scope of
their own: the gateway checks the scopes of the submitted commands only. Simulating `planning.accept-proposals` shows every follow-up and its effects. The
save-time cap keeps the plan within `CommandPlan.DefaultMaxSteps`. A retried acceptance is the kernel's duplicate of
the root.

**`planning.discard-proposals`** (`DiscardProposals`, `[RequiresReason]`, scope `planning.propose`) discards a
`saved` set (`planning.set-not-open` otherwise) and appends `planning.proposals-discarded`.

An acceptance is a decision record, not a posting. Its effects are undone with the existing commands:
`production.cancel-order` and `purchase.cancel-order` on the drafts it created. The next plan then proposes again
(MRP78).

**The set record** `planning-proposal-set` shows:
- the header: number, status, actor, `asOf`, location, scope, note, and the origin with `source` and `externalRef`
  next to the actor (planning-extensions X2);
- the proposals with their figures, and each one's status (`saved`, `accepted`, `declined`);
- the warnings of the save (skipped proposals);
- the **created orders**, from Planning's own read model (below), one row per entry of the event's `followUps`: kind,
  proposals and the order number, never found through `sourceRef`;
- the warning **`planning.proposals-stale`** when the set has a basis and the current basis of its `scope`, location
  and `asOf` differs. The record recomputes the basis, which is O(scope). It is a warning only; supersession
  (decision 17) is what refuses. When the recomputation is refused by a `kernel.rule-*` error, the record shows
  `planning.stale-check-failed` instead and still renders (planning-extensions decision 8);
- for a set without a basis, the refusals the save validator would give now, as warnings (planning-extensions
  decision 11). This re-check is O(proposals) on the read side.

**Created orders** (`planning.accepted-orders`). Kernel.Abstractions has no public read of a command's outcome by
command id (the idempotency store is kernel-internal), and a sync projection's fold does not see the command id of
an event. Planning therefore keeps its own fold: an asynchronous read model (`IModuleBuilder.ReadModel`, version 1),
keyed by the follow-up command id, folded from `RecordedEvent`s, which carry `CommandId`:
- `planning.proposals-accepted`: one row per `followUps` entry: set id, kind, proposal ids, order number empty;
- `production.order-created` and `purchase.order-created`: when a row with the event's `CommandId` exists, its
  order number is set (`OrderNo` / `No`). Events of any other command are ignored, so the model holds only
  acceptance follow-ups.

The set record reads its rows by key (`IReadModelStore.GetAsync`, one per follow-up, O(set)). The model lags the
commit: until it has applied the acceptance, a row shows *Being recorded* / *Salvestamisel*. Because the follow-ups
commit with the root, an accepted set's rows always end with an order number. Rebuilding the model from the log
gives the same rows.

The list `planning.proposal-set-list` (filters status and location, newest first) is a list index.

### Web and MCP

Production-web's entries table gains four entries in the `manufacturing` section:

| `navOrder` | View / query | Title en / et | Row opens | `scope` (hides the entry) | List *New* |
| --- | --- | --- | --- | --- | --- |
| 36 | `planning.requirements` (P1) | Material requirements / Materjalivajadus | `item` (`OpenField` `itemNo`) | — | none (`create: false`) |
| 37 | `planning.proposals` (P1) | Planned orders / Planeeritud tellimused | none | — | none |
| 38 | `planning.proposal-set-list` (P3) | Planning proposals / Planeerimise ettepanekud | `planning-proposal-set` | — | none |
| 90 | `planning.item-parameter-list` (P1), `planning.sourcing-list` (P1), `planning.cut-pattern-list` (P2), on one entry with tabs | Planning setup / Planeerimise seadistus | the record | `planning.setup` | the set command |

- The two plan grids require `itemNo` (an item picker that takes several values) and `locationCode`. Until both are
  filled in, the grid shows *Fill in {field} to see this.* instead of reading. `asOf` defaults to `$today`. Both
  mechanisms are new for grids (filter-pickers §7, list-usability-2 §5).
- *Planned orders* has the list action **Save proposals** (*Salvesta ettepanekud*): the form of
  `planning.save-proposals`. It is prefilled with the location, `asOf`, `scope` (the grid's filters), and the
  `proposals` and `basis` the grid's query returns (every page), simulated first like any form.
- The set record offers **Accept** (*Kinnita*) and **Discard** (*Loobu*), each a plain record action, offered only
  when `/me/commands` lists the command and the set is `saved`. *Accept* opens the form of
  `planning.accept-proposals` (`proposalIds` prefilled with all). The simulation shows the root event and every
  follow-up with its order number preview. *Execute* commits them together.
- **MCP.** The read tools list `planning.requirements`, `planning.proposals`, the set list and record, and the setup
  lists. The command tools are generated as for every command. `planning_accept_proposals` documents that only a
  person may run it.
- **The module skill**, `Planning/skill.md`, is shipped with the module. It says how to read the plan, how to
  improve a cut plan and check it by simulating `planning.save-proposals`, and how to save it for a person to accept.
  It also says never to try to accept.

## Changes to other specs (made when each increment ships)

- **C1 (#610):** reactor-follow-up-policy.md: the
  Planning row's follow-ups gain `production.change-order` per accepted production change proposal and
  `purchase.change-order` per changed purchase order (MRP104).
- **manufacturing.md**:
  - (P1) two list indexes over `production-order`:
    - **`production-open-components`**: partition `{company}|{item}|{location}`; the open component lines of draft
      and released orders, by start date then order no.;
    - **`production-open-outputs`**: the same for open output lines, by due date.
  - (P3) `production.create-order` gains `plannedLots` (`componentLineNo`, `lot`, `quantity`) and `sourceRef`.
    `plannedLots` is refused `production.planned-lot-invalid` (`plannedLots[i].lot`) when the lot is not of the
    line's item, has no stock at the line's location, or the line's planned lots add up to more than its expected
    quantity.
  - (P3) `production.change-order` keeps a component line's planned lots when the new list keeps the line's number
    and item. When the new expected quantity is lower, it trims them from the last planned lot backwards. It drops
    them when the line is removed or its item changes.
  - (P3) `production.release-order` (and `reopen-order`) reserves each planned lot up to min(planned, that lot's
    available), then the rest without a lot, as today. This is the built-in rule of `manufacturing.reserve-material`
    (#549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)); MRP76 is unchanged.
  - (P3) the order record shows `sourceRef` and `plannedLots`. `sourceRef` is display text: no read looks orders up
    by it.
- **orders.md**:
  - (P1) a new list index **`purchase-open-item-lines`**: partition `{company}|{item}|{location}`; the lines of kind
    `item` of `draft` and `issued` purchase orders with quantity − received > 0, by expected date, order no., line.
    The existing availability index (`PurchaseLineIndex`) is unchanged, because `item.availability` depends on it.
  - (P3) `purchase.create-order` gains `sourceRef`, shown on the order record.
- **inventory.md** (P2): `stock.lots` rows gain `unitCost`. For a `specific` item it is round6(the lot's remaining
  layer value ÷ its remaining quantity); otherwise the stream's value ÷ quantity.
- **Kernel scheduler** (P3; `src/NewDay.Kernel.Abstractions/Schedules.cs`, `src/NewDay.Kernel/Scheduling/ScheduleRunner.cs`):
  - `ScheduledInputResult` gains an optional **`Skip`** (a `TypedError` reason) and the factory
    `ScheduledInputResult.Nothing(reason)`: no command, no errors, the reason set.
  - `ScheduleRunOutcome` gains **`Skipped`**: the occurrence ran and found nothing to do.
  - When a step's input returns `Skip`, no step of the occurrence runs (a plan is all or nothing), and the runner
    records the run as `Skipped` with the reason in the run's `Errors` list (*amended by currencies §8, #741:* stored as
    a stored error, `ScheduleRunError.Of(reason)`: code, field, rule and args, no message), in place of today's refusal
    `schedule.invalid-arguments` (ScheduleRunner.cs:275–278). The record commits alone, as for `Missed`.
  - A null command without errors and without `Skip` is refused as today.
  - `Skipped` is not a failure wherever outcomes are shown or filtered (`schedule.list`'s `lastOutcome` gains the
    option, en *Skipped*, et *Vahele jäetud*).
- **production-web.md** (P1–P3): the entries above. No navOrder of another entry changes.
- **filter-pickers.md §7 and list-usability-2.md §5** (P1, amended in this PR): two web capabilities the plan grids
  need.
  - `[Filter(Multiple = true)]`: a multi-value picker that sends the values as one comma-separated parameter, as
    `stock.lots?itemNo=` already takes them (FP70–FP74).
  - `[Filter(Required = true)]`: the grid sends no request and shows *Fill in {field} to see this.* / *Selle nägemiseks
    täida {field}.* until the required filters are filled in (LV80–LV84).

## Givens

Company "Demo OÜ", EUR, with the givens of `manufacturing.md` and `orders.md`: vendors **V1** "Tarnija OÜ" (EUR) and
**V2** "Supplier Inc" (USD), customer **C1** "Klient AS". Rates are in EUR per unit of the currency (Finance's convention). `orders.md` already stores USD rows of 0.900000 from
10 Nov and 0.920000 from 20 Nov. G-PLAN adds a row of **0.9259259259** EUR per USD (1 ÷ 1.08) from **1 Dec**. All
three are entered by hand with no source, so `currency.rate-outdated` never applies to them. G-PLAN creates the currency **GBP** (`currency.create`) and gives it no rate. December
2026 to February 2027 are open.

The **planning date** is `asOf` **7 Dec**, horizon 90 days, location **PLANT**. Everything below is built with
commands, never by writing states.

**Master data**: G-DOOR's items, CUT (labour 30.00), ASSY (labour 32.00 from 4 Nov), BOM BLANK alternatives A, B, C
(co-product, per batch of 3 running metres, default A) and BOM DOOR V1 (BLANK 1; routing ASSY 1.0 h), all as in
`manufacturing.md` §13b, **but not GR-80**.

**G-PLAN stock**:
- PO-1 (V1, 1 Dec) is issued and received on **GR-1**, 1 Dec, at PLANT, specific cost. The lots (width, thickness,
  length, weight):
  - COIL-2000 **K-21** 60 m × 32.00 (2000, 2, 60, 1,884);
  - COIL-1000 **K-22** 30 m × 16.00 (1000, 2, 30, 471);
  - COIL-1000 **K-23** 30 m × 16.00 (1000, 2, 30, 471);
  - COIL-1250 **K-24** 24 m × 20.00 (1250, 2, 24, 471);
  - COIL-2000 **K-25** 12 m × 32.00 (1000, 2, 12, 188.4), a slit piece.
- 2 Dec: `stock.post-issue` of COIL-2000 27 m lot K-21 and COIL-1000 23 m lot K-23. On hand: K-21 33 m, K-23 7 m.
- A stock receipt of BLANK 1 lot **BL-90** at 49.50, and of DOOR serials **D-1** and **D-2** at 81.50 each.

**G-PLAN orders**, in this order:
- **MO-1**: DOOR 4, start 9 Dec, due 10 Dec, released 3 Dec. The release reserves BLANK 1 with no lot, and the
  shortage is 3.
- **MO-2**: BLANK alternative B, 2 batches (COIL-1000 6 m, BLANK 2), start 8 Dec, due 8 Dec, released 3 Dec. Then
  `production.reserve` line 1, 6 m lot K-22.
- **PO-2**: V1, 3 Dec, issued, line 1 COIL-1000 30 m × 16.50, expected 16 Dec.
- **SO-1**: C1, 3 Dec, released, line 1 DOOR 10 × 250.00, requested 14 Dec.

**G-PLAN parameters** (`planning.set-item-parameters` at PLANT; blank cells are the defaults):

| Item | Replenishment | Lead days | Window | Nominal length | Nominal width | Remnant length |
| --- | --- | --- | --- | --- | --- | --- |
| DOOR | production | 2 | 0 | | | |
| BLANK | production | 1 | 3 | | | |
| COIL-2000 | purchase | 14 | 0 | 60 | 2000 | 10 |
| COIL-1000 | purchase | 7 | 0 | 30 | 1000 | 10 |
| COIL-1250 | purchase | 10 | 0 | 24 | 1250 | 10 |

**G-SOURCING** (`planning.set-sourcing`, from 1 Dec):

| Item | Vendor | Price | Currency | Lead days | Minimum | Multiple | Cost in EUR (round6(price × rate) from 1 Dec) |
| --- | --- | --- | --- | --- | --- | --- | --- |
| COIL-1000 | V1 | 16.50 | EUR | 7 | 30 | 30 | 16.500000 |
| COIL-1000 | V2 | 16.20 | USD | 21 | 30 | 30 | round6(16.20 × 0.9259259259) = 15.000000 |
| COIL-2000 | V1 | 33.00 | EUR | 14 | 60 | 60 | 33.000000 |
| COIL-1250 | V2 | 20.52 | USD | 10 | 24 | 24 | round6(20.52 × 0.9259259259) = 19.000000 |

**G-PATTERNS** (P2, `planning.set-cut-pattern` for BLANK):
- **A**: BLANK 1000 × 2, used width 2000;
- **B**: BLANK 1000 × 1, used width 1000;
- **C**: BLANK 1000 × 1 and STRIP 250 × 1, used width 1250.

ℓ = 3 m for each.

Cost per BLANK, from stock:
- A: (32.00 × 3 + 3.00) ÷ 2 = **49.500000**;
- B: 16.00 × 3 + 3.00 = **51.000000**;
- C: 20.00 × 3 − 6.00 + 3.00 = **57.000000**.

With G-PATTERNS the lot classes on 7 Dec are:
- K-23 **remnant** (7 < 10);
- K-25 **remnant** (width 1000 < 2000; no pattern of COIL-2000 fits it);
- K-21 **opened** (33 < 60);
- K-22 and K-24 **new**.

## 1. Planning records (P1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP1 | Master data | `planning.set-item-parameters` BLANK/PLANT as G-PLAN; again with `safetyStock` 2 | Record `planning-item/{company}:BLANK:PLANT` version 1, then version 2 with safety stock 2; version 1 kept. No event, no entry |
| MRP2 | Master data | `planning.set-item-parameters` with: `leadTimeDays` 366; `safetyStock` −1; `batchWindowDays` 91; `nominalLength` 30 on DOOR; unknown location `X`; a blocked item | `planning.parameter-invalid` (`leadTimeDays`, args `min` 0, `max` 365); the same on `safetyStock` (`min` 0) and `batchWindowDays` (`max` 90); `planning.nominal-needs-length-item` (`nominalLength`); `location.not-found` (`locationCode`); `item.blocked` (`itemNo`) |
| MRP3 | Master data | `planning.set-sourcing` COIL-1000 V1 as G-SOURCING; then from 1 Jan 2027 at 14.90 (lead 7, minimum 30, multiple 30); then from 15 Dec at 15.00; then for a blocked vendor; then with price 0 | Versions 1 and 2. 15 Dec: `planning.sourcing-version-past` (`validFrom`, args `lastValidFrom` 2027-01-01). `vendor.blocked` (`vendorId`). `planning.parameter-invalid` (`unitPrice`, args `min` 0.000001) |
| MRP4 | MRP1, MRP3 | `planning.item-parameter-list?itemNo=BLANK`; `planning.sourcing-list?itemNo=COIL-1000` | The record's current version; both sourcing versions with vendor name, price, currency and lead time; list indexes, O(page) |

## 2. Demand and supply (P1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP10 | G-PLAN | `planning.requirements?itemNo=DOOR&locationCode=PLANT&asOf=2026-12-07` | Scope DOOR (level 0), BLANK (1), COIL-2000 (2); no warning. Rows: (1) DOOR `sales-line` SO-1/1, 14 Dec, 10: stock 2 (serials D-1, D-2), incoming MO-1 4 (10 Dec), proposed P-1 4; status `proposed`. (2) BLANK `production-component` MO-1/1, 9 Dec, 4: reserved 1 (lot BL-90), incoming MO-2 2 (8 Dec), proposed P-2 1; `proposed`. (3) BLANK `planned-component` P-1/1, 12 Dec, 4: proposed P-2 4; `proposed`. (4) COIL-2000 `planned-component` P-2/1, 8 Dec, 9: stock K-21 9; `covered`. `planning.proposals`: **P-1** production DOOR, alternative 1, quantity 4, start 12 Dec, due 14 Dec, pegging SO-1/1 4. **P-2** production BLANK, alternative A, 3 batches, quantity 6, excess 1, start 8 Dec, due 9 Dec, pegging MO-1/1 1 and P-1/1 4. P-2 was made for MO-1's 1 (1 batch, excess 1). P-1/1 first takes that excess (1), then joins P-2 (9 Dec ≥ 12 − 3), which grows to ⌈5 ÷ 2⌉ = 3 batches |
| MRP11 | G-PLAN, and: a draft sales order SO-2 DOOR 5; MO-1 with 1 BLANK consumed (lot BL-90); SO-1 with 3 shipped (D-1, D-2 and a third serial D-3 received first); a closed production order of DOOR; MO-1's BLANK line moved to location STORE | `planning.requirements?itemNo=DOOR…` | SO-2 is not demand (draft). After the consumption, MO-1/1 is 3: its reservation was used, so the row shows reserved 0. After the shipment, SO-1/1 is 7. The closed order is neither demand nor supply. With the line at STORE, MO-1/1 is not a PLANT row |
| MRP12 | G-PLAN with SO-1 requested 1 Dec; then without a requested date (order date 3 Dec); then requested 10 Mar 2027 | The same read | 1 Dec: dated 7 Dec, `pastDue: true`. No requested date: dated 3 Dec, so also past due, 7 Dec. 10 Mar 2027 is after the horizon end (7 Mar 2027), so it is not a row and DOOR has no proposal |
| MRP13 | G-PLAN, and: released sales orders numbered **SO-2** and **SO-10** (SO-3 … SO-9 cancelled), DOOR 1 each, both requested 9 Dec, SO-10 released first; item PANEL with a certified BOM using DOOR 1 and a draft order **MO-3** of PANEL **1**, start 9 Dec (so its component line MO-3/1 is DOOR 1); DOOR `safetyStock` 1 | The same read | DOOR rows in this order: `safety-stock` (7 Dec), MO-3/1 (9 Dec, rank 1), SO-2/1, SO-10/1 (rank 2; SO-2 before SO-10 in number order, whatever the release order), SO-1/1 (14 Dec). Safety stock ← D-1; MO-3/1 ← D-2; SO-2/1 ← MO-1 1 (10 Dec, late); SO-10/1 ← MO-1 1 (late); SO-1/1 ← MO-1 2, proposed P-1 8. Warning `planning.partial-scope` (args `item` DOOR, `usedBy` [PANEL]) |
| MRP14 | G-PLAN and a certified DOOR BOM V2 from **13 Dec**: BLANK 1 with scrap 5% | The same read; then with SO-1 requested 16 Dec | Both versions are in the scope's graph. As given: P-1 starts 12 Dec, so it uses V1: P-1/1 BLANK 4.000000, and the result is MRP10's. With SO-1 on 16 Dec: P-1 DOOR 4 starts 14 Dec (due 16 Dec), so it uses V2: P-1/1 BLANK **4.200000** (4 × 1.05), dated 14 Dec. BLANK: P-2 (A, 1 batch, start 8 Dec, due 9 Dec) for MO-1/1's 1, excess 1. P-1/1 takes that excess (P-2 is due 9 Dec ≤ 14 Dec), leaving 3.2. It cannot join P-2 (9 Dec < 14 − 3), so a new **P-3**: A, ⌈3.2 ÷ 2⌉ = 2 batches, quantity 4, excess 0.8, start 13 Dec, due 14 Dec |
| MRP15 | Items X and Y (`production`, lead 0) and Z (`purchase`, lead 0, no sourcing), no stock; BOM X: Y 1, Z 1; BOM Y: Z 2; a released sales order of X 1 requested 14 Dec | `planning.requirements?itemNo=X` | Levels X 0, Y 1, Z 2 (the longest path, not 1). Proposals: **P-1** X 1 and **P-2** Y 1, both start and due 14 Dec. Z is planned once, after Y, and has two `planned-component` rows on 14 Dec: P-1/2 (1) and P-2/1 (2). The first makes **P-3**, a purchase of Z 1. The second joins it (due 14 Dec ≥ 14 − 0), so P-3 is Z 3. Z has no sourcing: P-3 has no vendor and warns `planning.no-sourcing` (args `item` Z) |
| MRP16 | A cycle of `average` items S and R (manufacturing MF210 givens) | `planning.requirements?itemNo=S` | `planning.cycle-in-scope` (`itemNo`, args `items` [R, S]) |
| MRP16b | Items U (`standard` 10.00) and W (FIFO), both `production`; certified BOMs U: W 1 and W: U 0.5 (Manufacturing allows it, because the standard item U cuts the costing cycle, and records no `Cycle`) | `planning.requirements?itemNo=U` | `planning.cycle-in-scope` (args `items` [U, W]): the planning graph has the loop U → W → U |
| MRP16c | Manufacturing MF260's solvent order: a co-product BOM SOLV-R with input SOLVENT and a `returned` output SPENT that returns SOLVENT; SOLVENT `purchase` | `planning.requirements?itemNo=SOLV-R` | No cycle: only inputs are followed (SOLV-R → SOLVENT). An existing order's open SPENT output is supply of SPENT; a proposal's planned SPENT output is never supply (decision 10) |
| MRP17 | G-PLAN and item SHELF with a certified BOM using COIL-2000 1 | `planning.requirements?itemNo=DOOR…` | Warning `planning.partial-scope` (args `item` COIL-2000, `usedBy` [SHELF]) |
| MRP18 | G-PLAN | `planning.requirements?itemNo=COIL-1000…` | Scope COIL-1000 only. MO-2/1, 8 Dec, 6: reserved 6 (lot K-22); `covered`. No other row, because no released sales order or other order uses it |

## 3. Netting and proposals (P1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP20 | G-PLAN with MO-2's reservation for no lot (no `production.reserve`), and a sales order SO-3 COIL-1000 30 requested 9 Dec | `planning.requirements?itemNo=COIL-1000…` | MO-2/1 6: reserved 6, taken from lot K-22, the first lot in lot order (no expiry dates; K-22 < K-23). Then SO-3/1 30: stock K-22 24 and K-23 7 is 31 ≥ 30, so it takes K-22 24 and K-23 6; `covered`. The read never lets two demands take the same quantity of a lot |
| MRP21 | G-PLAN, and PO-2 changed to a draft; then **PO-3** from V1, order date **15 Dec** and no expected date, issued, one line COIL-1000 10 with 4 received; then PO-3 closed; then MO-2 cancelled | `planning.requirements?itemNo=COIL-1000…` with SO-3 COIL-1000 60 requested 20 Dec | A draft PO-2 is still incoming 30 (16 Dec). PO-3's line offers its outstanding 10 − 4 = **6** (quantity − received), dated 15 Dec, its order date, because it has no expected date. Once PO-3 is closed it offers nothing. With MO-2 cancelled, its reservation is gone: K-22 offers 30 |
| MRP22 | G-PLAN with SO-3 COIL-1000 50 requested 12 Dec | The same read | Stock 31 (K-22 24, K-23 7); PO-2 19 is incoming on 16 Dec, after 12 Dec, so `late: true`; status `late`; no proposal, because PO-2 still has 11 m left |
| MRP23 | G-PLAN with COIL-1000 `safetyStock` 40 and SO-3 C1 COIL-1000 80 requested 20 Dec | The same read | Rows: (1) `safety-stock`, 7 Dec, 40: stock 31 (K-22 24, K-23 7, lot order), incoming PO-2 9 (16 Dec, late); `late`. A safety-stock shortfall is always due on `asOf`, so anything but stock covers it late. (2) MO-2/1, 8 Dec, 6: reserved 6 (K-22); `covered`. (3) SO-3/1, 20 Dec, 80: incoming PO-2 21, proposed P-1 59; `proposed`. P-1 is a purchase of COIL-1000 from **V1**, which is on time (order 13 Dec, arrival 20 Dec); V2's arrival is 28 Dec. Quantity 59 → minimum 30 → multiple 30 → **60**, excess 1; 16.50 EUR; order date 13 Dec, due 20 Dec |
| MRP24 | G-PLAN with MO-1 not released (a draft; no reservation) and SO-1 requested 10 Dec | `planning.requirements?itemNo=DOOR…` | P-1 DOOR 4 starts 8 Dec, so P-1/1 BLANK 4 is dated 8 Dec, before MO-1/1 (9 Dec). BL-90 goes to MO-1/1, which is firm (phase 1), not to P-1/1 |
| MRP25 | G-PLAN with SO-1 requested 8 Dec | The same read | SO-1/1: stock 2, incoming MO-1 4 (10 Dec, late), proposed P-1 4. P-1 starts on `asOf` (8 − 2 = 6 Dec is before 7 Dec), due 9 Dec, `late: true`. P-1/1 BLANK 4 is dated 7 Dec, so it comes before MO-1/1 in phase 2: **P-2** BLANK A, start 7 Dec, due 8 Dec, late, first 2 batches for P-1/1; MO-1/1's 1 joins it (8 Dec ≥ 9 − 3): 3 batches, excess 1 |
| MRP26 | MRP10 with BLANK `batchWindowDays` 0 | The same read | P-2 BLANK A 1 batch (quantity 2, excess 1), start 8 Dec, due 9 Dec, pegging MO-1/1 1 and P-1/1 1 (its excess). **P-3** BLANK A 2 batches (quantity 4, excess 1), start 11 Dec, due 12 Dec, pegging P-1/1 3. COIL-2000 rows: P-2/1 3 m (8 Dec) and P-3/1 6 m (11 Dec), both from K-21 |
| MRP27 | MRP10 with DOOR `minimumQuantity` 10 and `orderMultiple` 5 | The same read | P-1 DOOR 10, excess 6; P-1/1 BLANK 10 (12 Dec) |
| MRP28 | MRP10 with COIL-2000 `replenishment` `none` and K-21 issued down to 0 | The same read | P-2/1 COIL-2000 9: stock 9 from K-25 (lot order), then nothing. With K-25 also issued: `uncovered` 9; warning `planning.replenishment-none` (args `item` COIL-2000) |

## 4. Purchase sourcing (P1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP30 | G-PLAN with SO-3 COIL-1000 80 requested **10 Jan 2027** | `planning.requirements?itemNo=COIL-1000…` | Short 19 (stock 31, PO-2 30). Both sourcings are on time: V1 (order 3 Jan, 16.500000) and V2 (order 20 Dec, round6(16.20 × 0.9259259259) = 15.000000, the 1 Dec rate). **P-1**: V2, 30 m × 16.20 USD, order date 20 Dec, due 10 Jan 2027, excess 11 |
| MRP31 | MRP30 and MRP3's V1 version 2 from 1 Jan 2027 at 14.90 (lead 7) | The same read | Version 1 gives o = max(7 Dec, 10 Jan − 7, 1 Dec) = 3 Jan, which is not before version 2's 1 Jan, so version 1 is not usable. Version 2 gives o = max(7 Dec, 3 Jan, 1 Jan) = 3 Jan: 14.90 < 15.00, so **P-1** is V1, 30 m × 14.90 EUR, order date 3 Jan 2027. For a need on 5 Jan instead, version 1 gives o = 29 Dec (before 1 Jan, usable at 16.50) and version 2 o = 1 Jan (29 Dec is before its validFrom); version 2 is cheaper but orders on 1 Jan, arrival 8 Jan, late, so V2 (order 15 Dec, arrival 5 Jan, on time, 15.000000) wins |
| MRP32 | MRP30 with V1 and V2 both at 15.00 EUR | The same read | Equal cost: the shorter lead time wins, V1 (7 days). With equal lead times too: vendor name, "SUPPLIER INC" < "TARNIJA OÜ", so V2 |
| MRP33 | G-PLAN with PO-2 cancelled and SO-3 C1 COIL-1000 80 requested 12 Dec | `planning.requirements?itemNo=COIL-1000…` | Stock 31, short 49. Neither sourcing is on time (V1 arrives 14 Dec, V2 28 Dec): the earliest arrival, **V1**, order date 7 Dec, due 14 Dec, `late: true`, 60 m |
| MRP34 | MRP30 and a third vendor **V4** "Brit Ltd" (GBP) with a sourcing of COIL-1000 at 10.00 GBP, lead 7, from 1 Dec; no GBP rate exists | The same read | V4's lookup fails with `currency.no-rate`, so V4 is skipped although 10.00 is the lowest price: warning `planning.rate-missing` (`itemNo`, args `item` COIL-1000, `currency` GBP, `date` 2027-01-03, `error` `currency.no-rate`). P-1 is V2 as in MRP30. The same applies to any lookup error: when a publication of an imported rate was missed (the source published after the last stored row and before the order date, currencies X43), `error` is `currency.rate-outdated`. Adding a GBP rate changes the basis |
| MRP35 | MRP30 with both sourcings blocked | The same read | **P-1** purchase without a vendor: quantity 19 (no minimum or multiple on the item), order date 3 Jan (lead 7 from the item parameters), due 10 Jan 2027. Warning `planning.no-sourcing` (args `item` COIL-1000). If these proposals are saved (P3), P-1 is skipped there with `planning.proposal-skipped` (reason `no-vendor`) |
| MRP36 | MRP30 with SO-4 COIL-1000 20 requested 12 Jan 2027, COIL-1000 `batchWindowDays` 3 | The same read | SO-3's P-1 (V2, 30, excess 11) gives SO-4 11. The other 9 joins P-1 (due 10 Jan ≥ 12 − 3): total served 39 → 60, excess 21 |
| MRP37 | MRP23 with COIL-1000 `minimumQuantity` **100** (item parameters at PLANT; no item multiple) | `planning.proposals?itemNo=COIL-1000…` | P-1 V1 serves 59 → minimum max(30, 100) = 100 → V1's multiple 30 → **120**, excess 61; order date 13 Dec, due 20 Dec. Before #600 it was 60: the sourcing's minimum replaced the item's (decision 23) |
| MRP37b | MRP23 with COIL-1000 `minimumQuantity` **20** | The same read | As MRP23: 59 → max(30, 20) = 30 → 59 → multiple 30 → **60**, excess 1. The larger minimum is the sourcing's |
| MRP37c | MRP37 with COIL-1000 `orderMultiple` **25** too | The same read | **120**, as MRP37: the sourcing sets a multiple (30), so the item's 25 is not used. 100 → 120, never 100 or 125 |
| MRP37d | MRP23 with a V1 sourcing of minimum 0 and multiple 0 (G-SOURCING otherwise; V2 still as given), COIL-1000 `minimumQuantity` 70 and `orderMultiple` 25 | The same read | P-1 V1 (on time, as MRP23): 59 → max(0, 70) = 70 → V1 sets no multiple, so the item's 25 → **75**, excess 16 |
| MRP37e | MRP35 (both sourcings blocked) with COIL-1000 `minimumQuantity` 25 and `orderMultiple` 10 | The same read | P-1 without a vendor: 19 → 25 → **30** from the item parameters alone, as before #600; warning `planning.no-sourcing` |
| MRP37f | MRP27 (DOOR `minimumQuantity` 10, `orderMultiple` 5) | The same read | Unchanged by #600: P-1 DOOR **10**. A production proposal uses the item's parameters only |

## 5. Result, determinism, bounds (P1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP40 | MRP10 | Read the header and rows | `asOf` 2026-12-07, `horizonEnd` 2027-03-07, `locationCode` PLANT, `scope` [DOOR 0, BLANK 1, COIL-2000 2], `warnings` [], `basis` a 64-character lowercase hex. Row (2)'s coverage: [{`reserved`, lot BL-90, 1}, {`incoming`, MO-2 line 1, 8 Dec, 2, `late` false}, {`proposed`, P-2, 1}]; `reserved` 1, `stock` 0, `incoming` 2, `proposed` 1, `uncovered` 0 |
| MRP41 | MRP10 | Read twice; post a stock receipt of an item outside the scope (SCREW) and read again; then post a receipt of COIL-2000 and read again | The first two reads are identical and so is the basis. After SCREW the basis and the rows are unchanged, because the read never reads SCREW's states. After the COIL-2000 receipt the basis differs |
| MRP42 | Random histories of receipts, issues, reservations, production, sales and purchase orders, changes, cancels and closes over 6 items with 3-level BOMs | Read the plan on the live kernel, on its replay, and on the PostgreSQL kernel | Identical rows, proposals and basis on all three (property). In every plan: per item, Σ coverage parts + `uncovered` = Σ demand; no lot gives more than its available quantity; no receipt gives more than its outstanding quantity; a proposal's quantity = what it serves + its excess |
| MRP43 | MRP10 | `GET /queries/planning.requirements?itemNo=DOOR&locationCode=PLANT` with no `asOf`, on a host whose `ReadScope.Today` is 7 Dec | `asOf` 2026-12-07 in the header; the same rows as MRP10. The architecture test finds no `DateTime.Now`, `DateTime.UtcNow`, `DateTimeOffset.Now`, `DateTimeOffset.UtcNow`, `Random`, `Guid.NewGuid`, `TimeProvider` or LLM provider interface anywhere in `NewDay.Modules.Planning`, with no exemption |
| MRP44 | MRP10 plus item SHELF (`production`) with a certified BOM that uses only SCREW 4, and SCREW (`purchase`); 20,000 production orders of SHELF and 20,000 sales order lines of SHELF and SCREW (all outside the scope: neither uses or is used by DOOR, BLANK or COIL-2000) | Read MRP10's plan | The same rows. The states read are the same count as without them, and ≤ 4 × (R + I + 1) + 50 |
| MRP45 | — | `planning.requirements` without `itemNo`; with 21 items; with `horizonDays` 0 and 367; a scope of 201 items (a generated BOM tree); an item with 2,001 open component lines | `query.parameter-required` (`itemNo`); `query.parameter-invalid` (`itemNo`, args `max` 20); `query.parameter-invalid` (`horizonDays`, args `min` 1, `max` 366) twice; `planning.scope-too-large` (`itemNo`, args `items` 201, `max` 200); `planning.scope-too-large` (`itemNo`, args `item`, `rows` 2001, `max` 2000) |
| MRP45b | MRP10 | 15 top items whose scopes have 1,500 rows each (none over 2,000; 22,500 in total); `itemNo=NOPE`; `locationCode=NOWHERE` | `planning.scope-too-large` (`itemNo`, args `rows` 22500, `max` 20000); `item.not-found` (`itemNo`, args `item` NOPE); `location.not-found` (`locationCode`). Each refusal's suggestion is in *Errors* |
| MRP45c | MRP10 and seven certified BOMs outside the scope that use BLANK (items PA-1 … PA-7) | `planning.requirements?itemNo=DOOR…` | The read takes 6 where-used entries of BLANK and stops. Warning `planning.partial-scope` (args `item` BLANK, `usedBy` [PA-1 … PA-5], `more` true). The states read do not grow with the seventh parent |
| MRP46 | MRP10 with 250 more sales lines of DOOR | Page with `limit` 100 and `after`; between page 1 and 2, receive a DOOR serial | 254 rows on pages of 100, 100 and 54, each row once, in order. After the receipt, page 2 with page 1's cursor is refused `planning.plan-changed`; a new page 1 works. `after=garbage`: `query.invalid-paging` |
| MRP47 | MRP10; a second company "Teine OÜ" with its own DOOR and SO-1 | Simulate `production.release-order` and `sales.post-shipment`, and (**P3 part**, tested when P3 ships) `planning.save-proposals`, then read; read as Teine OÜ | After the simulations the plan and basis are as before, because simulate writes nothing. Teine OÜ's plan shows only its own rows; Demo OÜ's shows none of Teine OÜ's |

## 6. Cutting (P2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP50 | Master data | `planning.set-cut-pattern` BLANK A, B, C as G-PATTERNS; then DOOR alternative 1; then BLANK C with only BLANK (no STRIP) and with SCREW as a piece; BLANK with width 0 | Three records; the used widths are 2000, 1000 and 1250 and ℓ is 3. DOOR: `planning.pattern-input-invalid` (args `reason` `kind`). Leaving out STRIP is allowed: the used width is 1000 and STRIP counts as width scrap. SCREW: `planning.pattern-output-unknown` (`pieces[1].itemNo`). Width 0: `planning.parameter-invalid` (`pieces[0].width`) |
| MRP51 | G-PLAN, G-PATTERNS | `planning.requirements?itemNo=DOOR…` | Scope DOOR 0, BLANK 1, COIL-2000, COIL-1000, COIL-1250 2; STRIP is not in it. Rows (1) and (2) as MRP10, except that row (2)'s proposed part is P-2 1 (cut from remnant K-23). (3) P-1/1 BLANK 4: P-2 1 (K-23, remnant), P-3 3 (K-21, opened). COIL rows: COIL-1000 MO-2/1 6 reserved K-22; COIL-1000 P-2/1, 8 Dec, 6: stock K-23 6 (`remnant`); COIL-2000 P-3/1, 11 Dec, 6: stock K-21 6 (`opened`). Proposals: **P-1** DOOR 4 as MRP10. **P-2** BLANK B, start 8 Dec, due 9 Dec, cuts K-23 2 batches (6 m, 1 m left, `endPiece` true), quantity 2, excess 0. Area 6.000, BLANK 6.000, scrap 0.000, yield 100.00, scrap 0.00. Material 96.00, operations 6.00, total 102.00, per unit 51.000000. **P-3** BLANK A, start 11 Dec, due 12 Dec, cuts K-21 2 batches (6 m, 27 m left), quantity 4, excess 1; area 12.000; total 198.00; per unit 49.500000. K-25 is never a candidate (1000 < 2000). MO-2/1 is firm demand of COIL-1000 and takes its reserved 6 in phase 1, in lot order; the lot classes order only the cut step's candidates (decision 6) |
| MRP52 | MRP51 with SO-1 DOOR **50** | The same read | P-1 DOOR 44. P-1/1 BLANK 44 at 12 Dec, after P-2's first batch for MO-1/1: remnant K-23 1 batch (43 left); opened K-21 11 batches, 22 blanks (21 left); new K-22 B 8 batches (24 m available) before K-24 C (51.00 < 57.00), 8 blanks (13 left); new K-24 C 8 batches, 8 blanks (5 left); incoming PO-2 (one virtual coil of 30 m) B 5 batches, starting 16 Dec, so late (5 left → 0). **P-2** B: K-23 2 and K-22 8 batches, quantity 10, total 510.00, 51.000000. **P-3** A: K-21 11 batches (0 m left), quantity 22, 1,089.00, 49.500000. **P-4** C: K-24 8 batches, BLANK 8 and STRIP 24 m. Areas: input 30.000, BLANK 24.000, STRIP 6.000, scrap 0.000; yield 80.00. Material 480.00, by-products 48.00, operations 24.00, total 456.00, 57.000000. **P-5** B: PO-2 line 1, 5 batches, start 16 Dec, due 17 Dec, `late`, 262.50, 52.500000; 15 m of PO-2 left. P-1/1's status is `late` |
| MRP53 | MRP51 with SO-1 DOOR **70** | The same read | As MRP52 up to PO-2, which now gives 10 batches (30 m); 15 blanks are left for 11 Dec. No pair is on time: COIL-1000 V1 arrives 14 Dec, COIL-1250 V2 17 Dec, COIL-2000 V1 21 Dec, COIL-1000 V2 28 Dec. The earliest arrival, COIL-1000 V1, wins. **P-6** purchase COIL-1000 V1: 45 m → **60 m**, 16.50, order date 7 Dec, due 14 Dec, `late`; two virtual coils of 30 m. The 15 batches join **P-5** (B; its start 16 Dec ≥ 14 Dec and due 17 Dec ≥ 9 Dec): cuts PO-2/1 10 batches and P-6 15 batches (10 from coil 1, 5 from coil 2). Quantity 25, total 1,312.50, 52.500000; 15 m of P-6 left. COIL-1000 P-5/1, 16 Dec, 75 m: incoming PO-2 30, proposed P-6 45 |
| MRP54 | Master data, G-PATTERNS, G-SOURCING, no stock or orders; SO-5 BLANK 10 requested **11 Jan 2027** | `planning.requirements?itemNo=BLANK…` | Every pair is on time by 10 Jan 2027. Per BLANK: COIL-1000 V2 (15.00 × 3 + 3.00) = 48.000000; COIL-2000 V1 51.000000; COIL-1000 V1 52.500000; COIL-1250 V2 (57.00 − 6.00 + 3.00) = 54.000000. **P-1** purchase COIL-1000 V2, 30 m × 16.20 USD, order date 20 Dec, due 10 Jan 2027. **P-2** BLANK B from P-1, 10 batches, start 10 Jan, due 11 Jan 2027, 480.00, 48.000000 |
| MRP55 | MRP54 with SO-5 requested **28 Dec** | The same read | COIL-1000 V2 arrives 28 Dec > 27 Dec, so it is not on time. Of the others, COIL-2000 V1 is cheapest (51.000000). **P-1** COIL-2000 V1: 15 m → **60 m** × 33.00, order date 13 Dec, due 27 Dec. **P-2** BLANK A, 5 batches from P-1, start 27 Dec, due 28 Dec; quantity 10; 45 m of P-1 left |
| MRP55b | MRP55 with COIL-2000 `minimumQuantity` **90** (item parameters at PLANT) | The same read | The cut step's purchased material takes both minimums (decision 23). **P-1** COIL-2000 V1: 15 m → one coil 60 m → max(60, 90) = 90 → V1's multiple 60 → **120 m** × 33.00, order date 13 Dec, due 27 Dec; two virtual coils of 60 m. **P-2** as MRP55 (BLANK A, 5 batches from P-1's first coil); 105 m of P-1 left |
| MRP56 | Master data, G-PATTERNS, COIL-1000 lots K-22 (30 m, new) and K-23 (7 m, remnant) only; item **BLANK-S** (PCS, lot, specific; BOM alternative S1: COIL-1000 2.1 m → BLANK-S 1, CUT 0.1 h; pattern S1 BLANK-S 1000 × 1; lead 1); SO-6 BLANK 2 and SO-7 BLANK-S 1, both requested 14 Dec | `planning.requirements?itemNo=BLANK,BLANK-S…` | Both at level 0. BLANK goes first (longest ℓ 3.0 > 2.1). **P-1** BLANK B: K-23 2 batches (1 m left, `endPiece` true, below 2.1). **P-2** BLANK-S S1: K-22 1 batch (2.1 m, 27.9 m left), 33.60 + 3.00 = 36.60. Because BLANK is planned first, K-23 serves the item with the longer piece. Had BLANK-S gone first, it would have cut K-23 (cheapest class, remnant), leaving 4.9 m, enough for only one of BLANK's two batches, so BLANK would also have cut new coil K-22 |
| MRP57 | MRP56 with a third lot K-26 COIL-1000 5 m (remnant) and SO-7 removed | The same read | Both remnants are class 1 and cost 51.000000 per BLANK. The shorter available length comes first, so K-26 (5 m) gives 1 batch (2 m left) and K-23 the other. **P-1** BLANK B cuts K-26 1 and K-23 1, in candidate order. With K-26 also 7 m, cost and length tie, so the coil key decides: K-23 first, and its 2 batches (6 m) cover both blanks; K-26 is not cut |
| MRP58 | MRP51 with `lot.correct-attributes` K-23 width 1010 | The same read | P-2's cut K-23: input 1.010 × 6 = 6.060 m², BLANK 6.000, width scrap 0.060; yield 99.01, scrap 0.99. K-23 is still a remnant (7 < 10) |
| MRP59 | MRP51 with pattern B blocked | The same read | B is not an alternative. Remnant K-23 has no fitting pattern; MO-1/1's 1 comes from opened K-21 A. **P-2** BLANK A, start 8 Dec: K-21 1 batch, quantity 2, excess 1. P-1/1 takes the excess (1); the other 3 join P-2 (2 more batches): K-21 3 batches, 6, excess 1 |
| MRP60 | MRP51 | `planning.proposals` page with `limit` 2, then `after` | P-1, P-2; then P-3. The cursor carries the basis as in MRP46 |
| MRP61 | Random lots (widths, lengths, remnants), patterns of 1–3 pieces, demands and sourcing | Read the plan | Property: every cut fits: width ≥ used width; Σ batches × ℓ per coil ≤ available; whole batches; no batch spans two coils. With `planning.cut-candidate-order` unbound, every candidate taken has no fitting candidate of a lower class rank left with length for a batch. The replayed and PostgreSQL kernels give the same plan |
| MRP63 | **G-MIX**: items COIL-2000 and COIL-1000 as in G-DOOR; BLANK (1000 mm, ℓ 3) and **BLANK-9** (900 mm × 3 m, PCS, FIFO, lead 1), both `production`. BLANK's only alternative **M**: co-product, COIL-2000 3 m → BLANK 1 + BLANK-9 1, CUT 0.1 h; pattern M: BLANK 1000 × 1, BLANK-9 900 × 1 (used width 1900). BLANK-9's only alternative **N**: COIL-1000 3 m → BLANK-9 1, CUT 0.1 h; pattern N: BLANK-9 900 × 1. Lots **K-31** COIL-2000 2000 × 30 m × 32.00 (new) and **K-32** COIL-1000 1000 × 30 m × 16.00 (new). Released sales orders: BLANK 4 requested 14 Dec, BLANK-9 3 requested 15 Dec | `planning.requirements?itemNo=BLANK,BLANK-9&locationCode=PLANT` | Level 0: BLANK, BLANK-9 (equal ℓ, so by item number: BLANK first). **P-1** BLANK M: K-31 4 batches (12 m, 18 m left), start 13 Dec, due 14 Dec, quantity 4, excess 0. Material 384.00, operations 12.00, total 396.00, per BLANK **99.000000** (ranking uses only the planned item). Areas: input 24.000, BLANK 12.000, other pieces 10.800, scrap 1.200; yield 50.00, scrap 5.00. P-1 makes **4 BLANK-9 pieces**, planned supply of BLANK-9 from 14 Dec. BLANK-9's row (15 Dec, 3) is covered by `proposed` P-1 3 (phase 2 step 1); no BLANK-9 proposal. P-1 shows `excessPieces` [BLANK-9 1] (decision 10) |
| MRP64 | MRP63 with BLANK-9 **6** | The same read | BLANK-9 takes P-1's 4 pieces (P-1's `excessPieces` []). The other 2: **P-2** BLANK-9 N: K-32 2 batches (6 m, 24 m left), start 14 Dec, due 15 Dec, quantity 2. Material 96.00, operations 6.00, total 102.00, per unit 51.000000. Areas: input 6.000, BLANK-9 5.400, scrap 0.600; yield 90.00, scrap 10.00. With BLANK-9 requested **13 Dec** instead, P-1's pieces (due 14 Dec) are too late for it, so P-2 covers all 6 (6 batches) and P-1 shows `excessPieces` [BLANK-9 4] |
| MRP65 | MRP52 with a released sales order SO-8 of **STRIP** 10 m requested 20 Dec and `itemNo=DOOR,STRIP` | The same read | P-4 still makes STRIP 24 m, but STRIP's row has no part from P-4: a by-product is never supply (decision 10). SO-8/1 is covered by STRIP's own stock and receipts or its own proposal, as for any item. The same holds for an output of a proposal's `returned` line and for pieces of an item outside the scope |
| MRP66 | MRP51 and a certified BLANK BOM V2 from **11 Dec** whose alternative B uses COIL-1250 3 m; then also BLANK `batchWindowDays` 0 | The same read | Pattern B (input COIL-1000) does not match V2. **As given:** the result is MRP51's, with no warning. P-2 BLANK B starts 8 Dec (V1). P-1/1's batch from K-23 joins P-2 (due 9 Dec ≥ 12 − 3), and a joined proposal keeps its start, so it is checked on 8 Dec and matches. P-3 is alternative A, which V2 does not change. **With `batchWindowDays` 0:** (2) MO-1/1's proposed 1: **P-2** BLANK B, start 8 Dec, due 9 Dec, K-23 1 batch (3 m, 4 m left), quantity 1, excess 0; area 3.000, yield 100.00; material 48.00, operations 3.00, total 51.00, 51.000000. (3) P-1/1 BLANK 4 (12 Dec) cannot join P-2 (9 Dec < 12). K-23's B batch would start a new proposal on 11 Dec, where V2 applies, so K-23 is passed over, and the read warns `planning.pattern-mismatch` once (args `item` BLANK, `alternative` B, `version` 2). Next candidate, opened K-21 on A: **P-3** BLANK A, start 11 Dec, due 12 Dec, K-21 2 batches (6 m, 27 m left), quantity 4, excess 0, total 198.00, 49.500000; P-1/1: proposed P-3 4, `proposed`. COIL rows: COIL-1000 P-2/1 3 m (8 Dec) from K-23; COIL-2000 P-3/1 6 m (11 Dec) from K-21. K-23 keeps 4 m and is no end piece (4 ≥ 3). Saving a proposal BLANK B starting 11 Dec is refused `planning.pattern-mismatch` (`proposals[i].bomAlternative`, args `version` 2) |
| MRP62 | MRP51 | Contracts | `planning.set-cut-pattern` is in REST, MCP and UI metadata with en/et labels; the cut members of the proposal rows are labelled |

## 7. Proposal sets (P3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP70 | MRP51 | An agent reads `planning.proposals?itemNo=DOOR&locationCode=PLANT&asOf=2026-12-07` (every page), then runs `planning.save-proposals` with `setId` S1, PLANT, `asOf` 7 Dec, `scope` {`itemNo` [DOOR], `horizonDays` 90}, and the `proposals` and `basis` the read returned; simulate first | The simulation returns the same event as execute and writes nothing. Execute: **PLN-1**, `planning.proposals-saved` in `planning-proposal-set/{company}:S1`, status `saved`, the basis of MRP51, `acceptanceVersion` 0, and P-1, P-2, P-3 with the same figures the read showed. The plan is unchanged: a set is not supply. The web's *Save proposals* sends the same command (MRP83) |
| MRP71 | MRP51 | An agent saves its own plan: P-1 DOOR 4 (as MRP51) and P-2 BLANK A with cut K-21 3 batches, start 8 Dec, due 9 Dec | PLN-1. P-2's computed quantity is 6. Cut K-21 3 batches: 9 m, 24 m left; area 18.000, yield 100.00; material 288.00, operations 9.00, total 297.00, 49.500000 |
| MRP72 | MRP51 | `planning.save-proposals` with, one at a time: (a) a cut K-23 on alternative A; (b) K-25 on A; (c) K-23 3 batches on B; (d) two cuts on K-22, B, 6 and 3 batches; (e) 1.5 batches; (f) alternative D; (g) P-1 and P-2 as MRP51 plus a purchase P-7 of COIL-1000 30 without a vendor and a cut P-8 on B drawing only on P-7; (h) a cut on B whose `purchaseProposal` is a COIL-2000 purchase; (i) due before start; (j) 250 production proposals; (k) `setId` S1 again with another command id; (l) an empty `proposals`; (m) only the vendorless P-7 | (a) `planning.cut-lot-wrong-item` (`proposals[1].cuts[0].lot`, args `lot` K-23, `item` COIL-1000, `expected` COIL-2000). (b) `planning.cut-too-narrow` (args `width` 1000, `usedWidth` 2000). (c) `planning.cut-over-length` (args `lot` K-23, `available` 7, `needed` 9). (d) `planning.cut-over-length` on `cuts[1].batches` (args `lot` K-22, `available` 24, `needed` 27). (e) `planning.quantity-invalid`. (f) `planning.pattern-not-found`. (g) Saved with P-1 and P-2 only; warnings `planning.proposal-skipped` (`proposals[2]`, args `id` P-7, `reason` `no-vendor`) and (`proposals[3]`, args `id` P-8, `reason` `depends-on-skipped`). (h) `planning.cut-source-invalid`. (i) `planning.date-invalid`. (j) `planning.proposal-set-too-large` (args `followUps` 250, `max` 249). (k) `planning.set-exists`. (l) `planning.proposals-required`. (m) `planning.proposals-required` (nothing left after skipping). Simulate gives each refusal and warning identically |
| MRP73 | MRP70 (PLN-1, S1) | A person runs `planning.accept-proposals` S1 (all proposals): simulate, then execute | One plan: the root and three follow-ups added by `AcceptanceReactor`. Root events: `planning.proposals-accepted` (status `accepted`) and `planning.acceptance-recorded` (S1, PLN-1) in `planning-acceptance/{company}:PLANT`, version 1. Follow-ups, in proposal id order, with ids `DerivedIds.For(tenant, "planning-accept", company, S1, "production", P-k)`: (1) `production.create-order` DOOR, PLANT, alternative 1, quantity 4, start 12 Dec, due 14 Dec, `sourceRef` PLN-1/P-1; (2) BLANK, alternative B, **batches 2, quantity 0**, start 8 Dec, due 9 Dec, `plannedLots` [line 1, K-23, 6], `sourceRef` PLN-1/P-2; (3) BLANK, alternative A, batches 2, quantity 0, start 11 Dec, due 12 Dec, `plannedLots` [line 1, K-21, 6], PLN-1/P-3. The simulation shows all four with their effects; execute commits them together: draft orders **MO-3, MO-4, MO-5**. `planning.proposals-accepted` lists the three follow-up ids. Once `planning.accepted-orders` has applied the plan, the set record lists MO-3, MO-4 and MO-5 as created orders, keyed by those ids; before that, *Being recorded*. Rebuilding the read model gives the same rows. Executing again is the kernel's duplicate of the root: nothing new |
| MRP73b | MRP73, with item BLANK blocked after the save, so the BLANK follow-ups are refused | Execute the acceptance | The whole plan is refused with the first refused follow-up's error, `item.blocked` on P-2's `production.create-order`. The result's `Steps` count from 0 with the root at 0, so it is `Steps[2]` (the third step); `PlanRunner` stops there and P-3's step never runs. So: no order, the set is still `saved`, the acceptance stream is unchanged |
| MRP73c | MRP54's plan saved as S1 (purchase P-1 COIL-1000 V2, cut P-2 from it) | A person accepts S1 | Follow-ups: (1) `production.create-order` for P-2 (id with `"production"`, P-2); (2) one `purchase.create-order` for the group (V2, USD, 20 Dec), id `DerivedIds.For(tenant, "planning-accept", company, S1, "purchase", V2's id, USD, 2026-12-20)`: line COIL-1000 30, 16.20, expected 10 Jan 2027, `sourceRef` PLN-1. With a second purchase proposal for V1 and one for V2 on 20 Dec, the groups are ordered by vendor name: "SUPPLIER INC" (V2) before "TARNIJA OÜ" (V1) |
| MRP74 | MRP70 | (a) an agent runs `planning.accept-proposals` S1; (b) a person accepts [P-1, P-3] only; (c) then accepts again; (d) discards it with reason "re-plan"; (e) a set S2 with purchase P-6 and cut P-5 drawing on it, accepting [P-5] alone | (a) `planning.accept-needs-person` (rule `person-required`); the set is unchanged. (b) Status `accepted`, with P-1 and P-3 accepted and P-2 `declined`; the follow-ups are the create orders of P-1 and P-3 only. (c) `planning.set-not-open` (args `status` accepted). (d) On a `saved` set: `planning.proposals-discarded`; on the accepted one: `planning.set-not-open`. (e) `planning.proposal-depends` (args `needs` P-6) |
| MRP74b | MRP51. Sets **S1** and **S2** are saved from the same plan, both with `acceptanceVersion` 0 | A person accepts S1, then S2; then saves S3 from the new plan and accepts it | S1: accepted; the acceptance stream of PLANT is at version 1. S2: refused **`planning.proposals-superseded`** (`setId`, args `savedAt` 0, `current` 1); S2 stays `saved` and can be discarded. S3 (`acceptanceVersion` 1) is accepted; the stream is at version 2. A set saved at another location is not affected |
| MRP75 | MRP73 | `planning.requirements?itemNo=DOOR…` | No proposals. SO-1/1: stock 2, MO-1 4, MO-3 4 (14 Dec): `covered`. BLANK MO-1/1: reserved 1, MO-2 2, MO-4 1. BLANK MO-3/1 (12 Dec, 4): MO-4 1, MO-5 3 (MO-5 excess 1). COIL-1000 MO-4/1 6: stock K-23 6, `plannedLot`. COIL-2000 MO-5/1 6: stock K-21 6, `plannedLot`. A new basis |
| MRP76 | MRP73 | `production.release-order` MO-4; separately, after issuing 4 m of K-23 first; separately, `production.change-order` MO-4 to batches 1; then to alternative A | Release: reservation of line 1, lot K-23 6. After the issue (K-23 3 m): K-23 3 and 3 without a lot (taken from K-22 in lot order). Change to batches 1: line 1's expected quantity is 3, so its planned lots are trimmed from the last one backwards to [K-23 3]. Change to alternative A: line 1's item is COIL-2000, so its planned lots are dropped. The change scenarios of manufacturing M2 hold |
| MRP77 | MRP70, then a receipt of COIL-1000 | Read the `planning-proposal-set` S1 record | Warning `planning.proposals-stale` (the recomputed basis differs). It is a warning only: accepting still works, because no set was accepted since S1 was saved |
| MRP78 | MRP73 | `production.cancel-order` MO-3 (reason "customer changed date"), then the plan | P-1 DOOR 4 is proposed again. BLANK is covered by MO-4 and MO-5, so it gets no new proposal |
| MRP79 | MRP51; the admin saves a schedule at 06:00 daily with step `planning.save-proposals` {`locationCode` PLANT, `scope` {`itemNo` [DOOR], `horizonDays` 90}} and no `setId` | Runs on 7 and 8 Dec | `PlanningProposalsInput` reads `planning.proposals` with `asOf` the occurrence's local date and fills `asOf`, `proposals` and `basis`. Each run saves a new set (PLN-1, PLN-2), keyed by its command id, as the saver with the saver's scopes; outcome `Succeeded`. Neither accepts anything |
| MRP79b | MRP79, then MRP73's acceptance of PLN-1 (so the plan has no proposals) | The run on 9 Dec | The input returns `ScheduledInputResult.Nothing` with reason `planning.nothing-to-save` (`scope`). The occurrence is recorded with outcome **`Skipped`** and that reason: no set is saved, no `PLN` number is drawn, and the schedule's `lastOutcome` is `Skipped` (*Skipped* / *Vahele jäetud*), not `Refused`. The run of 10 Dec runs normally. An input that returns no command, no errors and no reason is still refused `schedule.invalid-arguments`, as today |
## 8. Web, MCP, contracts (P1–P3)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP80 | The shipped distribution | `GET /views` | Entries 36, 37, 38 and 90 of the table, with their en/et titles, `create: false` where stated, and `scope` `planning.setup` on 90. RN61 holds. No other navOrder changes |
| MRP81 | MRP10, the admin | Open *Material requirements* with no filters; then fill in DOOR and PLANT; then pick DOOR and BLANK in the item picker | *Fill in Item to see this.* and no request is sent. Then MRP10's rows; the columns are the row members (status shown as en/et options); a row opens the item; `asOf` shows 07.12.2026. With two items the request carries `itemNo=DOOR,BLANK` as one parameter |
| MRP82 | MRP51 | Open *Planned orders* with DOOR/PLANT; *Save proposals*; simulate; execute | The form is prefilled with PLANT, `asOf` 7 Dec, `scope` {[DOOR], 90}, and the `proposals` and `basis` of `planning.proposals` (every page), so the saved set is MRP70's; the simulation shows PLN-1's preview number and the proposals; execute opens the set record |
| MRP83 | MRP82; the admin and an agent token with `planning.propose` only | The set record | The admin sees *Accept* and *Discard*. *Accept* is a plain record action: its form (`proposalIds` all) simulates, showing the root and MRP73's three follow-ups with their order number previews; *Execute* commits them together. Both actions are hidden once the set is not `saved` The agent's `/me/commands` lacks `planning.accept-proposals`, so no *Accept* |
| MRP84 | The shipped distribution | Generate contracts; the architecture tests | Commands `planning.set-item-parameters`, `planning.set-sourcing` (P1), `planning.set-cut-pattern` (P2), `planning.save-proposals`, `planning.accept-proposals`, `planning.discard-proposals` (P3). Events `planning.proposals-saved`, `-accepted`, `-discarded` and `planning.acceptance-recorded`. Queries `planning.requirements`, `planning.proposals`, `planning.item-parameter-list`, `planning.sourcing-list`, `planning.cut-pattern-list`, `planning.proposal-set-list`; the record `planning-proposal-set`. `production.create-order` gains `plannedLots`, `sourceRef`; `purchase.create-order` gains `sourceRef`. Each has en and et labels on every member; the tool schemas are provider-safe (no `oneOf`/`anyOf`). No other module references Planning; Planning names no country code, authority or format |
| MRP85 | — | Every new error code (the table below) | English and Estonian texts; every suggestion has a next step in both |
| MRP86 | MCP | List the tools; read the module skill | `planning_requirements`, `planning_proposals`, the set list and record, and the setup lists are read tools; `planning_accept_proposals`' description says only a person may run it; `Planning/skill.md` describes read, improve, simulate, save, and never accept |
| MRP87 | Mock server | `npm run dev:mock` | Serves the four entries with MRP51's rows and proposals and a set PLN-1 whose acceptance simulation shows MRP73's follow-ups, for the e2e test and the screenshot run |
| MRP88 | e2e on the real host | G-PLAN and G-PATTERNS; the admin opens *Planned orders*, saves, opens PLN-1, accepts | Three draft production orders exist; *Material requirements* shows no proposals |
| MRP89 | The accountant (Bookkeeping) | Open the sidebar | *Material requirements*, *Planned orders* and *Planning proposals* are listed (reads); *Planning setup* is hidden (U48); no *Accept* (`planning.accept-proposals` not granted) |

## Errors

Every code has a field and a suggested next command. The query's refusals have the query parameter as field.

| Code | Field | Rule | Suggestion |
| --- | --- | --- | --- |
| `planning.parameter-invalid` | the field | `min`/`max` | correct the value and run the same `planning.set-*` command again |
| `planning.nominal-needs-length-item` | `nominalLength` / `nominalWidth` / `remnantLength` | length item with that attribute | `item.update` |
| `planning.sourcing-version-past` | `validFrom` | a later `validFrom` (`lastValidFrom`) | `planning.set-sourcing` with `validFrom` after `lastValidFrom` |
| `planning.pattern-input-invalid` | `alternative` | one length input with width (`reason`) | `bom.save-version` |
| `planning.bom-alternative-unknown` | `alternative` | the item has a BOM with this alternative (`item`, `alternative`; PE32) | `bom.save-version`, or an existing alternative |
| `planning.pattern-output-unknown` | `pieces[i].itemNo` / `itemNo` | a piece is an output | `bom.save-version` with that output, or remove the piece |
| `planning.pattern-mismatch` | `proposals[i].bomAlternative` | the pattern matches the BOM version valid on `startDate` (`version`) | `planning.set-cut-pattern`, or another `startDate` |
| `planning.cycle-in-scope` | `itemNo` | no cycle in the scope's graph (`items`) | `bom.save-version` to break the loop, or plan another item |
| `planning.scope-too-large` | `itemNo` | ≤ 200 items, ≤ 2,000 rows per item, ≤ 20,000 rows (`items` / `item`, `rows`, `max`) | `planning.requirements` with fewer items in `itemNo` |
| `item.not-found` | `itemNo` | the item exists (`item`) | `item.list` |
| `location.not-found` | `locationCode` | the location exists | `location.list` |
| `planning.plan-changed` | `after` | same basis across pages | `planning.requirements` without `after` (page 1 again) |
| `planning.set-id-invalid` | `setId` | ≤ 50 characters of `[A-Za-z0-9._-]` (`max`) | `planning.save-proposals` with a shorter id, or without `setId` |
| `planning.set-exists` | `setId` | new set | `planning.save-proposals` without `setId` |
| `planning.proposals-required` | `proposals` | at least one stored proposal | `planning.proposals`, then save what it returns |
| `planning.proposal-duplicate-id` | `proposals[i].id` | unique id | `planning.save-proposals` with unique ids |
| `planning.proposal-set-too-large` | `proposals` | ≤ 249 follow-ups (`followUps`, `max`) | split into two `planning.save-proposals` |
| `planning.quantity-invalid` | the field | > 0; whole batches | `planning.save-proposals` with a positive, whole value |
| `planning.date-invalid` | `proposals[i].dueDate` | due ≥ start / order date | `planning.save-proposals` with a later `dueDate` |
| `planning.pattern-not-found` | `proposals[i].bomAlternative` | an active pattern | `planning.set-cut-pattern` |
| `planning.cut-lot-not-found` | `…cuts[j].lot` | a lot with stock here | `stock.lots` |
| `planning.cut-lot-wrong-item` | `…cuts[j].lot` | the pattern's input item (`lot`, `item`, `expected`) | `stock.lots` of `expected` |
| `planning.cut-too-narrow` | `…cuts[j].lot` | width ≥ used width (`width`, `usedWidth`) | `stock.lots`, or another alternative |
| `planning.cut-over-length` | `…cuts[j].batches` | Σ batches × ℓ ≤ available (`lot`, `available`, `needed`) | fewer batches, or a cut on another lot |
| `planning.cut-source-invalid` | `…cuts[j]` | same item, within outstanding (`available`, `needed`) | `planning.proposals` for the receipts and purchases |
| `planning.amount-out-of-range` | `itemNo` | the plan's amounts fit `decimal` (`item`; planning-extensions) | correct the item's data, or plan fewer items |
| `planning.scope-required` | `scope` | `scope` with every `basis` (planning-extensions) | `planning.save-proposals` with the read's `scope`, or without `basis` |
| `planning.source-invalid` | `source` | 1–50 characters of `[A-Za-z0-9._-]` (`max`) | a valid `source` |
| `planning.external-ref-invalid` | `externalRef` | ≤ 100 printable characters (`max`) | a shorter `externalRef` |
| `planning.accept-needs-person` | `setId` | `person-required` | ask a person to run `planning.accept-proposals` |
| `planning.set-not-found` | `setId` | exists | `planning.proposal-set-list` |
| `planning.set-not-open` | `setId` | status `saved` (`status`) | `planning.requirements` |
| `planning.proposals-superseded` | `setId` | no acceptance at the location since the save (`savedAt`, `current`) | `planning.discard-proposals`, then `planning.save-proposals` from a new read |
| `planning.proposal-not-found` | `proposalIds[i]` | in the set | `planning-proposal-set` record |
| `planning.proposal-depends` | `proposalIds` | accept what a cut draws on (`needs`) | `planning.accept-proposals` including `needs` |
| `production.planned-lot-invalid` | `plannedLots[i].lot` | the line's item, stock here, ≤ expected | `stock.lots` |

Warnings on the plan's result (not refusals): `planning.partial-scope` (`item`, `usedBy`, `more`),
`planning.replenishment-none` (`item`), `planning.no-sourcing` (`item`), `planning.sourcing-declined` (`item`, `provider`; planning-extensions), `planning.cut-sourcing-declined` (field `itemNo`; `item` = the material, `provider`, `cutItem`; planning-extensions X3, PXE37), `planning.rate-missing` (field `itemNo`; `currency`,
`date`, `error`, `item`; one per currency and date), `planning.pattern-mismatch` (`item`, `alternative`, `version`), `planning.no-bom-version` (`item`, `date`), `planning.nominal-width-missing` (field `itemNo`; `item`; PE32), `planning.cut-chain-unsupported` (field `itemNo`; `item`, `material`; PE32(n)). Warning of `planning.save-proposals`:
`planning.proposal-skipped` (`id`, `reason`). Skip reason of `PlanningProposalsInput`: `planning.nothing-to-save`
(`scope`; next step: none needed, the next occurrence plans again). Warnings on the set record: `planning.proposals-stale`, `planning.stale-check-failed` (`code`, `slot`, `provider`), and for a set without a basis the save validator's own codes (planning-extensions).
## Labels (en / et)

| Member | en | et |
| --- | --- | --- |
| Section entries | Material requirements / Planned orders / Planning proposals / Planning setup | Materjalivajadus / Planeeritud tellimused / Planeerimise ettepanekud / Planeerimise seadistus |
| `asOf` / `horizonDays` / `horizonEnd` / `level` | Planning date / Horizon (days) / Horizon end / BOM level | Planeerimise kuupäev / Horisont (päeva) / Horisondi lõpp / Koosluse tase |
| `kind`: `production-component` / `sales-line` / `planned-component` / `safety-stock` | Production component / Sales order line / Planned component / Safety stock | Tootmise komponent / Müügitellimuse rida / Planeeritud komponent / Kindlustusvaru |
| `document` / `date` / `pastDue` / `quantity` | Document / Needed on / Past due / Quantity | Dokument / Vajalik kuupäeval / Tähtaeg möödas / Kogus |
| `reserved` / `stock` / `incoming` / `proposed` / `uncovered` | Reserved / From stock / Incoming / Proposed / Uncovered | Reserveeritud / Laost / Saabuv / Ettepanekuga / Katmata |
| `status`: `covered` / `late` / `proposed` / `uncovered` | Covered / Late / Proposed / Uncovered | Kaetud / Hilineb / Ettepanekuga / Katmata |
| `class`: `remnant` / `opened` / `new` / `incoming` / `purchase` | Remnant / Opened coil / New coil / Incoming / Planned supply | Jääk / Avatud rull / Uus rull / Saabuv / Planeeritud varu |
| `plannedLot` / `endPiece` / `late` | Planned lot / End piece / Late | Plaanitud partii / Otstükk / Hilineb |
| `id` / `kind` (proposal): `production` / `purchase` | Proposal / Production / Purchase | Ettepanek / Tootmine / Ost |
| `alternative` / `batches` / `excess` / `pegging` | BOM alternative / Batches / Excess / For demand | Koosluse alternatiiv / Partiide arv / Ülejääk / Vajaduse jaoks |
| `startDate` / `orderDate` / `dueDate` | Start date / Order date / Due date | Alguskuupäev / Tellimuse kuupäev / Tähtaeg |
| `cuts` / `source` / `lengthUsed` / `lengthLeft` | Cuts / Source / Length used / Length left | Lõiked / Allikas / Kasutatud pikkus / Järelejäänud pikkus |
| `inputArea` / `itemArea` / `otherArea` / `scrapArea` / `yieldPercent` / `scrapPercent` | Input area (m²) / Item area (m²) / Other outputs (m²) / Width scrap (m²) / Yield % / Scrap % | Sisendi pindala (m²) / Toote pindala (m²) / Muud väljundid (m²) / Servajääk (m²) / Väljatulek % / Jääk % |
| `materialCost` / `byProductValue` / `operationCost` / `totalCost` / `costPerUnit` | Material / By-products / Operations / Total cost / Cost per unit | Materjal / Kõrvalsaadused / Operatsioonid / Kogukulu / Ühiku kulu |
| `replenishment`: `purchase` / `production` / `none` | Replenishment: Purchase / Production / None | Täiendamine: Ost / Tootmine / Puudub |
| `leadTimeDays` / `safetyStock` / `minimumQuantity` / `orderMultiple` / `batchWindowDays` | Lead time (days) / Safety stock / Minimum quantity / Order multiple / Batching window (days) | Tarneaeg (päeva) / Kindlustusvaru / Minimaalne kogus / Tellimuse kordsus / Koondamise aken (päeva) |
| `nominalLength` / `nominalWidth` / `remnantLength` | Nominal length / Nominal width (mm) / Remnant below length | Nominaalpikkus / Nominaallaius (mm) / Jääk alla pikkuse |
| `pieces` / `width` / `count` / `usedWidth` / `pieceLength` | Pieces / Width (mm) / Pieces across / Used width (mm) / Piece length | Tükid / Laius (mm) / Tükke laiuses / Kasutatud laius (mm) / Tüki pikkus |
| `setId` / `no` / `status`: `saved` / `accepted` / `discarded` / `declined` | Set / Number / Saved / Accepted / Discarded / Declined | Komplekt / Number / Salvestatud / Kinnitatud / Loobutud / Tagasi lükatud |
| `scope` / `basis` / `note` / `sourceRef` / `plannedLots` | Plan scope / Plan basis / Note / Source / Planned lots | Plaani ulatus / Plaani alus / Märkus / Allikas / Plaanitud partiid |
| `excessPieces` / `acceptanceVersion` / created orders / not yet in the read model | Excess pieces / Acceptances at save / Created orders / Being recorded | Üleliigsed tükid / Kinnitusi salvestamisel / Loodud tellimused / Salvestamisel |
| Warnings: skipped / superseded / stale | Proposal skipped / Superseded by a later acceptance / The plan has changed since the save | Ettepanek jäeti välja / Hilisem kinnitus on selle asendanud / Plaan on pärast salvestamist muutunud |
| `reason`: `no-vendor` / `depends-on-skipped` | No vendor / Depends on a skipped proposal | Tarnija puudub / Sõltub väljajäetud ettepanekust |
| Commands | Set planning parameters / Set sourcing / Set cutting pattern / Save proposals / Accept proposals / Discard proposals | Määra planeerimise parameetrid / Määra hankeallikas / Määra lõikemuster / Salvesta ettepanekud / Kinnita ettepanekud / Loobu ettepanekutest |
| Record actions | Accept / Discard | Kinnita / Loobu |

## Invariants (property-tested)

- **Same state, same plan.** Equal basis gives identical rows, proposals and ids. Replay and both kernels give the
  same plan (MRP42, MRP61).
- **Conservation.** Per demand, coverage + uncovered = quantity. No lot, serial or receipt is given out beyond its
  available or outstanding quantity. A proposal's quantity is what it serves plus its excess (MRP42).
- **Cut feasibility.** Every cut (built-in or saved) fits its lot by width and length, uses whole batches and never
  spans two coils (MRP61, MRP72).
- **Priority.** No cut takes a candidate while a fitting candidate of a lower class rank still has a batch's length
  (MRP61). Firm demand is covered before planned demand (MRP24).
- **No writes.** A read writes nothing. A saved set changes no plan. Only an acceptance creates orders, and only
  through `production.create-order` and `purchase.create-order` (MRP47, MRP70, MRP73).
- **Supersession.** Of the sets saved at a location with the same `acceptanceVersion`, at most one is ever accepted (MRP74b).
- **Pieces.** A cut proposal's pieces of another scope item are taken at most once, only by that item's rows due on or after the proposal's due date; the rest are its excess pieces. No other planned output is ever supply (MRP63–MRP65).
- **O(scope).** A plan reads the same states whatever lies outside its scope (MRP44).

## Not in this spec

- Capacity planning, finite scheduling, the planning board, rescheduling messages and propagating lateness up or down
  the BOM (decision 18).
- A company-wide run with progress, and net-change planning (open question 1).
- Transfers between locations and multi-location planning (decision 13).
- Working-day lead times on the company calendar (decision 12).
- Choosing between BOM alternatives of items that are not cut items. Those use their default alternative.
- Sales-order reservations (orders open question 6), forecasts and demand plans, and FEFO and lot status (deferred in
  manufacturing).
- Two-dimensional nesting: patterns are fixed across the width, and only the length is planned.
- Slitting chains (P2, erratum PE32(n)): a cut item whose material is itself a cut item gets no supply of that material
  from the cut step. The part stays uncovered with `planning.cut-chain-unsupported`. Planning chains is later.
- Subcontract operations as lead time or as proposals (M4's proposals stay where they are).
- Purchase price lists in Purchasing. Sourcing is Planning's own record, and `purchase.create-order` does not default
  prices from it.

## Open questions (with the author's recommendation)

1. **Company-wide MRP.** The design doc's "large simulations … show progress" points to a run over every planned
   item. Recommendation: a follow-up that walks every item with planning parameters in level order. It would page
   through the `planning-item` index, keep one stored run per night as a proposal set, and report progress through
   the scheduler's run history. It should be decided when a pilot has more than 200 planned items.
2. **Overhead and setup in planning cost.** Ranking uses material, by-products and run cost (decision 19).
   Recommendation: keep it so until a pilot shows that setup or overhead changes which alternative wins.
3. **Working-day lead times.** Recommendation: add them when the first manufacturer pilot names its calendar; the
   date arithmetic is in one function.
4. **An optimiser for agents.** The core needs none. If an agent runtime wants one, OR-Tools (Apache-2.0) or HiGHS
   (MIT) are within the allowed licences, outside the core. Recommendation: nothing for now; the agent proposes, and
   `planning.save-proposals` checks.

## C1: change proposals for draft orders (#610)

**Goal.** #600 found that a weekly MRP run makes a new order for every week that brings new demand, because the
batching window only joins proposals of one read (decision 24 as #600 wrote it). C1 lets a requirement join an
existing **draft** order of the item instead: the plan proposes to raise the order's quantity, and accepting it runs
`production.change-order` or `purchase.change-order`. Nothing here posts, values stock or touches the ledger: a draft
order is not a posting, and its change is versioned (design rule 4).

### C1 decisions

The orchestrator decided these under the delegation (5 Nov); each is logged on #194 with this spec's PR.

- **C1-1. A change proposal is a production or purchase proposal with `changesOrder` set.** No new `ProposalKind`:
  the kind still says which module's order it is. Its members `changesOrder` (the order number), `changesLine` (the
  purchase order line; null for production), `orderVersion` (production: the version of the order's state the plan read, as in the basis; purchase:
  `PurchaseOrderState.Version`, the counter `purchase.change-order`'s `expectedVersion` compares; the save, the
  acceptance check and `expectedVersion` all use this value) and
  `quantityBefore` (the order's or line's quantity at that version) identify it, and `quantity` is the **new total**
  quantity of the order or line. Its dates, alternative, vendor, currency and unit price are the order's, never the
  plan's. Grids, MCP and REST show it as a proposal row with those members, so every reader that knows proposals
  keeps working.
- **C1-2. Opt-in per item, and replaceable.** The item parameter **`joinDraftOrders`** (bool, default false) turns
  it on. Whether a requirement joins a draft order, and which one, is the built-in rule of the new slot
  **`planning.draft-order-join`** (planning-extensions *C1*, #549). The built-in answers nothing when the item's
  `joinDraftOrders` is false, so with the default every plan, set and acceptance is byte-identical to before C1
  (`PlannerVersion` stays `planning-p3`, as #600 decision 23).
- **C1-3. Only drafts that a planning acceptance created, never issued or released orders.** An issued purchase
  order was sent to the vendor and a released production order reserved its components and may have WIP; changing
  either belongs to a person. A draft that a person or another module made by hand is that person's work, and
  decision 22 lets an acceptance run its follow-ups without the order modules' scopes only because they carry out
  the plan's own orders. So a draft qualifies only when Planning's read model `planning.accepted-orders` records it
  as created by an acceptance follow-up (looked up by order number; the fold gains that key, version 2), never by its
  `sourceRef`. A hand-made draft stays supply as before and is never changed. **Security choice, for Villem to
  review (#194):** the alternative, requiring the acceptor to hold `production`/`purchase` change scopes, was not
  taken because the gateway checks only the submitted command's scopes (decision 22).
- **C1-4. Only orders the plan can size like its own proposals.** A production order qualifies when it is a draft
  at the read's location for the item, on the item's default BOM alternative, **without batches** (a co-product or
  cut order is planned in whole batches on coils and is never changed; cut items keep P2's rules), with quantity
  > 0. A purchase order line qualifies when its order is a draft of the **chosen vendor** (*Purchase proposals*,
  chosen exactly as for a new proposal) in the chosen sourcing version's currency, and the line is of kind `item`,
  for the item, at the read's location, with quantity > 0.
- **C1-5. The order's own quantity is already supply** (invariant: a change proposal's quantity =
  `quantityBefore` + Σ pegging + excess; every other proposal's stays Σ pegging + excess). Netting has counted the draft order's open quantity as a
  receipt before step 3 is reached, so a change proposal serves only requirements that are still open. It is
  sized by `planning.lot-size` on the whole order: `Served` = `quantityBefore` + what the proposal serves, so the
  minimum and multiple apply to the order's new total (#600). Its excess is quantity − `quantityBefore` − served.
- **C1-6. Only the increase is exploded, exactly as the change will make it.** The order's component lines are
  already firm demand (`production-component`). `production.change-order` with a new quantity rescales the order's
  lines from the order's **own BOM version** (not the version valid today). So a production change proposal adds,
  per component line that comes from that BOM version, `planned-component` demand of (the line's expected quantity
  after the change, as Manufacturing computes it from the BOM version and the new quantity) − (its expected quantity
  now), dated the order's start date (`asOf` with `pastDue` when the start is before `asOf`). An order whose BOM lines
  do not equal what its BOM version gives for its current quantity (a person edited them) is **not a candidate**,
  because the change would overwrite the edit. Lines a person added that are not from the BOM keep their quantity
  and add nothing.
- **C1-7. Concurrency by the order's version** (`orderVersion`, C1-1). Saving checks the order is still a draft at `orderVersion`; accepting
  checks it again, and the acceptance reads the order, so a change committed in between conflicts or is refused
  `planning.order-changed`. `purchase.change-order` also carries `expectedVersion`.
- **C1-8. Correction by changing back.** An accepted change is not a posting. Its compensation is another
  `production.change-order` or `purchase.change-order` that sets `quantityBefore` again; both orders keep every
  version, and the set record shows each changed order with its quantity before and after. Discarding a set changes
  nothing. Cancelling the draft order (`production.cancel-order`, `purchase.cancel-order`) stays available.
- **C1-9. Simulate is the same path.** `planning.requirements` and `planning.proposals` are reads and need no
  simulation. Simulating `planning.save-proposals` validates change proposals as it validates cuts (decision 5).
  Simulating `planning.accept-proposals` returns the root event and every follow-up event, the order changes
  included, and writes nothing.

### Model (C1)

**Item parameters.** `planning.set-item-parameters` gains **`joinDraftOrders`** (bool, default false; labels
*Change draft orders* / *Muuda mustandtellimusi*). `planning.item-parameter-list` shows it.

**Netting, phase 2 step 3.** For a `production` or `purchase` item, a requirement of quantity q needed on date d is
taken in this order (*Proposals, lot sizing and dates* steps 1–3 with a new step 2b):
1. the excess of the item's earlier proposals (change proposals included);
2. joining the item's latest proposal of this read, change proposals included, as today;
2b. **joining a draft order**: when step 2 does not apply, the planner lists the qualifying draft orders (C1-4)
    that no change proposal of this read already changes, as candidates in canonical order (due date, then order
    number in number order, then line), and asks `planning.draft-order-join`. It asks only when there is at least one
    candidate. When the answer names a candidate, a new change proposal is made for it with the next id `P-n`; it
    serves the requirement and is sized as C1-5;
3. a new proposal, as today.

A production order's dates are its `startDate` and `dueDate`; a purchase line's order date is the order's
`orderDate` and its due date is the line's `expectedDate`, else the order's, else its `orderDate` (as *Supply*).
A draft whose due date is before `asOf` can be a candidate only through a provider (the built-in window ends at
d ≥ `asOf`); its change proposal keeps the order's dates. A requirement covered by a change proposal due after d is covered late (`late: true` on the part), as for any
proposal. The change proposal's `late` is due > the date of the first requirement it serves.

**Built-in rule.** When the item's `joinDraftOrders` is false: none. Otherwise the **last** candidate in canonical
order whose due date is in **d − `batchWindowDays` … d**; none when there is no such candidate. A draft order due
after d is never joined by the built-in (a new proposal would be on time or no later); a provider may.

**The lot-size request** of a change proposal has `Served` = `quantityBefore` + served and the new members
`changesOrder` and `quantityBefore` (planning-extensions *C1*). The check is unchanged (`Quantity` ≥ `Served`).

**Proposal rows** (`planning.proposals`, `ProposalRow`) gain `changesOrder`, `changesLine`, `orderVersion` and
`quantityBefore` (labels below), null on every other proposal. Pegging and coverage name the change proposal's id.

**`planning.save-proposals`.** `ProposalInput` gains the same four members, and `SavedProposal` stores them. A
proposal with `changesOrder` is checked right after the existing id, kind and item checks and before the vendor,
quantity, date and cut checks, the first problem found per proposal:
- the order exists and an acceptance created it (C1-3) (`planning.order-not-found`, field
  `proposals[i].changesOrder`, args `order`);
- it is of the proposal's kind; a production order is at the set's location, for `itemNo`, has no batches, is on
  `bomAlternative` when given and its BOM lines are unedited (C1-6); for a purchase the line exists, is of kind
  `item`, for `itemNo`, and the **line's** location is the set's (`planning.change-mismatch`, field
  `proposals[i].<member>`, args `member`, `order`);
- it is a draft (`planning.order-not-draft`, field `proposals[i].changesOrder`, args `order`, `status`);
- its version is `orderVersion` (`planning.order-changed`, field `proposals[i].orderVersion`, args `order`,
  `version`, `current`), and `quantityBefore` is its quantity at that version (`planning.change-mismatch`, member
  `quantityBefore`);
- `quantity` > `quantityBefore` (`planning.quantity-invalid`, field `proposals[i].quantity`, args `min` =
  `quantityBefore`, rule `greater-than`); `batches` and `cuts` are not given (`planning.change-mismatch`, member `batches` or `cuts`);
- the dates, vendor, currency and unit price, when given, equal the order's (`planning.change-mismatch`, the
  member); the stored proposal takes them from the order;
- no two proposals of the set change the same order (production) or the same order line (purchase)
  (`planning.change-duplicate`, field `proposals[i].changesOrder`, args `order`, `first` the earlier id, and `line`
for a purchase only).

P3's existing checks of the alternative (`planning.bom-alternative-unknown`) run before the C1 checks. At
acceptance, the C1 re-check refuses even though the set's `planning.proposals-stale` is only a warning.

A change proposal never has a vendorless skip: it has the order's vendor. A cut's `purchaseProposal` may not name a
change proposal (`planning.cut-source-invalid`), so `planning.proposal-depends` never involves one. The new members
of `ProposalInput`, `SavedProposal`, `AcceptanceFollowUp` and `ProposalRow` are trailing and optional (null), so stored
P3 events still read, and `ProposalRow`'s and `SavedProposal`'s are left out of canonical JSON when null, so existing
plans and goldens are byte-identical. Errors are collected as the save collects
the other proposal errors (all proposals checked, one error per proposal).

**`planning.accept-proposals`.** For every accepted change proposal, the handler reads the order and refuses
`planning.order-not-draft` or `planning.order-changed` (field `proposalIds[i]` when ids were given, else
`setId`; args `proposal`, `order`, …) when it is
no longer a draft at `orderVersion`. `AcceptanceFollowUp` gains **`orderNo`** (null for a create). The follow-ups, in
step order after the create follow-ups of decision 3:
- one **`production.change-order`** per production change proposal: `orderNo`, `postingDate` = the set's `asOf`,
  `quantity` = the proposal's quantity (Manufacturing rescales the lines; a draft change posts nothing);
- one **`purchase.change-order`** per purchase order with at least one accepted change proposal: `orderNo`,
  `expectedVersion` = the proposals' `orderVersion`, and `lines` = every line of the order as it is (line number,
  kind, item, quantity, its unit price given explicitly, location, description, expected date, dimensions,
  production order and operation) except that each changed line has its new quantity. The price of a changed line
  stays the line's (a quantity break of a price rule is not re-applied; known limit).

The ids are `DerivedIds.For(tenant, "planning-accept", company, setId, "production-change", orderNo)` and
`(…, "purchase-change", orderNo)`; the kind parts differ from the create follow-ups' `"production"` and
`"purchase"`, so a proposal id can never collide with an order number. Step order: the create follow-ups as
decision 3, then production changes in proposal id order, then purchase changes in order number order. A purchase
change proposal never forms or joins a vendor group. `planning.proposal-set-too-large` counts production proposals
(new and change) + purchase groups + distinct changed purchase orders. **Known limit:** `purchase.change-order`
re-checks every line of the order, so a draft whose other line became invalid (a blocked item) fails the whole
acceptance with that Orders error. `planning.accepted-orders` keeps one row per follow-up, its `orderNo` known at
acceptance. The set record shows each changed order through its stored proposals (`changesOrder`, `changesLine`,
`quantityBefore`, `quantity`); no other member.

**Follow-up policies.** reactor-follow-up-policy.md's Planning row gains `production.change-order` per production
change proposal and `purchase.change-order` per changed purchase order; they are judged like the create follow-ups
(MRP104). *Changes to other specs* gets that line when C1 ships. Decisions 3 and 22 and the P3 follow-up list read
"create" for new proposals; C1 adds the change follow-ups to them. The module skill (`Planning/skill.md`) explains
change proposals.

**Web.** *Planned orders* shows the column *Changes order* (`changesOrder`, with the line for a purchase) and
*Quantity before*; a change proposal's row reads e.g. "MO-1: 4 → 8". No new view.

### Errors (C1)

| Code | Field (args) | Rule | Suggested command |
| --- | --- | --- | --- |
| `planning.order-not-found` | `proposals[i].changesOrder` (`order`) | the order to change exists | `planning.proposals` |
| `planning.order-not-draft` | `proposals[i].changesOrder` or `proposalIds` (`order`, `status`, `proposal` at acceptance) | only drafts change | `planning.proposals` |
| `planning.order-changed` | `proposals[i].orderVersion` or `proposalIds` (`order`, `version`, `current`, `proposal` at acceptance) | the order is still at the version the plan read | `planning.proposals` |
| `planning.change-mismatch` | `proposals[i].<member>` (`member`, `order`) | the change proposal matches its order | `planning.proposals` |
| `planning.change-duplicate` | `proposals[i].changesOrder` (`order`, `line`, `first`) | one change per order or order line | `planning.save-proposals` |

### Labels (C1)

| Member | en | et |
| --- | --- | --- |
| `joinDraftOrders` | Change draft orders | Muuda mustandtellimusi |
| `changesOrder` | Changes order | Muudab tellimust |
| `changesLine` | Order line | Tellimuse rida |
| `orderVersion` | Order version | Tellimuse versioon |
| `quantityBefore` | Quantity before | Kogus enne |
| `orderNo` (follow-up) | Order | Tellimus |

### Givens (C1)

Change proposals need drafts that an acceptance created (C1-3). In these givens such an order is made, in the
given order's place, by person P accepting a set saved without a basis (decision 4) that holds exactly that order as
one proposal; the spec keeps calling the order by the given's number (MO-1, PO-2, PO-5), whatever number the series
gives it.
- **G-DRAFT-MO**: G-PLAN with MO-1 not released and created by an acceptance (set S0: production DOOR 4,
  alternative 1, start 9 Dec, due 10 Dec): a draft with line MO-1/1 BLANK 4 and no reservation, as MRP24. DOOR's
  parameters `joinDraftOrders` true, `batchWindowDays` 5.
- **G-DRAFT-PO**: G-PLAN with PO-2 created by an acceptance and left a draft (set S0': purchase COIL-1000 V1, 30 ×
  16.50 EUR, order date 3 Dec, due 16 Dec, so line 1 expected 16 Dec; `PurchaseOrderState.Version` v),
  COIL-1000's parameters `joinDraftOrders` true, `batchWindowDays` 7, and SO-3 C1 COIL-1000 80 requested 20 Dec.

### Scenarios (C1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MRP90 | G-DRAFT-MO | `planning.proposals?itemNo=DOOR&locationCode=PLANT&asOf=2026-12-07` | SO-1/1 10: stock 2 (D-1, D-2), incoming MO-1 4 (10 Dec), proposed P-1 4. No proposal of this read; candidate MO-1 (due 10 Dec, in 14 − 5 … 14). **P-1** production DOOR, `changesOrder` MO-1, `orderVersion` MO-1's version, `quantityBefore` 4, quantity **8** (Served 4 + 4, no minimum), excess 0, alternative 1, start 9 Dec, due 10 Dec, not late. P-1/1 BLANK **4** (the increase), dated 9 Dec. BLANK: MO-1/1 4 is firm: BL-90 1, incoming MO-2 2 (8 Dec), 1 left. **P-2** BLANK A, start 8 Dec, due 9 Dec, for MO-1/1 1 and P-1/1 4: 3 batches, quantity 6, excess 1. COIL-2000 P-2/1 9 m from K-21 |
| MRP90b | MRP90 with DOOR `joinDraftOrders` false (the default) | The same read | No change proposal; the draft-order rule is asked and answers none. **P-1** a new DOOR proposal 4, start 12 Dec, due 14 Dec; P-1/1 BLANK 4 dated 12 Dec. Identical to the plan before C1 |
| MRP91 | MRP90 with DOOR `batchWindowDays` 3 | The same read | MO-1 is due 10 Dec < 14 − 3: not joined. P-1 a new DOOR proposal 4, start 12 Dec, due 14 Dec |
| MRP92 | MRP90 with DOOR `minimumQuantity` 10 | The same read | P-1 changes MO-1 to **10**: Served 8 → minimum 10; excess 2. P-1/1 BLANK **6** (10 − 4) |
| MRP93 | MRP90 and SO-2 C1 DOOR 3 requested 15 Dec, released | The same read | SO-2/1 3 joins P-1 in step 2 (its due 10 Dec ≥ 15 − 5): P-1 changes MO-1 to **11**, P-1/1 BLANK 7. No second change proposal of MO-1 |
| MRP94 | G-DRAFT-PO | `planning.proposals?itemNo=COIL-1000…` | SO-3/1 80: stock 31 (K-22 24, K-23 7), incoming PO-2 30 (16 Dec), 19 left. V1 is chosen (on time: order 13 Dec, arrival 20 Dec). Candidate PO-2 line 1 (V1, EUR, due 16 Dec, in 13 … 20 Dec). **P-1** purchase COIL-1000, `changesOrder` PO-2, `changesLine` 1, `orderVersion` v, `quantityBefore` 30, quantity **60** (Served 49 → minimum 30 → V1's multiple 30), excess 11, vendor V1, 16.50 EUR, order date 3 Dec, due 16 Dec, not late |
| MRP95 | G-DRAFT-PO with PO-2 issued (as G-PLAN) | The same read | An issued order is never a candidate, and the rule is not asked. **P-1** a new purchase from V1: 19 → 30, order 13 Dec, due 20 Dec |
| MRP96 | G-DRAFT-PO with V1's sourcing blocked | The same read | V2 is chosen (late: order 7 Dec, arrival 28 Dec). PO-2 is V1's, so there is no candidate. **P-1** a new purchase from V2: 19 → 30, 16.20 USD, due 28 Dec, `late` |
| MRP97 | MRP94 | Save its proposals (set S9, the read's basis), then `planning.accept-proposals` S9 by person P; simulate both first | Saved: P-1 stored with `changesOrder` PO-2, line 1, `orderVersion` v, `quantityBefore` 30, quantity 60, price 16.50. Accept: `planning.proposals-accepted` with one follow-up {purchase, [P-1], `orderNo` PO-2}; the follow-up `purchase.change-order` PO-2, `expectedVersion` v, lines [1: COIL-1000 60 × 16.50, expected 16 Dec]. PO-2 is version v + 1 with line 1 at 60, still a draft. The simulations return exactly these events and write nothing. MRP94's read again: SO-3/1 is covered by stock 31 and PO-2 49 (16 Dec); no proposal |
| MRP98 | MRP90, saved as S10 | Accept S10 | The follow-up `production.change-order` MO-1, `postingDate` 7 Dec, `quantity` 8: MO-1 version 2, quantity 8, line 1 BLANK 8, still a draft. No entry, no posting. Then the correction (C1-8): `production.change-order` MO-1 quantity 4: version 3, BLANK 4 |
| MRP99 | MRP97's save, then before accepting: (a) PO-2 changed by a person (line 1 to 40); (b) instead PO-2 issued | Accept S9 | (a) `planning.order-changed` (`setId`, args `proposal` P-1, `order` PO-2, `version` v, `current` v + 1). (b) `planning.order-not-draft` (args `status` issued). Nothing is changed; the set stays saved |
| MRP100 | MRP94's proposals | `planning.save-proposals` with P-1 changed: (a) `changesOrder` PO-99; (b) `itemNo` COIL-2000; (c) `orderVersion` v − 1; (d) quantity 30; (e) `unitPrice` 15.00; (f) P-1 twice, as P-1 and P-2 | (a) `planning.order-not-found` (`proposals[0].changesOrder`). (b) `planning.change-mismatch` (`proposals[0].itemNo`, args `member` itemNo). (c) `planning.order-changed` (`proposals[0].orderVersion`, `version` v − 1, `current` v). (d) `planning.quantity-invalid` (`proposals[0].quantity`, args `min` 30, rule `greater-than`). (e) `planning.change-mismatch` (member `unitPrice`). (f) `planning.change-duplicate` (`proposals[1].changesOrder`, args `order` PO-2, `line` 1, `first` P-1) |
| MRP101 | G-PLAN (MRP10's givens) with BLANK `joinDraftOrders` true and `batchWindowDays` 3, and a draft **MO-4** of BLANK, alternative A, 1 batch, start 9 Dec, due 9 Dec | MRP10's read | MO-4's 2 blanks are supply (incoming, 9 Dec), as any draft order's. MO-4 has batches, so it is never a change candidate (C1-4): the rule is not asked for BLANK, and every BLANK proposal is a new proposal |
| MRP102 | G-DRAFT-PO and a draft PO-5 created by an acceptance (purchase COIL-1000 V1 10 × 16.50, order date 4 Dec, due 18 Dec) | `planning.proposals?itemNo=COIL-1000…` | SO-3/1: stock 31, PO-2 30, PO-5 10, 9 left. Candidates in canonical order: PO-2/1 (16 Dec), PO-5/1 (18 Dec); the built-in takes the last in the window, **PO-5**: P-1 changes PO-5 line 1 from 10 to **30** (Served 19 → minimum 30), excess 11, due 18 Dec |
| MRP103 | Every given of MRP1–MRP89, no item with `joinDraftOrders` | The same reads and commands | Byte-identical results, `basis` and the PX106 goldens included (the new members are null and not written); the draft-order rule is asked only where a qualifying draft order exists and always answers none. The existing tests pass with only the edits planning-extensions *C1* lists |
| MRP104 | MRP97's set with `po-approve (person, purchase.change-order, approval-required)` (reactor-follow-up-policy FP60's form) | Person P accepts S9; then PO-2 is changed by a person; then Ben approves | Approval required, rule `po-approve`, `followUp` (`purchase.change-order`, its derived id, `planning.accept-proposals`); the set stays saved, PO-2 unchanged. Ben's approval runs the stored plan: refused `planning.order-changed`; nothing changes |
| MRP105 | G-DRAFT-PO, but PO-2 is a draft a person created by hand with `purchase.create-order` (not an acceptance) | MRP94's read; then a save of MRP94's P-1 naming PO-2 | No candidate (C1-3): P-1 is a new purchase from V1, 19 → 30, order 13 Dec, due 20 Dec. The save is refused `planning.order-not-found` (`proposals[0].changesOrder`) |
| MRP106 | MRP90, and a person changed MO-1's line 1 to BLANK 5 before the read | The same read | MO-1's lines are edited (C1-6), so it is not a candidate: P-1 a new DOOR proposal 4, start 12 Dec, due 14 Dec |
| MRP107 | Random histories of MRP42's generator with drafts created by acceptances and by hand, and random `joinDraftOrders` and windows | Read, save, accept, read again | Property: with every `joinDraftOrders` false the plan equals the plan without C1; a change proposal always names a draft an acceptance created, at the version read, with quantity > `quantityBefore`; after accepting every proposal, a second read at the same `asOf` proposes nothing for the requirements the first covered |

### C1 errata (implementation and review, 8 Dec 2026)

| # | Spec said | Built | Why |
| --- | --- | --- | --- |
| C1E1 | C1-3: a draft qualifies when the async read model `planning.accepted-orders` records it by order number (fold version 2) | A synchronous projection **`planning.acceptance-orders/{company}:{setNo}`** folds, in the acceptance's own commit, the set's pending create follow-ups (`proposals-accepted`) and the `production.order-created` / `purchase.order-created` events of those follow-ups, and records the order numbers created. The plan loader (in the basis), the save validator and the acceptance read it. `planning.accepted-orders` stays at version 1 | A pure handler cannot read an async read model, and it lags. After the commit nothing is pending, so an order created later by hand, whatever its `sourceRef`, is never recorded (MRP105). Rebuild folds it in log order |
| C1E2 | C1-1: production `orderVersion` is the version of the order's state as in the basis | The order's stream version on every path: the plan takes the list index row's version (the basis records the same), the save and the acceptance read the order with the kernel's new `IReadContext.GetWithVersion`, which records the read like `Get`. `ProductionOrderState` is unchanged | A pure handler could not read a stream's version. A `Version` counter folded into `ProductionOrderState` (the first build) is missing from states stored before C1, so on an upgraded database the stored state differed from the replayed one and a rebuild changed it (E91 of #515 failed) |
| C1E3 | C1-2: with the default, every plan is byte-identical | The loader looks for acceptance drafts of an item only when its `joinDraftOrders` is true or `planning.draft-order-join` is bound to a provider other than `built-in` | Reading the projection otherwise would move the basis of plans that cannot change |

## Errata (test author, P1, 5 Dec 2026)

Readings the P1 tests (#492) take where the spec leaves a detail open. Each is a reading of the spec, not a change of
behaviour; the questions the orchestrator must rule on are in the PR.
- **PE1 (Result, MRP40, MRP43).** A query page (`QueryPage`) has no header. The whole header (`asOf`, `horizonEnd`,
  `locationCode`, `scope`, `warnings`, `basis`) is the result of the in-process read `PlanningReads.PlanAsync`, which
  both queries page over. Each row of `planning.requirements` and `planning.proposals` also carries `locationCode`,
  `asOf` (the date used, also when it came from `ReadScope.Today`), `horizonDays` and `basis`; `asOf` is shown (MRP81),
  the other three are hidden.
- **PE2 (warning and error args).** A list arg is one text with the values joined by commas, in the spec's order:
  `items` "R,S" (sorted), `usedBy` "PA-1,PA-2,PA-3,PA-4,PA-5" (ordinal). `more` is "true" and present only when there
  is a sixth parent.
- **PE3 (row status).** A part is late when its date is after the row's date (a late receipt, MRP22, or a late
  proposal, MRP12, MRP25). The status is the worst that applies, in the order `uncovered` > `late` > `proposed` >
  `covered`: a row with any late part is `late`, else a row with a proposed part is `proposed`.
- **PE4 (MRP16).** Manufacturing's MF210 loop (SOLVENT made from SPENT, a `returned` output of COATING) goes through a
  returned output, which planning never follows, so it is no cycle here (MRP16c). MRP16 is tested with its own pair of
  `average` items S and R whose certified BOMs use each other; an item whose BOM uses itself is a cycle of one.
- **PE5 (Netting phase 2).** An item's phase 2 requirements (its phase 1 net requirements and its `planned-component`
  demand) are taken together in demand order (MRP24, MRP25). "Firm before planned" is phase 1's priority on stock and
  receipts, not an order inside phase 2.
- **PE6 (excess).** A proposal's `excess` is final: quantity − what it serves, where what it serves includes what later
  requirements took from its excess. MRP10's P-2 serves MO-1/1 1 and P-1/1 4 (excess 1); MRP14's and MRP26's P-2 end
  with excess 0 once P-1/1 has taken its spare 1. A requirement's pegging on a proposal is one entry with the whole
  quantity it got there (excess and join together), and so is its coverage part.
- **PE7 (partial scope, MRP45c).** The where-used read of an item stops once it has 6 parents **outside** the scope;
  entries of scope items (DOOR for BLANK) do not count. So 7 outside parents give `usedBy` PA-1 … PA-5 and `more`, and
  so do 6.
- **PE8 (horizon).** The horizon is `asOf` … `asOf` + `horizonDays`, both days included: with `asOf` 7 Dec and 90
  days, demand on 7 Mar 2027 is a row and demand on 8 Mar is not.
- **PE9 (MRP18).** BLANK's alternative B (certified, outside the scope) uses COIL-1000, so a read of COIL-1000 alone
  also warns `planning.partial-scope` (item COIL-1000, usedBy BLANK) by the rule of *Partial scope*.
- **PE10 (MRP21).** Orders has no command that takes an issued order back to draft. "PO-2 changed to a draft" is read
  as PO-2 created and never issued. PO-3's 4 received are lot K-30, received 15 Dec.
- **PE11 (MRP43).** The REST part (`GET /queries/...` on a host) is tested in process: the query with no `asOf` on a
  `ReadScope` whose `Today` is 7 Dec (and 9 Dec).
- **PE12 (MRP45).** The "item with 2,001 open component lines" is 2,001 draft orders of ASM, each with one PART line;
  2,000 are read. The scope of 201 items is TOP, whose BOM uses 200 items.
- **PE13 (`planning.plan`; ruling on #492 question 1).** The header reaches REST and MCP as a third query,
  `planning.plan` (row `PlanRow`). It answers one row, with no cursor:
  - `itemNo` (the requested items, comma-separated; hidden), `locationCode`, `asOf`, `horizonDays`, `horizonEnd`;
  - `scope` (items with levels, in planning order) and `warnings` (code, field, args; PE2);
  - `status`: the worst status of the plan's requirement rows by PE3's order, `covered` when there are none;
  - `basis`: the basis of every row of `planning.requirements` and `planning.proposals` of the same read.

  It takes the same filters as the rows queries, with the same `[Filter]` flags (FP70, LV80). It refuses the same
  arguments with the same typed errors and stays within the same read bound (MRP44). Its members equal
  `PlanningReads.PlanAsync`'s header. Agents read it with the read tool `planning_plan` (named as MRP86 names the plan
  tools), which answers what `GET /queries/planning.plan` answers. Before P3, this is the one planning query that is also
  an MCP tool.
- **PE14 (FP71–FP74; ruling on #492 question 7).** Each value of a multi-value picker shows as a chip labelled by its
  option's label (or the value itself until, or unless, the lookup knows it). The chip's remove button is named
  "Remove {label}" (et "Eemalda {label}").
- **PE15 (LV84; ruling on #492 question 6).** A view that leaves out several required filters gets one
  `view.invalid-shape` issue at `filters` per missing filter, in the query's `filterRequired` order. Each issue names its
  filter (in `args.missing` or the message).
- **PE16 (Netting, reservations; review of #492).** Reserved parts are taken in two passes:
  1. Every lot-specific reservation takes its own lot.
  2. The no-lot reservations then take what is left, in creation order and in lot order.

  So a lot reserved after a no-lot reservation is never given out twice. For example, on G-PLAN with MO-2's 6 reserved for
  no lot, MO-3 (BLANK B, 10 batches) reserving K-22 30 makes MO-2's 6 come from K-23. A sales order SO COIL-1000 7
  requested 9 Dec is then covered by stock K-23 1 and PO-2 6, late. The MRP42 histories include this case.
- **PE17 (MRP80; ruling).** `planning.sourcing-list` is its own entry, 91 of manufacturing: *Sourcing* / *Hankeallikad*,
  scope `planning.setup`, with New as `planning.set-sourcing`. Entry 90 (*Planning setup*) keeps the item parameters.
- **PE18 (Changes to other specs, Orders; ruling).** Orders adds the list index `sales-open-item-lines` over
  `sales-order`, mirroring `purchase-open-item-lines`:
  - partition `{company}|{item}|{location}`, where the location is the line's, else the order's;
  - one entry per line of a `released` order with `Outstanding` > 0 (quantity − shipped − closed > 0, erratum #546);
  - ordered by requested date (else order date), then order no., then line.

  Planning reads sales demand through it, so open sales lines of a scope item at other locations add no reads (MRP44).
  `orders.sales-open-order-lines` is unchanged.
- **PE19 (basis; ruling).** The rate lookup reads only states the loader has read, so the exchange rates a plan uses are
  part of its basis. A rate committed between two pages changes the basis, and the next page is refused
  `planning.plan-changed`.
- **PE20 (co-product explosion).** A co-product proposal's `planned-component` quantity is
  round6(input per batch × (1 + scrap% / 100) × batches), the expected quantity Manufacturing gives the order's
  component line (manufacturing.md "components"). The "input per batch × batches" in the table of demands leaves out the
  scrap.
- **PE21 (BOM version).** A production proposal whose item has no certified BOM version valid on the proposal's start date
  is kept, but it is not exploded: it adds no `planned-component` demand. The read warns `planning.no-bom-version` (field
  `itemNo`, args `item` and `date`, the start date) once per item and date.
- **PE22 (sourcing tie-break; ruling).** After vendor name (upper case, ordinal) and vendor id, the last tie-break is the
  version's `validFrom`, earliest first. Under MRP3 and MRP31 two versions of one vendor cannot both be usable for the
  same need with the same cost, lead time and on-time status, so the read cannot reach this tie-break. It only makes the
  order total.

## Errata found by the tests (P2, test author, 5 Dec 2026)

Readings the P2 tests (#492) take where the spec leaves a detail or a public name open. Each is a reading of the spec,
not a change of behaviour; the questions the orchestrator must rule on are in the PR.
- **PE23 (Result, the cut columns).** A proposal row gains `excessPieces` (`itemNo`, `count`; entries of 0 left out),
  `cuts`, `materialCost`, `byProductValue`, `operationCost`, `totalCost` and `costPerUnit`; the costs are empty on a
  proposal that is not a cut proposal. A cut has `source` (display text: the lot, `ORDER/LINE` of a receipt, or the
  purchase proposal's id) and the same source as members `lot`, `orderNo` and `lineNo`, `proposalId` (as a coverage part
  names it), and `class`, `batches`, `lengthUsed`, `lengthLeft`, `endPiece`, `inputArea`, `itemArea`, `otherArea`,
  `scrapArea`, `yieldPercent`, `scrapPercent`. A cut proposal holds one cut per source (lot, receipt line or purchase
  proposal), its batches summed over the source's virtual coils, in the order the sources were first taken (MRP53: PO-2/1
  10, then P-6 15). A coverage part gains `class` (on the parts of a cut proposal's material row) and `plannedLot`.
- **PE24 (MRP80, the cut patterns).** As with sourcing (PE17), `planning.cut-pattern-list` is its own entry, 92 of
  manufacturing: *Cutting patterns* / *Lõikemustrid*, scope `planning.setup`, with New as `planning.set-cut-pattern`. It
  lists one row per record, its current version, with `usedWidth` and `pieceLength`; filter `itemNo` (an item picker).
- **PE25 (lot classes and lengths left).** The class compares the lot's quantity on hand with its received length, so
  K-22, with 6 of its 30 m reserved for MO-2, is `new` (G-PATTERNS, MRP52). Fit and batches use what is available (on
  hand less reserved). A cut's `lengthLeft` is the available length the source has left after the whole plan (K-22 in
  MRP52: 0); for a receipt or a purchase proposal it is the sum over its virtual coils (MRP53: P-6 15).
- **PE26 (the pattern record and the start-date check).** The record keeps the input item and ℓ of the version it was
  checked against. On a proposal's start date the pattern also does not match when that version's single input is
  another item: MRP66's V2 of B (COIL-1250) passes the three listed rules but does not match pattern B (COIL-1000). The
  warning's `version` is the BOM version code (`V2`). Blocking or unblocking a pattern is a new version.
- **PE27 (pieces and pegging).** A cut proposal's `pegging` lists only demands of its own item, so its quantity is what
  it serves plus its excess. A row of another scope item that takes its pieces names it in a `proposed` part; per piece
  item, count × batches = the parts that take them + its `excessPieces` entry.
- **PE28 (a cut proposal's costs).** `materialCost` is Σ over its cuts of the length used × m, `byProductValue` and
  `operationCost` are per batch × batches, `totalCost` = material − by-products + operations (2 decimals), and
  `costPerUnit` = round6(`totalCost` ÷ quantity). With one cost per unit for every cut this is the candidate's cost per
  unit (MRP51–MRP64).
- **PE29 (a cut item's own late receipt).** Taking it as a class 4 candidate gives the requirement an `incoming` part with
  `late: true`; it makes no cut and no proposal.
- **PE30 (virtual coils).** A receipt of `nominalLength` 30 and 52.5 m outstanding is coils of 30 and 22.5 m; with ℓ 2.1
  they give 14 + 10 batches, never ⌊52.5 ÷ 2.1⌋ = 25 (a batch never spans two coils).
- **PE31 (orchestrator rulings, 5 Dec 2026, logged on #194).** (a) A cut that leaves 0 m on its lot has no end piece:
  `endPiece` is null, not false, and the lot is used up. (b) A blocked pattern adds no graph edge. A coil that only
  blocked patterns use is outside the scope; a coil that an unblocked pattern or a BOM input uses stays in it (MRP59:
  COIL-1000 stays, through BOM alternative B). (c) `excessPieces` include pieces of items outside the scope: they are
  made and nothing takes them (decision 10: never supply; MRP65 reading BLANK alone: P-1 has BLANK-9 4 excess pieces).
  (d) The `incoming` part from a cut item's own late receipt shows `class: incoming`.
  (e) (corrected ruling) When no sourcing is usable in the cut step, it follows P1: the input item of the cut item's first alternative (in alternative code order) gets a purchase proposal with no vendor, sized to batches × ℓ
  (then the item's minimum and multiple) and warning `planning.no-sourcing` (args `item`). It becomes class 5 virtual
  coils and the cut proposal draws on them as on any purchase proposal, so the requirement is covered and every cut
  proposal has cuts. The material cost is unknown: the cut proposal's `materialCost`, `totalCost` and `costPerUnit`
  are empty. The purchase is dated as P1's vendorless purchase, with the input item's `leadTimeDays` (order date =
  max(`asOf`, s − leadTimeDays), due s; the earlier "lead time 0" is withdrawn).
- **PE32 (orchestrator rulings on the #548 review, 5 Dec 2026, logged on #194).**
  - (M1) A supply the cut step creates must have a cut drawing on it. A material's coils fit a pattern only when its
    `nominalWidth` ≥ the used width and its `nominalLength` is empty or ≥ ℓ. Each pair is ranked on the start date the
    cut will actually use (joining as in the cut step), with the pattern checked on that date. A supply from which no
    batch is cut is dropped from the plan.
  - (M2) ℓ = round6(quantityPer × (1 + scrap% ÷ 100)) of the BOM line, as Manufacturing's order consumes it (PE20). It
    applies to the fit, the batches, `lengthUsed`, `lengthLeft`, the end-piece comparison and the material row. The
    areas stay on the pattern's geometric ℓ without scrap (quantityPer × batches).
  - (M3) The cut step's new supply follows the material's replenishment. `purchase`: a purchase, as in *The cut step*.
    `none`: no new supply. The cut item's requirement stays uncovered for that part, no cut proposal is made for it,
    the material gets no row for it, and the read warns `planning.replenishment-none` (item = the material, as MRP28). `production`: a production proposal of the material by P1's rules (start = s − its lead time,
    moved to `asOf` when earlier; its default alternative's version valid on the start), whose output becomes class 5
    virtual coils of `nominalLength` and `nominalWidth`. Its material cost per length is the material's stock average
    (round6), unknown with nothing on hand. It is sized in whole coils like a purchase (below), then the item's
    minimum and multiple. Production and purchase options are ranked together; on a tie a purchase
    comes first.
  - (M4) Virtual coils, incoming and purchase alike, are `nominalWidth` wide. With no `nominalWidth` they fit nothing,
    and the read warns **`planning.nominal-width-missing`** (field `itemNo`, args `item`) once per item. Real lots keep
    their own width.
  - (M5) Nothing is passed over silently. A candidate or a supply option with no certified BOM version on its start
    date warns `planning.no-bom-version` (`item`, `date`; once per item and date). An option dropped in the new-supply
    step because its pattern does not match warns `planning.pattern-mismatch`.
  - (1) The vendorless purchase of PE31(e) applies only when no sourcing of a fitting pattern is usable. It is for the
    first alternative (code order) whose purchased input's coils fit.
  - (2) A supply is sized in whole coils: ⌈batches ÷ ⌊`nominalLength` ÷ ℓ⌋⌉ × `nominalLength`, then the minimum and the
    multiple (a co-product BOM of a produced material: whole batches). With no `nominalLength`, batches × ℓ.
  - (3) A coil of a production receipt has the material's stock average as its cost. With nothing on hand the cost is
    unknown (never 0): it sorts last and leaves the cut proposal's cost members empty.
  - (4) The remnant class uses the quantity on hand, as PE25 says; this stays.
  - (5) Class 4 candidates are ordered by date before cost; this stays.
  - (6) A pattern also does not match a BOM version when the planned item's pieces per batch (Σ its pieces' counts) differ
    from that version's output per batch of the item (`planning.pattern-mismatch`, args as PE26).
  - (7) Equal virtual coils are one coil length with a count, so a split stays bounded. They are cut one after another;
    the rest of a cut coil sorts before the group's whole coils.
  - (8) Decision 16 is amended: the graph has an edge from each item to the inputs of **every** alternative whose
    unblocked pattern makes it a cut item, and to its pattern inputs (PE31(b)). For other items the edges are to the
    inputs of the default alternative's versions, as before.
  - (9) `stock.lots` `unitCost` is shown under the same read as the lot list. `stock.position` already shows value and
    unit cost without a stricter scope. Planning and `stock.lots` share one helper (`LotCosts.UnitCost`).
  - (11) `planning.set-cut-pattern` with an alternative the item has no BOM for is refused
    **`planning.bom-alternative-unknown`** (field `alternative`, args `item`, `alternative`; suggestion
    `bom.save-version`).
  - (n) A slitting chain is not planned (the major of the 99588d21 re-check). The cut step offers production supply only
    for a material that is not a cut item. When the material is a cut item, it creates no supply: the part stays
    uncovered, and the read warns **`planning.cut-chain-unsupported`** (field `itemNo`, args `item`, `material`; once per
    pair). Only a cut proposal can be joined by a cut; a plain proposal of the item never is.
  - (o) A supply the cut step created that the material's own later demand joins (P1's batching window) is resized in
    whole coils of `nominalLength`, then its minimum and multiple, and never shrinks. The cuts' `lengthLeft` may stay as
    the cut step saw it: it counts the coils the cut step made, not the growth from the later join.
  - (p) The class 5 label is "Planned supply" / "Planeeritud varu": it covers purchase and production supply. The wire
    value stays `purchase`.

## P3 errata (PE33…) (test author, 5 Dec 2026)

Each item is a gap or ambiguity the P3 tests found, with the reading the tests take. The orchestrator rules on each.

- **PE33 (`sourceRef` length; coordinator ruling, 5 Dec 2026).** The gateway does not check payloads against the
  schema, so `maxLength` alone enforces nothing. The handlers refuse a `sourceRef` over 50 characters:
  `production.source-ref-invalid` on `production.create-order` (and on `production.change-order` if it ever takes the
  field) and `purchase.source-ref-invalid` on `purchase.create-order`. Both have field `sourceRef`, rule `max-length`
  and arg `max` 50, with en and et texts and a next step (MRP85). 50 characters are valid.
- **PE34 (MRP74b's S3).** After S1 is accepted, MRP75 says the plan has no proposals, so "S3 from the new plan" would
  be refused `planning.proposals-required`. Reading: the test first adds new demand (a released SO of DOOR 5 requested
  21 Dec). S3 is then saved from the new read with `acceptanceVersion` 1 and accepted (version 2).
- **PE35 (MRP72 (e), the field of 1.5 batches).** A cut proposal of 1.5 batches has 1.5 both as the proposal's
  `batches` and as its cut's `batches`. Reading: `planning.quantity-invalid` on either `proposals[1].batches` or
  `proposals[1].cuts[0].batches`. The tests accept both, and pin each field when only one of them is wrong.
- **PE36 (MRP76, "change to alternative A").** `production.change-order` has no `bomAlternative`. Reading: the change
  is a new component list whose line 1 is COIL-2000 (the item changes), so the planned lots are dropped.
- **PE37 (the wire names of the set record, the list and the read model).** The spec names the contents but not the
  members. Reading, which the tests use:
  - The record `planning-proposal-set` (id = `setId`) has:
    - `setId`, `no`, `status` (`saved`/`accepted`/`discarded`);
    - `savedBy` (the actor, with `id`), `asOf` (`yyyy-MM-dd`), `locationCode`, `scope` {`itemNo`, `horizonDays`};
    - `note`, `basis`, `origin` (`plan`/`external`), `source`, `externalRef`, `acceptanceVersion`;
    - `proposals[]`, each with its `id`, its figures and a `status` (`saved`/`accepted`/`declined`);
    - `warnings[]` (typed errors: `code`, `field`, `args`);
    - `createdOrders[]` {`commandId`, `kind`, `proposalIds`, `orderNo` (null while being recorded)}.
  - The list `planning.proposal-set-list` has columns `setId`, `no`, `status`, `locationCode` and `origin`, and the
    filters `status`, `locationCode` and `origin`.
  - The read model `planning.accepted-orders` has the row `AcceptedOrderRow(SetId, Kind, ProposalIds, OrderNo)`, keyed by
    the follow-up id in `D` format.
- **PE38 (MRP79b, "the run of 10 Dec runs normally").** With no new demand, 10 Dec has nothing to propose either, so it
  is `Skipped` again. Reading: "normally" means the schedule is not blocked by the skip and records its own outcome.
  The test adds demand before 10 Dec and expects `Succeeded` with PLN-3. The kernel test checks the same with a toy
  input.
- **PE39 (the module skill's path).** `Planning/skill.md` names no repository path. Reading:
  `src/NewDay.Modules.Planning/skill.md`, shipped with the module.
- **PE40 (`PlanningProposalsInput`).** The spec does not say how the input reads `planning.proposals` outside a
  request. Reading:
  - The constructor is `PlanningProposalsInput(Func<ScheduledInputRequest, ReadScope> readScope)`; the host builds
    the scope of the occurrence's company.
  - The input uses the occurrence's local date as `asOf`, never `ReadScope.Today`.
  - It keeps the step's command id, `locationCode`, `scope`, `note` and `setId`.
  - Planning declares the filled members with `builder.ScheduledInput<SaveProposals>("asOf", "proposals", "basis")`,
    so a schedule step without them is accepted.
  - The input maps each proposal row as the web's *Save proposals* does:
    - a lot cut gives `lot`, a receipt cut gives `receipt`, and a purchase cut gives `purchaseProposal`;
    - a production proposal sends its `batches` when it has them, otherwise its `quantity`.
- **PE41 (a proposal's batches and its cuts).** The spec does not say what happens when a cut proposal's `batches`
  differs from Σ of its cuts' `batches`. Proposed: `planning.quantity-invalid` on `proposals[i].batches`. No test pins
  this; the tests always send the sum.
- **PE42 (several stock cuts on one lot).** `plannedLots` has "one per stock cut". Reading: one entry per cut, in cut
  order, even when two cuts name the same lot (a sum would also satisfy `production.planned-lot-invalid`). No test pins
  this.
- **PE43 (the superseded warning).** The Labels table has the warning "Superseded by a later acceptance", but no rule
  says where it is shown. Reading: the record of a `saved` set whose `acceptanceVersion` is behind the location's
  acceptance stream warns `planning.proposals-superseded` (args `savedAt`, `current`).
- **PE44 (a purchase without a price or a currency).** The default price is "the sourcing price on `orderDate`", and the
  tests pin it (16.20 USD for V2's COIL-1000). Reading: a missing currency is the sourcing's currency on that date,
  otherwise the vendor's, and the vendor group's id uses that currency. Open: with no sourcing and no price, proposed:
  the order line is sent without a price, as `purchase.create-order` allows.
- **PE45 (MRP73b and DOOR's step).** MRP73b says `Steps[1]` (DOOR) succeeds while BLANK is blocked. Reading:
  `production.create-order` does not check that its components' items are blocked, so only the BLANK orders are
  refused. The tests pin this.
- **PE46 (MRP72 (h) indexes).** In the tests' list the COIL-2000 purchase is `proposals[1]` and the cut is
  `proposals[2]`, so the field is `proposals[2].cuts[0]`. The spec gives no index.
- **PE47 (the web scenarios MRP81, MRP82, MRP83, MRP87, MRP88).** Readings the web tests take:
  - *Save proposals* takes `asOf` from the read it saves (the rows' `asOf`, PE1), not from the browser's today, so the
    proposals, the basis and the date belong to the same plan. With no `setId` typed, execute opens
    `/records/planning-proposal-set/{commandId}`.
  - Open: how a grid view declares a list action prefilled from its query (no `ViewDefinition` member does this
    today). The tests find it by its name, a button or link *Save proposals*, and check the body it sends.
  - The mock seeds PLN-1 (MRP87), so saving in the mock draws PLN-2. The mock tests require only that the simulation's
    `PLN-n` preview is the number drawn and the heading of the record opened.
  - The plan grids' `asOf` is `$today` and the address keeps only the view's filters, so the real-host test (MRP88)
    cannot read the plan of a fixed 7 Dec. It moves G-PLAN's dates by whole days so that 7 Dec is today, which gives
    MRP51's plan shifted by the same days.
  - The set record shows its created orders in a section (a region) named *Created orders* / *Loodud tellimused*.
- **PE48 (a proposal's id; coordinator ruling, 5 Dec 2026).** Each `proposals[i].id` must be non-empty, at most 30
  characters and only `[A-Za-z0-9._-]`; otherwise `planning.proposal-id-invalid` on field `proposals[i].id`. Reason:
  the created orders' `sourceRef` `PLN-n/<id>` must stay within PE33's limit of 50.
  Open: a null id never reaches the handler; `ProposalInput.Id` is not nullable, so the kernel throws a
  `JsonException` while fingerprinting the plan (in process) or the wire fails to deserialise it. The tests cover a long,
  an empty and a badly spelled id.
- **PE49 (an empty acceptance; coordinator ruling).** `planning.accept-proposals` with an empty (not null)
  `proposalIds` is refused `planning.proposals-required` on field `proposalIds`. Reason: otherwise it would accept
  nothing and still supersede the other sets.
- **PE50 (the kept planned lots; coordinator ruling).** The planned lots kept after a production order change are
  carried on `ProductionOrderChanged`; replaying old events without the member falls back to computing them, so replay
  gives the same planned lots either way.
- **PE51 (the size caps; coordinator ruling).** The save refuses a list of more than 500 proposals before validating any
  proposal: `planning.proposal-set-too-large` with args `proposals` and `max` 500. The cap on the follow-ups an
  acceptance would create is a separate check with the same code and args `followUps` and `max` 249. The message is
  "The set is too large[: it would create {followUps} orders][: it has {proposals} proposals]; at most {max} at once."
  The tests assert the code and the args, not the text.
- **PE52 (known limits; coordinator ruling).** Every save reads the company's cut-pattern directory. The purchase
  price and currency default from sourcing; the vendor-group order of the follow-ups and skipping proposals without a
  vendor are fixed for now and become rule slots later (the purchase price following ADR 0041's order).
- **Contracts.** The test-first stubs add `ScheduleRunOutcome.Skipped`, `ScheduledInputResult.Skip`,
  `CreateProductionOrder.PlannedLots`/`SourceRef` and `CreatePurchaseOrder.SourceRef`. The generated `contracts/` and
  `docs/system/reference/` are regenerated by the implementation, not by the tests commit, so the contract snapshot
  tests are red until then.
