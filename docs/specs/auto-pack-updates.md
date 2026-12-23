# Automatic country pack updates: additive steps run by the system, modifying steps wait for a person

**Goal.** Villem, 4 Dec 2026 (#505): a country setup pack update (for example EE 11 → 17) no longer waits for someone to
press *Update pack*. The steps that only **create** something the company does not have yet (an account, a setup, a
number series) are applied automatically, on behalf of the system, after a release. Each step gets an audit record and
the company's admins get a notice saying what was added. The steps that **change** existing data, such as EE v12
turning account 1500 *Varud* to no direct posting, stay on the System modules page as *Needs confirmation*, with the
simulation, for a person to apply. New companies keep getting the full pack when they are created.

**Status.** Draft by the orchestrator, 4 Dec 2026. Revised after the `code-reviewer` review of d7d60bc (no blocker,
6 majors, 16 minors), with the orchestrator's rulings recorded under *Decisions (orchestrator)*. Builds on
`docs/specs/system-modules.md` (the pack read, *Update pack*, SM28–SM44), `docs/specs/inventory.md` (*The pack upgrade
of 1500*: the guarded step, INV19a), `docs/specs/manufacturing.md` (*Localization*: the gated v17 steps),
`docs/specs/provenance-and-activity-log.md` (the system actor, vouched sources, the activity log),
`docs/specs/kernel-ids-audit.md` (K3, derived step ids), `docs/specs/slice-4/internal-commands.md` (internal commands)
and `docs/specs/home-key-figures.md` (the *Waiting for you* card). The approved text this changes is listed under
*Changes to other specs*.

**Issues.** #505.

Notation as in `docs/specs/slice-1.md`: **Given** state, declarations or committed commands · **When** a command, a
worker tick, a read or a click · **Then** events, records, what a person sees, or a typed error (`code`, field, rule).
Labels are given en / et; every new label exists in both. Ids start at **AP1**. "The worker" is the pack update
worker of section 4. "Toy" packs exist only in tests.

## What happens today (read from the code, 4 Dec 2026)

- `countrypack.apply` (`ApplyCountryPack`, finance, `SetupPackHandlers.Apply`) refuses when the applied version is
  at or above the installed one (`countrypack.already-applied`); otherwise it emits `countrypack.applied` (pack, the
  **installed** version, country) on the stream `finance.setup-pack/{company}:{pack}`. The sync reactor
  `SetupPackHandlers.StepReactor` adds, as further steps of the same plan, the command of every step whose `Exists`
  is false, with the id `SetupPacks.StepCommandId(tenant, company, pack, version, key)` (K3). Ledger and payments add
  their setups (`LedgerPackSetup`, `PaymentPackSetup`) as follow-ups when the company has none.
- A step is `SetupStep(Key, Create, Exists)`: nothing says whether it creates or changes. Most `SetupPackBuilder`
  methods create a record. Three kinds of builder step change one:
  - `AccountUpdate` (`account.update`, the guarded 1500 change of v12);
  - the rate rows of `TaxCategory` and `TaxRate` (`tax.set-rate` on a category the company already has, which is the
    only time they run);
  - `ProductGroupTaxDefault` (`posting.update-product-group` on a group whose default is empty).

  EE v17 also has `inventory-setup-standard:GOODS`, which puts PPV and revaluation accounts on an existing GOODS setup.
- **Hidden couplings.**
  - `inventory-setup:GOODS` (create) only makes sense after the 1500 update. `inventory.set-posting-setup` refuses an
    inventory account that allows direct posting (`inventory.account-allows-direct-posting`). Yet the step's guard
    (`InventoryPackShaped`) accepts a 1500 that still allows direct posting, because it expects the update to run in
    the same plan. Run alone, the create would be refused and take the whole plan down with it.
  - `ProductGroupTaxDefault` writes to a group that may have existed before the run. Also, `posting.update-product-group`
    with an explicit null clears the default again, so its `Exists` can turn false after it ran.
- **Schedules.** The EU pack's only step creates the `ecb-rates` schedule. A schedule runs as the principal who saved
  it (`ScheduleState.RunAs`). `IdentitySchedulePrincipals` denies a system actor (`auth.no-membership`), so a
  schedule the system saved would be refused at every occurrence.
- **No pack step posts to the ledger.** Every step command (account, dimension, posting group, tax category, rate,
  mapping, posting setups, number series definition, schedule, ledger, payment, inventory, order and manufacturing
  setups and settings) saves setup records or emits setup events. None returns journal entries (`Decision.AndPost`) or
  draws a number (`Decision.WithNumber`). So a pack never posts into a period, open or closed. Section 5 makes this a
  checked rule for the automatic run, not an accident.
- **The system actor is not bounded today.** In-process code may build any `Actor(…, ActorKind.System)` and run any
  command. The access policy is not asked (IC6), and `PlanPolicy` applies no rule to the system. Section 5 bounds the
  automatic run in the kernel, not by how the worker is written.
- **Older pack versions do not exist in code.** Only v17's content is in `EstonianSetup`. Tests stand in for an older
  version by filtering keys (`tests/NewDay.Modules.Inventory.Tests/OlderEstonianPack.cs`, v11). Section 10 defines
  the history fixture the properties need.
- **Notices.** No notice concept exists. The home page's *Waiting for you* card (`KeyFigures.Work`, HK18) counts work
  items by module. The System modules page shows pack versions with no history.
- **Who applies packs.** People, through *Update pack* (setup.admin), and the dev seed (`DemoCompanySeed`). Nothing
  applies a pack to a company that has none: a company created without its pack stays without it (SM30).

## Model (public surface)

### Types and their projects

| Type | Project | Section |
| --- | --- | --- |
| `PackStepKind`, `SetupStep` (gains `Kind`, `Requires`, `Completes`), `SetupPackPlanner`, `SetupPacks.AutoStepCommandId`, `SetupPacks.AdditiveFollowUps`, `SetupPacks.UpdateActor`, `SetupPacks.EffectiveVersion` | `NewDay.Modules.Finance` (`SetupPacks.cs`) | 1, 2, 3, 4 |
| `ApplyCountryPackAdditions`, `CountryPackAdditionsApplied`, `RecordCountryPackAdditionsRefusal`, `CountryPackAdditionsRefused`, `AcknowledgeCountryPackUpdate`, `CountryPackUpdateAcknowledged`, `PackStepCount`, `PackRefusalReason` | `NewDay.Modules.Finance` (`SetupPacks.cs`) | 2 |
| `AppliedSetupPackState` (gains `Auto`), `PackAutoUpdate` | `NewDay.Modules.Finance` | 3 |
| `PackUpdateRunner` | `NewDay.Modules.Finance` | 4 |
| `PackUpdateService`, `FinanceServer` (**new**: finance has no server edge today) | `NewDay.Modules.Finance` (server edge, as `InventoryServer`) | 4 |
| `AddOnlyPlanAttribute`, `CommandPlan.AddOnly`, `KernelErrorCodes.AddOnlyViolation`, `AddOnlyPlanRequired`, `AddOnlyPlanInvalid` | `NewDay.Kernel.Abstractions` | 5 |
| The add-only checks in `PlanRunner.Decide` | `NewDay.Kernel` | 5 |
| `AppliedCountryPack` (gains `Auto`, `HeldNow`), `AppliedPackAutoUpdate`, `PackAddition`, `PackReason` | `NewDay.Kernel.Abstractions` (`SystemDeclarations.cs`) | 7 |
| `SystemCompanyPack` (gains `Status`, `AutoUpdate`), `SystemPackStatus`, `SystemPackAutoUpdate`, `SystemPackAddition` | `NewDay.Kernel` (`SystemOverview.cs`) | 7 |
| `CompanyCountryPackReader` (maps finance state onto the kernel records) | `NewDay.Modules.Finance` | 7 |
| `KeyFigureLinkKind.Page`, the `pack-updates` work item | `NewDay.Modules.Reporting` (`HomeModule`), with the count supplied by finance | 7 |
| `EstonianPackHistory` (test only) | `tests/NewDay.Localization.EE.Tests`, linked into the host tests | 10 |

The kernel never references finance. Finance's events use finance's records. The reader maps them onto the kernel's
records.

### 1. A step says what it does: `PackStepKind`

```csharp
/// What a pack step does to the company's data; decides whether the system may apply it without a person.
public enum PackStepKind
{
    /// Creates records the company does not have; writes no stream that existed before the run.
    Additive = 1,
    /// Changes a record that exists (a flag, a rate row, a default on an existing record).
    Modifying = 2,
    /// Creates something that later acts as whoever applied it (a schedule). The system cannot own it.
    Delegating = 3,
}

public sealed record SetupStep(string Key, PackStepKind Kind, Func<Guid, Command> Create, Func<CompanyId, IReadContext, bool> Exists)
{
    /// Keys of steps of the same pack this step relies on. While one of them waits for a person, so does this step.
    public IReadOnlyList<string> Requires { get; init; } = [];

    /// The key of the step that creates the record this step finishes (e.g. a default on a group the pack creates).
    /// The step runs automatically only in the same run as that step; otherwise it changes an existing record and waits.
    public string? Completes { get; init; }
}
```

- `Kind` is a **required constructor parameter** with no default. `PackStepKind` has no zero member, so `default` is
  not a kind. `SetupPack` refuses (`ArgumentException`) each of these:
  - an undefined kind;
  - a `Requires` or `Completes` key that is not a step of the pack;
  - a step that requires or completes itself;
  - a cycle of `Requires`;
  - a `Completes` on a step that is not `Additive`.
- **`SetupPackBuilder` sets the kind.** Its callers cannot override it:

  | Builder method | Kind | Notes |
  | --- | --- | --- |
  | `Account`, `Dimension`, `DimensionValue`, `CustomerPostingGroup`, `VendorPostingGroup`, `ProductPostingGroup`, `TaxTreatmentMapping`, `GeneralPostingSetup`, `NumberSeries` | Additive | each creates one record stream |
  | `TaxCategory`: the category step | Additive | |
  | `TaxCategory`: each rate-row step; `TaxRate` | **Modifying** | they run only on a category the company already has (decision 6) |
  | `ProductGroupTaxDefault(code, …)` | Additive, `Completes = product-posting-group:{code}` | sets a default on a group created in the same run; on an older group it waits |
  | `AccountUpdate` | **Modifying** | |
  | `Step(SetupStep)` | the caller's, required | |

- **The shipped packs declare** (EE, `EstonianSetup`):

  | Step | Kind | `Requires` |
  | --- | --- | --- |
  | `account-update:1500:no-direct-posting` | Modifying | |
  | `inventory-setup:GOODS` | Additive | `account-update:1500:no-direct-posting` |
  | `order-setup:GOODS`, `inventory-setup:PRODUCTS`, `order-setup:PRODUCTS`, `manufacturing-setup:GOODS`, `manufacturing-setup:PRODUCTS`, `manufacturing-settings` | Additive | |
  | `inventory-setup-standard:GOODS` | Modifying | |
  | `account:4080` (v18) | Additive | |
  | `inventory-setup-adjustment:PRODUCTS`, `manufacturing-settings-capitalisation` (v18) | Modifying | |
  | `inventory-setup-consumption:GOODS` (v18; moot without a GOODS setup, AP52 and AP56) | Modifying | |
  | `ledger-setup:year-end-result-account` (v19; skipped when 2990 cannot be the result account) | Modifying | |
  | `tax-rate:PRESS:2022-08-01` (v20; a `TaxCategory` rate row) | Modifying | |
  | `tax-rate-correction:PRESS:2022-01-01` (v20; the last step; vat-returns-history E6) | Modifying | `tax-rate:PRESS:2022-08-01` |
  | `general-posting-setup:EU:PRODUCTS`, `general-posting-setup:FOREIGN:PRODUCTS` (v22; gated on inventory; ee-products-vat-mapping) | Additive | |
  | `tax-treatment-mapping-products:eu`, `tax-treatment-mapping-products:non-eu` (v22; gated on inventory; skipped unless the mapping is exactly version 7's or none yet; ee-products-vat-mapping) | Modifying | |

  EU (`EuLocalizationModule`): `schedule:ecb-rates` is **Delegating**. `Gate`/`Gated` keep a step's kind,
  `Requires` and `Completes` (they wrap only `Exists`).
- **Follow-ups outside the pack.** `LedgerPackSetup` (key `ledger-setup`) and `PaymentPackSetup` (key
  `payment-setup`) create a setup only when the company has none, so they are additive. They now react to both
  `countrypack.applied` and `countrypack.additions-applied` (section 2), each with the id of the path it runs in
  (section 2). A new `ISyncReactor` of either event must be added to `SetupPacks.AdditiveFollowUps` (a list of reactor
  types). An architecture test fails on any reactor of either event that is not on the list (AP8).

### 2. Commands, events and the planner (finance)

```csharp
/// Applies the additive steps of the installed version of an applied pack. Internal; system actor only; only as the
/// first step of an add-only plan.
[ContractName("countrypack.apply-additions"), InternalCommand, AddOnlyPlan]
public sealed record ApplyCountryPackAdditions(Guid CommandId, string PackCode) : Command(CommandId);

/// The additive steps of a pack version were applied; they follow in the same plan.
/// Added: the pack's Auto steps counted by command (the ledger and payment follow-ups are not counted).
/// Held: the keys of the steps that wait for a person (empty: the pack is now fully at Version).
[ContractName("countrypack.additions-applied")]
[Label("en", "Country pack additions applied"), Label("et", "Riigipaketi lisandused rakendatud")]
public sealed record CountryPackAdditionsApplied(string PackCode, int Version, string? Country, int FromVersion,
    IReadOnlyList<PackStepCount> Added, IReadOnlyList<string> Held) : Event;

/// How many steps of one command a run adds, e.g. account.create × 9. In the order of first appearance in the pack.
public sealed record PackStepCount(string Command, int Count);

/// The worker could not apply a version's additions; it does not try that version again.
[ContractName("countrypack.record-additions-refusal"), InternalCommand]
public sealed record RecordCountryPackAdditionsRefusal(Guid CommandId, string PackCode, int Version,
    IReadOnlyList<PackRefusalReason> Reasons) : Command(CommandId);

[ContractName("countrypack.additions-refused")]
[Label("en", "Country pack additions refused"), Label("et", "Riigipaketi lisandused tagasi lükatud")]
public sealed record CountryPackAdditionsRefused(string PackCode, int Version, IReadOnlyList<PackRefusalReason> Reasons) : Event;

/// A typed error of the refused run (code, field, rule, step key), or code countrypack.additions-failed for an exception.
public sealed record PackRefusalReason(string Code, string? Field, string? Rule, string? StepKey);

/// An admin (a person) has read the notice of an automatic update.
[ContractName("countrypack.acknowledge-update")]
[Label("en", "Mark pack update as read"), Label("et", "Märgi paketi uuendus loetuks")]
public sealed record AcknowledgeCountryPackUpdate(Guid CommandId, string PackCode, int Version) : Command(CommandId);

[ContractName("countrypack.update-acknowledged")]
[Label("en", "Country pack update marked as read"), Label("et", "Riigipaketi uuendus loetuks märgitud")]
public sealed record CountryPackUpdateAcknowledged(string PackCode, int Version) : Event;
```

**One planner for both paths.** `SetupPackPlanner.Plan(SetupPack pack, CompanyId company, IReadContext reads)` is
pure. It returns, in pack order, each step whose `Exists` is false, marked **Auto** or **Held**:

1. A `Modifying` or `Delegating` step is Held.
2. An `Additive` step with `Completes = k` is Held unless step `k` is missing and Auto.
3. An `Additive` step is Held when a step it `Requires` (transitively) is missing and Held.
4. Every other missing `Additive` step is Auto.

A step whose `Exists` is true is not in the plan, whatever its kind, exactly as today. So a guarded step that the
tenant has already made moot (for example a 1500 the tenant changed) never shows as waiting.

**Step ids per path (decision 11).**
- The manual path keeps `StepCommandId(tenant, company, pack, version, key)` (K3, kind `setup-pack-step`).
- The automatic path uses `SetupPacks.AutoStepCommandId(tenant, company, pack, version, key)` =
  `DerivedIds.For(tenant, "setup-pack-step-auto", company:D, pack, version, key)`.
- The ledger and payment follow-ups take the id of the path whose event they react to, with their keys `ledger-setup`
  and `payment-setup`.

So a step that ran automatically and was later undone by the tenant (a cleared PRODUCTS default) runs again in a
manual apply under a different id. The worker never claims a version's manual ids. Safety under races does not come
from shared ids. It comes from the kernel's stream-version reads: both paths read and write the same streams, and the
kernel re-decides on conflict (section 4).

**The commands.**
- **`countrypack.apply`** (the manual path) is unchanged in what it checks and emits. Its reactor runs **every**
  missing step (Auto and Held), as today. After an automatic run the Auto steps exist, so a manual apply of the same
  version runs exactly what is still missing, and its simulation shows exactly that (AP29).
- **`countrypack.apply-additions`** refuses each of these:
  - `countrypack.system-only` (rule `system-actor`, no field) unless `Actor.Kind == System`. The kernel has already
    refused it outside an add-only plan (section 5).
  - The same refusals as `countrypack.apply`: company not found, `countrypack.not-installed`,
    `countrypack.country-mismatch`, and `countrypack.too-large` counted over the **Auto** steps.
  - `countrypack.not-applied` (field `packCode`, rule `pack-applied`) when the company has no version of the pack.
    Additions apply only to a pack the company already has (decision 7).
  - `countrypack.already-applied` when the applied version is at or above the installed one.
  - `countrypack.additions-already-applied` (rule `additions-version-newer`) when the additions of the installed
    version were already applied.

  Otherwise it emits `countrypack.additions-applied`:
  - `FromVersion` = the applied version;
  - `Added` = the Auto steps counted by command contract name;
  - `Held` = the Held keys.

  The step reactor then adds **only the Auto steps**, with `AutoStepCommandId`. It runs the planner again and
  **throws** `InvalidOperationException` when its Auto set does not give the event's `Held`, as the existing check
  does for a provider that is not pure.
- **`countrypack.record-additions-refusal`** emits `countrypack.additions-refused`. It refuses:
  - `countrypack.already-applied` when the applied `Version` is at or above v (a person applied in between; ruling M6);
  - `countrypack.additions-already-applied` when that version's additions were applied.

  A refusal recorded after a success never wins.
- **`countrypack.acknowledge-update`** (scope `setup.admin`; *implementation note, #511:* named explicitly, see §4) emits
  `countrypack.update-acknowledged`. It refuses:
  - `countrypack.person-only` (rule `person-actor`) unless `Actor.Kind == Person`. An agent or service with
    `setup.admin` cannot clear a notice meant for people.
  - `countrypack.no-update-to-acknowledge` (field `version`, rule `update-matches`) unless the pack's unacknowledged
    `Auto` has that version.

### 3. Applied versions: `AppliedSetupPackState` (finance)

```csharp
public sealed record AppliedSetupPackState(string PackCode, int Version)
{
    /// The automatic updates of this pack since an admin last read the notice, merged; or null.
    public PackAutoUpdate? Auto { get; init; }
}

public sealed record PackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackStepCount> Added,
    IReadOnlyList<string> Held, IReadOnlyList<PackRefusalReason> Refused, bool Acknowledged);
```

`Version` keeps its meaning: **the version applied in full**. Every reader that relies on it today (EE party numbers,
the VAT number check) stays correct. The inventory setup warning changes (*Changes to other specs*).

The projection, where "open" means `Auto` is not null and not acknowledged:

| Event | `Version` | `Auto` |
| --- | --- | --- |
| `countrypack.applied` (v) | v | kept; `Held` emptied when `Auto.Version` ≤ v (a person applied what waited) |
| `countrypack.additions-applied` (v, from, added, held) | v when `held` is empty, else unchanged | `FromVersion` = the open `Auto`'s `FromVersion` if open, else `from`; `Version` v; `Added` = the open `Auto`'s `Added` merged with `added` (counts summed per command, first-seen order); `Held` = `held`; no refusal; not acknowledged |
| `countrypack.additions-refused` (v) | unchanged | `FromVersion` as above (else `Version`); `Version` v; `Added` kept from the open `Auto`, else empty; `Held` empty; the reasons; not acknowledged |
| `countrypack.update-acknowledged` (v) | unchanged | `Acknowledged` true when `Auto.Version` = v |

So a notice that nobody read keeps everything since the last read: "from 11 to 18" lists the additions of both runs
(ruling minor 9). The activity log stays the full record.

**Effective version.** `SetupPacks.EffectiveVersion(company, pack, reads)` is pure. It returns `Auto.Version` when
`Auto` is not a refusal and the planner, run now on the installed version, holds nothing. Otherwise it returns
`Version`. It lets readers treat a pack whose held steps became moot as being at the newer version (section 7,
INV19a).

### 4. Who runs it and when: the pack update worker

- **Where.** `PackUpdateService`, a `BackgroundService` registered by the **new** `FinanceServer.AddServices` (an
  `IHostedModule` edge like `InventoryServer`), when the host has a database and the kernel. It calls
  `PackUpdateRunner.RunAsync(tenant)`, which tests drive directly. The runner takes:
  - `IKernel`;
  - `IStateStore`, used to list the `finance.setup-pack` streams with `ListStatesAsync`;
  - the `ModuleCatalog`;
  - a `TimeProvider`, for logging only;
  - the failure counter.

  It does I/O through these, and decides nothing that a handler decides.
- **Scopes** (*implementation note, #511*). `setup.admin` names `countrypack.apply` and
  `countrypack.acknowledge-update` explicitly instead of `countrypack.*`, so the two internal commands
  (`countrypack.apply-additions`, `countrypack.record-additions-refusal`) match no scope pattern (AP6), as the other
  internal commands (email, inbox) do.
- **When.** Shortly after startup (a release is a restart), with the same retry-while-the-database-starts loop as
  `DemoCompanySeed`. Then every `CountryPacks:CheckInterval` (default 1 hour; a `TimeSpan`). An interval of **0 turns
  the worker off entirely, including the startup run** (AP48). Correctness never depends on the interval. It does
  **not** run inside a person's command or on the first request of a company (decision 3).
- **What.** For every tenant `TenancyGuard.TenantsToServeAsync("The pack update worker")` returns, it lists the
  `finance.setup-pack` streams (the applied packs of every company). It visits a company's packs in the catalog's
  dependency order (a pack after its `DependsOn`), then by code. It submits a plan for a pack when all of these hold:
  - its applied `Version` is below the installed `CountryPack.Version`;
  - `Auto` is not at the installed version (neither applied nor refused).

  A company with no applied pack, or a pack no installed module supplies, is left alone.
- **The plan.** `CommandPlan(id, [ApplyCountryPackAdditions(commandId, pack)]) { AddOnly = true }` (section 5), in a
  context of the tenant and company with:
  - actor **`SetupPacks.UpdateActor`** = `new Actor("country-packs", ActorKind.System)`, no `OnBehalfOf`;
  - provenance reason `Country pack {code} {from} → {version}: automatic additions.`, built from the pack's data;
  - one **vouched** source `{ kind: "country-pack", id: "{code}@{version}" }`. `country-pack` joins the kinds only the
    server vouches for (PV2's list); it is never accepted from a surface;
  - ids `DerivedIds.For(tenant, "pack-additions", company:D, code, version, "plan" | "command")`.
- **Idempotent under retries and concurrent servers.** The plan and command ids depend only on tenant, company, pack
  and version, so two servers, two ticks or a restart get one commit. The other attempts get either the stored result
  (`Duplicate`) or one of `countrypack.additions-already-applied` / `countrypack.already-applied`. The worker treats
  all three as done, not as refusals.
- **Racing a person.** When a person applies the pack while the worker runs, both decisions read the pack stream and
  the step streams. The kernel's version check makes the later commit re-decide on the new state: the worker then gets
  `countrypack.already-applied`, or the person's apply runs only what is still missing. Every step command id is
  committed at most once, because the two paths use different ids (section 2). The worker keeps no state between ticks
  apart from the failure counter of section 6.
- **Permission ceiling of the system actor.** The worker runs commands through `IKernel.ExecuteAsync` directly, like
  every in-process worker (IC6), so the access policy is not asked. The kernel bounds what the run can do (section 5):
  - `countrypack.apply-additions` runs only as the first step of an add-only plan;
  - an add-only plan must start with it;
  - its handler runs only for a system actor;
  - its reactor adds only Auto steps;
  - every step after it may only create.

  `[RequiresReason]` does not apply to the system, but the run carries a reason anyway. Some of its steps are marked
  commands (`posting.set-general-setup`, `ledger-setup.set`, `payment-setup.set`). A company cannot opt out today,
  because the policy engine applies no rule to the system (see *Not covered*).

### 5. The add-only plan (kernel) and the checks

`NewDay.Kernel.Abstractions` gains `[AddOnlyPlan]` (`AddOnlyPlanAttribute`, on a command record) and
`CommandPlan.AddOnly` (`bool`, init). Only in-process callers can set `AddOnly`: `PlanRequest` has no such member,
and the flag is not part of the plan fingerprint (a duplicate is found by tenant, company and commands, as today).
`PlanRunner.Decide` enforces it, in simulate as in execute (ruling M2):

1. **Before any step runs**, the kernel refuses the plan, and nothing runs:
   - a plan whose `AddOnly` is true and whose first command's type lacks `[AddOnlyPlan]` is refused with
     `kernel.add-only-plan-invalid` (field `steps[0]`, rule `add-only-first-step`);
   - a plan that holds an `[AddOnlyPlan]` command anywhere except as the first step of an `AddOnly` plan is refused
     with `kernel.add-only-plan-required` (field: that step, rule `add-only-plan`).
2. **After each later step's decision** (after contributors and defaulters have shaped it, before anything is
   written), the kernel refuses the step with `kernel.add-only-violation` (field: the step's command, rule `add-only`,
   arg `stream`) when the decision does any of these:
   - emits an event to, or saves a record in, a stream whose version at the **start of the plan** was above 0
     (`overlay.BaseVersion`). The only exempt streams are those the **first command's own decision** writes (the pack
     stream); its follow-ups get no exemption;
   - returns a journal entry;
   - draws a number.

   What the kernel itself folds from a decision does not count as a decision write: synchronous projections, record
   projection rows, list indexes, record sinks and the audit. A refused step refuses the plan, so nothing commits.

   *Erratum (#549, 9 Dec 2026):* a save to a record on the kernel's **add-only exempt list** is not a decision write
   either. The list is explicit and declared in one place (`PlanRunner.AddOnlyExemptRecords`). Today it holds only the
   company's number series index `number-series.prefixes/{company}`
   ([reservation-due-date-numbering-rules](reservation-due-date-numbering-rules.md) Model §3), which every
   `number-series.define` extends with the series it creates; only that command's save of it is exempt
   (`number-series.index-prefixes`, which can mark entries legacy and set `Indexed`, is not). A record may be on the list
   only when only kernel handlers write it, its content is derived only from committed commands, and it holds no company
   data (it lists what exists elsewhere); its versions are in the record change log, which replay restores. Every other
   existing record, including kernel-internal records not on the list, is still refused `kernel.add-only-violation`;
   tests pin this. AP-P1's "wrote to existing streams" filter skips the
   listed category only.

This is a runtime backstop. These tests keep it from ever firing:
- **Property AP-P1 (the classification is honest):** for every version `v` of `EstonianPackHistory` (section 10) from
  1 to 16, with each optional module (inventory, orders, manufacturing) registered and not, and with 1500 changed and
  unchanged: a company that applied `At(v)` gets `countrypack.apply-additions` committed for the current pack, and no
  step is refused `kernel.add-only-violation`. A builder method or `Step` declared `Additive` that changes data fails
  this test. The EU pack is covered from v1.
- **Architecture test AP7:**
  - every `SetupStep` of every shipped pack has a defined kind;
  - every `account.update` and `tax.set-rate` step is `Modifying`;
  - every step whose command creates a schedule (`schedule.create`) is `Delegating`.
- **AP8:** the reactors of the two pack events are exactly the listed additive follow-ups and the step reactor.

### 6. Failure: refused once, surfaced, not retried for that version

- **A typed refusal** of the plan (any step's errors, `countrypack.too-large`, `countrypack.country-mismatch`,
  `kernel.add-only-violation`) makes the worker submit, as the same actor, a one-step plan
  `countrypack.record-additions-refusal` with id `DerivedIds.For(…, code, version, "refused")`. Its reasons are the
  refused step's errors: code, field, rule, and the step key.
  - **Finding the step key:** the worker recomputes `AutoStepCommandId` for each Auto step of the planner and for
    `ledger-setup` and `payment-setup`, and matches them against the refused step's `CommandId`. The first step's own
    errors carry no key.
  - The worker never submits that version's additions again. The version is tried again only when a newer pack
    version is installed (new ids), or never, once a person applies the pack.
- **When the refusal itself is refused** with `countrypack.already-applied` or `countrypack.additions-already-applied`,
  the worker treats the pack as done (ruling M6).
- **An exception** (not a typed refusal) leaves nothing written, and the company and version stay due for the next
  tick. The worker counts failures per (tenant, company, pack, version) in memory, but not a failure of the moment, such as a
  database that is away *(#1061)*: that says nothing about the pack. At the **third** it records a
  refusal with one reason, `countrypack.additions-failed` (no message, since an exception's text may hold anything),
  and logs the exception. A restart starts the count again, so a lasting exception is tried at most three times per
  process run.
- A failure in one company does not stop the others (as in `ScheduleRunner`).
- **Surfaced** in three places: the System modules page (the pack's status and the notice), the home page's
  *Waiting for you* card (section 7), and the activity log (the refusal record is an audited command of the system).

### 7. The read, the notice and the page

**Kernel records** (`NewDay.Kernel.Abstractions`, ruling M3):

```csharp
public sealed record AppliedCountryPack(string Code, int Version)
{
    /// The open or last automatic update, or null.
    public AppliedPackAutoUpdate? Auto { get; init; }
    /// How many steps of the installed version are missing and would wait for a person now; null when the pack is
    /// not installed or is applied at or above the installed version.
    public int? HeldNow { get; init; }
}
public sealed record AppliedPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackAddition> Added,
    IReadOnlyList<string> Held, IReadOnlyList<PackReason> Refused, bool Acknowledged);
public sealed record PackAddition(string Command, int Count);
public sealed record PackReason(string Code, string? Field, string? Rule, string? StepKey);
```

`CompanyCountryPackReader` (finance) maps `PackAutoUpdate`, `PackStepCount` and `PackRefusalReason` onto these. It
fills `HeldNow` by running `SetupPackPlanner.Plan` for the installed pack over a read context of the read scope (pure
reads of the company's current state).

**System overview** (`NewDay.Kernel`):

```csharp
public sealed record SystemCompanyPack(string Code, string Name, string? Module, bool ForCountry,
    int? AppliedVersion, int? LatestVersion, bool UpdateAvailable,
    SystemPackStatus Status, SystemPackAutoUpdate? AutoUpdate);
public enum SystemPackStatus { UpToDate, NotApplied, UpdateAvailable, NeedsConfirmation, UpdateRefused }
public sealed record SystemPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<SystemPackAddition> Added,
    int HeldCount, IReadOnlyList<PackReason> Refused, bool Acknowledged);
public sealed record SystemPackAddition(string Command, IReadOnlyDictionary<string, string> Label, int Count);
```

`Status` is computed from the planner's answer (`HeldNow`), not only from the stored `Held` (ruling minor 1). The
first rule that applies wins:

1. `NotApplied` when applied is null.
2. `UpToDate` when latest is null, or applied ≥ latest.
3. `UpdateRefused` when `Auto` is a refusal of the latest version.
4. When `Auto.Version` = latest: `NeedsConfirmation` if `HeldNow` > 0, otherwise `UpToDate` (what waited became moot).
5. Otherwise `UpdateAvailable` (the worker has not run yet).

The other fields:
- `UpdateAvailable` is false for `UpToDate` and true for every other status. This amends SM's rule "applied <
  latest" for the one case where nothing is left to apply.
- `AutoUpdate` is null when `Auto` is null. Its `HeldCount` is `HeldNow`. Its labels come from the catalogue's command
  labels (en and et; the contract name when there is none).
- `SystemOverview.Build` stays pure and time-free, so the notice carries no date; the activity log has the time.

**The page** (`SystemModulesPage`):
- **Status column:** *Up to date* / *Ajakohane*, *Not applied* / *Rakendamata*, *Update available* / *Uuendus
  saadaval*, **Needs confirmation** / **Vajab kinnitamist**, **Automatic update refused** / **Automaatne uuendus tagasi
  lükatud**.
- ***Update pack*** is offered as today (`updateAvailable` and `permitted('countrypack.apply')`). On a *Needs
  confirmation* or refused row it is the button, and its preview lists only what is still missing.
- **The notice:** under the packs table, for each pack whose `AutoUpdate` is not acknowledged, a notice
  (`role="status"`):

  | Case | en | et |
  | --- | --- | --- |
  | Added, nothing waits | *Pack {code} was updated automatically from version {from} to {version}. Added: {label} × {count}, ….* | *Pakett {code} uuendati automaatselt versioonilt {from} versioonile {version}. Lisati: {label} × {count}, ….* |
  | Added, some wait | the line above, then *{n} changes to existing data need your confirmation. Update pack shows them before anything changes.* | the line above, then *{n} muudatust olemasolevates andmetes vajavad sinu kinnitust. Uuenda paketti näitab need enne, kui midagi muutub.* |
  | Refused | *The automatic update of pack {code} to version {version} was refused: {codes}. Nothing was changed. Update pack shows what it needs.* | *Paketi {code} automaatne uuendamine versioonile {version} lükati tagasi: {codes}. Midagi ei muudetud. Uuenda paketti näitab, mida see vajab.* |

  - `{n}` is `HeldCount`.
  - `{codes}` are the reasons, localized as the app localizes typed errors (the code when there is no text).
  - The added list counts the pack's own steps. The ledger and payment setups that a run may add are in the activity
    log, not in the notice (ruling minor 8).
- ***Mark as read*** / *Märgi loetuks* is on each notice when `permitted('countrypack.acknowledge-update')` (agents do
  not use the page; the server refuses them anyway). It runs `countrypack.acknowledge-update` with the version, then
  the page reads again.
- ***Activity log*** / *Tegevuslogi* links to the activity log filtered by `actorKind=system` and
  `command=countrypack.apply-additions`.

**Home.** `KeyFigures.Work` gains the item **`pack-updates`**: *Country pack updates* / *Riigipaketi uuendused*.
- **Position and visibility:** after `e-invoices`; listed only when the caller is permitted `countrypack.apply`
  (`permits("countrypack.apply")`; null permits everything, as in HK18). Like the other items, it is listed with count
  0.
- **Count:** the company's packs whose `Auto` is not acknowledged, or whose status is `NeedsConfirmation` or
  `UpdateRefused`. A pack that was **never applied** (applied null, as EU is for the example company of section 8)
  is **not counted** (ruling M5); the System modules row's *Not applied* with *Apply pack* is enough.
- **Link:** the System modules page, through a new link kind **`page`** (target `system-modules`; web address
  `APP_PAGES[target]`).

**Who gets the notice:** every person permitted `countrypack.apply`, i.e. holding `setup.admin` in the company. The
notice is company-wide: one admin marking it read clears it for all (decision 5).

### 8. Existing companies (migration)

There is no data to migrate. On the first start of the release, the worker runs every applied pack that is behind.

**Example: an existing company (EE 11, latest 17, EU never applied).** EE gets the Auto steps of 12–17:
- the series ST, PO, GR, SO, SH, CA, PRT, SRT, SV, MO, MP;
- the accounts 1510, 2110, 1520, 1530, 4030, 4040, 4050, 4060, 4070, 4400 (those its own chart lacks);
- the PRODUCTS group, with its tax default and the DOMESTIC × PRODUCTS setup;
- the order setups GOODS and PRODUCTS, and the PRODUCTS inventory setup;
- the manufacturing setups and settings.

Each step's guard still decides, exactly as in a manual apply.
- **If 1500 is still as the pack made it:** `account-update:1500:no-direct-posting` and `inventory-setup:GOODS` wait.
  EE shows *Needs confirmation* (2).
- **If the tenant changed 1500:** both steps are moot (`Exists` true), nothing waits, and EE is at 17.
- `inventory-setup-standard:GOODS` is moot in both cases, because GOODS has no setup yet.

**EU (never applied):** not applied automatically, and not counted on the home item (decision 7, ruling M5). The page
keeps *Not applied* with *Apply pack*.

**New companies:** unchanged. Whoever creates a company applies its pack in full (the creation plan or *Apply pack*).
The worker never applies a pack to a company that has none.

### 9. Design rules

- **Country-neutral core.** Everything above lives in finance (`SetupPacks`, the planner, the commands, the worker),
  the kernel (`[AddOnlyPlan]`, `AddOnly`, the add-only errors, the system records), the host and the web. None of it
  names a country, pack code or authority. The pack's code, versions and step keys are data from the localization.
  The EE and EU kinds are declared in `Localization.EE` and `Localization.EU`. The existing architecture test covers
  the new files.
- **Determinism.** These are pure (state in, events or a typed error out):
  - the planner;
  - the handlers;
  - the step reactor, which checks its own result;
  - the projection;
  - `EffectiveVersion`.

  The worker is the edge. It reads the clock only for its interval and for logging, decides nothing a handler
  decides, and derives every id from data. `SystemOverview.Build` stays time-free.
- **Simulation.** `countrypack.apply-additions` simulates like any command, in-process (it is internal, so not on
  REST), and simulate equals commit for it (AP-P2). The add-only checks run in simulate too. A person sees what an
  automatic run did in the activity log and the notice. What waits is simulated by *Update pack*, the same
  `countrypack.apply` path as today.
- **Corrections.** A pack step is a setup command with its own corrections (rename, block, update). The automatic run
  adds no new kind of change.

### 10. The pack history fixture (test only; ruling M4)

`EstonianPackHistory` (`tests/NewDay.Localization.EE.Tests/PackHistory/EstonianPackHistory.cs`; the host tests link
the file) rebuilds the content of EE versions 1–16 from the current pack, **with no product change**. `At(v)` returns
a `SetupPack` with code EE and version v, built from three parts:

- **The keys each version introduced**, read from `EstonianSetup.Version`'s doc comment, as a table
  `IntroducedIn(key) → v`:
  - v3: product groups SERVICES, GOODS;
  - v4: vendor groups DOMESTIC, EU, FOREIGN; series PI, PC;
  - v5: series SQ;
  - v6: series PR, PM;
  - v7: the tax defaults of SERVICES and GOODS, the EU and non-EU treatment mappings, category OUTSIDE-SCOPE;
  - v8: accounts 3520, 4520; series GJ, RV;
  - v9: account 1350;
  - v10: series C, V;
  - v11: series BP;
  - v12: `account-update:1500:no-direct-posting`, `inventory-setup:GOODS`, series ST;
  - v13: accounts 2110, 1510, `order-setup:GOODS`, series PO, GR;
  - v14: series SO, SH;
  - v15: series CA;
  - v16: series PRT, SRT;
  - v17: everything the manufacturing spec's *Localization* lists for version 17.

  Every other key is in v1. A key is in `At(v)` when `IntroducedIn(key) ≤ v`.
- **The known content differences**, also from the comment:
  - before v2, tax category names repeat the rate;
  - before v12, `account:1500` is created with direct posting (as `OlderEstonianPack` does);
  - in v12–16, `inventory-setup:GOODS` names no PPV and no revaluation account.
- **Everything else** is the current content. These are not modelled, and the fixture's summary says so:
  - rate rows not named in the comment;
  - descriptions;
  - the payment and ledger setups, which the current providers give for every version (the reactors are current).

  *Erratum (#194, ruling on #505): the ledger setup did not exist before v8, the version that brought its accounts
  3520 and 4520. The fixture gives no ledger setup for versions before 8; the payment setup stays as above.*

`OlderEstonianPack` becomes a use of `At(11)`. AP-P1, AP-P3, AP50 and AP53 run over this fixture; "every version"
means every version it defines.

## Decisions (orchestrator)

Each decision gives what the spec does and the ruling of 4 Dec 2026, made on the `code-reviewer` review of d7d60bc.

1. **How a step declares itself.** A required `PackStepKind` on every `SetupStep` (`Additive`, `Modifying`,
   `Delegating`), set by the builder method, plus `Requires` and `Completes`. Three things check it: AP-P1 over the
   history fixture, the architecture test AP7, and the kernel's add-only plan at run time. *Rejected:* inferring the
   kind by simulating, because a step would change kind from company to company. **Ruled: as specified.**
2. **Versions.** `Version` stays "applied in full". `Auto` records the open automatic updates, merged until read.
   `Version` moves only when nothing waits. The status comes from the planner now (`HeldNow`), so held steps that
   became moot read *Up to date*. `EffectiveVersion` serves readers that need the newer version (INV19a). **Ruled: as
   specified (minor 1: status from the planner).**
3. **Trigger.** A finance background worker, at startup and hourly. It never runs inside a person's command or
   request. Villem's "when a company opens" is covered in practice, because the worker normally runs within a minute
   of startup. That is not guaranteed if the database is slow to start; the next ticks then catch up. **Ruled: worker
   only.**
4. **Schedules.** `Delegating`: they wait for a person, who becomes the schedule's principal. A schedule created by
   the system could never run. *Alternative:* a system principal for schedules, which is a security choice. **Ruled:
   Delegating.**
5. **Notice.** On the System modules page and as the `pack-updates` home item, for persons permitted
   `countrypack.apply`. It is read once per company with `countrypack.acknowledge-update`, which refuses non-person
   actors (minor 14). Unread runs are merged: the earliest `FromVersion` and the summed `Added` (minor 9). **Ruled: as
   specified.**
6. **New tax rate rows are Modifying.** A new rate changes the VAT on later documents, so a person confirms it.
   **Ruled: Modifying.**
7. **Packs never applied (EU in section 8).** Not applied automatically and **not counted** on the home item.
   The page row's *Not applied* with *Apply pack* is enough. **Ruled (M5): as specified.**
8. **Failure policy.** A typed refusal is recorded once, and that version is not tried again. An exception gets three
   tries per process run; a failure of the moment is none *(#1061)*. A refusal that arrives after a person applied is refused `countrypack.already-applied` and
   treated as done (M6). **Ruled: as specified.**
9. **The kernel's add-only plan.** `[AddOnlyPlan]` on `countrypack.apply-additions`. The kernel refuses that command
   outside the first step of an `AddOnly` plan, and refuses an `AddOnly` plan that starts with anything else. Only the
   first command's own streams are exempt. The handler refuses non-system actors. **Ruled (M2): as specified.**
10. **The system actor.** `country-packs`, kind `System`, no `OnBehalfOf`, a vouched `country-pack` source and a
    generated reason. **Ruled: as specified.**
11. **Step ids per path.** The automatic path uses its own derived ids (`setup-pack-step-auto`). Race safety comes from
    the stream-version reads, not from shared ids. **Ruled (M1): as specified.**
12. **Types across projects.** The kernel-side records (`AppliedPackAutoUpdate`, `PackAddition`, `PackReason`) are in
    Kernel.Abstractions, and the finance reader maps onto them. **Ruled (M3): as specified.**
13. **The history fixture.** A test-only `EstonianPackHistory`, with no product change. The properties are narrowed to
    the versions it defines. **Ruled (M4): as specified.**
14. **Opting out.** No per-company opt-out now (*Not covered*). **Ruled (minor 13).**

## Scenarios

**The toy pack XL** (country XL, module `toy.localization.xl`) in tests:
- **v1:** `account:1000` (A), `series:INV` (A), `category:STD` (A, without the 2025-07-01 row).
- **v2 adds:**
  - `account:2000` (A);
  - `account-update:1000:no-direct` (M, guarded: runs only while 1000 allows direct posting and keeps the pack's name);
  - `setup:X` (A, `Requires` `account-update:1000:no-direct`; creates a toy setup naming 1000);
  - `group:G` (A);
  - `group-default:G` (A, `Completes` `group:G`; `Exists` = G has a default);
  - `rate:STD:2025-07-01` (M; built with `TaxRate`, so `Exists` = STD exists and has a row from that date);
  - `schedule:R` (Delegating).

"A" is Additive, "M" Modifying.

**Company C1** applied XL v1, so it has STD without the 2025-07-01 row. Installed: v2. The worker is driven through
`PackUpdateRunner.RunAsync` with a fake clock.

**"The same final state"** (AP-P3, AP31, AP53) compares the record and stream states of every stream a pack step or
follow-up writes. It excludes three things:
- `AppliedSetupPackState.Auto`;
- the order of rows inside projection records (for example the inventory account-uses row lists accounts in the order
  they were first named);
- the audit records.

### 1. Declarations (no Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP1 | `new SetupStep("k", (PackStepKind)0, …)`; a `Requires` naming a missing key; a step requiring itself; `a` requires `b` requires `a`; `Completes` on a Modifying step; `Completes` naming a missing key | `new SetupPack(…)` | `ArgumentException` naming the pack and the culprit key, for each |
| AP2 | `SetupPackBuilder` | Build a pack with each method | The kinds of the table in §1; `ProductGroupTaxDefault("P", …)` has `Completes = product-posting-group:P`; the rate rows of `TaxCategory` and `TaxRate` are Modifying; the category step Additive |
| AP3 | A `Gated` step with kind, `Requires`, `Completes` | Gate it | Kind, `Requires`, `Completes` unchanged; only `Exists` is wrapped |
| AP4 | The shipped EE pack | Read its steps | The EE table of §1: `account-update:1500:no-direct-posting` Modifying; `inventory-setup:GOODS` Additive requiring it; `inventory-setup-standard:GOODS` Modifying; the other explicit setup steps Additive |
| AP5 | The shipped EU pack | Read | `schedule:ecb-rates` is Delegating |
| AP6 | The shipped modules | Generate the contracts | `countrypack.apply-additions` and `countrypack.record-additions-refusal` are internal (not in UI metadata, MCP tools or OpenAPI); `countrypack.acknowledge-update` is public with scope `setup.admin`; the three new events `countrypack.additions-applied`, `countrypack.additions-refused` and `countrypack.update-acknowledged` are in the catalogue with en and et labels |
| AP7 | The shipped packs | Architecture test | Every step has a defined kind; every `account.update` and `tax.set-rate` step is Modifying; every `schedule.create` step is Delegating; no step is Additive with a `Completes` naming a step that is not Additive |
| AP8 | The shipped modules | Architecture test | The sync reactors of `countrypack.applied` and `countrypack.additions-applied` are the step reactor and exactly `SetupPacks.AdditiveFollowUps` (`LedgerPackSetup`, `PaymentPackSetup`) |
| AP9 | — | `AutoStepCommandId` and `StepCommandId` for the same tenant, company, pack, version and key | Different UUIDs, both version 8; each differs by tenant, company, pack, version and key (K3's property, extended) |

### 2. The planner (no Docker; pure)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP10 | C1, 1000 as the pack made it | `Plan(XL v2)` | Auto: `account:2000`, `group:G`, `group-default:G`. Held: `account-update:1000:no-direct`, `setup:X` (requires a held step), `rate:STD:2025-07-01`, `schedule:R`. In pack order |
| AP11 | C1, the tenant renamed 1000 | `Plan` | `account-update:1000:no-direct` is not in the plan (Exists true); `setup:X` is Auto when its own guard lets it run, absent otherwise; never Held |
| AP12 | C1 that created group G by hand without a default | `Plan` | `group:G` absent; `group-default:G` Held (it would change an existing group) |
| AP13 | C1 already at v2 | `Plan` | Empty |
| AP14 | Any toy pack and company state | `Plan` twice | Identical (property) |

### 3. Commands, state and the add-only plan (no Docker; in-memory kernel)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP20 | C1 (AP10) | `SetupPacks.UpdateActor` executes `countrypack.apply-additions` XL as the first step of an `AddOnly` plan | Commits: `countrypack.additions-applied` (XL, 2, XL, from 1, added `account.create` × 1, `toy.create-group` × 1, `toy.set-group-default` × 1, held `account-update:1000:no-direct`, `setup:X`, `rate:STD:2025-07-01`, `schedule:R`); then exactly the three Auto steps with ids `AutoStepCommandId(tenant, C1, XL, 2, key)`. State: `Version` 1, `Auto` (1 → 2, held 4, not acknowledged). No journal entry, no number drawn |
| AP21 | C1 with 1000 renamed, STD already holding the 2025-07-01 row, the toy module without schedules | apply-additions | `Held` empty: `countrypack.additions-applied` with no held keys; `Version` 2 |
| AP22 | AP20 committed | apply-additions again (new command id) | `countrypack.additions-already-applied`, rule `additions-version-newer`; nothing written |
| AP23 | C1 at v2; a company with no XL applied; a pack no module supplies; a company of country XQ | apply-additions | `countrypack.already-applied`; `countrypack.not-applied` (field `packCode`, rule `pack-applied`); `countrypack.not-installed`; `countrypack.country-mismatch` |
| AP24 | A toy pack whose Auto steps exceed `SetupPacks.MaxSteps`, but whose Held steps would not count | apply-additions | `countrypack.too-large`, counted over the Auto steps only |
| AP25 | A toy pack that declares a step Additive whose command updates an existing record | apply-additions, `AddOnly` | Refused `kernel.add-only-violation`, field the step's command, rule `add-only`, arg `stream`; nothing written |
| AP26 | A toy Additive step whose command posts a journal entry; one that draws a number; one whose follow-up writes to the pack stream | apply-additions, `AddOnly` | All three `kernel.add-only-violation` (only the first command's own decision is exempt) |
| AP27 | AP25's plan | Simulate | The same refusal; nothing written |
| AP28 | The shipped contracts; `POST /plans` with `"addOnly": true` | Generate; send | `PlanRequest` has no `addOnly` member; the request is handled as the gateway handles any unknown member today, and the plan the kernel gets has `AddOnly` false (never on the wire) |
| AP29 | AP20 committed | A person (setup.admin) simulates `countrypack.apply` XL | Succeeds: `countrypack.applied` (2), then only the held steps (`account-update:1000:no-direct`, `setup:X`, `rate:STD:2025-07-01`, `schedule:R`), with `StepCommandId` ids; the Auto steps are not repeated |
| AP30 | AP29 | Execute it | `Version` 2; `Auto.Held` empty; `Auto` still unacknowledged (the notice stays until read); the schedule's principal is the person |
| AP31 | Any toy company state, XL v1 applied | Run additions then a full apply; separately, a full apply only | The same final state (property AP-P3) |
| AP32 | AP20 | `countrypack.acknowledge-update` XL 2 by an admin (person); with version 1; by the accountant (no setup.admin); by an agent of the admin and by a system actor | `countrypack.update-acknowledged`, `Auto.Acknowledged` true; `countrypack.no-update-to-acknowledge` (field `version`, rule `update-matches`); 403 `auth.missing-scope`; `countrypack.person-only` (rule `person-actor`) for both |
| AP33 | `countrypack.record-additions-refusal` XL 2 with reasons; the same after AP20 committed; the same after a person applied XL 2 | Execute as `UpdateActor` | `countrypack.additions-refused`, `Auto` = refusal of 2 with the reasons; then `countrypack.additions-already-applied`; then `countrypack.already-applied` (nothing written, no stale notice) |
| AP34 | `countrypack.apply-additions`, `countrypack.record-additions-refusal` | A person on REST and MCP | 403 `auth.internal-command` |
| AP35 | C1 | A system actor runs `countrypack.apply-additions` in a plan without `AddOnly`; as the second step of an `AddOnly` plan | Both refused `kernel.add-only-plan-required` (rule `add-only-plan`) before any step runs; nothing written |
| AP36 | C1 | An `AddOnly` plan whose first step is `account.create` (system actor) | Refused `kernel.add-only-plan-invalid` (field `steps[0]`, rule `add-only-first-step`); nothing runs |
| AP37 | C1 | A person's actor (in-process) runs `countrypack.apply-additions` as the first step of an `AddOnly` plan | `countrypack.system-only` (rule `system-actor`) |
| AP38 | AP20 committed, then the tenant clears G's default (`posting.update-product-group`-style toy command with an explicit null) | A person applies XL (`countrypack.apply`) | Commits: `group-default:G` runs again under `StepCommandId(…, 2, group-default:G)`, not the worker's id, together with the held steps; `Version` 2 (review M1: a shared id made every try fail) |
| AP39 | AP20, then toy XL v3 (adds `account:3000`) installed and its additions run without an acknowledgement in between | Read the state | `Auto` from 1 to 3; `Added` `account.create` × 2, `toy.create-group` × 1, `toy.set-group-default` × 1 (merged); held as v3's planner gives |

### 4. The worker (no Docker for logic, Docker for AP45–AP46)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP40 | Tenant with C1 (XL 1), C2 (XL 2), C3 (no pack) | `RunAsync` | One plan, for C1: actor `country-packs` (System), no on-behalf-of, reason `Country pack XL 1 → 2: automatic additions.`, one vouched source `country-pack:XL@2`, plan and command ids derived from tenant, C1, XL, 2, `AddOnly` true. C2 and C3 untouched |
| AP41 | AP40 | `RunAsync` again; a second runner at the same time | No new commit: `Duplicate` or `countrypack.additions-already-applied`, treated as done; no refusal recorded |
| AP42 | A company whose toy step `account:2000` is refused (`toy.blocked`) | `RunAsync`; then again | First: nothing of the additions committed; `countrypack.additions-refused` with reason `toy.blocked`, step key `account:2000` (matched by its `AutoStepCommandId`), actor `country-packs`. Second: no plan submitted for that version |
| AP43 | A runner whose kernel throws for C1 | `RunAsync` three times | Nothing written twice; after the third, `countrypack.additions-refused` with one reason `countrypack.additions-failed` (no message). Another company in the same tenant is updated on the first tick |
| AP43a | A runner whose kernel fails for C1 with a time limit, a conflict or a full lock table *(#1061)*; or with two bugs, a time limit and a bug | `RunAsync` four times; then the kernel works | No refusal; another company is updated on the first tick; then C1 is. Or `countrypack.additions-failed` at the third bug |
| AP44 | AP42, then XL v3 installed | `RunAsync` | The v3 additions run (new ids) |
| AP45 | Two hosts on one PostgreSQL database (Testcontainers), C1 at XL 1 | Both workers start | One commit of the additions; the other host records no refusal; the activity log has one `countrypack.apply-additions` row and one per step |
| AP46 | A person applies XL to C1 while the worker runs (forced interleaving) | Both commit or retry | The same final state as a full apply of v2. Either the worker gets `countrypack.already-applied` (done), or the person's apply runs only what is still missing. Every step command id is committed at most once |
| AP47 | Every period of C1 closed | `RunAsync` | The additions commit (no step posts) |
| AP48 | `CountryPacks:CheckInterval` 0 | Start the host | The worker does nothing, not even the startup run |
| AP49 | Packs `XR` (no dependencies) and `XL` depending on `XR`, both applied and behind | `RunAsync` | XR's plan before XL's |
| AP49a | The worker's refusal plan for C1 v2 is prepared; a person applies XL 2 before it commits | The refusal is submitted | Refused `countrypack.already-applied`; the worker treats it as done; no refused notice |

### 5. The shipped packs (Docker; the shipped distribution)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP50 | **The example company of section 8.** An EE company that applied `EstonianPackHistory.At(11)`, 1500 as that version made it, EU not applied, every module installed | The worker runs | One commit: `countrypack.additions-applied` EE 17 from 11, held exactly `account-update:1500:no-direct-posting` and `inventory-setup:GOODS`; the accounts, series and setups of §8 exist; 1500 still allows direct posting; no GOODS inventory setup; no EU pack, no `ecb-rates` schedule; `Version` 11. `GET /system/modules`: EE status `needs-confirmation`, `autoUpdate` 11 → 17, `heldCount` 2; EU status `not-applied` |
| AP51 | AP50 | An admin simulates *Update pack* (`countrypack.apply` EE) | The preview has `countrypack.applied` 17, the account update of 1500 and the GOODS inventory setup only. Execute: EE 17 / 17, *Up to date* |
| AP52 | As AP50, but the tenant renamed 1500 | The worker runs | Nothing of v12 held; EE 17; no GOODS setup (the guard skips it); the inventory setup page warns `inventory.setup-not-applied` (INV19a). Since EE v18: v18's two modifying steps that are not moot stay held, so EE stays at 11 with status `needs-confirmation`, `EffectiveVersion` 11 and no INV19a warning yet (manufacturing erratum E16) |
| AP53 | EE companies at each version of `EstonianPackHistory` (1–16), with and without the inventory, orders and manufacturing modules | The worker runs | Each commits with no `kernel.add-only-violation` (AP-P1 on the shipped pack); then a full apply gives the same final state as a full apply alone (AP-P3) |
| AP54 | The demo company seeded at 17 | The worker runs | Nothing submitted |
| AP55 | A DE company (no pack) and an EE company created without its pack (SM30) | The worker runs | Nothing submitted for either |
| AP56 | AP50, then the tenant renames 1500 (the held update becomes moot) | `GET /system/modules`; the worker runs | EE status `needs-confirmation`, `updateAvailable` true, `heldCount` 2, `appliedVersion` 11; the worker submits nothing; `EffectiveVersion` is 11, so the inventory setup page does not warn `inventory.setup-not-applied` yet. (Since EE v18, which brings modifying steps: its two that are not moot stay held, and with steps held the stored held count decides the status; manufacturing erratum E16.) |

The rows above were written when EE 17 was current; since EE v18 (manufacturing M2) the tests read "17" where it means
the current pack as 18, and a company below 18 also holds v18's modifying steps (manufacturing erratum E16).

### 6. The read and the web (vitest; Playwright on the mock)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AP60 | Toy catalog, XL applied 1 with: `Auto` (1 → 2, added, 4 held) and `HeldNow` 4; the same acknowledged; a refusal of 2; no `Auto`; `Auto` at 2 with `HeldNow` 0; then applied 2 | `SystemOverview.Build` | Status `needs-confirmation`; `needs-confirmation` with `acknowledged` true; `update-refused` with the reasons; `update-available`; `up-to-date` with `updateAvailable` false; `up-to-date`. `autoUpdate.added` labels from the catalogue (en, et). Deterministic: no time in the answer (SM18 still holds) |
| AP61 | The shipped modules | Generate | `SystemCompanyPack` has `status` enum `up-to-date, not-applied, update-available, needs-confirmation, update-refused` and `autoUpdate`; `KeyFigureLink.kind` enum gains `page` |
| AP62 | AP60's needs-confirmation answer, English, admin | Open `/setup/system` | EE row *Needs confirmation* with *Update pack*; the notice *Pack XL was updated automatically from version 1 to 2. Added: Create account × 1, …* and *4 changes to existing data need your confirmation. Update pack shows them before anything changes.*; *Mark as read*; *Activity log* links to the filtered log |
| AP63 | The refused answer | Open | *Automatic update refused*; the notice names the localized reasons and *Nothing was changed.* |
| AP64 | AP62 | *Mark as read* | `execute('countrypack.acknowledge-update', {commandId, packCode: 'XL', version: 2})` once; the page reads again; the notice is gone; the status stays *Needs confirmation* |
| AP65 | AP62 as the accountant (no setup.admin) | Open | The status shows; no *Update pack*, no *Mark as read* |
| AP66 | AP62, Estonian | Open | *Vajab kinnitamist*, *Pakett XL uuendati automaatselt versioonilt 1 versioonile 2.*, *Märgi loetuks*; refused: *Automaatne uuendus tagasi lükatud* |
| AP67 | The home answer with `pack-updates` 1 for the admin; the accountant's answer | Open `/` | Admin: *Country pack updates* / *Riigipaketi uuendused* 1, linking to `/setup/system`. Accountant: no such item |
| AP68 | Mock (Playwright): admin@dev with EE `needs-confirmation` (11 → 17) | Home → *Country pack updates* → *Update pack* → *Apply* → *Mark as read* | The preview lists the two held steps; after *Apply* EE is *Up to date*; after *Mark as read* the notice and the home item are gone |
| AP69 | AP50's company (EE needs confirmation, EU never applied), admin; then after AP51 and *Mark as read* | Key figures `Work` | `pack-updates` 1 (EE only; EU not counted); then 0, although EU is still *Not applied* |

## Invariants touched (property-tested)

- **AP-P1, the classification is honest:** no automatic run of a shipped pack, from any version of the history fixture
  and any module combination, hits `kernel.add-only-violation`, posts or draws a number.
- **AP-P2, simulate equals commit:** `countrypack.apply-additions` simulated and executed give the same events and
  steps; the simulation writes nothing.
- **AP-P3, confluence:** additions then a full apply give the same final state (as defined under *Scenarios*) as a full
  apply alone, for every version of the history fixture and for the toy pack.
- **Idempotency:** the worker's ids depend on tenant, company, pack and version only. Any number of runs, servers and
  retries commit one automatic run per version (AP41, AP45). Each step command id is committed at most once (AP38,
  AP46).
- **Replay equals state:** `AppliedSetupPackState.Auto` rebuilds from the four events.
- **No postings into closed periods:** unchanged; pack steps post nothing (AP26, AP47).

## Changes to other specs

- **`system-modules.md`:**
  - §1: `AppliedCountryPack` gains `Auto` and `HeldNow`.
  - §2: `SystemCompanyPack` gains `Status` and `AutoUpdate`. `UpdateAvailable` follows §7 here: it is false when the
    automatic update left nothing to confirm.
  - §5: the status texts and the notice of §7 here.
  - SM36–SM38 stay true (their fixtures have no `autoUpdate`). SM42 gains *Vajab kinnitamist*.
- **`kernel-ids-audit.md` K3 and its property:** add the kind `setup-pack-step-auto` (`AutoStepCommandId`), distinct
  from `setup-pack-step`.
- **`slice-4/internal-commands.md` IC1:** the internal list gains `countrypack.apply-additions` and
  `countrypack.record-additions-refusal`.
- **`provenance-and-activity-log.md` PV2:** the server-vouched kinds gain `country-pack`.
- **`home-key-figures.md`:**
  - the *Work waiting* table gains `pack-updates` (§7), and `KeyFigureLinkKind` gains `Page`;
  - HK18 (`permits` null, which permits everything) gains `pack-updates` 0 as its last item, when finance is in
    HK-data's catalog;
  - HK40's `permits` refuses only `reporting.read`, so its `Work` stays HK18's;
  - HK41's `permits` refuses everything, so its `Work` lacks `pack-updates`.
- **`inventory.md`, *The pack upgrade of 1500* and INV19a:**
  - On an existing company the upgrade may now run in two parts: the automatic additions, then a person's *Update
    pack* for the 1500 update and the GOODS setup.
  - The EE `InventorySetupProvider` reads `SetupPacks.EffectiveVersion` instead of `AppliedSetupPackState.Version`.
  - So INV19a's warning shows once the 1500 update is moot (AP52, AP56). While the update waits for confirmation it
    does not show; the page then says *Needs confirmation*.
- **`manufacturing.md`, *Localization*:** the v17 steps reach existing companies automatically, except
  `inventory-setup-standard:GOODS`, which is Modifying and waits for a person.
- **`SetupPacks.cs` summary of `ApplyCountryPack`:** "Applying a newer version of a pack therefore adds only what the
  new version brings" stays true. Add: "The additive part of a newer version is applied automatically by the system
  (docs/specs/auto-pack-updates.md); this command applies what waits for a person."

## Design doc change

The design doc (*New Day ERP — Architecture*, first tab) has two rows to change. Proposed wording:

1. Localization table, row **Setup data**, core column. Replace *Country packs applied as one reviewed plan* with:

   > Country packs: a new company gets its pack in full, as one reviewed plan. A newer pack version is applied to an
   > existing company in two parts. The steps that only create what the company lacks run automatically as the
   > system, audited, with a notice to the company's admins. The steps that change existing data wait as *Needs
   > confirmation* until a person applies them after the simulation. Every step declares which kind it is, and the
   > kernel refuses an automatic step that would change existing data, post or draw a number.

2. Feature table, row **Setup and country packages**. Replace *A setup wizard plus an Estonian package (chart of
   accounts, VAT setup, posting groups, document templates) applied as one reviewed plan* with:

   > A setup wizard plus an Estonian package (chart of accounts, VAT setup, posting groups, document templates)
   > applied as one reviewed plan at creation; later versions add what is missing automatically, and changes to
   > existing data wait for a person (Villem, 4 Dec 2026, #505)

## Increments and test notes

- **P1 (one PR):** §1–§6, §10 and the shipped declarations (AP1–AP49a, AP53–AP55, the properties). The worker lands
  switched on.
- **P2 (one PR):** the read, `EffectiveVersion` in the EE inventory provider, the page, the home item and the mock
  (AP50–AP52, AP56, AP60–AP69).
- **Test files (suggested):**
  - `tests/NewDay.Modules.Finance.Tests/SetupPacks/PackStepKindTests.cs` (AP1–AP3, AP9);
  - `.../SetupPackPlannerTests.cs` (AP10–AP14);
  - `.../ApplyAdditionsTests.cs` (AP20–AP39);
  - `.../PackUpdateRunnerTests.cs` (AP40–AP44, AP47–AP49a);
  - `tests/NewDay.Kernel.Tests/AddOnlyPlanTests.cs` (AP25–AP28, AP35, AP36);
  - `tests/NewDay.Architecture.Tests/PackStepKindArchitectureTests.cs` (AP4, AP5, AP7, AP8);
  - `tests/NewDay.Localization.EE.Tests/PackHistory/EstonianPackHistory.cs` (§10), with its own check that `At(16)`
    plus v17's keys equals the current key set;
  - `tests/NewDay.Host.Tests/PackUpdateHostTests.cs` (AP45, AP46, AP50–AP56);
  - the system and home page tests (web).

## Not covered

- **A per-company opt-out**, such as "ask before automatic pack updates" (ruling minor 13). The policy engine applies
  no rule to the system, so today the only switch is the deployment-wide `CountryPacks:CheckInterval`. This is a
  possible later company setting, for Villem to decide.
- A generic per-person notice feature (decision 5).
- A system principal that schedules can run as (decision 4).
- Applying packs to companies that never had them, including regional packs for other countries (system-modules open
  question 4).
- Reversing an automatic run as one action. Each added record is corrected as any setup record is.
- Counting the ledger and payment follow-ups in the notice. They are in the activity log.
