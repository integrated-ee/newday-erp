# Quickstart: TypeScript / JavaScript plugins

TypeScript and JavaScript plugins compile via `extism-js` (QuickJS) and run on New Day ERP through the **Deterministic WASI layer** ([spec](../specs/deterministic-wasi.md), #179):

- `Date.now()` / `clock_time_get` returns the exact **command-supplied timestamp** (never host wall-clock time).
- `random_get` uses a per-call deterministic SplitMix64 PRNG seeded from `CommandId`.
- Filesystem, sockets and host environment variables are unavailable (`EBADF` / empty).
- After merging `sdk/wasi/deterministic_wasi.wasm`, the plugin has **zero WASI imports** and executes with `WithWasi = false`.

## Prerequisites

- Node.js 20+
- `extism-js` 1.x and Binaryen (`wasm-merge`) on `PATH`

## 1. Use `@newdayerp/plugin-sdk` for exact decimals & local unit tests

```js
const { Decimal, typedError, validationResult, createMockHost } = require("@newdayerp/plugin-sdk");

const total = Decimal.parse("3").mul("19.99").roundHalfAway(2); // "59.97"
```

Run native SDK tests:

```bash
node sdk/ts/newday-plugin-sdk/test.mjs
```

## 2. Bundle, compile with `extism-js`, and merge the deterministic WASI shim

Start from `sdk/templates/ts-validator/` (or `sdk/ts/examples/invoice-guard-js/`). Because QuickJS (`extism-js`) compiles a single JS entry file and does not resolve `node_modules` at runtime, bundle any `require(...)` imports (such as `@newdayerp/plugin-sdk`) first with `esbuild`:

```bash
# 1. Bundle CommonJS entry + @newdayerp/plugin-sdk into a single file
npx esbuild src/index.js --bundle --platform=neutral --format=cjs --outfile=dist/bundle.js

# 2. Compile bundled JS to raw Wasm with extism-js
extism-js dist/bundle.js -i src/index.d.ts -o dist/raw.wasm

# 3. Merge deterministic WASI shim, verify zero WASI imports, and sign
dotnet run --project tools/NewDay.PluginCli -- pack \
  --manifest manifest.template.json \
  --wasm dist/raw.wasm \
  --key ./keys/partner-key-1.private.b64 \
  --key-id partner-key-1 \
  --merge-wasi \
  --out dist/ts-validator.bundle.json
```

Passing `--merge-wasi` runs Binaryen `wasm-merge` against the embedded `deterministic_wasi.wasm`, sets `requiresWasi: false`, verifies zero WASI imports remain, and signs the bundle. Alternatively, hosts configured with `IDeterministicWasiMerger` can merge signed `requiresWasi: true` packages automatically during `extensions.install`.
