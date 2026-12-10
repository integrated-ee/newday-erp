# Planning P1 (#492): scenarios and the tests that prove them

Spec: `docs/specs/planning.md`, P1 (MRP1–MRP47, the P1 rows of MRP80–MRP85), errata PE1–PE22; filter-pickers.md §7
(FP70–FP74); list-usability-2.md §5 (LV80–LV84). Public surface: `SIGNATURES.md`.

| Scenario | Tests |
| --- | --- |
| MRP1 | `RecordsTests.MRP1_*` (versioning; retry is the kernel's duplicate) |
| MRP2 | `RecordsTests.MRP2_*` (range per field with min/max; nominal dimensions on non-length item, on a coil; unknown location, blocked/unknown item) |
| MRP3 | `RecordsTests.MRP3_*` |
| MRP4 | `RecordsTests.MRP4_*` (lists, vendor name, O(page) reads) |
| MRP10 | `DemandSupplyTests.MRP10_*` (whole plan text; both queries) |
| MRP11 | `DemandSupplyTests.MRP11_*` (stepwise: draft SO, consumption, shipment, close, location change) |
| MRP12 | `DemandSupplyTests.MRP12_*` (past due, after horizon, horizon end inclusive (PE8), horizonDays 7) |
| MRP13 | `DemandSupplyTests.MRP13_*` |
| MRP14 | `DemandSupplyTests.MRP14_*` (BOM version by start date; V2 with scrap) |
| MRP15 | `DemandSupplyTests.MRP15_*` |
| MRP16, 16b, 16c | `DemandSupplyTests.MRP16*` (cycle sorted; self-cycle; through a standard item; returned output (PE4)) |
| MRP17 | `DemandSupplyTests.MRP17_*` (PE7) |
| MRP18 | `DemandSupplyTests.MRP18_*` (PE9) |
| MRP20–MRP28 | `NettingTests.MRP2x_*` (MRP21 per PE10; MRP27 min/multiple edge theory) |
| MRP30–MRP36 | `SourcingTests.MRP3x_*` (vendor-id tiebreak; one rate warning per currency and date; a missed publication of a source with a calendar gives `error` `currency.rate-outdated`; later blocked version; window 0) |
| MRP37, 37b–37f (#600, decision 23) | `MinimumsTests.MRP37*` (both minimums, the sourcing's multiple else the item's; the proposals query; edge theory of 12 combinations; decimals; no vendor: a blocked sourcing's values never apply; production unchanged) |
| MRP40 | `ResultTests.MRP40_*` (PE1, PE6) |
| MRP41 | `ResultTests.MRP41_*` (same state same basis; unread state no change; parameter change new basis) |
| MRP42 | `PlanningPropertyTests.MRP42_*` (live = replay, invariants, levels, order independence, read writes nothing, queries = plan) and `PlanningPostgresTests.MRP42_*` (in-memory = PostgreSQL, seeds 11, 2027, 492) |
| MRP43 | `ResultTests.MRP43_*` (in process, PE11) and `PlanningArchitectureTests.MRP43_*` (no clock, randomness, LLM) |
| MRP44 | `ReadBoundTests.MRP44_*` (reads bounded by scope; 20,000 outside, `Performance` trait; query pages) |
| MRP45, 45b, 45c | `ResultTests.MRP45*` (required, 20 items, horizon 1–366 with edges, scope 200/201, item 2000/2001 rows, 20,000 rows (PE12), unknown item/location, cycle suggestion) and `ReadBoundTests.MRP45c_*` (6 against 7 parents, 5 without `more`) |
| MRP46 | `ResultTests.MRP46_*` (100/100/54; plan-changed on both queries; garbage cursor) |
| MRP47 | `ResultTests.MRP47_*` (simulate changes nothing; company isolation) |
| PE13 (`planning.plan`) | `PlanQueryTests.PE13_*` (one row equal to `PlanAsync`'s header; worst status; same refusals, cycle, `asOf` default, read bound); `PlanningP1ContractTests.PE13_*` and the `planning.plan` cases of MRP84, FP70, LV80; `Host.Tests/PlanningPlanHostTests` (REST row, 400 refusals, MCP tool `planning_plan` equal to REST) |
| PE16 (lot reservation after a no-lot one) | `NettingTests.PE16_*`; `PlanningHistory` cases 10–11 under `PlanningPropertyTests.MRP42_random_histories_*` (100 iterations; `AssertWithinSupply`) |
| PE17 (sourcing entry 91) | `PlanningP1ContractTests.PE17_*`, the entry-90 test of MRP80; RN60, OW1_OW3, OW3 tables |
| PE18 (`sales-open-item-lines`) | `Orders.Tests/Planning/SalesOpenItemLinesIndexTests`; `ReadBoundTests.PE18_*` |
| PE19 (rates in the basis) | `ResultTests.PE19_*` |
| PE20 (co-product scrap) | `DemandSupplyTests.PE20_*` (equal to Manufacturing's order) |
| PE21 (no BOM version) | `DemandSupplyTests.PE21_*` |
| MRP80 | `Contracts.Tests/PlanningP1ContractTests.MRP80_*` (entries 36, 37, 90; RN61) |
| MRP81 | `PlanningP1ContractTests.MRP81_*`; web `GridViewRenderer.planning.test.tsx` "MRP81" |
| MRP84 | `PlanningP1ContractTests.MRP84_*`; `PlanningArchitectureTests.MRP84_*` |
| MRP85 | `PlanningP1ContractTests.MRP85_*` |
| Orders index `purchase-open-item-lines` | `Orders.Tests/Planning/PurchaseOpenItemLinesIndexTests` |
| Manufacturing indexes `production-open-components`, `production-open-outputs` | `Manufacturing.Tests/Planning/ProductionOpenLinesIndexTests` |
| FP70, LV80 | `PlanningP1ContractTests.FP70_*`, `LV80_*`; web `adapt.planning.test.ts` |
| FP71–FP74 | web `GridViewRenderer.planning.test.tsx` "FP71-FP74" |
| LV81–LV83 | web `GridViewRenderer.planning.test.tsx` "LV81-LV83" |
| LV84 | web `validateView.planning.test.ts` (one issue per missing filter, PE15) |
| PE14 (chip remove label) | web `GridViewRenderer.planning.test.tsx` FP71–FP74 and "PE14" (et) |

## Not covered

- MRP43 over REST (tested in process, PE11).
- PE22 (the `validFrom` tie-break): not reachable through the read (MRP3, MRP31), so no test.
- MRP86–MRP88: out of P1 (the coordinator's ruling).
- The index sort of PO-2 against PO-10: the open-line indexes sort as the existing Orders indexes do (ruling; no test).

# Planning P2 (#492): cut patterns and remnants

Spec: `docs/specs/planning.md`, P2 (MRP50–MRP66, the P2 rows of MRP80, MRP84 and MRP85), errata PE23–PE30. Public
surface: `SIGNATURES.md` ("P2"). Kits: `CuttingKit` (G-PATTERNS, G-MIX, MRP56's BLANK-S, the P2 plan check
`AssertCutConsistent`, cut texts) and `CuttingWorld` (MRP61's random worlds).

| Scenario | Tests |
| --- | --- |
| MRP50 | `CutPatternRecordTests.MRP50_*` (three records, u and ℓ; DOOR `kind`; STRIP left out is a version; SCREW `pieces[1].itemNo`; planned item missing `itemNo`; width 0 / negative / 4 decimals and count 0 `parameter-invalid`; reasons `inputs`, `not-length`, `no-width`; the latest certified, not closed version; unknown item, retry; blocking is a version; no date read; the list and its O(page) read) |
| MRP51 | `CuttingTests.MRP51_*` (whole plan, cuts, areas, costs, classes; both queries; structured cut source (PE23); MO-2's no-lot reservation still from K-22; all patterns blocked = MRP10; a pattern outside the scope changes neither plan nor basis) |
| MRP52 | `CuttingTests.MRP52_*` (five proposals, every cut, P-4's STRIP area and by-products, PO-2 as a late virtual coil, P-1/1 late, the COIL rows and classes) |
| MRP53 | `CuttingTests.MRP53_*` (earliest arrival COIL-1000 V1, 60 m in two virtual coils, the cut joins P-5, P-5/1 incoming + proposed) |
| MRP54, MRP55 | `CuttingTests.MRP54_*`, `MRP55_*` (cheapest on-time pair across materials and vendors; V2 late on 28 Dec; edge: nothing on time, earliest arrival) |
| MRP55b (#600, decision 23) | `MinimumsTests.MRP55b_*` (120 m in two coils, the cut and its 105 m left; edge theory: whole coils, then the larger minimum, then the sourcing's multiple else the item's) |
| MRP56, MRP57 | `CuttingTests.MRP56_*`, `MRP57_*` (longest ℓ first; end piece against the shortest ℓ 2.1; shorter available length first; coil key) |
| MRP58 | `CuttingTests.MRP58_*` (width 1010: 6.060 / 0.060 / 99.01 / 0.99) |
| MRP59 | `CuttingTests.MRP59_*` (B blocked: MRP10's rows and proposals as a K-21 cut) |
| MRP60 | `CuttingTests.MRP60_*` (pages of 2; plan-changed after a COIL-1000 receipt) |
| MRP61 | `CuttingPropertyTests.MRP61_*` (60 worlds: fit, whole batches, no batch across coils, areas, class, priority, pieces, lengths left, end pieces, conservation; replay and re-read; order of top items; no writes) and `CuttingPostgresTests.MRP61_*` (seeds 7, 61, 492) |
| MRP62 | `Contracts.Tests/PlanningP2ContractTests.MRP62_*` (REST, MCP tool, UI labels of the command, the cut columns and members, the class options, `plannedLot`) |
| MRP63, MRP64 | `CuttingTests.MRP63_*`, `MRP64_*` (pieces of BLANK-9 from P-1's due date; excess pieces; 13 Dec too late) |
| MRP65 | `CuttingTests.MRP65_*` (STRIP by-product never supply; pieces of an item outside the scope) |
| MRP66 | `CuttingTests.MRP66_*` (joined proposal keeps its start; window 0: passed over, one `pattern-mismatch` warning) |
| MRP80 (P2), PE24 | `PlanningP2ContractTests.PE24_*`; RN60, OW1_OW3, OW3, FP3 tables (entry 92) |
| MRP84 (P2) | `PlanningP2ContractTests.MRP84_*` (`planning.cut-pattern-list`) |
| MRP85 (P2) | `PlanningP2ContractTests.MRP85_*` |
| Edges | `CuttingTests.Edge_*` (virtual coils split at the nominal length, 24 not 25 batches; the cut item's own late receipt before a purchase; K-22 with a reservation is `new` (PE25); O(scope) with patterns; a pattern version changes the basis) |

## Not covered (P2)

- MRP66's last sentence (saving a proposal refused `planning.pattern-mismatch`): P3.
- The scope when every pattern of an alternative's input is blocked (MRP59 does not say whether COIL-1000 leaves the
  scope): the MRP59 test filters the COIL-1000 and COIL-1250 rows out.
- `excessPieces` for pieces of an item outside the scope (MRP65): not asserted.
- `endPiece` when nothing is left on a coil: not asserted (question in the PR).
- A cut step with no usable sourcing for any pair (a vendorless purchase of material?): the spec does not say; the worlds
  always have sourcing.

## C1: change proposals for draft orders (#610)

Spec: `docs/specs/planning.md` *C1* (C1-1 … C1-9, MRP90–MRP107) and planning-extensions.md *C1* (PX109–PX114, in
`Rules/SCENARIOS-X1.md`). Givens: `DraftOrderKit` (G-DRAFT-MO, G-DRAFT-PO; drafts made by person P accepting a set
saved without a basis, in the given order's place). Plans with change proposals are checked by
`DraftOrderKit.AssertConsistentC1` (quantity = quantityBefore + Σ pegging + excess, C1-5).

| Scenario | Tests |
| --- | --- |
| MRP90 | `DraftOrderJoinTests.MRP90_*` (whole plan text with the C1 members; the proposals query; the read writes nothing) |
| MRP90b | `DraftOrderJoinTests.MRP90b_*` (plan before C1; `joinDraftOrders` in the parameter list, default false); `Rules/DraftOrderJoinRuleTests.MRP90b_*` (asked, answers none) |
| MRP91 | `DraftOrderJoinTests.MRP91_*` (window 3 not joined; edge: window 4, due on the window's first day, joined) |
| MRP92 | `DraftOrderJoinTests.MRP92_*` |
| MRP93 | `DraftOrderJoinTests.MRP93_*`; `Rules/DraftOrderJoinRuleTests.An_order_already_changed_*` (no second change of MO-1 through step 2b) |
| MRP94 | `DraftOrderJoinTests.MRP94_*` |
| MRP95 | `DraftOrderJoinTests.MRP95_*`; `Rules/DraftOrderJoinRuleTests.PX114_*` (not asked) |
| MRP96 | `DraftOrderJoinTests.MRP96_*` (another vendor; edge: the chosen vendor in another currency) |
| MRP97 | `Proposals/ChangeProposalTests.MRP97_*` (the save; the acceptance and its `purchase.change-order`, simulated first; the read after; follow-up ids) |
| MRP98 | `Proposals/ChangeProposalTests.MRP98_*` (create then change in step order; version 2, BLANK 8; no journal entry; correction to version 3) |
| MRP99 | `Proposals/ChangeProposalTests.MRP99a_*`, `MRP99b_*` (also with `proposalIds`; production edges: changed, released) |
| MRP100 | `Proposals/ChangeProposalTests.MRP100_*` (a)–(f); edges: dates, alternative, batches, quantityBefore, location, kind, issued at save, missing line, one error per proposal, a cut drawing on a change proposal, two production changes of one order |
| MRP101 | `DraftOrderJoinTests.MRP101_*` (MO-4 supply, never a candidate); `Rules/DraftOrderJoinRuleTests.MRP101_*` (not asked) |
| MRP102 | `DraftOrderJoinTests.MRP102_*` (edge: two production drafts due the same day, number order); `Rules/DraftOrderJoinRuleTests.PX110_MRP102s_*` (canonical order) |
| MRP103 | `DraftOrderJoinTests.MRP103_*` (MRP10 unchanged, canonical JSON without C1 members; hand-made drafts with opt-in); `Rules/DraftOrderJoinRuleTests.MRP103_*` (never asked); the rest is the existing suite passing with only the edits planning-extensions C1 lists |
| MRP104 | `Proposals/ChangeFollowUpPolicyTests.MRP104_*` (held with the change follow-up; refused `order-changed` after a change; edge: approved, PO-2 at 60) |
| MRP105 | `DraftOrderJoinTests.MRP105_*` (the read); `Proposals/ChangeProposalTests.MRP105_*` (the save; edge: replaying the log rebuilds every projection and MRP94's read is identical); `Proposals/ChangeProposalPostgresTests.MRP105_edge_*` (C1-3 on PostgreSQL: `RebuildProjectionsAsync` keeps MRP94's read and its change proposal); `Rules/DraftOrderJoinRuleTests.MRP105_edge_*` (C1-3: a hand PO with `sourceRef` = the set's number and a hand MO with `sourceRef` "{set}/P-1" are not among the recorder's candidates, no proposal changes them, a save naming them is refused `order-not-found`) |
| MRP106 | `DraftOrderJoinTests.MRP106_*` |
| MRP107 | `DraftOrderPropertyTests.MRP107_*` (MRP42's histories + drafts by acceptance and by hand + random opt-in and windows; oracle for "without C1": the same history with every draft by hand); demand just after each draft; coverage counters, part (2) must see at least one change proposal) |
| `proposal-set-too-large` (C1) | `Proposals/ChangeProposalTests.Proposal_set_too_large_*` (production new and change + purchase groups + distinct changed purchase orders: 249 saved, 250 refused) |
| C1-6, scrap | `Proposals/ChangeProposalTests.A_production_change_explodes_the_rounded_increase_*` (round6(per × 1.05 × 8) − round6(per × 1.05 × 4) on the order's BOM version; the accepted order's line matches) |
| Labels, errors, PX109 | `NewDay.Contracts.Tests/PlanningDraftOrderJoinContractTests` |

### Not covered (C1)

- The set record's list of changed orders with quantity before and after (C1-8, *The set record lists each changed
  order*): the spec names no member, so it is not asserted.
- The web column text "MO-1: 4 → 8" and the module skill text.
- "Never for a cut item's cut step": a cut item's drafts have batches, so MRP101 covers the observable part only.
- `purchase.change-order` failing the whole acceptance on another invalid line (known limit): not tested.
