# Quickstart: Rust plugins

Rust compiles directly to `wasm32-unknown-unknown` with **WASI off** (`requiresWasi: false`), giving the smallest binaries (~100–250 KB) and fastest startup.

## Prerequisites

- Rust toolchain (`rustup target add wasm32-unknown-unknown`)
- .NET 10 SDK (for `newday-plugin` CLI local testing, packaging and signing)

## 1. Start from a template

Copy `sdk/templates/rust-validator/` (or `sdk/templates/rust-partner-module/` for a full module). Implement your business logic against the `PluginHost` trait so you can run native unit tests with `MockHost`:

```rust
use newday_plugin_sdk::{Decimal, PluginHost, TypedError, ValidationResponse};

pub fn check_deposit(host: &impl PluginHost, amount_str: &str) -> ValidationResponse {
    let amount = match Decimal::parse(amount_str) {
        Ok(d) => d,
        Err(_) => return ValidationResponse::fail(vec![
            TypedError::new("partner.bad-amount", "Invalid decimal.").with_field("amount"),
        ]),
    };
    let limit = Decimal::parse("10000.00").unwrap();
    if amount.checked_round_half_away(2).map(|d| d.mantissa > limit.mantissa).unwrap_or(true) {
        return ValidationResponse::fail(vec![
            TypedError::new("partner.limit", "Amount exceeds 10000.00.").with_field("amount"),
        ]);
    }
    ValidationResponse::ok()
}
```

## 2. Unit-test natively with `cargo test`

```bash
cd sdk/rust
cargo test -p newday-plugin-sdk
```

## 3. Compile reproducibly to WebAssembly

Always strip local machine home paths with `--remap-path-prefix` (see `sdk/rust/build-wasm.sh`):

```bash
cargo build --release --target wasm32-unknown-unknown --locked
```

## 4. Test locally against the real Wasmtime/Extism host

Create a `scenario.json` and run `newday-plugin test`:

```bash
dotnet run --project tools/NewDay.PluginCli -- test \
  --wasm target/wasm32-unknown-unknown/release/my_validator.wasm \
  --scenario scenario.json
```

## 5. Generate keys, pack, sign, verify and install

```bash
# 1. Generate an Ed25519 signing keypair
dotnet run --project tools/NewDay.PluginCli -- keygen --key-id partner-key-1 --out ./keys

# 2. Pack & sign manifest + .wasm into an installable bundle
dotnet run --project tools/NewDay.PluginCli -- pack \
  --manifest manifest.template.json \
  --wasm target/wasm32-unknown-unknown/release/my_validator.wasm \
  --key ./keys/partner-key-1.private.b64 \
  --key-id partner-key-1 \
  --out ./dist/my-validator.bundle.json

# 3. Verify offline before shipping
dotnet run --project tools/NewDay.PluginCli -- verify \
  --bundle ./dist/my-validator.bundle.json \
  --public-key ./keys/partner-key-1.public.b64 \
  --key-id partner-key-1
```

Install the verified bundle into a tenant with the audited `extensions.install` command (person-only, `setup.admin`).
