# Spec: Partner SDK and developer docs (#127)

## Goal

Provide everything an external partner needs to build, unit-test, package, sign, locally verify/simulate, and install a New Day ERP WebAssembly plugin or partner module — in Rust or TypeScript/JavaScript — backed by clear developer documentation.

## Licence note (#653, #683)

New Day ERP's partner plugin kits (`sdk/rust/newday-plugin-sdk`, `sdk/ts/newday-plugin-sdk`, `sdk/wasi`, `sdk/templates`) are licensed under **AGPL-3.0-only with New Day ERP's Section 7 additional permission for WebAssembly plugins**: any WebAssembly plugin that interacts with New Day ERP solely through the published WebAssembly plugin interface (host functions, plugin kits and generated contract types) may be distributed under any licence, including proprietary commercial licences.

## Requirements

- **PSDK1 (Rust plugin kit & local unit-test harness):** `sdk/rust/newday-plugin-sdk` provides exact string `Decimal` math, typed hook DTOs (`CommandHookInput`, `ValidationResponse`, `TypedError`, `PluginContext`), host bindings and a `testing::MockHost` trait/harness runnable natively under `cargo test` without compiling to Wasm or starting the ERP server.
- **PSDK2 (TypeScript / JavaScript plugin kit & mock host):** `sdk/ts/newday-plugin-sdk` provides exact arbitrary-scale `Decimal`, typed `.d.ts` definitions, Extism host wrapper (`createExtismHost`) and an in-memory `createMockHost()` unit-test harness runnable in Node.
- **PSDK3 (Starter templates):** `sdk/templates/` ships ready-to-copy templates for:
  - `rust-validator` (command validator hook),
  - `rust-partner-module` (own record, command, event and UI extension),
  - `ts-validator` (TypeScript/JS validator targeting `extism-js` + deterministic WASI).
- **PSDK4 (Packaging, signing & verification CLI — `tools/NewDay.PluginCli`):**
  - `keygen --key-id <id> --out <dir>` generates Ed25519 keypairs.
  - `pack --manifest <path> --wasm <path> --key <key-file> --out <bundle.json> [--merge-wasi]` computes SHA-256 digest & size (optionally merging the deterministic WASI shim via `BinaryenWasiMerger`), signs canonical manifest JSON with Ed25519, and outputs an install-ready bundle JSON.
  - `verify --bundle <bundle.json> --public-key <pub-key-file> --key-id <id>` runs full offline `ExtensionPackageVerifier.Verify` checks.
- **PSDK5 (Local Wasm scenario test runner — `NewDay.PluginCli test`):**
  - `test --wasm <path> --scenario <scenario.json> [--read-categories a,b]` executes one or more JSON scenario cases against the compiled `.wasm` on the real `WasmPluginHost` (Wasmtime + Extism + fuel limit + deterministic WASI clock/random), seeding mocked stream states, asserting success/refusal, output assertions, and optional replay determinism (`expectReplayIdentical`).
- **PSDK6 (Developer documentation site):** `docs/partner-sdk/` documents quickstarts (Rust & TypeScript), partner modules, UI extensions, signing/packaging/CLI, testing & replay determinism, and licensing, linked from `docs/index.md` for MkDocs.
- **PSDK7 (End-to-end sample flow):** Automated tests prove a sample partner plugin builds, passes native unit tests (`cargo test` / Node test), packs and signs via `NewDay.PluginCli`, passes offline `verify` and local `test` scenarios (including replay determinism), and installs cleanly via `extensions.install` into New Day ERP!
