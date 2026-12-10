# Planning P3 and X2 (#492, #549): scenarios and the tests that prove them

Specs:
- `docs/specs/planning.md` P3 (MRP70–MRP89, errata PE33–PE46);
- `docs/specs/planning-extensions.md` X2 (PX30–PX44, PX105, errata PXE24–PXE32).

Surface: `SIGNATURES-P3.md`. Test files are under `tests/`; the Planning ones are in
`NewDay.Modules.Planning.Tests/Proposals/`. Every save, accept and discard in the Planning tests is simulated first: the
simulation must write nothing, draw no number and give the same steps as execute (`ProposalKit.SimulateThenExecute`).

| Scenario | Tests |
| --- | --- |
| MRP70 | `SaveProposalsTests.MRP70_*`. The saved figures equal the read's, cuts included. The plan and basis are unchanged. The tests also cover: only PLN is drawn, a retry is the kernel's duplicate, `setId` defaults to the command id, and the header's note, origin and saver. Also `ProposalSetRecordTests.MRP82_*` |
| MRP71 | `SaveProposalsTests.MRP71_*`. The handler computes quantity 6, cut 9 m used / 24 m left, the areas and the costs 288 / 9 / 297 / 49.5, whatever quantity is sent |
| MRP72 (a)–(m) | `SaveProposalsTests.MRP72*`. Each case is pinned with its field and args. The tests also cover these boundaries: exactly the available length, 249 follow-ups, a set id of 50 characters, due = start. Also: cuts counted across proposals, receipts and purchase proposals over their length, a blocked pattern, `pattern-mismatch` (version V2), duplicate ids, unknown or blocked items and vendors, and "simulate gives each refusal identically" |
| MRP73 | `AcceptProposalsTests.MRP73_*`: four steps in simulate and execute; the follow-up texts and derived ids; the root's two events; acceptance version 1; drafts with `sourceRef` and planned lots; read-model rows; the record's created orders; a rebuild gives the same rows; other orders' events are ignored; a retry is a duplicate |
| MRP73b | `AcceptProposalsTests.MRP73b_*`: refused at `Steps[2]` (`item.blocked`); `Steps[1]` succeeded; nothing written; the set is still saved |
| MRP73c | `AcceptProposalsTests.MRP73c_*`: MRP54's set (production, then the V2/USD/20 Dec group with its derived id); the group order (vendor name, then currency and order date); the line order; the default price from sourcing |
| MRP74 (a)–(e) | `AcceptProposalsTests.MRP74*`: agent refused (rule `person-required`); a partial acceptance with P-2 declined; set-not-open (args `status`); discard (and its reason is required); proposal-depends (`needs` P-6); unknown set or proposal; the reason is kept |
| MRP74b | `AcceptProposalsTests.MRP74b_*`: S2 superseded (`savedAt` 0, `current` 1), then discarded; STORE is not affected; S3 at version 1 is accepted (version 2, PE34); the superseded warning on the record (PE43) |
| MRP75 | `AcceptProposalsTests.MRP75_*`: the six rows with the drafts and `plannedLot`; no proposals; a new basis |
| MRP76 | `AcceptProposalsTests.MRP76_*`: release reserves K-23 6; after a 4 m issue, K-23 3 and 3 without a lot; batches 1 trims to K-23 3; changing line 1's item drops the lots (PE36); a higher quantity keeps them. Also `NewDay.Modules.Manufacturing.Tests/Planning/PlannedLotsTests` |
| MRP77 | `AcceptProposalsTests.MRP77_*`: a receipt makes the record stale and the set can still be accepted; a receipt outside the scope does not |
| MRP78 | `AcceptProposalsTests.MRP78_*`: P-1 again, nothing for BLANK, P-1/1 covered by MO-4 1 and MO-5 3 |
| MRP79 | `ScheduledProposalsTests.MRP79_*`: the real `ScheduleRunner` on 7 and 8 Dec gives PLN-1 and PLN-2 with `asOf` set to the occurrence date, the read's basis and ids, keyed by the command id, saved by P, and nothing accepted. A unit test of the input checks what is filled and what is kept |
| MRP79b | `ScheduledProposalsTests.MRP79b_*`: 9 Dec is `Skipped` (`planning.nothing-to-save`, `scope`), with no PLN drawn and only the run record written; 10 Dec with new demand gives PLN-3 (PE38); the input answers `Nothing`. Kernel: `NewDay.Kernel.Tests/Scheduling/ScheduleSkippedTests`: Skipped, all or nothing, the next occurrence, null without a skip still refused, `lastOutcome` `skipped` in the list and the record, and the option labels |
| MRP80 (entry 38), MRP84, MRP85, MRP86 (tool) | `NewDay.Contracts.Tests/PlanningP3ContractTests`: the commands with REST, MCP, labels, scopes and provider-safe schemas; the save labels; `plannedLots` and `sourceRef` (with `maxLength` 50, PE33); the four events; the list's columns and filters; entry 38; the accept tool's description; every code's texts |
| MRP83, MRP89 | `NewDay.Host.Tests/PlanningP3HostTests`: `/me/commands` for the admin, for an agent with `planning.propose` only, and for the accountant; the scope catalog. `ProposalSetRecordTests.MRP83_*`: the record actions and the list's order and filters |
| MRP86 (skill) | `PlanningSkillTests` (PE39) |
| MRP81 | `web/e2e/planning-web.spec.ts` `MRP81*` (mock e2e): *Fill in Item to see this.* and no request; then *Fill in Location*; MRP51's six rows with the status as option labels; `itemNo=DOOR,BLANK` as one parameter with two chips; a row opens `/records/item/DOOR`; in Estonian *Ettepanekuga*, *Kaetud* and 07.12.2026. The grid itself (LV81–LV83, FP71–FP74, the option labels and the date) is `web/src/views/GridViewRenderer.planning.test.tsx` (P1) |
| MRP82 (web form) | `web/e2e/planning-web.spec.ts` `MRP82*` (mock e2e): *Save proposals* on *Planned orders* opens the form, simulates (a `PLN-n` preview and P-1 … P-3), and executes the body of the read: PLANT, `asOf` 2026-12-07, `scope` {[DOOR], 90}, the read's basis, the three proposals mapped as PE40 (batches and `lot` cuts); execute opens the set record keyed by the command id with the previewed number (PE47). `web/mock/planning.test.ts` `MRP82 on the mock`: the preview number is the number drawn, the set is keyed by the command id |
| MRP83 (web) | `web/e2e/planning-web.spec.ts` `MRP83*` (mock e2e): PLN-1 from *Planning proposals*; *Accept* simulates three distinct MO previews; *Accept proposals* sends `proposalIds` [P-1, P-2, P-3]; the record shows *Accepted*, no *Accept* or *Discard*, three created orders |
| MRP87 | `web/mock/planning.test.ts` (vitest on `MockServer`): entries 36, 37, 38 and 90 (query, en/et title, `create: false`, scope); MRP51's six requirement rows with their parts, header members and one basis; P-1 … P-3 with MRP51's figures and cuts; PLN-1 in the list and its record; the acceptance simulation's root, `followUps` and three `production.order-created` with MO previews, writing nothing; its execution draws the previewed numbers as drafts and the set is accepted |
| MRP88 | `web/e2e-real/planning.spec.ts` (real host): G-PLAN and G-PATTERNS over REST with the dates moved so 7 Dec is today (PE47); the admin saves on *Planned orders* (PLN-1), accepts on the record; three draft orders DOOR, BLANK, BLANK with `sourceRef` PLN-1/P-1 … P-3; the record lists them as created orders once the read model applied them (polled: the *Being recorded* lag); *Material requirements* shows SO-1/1 *Covered* and no *Proposed* cell; `planning.proposals` is empty |
| PX30, PX31 | `ExternalProposalsTests.PX30_*`, `PX31_*`: source and externalRef stored; MRP71's figures; origin external or plan; saved by; no warnings |
| PX32–PX34 | `ExternalProposalsTests.PX32_*`, `PX33_PX34_*` (eight bad values with `max`), `PX33_*` (boundaries; markup stored as given) |
| PX35, PX44 | `ExternalProposalsTests.PX35_*`, `PX44_*`: the same follow-ups, ids and order numbers as the baseline |
| PX36, PX38 | `ExternalProposalsTests.PX36_*`, `PX38_*` (agent, plugin and system actors) |
| PX37 | `PlanningP3HostTests.PX37_*` (403; PXE25) |
| PX39 | `ExternalProposalsTests.PX39_*`, in both orders |
| PX40 | `ExternalProposalsTests.PX40_*`: the re-check warning with its args, no stale warning, acceptance still commits (PXE26); a set with a basis gets the stale check instead |
| PX41 | `ExternalProposalsTests.PX41_*`: replay without the toys gives `stale-check-failed` (`code`, `slot`, `provider`); the record renders and offers both actions |
| PX42 | `ExternalProposalsTests.PX42_*` and `ProposalSetRecordTests.MRP83_the_list_*` |
| PX43 | `ExternalProposalsTests.PX43_*` (re-simulation on the replayed pre-state, PXE29) |
| PX105 | `ProposalPropertyTests.PX105_*` (random proposal lists; not vacuous: some are accepted) |
| Invariant: Supersession, No writes, replay | `ProposalPropertyTests.Supersession_*`: random save, accept (person or agent) and discard; at most one acceptance per location and version; the stream counts acceptances; MO and PO numbers equal the follow-ups; the ids are derived; replay gives the same set states. `ProposalPostgresTests.Supersession_*` (two concurrent acceptances commit exactly one; a retry is a duplicate) and `Concurrent_saves_*` |
| Invariant: Cut feasibility (saved cuts) | `ProposalPropertyTests.Cut_feasibility_*`: an independent oracle of G-PLAN's lots and patterns; simulation only |
| Changes to other specs | `PlannedLotsTests` (Manufacturing): create, the three refusals, equal to expected, release (lot first, partial, none), trim, keep, drop on a new item or a removed line, the record, `source-ref-invalid` over 50 characters (PE33). `PurchaseSourceRefTests` (Orders): the event, the state, the record, `source-ref-invalid` (PE33) |

## Not covered

- `production.reopen-order` reserving planned lots again: closing an order needs postings the givens do not have.
- *Being recorded* / *Salvestamisel*: the in-memory kernel folds the read model right after the commit, so the lag
  cannot be observed. MRP88 polls until the created orders show; it does not catch the *Being recorded* text itself.
- No vitest component test for the *Save proposals* list action: the spec does not say how a grid view declares an
  action prefilled from its query (PE47), so the form's prefill is tested through the browser (mock e2e) only.
- PE41, PE42, PE44 (no price and no sourcing): proposed readings only.
