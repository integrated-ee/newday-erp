#!/usr/bin/env bash
set -euo pipefail

# Reproducibly compiles the Rust Wasm plugins with host path remapping (#655)
# so no local user/machine folder paths are embedded in committed .wasm fixtures.

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "$SCRIPT_DIR/../.." && pwd)"
OUT_DIR="$REPO_ROOT/tests/NewDay.Plugins.Tests/wasm"

export PATH="$HOME/.cargo/bin:$PATH"
CARGO_HOME_DIR="${CARGO_HOME:-$HOME/.cargo}"

# Convert MSYS/Git-Bash paths to native Windows paths when running under cygpath-equipped shells
if command -v cygpath >/dev/null 2>&1; then
  REMAP_REPO="$(cygpath -w "$REPO_ROOT")"
  REMAP_CARGO="$(cygpath -w "$CARGO_HOME_DIR")"
  REMAP_HOME="$(cygpath -w "$HOME")"
else
  REMAP_REPO="$REPO_ROOT"
  REMAP_CARGO="$CARGO_HOME_DIR"
  REMAP_HOME="$HOME"
fi

export RUSTFLAGS="--remap-path-prefix=$REMAP_REPO=/workspace --remap-path-prefix=$REMAP_CARGO=/cargo --remap-path-prefix=$REMAP_HOME=/home/builder"

mkdir -p "$OUT_DIR"

(
  cd "$SCRIPT_DIR"
  cargo build --target wasm32-unknown-unknown --release --workspace
)

cp "$SCRIPT_DIR/target/wasm32-unknown-unknown/release/invoice_guard.wasm" "$OUT_DIR/invoice_guard.wasm"
cp "$SCRIPT_DIR/target/wasm32-unknown-unknown/release/test_hooks.wasm" "$OUT_DIR/test_hooks.wasm"
cp "$SCRIPT_DIR/target/wasm32-unknown-unknown/release/quality_inspection.wasm" "$OUT_DIR/quality_inspection.wasm"

echo "Built reproducible Wasm fixtures into $OUT_DIR:"
ls -lh "$OUT_DIR/invoice_guard.wasm" "$OUT_DIR/test_hooks.wasm" "$OUT_DIR/quality_inspection.wasm"
