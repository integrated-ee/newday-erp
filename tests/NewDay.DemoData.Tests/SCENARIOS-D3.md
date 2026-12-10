# D3: manufacturing-company@1 (#583)

Written by the test author from `docs/specs/demo-data.md` (4b, 1.2, 1.4, 2.5, V16–V19, DD100–DD120), before any D3
implementation. "The small manufacturing run" is spec 9's (seed 583, Start 1 Sep 2026); most tests read one shared run
(`ManufacturingRunFixture`), the local ones `LocalManufacturingRunFixture` (parallel 8), DD106 the January run
(`JanuaryRunFixture`). Golden data is in `Kit/Manufacturing.cs`. The public surface is D2's (SIGNATURES.md); D3 adds none.

| DD | Test (file) | What it proves |
| --- | --- | --- |
| DD93 (manufacturing half) | `ManufacturingApiTests` | only `ProductionCostingService` stopped: `demo.costing-timeout` naming the first consumed order and `production.cost-pending`, after ≥ 120 s, nothing after that day's stock stage |
| DD100 | `ManufacturingSetupTests` | PLANT without bins, no SHOP; work centers and rates exactly as 4b.4; OH rules; BOM and routing V1 per made item, certified, frames first, desk/frame/other line rules; STD-2026 set, rolled up from products, activated at Start; planning parameters and EUR sourcing; setup order of 4b.3 |
| DD101 | `ManufacturingPlanningTests` | 14 MRP days; set `MRP-{date}`, scope, horizon 28, basis, note; save + accept in one owner plan; acceptance POs issued by the agent in the next plan |
| DD102 | `ManufacturingProductionTests` | release on start date, one consumption with every line, time per operation (≤ 14 h, ratio 0.90–1.20), output = quantity on last time day, close next working day; frame output before a desk's consumption |
| DD103 | `ManufacturingInvariantTests`, local, standard | V16; 1520 referenced per order, 0 for closed orders, > 0 at Today and at end Sep/Oct with an order consumed-not-output |
| DD104 | same | V17; settlements per closed order; 4050 per order = settled (one sign); usage, efficiency, material cost non-zero |
| DD105 | `ManufacturingInvariantTests`, `ManufacturingLocalTests` | production costing only `manufacturing.costing`, `cost.adjust` only `inventory.costing`; V14; no close refused; same ids on local |
| DD106 | `ManufacturingJanuaryRunTests` | quotas 49/25; M0 first on 2 Jan; rates +4 %, sourcing +3 %, STD-2026 activated with previous STD-2025; SV on 4080; December releases keep STD-2025 |
| DD107 | `ManufacturingProductionTests` | one reversal, 15 Oct, first consumption of the day, one line exactly doubled, reason "Wrong quantity keyed"; the reversal a plan of its own, the right consumption the next stock plan that day (DME12) |
| DD108 | invariant, local, standard | V11 (1500 and 1530 separately), V12, V13, V15 |
| DD109 | `ManufacturingStoryTests`, `ManufacturingStandardRunTests` | product/accessory quotas per month (40/20, 2,390/1,062), plus exactly one forced back order in the accessories (DME3), never mixed; small and standard ranges; standard financial shape (small: WIP row only, DME5) |
| DD110 | invariant, local, standard | smoke and key figures; draft, released and closed orders; reservations |
| DD111 | `ManufacturingStoryTests` | forced shortage (tie: lowest item number, DME9); abnormal loss on 4070 in November; trading story dates; returns at their shipping location (DME14); every 4th purchase order across all, in creation order, split (DME13) |
| DD112 | `ManufacturingProductionTests` | no cost-applied after close; component invoices EUR, no difference |
| DD113 | determinism (memory 1/8), local, api | equal fingerprints and saved sets; api waits after every stock stage |
| DD114 | `ManufacturingStandardRunTests` | < 10 min, 5,000–8,000 plans, 35,000–50,000 steps |
| DD115 | `ManufacturingPlanningScopeTests` (memory), `ManufacturingLocalTests` (local), `ManufacturingApiTests` (api) | memory and local: add-on `planning-scope@1` adds 17 made items with planning parameters, so the scope has 21 products (DME4): `demo.planning-read-refused` carrying `query.parameter-invalid` on `itemNo`; api: the route answers 400. No save, nothing after the read on Start's first day |
| DD116 | `ManufacturingStandardRunTests` | DESK-140 V2 on 4 Nov 2025 with TRAY-01, V1/V2 by start date, V1 closed 2 Jan 2026 with V1 orders open |
| DD117 | planning, production, local | V18 from the log (follow-ups, owner, same plan, item/qty/due date; each follow-up in `planning.accepted-orders` with its set and order number; every order's `sourceRef` names the set, DME16); V19 |
| DD118 | `ManufacturingProductionTests` | PLANT count: quarter q = 2 of components, less open reservations, no made item |
| DD119 | `ManufacturingModuleTests` | catalog order, default name, manifest names the scenario and no module (DME1); trading baseline `TradingPlanBaseline`, pinned by the D3 implementer from D2's merged main (DME2) |
| DD120 | determinism (memory), api | rerun duplicates incl. rebuilt save-and-accept plans; api: no `planning.proposals` read before the first new plan, every stored set read |

Errata DME1–DME16 (spec 4b.11) are applied. Also: DD100 vendors are trading's 10 plus 3 (DME8); the usage draw is exact
(whole units half away from zero, at least 1; DME10); the MRP note is pinned to the invariant culture (DME6).
