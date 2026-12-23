# Plugins (`src/NewDay.Plugins`)

> WebAssembly plugin host on Extism (Wasmtime underneath), Ed25519 signed extension packages, install-time
> verification and hook bridges onto the kernel `ModuleCatalog` (design rule 6: same contract, different trust level).
> Platform project: knows no business module (`NewDay.Modules.*`) and no country. Depends on
> [Kernel.Abstractions](Kernel.Abstractions.md), [Kernel](Kernel.md), `Extism.Sdk`, `Extism.runtime.all` and
> `BouncyCastle.Cryptography`.

**Specs:** [wasm-plugin-host](../../specs/wasm-plugin-host.md) (#35), [wasm-partner-modules](../../specs/wasm-partner-modules.md) (#552), [ui-extensions](../../specs/ui-extensions.md) (#553), [deterministic-wasi](../../specs/deterministic-wasi.md) (#179), [partner-sdk](../../specs/partner-sdk.md) (#127).
**Design doc:** [architecture — Extensibility and modules](../../design/architecture.md) (*Runtime*, *Packaging and distribution*, *Licence*).
**Partner kits & CLI:** `sdk/rust/newday-plugin-sdk` (with `testing::MockHost`), `sdk/ts/newday-plugin-sdk` (exact `Decimal` + `createMockHost`), `sdk/templates/`, `tools/NewDay.PluginCli` (`keygen`, `pack`, `verify`, `test`), and [Partner SDK docs](../../partner-sdk/index.md) (AGPL-3.0-only with Section 7 additional permission for Wasm plugins; #653, #683, #127).

## Concepts

- **Host runtime (`WasmPluginHost`):** compiles verified `.wasm` bytes once via `Extism.Sdk.CompiledPlugin` and
  creates a **fresh instance per call** (disposed in `finally`), guaranteeing zero state leakage and deterministic
  instruction fuel counts across runs and replays. Enforces `PluginLimits` (fuel, memory pages, the plugin's own running time,
  cancellation) and catches all host-function exceptions so no managed exception ever crosses the native FFI boundary.
  Faults of the platform (`PlatformFaults`: `StreamNotLoadedException`, `OperationCanceledException`, a database error or
  timeout, a lost key (#1026), and since #318 `PlanFootprintExceededException`, so a plugin's read past the plan footprint
  limit gives the kernel's `kernel.plan-too-large`, spec period-close PC92) are captured on the per-call context and rethrown in managed code
  after leaving native FFI; once one is kept, later reads of the same call are answered as not found without asking the store.
- **The time of a call (#1046, spec WPH49 to WPH52):** the plugin's clock (`CallTime`) stands still while the store answers a read,
  and only then. The store has `PluginLimits.StoreTime` (30 s) for all reads of one call together; past it a `TimeoutException`
  leaves the call as a fault of the platform. The runtime's own timeout is the plugin's limit and the store's time together, so
  it ends a run that nothing else ended. The plugin's clock is a .NET timer, which needs a free thread of the thread pool: when
  none is free, it comes late, and the runtime's timeout is the last end.
- **A second run (#1046, spec WPH52):** no call ends because another one was stopped. An error counts at once only when it tells
  what the call itself did: `plugin.timeout`, `plugin.cancelled`, `plugin.read-not-permitted`, and `plugin.fuel-exhausted` or
  `plugin.memory-limit` in the runtime's own words. After any other the function runs once more, on a spare engine that no other
  call uses, and that answer counts, so a plugin that fails by itself runs twice. Each run has all of its own fuel, and a stream
  that both runs read is in the command's reads once. A plugin has at most four spare engines. They are made when they are first
  needed and stay until the host is disposed; one whose run was stopped or ended with a fault of the platform is replaced.
- **Host functions (`extism:host/user`):**
  - `get_context` — tenant, company, actor and correlation id; never exposes `Provenance` (design rule 7).
  - `read_stream` — delegates to `IReadContext.Get<TState>`, recording a `VersionRead`.
  - `read_stream_with_version` — delegates to `IReadContext.GetWithVersion<TState>` (#640 parity), recording the same `VersionRead`.
  - `read_record_version` — delegates to `IReadContext.GetVersion<TState>`.
  - `report_progress` — diagnostic progress markers for deterministic fuel testing.
  - `wasi_clock_time_ns` & `wasi_random_seed` (#179) — command-supplied UTC nanoseconds and SHA-256 derived PRNG seed
    backing the embedded deterministic WASI shim (`sdk/wasi/deterministic-wasi.wat` → `deterministic_wasi.wasm`).
    Merged at install time via `IDeterministicWasiMerger` (`BinaryenWasiMerger`) so TypeScript/JS plugins run with
    `WithWasi = false`, zero real clock/randomness/filesystem access, and identical results and fuel on replay.
  - Least-privilege enforcement: every `read_*` call verifies that the requested category is listed in the manifest's
    `permissions.readCategories` and is not a protected category (`person-data.*`, `extensions.*`, `identity.*`,
    `number-series`).
- **Money serialization (`PluginJson`):** every `decimal` crosses the Wasm boundary as an invariant string (e.g.
  `"1.005"`), never a JSON binary float; deserialization accepts strings or numbers.
- **Signed packages (`ExtensionPackageManifest`, `ExtensionSigner`, `ExtensionTrustStore`, `ExtensionPackageVerifier`):**
  OCI-compatible canonical manifest JSON + `.wasm` binary (SHA-256 digest and byte size verified) + detached Ed25519
  signature verified against `ExtensionTrustStore`. `WasmBinaryInspector` parses WebAssembly section 2 (imports) and
  section 7 (exports) before compilation, refusing WASI imports (`extensions.wasi-not-allowed`), unknown host imports
  (`extensions.unknown-import`) and missing hook exports (`extensions.missing-export`). A `Provider` or `RuleProvider` hook on a slot
  only the host fills (`HostSlots`, `company.member`) is refused with `extensions.invalid-manifest`, rule `slot-host-only`
  ([inventory](../../specs/inventory.md) erratum #945), so it holds offline, at install and when the server mounts a package.
- **Hook bridge (`WasmPluginModule`):** mounts a verified package into `ModuleCatalog` as an `IPartnerModule`, supporting
  enforcing and advisory validators, defaulters, contributors, exclusive/chained providers, named decision-rule providers
  (ADR 0041) and sync reactors.
- **A sync reactor's follow-ups (`PluginCommandReader.Read`, #854):** each is read as a command from outside, before any of
  them runs. Refused with `plugin.invalid-output` (args `plugin`, `function`, `command`, `member`; no field, which would
  point into the command the person sent), by the first of these rules it breaks: `reserved-command` (below);
  `internal-command`; `command-offered`, a command the server offers to nobody outside (`ICatalogTypeLookup.IsOffered`);
  `server-filled`, a member only the server fills; `schema`, what is not in the command's schema: an unknown, repeated or
  differently cased member, a missing or null one, an enum's number; `scale`, more decimals than the member takes, wherever it
  is in the command (the kernel's `TypedJson` walks the JSON along the type). The command needs an id of its own (`command-id-required`,
  `client-ids-not-version-8`). `PluginJson.CommandOptions` are the options; a decimal may still be a string. A partner
  command names only the fields its manifest declares, each once, and its values are checked by what the API's reader checks
  them with (`CommandInputChecks`: `required`, `schema`, `scale`); a number sent as text is stored as the number. An
  in-process module's reactor is trusted code and is not read so.
- **A defaulter's changes (`PluginCommandReader.ReadDefaulted`, #854):** whatever form it answers in (`patch`, `command`, the
  command itself), the command before and after it is compared member by member, by value. It may change only the members its
  `Fields` claim (rule `defaulter-field-claimed`), none the server fills (`server-filled`) and never the id; what it writes is
  read as strictly as a follow-up. An `Optional` member left out reaches the plugin left out and stays so (`PluginJson` writes
  such members as the kernel does).
- **A contributor's events (`WasmPluginModule.RunContributor`, #1012):** each is one the package's manifest declares
  (`partner-owns-event`) and goes to the package's own `{moduleId}.log` (`partner-owns-category`), under the key
  `{companyId}:<key>` of the command's company (`partner-company-isolation`). It is stored with the schema version the manifest
  declares. Any other refuses the command with `plugin.invalid-output` (args `plugin`, `function`, `event`). It may also return
  errors, which refuse the command; journal entries and records in an answer are ignored. The package is an `IPartnerModule`, so
  the kernel asks the first two rules again of everything it writes.
- **Reserved commands (`ReservedCommands`, #854):** no extension sends, or has a defaulter on, a command of the families
  `approval.`, `notice.`, `policy.`, `identity.`, `person-data.`, `schedule.`, `extensions.`, `rule-binding.`, `feature.`,
  `release-ring.` and `schema.`, nor `company.archive`, `company.unarchive` and `company.set-country`, and none has an id of these families.
  `ExtensionPackageVerifier` checks the manifest (`extensions.defaulter-not-allowed`), so it holds offline, at install and when
  the server mounts a package. `PluginCommandsTests` sorts every family of commands of the shipped server and lists the commands
  of these (and of `company.`) one by one; a new family or command fails until someone decides about it.
- **A provider's answer** is read with `PluginJson.AnswerOptions`: a member the answer needs that is left out or null, and a null
  item in a list, is `plugin.invalid-output` in every slot. A chained provider keeps what others reported where the slot asks it
  (#909): the kernel refuses the command otherwise and names the plugin ([Kernel](Kernel.md#extension-points)).
- **Partner modules (`PartnerManifest.cs`, `WasmPluginModule.Partner.cs`, #552):** a signed Wasm package can also declare
  its own versioned records (with sequential schema migrations upcast automatically on read in `WasmPluginHost`),
  commands, events and OAuth scopes under the `{manifest.Id}.` namespace. `WasmPluginModule` registers each record's
  `RecordDirectory`, `RecordRead`, `Query`, generated grid `View` and `{moduleId}.log` audit-index projection, and routes
  partner commands into the Wasm handler while enforcing stream category ownership in `PlanRunner`.

## Streams, records and commands (`ExtensionsModule`)

- **Records:** `extensions.package/{tenant}:{extensionId}` (`InstalledExtensionState`) and `extensions.registry/{tenant}`
  (`ExtensionRegistryState`). `record.restore-version` on either category is refused (`extensions.restore-not-supported`).
- **Commands (tenant-level, person-only, `setup.admin`):**
  - `extensions.install` (`InstallExtension`) — verifies Ed25519 signature, digest, WASI-off, exports, permissions,
    compile probe and hook conflicts; simulatable with zero side effects. A defaulter names the members it fills in, none
    of them one the server fills (`extensions.invalid-manifest`, rules `defaulter-fields-required` and `server-filled`), and is
    not on a reserved command (WPH37).
  - `extensions.uninstall` (`UninstallExtension`) — marks package uninstalled and removes its active slot/field claims.
  - `extensions.set-ui-extension` (`SetUiExtension`) & `extensions.remove-ui-extension` (`RemoveUiExtension`, #553) —
    person-only audited commands storing per-company UI layout overrides in `extensions.ui/{company}:{targetKind}:{targetId}`
    (guarded against `record.restore-version`). Signed partner manifests can also declare `recordExtensions` and
    `viewExtensions` mounted automatically onto `ModuleCatalog`.
