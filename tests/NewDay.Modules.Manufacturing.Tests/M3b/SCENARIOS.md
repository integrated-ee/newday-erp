# M3b scenarios (#522): coverage and choices

Spec: `docs/specs/manufacturing.md`, *Cyclic production (M3b)*, section 13c (G-CYC), MF210–MF229 and MF260–MF267,
C-M5, the cycle invariants, erratum E15 (MF271's average case) and the test author's errata E58–E64. The kit is
`M3bTestData.cs` (`CycData`: section 13c's givens, G-CYC steps 1–5 with options, PowerGivens for MF216, readers, the
exact rational oracle `Q`), `M3bPendingMembers.cs` (members M3b adds to existing types) and `Stubs/` (new types).
Proposed signatures: `SIGNATURES.md`. `M2/ManufacturingHarness.cs` gains `cost.settle-cycle` in the MF165 audit's cost
commands, `Today` and `CycleAttempts`: when `Today` is set, quiescence ends with the worker's period-end pass
(`CostingWorker.SettleCyclesAsync`).

Before the implementation every M3b test that builds G-CYC fails with `NotImplementedException` (the pending
`BomOutput.ProvisionalUnitCost` in the givens; after that the stubs and `kernel.unknown-command` for
`cost.settle-cycle`). Contract tests fail on the missing contracts. These already pass and must keep passing (the
shipped production graph detects cycles): `CycleGraphTests.Two_cycles_merged_by_a_new_edge_take_the_lowest_key_and_the_merging_edges_date`
and `M3bPropertyTests.P3_*`.

## Scenario map

| Row | Test |
|---|---|
| MF210 | `CycleGraphTests.MF210_*` (both certification orders), `A_by_product_makes_no_edge`, `Two_cycles_merged_*`; property P3 |
| MF211 | `CycleProvisionalTests.MF211_*` (every step also simulated: simulate equals commit), `A_cycle_output_without_a_settled_or_provisional_unit_cost_is_refused`, `After_a_settled_period_a_cycle_output_takes_the_streams_last_settled_unit_cost`, `A_returned_output_outside_any_cycle_is_valued_at_posting_and_fixed_like_a_by_product` |
| MF212 | `CycleSettlementTests.MF212_*`, `MF212_MF214_the_worker_sends_*`; `CycleReadTests.Cost_cycle_shows_*`, `Explain_of_a_settlement_line_*` |
| MF213, MF214 | `CycleSettlementTests.MF213_*`, `MF214_*`, `MF212_MF214_*` |
| MF215 | `CycleSettlementTests.MF215_*` (replay, fresh and stopped workers, production worker stopped after step 3); property P1 |
| MF216 | `CycleSettlementTests.MF216_*` (319/590, 240/59) |
| MF217 | `CycleFallbackTests.MF217_*` (singular, close blocked with reason; fallback; 1 h REC to 4059) |
| MF218 | `CycleFallbackTests.MF218_*` (negative; fallback +270.00; fixed-value-missing) |
| MF219 | `CycleLateCostTests.MF219_*` |
| MF220 | `CycleLateCostTests.MF220_*` |
| MF221 | **Not covered**: needs M5's `lot.trace` |
| MF222 | `CycleGraphTests.MF222_*` (item, BOM and consumption) |
| MF223 | `CycleReadTests.MF223_*` |
| MF224 | `CycleLateCostTests.MF224_*` |
| MF225 | `CycleLateCostTests.MF225_*` (erratum E58) |
| MF226 | `ManufacturingM3bPostgresTests.MF226_*` (PostgreSQL 17, two servers, three rounds, equals a serial run, replay) |
| MF227 | `CycleSettlementTests.MF227_*` (two tests) |
| MF228 | `CycleSettlementTests.MF228_*` |
| MF229 | `CycleSettlementTests.MF229_*` (two tests, erratum E58) |
| MF260 | `CycleLateCostTests.MF260_*` |
| MF261 | `CycleGraphTests.MF261_*`, `CycleSettlementTests.MF261_*` |
| MF262 | `CycleFallbackTests.MF262_*` |
| MF263 | `CycleFallbackTests.MF263_*` |
| MF264 | `CycleLateCostTests.MF264_*` (three pages; restart after a time posting equals the reference) |
| MF265 | `CycleFallbackTests.MF265_*` |
| MF266 | `CycleSettlementTests.MF266_*` |
| MF267 | `CycleLateCostTests.MF267_*` |
| Preconditions | `CycleSettlementTests.An_unknown_key_*`, `A_closed_period_*`, `A_member_stream_with_unprocessed_rows_*`, `A_cycle_order_with_unprocessed_rows_*`, `Rows_dated_after_the_periods_end_*` |
| `cost.cycles` | `CycleReadTests.Cost_cycles_shows_settled_then_stale_*` |
| E15 (MF271 average), E63 | `CycleProvisionalTests.E15_*` (difference stays in the order's WIP) |
| E62 | `CycleFallbackTests.A_persons_fallback_on_a_regular_system_is_fixed_for_reason_requested` |
| E64 | `CycleFallbackTests.The_outputs_provisional_unit_cost_wins_and_the_versions_is_the_default` (both cases) |
| E60 | `ManufacturingM3bContractTests.MF190_the_period_is_a_date_*` |
| MF165 | every `cost.settle-cycle` run through the harness (read and write set audit) |
| E74–E79 (code review of #531) | `CycleReviewTests.E74_*` … `E79_*`; `ManufacturingM3bPostgresTests.E76_*` |
| E80 | `RationalTests` (unit and CsCheck properties; reflection handle while `Rational` is internal) |
| MF190, MF192, MF193 (M3b rows) | `tests/NewDay.Contracts.Tests/ManufacturingM3bContractTests.cs` |

## Invariants (properties, CsCheck)

- **P1** (`M3bPropertyTests.P1_*`): rings of 1–4 average members with permuted names, either certification order,
  workers stopped or not, by-product credits 0–20.00. Against the exact oracle: every fraction, every cent per the
  rounding order, rests ≤ max(1, n) cents, closing = round(c × Q), WIP 0, value conserved, a settled cycle balances to
  the cent and inventory equals the layers; rerun is `cost.cycle-up-to-date`; replay rebuilds identical state; the
  result does not depend on member order. A negative system is refused and its fallback equals the oracle of the fixed
  system.
- **P2**: after a late cost (charge, an hour, a reversal) periods resettled in order equal one pass; a later period
  first is `cost.cycle-previous-unsettled`.
- **P3**: the production graph's cycles are Tarjan's components of the BOM graph (returned outputs included,
  by-products not), whatever the certification order.
- Simulate equals commit: MF211 simulates each step; `SettleSimulated` compares a simulated settlement with its commit.

## Choices the implementation should know

- The worker's period-end send is `CostingWorker.SettleCyclesAsync(today)` (no clock in workers; erratum E61); tests
  set `ManufacturingHarness.Today`.
- Settlement entries are asserted as **nets per (account, reference)**: C-M2 groups offsets per production reference,
  so MF212's twelve listed lines may arrive grouped; the nets are what the spec fixes (erratum E59).
- `cost.cycle`'s row shape (`Terms` as text) is the test author's design; the tests assert only the numbers and that
  the terms name their sources.

## Errata (test author)

- **E58 (COAT tolerance in MF225 and MF229).** An hour posted above the routing's allowance is abnormal at tolerance 0
  and leaves the cycle orders' cost to the abnormal-loss account, so MF225's late COAT hour on MO-52 and MF229's
  January hours would not reach COATING as the rows state. These rows (and P2 and the cycle-order `cycle-pending`
  test) run with COAT `abnormalTolerancePercent` 50.
- **E59 (MF212's entry as nets).** The CA entry of MF212 is asserted per (account, cost object or stock): 1520 MO-50
  +6.00, MO-51 −30.00, MO-52 +4.80; 1500 SOLVENT +0.00, SPENT +19.20 (as C-M2 groups offsets per production reference);
  the twelve lines are one valid grouping of the same nets.
- **E60–E64** (the coordinator's rulings on the open questions): the period is a `DateOnly` first of the month; the
  worker's `SettleCyclesAsync(today)`; `fixedReason: requested`; E15's average reversal difference stays in the order's WIP (as MF271);
  `provisionalUnitCost` on the version (default) and the outputs (wins). Text in `docs/specs/manufacturing.md`.
