# Public surface for #318 (period close at scale; a plan footprint limit)

The test author added these members so the tests of docs/specs/slice-4/period-close.md §6–§9 (decisions 17–22,
PC70–PC96) compile. Names follow the spec where it gives one; where it does not, the name below is the test author's
and the tests use it. Every behaviour is a stub: the members exist, nothing enforces or folds them yet.

The implementer:
- enforces the footprint (decision 17) in `PlanRunner` (both kernels), with `IPlanLimits.MaxPlanFootprint`, and in
  `PostgresKernel` from phase 1, before any hook or advisory lock;
- turns SQLSTATE 53200 at lock time into `kernel.locks-exhausted` (decision 18), not stored as the plan's result;
- implements `IModuleBuilder.SyncProjectionByKeys` (decision 20's state-aware keyed overload, which the erratum keeps) in the module catalog,
  `PlanRunner`'s overlay, `KernelHistory` and `RebuildProjectionsAsync`, and in the in-memory kernel;
- registers decision 19's five projects categories with the row types below and rewrites `WipCloseBlockers` to read
  candidates only;
- has `NewDayHost` read `Kernel:MaxPlanFootprint` into the kernel options and register `IPlanLimits` with it;
- regenerates `contracts/` and `docs/system/reference/` (two new error codes with texts and next steps).

## NewDay.Kernel.Abstractions

| File | Member | State |
| --- | --- | --- |
| `IKernel.cs` | `CommandPlan.DefaultMaxPlanFootprint` (`public const int`, 5,000) | constant |
| `IKernel.cs` | `IPlanLimits.MaxPlanFootprint` (`int`, default interface member returning `CommandPlan.DefaultMaxPlanFootprint`) | member |
| `TypedError.cs` | `KernelErrorCodes.PlanTooLarge = "kernel.plan-too-large"` with `[Text]` and `[NextStep]` in en and et | constant |
| `TypedError.cs` | `KernelErrorCodes.LocksExhausted = "kernel.locks-exhausted"` with `[Text]` and `[NextStep]` in en and et | constant |
| `Modules.cs` | `IModuleBuilder SyncProjectionByKeys<TState>(string category, IReadOnlyCollection<Type> eventTypes, Func<SyncFoldInput, IReadOnlyList<string>> keys, Func<string, TState?, SyncFoldInput, TState?> apply) where TState : class` | stub (default member throws `NotImplementedException`) |

The errors the tests expect:
- `kernel.plan-too-large`: field null, rule `plan-footprint`, no suggestion, args exactly `command` (the refused step's
  contract name) and `limit` (invariant integer text); the refused step's `Reads` and `Events` empty; nothing written.
- `kernel.locks-exhausted`: field null, rule `lock-table-full`, no suggestion, args exactly `command` (the first step's
  contract name) and `locks` (the plan's lock count, which the tests take as the number of distinct names of the
  plan's simulation); not stored, so a retry with the same ids runs again.

### Added after the code review (reviewer M1: decision 18's "as with a conflict")

| File | Member | State |
| --- | --- | --- |
| `IKernel.cs` | `ExecutionResult.IsTransient` (`public bool`, get-only, computed like `Succeeded`) | stub: always `false` |

`IsTransient` is true when the result did not commit and any of its errors (any step) has code `kernel.locks-exhausted`;
false for a commit, a duplicate, a simulation and every other refusal, `kernel.plan-too-large` included (decision 17 is
deterministic). It is the shared predicate for callers that record refusals for good: for a transient result they record
nothing and retry (or throw for their subscriber to redeliver), as for an exception. The stub returns `false` instead of
throwing, because a throwing getter would break the record's `ToString` and JSON serialization of every result.
Tests: `tests/NewDay.Kernel.Tests/TransientResultTests.cs` (the predicate) and the behaviour of the callers:
`tests/NewDay.Kernel.Tests/Scheduling/LocksExhaustedScheduleTests.cs` (ScheduleRunner),
`tests/NewDay.Modules.EInvoicing.Tests/LocksExhaustedAutoSendTests.cs` (auto-send),
`tests/NewDay.Modules.Documents.Inbox.Tests/LocksExhaustedHandOnTests.cs` (inbox hand-on, both workers) and
`tests/NewDay.Modules.Inventory.Tests/B/LocksExhaustedCostingTests.cs` (CostingWorker). The caller tests do not require
the callers to use `IsTransient`, only the behaviour.

`SyncProjectionByKeys` semantics the tests rely on (`tests/NewDay.Kernel.Postgres.Tests/Modules/FootprintToyModules.cs`,
`KeyedFoldToyModule`): `SyncFoldInput.Before` and `.After` are the appended stream's state before and after the event;
the fold runs once per returned key with that key; a fold returning null removes the row; no key means no row written
and no version bumped; simulate folds into the plan's overlay; replay and `RebuildProjectionsAsync` rebuild the rows
identical (key, content, version).

## NewDay.Kernel

| File | Member | State |
| --- | --- | --- |
| `PlanRunner.cs` | `PlanRunner(ModuleCatalog catalog, int maxSteps = CommandPlan.DefaultMaxSteps, TimeProvider? time = null, bool hasErasureLog = false, int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint)` | parameter accepted, ignored |
| `Postgres/PostgresKernelOptions.cs` | `public int MaxPlanFootprint { get; init; } = CommandPlan.DefaultMaxPlanFootprint;` | option, not enforced |

## NewDay.Kernel.Testing

| File | Member | State |
| --- | --- | --- |
| `InMemoryKernel.cs` | `public int MaxPlanFootprint { get; init; } = CommandPlan.DefaultMaxPlanFootprint;` (implements `IPlanLimits.MaxPlanFootprint`) | property, not enforced |

## NewDay.Host

| File | Member | State |
| --- | --- | --- |
| `NewDayHost.cs` | `public const string KernelMaxPlanFootprintKey = "Kernel:MaxPlanFootprint";` | constant; the host does not read it yet |

## NewDay.Modules.Projects (decision 19's rows)

All in `ProjectCloseRows.cs`. The tests read the rows by key, with the bucket computed in the test (unsigned 64-bit
FNV-1a over the code's UTF-16 code units, modulo 16, two digits); company keys are `Guid.ToString("D")`; months are
`yyyy-MM` strings; lists in ordinal order of the project code.

| Member | Row key | State |
| --- | --- | --- |
| `ProjectCloseRows.WipOpenCategory = "projects.wip-open"`; `sealed record ProjectWipOpenRow(IReadOnlyList<ProjectWipOpen> Projects)`; `sealed record ProjectWipOpen(string ProjectCode, int UnbilledEntries, bool WipPosted)` | `{company}:{bucket}` | not registered |
| `ProjectCloseRows.InvoicedMonthCategory = "projects.invoiced-month"`; `sealed record ProjectInvoicedMonthRow(IReadOnlyList<ProjectInvoicedInMonth> Projects)`; `sealed record ProjectInvoicedInMonth(string ProjectCode, DateOnly LatestPosting)` | `{company}:{yyyy-MM}:{bucket}` | not registered |
| `ProjectCloseRows.InvoicedMonthsCategory = "projects.invoiced-months"`; `sealed record ProjectInvoicedMonthsRow(IReadOnlyList<string> Months)` | `{company}:{bucket}` | not registered |
| `ProjectCloseRows.BillingPlansCategory = "projects.billing-plans"`; `sealed record ProjectPlanLinesRow(IReadOnlyList<ProjectPlanLines> Projects)`; `sealed record ProjectPlanLines(string ProjectCode, IReadOnlyList<string> LineCodes)` | `{company}:{bucket}` | not registered |
| `ProjectCloseRows.PlanInvoicedCategory = "projects.plan-invoiced"`; same row types as billing-plans | `{company}:{bucket}` | not registered |

The spec lets the implementer rename the categories (decision 19, logged on #194); a rename changes the constants and
nothing in the tests.

## Not stubbed (withdrawn by the spec's erratum after #301)

Decision 20's `ledger.fx-open`, `ledger.fx-closed` and `ledger.fx-closed-months` rows (PC83's ledger part, PC84's and
PC85's row assertions, PC88) are withdrawn (erratum items 1 and 2): #301 (month-end §6, decisions 21–28) shipped
`ledger.open-items` and `ledger.item-activity` for the same purpose, and its scenarios cover those assertions. PC96 is
withdrawn (erratum item 3; G56 governs) and has no test.
