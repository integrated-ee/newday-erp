# ADR 0034: Manufacturing: continuous attribution, costing part C, standard cost, settled cycles, order-level genealogy

Status: proposed with `docs/specs/manufacturing.md` (#150 #151 #152); accepted when Villem approves the spec. Date:
2026-12-04. Builds on the inventory, costing and orders specs and ADRs 0032 and 0033. Villem's scope decisions and
requirements of 4 Dec are logged on #194; decisions marked (Villem) are his.

**Context.** The design doc decides:
- manufacturing cost has the elements material, labour, machine and overhead, with overhead by rule (material %, per
  hour, per unit);
- standard cost is a costing method with versioned standards; finished goods are received at standard and variances
  are posted;
- actual-cost production follows the consumed cost into WIP and from WIP to output (`follows`), and a revaluation
  follows only the movements that consumed the changed cost and never loops back;
- the invariant WIP = value of open production orders.

It does not decide:
- how a long order with partial output values each unit before the order closes (Villem, 4 Dec);
- how cost changes reach units that were already transferred, consumed or sold, exactly and independent of timing;
- what "valued at standard" means to the cent, and which variances exist;
- what happens when production graphs contain cycles, co-products or by-products;
- how subcontracting, late landed costs and lot genealogy are recorded.

**Decisions.** The spec's *Decisions* section has all 90 with reasons (53–90 and the marked amendments are the orchestrator's
from the re-review and verification review of PR #490); these are the ones that shape the code.

1. **Continuous attribution; the WIP test is restated** (Villem). Each output takes its share out of WIP when it is
   posted: direct costs to the named unit (serial or lot), shared costs by planned share or equivalent units, mixed on
   one order. Shares are cumulative, shared_k = round(C × S_k / D) − round(C × S_{k−1} / D), so the last unit takes the
   remainder. The invariant becomes "WIP = cost charged to open orders not yet attributed to output". The design
   doc's *Actual-cost production* row and *Tests* line change on approval.
2. **A new module, `NewDay.Modules.Manufacturing`** (work centers, BOMs, routings, production orders, cost versions,
   subcontracting). Inventory owns standard and specific costing, costing part C and the lot trace, so a reseller
   can use them without manufacturing.
3. **Journal lines gain a generic cost object reference**, `CostObjectRef(Kind, Id)` (`JournalLine.CostObject`), as
   the stock reference of ADR 0032; production orders use kind `production-order`, and projects can use it later
   without a third module-specific kernel field. WIP per order is checkable and explainable.
4. **Standard value rule.** A standard item's stock is exactly round(Q × standard). Cent differences go to PPV for
   stated receipts and to the inventory adjustment account otherwise. PPV posts at receipt (order price − standard)
   and at invoice (invoice − order price); purchase returns post their difference to PPV with the vendor. The costing
   worker treats standard streams as pools with zero adjustments.
5. **Costing part C, one mechanism.** Beside part B's base value, FIFO and specific layers and production cost streams
   carry a revaluation channel R, forwarded to each take (a `cost-take` row) by cumulative share. Every change reaches
   an order as a cost notice applied once by inbox number; an output's base is its posted provisional; notice runs
   share one date; forwarding pages 1,000 takes per batch with a cursor. A posting dated before an order's last date
   is refused (`production.backdated`). Part B's results do not change. Specific costing is added.
6. **Late price differences forward for every method** (Villem, rule 2, M3): FIFO and specific items revalue the
   layer; average items use the receipt's virtual layer of the outbounds after it. The rule is a dated company setting
   (`inventory.set-late-cost-rule`); rows without a rule keep rule 1 (C2), so replay is identical (orchestrator).
7. **Outputs of actual-cost orders are FIFO or specific, never average, outside cycles and except `returned`
   outputs, which are fixed at posting like by-products (orchestrator);** an average item can change to
   FIFO once with a reason (`item.change-costing-method`, reversible; a FIFO restatement only on the first day of a financial year,
   reversed with it; material effects on comparatives are restated outside New Day from the effect query). A reversed output is frozen at its posted
   provisional with R retracted. What the units its reversal took cost beyond that is the order's *reversal difference*:
   its outputs never share it, for that sent one cost round between the two costing workers without end. It is booked to
   the cost difference account when the order is closed (#910, the decision lead, 22 Dec 2026). Costs may arrive after close and go straight to the units; `production.cost-pending`
   holds the close until the workers have caught up.
8. **Cycles are allowed and settled** (Villem). The strongly connected components of the graph of non-standard items
   (Tarjan over sorted keys) are cycles; members are `average`; standard items and by-products cut them. Cycle outputs
   post at a provisional value; after the period, `cost.settle-cycle` solves the periodic unit cost of every **member
   stream (item, location)** exactly in rationals (transfers and `follows` lines are linear terms; streams with Q = 0
   drop out), rounds once (each stream closes at round(c × Q)) and posts the differences through `CA` in pages of
   1,000 lines, oldest period first (only open periods after the last closed one and from the cycle's recorded
   formation date; a fingerprint ignores rows and notices whose `sourceSettlement` is set). Rests, floor rests included,
   go to the stream's inventory adjustment account; a `fixed` basis taken only for ordering returns to `solved`. Singular and negative cases are typed errors; the `useFixedValues` fallback is
   total (returned outputs fixed too, negatives floored at 0) and refuses only when a fixed value is missing. Late
   costs go to the next open period; `cost.cycle-unsettled` blocks the close and reads the cycle orders through an
   index. SAP's Material Ledger iterates to convergence; this is exact to the cent. The per-stream, fallback, paging
   and ordering rules are the orchestrator's (re-review).
9. **Variances.** Eight types per element; usage and efficiency are computed, material cost and rate take the rest, so
   they sum exactly. Standard outputs credit WIP at standard; variances are shown continuously and **settled per order
   and period** for the delivered share, cumulatively and oldest first (`production.settle-variances`); the blocker
   `production.variance-unsettled` compares the order's input fingerprint with its last settlement's, from a pending
   index that keeps closed orders; decided by the orchestrator under delegation (review B1, re-review M1, M7).
10. **IAS 2 rules in the engine** (Villem): fixed overhead absorbed at normal capacity and capped at the actual fixed
    overhead, which the worker passes from the rule's expense accounts (IAS 2.13; cap by the orchestrator); consumption and hours above the allowance to an abnormal loss account (IAS 2.16); COGS
    adjustments of earlier sales reportable on their own (`earlierSale`). NRV write-downs stay in #445; goods under
    IFRS 15 over-time contracts belong to Projects. The policy is in `docs/policies/inventory-costing-policy.md`.
11. **Co-products and by-products.** Joint cost is allocated by sales value (a versioned price list on the BOM),
    physical measure or ratio; by-products are credited at a fixed value; over-output allowed on co-product lines and,
    within a tolerance, on standard BOMs. No unit-of-measure conversion (Villem, deferred). BOM alternatives model
    cutting patterns (Villem); a minimal landed-cost charge carries late freight through every stage.
12. **Lots and reservations** (Villem): lots carry dimension attributes (width, remaining length, thickness, weight)
    with ranges in lookups; production orders reserve material by item, location and optionally lot on the stock
    stream, and other outbounds are refused below the reserved quantity (`stock.reserved`).
13. **Subcontracting** is a subcontract line on a purchase order linked to an order's operation (slot
    `purchase.subcontract-link`). Receipt posts to WIP against GRNI, the invoice difference to WIP, and components
    move by transfer to the subcontractor's location.
14. **Genealogy is order level.** Trace-edge rows are walked depth-first with a stack cursor (depth ≤ 20, `repeat` and
    `cycle` marked), O(page) at any history size.
15. **Estonian pack v17 (M1) and v18 (M2), by nature:** v17 has 1520 WIP, 1530 finished goods (group PRODUCTS),
    4030 cost of products sold, 4040 PPV, 4050 variances, 4060 revaluation, 4070 abnormal loss, 4400 *Toodangu kulude
    kapitaliseerimine varudesse*, series MO, MP, SV and the PRODUCTS setups, each in the step of the module that owns
    it. v18 adds the by-nature pair: consumption of a GOODS item posts 4000 against 4400, its output the reverse,
    subcontract services 4000 against 4400; 4080 for PRODUCTS adjustment and revaluation; and the mapping of materials,
    labour and the change in inventories of finished goods and WIP (4030, 4050, 4070, 4080, 44xx), which foots with
    the balance sheet. Decided by the orchestrator under Villem's delegation (4 Dec 2026, #194); each company adopts its own
    policy.

**Consequences.**

- Kernel: `JournalLine.CostObject` (a contract change). Inventory: standard and specific methods, the average → FIFO
  change, part C rows (layer takes, cost lines, cost notices), rule 2, lot attributes, reservations, production
  movements, the trace. Costing: the worker learns standard pools, part C and cycle settlement. Orders: subcontract
  lines, the landed-cost charge and its credit memo, availability net of reservations. Finance: the close blockers
  (cost pending, variances, fixed overhead, cycles) and the `cogs.adjustments` read.
- Average items cannot be outputs of actual-cost orders outside cycles; such an item changes to FIFO first.
- Three design doc items change on approval (*Actual-cost production*, *Tests*, and "never loops back", which now
  holds outside cycles, which are settled instead).
- Deferred: planning and MRP (own issue), sales reservations, shared BOMs and phantoms, tenant-defined cost elements,
  elements on layers, lot status and quarantine, FEFO, scanners, potency, unit-of-measure conversion (Villem), other
  method changes, per-output genealogy, NRV write-downs (#445), the production-to-project link (IFRS 15).
