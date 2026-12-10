# Public surface for #549 (rule bindings: replaceable decision rules in the kernel)

The test author added these members so the tests compile (docs/specs/rule-bindings.md, Model §1–§6, and errata
RBE1–RBE14). Records, enums, constants and `RuleBindings.RecordOf` are the contract; every behaviour throws
`NotImplementedException`. The implementer replaces the stubs, adds `[Text]` / `[NextStep]` (en, et) to every new error
code, registers `rule-binding.set` and the `rule-binding` record in `KernelModule`, adds `rule-binding.*` to
`setup.admin` in the scope catalog, generates the rule contracts, and regenerates `contracts/` and
`docs/system/reference/`.

## NewDay.Kernel.Abstractions

| File | Member | State |
| --- | --- | --- |
| `Hooks.cs` | `ProviderSlot.Chained(name, initial, Func<TRequest, TResult, string?>? check = null)` | stores the check |
| `Hooks.cs` | `ProviderSlot<TRequest, TResult>.Check(request, result)` | stub (throws) |
| `Modules.cs` | `IModuleBuilder.DecisionRule<TRequest, TResult>(slot, title, description) where TRequest : IRuleRequest` | interface member; `ModuleCatalog.Builder` throws |
| `Modules.cs` | `IModuleBuilder.Rule<TRequest, TResult>(slot, RuleProviderDefinition, IChainedProvider)` | as above |
| `Modules.cs` | `IModuleBuilder.Provide<TRequest, TResult>(slot, IChainedProvider, Refinement)` | as above |
| `Reads.cs` | `IReadContext.DescribeSlot(string name) : SlotDescription?` | default member, throws |
| `ReadSurface.cs` | `ReadScope.Rules : IReadSideRules?` (init) | data |
| `Rules.cs` | `IRuleRequest`, `IRulePrefetch<in TRequest>`, `enum Refinement { Ordinary, Statutory }` | contract |
| `Rules.cs` | `StreamNotLoadedException(StreamId)` with `Stream`, plus the standard constructors (RBE6) | type |
| `Rules.cs` | `RuleRefusedException(TypedError)` with `Error`, plus the standard constructors (RBE6) | type |
| `Rules.cs` | `RuleProviderDefinition(Name, Title, Description)`, `SlotDescription(Name, Mode, IsRule, RuleProviders)` | records |
| `Rules.cs` | `RuleBindings.BuiltIn`, `.Category`, `.RecordOf(company, slot)` (`rule-binding/{company:D}:{slot}`) | implemented (format) |
| `Rules.cs` | `RuleBindingState(Slot, Provider)`; `SetRuleBinding(Guid CommandId, Slot, Provider, Reason = null)` — `rule-binding.set` (RBE1) | records, not registered |
| `Rules.cs` | `RuleBindingErrorCodes` — the six `rule-binding.*` codes (RBE2; `ReasonTooLong` from RBE15) | constants, no texts |
| `Rules.cs` | `IReadSideRules.OpenAsync(slots, scaleItems, ct)`, `IRuleSession` (§3) | interfaces |
| `TypedError.cs` | `KernelErrorCodes.RuleCompanyMismatch`, `RuleProviderMissing`, `RuleProviderFailed`, `RuleResultInvalid`, `RuleReadsExceeded` | constants, no texts |

## NewDay.Kernel

| File | Member | State |
| --- | --- | --- |
| `ModuleCatalog.Rules.cs` | `ModuleCatalog.DecisionRules : IReadOnlyList<RegisteredDecisionRule>` (RBE3) | stub (throws) |
| `ModuleCatalog.Rules.cs` | `ModuleCatalog.DescribeSlot(string) : SlotDescription?` (RBE3) | stub (throws) |
| `ModuleCatalog.Rules.cs` | `RegisteredDecisionRule(Module, Point, RequestType, ResultType, Providers)`, `RegisteredRuleProvider(Module, Definition)` | records |
| `ModuleCatalog.Rules.cs` | `ReadSideRules.For(ModuleCatalog, IStateStore, CommandContext) : IReadSideRules` (RBE4) | stub (throws) |
| `ModuleCatalog.cs` | `Builder.DecisionRule`, `Builder.Rule`, `Builder.Provide(…, Refinement)` | stubs (throw) |
| `SystemOverview.cs` | `SystemCompanyInfo.Rules` (init, default empty), `SystemCompanyRule`, `SystemRuleProvider` (§6) | records |
| `SystemOverview.cs` | `RuleBindingVersion(Slot, Provider, Version)`; `SystemOverview.Build(core, catalog, company, bindings, demoDataAllowed)` (RBE5) | stub (throws when bindings are given; the 4-argument overload passes none and lists no rules yet) |

## NewDay.Kernel.Testing (test infrastructure, implemented)

- `InMemoryKernel.Replay(ModuleCatalog)` — the log folded into a kernel over another catalog: a restart with a module
  uninstalled (RB40, RBE13).

## NewDay.Host

- `SystemModule.cs`: the `cref` to `SystemOverview.Build` names its overload (the new overload made it ambiguous).

## Not stubbed (the tests read them through generated output only)

- OpenAPI `components.schemas["toy.discount-request"]` / `["toy.discount-result"]` and UI metadata `rules` (RBE7).
- The web *Decision rules* table, the *Change* action and the `rule-binding.set` form (RB83,
  `web/src/system/SystemModulesRules.test.tsx`).
- `TaxReturnReader`'s view throwing the shared `StreamNotLoadedException` (RB71).
