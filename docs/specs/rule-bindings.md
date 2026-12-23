# Rule bindings: which provider answers a company's decision rules (#549)

**Goal.** ADR 0041: every business decision rule is a chained provider slot whose initial value is the built-in
rule. This spec is the kernel and host part. It covers:
- how a module declares a slot as a decision rule;
- how a provider registers under a name;
- the versioned company setting that binds a slot to a provider;
- how `reads.Provide` uses the binding, on the command side and the read side;
- the errors;
- the System page.

Module slots come in their own specs; the first is [planning-extensions](planning-extensions.md).

**Status.** Draft by the orchestrator's spec agent, 5 Dec 2026, for Villem's approval with ADR 0041. Revised the
same day after the spec review of PR #550 (majors M1–M9 and minors 1–12 with the orchestrator's rulings). Decisions
14 and 15 were approved by Villem on 5 Dec 2026.

**Issue.** #549. Touches the system-modules spec (`docs/specs/system-modules.md`), the scope catalog
(`src/NewDay.Host/Identity/ScopeCatalog.cs`), the contracts generator, and the tax returns reader
(`src/NewDay.Modules.TaxReturns/TaxReturnReader.cs`, M1). All are amended in *Changes to other specs*.

**Design doc.** *Extension model*: "Both use exactly the same hooks" (design rule 6). *Purpose*: matching, MRP and
policies are deterministic. This spec adds the choice of provider per company and does not change those rules. On
approval, the design doc's *Extension model* gets one bullet: "Decision rules: each has a built-in default; a company
binds it to another provider (ADR 0041)".

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows
or a typed error (`code`, field). Every command scenario is also simulated: the simulation returns exactly what execute
writes and writes nothing.

## Decisions

These are the orchestrator's decisions under Villem's delegation (5 Nov). Each is logged on #194 with this spec's PR.

1. **[orchestrator] A decision rule is declared, not inferred.** The owner module calls
   `IModuleBuilder.DecisionRule(slot, title, description)` on a chained slot. That makes the slot bindable and
   declares an extension point whose code is the slot's name. Chained slots that are not declared rules keep today's
   behaviour exactly and read no binding (for example `company.time-zone` and `period.close-blockers`). Exclusive
   slots cannot be rules.
2. **[orchestrator] A rule provider has a name and registers with `IModuleBuilder.Rule(slot, definition, provider)`.**
   - The name looks like a contract name (`acme.cheapest-vendor`), is unique per slot across the catalog, and is never
     `built-in`, which is reserved for the slot's initial function.
   - An unnamed `Provide(slot, IChainedProvider)` on a rule slot stays legal. It is an **ordinary refinement** and runs
     for every company, as localization steps do today.
   - `Provide(slot, provider, Refinement.Statutory)` registers a **statutory refinement** (decision 14).
3. **[orchestrator] One provision per module and slot (M3).** A module that registers one or more rule providers or
   refinements on a slot, and possibly also calls `Provides` for it, has exactly one `ExtensionPointProvision` for
   that slot. Its title is the module's provider titles joined with ", " in registration order, per language. An
   explicit `Provides` title comes first. Refinements add no title.
4. **[orchestrator] One binding record per company and slot.** The binding is the kernel record
   `rule-binding/{company}:{slot}` (company as a `D`-format Guid), with state `RuleBindingState(string Slot, string
   Provider)`. A record per slot keeps read sets narrow: changing the pricing rule does not conflict with a plan that
   only read the sourcing rule. Versions are the kernel's record versions, so history comes from `record.versions`.
5. **[orchestrator] No record means built-in.** Setting `built-in` where no record exists saves nothing. Setting the
   provider a record already names saves nothing. Setting `built-in` after another provider saves a new version
   naming `built-in`.
6. **[orchestrator] Evaluation order: built-in → ordinary refinements → bound provider → statutory refinements.**
   `reads.Provide` on a rule slot:
   1. computes `slot.Initial(request)`;
   2. runs the ordinary refinements in registration order;
   3. reads the binding;
   4. when the binding names a provider, runs that provider with the result so far as `previous`;
   5. runs the statutory refinements in registration order.

   A named provider that is not bound never runs.
7. **[orchestrator] Results are checked.** `ProviderSlot.Chained(name, initial, check)` gains an optional
   `Func<TRequest, TResult, string?> check`, which returns null when the result is acceptable and otherwise the problem
   in English. The check runs on the result of every provider step (refinement or bound), never on the initial value.
   - A failed check refuses with `kernel.rule-result-invalid`, naming the slot and the provider.
   - An exception thrown by a provider refuses with `kernel.rule-provider-failed`, except the pass-through exceptions
     of decision 11.
   - The answer never falls back to the default, because a silent fallback would change decisions without anyone
     seeing it.
8. **[orchestrator] A binding to a provider that is no longer installed refuses; it does not fall back.**
   `kernel.rule-provider-missing` suggests `rule-binding.set`. The System page flags the rule.
9. **[orchestrator] Changing a binding is person-only and needs `setup.admin`.** It changes how the company decides
   prices, orders and postings, like turning features on (feature-flags spec). An agent may only *suggest* a change:
   in the UI or in a message to a person, never by running the command (minor 12). `record.restore-version` of a
   binding is refused (`rule-binding.restore-not-supported`), because it would bypass the person check and the
   provider check.
10. **[orchestrator] What enters the read set and the basis (M2).**
    - On the command side every read enters the read set, including absent streams at version 0: the binding and every
      provider's read.
    - On the read side, a fingerprint of what was read (such as the planning basis) gets `category/key@version` for
      every stream a provider or refinement read, absent streams as `@0`. A **binding** record enters it only when it
      exists. A company that never set a binding therefore gets today's basis byte for byte, and the first
      `rule-binding.set` changes it.
11. **[orchestrator] "Stream not loaded" is one public type, and some exceptions pass through (M1).**
    `Kernel.Abstractions` gains `public class StreamNotLoadedException(StreamId stream) : Exception`. Every read-side
    view throws it, or a subclass, for a stream it has not loaded:
    - `ReadSideProviders`' view;
    - `TaxReturnReader`'s `ReadSideView`, whose private `NotLoadedException` is replaced;
    - the rule session's view.

    These pass through a provider step untouched and are never turned into `kernel.rule-provider-failed`:
    - `StreamNotLoadedException` and its subclasses;
    - `MissingProviderException` (→ `kernel.no-provider`, as today);
    - `OperationCanceledException`;
    - the other faults of the platform (`PlatformFaults`, #1044): the footprint abort, a database that fails or does not
      answer in time, and a lost key. The provider did nothing wrong and another provider would not help, so they leave the
      step as they leave a handler and are retried and reported the same;
    - a `RuleRefusedException` raised by a nested rule ask, which is not wrapped a second time.
12. **[orchestrator] Read-side rule sessions prefetch and re-run (M4).**
    - Read-side code (queries) asks rules through an `IRuleSession` over committed state, and providers are
      synchronous.
    - A provider may implement `IRulePrefetch<TRequest>`: a pure function from the request to the streams it will read.
    - The session runs a computation in up to three kinds of pass:
      1. A **discovery** pass, when any bound provider or refinement has a prefetch. Each ask collects the prefetch
         keys and answers with the result before that provider. Its output is discarded.
      2. A **load** of every collected key at once.
      3. **Real** passes. A stream still missing stops the pass; it is loaded and the pass runs again, as
         `ReadSideProviders` does today.
    - The cap on loaded streams is `64 + 2 × n`, where the caller passes n (planning: the scope's item count). Binding
      streams do not count toward it (minor 4). Past the cap, `kernel.rule-reads-exceeded`.
13. **[orchestrator] The request names its company, and it must be the context's (minor 2).** A rule's request type
    implements `IRuleRequest { CompanyId Company { get; } }`.
    - A request whose `Company` differs from `Context.Company` is refused `kernel.rule-company-mismatch`. No binding of
      another company is ever read.
    - In a tenant-wide context (`Context.Company` empty), the answer is built-in plus refinements, with no binding
      read.
    - The same holds on the read side when `ReadScope.Rules` is null.
14. **Statutory refinements (M5). Villem approved, 5 Dec 2026.**
    - Slots that encode law (the tax slots and the like) are never declared decision rules, so no company binds them.
      Their localization steps stay unnamed refinements, as today.
    - Where a localization enforces law on a decision rule (for example a legal cap on payment terms on
      `finance.due-date`), it registers a statutory refinement, which runs after the bound provider. A company's own
      rule then never overrides the law.
    - Refinements, ordinary or statutory, keep checking whether they apply to the company. Only named rule providers
      stop gating themselves.
15. **A tenant provider allow-list (minor 10). Villem approved, 5 Dec 2026.** A binding may
    name only providers enabled for the company's tenant, through an allow-list kept by the host operator. This spec
    does not build it (*Known limits*). A later spec specifies the list and adds a refusal to `rule-binding.set`.
16. **[orchestrator] Slot existence comes from the catalog, through the read context (minor 1).** `IReadContext`
    gains `SlotDescription? DescribeSlot(string name)`, answered from the catalog's slot list. The catalog knows a slot
    when a module declares it a rule or registers any provider on it, named or unnamed. The answer is
    `SlotDescription(string Name, SlotMode Mode, bool IsRule, IReadOnlyList<string> RuleProviders)`, or null for an
    unknown name. It is configuration, not state: it does not enter the read set, and the same build gives the same
    answer. The `rule-binding.set` handler uses it. The gateway does not validate slots.
17. **[orchestrator] Rule contracts are generated (minor 8).** A rule's request and result types carry
    `[ContractName("{slot}-request")]` and `[ContractName("{slot}-result")]`. The contracts generator emits their
    JSON Schemas, and `docs/system/reference` gains a *Decision rules* page listing each rule with its schemas and
    providers. `DecisionRule` refuses (`ModuleCatalogException`) a request or result type that:
    - is not a `sealed record`;
    - lacks those contract names;
    - contains, at any depth, an interface other than `IReadOnlyList<T>` or `IReadOnlyDictionary<string, T>`, a
      delegate, `object`, `double` or `float`.

## Model

### 1. Declarations (`NewDay.Kernel.Abstractions`)

```csharp
// Hooks.cs: the check is optional; existing two-argument calls are unchanged.
public static ProviderSlot<TRequest, TResult> Chained<TRequest, TResult>(
    string name, Func<TRequest, TResult> initial, Func<TRequest, TResult, string?>? check = null);
public string? Check(TRequest request, TResult result);   // null when no check is declared or the result passes

public interface IRuleRequest { CompanyId Company { get; } }
public interface IRulePrefetch<in TRequest> { IReadOnlyList<StreamId> Prefetch(TRequest request); }   // pure
public enum Refinement { Ordinary, Statutory }
public class StreamNotLoadedException(StreamId stream) : Exception { public StreamId Stream { get; } }

// SystemDeclarations.cs
public sealed record RuleProviderDefinition(
    string Name, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);
public sealed record SlotDescription(string Name, SlotMode Mode, bool IsRule, IReadOnlyList<string> RuleProviders);

// Modules.cs (IModuleBuilder)
IModuleBuilder DecisionRule<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot,
    IReadOnlyDictionary<string, string> title, IReadOnlyDictionary<string, string> description)
    where TRequest : IRuleRequest;
IModuleBuilder Rule<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, RuleProviderDefinition definition,
    IChainedProvider<TRequest, TResult> provider);
IModuleBuilder Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot,
    IChainedProvider<TRequest, TResult> provider, Refinement refinement);   // the 2-argument overload = Ordinary

// Reads.cs (IReadContext)
SlotDescription? DescribeSlot(string name);

// Rules.cs (new)
public static class RuleBindings
{
    public const string BuiltIn = "built-in";
    public const string Category = "rule-binding";
    public static StreamId RecordOf(CompanyId company, string slot);   // rule-binding/{company:D}:{slot}
}
public sealed record RuleBindingState(string Slot, string Provider);

[ContractName("rule-binding.set")]
public sealed record SetRuleBinding(string Slot, string Provider, string? Reason = null) : Command;
```

`DecisionRule` registers `ExtensionPointDefinition(slot.Name, title, description)`. Provisions follow decision 3.
Titles and descriptions have `en` and `et`.

**Catalog checks** (`ModuleCatalog.Build`, `ModuleCatalogException` naming the module, the slot and the provider or
type):
- `DecisionRule` on an exclusive slot;
- a slot declared a rule by two modules;
- the request or result type breaks decision 17;
- a rule provider name that is not contract-name-shaped, or is `built-in`;
- two rule providers with the same name on one slot;
- `Rule` or `Refinement.Statutory` on an exclusive slot.

A rule provider or statutory refinement on a slot that no installed module declares a rule is not an error. It is a
**notice**: the provider is never run, and the module's provision is left out (as SM6 for provisions of an absent
point).

### 2. `reads.Provide` on a rule slot (`RecordingReadContext`)

For a slot declared a rule:

| Step | What happens | On failure |
| --- | --- | --- |
| company | `request.Company` = `Context.Company` | `kernel.rule-company-mismatch` (args `slot`, `company`) |
| initial | `slot.Initial(request)` | — (built-in rules are total) |
| each ordinary refinement | `provider.Provide(request, result, reads)`, then `slot.Check` | exception → `kernel.rule-provider-failed` (args `slot`, `provider` = the refinement's module name); check → `kernel.rule-result-invalid` |
| binding | skipped in a tenant-wide context; otherwise `reads.Get<RuleBindingState>(RuleBindings.RecordOf(context.Company, slot))`, which enters the read set (version 0 when absent) | — |
| bound provider | when the binding names a provider other than `built-in`: that provider, then `slot.Check` | not registered → `kernel.rule-provider-missing`; exception → `kernel.rule-provider-failed`; check → `kernel.rule-result-invalid` |
| each statutory refinement | as an ordinary refinement | as an ordinary refinement |

The exceptions of decision 11 pass through every step. The kernel converts the `kernel.rule-*` errors into refusals of
the command, the same way `MissingProviderException` becomes `kernel.no-provider`. Each is a `TypedError` with field
null and args:
- `slot` and `provider`;
- for an invalid result, `problem` (the check's text);
- for a company mismatch, `company` instead of `provider`.

The provider's reads, like every read, enter the read set. The audit record of a committed command therefore shows
which binding version and which provider settings decided it.

A rule error thrown while a sync reactor asks a slot (invoice-line-person-names decision 8, M1, #508) refuses the
**triggering step**, the step whose event the reactor reacted to, with the same typed error. The refused step keeps the
reactor's reads with its own, no later step runs, and nothing is written. Other exceptions from reactors are unchanged.

`ReadSideProviders.ProvideAsync` follows the same steps. The binding streams are loaded like any other.

### 3. Read-side rule sessions (`IRuleSession`)

```csharp
// Kernel.Abstractions, ReadSurface.cs: ReadScope gains a member (null = built-in plus refinements, no bindings)
public IReadSideRules? Rules { get; init; }

public interface IReadSideRules
{
    // Loads the binding records of the named slots (unknown names are ignored) and opens a session.
    Task<IRuleSession> OpenAsync(IReadOnlyList<string> slots, int scaleItems, CancellationToken cancellationToken);
}

public interface IRuleSession
{
    bool IsBuiltIn(string slot);           // no binding (or built-in) and no refinement installed
    bool NeedsDiscovery { get; }           // a bound provider or refinement of an opened slot has a prefetch
    void BeginPass(bool discovery);        // starts a discovery or a real pass
    TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request)
        where TRequest : IRuleRequest;     // §2's steps; throws StreamNotLoadedException or RuleRefusedException
    Task LoadPendingAsync(CancellationToken cancellationToken);   // loads the collected or missing streams
    IReadOnlyList<string> Reads { get; }   // "category/key@version", ordinal (below)
}
public sealed class RuleRefusedException(TypedError error) : Exception { public TypedError Error { get; } }
```

The host gives every `ReadScope` a session factory over its committed `IStateStore` and the catalog. A caller that
asks rules for a whole computation, such as a plan, runs it like this:

```
session = await rules.OpenAsync(slots, n)
if session.NeedsDiscovery: BeginPass(discovery: true); run; await LoadPendingAsync()
loop: BeginPass(discovery: false); try run → done
      catch StreamNotLoadedException → await LoadPendingAsync(); repeat
```

- In a **discovery** pass, `Provide` calls the prefetch of the bound provider and the refinements and adds their keys
  to the pending set. It answers with the result before the first provider whose keys are not all loaded, and never
  throws `StreamNotLoadedException`.
- In a **real** pass, a missing stream throws `StreamNotLoadedException` and is added to the pending set.
- Loading a stream that does not exist records it as absent, at version 0.
- When the loaded streams other than bindings would exceed `64 + 2 × scaleItems`, `LoadPendingAsync` throws
  `RuleRefusedException` `kernel.rule-reads-exceeded` (args `slot`, `provider`, `max`).
- **`Reads`** (minor 3, M2) holds:
  - the bindings of **every slot opened**, whether asked or not, but only those whose record exists;
  - every stream a provider or refinement read during the last real pass, absent ones as `@0`.

### 4. `rule-binding.set` (kernel, `KernelModule`)

`SetRuleBinding`: `slot` (required), `provider` (required; `built-in` for the default), `reason` (optional, at most 200
characters, stored on the audit record like any reason). Scope `setup.admin`. The handler is pure:

1. The actor is not a person → `rule-binding.needs-person` (rule `person-required`).
2. `reads.DescribeSlot(slot)`:
   - null → `rule-binding.slot-unknown` (`slot`);
   - not a rule → `rule-binding.slot-not-bindable` (`slot`).
3. `provider` is neither `built-in` nor one of the slot's `RuleProviders` → `rule-binding.provider-unknown` (`provider`;
   args `slot`, `provider`, `known` = `built-in` and the registered names, comma-separated, ordinal).
4. Reads `rule-binding/{company}:{slot}`. When the result would be unchanged (decision 5), it decides nothing.
   Otherwise it saves `RuleBindingState(slot, provider)` as a new record version.

`record.restore-version` on category `rule-binding` → `rule-binding.restore-not-supported` (field `record`; suggests
`rule-binding.set`).

### 5. Errors

| Code | Field | Rule | Suggests |
| --- | --- | --- | --- |
| `rule-binding.needs-person` | — | `person-required` | — |
| `rule-binding.slot-unknown` | `slot` | `rule-declared` | — |
| `rule-binding.slot-not-bindable` | `slot` | `rule-declared` | — |
| `rule-binding.provider-unknown` | `provider` | `provider-registered` | `rule-binding.set` with `built-in` |
| `rule-binding.restore-not-supported` | `record` | `binding-change-by-command` | `rule-binding.set` |
| `kernel.rule-company-mismatch` | — | `rule-own-company` | — |
| `kernel.rule-provider-missing` | — | `bound-provider-installed` | `rule-binding.set` |
| `kernel.rule-provider-failed` | — | `provider-total` | `rule-binding.set` with `built-in` |
| `kernel.rule-result-invalid` | — | `rule-result-valid` | `rule-binding.set` with `built-in` |
| `kernel.rule-reads-exceeded` | — | `provider-reads-bounded` | `rule-binding.set` with `built-in` |

Messages say in plain words which rule, which provider and what to do: "The company's rule *Purchase vendor choice* is
answered by acme.cheapest-vendor, which is not installed. Choose another provider or the built-in rule."

### 6. System page (`SystemOverview`, `GET /system/modules`)

`SystemCompanyInfo` gains `Rules` (catalog order of the rule declarations):

```csharp
public sealed record SystemCompanyRule(string Slot, string Module, IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description, string Provider, long? BindingVersion, bool ProviderMissing,
    IReadOnlyList<SystemRuleProvider> Providers);
public sealed record SystemRuleProvider(string Name, string Module, IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description);
```

- `Provider` is the bound name, or `built-in` when there is no record.
- `BindingVersion` is the record's version, or null.
- `ProviderMissing` is true when the bound provider is not registered.
- `Providers` lists the registered rule providers of the slot in module order, then registration order.
- A rule's entry in `ExtensionPoints` is always `Provided`, because the built-in rule counts.
- The shipped catalog lists twelve rules: the five planning rules (planning-extensions X1 and X3),
  `projects.invoice-line-text` (#508, IL23), `sales.price` and `purchase.price` (price-rules),
  `bank.entry-proposal` ([bank-entry-rules](bank-entry-rules.md), #549) and `manufacturing.reserve-material`,
  `finance.due-date` and `numbering.series` ([reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md), #549).
- `Build` reads the company's binding records through its company state loader.
- It stays deterministic.

Web, *Setup → System and modules*: a table **Decision rules** / **Otsustusreeglid** under the extension points, with
columns *Rule, Module, Answered by, Other providers* / *Reegel, Moodul, Otsustaja, Muud pakkujad*.
- *Answered by* shows *Built-in rule* / *Sisseehitatud reegel* or the provider's title.
- When the bound provider is missing it shows *Provider not installed* / *Pakkuja pole paigaldatud* as an error badge.
- The row action *Change* / *Muuda* opens the generated form of `rule-binding.set`, with `slot` prefilled and
  `provider` a select of `built-in` and the providers. It is shown only when `permitted('rule-binding.set')`, which is
  never true for an agent. The form simulates before it commits, like every command form.

## Givens

- **G-TOY.** A toy catalog (no Docker; `ModuleCatalog.Build`). Its modules are registered in this order:
  `toy.pricing`, `toy.loyalty`, `toy.flat`, then `toy.region`.
  - `toy.pricing` declares `toy.discount` as a decision rule *Customer discount* / *Kliendi allahindlus*:

    ```csharp
    ProviderSlot.Chained<DiscountRequest, DiscountResult>(
        "toy.discount",
        _ => new(0m),
        (_, r) => r.Percent is < 0m or > 100m ? "A discount is 0 to 100 percent." : null)
    ```

    `DiscountRequest(CompanyId Company, string Customer)` is a `toy.discount-request`, and `DiscountResult(decimal
    Percent)` a `toy.discount-result`. Its command `toy.quote(customer)` emits `toy.quoted(percent)` with
    `reads.Provide(toy.discount, …)`.
  - `toy.loyalty` registers rule provider `toy.loyalty`. It returns the percent in record
    `toy-loyalty/{company}:{customer}`, or `previous` when there is none.
  - `toy.flat` registers rule providers `toy.flat-five`, which returns 5, and `toy.plus-five`, which returns
    `previous + 5`, in that order.
  - `toy.region` declares a chained slot `toy.region` (not a rule) and registers an unnamed provider on it.
  - Every provider counts its calls (spy).
- **G-CO.** Companies A and B of tenant T. Person P with role *Admin* (`setup.admin`) in both. Agent G acting for P.

## Scenarios

### 1. Declarations and contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB1 | G-TOY | `Build` | `ExtensionPoints` has `toy.discount` (module `toy.pricing`). Provisions: `toy.loyalty` has one, titled *Loyalty discount*. `toy.flat` has one, titled *Flat 5 %, 5 % on top*. The rule's providers in order: `toy.loyalty`, `toy.flat-five`, `toy.plus-five` |
| RB2 | G-TOY plus, one at a time: `DecisionRule` on an exclusive slot; a second module declaring `toy.discount` a rule; a provider named `built-in`; a provider named `Toy Flat`; a second `toy.flat-five`; `Rule` on an exclusive slot | `Build` | `ModuleCatalogException` naming the module, the slot and the problem, once per case |
| RB3 | `toy.flat` installed without `toy.pricing` | `Build` | Builds. A notice names `toy.flat` and `toy.discount`. `toy.flat` provides nothing |
| RB4 | G-TOY with `toy.flat` also calling `Provides(toy.discount, {en Toy flat rates})` | `Build` | One provision for `toy.flat`, titled *Toy flat rates, Flat 5 %, 5 % on top* (decision 3) |
| RB5 | G-TOY plus, one at a time, a rule whose request: contains a `double`; has a `Func<int>` member; has an `IEnumerable<string>` member; lacks `[ContractName]` | `Build` | `ModuleCatalogException` naming the type, the member and the reason (decision 17) |
| RB6 | The shipped catalog plus G-TOY | Run the contracts generator | Schemas `toy.discount-request` (`company`, `customer`) and `toy.discount-result` (`percent`, a number, as every decimal in the generated schemas; RBE15). The reference's *Decision rules* page lists `toy.discount` with its three providers. The generator's check passes |

### 2. Unbound: the built-in rule

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB10 | G-TOY, G-CO, no binding | P: `toy.quote` in A | `toy.quoted` percent 0. The read set has `rule-binding/{A}:toy.discount` at version 0. No named provider ran (spies 0) |
| RB11 | G-TOY with a module `toy.round` (an unnamed `Provide` returning `previous + 1`) | the same | Percent 1. The refinement ran once; no named provider ran |
| RB12 | G-TOY | `reads.Provide` of `toy.region` | No `rule-binding` read in the read set; the answer is the unnamed provider's, as today |
| RB13 | G-TOY | A handler in A asks `toy.discount` with `Company` B | Refused `kernel.rule-company-mismatch` (args `slot`, `company` B). No binding of B is read |
| RB14 | G-TOY, A bound to `toy.flat-five` | A tenant-wide command asks `toy.discount` | 0 (built-in); no binding read |

### 3. Setting a binding

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB20 | G-TOY, G-CO | P in A: `rule-binding.set` `toy.discount`, `toy.flat-five` | Record `rule-binding/{A}:toy.discount` version 1, `{slot: toy.discount, provider: toy.flat-five}`. Simulated first: the same version, nothing written |
| RB21 | RB20 | P: `toy.quote` in A; `toy.quote` in B | A: percent 5, `toy.flat-five` ran once, read set has the binding at version 1. B: percent 0, read set has B's binding at version 0 |
| RB22 | RB20 | P in A: the same command again | Nothing saved (no new version) |
| RB23 | G-CO, no record | P in A: `rule-binding.set` `toy.discount`, `built-in` | Nothing saved; no record exists |
| RB24 | RB20 | P in A: `rule-binding.set` `toy.discount`, `built-in`; then `toy.quote` | Version 2 `{provider: built-in}`; percent 0; no named provider ran. `record.versions` lists versions 1 and 2 with actor P |
| RB25 | G-TOY with `toy.round`; A bound to `toy.plus-five` | P: `toy.quote` in A | Percent 6: built-in 0, refinement 1, then the bound provider 1 + 5 |
| RB26 | A bound to `toy.loyalty`; `toy-loyalty/{A}:C1` = 12 | P: `toy.quote` for C1; then for C2 | C1: 12. C2: 0 (`previous`). The read set has the binding and `toy-loyalty/{A}:C1` at version 1, or `:C2` at version 0 |
| RB27 | G-TOY with a statutory refinement `toy.cap` (module `toy.law`) capping at 10; A bound to `toy.loyalty`, C1 = 12 | `toy.quote` for C1 | 10: the statutory refinement runs after the bound provider. Unbound: 0 |

### 4. Refusals

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB30 | G-CO | G (agent for P) in A: `rule-binding.set` `toy.discount`, `toy.flat-five` | `rule-binding.needs-person` (rule `person-required`). The same for a system actor |
| RB31 | G-TOY | P: `slot` `toy.nothing` | `rule-binding.slot-unknown` (`slot`) |
| RB32 | G-TOY | P: `slot` `toy.region` (known to the catalog through its unnamed provider; not a rule) | `rule-binding.slot-not-bindable` (`slot`) |
| RB33 | G-TOY | P: `slot` `toy.discount`, `provider` `acme.other` | `rule-binding.provider-unknown` (`provider`; args `slot` toy.discount, `provider` acme.other, `known` `built-in,toy.flat-five,toy.loyalty,toy.plus-five`) |
| RB34 | A token without `setup.admin` (Docker host) | `POST` `rule-binding.set` | 403 `auth.not-permitted`; with `setup.admin`: committed |
| RB35 | RB24 | P: `record.restore-version` of the binding to version 1 | `rule-binding.restore-not-supported` (`record`; suggests `rule-binding.set`) |

### 5. Answer-time errors

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB40 | RB20; the catalog rebuilt without `toy.flat` | P: `toy.quote` in A | Refused `kernel.rule-provider-missing` (args `slot` toy.discount, `provider` toy.flat-five; suggests `rule-binding.set`). Nothing committed. B still quotes 0 |
| RB41 | RB40 | P in A: `rule-binding.set` `toy.discount`, `built-in` | Committed (setting the default never needs the missing provider); `toy.quote` then gives 0 |
| RB42 | A bound to a provider returning 150 | `toy.quote` | `kernel.rule-result-invalid` (args `slot`, `provider`, `problem` "A discount is 0 to 100 percent.") |
| RB43 | A bound to a provider that throws `InvalidOperationException` | `toy.quote` | `kernel.rule-provider-failed` (args `slot`, `provider`); the exception is logged, not returned |
| RB44 | G-TOY with a refinement returning −1 | `toy.quote` in A, unbound | `kernel.rule-result-invalid` with `provider` = the refinement's module name |
| RB45 | G-TOY plus an exclusive slot `toy.none` with no provider. A bound to a provider that asks `toy.none`; separately, to one that asks `toy.discount` again for company B | `toy.quote` | First: `kernel.no-provider`, not `kernel.rule-provider-failed`. Second: `kernel.rule-company-mismatch`, raised once and not wrapped in `kernel.rule-provider-failed` (decision 11) |
| RB46 | A bound to a provider, `toy.discount` with an ordinary or a statutory refinement, a provider with a prefetch, or a rule with a result check, where that step meets a database error, a database that does not answer in time or a lost key; one of our modules or a plugin | The command, simulated and executed; a read-side session, in a discovery pass and in a real one | The same exception as from a handler that meets it: no `kernel.rule-*` refusal, nothing written; the same plan sent again when the fault is gone commits |
| RB47 | A provider, then a refinement, that throws `RegexMatchTimeoutException` | The command | `kernel.rule-provider-failed`: a text and its pattern are no fault of the platform |
| RB48 | (PostgreSQL) The rule meets a serialization failure or a deadlock once; separately, a full lock table | The command | The plan runs again and commits once; separately, `kernel.locks-exhausted`; both as from a handler |

One limit of RB46: when a policy's figures ask a rule that meets such a fault, the command is still refused with
`kernel.policy-facts-failed` (#1049).

### 6. Concurrency, simulation, replay

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB50 | RB20 (PostgreSQL) | `toy.quote` in A reads binding version 1; before its commit P commits `rule-binding.set` `toy.loyalty` | The quote's read set conflicts; the kernel re-runs it and it answers with `toy.loyalty`. No quote commits with a binding version that is not current at its commit |
| RB51 | G-CO, no record (PostgreSQL) | Two concurrent first `rule-binding.set` in A (`toy.flat-five`, `toy.loyalty`) | One commits version 1. The other conflicts, re-runs and commits version 2, or decides nothing when equal |
| RB52 | RB26 | Simulate `toy.quote` for C1 | Returns percent 12 and the same read set; nothing written |
| RB53 | Any sequence of RB20–RB27 | For each committed command, re-simulate it against the state at its recorded read versions | The same decision (events, record versions) as committed |

### 7. Read side

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB60 | G-TOY, G-CO, no record | `OpenAsync([toy.discount], 0)` in A | `IsBuiltIn("toy.discount")` true; `Provide` gives 0; `Reads` empty |
| RB61 | RB20 | The same | `IsBuiltIn` false; `Provide` gives 5; `Reads` = [`rule-binding/{A}:toy.discount@1`] |
| RB62 | RB24 | The same | `IsBuiltIn` true; `Reads` = [`rule-binding/{A}:toy.discount@2`]; `Provide` gives 0 |
| RB63 | RB20 | `OpenAsync([toy.discount, toy.region], 0)`; nothing asked | `Reads` = [`rule-binding/{A}:toy.discount@1`] (every opened slot's existing binding) |
| RB64 | A bound to `toy.loyalty` without a prefetch; C1 = 12 | A real pass asking for C1 | Throws `StreamNotLoadedException` (`toy-loyalty/{A}:C1`); after `LoadPendingAsync`, gives 12. `Reads` has the binding and `toy-loyalty/{A}:C1@1`, ordinal |
| RB65 | RB64 for C2 (no record) | The same | Gives 0 after one load. `Reads` has `toy-loyalty/{A}:C2@0` |
| RB66 | A refinement (unnamed, `toy.region-adjust`) on `toy.discount` that reads `toy-region/{A}`, not loaded yet | A real pass | `StreamNotLoadedException` passes through the refinement step (not `kernel.rule-provider-failed`); after loading, the answer includes the refinement |
| RB67 | `toy.loyalty` with a prefetch `[toy-loyalty/{company}:{customer}]`; a computation asking for C1…C100 | Run as in §3 | One discovery pass, one load of 100 streams, one real pass. `scaleItems` 100 allows 264 |
| RB68 | A provider without a prefetch that reads 65 distinct streams; `scaleItems` 0 | Run as in §3 | `RuleRefusedException` `kernel.rule-reads-exceeded` (args `max` 64). Binding streams are not counted |
| RB69 | RB40 | `Provide` | `RuleRefusedException` `kernel.rule-provider-missing` |
| RB70 | RB20 | `ReadSideProviders.ProvideAsync(toy.discount, …)` in A | 5 |
| RB71 | A tax return read whose provider reads a stream not loaded yet (today's TaxReturnReader path) | The read | Loads the stream through the shared `StreamNotLoadedException` and answers as today |

### 8. System page and web

| # | Given | When | Then |
| --- | --- | --- | --- |
| RB80 | RB20 | `GET /system/modules` in A; in B | A: `Rules` = [`toy.discount`, module `toy.pricing`, `Provider` toy.flat-five, `BindingVersion` 1, `ProviderMissing` false, `Providers` `toy.loyalty` (module `toy.loyalty`), `toy.flat-five`, `toy.plus-five` (module `toy.flat`), in that order, as RB1]. B: `Provider` `built-in`, `BindingVersion` null |
| RB81 | RB40 | The same in A | `ProviderMissing` true |
| RB82 | The same answer twice | `Build` | Byte-identical; no time in the answer |
| RB83 | Web (mock) with RB80 | Open *System and modules* as P; as G | The *Decision rules* table shows *Flat 5 %* for A. *Change* is visible to P and hidden for G. It opens the form with `slot` prefilled and four provider choices. RB81 shows the error badge |

## Invariants (property-tested)

Over random toy catalogs (0–3 ordinary and 0–2 statutory refinements, 0–4 named providers, random checks and
prefetches), random requests, random sequences of `rule-binding.set` per company, in memory and on PostgreSQL:

| # | Property |
| --- | --- |
| RB100 | **Unbound is built-in.** With no binding record and no refinement, `reads.Provide` returns `slot.Initial(request)` exactly and no named provider is called |
| RB101 | **Only the bound provider runs.** Per ask, at most one named provider of a slot runs: the one the company's current binding names |
| RB102 | **Companies are independent.** A binding in company C never changes an answer in another company |
| RB103 | **The binding is in what decided.** Every committed command that asked a rule slot has that slot's binding stream in its read set. A session's `Reads` changes when a binding record is created or changes version |
| RB104 | **Provider reads are in the basis.** Creating, or changing the version of, any stream a provider or refinement read (absent before: `@0`) changes the session's `Reads` and so any basis built on it |
| RB105 | **Checked.** No result for which `slot.Check` returns a problem ever reaches the caller |
| RB106 | **Replay.** Re-simulating every committed command at its recorded read versions gives the decision that was committed |
| RB107 | **Prefetch changes nothing.** The same computation with and without prefetches gives the same answers and `Reads` (only the number of passes differs) |

## Changes to other specs

- **system-modules.md §2** gains `SystemCompanyInfo.Rules` (§6 above) and the rule that a decision rule's extension
  point is always `Provided`. **§1** gains decision 3's provision rule. **§5** gains the *Decision rules* table.
- **Scope catalog**: `setup.admin` gains `rule-binding.*`.
- **Contracts generator and `docs/system/reference`**: the rule schemas and the *Decision rules* page (decision 17).
- **TaxReturnReader**: its `ReadSideView` throws the shared `StreamNotLoadedException` (decision 11). Its behaviour is
  otherwise unchanged.
- **docs/system/architecture.md** (with the kernel increment): the slot list is completed (45 slots today, RBE16) and the
  decision rules are marked; *Provider slots, hooks and contributors* describes bindings and refinement classes.

## Known limits

- The binding names a provider only. It carries no parameters: a provider keeps its own settings in its own records
  (ADR 0041, alternatives).
- No Wasm provider can be bound until the plugin runtime exists (ADR 0041 item 5).
- **`kernel.rule-reads-exceeded` is a hard refusal.** A read-side computation whose providers read more than
  `64 + 2 × n` streams fails instead of returning a plan. Without a prefetch, each newly read stream also costs a
  re-run.
- **No tenant allow-list yet** (decision 15, Villem approved, 5 Dec 2026; specified in a later spec). Any installed rule provider can be bound in any
  company, including a localization's provider in a company of another country. The System page shows which module
  provides it.

## Not in this spec

- The module slots themselves (planning-extensions spec; later `sales.price`, `purchase.price`, and the rest of the
  ADR 0041 order).
- Binding per item group, customer or location. The binding is per company and slot; a provider may branch on the
  request.
- A policy or approval rule on `rule-binding.set` beyond person-only (the policy engine can add one as for any
  command).
- The tenant provider allow-list (decision 15).

## Errata found by the tests (test author, 5 Dec 2026)

The names below are the test author's choices where the spec names a contract but not its C# member; the stubs are
listed in `tests/NewDay.Kernel.Tests/RuleBindings/SIGNATURES-549.md`.

- **RBE1** `SetRuleBinding` has the command id first, like every command:
  `SetRuleBinding(Guid CommandId, string Slot, string Provider, string? Reason = null) : Command(CommandId)`.
- **RBE2** The codes of §5 are constants: `RuleBindingErrorCodes.NeedsPerson`, `SlotUnknown`, `SlotNotBindable`,
  `ProviderUnknown`, `RestoreNotSupported` (Kernel.Abstractions, `Rules.cs`), and `KernelErrorCodes.RuleCompanyMismatch`,
  `RuleProviderMissing`, `RuleProviderFailed`, `RuleResultInvalid`, `RuleReadsExceeded`. Rule names, fields, args and
  suggestions as in §5; `known` in RB33 is ordinal and starts with `built-in`.
- **RBE3** The catalog's slot list and rules are public on `ModuleCatalog`: `DescribeSlot(string)` (what
  `IReadContext.DescribeSlot` answers) and `DecisionRules`, a list of `RegisteredDecisionRule(string Module,
  ExtensionPointDefinition Point, Type RequestType, Type ResultType, IReadOnlyList<RegisteredRuleProvider> Providers)`
  with `RegisteredRuleProvider(string Module, RuleProviderDefinition Definition)`, in catalog order; the providers in
  module order, then registration order (RB1). `DescribeSlot` of a name only declared as a static (no module registers
  anything on it) is null.
- **RBE4** The session factory is `ReadSideRules.For(ModuleCatalog catalog, IStateStore state, CommandContext
  context) : IReadSideRules` (NewDay.Kernel); the context gives the tenant, the company (empty = tenant-wide: no
  bindings) and the reader the providers see. The host sets `ReadScope.Rules` with it.
- **RBE5** `SystemOverview.Build` stays pure: the host's loader reads the company's binding records and passes them as
  `IReadOnlyCollection<RuleBindingVersion> bindings` (`RuleBindingVersion(string Slot, string Provider, long Version)`)
  to a new overload `Build(core, catalog, company, bindings, demoDataAllowed = false)`. The existing overload passes
  none (every rule built-in). Bindings of slots that are not rules are ignored; the order of the bindings does not
  change the answer (RB82). `SystemCompanyInfo.Rules` is an init property (default empty) so the positional record
  keeps its constructor.
- **RBE6** `StreamNotLoadedException` and `RuleRefusedException` also have the three standard exception constructors
  (the analyzers require them); `Stream` is the default `StreamId` when none was given.
- **RBE7** Generated contracts: a rule's request and result schemas are in the OpenAPI `components.schemas` under their
  contract names (`toy.discount-request`, `toy.discount-result`); the UI metadata gains `rules`, one entry per decision
  rule in catalog order: `slot`, `module`, `labels` (the title), `descriptions`, `request` and `result` (the contract
  names), and `providers` (`name`, `module`, `labels`) in RB1's order. `tools/system-docs.py` renders the reference's
  *Decision rules* page from it. Adding a rule or a provider changes the contract version.
- **RBE8** RB43 "logged, not returned": neither the refusal's message nor its args contain the exception's text.
- **RBE9** RB13 and RB45: arg `company` is the request's company in `D` format.
- **RBE10** RB34: the host refuses a token without the command's scope with `auth.missing-scope` (rule = the scope, here
  `setup.admin`), as every command does (`AccessErrorCodes.MissingScope`); `auth.not-permitted` is the code for a role
  that does not allow the command. The tests assert `auth.missing-scope`.
- **RBE11** `rule-binding` is a kernel record category with state `RuleBindingState`, and `rule-binding.set` is handled by
  `KernelModule` (`catalog.KernelCommands`).
- **RBE12** Decision 6 is by refinement class, not registration order: a statutory refinement of a module registered
  before the rule providers still runs after the bound provider. With `toy.round` and `toy.flat-five` bound the answer
  is 5 (the refinement runs first and is overwritten), which tells the order apart where RB25's 6 does not.
- **RBE13** Test infrastructure: `InMemoryKernel.Replay(ModuleCatalog)` folds the log into a kernel over another catalog
  (a restart with a module uninstalled, RB40/RB41/RB69 in memory; the PostgreSQL test restarts on the same database).
- **RBE14** RB5 also covers `float`, `object`, a `double` nested in a record inside a list, a record that is not sealed,
  and a result type with a `double`; and accepts read-only lists and dictionaries of records, `decimal`, `DateOnly`,
  `Guid`, `int` and nullable `string`.

### Open questions of the test author

All six were decided by the orchestrator on 5 Dec 2026; see RBE15.

1. **RB6 "a decimal string".** Every `decimal` in the generated schemas is `"type": "number"` today. The tests follow
   the spec and expect `"type": "string"` for the rule result's `percent`. Is that intended for rule schemas only
   (Wasm JSON, ADR 0041 item 5), or should rule schemas use `number` like every other contract?
2. **The reason of `rule-binding.set`.** §4 says at most 200 characters, stored on the audit record like any reason, but
   §5 has no error for a longer reason and the kernel's reason limit is 1000. Is the command marked
   `[RequiresReason(Member = nameof(Reason))]` (which makes a reason required)? The tests do not cover the reason.
3. **Decision 3 for a module with only refinements on a rule.** Does it get a provision (with which title), or none?
   The tests pin only that a refinement adds no title next to a named provider.
4. **Tenant-wide asks.** Decision 13 skips the binding in a tenant-wide context. Is the company check skipped too (the
   context has no company to compare)? The tests ask with the empty company in that case.
5. **`OperationCanceledException` on the command side.** Decision 11 lets it pass through; the tests check that on the
   read side only, since what the kernel then returns for a command is not specified.
6. **RB83 *Other providers*.** The tests read it as the registered providers other than the one answering.

### RBE15 (orchestrator rulings on the open questions, 5 Dec 2026)

1. **RB6.** Rule request and result schemas use `"type": "number"` for decimals, like every other generated schema.
   RB6 now reads "`percent`, a number". The test expects `["number"]`.
2. **The reason of `rule-binding.set`.** It is an optional member of at most 200 characters, not `[RequiresReason]`. A
   longer reason is refused with the kernel's max-length convention for a command member: code
   `rule-binding.reason-too-long` (`RuleBindingErrorCodes.ReasonTooLong`), field `reason`, rule `max-length`, arg
   `max` = `200`, as `sales.issued-no-too-long` and `vendor.vat-number-too-long` do. Nothing is saved and no audit
   record is written. A 200-character reason commits and is kept on the audit record's command.
3. **Decision 3 for a refinement-only module.** A module that registers only refinements on a rule (ordinary or
   statutory) still gets one provision for that slot. Its title is "the refinement's title", joined with any
   rule-provider titles as in decision 3. A refinement has no title of its own in the API (`Provide(slot, provider,
   Refinement)`), so the tests read it as **the module's title** (`InstalledModule.Title`, from `About`). The tests pin
   the refinement-only case: `toy.round`, `toy.law`, and a module with `About` titled *Tuned discounts* that has one
   ordinary and one statutory refinement. Each has one provision titled with its module title. A module with both a
   refinement and a named provider keeps decision 3's text, "Refinements add no title": the title is the provider
   titles only (`RB4_a_refinement_adds_no_title_to_its_modules_one_provision`). The implementer confirms this reading
   with the orchestrator if it differs.
4. **Tenant-wide asks** skip the company-mismatch check and use the built-in rule. The tests are unchanged.
5. **`OperationCanceledException` on the command side** propagates as a cancelled request, as cancellation behaves
   today. No command outcome is recorded (no refusal and no audit record) and nothing is committed. The in-memory
   tests bind `toy.cancels` and assert the exception from both `Execute` and `Simulate`, with state unchanged.
6. **RB83 *Other providers*** lists the registered providers other than the one answering. The tests are unchanged.

### RBE16 (review of #554, orchestrator, 5 Dec 2026)

1. **Null results, checks and prefetch never crash.** A provider step that returns `null` is
   `kernel.rule-provider-failed`. A `Check` that throws is `kernel.rule-result-invalid`. A rule prefetch
   (`IRulePrefetch`) that throws is `kernel.rule-provider-failed`. The same pass-through list as decision 11 applies,
   and a nested `RuleRefusedException` is not wrapped again. All of these hold on both the command side and the read
   side.
2. **RB43 logging.** The kernel stays pure. The provider's exception is published as diagnostics, never returned
   (RBE8). The way it is published is named in docs/system/components/Kernel.md.
3. **No tenant-wide binding.** `rule-binding.set` without a company in the context is refused with a typed error, and
   nothing is written.
4. **The Change dialog (§6)** is built by hand: a native select for `provider`, field labels and descriptions taken
   from the generated UI metadata of `rule-binding.set`, and a simulate before Apply with the same command id. It
   defines no second contract: the server validates, and the payload uses the generated member names. The reason's
   maximum length comes from the contract, not from a constant in the web.
5. **Slot count.** 45 slots are declared today (the "42" in *Changes to other specs* and in ADR 0041 was stale);
   docs/system/architecture.md lists all of them.
6. **PostgreSQL coverage.** The invariants are property-tested in memory. On PostgreSQL only scenarios are covered
   (RB40, RB50, RB51, RB61, RB64). A property run on PostgreSQL is a recorded gap, tracked on #549.
7. **Tenant provider allow-list.** Not in this spec (decision 15); a later spec adds it.
