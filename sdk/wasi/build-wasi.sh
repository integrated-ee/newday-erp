#!/usr/bin/env bash
# Assembles sdk/wasi/deterministic-wasi.wat into deterministic_wasi.wasm using Binaryen wasm-as.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
wasm_as="${WASM_AS:-wasm-as}"
if ! command -v "$wasm_as" >/dev/null 2>&1 && [[ -x "$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-as.exe" ]]; then
  wasm_as="$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-as.exe"
fi

"$wasm_as" "$here/deterministic-wasi.wat" -o "$here/deterministic_wasi.wasm"
ls -lh "$here/deterministic_wasi.wasm"
