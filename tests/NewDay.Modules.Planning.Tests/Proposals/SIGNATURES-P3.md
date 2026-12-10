# Planning P3 and X2 (#492, #549): the public surface the tests compile against

Specs:
- `docs/specs/planning.md` P3: MRP70–MRP89, *Proposal sets and acceptance (P3)*, *Changes to other specs* (P3), and the
  errata PE33–PE46 at the end;
- `docs/specs/planning-extensions.md` X2: PX30–PX44, PX105, and the errata PXE24–PXE32.

Do not edit the tests to make them pass. If a test is wrong, say which test and why.

## Stubs added by the test author

| File | Member | State | The implementation |
| --- | --- | --- | --- |
| `src/NewDay.Modules.Planning/ProposalSets.cs` | `ProposalScope`, `CutReceipt`, `ProposalCutInput`, `ProposalInput`, `SaveProposals` (`planning.save-proposals`), `AcceptProposals` (`planning.accept-proposals`), `DiscardProposals` (`planning.discard-proposals`, `[RequiresReason]`) | contract records, **not registered** | registers the handlers (scopes in `ScopeCatalog`: save and discard `planning.propose`, accept `planning.approve`) |
| same | `SavedProposal`, `SkippedProposal`, `ProposalsSaved`, `AcceptanceFollowUp`, `ProposalsAccepted`, `AcceptanceRecorded`, `ProposalsDiscarded` | event records, not registered | registers the events; `ProposalsSaved` on `planning-proposal-set/{company:D}:{setId}`, `AcceptanceRecorded` on `planning-acceptance/{company:D}:{location}` |
| same | `AcceptedOrderRow(SetId, Kind, ProposalIds, OrderNo)` | read-model row | the async read model `planning.accepted-orders` (version 1), keyed by the follow-up id in `D` format |
| same | `PlanningProposalsInput(Func<ScheduledInputRequest, ReadScope>)` | `PrepareAsync` throws | the scheduled input (PE40), registered in `NewDay.Server` (`ServerApp.cs`); Planning declares `builder.ScheduledInput<SaveProposals>("asOf", "proposals", "basis")` |
| `src/NewDay.Kernel.Abstractions/Schedules.cs` | `ScheduleRunOutcome.Skipped`; `ScheduledInputResult.Skip` (trailing, default null); `ScheduledInputResult.Nothing(TypedError)` | `Nothing` throws | `Nothing` returns `new(null, [], Skip: reason)`; `ScheduleRunner` records `Skipped` with the reason in `Errors` and runs no step; the three outcome columns of `SchedulerModule` gain the option `skipped` (en *Skipped*, et *Vahele jäetud*) |
| `src/NewDay.Modules.Manufacturing/ProductionContracts.cs` | `CreateProductionOrder.PlannedLots`, `.SourceRef` (`[MaxTextLength(50)]`); `ProductionPlannedLot(ComponentLineNo, Lot, Quantity)`; `ProductionOrderCreated.PlannedLots` and `.SourceRef` (init); `ProductionOrderState.PlannedLots` and `.SourceRef` (init) | members, ignored by the handlers | `production.planned-lot-invalid`; `production.source-ref-invalid` (`sourceRef`, rule `max-length`, arg `max` 50, PE33); change keeps, trims and drops planned lots; release and reopen reserve them first; the order record (`ProductionOrderView`) shows `sourceRef` and `plannedLots` |
| `src/NewDay.Modules.Orders/` | `CreatePurchaseOrder.SourceRef` (`[MaxTextLength(50)]`); `PurchaseOrderCreated.SourceRef`, `PurchaseOrderState.SourceRef` (init) | members, ignored by the handler | `purchase.source-ref-invalid` (`sourceRef`, rule `max-length`, arg `max` 50, PE33); kept on the order; the record (`PurchaseOrderView`) shows `sourceRef` |

## The surface the tests read by name (no C# type is assumed)

- **The set record** (`RecordReads`, entity `planning-proposal-set`, id = `setId`).
  - Wire members: see PE37.
  - Record actions: `planning.accept-proposals` and `planning.discard-proposals`.
    - Each has prefill `setId` ← `setId`, `WhenField` `status` and `WhenEquals` `saved`.
    - Labels: en *Accept* / et *Kinnita*, and en *Discard* / et *Loobu*.
  - Record warnings:
    - `planning.proposal-skipped`: the save's warnings;
    - `planning.proposals-stale`: a set with a basis whose basis differs now;
    - `planning.stale-check-failed` (args `code`, `slot`, `provider`): when the recomputation is refused by a
      `kernel.rule-*` error;
    - `planning.proposals-superseded`: a `saved` set behind its location's acceptances (PE43);
    - for a set without a basis, the save validator's current refusals (PX40).
- **The list** `planning.proposal-set-list`.
  - Filters: `status`, `locationCode`, `origin`.
  - Newest first. Columns as PE37, with the status options labelled as the *Labels* table.
  - Entry 38 of `manufacturing`: *Planning proposals* / *Planeerimise ettepanekud*. No scope, no *New*.
- **Number series** `PLN` (not gapless).
- **Codes** (the tests use the strings; `PlanningErrors` gets the constants with `[Text]` and `[NextStep]` in en and
  et, MRP85):
  - `planning.set-id-invalid`, `set-exists`, `proposals-required`, `proposal-duplicate-id`, `proposal-set-too-large`;
  - `planning.quantity-invalid`, `date-invalid`, `pattern-not-found`;
  - `planning.cut-lot-not-found`, `cut-lot-wrong-item`, `cut-too-narrow`, `cut-over-length`, `cut-source-invalid`;
  - `planning.proposal-skipped`, `accept-needs-person` (rule `person-required`), `set-not-found`, `set-not-open`;
  - `planning.proposals-superseded`, `proposal-not-found`, `proposal-depends`;
  - `planning.proposals-stale`, `stale-check-failed`, `nothing-to-save`;
  - `planning.scope-required`, `source-invalid`, `external-ref-invalid`;
  - `production.planned-lot-invalid`, `production.source-ref-invalid` (Manufacturing), `purchase.source-ref-invalid`
    (Orders).
- **The follow-up ids.** The tests compute them independently with
  `DerivedIds.For(tenant, "planning-accept", company:D, setId, "production", proposalId)` and
  `DerivedIds.For(tenant, "planning-accept", company:D, setId, "purchase", vendor:D, currency, yyyy-MM-dd)`.
- **MCP.** The tool `planning_accept_proposals` has a description that says only a person may run it (MRP86).
- **The module skill.** `src/NewDay.Modules.Planning/skill.md` (PE39).

## Also to do

- Regenerate `contracts/` (`NEWDAY_UPDATE_CONTRACTS=1 dotnet test tests/NewDay.Contracts.Tests`) and
  `docs/system/reference/` (`python3 tools/system-docs.py generate`). The stubs change the generated contracts of the
  scheduler, `production.create-order` and `purchase.create-order`, so the snapshot tests are red until then.
- `ScopeCatalog`: the scopes `planning.propose` and `planning.approve` with their commands. Give Bookkeeping neither
  `planning.accept-proposals` nor the setup commands (MRP89).
- System docs: `docs/system/components/Planning.md`, `Manufacturing.md`, `Orders.md` and `Kernel.md` (Skipped).
