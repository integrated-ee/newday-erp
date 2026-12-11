# Signing, packaging & CLI reference (`newday-plugin`)

`tools/NewDay.PluginCli` (`newday-plugin`) provides local key generation, package signing, offline verification and a Wasmtime/Extism scenario test runner.

## Commands

### `keygen`

Generates an Ed25519 signing keypair (Base64 raw 32-byte keys):

```bash
dotnet run --project tools/NewDay.PluginCli -- keygen --key-id partner-key-1 --out ./keys
```

### `pack`

Computes the SHA-256 digest and byte size of the `.wasm` binary, optionally merges the embedded deterministic WASI shim (`--merge-wasi`), signs the canonical manifest JSON with Ed25519, and outputs an install-ready bundle JSON:

```bash
dotnet run --project tools/NewDay.PluginCli -- pack \
  --manifest manifest.json \
  --wasm plugin.wasm \
  --key ./keys/partner-key-1.private.b64 \
  --key-id partner-key-1 \
  --out dist/plugin.bundle.json \
  [--merge-wasi]
```

### `verify`

Runs full offline `ExtensionPackageVerifier.Verify` checks (Ed25519 signature, trust store, manifest schema, SHA-256 digest, import allow-list, WASI-off, declared hook/command exports):

```bash
dotnet run --project tools/NewDay.PluginCli -- verify \
  --bundle dist/plugin.bundle.json \
  --public-key ./keys/partner-key-1.public.b64 \
  --key-id partner-key-1
```

### `test`

Runs a JSON scenario file against your compiled `.wasm` binary on the real `WasmPluginHost` (Wasmtime + Extism + instruction fuel + deterministic WASI clock/random):

```json
{
  "readCategories": ["acme.quality.inspection"],
  "fuel": 200000000,
  "cases": [
    {
      "name": "Creates draft inspection",
      "function": "create_inspection",
      "clockIso": "2026-06-15T10:30:00Z",
      "commandId": "11111111-2222-3333-4444-555555555555",
      "input": {
        "command": "acme.quality.create-inspection",
        "input": { "id": "QI-1", "itemCode": "STEEL-1", "lotNo": "LOT-1", "inspector": "Mati", "passThreshold": "80.00" }
      },
      "expectSucceeded": true,
      "expectOutputContains": ["\"status\":\"draft\""],
      "expectReplayIdentical": true
    }
  ]
}
```

```bash
dotnet run --project tools/NewDay.PluginCli -- test --wasm plugin.wasm --scenario scenario.json
```
