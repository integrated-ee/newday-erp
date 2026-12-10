# M5 scenarios (#524): coverage and choices

**Spec:** `docs/specs/manufacturing.md`. M5 covers:
- §15 (MF150–MF159);
- MF170 (§16);
- MF182 (§17);
- the lot-trace parts of §17 and §18;
- errata E66–E72 and E81–E85 (the review of PR #533).

**Where the tests are:** every test file is in this folder, except the contract tests in
`tests/NewDay.Contracts.Tests/ManufacturingM5ContractTests.cs`.

**The kit:** `M5TestData.cs` (`M5Data`), built on M2's `NewHarness`, `GMo1` and `ClockedKernel`, M3's `ShipLotAsync`
and M4's G-SUB. Its parts:
- **G-TRACE** comes from one executor-based core, `GTraceAsync`. The in-memory harness and the PostgreSQL kernel run
  the same steps.
- **Reading the trace:** `TraceAsync` and `Trace` read every page through a `CountingStateStore` and hold each page to
  the spec's bound.
- **Checking the shape:** `AssertWalk` checks the pre-order, the parent links, the depths, the leaf rules, the
  reversed rule, and that production rows name their order.
- **Comparing traces:** `Describe`, `Outline` and `Tree` give the text the tests compare. `Tree` is independent of
  sibling order, which the spec does not fix.

The proposed signatures are in `SIGNATURES.md`.

## Status before the implementation

- Every M5 test fails with `No query lot.trace (I-M6)`, except the three below. The contract tests fail on the missing
  read or texts.
- All setups commit on main. They are checked up to the first trace read, including the MF170 race.
- `ReservationReadingTests.E67_*` fails on main (the reservation stays 5). It passes once E67 holds.
- `TraceCycleTests.MF221_*` runs on M3b's section-13c givens (`CycData.CycHarness`, #531, merged).

## Scenario map

| Row | Tests |
| --- | --- |
| MF150 | `TraceScenarioTests.MF150_forward_from_L_R1_…` (the exact tree, parties, dates; no GR-6 row, E69); `MF150_maxDepth_cuts_the_walk_and_20_is_allowed` (1, 2, 20) |
| MF151 | `TraceScenarioTests.MF151_backward_from_TP1_…` (BOARD and SCREW `untracked` leaves; no V3 row, E69) |
| MF152 | `TraceScenarioTests.MF152_*` (G-TIMBER both directions; BARK `untracked`) |
| MF153 | `TraceScenarioTests.MF153_a_reversed_consumption_…` (re-consumption nets into the same row), `MF153_a_reversed_shipment_…` (first and last dates, the reversal's date last, E72), `A_reversed_output_…` |
| MF154 | `TraceScenarioTests.MF154_*` (serial SN-1 backward lists C-1 and C-2; forward from C-2) |
| MF155 | `TracePagingTests.MF155_*` (5,000 lots, pages of 50 within 244 states, backward per E66; the same rows as pages of 500) |
| MF156 | `TraceScenarioTests.MF156_*` (diamond, one `repeat`, never `cycle`); `TracePagingTests.Pages_of_any_size_…` (E71) |
| MF157 | `TraceScenarioTests.MF157_*` (codes and fields; `maxDepth` 0 and 21; unknown serial on `serial` and neither lot nor serial on `lot`, E72; untracked SW with stock) |
| MF158 | `TraceScenarioTests.MF158_*` (SRT-1 a source of T-1 with C1; the return to V1 a use of L-R2; their reversals) |
| MF159 | `TraceScenarioTests.MF159_replaying_…` (in memory); `ManufacturingM5PostgresTests.MF159_*` (rows deleted from `stream`, `list_index_entry`, `list_index`, `sync_projection`; restart; the same traces) |
| MF170 | `ManufacturingM5PostgresTests.MF170_*` (three rounds on two kernels; six commands over a lot of 10 and a lot of 3; the edges of exactly the committed ones; refusals typed `stock.*` and draw no number) |
| MF182 | `TraceScenarioTests.MF182_*` (MO-6 genealogy T-1 in and TP-1 out; agrees with the trace around MO-1 and MO-6) |
| MF221 | `TraceCycleTests.MF221_*` (G-CYC with MO-51 refilling S-1: S-1 marked `cycle` under MO-51, every lot listed once); the runnable lot loop: `A_lot_loop_forward_…`, `A_lot_loop_backward_…`, `The_cycle_mark_falls_on_…` |
| §15 depth | `TraceCycleTests.The_default_depth_is_10_…` (a chain of 12 levels: default 10, `maxDepth` 20 all, 3 matches) |
| Edges | `TraceEdgeTests`: stock and opening receipts, issue, count surplus and shortage, a transfer that makes none; a stock document reversal; a serial node; two consumptions as one edge with first and last date; untracked BOARD; a retried shipment (duplicate); simulate and refusal write none; closed period; a reseller without Manufacturing |
| Paging | `TracePagingTests.A_cursor_read_again_…`; `ManufacturingM5PostgresTests.The_pages_and_cursors_…` (identical pages and cursors on PostgreSQL and in memory, the bound on PostgreSQL) |
| E81 | `TraceCursorTests.E81_*` (company B's own cursor in A's request and A's in B's; a frame forged with B's data; every company id swapped) |
| E82 | `TraceCursorTests.E82_*` (more frames than `maxDepth`; frames out of order; first frame another lot or direction; no frames; a 32 MB inflate; undecodable strings; bodies not of the cursor's shape; other filters); `LotTraceHostTests.E82_*` (400 with the typed error over REST) |
| E83 | `TraceCursorTests.E83_*` (a lattice of shared lots: each node expanded once, repeat marks equal at every page size 1…n; MF155's cursor stays within 2 KB) |
| E84 | `TraceCursorTests.E84_*` (consumption and output rows' `documentNo` is the order) |
| E85 | `LotTraceHostTests.MF155_*` (5,000 lots over REST to the end, every request line under 8 KB, no repeats or gaps) |
| §18 | `ManufacturingM5ContractTests` (label, filters, columns en and et, kind options, MF195 texts including the two cursor codes) |

## Properties (`M5PropertyTests`, CsCheck, 10 iterations each)

**The generator:** random histories over 17 kinds of movement:
- receipts: stock and purchase;
- production: consumption and output into two orders;
- out: shipment, issue, purchase return;
- counts: surplus and shortage;
- in: sales return;
- transfer and reversal;
- serial receive, consume and output.

**The model:** each movement's expected edge contributions.

**Every step:**
- It is simulated first. The simulation must equal the execution.
- The simulation must leave the stream footprint and the touched traces unchanged.

**The three checks:**
- **Exactly its edges.** The depth-1 rows of every node, with and without `includeReversed`, equal the model. So do the
  first and last dates of edges that were never reversed.
- **Inverses.** Forward and backward depth-2 pairs around every order equal the model, both ways round (order-level
  genealogy).
- **Paging and replay.** `AssertWalk` holds on every trace; limits of 1, 2 and 3 give the same rows; replay rebuilds
  identical state and traces.

## Not covered

- Bin moves: the givens have no bin locations. A transfer stands in for them.
