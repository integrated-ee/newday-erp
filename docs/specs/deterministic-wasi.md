# Spec: Deterministic WASI layer for TypeScript / JavaScript plugins (#179)

## Goal

Enable TypeScript / JavaScript partner plugins compiled with `extism-js` (QuickJS) to run inside New Day ERP's WebAssembly sandbox without breaking replay determinism, fuel determinism or sandbox isolation (design rule 2: deterministic pure core).

Raw WASI is never enabled in Wasmtime (`WithWasi = false` always). Instead, a small deterministic WASI shim (`sdk/wasi/deterministic-wasi.wat` → `deterministic_wasi.wasm`) is merged into the partner's `.wasm` binary at install time (or build time via `wasm-merge`), resolving every allowed `wasi_snapshot_preview1` import into pure, deterministic Wasm backed by command-supplied host values.

## Requirements

- **DW1 (Deterministic WASI shim):** `sdk/wasi/deterministic-wasi.wat` compiles to `deterministic_wasi.wasm` (embedded in `NewDay.Plugins`) and implements only safe `wasi_snapshot_preview1` functions:
  - `clock_time_get` → writes exact command-supplied UTC nanoseconds from `extism:host/user.wasi_clock_time_ns` (never host wall clock).
  - `clock_res_get` → writes fixed `1_000_000` ns (1 ms).
  - `random_get` → deterministic SplitMix64 PRNG seeded lazily per call from `extism:host/user.wasi_random_seed` (derived from `SHA256(tenant, company, commandId)`).
  - `environ_sizes_get`, `environ_get`, `args_sizes_get`, `args_get` → empty (0 entries; no host env/argv leak).
  - `fd_fdstat_get`, `fd_write`, `fd_close` → stdout (1) and stderr (2) succeed and discard output; all other descriptors return `EBADF` (8).
  - `fd_read`, `fd_seek`, `fd_prestat_get`, `fd_prestat_dir_name` → always return `EBADF` (8) (no filesystem access).
  - `sched_yield` → returns `0`.
  - `proc_exit` → executes `unreachable` (caught by `WasmPluginHost` as `plugin.trap`).
- **DW2 (Zero WASI imports at runtime):** After merging with `wasm-merge`, the plugin binary contains zero `wasi_snapshot_preview1` or `wasi_unstable` imports and executes in `WasmPluginHost` with `WithWasi = false`.
- **DW3 (Raw WASI still rejected):** Unmerged WASI plugins are still refused by `ExtensionPackageVerifier` (`extensions.wasi-not-allowed`). Only the install-time merge path in `ExtensionsModule` accepts `wasm.requiresWasi = true` when an `IDeterministicWasiMerger` is configured, and rejects any WASI import outside `DeterministicWasiLayer.SupportedWasiFunctions` (e.g. `path_open`, `sock_accept`, `wasi_unstable`).
- **DW4 (Command-supplied determinism):** `WasmCallDeterminism` supplies `ClockTimeNs` (derived from command date/timestamp or fixed epoch `2000-01-01T00:00:00Z`, never `DateTimeOffset.UtcNow`) and `RandomSeed` (derived from `CommandId`, never OS RNG).
- **DW5 (JS validator parity & replay determinism):** A compiled `extism-js` validator plugin (`sdk/ts/examples/invoice-guard-js/`) runs under the deterministic WASI layer and produces bit-for-bit identical outputs, clock values, random values and instruction fuel counts across repeated runs and replays.
