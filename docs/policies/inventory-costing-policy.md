# Inventory costing policy

> **Kokkuvõte (eesti keeles).** New Day hindab varusid IAS 2 ja RTJ 4 "Varud" järgi soetus- või tootmismaksumuses,
> kuid mitte üle neto realiseerimisväärtuse. Kaubad on hinnatud FIFO, kaalutud keskmise või individuaalse maksumuse
> meetodil; standardmaksumus on mõõtmistehnika, mille standardeid vaadatakse üle vähemalt kord aastas. Toodangu
> maksumusse kuuluvad otsesed materjalid, otsene töö, masinatöö ja tootmise üldkulud; püsiüldkulud jaotatakse
> tavapärase tootmisvõimsuse alusel ega ületa kunagi tegelikke püsikulusid. Ebatavalised kaod, ladustamine, haldus- ja
> müügikulud on perioodi kulu. Hälbed ja hilised kulud arveldatakse perioodi kaupa; lõpetatud kandeid ei muudeta. Iga
> summa on seletatav (`explain`, `CA`-kanded, partii jälgimine).

**Scope.** Goods bought for resale, materials, work in progress and finished goods of a company using New Day. The
rules below are what the system does; the spec `docs/specs/manufacturing.md` (*Accounting policy*) maps each one to
the mechanism and its scenarios. References are to IAS 2 *Inventories*; RTJ 4 "Varud" follows IAS 2 in these points.

**Measurement.** Inventories are measured at the lower of cost and net realisable value (IAS 2.9). Cost comprises the
costs of purchase, of conversion and other costs incurred to bring the goods to their present location and condition
(IAS 2.10, 2.15). Purchase cost includes the price, duties, non-recoverable taxes, freight and handling, less trade
discounts (IAS 2.11); late freight and price differences are added to the goods that carried them.

**Cost formulas** (IAS 2.23–27), chosen per item and the same for items of a similar nature and use (IAS 2.25–26):

| Item type | Formula |
|---|---|
| Interchangeable goods and materials | FIFO or weighted average (moving; periodic inside production cycles), IAS 2.25, 2.27 |
| Serial items, goods made for a specific order | Specific identification (IAS 2.23) |

**Standard cost** is a measurement **technique**, not a cost formula, used where its results approximate cost (IAS
2.21). Standards reflect normal materials, labour, efficiency and capacity. They are reviewed at least once a year and
revised by a new cost version whenever the variances are material. Variances (usage, material cost, labour and
machine rate and efficiency, overhead, subcontracting) are settled to the P&L per order and period; purchase price
variances post at receipt and invoice.

**Changing a formula.** A method locks once an item has moved; the only change offered is average → FIFO, a change in
accounting policy (IAS 8.14) whose reason the command records (IAS 8.29(b)). When its effect is immaterial it is
applied from the change date (IAS 8.8). When material, the company determines the effect from New Day's FIFO value at
the change date and adjusts opening retained earnings (IAS 8.22); New Day posts it with the change, which is then
dated on the first day of a financial year. New Day does not restate comparatives: when the effect is material, the
company restates them in its financial statements outside New Day, using the FIFO values at the earlier dates that
New Day's effect query provides. Choosing FIFO
because an item's use changed (it became a manufactured output) is not a change in policy (IAS 8.16(a)).

**Production cost** (IAS 2.12) includes direct material, direct labour, machine time, variable production overhead on
actual use, subcontracted operations, and fixed production overhead. **Expensed, never in stock** (IAS 2.16): abnormal
waste of material, labour or machine time (consumption above the BOM's scrap and tolerance), storage that is not part
of production, administrative overhead and selling cost. Labour, machine and variable overhead rates are reviewed
periodically; a material over-absorption is removed by revising the rate.

**Normal capacity** (IAS 2.13). Fixed production overhead is absorbed at a rate based on each work center's normal
capacity hours per month. Each month the units' share is capped at the fixed overhead actually incurred: absorbed =
min(rate × actual hours, actual fixed overhead × actual hours ÷ max(actual hours, normal hours)). Unabsorbed overhead
is expensed in the period; in a high-volume month the amount per unit falls, so inventory is never above cost.

**Joint products and by-products** (IAS 2.14). Joint cost is allocated on a rational and consistent basis chosen per
BOM: relative sales value (a versioned price list), a physical measure, or a fixed ratio. By-products, scrap and
remnants that are immaterial are measured at a fixed value (their net realisable value, 0 if none), deducted from the
joint cost; the fixed values are reviewed periodically, and a by-product that is not immaterial is treated as a joint
product.

**Late costs** (IAS 8.36–37; IAS 10.9(c)). An invoice, freight or subcontract charge that arrives after the goods moved
is a revised estimate of their cost: it follows the units that carried it into stock, WIP or cost of goods sold,
dated in the current open period. Closed periods and posted entries are never changed; COGS adjustments for earlier
sales are reported as their own line. The year end stays open until the purchase and charge invoices for it are in,
or it is reopened, because such invoices are adjusting events. Production cycles (mutual consumption) are settled
exactly per period; late costs go to the next open period's settlement.

**Expense recognition.** The carrying amount of goods sold is expensed when the revenue is recognised, and write-downs
in the period they occur (IAS 2.34); unallocated fixed overhead (IAS 2.13) and abnormal amounts (IAS 2.16) are expensed
as incurred.

**Net realisable value** (IAS 2.28–33). Write-downs are a separate amount beside cost, on standard items too, assessed
at each period end and reversed only by a new assessment, never above original cost (IAS 2.33). A cost change or a
cycle settlement never overwrites a write-down. They are delivered by #445 before any stock pilot's year end. Goods
made under a contract satisfied over time (IFRS 15.35–37) are contract costs in Projects, not inventory.

**Audit trail.** Every value can be explained: `explain` shows how a stock, WIP or COGS amount was built from its
movements and rules; every revaluation is a `CA` entry linked to its source; lot trace shows forward and backward
which receipts went into which outputs and shipments. Each change of a standard, rate or rule is versioned.

*IAS 8 references are to the text before IFRS 18; from 2027 IAS 8 is renamed and some paragraphs move, so they are
re-verified when a company first reports under IFRS 18.*

---

Reviewed against IAS 2 / RTJ 4 by the orchestrator under Villem's delegation (4 Dec 2026). Each company using New Day remains responsible for adopting its own accounting policy.
