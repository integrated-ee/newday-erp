# Planning P1 (#492): the public surface the tests compile against

Spec: `docs/specs/planning.md` (P1: MRP1–MRP47, the P1 rows of MRP80–MRP85, the "Changes to other specs" of P1, and
the amendments FP70–FP74 and LV80–LV84). Errata PE1–PE15 are at the end of the spec.

## What the implementation does with this project

- **Create `src/NewDay.Modules.Planning`** (it does not exist), add it to `NewDay.slnx` and to the shipped distribution
  (`NewDay.Server.Distribution.Modules()`, after Manufacturing), and add the commented `ProjectReference` in
  `NewDay.Modules.Planning.Tests.csproj`.
- **Move every type of `Stubs/PlanningP1.Stubs.cs`** to the new project, same namespace (`NewDay.Modules.Planning`),
  and delete the stub file. A type left in both places is CS0436 (an error under warnings-as-errors).
- Do not edit the tests to make them pass. If a test is wrong, say which and why.

## Types (namespace `NewDay.Modules.Planning`)

| Type | Shape and meaning |
| --- | --- |
| `PlanningModule : IModule` | `Name` "planning"; registers both commands, the two records, the five queries, their list indexes, the views (entries 36, 37, 90) and the error texts |
| `PlanningScopes` | `Setup` "planning.setup", `Propose` "planning.propose", `Approve` "planning.approve" |
| `PlanningReadNames` | `Requirements` "planning.requirements", `Proposals` "planning.proposals", `Plan` "planning.plan" (PE13), `ItemParameterList` "planning.item-parameter-list", `SourcingList` "planning.sourcing-list"; record entities `ItemParameters` "planning-item", `Sourcing` "planning-sourcing" |
| `PlanningStreams` | `ItemCategory` "planning-item", `Item(company, itemNo, locationCode)` → key `{company:D}:{item}:{location}`; `SourcingCategory` "planning-sourcing", `Sourcing(company, itemNo, vendorId)` → key `{company:D}:{item}:{vendor:D}` |
| `PlanningErrors` | the P1 codes: `ParameterInvalid`, `NominalNeedsLengthItem`, `SourcingVersionPast`, `CycleInScope`, `ScopeTooLarge`, `PlanChanged`; warnings `PartialScope`, `ReplenishmentNone`, `NoSourcing`, `RateMissing` |
| `PlanningReplenishment` | `Purchase`, `Production`, `None` (wire `purchase`, `production`, `none`) |
| `SetItemPlanningParameters` | `[ContractName("planning.set-item-parameters")]` (CommandId, ItemNo, LocationCode, Replenishment?, LeadTimeDays, SafetyStock, MinimumQuantity, OrderMultiple, BatchWindowDays, NominalLength?, NominalWidth?, RemnantLength?); a record version (`Decision.Save`), no event, no entry |
| `SetSourcing` | `[ContractName("planning.set-sourcing")]` (CommandId, ItemNo, VendorId, ValidFrom, UnitPrice, Currency, LeadTimeDays, MinimumQuantity, OrderMultiple, Blocked); appends a version |
| `ItemPlanningParametersState`, `SourcingState(ItemNo, VendorId, Versions)`, `SourcingVersion(ValidFrom, UnitPrice, Currency, LeadTimeDays, MinimumQuantity, OrderMultiple, Blocked)` | the record states (versions oldest first) |
| `ItemPlanningParameterListRow`, `SourcingListRow` | the rows of the two setup lists (one row per sourcing version, with `VendorName`) |
| `PlanRequest(LocationCode, ItemNos, AsOf?, HorizonDays?)` | the read's parameters; `AsOf` null is `ReadScope.Today`, `HorizonDays` null is 90 |
| `PlanResult(Header, Requirements, Proposals)`, `PlanHeader(AsOf, HorizonEnd, LocationCode, Scope, Warnings, Basis)`, `PlanScopeItem(ItemNo, Level)` | the whole plan (PE1); warnings are `TypedError`s with `Args` |
| `RequirementRow`, `CoveragePart`, `RequirementKind`, `CoverageStatus`, `CoverageSource` | a requirement row and its coverage parts (wire names camelCase, enums kebab-case) |
| `ProposalRow`, `ProposalPegging`, `ProposalKind` | a proposal row and its pegging |
| `PlanRow(Id, ItemNo, LocationCode, AsOf, HorizonDays, HorizonEnd, Scope, Status, Warnings, Basis)`, `PlanWarning(Code, Field, Args)` | the one row of `planning.plan` (PE13): the header with the plan's status (the worst row status, `covered` for none) |
| `PlanningReads.PlanAsync(ReadScope, PlanRequest, CancellationToken)` | computes the plan; throws `QueryRefusedException(TypedError)` for a refusal |

`planning.plan` over `PlanRow` answers one row and no cursor; its filters, `[Filter]` flags, refusals and read bound are
those of `planning.requirements`. It is also the agents' read tool `planning_plan` (read-only; inputs `itemNo`,
`locationCode` required, `asOf`, `horizonDays`; provider-safe), which answers what `GET /queries/planning.plan` answers
(`tests/NewDay.Host.Tests/PlanningPlanHostTests.cs`). No query is an MCP tool today; P1 needs this one (PE13).

Both rows queries (`planning.requirements` over `RequirementRow`, `planning.proposals` over `ProposalRow`) page over
`PlanAsync`'s result with `limit`/`after`; their cursor carries the basis (a changed basis is `planning.plan-changed`
on `after`; a cursor that does not parse throws `FormatException`, which REST answers 400 `query.invalid-paging`).
Their filters are row members: `itemNo` `[Filter(Lookup = "item", Multiple = true, Required = true)]`, `locationCode`
`[Filter(Lookup = "location", Required = true)]`, `asOf`, `horizonDays`; `planning.requirements` has
`[OpenField("itemNo")]` with entity `item`.

## Changes outside Planning that the tests need

- **Kernel** (`NewDay.Kernel.Abstractions`): `FilterAttribute` gains `bool Multiple` and `bool Required` (default
  false). The UI metadata generator (`src/NewDay.Contracts/Generation/ReadMetadata.cs`) writes `filterMultiple` and
  `filterRequired` per query, in the query's filter order, only for filters of the query (FP70, LV80).
- **Orders**: the list index `purchase-open-item-lines` over `purchase-order` (found by name suffix, so
  `orders.purchase-open-item-lines` is fine): partition `{company:D}|{item}|{location}`, one entry per open item line
  (`tests/NewDay.Modules.Orders.Tests/Planning`).
- **Manufacturing**: the list indexes `production-open-components` and `production-open-outputs` over
  `production-order` (same rules; `tests/NewDay.Modules.Manufacturing.Tests/Planning`).
- **Web** (`web/src`): `QueryMeta` gains `filterMultiple?: string[]` and `filterRequired?: string[]`; `adaptQuery`
  reads them like `filterLookups` (FP43); the grid's multi-value picker shows each value as a chip labelled by its
  option's label with a button named "Remove {label}" (et "Eemalda {label}"); the grid sends no request and shows
  `queryPreview.fillFirst` while a required filter is empty; `validateView` refuses a view missing a required filter
  (`view.invalid-shape` at `filters`, one issue per missing filter in `filterRequired` order, naming the filter in the
  message, or in `args.missing` if `ViewIssue` gains args; PE15).

# Planning P2 (#492): the public surface the P2 tests compile against or read

Spec: `docs/specs/planning.md` P2 (MRP50–MRP66) and errata PE23–PE30. The tests construct only `SetCutPattern` and
`CutPatternPiece`, stubbed in `Stubs/PlanningP2.Stubs.cs`: move them to `src/NewDay.Modules.Planning` (same namespace)
and delete the stub file. Everything else is read by wire name (camelCase members, kebab-case enum values).

| Surface | Shape |
| --- | --- |
| `SetCutPattern` | `[ContractName("planning.set-cut-pattern")]` (CommandId, ItemNo, Alternative, Pieces, Blocked = false), scope `planning.setup`, en "Set cutting pattern", et "Määra lõikemuster"; a record version of `planning-cut-pattern/{company:D}:{item}:{alternative}` (no journal entry) |
| `CutPatternPiece` | (ItemNo, Width, Count): width > 0 with ≤ 3 decimals, count ≥ 1 (`planning.parameter-invalid` on `pieces[i].width` / `pieces[i].count`, suggestion `planning.set-cut-pattern`) |
| pattern state (wire) | `itemNo`, `alternative`, `pieces` [{`itemNo`, `width`, `count`}], `blocked`, `usedWidth` (Σ width × count), `pieceLength` (ℓ, the input's quantity per batch of the version checked), and the input item of that version (PE26) |
| `planning.cut-pattern-list` | list query, filter `itemNo` (`[Filter(Lookup = "item")]`); one row per record (current version): `itemNo`, `alternative`, `usedWidth` (*Used width (mm)*), `pieceLength` (*Piece length*), `version`, …; entry 92 of manufacturing (PE24) |
| errors | `planning.pattern-input-invalid` (field `alternative`, arg `reason` `kind`/`inputs`/`not-length`/`no-width`, suggestion `bom.save-version`), `planning.pattern-output-unknown` (`pieces[i].itemNo` or `itemNo`, suggestion `bom.save-version`), `planning.pattern-mismatch` (warning: args `item`, `alternative`, `version` = the BOM version code) |
| `ProposalRow` gains | `excessPieces` [{`itemNo`, `count`}], `cuts` [cut], `materialCost`, `byProductValue`, `operationCost`, `totalCost` (2 decimals), `costPerUnit` (6 decimals); the costs are null and the lists empty on a proposal that is not a cut proposal (PE23, PE28) |
| cut (wire) | `source` (text: the lot, `ORDER/LINE`, or the purchase proposal's id), `class`, `lot`, `orderNo`, `lineNo`, `proposalId`, `batches`, `lengthUsed`, `lengthLeft`, `endPiece`, `inputArea`, `itemArea`, `otherArea`, `scrapArea`, `yieldPercent`, `scrapPercent`; labels as the spec's Labels table |
| `CoveragePart` gains | `class` (`remnant`, `opened`, `new`, `incoming`, `purchase`, labelled as the Labels table; set on the parts of a cut proposal's material row), `plannedLot` (bool; P3 sets it) |
