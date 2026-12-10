# Proposed public signatures for #505 (automatic additive country pack updates)

The tests in this branch compile against these declarations. They follow `docs/specs/auto-pack-updates.md`
(sections 1–7 and the table "Types and their projects"). Names the spec leaves open are marked *(test-author's
choice)*; see `SCENARIOS.md`, Choices.

The stubs that make the tests compile are **not committed**: only test paths are. They are in
`stubs.patch` next to this file. From the repository root, `git apply tests/NewDay.Modules.Finance.Tests/AutoPackUpdates/stubs.patch`
adds them. Every stub body throws `NotImplementedException("#505")` or returns a placeholder. Replace them; do not
keep the file `src/NewDay.Modules.Finance/AutoPackUpdatesStubs.cs` as it is.

## NewDay.Kernel.Abstractions

```csharp
// IKernel.cs: CommandPlan
public bool AddOnly { get; init; }                       // not in PlanRequest, not in the fingerprint

// AddOnlyPlanAttribute.cs (namespace NewDay.Kernel)
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AddOnlyPlanAttribute : Attribute;

// TypedError.cs: KernelErrorCodes
public const string AddOnlyViolation    = "kernel.add-only-violation";      // field: the step's command name; Args["stream"]
public const string AddOnlyPlanRequired = "kernel.add-only-plan-required";  // field steps[i], rule add-only-plan
public const string AddOnlyPlanInvalid  = "kernel.add-only-plan-invalid";   // field steps[0], rule add-only-first-step

// SystemDeclarations.cs
public sealed record AppliedCountryPack(string Code, int Version)
{
    public AppliedPackAutoUpdate? Auto { get; init; }
    public int? HeldNow { get; init; }                   // the planner's held count for the installed version; null at it
}
public sealed record AppliedPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackAddition> Added,
    IReadOnlyList<string> Held, IReadOnlyList<PackReason> Refused, bool Acknowledged);
public sealed record PackAddition(string Command, int Count);
public sealed record PackReason(string Code, string? Field, string? Rule, string? StepKey);
```

## NewDay.Kernel

```csharp
// SystemOverview.cs
public sealed record SystemCompanyPack(string Code, string Name, string? Module, bool ForCountry,
    int? AppliedVersion, int? LatestVersion, bool UpdateAvailable,
    SystemPackStatus Status, SystemPackAutoUpdate? AutoUpdate);
public enum SystemPackStatus { UpToDate, NotApplied, UpdateAvailable, NeedsConfirmation, UpdateRefused }
public sealed record SystemPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<SystemPackAddition> Added,
    int HeldCount, IReadOnlyList<PackReason> Refused, bool Acknowledged);
public sealed record SystemPackAddition(string Command, IReadOnlyDictionary<string, string> Label, int Count);
```

## NewDay.Modules.Finance

The project gains a `ProjectReference` to `NewDay.Kernel` (the runner takes a `ModuleCatalog`).

```csharp
public enum PackStepKind { Additive = 1, Modifying = 2, Delegating = 3 }   // no zero member

public sealed record SetupStep(string Key, PackStepKind Kind, Func<Guid, Command> Create,
    Func<CompanyId, IReadContext, bool> Exists)
{
    public IReadOnlyList<string> Requires { get; init; } = [];
    public string? Completes { get; init; }
}

public sealed record AppliedSetupPackState(string PackCode, int Version)
{
    public PackAutoUpdate? Auto { get; init; }
}

/// A missing step of the pack, Auto (the system may apply it) or Held (it waits for a person).   (test-author's choice)
public sealed record PlannedSetupStep(SetupStep Step, bool Auto);

public static class SetupPackPlanner
{
    /// The missing steps in pack order (present steps are left out), each Auto or Held.
    public static IReadOnlyList<PlannedSetupStep> Plan(SetupPack pack, CompanyId company, IReadContext reads);
}

public static partial class SetupPacks
{
    public static Actor UpdateActor { get; }                         // new("country-packs", ActorKind.System)
    public static IReadOnlyList<Type> AdditiveFollowUps { get; }     // LedgerPackSetup, PaymentPackSetup
    public static Guid AutoStepCommandId(TenantId tenant, CompanyId company, string packCode, int version, string stepKey);
    //   = DerivedIds.For(tenant, "setup-pack-step-auto", company:D, packCode, version, stepKey)
    public static int? EffectiveVersion(CompanyId company, string packCode, IReadContext reads);   // null: never applied
}

[ContractName("countrypack.apply-additions"), InternalCommand, AddOnlyPlan]
public sealed record ApplyCountryPackAdditions(Guid CommandId, string PackCode) : Command(CommandId);

[ContractName("countrypack.additions-applied")]
[Label("en", "Country pack additions applied"), Label("et", "Riigipaketi lisandused rakendatud")]
public sealed record CountryPackAdditionsApplied(string PackCode, int Version, string? Country, int FromVersion,
    IReadOnlyList<PackStepCount> Added, IReadOnlyList<string> Held) : Event;

public sealed record PackStepCount(string Command, int Count);

[ContractName("countrypack.record-additions-refusal"), InternalCommand]
public sealed record RecordCountryPackAdditionsRefusal(Guid CommandId, string PackCode, int Version,
    IReadOnlyList<PackRefusalReason> Reasons) : Command(CommandId);

[ContractName("countrypack.additions-refused")]
[Label("en", "Country pack additions refused"), Label("et", "Riigipaketi lisandused tagasi lükatud")]
public sealed record CountryPackAdditionsRefused(string PackCode, int Version, IReadOnlyList<PackRefusalReason> Reasons) : Event;

public sealed record PackRefusalReason(string Code, string? Field, string? Rule, string? StepKey);

[ContractName("countrypack.acknowledge-update")]          // scope setup.admin; person actors only
[Label("en", "Mark pack update as read"), Label("et", "Märgi paketi uuendus loetuks")]
public sealed record AcknowledgeCountryPackUpdate(Guid CommandId, string PackCode, int Version) : Command(CommandId);

[ContractName("countrypack.update-acknowledged")]
[Label("en", "Country pack update marked as read"), Label("et", "Riigipaketi uuendus loetuks märgitud")]
public sealed record CountryPackUpdateAcknowledged(string PackCode, int Version) : Event;

public sealed record PackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackStepCount> Added,
    IReadOnlyList<string> Held, IReadOnlyList<PackRefusalReason> Refused, bool Acknowledged);

/// The per-process failure counter of section 6 (three tries per company, pack and version).   (test-author's choice)
public sealed class PackUpdateFailures { public PackUpdateFailures(); }

public sealed class PackUpdateRunner
{
    public PackUpdateRunner(IKernel kernel, IStateStore states, ModuleCatalog catalog, TimeProvider time, PackUpdateFailures failures);
    public Task RunAsync(TenantId tenant, CancellationToken cancellationToken = default);
}

public static class FinanceServer          // also the IHostedModule edge that registers PackUpdateService
{
    public const string CheckIntervalKey = "CountryPacks:CheckInterval";
    public static readonly TimeSpan DefaultCheckInterval;   // 1 hour; TimeSpan.Zero turns the worker off
}
```

Error codes the tests expect (each a `TypedError` with code, field and rule): `countrypack.system-only` (rule
`system-actor`), `countrypack.person-only` (rule `person-actor`), `countrypack.not-applied`,
`countrypack.additions-already-applied`, `countrypack.already-applied`, `countrypack.no-update-to-acknowledge`
(field `version`, rule `update-matches`), `countrypack.additions-failed` (a refusal reason with no message), and
the existing `countrypack.too-large`, `countrypack.not-installed` and `countrypack.country-mismatch`.

## NewDay.Modules.Reporting

```csharp
public enum KeyFigureLinkKind { List, Record, Report, AgedReport, GlDetail, VatPeriod, Queue, Page }
// work item "pack-updates": labels "Country pack updates" / "Riigipaketi uuendused", link Page "system-modules",
// after "e-invoices", only when permits("countrypack.apply").
```

## Localizations

- `EstonianSetup` and `EuLocalizationModule` pass a kind to every `new SetupStep(...)`. The stub passes `Additive`
  everywhere. The real declarations are the tables of section 1 (AP4, AP5).

## Web (generated)

`web/src/api/generated/openapi.ts` must be regenerated from the contracts. Until then, `tsc` reports these test files
(vitest does not type-check):
- `SystemCompanyPack.status` and `.autoUpdate` are missing in `src/api/system.test.ts`;
- `KeyFigureLink.kind` lacks `'page'` in `src/api/keyFigures.test.ts`.
