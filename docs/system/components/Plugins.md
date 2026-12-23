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
  instruction fuel counts across runs and replays. Enforces `PluginLimits` (fuel, memory pages, wall-clock timeout,
  cancellation) and catches all host-function exceptions so no managed exception ever crosses the native FFI boundary.
  Faults of the platform (`PlatformFaults`: `StreamNotLoadedException`, `OperationCanceledException`, a database error or
  timeout, a lost key (#1026), and since #318 `PlanFootprintExceededException`, so a plugin's read past the plan footprint
  limit gives the kernel's `kernel.plan-too-large`, spec period-close PC92) are captured on the per-call context and rethrown in managed code
  after leaving native FFI; once one is kept, later reads of the same call are answered as not found without asking the store.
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
- **Hook bridge (`WasmPluginModule`):** mounts a verified package into `ModuleCatalog` as an `IModule`, supporting
  enforcing and advisory validators, defaulters (with field ownership conflict checks and `CommandId` immutability),
  contributors, exclusive/chained providers, named decision-rule providers (ADR 0041) and sync reactors.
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
    compile probe and hook conflicts; simulatable with zero side effects.
  - `extensions.uninstall` (`UninstallExtension`) — marks package uninstalled and removes its active slot/field claims.
  - `extensions.set-ui-extension` (`SetUiExtension`) & `extensions.remove-ui-extension` (`RemoveUiExtension`, #553) —
    person-only audited commands storing per-company UI layout overrides in `extensions.ui/{company}:{targetKind}:{targetId}`
    (guarded against `record.restore-version`). Signed partner manifests can also declare `recordExtensions` and
    `viewExtensions` mounted automatically onto `ModuleCatalog`.
