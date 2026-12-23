# WebAssembly plugin host, signed packages and Rust plugin kit (#35)

**Goal.** Partner code runs in-process as WebAssembly through Extism (Wasmtime underneath) with the same extension hooks as trusted in-process .NET modules (design rule 6: *same contract, different trust level*).

**Status.** Implemented on branch `feat/35-wasm-plugin-host`.

**Issues.** #35 (depends on #34 and #22; incorporates the #640 `GetWithVersion` requirement and the #653 / #683 licensing decision).

**Design doc.** `docs/design/architecture.md` (*Extensibility and modules — Runtime, Packaging and distribution*, *Licence*).

## Decisions

1. **Runtime: `Extism.Sdk` 1.10.0 + `Extism.runtime.all` 1.13.0 (BSD-3-Clause).** Added to `Directory.Packages.props` and referenced by the new platform project `src/NewDay.Plugins/NewDay.Plugins.csproj`. `NewDay.Plugins` is a core platform project and references no business module (`NewDay.Modules.*`).
2. **Fresh instance per call.** Every plugin invocation creates a fresh instance from the compiled Wasm module and disposes it in `finally`. No plugin linear memory or globals survive between commands, and fuel usage is strictly deterministic across runs and replays (spike Q6).
3. **WASI off by default (Release 1).** Before handing bytes to Extism, the host parses the WebAssembly binary's import section (section 2) and refuses any module importing `wasi_snapshot_preview1` or `wasi_unstable` (`extensions.wasi-not-allowed`), as well as any unknown host import outside `extism:host/env` and our declared host functions (`extensions.unknown-import`). TypeScript/JS plugins requiring a deterministic WASI layer follow in #179.
4. **Limits and failure isolation.** Every call enforces a fuel limit (default 50,000,000 instructions), a memory cap in 64 KiB WebAssembly pages (default 256 = 16 MiB), a limit on the time the plugin runs (default 2 s, section 6), and cancellation. No .NET exception ever crosses the native FFI boundary (every host function wraps its body in a catch-all and records a failure sentinel on the per-call context). Every plugin failure maps to a stable typed error (`plugin.*`) and never crashes or poisons the host.
5. **Host read functions recorded into `IReadContext`.** Plugins read ERP state exclusively through host functions bridged to `IReadContext`:
   - `get_context()` — returns tenant, company, actor (`id`, `kind`), correlationId. **Never exposes `Provenance`** (design rule 7).
   - `read_stream({ category, key })` — delegates to `IReadContext.Get<TState>`, recording a `VersionRead`.
   - `read_stream_with_version({ category, key, expectedType? })` — delegates to `IReadContext.GetWithVersion<TState>`, returning `{ found, version, state }` and recording the exact same `VersionRead` (#640 parity with `GetWithVersionScenarios`).
   - `read_record_version({ category, key, version })` — delegates to `IReadContext.GetVersion<TState>`, recording the record's current version.
   - `report_progress(n)` — records diagnostic progress values (no state, no I/O).
   - **Least privilege:** Every `read_*` call checks that `category` is declared in the package manifest's `permissions.readCategories` and is not a forbidden internal/personal-data category (`person-data.*`, `extensions.*`, `identity.*`, `number-series`). Undeclared or unknown categories fail the call with a typed error without touching the store.
   - **Pass-through kernel exceptions:** If `IReadContext` throws `StreamNotLoadedException` (during a read-side rule session) or `OperationCanceledException`, the host function captures it on the call context, returns a sentinel to Wasm, and rethrows it in managed .NET after the native call returns.
6. **Money as canonical decimal strings.** `PluginJson` serializes all `decimal` values as invariant strings (`"100.00"`, `"1.005"`) and accepts either JSON strings or numbers when deserializing back to C# `decimal`, so plugins never suffer binary floating-point rounding drift (spike Q6).
7. **Same hooks through `ModuleCatalog`.** `IModuleBuilder` gains by-contract-name hook registration (`ValidateByName`, `DefaultByName`, `ContributeByName`, `ProvideByName`, `RuleByName`, `ReactByName`) resolved in a post-pass of `ModuleCatalog.Build`, plus optional defaulted-field ownership checks (`fields` on `Default` / `DefaultByName`). `WasmPluginModule : IPartnerModule` binds a verified signed extension package directly into `ModuleCatalog` for all five synchronous hook kinds:
   - **Validator** (`enforcing` refuses on errors or plugin failure; `advisory` attaches errors/failures as `StepResult.Warnings`).
   - **Defaulter** (returns patched command fields; cannot change `CommandId`; two modules claiming the same `(command, field)` fail at catalog build / install time).
   - **Contributor** (returns events its own package declares, or errors; cannot modify or remove handler events; plugin failure refuses the command).
   - **Provider** (exclusive or chained `ProviderSlot`, and named decision-rule providers `RuleProvider` per ADR 0041).
   - **Sync reactor** (returns follow-up commands with deterministic `CommandId`s).
8. **Signed packages (OCI-compatible bundle with Ed25519).** An extension package carries canonical UTF-8 `manifestJson`, raw `.wasm` bytes (SHA-256 digest and byte size verified against the manifest), and an Ed25519 signature over `manifestJson` verified against a configured `ExtensionTrustStore` using `BouncyCastle.Cryptography`. Unsigned, tampered, unknown-key, or WASI-importing packages are refused at install time.
9. **Install / uninstall commands (`extensions.install`, `extensions.uninstall`).** Offered by `ExtensionsModule : IModule` (tenant-level, person-only, `setup.admin` scope, simulatable). State lives in versioned kernel-style records `extensions.package/{tenant}:{id}` and `extensions.registry/{tenant}`. `extensions.install` verifies signature, digest, WASI-off, exports, permissions, and hook conflicts against installed packages and the catalog; `extensions.uninstall` removes the package from the active registry and marks its package record `uninstalled`. `record.restore-version` on `extensions.package` / `extensions.registry` is refused.
10. **Licence (#653 / #683).** The Rust partner plugin kit (`sdk/rust/newday-plugin-sdk`) lives in the repository under `AGPL-3.0-only` with the repository's Section 7 additional permission for WebAssembly plugins (no separate MIT fork). Reproducible `.wasm` fixtures are built with `--remap-path-prefix` so no local host path leaks into binaries (#655).

## Scenarios

### 1. Extism runtime, determinism and sandbox limits

- **WPH1 — Fresh instance per call prevents state leakage.** Given a Wasm plugin with a mutable global counter, when called three times in a row, then every call observes counter `1` (no state survives between calls).
- **WPH2 — Deterministic fuel limit.** Given a Wasm plugin with a runaway loop calling `report_progress` every 1,000 iterations and a fuel limit of `1_000_000`, when called five times in a row, then every call fails with `plugin.fuel-exhausted` at the exact same progress count.
- **WPH3 — Memory page limit.** Given a Wasm plugin allocating 8 MiB and a limit of `64` pages (4 MiB), when called, then it fails with `plugin.memory-limit` and the host remains healthy.
- **WPH4 — Wall-clock timeout.** Given a Wasm plugin with no fuel limit running an infinite loop and a timeout of `150 ms`, when called, then it fails with `plugin.timeout`.
- **WPH5 — Cancellation.** Given a Wasm plugin running a long loop and a `CancellationToken` cancelled after `50 ms`, when called, then it fails with `plugin.cancelled`.
- **WPH6 — Trap isolation.** Given a Wasm plugin that executes `unreachable`, when called 100 times in a row, then every call returns `plugin.trap`, no exception escapes, and subsequent valid calls succeed.
- **WPH7 — Host function exception isolation.** Given a host read callback that throws an unexpected exception, when the plugin calls `read_stream`, then the exception never crosses native FFI, the call returns `plugin.host-function-failed`, and the host stays alive.
- **WPH8 — Invalid / malformed plugin output.** Given a Wasm export returning invalid JSON or an incomplete validation object, when invoked as a validator, then the command is refused with `plugin.invalid-output`.
- **WPH9 — WASI-importing binary refused.** Given a Wasm binary whose import section imports `wasi_snapshot_preview1`, when verified or loaded with WASI off, then it is refused with `extensions.wasi-not-allowed`.
- **WPH10 — Unknown host import refused.** Given a Wasm binary importing an undeclared function from `env` or `extism:host/user`, when verified, then it is refused with `extensions.unknown-import`.

### 2. Host read functions, read set and `GetWithVersion` parity (#640)

- **WPH11 — `read_stream` records a `VersionRead`.** Given account `A1` at version 2, when a Wasm validator reads `toy.account/A1` via `read_stream`, then `StepResult.Reads` contains `toy.account/A1@2` and a concurrent commit to `A1` invalidates it in `ReadSet.FindChanged`.
- **WPH12 — `read_stream` on missing stream records version 0.** Given account `Z1` does not exist, when a Wasm hook calls `read_stream`, then it receives `{ found: false, state: null }` and `StepResult.Reads` contains `toy.account/Z1@0`.
- **WPH13 — `read_stream_with_version` returns committed event count.** Given account `A1` opened and deposited twice (3 events), when a Wasm hook reads `toy.account/A1` via `read_stream_with_version`, then it receives `{ found: true, version: 3, state: { balance: "125" ... } }` and records one `VersionRead` at version 3.
- **WPH14 — `read_stream_with_version` returns record save count.** Given versioned record `toy-version.card/K` saved 3 times, when read via `read_stream_with_version`, then it receives `{ found: true, version: 3, state: ... }` and records `VersionRead` at 3; a missing card receives `{ found: false, version: 0, state: null }` and records `@0`.
- **WPH15 — `read_stream_with_version` inside a multi-step plan sees overlay version and records committed version.** Given `A1` committed at version 1 and plan `[Deposit(A1, 5), ReadViaWasm(A1)]`, when simulated and executed, then step 1 observes version `2` and balance `"5"`, while `StepResult.Reads` records committed version `1`, `ObservedVersion = 2`, `PlanStep = 0`.
- **WPH16 — `read_stream` + `read_stream_with_version` on same stream records one `VersionRead`.** Given both calls in one hook execution for `toy.account/A1`, then `StepResult.Reads` holds a single `VersionRead` for `toy.account/A1`.
- **WPH17 — `read_stream_with_version` stale expected version refuses cleanly.** Given `A1` at version 2, when a Wasm validator checks `expectedVersion: 1`, then the command is refused with typed error and writes nothing; with `expectedVersion: 2` it succeeds.
- **WPH18 — `read_stream_with_version` wrong expected type fails call.** Given `read_stream_with_version` passes an `expectedType` that does not match the registered state type of the category, then the host fails the call with `plugin.host-function-failed` (never silently returns null).
- **WPH19 — `read_record_version` reads historical record version.** Given record `K` saved twice (`v1`, `v2`), when a Wasm hook calls `read_record_version(K, 1)`, then it receives `v1` and records current version `2` in the read set.
- **WPH20 — Least-privilege read categories enforced.** Given a manifest permitting only `["toy.account"]`, when the plugin calls `read_stream` for `toy.settings/default`, then the host refuses with `plugin.read-not-permitted` without reading the stream.
- **WPH21 — Provenance never reaches plugins (design rule 7).** Given a `CommandContext` with `Provenance("agent reason", sources)`, when a Wasm hook calls `get_context`, then the returned JSON has `tenantId`, `companyId`, `actor`, `correlationId` and zero `provenance` or `reason` fields.
- **WPH22 — Decimal money crosses boundary as exact string.** Given a command carrying `1.005m`, when serialized to a Wasm plugin and returned, then the plugin receives `"1.005"` (not binary float) and rounds `1 × 1.005` cleanly to `1.01`.

### 3. Extension hooks through `ModuleCatalog` (design rule 6)

- **WPH23 — Wasm validator (enforcing and advisory).**
  - Enforcing validator returning errors refuses the command before the handler runs; simulate and execute return identical results.
  - Enforcing validator that traps or exhausts fuel refuses the command with `plugin.trap` / `plugin.fuel-exhausted`.
  - Advisory validator returning errors (or failing) lets the command commit and attaches the errors to `StepResult.Warnings`.
- **WPH24 — Wasm defaulter and field conflict detection.**
  - Wasm defaulter fills empty fields on a command before validation and handler run; cannot alter `CommandId` (an attempt refuses with `plugin.invalid-output`).
  - Two modules (in-process or Wasm) claiming the same `(command, field)` fail `ModuleCatalog.Build` with a clear conflict message (#34 + #35).
- **WPH25 — Wasm contributor.**
  - Wasm contributor adds events its own package declares (or returns refusal errors) after the handler runs; cannot remove handler events; simulate and execute match. What else it returns: WPH43.
- **WPH26 — Wasm provider (exclusive, chained, and decision-rule provider).**
  - Wasm exclusive provider fills an exclusive `ProviderSlot`; a second provider fails `ModuleCatalog.Build`.
  - Wasm chained provider refines the previous value in registration order.
  - Wasm named `rule-provider` registers on a decision rule (ADR 0041) and runs when the company binds that rule with `rule-binding.set`.
- **WPH27 — Wasm sync reactor.**
  - Wasm sync reactor reacts to a committed/decided event and returns follow-up commands with deterministic `CommandId`s that execute in the same atomic plan (and appear in `simulate`).

- **Erratum #854 (22 Dec 2026): a follow-up is read as a command from outside.** A plugin is not trusted code, so what its
  sync reactor returns is read with the rules of a command sent over REST or MCP (`CommandReader`), before any of it runs.
  A follow-up that breaks them refuses the whole plan with `plugin.invalid-output` (args `plugin`, `function` and
  `command`), in simulate and execute alike, and nothing is written. What its defaulter makes of a command is held to the same
  (WPH39 to WPH41). An in-process module's hooks are trusted code and are not limited by this.
  - **WPH33** — the follow-up is an internal command (`[InternalCommand]`): rule `internal-command`.
  - **WPH34** — the follow-up's input names a member only the server fills (`[ServerFilled]`): rule `server-filled`, arg
    `member` (its JSON name). The error has no `field`: that would point into the command the person sent.
  - **WPH35** — the input has a member the command does not have: refused in the same way.
  - **WPH36** — an ordinary follow-up runs as before (WPH27), and an in-process reactor may still return an internal command.
  - **WPH38** — the follow-up is a command this server does not offer to a caller from outside: rule `command-offered`. A server
    offers the commands of its modules and partner modules, and those of the kernel that a module offers.
  - **WPH39** — the command is about approvals (`approval.*`, `notice.*`), the policy (`policy.*`), who may do what
    (`identity.*`), people's data (`person-data.*`), schedules (`schedule.*`), extensions (`extensions.*`), which rule decides
    (`rule-binding.*`), features and releases (`feature.*`, `release-ring.*`), custom fields (`schema.*`), archiving a company
    (`company.archive`, `company.unarchive`) or correcting its country (`company.set-country`, #1017): rule `reserved-command`, whether this server has the command or not. People and our
    own modules decide about these. As a follow-up it is refused as above; as the target of a defaulter see WPH37. No extension
    takes an id of these families (`extensions.invalid-manifest`). The other `company.*` commands (`company.create`,
    `company.open-fiscal-year` and the rest) stay open only because nothing has asked to close them, not because a plugin needs
    them. A test sorts every family of commands there is, and lists the commands of these one by one, so a new family or a new
    command of these fails until someone decides about it.
  - **WPH40** — a defaulter changes only the members its manifest claims (`fields`, compared without regard to case; rule
    `defaulter-field-claimed`), and none the server fills (rule `server-filled`), in every form it may answer in; args `command`
    and `member`. Members are compared by value, before and after it, so one given back as it was is no change, and one left out
    and one given as null are two. At install such an extension must name its members, and none the server fills:
    `extensions.invalid-manifest` (field `hooks`; rules `defaulter-fields-required` and `server-filled`).
  - **WPH41** — a value has no more decimals than its member takes (rule `scale`), and a partner command's fields are checked as
    over REST: a required one is there (`required`), none is null that may not be, and each has its kind and one of its options
    (`schema`). The same holds for what a defaulter writes; a value it did not change is not its to answer for. A plugin gets
    numbers as text and may send them so; a partner command is then stored with the number, as over REST.
  - **What a provider answers is read as strictly:** a member the answer needs that is left out or null, or a null item in a
    list, is `plugin.invalid-output` (args `plugin`, `function`). It holds in every slot, those of a decision rule and those whose
    answer a later provider may replace included.
  - **WPH42** — an approval that was stored before this rule and whose run makes a plugin return a follow-up the rule refuses is
    not approved: `approval.approve` answers `plugin.invalid-output`, nothing is written, and the approval stays pending until a
    person rejects it or the extension is corrected.
  - Unchanged: a command that only a person signed in now may run (`kernel.person-only-in-follow-up`) and a step-up command
    (`kernel.step-up-in-follow-up`) are refused as a follow-up of any reactor. For a plugin's, WPH38 and WPH39 come first: a
    governance command is `reserved-command` from a plugin and `kernel.governance-not-follow-up` from a module of ours.

- **Erratum #1012 (23 Dec 2026): a contributor adds events of its own package.** The design doc says that a contributor adds its
  own events and never changes the core's. A package's own events are those its manifest declares, so a package that brings hooks
  only adds none; it may still refuse the command. A contributor of our own modules is trusted code and is not limited by this.
  - **WPH43** — every event a contributor returns is one its package declares (rule `partner-owns-event`), and goes to the
    package's own stream category `{id}.log` (rule `partner-owns-category`), under a key made of the id of the command's company,
    a colon and a key of its own (rule `partner-company-isolation`). It is stored with the schema version its declaration has.
    Any other refuses the command with `plugin.invalid-output` (args `plugin`, `function` and `event`), in simulate and execute
    alike, and nothing is written. A manifest that declares an event outside its package's own name is refused when the package
    is checked (`extensions.invalid-manifest`, [WPM6](wasm-partner-modules.md)).
  - **WPH44** — the kernel asks the first two rules itself of everything a package writes, events and records, whatever the
    package declares and whichever hook it comes from (`kernel.reserved-stream`, as for a partner command's handler).
  - **WPH45** — the design doc names an extra ledger line as an example of what a contributor adds. For a package it is closed, as
    it has been: here the design doc and the code differ, and this erratum changes neither. A package's contributor returns events
    and errors; journal entries and records in its answer are ignored, like anything else there. A contributor of our own modules
    may add both.

### 4. Signed packages and `extensions.install` / `extensions.uninstall`

- **WPH28 — Valid Ed25519 signed package installs cleanly (simulate = execute).** Given a package signed by a trusted key in `ExtensionTrustStore` and a person actor, when `extensions.install` is simulated then executed, then simulate returns the exact same saved records and writes nothing; execute saves `extensions.package/{tenant}:{id}` and adds the extension to `extensions.registry/{tenant}`.
- **WPH29 — Unsigned, tampered manifest, tampered Wasm, or unknown key refused.**
  - Missing/empty signature → `extensions.unsigned-package`.
  - Unknown `keyId` → `extensions.untrusted-key`.
  - Modified `manifestJson` after signing → `extensions.invalid-signature`.
  - Modified `.wasm` bytes after manifest digest → `extensions.digest-mismatch`.
- **WPH30 — Install-time hook conflict detection.**
  - Installing the same extension ID twice → `extensions.already-installed`.
  - Installing a package declaring a Wasm export that does not exist in the binary → `extensions.missing-export`.
  - Installing a package whose defaulter claims a `(command, field)` already claimed by an installed extension → `extensions.defaulter-field-conflict`.
  - Installing a package filling an exclusive slot already filled by an installed extension or core module → `extensions.slot-conflict`.
  - Installing a package requesting a forbidden read category (`personal-data.*`) → `extensions.forbidden-category`.
  - **WPH37 (erratum, 22 Dec 2026)** — installing a package with a defaulter on a command WPH39 reserves →
    `extensions.defaulter-not-allowed` (field `hooks`, rule `reserved-command`, arg `command`). The person who installs is told,
    not the server at its next start. A package that is refused when it is mounted is not loaded; what the server itself does then
    is #968. The governance commands among them (`policy.update`, `approval.approve`, `approval.reject`, `notice.dismiss`) take no
    defaulter of our own modules either: they run exactly as they were sent ([policy-engine](slice-4/policy-engine.md) decision 18,
    #921).
- **WPH31 — Person-only and `extensions.uninstall`.**
  - Agent calling `extensions.install` or `extensions.uninstall` is refused (`extensions.person-required`).
  - `extensions.uninstall` removes an installed extension from `extensions.registry/{tenant}`, marks `extensions.package/{tenant}:{id}` uninstalled, and frees its slots/fields so another extension can claim them. Uninstalling a missing extension refuses with `extensions.not-installed`.
  - `record.restore-version` on `extensions.package` or `extensions.registry` is refused (`extensions.restore-not-supported`).
- **WPH32 — Reproducible Rust fixture without host path leakage (#655).** Committed `.wasm` test fixtures built with `sdk/rust/newday-plugin-sdk` contain no local machine/user paths (`C:\Users\`, `/Users/`, `/home/`).

### 5. Faults of the platform inside a plugin's read (#1026)

*Erratum to WPH7.* A host read can fail for a reason that is not the plugin's: the database fails or does not answer in
time, a person's key is lost, or the call is cancelled. Such a fault comes out of the plugin call as it is, so it is retried
and reported like the same fault in one of our own modules, and nobody is told to repair an extension that did nothing
wrong. It still never crosses the native boundary: the host keeps it and throws it again after the call. Every other failure
of a read stays `plugin.host-function-failed`. The same holds for a
plugin's decision rule ([rule-bindings](rule-bindings.md) RB46, #1044). A read that is slow but is
answered is section 6.

- **WPH46 — A fault of the platform stays what it is.** Given a read (`read_stream`, `read_stream_with_version`, `read_record_version`) that meets a database error, a timeout, a lost key or a cancellation, when the plugin calls it, then the same exception comes out of the call and the host stays alive. A later read of the same call is answered as not found without asking the store.
- **WPH47 — A read the plugin asks wrongly stays its error.** Given a category that is not declared or an empty key, when the plugin reads it, then `plugin.read-not-permitted` or `plugin.host-function-failed`, as before. A pattern that takes too long to match (`RegexMatchTimeoutException`) is no fault of the platform either.
- **WPH48 — Through the kernel.** Given a plugin's validator, enforcing or advisory, whose read meets a fault of the platform, when the command is simulated or executed, then the same exception leaves the kernel, never a refusal or a warning, and nothing is written; the same plan sent again when the fault is gone commits.

### 6. The time limit is the plugin's own (#1046)

*Erratum to decision 4, 23 Dec 2026.* The time limit counts the time that the plugin runs. Its clock stands still while the
store answers a read. Everything else that the host does for the plugin counts. So a slow database no longer looks like a
fault of the extension.

- **The store's time.** The store may take 30 s for all reads of one call together, as long as one statement of the database
  may take. No manifest changes this (`PluginLimits.StoreTime`). After it the call ends with a fault of the platform, as in
  section 5, and the store is not asked again. A read that is under way is not cut off.
- **The end of a call.** Once the plugin's function has been called, its run ends after the limit and these 30 s at the latest,
  whatever it does. A call that runs twice (see *Other calls*) can take its limit twice; the 30 s are for both runs together.
  Whether a plugin may run code before its function is called is open (#1079).
- **Other calls.** No call ends because another call of the same plugin was stopped. So an error counts at once only when it
  tells what the call itself did: its time, fuel or memory is used up, its caller cancelled it, or it read what it may not.
  After any other error the function runs once more, on an engine that no other call uses, and that answer counts. So a plugin
  that fails by itself runs twice, and a person sees the error of its second run. One that never ends still gets
  `plugin.timeout`. At most four calls of a plugin run again at the same time. One that finds no turn in what is left of its
  30 s ends with a fault of the platform.
- **Fuel and memory** are as before, for each run: the second run has all of its own. A stream that both runs read is one read
  of the command.

- **WPH49 — A slow store is not a slow plugin.** Given a plugin with a limit of 1 s and a store that takes 1.5 s to answer, when the plugin reads (`read_stream`, `read_stream_with_version`, `read_record_version`), then it gets the answer and the call succeeds. Through the kernel, the command is decided.
- **WPH50 — The plugin's own time still ends it.** Given a limit of 1 s, when the plugin never ends after a slow read, reads without end from a store that answers at once, or reads a state that takes longer than the limit to write as JSON, then `plugin.timeout` when its own time is used up. A call that is cancelled during a read gives `plugin.cancelled`. A read that was refused before the time was over stays the answer (`plugin.read-not-permitted`).
- **WPH51 — The store has a limit too, and every call ends.** Given a store that takes too long for all reads of a call together, then a `TimeoutException` comes out of the call, and the store is not asked again. Given a call whose time is over before the runtime listens to a stop, then it still ends with `plugin.timeout`.
- **WPH52 — No call ends because another one was stopped.** Given two calls of one plugin, for two tenants, when one is stopped, by the host or by the runtime itself, while the other waits for the store or is being set up, then the other one is answered, after two runs at most. A plugin that never ends still gets `plugin.timeout`. Given a plugin that fails by itself, then it runs twice, and the error is that of the second run, which has all of its own fuel; a stream that both runs read is recorded once. One that used up its fuel or its memory runs once. Given eight calls that have to run again, then at most four do so at the same time. A call that gets no turn in time ends with a `TimeoutException`.
