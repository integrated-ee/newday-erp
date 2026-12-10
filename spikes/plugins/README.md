# Plugin and policy spike (Q6, Q7)

Throwaway code that answers kernel spike questions Q6 (Extism from .NET) and Q7 (CEL or JsonLogic).
Plan: [`docs/spikes/kernel-spike.md`](../../docs/spikes/kernel-spike.md).
Results: [`docs/spikes/results/q6-q7-extism-policy.md`](../../docs/spikes/results/q6-q7-extism-policy.md).

## Run

```
dotnet test PluginSpike.slnx
dotnet run -c Release --project src/PluginSpike.Bench -- all      # or: plugins | policy
```

Tests and the bench need only the .NET SDK: they load the committed plugins in `wasm/`.

## Layout

| Path | What it holds |
| --- | --- |
| `src/PluginSpike.Host` | `PluginHost`: Extism host with fuel, memory and time limits, WASI off by default, the `read_party` host function that records reads, and typed errors. The 2 KB sales invoice command |
| `src/PluginSpike.Policy` | Command records, JSON Schemas generated from them, the policy engine, CEL (Cel.NET) and JsonLogic (json-everything) behind one interface, our JsonLogic schema checker, the design doc's policy examples |
| `src/PluginSpike.Bench` | Latency, throughput and fuel measurements; prints the tables used in the results |
| `tests/PluginSpike.Tests` | Fuel determinism, limits, traps and other failures, host-function read recording, validator agreement (Rust vs JS), every policy example in both languages, type checks |
| `plugins/rust` | `validator` (sales invoice validator) and `chaos` (runaway loops, traps, allocation, spoofed errors, global state) |
| `plugins/js` | The same validator for the Extism JS PDK |
| `wasm/` | The committed builds, with `SHA256SUMS` |

## Rebuilding the plugins

`bash plugins/build.sh` rebuilds `wasm/`. It needs Rust with the `wasm32-unknown-unknown` target,
`extism-js` 1.x and binaryen on `PATH`. On Windows without Visual Studio, install Rust with the GNU
host (`rustup-init -y --default-host x86_64-pc-windows-gnu --target wasm32-unknown-unknown`).
The JS build is not reproducible (the hash changes on every build); the Rust build is.
The Rust builds hold no folder of the build machine: `build.sh` maps the cargo home and the
source folder to fixed names (`/cargo`, `/plugins`). On Windows the rest of a mapped path keeps
its backslashes, so a build made on Windows differs from one made on macOS or Linux. The script
fails if a build still holds a home folder.
Rebuilding with another Rust version can change the fuel numbers pinned in `LimitTests`.
