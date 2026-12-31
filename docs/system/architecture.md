# Architecture: the system as built

This page describes the whole system as the code in `src/` and `web/` has it today. The design doc *New Day ERP —
Architecture* is the source of intent; where the code differs from it, this page says so. Each project has its own page
under [components](components/); the public commands and events are in the generated [reference](reference/README.md).

**ADRs:** [0001 solution foundation](../adr/0001-solution-foundation.md),
[0002 contract surfaces](../adr/0002-contract-surfaces.md), [0002 audit and explain](../adr/0002-audit-and-explain.md),
[0003 PostgreSQL kernel](../adr/0003-postgresql-kernel.md), [0003 identity](../adr/0003-identity-slice-1.md),
[0004 web UI shell](../adr/0004-web-ui-shell.md), [0006 master data and projections](../adr/0006-master-data-projections-simulate.md),
[0008 read surface](../adr/0008-slice1-read-surface.md), [0014 identity commands](../adr/0014-identity-commands-and-entra-sign-in.md),
[0015 list indexes](../adr/0015-list-indexes.md), [0024 personal data](../adr/0024-personal-data-crypto-shredding.md),
[0028 provenance](../adr/0028-provenance-envelope-and-activity-log.md), [0029 balance projection](../adr/0029-balance-projection.md).

## Layers

| Layer | Projects | What it is |
|---|---|---|
| Kernel contracts | `NewDay.Kernel.Abstractions` | The types every module codes against: `Command`, `Event`, `Decision`, `StreamId`, `IReadContext`, hooks, provider slots, `JournalEntry`, `TypedError`, `IModuleBuilder`. No dependencies. See [Kernel.Abstractions](components/Kernel.Abstractions.md). |
| Kernel | `NewDay.Kernel` | The module catalog, the pure plan runner, the kernel's own built-in commands (periods, number series, schedules, policies, feature flags, custom fields, personal data), explain, and the PostgreSQL kernel. See [Kernel](components/Kernel.md). |
| Test kit | `NewDay.Kernel.Testing` | In-memory kernel, scenario DSL, property helpers, PostgreSQL fixture. Used only by `tests/`. See [Kernel.Testing](components/Kernel.Testing.md). |
| Modules | `NewDay.Modules.*` | Country-neutral business functions (finance, sales, purchasing, payments, bank, ledger, projects, contracts, CRM, documents, e-invoicing, tax returns, reporting). Each is an `IModule`; some are also `IHostedModule` (workers, routes). |
| Localizations | `NewDay.Localization.EU`, `NewDay.Localization.EE` | Country packs: they fill the core's provider slots, add contributors and validators, ship setup packs and local fakes of national services. |
| Plugins | `NewDay.Plugins` | Sandboxed WebAssembly plugin host on Extism/Wasmtime, Ed25519 package signing & verification, Wasm partner modules, deterministic WASI shim merging, and `ExtensionsModule` lifecycle commands (`extensions.*`). See [Plugins](components/Plugins.md). |
| Surfaces | `NewDay.Contracts` | Contract generation (JSON Schema, OpenAPI, MCP tools, UI metadata) and the generic REST and MCP endpoints. See [Contracts](components/Contracts.md). |
| Host and server | `NewDay.Host`, `NewDay.Server`, `NewDay.ServiceDefaults`, `NewDay.AppHost` | The country-neutral web host (identity, token service, workers, hosted modules), the composition root that names the shipped modules, OpenTelemetry defaults, and the Aspire local topology. |
| Web | `web/` | React single-page app that renders generated contracts and views as data. |

Design rule 8 is enforced by `tests/NewDay.Architecture.Tests/CountryNeutralityTests.cs`: core projects (kernel, host,
modules) reference no localization project or assembly, and their source and type names mention no country term.
`NoAzureDependencyTests` in the same file checks that no product project references an Azure package.

## Map of `src/`

What each project references (project references only; every module also has the kernel through
`Kernel.Abstractions`).

| Project | Depends on |
|---|---|
| `Kernel.Abstractions` | nothing |
| `Kernel` | Kernel.Abstractions; packages Npgsql, Cronos (cron), Cel.NET (policy conditions), BouncyCastle (personal data crypto) |
| `Kernel.Testing` | Kernel; CsCheck, Testcontainers.PostgreSql |
| `Contracts` | Kernel; ModelContextProtocol.AspNetCore |
| `Plugins` | Kernel.Abstractions, Kernel; Extism.Sdk, Extism.runtime.all, BouncyCastle.Cryptography |
| `ServiceDefaults` | OpenTelemetry packages |
| `Host` | Contracts, Kernel, ServiceDefaults; OpenIddict, EF Core (Npgsql), OpenID Connect |
| `Modules.Finance` | Kernel.Abstractions |
| `Modules.Sales`, `Modules.Purchasing` | Finance |
| `Modules.Payments` | Finance, Sales, Purchasing |
| `Modules.Crm`, `Modules.Projects` | Finance, Sales |
| `Modules.Contracts` | Host, Contracts, Finance, Sales (ASP.NET Core framework reference) |
| `Modules.SalesAssistant` | Host, Finance, Sales, Crm, Orders, Payments |
| `Modules.Ledger` | Finance, Payments |
| `Modules.Documents` | Host, Finance, Payments, Sales (MailKit, Fluid) |
| `Modules.Banking` | Host, Finance, Payments, Purchasing, Sales, Documents |
| `Modules.EInvoicing` | Host, Finance, Sales, Payments, Purchasing, Documents |
| `Modules.TaxReturns` | Host, Banking, Finance, Purchasing, Sales |
| `Modules.Reporting` | Host, Finance, Payments, Banking, TaxReturns |
| `Localization.EU` | EInvoicing, Finance, Banking |
| `Localization.EE` | Localization.EU and most modules |
| `Server` | Host, every module and both localizations |
| `AppHost` | Server (Aspire: PostgreSQL 17, Gotenberg, Mailpit, the Vite web app) |

Modules that run workers or map routes of their own reference `NewDay.Host` for `IHostedModule`; the others reference
only `Kernel.Abstractions` and the modules whose contracts they use.

## How a command runs

```mermaid
flowchart TD
    C["Caller: web app, agent over MCP, integration"] -->|"POST /commands/name, /plans, MCP tool"| G["CommandGateway"]
    G -->|"name, access policy, payload, provenance, scopes"| K["IKernel.ExecuteAsync or SimulateAsync"]
    K --> I{"plan or command id already committed?"}
    I -->|yes| R0["stored result, Duplicate = true"]
    I -->|no| P1["Phase 1: PlanRunner on a REPEATABLE READ snapshot"]
    P1 -->|"policy, then per step: defaulters, custom fields, validators, handler, numbers, contributors, period check, sync reactors"| O["PlanOutcome with read sets"]
    O -->|simulate| RS["result, nothing written"]
    O -->|execute| P2["Phase 2: READ COMMITTED transaction, advisory locks in key order"]
    P2 --> V{"read set unchanged?"}
    V -->|no| P2R["decide again on the locked view"]
    P2R --> V
    V -->|yes| W["one batch: plan_log, command_log, audit_record, events, stream rows, record versions, list index entries, journal, number series, balances"]
    W --> CM["COMMIT, deferred trigger checks every entry balances"]
    CM --> S["Subscribers and workers read events below the high-water mark"]
```

1. **Contract.** A caller sends JSON to `POST /commands/{name}` (or `/simulate`), `POST /plans` or `POST /simulate`, or
   calls an MCP tool. `CommandGateway` (in `NewDay.Contracts`) is the one path for REST and MCP: it finds the contract
   by name or tool name in the caller's view of the contracts (tenant features and company custom fields applied),
   checks the access policy, splits off the reserved `provenance` envelope, reads the command with the strict
   `ContractJson.Options`, refuses ids that are UUID version 8 (reserved for derived ids, `DerivedIds`), checks the
   approver ceiling, and copies the token's scopes into the `CommandContext`. Tenant, company and actor come from the
   authenticated session, never from the payload. A one-command plan whose command implements `ICreatesCompany` runs
   in the new company's context.
2. **Access and policy.** Authorization happens twice. Before the kernel, `ICommandAccessPolicy` (the host's
   `CommandAccess` over the scope catalog and the identity store) checks token, scope, company, membership and role.
   Inside the kernel, `PlanRunner.Run` first refuses an agent without a reason (`kernel.reason-required`), then
   `PlanPolicy.Apply` reads the company's policy record (`policy/…`) and decides by autonomy level: auto-run silent,
   auto-run with a notice (`notice.raised` in the same commit), approval required (the plan is stored as an
   `approval.request` and nothing else commits), or suggest only. See
   [policy engine](../specs/slice-4/policy-engine.md).
3. **Handler with reads.** For each step, in order: unknown command → `kernel.unknown-command`; feature gate
   (`feature.not-enabled`); `[ClockDate]` members set to the kernel's date; defaulters; custom field values checked
   against the company's field set; validators (all run, errors combined); the handler. Handlers, defaulters,
   validators, contributors, providers and sync reactors get an `IReadContext` (`RecordingReadContext`) whose every
   read is recorded: `VersionRead` for `Get`, `ValueRead` for `Use` (only a change of the selected value
   invalidates it), `NumberRead` for a number draw. Provenance is stripped from the context the hooks see
   (design rule 7).
4. **Decision and events.** A handler returns a `Decision`: events to append, record versions to save, journal entries
   to post, warnings, or typed errors. `Decision.WithNumber` asks for document numbers; the runner draws them and calls
   the pure continuation. Contributors then add events, entries or errors. The runner checks the decision: kernel
   categories only by kernel handlers (`kernel.reserved-stream`), events only into event streams
   (`kernel.wrong-stream-kind`), every event registered, every entry balanced per ledger
   (`kernel.unbalanced-entry`), and every posting date in an open period (`period.*`). Accepted events are folded into
   an overlay so later steps of the plan see them. Personal-data rules and list index keys are checked per step.
5. **Commit with version reads and reruns.** `PostgresKernel` (see [Kernel](components/Kernel.md)) runs phase 1 on a
   REPEATABLE READ snapshot outside any write transaction, then phase 2 in a short READ COMMITTED transaction: it takes
   PostgreSQL advisory locks in ascending key order (shared for streams read, exclusive for streams written, series
   drawn and synchronous projection rows changed, shared on the period calendar when posting), re-reads what the plan
   depends on, and checks the read set. If something changed it decides again on the locked view (up to 5 times
   inside the transaction, up to `MaxAttempts` = 100 attempts in all, then `KernelConflictException`). A stream that
   conflicted within the last 10 s is "hot": plans touching it decide lock-first. Then one `NpgsqlBatch` writes
   everything and the transaction commits.
6. **Sync projections, reactors and plan steps.** Inside that same commit: stream rows (`stream`) for event-sourced
   state, record versions (`record_version`), synchronous projection rows (folded from events or record versions,
   keyed independently of the stream), record directories, list index entries, the journal, the balance projection
   (`account_period_balance`) and number series counters. Sync reactors (`ISyncReactor<TEvent>`) run during the
   decision: the follow-up commands they return become further steps of the same plan, with deterministic ids. An
   `approval.approve` step inserts the approval's stored commands as further steps. A plan is capped at 250 steps (`CommandPlan.DefaultMaxSteps`, ADR 0032).
   Record sinks (`IRecordCommitSink`, e.g. the identity projection into the token service's tables) write in the same
   transaction.
7. **Async subscribers and workers.** After commit nothing runs automatically. Workers poll the `event` table with an
   `EventSubscriber`, which delivers events below the high-water mark (`pg_snapshot_xmin`) in (transaction id,
   position) order and keeps a cursor in `subscriber_position`. Because the kernel takes every lock before its first
   write, that order is commit order for any two commands that touch a common stream, series or setting. Shipped
   subscribers: `inventory.costing`, `manufacturing.costing`, `number-series.index`, `documents.render`, `documents.email`,
   `bank.inbox`, `e-invoicing.inbox`, `e-invoicing.send` and `tax-returns.filing`; each holds a `SubscriberLease` (advisory
   lock) so one replica delivers. The lock ends with its database connection, so each asks in every round and before every
   step whether it still has it; when it is gone the worker stops, and takes it again by itself (#906,
   [Host](components/Host.md)). Other
   workers run on timers: `ScheduleWorker` (every `Scheduler:TickSeconds`, default 60 s) runs due schedules as their
   principals through the normal `IKernel`; `PersonalDataMaintenanceWorker` (every 24 h by default). Asynchronous read
   models are caught up on read (`CatchUpReadModelStore`), not by a background projector.

**Idempotency.** `PlanId` and every `CommandId` are idempotency keys (`plan_log`, `command_log`, fingerprints of the
command JSON). Resubmitting a committed plan or command returns the stored result with `Duplicate = true`; the same id
with another payload is refused `kernel.command-id-reused`. Callers generate an id once per intent and reuse it on
retries.

## Simulate versus commit

`SimulateAsync` and `ExecuteAsync` call the same `PlanRunner.Run` (design rule 3). A simulation runs phase 1 only and
writes nothing: it returns the same `ExecutionResult` shape (events, journal entries, numbers it would draw, record
versions, warnings, errors, policy decision) with `Mode = Simulate` and `Committed = false`. Numbers are previewed, not
consumed. Sync reactors run in a simulation too; async workers do not. The single deliberate difference: a missing
reason that is required refuses an execution but is only a warning in a simulation (spec
[provenance and activity log](../specs/provenance-and-activity-log.md) PV20, PV21), and likewise a command's person rule
(`IPersonCommitRule`, e.g. an agent's define of a number series member) refuses an agent's or plugin's execution but is a
warning of its simulation ([numbering rules](../specs/reservation-due-date-numbering-rules.md) decision 26). Simulating a plan that already
committed returns the stored result as a duplicate, not committed. Every scenario test simulates, checks nothing
changed, executes and compares the two results (`Scenario.SimulateThenExecute`).

## Number series

A series is defined per company with the kernel command `number-series.define` (code, prefix, width, last sequence;
offered under `setup.admin` on REST, MCP and the UI; only a person commits a family member or a last sequence above 0):
stream `number-series.definition/{company}:{code}` and a row in the `number_series` table (company, code, prefix,
width, last_sequence). A handler asks with `Decision.WithNumber(series, no => …)` or `WithNumbers`. The runner draws
`last + 1` (plus earlier draws in the same plan), formats it as prefix plus zero-padded sequence (e.g. `SI-000042`) and
records a `NumberRead` of the last committed sequence. Phase 2 takes the series' lock exclusively, checks the counter,
reruns the pure decision if another commit drew first, and moves the counter with
`UPDATE … WHERE last_sequence = expected`. Database triggers only let the counter move forward and forbid deleting a
series. So numbers are gapless and unique per series under concurrency and retries; this is proved by
`ConcurrencyTests.K6_two_writers_with_injected_failures_and_retries_issue_SI_1_to_SI_200_without_gaps_or_duplicates`
and `TwoPhaseTests.A_number_drawn_by_another_commit_between_the_phases_gives_the_plan_the_next_number`.

## Periods and close

Each company has one period calendar stream `period/{company}` folded into `PeriodCalendar`. Kernel commands:
`period.open` (refuses overlaps), `period.soft-close` (lists commands still allowed), `period.close`, `period.reopen`.
Finance names its `company.open-fiscal-year` as the period opener the kernel suggests in `period.not-open`. Every
journal entry's posting date must lie in an open period, or a soft-closed one that lists the command; otherwise
`period.closed`, `period.soft-closed` or `period.not-open`. A company with no periods has no restriction. The verdict
is a value read, so closing another period between the phases does not rerun a posting, but closing its own period
does (`TwoPhaseTests`). `period.close` asks the chained slot `period.close-blockers`: hard blockers refuse with
`period.close-blocked` followed by each blocker's error; soft ones are stored as warnings on `period.closed`. See
[period close](../specs/slice-4/period-close.md).

## Provider slots, hooks and contributors

A module extends another module's command only through hooks registered with `IModuleBuilder`. They run in module
registration order, which is the order `Distribution.Modules()` lists the modules.

| Hook | When it runs | What it may do |
|---|---|---|
| `ICommandDefaulter<T>` | before validation | return a copy of the command with defaults (never another id) |
| `ICommandValidator<T>` | before the handler | return errors; all validators run |
| `ICommandHandler<T>` | exactly one per command | return the `Decision` |
| `IContributor<T>` | after the number draw | add events, entries or errors; never remove. A WebAssembly package's adds only events the package declares, and errors (#1012) |
| `ISyncReactor<TEvent>` | in the same plan | return follow-up commands (ids derived from the event) |
| `IAsyncReactor<TEvent>` | declared but not dispatched by the server (see known gaps) | — |
| `ILineExplainer` | on explain | add facts to journal lines |

Provider slots are how the country-neutral core asks for a value it must not decide: a module declares
`ProviderSlot.Exclusive<TReq, TRes>(name)` (exactly one provider; none gives `kernel.no-provider`) or
`ProviderSlot.Chained(name, initial, check?)` (every provider refines the previous result in order), and code asks
with `reads.Provide(slot, request)`. The module pages list who fills each. Declared slots today (62; all chained but
`person-data.retention`; the planning five, `projects.invoice-line-text`, `sales.price`, `purchase.price`,
`bank.entry-proposal`, `manufacturing.reserve-material`, `finance.due-date`, `numbering.series` and
`reporting.annual-report-line` are decision rules):

| Module | Slots |
|---|---|
| kernel | `period.close-blockers`, `person-data.subjects`, `person-data.retention` (exclusive), `company.time-zone`, `company.default-time-zone`, `company.member` (only the host fills it, #945), `numbering.series` (decision rule, [reservation, due date and numbering rules](../specs/reservation-due-date-numbering-rules.md), #549) |
| finance | `account.uses`, `finance.tax-rate`, `finance.tax-point`, `finance.tax-reporting-date`, `finance.party-vat-treatment`, `finance.party-registration-number`, `finance.party-numbers`, `finance.public-holidays`, `finance.exchange-rate-calendar`, `finance.company-bank-account`, `finance.setup-pack`, `finance.due-date` (decision rule, [reservation, due date and numbering rules](../specs/reservation-due-date-numbering-rules.md), #549) |
| ledger | `ledger.pack-setup`, `ledger.registered` |
| payments | `payments.pack-setup`, `payments.party`, `payments.reference-schemes` |
| e-invoicing | `e-invoicing.providers`, `e-invoicing.vat-code`, `e-invoicing.purchase-tax-category`, `e-invoicing.electronic-address` |
| tax returns | `tax-returns.definitions`, `tax-returns.format`, `tax-returns.settlement`, `tax-returns.period-status`, `tax-returns.period-warnings`, `tax-returns.channels`, `tax-returns.first-period-changes`, `tax-returns.legacy-first-period` |
| inventory | `inventory.cycle-members`, `inventory.cycle-plans`, `inventory.document-records`, `inventory.document-sources`, `inventory.pack-setups`, `inventory.party-names`, `inventory.registered` |
| orders, sales, purchasing, manufacturing | `order.registered`, `sales.price` and `purchase.price` (decision rules, [price rules](../specs/price-rules.md)), `sales.shipment-match`, `purchase.receipt-match`, `purchase.subcontract-link`, `manufacturing.registered`, `manufacturing.reserve-material` (decision rule, [reservation, due date and numbering rules](../specs/reservation-due-date-numbering-rules.md), #549) |
| banking | `bank.entry-proposal` (decision rule, [bank entry rules](../specs/bank-entry-rules.md), #549) |
| planning | `planning.sourcing-choice`, `planning.demand-order`, `planning.supply-order`, `planning.lot-size`, `planning.cut-candidate-order` (these five are decision rules), `planning.registered` |
| projects | `projects.invoice-line-text` (decision rule, [invoice line person names](../specs/invoice-line-person-names.md), #508) |
| reporting | `reporting.annual-report-definitions`, `reporting.annual-report-format`, `reporting.annual-report-line` (decision rule, [annual report](../specs/annual-report.md), #89) |

**Decision rules** (spec [rule bindings](../specs/rule-bindings.md), [ADR 0041](../adr/0041-replaceable-decision-rules.md),
#549). A decision rule is a chained slot whose initial value is the built-in rule, declared with
`IModuleBuilder.DecisionRule`; a company chooses who answers it with `rule-binding.set` (kernel record
`rule-binding/{company}:{slot}`, the built-in rule when absent). Providers come in three classes: **ordinary
refinements** (`Provide`, or `Provide(..., Refinement.Ordinary)`) run before the bound provider for every company;
the **named provider** (`IModuleBuilder.Rule`) runs only for a company bound to it; **statutory refinements**
(`Refinement.Statutory`) run after it for every company, for law a company's own rule cannot override. The slot's
result check runs after each step; a failing, invalid or uninstalled provider refuses the command with a
`kernel.rule-*` error that suggests `rule-binding.set`. The binding is in every asking command's read set, and
read-side computations ask through a rule session (`ReadScope.Rules`). The decision rules declared today are
Planning's four ([planning extensions](../specs/planning-extensions.md) X1: vendor choice, demand priority, stock and
receipt order, lot size), asked by the plan read through a rule session whose reads enter the plan's basis, and
Projects' `projects.invoice-line-text` ([invoice line person names](../specs/invoice-line-person-names.md), #508: what
a time or expense line of a project invoice says), asked by the billing reactor, whose rule errors refuse the billing
step; Orders' `sales.price` and `purchase.price` ([price rules](../specs/price-rules.md)); and Banking's
`bank.entry-proposal` ([bank entry rules](../specs/bank-entry-rules.md): which match to propose for an open bank entry),
asked by the statement import for each open, non-duplicate entry, whose request a gatherer fills so the built-in matcher
stays pure, and whose answer a state validator checks before the proposal is stored; Manufacturing's
`manufacturing.reserve-material` ([reservation, due date and numbering rules](../specs/reservation-due-date-numbering-rules.md):
what a production order's component line reserves on release, reopen or a raising change, with the shipped provider
`manufacturing.reserve-none`); Finance's `finance.due-date` (the due date of a sales or purchase invoice posted
without one); and the kernel's `numbering.series` (which number series a new document draws from: its default series
or a checked member of its family `{default}.{suffix}`, asked through `Numbering.SeriesFor` at every one of the 37
numbering sites; the counter, the format, gaplessness and uniqueness stay in the kernel). The others above are not decision rules. Slots that encode law (tax, e-invoicing, tax returns) and exclusive slots are never decision rules
(`rule-binding.slot-not-bindable`). The System and modules page lists the company's rules, and the generated
[decision rules reference](reference/decision-rules.md) lists every declared rule and its providers.

Modules also declare extension points for the System and modules page (`ExtensionPoint`, `Provides`; spec
[system-modules](../specs/system-modules.md)).

## How modules and localizations register

`ModuleCatalog.Build(modules)` first registers the kernel's own `KernelModule` (module name `kernel`, reserved), then
calls `Register(IModuleBuilder)` on each module in order. A module registers commands with handlers, events, stream
projections, record categories, synchronous projections (`SyncProjection`, `SyncProjectionByKeys`,
`RecordProjection`, `RecordDirectory`), asynchronous read models, list indexes, hooks, provider slots, the read surface
(records, queries, lookups, views, related lists and actions on other modules' records), declared HTTP endpoints,
`About` and extension points. The catalog checks everything at startup and throws `ModuleCatalogException` on a
problem (one handler per command, a contract name on every command and event, one projection per category, at most
one provider for an exclusive slot, country pack dependencies installed, unique query and record names, and more);
softer findings become notices the host logs.

A localization is an ordinary module that also calls `CountryPack(new CountryPack(code, name, dependsOn) { Version })`.
`Localization.EE` depends on the `Localization.EU` pack. A company applies a pack with `countrypack.apply` (finance),
which asks the setup-pack slots for the pack's chart of accounts, tax codes, number series and so on. The host is
country-neutral: only `NewDay.Server/Distribution.cs` names the modules, in this order: Finance, Sales, CRM,
Purchasing, TaxReturns, Payments, PurchasePayments, Projects, Bank, Ledger, Contracts, Documents, Reporting, Home,
Inbox, EInvoicing, Scheduler, FeatureFlags, Policy, ActivityLog, CustomFields, EU, Estonia, Identity, System. The
Scheduler, FeatureFlags, Policy, CustomFields and ActivityLog modules only surface kernel built-ins; their commands and
state exist in every catalog.

## Plugins (WebAssembly)

WebAssembly partner extensions are implemented in `NewDay.Plugins` (see [Plugins](components/Plugins.md) and the
[Partner SDK guide](../partner-sdk/index.md)), covering specs
[wasm-plugin-host](../specs/wasm-plugin-host.md), [wasm-partner-modules](../specs/wasm-partner-modules.md),
[ui-extensions](../specs/ui-extensions.md), [deterministic-wasi](../specs/deterministic-wasi.md) and
[partner-sdk](../specs/partner-sdk.md):

- **Sandbox and signing:** `WasmPluginHost` runs compiled `.wasm` modules on Extism / Wasmtime with `WithWasi = false`,
  strict instruction fuel, memory page and wall-clock ceilings (`PluginLimits.Ceiling`), and an import allow-list verified
  by `WasmBinaryInspector`. `ExtensionSigner` and `ExtensionPackageVerifier` enforce Ed25519 signatures over canonical
  manifests, SHA-256 binary digests and trust stores before any plugin loads.
- **Extension hooks and partner modules:** `WasmPluginModule` wires Wasm exports into the standard `IModuleBuilder`
  pipeline — validators (enforcing/advisory), defaulters, contributors, exclusive/chained providers, replaceable
  decision rules, sync reactors, and full partner modules owning versioned records (with sequential deterministic schema
  migrations), commands, events, queries, views and OAuth scopes. Every read passes through the caller's `IReadContext`
  (recording read sets and enforcing `permissions.readCategories`, blocking protected kernel/identity/person-data
  categories, and stripping `Provenance`).
- **UI extensions:** `RecordExtension` and `ViewExtension` metadata (`ViewExtensionApplier`, `ContractSet.WithUiExtensions`)
  add actions, related lists, named/collapsible sections, field ordering, hidden fields, grid columns and filters onto
  generated views — either declared in a plugin manifest or configured per company via `extensions.set-ui-extension` /
  `extensions.remove-ui-extension`.
- **Deterministic WASI for TypeScript/JS:** `sdk/wasi/deterministic_wasi.wasm` (merged via `BinaryenWasiMerger` at pack
  or install time) satisfies `wasi_snapshot_preview1` imports internally against command-supplied clock (`wasi_clock_time_ns`)
  and per-command SplitMix64 seed (`wasi_random_seed`) host functions, leaving zero WASI imports at runtime so JS/TS
  plugins stay bit-for-bit replay-deterministic. *(Note: this ships `#179` ahead of the design doc's release-1
  "Rust-class plugins only" note.)*
- **Partner SDK and CLI:** Rust (`sdk/rust/newday-plugin-sdk`) and TypeScript (`sdk/ts/newday-plugin-sdk`) kits with
  exact decimal arithmetic and local mock hosts, starter templates (`sdk/templates/`), and `tools/NewDay.PluginCli`
  (`keygen`, `pack --merge-wasi`, `verify`, `test`).
- **Lifecycle:** `ExtensionsModule` provides person-only audited commands (`extensions.install`,
  `extensions.uninstall`, `extensions.set-ui-extension`, `extensions.remove-ui-extension`). Design rule 6 (same contract,
  different trust level) is enforced end to end.

## PostgreSQL storage

The kernel's tables live in the application database (`KernelSchema`, schema version 9, migrated under an advisory
lock; a deployment runs `NewDay.Server migrate` as the owner role and the server runs as a role that does not own the
tables). In outline:

| Table | Holds | Guard |
|---|---|---|
| `event` | event store and outbox: position, tx_id (xid8), category, key, version, contract_name, data, command_id, company, actor | append-only trigger; unique (category, key, version) |
| `stream` | current state per stream: event-sourced state, record current version, sync projection rows | written only by the kernel |
| `plan_log`, `command_log` | committed plans and commands with idempotency fingerprints | append-only |
| `audit_record` | one per committed command: actor, on-behalf-of, provenance, policy decisions, read set, numbers, authentication methods | append-only |
| `record_version` | every version of versioned master data | append-only |
| `journal_entry`, `journal_line` | the universal journal (amount, accounting currency, 4 global dimensions, dimension set, ledger, tax date, source amount, party) | append-only; deferred constraint trigger `journal_entry_balanced` refuses an entry without lines or not summing to zero per ledger at COMMIT |
| `journal_line_by_account`, `account_period_balance` | keyset index of the G/L detail and the monthly balance projection, written in the posting's commit | index append-only; balances rebuildable |
| `number_series` | per company and code: prefix, width, last_sequence | forward-only trigger, no delete |
| `subscriber_position` | each subscriber's cursor | |
| `read_model`, `read_model_row` | asynchronous read models and their rows | |
| `list_index_entry`, `list_index`, `sync_projection` | list index entries, which indexes and sync projections are built | |
| `personal_data_reference`, `erasure_log_head`, `erasure_log_pending` | which commands named which subject; erasure log state | |

Personal texts are sealed with per-subject keys kept outside the database (`PostgresPersonalDataKeyStore`, by default
database `{tenant database}_keys`, created by the `migrate` job, or by the server only with migration on); erasure shreds the keys and appends to a file-based erasure log
(`PersonalData:ErasureLogDirectory`). A text of one person is stored `pd1:` (sealed with that person's key); a provenance
reason or label of two or more people is sealed once as `pd2:`, with a random key split into one share per person
(`PersonalDataSharedCipher`, [provenance-shared-key](../specs/provenance-shared-key.md), #811, kernel schema 21), so it
grows linearly with the people it names and erasing any of them makes it unreadable. The identity store (EF Core, schema `identity`) and module tables such as the
e-invoicing poll leases, receiver lists and waiting sends (schema `e_invoicing`) live in the same database. Business data is written only by the kernel (design rule 1).

## Multi-tenancy today

`TenantId` and `CompanyId` travel in every `CommandContext`. Books, numbering, periods and almost all stream keys are
per company (`{company}:…` or a company id in the key); tenant-level records such as `feature-set/{tenant}` are keyed by
tenant. The host has **one** kernel database (`ConnectionStrings:newday`), and the identity store can hold several
tenants (`IdentityDbContext.Tenants`, created per Entra tenant at sign-in); `ScheduleWorker` loops over them against
that one kernel. So today every tenant shares one database. The kernel's read methods document "a database holds one
tenant" and do not filter by tenant; a database per tenant with routing is open work (#266, #37). Writes record the
tenant on `plan_log` and `audit_record`.

## Identity and scopes

The host runs its own OAuth 2.0 / OpenID Connect token service (OpenIddict) and can federate sign-in to Microsoft
Entra ID; locally a fake Entra server stands in. Persons, memberships, permission sets, roles and role assignments are
kernel records changed by the `identity.*` commands (define-permission-set, define-role, invite-person,
cancel-invitation, accept-invitation (internal), assign-role, remove-role, revoke-membership) and projected into the
token service's tables in the same commit (`IdentityRecordProjection`, ADR 0014). Scopes have the form
`<area>.<read|write|post|admin>` (`setup.admin`, `sales.post`, `customer.write`, `ledger.post`, `vat.file`,
`approval.decide`, …); the `ScopeCatalog` maps every command to exactly one scope by exact name or module wildcard,
and a command no pattern covers is refused. `CommandAccess` checks, in order: token, scope covers the command, token
carries the scope, company given when needed, active membership (for an agent: agent active and its owner active),
and a role in that company that allows the command (for an agent: its ceiling and its owner's roles). Agents act
`OnBehalfOf` a person. Commands marked `RequiresRecentSignInAttribute` need a sign-in within the step-up window.
`GET /me/commands` tells the web app which commands to offer. Details: [Host](components/Host.md).

Text that came from outside (e-mail, files, bank statements, e-invoices) is marked `[UntrustedText]` and shown only to a
person on REST (`Caller.SeesUntrustedText`); agents and every MCP reader get it as null with the hidden paths listed,
cannot search or sort by it, and are refused the outside file's content (spec
[agent-redaction](../specs/agent-redaction.md), [ADR 0042](../adr/0042-untrusted-text-for-persons-only.md)).

## Generated contracts

`ContractSet.Generate(catalog)` builds, at startup, from the C# command and event records: a JSON Schema 2020-12 per
command and event (with `x-labels`, `x-hints`, `x-money`, `x-ui` and other UI hints), the OpenAPI 3.1 document, the MCP
tool list (tool name = contract name with `.` and `-` as `_`), the UI metadata (commands, events, queries, records,
lookups, the messages catalogue of every error code), and the operations of module-declared endpoints. Every route an
agent may use is a tool generated from one declaration ([mcp-parity](../specs/mcp-parity.md)): a command, a
module-declared endpoint (`EndpointContract`, mapped with `MapContract`; a `Binary` answer comes back as an embedded
resource) or a generic read route (`ReadRoutes.All`, mapped with `MapRead`: `query`, `get_record`, `lookup`, ... and
`describe_read`), and the OpenAPI paths of those routes come from the same declarations. The three files
are checked in under `contracts/` (`openapi.json`, `mcp-tools.json`, `ui-metadata.json`) and
`ContractDriftTests.The_checked_in_distribution_contracts_match_the_generated_ones` fails when they differ;
`NEWDAY_UPDATE_CONTRACTS=1` regenerates them. The web app generates `web/src/api/generated/openapi.ts` and `reads.ts` from
`contracts/openapi.json` (`npm run contracts:generate`, checked with `--check`). The [reference](reference/README.md) is
generated from `ui-metadata.json` by `tools/system-docs.py`. Details: [Contracts](components/Contracts.md).

## The web client

`web/` is a React 19 single-page app built with Vite (TypeScript), with `react-router`, Radix dialogs and menus, Tabler
icons and `oidc-client-ts` (authorization code with PKCE against the host's token service). It renders what the server
describes: forms from the command schemas and UI hints in `GET /contracts`, lists and records from the query and
record metadata, designed layouts from `GET /views` (views as data, checked by `validateView`), and the explain panel
and History tab from `POST /explain` and `GET /history/…`. It offers only the commands `GET /me/commands` returns.
Labels exist in English and Estonian. A mock API (`web/mock`, `npm run dev:mock`) imitates the server for UI work;
the AppHost runs the app on port 5173 against the real server. Decisions: [ADR 0004](../adr/0004-web-ui-shell.md),
[ADR 0005](../adr/0005-record-and-explain-ui.md).

## Running it

`aspire run` (or `dotnet run --project src/NewDay.AppHost`) starts PostgreSQL 17, Gotenberg (PDF rendering, JavaScript
off), Mailpit (catches email), the server and the web app; nothing needs Azure. External services (e-invoice operator,
tax authority filing, registries, ECB rates) have local fakes selected by configuration. With
`Database:MigrateOnStartup` on (the default) the kernel migrates its tables on first use. With it off, the host checks
the database at start: outside Development and Testing it refuses to start until `NewDay.Server migrate` has run
(#666).

In Azure there are two small environments, both built from `infra/` and described in
[`infra/README.md`](../../infra/README.md): `dev` (capped, for trying things out) and `live` (our own books, #668).
Both run the server in `Staging` on the dev tenant (seeded only while password sign-in is on), the migrations as a job under the
owner role, and the server under the app role. `dev` signs people in with a password, `live` through Entra ID (an app registration
made by `infra/live/entra.sh`, to which the server proves itself with a certificate kept in Key Vault). Password
sign-in there is only for inviting the first person of a new environment (`passwordSignIn` in
`infra/live/main.bicepparam`), and is off since 31 Dec 2026. `live` adds what the server needs beyond the database: the key database
(`<db>_keys`, with the app role's rights given by a second job), Gotenberg, and file shares for the blob root and the
erasure log, backed up daily. Its first deployment migrates the database before the server is created: the
server does not start while its database role is missing, and the migration creates the role. A release of `live` lets the
old server answer until the new one is ready, unless the new version would build a projection or a list index at its
first start: then the old server stops first, because what it commits after that build would be missing from it (#826,
[Server](components/Server.md)). Neither is the production environment of the design doc, which is not built yet.

The templates and scripts of both hold no identifier of a real environment (#654): the subscription id, the alert
address, the deploying service principal's id and the ids of live's Entra app registration and directory come from
the environment or from the git-ignored `infra/.env`
(`infra/env.example` shows the names), which `infra/env.sh` loads for `infra/dev/*.sh`, `infra/live/*.sh` and
`tools/publish-docs.sh`. A hoster's own server for `live` is described there too (#819): the e-invoice channels it must
have, further settings, the names of Key Vault secrets for its modules, and its Dockerfile. `infra/live/deploy.sh` checks
these against the template and passes them on; without them the environment is the one this repository describes.

## Known gaps

- `IAsyncReactor<TEvent>` and `IModuleBuilder.React(IAsyncReactor)` exist, and `AsyncReactorDispatch` can run them, but
  no host worker dispatches them and no module registers one; post-commit work is done by module workers with their
  own `EventSubscriber`.
- One kernel database for all tenants (#266, #37).
- `ReadModelProjector.RunAsync` exists but the host does not run it; read models catch up when read.
