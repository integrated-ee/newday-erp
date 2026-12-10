# Planning extensions X1 (#549): scenarios and the tests that prove them

Spec: `docs/specs/planning-extensions.md` X1 (PX1–PX29, PX100–PX104), errata PXE1–PXE21. Surface: `SIGNATURES-X1.md`.

| Scenario | Tests |
| --- | --- |
| PX1 | `NewDay.Contracts.Tests/PlanningRulesContractTests.PX1_*`: four rules from module `planning`, built-in, no providers, en/et titles, extension point `Provided`, sourcing description, `DescribeSlot`/`DecisionRules` |
| PX2 | `PlanningRulePropertyTests.PX2_*`: 10 named givens, read with and without a session are byte-identical. The existing suite runs unchanged |
| PX3 | `PlanningRuleScenarioTests.PX3_*`: rows, proposals and basis equal to MRP23 on a kernel without G-RULES; spies 0 |
| PX4 | `PlanningRulesContractTests.PX4_*`: the 8 schemas with their members, UI metadata `rules`, reference page |
| PX5, PX6 | `PX5_*` (plan and `planning.proposals` query), `PX6_*` |
| PX7 | `PX7_*` (declined: no vendor, `planning.sourcing-declined`) and `PX7_edge_*` (unbound never declines) |
| PX8 | `PX8_*` (PlanAsync, and the three plan queries) |
| PX9, PX10, PX11 | `PX9_*` (one provider call, one load, record in the basis), `PX10_*`, `PX11_*` (record change; binding change) |
| PX12 | `PX12_*` (both directions, PXE6) |
| PX13, PX13b | `PlanningRulePlannerTests.PX13*` (`Planner.Plan` on a hand-built input, built-in and session) |
| PX14–PX18 | `PX14_*`, `PX15_*` (pure built-in in `PlanningRuleBuiltInTests`; past due, planned component edges), `PX16_*`, `PX17_*`, `PX18_*` |
| PX19–PX24 | `PX19_*` … `PX24_*` (lot-size, purchase and sourcing request edges) |
| PX24b, PX24c (#600) | `PlanningRuleMinimumsTests.PX24b_*` (MRP37, MRP37c, MRP10, MRP27, MRP35, MRP37e and MRP55b's cut-step request: effective and source values), `PX24c_*` (`toy.sourcing-minimum`: 60, the proposals query, the binding in the basis, `previous` without sourcing values, the toy as the G-RULES row words it) |
| PX25–PX29 | `PX25_*` (replay without G-RULES), `PX26_*`, `PX27_*` (G-WIDE), `PX28_*`, `PX29_*` |
| PX100 | `PlanningRulePropertyTests.PX100_*` (random histories) |
| PX101 | `PX101_*`: valid and invalid providers; a plan or one of the five codes; `rule-result-invalid` only for a result that differs from the built-in |
| PX102 | `PX102_*`: MRP42's supply check, chosen vendor among candidates, lot size within [served, bound] |
| PX103 | `PX103_*`: the same reads twice; with and without prefetch (replay into a no-prefetch catalog) |
| PX104 | `PX104_*`: a binding or a provider read moves the basis of its own company only |
| The slots' built-ins and checks | `PlanningRuleBuiltInTests`: each built-in against a reference from the spec text (property), the check texts, check order and overflow safety (PXE3) |

PX30–PX44 and PX105 are X2 (they need P3) and are not written here.

## C1: `planning.draft-order-join` (#610)

| Scenario | Tests |
| --- | --- |
| PX109 | `NewDay.Contracts.Tests/PlanningDraftOrderJoinContractTests.PX109_*` (System page, catalog, request/result/candidate schemas) |
| PX110 | `DraftOrderJoinRuleTests.PX110_*` (MRP90's request and lot-size request; MRP94's purchase request; MRP102's canonical order) |
| PX111 | `DraftOrderJoinRuleTests.PX111_*` |
| PX112 | `DraftOrderJoinRuleTests.PX112_*` |
| PX113 | `DraftOrderJoinRuleTests.PX113_*` |
| PX114 | `DraftOrderJoinRuleTests.PX114_*` |
| Built-in and check | `DraftOrderJoinRuleTests.Built_in_*`, `The_check_*` (pure; window ends included, last candidate, opt-out) |
| A provider joining a draft due after the need | `DraftOrderJoinRuleTests.Join_any_may_join_*` (late, the order's dates) |

G-RULES gains `toy.join-any`, `toy.join-never`, `toy.join-out` and the test-only recorder `toy.record-join` (answers
`previous`, as erratum PXE10's recorders).
