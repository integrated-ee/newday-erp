# Manufacturing: BOMs and routings, production orders, per-unit actual cost, standard cost and variances, co-products, cyclic production, subcontracting, lot traceability

**Goal.** A manufacturer makes items from other items and work. A **BOM** says what goes into an item and a
**routing** says which work centers work on it, both with version histories. A **production order** consumes
components, collects labour, machine time, overhead and subcontracted work in **work in progress** (WIP), and
outputs finished units into stock. Each output unit carries its own cost:
- the costs that name it go to it directly;
- the costs that name no unit are shared across the order's units;
- the unit's actual cost keeps getting more precise as later costs arrive, even after it was sold.

Items can be valued at **standard cost**. Standards are rolled up from BOMs, routings and overhead rules in versioned
cost versions. A standard unit goes into stock at standard. Its actual cost and variance (actual minus standard) are
shown continuously, and the variances of the units output so far are posted once per period, at the period end. One input can become several outputs (**co-products** and **by-products**), and the
joint cost is allocated by a rule. A product may feed back into its own production (a solvent recovered and used
again); such **cycles** are allowed and their costs are solved exactly once per period. Work done outside goes through a subcontract line on a purchase order. Every lot
or serial can be traced forward to the customers who got it, and backward to the vendors it came from.

These invariants hold, and are property-tested:
- **WIP = cost charged to open orders not yet attributed to output**, per order and in total;
- per-unit costs add up exactly to the order's total actual cost;
- an order's variances add up to its actual cost minus the sum of its standard credits;
- inventory = value on hand, and a standard item's stock is exactly round(quantity × standard);
- replaying events gives the same costs to the cent, however the workers batch or interleave.

**Status.** Draft for Villem's approval, 4 Dec 2026. Villem's scope decisions of 4 Dec are logged on #194
("Manufacturing (#150–#152): scope decisions"). On 4 Dec he added three requirements while this spec was drafted:
per-unit actual cost on long orders, co-products and multi-stage processing, and a check against SAP. All three are
designed here. Later on 4 Dec he moved **cyclic production** into release 1 (decision 24) and kept unit-of-measure
conversion deferred (decision 28). Every other design and accounting question was decided by the author by best practice and is listed
under *Decisions*. Decisions the design doc does not make are in `docs/adr/0034-manufacturing.md`. Villem delegated the Estonian
accounts and the confirmation of the accounting policy to the orchestrator (4 Dec 2026, logged on #194): decision 32
and *Accounting policy*. Each company using New Day still adopts its own accounting policy.

**Issues.** #150 (BOMs and routings), #151 (production orders and subcontracting), #152 (standard cost roll-up and
variances), under #149 (release 3 module designs). Lot traceability is added to this epic (Villem, 4 Dec). The spec
builds on `inventory.md` (#140), `costing.md` (#141, part B) and `orders.md` (#139); *Changes to other specs* lists
what each of them gains.

**Design doc.** The relevant parts of *Costing* (main tab), read on 4 Dec 2026:
- the four methods, including "Standard: a cost set in advance. Differences post to variance accounts";
- *Cost elements*: material, landed cost, material overhead, labour, machine, manufacturing overhead and
  subcontracting;
- *Overhead*: "Overhead rules with a basis: per work center hour, a percentage of material cost, or a fixed amount
  per unit. The same rules apply when standards are rolled up and when actual cost posts";
- *Standard cost*: "A roll-up command builds standards from the BOM, the routing and the overhead rules. Standards are
  versioned with an effective date, and activating a version revalues stock on hand. Variances post by type: purchase
  price, material usage, capacity usage, overhead, subcontracting";
- *Actual-cost production*: "Output is valued at the order's real total of consumption, capacity and overhead.
  Partial outputs get a provisional cost that settles when the order finishes. Work in progress collects per
  production order and clears at finish";
- *Cost adjustment*: "It follows only the movements that consumed the changed cost and appends adjustment lines";
- "cost flow therefore never loops back on itself, even with rework or circular BOMs";
- *Tests that must always pass*: "The work-in-progress balance equals the value of open production orders".

This spec changes three of these, by Villem's requirements of 4 Dec, and the design doc must be updated when it is
approved (decisions 1 and 24):
- partial outputs settle **continuously**, not when the order finishes;
- the WIP test becomes "WIP equals the cost charged to open orders not yet attributed to output";
- "never loops back" holds for the continuous forwarding of costs only. Circular production is allowed, and the costs
  of each cycle are solved once per period by a cycle settlement.

Notation as in `slice-1.md`, `inventory.md` and `costing.md`: **Given** state or events · **When** command or read ·
**Then** events, journal lines (debit positive) or a typed error (`code`, field). Amounts are in EUR. Quantities and
hours have up to 6 decimals, unit costs and standards 6, values 2. `round(x)` is `MidpointRounding.AwayFromZero` at
the accounting currency's decimals (`Money.Round`), and `round6(x)` is the same at 6 decimals. Every command scenario
is also simulated: the simulation returns exactly what execute writes, including number previews, and writes nothing
(design rule 3). "The workers" are the costing worker (`inventory.costing`) and the production costing worker
(`manufacturing.costing`). In tests the in-memory kernel runs both to quiescence after each step, unless a scenario
says they are stopped.

## Increments

| Increment | Content | Needs | Scenarios |
| --- | --- | --- | --- |
| **M1: master data and standard cost** | Work centers with versioned rates; overhead rules; BOMs and routings with versions and certification; the production graph (per-item rows; cycles detected, not refused); costing method `standard`; cost versions, `standard-cost.set`, the roll-up, activation with revaluation (series `SV`); standard valuation of every stock posting, receipt reversals and O3 returns; purchase price variance on receipts and invoices; the manufacturing and inventory setup accounts; EE pack v17 (M1) | Costing part B, orders O1–O3 (all on main) | MF1–MF49, MF184, MF190–MF196 for its contracts |
| **M2: production orders, per-unit actual cost, reservations** | Production orders (create, change, release, cancel, close, reopen) with release/change/progress rows; consumption, time, output and their reversal (`production.backdated`); WIP with the cost object reference; the production cost stream and its worker (one notice mechanism, notice runs of one date, `pendingMinDate`); per-unit attribution (total first, split by element; direct and shared, planned share or equivalent units); provisional-then-actual output; standard variances shown continuously and settled per period (`production.settle-variances`); fixed overhead at normal capacity and abnormal loss (IAS 2.13, 2.16); **costing part C**: specific costing, take rows with paged forwarding, revaluations that follow the takes, O3 returns; average → FIFO method change; **lot dimensions** and **material reservations** [Villem]; the pending index and the close blockers; `cogs.adjustments`; Villem's long-order case; EE pack v18 (income statement by nature) | M1 | MF50–MF116, MF160–MF167, MF171, MF175–MF183, MF185, MF186, MF230–MF249 |
| **M3: co-products, by-products, multi-stage, metal doors** | Co-product BOMs per batch and BOM alternatives; joint cost allocation by sales value (versioned price list on the BOM), physical measure (area, volume, weight) or fixed ratio; by-products, scrap and remnants at a fixed value; over-output on co-product lines; standard co-products with order-level usage and efficiency; multi-stage chains; the minimal landed-cost charge and its credit memo; **late price differences forward for every method** (rule 2) [Villem]; the timber case; the metal door case [Villem] | M2 | MF117, MF118, MF120–MF139, MF168, MF250–MF256 |
| **M3b: cyclic production** [Villem] | Cycles in the production graph (strongly connected components, Tarjan with sorted keys); `returned` outputs; provisional values of cycle outputs; `cost.settle-cycle` solving each cycle's unit costs exactly per period; the `cost.cycle-unsettled` close blocker; the singular and negative cases with the fixed-value fallback; late costs and reversals in settled cycles; the `cost.cycles` and `cost.cycle` reads | M3 (multi-output BOMs) | MF210–MF229, MF260–MF267 |
| **M4: subcontracting** | Subcontract work centers; subcontract lines on purchase orders, linked to an operation of a production order; receipts and invoices of them as costs of the order; proposals | M2; orders O1 | MF140–MF149, MF169 |
| **M5: lot traceability** | Trace edges from every movement with a lot or serial; order-level genealogy; `lot.trace` forward and backward, paged, with `repeat` and `cycle` marks | M2 (consumption and output); orders O2 for shipments | MF150–MF159, MF170, MF182 |
| **#597 / #596: month-end settlement, WIP row** | The production period-end pass (`SettleEndedPeriodsAsync`, hosted every `ProductionCosting:PeriodEndPassInterval`); `production.wip` from the release on (*Amendment: month-end settlement and the WIP row*) | M2 | MF280–MF293 |
| **#598: late costs on closed orders** | A closed standard order is settled again at once after every `production.adjust-cost` (*Amendment: late costs on closed orders*) | #597 | MF294–MF304 |
| **#601: fixed overhead in the period-end pass** | The pass sends each ended month's first fixed overhead settlement (*Amendment: the first fixed overhead settlement in the period-end pass*) | #597, #598 | MF305–MF315 |

M4 and M5 are independent of each other and of M3 and M3b. Deferred past M5 (each also under *Not in this spec*):
**planning and MRP**, which have their own issue (aggregating demand, choosing between BOM alternatives such as
cutting patterns and remnants, availability along a timeline, purchase proposals), capacity planning and the planning
board, the shop floor terminal, sales-order reservations, lot status and quarantine, FEFO, the scanner, units of
measure conversion (Villem, 4 Dec), potency and active-ingredient quantities, rework orders, backflushing, write-downs
to net realisable value (#445), and the link from production orders to project WIP (IFRS 15).

## Comparison with SAP and BC

Villem asked for SAP's approach to be checked (4 Dec). These are the references used, and what was taken or left:

| Topic | SAP | Business Central | New Day | Why |
| --- | --- | --- | --- | --- |
| **Joint production** | Actual costs collect on the order header. An apportionment structure on the leading co-product gives equivalence numbers; a settlement rule generated from it distributes header costs to the co-product items (rule PP1; PP5 derives numbers from planned delivery quantities). Variances are calculated per co-product after costs are settled to the items. [Joint production][sap-joint], [special requirements][sap-joint-req], [costing co-products][sap-coprod] | Co-products are not supported in the standard product; partners add them | **Adopted:** joint cost collected on the order, an allocation weight per output (sales value, physical measure, fixed ratio) chosen on the BOM version and copied to the order, variances per co-product. **Different:** the allocation runs continuously as each cost arrives, not at a settlement run, and the last output takes the exact remainder | Same allocation semantics as SAP's equivalence numbers, without a period-end run |
| **By-products** | Credited to the order at a fixed price (net realisable value), which lowers the cost the co-products carry; fixed-price co-products are treated the same way. [Fixed-price co-product][sap-fixed] | Not supported | **Adopted** exactly: a by-product output at a fixed value per unit (0 allowed for scrap) reduces the shared cost | Standard practice, and it is also how recycled material avoids cost cycles (decision 24) |
| **Process orders and recipes** | Master recipes with operations and phases; material quantity calculation by formulas, including active ingredient proportion and batch characteristics. [Material quantity calculation][sap-mqc], [master recipe][sap-recipe] | Production BOMs with quantities per unit; no recipes | **Adopted:** co-product BOMs and routings per batch, scaled linearly to the order's number of batches. **Deferred:** phases (an operation is the finest step), formulas, potency and active ingredient | Potency needs lot attributes and characteristics, which are deferred with lot status (Villem, 4 Dec); linear scaling covers the timber and simple chemical cases (decision 27) |
| **Yield** | Planned versus actual yield; lower yield shows as quantity variances on the inputs | Scrap % on BOM and routing lines | Scrap % on BOM lines in the standard. Lower yield raises the actual unit cost (actual items) or shows as usage and efficiency variances (standard items). No separate yield variance type | Usage and efficiency already measure input per good unit (decision 21) |
| **Actual costing across levels** | The Material Ledger values materials at standard during the period and determines actual prices at period end, rolling price differences up level by level (purchase, intermediate, finished, COGS) using the actual quantity structure. Cyclic production is solved by iteration, and a cycle that does not converge is cut off, leaving its differences on the input. [Multilevel price determination][sap-ml-multi], [actual costing][sap-ml] | The adjust cost batch job forwards cost changes to the entries that consumed them, and to output of finished orders | **Continuous** instead of periodic: the costing workers forward every change to the movements that took the cost, through layers and orders, as it is posted (costing part C). Standard items are not revalued to actual (variances go to P&L), unlike SAP's actual costing. **Inside a cycle** the costs are periodic, as in SAP: one settlement per cycle and period | Villem wants each unit's actual cost when it is sold, not after period end. The same cent is reached without a period run, and the close only checks that the workers have caught up. A cycle has no "earlier" cost to forward from, so it needs a period's quantities, as SAP's does |
| **Cycles** | The Material Ledger finds cyclic production in the actual quantity structure and **iterates** the multilevel price determination until the price differences fall below a threshold or a maximum number of iterations is reached; what does not converge stays on the input | Loops are possible and handled by the adjustment's iteration limit | **Allowed** [Villem]: cycles are detected as strongly connected components (Tarjan, sorted keys) and **solved exactly** once per period: the unit costs of a cycle's items are the solution of a linear system, computed in rational arithmetic and rounded once. A singular or negative system blocks the close and falls back to fixed values only when a person or agent asks. Rework orders are deferred | Iteration stops at a tolerance, so its cents depend on the threshold, the iteration count and the order of steps. A direct solution gives one answer to the cent, which replays (decisions 24, 35–40) |
| **Long orders** | Periodic WIP or results analysis; WIP at target costs from confirmed operation quantities, or at actual costs for product cost by order. Delivered quantities settle; variances only at final delivery or technical completion. [WIP by period][sap-wip], [product cost by order][sap-pcbo] | Output at expected cost; actual cost and WIP clear only when the order is finished | Each output takes its share out of WIP when posted, at a provisional value, and the workers keep that share actual as costs arrive: by **planned share** (SAP's PP5 idea, planned quantities) or by **equivalent units** (reported progress, like WIP at target from confirmations). Close only settles what is left | Villem's case: one order a year, units sold one at a time (decision 13) |
| **Standard-cost variance timing** | Variances are calculated per order period by period and settled at period-end settlement; for partly delivered orders the delivered part is settled and the rest is WIP, and the final settlement follows final delivery or technical completion | Variances are posted when the order is finished (Finish order, then Adjust cost) | **Adopted SAP's periodic settlement** (B1): units in at standard; each unit's actual and variance shown continuously; `production.settle-variances` posts the delivered units' variances once per period, dated its end; the order's close settles the rest | The ledger stays stable within a period; the P&L shows variances in the period they arise; long orders are not held until final close |
| **PPV and standard revaluation** | Price control S: PPV at goods receipt and at invoice receipt (GR/IR); the costing run and the price release revalue stock when a new standard is released | Purchase variance entries at invoicing; the standard cost worksheet and "implement standard cost changes" revalue through a revaluation journal | **Adopted:** PPV at receipt and invoice with the vendor; activation of a cost version per item revalues stock on hand (series `SV`), simulated as a plan | The same two moments as SAP; one command per item keeps each revaluation small |
| **Variance categories** | Input side: input price, resource-usage, input quantity, remaining input; output side: mixed-price, output price, lot size; plus scrap | Material, capacity, subcontracted, capacity overhead and manufacturing overhead variances | Eight types: material usage (≈ input quantity), material cost (≈ input price and mixed price), labour and machine efficiency (≈ input quantity on activities), labour and machine rate (≈ input price on activities), overhead, subcontracting; abnormal loss is shown apart (IAS 2.16). No lot-size type: setup is spread per unit by the standard lot size and its difference shows as efficiency | Fewer types that still add up exactly; lot size and remaining input have no separate meaning without SAP's target-cost versions |
| **Batch where-used** | Top-down (usage) and bottom-up (origins) analysis in the batch where-used list, including production, process and subcontract orders and supplier batches. [Batch where-used][sap-bwu] | Item tracing, forward and backward | **Adopted:** `lot.trace` forward (usage, to customers) and backward (origins, to vendors), through production orders, paged | A recall needs both directions (Villem, 4 Dec) |
| **Genealogy granularity** | Order level, unless batch derivation is configured | Order level | Order level: every output lot of an order links to every input lot it consumed | Exact per-output genealogy needs the operator to name inputs per output; deferred (decision 30) |

[sap-joint]: https://help.sap.com/docs/SAP_S4HANA_CLOUD/4032610758dc437089f0c28320eec93f/753b77a7bb224b5dac3c80ebc0f57b13.html
[sap-joint-req]: https://help.sap.com/docs/SAP_ERP/6fe2dad9dab7486fb4469d13552824f2/8bef4453a10ae344e10000000a423f68.html
[sap-coprod]: https://help.sap.com/docs/SAP_S4HANA_ON-PREMISE/5e23dc8fe9be4fd496f8ab556667ea05/f295d7531a4d414de10000000a174cb4.html
[sap-fixed]: https://help.sap.com/doc/saphelp_nw70/7.0.31/en-US/35/6e4a3641aa3f85e10000009b38f982/content.htm
[sap-mqc]: https://help.sap.com/docs/SAP_ERP/0ceda61afeae4ec5a3bb021661b342e7/5584bf53f106b44ce10000000a174cb4.html
[sap-recipe]: https://help.sap.com/docs/SAP_ERP/0ceda61afeae4ec5a3bb021661b342e7/9741b753128eb44ce10000000a174cb4.html
[sap-ml-multi]: https://help.sap.com/docs/SUPPORT_CONTENT/ficontrolling/3361881286.html
[sap-ml]: https://help.sap.com/docs/SAP_ERP/56f7319a9048445eb86221af73cab72b/bcd6cc5340487214e10000000a174cb4.html
[sap-wip]: https://help.sap.com/docs/SAP_S4HANA_ON-PREMISE/5e23dc8fe9be4fd496f8ab556667ea05/73c73b53f831070be10000000a4450e5.html
[sap-pcbo]: https://help.sap.com/docs/SAP_S4HANA_CLOUD/4032610758dc437089f0c28320eec93f/01500bf05468400b873c792b38c44161.html
[sap-bwu]: https://help.sap.com/docs/SAP_S4HANA_CLOUD/32da8359c8ee4e8b8e8c5e15cacba5aa/64feb753128eb44ce10000000a174cb4.html

SAP Help pages render in the browser only; the statements above come from their indexed text, checked on 4 Dec 2026.

## Accounting policy (IAS 2 / Estonian RTJ 4 "Varud")

Villem, 4 Dec. Estonian RTJ 4 *Varud* follows IAS 2 on every point below, so the references are to IAS 2's
paragraphs (and IAS 8 for estimates). `docs/policies/inventory-costing-policy.md` is the one-page version for the
accountant or auditor. Each company adopts its own policy; New Day implements these rules.

| Rule in New Day | IAS 2 | How |
| --- | --- | --- |
| Inventory at the lower of cost and net realisable value | 9 | Cost by the rules below; write-downs to NRV are #445 (below) |
| Cost = purchase + conversion + other costs to bring the goods to their present location and condition | 10, 11, 15 | Receipts at the invoice cost; landed-cost charges (freight, duties) on the receipt's layer; conversion through WIP |
| **Specific (per-unit) cost** for units that are not interchangeable or are made for a specific project or customer | 23 | Method `specific` (a layer per serial or lot); per-unit attribution on production orders (direct costs to the named unit) |
| **FIFO or weighted average** for interchangeable goods; one formula for goods of a similar nature and use | 25, 26 | Methods `fifo` and `average` per item; the method locks once the item moves, and the only change is average → FIFO with a reason, a change in accounting policy with its reason recorded (IAS 8.14, 8.29(b)): prospective when immaterial (8.8), else at the FIFO opening value against opening equity (8.22); not a policy change when the item's use changed (8.16(a)); decision 31 |
| **Systematic allocation** of variable and fixed production overheads to conversion cost | 12 | Overhead rules per work center hour, % of material, per unit; labour and machine at work center rates |
| **Fixed overhead at normal capacity**; unallocated overhead expensed; in abnormally high production the amount per unit is reduced so that inventory is not above cost; variable overhead on actual use | 13 | `fixed` rules with normal capacity and their expense accounts; `production.settle-fixed-overhead` caps absorption at min(rate × H, F_actual × H / max(H, N)), so units never carry more than the actual fixed overhead (decision 56) |
| **Joint products** allocated on a rational and consistent basis (e.g. relative sales value); **by-products** that are immaterial at NRV, deducted from the joint cost | 14 | Co-product BOMs: `sales-value` (default for joint products), `physical`, `ratio`. By-products at a fixed value per unit as their NRV; a fixed value is a BOM version field, so the policy requires it to be reviewed periodically, and a by-product that is not immaterial is modelled as a co-product |
| **Excluded:** abnormal waste, storage (unless needed in production), administrative overhead, selling costs | 16 | Abnormal loss above the tolerance to `abnormalLossAccount`; storage, administration and selling are never absorbed (no rule may name them) |
| **Standard cost** is a measurement **technique** (not a cost formula), allowed when the results approximate cost; standards reflect normal materials, labour, efficiency and capacity, and are reviewed regularly and revised | 21 | Versioned standards rolled up from BOMs, routings and rates at normal capacity; variances settled per period to the P&L; `production.variances` shows how far standards are from actual. The policy requires a review at least once a year and a new cost version when variances are material. Capitalising variances into stock is not in this spec |
| Cost of goods sold recognised as expense when the revenue is recognised; write-downs and their reversals in the period they occur; unallocated overhead and abnormal amounts as expense | 34; 13, 16 | COGS at shipment; later adjustments of the same units through `CA` (below); the volume variance and abnormal loss stay in the P&L |
| **Late costs** (invoice price differences, landed costs, attribution of later order costs) replace the provisional cost in the open period; earlier periods are not restated. Invoices received after the year end that give evidence of the cost of goods bought before it are adjusting events | IAS 8.36–38 (a change in estimate, recognised prospectively); IAS 10.9(c) | `CA` entries dated in the open period; COGS adjustments of earlier sales shown as their own line (`cogs.adjustments`, MF185). The year end stays open until the purchase and charge invoices for it are in, or it is reopened |

**Lower of cost and net realisable value** (IAS 2.9, 28–33). Write-downs are designed in **#445**, a prerequisite
before the year end of any stock pilot. How they meet this spec, leaving the detail to #445:
- a write-down is a **separate** amount on the layer (or on the pool, for average), not a change of its base or R, so
  the per-unit actual cost stays visible and explainable;
- a later cost increase (R forwarded by the costing workers, a late price difference) still updates the unit's cost,
  but must not raise its carrying amount above the NRV last assessed: the part above goes to the write-down expense
  until a **new assessment** (IAS 2.33) says otherwise;
- a later cost decrease lowers the cost; the write-down is then re-measured at the next assessment;
- **standard streams** get the same separate amount beside round(Q × standard), so the standard value rule is
  unchanged;
- a **cycle settlement** changes cost only: it never overwrites or releases a write-down.

**IFRS 18.** From 2027 IFRS 18 replaces IAS 1 and renames IAS 8 (*Basis of Preparation of Financial Statements*),
moving some paragraphs; the IAS 8 references here are to the 2024 text and are re-verified when a company first
reports under IFRS 18.

**Made to order versus inventory** (IFRS 15.35–37). Units built for one customer under a contract whose performance
obligation is satisfied over time are not inventory: their revenue and cost are recognised over time, which is the
Projects module's WIP and percentage of completion. Manufacturing handles inventory (goods made for stock or for a
customer order satisfied at a point in time, at shipment). Linking a production order to a project, so that its cost
goes to the project's WIP instead of stock, is deferred (*Not in this spec*).

## Model

### Module and dependencies

- A new module, **`NewDay.Modules.Manufacturing`**, holds work centers, overhead rules, BOMs, routings, the
  manufacturing setup, production orders and their postings, the production cost stream and its worker, the
  roll-up command and the read models of these. It depends on the contracts of Finance, Inventory and Orders. None of
  them depends on it, so a reseller runs without it.
- **Inventory** gains what any stock-keeping company may use without manufacturing: the `standard` and `specific`
  costing methods, cost versions with `standard-cost.set` and `standard-cost.activate`, purchase price variance,
  costing part C (revaluations and cost notices) and lot traceability.
- **Orders** gains subcontract lines on purchase orders (M4), the landed-cost charge on purchase invoices (M3) and the
  standard-item rules on receipts and invoices (M1).
- **Kernel.** A journal line gains an optional, generic **cost object reference** (`JournalLine.CostObject`,
  `CostObjectRef(Kind, Id)`, like `PartyRef`), stored in nullable columns like the stock reference. Manufacturing
  uses kind `production-order` with the order no.: the **production reference** in this spec. Projects' WIP can use
  the same field later with its own kind. `explain` totals an account by cost object. This makes "WIP = cost not yet
  attributed" checkable per order (decision 15).
- **Country-neutral.** Nothing names a country, authority or format. Accounts come from setups that a country pack
  fills (*Localization*).

### Setup and accounts

**`manufacturing.set-posting-setup`** (`SetManufacturingPostingSetup`) takes `productGroup` (of the order's output
item) and these accounts. The record is `manufacturing-posting-setup/{company}:{productGroup}`, versioned. Scope
`manufacturing.setup`.

| Field | Use | Rules |
| --- | --- | --- |
| `wipAccount` | Work in progress | Exists, not blocked, **no direct posting** (`manufacturing.account-allows-direct-posting`), no use other than `wip` in `account.uses` (`account.in-use`; one WIP account may serve several product groups, so a repeated `wip` use is allowed), locked once set (`manufacturing.account-locked`). Manufacturing provides it to `account.uses` with use `wip`, from the append-only row `manufacturing-account-uses/{company}` |
| `materialUsageVarianceAccount`, `materialCostVarianceAccount`, `labourRateVarianceAccount`, `labourEfficiencyVarianceAccount`, `machineRateVarianceAccount`, `machineEfficiencyVarianceAccount`, `overheadVarianceAccount`, `subcontractingVarianceAccount` | The eight variance types (*Variances*) | Exist, not blocked, direct posting allowed. May be one and the same account |
| `costDifferenceAccount` | The reversal difference of a closed actual-cost order with a good output (*Reversal difference*), and what a cycle settlement on fixed values leaves (*Cyclic production*). An order closed with no good output posts to `abnormalLossAccount` (E1). *(#910, decided by the decision lead, 22 Dec 2026)* | Same |
| `abnormalLossAccount` | Abnormal scrap, labour and overhead above the tolerance (IAS 2.16) | Same |

**`manufacturing.set-settings`** (`SetManufacturingSettings`), one record per company: `capitalisationAccount`
(optional), `appliedLabourAccount` and
`appliedMachineAccount`, the **absorption** accounts that time postings credit (contra-expense: payroll and machine
costs stay on their own expense accounts, and the absorption account takes back what went into WIP, so their sum is
the period's under- or over-absorption). Overhead rules name their own absorption account.

**Inventory posting setup** (`inventory.set-posting-setup`) gains two optional accounts, required for a group that
has a standard item (`inventory.standard-accounts-missing` on the posting, args `productGroup`, suggesting
`inventory.set-posting-setup`):
- `purchasePriceVarianceAccount` (PPV);
- `standardRevaluationAccount`, the offset of activation;
and one optional account for an income statement **by nature** (review M10 and J1, decisions 66 and 73):
- **`productionConsumptionAccount`** (expense, direct posting allowed). When set on an item's group, every value that
  moves between that item's stock and WIP also posts a **by-nature pair** of the same amount, so the P&L by nature
  sees it:
  - a **consumption** of the item (the posting, its reversal, a costing worker's `CA`, part C on the take, a cycle
    settlement): this account debit, the manufacturing settings' **`capitalisationAccount`** credit;
  - an **output** of the item (a `returned` output, a remnant or by-product in a GOODS group, a cycle output), its
    reversal and every later change of its value (workers, cycle settlement): the **reverse pair**, capitalisation
    debit, this account credit.
  The movement line carries both accounts, copied at posting, so the posters need no Manufacturing read. A
  consumption or output posting that needs the pair while the settings have no capitalisation account is refused
  `production.capitalisation-account-missing` (suggesting `manufacturing.set-settings`). The pair nets to 0 in the
  P&L; it shows material used by nature, and its capitalisation into WIP beside labour's. Without it (the scenario
  givens) these postings are WIP against inventory only.
- **Subcontract services** (M4) are bought into WIP against GRNI, so they have no P&L line either: when the
  capitalisation account is set, a subcontract receipt and its invoice difference also post the pair
  services account (the order setup's price-difference account of the line's product group; 4000 in the EE pack)
  debit, capitalisation credit.

A WIP legacy balance (lines without a production reference) is the setup warning `manufacturing.unreferenced-balance`
(args `account`, `balance`), from `explain`; no handler reads a balance.

### Work centers and overhead rules

**`work-center.create`** / **`work-center.update`** (`CreateWorkCenter`, `UpdateWorkCenter`), record
`work-center/{company}:{code}`, versioned. Fields:
- `code` (the item alphabet, ≤ 20), `name` (required, ≤ 100), `blocked`;
- `kind`: `internal` (default) or `subcontract`, fixed at creation. A subcontract work center has `vendorId` (exists,
  not blocked) and no rates;
- `rates`: a list of rate versions, each with `validFrom`, `labourRate` and `machineRate` (≥ 0, 6 decimals, per hour,
  in the accounting currency). A new version is added with a later `validFrom`; earlier versions are never changed
  (`work-center.rate-version-past`, when `validFrom` is not after the last one). The rate on a date is the version
  with the greatest `validFrom` on or before it (`work-center.no-rate`, args `date`, when none);
- `dimensions`: the work center's dimension values, put on its absorption lines.

**`overhead-rule.set`** (`SetOverheadRule`), record `overhead-rule/{company}:{code}`, versioned, each version with
`validFrom`:
- `basis`:
  - `work-center-hour`: `rate` per hour of the operation's time at `workCenterCode`, element `manufacturing-overhead`;
  - `material-percent`: `rate` % of the provisional value of material consumed, element `material-overhead`;
  - `per-unit`: `rate` per unit of good output, element `manufacturing-overhead`;
- `scope` (for `material-percent` and `per-unit`): `itemNo` or `productGroup` of the order's **primary output** (the
  first output line of the BOM);
- `absorptionAccount`: exists, not blocked, direct posting allowed;
- `behaviour` (`work-center-hour` only): `variable` (default) or **`fixed`**. A fixed rule has a **normal capacity**:
  `normalCapacityHours` per month (> 0, 6 decimals), versioned with the rule. Its `rate` is meant to be the budgeted
  fixed overhead ÷ normal capacity (IAS 2.13), and it names its **`expenseAccounts`** (1–20 accounts where that fixed
  overhead is incurred: depreciation, rent, supervision) with an optional dimension filter; *Fixed overhead at normal
  capacity* says what happens when actual hours or actual cost differ.

The same rules apply in the roll-up (valid on the cost version's effective date) and when cost posts (valid on the
posting date), as the design doc says. Several rules may apply; their amounts add up.

### BOMs and routings

**BOMs** are keyed by their output item and an **alternative**: `bom/{company}:{itemNo}:{alternative}` (alternative
code in the item alphabet, ≤ 10, default `1`), each a stream of **versions**. Alternatives are different ways to make
the same item, such as cutting patterns (MF250–MF256). The item's `defaultBomAlternative` (default `1`) is used by the
roll-up and by orders that name none; `production.create-order` takes an optional `bomAlternative`. Choosing between
alternatives automatically is planning, deferred to the MRP issue.
- **`bom.save-version`** (`SaveBomVersion`) creates or replaces a **draft** version: `itemNo`, `versionCode` (item
  alphabet, ≤ 20), `validFrom`, `kind` (`standard` or `co-product`), and lines.
  - **`standard` kind:** quantities are per **one unit** of the item. Each line has `componentItemNo`, `quantityPer`
    (> 0, 6 decimals), `scrapPercent` (0–100, 2 decimals: the **normal** scrap, part of the unit cost), an optional
    **`abnormalTolerancePercent`** (0–100, 2 decimals, default 0: how far consumption may exceed the normal before the
    excess is abnormal loss, IAS 2.16) and an optional `locationCode`.
  - **`co-product` kind:** quantities are per **batch**. `inputs` (as above, per batch) and `outputs`, each with
    `itemNo`, `quantityPerBatch`, `role` (`co-product`, `by-product` or **`returned`**), and for a by-product
    `fixedValue` per unit (≥ 0; 0 for scrap). A **returned** output gives back part of a consumed component in another
    form (spent solvent from the solvent): it names `returnsComponent`, an input line of the BOM, and is valued at that
    component's unit cost in the order (*Cyclic production*). Any output may have **`provisionalUnitCost`** (≥ 0, 6
    decimals), used only when the output is in a cycle; a `standard` kind BOM has it on the version. The first output is the primary output and is the BOM's own item (`bom.primary-output`). The
    version also has `allocation`: `method` (`sales-value`, `physical` or `ratio`, default `physical`) and per
    co-product a `weight` per unit (`physical`: a measure per unit, for example m³ or kg; `ratio`: any weight; default
    1). For `sales-value`, `priceList` is a list of versions, each with `validFrom` and a price per unit per co-product.
- **`bom.certify`** (`CertifyBomVersion`) makes a draft immutable and usable. It refuses:
  - a version whose new edges would put a `fifo` or `specific` item into a cycle of the production graph
    (`bom.cycle-method`, args the item and the path), below;
  - a `returned` output whose `returnsComponent` is not one of its inputs (`bom.returned-component-invalid`);
  - a blocked or unknown component (`item.blocked`, `item.not-found` on the line);
  - for `co-product`, no co-product with weight > 0 (`bom.no-co-product`), or a by-product without `fixedValue`.
- **`bom.close-version`** stops a certified version being chosen for new orders. Orders already made keep it.
- The version used on a date is the **certified, not closed** version with the greatest `validFrom` on or before it.

**Routings** work the same way: `routing/{company}:{itemNo}`, `routing.save-version`, `routing.certify`,
`routing.close-version`. A version has `standardLotSize` (> 0, default 1; for a co-product BOM the batch) and
operations, each with:
- `operationNo` (1–9999, unique), `workCenterCode`, `description`;
- for an internal work center: `setupHours` and `runHours` (≥ 0, 6 decimals; run hours per unit, or per batch for a
  co-product routing), `crewSize` (≥ 0, default 1; labour hours = operation hours × crew size) and
  `abnormalTolerancePercent` (0–100, default 0, *Abnormal loss*);
- for a subcontract work center: `subcontractPrice` per unit (or batch), and no hours.

A routing is optional. An item made without operations has none.

**The production graph** is a set of sync-projection rows, one per item (review M13),
`production-graph-item/{company}:{item}`: the item's edges "made from" and "used in" that a certified BOM or a posted
consumption has ever created, and its cycle key. A consumption reads only its component's row (a value read) to see
whether the edge exists; ordinary postings never conflict on it. A certification or consumption that **adds** an edge
walks the rows reachable from it (version reads), recomputes the cycles of the affected component and writes the rows
it changes. That is O(items reachable), and only when an edge is new. A co-product order makes an edge from each input to each co-product, and from
the returned component to a `returned` output; by-products get no edge (their value does not depend on cost).

**Cycles are allowed and detected** [Villem] (decision 24). Whenever the row gains an edge, the command recomputes its
**cycles**: the strongly connected components of the graph restricted to items that are **not `standard`** (a
standard item's value is a constant, so it cuts every cycle through it). It uses Tarjan's algorithm with the nodes
sorted by item no. and each node's edges sorted by item no., so the components, their order and their keys never
depend on insertion order. A component with two or more items, or one item with an edge to itself, is a **cycle**;
its key is its lowest item no. The row stores each cycle's key, members and **formation date** `formedOn` (the
`validFrom` of the certifying BOM version, or the posting date of the consumption, whose edge closed the loop; on a
merge, the date of the edge that merged them, which becomes the new key's formation date), and every member item's
cycle key. Cycle activity, settlements and the previous-period check count only from the period of `formedOn`
(review A1, decision 84). Every
member must be `average`: an edge that would put a `fifo` or `specific` item into a cycle is refused
(`bom.cycle-method` at certification, `production.cycle-method` at consumption, args the item and the path), and
`item.update` refuses to change a member to `fifo` or `specific` (`item.cycle-method`). Costs never forward around a
cycle continuously; each cycle is **settled** per period (*Cyclic production*).

### Standard cost (Inventory)

**The method.** `item.create` and `item.update` accept `costingMethod` `standard` (and `specific`, below). The method
locks once the item has moved, as before, with one exception (review M12, decision 31):

**`item.change-costing-method`** (`ChangeCostingMethod`, M2, `[RequiresReason]`, scope `inventory.setup`):
`itemNo`, `postingDate`, `to` = `fifo`. Only from `average` (`item.method-change-not-supported`, args `from`, `to`).
For each stock stream of the item it writes a quantity-0 **`method-change`** movement that closes the pool and opens
**one layer** at the stream's current quantity and value; with `openingValue: carrying` nothing posts to the ledger.
Refused when a stream has cost
pending (`cost.pending`, the change needs a settled pool), before a stream's last movement (`stock.backdated`), in a
closed period, or for a cycle member (`item.cycle-method`). `openingValue` (`carrying`, the default, or `fifo`)
chooses the layer's value: with `fifo` the layer opens at the FIFO value of `item.costing-method-change-effect` and the
difference posts (stock reference) against `restatementAccount` (required then, `item.restatement-account-required`;
an equity account, `item.restatement-account-invalid`; the company's opening retained earnings, IAS 8.22), because inventory accounts
take no general journal. `openingValue: fifo` needs `postingDate` on the **first day of a financial year**
(`item.restatement-date-invalid`, args `date`, `yearStart`), so the restatement adjusts that year's opening balance;
New Day does not restate comparatives; when the effect is material the company restates them in its financial
statements outside New Day, from the FIFO values at the earlier dates that `item.costing-method-change-effect` gives
for any `date` (review J5 and minor, decisions 77 and 88). Its
compensating command **`item.reverse-costing-method-change`** (`[RequiresReason]`) restores `average` and **reverses
the restatement entry** exactly, while no stream of the item has moved since (`item.moved-since-method-change`). This lets an item that has already moved as `average` become an actual-cost
output.

A late cost that is booked after the change, for goods received before it, is shared as for an average item up to the change; the part of
the goods on hand then goes to the layer the change opened (`costing.md`, erratum #932).

**Cost versions.** **`standard-cost.create-version`** (`CreateCostVersion`): `code`, `description`, `effectiveDate`.
Record `cost-version/{company}:{code}`. Scope `standard-cost.manage`.

**Per item.** `standard-cost/{company}:{itemNo}` holds the item's entry in each version and which version is
**active**. An entry has the **elements** (material, material-overhead, labour, machine, manufacturing-overhead,
subcontracting; 6 decimals each; the total is their sum), its source (`set` or `roll-up`), and for a rolled-up item
its **cost sheet** (below).
- **`standard-cost.set`** (`SetStandardCost`): `versionCode`, `itemNo`, `elements`. It works on any item. For an item
  that is not `standard` it records a **planned cost**, which roll-ups use for components. An entry of an active
  version cannot change (`standard-cost.version-active`).
- **`standard-cost.roll-up`** (Manufacturing, `RollUpStandardCost`): `versionCode`, `itemNos` (1–500). It computes
  every made item in the BOM trees of the named items, in production-graph order (components first), and writes
  their entries through Inventory's public `StandardCosts.Write` API. Entries set by hand are used as they are and not
  rolled. The BOM and routing are the versions valid on the version's effective date.

**The roll-up of one item** (standard BOM), per unit, each element rounded once with `round6`:
- **material** = Σ components `quantityPer × (1 + scrap% / 100) × c`, where c is the component's cost: its entry in
  this version, else its active standard, else refused `standard-cost.component-cost-missing` (`itemNos`, args `item`,
  `version`, suggesting `standard-cost.set`).
- **material-overhead** = Σ `material-percent` rules × material.
- per internal operation, **hours** h = setupHours / standardLotSize + runHours:
  - **labour** += h × crewSize × labourRate;
  - **machine** += h × machineRate;
  - **manufacturing-overhead** += h × Σ `work-center-hour` rate of its work center;
- per subcontract operation, **subcontracting** += subcontractPrice;
- **manufacturing-overhead** += Σ `per-unit` rules;
- rates are those valid on the effective date.

The entry stores the **single-level** elements (a component's whole cost is material at this level) and the
**rolled-up** elements (a component's elements kept by kind). Inventory value and variances use the single level;
reports use either. The **cost sheet** stores per component the quantity per unit (with scrap) and unit cost, and per
operation h, crew size and the rates. Variances are computed from it.

**The roll-up of a co-product BOM**, per batch: the joint cost J_e per element is computed as above with per-batch
quantities, minus the by-products' fixed values (from material). Each co-product i with weight per unit u_i (the price
on the effective date for `sales-value`) and quantity per batch n_i gets `round6(J_e × u_i × n_i / Σ_j u_j × n_j / n_i)`
per unit and element.

**Activation.** **`standard-cost.activate`** (`ActivateStandardCost`): `itemNo`, `versionCode`, `postingDate`, scope
`standard-cost.activate`. It makes that version's entry the item's active standard from `postingDate`.
- Refusals: not a standard item (`standard-cost.not-standard-item`); no entry (`standard-cost.entry-missing`);
  `postingDate` before the version's effective date (`standard-cost.before-effective`); already the active version
  (`standard-cost.already-active`); before the latest movement of any of the item's stock streams
  (`stock.backdated`); a closed period.
- **Revaluation.** For each of the item's stock streams (from `stock.directory`, read with `Get`) with quantity Q and
  value V, it posts a **`standard-revaluation`** movement (quantity 0, valuation `revalue`) of round(Q × new) − V,
  against the group's `standardRevaluationAccount`. Zero is left out. The entry has a number from series **`SV`**.
- Activating an earlier version again is the compensating command. With no movement in between it restores every
  value to the cent.
- An item may be activated without stock: the first activation of a new standard item posts nothing.

**A standard item's value rule.** For a standard item, every stock line is valued so that the stream's value after it
is **exactly round(Q_after × s)**, where s is the active standard: value = |round(Q_after × s) − V_before|. Whatever
the line's counterpart expected differs from this by Δ:

| Line | Counterpart | Δ goes to |
| --- | --- | --- |
| Purchase receipt, stock receipt with `unitCost`, opening receipt | The stated or order value | `purchasePriceVarianceAccount`, with the vendor as party on purchase receipts |
| Stock receipt without `unitCost`, count surplus | — (valued at the rule) | — |
| Issue, shipment, consumption, transfer-out, count shortage | The line's own value | — |
| Transfer-in | The transfer-out's value | The inventory adjustment account |
| Reversal of a purchase receipt | GRNI at the receipt's value, and the receipt's PPV reversed exactly as posted | Only a rule difference since the receipt (the standard changed in between) goes to the inventory adjustment account (review M6; MF43) |
| Reversal of another line with an offset (stock receipt, issue, consumption, output, count) | The reversed line's value | The inventory adjustment account. A transfer's reversal is a transfer pair, as above |
| Purchase return (O3) | GRNI at the receipt's or invoiced value | `purchasePriceVarianceAccount`, with the vendor |
| Sales return (O3) | The shipment's value for the returned share (`follows`) | The inventory adjustment account |
| Output of a production order | — (valued at the rule, credited to WIP at the same value) | — |

A count surplus of a standard item may not state `unitCost` (`count.unit-cost-standard`). A posting of a standard
item without an active standard is refused `item.standard-cost-missing` (`lines[i].itemNo`, suggesting
`standard-cost.activate`). The costing worker treats a standard stream as an average pool whose every line's actual
cost is its provisional value, so its adjustments are always 0 (costing change C-M1).

**PPV on purchase invoices.** For a standard item, the matched invoice's difference D = A − C goes to the PPV account
(the slot `purchase.receipt-match` returns it as the line's price-difference account), and no price-difference stock
movement is made. So PPV = (receipt value − standard) + (invoice − receipt value), the design doc's "purchase price"
variance.

### Lot dimensions (Inventory, M2)

Villem, 4 Dec: lots can carry **measured attributes**. They are plain fields, not unit conversion (decision 28).
- `item.create` and `item.update` gain **`lotAttributes`**, a subset of `width` (mm), `thickness` (mm), `length` and
  `weight` (kg), only for lot-tracked items (`item.lot-attributes-need-lots`), and **`lengthIsQuantity`** (default
  false): the item's quantity is its length, as for a coil stocked in running metres (unit `M`).
- The inbound line that **creates** a lot (purchase receipt, stock receipt, opening receipt, count surplus, output,
  sales return) gives `lotAttributes`, every attribute of the item, ≥ 0 with 6 decimals (`lot.attributes-required`,
  args `missing`). A later inbound line of the same lot may leave them out, or must repeat them exactly
  (`lot.attributes-conflict`). The record `stock-lot/{company}:{item}:{lot}` keeps them, versioned.
- **Remaining length.** With `lengthIsQuantity` it is the lot's quantity on hand, so every consumption, issue or
  shipment of the lot reduces it. Otherwise outbound lines of the lot may state `lengthUsed` (≥ 0), and the lot record
  keeps `remainingLength` = length − Σ `lengthUsed` (refused below 0: `lot.length-exceeded`; the outbound posting then
  reads and writes the lot record with a version read).
- A **remnant** is a new lot made by an output line (a by-product strip, an offcut coil) with its own
  `lotAttributes`.
- **`lot.correct-attributes`** (`CorrectLotAttributes`, `[RequiresReason]`, scope `inventory.setup`) corrects width,
  thickness, weight or length as received: a new version, the history kept; no value changes.
- **`stock.lots`** (`?itemNo&locationCode&widthMin&widthMax&thicknessMin&thicknessMax&lengthMin&weightMin&weightMax
  &availableOnly&limit&after`; **`itemNo` required**, `query.parameter-required`, and it may be a list of up to 20 item
  numbers, whose index ranges are merged by width key; decision 79): lots of the items with quantity on hand, their attributes, remaining length, reserved and available quantity. `lengthMin` compares the remaining length
  on hand; with `availableOnly=true` on a `lengthIsQuantity` item it compares the available quantity. A list index
  `stock-lot-index/{company}:{item}:{widthKey}:{lot}` orders them by width; `widthKey` is the width in micrometres as a
  12-digit zero-padded integer, so ordinal order is numeric order and a width range is an index range; a width
  therefore has at most 3 decimals in mm (`lot.attributes-invalid`, args `width`).
  `lot.correct-attributes` that changes the width deletes the old index entry and writes the new one in the same
  commit; the other filters are applied while scanning, at most 10 × limit entries per page, and the cursor goes
  on from where the scan stopped. So a page reads O(page) states. Example: `widthMin=1000&lengthMin=3`.

### Material reservations (Inventory and Manufacturing, M2)

Villem, 4 Dec: a released production order **reserves its inputs**, so two orders cannot count on the same coil.
Sales-order reservations stay deferred (orders open question 6).
- **What is reserved.** Per component line, at its location: a quantity of the item, optionally of one **lot** (or
  serials). The stock stream `stock/{company}:{item}:{location}` keeps the reserved total and the reserved quantity per
  lot; each reservation is a row `reservation/{company}:{item}:{location}:{order}:{line}` (list index for the reads).
- **Available** = on hand − reserved, per item and location, and per lot = lot on hand − reserved for that lot.
- **`production.release-order`** reserves, per component line, by `manufacturing.reserve-material`, whose built-in rule reserves min(expected − consumed, available) (#549, [reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md)); the rest is the
  line's **shortage**, shown on the order and in availability. Release never fails for want of stock.
- **`production.reserve`** (`ReserveProductionMaterial`, scope `production.order`): `orderNo`, `componentLineNo`,
  `quantity`, `lot` or `serials` (optional). It sets the line's reservation to the quantity, replacing what it had. It
  refuses a draft or closed order (`production.order-not-released`, `production.order-closed`), more than the line's
  open quantity (`reservation.over-expected`, args `open`), and more than is available at the location, or of that
  lot (`reservation.unavailable`, args `available`). **`production.release-reservation`** sets a line's reservation
  to 0.
- **Own consumption.** A consumption for the order may take what is available **plus the line's own reservation**, per
  lot: of lot X, available(X) + the line's reservation of X + its reservation of no lot.
- **Released by use.** A consumption for the order lowers its line's reservation by the quantity consumed, in this
  order: the part reserved for the consumed lot, then the part reserved for no lot, then the parts reserved for other
  lots in ordinal lot order (a different-lot consumption still means the line needs less). `production.close-order` and `production.cancel-order` release all of the order's reservations;
  `production.reopen-order` reserves again as release does, by the same rule, and so does raising a reservation on
  `production.change-order` (#549). `production.material-reserved` carries the `rule`. `production.change-order` lowers a line's reservation to
  its new open quantity and raises it only within what is available. **Reversals** (the re-reserving is not built; see
  [*Known limits*](reservation-due-date-numbering-rules.md#known-limits)): reversing a consumption reserves
  the quantity again, for the reversed lot if the line's reservation named lots, else for no lot, up to the line's
  open quantity and within what is available; reversing an output changes no reservation.
- **Everyone else respects it.** Any other outbound line (shipment, issue, transfer, purchase return, another order's
  consumption) may take only what is available: `stock.reserved` (`lines[i].quantity`, args `onHand`, `reserved`,
  `available`). A count is authoritative: a count shortage below the reserved quantity posts, and the same commit
  **reduces the stream's reservations deterministically** until reserved ≤ on hand, per lot and in total: first the
  reservations of the counted lot, then those of no lot, each newest first by the reservation's **creation
  sequence** (a number the stock stream gives each reservation row when it is created; decision 78). The reduced quantities become shortages (the warning `reservation.short` on the orders), so
  0 ≤ reserved ≤ on hand always holds.
- **Concurrency.** Every reservation change writes the stock stream with a version read, like a stock movement. So two
  orders reserving the last coil serialise: the loser reruns and is refused `reservation.unavailable`, or, on release,
  gets a smaller reservation and a shortage (MF239, MF240).
- **Reads.** `stock.reservations` (`?itemNo&locationCode&orderNo`), and `item.availability` gains
  `reservedForProduction`: available = on hand − reserved for production − on sales orders.

### Production orders

**`production.create-order`** (`CreateProductionOrder`) draws a number from **`MO`** (not gapless) and writes
`production-order/{company}:{no}` version 1, status `draft`. Scope `production.order`. Fields:
- `itemNo` (the BOM's item; a standard BOM's output, or a co-product BOM's primary output), `locationCode` (output
  and default component location), `startDate`, `dueDate` (optional), `dimensions` (optional);
- `quantity` for a standard BOM, or `batches` for a co-product BOM (> 0, 6 decimals; whole for serial outputs);
- `sharing`: `planned` (default) or `equivalent-units` (*Attribution*);
- `allocation` (co-product orders): optional override of the BOM's method and weights.

It copies, from the versions valid on `startDate` (`production.bom-missing` when there is no certified BOM; routing
optional):
- **components**: line number, item, location, expected quantity = quantityPer × (1 + scrap%) × quantity (or per
  batch × batches);
- **operations**: number, work center, expected hours, crew size, subcontract price;
- **outputs**: one line for a standard BOM (the item, the quantity); for a co-product BOM, each output with
  quantity per batch × batches, role, weight u (and fixed value for by-products).

An output item that is not `standard` must be `fifo` or `specific` (`production.average-output`, on `itemNo`):
continuous per-unit cost needs layers (decision 16). The exceptions: an output item that is a **member of a cycle**
(an `average` item), valued by the cycle settlement, not by continuous attribution (decision 36); and a **`returned`**
output, which is valued at posting and fixed like a by-product (decision 62).

**`production.change-order`**: quantities, dates, components and operations, as a whole new list (as
`purchase.change-order`); while draft or released. Quantity may not go below what was output
(`production.quantity-below-output`). Every change is a version.

**`production.release-order`** sets `released`. For a standard output item it records the **cost sheet** of the
active standard version as the order's snapshot (`item.standard-cost-missing` when there is none). For an actual-cost
output it records the planned unit costs used for co-product weights (*Attribution*). It also snapshots the
**manufacturing posting setup** of the output's product group (WIP, variance and cost difference accounts), so a later
change of the item's group or of the setup never splits one order's WIP over two accounts (`manufacturing.setup-missing`
when there is none). It reserves the components (*Reservations*).

**What the production cost stream needs is on its own rows** (review M2). `production.release-order`,
`production.change-order` and `production.report-progress` each write a production movement row (kinds `release`,
`change`, `progress`) carrying everything `production.adjust-cost` needs: per output line the planned quantity,
weight u, role, fixed value and `returnsComponent`; the sharing method; the allocation and, for `sales-value`, the
prices valid on the release date; the cost sheet snapshot; the posting setup snapshot; the reported progress. So the
production costing worker never reads `production-order/…`.

**`production.cancel-order`** (`[RequiresReason]`): only with no posting ever (`production.order-has-postings`,
suggesting `production.close-order`). Final.

**`production.close-order`** (`[RequiresReason]`), and **`production.reopen-order`** (its compensating command): see
*Close and reopen*.

### Production postings

Every production posting is a document numbered from **`MP`**, in `production-posting/{company}:{no}`. It appends
`production.posted` to the order stream (version read, so all postings of one order serialise) and writes the
**production movement row** `production-movement/{company}:{order}:{version}`, immutable, which the production cost
stream reads as costing reads stock movement rows. Postings need status `released` (`production.order-not-released`,
`production.order-closed`), a date on or after the order's `startDate` (`production.posting-before-order`), a date on
or after the order's last posting, release, change, progress or close row (**`production.backdated`**, args
`lastDate`; so dates never go backwards within an order, as `stock.backdated` does for a stock stream) and an open
period. Scope `production.post`.

**Any cost line may name a unit** with `forUnit`: `{itemNo, lot}` or `{itemNo, serial}`, an output item of the order
with that tracking (`production.unit-invalid`). The unit need not be output yet.

**`production.post-consumption`** (`PostProductionConsumption`): `orderNo`, `postingDate`, lines with
`componentLineNo` or `itemNo` (an **unplanned** component), `quantity`, `locationCode`, `bin`, `lot`, `serials`,
`forUnit`.
- Stock: an outbound movement through `StockPostings.Outbound`, kind **`consumption`**, valuation `outbound`, with the
  production reference on the movement line and the **WIP account with the production reference as its adjustment
  offset**. So the costing worker follows each line's actual cost into WIP.
- A component that is an output item of the order is refused `production.component-is-output`, unless that output
  is `returned` from it. A consumption whose new edge would put a `fifo` or `specific` item into a cycle is refused
  `production.cycle-method`.
- **Material overhead:** each `material-percent` rule adds round(rate% × Σ the posting's material values), against
  its absorption account.
- **Entry** (document no. = MP number): WIP debit per element and unit, with the production reference and the
  order's dimensions; inventory credit per line with the stock reference; absorption credits.

**`production.post-time`** (`PostProductionTime`): `orderNo`, `postingDate`, lines with `operationNo`, `hours` (the
operation's time at the work center), `labourHours` (default hours × crew size), `quantity` (units through the
operation, optional), `forUnit`.
- Values: labour = round(labourHours × labourRate); machine = round(hours × machineRate); overhead =
  round(hours × Σ `work-center-hour` rates); rates valid on the posting date.
- Refusals: `production.operation-not-found`; `production.operation-is-subcontracted`; `production.hours-invalid`
  (both 0 or negative).
- **Entry:** WIP debits per element (labour, machine, manufacturing-overhead) against `appliedLabourAccount`,
  `appliedMachineAccount` and the rules' absorption accounts, with the work center's dimensions.

**`production.report-progress`** (`ReportProductionProgress`): `orderNo`, `postingDate`, `progress` (0–1, 6 decimals):
how complete the order's unfinished planned output is, as a fraction. Only on `equivalent-units` orders
(`production.progress-not-used`). No entry; it changes how shared cost is attributed.

**`production.post-output`** (`PostProductionOutput`): `orderNo`, `postingDate`, lines with `outputLineNo` (default
the first), `quantity`, `bin`, `lot`, `lotExpiry`, `serials`.
- **Over-output.** A `co-product`, `by-product` or `returned` line may output more than planned: yields vary by nature,
  and W_rem floors at 0. A standard BOM's output line allows planned × (1 + `overOutputTolerancePercent` / 100), a
  BOM version field (0–100, 2 decimals, default 0), copied to the order. Beyond that: `production.over-output` (args
  `planned`, `output`, `requested`, `allowed`, suggesting `production.change-order`).
- **`per-unit` overhead** is applied first: rate × quantity, WIP debit against the absorption account.
- Stock: an inbound movement, kind **`output`**, with the production reference:
  - a **standard** item: valuation `stated` at the standard value rule; the WIP credit is the same value, split by
    element as round(q × s_e) for every element but material, and material taking the rest;
  - a **by-product**: valuation `stated` at round(q × fixedValue);
  - a **cycle output** (an output item that is a member of a cycle, including `returned` outputs into a cycle):
    valuation `stated` at its provisional value (*Cyclic production*); only the cycle settlement changes it;
  - a **`returned` output outside any cycle**: valuation `stated` at round(q × the returned component's unit value in
    the order at posting), **fixed like a by-product** (review M6, decision 62): later changes of the component's
    cost stay with the order's other outputs. So a `returned` output may be an `average` item
    (`production.average-output` does not apply to it);
  - any other item: valuation `stated` at the **provisional value** below. That value is the output line's **base**
    in the item's stream: `cost.adjust` posts nothing for it and never waits on the production stream. Every later
    change arrives from the production stream as a cost notice, which the layer records as R (costing part C).
- **Entry:** inventory debit (stock reference) against WIP credit (production reference).

**Provisional value of an actual-cost output** is the attribution formula (*Attribution*) applied to the posted
values on the order stream, for this line only, floored at 0 and capped at the posted WIP balance. The workers then
keep it actual.

**`production.reverse-posting`** (`ReverseProductionPosting`, `[RequiresReason]`): `documentNo`, `postingDate`. It
reverses a whole posting while the order is released (`production.order-closed`, suggesting `production.reopen-order`;
`production.posting-already-reversed`; `production.reverse-before-posting`; the stock refusals). It keeps the
posting's number.
- **Consumption:** each line comes back inbound, valuation `follows` the consumption line, at its value against WIP;
  the material overhead is reversed exactly.
- **Time and per-unit overhead:** the exact opposite lines.
- **Output:** the output leaves stock, valuation `fixed` to the output line (`stock.insufficient` when a unit has been
  sold or moved). A standard output credits inventory by the standard value rule and debits WIP by the original element
  credits; the difference goes to the inventory adjustment account; the line **drops out** of attribution and its
  variances, settled or not, are reversed at the next variance settlement. An actual-cost output debits WIP by its
  posted provisional value. In the production cost stream the reversed actual-cost line is **frozen** at that posted
  provisional value: the stream retracts all R it sent to the line, with one notice dated the reversal's date (decision
  18).

### Accounting summary

| Event | Debit | Credit | Who posts |
| --- | --- | --- | --- |
| Consumption | WIP (order, element material) | Inventory (component, stock ref), provisional | Posting |
| Consumption, by nature (when the component's group has `productionConsumptionAccount`) | Production consumption account | Capitalisation account | Whoever posts the consumption line's value or its change |
| Consumption's actual-cost difference | WIP / inventory | Inventory / WIP | Costing worker (`CA`), as for any outbound line |
| Material overhead | WIP (material-overhead) | Rule's absorption account | Posting |
| Time | WIP (labour, machine, manufacturing-overhead) | Applied labour, applied machine, rules' absorption accounts | Posting |
| Per-unit overhead | WIP (manufacturing-overhead) | Rule's absorption account | Posting |
| Standard output | Inventory (output, at standard) | WIP (at standard, by element) | Posting |
| Standard output's variance (actual − standard) | Variance accounts by type | WIP | `production.settle-variances`, once per period (dated its last day) and at the order's close |
| Actual-cost output | Inventory (provisional) | WIP | Posting |
| Actual-cost output's difference | Inventory / WIP | WIP / inventory | Production costing worker; the output item's layer records it and forwards the share already taken |
| By-product | Inventory (fixed value) | WIP | Posting |
| Order closed with no good output | Variance accounts (standard) or abnormal loss account (actual, E1) | WIP | Production costing worker |
| Reversal difference of a closed actual-cost order with a good output (#910) | Cost difference account / WIP | WIP / cost difference account | Production costing worker |
| Subcontract receipt (M4) | WIP (subcontracting) | GRNI (vendor) | Receipt |
| Subcontract receipt and invoice difference, by nature (capitalisation account set) | Services (price-difference account) | Capitalisation account | Receipt; invoice contributor |
| Output of an item whose group has `productionConsumptionAccount`, by nature | Capitalisation account | Production consumption account | Whoever posts the output's value or its change |
| Subcontract invoice difference (M4) | WIP (subcontracting) | Price-difference account (vendor) | Invoice contributor |
| PPV at purchase receipt | Inventory (standard) and PPV (vendor) | GRNI (vendor) | Receipt |
| PPV at invoice | PPV (vendor) | — (the invoice's line) | Invoice |
| Standard activation | Inventory / revaluation account | Revaluation account / inventory | Activation |
| Revaluation forwarded to a take (part C) | The take's offset: COGS (customer), issue offset, adjustment account, another order's WIP, the paired stream's inventory | Inventory | Costing worker |
| Landed-cost charge (M3) | Inventory (the layer), then forwarded | Price-difference account (vendor) | Invoice; costing worker |

Dimensions: WIP lines carry the order's dimensions; absorption lines the work center's; variance lines the order's.
Parties: vendors on PPV, GRNI and price differences; customers on COGS, as orders do.

### Attribution: what each output unit costs

**The production cost stream.** Each order has `production-cost/{company}:{orderNo}`, written only by
**`production.adjust-cost`** (`AdjustProductionCost`, scope `cost.adjust`), which the production costing worker sends
like `cost.adjust` (derived ids, batches, the stale guard, `production.cost-up-to-date`). It processes the order's
production movement rows in version order, and the **cost notices** addressed to the order (costing part C). Its state
holds, per element:
- the **shared pool** C_e: every cost line that names no unit, at its current actual cost;
- a **unit pool** P_U,e per named unit U;
- the driver quantities with them (component quantities and operation hours), for variances;
- every output line: its weight, unit, the value **recognised** so far (posted), and for standard outputs the standard
  credit and the variances recognised by type.

A cost line's **current actual cost** is its posted value plus every **notice delta** applied to it. There is one
mechanism (review M1):
- a consumption line starts at its posted provisional value; **every** change to it reaches the order as a notice from
  the component's stream: part B's base adjustment of the take (MF58: RESIN 42.50 → 40.00 is a −2.50 delta) and any
  later R share (part C) alike;
- time, overhead, subcontract and charge lines change only by their own reversals or by notices from Orders;
- a reversal line is minus its original's current actual, and the notice that changes the original changes it too.
- Notices are applied **once, by inbox number**. `cost-line` rows are written for display and explain only; no
  command reads them to compute a value.

**The formula.** After each batch, the stream recomputes every output line's attributed value and posts the
difference from what it recognised. For each element e:

- Output lines k = 1…n of the order, by-products excluded and frozen lines excluded, in (version, line) order. Weight
  w_k = q_k × u_k, where q is the line's quantity and u its output's weight per unit (1 for a standard BOM's single
  output). S_k = w_1 + … + w_k.
- Remaining planned weight W_rem = Σ over outputs of max(0, planned − output so far) × u, and 0 once the order is
  closed.
- **Progress** p = 1 for `planned` sharing; for `equivalent-units` the last reported progress (1 until the first
  report).
- **Shared, total first** (review M7): with C = Σ_e C_e, `shared_k = round(C × S_k / D) − round(C × S_{k−1} / D)`,
  with D = S_n + p × W_rem. When D = 0, nothing is attributed. **Split into elements by the same rule**, over the
  elements in their fixed order (material, material-overhead, labour, machine, manufacturing-overhead,
  subcontracting) with cumulative pools E_j = C_1 + … + C_j: `shared_k,e_j = round(shared_k × E_j / C) −
  round(shared_k × E_{j−1} / C)`, so the last element takes the line's rest. (Rounding per element first would make
  the total depend on how the cost is split, MF95.)
- **Unit pools:** the lines k of unit U, with cumulative quantity s_k of U and total output quantity Q_U of U:
  `direct_k,e = round(P_U,e × s_k / Q_U) − round(P_U,e × s_{k−1} / Q_U)`. A unit pool with no output yet stays in WIP.
  For a lot, Q_U grows with each output of that lot, so the pool **redistributes**: the first output of lot X takes
  all of X's pool, and a second output of X takes its share back from the first (a negative change on the first line,
  forwarded as R). A serial is output once, so its pool never moves.
- **Attributed** A_k,e = shared_k,e + direct_k,e, and A_k is their sum.

So:
- every line gets its direct costs plus its share of the shared cost, and the mixed case is exact;
- the units together get round(C_e × S_n / D) + the unit pools of output units, and WIP keeps the rest to the cent;
- when the order is complete (W_rem = 0) or closed, D = S_n, so the last line takes **exactly** what is left;
- the result depends only on the totals, never on the batch boundaries, the order notices arrive in, or worker timing.

At close, unit pools of units never output move to the shared pool (decision 19). A by-product's fixed value is a
credit to the shared material pool before sharing.

**Planned share versus equivalent units.** With `planned`, a completed unit counts as one unit (or its weight) and the
unfinished planned units count fully, so each unit gets its planned share of every cost: unit 1 of 5 always carries
1/5 of the shared cost so far. With `equivalent-units`, unfinished work counts at the reported progress, so early units
carry more of the cost already spent. The two give the same result once the order is complete.

**Batches, dates and the guards** (reviews M1, M3, M4).
- A `production.adjust-cost` batch is either a run of the order's movement rows of **one date**, or a **notice run**:
  `sources` = `{fromNotice, toNotice}`, consecutive notices of the order's inbox that all have **the same date** (at most
  1,000). The same holds for `cost.adjust` on item streams: `sources` names a notice run of the stream's inbox. There a
  run has at most 500 lines (*Cost notices*).
- A notice run's derived command id is a hash of (target, fromNotice, toNotice); a row batch's of (order, fromVersion,
  toVersion), as part B. For an item stream the hash also has the version of its cost stream, which every batch raises:
  two runs can have the same notice (*Cost notices*, #1005).
- **`production.stale-batch`**: `fromVersion` or `fromNotice` is not the stream's next (another batch applied it); the
  worker drops it.
- **`production.source-pending`**: a row batch dated d while the inbox holds an unapplied notice dated before d. The
  worker applies notices first, so batches are applied in date order (rows before notices on the same date). One
  exception: while the next notice names a posting that is not costed yet, the order's own rows go first (E14).
- **`production.posting-not-costed`** *(#814, decided by the orchestrator, 22 Dec 2026)*: a notice of the run names a
  posting of the order that is not costed yet. The run is refused whole, also when the notices before it could be
  applied. The next step names both things to do, in the order that works: first apply the waiting notices numbered
  below the one that is named, then cost the order's own postings, once per posting date. The postings alone can be
  refused `production.source-pending` because of a notice before it (MF347). A notice that names a line the order never
  posted is a bug, not a refusal: the command throws.
- **A run over several dates** *(#814)* is not refused: a notice run given by hand ends with the last notice of its
  first date, and only the notices up to there are checked and applied. The rest is a new run.
- **`production.cost-up-to-date`**: nothing after the applied version or notice number. When a run without `sources`
  finds every posting costed while notices wait, the refusal says so, with the first of them in arg `notice` and the
  next notice run as the next command (MF348).
- **Dates.** Every batch has one date. An attribution change on an output line is dated max(batch date, the output
  line's date). A share forwarded by a layer to a take is dated max(notice date, take date). So no amount is ever
  booked before the unit or take it belongs to existed, and the period of every amount is a function of the postings,
  not of when the workers ran.
- **The inbox** (`cost-inbox/…`) keeps its counter and **`pendingMinDate`**, the earliest date of an unapplied
  notice: the writer lowers it; a run that applies notices sets it to the earliest date among the next unapplied ones
  it reads (at most 1,000; if there may be more it keeps the lower bound). The blockers read it with `Get`.

**Posting the difference.** For each output line, the stream posts A_k − recognised_k in one `CA` entry per batch
(series `CA`, dated as above):
- an **actual-cost output:** inventory (the output's stock reference) against WIP; and a **cost notice** to the
  output item's stream for that line, whose layer records it as a revaluation and forwards the share already taken
  (costing part C). This is "`follows` from WIP to the output unit";
- a **standard output:** nothing per output. The line's actual cost and variance are kept in the stream and shown in
  `production.unit-costs` and `explain`; the variances are posted by the period's **variance settlement**
  (*Variances*). Stock stays at standard;
- **no good output at close:** WIP to the variance accounts by element (standard primary output) or to
  `abnormalLossAccount` (actual, E1), the reversal difference included. *(#910, decided by the decision lead, 22 Dec
  2026)*

So WIP per order always equals the cost charged minus the cost recognised (attributed, for standard outputs as of the
last variance settlement), and the cost of a sold unit reaches its COGS through `cost.adjust` as later costs arrive.
**Notices go one per target stream per batch** (review M13), carrying a delta per line, so an order with n outputs and
m time postings sends at most one notice per output stream per batch, not one per line.

**Frozen lines.** A reversed actual-cost output line is frozen at its **posted provisional value** (deterministic:
it does not depend on which notices were applied before the reversal). The stream retracts the R it had sent to that
line (one notice, dated the reversal), and the reversal comes back into the shared pool at the same provisional value,
never at what the units it took cost. A reversed **standard** output drops out instead: its
standard credit is reversed by the posting, and its variances are reversed at the next variance settlement.

**Reversal difference.** *(#910, decided by the decision lead, 22 Dec 2026)* An output reversal changes how many units
share an order's cost, never how much cost
they share. The units a reversal takes need not be the ones that were output: FIFO takes the oldest on hand, and an average
stream gives its pool's value. They may cost more or less than the output was posted at.
1. The reversal difference of an actual-cost order is the sum over its output reversals of (current actual cost of the
   units taken − posted value X of the reversed output). It holds E18's posted difference and every later cost notice on the
   reversal's stock line, whatever layer the units came from.
2. It is never part of the shared pool or a unit pool. The reversed output stays frozen at X, and its R is retracted.
3. While the order is open, it stays in the order's WIP and nothing is posted for it.
4. When the order is closed with a good output, it posts from WIP to `costDifferenceAccount` with the order's production
   reference. It is a function of totals: each batch posts only the change, so a second run posts nothing.
5. When the order is closed with no good output, it goes to `abnormalLossAccount` with everything else left in WIP (E1).
6. A reopen returns to WIP what was posted, dated the reopen.
7. It is dated the later of the close date and the notice date; if the period does not accept the command then, the first day
   that does. Without one, the batch is refused `period.not-open`.
8. A partial quantity has no rule of its own: the reversal's share of a layer is round(R × T / in), as any take's.
9. A standard-cost order has none: its outputs receive no notices. What an output reversal posts is decided per line of the
   posting. A standard item's line differs from the posted value only by its own rounding, which goes to the item's
   adjustment account (*A standard item's value rule*). What any other line's units cost beyond the posted value goes to the
   order's WIP, whatever else is in the posting (MF374); in a standard-cost order it becomes variance there. Both are posted
   even when they add up to zero.
10. Rules 1 to 7 hold for an average `returned` output or by-product too. The reversal of a cycle output keeps the rules of
    *Cyclic production*. For the other outputs of a cycle order, the cycle settlement and the worker use the same pool,
    without the reversal difference.

### Variances (standard outputs)

Per standard output line k, with standard credit Std_k,e and attributed actual A_k,e, the element variance is
V_k,e = A_k,e − Std_k,e. It splits into the eight types, with quantities attributed by the same formula
(`round6`) as costs and the order's cost sheet snapshot:

| Type | Formula | Element |
| --- | --- | --- |
| Material usage | Σ components round((attributed quantity − q_k × quantity per unit) × standard unit cost) | material |
| Material cost | V_k,material − material usage (the rest: actual prices of average, FIFO or specific components, a standard changed since release, unplanned components) | material |
| Labour efficiency | Σ operations round((attributed labour hours − q_k × h × crew) × standard labour rate) | labour |
| Labour rate | V_k,labour − labour efficiency (rates changed since the roll-up) | labour |
| Machine efficiency, machine rate | As labour, on hours and machine rates | machine |
| Overhead | V_k,material-overhead + V_k,manufacturing-overhead | overheads |
| Subcontracting | V_k,subcontracting | subcontracting |

The formula types are computed; the rest types take the remainder, so per line and element the types add up exactly
to actual − standard credit, and over the order to the order's actual cost minus the sum of its standard credits (a
standard credit is the standard value rule's value, which can differ from q × s by a cent). A component or operation
not on the cost sheet has standard quantity 0.

**Co-product orders** (review minor 13) compute usage and efficiency **at order level, per batch**: the standard
quantity of each input and the standard hours of each operation are (batches output so far, by weight) × per batch,
and the order-level usage and efficiency variances are allocated to the co-product lines by their weights with the
cumulative rule. Rate and material cost take the rest per line. So a sorting line that took twice the hours shows
labour efficiency, not rate.

**When variances post: the period's variance settlement** (B1; best practice, as SAP's periodic settlement).
- Units go into stock at standard when output. Each unit's actual cost and variance by type are kept continuously by
  the production cost stream and shown in `production.unit-costs` and `explain`. **They are not posted per output.**
- **`production.settle-variances`** (`SettleProductionVariances`, scope `cost.adjust`): `orderNo`, `period`. For every
  standard output line dated on or before the period's end it computes the variance by type **as of the period's
  end** (the attribution formula over the cost line deltas and outputs dated on or before it), **cumulatively over
  every period ≤ p**, and posts the difference from what the settlements of periods ≤ p have posted so far, in one
  `CA` entry dated the period's last day. Output lines reversed since drop out, so their settled variances are
  reversed.
- **Per-period buckets** (review M7). Notices dated earlier can be applied after later rows, so the production cost
  stream keeps its totals (cost by element and unit, output quantities and hours) in cumulative buckets per period;
  "as of the period's end" reads the buckets ≤ p, whatever the order in which deltas arrived.
- **Fingerprint.** The order's processed-input fingerprint ≤ p's end: the last processed production movement row
  version and the last applied notice number with dates on or before the period's end. The settlement records it; its
  derived id is a hash of (order, period, fingerprint). A second run with the same fingerprint is
  `production.cost-up-to-date`.
- **Oldest first** (review M1, decision 57). It refuses `production.variance-previous-unsettled` (args `period`) while
  an earlier period of the order is unsettled (below); the worker settles oldest first. A change dated in p changes the
  fingerprints of p and of every later period, so their settlements go stale and are run again in order.
- The production costing worker sends it once the period's last day has passed and the order's stream has processed
  everything dated on or before it, **for released orders as for closed ones**: its **period-end pass**, which the host
  runs on a schedule because workers have no clock (*Amended by #597*, *Amendment: month-end settlement and the WIP
  row*). A later cost dated in a closed period cannot exist; one dated later is in a later period's settlement, as
  "changes to earlier units".
- **Closing the order settles the remainder**: after `production.close-order` the worker sends the settlements of
  every unsettled period up to the close date's period at once, oldest first, without waiting for the period's end.
  It does so only while the order is closed. A close that reaches the worker after the order was reopened (delivered
  again, or late) settles nothing; its periods wait for the period-end pass or the next close (#912).
  A cost that reaches the order after its close is settled at once in the same way (*Amended by #598*, decision 93,
  *Amendment: late costs on closed orders*).
- Unfinished work stays in WIP. So between settlements WIP holds the cost charged minus the standard credits minus the
  variances settled; at each settled period end it equals the unfinished share exactly.
- **Unsettled** (review M7, decision 63): an order is unsettled for period p when its fingerprint ≤ p's end differs
  from the fingerprint of its last settlement for any period ≤ p. **A period with no change needs no settlement.**
  The hard close blocker **`production.variance-unsettled`** enumerates the list index
  **`production-variance-pending/{company}:{order}`**, written by an order's first standard output and **rewritten in
  the same commit by every change of a standard order's fingerprint** (a worker batch, a notice, a posting), closed
  orders included, so a late cost on a closed order puts it back (MF117; review J3, decision 75); a settlement whose
  fingerprint is current removes it. The blocker's subject is the order (args `order`, `period`, suggestion
  `production.settle-variances`). It reads each listed order's `production-cost` state with `Get`.

**Mixing with average, FIFO and specific components.** A standard component is consumed at standard, so its price
part is 0. An average component is consumed at its average, a FIFO or specific one at its layers; their difference
from the planned cost on the cost sheet is the **material cost** variance, and any later revaluation of them (part C)
moves that variance. Purchase price variance belongs to the purchased standard item, not to the order.

**Volume and capacity.** There is no per-order volume variance. Labour, machine and overhead are absorbed at their
rates, so each period's under- or over-absorption is the sum of the expense accounts and their absorption accounts,
shown per work center by `production.absorption`. Labour and machine efficiency are the design doc's "capacity usage"
(decision 22).

### Fixed overhead at normal capacity, abnormal loss (M2)

**Fixed overhead at normal capacity** (IAS 2.13; review B3, decision 56). A `fixed` overhead rule absorbs its
`rate` per actual hour, like any rule. At the end of each month, **`production.settle-fixed-overhead`**
(`SettleFixedOverhead`, scope `cost.adjust`; `ruleCode`, `period`, **`actualFixedOverhead`**) caps what the month's
units carry:
- **F_actual** is the fixed overhead actually incurred in the month. The handler reads no balance: the worker or agent
  takes it from **`production.fixed-overhead-actual`** (`?ruleCode&period`, the net movement of the rule's
  `expenseAccounts` in the month, with its dimension filter) and passes it. The settlement records it, and it is part
  of the fingerprint with the rule's hours.
- With H the rule's actual hours in the month (its time postings, net of their reversals in the same month; a reversal
  of an earlier month's time is a correction, *amended by #623*, decision 97), N its normal capacity and
  rate × N the budget, the **absorbed amount** is A = min(rate × H, F_actual × H / max(H, N)), rounded to cents.
  - H ≤ N and F_actual ≥ rate × N: A = rate × H; nothing posts. The unabsorbed F_actual − A stays in the P&L (the
    expense accounts minus the absorption account) and is never capitalised. `production.absorption` shows it as the
    rule's **volume variance**.
  - H ≤ N and F_actual < rate × N: the rate falls to F_actual ÷ N; the volume variance is F_actual × (N − H) / N.
  - H > N: A = min(rate × H, F_actual), so the units never carry more than the fixed overhead actually incurred and
    inventory is never above cost.
- The **excess** E = rate × H − A (≥ 0) is taken back from the orders that absorbed it, by their hours in the month
  with the cumulative rule in ordinal order no. order: a production movement row of kind `overhead-reduction` per
  order (negative manufacturing-overhead), and one `CA` entry dated the month's last day: WIP (each order) against the
  rule's absorption account. The production costing workers then lower the outputs and COGS as for any cost change;
  on a standard order it is overhead variance.
- The worker sends it after the month's last day (its period-end pass, *Amended by #601*, decision 95), and again when the hours or F_actual change (it re-reads the query
  with its other inputs); a second run with the same inputs is `production.cost-up-to-date`. The close blocker
  **`production.overhead-unsettled`** covers fixed rules with hours in the period and no settlement on the current
  hours; a changed F_actual after the settlement is the warning `production.overhead-actual-changed` on
  `production.absorption` and on the **close workbench**, because a blocker reads no balance. The worker subscribes to
  journal postings on the rule's `expenseAccounts`, so a posting dated in a settled month makes it re-read the query
  and settle again (decision 83).
- **No double counting** (review J4, decision 76): two `fixed` rules may not share an (account, dimension filter)
  pair; two fixed rules overlap when they name the same account, **unless both filter on the same dimension with
  different values** (decision 89); every other combination, including no filter on either side, is refused. An overlap is
  refused on `overhead-rule.set` (`overhead-rule.expense-accounts-invalid`, args `rule`, the other rule).
- The roll-up already uses the rate, which is based on normal capacity.

**Abnormal loss** (IAS 2.16). Cost above the normal is expensed, not spread over the good units.
- Per component line, the **allowance** = quantityPer × (1 + scrap%) × (1 + abnormalTolerance%) × (output so far +
  W_rem). Per operation, the hours allowance = hours per unit × (1 + the operation's `abnormalTolerancePercent`) ×
  (output so far + W_rem) + setup hours.
- Consumption above the allowance is **abnormal loss**, valued at the order's average consumed unit value of that
  component; hours above it carry their labour, machine and hour-based overhead. The production costing worker posts
  it from WIP to the posting setup's **`abnormalLossAccount`** and leaves it out of the shared pool, so the good units
  do not carry it. It is a function of totals, recomputed with every batch; at close W_rem = 0, so the allowance is
  on the actual output.
- Scrap and hours within the allowance are part of the unit cost.
- Standard outputs: the variances already expense every difference; usage and efficiency above the tolerance are shown
  as their **abnormal** part in `production.variances`.

### Costing part C: revaluations that follow the cost

Costing part B gives each movement a **base** actual cost, forward only, from the movement rows. Part C adds a
second channel, **revaluation R**, for cost that arrives later: an order attributing more to a unit, a landed-cost
charge, or a revaluation passed on from another stream. Base values never change and keep every part B scenario as it
is. R exists only in FIFO and specific streams and in production cost streams. Average streams never have R, and
standard streams never do (their changes are variances or PPV). An average stream has a **late part** instead: a second pool for
what notices bring, shared with the goods that leave in the order of the movements (`costing.md`, erratum of 22 Dec 2026, #923).

**Specific costing** (Inventory). `costingMethod` `specific` needs lot or serial tracking
(`item.specific-needs-tracking`). Each inbound line opens a layer per lot or serial, and an outbound line takes from
the layers of the lot or serial it names, oldest first, by the partial-take rule. Otherwise it is FIFO. This is
`costing.md` open question 2's recommendation. **The provisional value** of a specific item's outbound line is the lot's
or serial's own value, not the stream average: the stock stream of a specific item keeps the base value per lot and
serial (from the posted inbound values), and an outbound line of q from a lot with Q_lot and V_lot is valued
round(V_lot × q / Q_lot), the last unit of the lot taking V_lot. So CTRL C-1 is consumed at 200.00, not at the
stream's average 230.00 (Villem's case, steps 4, 8 and 12).

**Layers keep their takes.** Every layer has a row `cost-layer/{company}:{item}:{location}:{version}:{line}`, written
only by `cost.adjust`: quantity and base value in, quantity and base value left, revaluation R, the number of takes, the
cumulative quantity taken, and a **forwarding cursor**. Each take is its own row (review M13),
`cost-take/{company}:{item}:{location}:{version}:{line}:{n}`: the outbound line, its quantity, cumulative quantity T and
the share forwarded so far. Emptied layers keep their rows, so a late cost can still find who took them.

**Forwarding is paged.** A batch forwards to at most **1,000 takes, over all the layers it revalues**, one layer after
another. It stops earlier once it has touched 2,500 names, half of what one plan may touch, but always has 500 names for
the forwarding (as decision 99 has it for a cycle's page): a take with a document, an order or a sale of its own needs
more names than another. *(#1005, decided by the orchestrator, 23 Dec 2026. It was 1,000 takes of each layer: freight on
three receipt lines of 1,000 pieces each touched over 6,000 names and was refused `kernel.plan-too-large` for good.)*
The batch records R's new value and, for each layer it did not finish, the cursor (the next take number), and the worker
sends the next page as its own `cost.adjust` batch (derived id from the version of the item's cost stream). Each page's
shares are cumulative from T, so pages never change each other's cents, and a layer is pending (for `cost.pending`) until
its cursor reaches the last take. The pass over an average item's lines (`costing.md`, erratum #923), at most 500 lines a
batch, stops at the same number of names.
A `cost.adjust` given by hand, with versions or sources, may come between two pages: what waits goes on waiting, and
the next `cost.adjust` without them passes it on (#976). When the batch brings the same layer another late cost, the
pages start again at the first take, and the takes still left get what they have not had yet, dated no earlier than
either late cost.

**A late cost of an average item where it was received** (*Late price differences*, rule 2) is shared out within the same
limits: 1,000 takes or 2,500 names a batch. *(#943, decided by the orchestrator, 23 Dec 2026. One batch did it all: when 1,000
orders had used the receipt before its freight came, it was refused `kernel.plan-too-large` for good.)* What is left to share
waits with the item's cost, which is pending until then. Two rules come with it:
- **The item's later movements at that location wait** until the late cost is shared out. Otherwise the cents would depend on the
  order: a movement takes its part of the pool, and how much is in the pool depends on how much of the late cost has gone out of
  it. FIFO and specific items do not wait, because a take's share depends only on R and T, and neither does the late part of
  an average pool (`costing.md`, erratum #923). A `cost.adjust` with versions given in the meantime goes on with the late cost,
  costs none of its movements, and says so in the warning `cost.late-cost-first`.
- **Books of before #911** do not list a reversed transfer or return with the line it undid. When the sharing reaches a line that
  may have been undone, the movements since the receipt are first looked through for what undid them, in as many batches as that
  takes. Then the sharing goes on. So no line gets a share before it is known whether its goods came back.

**A revaluation of a layer** changes R by Δ. The takes then get the cumulative share
`share_j = round(R × T_j / in) − round(R × T_{j−1} / in)`, and the layer keeps R − round(R × T_n / in). A take's actual
cost is its base take plus its share. Each take's change of share is posted in the stream's `CA` entry, inventory
against the take's offset:

| Take | Offset of its share | And |
| --- | --- | --- |
| Shipment | COGS (the movement row's adjustment account), with the customer | — |
| Issue | Its offset account and dimensions | — |
| Count shortage, reversal of a stated line | The inventory adjustment account | — |
| Purchase return (O3) | The price-difference account, with the vendor (the late cost belongs to the vendor's goods) | — |
| Consumption | WIP with the order's production reference | A cost notice to the order |
| Output reversal (a take of any layer of the output item) | WIP with the order's production reference | A cost notice to the order. It changes the order's reversal difference, never its pools, so it is not shared out again. *(#910, decided by the decision lead, 22 Dec 2026)* |
| Shipment later partly returned (O3 sales return, a partial `follows` of the shipment line) | COGS for the part not returned; the returned part round(share × returned / shipped), cumulative over the returns, goes to the return's layer as R | The return's layer gets that R; on a later take of it, it is forwarded again |
| Transfer-out | The paired stream's inventory | A cost notice to the paired stream: its transfer-in layer gets the same R change, without posting |
| A line later reversed by a `follows` line | Its offset, and back from the follower | The follower's layer gets the same R change; the two lines net out |

A new take from a layer with R ≠ 0 gets its share at once. Because shares depend only on R and cumulative quantities,
the result is the same whether a revaluation comes before or after a take is costed.
The same holds for goods that come back: a `follows` line costed after its source got a share brings that share back
(`costing.md`, erratum of 22 Dec 2026, #911).

**Cost notices.** A source tells a target that a line it follows has a new value:
- `cost-inbox/{company}:{target}` is the target's counter n; `cost-notice/{company}:{target}:{n}` holds the source,
  line, element values of the change and its date. Targets are `stock:{item}:{location}` or `production:{order}`.
- A source writes the next notice and the counter in its own command. Two sources writing the same target serialise
  on the counter; only cost commands do this, never postings.
- **A notice to an item has at most 500 lines** *(#1005, decided by the orchestrator, 23 Dec 2026)*: a batch applies it
  whole, and the one of an order that had reported 3,000 pieces one by one, with a line for each, was refused
  `kernel.plan-too-large` for good. A source with more lines of one date writes several notices of that date, one after
  another.
- The target's command reads its counter with a version read and the notices after its applied number, at most 1,000
  per batch, and records the applied number. *A stock stream's notice run (`cost.adjust`) is at most 500 under decision
  101 (#788), and since #1005 its notices have at most 500 lines together; a production order's run (`CostNotices.Unapplied`)
  stays at 1,000, with any number of lines, because an order reads nothing for a line.* The source's event lists the target in
  `dependants`, which wakes the target's worker.
- *Books of before #1005* can hold a longer notice for an item. It is a run of its own and is applied 500 lines at a time.
  Until the last of them the applied number stays below it, and the inbox says how many of its lines are applied. Nothing
  is written to the notice, and later ones go behind it. A cycle is not settled meanwhile (`cost.cycle-pending`), whatever
  the notice's date.
- A target's batch is either a run of movement rows of one date (as part B) or a run of notices, dated the latest
  notice date. Every result is a function of totals, so the cents do not depend on how notices and movements are
  batched.

**Continuous forwarding never goes round a cycle.** A revaluation moves from a layer to later takes in the same stream,
to a paired layer created later, or into an order, and from an order to its outputs, which are items higher in the
production graph. Cycle members are `average` streams, which never carry R, and cycle outputs are valued only by the
cycle settlement, so no notice ever goes from a cycle order to a cycle member. A change that reaches a cycle makes its
settlement stale instead of being forwarded (*Cyclic production*). The one way back from an item to an order that makes it is
an output reversal, and what comes back that way stops at the order: it is reversal difference. Two orders of one item
can each have taken the other's kits, so it stops there whichever order made them. *(#910, decided by the decision lead,
22 Dec 2026)* So every chain of notices
ends (decision 24), and replaying it is deterministic.

**What `cost.adjust` reads and writes now** (amends COST71):
- writes `cost/…`, `cost-movement/…`, `cost-layer/…`, `cost-line/…`, `cost-notice/…` and `cost-inbox/…` of targets,
  the journal and the `CA` series;
- reads those, `stock-movement/…`, the item, the inventory setup, the period calendar and series;
- never reads or writes `stock/…`, `stock-serial/…`, `stock-lot/…`, `stock-document/…`, or any order, receipt,
  shipment, return, production order, production posting or production cost stream.

`production.adjust-cost` writes `production-cost/…`, `cost-line/…` of its own lines, `cost-notice/…` and
`cost-inbox/…` of output streams, the journal and `CA`. It reads those, `production-movement/…`, `cost-line/…` of
component streams, its inbox, the setups, rates and the period calendar. It never reads or writes `stock/…`,
`production-order/…` or `production-posting/…`. So no worker ever invalidates a posting's read set (MF165, the OR188
rule extended).

**`cost-line/{company}:{stream}:{version}:{line}`** holds a costed line's current actual (base + R) per element. The
stock ledger's `cost` column and a target's follows read it.

### Close and reopen

**`production.close-order`** (`CloseProductionOrder`, `[RequiresReason]`, scope `production.close`): `orderNo`,
`postingDate` (on or after the order's last posting, `production.close-before-posting`). Only a released order
(`production.order-not-released`, suggesting `production.cancel-order` for a draft). It sets `closed`, which refuses
further consumption, time, progress and output, and writes a `close` row in the order's movement rows. It posts
nothing itself. The production costing worker then:
- sets W_rem = 0, so the shared cost and unit pools go to the outputs, and the last unit takes what is left;
- with no good output, posts what is left to the variance accounts or the abnormal loss account (E1);
- with a good output at actual cost, posts the reversal difference to the cost difference account. *(#910, decided by
  the decision lead, 22 Dec 2026)*

**Costs still arrive after close** (decision 17): a revaluation of a consumed component (part C), a subcontract invoice
difference, a landed cost on an input. They are cost lines of the closed order like any other and go straight to its
units. So "WIP = cost not yet attributed" makes the WIP of a closed order 0 once the workers have caught up. A later cost
of the units an output reversal took changes the reversal difference, and only the change is posted. *(#910, decided by
the decision lead, 22 Dec 2026)*

**`production.reopen-order`** (`ReopenProductionOrder`, `[RequiresReason]`): `orderNo`, `postingDate` (on or after the
close). It sets `released` and writes a `reopen` row; the worker restores W_rem and progress, so every unit's value
returns to what it was before the close, and a reversal difference that was posted returns to WIP, dated the reopen. With no
cost between close and reopen it is an exact undo. *(#910, decided by the decision lead, 22 Dec 2026)*

**The period close.** Inventory's `cost.pending` blocker covers item streams with unprocessed movement rows **or
notices** dated on or before the period's end. Manufacturing adds the hard blocker **`production.cost-pending`**
through `PeriodSlots.CloseBlockers`: an order whose production cost stream has a movement row or a notice dated on or
before the end that it has not processed (subject the order no., args `order`, `date`, suggestion
`production.adjust-cost`). It reads the **pending index** `production-pending/{company}:{orderNo}` (review M13): an
order is in it while it is open or has unprocessed rows or notices. A posting adds its order (value read: a create
if absent), a notice writer adds the target order, and `production.adjust-cost` removes it once the order is closed
and caught up. So the close reads O(open and pending orders), not every order ever. For each it reads the cost stream
with `Get`, the next movement row by value and the inbox's `pendingMinDate` with `Get`, so a new posting or batch
reruns the close (as COST56). With nothing pending, WIP equals the unfinished share of open orders exactly, and the
**`production.wip-reconciliation`** read shows per order the ledger WIP next to cost charged minus attributed; any
difference is a bug and shows as the close workbench warning `production.wip-mismatch`. Inventory adds the hard
blocker **`cost.cycle-unsettled`** for every cycle with cycle activity in the period and no current settlement
(*Cyclic production*).

### Co-products, by-products and multi-stage processing

- A **co-product order** (a `co-product` BOM) consumes its inputs per batch and outputs several items. Its outputs
  share the joint cost by weight w = q × u, with u from the order's allocation:
  - `sales-value`: the price per unit from the BOM's price list valid on the release date;
  - `physical`: the measure per unit;
  - `ratio`: the fixed weight.
- **By-products and scrap** go to stock at q × fixedValue (`stated`; 0 for scrap) and reduce the shared material pool.
  If that makes a pool negative, co-products carry negative elements in it; the order shows the warning
  `production.byproduct-exceeds-joint`.
- **Units of measure.** Each item has one unit, and every quantity is in its own item's unit: a BOM may consume 10
  bundles and output 3.0 m³. `physical` weights state the measure per unit. Conversion between units of one item is
  deferred (decision 28).
- **Multi-stage.** Each stage is its own order. Stage 2 consumes stage 1's output at its cost (part B base, plus R).
  A cost arriving late at stage 1 is re-attributed to stage 1's outputs, revalues their layers, is forwarded to the
  stage 2 consumption take, re-attributed to stage 2's outputs, and forwarded from their layers to the COGS of units
  already sold. The production graph keeps the chain acyclic (MF132).
- **Standard co-products.** Each co-product has its own standard from the co-product roll-up. Each output line gets
  its variance by element (rest types) on its own group's variance accounts, so the order's variances add up to joint
  actual − Σ standard × output − by-product values.

**The minimal landed-cost charge (M3, Orders).** A `purchase.post-invoice` line may name `chargeReceiptNo` and
`chargeReceiptLineNo` instead of a receipt match: a charge (freight, customs) on that receipt line, with the
description and amount, no quantity.
- Purchasing posts the amount to the order setup's price-difference account, with the vendor as party.
- The Orders contributor writes a **`landed-cost`** movement on the receipt line's stock stream: quantity 0,
  valuation `revalue`, naming the receipt line, dated as the price-difference movement (I5).
  - **FIFO and specific items:** provisional 0. The costing worker revalues the receipt's layer by the whole amount
    (inventory against the price-difference account) and forwards the share already taken.
  - **Average items:** the on-hand share at posting, as I5; the rest stays on the price-difference account.
  - **Standard items:** no movement; the amount stays on PPV (the slot returns the PPV account).
- Refusals: the receipt line is unknown or reversed, as for matching.
- **Compensation** (review M14): a vendor credit memo of the charge (`purchase.post-credit-memo` with the same
  `chargeReceiptNo`, `chargeReceiptLineNo`, at most the charged amount not yet credited,
  `purchase.charge-over-credited`), or `purchase.reverse-invoice` of the charging invoice, posts a negative
  `landed-cost` movement; its R flows back through every take exactly as the charge did. Reversing that credit memo
  charges again.
- Assigning one charge over several receipt lines by value, weight, volume or quantity remains costing increment 2.

**Late price differences forward for every method** [Villem] (B3, decision 26). Which rule applies is a **company
setting with an effective date** (review M8, decision 64):
- **`inventory.set-late-cost-rule`** (`SetLateCostRule`, M3, `[RequiresReason]`, scope `inventory.setup`): `rule`
  (`1` or `2`), `validFrom`. Record `inventory-late-cost-rule/{company}`, versioned; a version is never changed, and a
  new one must start after the last closed period and after the latest `price-difference` or `landed-cost` row
  (`inventory.late-cost-rule-past`, args `date`).
- The `price-difference` (orders I5, costing C2) and `landed-cost` movements record the **`rule`** in force on their
  date. An absent `rule` on events and rows written before M3 means **1**, so replay is identical and every shipped
  O- and COST-scenario keeps its numbers.
- Onboarding sets rule 2 from a new company's start. A company with no setting uses rule 1: companies created before
  M3, and test givens that do not set it. The rule-2 scenarios (MF134, MF138) set it explicitly; a `landed-cost` charge on a FIFO or specific item
  forwards under either rule.
Under rule 2:
- **FIFO and specific:** the worker revalues the receipt's layer by the whole difference; part C forwards the taken
  share to the takes (WIP and the orders' outputs, COGS, issues), and the layer keeps the rest.
- **Average:** the receipt line acts as a **virtual layer** of its quantity q_r, whose takes are the stream's
  outbound lines after the receipt, oldest first, until q_r is used up (BC's average-cost adjustment applies late costs
  to the entries after the receipt in the same way). The share of the takes is forwarded as above, in several batches when there
  are many (*Forwarding is paged*, #943); the rest goes into
  the pool. A reversed transfer or customer's return can have taken units of the receipt too (`costing.md`, erratum #1069). The
  posting's provisional on-hand share (I5) is corrected by the worker to that rest.
- **Standard:** unchanged: the difference goes to PPV, with the vendor.
- So late vendor price differences and charges reach WIP, the outputs of every stage and COGS, as Villem asked.

### Cyclic production (M3b)

A **cycle** is a set of non-standard items each made, directly or through other stages, from the others (*The
production graph*). The case Villem named: solvent S is used to make product P; the spent solvent is recovered by a
recovery order, and the recovered S goes into the next P orders. Two stages that supply each other (power used to
make steam, steam used to make power) are a cycle too.

**Why a settlement.** Inside a cycle there is no "earlier" cost to forward from: the recovered S costs what the spent
solvent cost, which cost what the S consumed cost, which includes the recovered S. Continuous forwarding would loop.
So, inside a cycle, the cost is **periodic**: all movements of a member item in one period share one unit cost, and
those unit costs are solved together, exactly, once the period's quantities are known (decisions 35–40). Outside the
cycle nothing changes: the settlement's results reach downstream units and COGS through the normal workers.

**Per stream, not per item** (orchestrator, review B1, decision 53). Values sit on the stock streams
`stock/{company}:{item}:{location}`, so the settlement's unknowns are per **member stream** s = (item, location): c_s,
the stream's periodic unit cost. Every ordering below uses ordinal string order: streams by item no., then location
code; cycle orders by order no.

**During the period** nothing waits.
- Members are `average` items; their streams value outbounds by the part B pool, as usual (provisional).
- A **cycle output** enters stock at a provisional value:
  - a `returned` output at q × the returned component's unit value in the order so far (consumed value ÷ consumed
    quantity of that component, both cumulative over the order);
  - any other cycle output at q × the receiving stream's **last settled unit cost** (the latest settled period before
    the posting date), else the BOM output line's `provisionalUnitCost`, else refused
    `production.provisional-cost-missing` (`lines[i]`, args `item`).
- The production costing worker treats a cycle order's cycle outputs like by-products at their current value and
  attributes the rest to its other outputs continuously, by the **period pool** below: outputs dated in a settled
  period keep their values, and later cost is shared over the open period's outputs and W_rem. A cycle order with no
  other output keeps the difference in WIP until the settlement.
- **Late price differences on members** (review M3, decision 59). On a member stream the costing worker does not
  forward a `price-difference` or `landed-cost` row (rule 2 does not apply): the row's actual share equals its
  provisional on-hand share (I5). The settlement takes the whole amount into K and credits the provisional share back,
  as for charges.
- Every member consumption, cycle output and output of a cycle order writes the index row
  **`cost-cycle-order/{company}:{memberItem}:{period}:{order}`** (review M5, decision 61), keyed by the member item,
  not the cycle key, so a merge of cycles loses no entry: the close and the fingerprint read the rows of every member
  of the cycle (decision 80).

**`cost.settle-cycle`** (`SettleCostCycle`, Inventory, scope `cost.adjust`): `cycleKey`, `period` (`yyyy-MM`),
`useFixedValues` (optional; absent = the basis of the current settlement, `false` if there is none).
- The costing worker sends it for every cycle with cycle activity (below) in a period once that period's last day has
  passed and the cycle is caught up, **oldest period first**, and again whenever the settlement goes stale or has a
  page left; it sends the current basis, except that a `fixed` basis recorded with **`fixedReason: previous`** (the
  fallback run found the system regular and non-negative, and was used only because an earlier period was unsettled)
  returns to `solved` once that period is settled. A `fixed` basis with `fixedReason` `singular` or `negative` stays
  until a person or agent runs `useFixedValues: false` (review M12 and minor, decisions 68 and 87). People and agents may run it, or simulate it,
  at any time. Its derived command id is a hash of (company, cycle key, period, input fingerprint, cursor, the number of times the
  period was settled so far; E61, #1031), so a redelivered run is a duplicate and a period whose inputs return to earlier values is settled again.
- It refuses: an unknown key (`cost.cycle-not-found`); a closed period (`period.closed`); **an earlier open period
  of the cycle, after the last closed period and not before the period of its `formedOn`, with cycle activity whose settlement is missing, stale or has a page
  left** (`cost.cycle-previous-unsettled`, args `period`; review M1 and K1, decisions 57 and 72). A closed period is
  final whether it was settled or the cycle did not exist yet: its closing values are the next period's start. The
  fallback (`useFixedValues: true`) does not check this precondition: it settles on the earlier period's current
  closing values, and settling that period later makes this one stale through the start values in its fingerprint
  (MF262); a member stream or cycle order with unprocessed movement rows or notices
  dated on or before the period's end, or a member stream in which a late cost is passed on only in part, whatever its date
  (#943) (`cost.cycle-pending`, args the stream, suggestion `cost.adjust` or
  `production.adjust-cost`); the same inputs as the current settlement with no page left (`cost.cycle-up-to-date`,
  nothing written).

**The system.** For the period p:
- **Q_s** = the stream's quantity at the period's start + its inbound quantity in the period (**transfers-in
  included**) − the quantity of its `fixed` outbound lines (an output reversal leaving stock at its source's value).
- **A stream with Q_s = 0 drops out** (review B2a, decision 54). It had nothing to give out in the period, so no other
  equation has a term in c_s. Its external amounts dated in the period (a late charge or price difference on a receipt
  that is long gone) stay where their posting left them, on the price-difference or adjustment account (expensed),
  exactly as rule 1 does for an emptied stream.
- **K_s** = its value at the start (the previous period's settled closing round(c × Q); else, when that period is
  closed, was not in a cycle or is unsettled under the fallback, the stream's current value at the period's start) + the current actual value of every external inbound dated in the period (purchase receipts,
  stock receipts, opening receipts, count surpluses, transfers-in from streams that are not members, `follows` lines of
  outbounds of earlier periods at their settled values) + the **whole amount** of every `price-difference` and
  `landed-cost` row on its receipts dated in the period (decision 39) − the value of `fixed` outbound lines whose
  source is in an earlier period.
- **Linear terms** (review M2, decision 58):
  - a **transfer-in** of q from member stream t: q × c_t;
  - a **`follows`** inbound line (a sales return, a consumption reversal, the reversal of a purchase return) of an
    outbound line of member stream t dated in the period: q × c_t;
  - a `fixed` outbound line whose source is a cycle output of this period: minus that output's term (the line and
    its source cancel, and neither enters the average);
  - *(#923)* a transfer between member streams that is reversed in the period: none of its four lines enters an equation, and
    the goods come back at the value they arrived with, late costs included. Reversed in a later period, the arrival is in K_s with
    the goods' own cost and their late part, at most what is left of that at the location they leave;
  - a `returned` output of q from component j in order o: its cumulative share of V_oj ÷ q_oj, where q_oj is the
    order's cumulative consumed quantity of j and V_oj its value: the consumptions of earlier periods at their settled
    values, those of this period at q × c of the stream they came from;
  - any other **cycle output**: its share of order o's **period pool** by the attribution formula.
- **The period pool of a cycle order** (review M4, decision 60): P_o,p = the order's cost to date (every line dated on
  or before the period's end: time, overhead, subcontracting and non-member consumptions as posted; member
  consumptions of earlier periods at their settled values and of this period at q × c of their stream; abnormal loss
  on a member consumption deducted as q_abnormal × c, a linear term) − the values of its `returned` outputs and
  by-products to date − the values of its outputs dated in earlier periods (cycle outputs at their settled values,
  other outputs at the values they had when that period was settled). P_o,p is shared over **this period's outputs
  plus W_rem** at the period's end: share_k = P × S_k / D with D = Σ S over the period's outputs + p × W_rem, by the
  cumulative rule. With D = 0 (no output in the period, nothing left to make) P stays in WIP; the order's close sends
  it to the cost difference account.
- The **unknowns** are the c_s: Q_s × c_s = K_s + Σ (terms of s). This is a linear system M × c = k.
- It is solved by Gaussian elimination in **exact rational arithmetic** (numerator and denominator as big integers),
  pivoting on the first non-zero row in stream order. No floating point and no tolerance is used anywhere. It is
  solved **once** per fingerprint; the fractions are stored on the `cost-cycle` row (review M11, decision 67).
- **Singular** (no unique solution: the cycle has no cost leaving it, as 100% recovery with nothing left at the end
  shows): refused `cost.cycle-singular` (args `items`, `period`). **Negative** (some c_s < 0, for example by-product
  credits larger than the cycle's cost): refused `cost.cycle-negative-cost` (args `item`, `location`, `unitCost`). Both
  leave the close blocked, and the suggestion is a run with `useFixedValues: true`.

**The fallback** `useFixedValues: true` is **total** (review B2b, decision 55):
1. Every cycle output, **`returned` outputs included**, is valued at a fixed value: the receiving stream's last
   settled unit cost, else the BOM output line's `provisionalUnitCost` (a `returned` line may carry one for this use
   only). When neither exists: `cost.cycle-fixed-value-missing` (args `item`, `location`).
2. That removes every production term. What is left couples streams only through transfers-in and `follows` lines,
   and that system always has one solution: every off-diagonal entry of M is ≤ 0, and for each stream t the quantity
   that leaves t into other members' terms is at most what t had (Q_t). A set of streams whose every unit left by
   transfers to each other, with nothing coming from outside the set, would need a first transfer out of stock that
   no inbound had brought; stock is never negative (an inventory invariant), so that set cannot exist. So every
   stream reaches one with Q_t greater than its outflow to members, and M is a non-singular M-matrix (Q_s = 0 streams
   have already dropped out).
3. **Negative unit costs are floored at 0**: each c_s < 0 is set to 0, its equation removed, and the rest solved again
   (a sub-matrix of an M-matrix, so again one solution); this repeats at most once per stream. A floored stream's
   negative rest posts to the **stream's inventory adjustment account** (GOODS 4000, PRODUCTS 4080 in the EE pack),
   like any rest of step 3 (review A3, decision 86).
4. What a cycle order's period pool leaves after its fixed-value cycle outputs, when it has no other output in the
   period and nothing left to make, goes to its manufacturing setup's cost difference account at the period's last
   day.
So the fallback refuses only `cost.cycle-fixed-value-missing`, besides the preconditions every run shares (not found,
closed, previous unsettled, pending, up to date). The settlement records `basis: fixed`. A person or agent decides
this, because it moves cost to P&L (decision 38).

**Rounding: once, at the end, in a fixed order.**
1. Each member stream's **outbound** lines in the period, in (date, version, line) order, get cumulative values
   v_k = round(c_s × Qout_k) − round(c_s × Qout_{k−1}), where Qout_k is the stream's cumulative outbound quantity
   (`fixed` lines excluded: they take their source's cents). A transfer-in or `follows` line gets its source line's
   cents.
2. Each **cycle order**, in ordinal order no. order, takes its cost in cents from its lines (step 1 for member
   consumptions), and gives its cycle outputs their cents by the cumulative rules of *Attribution* (returned outputs:
   round(q × V ÷ q_c) cumulatively over the order's returned lines).
3. Each member **stream closes at round(c_s × Q_close)**. Its rest (start + inbound cents − outbound cents − closing)
   is at most max(1, n) cents, n the stream's inbound lines in the period (a property; floor rests excluded); it posts to the stream's inventory
   adjustment account.

**What it posts.** `CA` entries dated the period's last day, with every change from the lines' **current** values:
- a member's outbound, against its offset (review M2): **consumption** → WIP with the production reference;
  **shipment** → COGS with the customer; **issue** → the issue's offset account; **transfer-out** → the paired stream's
  inventory (its transfer-in changes with it); **purchase return** → the price-difference account with the vendor;
  **count shortage** → the inventory adjustment account; a `follows` inbound line → the opposite of its source's
  offset;
- a cycle output: inventory against WIP of its order; abnormal loss on a member consumption: WIP against the abnormal
  loss account;
- a `price-difference` or `landed-cost` row on a member's receipt: the whole amount less its provisional share, from
  the price-difference account (vendor) into the member's inventory (review M3);
- the rests (step 3) and floors (fallback) as stated.
- It sends **cost notices** to every order that consumed a member (the cycle orders too), so the production costing
  worker re-attributes their other outputs, and part C forwards those to later takes and COGS as usual.
- **When two cycles merge** (a new edge joins them under a new key), the first settlement of the new key posts its
  differences against the lines' current values, which already hold the old keys' settlements; nothing is reversed
  first.
- **Pages** (review M11, decision 67): a run commits at most 1,000 line changes in one `CA` entry, in the rounding
  order, and records a **cursor**; while the cursor is open the worker sends the command again, which continues from
  the cursor with the stored fractions (not `up-to-date`). A changed fingerprint restarts from the first line,
  solving again and posting against current values. *Amended by decisions 98–100 (#788): a page covers the valued
  lines whose names fit in its budget, and reads only its own lines' values.*
- It writes **`cost-cycle/{company}:{key}:{period}`** (members, basis `solved` or `fixed`, the input fingerprint, the
  fractions, the cursor, the entries) and **`cost-cycle-stream/{company}:{item}:{location}:{period}`** (c_s as an exact
  fraction and as round6, Q_s, start and closing value). It writes each member's `cost/…` state and each cycle order's
  `production-cost/…` state, so a worker batch committing at the same time makes one of them rerun.

**The input fingerprint** is: for each member stream and each cycle order in the period's `cost-cycle-order` rows of
the members, the last processed movement row version and the last applied notice number for dates up to the period's
end, **counting only rows and notices whose `sourceSettlement` is empty** (every `CA` movement row and cost notice
  carries `sourceSettlement`, the `cost-cycle` key and period that caused it, or none; review J2, decision 74: the
settlement's own `CA` rows and the notices it sends, and the workers' follow-up rows they cause, never make it stale,
so a rerun is up to date (MF214) and the pages of one run continue (MF264)); the
versions of the previous period's `cost-cycle-stream` rows of the members (their start values; review M1); and the
basis (review M12). A later posting, reversal, notice or charge in the period, a resettled earlier period, or a
change of basis changes it, so the settlement is **stale**; a stale period makes every later settled period stale
too, through their start values.

**Idempotent and replayable.** A second run on the same fingerprint with no page left is `cost.cycle-up-to-date`. A
run on a new fingerprint posts only the differences from the lines' current values. The solution depends only on the
period's movement values, so recosting from movement rows in one pass, or replaying events, gives the same fractions
and cents.

**Late costs, reversals and the close.**
- A cost that reaches a cycle after its settlement (a revaluation notice into a cycle order, a landed-cost charge on a
  member's receipt, a reversal, a late posting) is never forwarded round the cycle. If it is dated in the settled
  period, which must still be open, the settlement goes stale and runs again.
- Nothing posts into a closed period, so a cost after the close is dated in a later open period and enters that
  period's settlement as an external input of the member (decision 39). The closed period stays as settled.
- **Cycle activity** in a period on or after the cycle's `formedOn` period: a member movement dated in it, or a cycle order in its members' `cost-cycle-order` rows with
  a change dated in it that is not yet attributed (review M4, M5).
- The hard close blocker **`cost.cycle-unsettled`** (through `PeriodSlots.CloseBlockers`): a cycle with cycle activity
  in the period whose settlement is missing, stale, singular, negative, waiting for an earlier period, or has a page
  left, looking back only over open periods after the last closed one and from the `formedOn` period (subject the cycle key, args `items`, `period`,
  `reason` `not-run`, `stale`, `singular`, `negative`, `previous`
  or `posting`; suggestion `cost.settle-cycle`). It reads with `Get` the production graph row, the `cost-cycle` rows of
  the period and the one before, the members' cost states, and the **`production-cost` states of the cycle orders**
  listed in the period's `cost-cycle-order` rows of its members, so a settlement, a worker batch or a posting on a cycle order
  committing during the close reruns it.

**Standard items in a cycle.** A standard item is never a member; it cuts every cycle through it, because its stock,
consumptions and outputs are at standard. Such a loop needs no settlement: continuous costing works as everywhere
else, each output's variances settle per period as usual (actual attributed − standard), and PPV posts at receipt. The read
**`cost.cycle`** (`?key&period`) also shows, for information only, the actual unit cost the loop's standard items
would have had: the same system solved with them as unknowns and their actual inbound values (receipts at their
stated values before PPV, outputs at their attributed actual). The loop's total variance is the sum of its PPV and
its outputs' variances in the period. Nothing posts from this calculation (decision 40).

**Trace.** Lot traceability walks a cycle like any other path: a node already on the path is marked `cycle` and not
expanded again, and every lot is expanded the first time it is reached, so every lot in reach is listed once (MF221).

### Subcontracting (M4)

The minimal form (decision 25), following BC's subcontracting worksheet and SAP's external operation:
- A work center of kind `subcontract` names its vendor. A routing operation at it has a `subcontractPrice`, which the
  roll-up uses for the subcontracting element.
- **Purchase order lines gain `kind`:** `item` (default, today's lines) or **`subcontract`**, with `productionOrderNo`,
  `operationNo`, `quantity` (units of the order's output) and `unitPrice`, and no `itemNo` or location. Orders
  declares the slot **`purchase.subcontract-link`** (chained from none; Manufacturing provides it, and its checks always
  run: another provider can add refusals, never drop them, erratum E65). It checks:
  - the order exists and is released (`production.order-not-found`, `production.order-not-released`);
  - the operation exists and is at a subcontract work center (`production.operation-not-subcontracted`);
  - the vendor is the work center's (`production.subcontract-vendor-mismatch`, args `vendor`).

  Without a provider, a subcontract line is refused `purchase.subcontract-unavailable`. The GRNI account is the order
  setup's for the output item's product group.
- **Receipt.** A subcontract receipt line moves no stock. The Manufacturing contributor on `purchase.post-receipt`
  appends a subcontract cost line to the order (refused on a closed order, `production.order-closed`), with optional
  `forUnit`: WIP debit (subcontracting) against GRNI (vendor). Its reversal (`purchase.reverse-receipt`) is the exact
  opposite, while the order is released.
- **Invoice.** Matching clears GRNI as for any receipt line. Purchasing posts D = A − C to the price-difference
  account; the Manufacturing contributor moves it to WIP (subcontracting, production reference) as a late cost line of
  the order, open or closed. Credit memos and their reversals do the opposite.
- A purchase return of a subcontract line is refused `purchase.return-line-not-allowed`.
- **Components at the subcontractor.** The subcontractor's premises are a location; components go there by
  `stock.post-transfer` and are consumed from it as usual. There is no automatic shipment.
- **Proposals.** `production.subcontract-proposals` lists the subcontract operations of released orders with planned
  quantity not yet on a purchase order line, to prefill one.

### Lot traceability (M5)

- **Trace edges** (Inventory) are sync-projection rows written in the posting's own commit, one per (node,
  direction, target), where a node is an item with a lot or a serial:
  `trace-edge/{company}:{item}:{lot|serial}:{in|out}:{targetKind}:{target}`. The row holds the net quantity, the first
  and last date, the party, the document kind and the production order. They come from every stock movement line with
  a lot or serial:
  - **in** (where the lot came from): purchase receipt (vendor), stock receipt, opening receipt, count surplus, sales
    return (customer), **output** (target: the order);
  - **out** (where it went): shipment (customer), purchase return (vendor), issue, count shortage, **consumption**
    (target: the order).

  Transfers and bin moves keep the lot and make no edge. A reversal lowers the row's net quantity; a row at 0 drops
  out of the lists (unless `includeReversed`).
- **Order-level genealogy.** A consumption edge is listed in the node's `out` partition and in the order's `in`
  partition; an output edge in the node's `in` partition and the order's `out` partition. Untracked components and
  outputs of an order get one edge per item, marked `untracked`, so the trace shows them as leaves. Every output lot of
  an order links to every input lot it consumed (decision 30).
- **`lot.trace`** (`?itemNo&lot|serial&direction=forward|backward&maxDepth&includeReversed&limit&after`):
  - **forward** from a node: its out edges; a consumption expands to the order's outputs, and each output node
    recurses; shipments, purchase returns and issues are leaves (customers, vendors);
  - **backward**: its in edges; an output expands to the order's inputs, which recurse; receipts (vendors) and other
    sources are leaves.
  - Each row has depth, the parent row, edge kind, document no., dates, item, lot or serial, net quantity, party (id
    and name), production order, `untracked` and `cycle` (a node already on the path, not expanded).
  - `maxDepth` default 10, at most 20 (`trace.depth-invalid`). Refusals: `trace.item-not-tracked`,
    `trace.lot-not-found`.
- **Paging is O(page).** The walk is depth first; the cursor holds the stack of (partition, after-key), one frame per
  depth. A page of n rows reads at most 4 × (n + 1) + 20 + 2 × maxDepth states, whatever the size of the history.

### Streams, numbering, concurrency

- **Streams and records:** `work-center/…`, `overhead-rule/…`, `bom/…`, `routing/…`, `manufacturing-posting-setup/…`,
  `manufacturing-settings/…`, `production-order/…`, `production-posting/…`, `production-cost/…`; rows
  `production-movement/…`, `production-graph-item/{company}:{item}`, `production-pending/…`, `production-variance-pending/…`, `production.directory/{company}`,
  `manufacturing-account-uses/{company}`. Inventory adds `cost-version/…`, `standard-cost/…`, `cost-layer/…`,
  `cost-line/…`, `cost-notice/…`, `cost-inbox/…`, `cost-cycle/…`, `cost-cycle-stream/…`, `cost-cycle-order/…`,
  `inventory-late-cost-rule/…`, `trace-edge/…`; Manufacturing also `production-variance-pending/…`.
- **Series:** `MO` (orders, drawn at creation), `MP` (production postings), `SV` (standard revaluation). Reversals
  keep their document's number. Worker entries use `CA`.
- **Who locks what.** Postings read with version reads, and write, the order stream and the stock streams they move;
  so two consumptions of the last unit, two outputs of the last planned unit, and a posting and a close each reach the
  phase-2 check, and the loser reruns into a typed refusal (MF160–MF164). Activation reads every stock stream of the
  item and writes the item's standard stream; postings read the standard stream with a **value read** (so postings of
  one standard item at several locations do not serialise on it) and the stock stream they move with a version read,
  which activation also reads, so a posting and an activation serialise (MF163). The workers never touch what postings lock (MF165).
- **One hot stream per order.** Every posting of an order writes its stream. Many people reporting time on one order
  at once rerun on it; the lock-first fallback applies, as for stock streams.

### Read models

All lists are paged with list indexes and read O(page) states.
- `work-center.list`, `work-center` record (rate versions); `overhead-rule.list`.
- `bom` and `routing` records with their versions; `bom.where-used` (`?componentItemNo`; one index entry per
  certified version line).
- `cost-version.list`; `standard-cost` record per item (versions, elements single-level and rolled-up, cost sheet,
  active version); `standard-cost.version-items` (`?versionCode`): each item with its current and new standard, and
  the revaluation activation would post (from `stock.position`).
- `production.order-list` (filters `status`, `itemNo`, `from`, `to`); `production.order` record: header, components
  (expected, consumed, value), operations (expected and actual hours), outputs with per-line attributed cost by
  element, variances by type, WIP by element, the postings, the versions and the genealogy. This record reads the
  order's cost lines: O(lines of the order), a record view.
- `production.posting` record (lines, entry, `reversedOn`) and `production.posting-list`.
- **`production.wip`**: open orders with WIP charged and attributed, by element, and `costPending`. Its total equals
  the WIP accounts' balance on production-referenced lines (MF176). An order is listed **from its release on**,
  whether or not the production costing worker has run (*Amended by #596*, *Amendment: month-end settlement and the
  WIP row*).
- **`production.unit-costs`** (`?orderNo`): one row per output line or serial: direct, shared, attributed, standard,
  variance, recognised, and where the unit is now (on hand, or the shipment and customer).
- **The reversal difference** *(#910, decided by the decision lead, 22 Dec 2026)* is shown as *Reversal difference*
  (`reversalDifference`) next to *Abnormal loss* on
  the order record, on the order's row of `production.wip`, and in `production.unit-costs` on the row of each reversed
  output, over REST and MCP too. While the order is open it says "booked when the order is closed". The WIP reads count the
  part that is posted as taken out.
- **`production.variances`** (`?itemNo&from&to&type`): per order and type.
- **`production.absorption`** (`?from&to`): per work center hours, applied labour, machine and overhead.
- `production.subcontract-proposals`; `production.wip-reconciliation`; `lot.trace`.

*Amended by `production-web.md` (#517)* for the web:
- `production.order-list`: filters `status`, `itemNo`, `locationCode` and the range `startDateFrom` / `startDateTo`
  (`from` / `to` go); newest first; search on order no., item and description; columns description, location, due
  date and output added.
- `production.posting-list` and the `production-posting` record are specified there (they did not ship with #151).
- `production.wip`: open orders unless `closed=true`; description and status columns.
- `production.wip-reconciliation`: paged over the WIP index; the ledger read once per request; `differenceOnly`.
- `production.unit-costs`: `orderNo` required; posting number and date, customer name; rows open the output posting.
- `production.absorption`: one row per month (`periodFrom` / `periodTo`, default the last 12 months, at most 120);
  fixed rows carry `settlement`; filter `ruleCode`; rows open the overhead rule.
- `production.fixed-overhead-actual`: `period` also accepts a date (its month).
- `production.variances` stays unshipped; the order record shows variances by type.
- `stock.lots`: a location partition (`itemNo` or `locationCode` required); rows open the new `stock-lot` record.
- `stock.reservations`: registered by Manufacturing (partitions order and item).
- The `production-order` record is reshaped (header, line members named as the command lines, cost by element,
  variances by type, hidden action flags and prefills, warnings shown).
- **`cogs.adjustments`** (`?from&to&customerId&itemNo`): every `CA` line on a COGS account in the range, with the
  shipment it adjusts and whether that shipment is in an **earlier period** than the line. A `CA` line to COGS carries
  `earlierSale: true` when its take's date is before the entry's period; the income statement and the trial balance
  can show these as their own line or filter them (*Accounting policy*).
- **`cost.cycles`** (`?period`): every cycle with its members, status (`settled`, `stale`, `not-run`, `singular`,
  `negative`, `previous`, `posting`) and basis; **`cost.cycle`** (`?key&period`): the system per member stream (Q_s,
  K_s, the terms, the streams that dropped out), the solution as fractions and round6, the settled values per stream
  and order, the entries, and the information-only actual cost of loops cut by standard items.
- **`production.fixed-overhead-actual`** (`?ruleCode&period`): the net movement of the rule's expense accounts in the
  month, per account, with the settled F_actual beside it.
- **`item.costing-method-change-effect`** (`?itemNo&date`): per stream, the carrying amount and the **FIFO value** at
  the date (the latest receipts covering the quantity on hand, at their current values), for the IAS 8 assessment.

**Explain.**
- A WIP line names the order, posting, element and unit; a consumption line its movement; a time line the operation,
  hours, rate and work center version; an overhead line the rule and its basis.
- A `CA` line of a production cost stream names the order, the output line, the formula inputs (C_e, S_k, D, p, the
  unit pool) and, for variances, the type with its quantities and rates from the cost sheet snapshot.
- A `CA` line on the cost difference account names the reversal, the value the output was posted at and what the units taken
  cost. *(#910, decided by the decision lead, 22 Dec 2026)*
- A `CA` line forwarded from a layer names the layer, its R, the take and T, and the source of the revaluation (the
  order, the charge or the paired stream), so the chain from a freight invoice to a COGS line can be followed hop by
  hop.
- PPV lines name the receipt or invoice, the order price and the standard; `SV` lines the old and new standard and
  the quantity.
- A cycle settlement line names the cycle, the period, the member stream's c_s (fraction and round6) and the line's quantity
  and cumulative position; a cycle output line also the order's cost terms.

### Scopes and web

- Scopes: `manufacturing.setup` (work centers, overhead rules, BOMs, routings, setups), `standard-cost.manage`
  (versions, set, roll-up), `standard-cost.activate` (activation posts to the ledger), `production.order` (create,
  change, release, cancel), `production.post` (consumption, time, progress, output, reversal), `production.close`
  (close, reopen), `cost.adjust` (the workers' commands and the settlements: `cost.adjust`, `production.adjust-cost`,
  `production.settle-variances`, `production.settle-fixed-overhead`, `cost.settle-cycle`). Reservations use
  `production.order`; `item.change-costing-method` and `lot.correct-attributes` use `inventory.setup`. Persons and agents by the existing patterns.
- Generated module routes give the lists, records and forms. The order record offers *Release*, *Consume* (prefilled
  with what is still expected), *Report time*, *Output*, *Close*, *Reopen*; a posting offers *Reverse*. The BOM and
  routing records offer *Certify* and *Close version*; a cost version offers *Roll up* and *Activate all*, a plan of
  one `standard-cost.activate` per item, simulated as a whole (the design doc's "activating a new standard cost
  version" scenario).
- *Amended by `production-web.md` (#517):* the record actions, their conditions, prefills and forms are those of that
  spec (*Change*, *Change lines*, *Release*, *Cancel order*, *Post consumption*, *Post time*, *Report progress*,
  *Post output*, *Reserve material*, *Release reservation*, *Close*, *Reopen*, *Update cost*, *Settle variances* on the
  order; *Reverse* on a posting; *Settle fixed overhead* on a fixed overhead rule; *Change costing method* and its
  undo on the item; *Correct dimensions* on a lot).

## Changes to other specs

**Inventory (`inventory.md`):**
- **I-M1 (M1).** `standard` and `specific` methods; `specific` needs tracking. INV2 and INV8 no longer refuse them.
- **I-M2 (M1).** The standard value rule in every posting and in `StockPostings`; `inventory.set-posting-setup`
  gains the PPV and revaluation accounts; `count.unit-cost-standard`; `item.standard-cost-missing`.
- **I-M3 (M1).** Cost versions, `standard-cost.set`, `standard-cost.activate`, movement kind
  `standard-revaluation`, series `SV`, `StandardCosts.Write` for the roll-up.
- **I-M4 (M2).** Movement kinds `consumption`, `output` and `method-change`; `StockMovementLine.CostObject` (optional,
  trailing); `StockPostings.Outbound` and `Inbound` take the kind and the cost object; specific items keep the base
  value per lot and serial for provisional values; `item.change-costing-method` and its reversal.
- **I-M7 (M2).** Lot attributes on items, lots and inbound lines, `lotAttributes`, `lengthIsQuantity`,
  `lengthUsed`, `lot.correct-attributes`, `stock.lots` and its width index.
- **I-M8 (M2).** Reservations on the stock stream (`reserved` total and per lot), `reservation/…` rows,
  `stock.reserved` on every other outbound, `stock.reservations`; `item.availability` gains `reservedForProduction`.
- **I-M5 (M3).** Movement kind `landed-cost`; the `rule` from the dated company setting `inventory.set-late-cost-rule`
  on `price-difference` and `landed-cost` rows (absent = 1).
- **I-M9 (M2).** `productionConsumptionAccount` on the inventory posting setup and the by-nature pair on consumption
  lines; `item.change-costing-method` `openingValue` and `item.costing-method-change-effect`.
- **I-M6 (M5).** Trace edges and `lot.trace`.

**Costing (`costing.md`):**
- **C-M1 (M1).** Standard streams: every line's actual cost is its provisional value; adjustments 0.
- **C-M2 (M2).** Offsets group per (account, dimension set, party, production reference).
- **C-M3 (M2).** Part C: specific costing, layer rows and **take rows** with paged forwarding, revaluation R and its
  forwarding, cost notices (one per target stream per batch, per-line deltas) and inboxes with `pendingMinDate`,
  notice runs (`sources`) of one date, display-only `cost-line` rows, part B base adjustments of consumption takes
  sent as notices, the dates max(notice, take), the O3 return takes, `cost.pending` including notices, and the amended
  read and write sets (COST71). An output line's base is its posted provisional value. Part B's base values are
  unchanged.
- **C-M6 (M3).** C2 rule 2 [Villem]: late price differences and landed costs forward their taken share through part C
  for FIFO, specific and average items (average by the receipt's virtual layer), when the company's dated late-cost
  rule is 2; rows without a rule keep rule 1; cycle members never forward (their settlement takes the difference).
- **C-M4.** The *Not in this increment* list loses "standard cost" and "specific cost".
- **C-M5 (M3b).** Cycle members: `average` only; unknowns per member stream, settled oldest period first, in pages; `cost.settle-cycle`, `cost-cycle/…`, `cost-cycle-stream/…`, `cost-cycle-order/…`, the
  `cost.cycle-unsettled` blocker, the `cost.cycles` and `cost.cycle` reads. After a settlement, a member stream's
  part B pool continues from the settled closing value: the change enters the stream as an adjustment on the period's
  last day and flows into later outbounds as any adjustment does.

**Orders (`orders.md`):**
- **O-M1 (M1).** Receipts of standard items post PPV; the slot returns the PPV account for their invoice
  differences, and no price-difference movement is made.
- **O-M2 (M3).** The landed-cost charge line on `purchase.post-invoice`, its credit memo and reversal
  (`purchase.charge-over-credited`); rule 2 on price-difference movements.
- **O-M4 (M1, M2).** Purchase returns of standard items post their difference to PPV with the vendor; sales returns
  of standard items follow the shipment. `item.availability` subtracts production reservations; shipments and
  purchase returns respect them (`stock.reserved`).
- **O-M3 (M4).** Subcontract lines, `purchase.subcontract-link`, the Manufacturing contributors on receipts,
  receipt reversals, invoices, credit memos and their reversals.

**Design doc:** the *Actual-cost production* row, the *Tests* line, and the sentence "cost flow therefore never loops
back on itself, even with rework or circular BOMs", which becomes "continuous cost flow never loops back; circular
production is settled per period by an exact solution of the cycle's costs" (decisions 1 and 24).

**Finance:** `account.uses` gains the use `wip` (owner `manufacturing`), refused by the generic `account.in-use`.

**Kernel:** `JournalLine.CostObject` (`CostObjectRef(Kind, Id)`) and `explain` by cost object; journal lines on COGS
from `CA` carry `earlierSale` for reports.

**Reporting:** the income statement can show COGS adjustments of earlier sales as their own line (`cogs.adjustments`).

## Localization

`Localization.EE` adds two pack versions (O3 shipped 16), each step in the module that owns it, as the inventory
steps check `inventory.registered` (decisions 71 and 81):

**Version 17 (M1): accounts, series, PRODUCTS setups.**
- **Inventory step:** accounts **1530** *Valmistoodang* (finished goods; asset, no direct posting), **4030** *Müüdud
  valmistoodangu kulu* (cost of products sold; expense), **4040** *Ostuhinna hälbed* (PPV), **4060** *Standardkulu
  ümberhindlus* (standard revaluation); product posting group **PRODUCTS** *Valmistooted*, tax default `STANDARD`,
  inventory setup PRODUCTS → 1530 / 4000; PPV 4040 and revaluation 4060 on the GOODS and PRODUCTS inventory setups
  (for an existing GOODS setup an update step that runs only when GOODS is still as the pack made it, as the 1500
  upgrade does); series `SV-`.
- **Orders step:** order posting setup **PRODUCTS** → GRNI 2110, SNI 1510, COGS **4030**, price difference 4000
  (review M10).
- **Manufacturing step** (`manufacturing.registered`): accounts **1520** *Lõpetamata toodang* (WIP; asset, no direct
  posting), **4050** *Tootmise hälbed* (production variances), **4070** *Ebatavalised tootmiskaod* (abnormal loss, IAS
  2.16), **4400** *Toodangu kulude kapitaliseerimine varudesse* (capitalisation of production costs into
  inventories); manufacturing setup GOODS and PRODUCTS → WIP 1520, every variance type and the cost difference account
  4050, abnormal loss 4070; settings → applied labour and applied machine 4400; series `MO-`, `MP-`.

*Amended by auto-pack-updates (#505):* the version 17 steps reach existing companies automatically through the pack
update worker, except `inventory-setup-standard:GOODS`, which changes an existing setup (Modifying) and waits for a
person's *Update pack*.

**Version 18 (M2): the income statement by nature.**
- **Inventory step:** account **4080** *Valmistoodangu varude korrigeerimine* (adjustment of finished goods; expense;
  free in the EE chart, which has only 4000 in 40xx before v17's 4030–4070); PRODUCTS inventory setup → adjustment and
  revaluation **4080** (the guarded update step), so count differences and standard revaluations of finished goods
  land in the inventory-change line.
- **Manufacturing step:** settings → capitalisation **4400**; GOODS inventory setup → `productionConsumptionAccount`
  **4000** (the guarded update step).
- **The mapping** (Estonian Accounting Act, income statement scheme 1; decision 32, MF186): *Kaubad, toore, materjal ja
  teenused* ← 4000, 4040, 4060; *Tööjõukulud* ← 42xx; *Valmis- ja lõpetamata toodangu varude jääkide muutus* ← 4030,
  4050, 4070, 4080 and the **whole 44xx range** (with the opposite sign: an increase of stock reduces expenses). So any
  absorption account a company adds under 44xx (an overhead rule's, say) still foots. An absorption account outside
  the mapped set breaks the footing; the pack uses 4400 for every absorption.

*Amended by ee-products-vat-mapping (#599), version 22:* the inventory step's PRODUCTS group, which version 17 gave only
the general setup DOMESTIC × PRODUCTS, also gets **EU × PRODUCTS** and **FOREIGN × PRODUCTS** → 3000 / 4030 (Additive)
and the VAT treatment mapping rows of GOODS for PRODUCTS (`eu`: sales → EU-GOODS, purchases → RC-EU-GOODS; `non-eu`:
sales → EXPORT), set by guarded Modifying steps that a person accepts and that never overwrite a mapping the company
changed. See [ee-products-vat-mapping](ee-products-vat-mapping.md).

## Givens

Company "Demo OÜ", EUR, Estonian pack v18, with the givens of `inventory.md`, `costing.md` and `orders.md`. Periods:
October 2026 closed; November 2026 to February 2027 open. Location **PLANT** "Plant" (no bins) and **SUB-V3** "At
Värvimine" (no bins). The scenarios use distinct accounts so every line can be seen:

| Setup | Accounts |
| --- | --- |
| Inventory GOODS | inventory 1500, adjustment 4000, PPV 4040, revaluation 4060 |
| Inventory PRODUCTS | inventory 1530, adjustment 4000, PPV 4040, revaluation 4060 |
| Orders GOODS and PRODUCTS | GRNI 2110, SNI 1510, COGS 4010, price difference 4020 |
| Manufacturing GOODS and PRODUCTS | WIP 1520; material usage 4051, material cost 4052, labour rate 4053, labour efficiency 4054, machine rate 4055, machine efficiency 4056, overhead 4057, subcontracting 4058; cost difference 4059; abnormal loss 4440 |
| Manufacturing settings | applied labour 4410, applied machine 4420 |

**Work centers** (rates from 1 Oct): **CNC** labour 30.00, machine 50.00; **ASSY** labour 30.00, machine 0, and
from 4 Nov labour 32.00; **FIT** labour 30.00; **SORT** labour 43.00; **PLANE** labour 30.00; **SUBPAINT** subcontract,
vendor **V3** "Värvimine OÜ".

**Overhead rules** (from 1 Oct, absorption 4430): **OH-CNC** 20.00 per CNC hour (`variable`; MF242–MF244 make it `fixed`); **MOH-T** 5% of material, scope
item TABLE.

**Items:**

| Item | Group | Unit | Tracking | Method | Role |
| --- | --- | --- | --- | --- | --- |
| **B** `BOARD` | GOODS | PCS | none | standard 4.00 | purchased |
| **SW** `SCREW` | GOODS | PCS | none | average (planned 0.10) | purchased |
| **R** `RESIN` | GOODS | KG | lot | FIFO (planned 7.60) | purchased |
| **T** `TABLE` | PRODUCTS | PCS | lot | standard 67.47 | made |
| **K** `KIT` | PRODUCTS | PCS | none | FIFO | made, actual cost |
| **TP** `TABLE-P` | PRODUCTS | PCS | lot | standard 79.47 | made, subcontracted paint |
| **STEEL** | GOODS | M | none | average (planned 100.00) | purchased |
| **CTRL** `CONTROLLER` | GOODS | PCS | serial | specific (planned 200.00) | purchased |
| **M** `MACHINE` | PRODUCTS | PCS | serial | specific | made, actual cost |
| **MS** `MACHINE-S` | PRODUCTS | PCS | serial | standard 820.00 | made |
| **NUT** | GOODS | PCS | none | standard 0.333333 | purchased |

**BOMs and routings** (certified version V1 from 1 Oct):
- T: B 4, SW 16, R 0.5. Routing: 10 CNC setup 1.0 run 0.2 crew 1; 20 ASSY run 0.5 crew 1; standard lot size 10.
- K: SW 10, R 0.5; no routing.
- TP: T 1. Routing: 10 SUBPAINT, subcontract price 12.00.
- M and MS: STEEL 2, CTRL 1. Routing: 10 FIT run 14.0.

**Cost version STD-2026**, effective 1 Nov, activated on 1 Nov for B, T, TP, MS and NUT before any stock:
- set: B 4.00, NUT 0.333333; planned SW 0.10, R 7.60, STEEL 100.00, CTRL 200.00;
- rolled, single-level per unit:
  - **T 67.47**: material 21.40 (B 16.00, SW 1.60, R 3.80), material-overhead 1.07, labour 24.00 (CNC 0.3 h 9.00,
    ASSY 0.5 h 15.00), machine 15.00, manufacturing-overhead 6.00;
  - **TP 79.47**: material 67.47, subcontracting 12.00;
  - **MS 820.00**: material 400.00 (STEEL 200.00, CTRL 200.00), labour 420.00 (FIT 14 h).

**G-STOCK** (PLANT, 1 Nov): GR-1 from V1, B 100 × 4.00 (400.00); GR-2 from V1, R lot L-R1 10 × 8.00 (80.00); GR-3
from V1, R lot L-R2 10 × 9.00 (90.00); ST-1 SW 1,000 × 0.10 (100.00); ST-2 STEEL 100 × 100.001 (10,000.10); CTRL
received on GR-4 from V1 on five lines, one serial each: C-1 200.00, C-2 250.00, C-3 200.00, C-4 300.00, C-5 200.00.

**G-MO1** (standard T, one output): MO-1 T 10 at PLANT, created and released 2 Nov. Then:
- **MP-1** 3 Nov consumption: B 42, SW 160, R 5 lot L-R1;
- **MP-2** 4 Nov time: op 10 hours 3.5; op 20 hours 5.5;
- **MP-3** 5 Nov output T 10 lot T-1.

## 1. Work centers and overhead rules (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF1 | — | `work-center.create` CNC "CNC machining", rates from 1 Oct labour 30.00 machine 50.00 | Record version 1. The `work-center` lookup finds it. The rate on 3 Nov is 30.00 / 50.00 |
| MF2 | ASSY | `work-center.update` ASSY add rate from 4 Nov labour 32.00; then add one from 1 Nov | Version 2: the rate on 3 Nov is 30.00 and on 4 Nov 32.00. The second is refused `work-center.rate-version-past` (`rates[1].validFrom`) |
| MF3 | — | `work-center.create` with: code `cnc 1`; a blank name; kind `subcontract` without `vendorId`; rates on a subcontract work center; a negative rate | `work-center.code-invalid`; `work-center.name-required`; `work-center.vendor-required`; `work-center.rates-not-used`; `work-center.rate-invalid` (`rates[0].labourRate`) |
| MF4 | — | A time posting on 15 Sep at a work center whose first rate is from 1 Oct | `work-center.no-rate` (`lines[0].operationNo`, args `date`) |
| MF5 | — | `overhead-rule.set` OH-CNC basis `work-center-hour` CNC 20.00; MOH-T `material-percent` 5 scope item TABLE; a `per-unit` rule without scope; a `work-center-hour` rule without work center; absorption 1520 | Two records. Refused: `overhead-rule.scope-required`; `overhead-rule.work-center-required`; `account.in-use` (`absorptionAccount`, args `use` wip) |
| MF6 | — | `manufacturing.set-posting-setup` PRODUCTS with WIP 1520 while it allows direct posting; with WIP 1500 (inventory); then valid; then WIP 1521 | `manufacturing.account-allows-direct-posting` (`wipAccount`); `account.in-use` (`wipAccount`, args `use` inventory); version 1; `manufacturing.account-locked` (`wipAccount`). `account.uses` lists (1520, wip, manufacturing) |

## 2. BOMs, routings and the production graph (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF10 | — | `bom.save-version` T V1 from 1 Oct: B 4, SW 16, R 0.5; `bom.certify` T V1 | Draft, then certified. `bom.where-used?componentItemNo=BOARD` lists T V1. The production graph has T←B, T←SW, T←R |
| MF11 | T V1 certified | `bom.save-version` T V1 again; `bom.save-version` T V2 from 1 Dec with B 5; certify V2 | The first is refused `bom.version-certified` (`versionCode`). V2 is certified. On 30 Nov the version used is V1, on 1 Dec V2 |
| MF12 | — | `bom.save-version` with: quantity 0; scrap 101; an unknown component; a co-product BOM whose first output is not the item; a `returned` output naming an input line the BOM does not have | `bom.quantity-invalid` (`lines[0].quantityPer`); `bom.scrap-invalid`; `item.not-found` (`lines[0].componentItemNo`); `bom.primary-output` (`outputs[0].itemNo`); `bom.returned-component-invalid` (`outputs[1].returnsComponent`) |
| MF13 | T V1 certified (T←B); a BOM of B with component T | `bom.certify` B V1 | Certified. The graph has B←T and T←B, but both are standard, so they form no cycle: `cost.cycles` is empty and costs flow continuously (a standard item cuts every loop through it) |
| MF14 | T V1 and V2 certified | `bom.close-version` T V2; create an order of T dated 2 Dec | The order uses V1 (V2 is closed) |
| MF15 | — | `routing.save-version` T V1: 10 CNC setup 1.0 run 0.2; 20 ASSY run 0.5; lot size 10; certify | Certified. An operation at SUBPAINT with hours is refused `routing.hours-not-used`; at CNC with a subcontract price `routing.subcontract-price-not-used`; operation 10 twice `routing.operation-duplicate` |
| MF16 | MF10, MF15 | The `bom` record T and the `routing` record T | Versions with their status, valid-from, lines and who certified them |

## 3. Standard cost: method, set and roll-up (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF25 | — | `item.create` B with costing method `standard`; an item with `specific` and tracking none | B is created. The second is refused `item.specific-needs-tracking` (`costingMethod`) |
| MF26 | B standard, no active standard | `stock.post-receipt` B 10 × 4.00 | `item.standard-cost-missing` (`lines[0].itemNo`), suggesting `standard-cost.activate` |
| MF27 | — | `standard-cost.create-version` STD-2026 effective 1 Nov; `standard-cost.set` STD-2026 B material 4.00; SW material 0.10; R 7.60 | Record `cost-version/{company}:STD-2026`. B's entry 4.000000 (`set`); SW and R planned costs |
| MF28 | MF27; MOH-T; rates as givens | `standard-cost.roll-up` STD-2026 `itemNos` [TP] | T first, then TP. T: material 21.400000 (B 4 × 4.00, SW 16 × 0.10, R 0.5 × 7.60), material-overhead 1.070000, labour 24.000000 (CNC (1.0/10 + 0.2) × 1 × 30 = 9.00; ASSY 0.5 × 30 = 15.00; ASSY's 32.00 is from 4 Nov), machine 15.000000, manufacturing-overhead 6.000000 (0.3 × 20), total 67.470000. TP: single-level material 67.470000, subcontracting 12.000000, total 79.470000; rolled-up material 21.40, material-overhead 1.07, labour 24.00, machine 15.00, manufacturing-overhead 6.00, subcontracting 12.00. Both cost sheets stored |
| MF29 | STD-2026 without SW's planned cost | Roll-up [T] | `standard-cost.component-cost-missing` (`itemNos`, args `item` SCREW, `version` STD-2026), suggesting `standard-cost.set`. Nothing written |
| MF30 | Routing of T with lot size 3 instead of 10 | Roll-up [T] | CNC hours 1.0/3 + 0.2 = 0.5333…; labour element 16.000000 + 15.000000 = 31.000000; machine 26.666667; manufacturing-overhead 10.666667: each element rounded once with `round6` |
| MF31 | MF28 | Roll-up [T] again with nothing changed | Same entries; the event says `unchanged`. `standard-cost.set` on T in STD-2026 after it is active is refused `standard-cost.version-active` |
| MF32 | MF28 | Simulate the roll-up | The entries are returned and nothing is written |

## 4. Activation and revaluation (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF35 | STD-2026 entries, no stock | `standard-cost.activate` B STD-2026 1 Nov; T, TP, MS, NUT likewise | Each is active from 1 Nov. No movement, no entry, no number |
| MF36 | G-STOCK and G-MO1 (B/PLANT 58 / 232.00); STD-2027 effective 1 Dec with B 4.20 | `standard-cost.activate` B STD-2027 1 Dec | A `standard-revaluation` movement on B/PLANT, quantity 0, value round(58 × 4.20) − 232.00 = +11.60. Entry **SV-1** 1 Dec: 1500 +11.60 (BOARD/PLANT), 4060 −11.60. B/PLANT 58 / 243.60 |
| MF37 | MF36; STD-2027 rolled for T (material 22.20, material-overhead 1.11, labour 25.00 with ASSY at 32.00 on 1 Dec, machine 15.00, manufacturing-overhead 6.00, total 69.31); T/PLANT 10 / 674.70 | `standard-cost.activate` T STD-2027 1 Dec | SV-2: 1530 +18.40 (TABLE/PLANT), 4060 −18.40. T/PLANT 693.10 = round(10 × 69.31). *Erratum (#194, M1): the row said total 68.31, which left out ASSY's 1 Dec rate; the M1 test sets T's entry by hand at 68.31 (+8.40) to test the same posting* |
| MF38 | MF36 | `standard-cost.activate` B STD-2026 2 Dec (back to the earlier version) | SV-3: 1500 −11.60, 4060 +11.60. B/PLANT 232.00 again |
| MF39 | STD-2027 effective 1 Dec | Activate B on 30 Nov; activate W (average); activate B STD-2027 again after MF36; activate STD-2027 for an item without an entry; activate on 1 Dec when B/PLANT last moved 2 Dec | `standard-cost.before-effective` (`postingDate`); `standard-cost.not-standard-item` (`itemNo`); `standard-cost.already-active`; `standard-cost.entry-missing`; `stock.backdated` (`postingDate`, args `item`, `location`, `lastDate`) |
| MF40 | STD-2027 entries for B, T, TP, MS | Simulate the plan "activate all" (four `standard-cost.activate`) | The plan returns SV-1 … SV-n previews and every revaluation, and writes nothing |

## 5. Standard valuation and purchase price variance (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF41 | G-STOCK (B/PLANT 100 / 400.00); PO-9 from V1: B 50 × 4.20, issued | `purchase.post-receipt` GR-9 10 Nov: B 50 | Inventory round(150 × 4.00) − 400.00 = +200.00 (BOARD/PLANT); GRNI 2110 −210.00 (V1); PPV 4040 +10.00 (V1) |
| MF42 | MF41 | `purchase.post-invoice` PI-9 matching GR-9 line 1: 50 × 4.30 | 2110 +210.00; 4040 +5.00 (V1); input VAT and payables as usual. No price-difference movement. B/PLANT stays 150 / 600.00 |
| MF43 | MF41 before MF42 | `purchase.reverse-receipt` GR-9 | Inventory −200.00 (600.00 − round(100 × 4.00)); 2110 +210.00; 4040 −10.00: the receipt's PPV is reversed exactly (no rule difference, the standard did not change). GRNI and PPV net to zero |
| MF44 | G-STOCK | `stock.post-receipt` B 3 × 4.10 offset 4000; then B 2 without `unitCost` | First: 1500 +12.00, 4000 −12.30, 4040 +0.30. Second: 1500 +8.00, 4000 −8.00 |
| MF45 | NUT active at 0.333333, no stock | Three `stock.post-receipt` of NUT 1 × 0.333333 offset 4000; then issue 1; then a count at 1 with `unitCost` | Receipts: 0.33, 0.34 (round(2 × s) − 0.33 = 0.67 − 0.33) and 0.33; the second's offset is 0.33 and PPV −0.01. The stream is 3 / 1.00 = round(3 × s). Issue: 1.00 − round(2 × s) = 0.33. The count is refused `count.unit-cost-standard` (`lines[0].unitCost`) |
| MF46 | G-STOCK | `stock.post-transfer` B 3 PLANT → SHOP; then `stock.reverse` of it after STD-2027 (4.20) is active | Transfer: out 400.00 − round(97 × 4) = 12.00, in round(3 × 4) = 12.00. Reversal after the change: SHOP out round(3 × 4.20) = 12.60 (whole stream), PLANT in round(100 × 4.20) − round(97 × 4.20) = 12.60; both lines at the rule and no difference. The adjustment account takes only a rule difference (none here) |
| MF47 | Any history of M1 commands with standard items (a property) | — | Every standard stream's value equals round(Q × active standard) after every commit. The costing worker's adjustments on standard streams are all 0.00 |
| MF48 | MF41 | `purchase.post-return-shipment` PRT-1 to V1: GR-9 line 1, B 10 | Inventory round(150 × 4.00) − round(140 × 4.00) = −40.00 (BOARD/PLANT); 2110 +42.00 (V1, 10 × 4.20 uninvoiced); 4040 −2.00 (V1). The difference goes to PPV with the vendor, not to 4000 |
| MF49 | G-MO1; SH-7 ships T 4 lot T-1 to C1 at 674.70 − round(6 × 67.47) = 269.88 | `sales.post-return-receipt` SRT-1: SH-7 line 1, T 1 | Value `follows` the shipment: round(269.88 × 1 / 4) = 67.47; the rule gives round(7 × 67.47) − 404.82 = 67.47; Δ 0.00. Entry: 1530 +67.47, 4010 −67.47 (C1) |

## 6. Production orders (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF50 | Givens | `production.create-order` T 10 at PLANT, start 2 Nov | MO-1 draft, version 1: components B 40, SW 160, R 5 (line 1–3); operations 10 CNC 3.0 h, 20 ASSY 5.0 h; output T 10; sharing `planned` |
| MF51 | MF50 | `production.release-order` MO-1 | Released; the cost sheet snapshot is STD-2026's for T |
| MF52 | — | Create orders: of B (no BOM); T quantity 0; T start 15 Sep (no version valid); K while K is `average`; MS quantity 1.5 | `production.bom-missing` (`itemNo`); `production.quantity-invalid`; `production.bom-missing` (args `date`); `production.average-output` (`itemNo`); `production.quantity-invalid` (whole units for serials) |
| MF53 | MO-1 released, 4 output | `production.change-order` MO-1 quantity 12; then 3 | Version 2: components and hours scaled to 12. Then `production.quantity-below-output` (args `output` 4) |
| MF54 | MO-1 released, no posting; then one consumption | `production.cancel-order` MO-1 | Cancelled. After a posting: `production.order-has-postings`, suggesting `production.close-order` |
| MF55 | MO-1 draft | Consumption on MO-1 | `production.order-not-released` (`orderNo`), suggesting `production.release-order` |
| MF56 | T has no active standard | Release an order of T | `item.standard-cost-missing` (`orderNo`) |

## 7. Consumption, time and output (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF57 | G-STOCK, MO-1 released | MP-1 (G-MO1) | B 400.00 − round(58 × 4) = 168.00; SW round(100.00 × 160 / 1000) = 16.00; R provisional round(170.00 × 5 / 20) = 42.50. Material overhead round(5% × 226.50) = 11.33. Entry MP-1 3 Nov: 1520 +226.50 (MO-1, material), 1520 +11.33 (MO-1, material-overhead), 1500 −168.00 (BOARD/PLANT), 1500 −16.00 (SCREW/PLANT), 1500 −42.50 (RESIN/PLANT), 4430 −11.33. Movement kind `consumption`, production reference MO-1 |
| MF58 | MF57 | The workers run | CA-1 3 Nov (RESIN/PLANT): the line takes L-R1 5 / 40.00: 1500 +2.50 (RESIN/PLANT), 1520 −2.50 (MO-1). The production cost stream records the consumption at 40.00. MO-1's WIP: charged 224.00 + 11.33 = 235.33, attributed 0 |
| MF59 | MO-1 | Consumption of T (the output); of an unplanned component W 1; of R without a lot | `production.component-is-output` (`lines[0].itemNo`); W posts as an unplanned component line, expected 0, and the graph gains TABLE←WIDGET; `stock.lot-required` |
| MF60 | TP is made from T (BOM TP); MO-1 is an order of T | Consumption of TP 1 into MO-1 | Posts at TP's standard 79.47 (1520 +79.47 (MO-1), 1530 −79.47). The graph gains TABLE←TABLE-P; T and TP are standard, so no cycle forms |
| MF61 | MF57 | MP-2 (G-MO1) | CNC: labour round(3.5 × 30) = 105.00, machine 175.00, overhead 70.00; ASSY on 4 Nov at 32.00: labour 176.00. Entry: 1520 +281.00 (labour), +175.00 (machine), +70.00 (manufacturing-overhead), 4410 −281.00, 4420 −175.00, 4430 −70.00 |
| MF62 | MO-1 | Time on op 30; on SUBPAINT's operation of an order of TP; hours 0 and labour 0 | `production.operation-not-found`; `production.operation-is-subcontracted`; `production.hours-invalid` |
| MF63 | MF61 | MP-3 (G-MO1): output T 10 lot T-1 | Standard value round(10 × 67.47) = 674.70. Entry: 1530 +674.70 (TABLE/PLANT), 1520 −674.70 as material −214.00, material-overhead −10.70, labour −240.00, machine −150.00, manufacturing-overhead −60.00 |
| MF64 | MF63 | Output T 1 more; then the same with T's BOM version having `overOutputTolerancePercent` 10 | `production.over-output` (`lines[0].quantity`, args `planned` 10, `output` 10, `requested` 1, `allowed` 10), suggesting `production.change-order`. With the tolerance T 1 more posts (allowed 11); a further 1 is refused (`allowed` 11) |
| MF65 | MO-1 | Output of T without a lot; with lot T-1 and a different expiry from an earlier T-1 | `stock.lot-required`; `stock.lot-expiry-conflict` |
| MF66 | G-MO1 (MP-3 dated 5 Nov) | `production.post-time` on MO-1 dated 4 Nov | `production.backdated` (`postingDate`, args `lastDate` 2026-11-05). Nothing written |
| MF67 | SW/PLANT 1,000 / 100.00 (`average`), the workers caught up | `item.change-costing-method` SW to `fifo` on 6 Nov, reason "actual-cost output"; then `item.reverse-costing-method-change`; then the change again and an issue of SW 1, and the reversal | A `method-change` movement on SW/PLANT: one layer 1,000 / 100.00; no entry. The reversal restores `average`. After the issue: `item.moved-since-method-change` (`itemNo`). From `fifo` to `average`: `item.method-change-not-supported` |
| MF68 | GLUE (GOODS, average) at PLANT: 1 Nov stock receipt 100 × 1.00; 1 Dec 100 × 2.00; 10 Dec issue 100 at the average 1.50 (150.00); on hand 100 / 150.00. The financial year is the calendar year | `item.costing-method-change-effect?itemNo=GLUE&date=2027-01-01`; `item.change-costing-method` GLUE to `fifo`, `postingDate` 1 Jan 2027, `openingValue` `fifo`, `restatementAccount` 2900, reason "becomes an actual-cost output, material effect"; then `item.reverse-costing-method-change` | The read: GLUE/PLANT carrying 150.00, FIFO value 200.00 (the 1 Dec receipt covers the 100 on hand), difference +50.00. The change: a `method-change` movement opening one layer 100 / 200.00; entry 1 Jan: 1500 +50.00 (GLUE/PLANT), 2900 −50.00. The reversal: 1500 −50.00, 2900 +50.00, `average` again at 100 / 150.00. Comparatives (2026) are not restated |
| MF69 | MF68 before the change (the financial year is the calendar year) | The change with `openingValue` `fifo` dated 15 Dec 2026; dated 1 Jan 2027 without `restatementAccount`; dated 1 Jan 2027 with `restatementAccount` 4000 (an expense account); dated 1 Jan 2027 with 2900 | `item.restatement-date-invalid` (`postingDate`, args `date` 2026-12-15, `yearStart` 2027-01-01): 15 Dec is not the first day of a financial year; `item.restatement-account-required` (`restatementAccount`); `item.restatement-account-invalid` (`restatementAccount`, args `account` 4000): not an equity account; with 2900 it commits as MF68 (1 Jan 2027 is the first day of financial year 2027) |

## 7b. Lot dimensions and reservations (M2)

Givens **G-COIL**: items **COIL-2000**, **COIL-1000** and **COIL-1250** "Steel coil 2 mm × 2000 / 1000 / 1250 mm",
GOODS, unit `M` (running metres), lot, specific, `lotAttributes` width, thickness, length, weight,
`lengthIsQuantity`. **GR-80** from V1, 1 Dec, at PLANT: COIL-2000 lot K-1 60 × 32.00 (width 2000, thickness 2,
length 60, weight 1,884); COIL-1000 lot K-2 30 × 16.00 (1000, 2, 30, 471); COIL-1250 lot K-3 24 × 20.00 (1250, 2,
24, 471); COIL-1000 lot K-4 2 × 16.00 (1000, 2, 2, 31.4), an end piece.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF230 | Givens | GR-80; then a receipt of COIL-1000 lot K-5 without weight; a receipt into K-2 with width 1100; `item.update` SW with `lotAttributes` width | Lots created with their attributes (`stock-lot` version 1). Then `lot.attributes-required` (`lines[0].lotAttributes`, args `missing` [weight]); `lot.attributes-conflict` (`lines[0].lotAttributes.width`, args `width` 1000); `item.lot-attributes-need-lots` (`lotAttributes`) |
| MF231 | G-COIL | `stock.lots?itemNo=COIL-2000,COIL-1000,COIL-1250&widthMin=1000&lengthMin=3`; then `?itemNo=COIL-1000&widthMin=1100`; then without `itemNo`, and with 21 items; then `lot.correct-attributes` K-2 width 1010, reason "remeasured", and the first query again | K-2 (1000, 30 m), K-3 (1250, 24 m), K-1 (2000, 60 m): the three index ranges merged by width key; K-4 is left out (2 m). With `widthMin=1100` on COIL-1000: empty (the range starts at key 000001100000). Without an item: `query.parameter-required` (`itemNo`); 21 items: `query.parameter-invalid` (`itemNo`, args `max` 20). After the correction the index entry moves from 000001000000 to 000001010000 in the same commit, and the first query lists K-2 (1010, 30 m) first. A width of 1000.0005 mm: `lot.attributes-invalid` (args `width`) |
| MF232 | G-COIL | A consumption of COIL-2000 21 m lot K-1 (MF251); then `stock.lots?itemNo=COIL-2000&lengthMin=40` | K-1's remaining length is 39 m (its on hand); the lookup is empty |
| MF233 | G-COIL | `lot.correct-attributes` K-3 weight 468, reason "reweighed"; without a reason | Version 2 with weight 468; version 1 kept; no entry. Without a reason: ~~`command.reason-required`~~ `kernel.reason-required` (erratum E2 below) |
| MF234 | G-COIL; MO-80 (MF250) needs COIL-2000 21 m | `production.release-order` MO-80 | Reservation MO-80 line 1: COIL-2000 21 m at PLANT, any lot. `item.availability` COIL-2000/PLANT: on hand 60, reserved for production 21, available 39 |
| MF235 | MF234 | `production.reserve` MO-80 line 1, 21 m lot K-1; then `stock.post-issue` COIL-2000 45 lot K-1 | The reservation names K-1. The issue: `stock.reserved` (`lines[0].quantity`, args `onHand` 60, `reserved` 21, `available` 39) |
| MF236 | MF235 | MO-80 consumes 21 m of K-1 (MF251) | The reservation goes to 0; available 39 |
| MF237 | MF234 | `production.change-order` MO-80 to 5 batches (15 m); then `production.close-order` | Reservation 15; after the close 0 |
| MF238 | MF234 | `production.reserve` MO-80 line 1, 25 m; 70 m | `reservation.over-expected` (args `open` 21) both times; 25 is over the line's open quantity too |
| MF239 | G-COIL; MO-85 and MO-86 (BLANK alternative B, 10 batches each: COIL-1000 30 m) released with no stock left to reserve | `production.reserve` 30 m lot K-2 on MO-85 and on MO-86, concurrently, many rounds | Exactly one commits. The other reruns on COIL-1000/PLANT and is refused `reservation.unavailable` (args `available` 0) |
| MF240 | G-COIL (COIL-1000: K-2 30 + K-4 2 = 32 m) | `production.release-order` MO-85 and MO-86 concurrently, MO-85's commit first | Both commit, serialised on the stock stream: MO-85 (creation sequence 1) reserves 30, MO-86 (sequence 2) 2 with a shortage of 28, shown on `production.order` and `item.availability`. With MO-86 first the roles swap |
| MF241 | MF240 | `sales.post-shipment` of COIL-1000 5 m | `stock.reserved` (args `onHand` 32, `reserved` 32, `available` 0). Then a count of COIL-1000 at PLANT finds K-2 20 m (K-4 2 m as booked): on hand 22, reserved 32, so the count reduces 10 in the same commit: no reservation names K-2; of the no-lot ones, newest creation sequence first, MO-86's (sequence 2) 2 → 0, then MO-85's (sequence 1) 30 → 22. Reserved 22 = on hand; `reservation.short` on MO-85 (8) and MO-86 (30) |

## 7c. Fixed overhead and abnormal loss (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF242 | G-MO1 with OH-CNC `fixed`, normal capacity 100 h per month, `expenseAccounts` [4300]; CNC's only hours in November are MP-2's 3.5 h; `production.fixed-overhead-actual` November gives 2,000.00 | `production.settle-fixed-overhead` OH-CNC 2026-11 with `actualFixedOverhead` 2,000.00; `production.absorption` November | A = min(20.00 × 3.5, 2,000.00 × 3.5 / 100) = 70.00 = what was absorbed: nothing posts. The read shows normal 100 h, actual 3.5 h, F_actual 2,000.00, volume variance 2,000.00 − 70.00 = 1,930.00, which stays in the P&L (4300 less 4430). Then `overhead-rule.set` OH-ASSY `fixed` on ASSY with `expenseAccounts` [4300] and filter WORKCENTER=ASSY: `overhead-rule.expense-accounts-invalid` (`expenseAccounts`, args `rule` OH-CNC), because OH-CNC has 4300 with no filter. After OH-CNC is set with filter WORKCENTER=CNC, OH-ASSY commits |
| MF243 | OH-CNC as MF242; in December two actual-cost orders of K with a CNC operation, MO-90 with 60 h and MO-91 with 65 h; F_actual for December 2,000.00 | The December settlement | H 125 > N 100: A = min(2,500.00, 2,000.00 × 125 / 125) = 2,000.00; excess 500.00: MO-90 round(500.00 × 60 / 125) = 240.00, MO-91 260.00. CA 31 Dec: 1520 −240.00 (MO-90), 1520 −260.00 (MO-91), 4430 +500.00. The workers lower the orders' outputs, and the COGS of units already sold, by the same amounts. Absorbed for December 2,000.00 = F_actual (here also the budget) |
| MF244 | MF243 | A CNC time posting of 5 h on MO-91 dated 30 Dec; `period.close` December | The settlement is stale: `production.overhead-unsettled` (subject OH-CNC, `period` 2026-12). The rerun (F_actual still 2,000.00): H 130, A 2,000.00, excess 600.00: MO-90 round(600 × 60 / 130) = 276.92, MO-91 323.08, posting +36.92 and +63.08 more |
| MF245 | G-K with K's BOM line SW `abnormalTolerancePercent` 10, and SW 105 consumed (10.50) instead of 100 | The workers | Allowance 10 × 1.10 × 10 = 110: no abnormal loss. Shared 50.50: MP-5 round(50.50 × 4 / 10) = 20.20, MP-6 30.30 |
| MF246 | As MF245 with SW 130 consumed (13.00) | The workers | Abnormal 20 × (13.00 / 130) = 2.00: 4440 +2.00, 1520 −2.00 (MO-2). Shared 51.00: MP-5 20.40, MP-6 30.60. The good units do not carry the 2.00 |
| MF247 | Any order history with tolerances (a property) | The workers | Per order: charged = attributed + abnormal loss + WIP; abnormal loss is 0 whenever consumption and hours are within the allowance |
| MF248 | MF243 with F_actual for December 1,800.00 (a lower insurance bill) | The December settlement | A = min(2,500.00, 1,800.00 × 125 / 125) = 1,800.00: the units carry the actual fixed overhead, not the budget. Excess 700.00: MO-90 round(700.00 × 60 / 125) = 336.00, MO-91 364.00; CA 31 Dec: 1520 −336.00 (MO-90), 1520 −364.00 (MO-91), 4430 +700.00. The settlement records F_actual 1,800.00; a later 4300 posting dated in December shows `production.overhead-actual-changed` on `production.absorption`, and the worker reruns with the new amount |
| MF249 | OH-CNC as MF242; January: MO-92 with 50 CNC h and MO-93 with 30 h (H 80 ≤ N 100); F_actual 1,500.00 | The January settlement | Absorbed so far 20.00 × 80 = 1,600.00; A = min(1,600.00, 1,500.00 × 80 / 100) = 1,200.00 (the rate falls to 15.00). Excess 400.00: MO-92 round(400.00 × 50 / 80) = 250.00, MO-93 150.00; CA 31 Jan: 1520 −250.00 (MO-92), 1520 −150.00 (MO-93), 4430 +400.00. Volume variance 1,500.00 − 1,200.00 = 300.00 stays in the P&L. With F_actual 2,000.00 instead: A = 1,600.00, nothing posts |

## 8. Attribution and costing part C (M2)

Given **G-K**: G-STOCK; **MO-2** K 10 at PLANT (FIFO, actual cost), released 2 Nov; MP-4 2 Nov consumption SW 100
(10.00) and R 5 lot L-R1 (provisional 42.50); MP-5 3 Nov output K 4; MP-6 4 Nov output K 6.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF73 | G-K, the workers stopped | — | Provisional outputs from posted values: MP-5 round(52.50 × 4 / 10) = 21.00; MP-6 is the last planned unit, so D = S_n and it takes 52.50 − 21.00 = 31.50. Entries: 1530 +21.00 / 1520 −21.00 and 1530 +31.50 / 1520 −31.50 |
| MF74 | MF73 | The workers run | CA (RESIN): 1500 +2.50, 1520 −2.50 (MO-2). MO-2's stream: C_material = 50.00; MP-5 round(50.00 × 4 / 10) = 20.00 (−1.00); MP-6 50.00 − 20.00 = 30.00 (−1.50). Its CA: 1530 −2.50 (KIT/PLANT), 1520 +2.50 (MO-2), and notices to KIT/PLANT for both lines. KIT's layers: MP-5 in 4, base 21.00, R −1.00; MP-6 in 6, base 31.50, R −1.50. Value on hand 50.00. MO-2's WIP 0 |
| MF75 | MF74 | `stock.post-issue` K 3 on 5 Nov; the workers run | Provisional round(52.50 × 3 / 10) = 15.75. Actual: base take round(21.00 × 3 / 4) = 15.75 plus R share round(−1.00 × 3 / 4) = −0.75: 15.00. Adjustment +0.75 (CA: 1530 +0.75, 4000 −0.75). Layer MP-5 left 1: base 5.25, R left −0.25 |
| MF76 | MF75 with the workers stopped until after the issue | The workers run | The same cents as MF75: the R share does not depend on whether the revaluation came before or after the take |
| MF77 | G-K, a sales order of K 4 shipped SH-1 to C1 on 4 Nov (before the workers run) | The workers run | The shipment takes MP-5's layer: base 21.00, R share −1.00, actual 20.00. CA entries: MO-2's stream 1530 −2.50 / 1520 +2.50; KIT/PLANT forwards −1.00 to the shipment: 4010 −1.00 (C1), 1530 +1.00. COGS for SH-1 = 20.00, the unit's actual cost |
| MF78 | G-K | A consumption on MO-2 naming `forUnit` {K, lot X} | `production.unit-invalid` (`lines[0].forUnit`): K is untracked, so it has no units |
| MF79 | G-STOCK; MO-3 M 2 at PLANT (serial, specific), released; consumption STEEL 4 (round(10,000.10 × 4 / 100) = 400.00, shared); CTRL C-1 for unit SN-1 (200.00) and C-2 for SN-2 (250.00); time FIT 10 h (300.00, shared); output SN-1, then SN-2 | The workers run | Shared C = 700.00. SN-1: round(700.00 × 1 / 2) = 350.00 + 200.00 = 550.00. SN-2: 700.00 − 350.00 + 250.00 = 600.00. The mixed case: each unit has its direct cost plus its share, and 550.00 + 600.00 = 1,150.00, the order's total |
| MF80 | MF79 with the order `equivalent-units` and progress 0.5 reported before SN-1's output | At SN-1's output (shared 700.00) | D = 1 + 0.5 × 1 = 1.5. SN-1 shared round(700.00 / 1.5) = 466.67; WIP keeps 233.33. After SN-2's output D = 2, and both get 350.00: SN-1's −116.67 is posted to its layer and forwarded if it was sold |
| MF81 | MF79 plus CTRL C-3 (200.00) consumed for unit SN-3, a serial of M never output | `production.close-order` MO-3 | At close SN-3's pool of 200.00 moves to the shared pool: shared 900.00. SN-1 round(900.00 / 2) = 450.00 + 200.00 = 650.00 (+100.00), SN-2 450.00 + 250.00 = 700.00 (+100.00). WIP 0.00 |
| MF82 | F at MAIN: layer L1 (10 / 20.00) fully taken by a transfer to SHOP (layer there 10 / 20.00); 4 of those shipped from SHOP to C1 | A revaluation +5.00 reaches L1 (a landed-cost charge, M3) | MAIN: L1's R +5.00, all of it the transfer-out's share: 1500 +5.00 (FILTER/SHOP), 1500 −5.00 (FILTER/MAIN) after the charge's own line, and a notice to SHOP. SHOP records R +5.00 on its transfer-in layer; the shipment's share round(5.00 × 4 / 10) = 2.00: 4010 +2.00 (C1), 1500 −2.00 (FILTER/SHOP). SHOP's layer keeps 3.00 |
| MF83 | MF77, then `sales.reverse-shipment` SH-1 | A further revaluation of MP-5's layer by +0.40 | The shipment's share +0.40 goes to COGS and from its reversal (a `follows` line) back: the follower layer gets R +0.40, and COGS nets to 0.00 for that share |
| MF84 | Any history (a property) | The workers run to quiescence | Every layer's value = base left + R − round(R × T / in); every take's actual = base take + its share; inventory = value on hand per stock reference |
| MF111 | MF77, then `sales.post-return-receipt` SRT-1 of K 1 from SH-1 (follows 1 of 4) | A revaluation +0.40 of MP-5's layer | SH-1's take share +0.40: the returned part round(0.40 × 1 / 4) = 0.10 goes to SRT-1's layer as R; COGS +0.30 (C1): 4010 +0.30, 1530 −0.40, 1530 +0.10 |
| MF112 | F at MAIN: layer L1 10 / 20.00, of which 3 returned to V1 by PRT-2 | A landed-cost charge +5.00 on L1's receipt | The return's share round(5.00 × 3 / 10) = 1.50 goes to 4020 (V1); the layer keeps 3.50 |
| MF113 | G-V steps 1–6 with both workers stopped; MO-10's inbox holds notice 1 dated 10 Dec and then notice 2 dated 28 Nov | `period.close` November | `production.cost-pending` (subject MO-10, `date` 2026-11-28 from the inbox's `pendingMinDate`), although the next notice by number is dated 10 Dec |
| MF114 | G-V with SN-2's output reversed on 5 Jan and output again on 25 Jan, and notices dated 30 Nov and 1 Dec in the same inbox (a property variant of MF94) | The workers at random points, with random batch limits | The same cents per unit and the same amount per period and account in every run: notice runs never mix dates, forwarded shares are dated max(notice, take), attributions max(row, output line), and the reversed line is frozen at its posted provisional |

## 9. Variances of standard outputs (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF85 | G-MO1, the workers run | `production.unit-costs?orderNo=MO-1` | MO-1's stream attributes everything to MP-3 (the order is complete): material 224.00, material-overhead 11.33, labour 281.00, machine 175.00, manufacturing-overhead 70.00 = 761.33; standard 674.70; variance 86.63, shown by type. Nothing is posted yet |
| MF86 | MF85 | The variance split | Material 224.00 − 214.00 = 10.00: usage B (42 − 40) × 4.00 = 8.00, SW 0, R 0; material cost 2.00 (R at 40.00 against 5 × 7.60 = 38.00). Labour 41.00: efficiency CNC (3.5 − 3.0) × 30 + ASSY (5.5 − 5.0) × 30 = 30.00; rate 11.00 (ASSY 32.00 against 30.00 on 5.5 h). Machine 25.00: efficiency (3.5 − 3.0) × 50 = 25.00; rate 0.00. Overhead 0.63 + 10.00 = 10.63. Sum 86.63 |
| MF87 | MF85 | `production.settle-variances` MO-1 2026-11 (the worker, 1 Dec) | CA dated 30 Nov, MO-1: 4051 +8.00, 4052 +2.00, 4053 +11.00, 4054 +30.00, 4056 +25.00, 4057 +10.63, 1520 −86.63 (MO-1). The machine rate variance (0) is left out. MO-1's WIP is 0.00. A second run: `production.cost-up-to-date` |
| MF88 | G-MO1 with MP-3 dated 2 Dec, after STD-2027 (B 4.20, T 68.31) is active from 1 Dec | The workers; December's settlement | The output is round(10 × 68.31) = 683.10 (material 222.00, material-overhead 11.10). Material variance 224.00 − 222.00 = 2.00: usage 8.00 (the snapshot's quantities and prices), material cost −6.00. Overhead 0.23 + 10.00 = 10.23. Labour 41.00 and machine 25.00 as MF86. Total 78.23 = 761.33 − 683.10, posted dated 31 Dec. November's settlement has nothing to post (no output in November) |
| MF89 | MO-4 T 10 as G-MO1, plus an unplanned component W 1 consumed at W/PLANT's average 12.50 | Output T 10 (674.70); the workers | W is in material cost (standard quantity 0): MO-4's material cost variance is MF86's 2.00 + 12.50 = 14.50; total variance 99.13 |
| MF90 | Any standard order history (a property) | The workers and every variance settlement | Per output line and element, the types add up to actual − standard credit; per order, the variance entries add up to actual − Σ standard credits; after each period's settlement, WIP = the unfinished share |

## 10. Villem's case: one order, five units, four periods (M2)

Given **G-V**: G-STOCK; **MO-10** M 5 at PLANT (serial, specific), `planned` sharing, released 2 Nov. Every unit of M
is sold in the period shown, to C1, by a sales order shipment (COGS 4010) and invoice. The workers run after each
step unless stated. Shared costs are STEEL and FIT time; each CTRL is consumed for its own unit.

| Step | Date | Posting | Shared C after | Units (attributed: shared + direct) | Sold |
| --- | --- | --- | --- | --- | --- |
| 1 | 3 Nov | Consumption STEEL 10: round(10,000.10 × 10 / 100) = 1,000.01 | 1,000.01 | — | |
| 2 | 10 Nov | Time FIT 20 h: 600.00 | 1,600.01 | — | |
| 3 | 12 Nov | CTRL C-1 for SN-1: 200.00 | | — | |
| 4 | 20 Nov | Output SN-1: provisional round(1,600.01 / 5) + 200.00 = 520.00 | | SN-1 320.00 + 200.00 = 520.00 | |
| 5 | 25 Nov | Ship SN-1 | | | SN-1: COGS 520.00 |
| 6 | 10 Dec | Time FIT 20 h: 600.00 | 2,200.01 | SN-1 440.00 + 200.00 = 640.00 (+120.00 to COGS) | |
| 7 | 12 Dec | CTRL C-2 for SN-2: 250.00 | | | |
| 8 | 15 Dec | Output SN-2: round(2,200.01 × 2 / 5) − 440.00 + 250.00 = 690.00 | | SN-2 440.00 + 250.00 = 690.00 | |
| 9 | 20 Dec | Ship SN-2 | | | SN-2: COGS 690.00 |
| 10 | 8 Jan | Time FIT 20 h (wrong): 600.00 | 2,800.01 | SN-1 760.00 (+120.00 COGS), SN-2 810.00 (+120.00 COGS) | |
| 11 | 12 Jan | CTRL C-3 for SN-3 200.00, C-4 for SN-4 300.00 | | | |
| 12 | 25 Jan | Output SN-3, SN-4 | | SN-3 round(2,800.01 × 3 / 5) − 1,120.00 = 560.01 + 200.00 = 760.01; SN-4 2,240.01 − 1,680.01 = 560.00 + 300.00 = 860.00 | |
| 13 | 5 Feb | `production.reverse-posting` of step 10; time FIT 15 h for January: 450.00 | 2,650.01 | SN-1 730.00 (−30.00 COGS), SN-2 780.00 (−30.00 COGS), SN-3 730.01, SN-4 830.00 | |
| 14 | 10 Feb | Ship SN-3 | | | SN-3: COGS 730.01 |
| 15 | 15 Feb | Time FIT 20 h: 600.00 | 3,250.01 | SN-1 850.00 (+120.00 COGS), SN-2 900.00 (+120.00 COGS), SN-3 850.01 (+120.00 COGS), SN-4 950.00 (on hand) | |
| 16 | 18–20 Feb | CTRL C-5 for SN-5 200.00; output SN-5 (completes the order): 3,250.01 − round(3,250.01 × 4 / 5) = 650.00 + 200.00 | | SN-5 850.00 | |
| 17 | 28 Feb | `production.close-order` | | No change: the order was complete | |

Shared shares at the end: round(3,250.01 × k / 5) gives 650.00, 650.00, 650.01, 650.00, 650.00 (SN-3 takes the cent).

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF91 | G-V steps 1–5 | Close November | WIP MO-10 = 1,800.01 − 520.00 = 1,280.01 = the unattributed shared cost 1,600.01 − 320.00. `production.wip` shows charged 1,800.01, attributed 520.00. The close commits. COGS for SN-1 is 520.00 |
| MF92 | G-V steps 1–9 | Step 6's CA entries | MO-10's stream: 1530 +120.00 (MACHINE/PLANT), 1520 −120.00 (MO-10); notice to MACHINE/PLANT. MACHINE/PLANT: SN-1's layer R +120.00, all taken by SH for SN-1: 4010 +120.00 (C1), 1530 −120.00. Dated 10 Dec. COGS of SN-1 now 640.00 |
| MF93 | G-V all steps | The end state | COGS: SN-1 520 + 120 + 120 − 30 + 120 = 850.00; SN-2 690 + 120 − 30 + 120 = 900.00; SN-3 730.01 + 120 = 850.01. On hand: SN-4 950.00, SN-5 850.00. Σ units 4,400.01 = STEEL 1,000.01 + time 2,250.00 + CTRL 1,150.00, the order's total actual. MO-10's WIP 0.00 |
| MF94 | G-V with the workers stopped from step 6 to step 16, then run | The end state | Identical cents to MF93 for every unit and every COGS total. The entries are fewer and dated later (costing's date rule) |
| MF95 | G-V with `equivalent-units` sharing; progress 0.25 reported on 20 Nov, 0.5 on 15 Dec and 0.5 on 25 Jan | The units' shared share after steps 4, 8 and 12 (total first, then split by element; material is STEEL, labour is FIT) | After step 4: D = 1 + 0.25 × 4 = 2.0, SN-1 round(1,600.01 / 2) = 800.01 (material 500.01, labour 300.00). After step 8: C = 2,200.01, D = 2 + 0.5 × 3 = 3.5: SN-1 628.57 (285.72 + 342.85), SN-2 1,257.15 − 628.57 = 628.58 (285.72 + 342.86). After step 12: C = 2,800.01, D = 4 + 0.5 × 1 = 4.5: SN-1 622.22 (222.22 + 400.00), SN-2 622.23 (222.23 + 400.00), SN-3 622.22, SN-4 622.23 (as SN-1, SN-2); WIP 2,800.01 − 2,488.90 = 311.11. At the end every value equals MF93 (the order is complete, so D = S_n) |
| MF96 | G-V with **MS** (standard 820.00) instead of M | The variances, shown and settled | Each unit goes into stock at 820.00. `production.unit-costs` shows each unit's actual and variance after every step (after step 4: SN-1 520.00, −300.00, all labour efficiency: 4 h attributed against 14 h × 30.00). The settlements post the change as of each period end: **30 Nov** SN-1 −300.00; **31 Dec** SN-1 +120.00 (640.00), SN-2 −130.00 (690.00); **31 Jan** SN-1 +120.00, SN-2 +120.00, SN-3 −59.99 (760.01), SN-4 +40.00 (860.00); **28 Feb** (the close settles at once) SN-1 to SN-4 +90.00 each, SN-5 +30.00. Final variances SN-1 +30.00 (labour efficiency (15 − 14) × 30), SN-2 +80.00 (+30.00 labour, +50.00 material cost: CTRL 250.00 against 200.00), SN-3 +30.01 (+0.01 material cost), SN-4 +130.00, SN-5 +30.00. Σ 300.01 = 4,400.01 − 5 × 820.00. COGS of each sold unit is 820.00; stock stays at 820.00. WIP equals the unfinished share at every settled period end |

## 11. Reversal, close and reopen (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF97 | MF57 and MF58 (MO-1, before output) | `production.reverse-posting` MP-1 on 4 Nov | B back at the standard rule 400.00 − 232.00 = 168.00, SW follows 16.00, R follows 42.50; 1520 −226.50 and −11.33; 4430 +11.33. The workers: R's reversal follows actual 40.00 (CA 1500 −2.50, 1520 +2.50). MO-1's charged cost is 0 for that posting |
| MF98 | G-MO1 before November's settlement | `production.reverse-posting` MP-3 on 6 Nov | T out 674.70, `fixed` to the output; 1520 +674.70 by element. MP-3 drops out, so November's settlement posts no variance for it. MO-1's WIP 761.33 again. After the settlement (MF87), the same reversal makes December's settlement post the reversal of MF87's lines, dated 31 Dec |
| MF99 | G-MO1; T activated at 68.31 on 1 Dec (T/PLANT 683.10) | Reverse MP-3 on 2 Dec | 1530 −683.10, 1520 +674.70 by the original element credits, 4000 +8.40 (the rule difference) |
| MF100 | MF79 with SN-1 shipped to C1 | `production.reverse-posting` of SN-1's output | `stock.insufficient` (`documentNo`, args serial SN-1): the unit has left stock |
| MF101 | MF79; SN-1 on hand | Reverse SN-1's output | SN-1 leaves at its layer value 550.00 against WIP. Frozen at 550.00; its reversal's actual 550.00 comes back to the shared pool with −550.00, so WIP keeps 550.00 for SN-1's work and the attribution of SN-2 is unchanged until another output |
| MF102 | MP-1 reversed | Reverse MP-1 again; reverse on 2 Nov | `production.posting-already-reversed`; `production.reverse-before-posting` |
| MF103 | G-K before MP-6 (4 of 10 output), the workers run | `production.close-order` MO-2 on 6 Nov | Closed. W_rem = 0: MP-5 takes everything, 50.00. **Posted:** +30.00 over the 20.00 recognised (1530 +30.00 (KIT/PLANT), 1520 −30.00 (MO-2)). **R** of MP-5's layer moves from −1.00 to +29.00 over its base 21.00. A later consumption is refused `production.order-closed`, suggesting `production.reopen-order` |
| MF104 | MF103 | `production.reopen-order` MO-2 on 7 Nov | Released. MP-5 goes back to 20.00: **posted** −30.00 (1530 −30.00, 1520 +30.00), **R** back to −1.00, forwarded the same way |
| MF105 | MO-5 T 10 released, consumption and time posted (761.33), no output | Close; the close's variance settlement | No good output: the settlement posts the WIP to the variance accounts by element (rest types): 4052 +224.00, 4057 +81.33, 4053 +281.00, 4055 +175.00, 1520 −761.33. With an actual-cost item, the worker posts all of it to ~~4059~~ **4440** (abnormal loss; erratum E1 below) |
| MF106 | MF103 | Close again; reopen a released order; reopen dated before the close; close dated before the last posting | `production.order-closed`; `production.order-not-closed`; `production.reopen-before-close`; `production.close-before-posting` |

## 12. Pending cost and the period close (M2)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF107 | G-V steps 1–4 with the production costing worker stopped | `period.close` November | Refused: `period.close-blocked` and `production.cost-pending` (`start`, subject MO-10, args `order`, `date` 2026-11-03), suggesting `production.adjust-cost` |
| MF108 | MF107 | The worker runs; close November | Commits |
| MF109 | G-V steps 1–6 with the costing worker stopped after MO-10's batch (notice to MACHINE/PLANT unread) | `period.close` November and `cost.pending` | Not blocked for November (the notice is dated 10 Dec). Closing December is blocked by `cost.pending` for MACHINE/PLANT (date 2026-12-10, `notice` 1) |
| MF110 | Any history; the workers caught up | `production.wip-reconciliation` | For every order, ledger WIP (production reference) = charged − attributed; no `production.wip-mismatch` |
| MF115 | G-MO1, the workers caught up, November's variance settlement not yet run | `period.close` November | `production.variance-unsettled` (subject MO-1, args `order`, `period` 2026-11), suggesting `production.settle-variances`. After MF87 the close commits |
| MF116 | G-MO1 with MO-1 still released and November's settlement not run; 3 Dec time 1 h on MO-1 op 20 | `production.settle-variances` MO-1 2026-12; then November's (MF87) and December's again | `production.variance-previous-unsettled` (`period`, args `period` 2026-11), nothing written. After November's settlement the December run commits, cumulative over November and December: it posts only December's change (1 h at ASSY's 32.00 against the standard 30.00: labour efficiency 1 h × 30.00 = 30.00 and labour rate 1 h × 2.00 = 2.00: 4054 +30.00, 4053 +2.00, 1520 −32.00) |
| MF117 | G-MO1, November settled (MF87), MO-1 closed 30 Nov; late-cost rule 2 from 1 Nov | 5 Dec PI-2 matching GR-2 line 1 at 8.50 (D 5.00); the workers; `period.close` December | Provisional share (I5): R/PLANT holds 15 ≥ 10, so 1500 +5.00, 4020 −5.00. The worker revalues L-R1 by 5.00; MO-1's take round(5.00 × 5 / 10) = 2.50: 1520 +2.50 (MO-1), 1500 −2.50, dated 5 Dec. Applying the notice changes closed MO-1's fingerprint, and the same commit rewrites `production-variance-pending/…:MO-1`. ~~The close is refused `production.variance-unsettled` (MO-1, 2026-12);~~ *Amended by #598 (decision 93, MF294):* the worker settles December at once after applying the notice: material cost variance 4052 +2.50, 1520 −2.50 (MO-1) on 31 Dec, which removes the entry; the close commits |
| MF118 | Givens (October closed, no setting) | `inventory.set-late-cost-rule` rule 2 from 1 Oct; from 1 Nov; then, after MF138's PI-2 row dated 20 Nov, rule 1 from 15 Nov and from 21 Nov | `inventory.late-cost-rule-past` (`validFrom`, args `date` 2026-10-31); version 1 from 1 Nov commits; `inventory.late-cost-rule-past` (args `date` 2026-11-20); version 2 from 21 Nov commits. Rows dated 1–20 Nov keep rule 2 |

## 13. Co-products, by-products and multi-stage (M3)

Givens for this section:
- **MIX** `TIMBER-MIX` "Mixed bundle", GOODS, `BDL`, lot, specific.
- **Grades** `GRADE-A` … `GRADE-E`, PRODUCTS, `M3`, lot, specific.
- **PB** `PLANED-B`, PRODUCTS, `M3`, lot, specific.
- **BARK**, GOODS, `T`, none, FIFO.
- Vendor **V4** "Veod OÜ" (carrier). Customers C1 and C2.
- **BOM GRADE-A** V1, `co-product`, per batch: input MIX 10; outputs GRADE-A 2.0, GRADE-B 3.0, GRADE-C 4.0,
  GRADE-D 5.0, GRADE-E 6.0, BARK 1.0 by-product at 20.00 per t. Allocation `sales-value`, price list from 1 Oct per
  m³: A 400, B 300, C 200, D 150, E 50. Routing: 10 SORT run 5 h per batch.
- **BOM PB** V1: GRADE-B 1.2 per m³. Routing 10 PLANE run 1.2 h per m³.

**G-TIMBER**:
1. PO-20 from V1: MIX 10 × 300.00; **GR-20** 1 Nov lot M-1: 1500 +3,000.00, 2110 −3,000.00 (V1).
2. **MO-20** GRADE-A, 1 batch, released 2 Nov. 3 Nov consumption MIX 10 lot M-1 (3,000.00). 4 Nov time SORT 5 h
   (215.00). 5 Nov output A 2.0 lot A-1, B 3.0 B-1, C 4.0 C-1, D 5.0 D-1, E 6.0 E-1, BARK 1.0.
3. **MO-21** PB 2.5, released 7 Nov. 8 Nov consumption GRADE-B 3.0 lot B-1; 9 Nov time PLANE 3 h (90.00); 10 Nov
   output PB 2.5 lot PB-1.
4. Shipments: 12 Nov A 2.0 lot A-1 to C1; 13 Nov PB 1.0 lot PB-1 to C2; 14 Nov D 2.0 lot D-1 to C1.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF120 | G-TIMBER step 2 | The output and the workers | BARK at 20.00. Joint for co-products 3,215.00 − 20.00 = 3,195.00 (material 2,980.00, labour 215.00). Weights q × price: A 800, B 900, C 800, D 750, E 300 (Σ 3,550). Cumulative, total first: A round(3,195 × 800 / 3,550) = 720.00; B 1,530.00 − 720.00 = 810.00; C 720.00; D 675.00; E 3,195.00 − 2,925.00 = 270.00. Split by element (material + labour): A 671.55 + 48.45, B 755.49 + 54.51, C 671.55 + 48.45, D 629.58 + 45.42, E 251.83 + 18.17. Entry MP: 1530 +720.00, +810.00, +720.00, +675.00, +270.00 (each grade/PLANT), 1500 +20.00 (BARK/PLANT), 1520 −3,215.00 (MO-20). Provisional equals actual |
| MF121 | G-TIMBER step 3 | The workers | PB 2.5: 810.00 + 90.00 = 900.00 (360.00 per m³) |
| MF122 | G-TIMBER step 4 | COGS | A 720.00 (C1); PB round(900.00 × 1.0 / 2.5) = 360.00 (C2); D round(675.00 × 2 / 5) = 270.00 (C1) |
| MF123 | G-TIMBER | 20 Nov `purchase.post-invoice` PI-21 from V4 with one charge line on GR-20 line 1: "Freight", 355.00; the workers run | Invoice: 4020 +355.00 (V4), payables, VAT. `landed-cost` movement on MIX/PLANT, provisional 0. **MIX/PLANT** (CA): layer M-1 R +355.00, all taken by MO-20's consumption: 4020 −355.00 (V4), 1520 +355.00 (MO-20); notice to MO-20. **MO-20:** C_material 3,335.00, joint 3,550.00: A 800.00 (+80.00), B 900.00 (+90.00), C 800.00 (+80.00), D 750.00 (+75.00), E 300.00 (+30.00): 1530 +80.00, +90.00, +80.00, +75.00, +30.00, 1520 −355.00; notices to the five grade streams. **GRADE-A:** all taken by the shipment: 4010 +80.00 (C1), 1530 −80.00. **GRADE-B:** all taken by MO-21: 1520 +90.00 (MO-21), 1530 −90.00; notice to MO-21. **MO-21:** PB 990.00 (+90.00): 1530 +90.00 (PB), 1520 −90.00. **PB:** shipment share round(90.00 × 1.0 / 2.5) = 36.00: 4010 +36.00 (C2), 1530 −36.00. **GRADE-D:** round(75.00 × 2 / 5) = 30.00: 4010 +30.00 (C1), 1530 −30.00. GRADE-C and GRADE-E keep +80.00 and +30.00 |
| MF124 | MF123 | The totals | COGS +146.00 (80.00 + 36.00 + 30.00); inventory +209.00 (C 80.00, D 45.00, E 30.00, PB 54.00); 4020 nets 0.00; WIP of MO-20 and MO-21 0.00. 146.00 + 209.00 = 355.00. PB/PLANT 1.5 m³ at 594.00 = 1.5 × 396.00 |
| MF125 | MF123 | `explain` the 4010 +36.00 line | The chain: PI-21 charge → layer M-1 of MIX → take MO-20 consumption → MO-20 output B-1 (weight 900 of 3,550) → take MO-21 consumption → MO-21 output PB-1 → take SH to C2 (1.0 of 2.5) |
| MF126 | MF123 with the workers stopped until 30 Nov | The workers run | The same cents everywhere; the entries are dated 20 Nov (November open) |
| MF127 | G-TIMBER steps 1–2 and A shipped; MO-20's consumption was the wrong lot: M-1 instead of M-2 (bought at 280.00, 10 bundles) | Reverse the consumption posting; consume MIX 10 lot M-2 (2,800.00) | Joint 2,800.00 + 215.00 − 20.00 = 2,995.00 (material 2,780.00, labour 215.00): A round(2,995 × 800 / 3,550) = 674.93 (626.48 + 48.45; −45.07, to COGS: 4010 −45.07, C1), B 1,434.23 − 674.93 = 759.30 (704.79 + 54.51), C 674.92 (626.47 + 48.45), D 632.75 (587.33 + 45.42), E 253.10 (234.93 + 18.17). M-1 is back in stock at 3,000.00 |
| MF128 | G-TIMBER steps 1–2, A shipped | Reverse MO-20's output posting | `stock.insufficient` (`documentNo`, args lot A-1): part of the output was sold. The correction is a sales return of A-1 first, then the reversal, as MF127 shows for inputs |
| MF129 | BOM GRADE-A with BARK at fixed value 0 (scrap) | MF120 | BARK goes in at 0.00; the joint cost shared is 3,215.00 |
| MF130 | GRADE-A to E are **standard** from the co-product roll-up of STD-2026 (MIX planned 300.000000 per BDL in STD-2026; joint 3,000.00 + 215.00 − 20.00 = 3,195.00: A 360.000000, B 270.000000, C 180.000000, D 135.000000, E 45.000000 per m³) | MF120 then MF123 | MF120 posts every grade at standard; variances 0.00. MF123: the grades' stock stays at standard; each output line's variance rises by its share, to material cost, posted by November's settlement: 4052 +80.00, +90.00, +80.00, +75.00, +30.00, 1520 −355.00. GRADE-B's consumption in MO-21 stays at standard (no R in standard streams). Σ variances = joint actual 3,570.00 − Σ standard × output 3,195.00 − BARK 20.00 = 355.00 |
| MF131 | Physical allocation: BOM GRADE-A with method `physical` and weights 1 per m³ | MF120 | Weights 2, 3, 4, 5, 6 (Σ 20): A round(3,195 × 2 / 20) = 319.50, B 479.25, C 639.00, D 798.75, E 958.50 |
| MF132 | MO-21 makes PB from GRADE-B | Certify a BOM of GRADE-B with component PB; or consume PB into MO-20 | `bom.cycle-method` (args `item` GRADE-B, path GRADE-B→PB→GRADE-B); `production.cycle-method`. Grades and PB are `specific`, and only `average` items may form a cycle, so the forwarding chain of MF123 cannot loop |
| MF133 | BARK's value 40.00 per t and a joint cost of 30.00 | Output | The shared material pool is −10.00 after the credit; co-products carry negative material elements; warning `production.byproduct-exceeds-joint` |
| MF134 | SW/SHOP empty; 1 Dec GR-30 from V1: SW 1,000 × 0.10 at SHOP; 2 Dec 600 of it consumed into MO-2 (K) from SHOP | Late-cost rule 2 from 1 Nov; 5 Dec PI from V4 with a charge 50.00 on GR-30 line 1 | Provisional on-hand share round(50.00 × 400 / 1,000) = 20.00 into SW/SHOP's pool (1500 +20.00, 4020 −20.00). The worker: GR-30 as a virtual layer of 1,000 whose take is MO-2's consumption of 600: share round(50.00 × 600 / 1,000) = 30.00: 1520 +30.00 (MO-2), 4020 −30.00 (V4); notice to MO-2, whose outputs get +12.00 (MP-5, 4 of 10) and +18.00 (MP-6). The pool keeps 20.00. Under rule 1 (rows before M3) the 30.00 stayed on 4020 |
| MF135 | A charge on a standard item's receipt (B) | PI with a charge 10.00 on GR-1 line 1 | No movement; the line posts to PPV 4040 (V4) |
| MF136 | G-TIMBER, MO-20 planned GRADE-A 2.0 | Output GRADE-A 2.3 lot A-1 (and the other grades as planned) | Posts: co-product lines may exceed the plan. Weight A 2.3 × 400 = 920 (Σ 3,670): A round(3,195 × 920 / 3,670) = 800.93; the rest by the same cumulative rule. W_rem floors at 0 |
| MF137 | MF123 | 25 Nov `purchase.post-credit-memo` from V4 crediting PI-21's charge line, 355.00; then its reversal | A negative `landed-cost` movement; its R flows back through every hop of MF123: COGS −146.00, inventory −209.00, 4020 nets 0.00 (V4). The reversal charges again: every value of MF123 back. Crediting 400.00: `purchase.charge-over-credited` (`lines[0].amount`, args `notCredited` 355.00) |
| MF138 | R lot L-R1 (FIFO) GR-2 10 × 8.00; MP-1 consumed 5 of it into MO-1 (standard T) | Late-cost rule 2 from 1 Nov; 20 Nov PI-2 matching GR-2 line 1 at 8.50 (D 5.00) | Provisional share (I5): R/PLANT holds 15 ≥ 10, so all 5.00 goes into R/PLANT (1500 +5.00, 4020 −5.00). The worker revalues L-R1 by 5.00: MO-1's take round(5.00 × 5 / 10) = 2.50: 1520 +2.50 (MO-1), 1500 −2.50 (RESIN/PLANT); the layer keeps 2.50. MO-1's material cost variance +2.50, posted by November's settlement |

## 13b. Metal doors: cutting patterns, batching, remnants (M3)

Villem, 4 Dec. Givens **G-DOOR**: G-COIL and
- work center **CUT** labour 30.00;
- **BLANK** "Door blank 1 × 3 m, 2 mm", PRODUCTS, `PCS`, lot, specific; **STRIP** "Strip 250 mm", GOODS, `M`, lot,
  FIFO, `lotAttributes` width, length, `lengthIsQuantity`; **DOOR** PRODUCTS, `PCS`, serial, specific;
- **BOM BLANK**, three alternatives, `co-product`, per batch (3 running metres), allocation `physical` by **area**
  (BLANK 3.0 m² per piece):
  - **A**: input COIL-2000 3 m; output BLANK 2 (the default alternative);
  - **B**: input COIL-1000 3 m; output BLANK 1;
  - **C**: input COIL-1250 3 m; outputs BLANK 1, STRIP 3 m `by-product` at 2.00 per m (or 0.00 as scrap);
  - routing 10 CUT run 0.1 h per batch;
- **BOM DOOR** V1: BLANK 1; routing 10 ASSY run 1.0 h.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF250 | G-DOOR | 2 Dec: MO-81 DOOR 6 and MO-82 DOOR 8, released; MO-80 BLANK alternative A, 7 batches (14 blanks for both), released; `stock.lots?itemNo=COIL-2000&widthMin=2000&lengthMin=21`; `production.reserve` MO-80 line 1, 21 m lot K-1 | MO-81 and MO-82 reserve nothing (no blanks yet): shortages 6 and 8. MO-80: COIL-2000 expected 21 m. The lookup gives K-1 (60 m). The reservation names K-1 |
| MF251 | MF250 | 3 Dec MO-80: consumption COIL-2000 21 m lot K-1; time CUT 0.7 h; output BLANK 14 lot BL-1 | Consumption round(1,920.00 × 21 / 60) = 672.00 (K-1's own value); K-1 remaining 39 m; reservation 0. Time 21.00. Joint 693.00 by area (14 × 3.0 m² = 42 m², one co-product): BL-1 693.00 (49.50 each). Entry: 1530 +693.00 (BLANK/PLANT), 1520 −693.00 (MO-80) |
| MF252 | MF251 | 4 Dec: `production.reserve` MO-81 6 and MO-82 8 of lot BL-1; MO-81 consumes BLANK 6 lot BL-1, ASSY 6 h, outputs D-1…D-6; MO-82 consumes BLANK 8 lot BL-1, ASSY 8 h, outputs D-7…D-14 | MO-81: round(693.00 × 6 / 14) = 297.00 + 192.00 = 489.00, 81.50 per door. MO-82: the lot's last 8 take 396.00, + 256.00 = 652.00, 81.50 per door. Both reservations go to 0 |
| MF253 | MF252 | `lot.trace?itemNo=DOOR&serial=D-1&direction=backward`; forward from COIL-2000 K-1 | D-1 ← MO-81 ← BLANK BL-1 6 ← MO-80 ← COIL-2000 K-1 21 m ← GR-80 (V1). Forward: K-1 → MO-80 → BL-1 14 → MO-81 → D-1…D-6 and MO-82 → D-7…D-14 |
| MF254 | G-DOOR | MO-83 BLANK alternative C, 4 batches: consumption COIL-1250 12 m lot K-3; CUT 0.4 h; outputs BLANK 4 lot BL-2 and STRIP 12 m lot ST-1 with `lotAttributes` width 250, length 12 | Consumption round(480.00 × 12 / 24) = 240.00; time 12.00. STRIP by-product 12 × 2.00 = 24.00 (1500 +24.00, a remnant lot with its own dimensions). BL-2 252.00 − 24.00 = 228.00 (57.00 each). As scrap (fixed value 0): BL-2 252.00 |
| MF255 | MF254 with STRIP a `co-product`, area 0.25 m² per m | The output | Weights BLANK 4 × 3.0 = 12 m², STRIP 12 × 0.25 = 3 m² (Σ 15): BL-2 round(252.00 × 12 / 15) = 201.60, ST-1 50.40 |
| MF256 | G-DOOR | MO-84 BLANK alternative B, 2 batches; `stock.lots?itemNo=COIL-1000&lengthMin=6`; consumption 6 m lot K-2; CUT 0.2 h; output BLANK 2 lot BL-3 | The lookup gives K-2 only (K-4 has 2 m). Consumption round(480.00 × 6 / 30) = 96.00, time 6.00: BL-3 102.00. K-2 remaining 24 m |

## 13c. Cyclic production (M3b)

Givens for this section (December 2026, open):
- Work centers **COAT** and **REC**, labour 30.00 from 1 Oct; **GEN** labour 50.00 and **BOIL** labour 30.00.
- Locations **L1** and **L2** (no bins) besides PLANT.
- **SOLVENT** GOODS, `L`, lot, average. **SPENT** "Spent solvent" GOODS, `L`, lot, average. **COATING** PRODUCTS,
  `PCS`, none, FIFO.
- **BOM COATING** V1, `co-product`, per batch: input 1 SOLVENT 10; outputs COATING 1 (`co-product`), SPENT 8
  (`returned`, `returnsComponent` 1, `provisionalUnitCost` 2.00 for the fallback only). Routing 10 COAT run 0.5 h per batch.
- **BOM SOLVENT** V1, `standard`: SPENT 1 per l; `provisionalUnitCost` 2.00. Routing 10 REC run 0.0125 h per l.
- With both certified, the graph has SOLVENT→COATING, SOLVENT→SPENT and SPENT→SOLVENT: one cycle, key SOLVENT,
  members SOLVENT and SPENT.

**G-CYC** (all at PLANT; the workers run after each step):
1. 1 Dec GR-50 from V1 (PO-50): SOLVENT 100 lot S-1 × 2.00.
2. **MO-50** COATING 10 batches, released 1 Dec. 2 Dec consumption SOLVENT 100 lot S-1; time COAT 5 h. 3 Dec output
   COATING 10, SPENT 80 lot SP-1.
3. **MO-51** SOLVENT 80, released 3 Dec. 4 Dec consumption SPENT 80 lot SP-1; time REC 1 h. 5 Dec output SOLVENT 80
   lot S-2.
4. **MO-52** COATING 8 batches, released 5 Dec. 6 Dec consumption SOLVENT 80 lot S-2; time COAT 4 h. 7 Dec output
   COATING 8, SPENT 64 lot SP-2.
5. 15 Dec SH-50: COATING 2 to C1.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF210 | The two BOMs, certified in either order | The production graph row | One cycle, key SOLVENT, members [SOLVENT, SPENT]; COATING is not a member (nothing is made from it). The same components, order and key whichever BOM is certified first (Tarjan over sorted nodes and edges) |
| MF211 | G-CYC | The provisional values | GR-50: 1500 +200.00 (SOLVENT), 2110 −200.00 (V1). MO-50: consumption 200.00; time 150.00 (1520 +150.00, 4410 −150.00); SPENT returned 80 × (200.00 ÷ 100) = 160.00; COATING 350.00 − 160.00 = 190.00. MO-51: SPENT 160.00, time 30.00; SOLVENT output 80 × 2.00 (the BOM's provisional, nothing settled yet) = 160.00; MO-51 WIP 30.00. MO-52: SOLVENT 160.00 (the pool, 80 / 160.00); time 120.00; SPENT 64 × 2.00 = 128.00; COATING 152.00. SH-50: COGS 2 × 19.00 = 38.00. `cost.cycles?period=2026-12`: SOLVENT `not-run` |
| MF212 | MF211 | `cost.settle-cycle` SOLVENT 2026-12 (the worker, 1 Jan) | System: Q_SOLVENT = 180, K_SOLVENT = 200.00, plus MO-51's output 80 × c_SPENT + 30.00; Q_SPENT = 144, K_SPENT = 0, plus 80 × c_SOLVENT (MO-50) + 64 × c_SOLVENT (MO-52). Solution c_SPENT = c_SOLVENT = 23/10 = 2.300000 (one stream each, at PLANT). Cents: SOLVENT into MO-50 230.00, into MO-52 184.00; MO-51 184.00 + 30.00 → S-2 214.00; SPENT returned SP-1 184.00, SP-2 147.20; SPENT into MO-51 184.00. **CA**, 31 Dec: 1520 +30.00 (MO-50), 1500 −30.00 (SOLVENT); 1500 +24.00 (SPENT), 1520 −24.00 (MO-50); 1520 +24.00 (MO-51), 1500 −24.00 (SPENT); 1500 +54.00 (SOLVENT), 1520 −54.00 (MO-51); 1520 +24.00 (MO-52), 1500 −24.00 (SOLVENT); 1500 +19.20 (SPENT), 1520 −19.20 (MO-52). Closing: SOLVENT 0 l, 0.00; SPENT 64 l, 147.20. MO-51's WIP 0.00. Notices to MO-50, MO-51 and MO-52; `cost-cycle-stream` SOLVENT/PLANT and SPENT/PLANT 23/10. Each stream closes at round(c × Q): SOLVENT 0.00, SPENT round(2.3 × 64) = 147.20, rest 0.00 |
| MF213 | MF212 | The workers | MO-50: 380.00 − 184.00 = COATING 196.00 (+6.00): 1530 +6.00, 1520 −6.00 (MO-50); the layer's R +6.00, SH-50's share round(6.00 × 2 / 10) = 1.20: 4010 +1.20 (C1), 1530 −1.20. MO-52: 304.00 − 147.20 = 156.80 (+4.80). COGS of SH-50 39.20 = 2 × 19.60. Every WIP 0.00. Totals since GR-50: COATING 313.60 on hand + 39.20 COGS + SPENT 147.20 = 500.00 = 200.00 + 150.00 + 30.00 + 120.00 |
| MF214 | MF213 | `cost.settle-cycle` SOLVENT 2026-12 again; the worker's redelivered command | `cost.cycle-up-to-date`, nothing written; the redelivery is a duplicate of the first run. The settlement's own `CA` rows and notices, and the worker batches they cause, are not in the fingerprint (decision 74), so after MF213's workers it is still up to date |
| MF215 | G-CYC | Replay the events; recost from movement rows in one pass; run G-CYC with the workers stopped until 31 Jan, or with SH-50 costed before MO-52's rows | The same fractions (23/10) and every cent of MF212–MF213. Only the grouping and dates of the provisional `CA` entries differ |
| MF216 | **G-POWER:** POWER PRODUCTS `KWH` average; STEAM PRODUCTS `T` average. BOM POWER: STEAM 0.01 per kWh, provisional 0.54, routing GEN 0.01 h. BOM STEAM: POWER 2 per t, provisional 4.00, routing BOIL 0.1 h. 1 Dec stock receipt STEAM 20 × 4.00. MO-60 POWER 1,000: 2 Dec STEAM 10 (40.00), GEN 10 h (500.00), output 1,000 at 540.00. MO-61 STEAM 100: 3 Dec POWER 200 (108.00), BOIL 10 h (300.00), output 100 at 400.00 (WIP 8.00) | `cost.settle-cycle` POWER 2026-12 | Q_POWER = 1,000: 1,000 c_P = 500.00 + 10 c_S. Q_STEAM = 120: 120 c_S = 80.00 + 300.00 + 200 c_P. c_P = 319/590 (0.540678), c_S = 240/59 (4.067797). Cents: STEAM into MO-60 round(10 × 240/59) = 40.68; POWER output 540.68; POWER into MO-61 round(200 × 319/590) = 108.14; STEAM output 408.14. CA: 1520 +0.68 (MO-60), 1530 −0.68 (STEAM); 1530 +0.68 (POWER), 1520 −0.68 (MO-60); 1520 +0.14 (MO-61), 1530 −0.14 (POWER); 1530 +8.14 (STEAM), 1520 −8.14 (MO-61). Closing POWER 800 kWh 432.54 (the rest: 540.68 − 108.14); STEAM 110 t 447.46. WIP 0.00 |
| MF217 | The G-CYC BOMs, no stock. MO-70 SOLVENT 100 and MO-71 COATING 10 batches with its SPENT output changed to 10 per batch (100 % returned). 1 Dec MO-70 output S-7 100 (200.00 at the provisional 2.00). 2 Dec MO-71 consumes S-7 100 (200.00); 3 Dec outputs COATING 10 and SPENT SP-7 100 (200.00; COATING 0.00). 4 Dec MO-70 consumes SP-7 100 (200.00) | `cost.settle-cycle` SOLVENT 2026-12; `period.close` December; then `cost.settle-cycle` with `useFixedValues: true` | 100 c_S = 100 c_SP and 100 c_SP = 100 c_S: no unique solution. `cost.cycle-singular` (args `items` [SOLVENT, SPENT], `period`), suggesting `useFixedValues`. The close is refused `cost.cycle-unsettled` (reason `singular`). With fixed values: S-7 at BOM SOLVENT's 2.00 (200.00), the returned SP-7 at the SPENT line's 2.00; c_S = c_SP = 2.00; nothing changes, so nothing posts; the settlement has `basis: fixed`, and the blocker clears. With 1 h REC time (30.00) on MO-70 the system has no solution: the same refusal; with fixed values the 30.00 goes to 4059 (MO-70) on 31 Dec |
| MF218 | G-CYC with MO-51 also outputting a by-product WATER 1 at a fixed value of 300.00 | `cost.settle-cycle` SOLVENT 2026-12 | MO-51's cost 80 c_SP + 30.00 − 300.00; 180 c = 200.00 + 80 c − 270.00 gives c = −0.70. `cost.cycle-negative-cost` (args `item` SOLVENT, `location` PLANT, `unitCost` −0.700000); the close stays blocked (reason `negative`) until a run with `useFixedValues`. With `useFixedValues: true`: S-2 at 2.00 (BOM SOLVENT), SP-1 and SP-2 at 2.00 (the SPENT line); 180 c_S = 200.00 + 160.00 and 144 c_SP = 160.00 + 128.00, so c_S = c_SP = 2.00, the provisional values. MO-51's pool 80 × 2.00 + 30.00 − 300.00 leaves −270.00 after its fixed S-2: CA 31 Dec 1520 +270.00 (MO-51), 4059 −270.00. Without the SPENT line's `provisionalUnitCost`: `cost.cycle-fixed-value-missing` (args `item` SPENT, `location` PLANT), the fallback's only refusal |
| MF219 | MF213, December open | 20 Dec PI-50 from V4 with a charge 18.00 on GR-50 line 1; the workers | Charge: 4020 +18.00 (V4). SOLVENT has nothing on hand on 20 Dec, so the provisional share is 0.00. The settlement is `stale`; the worker reruns it: 100 c = 248.00, c = 62/25 = 2.480000. Changes: 4020 −18.00 (V4), 1500 +18.00 (SOLVENT); SOLVENT into MO-50 +18.00, into MO-52 +14.40, S-2 +14.40; SPENT SP-1 +14.40, SP-2 +11.52, into MO-51 +14.40. Then MO-50's COATING +3.60 and COGS round(3.60 × 2 / 10) = 0.72 (C1); MO-52's COATING +2.88. 18.00 = COGS 0.72 + COATING 5.76 + SPENT 11.52 |
| MF220 | MF213, December closed. 5 Jan GR-51 SOLVENT 100 lot S-3 × 2.00; MO-55 COATING 10 batches: 6 Jan consumes S-3 100 (200.00), COAT 5 h (150.00); 7 Jan outputs COATING 10 (190.00) and SPENT SP-3 80 (160.00) | 8 Jan PI-51 from V4 with a charge 18.00 on GR-50 line 1 (December's receipt); the January settlement | December's settlement is not touched (closed). January: Q_SOLVENT = 100, K = 200.00 + 18.00, so c_S = 109/50 = 2.180000; Q_SPENT = 64 + 80 = 144, K = 147.20, plus 80 c_S, so c_SP = 67/30 = 2.233333. CA 31 Jan: 4020 −18.00 (V4), 1500 +18.00 (SOLVENT); 1520 +18.00 (MO-55), 1500 −18.00 (SOLVENT); 1500 +14.40 (SPENT), 1520 −14.40 (MO-55). MO-55's COATING 193.60 (+3.60). SPENT closes at 144 l, 321.60 |
| MF221 | G-CYC with MO-51's output going into lot **S-1** (the tank lot refilled) and MO-52 consuming S-1 | `lot.trace?itemNo=SOLVENT&lot=S-1&direction=forward` | Depth 1: MO-50 consumption 100; MO-52 consumption 80. Under MO-50: SPENT SP-1 80, COATING 10 `untracked`; SP-1 → MO-51 consumption 80 → SOLVENT S-1 output 80, marked `cycle` and not expanded. Under MO-52: SPENT SP-2 64, COATING 8 `untracked`. Every lot (S-1, SP-1, SP-2) is listed, each expanded once |
| MF222 | G-CYC | `item.update` SOLVENT to `fifo`; `item.change-costing-method` SPENT to `fifo`; certify a BOM SOLVENT V2 with COATING as an input | `item.cycle-method` (`costingMethod`, args `cycle` SOLVENT); `item.cycle-method` (`to`, args `item` SPENT, `cycle` SOLVENT); `bom.cycle-method` (args `item` COATING, path COATING→SOLVENT→COATING): COATING is FIFO |
| MF223 | G-CYC with SOLVENT **standard** 2.20 (STD-2026, activated 1 Nov) | The postings and `cost.cycle?key=SOLVENT&period=2026-12` | GR-50: 1500 +220.00, 4040 −20.00 (V1), 2110 −200.00. MO-50: SOLVENT 220.00, time 150.00, SPENT returned 80 × 2.20 = 176.00, fixed at posting (SPENT is `average`, but a `returned` output is exempt from `production.average-output`), COATING 194.00. MO-51: 176.00 + 30.00 = 206.00; SOLVENT output at standard 176.00, variance 30.00 (S's standard is set by hand with material only: labour efficiency 1 h × 30.00 against 0 h). MO-52: 176.00 + 120.00, SPENT 140.80, COATING 155.20. No cycle (SOLVENT cuts it): `cost.cycles` is empty and December closes without a settlement. The read shows the loop SOLVENT↔SPENT cut by SOLVENT, its information-only actual unit cost 2.300000 against the standard 2.200000, and the loop variance −20.00 + 30.00 = 10.00 |
| MF224 | MF213, December open | 20 Dec `production.reverse-posting` of MO-51's time (1 h REC); the workers | 1520 −30.00 (MO-51), 4410 +30.00. The settlement is `stale`; the rerun gives c = 2.00. Changes: SOLVENT into MO-50 −30.00, into MO-52 −24.00, S-2 −54.00; SPENT SP-1 −24.00, SP-2 −19.20, into MO-51 −24.00 (MO-51's WIP −30.00 − 24.00 + 54.00 = 0.00). COATING MO-50 −6.00, COGS −1.20 (C1); MO-52 −4.80. Every value is back at MF211's |
| MF225 | MF211 with the workers caught up and no settlement; then MF212 and a time posting COAT 1 h on MO-52 dated 28 Dec | `period.close` December, each time | First `cost.cycle-unsettled` (subject SOLVENT, reason `not-run`, suggestion `cost.settle-cycle`). The late time posting moves no member stream: the blocker finds MO-52 in `cost-cycle-order/…:SOLVENT:2026-12:MO-52`, reads its `production-cost` state, sees the fingerprint changed and returns reason `stale`. The rerun posts no settlement line (c is still 2.30; COATING takes the 30.00 through the workers) and records the new fingerprint; the close commits |
| MF226 | MF211 | `cost.settle-cycle` SOLVENT and a worker batch on SPENT/PLANT, concurrently, many rounds | One reruns. The result equals a serial run to the cent |
| MF227 | MF213, December closed. 5 Jan GR-51 SOLVENT 10 lot S-4 into **L1** × 1.00; GR-52 SOLVENT 10 lot S-4 into **L2** × 3.00; 15 Jan SH-51 SOLVENT 10 from L1 to C1 | The January settlement; then the same with 10 Jan TR-1 SOLVENT 5 lot S-4 from L2 to L1 before SH-51 | Streams SOLVENT/L1 (Q 10, K 10.00), SOLVENT/L2 (Q 10, K 30.00), SPENT/PLANT (Q 64, K 147.20): c 1, 3 and 23/10. SH-51 10.00, as posted; nothing changes. One unit cost per item would give c = 40.00 / 20 = 2.00, SH-51 20.00 and SOLVENT/L1 at −10.00 with nothing on hand. With TR-1: Q_L1 = 15 and 15 c_L1 = 10.00 + 5 c_L2, so c_L1 = 5/3; TR-1 15.00 both sides; SH-51 round(10 × 5/3) = 16.67, as part B posted; L1 closes round(5 × 5/3) = 8.33, L2 15.00; rests 0.00 |
| MF228 | MF213, December closed; no GR-51 and no MO-55 | 8 Jan PI-51 from V4 with a charge 18.00 on GR-50 line 1; the January settlement | The charge's provisional share is 0.00 (nothing on hand): 4020 +18.00 (V4). SOLVENT/PLANT has Q = 0 in January and drops out: the 18.00 stays on 4020, expensed, as rule 1 leaves it for an emptied stream. SPENT/PLANT: Q 64, c 23/10. Nothing posts; the settlement is recorded and the close is not blocked. (Kept in the system, 0 × c = 18.00 would be refused `cost.cycle-singular` every month) |
| MF229 | G-CYC with MO-52 planned **16** batches (`planned` share); December settled as MF212 and closed. 5 Jan GR-53 SOLVENT 80 lot S-3 × 2.00 (V1); 6 Jan MO-52 consumes S-3 80 (160.00) and COAT 4 h (120.00); 7 Jan outputs COATING 8 and SPENT 64 lot SP-4 | December's MO-52 values; the January provisional values and settlement; then 20 Jan COAT 1 h (30.00) on MO-52 | December: MO-52's COATING takes (80 × 2.30 + 120.00 − 147.20) × 8 / 16 = 78.40; WIP keeps 78.40. January: SP-4 returned cumulatively round(128 × (184.00 + 160.00) / 160) − 147.20 = 128.00. Period pool 184.00 + 120.00 + 160.00 + 120.00 − 275.20 (returned) − 78.40 (December's COATING) = 230.40 over this period's 8 batches + W_rem 0: COATING 230.40. Settlement: SOLVENT/PLANT 80 c = 160.00, c = 2.00; SPENT/PLANT 128 c = 147.20 + 128.00, c = 2.15; nothing changes. December's COATING stays 78.40 (one cumulative attribution over the order would have moved +76.00 into it). The 20 Jan time moves no member: January has cycle activity through MO-52's index row, the settlement goes `stale`, and the rerun leaves the 30.00 with January's COATING (260.40) |
| MF260 | MF213, December open | 20 Dec PI-52 from V1 matching GR-50 line 1 at 2.10 (D 10.00); the workers; the settlement | Invoice: 2110 +200.00, 4020 +10.00 (V1). Provisional share (I5): SOLVENT/PLANT has 0 on hand, 0.00. SOLVENT is a member, so the worker does not forward it (no rule 2); the settlement is `stale` and K_SOLVENT takes the whole 10.00: 100 c = 240.00, c = 12/5 = 2.400000. CA 31 Dec: 4020 −10.00 (V1), 1500 +10.00 (SOLVENT); SOLVENT into MO-50 +10.00 (1520 MO-50 / 1500); SP-1 +8.00; into MO-51 +8.00; S-2 222.00 (+8.00); into MO-52 +8.00; SP-2 153.60 (+6.40). The workers: MO-50 COATING 198.00 (+2.00), COGS round(2.00 × 2 / 10) = 0.40 (C1); MO-52 COATING 158.40 (+1.60). 10.00 = COGS 0.40 + COATING 3.20 + SPENT 6.40 |
| MF261 | The G-CYC items, but BOM SOLVENT (recovery) is certified only on 1 Dec, so there was no cycle before. October (closed) and November had SOLVENT receipts and issues: SOLVENT/PLANT on 30 Nov 50 l, 95.00 (part B); no SPENT. Then G-CYC's December steps | The production graph row; the December settlement | The cycle SOLVENT has `formedOn` 1 Dec (BOM SOLVENT V1's `validFrom`). No `cost.cycle-previous-unsettled`: October is closed and final, and November is before the cycle's formation. Start SOLVENT/PLANT 50 l, 95.00. 230 c_S = 95.00 + 200.00 + 80 c_SP + 30.00 and 144 c_SP = 144 c_S, so c = 13/6 = 2.166667. Cents: into MO-50 round(13/6 × 100) = 216.67, into MO-52 round(13/6 × 180) − 216.67 = 173.33; SPENT into MO-51 173.33, S-2 203.33; SP-1 round(80 × 216.67 / 100) = 173.34, SP-2 round(64 × 173.33 / 80) = 138.66. SOLVENT closes round(13/6 × 50) = 108.33, SPENT round(13/6 × 64) = 138.67; rests 0.00. COATING MO-50 193.33, MO-52 154.67 |
| MF262 | G-CYC with steps 1–2 dated in November (GR-50 1 Nov, MO-50 2–3 Nov) and steps 3–5 in December; November open, not settled | `cost.settle-cycle` SOLVENT 2026-12; then with `useFixedValues: true`; then the November settlement | `cost.cycle-previous-unsettled` (`period`, args `period` 2026-11). The fallback run commits on November's current closing values (basis `fixed`). The fallback run also solves the system, which is regular and non-negative, so the settlement records `fixedReason: previous`. The November settlement then changes December's start values, so December is `stale`; because the only reason for `fixed` was `previous`, the worker reruns it with basis `solved`. A `fixed` basis whose reason is `singular` or `negative` (MF265) stays until a person switches it |
| MF263 | MF219 settled (c 2.48) and December closed. 3 Jan GR-54 SOLVENT 1 l lot S-6 × 0.50 at PLANT; 8 Jan a credit memo from V4 crediting PI-50's charge 18.00 on GR-50 line 1 | The January settlement; then with `useFixedValues: true` | The credit: 4020 −18.00 (V4); its provisional share round(−18.00 × 1 / 100) = −0.18: 1500 −0.18, 4020 +0.18. Solved: Q_SOLVENT/PLANT = 1, K = 0.50 − 18.00, c = −35/2: `cost.cycle-negative-cost` (args `item` SOLVENT, `location` PLANT, `unitCost` −17.500000). Fallback: no cycle output in January; c_SOLVENT/PLANT floored at 0, SPENT/PLANT c 62/25. CA 31 Jan: 4020 +17.82 (V4), 1500 −17.82 (the rest of the credit); S-6 closes 0.00, so its rest −17.50: 1500 +17.50 (SOLVENT), 4000 −17.50 (SOLVENT/PLANT's inventory adjustment account). Basis `fixed` |
| MF264 | A cycle whose December settlement changes 2,500 outbound lines | The worker's runs; `period.close` December between them; a time posting on a cycle order dated 20 Dec after run 1 | Run 1 solves once, posts lines 1–1,000 in one `CA` entry and records the cursor; the close is refused `cost.cycle-unsettled` (reason `posting`). Its notices and the worker batches they cause do not change the fingerprint (decision 74), so run 2 continues at line 1,001 and run 3 posts the last 500 and closes the cursor; the close commits. With the time posting after run 1 the fingerprint changes: run 2 solves again and posts from line 1 against current values (lines already at their value post nothing) |
| MF265 | MF217 settled with `useFixedValues: true` (basis `fixed`) | 20 Dec time COAT 1 h (30.00) on MO-71; the worker; then a person's run with `useFixedValues: false` | The settlement is `stale`; the worker reruns without the flag, so with the current basis `fixed`: S-7 and SP-7 stay at 2.00, MO-71's pool 200.00 + 30.00 − 200.00 = 30.00 goes to its COATING (the workers), nothing to 4059. The person's run switches the basis: `cost.cycle-singular` again, and the settlement stays `fixed` |
| MF266 | G-CYC with MO-52's consumption reversed on 6 Dec and posted again (80 lot S-2), and MO-51's output reversed on 5 Dec and posted again (80 lot S-2) | `cost.settle-cycle` SOLVENT 2026-12 | The consumption reversal is a `follows` inbound at 80 c_S: Q_S = 260 and 260 c_S = 200.00 + 30.00 + 80 c_SP + 80 c_S. The output reversal is a `fixed` outbound: it and its source cancel and enter neither Q nor K; MO-51's pool goes to the new output. c = 23/10 as MF212. Cents: MO-50 230.00; MO-52 first consumption 184.00, its reversal 184.00, the second 184.00 (cumulative over 100, 180, 260); S-2 214.00 and its reversal 214.00. Every other value as MF212 |
| MF267 | MF211 (no settlement); late-cost rule 2 from 1 Nov | 5 Dec, after MO-51's output, PI-52 from V1 matching GR-50 line 1 at 2.10 (D 10.00); the workers; the settlement | SOLVENT/PLANT holds 80 of the receipt's 100: provisional share round(10.00 × 80 / 100) = 8.00 (1500 +8.00, 4020 −8.00); MO-52's consumption on 6 Dec takes 168.00. SOLVENT is a member, so rule 2 does not forward: the share stays 8.00. The settlement takes the whole 10.00 into K (c = 12/5, as MF260) and credits the rest: 4020 −2.00 (V1), 1500 +2.00. Every settled value equals MF260's: into MO-50 240.00, into MO-52 192.00, S-2 222.00, SP-1 192.00, SP-2 153.60, COATING 198.00 and 158.40 |

## 14. Subcontracting (M4)

Given **G-SUB**: G-MO1 done (T-1 10 at PLANT, 674.70); **MO-6** TP 5 at PLANT, released 6 Nov (snapshot STD-2026);
`stock.post-transfer` 6 Nov T 5 lot T-1 PLANT → SUB-V3 (337.35 each side); consumption from SUB-V3 T 5 lot T-1
(337.35); **PO-6** from V3: line 1 `subcontract`, MO-6 op 10, quantity 5 × 12.50, issued.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF140 | G-SUB | `purchase.post-receipt` GR-6 8 Nov: line 1 quantity 5 | No stock movement. 1520 +62.50 (MO-6, subcontracting), 2110 −62.50 (V3). `production.subcontract-received` on MO-6; op 10 done 5. `purchase.received-not-invoiced` lists GR-6 line 1, 62.50 |
| MF141 | MF140 | Output TP 5 lot TP-1 on 8 Nov; the workers; November's settlement | Standard round(5 × 79.47) = 397.35: material 337.35, subcontracting 60.00. Variance shown: subcontracting 62.50 − 60.00 = 2.50; posted 30 Nov: 4058 +2.50, 1520 −2.50 |
| MF142 | MF141 before the settlement | 20 Nov `purchase.post-invoice` PI-6 matching GR-6 line 1: 5 × 13.00; the workers; November's settlement | 2110 +62.50, 4020 +2.50 (V3); the Manufacturing contributor: 1520 +2.50 (MO-6, subcontracting), 4020 −2.50. Variance shown 5.00; November's settlement posts 4058 +5.00, 1520 −5.00 |
| MF143 | MF141, then `production.close-order` MO-6 on 9 Nov | The close's settlement; then 3 Dec PI-6 as MF142 | The close settles November at once: 4058 +2.50 (30 Nov). PI-6: 1520 +2.50 (MO-6) on 3 Dec; the order is closed, so the worker sends December's settlement at once: 4058 +2.50, 1520 −2.50, dated 31 Dec. Variance 5.00 in total |
| MF144 | G-SUB | `purchase.create-order` with a `subcontract` line naming: MO-1 op 10 (at CNC); MO-6 op 10 on a PO to V1; a draft order's subcontract operation; order MO-99 | `production.operation-not-subcontracted` (`lines[0].operationNo`); `production.subcontract-vendor-mismatch` (`vendorId`, args `vendor` V3); `production.order-not-released` (`lines[0].productionOrderNo`); `production.order-not-found` |
| MF145 | MF140, MO-6 closed | `purchase.reverse-receipt` GR-6; a new receipt on PO-6 | `production.order-closed` both times, suggesting `production.reopen-order` |
| MF146 | MF140, MO-6 released | `purchase.reverse-receipt` GR-6 | 1520 −62.50, 2110 +62.50; op 10 done 0 |
| MF147 | MF140 | `purchase.post-return-shipment` naming GR-6 line 1 | `purchase.return-line-not-allowed` |
| MF148 | MO-6 released, nothing on order | `production.subcontract-proposals` | MO-6 op 10, SUBPAINT, V3, quantity 5, price 12.00 |
| MF149 | MO-6 outputs TP-2 3 and TP-3 2; the receipt line names `forUnit` lot TP-2 | The workers; November's settlement | Material (shared) 337.35: TP-2 round(337.35 × 3 / 5) = 202.41, TP-3 134.94. Subcontracting 62.50 direct to TP-2. Standards TP-2 round(3 × 79.47) = 238.41 (material 202.41, subcontracting 36.00), TP-3 158.94 (134.94, 24.00). Subcontracting variances TP-2 +26.50, TP-3 −24.00; Σ 2.50 |

## 15. Lot traceability (M5)

Given **G-TRACE**: G-STOCK, G-MO1, G-SUB with MF140 and MF141, and shipments SH-11 9 Nov T 4 lot T-1 to C1 (from
PLANT) and SH-12 10 Nov TP 2 lot TP-1 to C2.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF150 | G-TRACE | `lot.trace?itemNo=RESIN&lot=L-R1&direction=forward` | Depth 1: consumption MO-1 5. Depth 2: output T-1 10. Depth 3: shipment SH-11 to C1 4; consumption MO-6 5. Depth 4: output TP-1 5. Depth 5: shipment SH-12 to C2 2 |
| MF151 | G-TRACE | `lot.trace?itemNo=TABLE-P&lot=TP-1&direction=backward` | Depth 1: output MO-6 5. Depth 2: inputs of MO-6: T-1 5. Depth 3: output MO-1 10. Depth 4: inputs of MO-1: L-R1 5; BOARD 42 and SCREW 160 `untracked`. Depth 5: receipt GR-2 from V1, 10 |
| MF152 | G-TIMBER | Backward from GRADE-C lot C-1; forward from MIX lot M-1 | C-1 ← MO-20 ← M-1 ← GR-20 (V1). M-1 → MO-20 → A-1 (→ SH to C1), B-1 (→ MO-21 → PB-1 → SH to C2), C-1, D-1 (→ SH to C1), E-1; BARK `untracked` |
| MF153 | MF97 (MP-1 reversed) | Forward from L-R1; with `includeReversed=true` | No MO-1 edge (net 0). With `includeReversed`, the edge shows with quantity 0 and `reversed` |
| MF154 | A serial output of M (MF79) | Backward from M serial SN-1 | MO-3 ← STEEL `untracked`, CTRL C-1 ← GR-4 (V1), CTRL C-2 ← GR-4 (V1): genealogy is order level, so SN-1 lists C-2 too (decision 30) |
| MF155 | One order consuming 5,000 lots | A page of 50 forward rows from its output lot; the next page by cursor | O(page): at most 4 × 51 + 20 + 2 × 10 states read. No repeats or gaps across pages |
| MF156 | MO-4 also consumes R lot L-R1 (5), and MO-6 consumes T-1 (from MO-1) and T-2 (from MO-4) | Forward trace from L-R1 | A diamond: TP-1 is reached through MO-1 → T-1 → MO-6 and through MO-4 → T-2 → MO-6. It is expanded under the first branch only; under the second it is listed once more with `repeat: true` and not expanded. `cycle` is used only for a node already on the current path (MF221) |
| MF157 | — | `lot.trace` of W (untracked); lot NOPE; `maxDepth` 21 | `trace.item-not-tracked` (`itemNo`); `trace.lot-not-found` (`lot`); `trace.depth-invalid` (`maxDepth`) |
| MF158 | A sales return SRT-1 of T-1 from C1, and a purchase return of L-R2 to V1 | Backward from T-1; forward from L-R2 | T-1's sources include SRT-1 (C1); L-R2's uses include the return to V1 |
| MF159 | Existing history from before M5 | The trace projection is built on start (index version) | Edges for every past movement with a lot or serial; same rows as if built live |

## 16. Concurrency (PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF160 | R/PLANT holds 5 of lot L-R1; MO-1 and MO-2 each released | Two consumptions of R 5 lot L-R1, one per order, concurrently, many rounds | Exactly one commits; the other reruns and is refused `stock.insufficient` |
| MF161 | MO-1 with 9 of 10 output | Two outputs of T 1 concurrently | One commits; the other reruns on the order stream and is refused `production.over-output` |
| MF162 | MO-1 released | `production.close-order` and a consumption, concurrently | Either the close commits and the consumption is refused `production.order-closed`, or the consumption commits first and the close then commits after it. The worker attributes every committed cost |
| MF163 | B active at 4.00 with stock | `standard-cost.activate` B STD-2027 and a purchase receipt of B, concurrently | They serialise on the stock and standard streams. Whichever commits second values at the standard then active. At every commit B/PLANT = round(Q × active standard) |
| MF164 | K's BOM (SW, R) certified; CTRL has no BOM; MO-2 (K) released | `bom.certify` a BOM of CTRL with component K, and a consumption of CTRL 1 (unplanned) into MO-2, concurrently | Each alone adds one edge and no cycle; together they would make CTRL↔K, and both are not `average`. One commits; the other reruns on the production graph and is refused `bom.cycle-method` or `production.cycle-method` |
| MF165 | Every `cost.adjust`, `production.adjust-cost`, `production.settle-variances` and `cost.settle-cycle` in the manufacturing suites | Inspect read and write sets | None reads or writes `stock/…`, `stock-serial/…`, `stock-lot/…`, `stock-document/…`, `production-order/…`, `production-posting/…`, or any order, receipt, shipment or return stream: the order data they need is on the `release`, `change` and `progress` movement rows. Postings never read or write `cost/…`, `cost-layer/…`, `cost-take/…`, `cost-line/…`, `cost-notice/…`, `cost-inbox/…`, `cost-cycle/…` or `production-cost/…`. This extends COST71 and OR188 |
| MF166 | G-V running on two app servers with both workers on each | Postings and outputs of MO-10 while revaluations flow | Every batch commits once; the rest end as duplicates, stale or up to date. The business fingerprint equals a single worker's run (COST37) |
| MF167 | Two item streams forwarding to MO-20 at once | Their batches write `cost-inbox/…:production:MO-20` | One reruns; both notices are applied once; MO-20's units equal a serial run |
| MF168 | MF123 with every hop's worker redelivered and run twice | — | No cent changes: notices applied once, batches duplicates or stale |
| MF169 | MO-6 released | A subcontract receipt on PO-6 and `production.close-order` MO-6, concurrently | Either the receipt commits first and the close after it, or the close commits and the receipt is refused `production.order-closed` |
| MF170 | Concurrent consumption, output and shipment of the same lots | Trace afterwards | Every committed movement with a lot has its edge; no edge for a refused posting |
| MF171 | A COST72-style load test (#487): one order with 2,000 outputs and 5,000 time postings over a month; a landed cost on a layer taken by 10,000 shipments; two workers per stream kind on two app servers | The workers to quiescence | Every command reads and writes O(batch): no batch over 1,000 rows, notices or takes; the layer forwards in pages of at most 1,000 takes and about 2,500 names (#1005); at most one notice per target stream, date and 500 lines in a batch; the close reads only the pending index. The business fingerprint equals a single worker's run. Throughput is recorded against #487's baseline |

## 17. Read models and explain

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF175 | G-MO1 after the workers | `production.order` MO-1 | Components: B expected 40, consumed 42, 168.00; SW 160, 16.00; R 5, 40.00. Operations: 10 CNC 3.0 / 3.5 h; 20 ASSY 5.0 / 5.5 h. Output MP-3 T-1 10: attributed 761.33, standard 674.70, variances by type as MF86. WIP 0.00 |
| MF176 | Any history, the workers caught up (*Amended by #596*) | `production.wip` totals | Equal the WIP accounts' balance on production-referenced lines, per order and overall |
| MF177 | G-V after step 12 | `production.unit-costs?orderNo=MO-10` | SN-1 direct 200.00, shared 560.00, attributed 760.00, shipped (SH, C1); SN-2 250.00 / 560.00 / 810.00 shipped; SN-3 200.00 / 560.01 / 760.01 on hand; SN-4 300.00 / 560.00 / 860.00 on hand; WIP 560.00 |
| MF178 | G-MO1 | `explain` the 4053 +11.00 line | Labour rate variance of MO-1's output MP-3: ASSY 5.5 h × (32.00 − 30.00); cost sheet STD-2026; efficiency 30.00 computed first |
| MF179 | MF92 | `explain` the 4010 +120.00 line | Revaluation of SN-1's layer by MO-10 (shared 1,600.01 → 2,200.01; S 1, D 5); take: the SN-1 shipment |
| MF180 | MF36 | `standard-cost.version-items?versionCode=STD-2027` | B: current 4.00, new 4.20, revaluation +11.60 at PLANT |
| MF181 | 10,000 orders | A page of 50 of `production.order-list` and of `production.wip` | O(page) states read |
| MF182 | G-TRACE | `production.order` MO-6 genealogy | Inputs T-1 5; outputs TP-1 5 |
| MF183 | G-MO1, MF61 | `production.absorption?from=2026-11-01&to=2026-11-30` | CNC 3.5 h: labour 105.00, machine 175.00, overhead 70.00; ASSY 5.5 h: labour 176.00 |
| MF184 | MF41 | `explain` the 4040 +10.00 line | Receipt GR-9 of PO-9 line 1: 50 × (4.20 order − 4.00 standard), V1 |
| MF185 | G-V steps 1–9 | `cogs.adjustments?from=2026-12-01&to=2026-12-31`; the income statement for December | The 4010 +120.00 line of MF92 (SN-1, shipped 25 Nov) with `earlierSale: true`. December's COGS: sales of December 690.00 (SN-2), adjustments of earlier sales 120.00, shown as their own line or filtered |
| MF186 | A company with the EE pack v18 accounts as shipped (not the test chart): GOODS `productionConsumptionAccount` 4000, capitalisation, applied labour and machine 4400; PRODUCTS COGS 4030. MAT (GOODS, average) 10 × 10.00 received; payroll 50.00 on 4200 by a general journal; PRD (PRODUCTS, FIFO), MO-99 PRD 2: consumption MAT 10, labour 50.00, output 2; one PRD shipped | The postings and the income statement by nature for the period | Consumption: 1520 +100.00, 1500 −100.00, and 4000 +100.00, 4400 −100.00. Time: 1520 +50.00, 4400 −50.00. Output: 1530 +150.00, 1520 −150.00. Shipment: 4030 +75.00, 1530 −75.00. P&L balances: 4000 100.00, 4200 50.00, 4400 −150.00, 4030 75.00. By nature: materials (4000) 100.00; labour (4200) 50.00; change in inventories of finished goods and WIP (4030 + 4400) −75.00; expenses 75.00, which is the cost of the unit sold. It foots with the balance sheet: 1530 holds 75.00. The invariant literally: L = 4030 + 4400 = −75.00, Δ(1520 + 1530) = +75.00, and both sums are empty (the consumption carries a pair; the time posting is 1520 against 4400, inside L; the output is 1530 against 1520; the shipment is 4030 against 1530), so −75.00 + 75.00 = 0. **With a remnant:** MO-99 also outputs MAT-R (GOODS, by-product at 1.00) 10: 1500 +10.00, 1520 −10.00 and the reverse pair 4400 +10.00, 4000 −10.00; PRD then takes 140.00 and the shipment 4030 +70.00. P&L: 4000 90.00, 4200 50.00, 4400 −140.00, 4030 70.00 = 70.00. By nature: materials 90.00, labour 50.00, inventory change −70.00 = −Δ(1520 + 1530); 1500 holds the remnant's 10.00 |

## 18. Contracts and errors

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF190 | The shipped distribution | Generate contracts | Commands: `work-center.create`, `work-center.update`, `overhead-rule.set`, `bom.save-version`, `bom.certify`, `bom.close-version`, `routing.save-version`, `routing.certify`, `routing.close-version`, `manufacturing.set-posting-setup`, `manufacturing.set-settings`, `standard-cost.create-version`, `standard-cost.set`, `standard-cost.roll-up`, `standard-cost.activate` (M1); `production.create-order`, `production.change-order`, `production.release-order`, `production.cancel-order`, `production.post-consumption`, `production.post-time`, `production.report-progress`, `production.post-output`, `production.reverse-posting`, `production.close-order`, `production.reopen-order`, `production.adjust-cost`, `production.settle-variances`, `production.settle-fixed-overhead`, `production.reserve`, `production.release-reservation`, `item.change-costing-method`, `item.reverse-costing-method-change`, `lot.correct-attributes` (M2); `inventory.set-late-cost-rule` (M3); `cost.settle-cycle` (M3b). Each in REST, MCP (`production_post_output`, …) and UI metadata, en and et labels on every command and field (nested lines included), provider-safe tool schemas without `oneOf`/`anyOf` |
| MF191 | Same | Tool schema of `production.post-output` and `production.post-consumption` | Output: `commandId, lines, orderNo, postingDate`, required all four; line `bin, lot, lotExpiry, outputLineNo, quantity, serials`, required `quantity`. Consumption line: `bin, componentLineNo, forUnit, itemNo, locationCode, lot, quantity, serials`, required `quantity`; `forUnit` has `itemNo, lot, serial` |
| MF192 | Same | Contract changes to existing commands | `item.create` and `item.update` accept `standard` and `specific` and gain `lotAttributes`, `lengthIsQuantity`, `defaultBomAlternative`; inbound lines gain `lotAttributes` and outbound lines `lengthUsed` (M2); `bom.save-version` gains `alternative`, `abnormalTolerancePercent`, `overOutputTolerancePercent`; `overhead-rule.set` gains `behaviour`, `normalCapacityHours`, `expenseAccounts`; `production.settle-fixed-overhead` has `actualFixedOverhead`; `inventory.set-posting-setup` gains `productionConsumptionAccount` and `manufacturing.set-settings` `capitalisationAccount`; `item.change-costing-method` has `openingValue`, `restatementAccount` (M2); `production.create-order` gains `bomAlternative`; `purchase.post-credit-memo` lines gain the charge reference (M3); `inventory.set-posting-setup` gains `purchasePriceVarianceAccount`, `standardRevaluationAccount`; `purchase.create-order` lines gain `kind`, `productionOrderNo`, `operationNo` (M4), and `itemNo` becomes required only for `item` lines; `purchase.post-invoice` lines gain `chargeReceiptNo`, `chargeReceiptLineNo` (M3); `bom.save-version` outputs gain role `returned`, `returnsComponent` and `provisionalUnitCost` (M3b); `cost.adjust` gains `sources` (optional) |
| MF193 | Same | Events | `work-center.*`, `overhead-rule.set`, `bom.version-saved`, `bom.version-certified`, `bom.version-closed`, the routing twins, `cost-version.created`, `standard-cost.set`, `standard-cost.rolled-up`, `standard-cost.activated`, `production.order-created`, `-changed`, `-released`, `-cancelled`, `-closed`, `-reopened`, `production.posted`, `production.posting-reversed`, `production.progress-reported`, `production.cost-applied`, `production.subcontract-received`, `production.subcontract-receipt-reversed` (E48), `cost.revalued`, `cost.cycle-settled`, `production.variances-settled`, `production.fixed-overhead-settled`, `production.material-reserved`, `production.reservation-released`, `item.costing-method-changed`, `lot.attributes-corrected`, `inventory.late-cost-rule-set`, each with its schema |
| MF194 | Same | Pickers and scopes | Pickers: `workCenterCode` → work centers; `componentItemNo`, `itemNo` → items; `orderNo` → released production orders; `componentLineNo`, `operationNo`, `outputLineNo` filtered by the order; `forUnit.lot`/`serial` → the order's output units; `versionCode` → cost versions. Scopes as in *Scopes and web* |
| MF195 | — | Every new error code (the table below) | English and Estonian texts; every suggestion has a next step in both |
| MF196 | The architecture tests | Scan `NewDay.Modules.Manufacturing` | No country code, authority or format; Inventory, Orders and Finance do not reference Manufacturing; `Localization.EE` holds the accounts, groups and series of *Localization* |

**New error codes.** Each has its code, the field, the rule it enforces and, where there is one, the suggested
next command (CLAUDE.md). Arguments are in brackets.

| Code | Field | Rule | Suggestion |
| --- | --- | --- | --- |
| `work-center.code-invalid` | `code` | Item alphabet, at most 20 | — |
| `work-center.name-required` | `name` | A name of 1–100 characters | — |
| `work-center.vendor-required` | `vendorId` | A subcontract work center names an existing, unblocked vendor | — |
| `work-center.rates-not-used` | `rates` | A subcontract work center has no rates | — |
| `work-center.rate-invalid` | `rates[i]` | Rates ≥ 0 with at most 6 decimals | — |
| `work-center.rate-version-past` | `rates[i].validFrom` | A new rate version starts after the last one | — |
| `work-center.no-rate` | `lines[i].operationNo` (args `date`) | The work center has a rate valid on the posting date | `work-center.update` |
| `work-center.not-found` / `.blocked` | `workCenterCode` | The work center exists and is not blocked | — |
| `overhead-rule.scope-required` | `scope` | `material-percent` and `per-unit` rules name an item or product group | — |
| `overhead-rule.work-center-required` | `workCenterCode` | `work-center-hour` rules name a work center | — |
| `overhead-rule.rate-invalid` | `rate` | ≥ 0, 6 decimals; `normalCapacityHours` > 0 for a `fixed` rule, which must be `work-center-hour` | — |
| `bom.version-certified` | `versionCode` | A certified version is immutable | `bom.save-version` with a new version |
| `bom.cycle-method` | `lines[i].componentItemNo` (args `item`, `path`) | Only `average` items may be in a production cycle | — |
| `bom.returned-component-invalid` | `outputs[i].returnsComponent` | A returned output names one of the BOM's inputs | — |
| `bom.quantity-invalid` / `.scrap-invalid` | `lines[i].quantityPer`, `.scrapPercent`, `.abnormalTolerancePercent` | Quantity > 0 with 6 decimals; percentages 0–100 with 2 | — |
| `bom.primary-output` | `outputs[0].itemNo` | A co-product BOM's first output is its own item | — |
| `bom.no-co-product` | `outputs` | At least one co-product with weight > 0 | — |
| `bom.fixed-value-required` | `outputs[i].fixedValue` | Every by-product has a fixed value ≥ 0 | — |
| `bom.not-found` | `itemNo`, `versionCode` | The BOM version exists | — |
| `routing.hours-not-used` / `.subcontract-price-not-used` | `operations[i]` | Hours only at internal, a price only at subcontract work centers | — |
| `routing.operation-duplicate` | `operations[i].operationNo` | Operation numbers are unique | — |
| `routing.version-certified` / `.not-found` | `versionCode` | As for BOMs | `routing.save-version` |
| `manufacturing.account-allows-direct-posting` | `wipAccount` | WIP allows no direct posting | `account.update` |
| `manufacturing.account-locked` | `wipAccount` | WIP is locked once set | — |
| `manufacturing.setup-missing` | `orderNo` (args `productGroup`) | The output's product group has a manufacturing posting setup | `manufacturing.set-posting-setup` |
| `standard-cost.component-cost-missing` | `itemNos` (args `item`, `version`) | Every component has a cost in the version or an active standard | `standard-cost.set` |
| `standard-cost.version-active` | `versionCode` | An active version's entries cannot change | `standard-cost.create-version` |
| `standard-cost.not-standard-item` | `itemNo` | Only standard items are activated | — |
| `standard-cost.entry-missing` | `itemNo` | The version has an entry for the item | `standard-cost.roll-up` or `standard-cost.set` |
| `standard-cost.before-effective` | `postingDate` | Not before the version's effective date | — |
| `standard-cost.already-active` | `versionCode` | The version is not already active | — |
| `standard-cost.too-many-items` | `itemNos` | At most 500 items per roll-up | — |
| `item.specific-needs-tracking` | `costingMethod` | `specific` needs lot or serial tracking | — |
| `item.standard-cost-missing` | `lines[i].itemNo` or `orderNo` | A standard item has an active standard | `standard-cost.activate` |
| `item.cycle-method` | `costingMethod`; `to` for `item.change-costing-method` (args `item`, `cycle`) | A cycle member stays `average` | — |
| `item.method-change-not-supported` | `to` (args `from`, `to`) | Only average → FIFO | — |
| `item.moved-since-method-change` | `itemNo` | The change is reversed only before the next movement | — |
| `item.lot-attributes-need-lots` | `lotAttributes` | Lot attributes need lot tracking | — |
| `inventory.standard-accounts-missing` | `lines[i].itemNo` (args `productGroup`) | PPV and revaluation accounts set for a group with standard items | `inventory.set-posting-setup` |
| `count.unit-cost-standard` | `lines[i].unitCost` | A count of a standard item states no unit cost | — |
| `lot.attributes-required` | `lines[i].lotAttributes` (args `missing`) | A new lot states every attribute of its item | — |
| `lot.attributes-conflict` | `lines[i].lotAttributes.<name>` | A later line repeats the lot's attributes exactly | `lot.correct-attributes` |
| `lot.length-exceeded` | `lines[i].lengthUsed` (args `remaining`) | Length used ≤ the lot's remaining length | — |
| `stock.reserved` | `lines[i].quantity` (args `onHand`, `reserved`, `available`) | Other outbound lines take only what is not reserved | `stock.reservations` to see who holds it |
| `reservation.over-expected` | `quantity` (args `open`) | At most the component line's open quantity | — |
| `reservation.unavailable` | `quantity` (args `available`) | At most what is available at the location, or of the lot | `stock.lots` |
| `production.bom-missing` | `itemNo` (args `date`, `alternative`) | A certified BOM version is valid on the start date | `bom.certify` |
| `production.quantity-invalid` | `quantity`, `batches` | > 0, 6 decimals; whole for serial outputs | — |
| `production.average-output` | `itemNo` | An actual-cost output is FIFO or specific, a cycle member, or a `returned` output | `item.change-costing-method` |
| `production.quantity-below-output` | `quantity` (args `output`) | Not below what was output | — |
| `production.order-has-postings` | `orderNo` | Only an order with no posting is cancelled | `production.close-order` |
| `production.order-not-found` | `orderNo` | The order exists | — |
| `production.order-not-released` | `orderNo` | Postings and reservations need a released order | `production.release-order` |
| `production.order-closed` | `orderNo` | A closed order takes no posting | `production.reopen-order` |
| `production.order-not-closed` | `orderNo` | Only a closed order is reopened | — |
| `production.posting-before-order` | `postingDate` | Not before the order's start date | — |
| `production.backdated` | `postingDate` (args `lastDate`) | Not before the order's last posting or row | — |
| `production.component-is-output` | `lines[i].itemNo` | An output is not consumed by its own order, unless returned from it | — |
| `production.cycle-method` | `lines[i].itemNo` (args `item`, `path`) | Only `average` items may be in a production cycle | — |
| `production.provisional-cost-missing` | `lines[i]` (args `item`) | A cycle output has a settled unit cost or a BOM provisional unit cost | `bom.save-version` |
| `production.unit-invalid` | `lines[i].forUnit` | A unit names an output item of the order with that tracking | — |
| `production.operation-not-found` | `lines[i].operationNo` | The operation is on the order | — |
| `production.operation-is-subcontracted` | `lines[i].operationNo` | Time is not posted on a subcontract operation | `purchase.create-order` with a subcontract line |
| `production.hours-invalid` | `lines[i].hours` | Hours or labour hours > 0 | — |
| `production.progress-not-used` | `orderNo` | Progress only on `equivalent-units` orders | — |
| `production.over-output` | `lines[i].quantity` (args `planned`, `output`, `requested`, `allowed`) | Within the plan and tolerance (co-product, by-product and returned lines are free) | `production.change-order` |
| `production.posting-already-reversed` / `.reverse-before-posting` | `documentNo`, `postingDate` | A posting is reversed once, not before its date | — |
| `production.close-before-posting` / `.reopen-before-close` | `postingDate` | Close after the last posting; reopen after the close | — |
| `production.cost-up-to-date` | `orderNo` (args `order`, `notice`) | Nothing new to process or settle (a no-op, not an error the user sees); `notice` only when the order's postings are costed but its notices from there on wait | `production.adjust-cost` with the notice run, only with `notice` |
| `production.stale-batch` | `fromVersion` / `sources.fromNotice` | The batch starts at the stream's next row or notice | — (the worker drops it) |
| `production.source-pending` | `orderNo` (args `order`, `date`) | Notices dated before the rows are applied first, unless the next one names a posting not costed yet (E14) | `production.adjust-cost` with the notice run |
| `production.posting-not-costed` | `sources` (args `order`, `posting`, `notice`) | `source-costed`: a notice is applied after the posting it names is costed (#814) | `production.adjust-cost`: first the waiting notices numbered below `notice`, then without `sources`, once per posting date |
| `production.operation-not-subcontracted` | `lines[i].operationNo` | A subcontract line names an operation at a subcontract work center | — |
| `production.subcontract-vendor-mismatch` | `vendorId` (args `vendor`) | The purchase order's vendor is the work center's | — |
| `purchase.subcontract-unavailable` | `lines[i].kind` | Subcontract lines need Manufacturing (the slot's provider) | — |
| `purchase.charge-over-credited` | `lines[i].amount` (args `notCredited`) | A charge is credited at most once in total | — |
| `trace.item-not-tracked` / `.lot-not-found` / `.depth-invalid` | `itemNo`, `lot`, `maxDepth` | A tracked item, an existing lot, depth 1–20 | — |
| `cost.cycle-not-found` | `cycleKey` | The key is a current cycle | `cost.cycles` |
| `cost.cycle-pending` | `cycleKey` (args `stream`) | Members and cycle orders are caught up through the period's end | `cost.adjust` / `production.adjust-cost` |
| `cost.cycle-up-to-date` | — | The inputs did not change since the last settlement | — |
| `cost.cycle-singular` | `cycleKey` (args `items`, `period`) | The cycle's costs have one solution | `cost.settle-cycle` with `useFixedValues` |
| `cost.cycle-negative-cost` | `cycleKey` (args `item`, `location`, `unitCost`) | No member's unit cost is negative | `cost.settle-cycle` with `useFixedValues` |
| `cost.cycle-fixed-value-missing` | `cycleKey` (args `item`, `location`) | Every cycle output, `returned` included, has a settled unit cost or a `provisionalUnitCost`; the fallback's only refusal | `bom.save-version` with `provisionalUnitCost` |
| `cost.cycle-previous-unsettled` | `period` (args `period`) | Earlier periods of the cycle are settled first | `cost.settle-cycle` for that period |
| `production.variance-previous-unsettled` | `period` (args `period`) | Earlier periods of the order are settled first | `production.settle-variances` for that period |
| `production.fixed-overhead-actual-invalid` | `actualFixedOverhead` | ≥ 0, 2 decimals | `production.fixed-overhead-actual` |
| `overhead-rule.expense-accounts-invalid` | `expenseAccounts` (args `rule` on an overlap) | A `fixed` rule names 1–20 existing expense accounts, and no (account, filter) pair overlaps another fixed rule's | — |
| `production.capitalisation-account-missing` | `lines[i]` | A consumption or output that needs the by-nature pair has a capitalisation account in the settings | `manufacturing.set-settings` |
| `item.restatement-date-invalid` | `postingDate` (args `date`, `yearStart`) | `openingValue: fifo` is dated on the first day of a financial year | — |
| `query.parameter-invalid` | `itemNo` (args `max`) | At most 20 item numbers | — |
| `lot.attributes-invalid` | `lotAttributes.width` (args `width`) | Width ≥ 0 with at most 3 decimals in mm (the index key is in micrometres) | — |
| `inventory.late-cost-rule-past` | `validFrom` (args `date`) | After the last closed period and the latest price-difference or landed-cost row | — |
| `item.restatement-account-required` | `restatementAccount` | Required with `openingValue: fifo` | — |
| `item.restatement-account-invalid` | `restatementAccount` (args `account`) | An existing equity account | — |
| `query.parameter-required` | `itemNo` | `stock.lots` names its item | — |

**Close blockers** (hard, through `PeriodSlots.CloseBlockers`; subject and args as in the model):

| Code | Rule | Suggestion |
| --- | --- | --- |
| `production.cost-pending` | An order has unprocessed rows or notices dated in the period | `production.adjust-cost` |
| `production.variance-unsettled` | An order's fingerprint up to the period's end differs from its last settlement's | `production.settle-variances` |
| `production.overhead-unsettled` | A fixed overhead rule with hours in the period is not settled | `production.settle-fixed-overhead` |
| `cost.cycle-unsettled` | A cycle with cycle activity in the period is not settled (reason `not-run`, `stale`, `singular`, `negative`, `previous`, `posting`) | `cost.settle-cycle` |

Warnings: `production.byproduct-exceeds-joint`, `production.wip-mismatch`, `manufacturing.unreferenced-balance`,
`reservation.short`, `production.overhead-actual-changed`.

## Invariants (property-tested)

The generator makes random sequences of: M1 master data and standard cost commands; purchase receipts and invoices of
standard, average, FIFO and specific items, with landed-cost charges; production orders of all kinds (standard and
actual outputs, serial, lot and untracked, co-products with by-products, `planned` and `equivalent-units`, multi-stage
chains); consumption (named and shared, planned and unplanned), time, progress, output; reversals of any posting,
close and reopen; transfers, issues, shipments and returns of outputs; activations. Dates move forward, the workers
run to quiescence at random points and are stopped at others, people send batches with random boundaries, and periods
soft-close and open at random. Over these:

- **WIP = cost charged to open orders not yet attributed to output.** At every commit, per order, the WIP accounts'
  production-referenced lines sum to Σ current actual of its cost lines − Σ value recognised for its outputs (standard
  credit plus recognised variances, or recognised actual), as known to the committed streams. Once the workers have
  caught up, recognised = attributed, so WIP equals the order's unfinished share by the formula, and a closed order's
  WIP is 0.
- **Per-unit costs add up.** Once caught up, for every order Σ attributed over its output lines (by-products at their
  fixed value) + its WIP = Σ current actual of its cost lines, to the cent; with the order complete or closed, WIP is 0.
  Each unit's attributed cost is its unit pool share plus its shared share. The reversal difference is no cost line here:
  it is in WIP while the order is open and on `costDifferenceAccount` once it is closed. *(#910, decided by the decision
  lead, 22 Dec 2026)*
- **Variances add up.** For every standard output line and element, the types sum to attributed − standard credit; per
  order, Σ variance postings = actual − Σ standard × output (− by-product values for co-products).
- **Inventory = value on hand**, per stock reference, once caught up: base left + R left over the layers (FIFO,
  specific), the pool (average), round(Q × standard) (standard) at every commit.
- **Independence of timing.** Running the same postings with the workers at any other points, any batch boundaries
  and any notice interleaving gives the same base values, R, takes, attributed values, variances and COGS per
  shipment line to the cent. Only entry grouping and dates differ.
- **Replay.** Rebuilding the cost, production cost and standard cost states and their rows from events gives identical
  state. Recosting from movement rows and notices in one pass gives every stored value.
- **Running costing twice changes nothing** (redelivery, duplicates, stale batches, both workers).
- **Every revaluation ends.** Over the generated graphs, no chain of notices visits a layer twice, or an order twice except
  to end there as reversal difference; no notice goes from a cycle order to a cycle member. After every history the workers
  come to rest within a bounded number of rounds (MF364). *(#910, decided by the decision lead, 22 Dec 2026)*
- **Cycle settlements are exact** (M3b; generated graphs include cycles of 1–4 average items through 1–3 stages,
  with returned outputs, by-products and standard items cutting loops). For every settled cycle and period: the
  solution satisfies Q_s × c_s = K_s + terms exactly in rationals; per member stream, start + inbound − outbound − rest
  = closing to the cent; every cycle order's WIP is 0 or its unfinished share (or its D = 0 pool);
  a second run is up to date; recomputing from movement rows, or replaying, gives the same fractions and cents; the
  components and keys do not depend on the order edges were added. Per member stream: c_s is one unit cost for
  every outbound of the stream in the period; the stream closes at round(c_s × Q); its rest is at most max(1, n)
  cents for n inbound lines (floor rests excluded). The fallback never refuses when every cycle output has a fixed value, and no settled c_s is negative.
  Settling the periods of a cycle in order, or settling an earlier one again and then the later ones, gives the same
  values as one pass.
- **Reverse is undo.** A posting reversed with nothing else between, or a close then reopen, leaves every value and
  account as before (except the inventory reversal cap and the standard rule difference, which go to the adjustment
  account).
- **GRNI = receipts not invoiced** with subcontract lines; **no negative stock**; **standard stock = round(Q × s)**.
- **Reservations hold.** Per stock reference (and lot), at every commit, counts included: 0 ≤ reserved ≤ on hand, the stream's
  `reserved` equals the sum of its open `reservation/…` rows, and no outbound other than the reserving order's
  consumption takes on hand below reserved; a closed or cancelled order holds no reservation.
- **Lot dimensions add up.** For a `lengthIsQuantity` lot, remaining length = received − Σ `lengthUsed` + reversals,
  never negative.
- **Variance settlements are exact and idempotent.** Per standard order and element, Σ settled over periods ≤ p = the
  variance as of p's end, whatever order notices arrived in; settling a settled period changes nothing; a period with
  no change needs no settlement; after the last period the order's variance WIP is 0.
- **Abnormal loss stays out of units.** Per order, Σ attributed + WIP + abnormal loss = Σ cost lines; no quantity
  within the allowance posts to the abnormal loss account.
- **Fixed overhead at normal capacity, capped at actual.** Per fixed rule and settled period, absorbed = min(rate × H,
  F_actual × H / max(H, N)) to the cent: never above F_actual, never above rate × H; the unabsorbed F_actual − absorbed
  stays in the P&L.
- **The by-nature statement foots** (review J1 and A3, decisions 73 and 86). For the EE mapping, with
  `productionConsumptionAccount` set on every group whose items are consumed or output and every absorption account in
  44xx, over any period the statement by nature equals the P&L by account, and, with L the inventory-change line
  (4030, 4050, 4070, 4080, 44xx):
  L + Δ(1520 + 1530) = Σ (WIP and finished goods postings against an account outside L, WIP and finished goods that do
  not carry a by-nature pair) + Σ (postings on L's accounts against an account that is not WIP or finished goods and
  that are not the capitalisation side of a by-nature pair).
  The first list is: receipts of purchased PRODUCTS items, their purchase returns, price differences, landed costs and
  PPV; issues and stock receipts of PRODUCTS items with their own offset accounts. The second list is: general journal
  postings on L's accounts; late price differences, landed costs and revaluations of purchased PRODUCTS items carried
  to COGS (4030 against 4020, 4000 or 4060). Consumptions, outputs, subcontract receipts and invoice differences carry pairs and are in
  neither list; floor rests and other rests of GOODS streams post 1500 against 4000, outside both. In generated
  histories without the listed postings both sums are 0, so L = −Δ(WIP + finished goods) to the cent (MF186 shows it
  literally).
- **Trace is symmetric.** Every edge seen forward from A to B is seen backward from B to A, and its net quantity equals
  the net of its movements.
- **The kernel harness:** simulate equals execute and writes nothing; a refused command changes nothing; a retry is a
  duplicate.

Broken variants that must each fail a check: an attributed share computed per batch instead of cumulatively; a last
unit that does not take the remainder; a revaluation applied to a take twice; a worker that reads `stock/…`; a
variance that omits a rest type; a FIFO item allowed into a cycle; a cycle forwarded by notices instead of settled;
a settlement rounded per step instead of once; a shipment allowed into reserved stock; a variance settled
twice for one period; an abnormal quantity attributed to the good units.

## Not in this spec

- **Planning and MRP** (their own issue): aggregating demand over orders, choosing between BOM alternatives (cutting
  patterns, remnants) automatically, availability along a timeline, purchase and production proposals. Capacity
  planning and scheduling, the planning board, the shop floor terminal (the design doc's release 3 items beyond
  #150–#152), backflushing (agents can propose consumption from the expected components).
- Sales-order reservations (orders open question 6); production reservations are in M2.
- Lot status and quarantine, FEFO and the scanner (Villem, 4 Dec).
- Units of measure conversion (decision 28, deferred by Villem, 4 Dec 2026); potency and active-ingredient
  quantities; phases and recipe formulas (decision 27).
- Rework orders; per-output genealogy (decision 30).
- Method changes other than average → FIFO (decision 31); cost elements on inventory layers (decision 6).
- Write-downs to net realisable value: **#445**, a prerequisite before any stock pilot's year end (*Accounting
  policy*).
- The link from a production order to a project's WIP for goods made under a contract satisfied over time (IFRS 15;
  *Accounting policy*).
- Assigning one landed-cost charge over several receipt lines, landed-cost estimates on purchase orders, backdating
  and recosting from an earlier point (costing increment 2).
- A per-order volume variance (decision 22).
- Capitalising standard cost variances into stock on hand; when variances are material, the policy revises the
  standards instead (*Accounting policy*).

## Decisions

All decided by the author by best practice under Villem's delegation (5 Nov) and his scope decisions and requirements
of 4 Dec, unless marked **[Villem]**. Decisions 53–92, and the amendments that say so, are the orchestrator's
from the re-review and verification review of PR #490 (best practice, Villem's delegation). Each is logged on #194 with this spec's PR.

1. **[Villem] Partial output settles continuously, and the WIP test is restated** as "WIP = cost charged to open
   orders not yet attributed to output". The design doc's *Actual-cost production* row and *Tests* line are updated
   on approval. *Reason: a unit's cost must be known when it is sold.*
2. **A new module, Manufacturing; Inventory owns standard and specific costing, part C and the trace.** *Reason: a
   reseller may use standard cost, specific cost and lot trace without manufacturing.*
3. **BOMs and routings are keyed by their output item, versioned by `validFrom`, certified, then immutable.** Shared
   BOMs and phantoms are deferred. *Reason: the simplest model with a full history (design rule 4), as BC's versions.*
4. **Work center rates are versioned; labour and machine rates are separate, with a crew size.** *Reason: rate and
   efficiency variances need the rate on each date and hours per person and per machine.*
5. **Overhead rules have the design doc's three bases, versioned, scoped by work center, item or product group, and
   are applied when cost posts** (material % at consumption on the provisional value, per hour at time, per unit at
   output). *Reason: the design doc's rule; applying at posting keeps WIP complete without a period run.*
6. **A fixed list of six manufacturing cost elements in standards, cost sheets and WIP; inventory layers stay one
   value.** Tenant-defined elements and elements on layers are deferred. *Reason: variances need elements; layers do
   not, and costing open question 3 recommends adding them with landed costs.*
7. **Cost versions are company-wide with an effective date; activation is per item, and a version is activated by a
   plan.** Activating the previous version is the compensating command. *Reason: one command per item keeps each
   revaluation small; the plan gives the design doc's simulated "activate a version" scenario.*
8. **A standard item's stock is always exactly round(Q × standard)**; the cent differences go to PPV (stated receipts)
   or the inventory adjustment account. *Reason: an exact, testable meaning of "valued at standard".*
9. **The costing worker treats standard streams as pools with zero adjustments.** *Reason: one definition of cost
   pending and the close, as for average items.*
10. **PPV is posted at receipt (order price − standard) and at invoice (invoice − order price), with the vendor.**
    *Reason: SAP's standard-price behaviour; the variance shows when the goods arrive.*
11. **The roll-up uses the version's entry, else the active standard, else a refusal**, rolled per element with
    `round6`, storing single-level and rolled-up elements and a cost sheet. *Reason: deterministic, explainable, and
    the cost sheet is what variances need.*
12. **Order statuses are draft, released and closed; no separate "finished".** *Reason: with continuous attribution,
    finishing has nothing to settle that output and close do not.*
13. **[Villem] Each output takes its share out of WIP at once: direct costs to the named unit, shared costs by planned
    share or equivalent units, mixed on one order, cumulative rounding so the last unit takes the remainder.** *Reason:
    Villem's long-order requirement; the formula is a pure function of totals, so it is exact and replayable.*
14. **[Villem] Provisional then actual, by costing part B's model:** output at a provisional value (standard, or the
    formula on posted values), kept actual by the workers, and forwarded to COGS through `cost.adjust`. *Reason:
    Villem's requirement; no new valuation model.*
15. **The kernel journal line gains a generic cost object reference, `CostObjectRef(Kind, Id)`; production orders use
    kind `production-order`.** *Reason: makes WIP per order checkable and explainable, as the stock reference does for
    inventory (ADR 0032), without a third module-specific kernel field when projects need WIP (review minor 4).*
16. **Outputs of actual-cost orders must be FIFO or specific, never average, except inside a production cycle**
    (decision 36) **and for `returned` outputs**, which are valued at posting and fixed like by-products (decision 62,
    amended by the orchestrator, review M6). An average item that should become a manufactured output changes method
    first (decision 31). *Reason: continuous per-unit cost needs layers; an average pool cannot say whose cost changed
    without making cents depend on timing. Cycles need a periodic average instead (decision 35).*
17. **Costs may arrive after close and go straight to the units.** *Reason: a late freight or subcontract invoice is
    real cost of the units; this avoids a separate after-close variance path.*
18. **A reversed actual output is frozen at its posted provisional value with its R retracted; a reversed standard
    output drops out of the attribution.** The posted provisional value returns to the shared pool. *Reason: otherwise a
    revaluation could loop from the order to the reversed unit and back; the provisional is the value both sides
    already posted (review M4).* **What the units taken cost beyond it is the order's reversal difference: in WIP while the
    order is open, on `costDifferenceAccount` once it is closed.** *Reason: the units may come from another output, of this
    order or another. Shared out again, their cost went round without end.* *(#910, decided by the decision lead, 22 Dec
    2026)*
19. **Unit pools of units never output move to the shared pool at close.** *Reason: the cost was spent on the order.*
20. **Standard outputs credit WIP at standard; the variances are shown continuously and settled per order and
    period by `production.settle-variances`, as of the period end, cumulatively over the periods ≤ p, oldest first.**
    An order is unsettled for p when its processed-input fingerprint up to p's end differs from its last settlement's;
    a period with no change needs no settlement; `production.variance-unsettled` enumerates the
    `production-variance-pending` index, closed orders included, and the stream keeps per-period buckets (amended by the
    orchestrator, review M7, decision 63). *Reason: a per-unit variance kept up to date by the worker would repost
    every earlier unit on each cost (review B1); a period settlement is SAP's and BC's model and keeps WIP exact.
    Decided by the orchestrator under delegation; logged on #194. It replaces Villem's earlier "no variance waits for
    a close" with "no variance waits past its period".*
21. **Eight variance types; usage and efficiency are computed, material cost and rate take the rest; no separate
    yield type.** *Reason: exact sums by construction; lower yield already shows as usage and efficiency, as in SAP's
    quantity variances.*
22. **[Villem] Fixed production overhead is absorbed at normal capacity (IAS 2.13) and capped at its actual
    cost:** a `fixed` overhead rule has `normalCapacityHours` and `expenseAccounts`; `production.settle-fixed-overhead`
    per rule and month takes `actualFixedOverhead` (read by the worker or agent from the expense accounts) and caps
    absorption at min(rate × H, F_actual × H / max(H, N)); the close is blocked by `production.overhead-unsettled`. No
    per-order volume variance. *Reason: IAS 2.13 and RTJ 4: units carry no more than the overhead actually incurred,
    and no more than normal capacity allows. The cap at actual is the orchestrator's amendment (review B3, decision
    56).*
23. **[Villem] Costing part C: a revaluation channel R beside part B's base, forwarded to the takes of layers, through
    orders and transfers, with cost notices; specific costing.** *Reason: the design doc's "follows only the movements
    that consumed the changed cost", kept exact by separating base and R.*
24. **[Villem] Cyclic production is allowed** (4 Dec, replacing "cycles are refused"): cycles are the strongly
    connected components of the graph of non-standard items, found by Tarjan's algorithm over sorted keys; their
    members must be `average`; by-products add no edge. *Reason: solvent recovery and reciprocal services are real
    cases; sorted Tarjan makes the components and keys independent of history order.*
25. **Subcontracting: a subcontract line on a purchase order linked to an order's operation; receipt to WIP against
    GRNI, the invoice difference to WIP; components by transfer to the subcontractor's location.** *Reason: the
    minimal form of BC's and SAP's external operation, reusing GRNI and matching.*
26. **[Villem] Late price differences and landed costs forward for every method (rule 2, M3)**: FIFO and specific
    items revalue the layer, average items use the receipt's virtual layer whose takes are the outbounds after the
    receipt, oldest first; the forwarded share goes through part C to WIP and COGS. The rule is a **company setting
    with an effective date**; an absent rule on older rows means rule 1, so shipped scenarios keep C2's result
    (orchestrator, review M8, decision 64). Cycle members do not forward; their settlement takes the whole difference
    (decision 59). A minimal landed-cost charge (one receipt line, full amount) and its credit memo come with it.
    *Reason: Villem's decision on review B3; IAS 2.10–11 put the cost on the goods that carried it.*
27. **Co-product BOMs per batch, scaled linearly; allocation by sales value (a versioned price list on the BOM),
    physical measure or ratio; by-products at a fixed value; potency deferred.** *Reason: SAP's equivalence numbers
    and NRV credit; potency needs lot characteristics, deferred with lot status.*
28. **[Villem] No unit-of-measure conversion in release 1: deferred by Villem, 4 Dec 2026; the timber case uses one
    unit per item.** Each item has one unit, and `physical` weights state the measure per unit, so the timber case
    buys bundles (`BDL`) and outputs grades in m³ (`M3`). Buying in one unit and stocking the same item in another is
    not possible. *Reason: Villem's decision; explicit weights are enough for allocation.*
29. **Standard co-products: per-output variances by element on each output's group accounts.** *Reason: SAP
    calculates variances per co-product.*
30. **Genealogy is order level.** *Reason: SAP's and BC's default; per-output links need operators to name inputs.*
31. **Only average → FIFO method changes on a moved item (M2)**: `item.change-costing-method` with a reason opens one
    FIFO layer per stream (`method-change` movement) at the carrying amount, or with `openingValue: fifo` at the FIFO
    value of `item.costing-method-change-effect`, posting the difference to the opening retained earnings account it
    names; `item.reverse-costing-method-change` undoes it while nothing has moved since. Other changes are deferred.
    *Reason: review M12; the pilot items that become manufactured outputs start as average. Under IAS 8 it is a change
    in accounting policy (8.14) whose reason is recorded (8.29(b)); applied prospectively when the effect is immaterial
    (8.8), else retrospectively by the FIFO opening value against opening equity (8.22); a change because an item's use
    changed is not a policy change (8.16(a)). Amended by the orchestrator (review M9, decision 65).* *Amended by decision 77: `openingValue: fifo` only on the first day of a financial year; the reversal reverses the restatement; comparatives are not restated.*
32. **Estonian pack v17, income statement by nature** (decided by the orchestrator under Villem's delegation, 4 Dec
    2026, #194; amended on review M10, decision 66): 1520 WIP, 1530 finished goods (group PRODUCTS), 4030 cost of
    products sold, 4040 PPV, 4050 all variances, 4060 revaluation, 4070 abnormal loss, **4400 *Toodangu kulude
    kapitaliseerimine varudesse***, series `SV-` for standard revaluations. The PRODUCTS order setup posts COGS to
    4030; GOODS has `productionConsumptionAccount` 4000, so material used shows under materials and its capitalisation
    on 4400. The statement uses the cost-by-nature format (Accounting Act scheme 1): materials ← 4000, 4040, 4060;
    labour ← 42xx; **change in inventories of finished goods and WIP** ← 4030, 4050, 4070, 4400; it foots with the
    balance sheet (MF186). The mapping ships in `Localization.EE`. *Reason: best practice for Estonian SMEs, which
    mostly report by nature: costs show once by nature as incurred, absorption is a contra-cost that moves them into
    stock, and the inventory-change line reconciles the two; the 15xx numbering follows the Estonian chart; one
    variance account until a pilot needs more. Each company adopts its own policy and may remap.* *Amended by decisions 73 and 81: v17 (M1) ships the accounts, series and PRODUCTS setups; v18 (M2) adds the consumption pair, 4080 for PRODUCTS adjustment and revaluation, and the mapping with the whole 44xx range in the inventory-change line.*
33. **The trace is a depth-first walk over edge rows with a stack cursor, depth ≤ 20, cycles marked.** *Reason: O(page)
    at any history size.*
34. **Scopes as in *Scopes and web*; activation has its own scope.** *Reason: activation posts to the ledger; setting
    standards does not.*
35. **[Villem] Cycles are costed by a periodic average per member stream, solved exactly.** `cost.settle-cycle` per
    cycle and period solves Q_s·c_s = K_s + Σ links by Gaussian elimination in exact rationals, rounds once (outbound
    cumulative per stream, then the cycle's orders, each stream closing at round(c × Q); decision 53) and posts the
    differences against
    the provisional values through `CA`. Running it again changes nothing. *Reason: the only exact answer for mutual
    consumption; SAP's material ledger does the same with iterations.*
36. **[Villem] Cycle members must be `average` items** (`bom.cycle-method`, `production.cycle-method`); by-products
    and scrap add no edge. *Reason: a periodic average is one value per item and period, which layers cannot hold.*
37. **[Villem] Cycle outputs post at a provisional value**: a `returned` output at the component's value in the order
    so far, any other at the receiving stream's last settled unit cost, else the BOM output line's
    `provisionalUnitCost` (members are never standard). Part C does not forward around a cycle, and **the settlement
    is a command the costing worker sends after the period ends**, oldest period first; the close is blocked by
    `cost.cycle-unsettled`. *Reason: continuous forwarding round a loop never ends; the solution needs the whole
    period. Wording corrected by the orchestrator (review minor).*
38. **[Villem] A singular system (`cost.cycle-singular`) or a negative unit cost (`cost.cycle-negative-cost`) is a typed
    error; `useFixedValues` settles the cycle at the BOM's fixed values and posts the rest to the cost difference
    account.** A person or agent decides, because it moves cost to P&L. *Reason: no guess; an explicit, explained
    fallback.*
39. **[Villem] Late costs into a settled period go to the next open period's settlement; a reversal is settled again
    in its own open period.** *Reason: posted entries stay immutable and closed periods stay closed.*
40. **[Villem] Standard items cut cycles**: they are valued at standard and their variances settle as usual; `cost.cycle`
    shows the loop's actual unit costs for information only. *Reason: a standard is a fixed value, so no system to
    solve.*
41. **[Villem] `returned` outputs give a component back (e.g. recovered solvent); the trace stops at cycles with a
    `cycle` mark.** *Reason: the recovery case; a trace round a loop never ends.*
42. **[Villem] Lots carry dimension attributes** (width, remaining length, thickness, weight) declared on the item;
    consumption with `lengthIsQuantity` lowers the remaining length; a remnant is a new lot with its own dimensions;
    `stock.lots` filters by ranges. *Reason: the metal door case; coils and remnants are chosen by width and length.*
43. **[Villem] Material reservations for production orders (M2)** by item and location, optionally by lot; available
    = on hand − reserved; released on consumption, close or cancel; other outbounds are refused with
    `stock.reserved`; the stock stream's version settles races on the last coil. *Reason: Villem's requirement; one
    stream keeps the check atomic.*
44. **[Villem] BOM alternatives** (`bom/{company}:{item}:{alternative}`), chosen per order, model cutting patterns;
    choosing them automatically belongs to planning (its own issue). *Reason: the metal door case.*
45. **Over-output is allowed on co-product and by-product lines and, on a standard BOM, up to
    `overOutputTolerancePercent`.** *Reason: review M10; yields vary in joint production.*
46. **One part C mechanism for orders:** every change reaches an order as a cost notice applied once by inbox number;
    an output's base is its posted provisional; `cost-line` rows are display only; notice runs (`sources`) share one
    date; attributions are dated max(row date, output date) and forwarded shares max(notice date, take date); a
    posting before an order's last date is refused (`production.backdated`). *Reason: review M1–M3; one path to test.*
47. **Take rows and paged forwarding**: each take is a `cost-take` row; forwarding pages 1,000 takes per batch with a
    cursor, one notice per target stream; a `production-pending` index and per-item graph rows. *Reason: review
    M13; bounded writes at any history size.* Amended by #1005: 1,000 takes over all the layers of a batch, a stop at 2,500
    names, and at most 500 lines in a notice to an item (*Forwarding is paged*, *Cost notices*). Since #943 the same limits
    hold for an average item's late cost where it was received, and its later movements wait for it.
48. **[Villem] Abnormal loss (IAS 2.16)**: consumption and hours above the allowance (BOM scrap and
    `abnormalTolerancePercent`) go to `abnormalLossAccount`, never to the units. *Reason: IAS 2.16 and RTJ 4.*
49. **[Villem] The accounting policy section and `docs/policies/inventory-costing-policy.md`** state which IAS 2 / RTJ
    4 rule each mechanism implements. *Reason: an auditor reads the policy, not the spec.*
50. **[Villem] COGS adjustments of earlier sales are reported separately** (`earlierSale` on the journal line,
    `cogs.adjustments`). *Reason: IAS 8 transparency; an auditor sees late costs that reached the income statement.*
51. **Write-downs to net realisable value stay in #445** as a separate amount; nothing in this spec raises a value
    above NRV once written down without a new assessment (IAS 2.33). *Reason: boundary of this spec.*
52. **Goods made under a contract satisfied over time (IFRS 15.35–37) are Projects' WIP, not inventory;** the link
    from a production order to a project is deferred. *Reason: boundary between Projects and Manufacturing.*
53. **Cycle unknowns are per member stream (item, location)**; a transfer-in is a linear term at its source stream's
    c, and every stream closes at round(c × Q) with its rest to the adjustment account. *Reason: values sit on stock
    streams; one unit cost per item would leave one location negative (MF227). Orchestrator, review B1.* *Amended (minor): the rest is at most max(1, n) cents for n inbound lines.*
54. **A member stream with Q = 0 in the period drops out of the system**; its external amounts stay expensed where
    their posting left them, as rule 1 does for an emptied stream. *Reason: otherwise 0 × c = K refuses every month
    (MF228). Orchestrator, review B2a.*
55. **The `useFixedValues` fallback is total**: `returned` outputs are fixed too, negative unit costs are floored at 0
    with the rest to the cost difference account, and its only refusal is `cost.cycle-fixed-value-missing` (argued in
    *Cyclic production*: with production terms cut, M is a non-singular M-matrix because stock is never negative).
    *Reason: the close must always have a way through. Orchestrator, review B2b.* *Amended by decision 86: floor rests go to the stream's inventory adjustment account.*
56. **Fixed overhead absorption is capped at actual cost**: `actualFixedOverhead` is an input read by the worker or
    agent from the rule's expense accounts, recorded and fingerprinted; absorbed = min(rate × H, F_actual × H /
    max(H, N)), the excess taken back by the cumulative rule (MF248, MF249). *Reason: IAS 2.13 caps at cost, not
    budget; handlers read no balances. Orchestrator, review B3 (amends 22).* *Amended by decisions 76 and 83.*
57. **Settlements run oldest period first**: `cost.cycle-previous-unsettled` and `production.variance-previous-unsettled`
    refuse a later period while an earlier one is unsettled; fingerprints include the previous period's
    `cost-cycle-stream` versions, and variance settlements are cumulative over periods ≤ p, so a change in p makes
    p+1… stale. *Reason: start values must be final. Orchestrator, review M1.* *Amended by decision 72: only open periods after the last closed one are checked; the fallback does not check it.*
58. **`follows` and `fixed` lines in cycles**: a `follows` inbound of an in-period member outbound is a linear term; a
    `fixed` line keeps its source's settled value and is excluded from the average; every outbound offset is listed
    (consumption, shipment, issue, transfer, purchase return, count shortage). *Reason: completeness of the system.
    Orchestrator, review M2.*
59. **Price differences and charges on cycle members are settled, not forwarded**: the row's actual share equals its
    provisional; K takes the whole amount and the settlement credits the provisional share back (MF260, MF267). *Reason: one
    path into a cycle. Orchestrator, review M3.*
60. **A cycle order's period pool**: cost to date minus values already given to its earlier periods' outputs and to its
    returned outputs and by-products, shared over this period's outputs plus W_rem (MF229); a cycle order with an
    unattributed change counts as cycle activity. *Reason: settled periods stay settled. Orchestrator, review M4.*
61. **The cycle blocker reads the cycle orders' `production-cost` states** through the `cost-cycle-order` index
    written by member consumptions and cycle outputs (MF225). *Reason: a time posting on a cycle order moves no member
    stream. Orchestrator, review M5.* *Amended by decision 80: the index is keyed by member item.* *Cycle activity counts from the cycle's `formedOn` (decision 84).*
62. **`returned` outputs are exempt from `production.average-output`**, valued at posting and fixed like by-products;
    later component changes stay with the other outputs (MF223). *Reason: recovered material is often an average
    item. Orchestrator, review M6 (amends 16).*
63. **Variance blocker by fingerprint** with the `production-variance-pending` index and per-period buckets; a period
    with no change needs no settlement. *Reason: exact and cheap; notices may arrive out of date order. Orchestrator,
    review M7 (amends 20).* *Amended by decision 75.*
64. **The late-cost rule is a dated company setting** (`inventory.set-late-cost-rule`); an absent rule means 1;
    onboarding sets rule 2 for new companies; scenario givens that do not set it keep rule 1. *Reason: replay stays
    identical and shipped scenarios keep their numbers. Orchestrator, review M8 (amends 26).*
65. **Policy wording on standards and method changes**: standards reviewed at least yearly and revised by a new cost
    version when variances are material; variance capitalisation is not in this spec; the method change follows IAS
    8.8, 8.14, 8.16(a), 8.22 and 8.29(b). *Reason: precise IAS citations. Orchestrator, review M9 (amends 31).*
66. **Cost-by-nature mapping that foots**: COGS of PRODUCTS on 4030, material consumption paired 4000 / 4400 through
    `productionConsumptionAccount`, 4400 renamed, PRODUCTS order setup in the pack (MF186). *Reason: the statement must
    foot with the balance sheet. Orchestrator, review M10 (amends 32).* *Amended by decision 73.*
67. **The cycle settlement solves once and posts in pages of 1,000 lines** with a cursor; the blocker stays `posting`
    until the cursor completes. *Reason: bounded commits at any history size. Orchestrator, review M11.* *Amended by decision 74: the settlement's own rows and notices do not restart the pages.* *Amended by decision 99: pages are bounded by the rows they touch, not by the changes they post.*
68. **The fallback basis is part of the fingerprint**; the worker reruns with the current basis, and switching back to
    `solved` is explicit. *Reason: a fallback chosen by a person is not undone by a worker. Orchestrator, review
    M12.*
69. **Reservations stay within on hand under counts, and own consumption may use the line's own reservation**:
    counts reduce reservations deterministically (counted lot, then no lot, newest order first); a consumption lowers
    the consumed lot's reservation, then no lot, then other lots; reversals reserve again as stated. *Reason: the
    invariant 0 ≤ reserved ≤ on hand at every commit. Orchestrator, review minors.* *Amended by decision 78: newest by creation sequence.*
70. **`stock.lots` requires `itemNo`**, compares remaining length on hand (available with `availableOnly` on
    `lengthIsQuantity` items), and keys the width index by a sortable 12-digit width; correcting a width moves the
    entry in the same commit; all orderings are ordinal. *Reason: O(page) reads and deterministic order.
    Orchestrator, review minors.* *Amended by decision 79: a list of up to 20 items.*
71. **Localization gating by owner**: 1530, 4030, 4040, 4060, PRODUCTS and `SV` in the inventory step, the PRODUCTS
    order setup in the orders step, and only 1520, 4050, 4070, 4400, `MO` and `MP` in the manufacturing step.
    *Reason: standard costing and finished goods belong to Inventory. Orchestrator, review minors.* *Amended by decision 81.*
72. **The previous-period check looks only at open periods after the last closed period**; a closed or absent
    earlier settlement is final, and its closing values start the next period. The fallback does not check it: it
    settles on the earlier period's current values and goes stale when that period is settled (MF261, MF262).
    *Reason: a cycle formed after a closed period must be settleable; the fallback must always have a way through.
    Orchestrator, verification K1.* *Amended by decision 84: also not before the cycle's `formedOn` period.*
73. **The by-nature footing holds generally**: outputs of items whose group has `productionConsumptionAccount`, their
    reversals and value changes post the reverse pair; subcontract receipts and invoice differences post services
    (4000) against capitalisation (4400); PRODUCTS adjustment and revaluation go to 4080, in the inventory-change line;
    the EE mapping takes the whole 44xx range, and an absorption account outside the mapped set breaks the footing
    (MF186; the invariant states the exceptions). *Reason: the statement must foot for every production posting.
    Orchestrator, verification J1.* *Amended by decision 86.*
74. **Fingerprints exclude rows and notices whose source is a `cost-cycle` settlement**, so a settlement is up to date
    after its own follow-up (MF214) and its pages continue (MF264). *Reason: a settlement must not make itself stale.
    Orchestrator, verification J2.* *The field is `sourceSettlement` (decision 90).*
75. **Every fingerprint change of a standard order rewrites its `production-variance-pending` entry in the same
    commit**, closed orders included (MF117). *Reason: a late cost on a closed order must block the close. Orchestrator,
    verification J3.*
76. **Fixed overhead rules may not share an (account, filter) pair**: equal filters or an absent one overlap;
    `overhead-rule.expense-accounts-invalid` (args `rule`) (MF242). *Reason: one expense must not cap two rules.
    Orchestrator, verification J4.*
77. **A FIFO restatement is dated on the first day of a financial year** (`item.restatement-date-invalid`); its
    reversal reverses the entry; comparatives are not restated, an approximation the policy states (MF68, MF69).
    *Reason: IAS 8.22 adjusts the opening balance of a year. Orchestrator, verification J5.*
78. **Reservations give way newest first by their creation sequence** on a count (MF241). *Reason: order numbers say
    nothing about when a reservation was made. Orchestrator, verification minor.*
79. **`stock.lots` takes up to 20 item numbers**, merged by width key; widths have at most 3 decimals in mm (MF231).
    *Reason: the cross-coil search stays one O(page) read. Orchestrator, verification minor.*
80. **`cost-cycle-order` rows are keyed by member item**, not the cycle key. *Reason: a merge of cycles loses no entry.
    Orchestrator, verification minor.*
81. **EE pack v17 ships in M1** (accounts, series, PRODUCTS setups) **and v18 in M2** (the consumption pair, 4080, the
    by-nature mapping). *Reason: each version ships with the increment that needs it. Orchestrator, verification
    minor.*
82. **A missing capitalisation account is refused on the consumption or output posting**
    (`production.capitalisation-account-missing`), not on `inventory.set-posting-setup`. *Reason: Inventory's setup
    must not depend on Manufacturing. Orchestrator, verification minor.*
83. **A changed actual fixed overhead shows on the close workbench too, and the worker subscribes to postings on the
    rule's expense accounts.** *Reason: a blocker reads no balance, so the worker must notice. Orchestrator,
    verification minor.*

84. **Each cycle key records its formation date `formedOn`** on the production graph row (the `validFrom` of the
    certifying version, or the consumption date, whose edge closed the loop; on a merge, the new key's own date);
    cycle activity and the previous-period check count only from its period (MF261). *Reason: a cycle has no history
    before it existed. Orchestrator, verification A1.*
85. **MF116's December settlement posts 4054 +30.00, 4053 +2.00, 1520 −32.00.** *Reason: ASSY's labour rate is 32.00
    from 4 Nov. Orchestrator, verification A2.*
86. **Floor rests post to the stream's inventory adjustment account** (GOODS 4000, PRODUCTS 4080), not to the cost
    difference account, and the footing invariant is restated with its two enumerated lists (MF263, MF186). *Reason:
    a GOODS stream's rest must stay outside the inventory-change line. Orchestrator, verification A3 (amends 55, 73).*
87. **A `fixed` basis chosen only because an earlier period was unsettled (`fixedReason: previous`) returns to
    `solved` when that period is settled; one chosen for `singular` or `negative` stays until a person switches it**
    (MF262). *Reason: the fallback for ordering is temporary, a person's choice is not. Orchestrator, verification
    minor (amends 68).*
88. **Material method-change effects are restated in comparatives outside New Day**, from the FIFO values at earlier
    dates that the effect query gives; `item.restatement-account-invalid` refuses a non-equity account (MF69).
    *Reason: New Day keeps posted entries immutable. Orchestrator, verification minor (amends 77).*
89. **Two fixed rules overlap when they name the same account, unless both filter on the same dimension with
    different values.** *Reason: only then can no posting count for both. Orchestrator, verification minor (amends
    76).*
90. **Provenance and order:** `CA` rows and cost notices carry `sourceSettlement`; MF117 belongs to M3 (rule 2);
    MF240 and MF241 name MO-85 as the first release. *Reason: clarity. Orchestrator, verification minors.*
91. **Released standard orders are settled per period by a period-end pass; `production.variance-unsettled` keeps
    blocking released orders** (#597). The worker's period-end pass, run by the host on a schedule as the cycle pass
    (E61), sends `production.settle-variances` for every ended month an order has unsettled, released or closed.
    *Reason: this is decision B1 as written (SAP's periodic settlement): the delivered units' variances belong to the
    P&L of the period they arise in, and WIP at a settled month end is the unfinished share only. Narrowing the
    blocker to closed orders would leave the delivered units' variances in WIP at month end, so WIP would exceed the
    cost of the unfinished work and the month's P&L would miss them until the order closes. Orchestrator, #597.*
92. **An order is in `production.wip` from its release on**, not from its first `production.adjust-cost` (#596).
    *Reason: `costPending` must be visible exactly while it is true, and the list's membership must not depend on
    whether a worker has run. Orchestrator, #596.*
93. **A closed standard order is settled again at once after every `production.adjust-cost` that reaches it** (#598).
    After its batch loop for a closed, caught-up order (whoever sent the adjust-cost) and after a period event, the
    worker sends `production.settle-variances` for every month the order is unsettled for, oldest first, with the
    derived ids of the close path; released orders keep waiting for the period-end pass. MF143's subcontract
    case becomes an instance of the rule, and MF117 no longer blocks the next close. *Reason: decision 17 lets costs
    reach a closed order, and nothing else will change that order; leaving it on the blocker until a month end, or
    until someone settles by hand, only delays the same entry. Orchestrator, #598.*
94. **The production costing worker costs everything pending on an order when any event of it wakes it, also on
    replay** (#598). *Reason: the worker is a catch-up loop over committed state, as the inventory costing worker
    (COST33, COST37); its amounts do not depend on the batching (MF94, MF268) and its ids are derived. Bounding it to
    the waking event's version would add a second batching rule for no change in any balance; the demo engine's
    resumed-run skip stays the engine's concern. Orchestrator, #598.*
95. **The period-end pass also sends each ended month's fixed overhead settlement when there is none on the current
    hours** (#601): the first one, and again on changed hours, before the variance settlements, with F_actual read from
    `production.fixed-overhead-actual`. *Reason: the spec already says the worker sends it after the month's last day
    and again when the hours change; only the trigger was missing. An incomplete F_actual at the first pass is
    corrected by decision 83's re-settlement, so waiting for it would only keep the close blocked. Orchestrator, #601.*
96. **A fixed overhead settlement's id includes the number of settlements so far, with hours and F_actual normalised**
    (#601). *Reason: an id of (H, F_actual) alone repeats when the inputs change and change back, and the needed
    settlement would end as a duplicate. Orchestrator, #601 review.*
97. **A reversal of an earlier month's time is a correction of the reversal's month** (#623): kept apart from that
    month's hours (out of H and the split), and that month's settlement returns the original month's reduction for the
    reversed hours (its effective rate), dated its own last day. Nothing posts into the original month. A month with
    corrections needs a settlement like one with hours. Legacy rows: an order below 0 counts as 0. F_actual below 0
    stays refused; the pass skips hard-closed months. *Reason: each month's ledger then matches its own IAS 2.13 cap
    at its end, closed months stay closed, and the order loses its reduction only once. Spreading a negative excess
    put reversed overhead back on the orders. Orchestrator, #623, after two spec reviews.* Amends decision 56 (H).
98. **The cycle system reads a line's value only where the value is an input** (#788). It classifies the lines first,
    without values, then reads the value of every line whose role is external or `fixed` external, of both lines of a
    cancelled pair and of a dropped stream's outbound lines; the lines before the period only when the stream has no
    previous stream row. Every other line
    enters by quantity, role and pairing. The fingerprint is unchanged. *Reason: the close and every page read the
    values of all 2,507 lines of MF264 although none of the outbound ones is an input; the fingerprint then stays the
    one definition of "stale". Orchestrator, #788, after spec review.*
99. **A settlement page covers the valued lines whose names fit in max(2,000 − base, 500)** (#788), counted exactly
    as the names the page touches; the cursor counts the lines covered; the orders' differences, the rests, the stream
    rows and the re-take go together on the last page or on a page of their own; no page of a period runs while an
    earlier period's settlement has a page left. *Reason: a cap on the changes a page posts did not cap what it reads,
    and period-close decision 17 needs every plan at most half its 5,000 limit. Orchestrator, #788, after spec review.*
    Amends decision 67.
100. **Each stream row records where its run's scan of movement rows and notices ended** (#788), and the next period
    starts from there. *Reason: the close of an active cycle must not read the member streams' movement rows from
    version 1 every month. Orchestrator, #788.*
101. **`cost.adjust` batches end at 500 lines** (#788): a 500-line document is a batch of its own, and notice runs
    of a stock stream are at most 500 too. *Reason: 1,000 lines touched 4,006 names, more than half the plan footprint limit. Orchestrator,
    #788, decided after spec review; it changes two approved COST34 tests.* Amends `costing.md` "The batch" and COST34.

## Errata (orchestrator, 4 Dec 2026)

Rulings on the test author's questions for M2 (#151), logged on #194:
- **E1 (MF105).** An actual-cost order closed with no good output posts its whole WIP to the abnormal loss account
  (4440 in the givens, 4070 in the EE pack), not to the cost difference account: with no output the allowance of §7c
  is 0, so all of it is cost above the normal (IAS 2.16(a)).
- **E2 (MF233 and every `[RequiresReason]` command).** The refusal without a reason is the kernel's
  `kernel.reason-required`, not `command.reason-required`.
- **E3 (MF88, MF99).** A roll-up of T in STD-2027 takes ASSY's 1 Dec rate of 32.00 and gives 69.31 (as erratum MF37),
  not the 68.31 the rows assume. The tests set T's STD-2027 entry by hand to 68.31 (material 22.20, material overhead
  1.11, labour 24.00, machine 15.00, manufacturing overhead 6.00), as M1's MF37 test does, so the rows' variances stand.
- **E4 (givens).** The givens' periods run from November 2026 to February 2027, so financial year 2027 is opened
  (`company.open-fiscal-year` 1 Jan 2027) with the books; the givens did not say so.
- **E5 (MF248).** The production costing worker needs the explain service to read `production.fixed-overhead-actual`
  when it reruns a settlement after a later expense posting; the test harness gives it one.
- **E6 (R9, M1 property).** The coverage check ("every kind committed") depended on CsCheck's random seed: reversing a
  sales return needs a shipment and a return earlier in the same sample. A scripted history that commits every kind now
  runs before the random samples (#502).
- **E7 (MF80).** SN-2's provisional output is capped at the posted WIP balance (483.33), so the CA posts −116.67 for SN-1
  and +116.67 for SN-2 on the same stock, M/PLANT; netted per stock they cancel. The test asserts the two CA lines on
  6 Nov one by one, not their net.
- **E8 (M2 properties).** The history generator reports progress only on `equivalent-units` orders; on `planned` orders
  the command is refused with `production.progress-not-used` (see `production.report-progress`). In the
  standard-history property, `settle-variances` after the worker has already settled may be refused with
  `production.cost-up-to-date`; settlement is idempotent, so that refusal counts as a valid outcome. The invariants are
  unchanged.
- **E9 (COST70).** The tool schema of `cost.adjust` includes `sources` (the notice run, see "Batches, dates and the
  guards"), so the expected property list is `commandId`, `fromVersion`, `itemNo`, `locationCode`, `sources`,
  `toVersion`.
- **E10 (MF160, MF161).** The PostgreSQL rounds posted backdated after round 1 (MF160 received on 2 Nov after consuming on
  3 Nov; MF161 output on 3 Nov after output on 4 Nov) and were refused `stock.backdated`. Each round now posts on later
  dates than the one before; the races and their outcomes are unchanged.
- **E11 (MF231).** The test's extra query `itemNo=COIL-1000&widthMin=1000&widthMax=1005` after the correction has no
  length filter, so K-4 (COIL-1000, width 1000, 2 m) qualifies. It now expects exactly K-4: K-2 has left the 1000 key.
  The spec's own expectations are unchanged.
- **E12 (MF57 and the movement-number helper).** Reservation changes are written to the stock stream, so the stream
  version runs ahead of the movement number. The tests read the last movement by `StockState.Version`, which counts
  movements only. MF166 compares the streams by their canonical text (`StreamId` is not a JSON dictionary key).
- **E13 (INV100, PV40, PV41).** The pinned command lists gain the spec's `item.change-costing-method` and
  `item.reverse-costing-method-change` (inventory commands, both `[RequiresReason]`), and `lot.correct-attributes`
  (`[RequiresReason]`, section on lots) in the reason list.
- **E14 (production costing worker, review M1).** Notice runs are numbered in the order they are sent, not by date: a
  run sent later can carry an earlier date. The worker therefore decides like `production.adjust-cost`'s guard: it
  applies notices first while the order's inbox has an earliest pending date before the next row's date, and adjusts
  the row otherwise. Deciding on the first run's date alone could pick the row while the guard refuses it with
  `production.source-pending`, and the worker would never move.

  **Amendment: a notice that waits for its posting** (#879 and #814, decided by the orchestrator, 22 Dec 2026).
  Notices are also applied in the order they are sent. So while the *next* notice names a posting that is not costed
  yet, none can be applied, whatever its date. "Notices first" then stopped the order for good when a later notice was
  dated before that posting: the next notice waited for the posting, and the posting was refused because of the later
  notice. The worker threw, and by hand no command committed. Now:
  - While the next notice names a posting that is not costed yet, the order's own rows go first, up to and including
    that posting and no further, also when other postings stand before it. A notice that names several such postings
    waits for the last of them. After that, notices go first again as above.
  - One rule decides this for the worker's next batch, for the `production.source-pending` check of
    `production.adjust-cost`, and for the next batch the order page offers (`production-web.md`). So the command accepts
    every batch the page offers, unless no period takes it.
  - The worker ends its notice run before a notice that waits; by hand such a run is refused
    `production.posting-not-costed`.
  - No amount is lost or counted twice: per account and order the totals are those of a worker that was never behind.
    One older fault broke this and has been fixed since (#911): when an order had taken what another order made and that
    consumption was reversed, a late cost that had reached it before the reversal stayed on the order.
  - When the postings that waited go first, the amounts per month are the same too, but for rounding (#894, open): when
    an actual-cost output was reversed, the change of its cost comes back to the order as a notice, and a worker that
    was behind receives it later than one that was not. Each such notice can move a cent to another month.
  - In two kinds of backlog more than that can fall in another month, although MF114 asks for the same amounts in every
    run. Both are older than this change, and neither changes a total (#894, open):
    - A late cost goes before a posting that waits, because it is dated earlier and no notice names that posting. If the
      posting reverses an output, the output first takes its share of the late cost in its own month, and gives it back
      in the month of the reversal. A worker that was never behind gives the reversed output nothing of it.
    - Two outputs of one order at actual cost are reversed. The second takes a share of what the first sends back, and
      gives it back in the month of its own reversal.

  | # | Given | When | Then |
  | --- | --- | --- | --- |
  | MF342 | G-STOCK; the production costing worker is stopped; a K order of 10 consumes SCREW 100 and RESIN 5 of L-R1 on 3 Nov; RESIN's costing sends notice 1, −2.50 | `production.adjust-cost` with `sources` {1, 1}, simulated and executed; then without `sources`, once per date; then {1, 1} again | `production.posting-not-costed` with the order, the posting's document no. and notice 1, nothing written; then the postings are costed; then the notice is applied |
  | MF343 | Late-cost rule 2. K order MO-1 of 2: RESIN 0.5 taken on 7 Dec, 1 output on 8 Dec (MP-2), costed. The worker is behind when MP-2 is reversed on 12 Jan (KIT sends notice 2, which names the reversal) and 3.00 of freight for the 10 kg of RESIN arrives, dated 30 Nov (notice 3, +0.15, dated 7 Dec) | The worker runs; or, with it stopped, a person sends each batch the order page offers | The reversal is costed first, then notices 2 and 3 are applied. MO-1's WIP 4.15, RESIN 168.85, KIT 0.00; December has 2.00 in finished goods and 2.15 in WIP, and January takes the 2.00 back into WIP; nothing is pending and November to January close |
  | MF344 | MF343 with another posting before the reversal: (a) SCREW 5 on 10 Jan; (b) RESIN 0.5 from another location on 20 Dec, which has a notice of its own, sent before KIT's | As MF343 | (a) Both postings are costed before notice 2. (b) The RESIN is costed, then its notice applied, then the reversal costed, then the other notices applied. The amounts per month and account are those of a worker that was never behind |
  | MF345 | T orders MO-1 and MO-2 with November CNC time and one output each; OH-CNC `fixed`; the worker is behind when MO-1 takes RESIN on 3 Dec (notice 1 names that posting) | `SettleEndedPeriodsAsync(2026-12-05)` settles November's fixed overhead (MO-1's notice 2, dated 30 Nov) and costs both orders | MO-1's posting of 3 Dec is costed first, then its notices 1 and 2; MO-2 is costed and settled too; November closes |
  | MF346 | As MF345, but MO-1's inbox holds a notice of a line it never posted (a bug) | The pass; and an event that reaches both orders | MO-2 is costed and settled; the failure is thrown at the end and names MO-1. The host logs what MO-2 got as well, a refusal or a batch |
  | MF347 | The worker is stopped. MO-1's notice 2 (12 Jan) names a costed posting, notice 3 (12 Jan) its RESIN of 12 Jan (MP-3), which is not costed; notice 4 is December's fixed overhead (31 Dec) | `production.adjust-cost` with `sources` {2, 4}; without `sources`; then only what the first refusal says. The same, by a person who gives all the notices and follows the refusals, in the histories of MF343 to MF345 | `production.posting-not-costed` (MP-3, notice 3) and `production.source-pending`: each alone points at the other. The next step of the first leads on: {2, 2}, the empty run, {3, 4} (it ends with its first date) and {4, 4} commit. The order is caught up with the amounts of a worker that was never behind |
  | MF348 | Every posting of MO-1 is costed; only notice 2, December's fixed overhead, waits | `production.adjust-cost` without `sources`; with {2, 2}; without `sources` again | `production.cost-up-to-date` with arg `notice` 2, which says that the notices from 2 on wait, next command `production.adjust-cost` with the notice run 2 to 2; it commits; then `production.cost-up-to-date` without `notice` |
  | MF349 | As MF345 without the RESIN of 3 Dec. The pass has settled November's fixed overhead when MO-1's batch meets a conflict, or its command or lock times out while the database still answers | The pass; then two more | First MO-2 is costed and settled and the failure names MO-1. The second pass costs MO-1's share of the overhead and settles its November variances, and sends nothing else; the third sends nothing. November closes |
  | MF350 | A T order with 3.5 CNC hours in November (70.00 absorbed); November settled on F_actual 1,000.00, reduction 35.00; then 4300 +500.00 dated 20 Nov, and the settlement again meets a conflict | The event of the posting is delivered again; then the posting's other events | November is settled on 1,500.00, once: reduction 17.50, MO-1's WIP +17.50. The other events send nothing |
- **E15 (review of PR #509: scenarios MF268–MF274).** The review found gaps no scenario covered. MF250–MF267 are taken
  by cyclic production, so the new scenarios start at MF268. KIT-BOX is a test item (PRODUCTS, FIFO, BOM K 1 and R 0.5)
  that consumes K. A "revaluation" is a late SW 10 (1.00) on the K order after both outputs: +0.40 to MP-5 (4) and
  +0.60 to MP-6 (6).

  | # | Given | When | Then |
  | --- | --- | --- | --- |
  | MF268 | G-K; KIT-BOX order of 4 consumes K 4 (5 Nov, costed); with the costing worker stopped it consumes R 2 lot L-R1 (5 Nov); with both stopped it outputs 2 (12 Nov) and K is revalued (15 Nov); the K order, then K/PLANT, then R/PLANT are costed by hand, so the box's inbox holds n1 (15 Nov, stock forwarding) and then n2 (5 Nov, the R consumption) | Every event is delivered again to fresh workers, which then run | n2 is applied in an earlier batch than the 12 Nov row; the inbox is caught up; `period.close` November has no `production.cost-pending` and commits |
  | MF269 | G-K; transfer K 4 PLANT → SHOP (MP-5's layer), revalued (MF82: SHOP's layer R 0.40); the transfer reversed (11 Nov) | K revalued again (12 Nov) | PLANT: MP-5 R +0.40 (left 0), MP-6 R +0.60 (left +0.60), the follows layer of the transfer-out's reversal R +0.40 (left +0.40), no other layer changes; SHOP: no layer changes. PLANT 1530 +1.00, SHOP 0. Per stream, the layers' base left + R left equal the stream's 1530 balance |
  | MF270 | G-K; KIT-BOX order of 4 consumes K 4 (MP-5) and R 2, reversed; consumes K 4 (from MP-6) and R 2 again; outputs 4 | K revalued | The reversal's follows layer R +0.40; the box's output +0.40 only (MP-6's share for 4 of 6), not +0.80; KIT-BOX 1530 +0.40, K/PLANT 1530 +0.60; the box's WIP 0; `production.wip-reconciliation` shows no difference |
  | MF271 | K order of 10 (KTolerances 10%): output 4 (MP-5, 3 Nov); receipt K 4 at 2.00 (4 Nov); shipment of 6 (MP-5's 4 and 2 of the receipt); receipt K 2 at 2.00 (6 Nov) | `production.reverse-posting` of MP-5 (7 Nov): its fixed take comes from the receipts, not from its emptied layer | Every 1520 line carries the order's production reference; 1520 = the order's WIP; `production.wip-reconciliation` shows no difference (ruling: X − V belongs to the order; *amended by #910, decided by the decision lead, 22 Dec 2026:* as its reversal difference, not shared by its outputs, on `costDifferenceAccount` at the close, MF356); K/PLANT 1530 = its layers = 0. The review's case is an `average` output, which M2 cannot produce (only cycle and `returned` outputs may be average, M3b); this is its FIFO stand-in; the average case is tested in M3b, when cycle and `returned` outputs arrive |
  | MF272 | SW at SHOP: receipt 10 at 0.10 costed; shipment of 10 posted, the costing worker stopped | `item.change-costing-method` SW to `fifo` (7 Nov); then the worker runs and the change is sent again | `cost.pending` (field `itemNo`, args `item` SCREW, `location` SHOP); SW stays `average`. Then committed: `method-change` on PLANT and SHOP; SHOP 0 / 0.00 |
  | MF273 | G-STOCK (RESIN/PLANT never received a notice) | `cost.adjust` RESIN PLANT with `sources` {1, 1}, simulated and executed | `cost.up-to-date` both times, as a typed refusal |
  | MF274 | G-K; K 4 shipped 30 Nov (MP-5), K 6 shipped 1 Dec (MP-6) | K revalued (1 Dec); `cogs.adjustments?from=2026-12-01&to=2026-12-31` | The 30 Nov shipment's 0.40 with `earlierSale: true`, the 1 Dec shipment's 0.60 with `earlierSale: false`, both dated 1 Dec (the givens' periods are calendar months, so the period boundary is the month's) |
- **E16 (EE pack v18 fixtures from main).** The pack history fixture (#505) treated v17 as current. Version 18 adds
  `account:4080` (additive) and three modifying steps (`inventory-setup-adjustment:PRODUCTS`,
  `inventory-setup-consumption:GOODS`, `manufacturing-settings-capitalisation`), so `At(17)` rebuilds v17 and 18 is
  current. A company below 18 now also holds those three steps until a person confirms them; with 1500 renamed the GOODS
  setup is skipped and its consumption step is moot. So AP50–AP52 hold them too, AP51's full apply does five steps, and
  AP56's `EffectiveVersion` stays at the applied 11: it is `Auto.Version` only when nothing is held (auto-pack-updates
  section 3), and two v18 steps still wait. AP56's row (`heldCount` 0, `EffectiveVersion` 17) assumed v17 was current;
  ruled: keep the rule, the row in `auto-pack-updates.md` now reads `heldCount` 2, `EffectiveVersion` 11. With steps held,
  the stored held count decides the status, so AP56 (and AP52) read EE `needs-confirmation`, `updateAvailable` true, and
  INV19a does not warn yet (it follows `EffectiveVersion`). The host tests (PackUpdateHostTests) pin the current pack at
  18 and AP50's additions create eleven accounts (v18's 4080).
- **E17 (OW55, OW56).** The M2 givens already open the fiscal year 2027, so the extra `company.open-fiscal-year` was
  refused `company.fiscal-year-overlaps`; the tests no longer send it.
- **E18 (output reversal difference, review M4).** When an output reversal's `fixed` take is valued at V, not at the
  posted X (its layer was taken, so the take comes from other layers), the difference X − V belongs to the order: it
  posts to WIP with the order's production reference, and the reversal's production movement row carries it as a
  cost line of the order (no item, no output), so the order's WIP still equals charged minus attributed and
  `production.wip-reconciliation` shows no difference (MF271). *Amended by #910 (decided by the decision lead, 22 Dec
  2026):* it is the first part of the order's reversal difference. It stays in WIP while the order is open, is never
  shared by the outputs, and goes to `costDifferenceAccount` at the close (*Reversal difference*).
- **E19 (sold-out pool at a method change, review N2).** A stream whose pool holds a value at quantity 0 (a late cost
  arrived after its last unit left) is settled, not pending: nothing but a receipt would clear it. `item.change-costing-method`
  does not refuse it. The stream's `method-change` movement restates that residue to the item's inventory adjustment
  account (the account cost adjustment uses for a sold-out pool), inventory against adjustment, so the stream starts
  FIFO with no layer at 0. The event's stream entry carries it as `residue`; the reversal gives it back to the pool from
  the same account. `cost.pending` still blocks a stream with a movement, forwarding or notice not yet applied.
  *Amended by #923 (decided by the decision lead, 22 Dec 2026):* a late cost no longer stays in a sold-out pool, so only books
  written before #923 can hold such a residue (`costing.md`, COST108).
- **E20 (fixed overhead reductions without a setup, review N4).** `production.fixed-overhead-settled` lists its
  `reductions` in ordinal order of the order number. An order without a posting setup posts no reduction, so the
  settlement keeps what it had recorded for that order: Sum(reductions) can then be less than the excess, and the
  remainder stays unposted (in the absorption account) until the order has a setup and the month is settled again.
- **E21 (follow-up review of PR #509: scenarios MF275–MF278).** Gaps N1, N3 and N6. N2's sold-out residue (E19) has no
  scenario in M2: an `average` stream receives no cost notice under late-cost rule 1 (the costing method is per item, so
  a transfer's two streams share it, and average pools have no takes to forward), and a price difference at Q = 0 makes
  no movement (orders I5). The path is M3's rule 2, where an average receipt's virtual layer forwards its transfer-out
  share to the destination's transfer-in; its scenario (MF279) comes with `inventory.set-late-cost-rule`. *Since #923 that path
  leaves no residue either* (E30 as amended).

  | # | Given | When | Then |
  | --- | --- | --- | --- |
  | MF275 | PO for R lot L-R9 10 × 8.00 received 1 Nov; a K order consumes R 5 of L-R9 on 5 Nov; with the production costing worker stopped the consumption is reversed on 6 Nov (inventory costs the follows line) | `purchase.post-invoice` dated 4 Nov, 10 × 9.00 on the receipt line; then every worker runs | The order costs its reversal row and every notice; every `CA` entry from the invoice on is dated 6 Nov or later (ruling: the follower's part is dated max(forwarding date, the follower's posting date)); the order's WIP is 0 and `production.wip-reconciliation` shows no difference; R/PLANT 1500 = its layers; `period.close` November has no `production.cost-pending` and commits |
  | MF276 | MF269 up to the first revaluation; then the costing worker stopped, the transfer reversed (11 Nov), K revalued again (12 Nov) and SHOP costed by hand, so the destination forwards before PLANT's follows line is costed | The costing worker runs | MP-5 R +0.40 and MP-6 R +0.60 from the second revaluation; the follows layer holds MP-5's base and all its R once (base left + R left = MP-5 base in + R); PLANT 1530 = both outputs' base and R; SHOP 1530 and layers 0 |
  | MF277 | A K order (SW 100, R 5 L-R1) consumes and outputs 10 on 30 Nov with the production costing worker stopped; November soft-closed allowing only `revaluation.post` | The production costing worker runs | The order is caught up; its `CA` entries (RESIN's 40.00 against the provisional 42.50) are dated 1 Dec; the output is attributed 50.00 (as COST21) |
  | MF278 | The same dated 31 Dec 2027, the givens' last period, soft-closed allowing only `revaluation.post` | The worker runs; then `period.open` January 2028 | First the order stays pending and posts nothing (no later period it may post in); after the opening it is caught up and its `CA` entries are dated 1 Jan 2028 (as COST23) |
Test author's readings for M3 (#516), 4 Dec 2026. Each picks the reading most consistent with IAS 2 and the rest of
this spec; the orchestrator confirms or overrules them on #194:
- **E22 (MF134).** MO-2 of G-K is complete (10 of 10 output) and plans SW 100. Consuming 600 more would be abnormal loss
  under §7c (the allowance is 100 × (1 + tolerance), and the tolerance is at most 100%), so the 30.00 would go to 4440,
  not to the outputs. The scenario's order is therefore a K order of **60** at PLANT, released 1 Dec, that consumes SW
  600 from SHOP on 2 Dec (`locationCode` SHOP on the line) and outputs 24 on 3 Dec and 36 on 4 Dec. The charge's share
  30.00 then reaches the two outputs as +12.00 and +18.00, the row's numbers.
- **E23 (MF137, MF192, O-M2: the charge's credit memo).** `purchase.post-credit-memo` credits a whole invoice and has
  no lines, and `purchase.reverse-invoice` does not exist. So:
  - a vendor credit memo **of a charge** is `purchase.post-standalone-credit-memo` whose line names `chargeReceiptNo` and
    `chargeReceiptLineNo` (the `PurchaseLine` type is shared by the invoice and the standalone credit memo, so MF192's
    "credit memo lines gain the charge reference" is that line type); its compensating command is
    `purchase.reverse-credit-memo`, which charges again;
  - the whole charging invoice is compensated by `purchase.post-credit-memo` of it, which posts the negative
    `landed-cost` movement of every charge line;
  - a charge line has quantity 1 and the amount as its unit price (a purchase line needs a quantity), so the
    over-credit refusal is `purchase.charge-over-credited` on `lines[n].unitPrice` (args `notCredited`), not
    `lines[0].amount`.
- **E24 (co-product orders).** `production.create-order` gains `batches` (optional, > 0, 6 decimals) and `allocation`
  (optional: `method` and, for `physical` and `ratio`, `weights` per output item; for `sales-value` the BOM's price
  list stays the source). A co-product BOM's order gives `batches` and `quantity` 0; a standard BOM's order gives
  `quantity` and no `batches`.
- **E25 (BOM alternatives).** `bom.certify` and `bom.close-version` gain the optional `alternative` (default `1`) that
  `bom.save-version` has, because a version code is unique per alternative stream, not per item. `item.create` and
  `item.update` gain `defaultBomAlternative`: MF192 lists it under M2, but M2 did not ship it, and alternatives are M3.
- **E26 (MF130: the co-product roll-up).** `standard-cost.roll-up` of a co-product BOM's primary output computes the
  joint standard per batch (inputs at the version's costs, the routing at the work center rates, by-products credited
  at their fixed value) and writes a standard for **every co-product** of that BOM in the version: its share by the
  BOM's allocation (for `sales-value`, the price list valid on the version's effective date) with the cumulative rule,
  per unit at 6 decimals, split by element by the same rule. Each co-product is then activated on its own.
- **E27 (MF125).** The explanation of a `CA` line forwarded from a layer lists the **whole chain** back to the source
  document, one hop per fact (charge, layer, take, order, output and its weight, take, ..., shipment), so a person sees
  it without following links; each hop's own `CA` line explains the rest of the chain from there.
- **E28 (MF253).** `lot.trace` is M5. In M3 the row is checked through the order-level genealogy of the `production.order`
  record (inputs and outputs per order, MF253's hops); the trace rows themselves are M5's.
- **E29 (rule 2 when the receipt's stream is empty).** Orders I5 skips a `price-difference` movement when Q = 0. Under
  late-cost rule 2 the movement (and a `landed-cost` movement on an average item) is written **with provisional 0**
  even when Q = 0, because the receipt's virtual layer needs the row to forward the takes' share (IAS 2.10: the cost of
  the units already sold or used). So a receipt whose units were all shipped sends the whole difference to COGS. Under
  rule 1 nothing changes.
- **E30 (MF279, a late cost for a sold-out average location; amended by #923, decided by the decision lead, 22 Dec 2026).** Under
  rule 2 an average receipt's virtual layer forwards a transfer-out's share to the destination stream as a notice (a transfer-in is
  not a receipt with a virtual layer of its own; only `price-difference` and `landed-cost` rows open one). **An average
  destination counts the notice from the transfer-in it names, as if the goods had arrived with it**, and shares it with the goods
  that left since (`costing.md`, erratum #923). This replaces "takes the notice into its pool", by which the share stayed as the
  pool's value at quantity 0 when the destination had sold out. MF279:
  - Given: late-cost rule 2 from 1 Nov; GLUE (GOODS, average); 1 Dec PO from V1 GLUE 10 × 1.00 received at PLANT;
    2 Dec transfer GLUE 6 PLANT → SHOP; 3 Dec GLUE 6 shipped from SHOP to C1 (SHOP sold out, COGS 6.00);
  - When: 5 Dec PI from V1 matching the receipt line at 1.50 (D 5.00); the workers; 10 Dec `item.change-costing-method`
    GLUE to `fifo` (carrying); then `item.reverse-costing-method-change` on 10 Dec;
  - Then: provisional share round(5.00 × 4 / 10) = 2.00 into GLUE/PLANT (1500 +2.00, 4020 −2.00 V1); the worker: the
    receipt's virtual layer's take is the transfer-out of 6, share round(5.00 × 6 / 10) = 3.00, a notice to SHOP, where the
    shipment took all 6: COGS 9.00 instead of 6.00 (4010 +3.00 C1), 4020 nets 0.00, GLUE/SHOP is 0 pieces and 0.00. The change: PLANT
    opens one layer 4 / 6.00; no stream has a `residue`, and neither the change nor its reversal posts anything. With the invoice
    at 0.50 (D −5.00) COGS is 3.00 and there is no residue either.
- **E31 (pinned contract lists).** As E13: the pinned lists of INV100 and PV40 gain `inventory.set-late-cost-rule`
  (an inventory command, `[RequiresReason]`), and the purchase line schemas of P53 and SCM61 gain `chargeReceiptNo` and
  `chargeReceiptLineNo`.
- **E32 (increment table).** M3's range "MF120–MF139" has no MF139 (section 13 ends at MF138), and there is no MF119;
  nothing is missing.
- **E33 (test kit: sales in section 13 and MF279).** A sales shipment posts 1530/1500 against 1510 (shipped not
  invoiced) and COGS 4010 with the customer posts on the sales invoice (orders.md). "Shipped to C1" in G-TIMBER step 4,
  MF127, MF128, E29 and MF279 is therefore a shipment and its sales invoice on the same day; the COGS lines of MF122,
  MF123–MF126 and MF137 are the invoice's, and their CA adjustments carry the customer. MF125's chain names the
  shipment (the take); the invoice may appear too.
- **E34 (provisional stock values).** `cost.adjust` and `production.adjust-cost` never write the stock stream (MF165),
  so an item/location's `stock` value stays provisional: MF124's "PB/PLANT 1.5 m³ at 594.00" is the 1530 balance and the
  layers (the stock stream keeps 540.00). An average location's value is likewise its pool, base and late part together, and its
  1500 balance, not the stock stream's value.
- **E35 (elements of a share).** "Total first, then split by element" (MF95, MF120) splits each output line's total
  over the elements; an element's sum over the lines may differ from that element's pool by a cent per line, while
  each line's total and the sum of the totals are exact. MF120's element figures are the split of each line.
- **E36 (a match and a charge on one invoice).** Each line of an invoice writes its own movement on the receipt's
  stream: a `price-difference` row for the matched line and a `landed-cost` row for the charge, each with the rule in
  force on the invoice date, each costed on its own. Receipt 10 × 1.00, 4 sold, D 5.00 and freight 2.00 on the same
  line: stock +4.20 in every case; FIFO rule 1 COGS +0.80 and 4020 +2.00; FIFO and average rule 2 COGS +2.80 and 4020
  0.00; average rule 1 COGS 0.00 and 4020 +2.80. The charge may name another line of the same receipt. The invoice's
  credit memo takes both back; rerunning the workers changes nothing.
- **E37 (standard co-products in different groups).** Each co-product's variances post to the variance accounts of
  its own product group's manufacturing setup (decision 29), and a period's settlement posts only that period's change
  per output line and type.
- **E38 (reversing a charged receipt).** `purchase.reverse-receipt` of a receipt with an uncredited charge is refused
  `purchase.receipt-charged-uncredited`; after a credit memo of the whole charge the reversal commits. A whole-invoice
  credit memo of the charging invoice is then refused (typed error).
- **E39 (changing a co-product order).** `production.change-order` gains `batches`; a `quantity` on a co-product
  order is refused `production.co-product-quantity` (field `quantity`). New batches rescale every output, component and
  operation; the allowance follows them.
- **E40 (a credit memo keeps its original's rule).** A credit memo of an invoice reverses each of its late-cost rows
  with that row's rule, not the rule in force on the credit memo's date; an invoice that wrote no row (rule 1, sold out)
  makes its credit memo write none either, and its D comes back from 4020.
- **E41 (minor refusals).** `create-order.allocation` refuses a negative weight and an item that is not an output
  (field under `allocation`); release refuses a sales-value co-product without a price in the version valid on the
  release date (`production.co-product-price-missing`, args name the item); an invoice line naming both `receiptNo` and
  `chargeReceiptNo` is refused on that line; a charge line's amount must be positive (`lines[n].unitPrice`); a negative
  residue is restated and given back like a positive one; the `bom` record lists the versions of every alternative.
- **E42 (the implementer's readings of the review round).** A `price-difference` or `landed-cost` line, a receipt match
  or a charge recorded without a rule (before M3, or with no rule record) counts as rule 1 when a credit memo or
  reversal compensates it, and a document records the rule it followed on the movement date, whether or not it wrote a
  row. The average virtual layer (rule 2) counts each take net of its same-stream followers, so a reversed shipment gets
  no share; a vendor return's fixed line keeps sending its share to the cost adjustment account as before. The roll-up
  of a co-product BOM applies the overhead rules the production postings apply: the primary item's and its group's
  `material-percent` rules on the batch's material and their `per-unit` rules on every output's quantity per batch,
  as part of the joint cost shared by weight. The chains an order passes on to its outputs come from the notice lines
  that changed a cost; independent chains are joined by `; ` and the hops of one chain by ` ⟶ `, and past the length
  limit whole chains are dropped, oldest first.

Readings of the M4 rows by the test author (#523), for the orchestrator's review; each is the reading most consistent with
IAS 2 and the rest of this spec. M3's errata are E22–E42 and E53–E57; M4's are E43–E52 and E65:
- **E43 (MF149, MF192: the receipt line's unit).** MF149's receipt line "names `forUnit`", which MF192 does not list.
  `purchase.post-receipt` lines gain an optional **`forUnit`** `{itemNo, lot, serial}`, only meaningful on a subcontract
  line. Orders cannot reference Manufacturing's `ProductionUnit`, so it has its own record of the same shape
  (`SubcontractUnit`). The `purchase.subcontract-link` provider checks it like any cost line's unit:
  `production.unit-invalid` on `lines[i].forUnit` unless it names an output item of the order with that tracking. The
  unit need not be output yet; its cost waits in the unit's pool (as *Attribution*). MF192 reads "… `purchase.create-order`
  lines gain `kind`, `productionOrderNo`, `operationNo` and `purchase.post-receipt` lines `forUnit` (M4) …".
- **E44 (MF144: fields, args, change).** `production.order-not-found` and `production.order-not-released` on a
  subcontract line name `lines[i].productionOrderNo` (the error table's `orderNo` is the production commands' field);
  `production.operation-not-subcontracted` names `lines[i].operationNo`. `production.subcontract-vendor-mismatch` names
  `vendorId` with args `vendor` = the work center's vendor id (`D` format, as the list keys write vendor ids). A closed or
  cancelled order is "not released". `purchase.change-order` runs the same checks on every subcontract line it adds or
  changes, and the vendor check on every subcontract line when it changes the vendor.
- **E45 (an operation the order does not have).** The link's rule is "the operation exists and is at a subcontract work
  center (`production.operation-not-subcontracted`)", so an operation number the order does not have is refused
  `production.operation-not-subcontracted`, not `production.operation-not-found`.
- **E46 (MF145).** With GR-6 receiving all 5 of PO-6, "a new receipt on PO-6" would first be refused as over-receipt. The
  test receives 3 on GR-6 (37.50), closes MO-6, and then refuses the reversal of GR-6 and a receipt of the other 2, both
  `production.order-closed` suggesting `production.reopen-order`.
- **E47 (dates of subcontract receipts).** A subcontract receipt and its reversal append a row to the order's movement
  rows, so they follow the production postings' date rules: not before the order's `startDate`
  (`production.posting-before-order`) and not before its last posting or row (`production.backdated`, field
  `postingDate`, args `lastDate`). Otherwise a row dated before an already-processed one would break the one-date
  batches and the period buckets. The invoice difference is not limited: it is a late cost line, open or closed
  (decision 17), and is dated by the invoice.
- **E48 (the reversal's event, MF146, MF193).** The receipt's reversal appends **`production.subcontract-receipt-reversed`**
  (order, operation, receipt and line, date, quantity, value, movement version) to the order stream, as
  `production.posting-reversed` does for postings; op done falls by the line's quantity. MF193 gains it.
- **E49 (MF148: what a proposal lists).** `production.subcontract-proposals` rows: order, output item, operation, work
  center, the work center's vendor, quantity and unit price (the order's operation's subcontract price). Quantity is the
  order's planned quantity less the quantities of subcontract lines naming that order and operation on purchase orders
  that are not cancelled (a draft counts: it is on order). Only released orders; a row with quantity 0 or less is left
  out.
- **E50 (MF142: parties and where the contributor's lines go).** Both 4020 lines of the invoice (Purchasing's +D and the
  contributor's −D) carry the vendor, as every price-difference line; the WIP line carries the production reference and
  no party. The contributor's lines are part of the invoice's own commit. The by-nature pair of subcontract services
  (capitalisation account set) is posted in the same commit as the receipt or the invoice difference.
- **E51 (lines without their references).** An `item` line without `itemNo` is refused on `lines[i].itemNo`; a
  `subcontract` line without `productionOrderNo` or `operationNo` on that field; a `subcontract` line naming `itemNo` or
  `locationCode` on that field. Each is a typed refusal with a code of Orders' `purchase.*`; the implementer names the
  codes and lists them in an erratum. The tests check the field and that the code is a `purchase.*` code.
- **E52 (MF140: the received-not-invoiced row of a subcontract line).** `ItemNo` is the production order's output item
  (TP), `LocationCode` the empty string (the line moved no stock). `ReceivedNotInvoicedRow` gains the optional columns
  `ProductionOrderNo` and `OperationNo`, null on item lines. MF140's row: GR-6 line 1, PO-6, V3, TP, "", 5, 62.50,
  12.50, MO-6, 10.

The co-product settlement errata of the PR #520 re-review (M3) continue at E53.

- **E53 (a co-product settlement's lines agree).** A standard co-product order's settlement posts, per variance type,
  each item's change since the last settlement (`ItemDeltas`) on that item's product-group account, and WIP takes
  the opposite of their sum, so the entry balances. Per type the item deltas add up to `Posted`. When every output
  line of one co-product is reversed in a later month, that month's settlement takes the co-product's settled variance
  back on its own group's accounts (also with only two co-products, never on the order's own group); the other
  co-products post only their own changes. A change dated in a settled month makes that month's settlement stale; it
  is settled again before any later month (oldest first).
- **E54 (itemizing does not depend on earlier months).** Whether a co-product order's settlement itemizes depends on
  the order, not on what earlier settlements did: when November had only the primary output and a co-product in
  another group (GRADE-B in GOODS, as in E37) is first output in December, December's settlement records `ItemDeltas`
  and puts GRADE-B's labour efficiency variance on GOODS' account (4154), not on PRODUCTS' 4054.
  A co-product order always records `ItemDeltas`, also in a month with a single output item (November above holds
  only GRADE-A's entries, equal per type to `Posted`); `ItemDeltas` is null only for orders that are not co-product orders.
- **E55 (cents that move between co-products are posted).** When the joint cost is re-shared (one co-product reversed
  and output again, changing the order of the cumulative cent split), item amounts can change while each type's total
  stays the same. The settlement still posts the per-item moves (with `Posted` 0.00 per type and the moves netting to
  zero per type, on the items' group accounts); it is not `production.cost-up-to-date` while any item's settled
  variance differs from its current one.
- **E56 (the web pins of the purchase line).** P21/P57 and SCM61/SCM73 list `chargeReceiptNo` and `chargeReceiptLineNo`
  (optional) after `returnLineNo` on both `purchase.post-invoice` and `purchase.post-standalone-credit-memo` lines, as
  MF192 and E23 give the shared `PurchaseLine` the charge reference.
- **E57 (MF163's dates).** The activation and the receipt are both dated 2 Dec (STD-2027 effective from 1 Dec): an
  activation dated 1 Dec after a receipt dated 2 Dec is rightly `stock.backdated`, so with different dates the race's
  outcome depended on which committed first. On the same day both commit in either order.
- **E58 (COAT tolerance in MF225 and MF229).** An hour posted above the routing's allowance is abnormal at tolerance 0
  and goes to the abnormal-loss account, so MF225's late COAT hour on MO-52 and MF229's January hours would not reach
  COATING as those rows state. The M3b tests run MF225, MF229, the cycle-order `cost.cycle-pending` case and the
  late-cost property with COAT `abnormalTolerancePercent` 50; the rows' figures hold unchanged.
- **E59 (MF212's entry as nets).** C-M2 groups a settlement's offsets per production reference, so MF212's twelve CA
  lines are one valid grouping. What the row fixes is the net per (account, cost object or stock): 1520 MO-50 +6.00,
  MO-51 −30.00, MO-52 +4.80; 1500 SOLVENT 0.00, SPENT +19.20.
- **E60 (the cycle period is a date).** `cost.settle-cycle` and `cost.cycle-settled` carry `period` as a `DateOnly`, the
  month's first day, as `production.settle-variances` and `production.settle-fixed-overhead` do (one contract style).
  Record keys (`cost-cycle/{company}:{key}:{period}`, …), the reads' `?period` and the error args keep the `yyyy-MM` form.
  Note: the date is the contract form; `yyyy-MM` is only a key and display form, so the two are not a second contract.
- **E61 (the worker's period-end send).** Workers have no clock: the costing worker's `SettleCyclesAsync(today)` is called
  by the host on its schedule; for every cycle with activity in an ended, open period (oldest first) that is missing,
  stale, posting, or `fixed` for reason `previous`, it sends `cost.settle-cycle` with a command id derived from company,
  key, period, fingerprint, cursor and the number of settlements of the cycle and month so far, so a redelivery is a
  duplicate. The number is there because the inputs can return to what an earlier settlement had (#1031, as decision 96).
- **E62 (`fixedReason: requested`).** A person's `useFixedValues: true` run on a regular, non-negative system with no
  earlier period left records `fixedReason: requested`. On G-CYC: c = 2.00 for both members, no member line changes,
  MO-51's pool 30.00 goes to 4059 (MO-51).
- **E63 (E15's average case, as MF271).** Reversing an `average` returned output takes the units out of the stream at
  what it holds for them; the difference from the posted value belongs to the order (MF271's ruling): it stays in WIP on
  the order's cost object as its reversal difference and goes to `costDifferenceAccount` at the close, never to 4000
  (*amended by #910, decided by the decision lead, 22 Dec 2026*, MF360). Untracked SPENT: 80 at 160.00 (3 Dec),
  40 × 1.00 in, 100 out (166.67), 60 × 1.50 in, then the reversal (7 Dec) at 123.33: SPENT 1500 0.00, MO-50's WIP
  313.33 (350.00 − 36.67), WIP reconciles with no difference.
- **E64 (`provisionalUnitCost` on the version and the outputs).** `bom.save-version` carries `provisionalUnitCost` on the
  version and on each output; an output's own value wins and the version's is the default. BOM COATING with 2.50 on
  the version: SPENT's fallback value is 2.50 (c 5/2, MO-51's 70.00 to 4059) without the line's own value, 2.00 with it.

Readings of the M4 implementation (#523):

- **E65 (the codes, the difference event, and how a contributor writes rows).** E51's codes are
  `purchase.order-line-item-required` (an `item` line without `itemNo`, on `lines[i].itemNo`),
  `purchase.subcontract-line-reference-required` (a `subcontract` line without `productionOrderNo` or `operationNo`, on
  that field) and `purchase.subcontract-line-item-not-allowed` (a `subcontract` line naming `itemNo` or `locationCode`,
  on that field), each with en and et texts. The invoice or credit memo difference D that the contributor moves into
  WIP (MF142, MF143) is recorded in the order stream as **`production.subcontract-invoiced`** (order, operation,
  receipt and line, document, its posting date, the signed difference, the receipt line's `forUnit`, the movement row),
  next to MF193's two events: the order's movement count and posted pools follow it, and the costing worker settles a
  closed order's month on it at once (MF143). The difference's row is dated by the document, so it is not limited by
  E47 (it may lie before the order's last row; the invoice never waits for production). The movement rows of a
  subcontract receipt, reversal or difference are kind `subcontract`; `production.subcontract-receipt-reversed` also
  carries the receipt's `forUnit`. Contributors may add record versions of their own module (`Contribution.Records`,
  checked as a handler's; never into a kernel category), so Manufacturing's movement and pending rows are written in the
  purchase document's commit. The difference does not move the order's last date (it is dated by the invoice, and a
  later receipt or posting is not backdated by it), and the cost worker applies its row whatever its date.
  The review of PR #526 adds these refusals: `purchase.charge-subcontract-line` (a landed-cost charge naming a
  subcontract receipt line, on `lines[i].chargeReceiptNo`, args `receipt`, `line`: the line moved no stock),
  `purchase.subcontract-unit-price-required` (a subcontract line without a unit price, on `lines[i].unitPrice`, args
  `order`, `operation`) and `purchase.opening-receipt-subcontract-line` (an opening receipt naming a subcontract line, on
  `lines[i].orderLineNo`, arg `lineNo`). On `purchase.change-order` E44's full check also covers a subcontract line
  whose quantity or price changed, and the production order number is compared and stored trimmed.
- **E73 (`useFixedValues` has three states).** On `cost.settle-cycle` it is an optional `boolean` that may be `null`
  (schema type `["boolean", "null"]`): absent or null keeps the current settlement's basis (`false` when there is none),
  which MF265's worker rerun needs; `true` and `false` switch it.
- **E74 (a month's cycle outputs are valued as of its end; decision 60).** A cycle order's co-product outputs from an
  earlier month are valued as of that month's end; later rows never change them. Abnormal loss, close and progress are
  read as of the period end too. In MF229, January's rows on MO-52 posted before December is settled (with the workers
  running, or stopped across the boundary) leave December's COATING at 78.40 and January's at 230.40; a January hour
  above the tolerance (10 h on 6 Jan: 2 h, 60.00 to 4440) and the order's close on 8 Jan leave December's COATING, unit
  costs and fingerprint equal to the run that settles December first.
- **E75 (abnormal loss on a cycle order).** On an order whose only output is a cycle output, hours or consumption above
  the allowance go to `abnormalLossAccount` (4440) once, at the production costing worker, and are not part of the
  order's cost in the system. G-CYC with 2 h REC on MO-51 (allowance 1 h) and REC's `abnormalTolerancePercent` 0 (an
  operation without one is not checked, M2's rule): 4440 +30.00, and the settlement is MF212's.
- **E76 (rows after the period; page splits).** MF226 also holds with later-dated returned outputs and issues in every
  round. A paged settlement values outbound lines by their cumulative position, so the cents do not depend on where the
  pages split (MF264: the 2,500 issues total round(c × 2680) − round(c × 180) = 5028.84).
- **E77 (a revaluation inside the period).** A revaluation of a member stream dated inside the period is counted once in
  K_s; the stream closes at round(c × Q) and its pool holds exactly that (a charge of 18.00 on GR-50 dated 1 Dec gives
  K_SOLVENT 218.00 and c = 62/25, as MF219).
- **E78 (`cogs.adjustments`).** COGS changes that a cycle settlement causes through the workers are listed by MF185's read
  (MF213: COATING, 4010 +1.20, SH-50, `earlierSale` false).
- **E79 (an open history longer than 24 months).** `cost.settle-cycle` for a period with more than 24 open periods of the
  cycle before it is refused `cost.cycle-history-too-long` (field `period`, args `months` 24 and `period`); it never
  settles as if the older periods did not exist. The worker's pass still settles the oldest open period first.
- **E80 (`Rational`).** The exact arithmetic is reduced with a positive denominator; `Round` is half away from zero for
  negatives too; `Parse` reads `n/d` and `n` and round-trips `ToString`; a zero denominator throws
  `DivideByZeroException`; `default` behaves as zero (equal to `Zero`, `0/1`); `Solve` is exact and independent of row
  order, null for a singular system.
  `Rational` stays internal; the Manufacturing tests call it directly through InternalsVisibleTo.

Readings of the M5 rows by the test author (#524), for the orchestrator's review; each is the reading most consistent with
the rest of the spec, and the tests in `tests/NewDay.Modules.Manufacturing.Tests/M5/` pin it:

- **E66 (MF155 reads backward).** "A page of 50 forward rows from its output lot" cannot hold: forward from the output
  lot lists only its uses, not the order's 5,000 inputs. MF155 reads **backward** from the output lot P-1 (output, then
  5,000 consumptions, each with its receipt); the bound and the "no repeats or gaps" check are unchanged.
- **E67 (a consumption from another location releases the line's reservation).** *Material reservations*: "a
  consumption for the order lowers its line's reservation by the quantity consumed", with no condition on the location.
  G-TRACE's MO-6 consumes T-1 5 from SUB-V3 (G-SUB), so its PLANT reservation of 5 falls to 0 and SH-11 (T 4 from
  PLANT) is not refused `stock.reserved`. On main the reservation stays; the trace kit releases it explicitly with
  `production.release-reservation` until this holds.
- **E68 (the edge target).** An edge's target is the production order for consumption and output edges, and the
  document (receipt, shipment, return, stock document) for every other kind; the party (vendor or customer) is a column
  of the row, not its target. Two shipments of one lot to one customer are two rows. A production row's `documentNo`
  is its production order (the edge's target), the same as its `productionOrderNo` (review of PR #533).
- **E69 (subcontract receipts and transfers).** A subcontract `purchase.post-receipt` line moves no stock and makes no
  edge, so the subcontractor (V3) is not a source of TP-1 in MF151. Transfers and bin moves make no edge (as written).
- **E70 (the row's columns).** A row carries `id`, `parentId`, `depth`, `kind`, `documentNo`, `firstDate`, `lastDate`,
  `itemNo`, `lot`, `serial`, `quantity` (net), `partyKind`, `partyId`, `partyName`, `productionOrderNo`, `untracked`,
  `cycle`, `repeat` (MF156) and `reversed` (MF153). A `reversed` row has quantity 0 and is listed only with
  `includeReversed`; its children are not expanded. Each output row of an order is listed under each consumption of
  that order (order-level genealogy), and an untracked component or output is one leaf row per item.
- **E71 (repeat marks across pages).** `repeat` depends on what earlier pages expanded, so the marks must not depend
  on the page size: pages of any size put together equal the trace read in one page. The cursor carries only the
  expanded nodes that can be reached again: a node that came out of (forward) or went into (backward) more than one
  production order, or whose order had more than one tracked counterpart on the side the walk came from (kept as degree
  rows next to the edges; a reversal counts, which only over-counts). Every other node is reached at most once, so
  leaves and single-parent nodes never enter the cursor, and MF155's cursor does not grow with its 5,000 lots. A
  cursor is never longer than 6 KB: a trace whose next cursor would be is refused `trace.cursor-too-large` on
  `maxDepth` (arg `limit`), suggesting a smaller `maxDepth` or a narrower start. The cursor is input. Its first frame
  is the request's start node and direction. The frames alternate node and order with depths 1..k (k ≤ `maxDepth`).
  Each frame names **a node or an order of the caller's company**, not necessarily one on the path: a forged frame may
  name any node or order of that company, which grants nothing, since the caller may trace any of them. The text and
  its inflated body are size-capped. Anything else is refused `trace.cursor-invalid` on `after` (review of PR #533).
- **E72 (refusal fields and reversed dates).** An unknown serial is refused `trace.lot-not-found` on `serial` when the
  request gave a serial. A lot or serial item traced with neither a lot nor a serial is refused `trace.lot-not-found`
  on `lot`. A reversed row's `lastDate` is the date of its last movement, the reversal included.

Readings of the review of PR #533 (the `lot.trace` cursor), by the test author; the tests are
`tests/NewDay.Modules.Manufacturing.Tests/M5/TraceCursorTests.cs` and `tests/NewDay.Host.Tests/LotTraceHostTests.cs`:

- **E81 (a cursor of another company).** The cursor is the caller's input. A cursor taken from company B's trace, or one
  whose frames name B's data, sent in company A's request, is refused **`trace.cursor-invalid`** on `after`, and no B
  row is returned. The same holds the other way round.
- **E82 (a changed cursor).** These cursors are each refused `trace.cursor-invalid` on `after` (400 over REST), never
  read and never a 500:
  - one that does not decode;
  - one that is not of the cursor's shape;
  - one with more frames than `maxDepth`;
  - one whose frames do not alternate node and order with depths 1..k;
  - one whose first frame is not the request's start node and direction;
  - one with a frame that names no node or order of the caller's company (E81). A frame may name any node or order of
    that company, on the path or not: that is no escalation (E71);
  - one that inflates past any real cursor (checked before it is held in memory);
  - one made for other filters.
- **E83 (the slimmer cursor).** The cursor carries only the nodes reachable by more than one path. Repeat marks stay the
  same at every page size (E71). The 5,000 lots of MF155 are each reached once, so its cursor does not grow with them;
  the test allows 2 KB.
- **E84 (a production row's document).** A consumption or output row's `documentNo` is its production order number.
  This replaces E68's "the implementation's choice". `productionOrderNo` is null on every other row.
- **E85 (MF155 over REST).** `GET /queries/lot.trace?…&after=` pages MF155 to the end through `X-Next-After`, with every
  request line under 8 KB (the test allows half of that). A trace whose cursor still cannot fit is refused with the
  typed **`trace.cursor-too-large`**; MF155 must never reach it.

## Errata (test author, #515: costing performance follow-ups from the M2 review)

Numbered after M5's E81–E85. Each is proved by `tests/NewDay.Modules.Manufacturing.Tests/Perf515/`.
- **E86 (the worker's resettle pass is bounded by the command; decision 83).** After a command outside manufacturing the
  production costing worker re-reads `production.fixed-overhead-actual` only for the (rule, month) pairs the command
  touched: the fixed rules whose `expenseAccounts` it posted to, for the months of its posting dates that have a
  settlement. A command that posts to none of them (a payroll journal, a stock receipt and its `cost.adjust`) costs the
  worker at most one explain call per command and no read per settled month: its explain calls, journal entries read and
  state reads are the same with 2 or with 10 settled months in open periods, and it sends nothing. A 4300 posting dated
  20 Nov reruns November's settlement only (F_actual 100.00, A 12.00, excess 228.00 in the test), with reads that do not
  grow with the other settled months. (The worker's reads are counted through the interfaces it is given: committed
  reads, the explain service and the kernel.) A command counts as checked only once its check succeeded *(#879, decided
  by the orchestrator, 22 Dec 2026)*: when the settlement throws, on a conflict for example, the event is delivered
  again and checks the command again. Before, the second delivery did nothing, and the month kept the old amount (MF350).
- **E87 (internal costing rows are not master data).** An order's production cost row (`production-cost`) and the cost
  layer, cost take and cost notice rows are internal rows of the cost workers, not versioned master data:
  `record.restore-version` on any of them is refused `record.not-a-record` (field `record`); their record history shows
  no saved master-data version (every change it lists, if any, carries events); and what one costing batch writes (the
  events and saved versions of its `production.adjust-cost` and `cost.adjust` commands) does not grow with the number of
  earlier batches of the order: on a K order of 40 with planned sharing, the 40th output's batch writes within 512
  characters of what the 10th wrote.
- **E88 (own reservations within one command; replaces the literal reading of "Own consumption"; orchestrator's ruling
  on #515).** A consumption command is checked as a whole:
  its lines are applied in order, each lowering its own component line's reservation by use (the consumed lot's part,
  then the part for no lot, then other lots in ordinal order), and it is accepted iff afterwards reserved ≤ on hand per
  lot (lot reservations) and per item and location (every reservation), I-M8's invariant. Equivalently Σ lines ≤ on
  hand − the others' reservations, where a reservation of another order, or of a component line the command does not
  consume, is another's. A refusal is `stock.reserved` whose first error names `lines[i].quantity` of the first line
  after which the bound is passed. So two lines on two component lines of the same item that together equal the
  order's reservations are accepted with nothing free (refused today), and a line of lot X may use the line's own
  reservation of no lot only as far as lot X is not reserved by others: "available(X) + the line's reservation of X +
  its reservation of no lot" is capped at on hand(X) − others' reservations of X. The literal formula's loophole (a
  no-lot reservation spent on a lot another order reserved, leaving that lot reserved above its on hand) is a bug, not a
  reading: I-M8 holds after every command. Only the reservations of component lines the command consumes are its own; a
  component line of the same order that it does not consume counts as another's. Of the errors, only the first
  `stock.reserved` is pinned (to the first line past the bound); later lines may be named too.
- **E89 (`production.wip-reconciliation` reads the ledger by the page).** A page of n orders reads at most
  4 × (n + 1) + 20 journal entries (with balance-projection and read-model rows counted alike), and no more when
  thousands of WIP lines of orders off the page, or without a production reference, are added. Its rows do not change:
  ledger WIP = Σ of the order's 1520 lines with its production reference, difference = ledger WIP − (charged −
  attributed), 0.00 on M2's histories (G-K, G-MO1, G-V, TABLE orders with output) and exactly the amount on an order that
  a test module posted WIP lines to with its reference.
- **E90 (the reconciliation's cap is per order; amends PW56, see PW-E30).** With E89 the reconciliation reads each
  order on the page by its production reference (the WIP account explained filtered by the order's reference), never the
  whole account. `ProductionReadOptions.MaxLedgerPages` caps that per-order read: an order whose referenced WIP entries
  exceed MaxLedgerPages × 1,000 is refused `production.wip-reconciliation-too-large` with args `order` and `account`
  (1520), its en/et texts naming the order (*Production order {order} has more entries on WIP account {account} than the
  reconciliation reads.* / *Tootmistellimusel {order} on lõpetamata toodangu kontol {account} rohkem kandeid, kui võrdlus
  loeb.*) and a next step in both languages. WIP lines without a production reference are never read by it: a company
  with no orders and thousands of them is not refused, lists no rows (none with `differenceOnly`), and a page stays within
  E89's bound. Unreferenced WIP has no row or total in the reconciliation (it only leaves every order's difference
  unchanged); showing it is a follow-up, not part of #515.

- **E91 (a cost row saved before #515 keeps working; #515 review).** A database written before E87, where an order's
  `manufacturing.production-cost` row is a versioned record (one version per batch, with `production.cost-applied`
  events), upgrades without loss: after the upgrade the cost workers (started fresh, so they see the whole log again)
  take the old row as the order's baseline, and further batches commit; replaying the events gives exactly the stored
  state (streams and versions), rebuilding the projections changes no stored state, a batch after the rebuild still
  commits, and the ledger (by account, cost object and stock reference) equals a run of the same commands on the current
  code from the start. In memory, replay equals state after the 40 batches of E87's K order.
- **E92 (E87 for a serial order).** On an order of 40 serial units, each with its own operation time charged for the
  unit and then its output, what the 40th unit's batches write (the events and saved versions of their
  `production.adjust-cost` and `cost.adjust` commands) is within 512 characters of what the 10th unit's wrote, although
  every earlier unit keeps its own pool; and replay equals state afterwards.
- **E93 (E86 with commits delivered out of entry order).** The production cost worker may receive the events of two
  posting commands in an order other than their entry sequence (A posted before B, B's events handed over first). Both
  months they touched are resettled (each to its own overhead from its own month's expense), and each command still
  costs one bounded read: at most 2 explain calls and 1 + 2 entries per command (its own entries and the month it
  touched), not a rescan from the earliest sequence seen.
- **E94 (the cost-object filter on PostgreSQL).** `BalanceTarget.CostObject` and `EntryQuery.CostObject` give on
  PostgreSQL the in-memory kernel's amount, entry count and pages (with `After`); a reference of another kind with the
  same id matches nothing; migration 14 (the index `journal_line_cost_object`) can run again without change; and on a
  WIP account of 20,000 lines the planner reads a cost object through that index.

## Amendment: month-end settlement and the WIP row (#597, #596)

Orchestrator, 8 Dec 2026. Two gaps the D3 demo data found (#583, erratum DME25 of `demo-data.md`). Decisions 91 and 92.
Numbered after E94 and MF279.

### A1. The period-end variance pass (#597)

**The gap.** *Variances* says the worker settles a standard order's variances "once the period's last day has passed".
The worker reacts only to events, and nothing happens when a month ends, so today it settles only at the order's
close. A standard order still released at a month end, with standard output in that month, therefore keeps
`production.variance-unsettled` on every month close until it closes.

**The decision** (decision 91). The behaviour stays as *Variances* specifies: released orders are settled per period,
and the blocker applies to released and closed orders alike. What was missing is the trigger, which is added here.
Narrowing the blocker to closed orders and carrying the delivered units' variances in WIP at month end was rejected:
units in stock are at standard, so their variances are no longer the cost of unfinished work. WIP would then exceed
the unfinished share (against the WIP invariant and MF90), and the month's P&L would miss variances that arose in it
(IAS 2.21: variances belong to the period; *Accounting policy*).

**The pass.** Workers have no clock (E61), so the host calls the pass on its schedule:
- **`ProductionCostingWorker.SettleEndedPeriodsAsync(DateOnly today, CancellationToken)`** (public) returns
  `IReadOnlyList<ProductionCostBatchAttempt>`, one per command sent, in order. It covers every company the worker has
  handled an event of. An internal overload takes the host's `DateTimeOffset now` and more companies, and works out
  each company's today in its time zone (`CompanyTime`), as `CostingWorker.SettleCyclesAsync` does.
- **Which orders.** Per company, the orders listed in the pending index `production-variance-pending`, in ordinal
  order no. order. The pass reads the index's rows (a settled order's row stays, marked not pending) and the cost
  state and settlements of the pending ones only: O(index rows) small reads plus O(pending orders) state reads, never
  the orders without a standard output (MF293).
- **Which months.** Per order, every month m whose last day is before `today` and which is unsettled
  (`ProductionVariances.Unsettled`), oldest first. Released and closed orders alike; a cancelled order has no output.
- **Only when caught up.** The order must not be pending for m: `production.cost-pending` would not list it for a
  period ending on m's end (the same rule, `ProductionCloseBlockers.Pending`, so the two cannot drift). Otherwise the
  pass sends nothing for that order. `production.cost-pending` already blocks that month's
  close, and the next pass tries again.
- **What it sends.** `production.settle-variances` (`orderNo`, `period` m) as `manufacturing.costing`, with the id
  `ProductionCostingWorker.VarianceCommandId(tenant, company, order, m, fingerprint)`. This is the id the close path
  uses, so a pass after the close's settlement (or a second pass) is a duplicate or finds nothing to send. On anything
  but a commit it stops for that order and goes on with the next order: a duplicate, `production.cost-up-to-date`,
  `period.not-open` or a refusal. A refusal is returned with its error.
- **One order does not hold the others** (#879, decided by the orchestrator, 22 Dec 2026). When costing or settling an
  order throws, the pass goes on with the next order, overhead rule and company, as it does after a refusal, and throws
  what failed at its end, naming each order; the host logs it with the settlements that were sent. Only a database that
  cannot be reached ends the pass at once. A command or a lock that timed out is that order's own failure; as the
  database's client marks it transient just like a lost connection, the worker then asks the database for nothing, and
  goes on while it answers (MF349). The same holds for an event that reaches several orders: the settlement of a rule's
  fixed overhead or of a cycle, an item's cost that changed, a period opened again (MF345, MF346).
- **Stale months are settled again.** A change dated in an ended month (a late notice, a backdated row) changes that
  month's fingerprint and the order goes back on the index (MF117's rule), so the next pass settles the month again.
  As before, the new settlement posts only the difference. Because the pass settles as soon as a month has ended, a
  late cost dated in it (an invoice price difference forwarded after the month end) makes a second settlement of
  the same month, with a second `CA` entry dated the same month end. This is by design and nets out (MF283).
- **The host.** `ProductionCostingService` runs the pass at startup and then every
  **`ProductionCosting:PeriodEndPassInterval`** (a `TimeSpan`; default 15 minutes; zero: no pass at all, also not at startup), while it holds
  its lease. Like every setting for how long a background service waits between its passes or polls, this interval is at most
  one day, and a pass that zero turns off waits at least 100 ms; with any other value the server does not start, and the
  failure names the setting (#951, MF373 with its one exception; the page `Host.md` of the system documentation lists all
  settings).
  It runs the pass for every tenant it serves (as `CostingService`'s cycle pass, `TenancyGuard`) and every
  company with a `production-variance-pending` entry, read from the store so that a restart forgets none. A failed
  pass is logged, and the next tick tries again; the ids are derived. That covers an order whose costing failed after
  its month's fixed overhead was settled (#601, *The orders that were left*).
- **Replaceable** (#549). The pass only decides when the command is sent. Anyone with scope `cost.adjust` (a person,
  an agent, an outside app) can send `production.settle-variances` for an ended month first, and the pass then finds
  that month settled. With the interval at zero, the timing is entirely theirs; the interval is per host, not per tenant or company, which is enough because the command stays open to anyone.
- **Unchanged.** The settlement's handler, its amounts, its date (the month's last day), the close's immediate
  settlement and the blocker are unchanged. So MF87, MF96 and MF116 post exactly what they post today; only who sends
  the settlements of a released order changes.

**D3 demo data.** This amendment does not change the demo engine. On `memory` and `local` the engine runs the
workers itself and calls no pass until #602, so D3's numbers there do not change. Over **`api`** the server's own
`ProductionCostingService` runs the pass on the real clock (`TimeProvider.System`, DD27), so every demo month before
the real date counts as ended: it settles released orders' months during the run and settles them again as later
demo postings dated in them arrive. The amounts per month end are the same; the `CA` entries are more and their
numbering follows the server's timing, as with the cycle pass (E61) and the server's batch boundaries today (2.5). #602
checks the `api` ledger fingerprint against this (or runs the `api` target with the interval at zero). #602 makes the engine's costing pass call
`SettleEndedPeriodsAsync` and retires DME25. *(Amended by #602:* the close path still settles a closed order's
months at its close; the first pass after a month end settles only what no close did, the orders still released.
In `@1` every order closes on the working day after its output, before that day's pass, so D3's settlements, their
`CA` numbers and the stage that posts them do not change; `demo-data.md` 4b.8, DME35.)

**Not here.** The first `production.settle-fixed-overhead` of a month is not sent by the worker either. That gap is #601 (*Amendment: the first fixed overhead settlement in the period-end pass*).

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF280 | G-MO1, MO-1 still released, the workers caught up | `SettleEndedPeriodsAsync(2026-11-30)`; `period.close` November; `SettleEndedPeriodsAsync(2026-12-01)`; `period.close` November | The first pass sends nothing (November has not ended). The close is refused `production.variance-unsettled` (MO-1, `period` 2026-11; MF115). The second pass sends one `production.settle-variances` MO-1 2026-11 as `manufacturing.costing` with the id `VarianceCommandId(tenant, company, "MO-1", 2026-11-01, f)`, f being MO-1's fingerprint up to November (`ProductionVariances.Fingerprint`; equal to the id the close path would send for November); it commits MF87's entry dated 30 Nov. MO-1 is still *Released*, `production.wip` shows its WIP 0.00, and the close commits |
| MF281 | MF280 | `SettleEndedPeriodsAsync(2026-12-01)` again; then 3 Dec time 1 h on MO-1 op 20 (MF116), the workers; `SettleEndedPeriodsAsync(2026-12-05)`; `SettleEndedPeriodsAsync(2027-01-01)` | The repeated pass sends nothing, and the ledger holds one MF87 entry. The 5 Dec pass sends nothing (December has not ended). The 1 Jan pass settles December: 4054 +30.00, 4053 +2.00, 1520 −32.00 (MO-1), dated 31 Dec (as MF116) |
| MF282 | G-MO1, the workers caught up; then, with the production costing worker stopped, a time posting of 1 h on MO-1 op 20 dated 30 Nov | `SettleEndedPeriodsAsync(2026-12-01)`; `period.close` November; the worker runs; `SettleEndedPeriodsAsync(2026-12-01)` | The first pass sends nothing for MO-1: its stream has an unprocessed row dated on or before 30 Nov. The close is refused with `production.cost-pending` (MO-1) among its blockers (`production.variance-unsettled` is reported too). After the worker the pass settles November in one entry dated 30 Nov: 4051 +8.00, 4052 +2.00, 4053 +13.00, 4054 +60.00, 4056 +25.00, 4057 +10.63, 1520 −118.63 (MO-1). These are MF87's lines with the extra hour added, as MF116 values it: efficiency 1 h × 30.00, rate 1 h × 2.00. `period.close` November then commits |
| MF283 | MF280 up to and including its second pass (November settled by the pass, **not closed**); late-cost rule 2 from 1 Nov | On 2 Dec, PI-2 dated 20 Nov matching GR-2 line 1 at 8.50 (D 5.00); the workers; `period.close` November; `SettleEndedPeriodsAsync(2026-12-02)`; `period.close` November | Provisional share (I5, as MF138's test): R/PLANT holds 15 ≥ 10, so the invoice posts 1500 +5.00 (R, PLANT) against the receipt's GRNI and the vendor, dated 20 Nov; 4020's balance is unchanged (erratum E95). The worker revalues L-R1 by 5.00; MO-1's take round(5.00 × 5 / 10) = 2.50: 1520 +2.50 (MO-1), 1500 −2.50, dated 20 Nov. November's fingerprint changes and MO-1 is back on `production-variance-pending`. The close is refused `production.variance-unsettled` (MO-1, 2026-11). The pass settles November again and posts only the difference: 4052 +2.50, 1520 −2.50 (MO-1), dated 30 Nov. MO-1 leaves the index, and the close commits |
| MF284 | G-V with **MS** (MF96); MO-10 released until step 17 | Run the pass on the first day of each month, after the steps dated before it (`2026-12-01`, `2027-01-01`, `2027-02-01`), and close each ended month after its pass | Each pass posts MF96's settlement for the month that ended, dated its last day: 30 Nov SN-1 −300.00; 31 Dec SN-1 +120.00, SN-2 −130.00; 31 Jan SN-1 +120.00, SN-2 +120.00, SN-3 −59.99, SN-4 +40.00. Each close then commits. After each settlement MO-10's WIP is the unfinished share (MF90). Step 17's close settles February at once, as before, and the end state equals MF96's |
| MF285 | MF280; MO-1 closed on 2 Dec and the workers caught up (the close's settlement runs at once for every month it leaves unsettled) | `SettleEndedPeriodsAsync(2027-01-01)` | Sends nothing: every month is settled. The close path's December attempt has the id `VarianceCommandId(tenant, company, "MO-1", 2026-12-01, ProductionVariances.Fingerprint(MO-1's cost state, 2026-12-01))`, the id the pass would send for that month and fingerprint |
| MF286 | PostgreSQL host; the company's time zone Europe/Tallinn (UTC+2 in winter); G-MO1 with MO-1 released and the workers caught up; the host's `TimeProvider` at 2026-11-30T21:30Z (23:30 on 30 Nov in Tallinn), then at 2026-11-30T22:30Z (00:30 on 1 Dec) | `ProductionCostingService` runs its pass at each time | At 21:30Z nothing is sent. At 22:30Z November is settled as MF87. With `ProductionCosting:PeriodEndPassInterval` = 0, nothing is sent at either time. After a restart of the host the pass still finds the company (it is read from `production-variance-pending`, not from memory) |
| MF373 | One setting for how long a background service waits between its passes or polls is more than a day (60 is 60 days), negative or no time at all or, for a pass that zero turns off, more than zero and less than 100 ms; or every one of them is zero; or every one is a day | The host starts | With one wrong setting it does not start, and the failure names the setting and its value. With zeros and with days it starts. The one exception is `CountryPacks:CheckInterval`: a negative value or no time at all is logged, the default applies and the host starts (#951) |
| MF287 | Any standard history, with the pass run after each step for that step's day (a property) | The workers caught up, after each pass | No ended month of any order is unsettled; `period.close` of every ended open month reports no `production.variance-unsettled`; MF90 holds at every settled month end; and the sum of the variance entries equals what the close path alone would post |

### A2. The WIP row from the release (#596)

*Amends `production-web.md`* (its *Read models* bullet on `production.wip`, "An order whose cost stream does not
exist yet … is not listed", and the WIP row of its gap table): replaced by the rule below.

**The gap.** `production.wip` (and `production.wip-reconciliation`, over the same index) lists an order only once
its production cost stream exists. The stream is created by the first `production.adjust-cost`. So the list cannot
show `costPending` for a freshly released order, or for one whose first postings have not yet been applied, which is
exactly when `costPending` is true. Whether an order is listed also depends on the worker's timing.

**The decision** (decision 92). The WIP entry of an order is indexed **from its release on**:
- An order is listed in `production.wip` once it has been released: released orders in the default list, and closed
  orders plus cancelled orders that were released under `closed=true`. A draft is never listed, and an order
  cancelled while it was a draft is never listed.
- An order without a cost stream yet shows charged 0.00, attributed 0.00 and WIP 0.00. `costPending` is computed as
  today (true while a movement row after the stream's position exists, or a notice is unapplied). After a release it
  is true until the worker has applied the release row.
- `production.wip-reconciliation` lists the same orders. An order without a cost stream shows charged 0.00,
  attributed 0.00, its ledger WIP read by its production reference as for any order, and difference = ledger WIP.
  A difference while the order is pending is expected; with the workers caught up MF110 holds.
- `production.wip?orderNo=` answers the order's row on the same rule.
- The WIP entry row records that the order was released (a flag set by `ProductionOrderReleased`), so a cancelled
  order that was released is told apart from one cancelled as a draft; its status alone does not say. *(Erratum E96:
  the row stores only `CancelledAfterRelease`, set when an order is cancelled while released; a released or closed
  order is listed by its status. Rows written before #596 then rebuild to the same values, which E91's
  rebuild-equals-state test requires, except an order cancelled while released, whose mark a rebuild sets: a
  one-time difference, accepted.)*
- Paging stays O(page) (MF181). **No migration:** an entry is listed when it carries the released flag **or** has a
  cost stream; every order released before this change whose release row the worker has applied has a cost stream,
  so it is listed both before and after it.

**Tests that change.** Tests that assume the WIP index is built only once the cost stream exists: PW50a's setup in
`tests/NewDay.Modules.Manufacturing.Tests/ProductionWeb/WipTests.cs` stays valid (the worker runs there) but no longer
needs it; any assertion in `M2/ReadModelTests.cs` or the web tests that a released order without a cost stream is
absent from `production.wip` is replaced by MF289. The demo data's `api` quiescence ("`production.wip` has no row
with `costPending`") now also waits for freshly released orders, which is what it means.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF288 | MO-1 T 10 created (draft) | `production.wip`; `?closed=true`; `?orderNo=MO-1` | MO-1 is not listed by any of them |
| MF289 | MF288; MO-1 released 2 Nov with the production costing worker stopped | `production.wip`; `?orderNo=MO-1`; then the worker runs and the list is read again | MO-1 *Released*: charged 0.00, attributed 0.00, WIP 0.00, `costPending` true, in the list and for `orderNo`. After the worker: the same with `costPending` false |
| MF290 | G-STOCK; MO-1 T 10 released 2 Nov with **both** costing workers stopped; MP-1 (3 Nov consumption, G-MO1; MF57's entry) posted | `production.wip`; `production.wip-reconciliation?orderNo=MO-1`; then both workers run and both are read again | Before: MO-1 `costPending` true, charged 0.00, attributed 0.00, WIP 0.00; the reconciliation shows ledger WIP 237.83 (MF57: 226.50 + 11.33), charged 0.00, attributed 0.00, difference 237.83. After both workers (MF58's CA-1 1520 −2.50): `production.wip` charged 235.33, attributed 0.00, WIP 235.33, `costPending` false; the reconciliation ledger WIP 235.33, difference 0.00 |
| MF291 | MO-7 T created and released with the production costing worker stopped, then cancelled with reason "duplicate" before any posting; MO-8 T created and cancelled while a draft | `production.wip`; `?closed=true` | Neither order is in the default list. With `closed=true`, MO-7 is listed *Cancelled* with WIP 0.00, also before the worker runs, then with `costPending` true (its release row is unapplied; as PW50a, where the worker has run); MO-8 is never listed |
| MF292 | Any history (a property) | `production.wip` with and without `closed=true`, with the workers stopped at any point and after they catch up | The orders listed are exactly the orders ever released, whether or not the workers have run. With the workers caught up, no row has `costPending`, and MF176 and MF110 hold |
| MF293 | 10,000 standard orders with output, every month settled; one released order with an unsettled ended month | `SettleEndedPeriodsAsync` | One command sent; cost state and settlements read for the pending order only |

## Amendment: late costs on closed orders (#598)

Orchestrator, 8 Dec 2026. Two gaps the D3 demo data found (#583): `demo-data.md` 4b.2, "Re-settling a closed order's
variances" (avoided there by decision 34 of `demo-data.md`), and the worker's catch-up on replay (avoided by the demo
engine's `DemoCostingPass.StaleProductionEventsAsync`). Decisions 93 and 94. Numbered after
MF293; no erratum number is used (E95 and E96 are taken by #607).

### B1. A closed order is settled again at once (#598)

**The gap.** Decision 17 lets costs reach an order after its close, and *Variances* makes them change the closed
order's fingerprint and put it back on `production-variance-pending` (MF117). Only one case is then settled: a
subcontract invoice on a closed order makes the worker send that month's settlement at once (MF143). Every other late
cost (a part-C notice from a revalued component take, a forwarded price difference under late-cost rule 2, a fixed
overhead reduction, a cycle settlement's notice) leaves the closed order listed by `production.variance-unsettled`.
Until #597 someone had to send `production.settle-variances` by hand; with #597's period-end pass it waits for the
month's end and the next pass, while the order is closed and nothing else will change it.

**The decision** (decision 93). A closed standard order is settled **at once** whenever a cost reaches it, as its close
and MF143 already do. The trigger is not the source of the cost but the order's own cost stream:
- **When.** Whenever the worker has run its batch loop for an order, in any `HandleAsync` call that runs it, and
  whether or not that loop committed anything, it checks the order. This includes the call for the order's own
  `production.cost-applied`, which every committed `production.adjust-cost` emits, whoever sent it (the worker, a
  second worker, a person or an agent). If the order is **closed** in the state the worker then reads, has a standard
  output, and is **caught up** (`ProductionCloseBlockers.Pending` lists nothing for it: no unprocessed row and no
  unapplied notice, the same rule as A1), the worker sends `production.settle-variances` for every month the order is
  unsettled for (`ProductionVariances.Unsettled`), oldest first, up to the month of its newest processed input. The
  check runs after the loop has ended, so a run of notices is settled once, not once per batch. A redelivered event
  after a crash between the batch and the settlement therefore still settles. When nothing is unsettled, the check
  is one read and sends nothing.
- **After a period event.** On `period.opened`, `period.soft-closed` and `period.reopened` the worker already retries
  the cost batches of every pending order. It now also runs the check above for every closed order listed as pending
  on `production-variance-pending`, so a settlement refused `period.not-open` is retried as soon as the period allows
  it.
- **Ids.** The same as the close path and the period-end pass: `VarianceCommandId(tenant, company, order, month,
  fingerprint)`. A redelivered event, a second worker, a pass or a person who settled first all end as a duplicate,
  `production.cost-up-to-date`, or find nothing unsettled and send nothing; none posts twice.
- **What it posts.** Unchanged: the handler, its cumulative amounts and its date (the month's last day) are those of
  *Variances*. A month that has not ended yet is settled at once, as the close settles its own month (MF143's
  December). If the cost is dated in an earlier month that is still open, that month is settled again and posts only
  the difference; later months whose fingerprints did not change need nothing.
- **Outcomes.** As in A1: on anything but a commit the worker stops for that order. A duplicate ends as `Duplicate`
  and `production.cost-up-to-date` (a person settled the same fingerprint with their own id between the worker's read
  and its send) as `UpToDate`, both without an error. A period refusal (`period.not-open`, `period.soft-closed`, `period.closed`; outcome `PeriodNotOpen`) and any
  other refusal (`Refused`) are returned with their error. Every later wake-up of the order checks it again, so the
  same id may be refused more than once until the period allows it. The order then stays on `production-variance-pending`, `production.variance-unsettled` keeps blocking the
  month's close, and the next period event, the period-end pass (A1) or a person settles it later.
- **No closed month.** A cost is marked in the month of its cost date, and a later cost dated in a closed period cannot
  exist (*Variances*; a part-C notice is dated on or after the date of the cost that caused it, which is posted in an
  open period). So a settlement this rule sends is never for a closed month.
- **Only closed standard orders.** A released order waits for the period-end pass (A1, decision 91): its later output
  may still change the month's variances. An order with no standard output (actual cost, FIFO, average or specific)
  has no variances and is never on the index; the worker sends nothing for it. A reopened order is released again,
  so a cost reaching it waits for its next close or the pass.
- **MF143's rule is absorbed.** The subcontract invoice no longer needs its own case: its difference reaches the order
  through `production.adjust-cost` like any other cost. MF143's numbers do not change.
- **Not switchable** (#549). Unlike A1's interval, this settlement cannot be turned off, as the close's own settlement
  cannot. `production.settle-variances` stays open to anyone with scope `cost.adjust`, so an outside app can settle
  first, and the worker then finds nothing to send.
- **The record.** `production-web.md`'s `variancesUnsettledFrom` is amended (in place, marked) so that a closed order
  offers *Settle variances* for any unsettled period, not only for ended ones and its close month (MF297's state).

**MF117 is amended** (in place, marked): the late difference into closed MO-1 no longer blocks December's close. The
worker settles December as soon as it has applied the notice. The entry, its amount and its date are unchanged; only
the sender and the moment change.

**Tests that change.** `LateCostRuleTests.MF117_a_late_difference_into_a_closed_order_blocks_the_next_close_until_its_settlement`
(`tests/NewDay.Modules.Manufacturing.Tests/M3/`) asserts the refusal and settles by hand; it is rewritten for the
amended MF117. MF143's test (`M4/SubcontractCostTests.cs`) keeps passing unchanged.

**D3 demo data.** No change. Decision 34 of `demo-data.md` keeps late costs away from closed orders (DD112), so no D3
order is ever settled by this rule, on any target. `demo-data.md` 4b.2's row "Re-settling a closed order's variances"
now names this fix; its workaround (components at their order price) stays, because DD112 checks it.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF294 | MF117's givens: G-MO1, November settled (MF87), MO-1 closed 30 Nov; late-cost rule 2 from 1 Nov | 5 Dec PI-2 matching GR-2 line 1 at 8.50 (D 5.00); the workers; `period.close` November; `period.close` December | As MF117 up to the notice (read with erratum E95 of #607: under rule 2 the invoice posts 1500 +5.00 against GRNI and the vendor, nothing to 4020); then 1520 +2.50 (MO-1), 1500 −2.50, dated 5 Dec. After applying the notice the production costing worker sends `production.settle-variances` MO-1 2026-12 as `manufacturing.costing` with the id `VarianceCommandId(tenant, company, "MO-1", 2026-12-01, f)`, f being MO-1's fingerprint up to December; it commits 4052 +2.50, 1520 −2.50 (MO-1), dated 31 Dec. MO-1 is not pending on `production-variance-pending`, its WIP is 0.00, and both closes commit with no `production.variance-unsettled`. Simulating `production.settle-variances` MO-1 2026-12 after the worker's settlement and before the closes is `production.cost-up-to-date`, nothing written |
| MF295 | MF294 | The worker handles the notice's `cost.applied` and the order's `production.cost-applied` again (redelivery); a second worker handles them too; `SettleEndedPeriodsAsync(2027-01-01)` | Every settlement attempt ends as `Duplicate` or `UpToDate`, or no command is sent; no attempt carries an error. The ledger holds one 4052 +2.50 entry, and every cent equals MF294's |
| MF296 | G-MO1, November settled (MF87), MO-1 closed 30 Nov, the workers caught up; late-cost rule 2 from 1 Nov; November and December open | With the production costing worker stopped: 5 Dec PI-2 dated 20 Nov as MF283 (D 5.00, MO-1's take 2.50 dated 20 Nov); then 7 Dec PI-3 from V4 with a landed-cost charge 2.00 on GR-2 line 1: R/PLANT holds 15 ≥ 10, so the provisional share is all of it into R/PLANT's stream (rule 2, E95: 4020's balance is unchanged once the inventory worker has run), dated 7 Dec; the inventory worker's take for MO-1, round(2.00 × 5 / 10) = 1.00: 1520 +1.00 (MO-1), 1500 −1.00, dated 7 Dec; then the production worker runs | The worker applies both notices, oldest first, and then settles once per month, oldest first: November again, posting only the difference 4052 +2.50, 1520 −2.50 (MO-1), dated 30 Nov; then December, 4052 +1.00, 1520 −1.00 (MO-1), dated 31 Dec. No settlement is sent between the two notice runs. MO-1's WIP 0.00; November and December close without `production.variance-unsettled` |
| MF297 | MF294's givens up to and including MO-1's close and its November settlement; then **both** costing workers stopped; 5 Dec PI-2 as MF294; then November closed and December soft-closed allowing only `cost.adjust` and `production.adjust-cost` | The workers run; then `period.reopen` December | The inventory worker's and the production worker's batches commit as in MF294 (1520 +2.50 (MO-1) dated 5 Dec). Every attempt of the worker's December settlement (one per wake-up of MO-1, all with the same id) is refused `period.soft-closed` (outcome `PeriodNotOpen`) and returned with the error; nothing else is written. MO-1 stays pending and `production.variance-unsettled` lists it for December, and the record's `variancesUnsettledFrom` is 2026-12-01. On `period.reopened` the worker settles December as MF294, with the same id |
| MF298 | MF294's givens, but MO-1 reopened on 3 Dec (`production.reopen-order`, reason "rework") | 5 Dec PI-2 as MF294; the workers; then `production.close-order` MO-1 on 6 Dec | After the workers MO-1 is *Released* with 1520 +2.50 (MO-1) and **no** settlement is sent; it is on `production-variance-pending`. The close on 6 Dec settles December at once (*Variances*): 4052 +2.50, 1520 −2.50 (MO-1), dated 31 Dec, with the same id the rule above would have used for that fingerprint |
| MF299 | MF103 (MO-2, actual cost, closed 6 Nov); then a late part-C notice reaches MO-2 (any later cost of a take it consumed) | The workers | The worker applies the notice to MO-2 and its outputs as section 8 says, and sends no `production.settle-variances`. MO-2 is never on `production-variance-pending` |
| MF300 | Any history of standard orders with late costs reaching closed orders (a property; notices, credit memos, fixed overhead reductions and cycle notices, in any order, every period open) | The workers caught up, with **no** period-end pass run | No closed order is unsettled for any month; `production.variance-unsettled` lists no closed order; every closed order's WIP is 0.00; and the sum of its variance entries equals what one settlement per month, run after all its costs, would post |
| MF301 | MF294's state after the inventory worker, before the production worker (MO-1 closed, the notice n unapplied) | Simulate the plan [`production.adjust-cost` MO-1 `sources` {n, n}; `production.settle-variances` MO-1 2026-12] | The simulation returns `production.cost-applied` with no entry (the standard output is not revalued) and the settlement's `CA` 4052 +2.50, 1520 −2.50 (MO-1), dated 31 Dec, with the number preview; the second step reads the first's state. Nothing is written: MO-1's cost position, notice inbox and fingerprint are unchanged, `production.cost-pending` still lists it, and it is not pending on `production-variance-pending` |
| MF302 | MF301's state | A person sends `production.adjust-cost` MO-1 `sources` {n, n} (the unapplied notice); the production worker handles the resulting `production.cost-applied` | The person's command applies the notice. The worker's loop finds nothing pending and commits nothing, then settles December as MF294 (4052 +2.50, 1520 −2.50 (MO-1), 31 Dec) |
| MF303 | MF301's state | The worker commits the notice run and stops before the settlement (a crash); on restart it handles the notice's `cost.applied` and MO-1's `production.cost-applied` again | The notice run is a duplicate; December is settled once, as MF294. The ledger equals MF294's |

### B2. The worker costs everything pending when an event wakes it (#598)

**The gap as found.** Handed an event of an order (also an old one, redelivered or replayed by a resumed demo run),
the production costing worker costs every row and notice pending on the order **as of its read**, not only up to the
version the event names. A resumed D3 run therefore costs a later stage's postings in the pass that replays an earlier
stage, and the demo engine skips such events (`StaleProductionEventsAsync`).

**The decision** (decision 94): **this is by design and stays.** The worker is a catch-up loop over the committed
state, as the inventory costing worker is (COST33, COST37): which event wakes it decides only when it runs, never what
it posts. The amounts per unit and per order are identical to the cent however the workers batch (MF94, MF268); the
ids are derived from the batch's bounds, so a second worker or a redelivery is a duplicate or stale. What depends on
timing is the batching, the `CA` numbering, and (only where a period was soft-closed in between) the entries' dates
under costing's date rule. Bounding the worker to the waking event's version would add a second batching rule and
make the worker's output depend on the order of deliveries, for no difference in any balance.

The demo engine's skip stays: its ledger fingerprint pins the `CA` numbering of a run that is resumed (DD27), which is
the engine's concern, not the worker's. No scenario changes; MF94 and MF268 already prove it. MF304 pins the case.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF304 | G-MO1 with MO-1's release row applied and then the production costing worker stopped, the inventory costing worker caught up before MP-1 and stopped after it (so R's consumption is not yet costed and sends no notice); MP-1 (3 Nov consumption) and MP-2 (4 Nov time) posted | The worker handles MP-1's `production.posted` event only | The worker sends two batches, one per date: the rows of 3 Nov, then the rows of 4 Nov, with their derived ids (`BatchCommandId`). Handling MP-2's event afterwards sends no command. The cents equal those of handling each event as it was committed |

## Amendment: the first fixed overhead settlement in the period-end pass (#601)

Orchestrator, 8 Dec 2026. Found while designing #597. Decisions 95 and 96. Numbered after MF304 (#598, PR #611, on
which this amendment builds for its outcome rules); no erratum number is used.

**The gap.** *Fixed overhead at normal capacity* says the worker sends `production.settle-fixed-overhead` after the
month's last day, and again when the hours or F_actual change. The worker only settles again the months that already
have a settlement, and only when a posting on the rule's expense accounts or a period event touches them (decision
83, `ResettleTouchedAsync`). Nothing sends the **first** settlement of a month, and nothing sends a new one when only
the **hours** change, so a company with a `fixed` rule has its month closes blocked by `production.overhead-unsettled`
until a person or an agent sends it.

**The decision** (decision 95). The period-end pass of A1 (`SettleEndedPeriodsAsync`) also sends the fixed overhead
settlements, **before** the variance settlements of the same company:
- **Which.** Per company, every (rule, month) that `production.overhead-unsettled` would list for a period ending on
  the month's end (`FixedOverhead.Unsettled`: a `fixed` rule version for the month, hours in it, and **no settlement or
  one on other hours**), for every month whose last day is before `today` and after the company's last closed period,
  oldest month first, then rule code in ordinal order. This covers the first settlement and a settlement again on
  changed hours (MF244); a changed F_actual alone stays decision 83's. The pass finds the candidates from the
  fixed-overhead hours rows (`FixedOverheadHoursDirectory`), which grow with rules × months; that read is one
  directory plus one row per (rule, month) per pass.
- **F_actual.** Read from `production.fixed-overhead-actual` for the rule and month at the time of the pass, as decision
  83's re-settlement reads it (`ProductionReads.ActualAsync` over the worker's `Explain`). A worker without an
  `Explain` service sends no fixed overhead settlement; the host always sets it.
  - **F_actual 0** (nothing posted yet) is sent as it is: the settlement takes back everything above 0, from the
    orders and, through their outputs, from stock and COGS. A later posting dated in the month makes decision 83
    settle again and return it. The month's figures are right once its postings are in, which is what its close
    checks.
  - **F_actual below 0** (a reversal larger than the month's costs) is sent too; the handler refuses it
    (`production.fixed-overhead-actual-invalid`), the attempt is returned with that error on every pass, and the month
    stays blocked until a posting or a person's settlement fixes it.
- **What it sends.** `production.settle-fixed-overhead` (`ruleCode`, `period`, `actualFixedOverhead`) as
  `manufacturing.costing`, with the id `ProductionCostingWorker.SettlementCommandId(tenant, company, rule, month,
  hours, actual, count)` (decision 96). Decision 83's path uses the same id for the same inputs.
- **Outcomes** (as #598's B1). A duplicate (`Duplicate`) or `production.cost-up-to-date` (`UpToDate`) ends without an
  error. A period refusal (`period.not-open`, `period.soft-closed`, `period.closed`: `PeriodNotOpen`) or any other
  refusal (`Refused`) is returned with its error. The pass then goes on with the next (rule, month); the next pass
  tries again.
- **Then the orders.** A settlement that commits with an excess, or with a different excess, writes `overhead-reduction`
  rows on the orders that absorbed it. Right after it the pass runs the cost batches of those orders (the rule's hours
  row lists them, as the worker's `production.fixed-overhead-settled` handler does), so a standard order is caught up
  and its variance settlement for the month includes the reduction in the same pass. The returned list holds the
  attempts in the order they were sent: per company, the batches of the orders that were left (below), the fixed overhead
  settlements (each followed by its orders' batches), then the variance settlements.
- **The orders that were left** *(#879, decided by the orchestrator, 22 Dec 2026)*. When such an order's batch throws or
  is refused, the month has its settlement all the same, so no later pass would come to the order by way of the month. So
  each pass first costs the orders that still have an unapplied notice of a fixed overhead settlement (MF349). It looks
  only at orders with unapplied notices, and only in a company with fixed overhead hours. Any other order with cost
  pending stays the business of its own events (A1, *Only when caught up*).
- **Which companies.** The host's pass covers, besides A1's companies, every company with a
  `manufacturing.production-overhead-hours-directory` state, read from the store, so a company with fixed overhead
  and no standard order is found after a restart too.
- **Not a company choice** (#549). When the first settlement is sent is timing, not a business rule: the close needs
  it anyway, and decision 83 corrects it as postings arrive. A company that wants to post its accruals first cannot
  delay this host-wide pass in this increment; the host's interval at zero stops it for every company on the host.
  A per-company setting is a candidate follow-up, logged on #194.
- **Unchanged** (*but see #623, decision 97: corrections from later-month reversals*). The handler, its formula, its date (the month's last day), the blocker, decision 83's re-settlement on
  F_actual, and the close workbench's `production.overhead-actual-changed`. MF242–MF249 post exactly what they post
  today; only who sends the settlement changes.

**The id** (decision 96). `SettlementCommandId` gains the **number of settlements** of the rule and month so far
(`FixedOverheadSettlementState.Count`, 0 when none) and writes hours and F_actual **normalised** (no trailing zeros,
`G29`). So the id is the same for the same state wherever it is computed (a retry, a second worker, the pass or
decision 83's path), but never repeats after the inputs change and change back: with (H, F_actual) alone, a settlement
on 125 h, then 130 h, then 125 h again would get the first one's id and end as a duplicate, leaving the month blocked
for good (MF314). Decision 83's path changes the same way. `FixedOverheadSettlementState.Count` is folded from the
settled events (a projection rebuild gives it).

**D3 demo data.** No change: every D3 overhead rule is `variable` (demo-data 4b.1), so the pass finds no fixed rule.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF305 | MF243's givens (OH-CNC `fixed`, N 100 h; December: MO-90 60 h and MO-91 65 h, actual-cost orders of K; postings on 4300 dated in December giving F_actual 2,000.00), the workers caught up, no settlement of OH-CNC | `SettleEndedPeriodsAsync(2026-12-31)`; `SettleEndedPeriodsAsync(2027-01-01)`; `period.close` December | The first pass sends nothing (December has not ended). The second sends one `production.settle-fixed-overhead` OH-CNC 2026-12 with `actualFixedOverhead` 2,000.00 as `manufacturing.costing`, with the id `SettlementCommandId(tenant, company, "OH-CNC", 2026-12-01, 125, 2000, 0)`. It commits MF243's CA dated 31 Dec (1520 −240.00 (MO-90), 1520 −260.00 (MO-91), 4430 +500.00); the returned attempts then hold MO-90's and MO-91's batches with the reductions, committed. The close reports no `production.overhead-unsettled` |
| MF306 | MF242's givens (November: CNC's only hours MP-2's 3.5 h; F_actual 2,000.00), the workers caught up, MO-1 released | `SettleEndedPeriodsAsync(2026-12-01)` | The pass sends OH-CNC 2026-11 with 2,000.00 (id on 3.5, 2000, 0); it commits and posts nothing (A = 70.00 = what was absorbed). Then it settles MO-1's November variances as MF280. `period.close` November reports neither `production.overhead-unsettled` nor `production.variance-unsettled` |
| MF307 | MF305's givens, but by 1 Jan the December postings on 4300 give only 1,800.00 | `SettleEndedPeriodsAsync(2027-01-01)`; then on 3 Jan a 4300 accrual of 200.00 dated 31 Dec; the workers | The pass settles at 1,800.00 with MF248's numbers (MO-90 −336.00, MO-91 −364.00, 4430 +700.00). The accrual makes the worker settle again (decision 83) at 2,000.00, id (…, 125, 2000, 1), and post only the difference, dated 31 Dec: 1520 +96.00 (MO-90), 1520 +104.00 (MO-91), 4430 −200.00. Then the balances per account and per order, the outputs' costs, COGS and the settlement's recorded F_actual equal MF305's (with two `CA` entries instead of one) |
| MF308 | MF305 after its second pass; a second `ProductionCostingWorker` that has handled the givens' events | The first worker's `SettleEndedPeriodsAsync(2027-01-01)` again, then the second worker's; then, on another copy of MF305's givens, a person sends `production.settle-fixed-overhead` OH-CNC 2026-12 with 2,000.00 first and the pass runs | The repeated passes send nothing for OH-CNC (it is settled on the current hours), or their attempts are `Duplicate` or `UpToDate`; no attempt carries an error, and the ledger holds one MF243 entry. On the second copy, two workers sending the same id concurrently give one `Committed` and one `Duplicate`. After the person's settlement the pass sends no fixed overhead settlement |
| MF309 | MF305's givens, but **MO-90 is an order of T** (standard, STD-2026 as in G-MO1) with 60 CNC hours that outputs its whole quantity in December, its December variances not yet settled; MO-91 stays an actual-cost order of K. A twin company identical except that OH-CNC is `variable` (same rate, so no settlement and no reduction) | `SettleEndedPeriodsAsync(2027-01-01)` in both | In one pass, in this order: the fixed settlement (MO-90 −240.00, MO-91 −260.00), MO-90's and MO-91's batches, then MO-90's December variance settlement. MO-90's overhead variance (4057) is 240.00 lower than the twin's, every other variance line equals the twin's, and MO-90's WIP at 31 Dec equals the twin's |
| MF310 | MF305's givens; December soft-closed allowing only `production.adjust-cost` | `SettleEndedPeriodsAsync(2027-01-01)`; `period.reopen` December; `SettleEndedPeriodsAsync(2027-01-01)` | The first pass's fixed overhead attempt is `PeriodNotOpen` (`period.soft-closed`), returned with its error; nothing is written. The second pass settles as MF305 |
| MF311 | MF305's givens plus G-MO1's MO-1 (standard, released, with November output); `ProductionCosting:PeriodEndPassInterval` = 0 on the host; separately, a worker with no `Explain` service | The host's timer passes 1 Jan; `SettleEndedPeriodsAsync(2027-01-01)` on the worker without `Explain` | With the interval at zero nothing is sent. The worker without `Explain` sends no fixed overhead settlement but still settles MO-1's November variances (MF280). `period.close` December is refused `production.overhead-unsettled` (OH-CNC, 2026-12) in both |
| MF312 | Any history of fixed rules, hours, reversals and expense postings over several months (a property), the pass run on the first day of each month after the steps dated before it, the workers caught up | After each pass | No ended open month reports `production.overhead-unsettled`; each settlement's F_actual equals `production.fixed-overhead-actual` for its rule and month at the time of the last pass or posting that settled it; and the absorbed amounts equal what one settlement per month, sent by hand after all postings, would give |
| MF313 | MF305 after its second pass | On 2 Jan a CNC time posting of 5 h on MO-91 dated 30 Dec (MF244); `SettleEndedPeriodsAsync(2027-01-02)` | The pass sends OH-CNC 2026-12 again with F_actual re-read (2,000.00), id (…, 130, 2000, 1): H 130, excess 600.00 (MF244): 1520 −36.92 (MO-90), 1520 −63.08 (MO-91), 4430 +100.00, dated 31 Dec |
| MF314 | MF313 | On 3 Jan the 5 h posting is reversed (H 125 again); `SettleEndedPeriodsAsync(2027-01-03)`; `period.close` December | The pass sends id (…, 125, 2000, 2), not MF305's (…, 125, 2000, 0): it commits and posts the difference back to MF305's amounts: 1520 +36.92 (MO-90), 1520 +63.08 (MO-91), 4430 −100.00, dated 31 Dec. Three settlements in all; the close reports no `production.overhead-unsettled` |
| MF315 | A company with only MF305's givens (no standard order, so no `production-variance-pending` entry); PostgreSQL host | The host restarts after 31 Dec, before any new event of the company; its pass runs on 1 Jan | The pass finds the company from the overhead-hours directory and settles December as MF305 |

## Amendment: fixed overhead on months with reversed or negative hours (#623)

Orchestrator, 9 Dec 2026, reworked twice after spec review. Found in #601 (PR #622): the period-end pass now sends fixed
overhead settlements by itself, so the handler's treatment of a month whose hours are reversed, or go below zero, is
no longer a rare manual case. Decision 97, amending decision 56's definition of H. Numbered after MF315.

**The gap.** A reversal of a time posting took its fixed hours off the month of the **reversal's** posting date, at the
original posting's rate. So a later month could hold, per order, hours below zero: the reversal of time an earlier
month absorbed and settled. The handler worked on the later month's net hours H:
- H ≤ 0: A = 0 and an excess E = rate × H < 0, spread over the orders: the settlement put the reversed overhead
  **back** on the orders (WIP debit, absorption account credit), undoing the reversal.
- H > 0 with an order below zero: that order took a negative share of the excess and the others more than their hours.
- The reversal took the hours off at the full rate, while the earlier month's settlement had already taken a reduction
  for them: the order lost the reduction twice (a full reversal left it with negative fixed overhead).
- F_actual < 0 is refused (`production.fixed-overhead-actual-invalid`), and the pass skips a hard-closed month (#601);
  neither had a test.

**The decision** (decision 97). Every month's ledger matches its own cap (IAS 2.13) at its own end, and nothing posts
into an earlier month.
- **A reversal in the posting's own month** nets into that month's hours, as before (MF314, MF316). Per order and month
  these hours are never below 0.
- **A reversal of an earlier month's posting is a correction**, not hours of its month. Its journal entry is unchanged
  (dated the reversal's posting date, at the original rate: WIP credit, absorption account debit). On the reversal
  month's hours row it is kept apart, per order and **original month** (hours and amount), and is left out of that
  month's H, rate × H and the split of its excess. The original month's row and settlement are not touched.
- **The reversal month's settlement returns the original month's reduction for the reversed hours.** Per order and
  original month, as a slice of one cumulative curve so cents never drift and the order of settling months does not
  matter: return = f(C) − f(C_before), with f(x) = round(R × min(x, h_o) / h_o, currency), where R and h_o are the
  order's reduction and hours in the original month's settlement (`FixedOverheadSettlementState`, 0 when it has none),
  C_before the order's corrected hours of that original month in the months **before** this one (settled or not) and
  C = C_before + this month's. The returns of all months together are f(C_total) ≤ R; capping at h_o matters only while
  the original month's settlement is stale (it then reads stale itself and heals the chain when settled). It
  posts with the month's other deltas, dated the reversal month's last day: WIP +return (the order), absorption account
  −return. So the order's correction costs it the original month's effective rate, not the full rate. The settlement
  records its returns; the next settlement posts only the difference (as for reductions).
- **When the reversal month needs a settlement.** A month's settlement inputs are (H, F_actual, its current returns,
  each recomputed from the original month's settlement as it is now). `production.overhead-unsettled` (and so the
  pass) lists a month with no settlement when H ≠ 0 or a current return ≠ 0, and a settled month when its H or its
  current returns differ from the settlement's. The handler's `production.cost-up-to-date` check and the absorption
  read's stale status compare the same (H, F_actual, returns). A month with only corrections whose returns are all 0
  (the original month had no reduction or no settlement) needs no settlement. A month with corrections is settled for
  its returns also when the rule's version for that month is not `fixed` (then H = 0 and nothing is capped), so a
  reversal never loses its return. An order without a posting setup keeps what was recorded for it, and the
  comparison uses what was recorded for it, so it never keeps a month unsettled. So a later re-settlement of the original month
  (decision 83, MF313) that changes the order's reduction makes the reversal month unsettled, and its next settlement
  posts the difference, dated its own last day.
- **Closed periods.** Nothing posts into the original month. The reversal month's settlement is dated its own last
  day and checks that period like any settlement: hard-closed, the pass skips it (no attempt, no error); soft-closed,
  it is returned `PeriodNotOpen` (MF310). If the original month is settled again after the reversal month was closed
  (after a reopen), the reversal month's return stays as settled and reads stale; nothing posts into the closed month.
- **Guard for rows written before this change** (state rows saved by the handlers; no rebuild re-files them). A month
  whose row still holds an order below 0 hours counts that order with 0 hours: no share of the excess, no return, its
  reversal stays as posted.
- **F_actual below 0** stays refused (`production.fixed-overhead-actual-invalid`, field `actualFixedOverhead`): a month
  whose expense accounts net below zero has no fixed overhead to cap with. Not carried to another month. A first
  settlement is returned refused by every pass and the month stays blocked until its postings are corrected or a
  person settles it with an amount ≥ 0. A month already settled whose F_actual turns negative gets a refused
  re-settlement from decision 83 and shows only `production.overhead-actual-changed`, as for any changed F_actual.
- **`production.absorption`** (#646) shows a month's own hours, reductions, volume variance, **corrected hours**,
  **corrected overhead** (reversed at the rate), **returned reduction** and **returns** (grouped by original month), so
  the read reconciles directly to the month's postings on the expense and absorption accounts (`4300 + 4430 = F_actual −
  (carried − correctedOverhead + returnedReduction)`). (The read's stale status for an order without a posting setup
  still reads raw returns rather than `KeepRecorded`.)
- **Deterministic.** The handler reads the original month's settlement state; replaying the same commands gives the
  same rows, returns and entries.
- **Not a company choice** (#549): this is the IAS 2.13 measurement itself, not a policy; no slot.
- **No statutory mapping changes.** The amounts move between WIP, stock, COGS and the absorption account; no return's
  account mapping changes and no tax return reads them.
- **Per-order staleness fingerprint (#645).** Every settlement records every order with positive counted hours (also
  with a 0 reduction when excess is 0), and staleness (`production.overhead-unsettled`, the pass,
  `production.cost-up-to-date` and `production.absorption`'s `stale` status) compares the per-order hours vector alongside
  total H, F_actual and returns.
- **Recorded absorption account & non-fixed undo (#651).** `FixedOverheadSettled` records the `AbsorptionAccount` its
  reductions posted on; subsequent undos and later-month returns post against that recorded account even if a rule
  version is later backdated. A month whose rule version changed from fixed to non-fixed settles consistently to reverse
  its earlier reductions whether or not it has returns.
- **Out-of-order period closes (#650).** `production.reverse-posting` refuses dating a reversal of earlier-month fixed
  overhead time into an open month before a later already-closed month that settled returns for the same order and
  original month (`production.reversal-before-closed-return-month`), preserving exact cumulative returns with zero cent
  drift.
- **Unchanged.** MF242–MF249 and MF305–MF315 (no correction there).

**Rulings on the test author's questions (#623).** A correction's `Hours` and `Amount` are positive (the hours
reversed and the overhead reversed at the rate). A return's `CorrectedHours` is this month's corrected hours of that
order and original month, and its `Amount` this month's return (from the cumulative formula). `FixedOverheadSettled.Hours`
is the H the settlement used (the guarded H for legacy rows). Every order with positive counted hours is recorded in
`Reductions` (with `Amount` 0 when excess is 0, #645; pre-#645 zero-excess settlements with empty `Reductions` still
match when total `Hours` match). A month with only corrections has decision 96's id with H 0. A return posts against the
**original month's** recorded absorption account (#651, falling back to that month's version); reductions against the
settled month's own. A settlement whose WIP changes cancel but whose absorption lines do not still posts, so it is period-checked and numbered like any other (a settlement posts whenever any line is non-zero). Corrected hours are capped at h_o (only matters while the original month's settlement is stale). Partial reversals in the scenarios are written as postings in parts
with one part reversed (`production.reverse-posting` reverses a whole posting).

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF316 | MF305 up to its pass (December settled on 125 h: MO-90 −240.00, MO-91 −260.00), December open | On 2 Jan both December time postings are reversed with posting date 31 Dec (H 0); `SettleEndedPeriodsAsync(2027-01-02)`; `period.close` December | Same-month reversals: the pass sends OH-CNC 2026-12 with F_actual 2,000.00, id (…, 0, 2000, 1); it commits A 0.00, excess 0.00 and returns the reductions, dated 31 Dec: 1520 +240.00 (MO-90), 1520 +260.00 (MO-91), 4430 −500.00. Each order's December fixed overhead nets to 0.00. The close reports no `production.overhead-unsettled` |
| MF317 | MF305 after its pass; F_actual January 1,500.00; no other CNC time in January | On 5 Jan 10 h of MO-91's December CNC posting are reversed with posting date 5 Jan; `SettleEndedPeriodsAsync(2027-02-01)`; `period.close` January | The reversal posts 1520 −200.00 (MO-91), 4430 +200.00 dated 5 Jan. December's hours (125) and settlement are untouched. January has no hours but a correction (MO-91, 2026-12, 10 h), so the pass settles OH-CNC 2027-01: H 0, A 0.00, excess 0.00, return round(260.00 × 10 / 65) = 40.00; CA 31 Jan: 1520 +40.00 (MO-91), 4430 −40.00. MO-91's correction costs 160.00 = 10 h at December's effective 16.00. The close reports no `production.overhead-unsettled` |
| MF318 | MF317's givens plus MO-92 (actual cost, K) with 50 CNC h in January; F_actual January 600.00 | `SettleEndedPeriodsAsync(2027-02-01)` | January on H 50 (the correction is not January's hours): A = min(1,000.00, 600.00 × 50 / 100) = 300.00, excess 700.00, all MO-92's; return 40.00 to MO-91; CA 31 Jan: 1520 −700.00 (MO-92), 1520 +40.00 (MO-91), 4430 +660.00; id (…, 50, 600, 0) |
| MF319 | MF305 after its pass | On 5 Jan all 65 h of MO-91's December CNC time are reversed with posting date 5 Jan; `SettleEndedPeriodsAsync(2027-02-01)` | The reversal posts 1520 −1,300.00 (MO-91), 4430 +1,300.00 dated 5 Jan; January's settlement returns the whole 260.00: CA 31 Jan: 1520 +260.00 (MO-91), 4430 −260.00. MO-91's fixed overhead over both months nets to 0.00 (1,300.00 − 260.00 − 1,300.00 + 260.00); December's 31 Dec ledger still carries exactly 2,000.00 |
| MF320 | MF305 after its pass and December's close (hard-closed) | As MF317 | The same January entries as MF317, all dated in January; nothing is posted or sent for December (no attempt, no error) |
| MF321 | MF317 after its pass (January settled with return 40.00), January open | A 4300 posting of −200.00 dated 31 Dec, the workers (decision 83 settles December again at 1,800.00: MO-91's reduction 364.00, MF248); `SettleEndedPeriodsAsync(2027-02-02)` | January is unsettled (its return is now round(364.00 × 10 / 65) = 56.00); the pass settles it again and posts only the difference, dated 31 Jan: 1520 +16.00 (MO-91), 4430 −16.00 |
| MF322 | MF305's givens, but December's postings on 4300 net −50.00 (a credit note larger than the month's costs) | `SettleEndedPeriodsAsync(2027-01-01)` twice; `period.close` December; then a 4300 posting of 2,050.00 dated 31 Dec and `SettleEndedPeriodsAsync(2027-01-02)` | Each of the first passes returns the OH-CNC 2026-12 attempt `Refused` with `production.fixed-overhead-actual-invalid` (field `actualFixedOverhead`) and writes nothing; the close is refused `production.overhead-unsettled` (OH-CNC, 2026-12). After the posting F_actual is 2,000.00 and the pass settles as MF305 |
| MF323 | MF305's givens plus November with OH-CNC `fixed` and CNC hours (MF242's MP-2 3.5 h) never settled, and November hard-closed (given as `period.closed`, as a close before the rule became fixed would leave it) | `SettleEndedPeriodsAsync(2027-01-01)` | No attempt for OH-CNC 2026-11 and no error; December is settled as MF305; nothing is dated in November |
| MF326 | OH-CNC with a December settlement (given as its event) in which MO-91 has 3 h and a reduction of 100.00; 1 h of MO-91's December time is reversed in each of January, February and March (no other CNC time) | The passes of 1 Feb, 1 Mar and 1 Apr | Returns 33.33, 33.34 (round(100 × 2 / 3) − 33.33), 33.33 (100.00 − 66.67): together 100.00 |
| MF327 | MF242's November settled (A 70.00 = what was absorbed, no reduction) and a reversal on 5 Jan of 1 h of MP-2's November CNC time | `SettleEndedPeriodsAsync(2027-02-01)`; `period.close` January | January has only a correction whose return is 0.00: no settlement is needed or sent, and the close reports no `production.overhead-unsettled` |
| MF328 | MF305 after its pass; 10 h of MO-91's December time reversed on 5 Jan and another 10 h on 5 Feb; January's 4300 postings net −50.00 (its settlement is refused); F_actual February 500.00 | `SettleEndedPeriodsAsync(2027-03-01)`; then a 4300 posting of 1,550.00 dated 31 Jan and `SettleEndedPeriodsAsync(2027-03-02)` | The first pass: January `Refused` (`production.fixed-overhead-actual-invalid`); February settles with return round(260 × 20 / 65) − round(260 × 10 / 65) = 80.00 − 40.00 = 40.00 (CA 28 Feb: 1520 +40.00 MO-91, 4430 −40.00), not 80.00. The second: January settles with return 40.00 (CA 31 Jan); February is not settled again. Returned in all 80.00 |
| MF329 | MF317's givens, but OH-CNC has a `variable` version valid from 1 Jan | `SettleEndedPeriodsAsync(2027-02-01)` | January is settled for its return only (H 0): CA 31 Jan: 1520 +40.00 (MO-91), 4430 −40.00 |
| MF330 | MF317's givens, but OH-CNC has a `fixed` version from 1 Jan with absorption account 4431 (December's is 4430), and January's settlement gives MO-91 a reduction of exactly 40.00 while its return is 40.00 (its WIP changes cancel); January soft-closed | `SettleEndedPeriodsAsync(2027-02-01)`; reopen January; the pass again | First `PeriodNotOpen` (`period.soft-closed`), nothing posted. Then one CA entry dated 31 Jan with a CA number: 4431 +40.00, 4430 −40.00, no WIP line |
| MF324 | A hours row written under the old rule: January holds MO-91 −10 h on OH-CNC (given as the row, no correction) and MO-92 50 h; F_actual January 600.00 | `production.settle-fixed-overhead` OH-CNC 2027-01 with 600.00 | H counts MO-92 only: A 300.00, excess 700.00 all MO-92's; MO-91 gets nothing (no share, no return). With MO-92 absent (only MO-91 −10 h): it commits with excess 0.00 and posts nothing |
| MF325 | Any history of fixed rules, hours, same-month and later-month reversals and expense postings over several months (a property; extends MF312), the pass run on the first day of each month | After each pass | No entry of a settlement is dated outside the month it settles; per month, absorbed at the rate − reductions + returns for that month's own corrections reconcile to the month's postings on the absorption account; no order's fixed overhead of a month is below 0 across that month and its corrections (cumulative returns, so not even by a cent), whatever order the months are settled in; replaying the same commands gives the same entries |

## Amendment: what a reversed output leaves on its order (#910)

Decided by the decision lead, 22 Dec 2026 (the ruling is a comment on #910). The rules are in *Reversal difference*
above; this section holds the scenarios. MF366 to MF372 and MF374 were added with the implementation. Left out: which month
an amount falls in when a worker was behind (#894), and an item whose movement and notice wait for each other (#889; COST76
to COST82 in `costing.md`).

**Givens of MF351 to MF358, and MF362 to MF370 (not MF368 (b)); MF372 (a) and MF374 (a).** KIT (PRODUCTS, FIFO) is made of SCREW-F alone (GOODS,
FIFO), 10 per kit, any number tolerated. 10,000 SCREW-F are bought on 1 Nov at 0.10. Late-cost rule 2 from 1 Nov. An order
takes its screws on 2 Nov. "Late 3.00" is a charge on the screws' receipt that adds 3.00 to every 100. In the tables, 1500
counts only what the orders took. 4000 is the issue's offset, 4059 the cost difference account. The outputs are dated 3, 5
and 7 Nov, the issue 4 Nov, the reversal 6 Nov (8 Nov for MF355's second), the close 10 Nov.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF351 | An order of 2 kits takes 100 screws (10.00). 1 kit out (5.00), issued; 1 kit out; the first output reversed, which takes the second kit. The same with an order of 10 kits and outputs of 4 and 4, 4 issued | The order is closed; the workers, or by hand with each cost command simulated first | Before: 1500 −10.00, 1520 5.00, 1530 0.00, 4000 5.00. After: 1520 0.00, 1530 0.00, 4000 5.00, **4059 5.00** (MO-1, 10 Nov): the unit taken costs 10.00 and was posted at 5.00. With 4 and 4: before 1520 6.00, 4000 4.00; after 1520 0.00, 1530 0.00, 4000 4.00, 4059 6.00. Simulated equals committed; a second run posts nothing |
| MF352 | An order of 10 kits takes 100 screws (10.00). 4 out (4.00), issued; 6 out; the first reversed, which takes 4 of the 6 | The order is closed | Before: 1520 4.00, 1530 2.00, 4000 4.00. The 6 kits get 10.00, R +4.00, of which the reversal round(4.00 × 4 / 6) = 2.67. After: 1500 −10.00, 1520 0.00, 1530 3.33, 4000 4.00, 4059 2.67 |
| MF353 | MF352, November closed; or MF352 with the order still open | Late 3.00, dated 5 Dec | Closed: R +7.00, the reversal's share 4.67: 1500 −13.00, 1520 0.00, 1530 4.33, 4000 4.00, 4059 4.67, of which 2.00 dated 5 Dec. Open: the 6 kits get round(13.00 × 6 / 10) = 7.80 and the reversal round(1.80 × 4 / 6) = 1.20: 1500 −13.00, 1520 6.40, 1530 2.60, 4000 4.00, 4059 0.00 |
| MF354 | MF352 | Reopened on 12 Nov; closed again on 14 Nov | After the reopen the balances before the close, with 4059 −2.67 dated 12 Nov. After the second close MF352's, with 4059 +2.67 dated 14 Nov |
| MF355 | MO-1: 2 kits, 100 screws (10.00); MO-2: 2 kits, 160 screws (16.00). Each puts out 1 (5.00, 8.00); both are issued. MO-2 puts out 1, and MO-1's first is reversed from it; MO-1 puts out 1, and MO-2's first is reversed from it | MO-1 is closed on 10 Nov, MO-2 on 12 Nov | Before: 1500 −26.00, 1520 13.00, 1530 0.00, 4000 13.00. After MO-1's close: 1520 10.00 (all MO-2's), 4059 3.00 (MO-1: 8.00 − 5.00). After both: 1520 0.00, 1530 0.00, 4000 13.00, 4059 13.00: MO-1 16.00 − 5.00 = 11.00, of which 8.00 dated 12 Nov; MO-2 10.00 − 8.00 = 2.00 |
| MF356 | An order of 10 kits takes 100 screws (10.00). 4 out (4.00), issued; 4 kits bought at 2.00 (2110 −8.00); the output reversed, which takes those | 10 out, then closed; or closed at once, then reopened, 10 out and closed | After the reversal: 1520 14.00, 1530 0.00, 4000 4.00. After the output: 1520 4.00, 1530 10.00. Closed: 1500 −10.00, 1520 0.00, 1530 10.00, 4000 4.00, 4059 4.00. Closed at once, with no good output: 4440 14.00, 4059 0.00; after the reopen 1520 14.00 again, and in the end the same as the first way |
| MF357 | An order of 10 kits takes 100 screws. 4 out (4.00); late 3.00 (4 Nov), so they cost 5.20 | The output is reversed from its own layer (5 Nov); 10 out; closed | Its R of 1.20 is retracted, so the units cost what was posted: after the reversal 1520 13.00, 1530 0.00. In the end 1500 −13.00, 1530 13.00, and nothing on 4059 |
| MF358 | MF352 closed on 10 Dec; or closed on 10 Nov, with November soft-closed for the cost commands before they run | Late 3.00, dated 20 Nov | MF353's balances. Closed on 10 Dec: all 4.67 is dated 10 Dec, nothing 20 Nov. Soft-closed: 2.67 dated 10 Nov and 2.00 dated 1 Dec |
| MF359 | G-MO1 without its output (761.33): 4 T out and issued, 6 out, the first reversed | The order is closed | As before #910: 1530 134.94, 1520 0.00, the variances and the abnormal loss 356.51 together, nothing on 4059 |
| MF360 | (a) E63's history (SPENT average, `returned`). (b) KIT V3 with a by-product DUST (GOODS, average), 1 per kit at a fixed 0.50: 4 kits and 4 DUST out, the DUST issued, 4 bought at 1.00, the output reversed | All is put out again; the order is closed | (a) SPENT 160.00, COATING 190.00, 1520 −36.67; closed 1520 0.00, 4059 −36.67. (b) After the reversal 1520 12.00; in the end KIT 5.00, DUST 5.00, 1520 0.00, 4059 2.00 |
| MF361 | G-CYC, but BOM SOLVENT gives SOLVENT 40 and THINNER 40 (FIFO, no member) from SPENT 80, by quantity. THINNER 40 is out at 95.00 and issued, 40 are bought for 200.00, the output is reversed from those, and both are put out | The order is closed; the cycle is settled; the workers | SOLVENT and THINNER cost the same, give or take a cent, and together what the order was charged. 1520 0.00, 4059 105.00 |
| MF362 | MF356's order, open and closed; MF352 closed | The order record, `production.wip`, `production.unit-costs`; `explain` of the 4059 line | `reversalDifference` 4.00 both times (in `production.unit-costs` on the reversed output's row); WIP 4.00 while open and 0.00 closed, always charged minus cleared. Explain names the order, MP-2, its posted 4.00 and the units' 6.67 |
| MF363 | A database the code before #910 wrote: MO-1 is MF356's order, closed and at rest with 1530 14.00; MO-2 is MF351's at SHOP, still going round | The workers; then late 3.00 | MO-2 comes to rest with MF351's values. With the late cost, MO-1's next batch gives it 1530 13.00 and 4059 4.00, and MO-2 has 4059 8.00 |
| MF364 | Any history of two orders of one kit and a third that makes gadgets of these kits: outputs, issues, reversals from either order's kits, transfers there and back, shipments and their reversals, screws and kits taken and given back, kits that cost more while they are out (#911; COST83 to COST95 in `costing.md`), bought kits, late costs, closes and reopens (a property, on both kernels) | The workers | After every step they are at rest within 10 rounds, 2 more for each transfer and each reversed shipment, consumption and output so far; a round delivers everything committed so far to both. With every order closed: every entry sums to zero, stock accounts equal their layers, 1520 is 0.00, 4059 is per order what its reversals' units cost less X, or 0.00 with no good output, and a second run commits nothing. A production worker that was behind ends with the same balances. *Known limit, an open fault and no rule (#1066): where part of a FIFO layer with a later cost was taken, one cent can stand on another account or location* |
| MF365 | PostgreSQL, both workers running as hosted services | MF355's two orders at PLANT and MF351's at SHOP are posted and closed | They come to rest: 1500 −36.00, 1520 0.00, 1530 0.00, 4000 18.00, 4059 MO-1 11.00, MO-2 2.00, MO-3 5.00 |
| MF366 | MF356's order with 10 out, closed on 10 Nov (4059 4.00). December 2027 is the last month with a period and takes `cost.adjust` only | Freight of 4.00 on the bought kits, dated 20 Dec 2027; then January 2028 is opened | First the 4.00 waits on the order: 1520 4.00, 4059 4.00; `production.adjust-cost` is refused `period.not-open` (field `orderNo`, `date` 2027-12-20, suggestion `period.open`). Once January is open: 1520 0.00, and 4.00 more on 4059, dated 1 Jan 2028 |
| MF367 | MF351, MF352 and MF356 up to the reversal, neither worker run | All that was still to come is put out (1, 4 and 10 kits); the workers run before the close, or only after it | The output is posted at 5.00, 4.00 and 10.00: what the reversal's units cost is not in it. In the end the same as with the workers running all along: while open 1520 0.00, 0.00 and 4.00; closed 1520 0.00, and 4059 0.00, 0.00 and 4.00. A second run posts nothing |
| MF368 | (a) MF360 (b), with the 4 kits issued too and 4 bought at 2.00. (b) MF361's order puts out SOLVENT 40 (80.00) and THINNER 40 (110.00) in one posting; both are issued, and 40 of each are received at 5.00 | The posting is reversed. In (a) then freight of 4.00 on the bought kits, all put out again, and closed | Each output has its own difference. (a) KIT 4.80 and DUST 2.00; with the freight KIT 8.80. The new KIT and DUST cost 5.00 each. Closed: 1520 0.00, 4059 10.80 in one line, and explain names both outputs. (b) THINNER's 90.00 is reversal difference; SOLVENT's 120.00 stays in the shared cost (rule 10); 1520 400.00 |
| MF369 | (a) MF352 closed; late 3.00 dated 5 Dec; reopened on 12 Dec. (b) MF356 closed; the bought kits are invoiced at 1.00 instead of 2.00 on 5 Dec | `explain` of each 4059 line | Each names the reversed posting and its posted 4.00. (a) 2.67 on 10 Nov: the units cost 6.67. 2.00 on 5 Dec: they cost 8.67, booked before 2.67. −4.67 on 12 Dec: they cost 8.67, booked before 4.67. (b) −4.00 on 5 Dec: they cost 4.00, booked before 4.00 |
| MF370 | A database the code before #910 wrote, at rest. MO-1 is MF368 (a), closed: its difference is in the new kits, 15.80. MO-2 is MF356's order at SHOP with 10 out and open: they stand at 14.00 | The workers; MO-2 is closed on 12 Nov; then late 3.00 | Nothing changes before an order's next batch. The close: MO-2 has 1530 10.00 and 4059 4.00. The late cost: MO-1 has KIT 8.00, DUST 5.00 and 4059 10.80, MO-2 1530 13.00. The code before #910 posted the difference of a reversal as one amount, so the 10.80 is shown on KIT, the posting's first output |
| MF371 | MF361's order, which put out only THINNER 40 (95.00) and had it reversed from units that cost 200.00 | Closed; December is settled; then settled with `useFixedValues` | Everything is abnormal loss: 4440 295.00 (190.00 + 105.00), 1520 and 4059 0.00. With fixed values nothing is posted: the difference is not in the shared cost whose rest that books |
| MF372 | Rows the code before #910 wrote. (a) MF368 (a)'s and (b)'s reversal, posted before and costed after. (b) MF361's order, costed before December is settled | The workers; in (a) then the freight, all put out and closed | (a) KIT, the posting's first output, shows the whole 6.80, then 10.80; the rest is as in MF368. With SOLVENT first, all 210.00 is THINNER's, for a cycle output has none. (b) One settlement gives MF361's values: SOLVENT and THINNER cost the same, 4059 105.00 |
| MF374 | (a) MF356's order with a by-product NUT (standard 0.333333, and fixed at that), 1 per kit: 4 kits (3.47) and 4 NUT (1.33) out in one posting, the kits issued, 4 bought at 2.00, 1 NUT received; or the same with the 4 bought at 0.865. (b) MF130's standard order: its five grades and BARK (20.00) out in one posting, or BARK in one of its own; the BARK issued, 1 t received at 25.00 | The output is reversed; all is put out again, in (a) once the odd NUT is issued; closed | (a) The NUT come back at 1.67 − 0.33 = 1.34: the cent goes to 4000. The kits' 8.00 − 3.47 = 4.53 is the order's: 1520 14.53, and closed 1520 0.00, 1530 6.67, 4059 4.53. At 0.865 the kits' 3.46 − 3.47 = −0.01 and the cent add up to 0.00, and both are posted: 4000 as before, 1520 9.99, and closed 1520 0.00, 1530 6.67, 4059 −0.01. (b) Both ways BARK's 5.00 is in 1520 after the reversal and on 4052 after the close; nothing goes to 4000 or 4059 |

## Errata (implementer, #597)

- **E95 (MF117, MF138, MF283: no 4020 line under rule 2).** Under late-cost rule 2 the whole difference D goes into
  the stream: the invoice posts 1500 +D against the receipt's GRNI and the vendor, and nothing to the price-difference
  account 4020. The prose "1500 +5.00, 4020 −5.00" in MF117, MF138 and MF283 is read that way; the approved MF138 test
  already asserts that 4020's balance does not change.
- **E96 (A2's released flag).** See A2: the WIP entry row stores `CancelledAfterRelease` only, so a projection rebuild
  of rows written before #596 gives the same values (E91), except for an order cancelled while released (a one-time
  difference). The pass's caught-up rule is `ProductionCloseBlockers.PendingDate`, which the blocker's `Pending` uses.

## Open questions (with the author's recommendation)

None. The former question 1 (the Estonian accounts and the income-statement mapping) is decided by the orchestrator
under Villem's delegation (decision 32); the former question 2 (price differences under part C) by Villem
(decision 26).

## Labels

| Member | en | et |
| --- | --- | --- |
| `production.create-order` | Create production order | Loo tootmistellimus |
| `production.release-order` | Release production order | Vabasta tootmistellimus |
| `production.post-consumption` | Post consumption | Konteeri materjalikulu |
| `production.post-time` | Post time | Konteeri tööaeg |
| `production.report-progress` | Report progress | Teata valmidusastmest |
| `production.post-output` | Post output | Konteeri toodang |
| `production.reverse-posting` | Reverse production posting | Tühista tootmiskanne |
| `production.close-order` | Close production order | Sulge tootmistellimus |
| `production.reopen-order` | Reopen production order | Ava tootmistellimus uuesti |
| `production.adjust-cost` | Adjust production cost | Korrigeeri tootmiskulu |
| `work-center.create` | Create work center | Loo töökeskus |
| `overhead-rule.set` | Set overhead rule | Määra üldkulu reegel |
| `bom.save-version` | Save BOM version | Salvesta koosluse versioon |
| `bom.certify` | Certify BOM version | Kinnita koosluse versioon |
| `routing.save-version` | Save routing version | Salvesta marsruudi versioon |
| `standard-cost.roll-up` | Roll up standard cost | Arvuta standardkulu |
| `standard-cost.activate` | Activate standard cost | Aktiveeri standardkulu |
| `lot.trace` | Trace lot | Jälgi partiid |
| `production.settle-variances` | Settle production variances | Arvelda tootmise hälbed |
| `production.settle-fixed-overhead` | Settle fixed overhead | Arvelda püsiüldkulud |
| `production.reserve` | Reserve material | Reserveeri materjal |
| `production.release-reservation` | Release reservation | Vabasta reserveering |
| `item.change-costing-method` | Change costing method | Muuda kulumeetodit |
| `lot.correct-attributes` | Correct lot dimensions | Paranda partii mõõtmeid |
| `stock.lots` | Find lots | Otsi partiisid |
| `inventory.set-late-cost-rule` | Set the late cost rule | Määra hilinenud kulude reegel |
| `production.fixed-overhead-actual` | Actual fixed overhead | Tegelikud püsiüldkulud |
| `item.costing-method-change-effect` | Effect of a costing method change | Kulumeetodi muutuse mõju |
| `cost.cycle-previous-unsettled` | Settle the cycle for {period} first. | Arvelda tsükkel kõigepealt perioodiks {period}. |
| `production.variance-previous-unsettled` | Settle the order's variances for {period} first. | Arvelda tellimuse hälbed kõigepealt perioodiks {period}. |
| `production.overhead-actual-changed` | The actual fixed overhead changed after the settlement: {settled} settled, {current} now. | Tegelikud püsiüldkulud muutusid pärast arveldust: arveldatud {settled}, nüüd {current}. |
| `cogs.adjustments` | Adjustments of earlier sales | Varasemate müükide korrigeerimised |
| `production.variance-unsettled` | The variances of order {order} are not settled for {period}. | Tootmistellimuse {order} hälbed ei ole perioodiks {period} arveldatud. |
| `stock.reserved` | Only {available} of {item} is free: {reserved} of {onHand} is reserved. | Kaupa {item} on vaba ainult {available}: {onHand}-st on reserveeritud {reserved}. |
| `production.backdated` | The order already has a posting on {lastDate}; post on or after that date. | Tellimusel on juba kanne kuupäevaga {lastDate}; konteeri sellest kuupäevast alates. |
| WIP | Work in progress | Lõpetamata toodang |
| `sharing.planned` | Planned share | Plaanitud osa |
| `sharing.equivalent-units` | Equivalent units | Ekvivalentühikud |
| `production.over-output` | Only {remaining} of this output is still planned: {planned} planned, {output} output. | Sellest toodangust on plaanis veel ainult {remaining}: plaanitud {planned}, toodetud {output}. |
| `production.cycle-method` | {item} would be part of a production cycle ({path}); only items with average cost can be. | Kaup {item} jääks tootmistsüklisse ({path}); tsüklis saavad olla ainult keskmise kuluga kaubad. |
| `cost.cycle-unsettled` | The production cycle {cycle} ({items}) is not settled for {period}. | Tootmistsükkel {cycle} ({items}) ei ole perioodiks {period} arveldatud. |
| `cost.cycle-singular` | The costs of the cycle {items} have no single solution for {period}: no cost leaves the cycle. | Tsükli {items} kuludel ei ole perioodil {period} ühest lahendit: ükski kulu ei välju tsüklist. |
| `cost.settle-cycle` | Settle production cycle | Arvelda tootmistsükkel |
| `production.cost-pending` | The cost of production order {order} is not yet up to date from {date}. | Tootmistellimuse {order} kulu ei ole alates {date} veel ajakohane. |
| `standard-cost.component-cost-missing` | {item} has no cost in version {version}. | Kaubal {item} puudub versioonis {version} kulu. |
| `item.standard-cost-missing` | {item} has no active standard cost. | Kaubal {item} puudub aktiivne standardkulu. |
| `production.wip-unreferenced-balance` | WIP account {account} has {balance} on lines without a production reference. | Lõpetamata toodangu kontol {account} on tootmisviiteta ridadel {balance}. |

### Amendment: WIP reconciliation summary for unreferenced lines (#538)

`production.wip-reconciliation` reads each order's referenced ledger WIP by page (E89), which by itself does not show
lines posted to a WIP account without a cost object (such as manual journals). To surface those without scanning the
journal:
- The kernel maintains an O(1) per-`(company, account)` table `account_cost_object_balance` (`referenced`,
  `unreferenced`), updated in every posting's commit transaction and rebuilt by `RebuildAccountBalancesAsync`.
- `BalanceTarget` and `EntryQuery` accept `WithoutCostObject = true` (mutually exclusive with `CostObject`), matching
  only primary-ledger lines where `cost_object_kind IS NULL`.
- `production.wip-reconciliation` returns `WipReconciliationSummary` (`AccountBalance`, `ReferencedLedgerWip`,
  `UnreferencedDifference`, per-account `ExplainUnreferenced`, and `production.wip-unreferenced-balance` warning with a
  next step to explain the account filtered to lines without a cost object) on `QueryPage.Summary` (REST
  `X-Query-Summary`, MCP `summary`).

## Amendment: cost-cycle pages and the cycle close blocker within the plan footprint (#788)

Orchestrator, 16 Dec 2026; revised after the `code-reviewer` spec review (M1–M6 and minors). Blocks #318. Decisions
98–101; scenarios MF331–MF341, numbered after MF330; no erratum number is used. Decision 101 also amends `costing.md`
and changes two approved tests (*Tests changed*).

**The problem.** #318 (`slice-4/period-close.md`, decision 17 and its erratum) refuses a plan that touches more than
5,000 distinct streams and rows (`kernel.plan-too-large`), and the default must stay at least twice the largest
footprint our tests measure, so every plan must stay at or under about 2,500. Villem (16 Dec 2026) keeps the limit and
splits the large plans first. Measured on `main` with MF264's history (G-CYC with GR-50 of 2,600 l and five issue
documents of 500 lines × 1 l on 10 Dec):
- `cost.settle-cycle` 5,069 and `period.close` 5,098. Each reads the `inventory.cost-movement` row and the
  `inventory.cost-cycle-line` row of all 2,507 lines of SOLVENT/PLANT and SPENT/PLANT. Every run builds the whole
  system and reads every line's current value, although it posts at most 1,000 changes (decision 67); the close
  blocker `cost.cycle-unsettled` builds the same system again. So the cap on what a page posts does not cap what it
  reads.
- `cost.adjust` 4,006: one batch of 1,000 lines, about four names per line. Under the limit, but twice it is not.

**What changes.**
- The system reads a line's value only where the value is an input of the equations (C1). The close, the reads and
  the worker's pass then read the values of none of MF264's 2,506 outbound lines and cycle outputs, only GR-50's.
  The fingerprint is the same function of the same inputs, so nothing settled today goes stale.
- A page covers the valued lines whose names fit in its budget, max(2,000 − base, 500), counted exactly; it reads
  and writes the rows of its own lines only (C2).
- Each stream row records where its run's scan of movement rows and notices ended, and the next period starts there
  (C3).
- `cost.adjust` batches end at 500 lines (C4).

A cycle's plans then no longer grow with the **lines** of a period. They still grow with its **movement rows**: one
name per document of a member stream (*Known limits*). There is no new command, event, read, error code or projection,
no contract change and no migration.

**Order and measurement.** This spec PR goes to `main` alone. The implementation is built on a branch from
`fix/318-period-close-scale` and lands together with #318 in its PR, so the limit and the split arrive together.
"Footprint" below is period-close decision 17's count as #318 implements it: `PlanFootprint.Names`, a step's
`StepResult.Reads` plus the events, records and projection rows it writes. The implementation PR records the measured
figures in `docs/system/components/Kernel.md`, next to #318's, and updates `Modules.Manufacturing.md` and
`Modules.Inventory.md`.

**Alternatives rejected.**
- *Smaller pages alone* (for example 500 changes): every page still built the whole system, so a page of MF264 would
  still read 5,014 value rows.
- *A summary row for the close* (a per-stream, per-period "inputs changed" counter folded from postings, cost batches
  and notices, compared with one stored by the settlement): a second definition of "stale" next to the fingerprint.
  Folds cannot see cycle membership, so it would be written for every stream of every company. The settlement's own
  follow-ups move it although the fingerprint does not change (decision 74). After any follow-up the close would
  either read the whole system again or block for ever behind a run that is `cost.cycle-up-to-date` and writes
  nothing. The close's subjects are cycles, which are few; what grew was the lines inside one cycle, and C1 removes
  them.
- *A per-stream month index of movement versions* (a synchronous projection on every stock posting) instead of C3. It
  would also bound the movement rows of the period, which C3 still reads, but it adds a row write to every posting of
  every item. C3 gets the bound across periods from facts the settlement already knows; the period's own rows remain a
  known limit.
- *Paging the re-take of lines after the period*: the re-take is sequential through the pool and must run once, after
  all of the period's changes (MF226). Paging it needs a carried pool state that later postings can invalidate. It
  stays in the final block (C2) and is a known limit.
- *Pages weighed by a fixed weight per line* (the first draft: 3 for a line naming an order or a party, else 2): not
  exact, since a `follows` line with a party writes no COGS record and one notice serves all of an order's lines on a
  page. C2 counts the names instead.
- *Keeping 1,000-line cost batches* and naming `cost.adjust` as an exception to period-close decision 17's
  twice-the-maximum rule (4,006 is 1.25 times under the limit). It would keep COST34 as approved, but leave one plan
  with almost no margin. Decided against (C4).

### C1. Values only where they are inputs (decision 98)

The system (*Cyclic production*, "The system") is built from the same rows as today, in two passes.
1. **Classify** every line of the period without its value: from its quantity, valuation and pairing, its role
   (external, `fixed` external, cancelled, outbound, member, cycle output or charge), as `CycleSystem.Link` does today.
2. **Read the current value**, its `cost-movement` row plus its `cost-cycle-line` row, of exactly:
   - every line whose role is **external** (its value goes into K_s) or **`fixed` external** (its value is taken out
     of K_s);
   - **both lines of a cancelled pair** (an output and its reversal in the period). They have no target, and the
     final block's rest takes their current values;
   - every **line dated before the period**, only when the stream has no `cost-cycle-stream` row for the previous
     period. Its start value is then the stream's value at the period's start, as today.

Every other line enters the system by quantity, role and pairing only:
- an outbound line, a transfer-in or `follows` line from a member, a cycle output and a charge: each has a target
  computed from c and the quantities (a charge from its stated difference);
- a line valued `none` (a bin move): its role is external, but it has no value. It enters the fingerprint as 0 and
  adds 0 to K_s and to the rest, without a read.

A line dated after the period is not read, except by the re-take in the final block (C2). A **dropped stream** (Q_s =
0, so c_s is null) has no valued lines and gets no rest and no stream row, as today. It reads the values of its
external, `fixed` external and cancelled lines, which the fingerprint holds, and also of its **outbound lines**. A
dropped stream can have one: an issue dated in the period, posted after a receipt dated in the next period that was
posted earlier. With no c, such a line keeps its current value, and the targets of the lines sourced from it (a
member's transfer-in or `follows` line, an order's consumption) are that value (`CycleSettlement.Plan`'s fallback to
the current value). The pending check reads the cost
states and inboxes as today.

The rule holds wherever the system is built: the settlement, `cost.cycles`, `cost.cycle`, the close blocker and the
worker's period-end pass.

**The fingerprint does not change.** It hashes the same text as today: each stream's start, Q, K and terms; each
line's version, number and role; the values of the external and `fixed` external lines (0 for a line valued `none`,
whose value is always 0); each order's pool; the basis; and the previous fingerprint. A settlement committed before
this change keeps its status (MF339).

**Why reading less is safe.** A run's decision depends only on what it reads: a value it does not read cannot change
its targets, its fingerprint or its rest. What a page posts is target minus the current value of its own lines, which
it reads. Concurrent writers are serialised as follows:
- Pages of one settlement conflict through the `cost-cycle/{company}:{key}:{period}` row that every page reads and
  saves.
- A line's `cost-movement` row is written once, by the batch that costs the line (`CostFolds.Movement`). A run reads
  the member's cost state for the pending check, and a batch that costs a row dated in the period moves that state, so
  the run reruns. The `PoolRevaluation` a page emits on the cost stream is emitted only on a non-zero net change, so it
  is not what serialises pages.
- A line's `cost-cycle-line` row is written only by pages of a settlement of its own period, and by the re-take of an
  earlier period's settlement. That earlier settlement saves its `cost-cycle` row, which every run of the later period
  reads: the previous one for the fingerprint, the older ones for the previous-period check (C2).

### C2. Pages by what they touch (decision 99)

This replaces decision 67's 1,000 line changes per run.
- **The valued lines** of a run are the lines that have a target (C1): outbound lines, transfer-ins and `follows`
  lines from members, cycle outputs and charges, of streams that have a c. They are taken in the rounding order:
  streams in stream order, each stream's lines by (date, version, line).
- **The base** B is the number of distinct names the run has read before it reads the first line of its page. The
  settlement counts them itself, from its own reads: the graph, settlement and stream rows; the members' cost states and inboxes; the
  members' movement rows from C3's mark; the values of the external, `fixed` external and cancelled lines; the cycle
  orders' states, movement rows and inboxes; the earlier months' settlements; the calendar and the series.
- **The budget** of a page is max(2,000 − B, 500) names. While B is under 1,500, a page's footprint stays at or under
  2,000 plus the few names of its own entry (the series, the calendar, the ledger rows of its `CA` entry, the kernel's
  own reads).
- **A page's names** are counted exactly, before it reads any value:
  - for each line it covers, the line's `cost-movement` row and its `cost-cycle-line` row: 2;
  - for each outbound line with a party (a sale), its COGS adjustment record: 1 (`CycleSettlement.Post`, MF185). A
    `follows` line with a party writes none;
  - for each distinct production order its lines name, the order's notice row: 1, plus its inbox row when the base
    does not hold it (the base holds every cycle order's inbox).

  A line that turns out to be at its target still counts, so the count does not depend on values.
- **A page** covers the valued lines from the cursor on, in that order, while its names fit in its budget. It always
  covers at least one line, unless none is left.
  - It reads the current values of its own lines only and posts their changes, target minus current. A line already at
    its target posts nothing.
  - Targets are computed for all lines from c and the quantities, as today, so cumulative rounding does not depend on
    where the pages split (E76).
  - A page with no change commits the cursor only: no `CA` number and no entry.
- **The cursor** is the number of valued lines covered so far; today it is the number of changes posted. The derived
  command id still includes it, so each page has its own id and a redelivered page is a duplicate. The XML
  documentation of `CostCycleSettled.Cursor` and `CostCycleState.Cursor` says so, and the reference is regenerated.
- **The final block** is posted together and never split:
  - the cycle orders' differences (fallback), with a notice to each order;
  - the streams' rests and the `cost-cycle-stream` rows (with C3's marks);
  - the re-take of the costed lines after the period (MF226). A line after the period is costed when its version is
    at or below the stream's cost position (`CostState.Position`, in the base), so the run knows which lines the
    re-take covers without reading them.

  The final block's names are counted as a page's: for each re-taken line its two rows and, for a sale, its COGS
  record; a notice row for each distinct order it notifies. The stream rows are in the base.
  - It goes on the page that covers the last valued line when its names still fit in that page's budget.
  - Otherwise it goes on a page of its own after that one, which covers no line. The cursor then equals the number of
    valued lines and stays open until that page runs, so the close is refused with reason `posting` until then.
  - With no valued lines at all, the first page is the final block alone.
  - The cursor is null after the final block.
  - Today a page of 1,000 changes can end inside the rests and differences. The stream rows are saved only on the last
    page, so the next page posts those rests again. The final block removes that gap for new settlements.
- **No page of a period while an earlier one has a page left.** A run of period P is refused
  `cost.cycle-previous-unsettled` (args `period`) while the settlement of an earlier open period of the cycle is
  current and has a page left (status `posting`), also with `useFixedValues: true`. The fallback still settles on an
  earlier period that is missing or stale (MF262); it only waits for pages already under way, which move the lines
  that P's start values and re-take depend on. The worker sends the oldest period first, so it never meets this
  refusal.
- **Lines before the cursor are not read again.** Their values change only:
  - through a page of the same settlement;
  - through an input that changes P's fingerprint, which restarts the pages at line 1 against current values (MF264);
  - through the re-take of an earlier period's settlement. That run first changes P−1's settlement, so P's fingerprint
    (which holds P−1's) changes and P restarts. Under the fallback with P−1 stale, P restarts once P−1 is settled
    again, and P cannot close before that.
- **A cursor stored before this change** counted changes, which is never more than the lines its pages covered. The
  next run clamps it to the number of valued lines, resumes at that position, covers again lines already at their
  target (they post nothing) and goes on (MF335). No migration. A settlement that already posted a rest twice under
  the old rule is not repaired by this.
- **A page that is refused** writes nothing and leaves the cursor where it was, whatever the reason: the footprint
  limit, a conflict that reruns it, a period closed meanwhile. The close stays refused with reason `posting`, and the
  next run continues from the same cursor.
- **Simulate** runs the same code. Simulating the worker's command at a cursor gives exactly that page's events,
  entry, cursor and footprint, and writes nothing.
- **Test option.** The budget can be replaced by a fixed number of names through a Manufacturing module option set at
  registration. It is for tests only, never a mutable static, and the product never sets it.

### C3. Scan marks on the stream rows (decision 100)

Each `cost-cycle-stream/{company}:{item}:{location}:{period}` row also stores:
- `scanVersion`: the highest movement version of the stream that its run read, which was the last one existing then;
- `laterVersions`: the versions up to `scanVersion` of the movement rows dated after the period's end, ascending;
- `scanNotice` and `laterNotices`: the same for the stream's applied cost notices, by number.

When the previous period's row of a stream has these marks, the system reads only the movement rows in
`laterVersions` and those above `scanVersion`, and the notices in `laterNotices` and above `scanNotice`. It processes
them in ascending version (or number) order, as the scan from 1 does. Without that row, or with one written before
this change, it reads from version 1 and notice 1, as today.

**Why this is exact.** Movement rows and notices never change and are numbered in commit order. Every row dated in
the period or later either existed at the previous period's last run, and is then listed, or came after it, and is
then above the mark. This holds whether that period is settled, stale or closed.

C1's start value rule does not change: with the previous row, the start is its closing values. The row is an internal
record, not part of the contracts, and its marks hold numbers only, no personal data.

A dropped stream writes no row (C1), and a marks-only row for it would not help. Without a previous row, its next
period's start value is the sum over its history, which needs every row from version 1 anyway. So a period after one
in which a member was dropped reads that member's history (*Known limits*).

### C4. `cost.adjust` batches of 500 lines (decision 101)

This amends `costing.md`, "The batch", "The loop" and COST34:
- A batch ends at the movement that would take it past **500** lines (was 1,000).
- The worker's `toVersion` is at most `fromVersion` + 499 (`CostingWorker.MaxBatchMovements` follows
  `CostAdjustment.MaxBatchLines`).
- A stock stream's notice run applies at most 500 notices too: `cost.adjust` uses the same limit. Since #1005 that is
  500 lines of notices. A production order's notice run (`production.adjust-cost`, `CostNotices.Unapplied`) stays at 1,000
  (*Known limits*).
- Documents have at most 500 lines, so a movement is still never split; a 500-line document is a batch of its own.
- Since #943 a batch also ends before a movement for which there may be too few names left: 11 for each of its lines, and 600 for
  the rest of the batch. A line with one layer needs at most 11: when it reverses the return of a FIFO item, and return and
  shipment are documents of their own. 455 of these on one day used to be refused `kernel.plan-too-large` for good.
- Since #1020 it also counts the layers. Before, five issues of 500 pieces that had come one by one were refused for good when they
  were booked on one day, and so were their five reversals when freight had been added to the pieces.
  - *Goods that leave* need two names for each layer they can leave: the oldest ones, or the smallest ones when the item has lots or
    serial numbers, because its lines name their goods. Such a line looks at every document that opened a layer, so those that the
    batch has not read yet count too.
  - *Goods that come back* need two names for each layer they were taken from. With a late cost they need more: the take is found by
    halving among all takes of the layer, and every other document that brought goods of the same line back is read.
  - *A freight or a price difference* does not join a batch that has touched more than 2,500 names. A late cost goes on to a whole line
    before the batch can stop, and each return of that line's goods needs three names.
- *Known limits (#1020).* Some batches are still refused:
  - A document whose goods leave more than about 2,500 layers of an item at a location, because a document is never split. So is its
    reversal when the goods had a late cost.
  - Each line that takes goods of an item with lots or serial numbers, while more than about 5,000 documents have layers open there.
  - A late cost on a line whose goods came back on more than about 1,600 documents. From about 800 it depends on what the batch passed
    on before that line.

A costed line touches about four names, so MF264's 10 Dec batches touch about 2,000 each, against 4,006. Batch
boundaries change no value (COST33: the same movements in other batch boundaries change nothing), so running cost
adjustment twice still changes nothing, and a replay is identical. A history that posts adjustments in several batches
on one date gets more `CA` entries, one per batch.

### Scenarios

Givens: **MF264's history** (13c). This is G-CYC with GR-50 SOLVENT 2,600 l lot S-1 × 2.00 on 1 Dec, MO-50, MO-51 and
MO-52 as G-CYC, and five issue documents on 10 Dec, each of 500 lines × 1 l of S-1 at PLANT. November is closed, and
c_SOLVENT = c_SPENT = 523/260.

Its 2,506 valued lines, in the rounding order:
- SOLVENT/PLANT: MO-50's consumption (2 Dec), S-2 from MO-51 (5 Dec), MO-52's consumption (6 Dec), then the 2,500
  issues (10 Dec);
- SPENT/PLANT: SP-1 from MO-50 (3 Dec), MO-51's consumption (4 Dec), SP-2 from MO-52 (7 Dec).

GR-50 is the only external line. Each of the six order lines costs 2 names, and each of MO-50, MO-51 and MO-52 one
notice row on every page that covers one of its lines. An issue costs 2 names.

B is each run's base (C2). The figures below use B = 60, about what MF264's runs read today besides the lines, so the
budget b = max(2,000 − B, 500) is 1,940. **The exact page boundaries are asserted with the budget fixed through the
module test option** (1,940, or 500 for MF341), never derived from a measured B. With the product's budget the tests
assert only the run count, that each page's names are at most its budget and the next line would not fit, and the
footprint bound. The run counts hold for the exact ranges of B stated, computed with C2's count.

The in-memory seams for given state are `InMemoryKernel.Seed(stream, events)` and `InMemoryKernel.SeedRecord(record,
state)`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| MF331 | MF264's history, the workers caught up | The worker's `cost.settle-cycle` SOLVENT 2026-12 until the cursor is null, each run simulated first | Run 1 covers the three SOLVENT order lines and issues 1 to ⌊(b − 9) / 2⌋: with B = 60, issues 1–965 (9 + 1,930 = 1,939); cursor 968. Run 2 covers the next ⌊b / 2⌋ issues: 966–1,935 (1,940); cursor 1,938. Run 3 covers issues 1,936–2,500 and SPENT/PLANT's three lines (1,130 + 9 = 1,139) and the final block (no re-take); cursor null. Three runs for every B up to 327. Each run posts one `CA` entry. Each simulation gives the same events, entry, cursor and footprint and writes nothing. Each run's footprint is at most 2,000 plus its entry's own names; of the `inventory.cost-movement` and `inventory.cost-cycle-line` rows, its recorded reads hold those of its own lines and GR-50's only. The values are E76's: the issues total round(c × 2,680) − round(c × 180) = 5028.84, SOLVENT/PLANT closes 0 l at 0.00, three entries. A fourth run is `cost.cycle-up-to-date` |
| MF332 | MF264's history, but instead of the five issue documents four shipments SH-61 to SH-64 to C1 on 10 Dec, each of 500 lines × 1 l of S-1 (2,006 valued lines) | The worker's runs | c is still 523/260: Q and K do not depend on the outbound lines. Each shipment line costs 3 names (its two rows and its COGS record). With B = 60: run 1 covers the three SOLVENT order lines and shipment lines 1–643 (9 + 1,929 = 1,938); cursor 646. Runs 2 and 3 cover ⌊b / 3⌋ = 646 shipment lines each (644–1,289, 1,290–1,935); cursors 1,292 and 1,938. Run 4 covers shipment lines 1,936–2,000 and SPENT/PLANT's three lines (195 + 9 = 204) and the final block; cursor null. Four runs for every B up to 494. Four `CA` entries. The shipments were costed at the pool's 2.00 (4,000.00); settled they total round(c × 2,180) − round(c × 180) = 4385.15 − 362.08 = 4023.07, so the entries move 23.07 from SOLVENT's inventory to COGS with C1, and `cogs.adjustments` lists 2,000 adjustments. SOLVENT/PLANT closes 500 l at round(c × 500) = 1005.77 |
| MF333 | MF331's runs | `period.close` December after run 1 and after run 3, each simulated first; then the same with GR-50 of 10,100 l and twenty issue documents (10,000 issue lines; c = 2023/1010), settled to the end | After run 1 the close is refused `cost.cycle-unsettled` (reason `posting`); after run 3 it commits. The simulation gives the same outcome and footprint. The close's footprint is at most 150 names, not counting the `inventory.cost-posted` rows, and exactly 256 of those (#771; decided by lead, 22 Dec 2026, so that postings of different items rarely wait for each other); it was 5,098 before #788. Of the `inventory.cost-movement` and `inventory.cost-cycle-line` rows, its recorded reads hold GR-50's only. With 10,000 issue lines the close's footprint exceeds the 2,500-line close's by the 15 more movement rows only: the close grows with the documents of the period, not with their lines |
| MF334 | MF331 after run 1 | (a) PostgreSQL, two kernels over one store, one with `MaxPlanFootprint` 1,500 and one with the default (the in-memory kernel's option is fixed at construction): run 2 on the first, then the same command id on the second. (b) PostgreSQL: after run 1, GR-56 SOLVENT 10 l × 2.00 dated 2 Jan and an issue of 1 l dated 3 Jan are posted (SOLVENT/PLANT is empty at 31 Dec); run 2 and the worker's batches for them run concurrently, many rounds; then the remaining runs and the workers. (c) MF262's givens with the page budget set to 10 names by the test option: November's settlement run once (a page left); then `cost.settle-cycle` SOLVENT 2026-12 with `useFixedValues: true` | (a) Refused `kernel.plan-too-large` (`command` `cost.settle-cycle`, `limit` 1,500). Nothing is written, the cursor stays where run 1 left it and the close is still refused with reason `posting`. The second kernel then commits run 2. (b) One of the two reruns. At the end every value equals a serial run's to the cent: the January lines are re-taken once, in the final block (MF226, E76). (c) Refused `cost.cycle-previous-unsettled` (args `period` 2026-11), nothing written. Once November's pages are done, the same command commits with basis `fixed` (MF262) |
| MF335 | (a) MF331 after run 1, with the `cost-cycle` record's cursor set to 600 through `SeedRecord`, as a cursor counted by changes before #788 can lag the lines covered. (b) MF331 after run 3, with the cursor set to 2,510 (an old cursor inside the rests) | The worker's runs | (a) Run 2 covers lines 601 to 600 + ⌊b / 2⌋ (601–1,570 with B = 60): lines 601–968 post nothing and the others post their changes. Run 3 covers lines 1,571–2,506 (933 issues and SPENT/PLANT's three lines, 1,875) and the final block. Every value equals MF331's. (b) The cursor is clamped to 2,506 and the next run is the final block alone: the rests are already posted, so it posts nothing and saves the stream rows; cursor null, then `cost.cycle-up-to-date`. Every value equals MF331's |
| MF336 | MF220, except that GR-51 (dated 5 Jan) is entered on 30 Dec, before the worker settles December on 1 Jan | December's settlement; the January settlement; `period.close` January. Then the same with December's stream rows replaced through `SeedRecord` by rows without marks, as rows written before #788 | December's SOLVENT/PLANT row records `scanVersion` (its last movement version on 1 Jan) and `laterVersions` [GR-51's version]; SPENT/PLANT's lists none. The January settlement's and the January close's recorded reads hold GR-51's movement row and the rows above the marks, and no movement row of SOLVENT/PLANT or SPENT/PLANT dated in December. January's values are MF220's: c_S = 109/50, c_SP = 67/30, SPENT/PLANT closes 144 l at 321.60. Without the marks the reads start at version 1, and the values and the fingerprint are the same |
| MF337 | MF264's history with GR-50 of 3,100 l (c = 623/310; SOLVENT/PLANT closes 500 l at round(c × 500) = 1004.84). Before the settlement, GR-55 SOLVENT 600 l × 2.00 dated 2 Jan and two issue documents dated 3 Jan (500 and 100 lines × 1 l), all costed (their versions at or below SOLVENT/PLANT's cost position) | The worker's runs | B grows by the three January movement rows: 63, so b = 1,937. Run 1 covers the three order lines and issues 1–964; run 2 issues 965–1,932. Run 3 covers issues 1,933–2,500 and SPENT/PLANT's three lines (1,136 + 9 = 1,145), but not the final block: its re-take covers GR-55 and the 600 January issues, 601 lines of 2 names (1,202), and 1,145 + 1,202 > 1,937. So the cursor is 2,506 and still open, and the close is refused with reason `posting`. Run 4 is the final block alone: the rests, the stream rows and the re-take of the 601 lines from the settled pool; its footprint is about B + 1,202; cursor null. Every value equals the one-page settlement of MF338 |
| MF338 | Property (in memory, and on PostgreSQL with concurrent workers as MF226). Random histories of: member receipts, consumptions, returned outputs, cycle outputs, non-cycle outputs and co-products of cycle orders, issues, shipments and their returns, transfers between member streams (also across the month's end), bin moves, output reversals that cancel a cycle output of the period, charges, a member with no stock and no inbound (dropped), also one with an issue dated in the period that was posted after a receipt dated in the next period (a dropped stream with an outbound line, whose source lines take its current value), rows dated after the period, and the fallback with floored streams. Left out until #793: a transfer between member streams dated after the period that the worker costs before the settlement (a bug from before #788: the re-take keeps its value from the pool before settlement). The page budget is set by the test option to a random value from 3 to 2,000; between pages there are random worker batches and postings dated after the period | Settle until the cursor is null | Every line's value, every entry's total per account, party, cost object and stock reference, every stream row and rest, and every balance equals the settlement of the same final history with an unbounded budget (one page). After every page each member stream's inventory in the ledger equals its pool. A further run is `cost.cycle-up-to-date` |
| MF339 | Property (in memory): MF338's histories, settled partly or not at all | Build each period's system with C1's reads and with every line's value read (the build before #788); settle each in one page under each build | The same fingerprint and the same status: `settled`, `stale`, `not-run`, `singular`, `negative`, `previous` or `posting`. The close blocker gives the same errors and args, and `cost.settle-cycle` the same refusals. The two one-page settlements give the same targets, changes, rests and stream rows (marks aside). So a settlement committed before #788 keeps its status, and C1 changes no amount |
| MF340 | (a) COST34's givens: a receipt of F 3,000 × 2.00 and 2,500 one-line issues of F 1 on 10 Nov at SHOP. (b) A receipt of F 1,000 and two issue documents of 500 lines on 10 Nov. (c) MF264's history with the workers held until all five issue documents exist | The worker runs | (a) Batches 1–500, 501–1,000, 1,001–1,500, 1,501–2,000, 2,001–2,500 and 2,501–2,501, each its own `cost.applied`; every adjustment 0.00, no entries, position 2,501. (b) Batches 1–1, 2–2 and 3–3: one more line would make 501. (c) SOLVENT/PLANT's 10 Dec documents are costed in five batches of one document each; each batch's footprint is at most 2,100 (4,006 today), and every value equals that of 1,000-line batches |
| MF341 | MF264's history, but the 2,500 issues are 2,500 single-line issue documents on 10 Dec. A limit scenario: it records the figures and, like #318's limit tests, is not part of decision 17's measurement | The worker's runs; `period.close` December after the last | B grows by the 2,495 more movement rows (about 2,555), so the budget is the floor, 500. Run 1 covers the three SOLVENT order lines and issues 1–245 (9 + 490 = 499); cursor 248. Runs 2 to 10 cover 250 issues each (246–2,495); run 11 covers issues 2,496–2,500, SPENT/PLANT's three lines and the final block. Each run's footprint is about B + 500 (about 3,060) and the close's about 2,580; the test records both, and those of the cost batches of the 10 Dec documents. Every value equals MF331's |

### Tests changed

- **None for C1–C3.** MF264 (both tests in `CycleLateCostTests`) and E76 (`CycleReviewTests`, and the PostgreSQL
  E76/MF226 test) keep their givens and assertions, and pass as they are:
  - MF331 has three pages, one entry per run, the cursor open after runs 1 and 2, and up to date after run 3;
  - pages split elsewhere than at 1,000 changes, which E76 allows;
  - MF214 and MF225 keep their fingerprints (C1).
- **C4 changes two approved tests** (needs `villem-approved`):
  - `BatchTests.COST34_batches_end_at_1000_lines_without_splitting_a_movement` takes MF340 (a)'s six batches;
  - `BatchTests.COST34_a_movement_that_would_take_the_batch_past_1000_lines_starts_the_next_batch` takes MF340 (b)'s
    three.
  - COST34's row in `costing.md` reads "batches of 500 lines". A DemoData test that pins a `CA` number or count of
    cost adjustments is a C4 change too, if one exists.
  - A test that applies more than 500 notices to one stock stream in one run would change too. A search of the
    Inventory and Manufacturing tests found none; the test author checks again.
- **C3 changes one approved test** (needs `villem-approved`): `M3bPropertyTests.P2` compares the stream rows of two
  histories posted in different orders. Their scan marks (`laterVersions`, `scanVersion`, `scanNotice`,
  `laterNotices`) differ by construction, so P2 compares the rows without the marks; every other field still has to
  be equal.
- **New tests:** MF331–MF341, in new test classes (`tests/NewDay.Modules.Manufacturing.Tests/M3b/` and the
  Inventory batch tests). The page budget and the footprint limit are test options, never a change to the product's
  defaults.

### Known limits (follow-up)

After this amendment a cycle's plans no longer grow with the lines of a period, and the close no longer grows with the
lines after it. They still grow with:
- **The movement rows the scan reads**: 1 name per row (document) of a member stream dated in the period, and per row
  posted since the previous period's mark (rows of the next month already posted when the period is settled or
  closed), in every run and in the close. In MF341, 2,500 single-line documents give a close of about 2,580 and pages
  of about 3,060. MF341 is a limit scenario outside decision 17's measurement. With the 500-name floor, pages pass
  2,500 names once B is above 2,000, about 1,950 single-line documents a month. From about 4,400 the pages are refused
  `kernel.plan-too-large` for good, and from about 4,900 the close is too. A per-stream month index (*Alternatives rejected*) is the fix if a
  company comes near this.
- **External inbound lines in the period**: 2 names each, in every run and in the close. About 1,200 receipts of
  members in one period of one cycle reach 2,500.
- **Cycle orders of the period**: about 4 names each (production cost state, the next production movement row, the
  inbox, a notice), in every run and in the close.
- **A period whose previous period has no stream row** reads the members' whole history: one name per movement row and
  notice, two per line before the period. This is the case for the cycle's first period, a period after one without
  cycle activity or in which the member was dropped (C3), and the first open period after #788 is deployed.
  - The worst case is a **new cycle over members with a long history**: a recovery BOM certified for an item that has
    moved for years (MF261). Its first settlement and its first close read every line those members ever had, and can
    be refused `kernel.plan-too-large`.
- **Transfers between member streams after the period** (#793, a bug from before #788): if the worker costs one
  before the settlement, it keeps the value from the pool before settlement, because the re-take does not
  re-cost a transfer-out. The result then depends on when the worker ran. The fix needs a decision on re-taking
  such transfers.
- **The re-take in the final block**: 2 names per costed line of a member stream dated after the period (3 for a
  sale), when the final block runs.
  - From about 1,000 such lines the final page passes 2,000. From about 2,400 it is refused `kernel.plan-too-large`,
    leaving the close refused with reason `posting`.
  - The worker settles on the first day after the period. So this needs a period that goes stale late in the next
    month (a late charge, as MF219) on a busy member.
- **The blocker's look-back**: when a period has no settlement, the blocker builds the system of each earlier open
  month (at most 24, E79).
- **Not measured here**: a production order's notice run of up to 1,000 (`CostNotices.Unapplied`). It does not occur in
  our tests at that size. `cost.adjust`'s forwarding was measured for #1005: a batch of several layers, or of a long
  notice, touched over 5,000 names, and now stops at 2,500 (*Forwarding is paged*).
- **A cent can depend on when costing ran** (#1066, an open fault, not a rule; the promise "the same costs to the cent" stays). The cost
  of a part taken from a FIFO layer that got a later cost is rounded in two pieces, before the later cost and for it, so one that is
  taken after both can be a cent apart. The total is right. Measured: 2 of 1,000 random histories, one cent each. MF364's
  comparison allows that cent, and only there.

A follow-up issue, filed with the implementation, covers:
- the start value of a period without a previous stream row (new cycles over long-history members);
- the re-take's paging;
- the bound on movement rows, external lines and cycle orders.

Until then, a plan above the limit is a typed refusal that the preview shows (period-close decision 17), never a
crash.
