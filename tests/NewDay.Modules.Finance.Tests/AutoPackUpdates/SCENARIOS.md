# #505: which test proves which scenario

Spec: `docs/specs/auto-pack-updates.md`. Signatures: `SIGNATURES.md`. Stubs: `stubs.patch` (not committed in `src/`).

## Where each scenario is tested

| Scenarios | Test file |
| --- | --- |
| AP1, AP2, AP9 | `tests/NewDay.Modules.Finance.Tests/AutoPackUpdates/PackStepKindTests.cs` |
| AP3, AP4, AP5 (shipped EE and EU) | `tests/NewDay.Localization.EE.Tests/PackHistory/EstonianPackKindTests.cs`; again in `tests/NewDay.Architecture.Tests/PackStepKindArchitectureTests.cs` |
| AP6 | `tests/NewDay.Contracts.Tests/AutoPackUpdatesContractTests.cs`; IC1 list in `InternalCommandContractTests.cs` |
| AP7, AP8 | `tests/NewDay.Architecture.Tests/PackStepKindArchitectureTests.cs` |
| AP10–AP14 (AP14 as a property over all 32 company states × 3 packs) | `.../AutoPackUpdates/SetupPackPlannerTests.cs` |
| AP20–AP24, AP29–AP30, AP32–AP33, AP35–AP39, Auto fold and replay | `.../AutoPackUpdates/ApplyAdditionsTests.cs` |
| AP25–AP27, AP35, AP36, the add-only rules of section 5 | `tests/NewDay.Kernel.Tests/AddOnlyPlanTests.cs` |
| AP28 | `AddOnlyPlanTests.cs` (fingerprint); `tests/NewDay.Host.Tests/PackUpdateHostTests.cs` (`POST /plans` with `addOnly`) |
| AP31, AP-P2, AP-P3 (toy pack, 32 states), each step id once | `.../AutoPackUpdates/ConfluencePropertyTests.cs` |
| AP32 (accountant, 403), AP34 | `PackUpdateHostTests.cs` |
| AP40–AP44, AP47, AP49, AP49a | `.../AutoPackUpdates/PackUpdateRunnerTests.cs` |
| AP45, AP46, AP48 (Docker) | `PackUpdateHostTests.cs` |
| AP50–AP52, AP56 | in memory: `tests/NewDay.Localization.EE.Tests/PackHistory/EstonianAutoUpdatePropertyTests.cs`; on the host: `PackUpdateHostTests.cs` |
| AP53, AP-P1, AP-P3 on the shipped pack (versions 1–16 × 4 module sets × 1500 changed or not = 128 cases) | `EstonianAutoUpdatePropertyTests.cs` |
| AP54, AP55 | `PackUpdateHostTests.cs` (AP54 also in memory: planner empty at 17) |
| AP60 | `tests/NewDay.Kernel.Tests/SystemModules/SystemOverviewAutoUpdateTests.cs`; the reader's `HeldNow` and `Auto` in `.../AutoPackUpdates/CountryPackReaderAutoTests.cs` |
| AP61 | SM20 in `SystemModulesContractTests.cs`, HK71 in `KeyFiguresContractTests.cs`; web adapter in `web/src/api/system.test.ts` |
| AP62–AP66 | `web/src/system/SystemModulesAutoUpdate.test.tsx` |
| AP67 | `web/src/home/HomeKeyFigures.test.tsx` (AP67 describe); link kind `page` in `web/src/api/keyFigures.test.ts` |
| AP68 | `web/e2e/auto-pack-updates.spec.ts` (Playwright, mock) |
| AP69 | `PackUpdateHostTests.cs`; in-process count in `tests/NewDay.Modules.Reporting.Tests/KeyFiguresPackUpdatesTests.cs` |
| Section 10 fixture | `tests/NewDay.Localization.EE.Tests/PackHistory/EstonianPackHistory.cs` and its checks in `EstonianPackHistoryTests.cs` (all pass today) |

## Existing tests changed

These tests change because the new behaviour changes them; none was changed to make it pass.

- `tests/NewDay.Modules.Finance.Tests/SetupPackTests.cs`: the `Step` helper passes `PackStepKind.Additive`, because the
  constructor now requires a kind.
- `tests/NewDay.Kernel.Tests/SystemModules/SystemOverviewTests.cs` (SM12–SM16): each expected `SystemCompanyPack`
  gains `Status` and `AutoUpdate` null. SM12–SM14 fail against the stub, which returns `UpToDate` everywhere.
- `tests/NewDay.Modules.Inventory.Tests/OlderEstonianPack.cs` now uses `EstonianPackHistory.At(11)`, as section 10
  requires. The file is linked into the inventory project.
  - `PackUpgradeGuardTests.cs` (INV19a) and `InventoryPostgresReadTests.cs`: "no inventory setup" is narrowed to
    GOODS, and the expected warning to the GOODS one. From the real v11 the upgrade also brings `inventory-setup:PRODUCTS`
    (v17), and a changed 4000 stops that setup as well.
  - `PostingSetupTests.cs:262`: uses `s with { Create = … }`.
- `tests/NewDay.Host.Tests/InventorySetupWarningsHostTests.cs`: uses `s with { Create = … }`. Its version-minus-one
  pack is unchanged.
- `tests/NewDay.Modules.Reporting.Tests/KeyFiguresTests.cs`:
  - HK18 gains `("pack-updates", 0, false, "Page system-modules")` with its labels;
  - HK40 gains `("pack-updates", 0)`;
  - HK41 stays at 3 items and now asserts that `pack-updates` is absent.
- `tests/NewDay.Contracts.Tests/`:
  - IC1 gains the two internal commands;
  - SM20 gains `status` (its enum) and `autoUpdate` (its members);
  - HK71's `kind` enum gains `page`.
- `web/src/test/systemFixtures.ts`: `systemAnswer` computes `status` and takes an optional `eeAuto`, and there are new
  fixtures for AP62–AP66. The SM36–SM43 answers keep `autoUpdate: null`, so their tests are unchanged and still pass.
- `web/src/test/keyFiguresFixtures.ts`: a new `KEY_FIGURES_PACK_UPDATES` answer.
- `web/e2e/system-modules.spec.ts` (SM44): the mock is now at EE 11 of 17 and needs confirmation (AP68). The test
  expects *Needs confirmation* and "Pack EE is now at version 17."

**The mock is for the implementer.** `web/mock/systemModules.ts` and `web/mock/keyFigures.ts` must serve AP68's state:
- EE 11 → 17 with `autoUpdate` (2 held);
- the home item `pack-updates` for the admin;
- `countrypack.acknowledge-update`;
- an apply preview of three events (applied plus the two held steps).

## Choices (test author; the spec leaves these open)

1. **Planner output.** `SetupPackPlanner.Plan` returns `IReadOnlyList<PlannedSetupStep(SetupStep Step, bool Auto)>`.
   It lists only the missing steps, in pack order.
2. **`SetupPacks.EffectiveVersion`** returns `int?`; it is null for a pack that was never applied.
3. **The runner's failure counter** is a separate `PackUpdateFailures` object passed to the constructor, so a test can
   build "a restart" (a new counter) and keep the count across runs.
4. **`RunAsync` and a throwing kernel (AP43).** The tests accept either behaviour: `RunAsync` throws or swallows the
   exception. They assert only the outcome (three tries, then the refusal, and the other company is updated).
5. **Error fields.**
   - `kernel.add-only-violation`: the field is the offending step's command contract name, and `Args["stream"]` is
     the stream.
   - Plan-level errors use the field `steps[i]`.
6. **The refusal plan id** is `DerivedIds.For(tenant, "pack-additions", company:D, pack, version, "refused")`. The
   command id of `record-additions-refusal` is not asserted.
7. **The first-run exemption (K2).** On the first automatic run there is no pack stream yet. A follow-up that writes
   that stream is allowed, because the stream was new when the plan started. Pinned as allowed in `AddOnlyPlanTests`.
8. **A command without a catalogue label** is shown by its contract name. Only `en` is asserted.
9. **AP62 fixture.** The spec's AP62 names an XL notice; the web tests use EE 11 → 17 with 2 held (AP68's state).
10. **AP53 module combinations.** These are proved in memory: none, inventory, inventory+orders and
    inventory+orders+manufacturing. The host tests use the shipped distribution (every module).
11. **AP3** is tested on the shipped EE pack, because `Gate`/`Gated` are private. The gated GOODS inventory setup
    keeps its `Requires`.
12. **History fixture, rows that follow another step.**
    - A tax rate row comes with its category.
    - A general posting setup row comes with the later of its customer group and its product group.
    - `general-posting-setup:DOMESTIC:PRODUCTS` is in v17 explicitly.
13. **History fixture, the ledger setup (deviation from section 10).** Before v8 the history module gives no ledger
    setup.
    - Today's `LedgerSetupProvider` names 3520 and 4520, which only v8 creates. A "current reactors for every
      version" fixture therefore cannot apply versions 1–7 at all (`account.not-found` on
      `unrealizedGainsAccount`).
    - This also matches the version comment: v8 brought "the ledger setup 3520 / 4520 from the ledger slot".
    - The payment setup stays current, as section 10 says.
14. **AP23 states** are made with `InMemoryKernel.Seed`, as is the in-process home count.
15. **The fingerprint test (AP28)** resubmits with the same `AddOnly` flag. The host test sends `"addOnly": true` and
    accepts any gateway handling (ignored, or a 400 for the unknown member). It requires only that the kernel never
    sees an add-only plan.
16. **AP46 interleaving.** The test starts the runner and a person's apply at the same moment, three rounds, on
    PostgreSQL. It asserts:
    - the final state;
    - no refusal;
    - no step committed under both the auto id and the manual id.

    Forcing the exact interleaving needs a kernel hook the host does not have. `PackUpdateRunnerTests` forces both
    orders in memory with `RecordingKernel.Before`.
17. **AP48.** With interval 0 the test waits 10 seconds and asserts that nothing was written. A control host with the
    default interval must commit within a minute. "Shortly after startup" is not specified more tightly than that.

## Open spec questions

1. **Section 10 and the ledger setup.** See Choice 13. Section 10 says the payment and ledger setups are current for
   every version, but the current ledger setup cannot apply before v8. Should section 10 say that versions 1–7 had
   no ledger setup?
2. **Order of `Held`.** `CountryPackAdditionsApplied.Held` is compared as a set (sorted) in the EE tests and in pack
   order in the toy tests. Is pack order intended?
3. **AP62 wording "Added: {label} × {count}, …."** The tests expect the items joined with ", " and the sentence
   ending in ".". Confirm.
4. **The mock for AP68.** Section 6 does not say which events the mock's preview returns. The e2e test expects three
   list items: applied, the 1500 update and the GOODS setup.

## Not covered

- **The background service's wiring in DI** (`FinanceServer.AddServices` registering `PackUpdateService`) is not
  tested on its own. AP45 and AP48 cover it end to end.
- **The retry loop while the database starts** (shared with `DemoCompanySeed`) is not tested.
- **Logging** through `TimeProvider` is not tested.
- **The design doc and `docs/system/` updates** are not tests.
