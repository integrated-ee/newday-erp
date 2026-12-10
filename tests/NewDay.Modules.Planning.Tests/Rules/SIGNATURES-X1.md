# Planning extensions X1 (#549): the public surface the tests compile against

Spec: `docs/specs/planning-extensions.md`, increment X1 (PX1–PX29, invariants PX100–PX104), errata PXE1–PXE21 at the
end of the spec. Kernel API: `src/NewDay.Kernel.Abstractions/Rules.cs` (rule-bindings, on main).

The test author added `src/NewDay.Modules.Planning/PlanningRules.cs`. The records, the enum and the slot names are the
contract. Every behaviour throws `NotImplementedException` until the implementation replaces it. Do not edit the tests
to make them pass; if a test is wrong, say which and why.

## Stubs in `src/NewDay.Modules.Planning/PlanningRules.cs` (namespace `NewDay.Modules.Planning`)

| Member | State | The implementation |
| --- | --- | --- |
| `enum PlanningPhase { Firm, Net }` | contract | — |
| `SourcingChoiceRequest`, `SourcingCandidate`, `SourcingChoice` | records, as the spec | — |
| `DemandOrderRequest`, `DemandEntry`, `DemandOrder` | records, as the spec | — |
| `SupplyOrderRequest`, `SupplyEntry`, `SupplyOrder` | records, as the spec | — |
| `LotSizeRequest`, `LotSize` | records, as the spec | — |
| `PlanningRules.SourcingChoiceSlot`, `DemandOrderSlot`, `SupplyOrderSlot`, `LotSizeSlot`, `Slots` | constants | — |
| `PlanningRules.Sourcing`, `.Demands`, `.Supplies`, `.LotSizing` (`ProviderSlot.Chained`) | initial and check throw | the built-in rule as `initial` (today's code, moved), the check as the spec words it (PXE3–PXE5, PXE19) |
| `internal interface IPlanningRules` (`ChooseSourcing`, `OrderDemands`, `OrderSupplies`, `SizeLot`) | interface | the planner asks only through it |
| `internal static class PlanningRuleAsks`: `BuiltIn`, `On(IRuleSession)` | throw | `BuiltIn` calls each slot's `Initial` (PX100's reference); `On` calls `session.Provide(slot, request)` |
| `internal Planner.Plan(PlanInput, RateLookup, IPlanningRules)` | throws | the planner with its rules; an `OverflowException` anywhere becomes `QueryRefusedException` `planning.amount-out-of-range` (field `itemNo`, arg `item`); `RuleRefusedException` and `StreamNotLoadedException` pass through. The existing two-argument `Plan` may go (PXE7) |

## What else the implementation does

- **`PlanningModule.Register`** declares the four slots with `builder.DecisionRule(slot, title, description)`, titles
  from the spec's *Labels* (en, et), and each description one sentence saying what the built-in does. The sourcing
  description is pinned: *Cheapest on-time vendor; if none is on time, the earliest arrival* / *Odavaim õigeaegne
  hankija; kui ükski pole õigeaegne, siis varaseim saabumine* (a final full stop is allowed, PXE17).
- **`PlanLoader` / `PlanningReads.PlanAsync`** open `scope.Rules.OpenAsync(PlanningRules.Slots, scopeItems)` when
  `scope.Rules` is not null. They run the passes of rule-bindings §3 around the planner (discovery when
  `NeedsDiscovery`, `LoadPendingAsync`, real passes until no `StreamNotLoadedException`), reusing the loader's input. The
  basis takes the loader's reads and the session's `Reads`, sorted ordinal. With `scope.Rules` null, every rule is
  built-in and the basis is today's.
- **Refusals**: a `RuleRefusedException` from the session becomes `QueryRefusedException(exception.Error)`, the
  kernel's `TypedError` unchanged (code, args `slot`, `provider`, `problem`/`max`, suggestion). This applies to
  `PlanningReads.PlanAsync`, `planning.requirements`, `planning.proposals` and `planning.plan` (PXE2).
- **New codes** in `PlanningErrors` with `[Text]` and `[NextStep]` in en and et (MRP85 style). The tests use the code
  strings:
  - `planning.amount-out-of-range`: refusal, field `itemNo`, arg `item`;
  - `planning.sourcing-declined`: warning, field `itemNo`, args `item`, `provider`. It is given when the bound provider
    answers null and candidates were offered (decision 12), never `planning.no-sourcing` in that case.
- **Host**: every `ReadScope` the host builds already gets `Rules` (rule-bindings RBE4); nothing more is needed for the
  queries.
- **Regenerate** `contracts/` (`NEWDAY_UPDATE_CONTRACTS=1 dotnet test tests/NewDay.Contracts.Tests`) and
  `docs/system/reference/` (`python3 tools/system-docs.py generate`). PX4 reads `decision-rules.md`.
- **System docs**: `docs/system/components/Planning.md` describes the four rules and the read's rule session.

## Test-only surface (implemented, in `tests/NewDay.Modules.Planning.Tests/Rules/`)

- `PlanningRuleToys` (module `toy.planning-rules`, G-RULES). It has every provider the spec names, plus
  `toy.sourcing-throws` (PX26) and the recorders `toy.record-sourcing`, `toy.record-demands`, `toy.record-supplies` and
  `toy.record-lots`, which answer `previous` (PXE10). It also has the records `toy-preferred-vendor/{company}:{item}` and
  `toy-vendor-note/{company}:{item}:{n}` with the commands `toy.set-preferred-vendor` and `toy.set-vendor-note`. With
  `prefetch: false`, the two preferred-vendor providers have no prefetch (PX103).
- `PlanningRuleSpy` records each provider call (request, previous, result) and each prefetch call.
- `RulesKit` holds G-PLAN with G-RULES, MRP10, MRP20 and MRP23, `Bind` (by person P), `Prefer`, and `RuleScope`: a read
  scope whose `Rules` is `ReadSideRules.For(catalog, store, context)`. `PlanningKit.ScopeOf` is unchanged (`Rules`
  null), so the existing suite reads exactly as before (PX2).
- `StreamRecordingStore` counts the reads of each stream (PX9, PX27).

## #600: the two minimums

- **`LotSizeRequest`** gains four members after `Cut` (planning-extensions "`planning.lot-size` and the two minimums"):
  `decimal ItemMinimumQuantity = 0m, decimal ItemOrderMultiple = 0m, decimal? SourcingMinimumQuantity = null,
  decimal? SourcingOrderMultiple = null`, each with a `<param>` doc. The tests do not compile until they exist.
- **Test-only:** `PlanningRuleToys.SourcingMinimum` (`toy.sourcing-minimum`, G-RULES) and its pure answer
  `PlanningRuleToys.SourcingMinimumSize`. It is in neither `Valid` nor `Invalid`, so the PX101–PX103 properties are
  unchanged.
- Scenarios: `MinimumsTests` (MRP37–MRP37f, MRP55b) and `Rules/PlanningRuleMinimumsTests` (PX24b, PX24c).
