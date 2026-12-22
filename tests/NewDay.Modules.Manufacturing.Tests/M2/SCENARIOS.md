# M2 scenarios (#151): coverage and choices

Spec: `docs/specs/manufacturing.md`, sections 6–12, 7b, 7c, 16, 17. Every test file is in this folder; the kit is
`M2TestData.cs` (`M2Data`), `ManufacturingHarness.cs` (both workers to quiescence after every step, and the MF165
read/write-set check on every audit record), `PendingMembers.cs` and `Stubs/`. Proposed signatures: `SIGNATURES.md`.

Before the implementation every M2 test fails with `NotImplementedException` (a stub, a pending member, or the
production costing worker), `kernel.unknown-command` (on PostgreSQL), or, for the pack, "version 17". MF163 passes
already: the concurrent activation and receipt of a standard item is M1 behaviour, kept here as the row asks.

## Rulings on the open spec questions (orchestrator, 4 Dec 2026, logged on #194)

1. MF105's actual-cost half: closing with no good output posts everything to abnormal loss (4440), IAS 2.16(a);
   spec erratum E1. The tolerances in M's and K's givens (C8, C10) stay.
2. Material overhead on planned lines only (MF60, MF89): accepted (C3).
3. The reason-required code is exactly `kernel.reason-required`; spec erratum E2.
4. `production.cost-pending`'s date is the earlier of the first unprocessed movement and the inbox's `pendingMinDate`: accepted.
5. MF110 is checked after the settlement: accepted (C14).
6. MF112 needs a landed cost on a purchased layer (M3): it is in `ReturnedShare/ReturnedShareTests` (#919).

C1–C26 are accepted.

## Choices

- **C1** Stubs live in the test project (`Stubs/`); each type moves to `src/` (CS0436 makes a leftover an error). Members
  added to existing records are C# 14 extension members (read side) or `PendingMembers` helpers (constructor side).
- **C2** `production.release-order`, `production.change-order`, `production.close-order` and `production.reopen-order`
  carry a `PostingDate` (the movement rows need one; `production.backdated` compares against it).
- **C3** Material overhead percent rules apply to planned component lines only (ruling 2).
- **C4** The kernels run on a fixed clock of 31 Oct 2026, so the workers' "after the period's last day" sends never
  fire on their own; each scenario sends `production.settle-variances` and `production.settle-fixed-overhead` itself on
  the day the spec names. The close's at-once settlement (MF96, MF105) is the worker's reaction to the close.
- **C5** MF4: the givens close every month before November, so the rule is shown with a work center whose first rate
  is 1 Dec and a time posting on 15 Nov (`work-center.no-rate`, args `date` 2026-11-15).
- **C6** MF53: hours are recomputed from the routing (CNC 1.0 + 0.2 × 12 = 3.4 h, not 3.0 × 1.2); "version 2" is read
  as one `production.order-changed`.
- **C7** MO-80, MO-85 and MO-86 need M3 (co-product BOM, BOM alternative B). Stand-ins: BLANK (standard BOM, 1.5 m of
  COIL-2000 per blank; 14 blanks = 21 m; MF237's "5 batches (15 m)" = 10 blanks) and BLANK-B (3 m of COIL-1000 per
  blank; 10 blanks = 30 m).
- **C8** M's BOM V2 and routing V2 from 1 Nov carry CTRL at 50% and FIT at 10% abnormal tolerance (`MTolerances()`),
  used for G-V, MF79–MF81, MF100, MF101 and the properties.
- **C9** MF245/MF246: K's BOM V2 with SW at 10% (the row).
- **C10** MF103/MF104/MF106: K's BOM V2 with 150% on both lines, so the close at 4 of 10 has no abnormal loss.
- **C11** Superseded by ruling 1: an actual-cost order closed without good output posts its WIP to abnormal loss 4440 (MF105, erratum E1).
- **C12** Part C's revaluations (MF82, MF83, MF111) come from a late consumption of SW 10 (1.00) on MO-2 after both
  outputs (+0.40 to MP-5's layer), not from M3's landed cost; MF82 uses K at PLANT (MAIN) transferred to SHOP.
- **C13** MF113: R lot L-R2 5 is transferred to SHOP on 2 Nov; after G-V step 5 the costing worker stops; R 1 lot L-R2
  is consumed into MO-10 at SHOP on 28 Nov, step 6 runs, R 1 lot L-R1 at PLANT on 10 Dec; the production worker stops;
  a person runs `cost.adjust` R/PLANT (notice 1, 10 Dec) then R/SHOP (notice 2, 28 Nov).
- **C14** Ruling 5.
- **C15** `production.settle-variances` and `production.settle-fixed-overhead` take the period as its first day; error
  args render it `yyyy-MM`.
- **C16** Ruling 3: tests require `kernel.reason-required` exactly.
- **C17** MF239/MF240 are tested serially in memory (deterministic roles) and concurrently on PostgreSQL. MF239's
  "no stock left to reserve": both orders are released before GR-80, so release reserved nothing.
- **C18** Not asserted: the output role of a standard BOM's output, the line number of an unplanned component, and the
  error field where the spec gives none (MF62, MF65, MF102, MF106).
- **C19** MF65's "different expiry from an earlier T-1": the earlier T-1 output carries an expiry (30 Jun 2027).
- **C20** MF96: each month's settlement is sent after that month's last G-V step (January after step 12).
- **C21** MF181 is scaled to 200 orders; `PagedReadProbe` bounds the states read per page of 50.
- **C22** MF186 runs on the pack as shipped; the payroll journal and the fixed-overhead expense journals credit 2900.
  The remnant variant needs M3's by-product and is not covered; the by-nature lines are checked as account balances
  and the footing identity (no report signature yet).
- **C23** MF248's warning is read with the production worker stopped, before it reruns the settlement.
- **C24** Shipments are costed against COGS 4010 (Orders: the shipment's adjustment offset), invoiced or not; MF83 and
  MF111 use uninvoiced shipments so they can be reversed or returned.
- **C25** MF180's row has a per-item revaluation total and a per-location list.
- **C26** Abnormal-loss checks in the property only apply when consumption and hours are within the allowance.

## Coverage

| Row | Test | Notes |
|---|---|---|
| MF4 | `ProductionOrderTests.MF4_…` | C5 |
| MF50–MF56 | `ProductionOrderTests` | MF54 also needs a reason |
| MF57–MF66 | `ConsumptionTimeOutputTests` | C3, C19 |
| MF67–MF69 | `CostingMethodChangeTests` | |
| MF73–MF81 | `AttributionTests` | C8 |
| MF82, MF83, MF111, MF113 | `PartCTests` | C12, C13 |
| MF84 | `M2PropertyTests.Property_actual_cost_histories_keep_every_invariant` | layer R left and 1530 = Σ layers |
| MF85–MF89 | `StandardVarianceTests` | |
| MF90 | `M2PropertyTests.Property_standard_histories_stay_at_standard_and_the_variances_add_up` | with MF47 |
| MF91–MF96, MF177, MF179, MF185 | `VillemCaseTests` | C8, C20 |
| MF97–MF106 | `ReversalCloseReopenTests` | C10, C11 |
| MF107–MF110, MF115, MF116 | `PeriodCloseTests` | C14 |
| MF112 | `ReturnedShare/ReturnedShareTests` | #919 |
| MF114 | `M2PropertyTests.Property_the_values_do_not_depend_on_when_the_workers_run` | random stop/start points; batch limits are the worker's own |
| MF160–MF164, MF166, MF167 | `ManufacturingM2PostgresTests` | PostgreSQL 17, own database per test |
| MF165 | `ManufacturingHarness.CheckAudit` | every cost and posting command in the in-memory suites |
| MF171 | not covered | the load test belongs with #487's performance harness (`NEWDAY_PERFORMANCE`); the per-command O(batch) bounds need the worker's batch limits, which are implementation constants |
| MF175, MF176, MF178, MF180–MF183 | `ReadModelTests` | C21, C25 |
| MF186 | `EstonianPackV18Tests.MF186_…` | C22 |
| MF230–MF233 | `LotDimensionsTests` | C7 |
| MF234–MF241 | `ReservationTests`; MF239/MF240 also `ManufacturingM2PostgresTests` | C7, C17 |
| MF242–MF246, MF248, MF249 | `FixedOverheadAbnormalLossTests` | C9, C23 |
| MF247 | `M2PropertyTests.Property_actual_cost_histories_keep_every_invariant`; MF246 | charged = attributed + abnormal + WIP |
| EE pack v18 | `EstonianPackV18Tests` | 4080, consumption pair, without Manufacturing |

## Invariants (property tests, `M2PropertyTests`)

- Every journal entry sums to zero (after every step).
- WIP = the value of the open order: charged = attributed + abnormal + ledger WIP per order; `production.wip` and
  `production.wip-reconciliation` agree with the ledger (MF110, MF176, MF247).
- The attribution adds up to the order's cost to the cent at close.
- Inventory 1530 per stock reference = Σ layers' base left + R left; R left = R − round(R × taken / in) (MF84).
- Standard streams stay at round(Q × standard) and equal the ledger; variance types add up to actual − standard
  credit; after the settlement WIP is the unfinished share (MF47, MF90).
- Replay rebuilds identical state.
- Delivering every event again, to the same or fresh workers, changes nothing (running cost adjustment twice; MF166).
- The values do not depend on when the workers run (MF76, MF94, MF114); equivalent units end where planned sharing
  ends (MF95).
- Fixed overhead: absorbed = min(rate × H, F × H / max(H, N)), never above F_actual; the reductions add up to the excess.
- Reservations: Σ reservation rows = the stream's reserved total ≤ on hand; each row's lots add up to it.

## Existing tests changed

- `M1/ManufacturingTestData.cs` `Books()`: sets the GOODS and PRODUCTS inventory posting setups explicitly (1500/1530,
  4000, 4040, 4060, no consumption account), so the givens stay the spec's table under pack v18.
- `M1/EstonianPackV17Tests.cs`: the inventory step and settings assertions compare the fields v17 sets and v18 keeps
  (v18 moves PRODUCTS adjustment and revaluation to 4080, adds GOODS' consumption account and the capitalisation
  account).
- `tests/NewDay.Host.Tests/SystemModulesHostTests.cs`: EE applied and latest version 17 → 18.
- `tests/NewDay.Contracts.Tests/SystemModulesContractTests.cs`: EE pack version 17 → 18.
- Left to the implementation (values only it can compute): `NewDay.Localization.EE.Tests/EstonianPackFingerprintTests`
  `Released[18]`, and `EstonianPackHeadroomTests`' step counts (133 / 104 / 118), which v18's new steps change.

## Amendment: month-end settlement and the WIP row (#597, #596)

| Scenario | Test |
| --- | --- |
| MF280–MF285 | `PeriodEndPassTests.MF280_*` … `MF285_*` (the pass through `ManufacturingHarness.SettleEndedPeriods(today)`) |
| MF286 | `PeriodEndPassPostgresTests.MF286_*` (generic host with `ManufacturingServer.AddServices` over the test kernel; three facts: the time zone, interval zero, a restart) |
| MF287 | `PeriodEndPassTests.MF287_property_*` (a pass before and after each step; the same history closed without passes as the reference) |
| MF288–MF291 | `ProductionWeb/WipFromReleaseTests.MF288_*` … `MF291_*` |
| MF292 | `ProductionWeb/WipFromReleaseTests.MF292_property_*` |
| MF293 | `PeriodEndPassTests.MF293_*` (60 settled orders instead of 10,000, as MF181 and PW57 scale) |

Tests changed: `ProductionWeb/WipTests.PW52_a_released_order_without_a_cost_stream_*` now expects the order listed with
`costPending` (MF289) instead of absent. The harness keeps the worker's `HandleAsync` attempts (`ProductionAttempts`, for
MF285) and the pass's (`PeriodEndAttempts`).

## Amendment: late costs on closed orders (#598)

| Scenario | Test |
| --- | --- |
| MF294 | `ClosedOrderSettlementTests.MF294_*` (the worker's December settlement: id, actor, amounts, date; simulated hand settlement is `production.cost-up-to-date`; both closes) |
| MF295 | `ClosedOrderSettlementTests.MF295_*` (redelivery to the same and a second worker, then `SettleEndedPeriods(2027-01-01)`) |
| MF296 | `ClosedOrderSettlementTests.MF296_*` (two notice runs, then November and December settled once each, oldest first) |
| MF297 | `ClosedOrderSettlementTests.MF297_*` (every attempt refused `period.soft-closed`, outcome `PeriodNotOpen`, with the error and the same id; the blocker and the record's `variancesUnsettledFrom`, then `period.reopened`) |
| MF298 | `ClosedOrderSettlementTests.MF298_*` (passes before #598: a released order already waits) |
| MF299 | `ClosedOrderSettlementTests.MF299_*` (MF103's MO-2; the notice is PI-2 under rule 2; passes before #598) |
| MF300 | `ClosedOrderSettlementTests.MF300_property_*` (price differences, landed-cost charges and their credit memos; fixed overhead reductions and cycle notices are not generated) |
| MF301 | `ClosedOrderSettlementTests.MF301_*` (two-step simulated plan; passes before #598) |
| MF302 | `ClosedOrderSettlementTests.MF302_*` (the person's `production.adjust-cost` with `sources` {n, n} through the kernel, then the worker handles only its `production.cost-applied`) |
| MF303 | `ClosedOrderSettlementTests.MF303_*` (a kernel wrapper crashes the worker as it sends the settlement; a fresh worker handles both events again) |
| MF304 | `ClosedOrderSettlementTests.MF304_*` (decision 94; passes before #598) |
| `variancesUnsettledFrom` (production-web.md, amended) | `ProductionWeb/ClosedOrderRecordTests` (a closed order with an unsettled December on 10 Dec; a released order keeps the ended-periods rule) |

Tests changed: `M3/LateCostRuleTests.MF117_*` is rewritten for the amended MF117 and renamed
`MF117_a_late_difference_into_a_closed_order_is_settled_at_once_and_the_next_close_commits`.

## Amendment: the first fixed overhead settlement in the period-end pass (#601)

Givens and the MF243 commands are in `FixedOverheadPassKit`. (The `Pending601.cs` stand-ins were removed by the
implementation, which added the real members.)

| Scenario | Test |
| --- | --- |
| Decision 96 | `FixedOverheadPassTests.Decision96_*` (hours and F_actual normalised: 125 = 125.0, 2000 = 2000.00; every input and the count change the id) |
| MF305 | `FixedOverheadPassTests.MF305_*` (nothing on 31 Dec; on 1 Jan the settlement first, id (125, 2000, 0), actor, MF243's CA; then MO-90's and MO-91's committed batches in the returned list; `Count` 1; no blocker) |
| MF306 | `FixedOverheadPassTests.MF306_*` (November: id (3.5, 2000, 0), nothing posts; then MO-1's MF87 settlement last; the close commits) |
| MF307 | `FixedOverheadPassTests.MF307_*` (1,800.00 with MF248's numbers; the 31 Dec accrual makes the worker settle with id (125, 2000, 1) and post +96.00/+104.00/−200.00; `Values()` equal to MF305 after its pass; two CA entries on 4430) |
| MF308 | `FixedOverheadPassTests.MF308_*` (repeated pass and a second worker's: only `Duplicate`/`UpToDate`, no error, one settlement; the concurrent send made deterministic by a kernel wrapper that lets the second worker send first: one `Committed`, one `Duplicate`; after a person's settlement the pass sends nothing) |
| MF309 | `FixedOverheadPassTests.MF309_*` (twin company = a second harness with the givens' `variable` OH-CNC; order of attempts: fixed settlement, batches, MO-90's variance settlement; 4057 by order 240.00 lower, other variance accounts and WIP equal) |
| MF310 | `FixedOverheadPassTests.MF310_*` (November closed, December soft-closed allowing only `production.adjust-cost`: one `PeriodNotOpen` attempt with `period.soft-closed`, nothing written; after `period.reopen` the pass settles with the same id) |
| MF311 | `FixedOverheadPassTests.MF311_*` (worker without `Explain`: no fixed settlement, MO-1's November settled, December's close refused `production.overhead-unsettled` OH-CNC 2026-12); `FixedOverheadPassPostgresTests.MF311_*` (host with the interval zero: nothing sent, the service still costs a posting, the close refused) |
| MF312 | `FixedOverheadPassTests.MF312_property_*` (one fixed rule, three K orders; time, backdated time, reversals, 4300 postings, backdated postings, outputs; passes on 1 Dec, 1 Jan, 1 Feb; reference = the same history settled once per month by hand) |
| MF313 | `FixedOverheadPassTests.MF313_*` (5 h dated 30 Dec: the month blocked until the pass; id (130, 2000, 1); MF244's 276.92/323.08, posting −36.92/−63.08/+100.00) |
| MF314 | `FixedOverheadPassTests.MF314_*` (the reversal dated 30 Dec; id (125, 2000, 2) ≠ (125, 2000, 0); +36.92/+63.08/−100.00; three settlements, `Count` 3; November and December close) |
| MF315 | `FixedOverheadPassPostgresTests.MF315_*` (a company with K orders only; first host before midnight in Tallinn, second after; the service learns the tenant from another company's event) |

Choices: MF312 never reverses a posting that would leave a month with no hours (open question on #601's report); its
expense postings are positive, so F_actual is never negative; a backdated time posting or a reversal is dated only on or
after the order's latest posting (`production.backdated`), else the time posting is dated the step's day and the
reversal is skipped. MF314's reversal is dated 30 Dec (entered on 3 Jan): a
reversal dated 3 Jan would move the 5 h out of January, not December. MF309's twin is a separate kernel, not a second
company in one kernel.
