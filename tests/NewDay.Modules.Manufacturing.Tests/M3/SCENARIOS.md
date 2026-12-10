# M3 scenarios (#516): coverage and choices

Spec: `docs/specs/manufacturing.md`, sections 8 (late-cost rule), 13, 13b, 16, 18, and the test author's errata E22–E32.
The kit is `M3TestData.cs` (`M3Data`: section 13's timber givens and G-TIMBER, section 13b's G-DOOR, readers),
`M3PendingMembers.cs` (members M3 adds to existing records) and `Stubs/` (new types). Proposed signatures: `SIGNATURES.md`.

Before the implementation every M3 test fails with `NotImplementedException` (a stub or pending member) or
`kernel.unknown-command` (`inventory.set-late-cost-rule`). One passes already and must keep passing:
`E29_under_rule_1_a_difference_on_a_sold_out_receipt_stays_on_4020` (rule 1 is the shipped behaviour).

## Scenario map

| Row | Test |
|---|---|
| MF117 | `LateCostRuleTests.MF117_a_late_difference_into_a_closed_order_is_settled_at_once_and_the_next_close_commits` (amended by #598, decision 93; was `..._blocks_the_next_close_until_its_settlement`) |
| MF118 | `LateCostRuleTests.MF118_*` (versions, rows keep their rule; reason and value; a closed month) |
| MF120 | `CoProductTests.MF120_*`, `Shares_settle_when_the_co_products_come_out_in_separate_postings`, `A_co_product_order_plans_per_batch_times_batches`, `The_order_takes_the_price_list_version_valid_on_its_release_date`, `The_orders_allocation_overrides_the_BOMs`, `Ratio_allocation_uses_the_fixed_weights` |
| MF121, MF122 | `CoProductTests.MF121_*`, `MF122_*` |
| MF123–MF126 | `LandedCostTests.MF123_*` … `MF126_*`, `A_charge_before_the_bundle_is_consumed_stays_on_the_layer` |
| MF127–MF129 | `CoProductTests.MF127_*`, `MF128_*`, `MF129_*` |
| MF130 | `StandardCoProductTests.MF130_*` (roll-up, posting at standard, charge to material cost variance), order-level efficiency and usage |
| MF131, MF132, MF133, MF136 | `CoProductTests.MF131_*`, `MF132_*`, `MF133_*` (+ no warning without the excess), `MF136_*` |
| MF134 | `LateCostRuleTests.MF134_*` (rule 2 and rule 1; erratum E22) |
| MF135 | `LandedCostTests.MF135_*` |
| MF137 | `LandedCostTests.MF137_*` (credit and its reversal, over-credit, whole-invoice credit; erratum E23) |
| MF138 | `LateCostRuleTests.MF138_*` (rule 2 and rule 1) |
| MF168 | `LandedCostTests.MF168_*` (in memory) and `ManufacturingM3PostgresTests.MF168_*` (PostgreSQL 17) |
| MF250–MF256 | `MetalDoorTests.MF250_*` … `MF256_*` (MF253 through the order genealogy, erratum E28), default and unknown alternative, closing one alternative's version |
| MF279 | `LateCostRuleTests.MF279_*` (erratum E30), with E29's sold-out pair |
| E53–E55 (PR #520 re-review) | `CoProductSettlementTests`: five grades with B reversed in December (E53), two co-products (E53), a co-product first output in December (E54), cents moved by re-sharing (E55), and the property over random output/reverse/settle histories across three months: every settlement balances, per type `ItemDeltas` sum to `Posted`, each item's delta is on its group's account and equals its change since the last settlement |
| MF190, MF192 (M3) | `tests/NewDay.Contracts.Tests/ManufacturingM3ContractTests.cs`; pinned lists INV100, PV40/PV41, P53, SCM61 (erratum E31) |

Invariants (`M3PropertyTests`, CsCheck, a scripted history first so coverage does not depend on the seed):
P1 joint cost allocated to the cent (all three methods, batches, over- and under-output, split postings, by-product
value); P2 a charge through the chain ends in COGS and inventory, 4020 nets 0, WIP 0, layers carry the rest, timing
independent, a credit takes back exactly its part, fresh workers change nothing; P3 rule-2 average histories (receipt,
issue, transfer, shipment, invoice, charge, consumption, worker stops): entries balance, 1500 = pool per stream, every
row rule 2, timing independent, rerun and replay identical; P4 standard co-product variances add up to joint actual −
standard credit, settled at close.

## Choices

- **D1** Co-product orders give `batches` and quantity 0 (erratum E24); the tests build them with `CoOrder`.
- **D2** The by-product's fixed value is credited to the shared material pool (MF120: material 2,980.00 = 3,000.00 − 20.00).
- **D3** Over-consumption and extra hours are abnormal loss at the givens' tolerance 0 (§7c), so the tests that consume
  more MIX or book more SORT hours set the line's or operation's `abnormalTolerancePercent` (`TimberBom.MixTolerance`,
  `SortTolerance`).
- **D4** The kernels run on M2's fixed clock (31 Oct 2026, choice C4): variance settlements are sent by the tests.
- **D5** Where the spec writes "4020 −x (V4)" the tests check the account by party balance or by sum, not the line's
  stock reference, which the spec does not fix.
- **D6** MF130's per-unit standards are asserted as totals; how each element is rounded per unit is open (question Q3).
