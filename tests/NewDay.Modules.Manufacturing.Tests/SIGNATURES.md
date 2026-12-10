# Manufacturing M1 (#150): scope, public signatures, open questions

The tests in this project (and `tests/NewDay.Contracts.Tests/ManufacturingM1ContractTests.cs`) were written from
`docs/specs/manufacturing.md` and the public signatures below, before any M1 implementation. The stubs compile with
warnings as errors; every handler throws `NotImplementedException`. All expected numbers come from the spec and are
recomputed in the tests with `Round2` / `Round6`, not taken from code.

## Scope

### Covered

| Spec row | Test (file `M1/…`) |
| --- | --- |
| MF1 | `WorkCenterTests.MF1_*` (version 1, key, lookup, rate on 3 Nov; a retry is a duplicate) |
| MF2 | `WorkCenterTests.MF2_*` (version 2, `rate-version-past` on `rates[1].validFrom`, earlier versions never change; the roll-up takes the rate valid on the effective date) |
| MF3 | `WorkCenterTests.MF3_*` (theory over the five refusals and their fields; 7 decimals; blocked or unknown vendor) |
| MF5 | `WorkCenterTests.MF5_*` (two records, `scope-required`, `work-center-required`, `account.in-use` on `absorptionAccount` with use `wip`; versioning; absorption account checks) |
| MF6 | `WorkCenterTests.MF6_*` (`account-allows-direct-posting` + suggestion, `account.in-use` use `inventory`, version 1, `account-locked`, `account.uses`, variance accounts change, shared WIP, settings) |
| MF10 | `BomRoutingTests.MF10_*` (draft → certified, `CertifiedBy`, where-used, graph edges; certify refusals) |
| MF11 | `BomRoutingTests.MF11_*` (`version-certified`, version used on 30 Nov / 1 Dec through the roll-up; a draft may be replaced) |
| MF12 | `BomRoutingTests.MF12_*` (theory over the five refusals and fields; a valid co-product BOM with a `returned` output) |
| MF13 | `BomRoutingTests.MF13_*` (two standard items form no cycle) |
| MF14 | `BomRoutingTests.MF14_*` (a closed version and a draft are not used: through the roll-up on 2 Dec) |
| MF15 | `BomRoutingTests.MF15_*` (certified; `hours-not-used`, `subcontract-price-not-used`, `operation-duplicate`; a BOM without routing) |
| MF16 | `BomRoutingTests.MF16_*` (the `bom` and `routing` records) |
| MF25 | `StandardCostTests.MF25_*` |
| MF26 | `StandardCostTests.MF26_*` (`item.standard-cost-missing` on stock and purchase receipts; `inventory.standard-accounts-missing`) |
| MF27 | `StandardCostTests.MF27_*` |
| MF28 | `StandardCostTests.MF28_*` (T 67.47 and TP 79.47 element by element, single-level and rolled-up, cost sheets, components first; MS 820; scrap and crew size; per-unit and group-scoped rules; a component's active standard; a hand-set entry not rolled) |
| MF29 | `StandardCostTests.MF29_*` (`component-cost-missing` + args + suggestion, nothing written; `too-many-items`) |
| MF30 | `StandardCostTests.MF30_*` (lot size 3: 31.000000 / 26.666667 / 10.666667, total 90.803334; distinguishes per-step rounding) |
| MF31 | `StandardCostTests.MF31_*` (unchanged roll-up; `version-active` on set and on a changed roll-up) |
| MF32 | `StandardCostTests.MF32_*` |
| MF35 | `ActivationTests.MF35_*` |
| MF36 | `ActivationTests.MF36_*` (SV-1, the movement, the entry, 58 / 243.60; several streams, zero left out) |
| MF37 | `ActivationTests.MF37_*` (SV-2 on 1530) |
| MF38 | `ActivationTests.MF38_*` (SV-3, restores 232.00) |
| MF39 | `ActivationTests.MF39_*` (the six refusals) |
| MF40 | `ActivationTests.MF40_*` (simulate "activate all" = execute; previews SV-1, SV-2) |
| MF41–MF43, MF48 | `PurchasePriceVarianceTests.MF4x_*`, plus the reversal of a receipt after the standard changed |
| MF44–MF46 | `StandardValuationTests.MF4x_*`, plus a transfer-in with a rule difference |
| MF47 | `StandardValuationTests.MF47_property_*` (with the costing worker running) |
| MF49 | `SalesReturnStandardTests.MF49_*`, plus a return after a new standard (Δ to 4000) |
| MF184 | `PurchasePriceVarianceTests.MF184_*` |
| MF190, MF192–MF195 (M1 part) | `NewDay.Contracts.Tests/ManufacturingM1ContractTests.cs` |
| MF196 | `ManufacturingArchitectureTests`; `NewDay.Architecture.Tests/CountryNeutralityTests` lists the assembly |
| EE pack v17 (M1) | `EstonianPackV17Tests` (accounts, PRODUCTS, inventory/orders/manufacturing setups, settings, SV/MO/MP, owner gating without Manufacturing) |

Property tests: standard valuation (`MF47_property_*`), revaluation sums and the compensating activation
(`ActivationTests.Property_*`), the PPV split (`PurchasePriceVarianceTests.Property_*`), the production graph against an
independent Tarjan oracle in any certification order (`ProductionGraphPropertyTests`), replay (`ReplayAssert` in each
property; `ManufacturingPostgresTests` on PostgreSQL), simulate = commit (`RunSimulated` on most commands, MF32, MF40).

### Deferred (with reason)

| Spec row | Reason |
| --- | --- |
| MF4 | Needs `production.post-time` (M2) |
| MF14, the order part | Production orders are M2; the "version used" is proved through the roll-up instead |
| MF13, `cost.cycles` empty | The `cost.cycles` read is M3b; the graph row's `Cycle` is checked instead |
| G-STOCK's CTRL (GR-4) | Specific costing is M2 |
| G-MO1 | Production orders are M2: the stand-in `GMo1StandIn` (B issue 42 on 3 Nov, T 10 lot T-1 received at the rule on 5 Nov) gives the same stock positions |
| MF160–MF165 | Concurrency rows need production orders (M2); M1 has one race test (two activations) |
| MF191, the M2+ parts of MF190/MF192/MF193 | Their commands are M2 or later |
| EE v17 guarded update of an existing GOODS setup | Needs an older-pack harness; left to the implementation with the pinned v17 fingerprint (`EstonianPackFingerprintTests`) |
| `standard-cost.version-items` read, `cost-version.list`, `work-center.list`, `overhead-rule.list` | Not in an M1 scenario; generated list reads |

## Public signatures

### `src/NewDay.Modules.Manufacturing` (new project, country-neutral; references Kernel.Abstractions, Finance, Inventory, Orders)

`ManufacturingModule : IModule`, `ModuleName = "manufacturing"`, registers the twelve Manufacturing command handlers
(stubs in `ManufacturingHandlers`). It is **not yet** in `NewDay.Server.Distribution`; the implementation adds it (the
contract tests need it there).

Commands (`sealed record … : Command`):

```csharp
[ContractName("work-center.create")] CreateWorkCenter(Guid CommandId, string Code, string Name, WorkCenterKind Kind = Internal, Guid? VendorId = null, IReadOnlyList<WorkCenterRate>? Rates = null, IReadOnlyList<DimensionValueRef>? Dimensions = null, bool Blocked = false)
[ContractName("work-center.update")] UpdateWorkCenter(Guid CommandId, string Code, string? Name = null, IReadOnlyList<WorkCenterRate>? Rates = null /* the whole list */, IReadOnlyList<DimensionValueRef>? Dimensions = null, bool? Blocked = null)
[ContractName("overhead-rule.set")] SetOverheadRule(Guid CommandId, string Code, DateOnly ValidFrom, OverheadBasis Basis, decimal Rate, string AbsorptionAccount, string? WorkCenterCode = null, OverheadRuleScope? Scope = null, string? Description = null)
[ContractName("manufacturing.set-posting-setup")] SetManufacturingPostingSetup(Guid CommandId, string ProductGroup, string WipAccount, string MaterialUsageVarianceAccount, string MaterialCostVarianceAccount, string LabourRateVarianceAccount, string LabourEfficiencyVarianceAccount, string MachineRateVarianceAccount, string MachineEfficiencyVarianceAccount, string OverheadVarianceAccount, string SubcontractingVarianceAccount, string CostDifferenceAccount, string AbnormalLossAccount)
[ContractName("manufacturing.set-settings")] SetManufacturingSettings(Guid CommandId, string AppliedLabourAccount, string AppliedMachineAccount)
[ContractName("bom.save-version")] SaveBomVersion(Guid CommandId, string ItemNo, string VersionCode, DateOnly ValidFrom, IReadOnlyList<BomLine> Lines, BomKind Kind = Standard, IReadOnlyList<BomOutput>? Outputs = null)
[ContractName("bom.certify")] CertifyBomVersion(Guid CommandId, string ItemNo, string VersionCode)
[ContractName("bom.close-version")] CloseBomVersion(Guid CommandId, string ItemNo, string VersionCode)
[ContractName("routing.save-version")] SaveRoutingVersion(Guid CommandId, string ItemNo, string VersionCode, DateOnly ValidFrom, IReadOnlyList<RoutingOperation> Operations, decimal StandardLotSize = 1m)
[ContractName("routing.certify")] CertifyRoutingVersion(Guid CommandId, string ItemNo, string VersionCode)
[ContractName("routing.close-version")] CloseRoutingVersion(Guid CommandId, string ItemNo, string VersionCode)
[ContractName("standard-cost.roll-up")] RollUpStandardCost(Guid CommandId, string VersionCode, IReadOnlyList<string> ItemNos)
```

Values: `WorkCenterKind {Internal, Subcontract}`, `WorkCenterRate(DateOnly ValidFrom, decimal LabourRate, decimal MachineRate = 0m)`,
`OverheadBasis {WorkCenterHour, MaterialPercent, PerUnit}`, `OverheadRuleScope(string? ItemNo = null, string? ProductGroup = null)`,
`BomKind {Standard, CoProduct}`, `BomOutputRole {CoProduct, ByProduct, Returned}`, `VersionStatus {Draft, Certified, Closed}`,
`BomLine(string ComponentItemNo, decimal QuantityPer, decimal ScrapPercent = 0m, string? LocationCode = null)`,
`BomOutput(string ItemNo, decimal QuantityPerBatch, BomOutputRole Role = CoProduct, decimal? Weight = null, decimal? FixedValue = null, string? ReturnsComponent = null)`,
`RoutingOperation(int OperationNo, string WorkCenterCode, string? Description = null, decimal SetupHours = 0m, decimal RunHours = 0m, decimal CrewSize = 1m, decimal? SubcontractPrice = null)`.

Events: `bom.version-saved BomVersionSaved(ItemNo, VersionCode, ValidFrom, Kind, Lines, Outputs)`,
`bom.version-certified BomVersionCertified(ItemNo, VersionCode, CertifiedBy)`, `bom.version-closed BomVersionClosed(ItemNo, VersionCode)`,
`routing.version-saved RoutingVersionSaved(ItemNo, VersionCode, ValidFrom, StandardLotSize, Operations)`,
`routing.version-certified RoutingVersionCertified(ItemNo, VersionCode, CertifiedBy)`, `routing.version-closed RoutingVersionClosed(ItemNo, VersionCode)`.
Work centers, overhead rules, setups and settings are records (`Decision.Save`), no events.

States and rows: `WorkCenterState(Code, Name, Kind, VendorId, Rates, Dimensions, Blocked)`, `WorkCenterRates.On(rates, date)`,
`OverheadRuleVersion(ValidFrom, Basis, Rate, AbsorptionAccount, WorkCenterCode, Scope)`, `OverheadRuleState(Code, Versions)`,
`ManufacturingPostingSetupState(…same fields as the command…)`, `ManufacturingSettingsState(AppliedLabourAccount, AppliedMachineAccount)`,
`BomVersionState(VersionCode, ValidFrom, Kind, Status, Lines, Outputs, CertifiedBy)`, `BomState(ItemNo, Alternative, Versions)`,
`RoutingVersionState(VersionCode, ValidFrom, Status, StandardLotSize, Operations, CertifiedBy)`, `RoutingState(ItemNo, Versions)`,
`ProductionCycle(Key, Members /* ordinal */, FormedOn)`, `ProductionGraphItemRow(ItemNo, MadeFrom, UsedIn /* ordinal */, Cycle)`,
`BomWhereUsedRow(Id, ComponentItemNo, ItemNo, VersionCode, QuantityPer)`, `BomView(ItemNo, Versions)`, `RoutingView(ItemNo, Versions)`.

Names: `ManufacturingReadNames` `work-center`, `bom`, `routing`, `bom.where-used`. `ManufacturingStreams`: categories
`manufacturing.work-center`, `.overhead-rule`, `.bom`, `.routing`, `.posting-setup`, `.settings`, `.production-graph-item`;
keys `{company:D}:{code}`, `Bom(company, item, alternative = "1")` → `{company}:{item}:{alternative}`, `Settings(company)` → `{company:D}`.

### `src/NewDay.Modules.Inventory` (standard cost, decision 2: Inventory's own)

`StandardCostContracts.cs` (handlers in `StandardCostHandlers`, stubs, not registered yet):

```csharp
CostElements(decimal Material = 0, MaterialOverhead = 0, Labour = 0, Machine = 0, ManufacturingOverhead = 0, Subcontracting = 0) { decimal Total }
enum StandardCostSource { Set, RollUp }
CostSheetComponent(string ItemNo, decimal QuantityPer /* with scrap */, decimal UnitCost)
CostSheetOperation(int OperationNo, string WorkCenterCode, decimal Hours, decimal CrewSize, decimal LabourRate, decimal MachineRate, decimal OverheadRate, decimal? SubcontractPrice)
CostSheet(IReadOnlyList<CostSheetComponent> Components, IReadOnlyList<CostSheetOperation> Operations)
StandardCostEntry(string VersionCode, CostElements Elements /* single level */, CostElements RolledUp, StandardCostSource Source, CostSheet? Sheet)
StandardCostState(string ItemNo, IReadOnlyList<StandardCostEntry> Entries, string? ActiveVersion, DateOnly? ActiveFrom)
CostVersionState(string Code, string Description, DateOnly EffectiveDate)
[ContractName("standard-cost.create-version")] CreateCostVersion(Guid CommandId, string Code, string Description, DateOnly EffectiveDate)
[ContractName("standard-cost.set")] SetStandardCost(Guid CommandId, string VersionCode, string ItemNo, CostElements Elements)
[ContractName("standard-cost.activate")] ActivateStandardCost(Guid CommandId, string ItemNo, string VersionCode, DateOnly PostingDate)
[ContractName("cost-version.created")] CostVersionCreated(Code, Description, EffectiveDate) : Event
[ContractName("standard-cost.set")] StandardCostSet(ItemNo, VersionCode, Elements) : Event
[ContractName("standard-cost.rolled-up")] StandardCostRolledUp(ItemNo, VersionCode, Elements, RolledUp, CostSheet Sheet, bool Unchanged) : Event
[ContractName("standard-cost.activated")] StandardCostActivated(ItemNo, VersionCode, string? PreviousVersion, PostingDate, string? DocumentNo, IReadOnlyList<StandardRevaluationLine> Revaluations) : Event
StandardRevaluationLine(string LocationCode, decimal Quantity, decimal ValueBefore, decimal Value /* round(Q × new) − V */)
StandardCostStreams: CostVersion(company, code) → inventory.cost-version/{company:D}:{code}; StandardCost(company, item) → inventory.standard-cost/{company:D}:{item}
StandardCostNumberSeries.StandardRevaluation = "SV"
```

Changed: `StockMovementKind.StandardRevaluation` (wire `standard-revaluation`); `SetInventoryPostingSetup` gains optional
`PurchasePriceVarianceAccount`, `StandardRevaluationAccount` (labelled en/et); `InventoryPostingSetupState` gains the same
two optional members. `contracts/*.json` and `docs/system/reference/inventory.md` are regenerated for these.

### `src/NewDay.Modules.Orders`

`OrderLineFacts.Standard = "order.standard"` (explain fact, en "Standard cost", et "Standardkulu").

### What the implementation must add that is not a signature

Labels (en, et) and `[Reference]`s on every new command field (MF190, MF194: `workCenterCode` → `work-center`, item
fields → `item`, standard-cost `versionCode` → `cost-version`), scopes in `ScopeCatalog`, error texts (MF195),
Manufacturing in the shipped distribution, EE pack v17 and its pinned fingerprint.

## Open spec questions (my reading in each case; the tests follow it)

1. **MF2 `rates[1].validFrom`.** Read as: `work-center.update` `rates` is the whole list, so "add one from 1 Nov" sends
   `[1 Oct, 1 Nov]`, and index 1 is refused because 1 Nov is not after the last stored version (4 Nov). Changing or
   dropping a stored version is refused with the same code (not stated in the spec).
2. **MF3 field.** The scenario says `work-center.rate-invalid` (`rates[0].labourRate`); the error table says `rates[i]`.
   The test follows the scenario.
3. **MF37 "STD-2027 rolled for T".** A roll-up on 1 Dec takes ASSY at 32.00 (labour 25.00, total 69.31), not the 68.31
   the row states. The tests set T's STD-2027 entry by hand with the row's elements (22.20 / 1.11 / 24.00 / 15.00 / 6.00).
4. **MF12 vs MF192.** MF192 places role `returned` and `returnsComponent` in M3b, but MF12 (M1) tests them; included in
   M1. `returnsComponent` names an input **item**, not a line number.
5. **MF193 `work-center.*`, `overhead-rule.set` events.** In this kernel records emit no events; the tests do not expect
   them. Note the event name `standard-cost.set` equals the command's.
6. **MF6 "WIP 1520 while it allows direct posting".** Under pack v17 1520 never allows direct posting; the test uses a new
   group PARTS and account 1525 to reach the refusal.
7. **PRODUCTS general posting setup.** v17 lists none, but selling T needs one; the givens add Domestic × PRODUCTS →
   3000 / 4000. Should the pack ship it?
8. **G-MO1 stand-in.** MF36–MF38, MF40 and MF49 use stock moves instead of MO-1 (M2). MF38 runs after MF37 to reach SV-3.
9. **MF49 credits 4010 (COGS).** That needs SH-7 invoiced; an uninvoiced shipment's return credits SNI 1510 (OR150). The
   test invoices the shipment first.
10. **Settings' applied accounts.** No rule is given for their validation; the tests check the state only.
11. **Absorption account refusal codes** (an account allowing no direct posting, a blocked one): unspecified; the test
    checks the field `absorptionAccount` only.
12. **MF45 "a count at 1 with `unitCost`".** With 2 on hand a count at 1 is a shortage, but the rule refuses a *surplus*
    with a unit cost. The test counts 3 (a surplus). Is a shortage with `unitCost` also refused?
13. **Account categories of 4040, 4050, 4060, 4070, 4400.** Only 4030's is stated (expense); the tests expect expense with
    direct posting for all of them.
14. **MF39 `standard-cost.already-active` field.** The table gives `versionCode`; the test checks the code only.
15. **Contract fields of later increments.** `capitalisationAccount`, `alternative`, `abnormalTolerancePercent`,
    `overOutputTolerancePercent`, `provisionalUnitCost` are left out of the M1 stubs (MF192 places them in M2/M3/M3b).
