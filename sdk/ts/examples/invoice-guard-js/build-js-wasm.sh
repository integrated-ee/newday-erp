#!/usr/bin/env bash
# Compiles the sample JS validator with extism-js and merges sdk/wasi/deterministic_wasi.wasm
# into tests/NewDay.Plugins.Tests/wasm/js_validator_shimmed.wasm.
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../../../.." && pwd)"
out="$repo/tests/NewDay.Plugins.Tests/wasm"
mkdir -p "$out"

if [[ -d "$HOME/.local/wasm-tools/binaryen-version_133/bin" ]]; then
  export PATH="$HOME/.local/wasm-tools/binaryen-version_133/bin:$HOME/.local/wasm-tools/bin:$PATH"
fi

extism_js="${EXTISM_JS:-extism-js}"
wasm_merge="${WASM_MERGE:-wasm-merge}"
wasm_as="${WASM_AS:-wasm-as}"

if ! command -v "$extism_js" >/dev/null 2>&1 && [[ -x "$HOME/.local/wasm-tools/bin/extism-js.exe" ]]; then
  extism_js="$HOME/.local/wasm-tools/bin/extism-js.exe"
fi
if ! command -v "$wasm_merge" >/dev/null 2>&1 && [[ -x "$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-merge.exe" ]]; then
  wasm_merge="$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-merge.exe"
fi
if ! command -v "$wasm_as" >/dev/null 2>&1 && [[ -x "$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-as.exe" ]]; then
  wasm_as="$HOME/.local/wasm-tools/binaryen-version_133/bin/wasm-as.exe"
fi

# Ensure deterministic_wasi.wasm is up to date
"$wasm_as" "$repo/sdk/wasi/deterministic-wasi.wat" -o "$repo/sdk/wasi/deterministic_wasi.wasm"

tmp_raw="$(mktemp -t js_validator_raw.XXXXXX.wasm)"
trap 'rm -f "$tmp_raw"' EXIT

(cd "$here" && "$extism_js" src/index.js -i src/index.d.ts -o "$tmp_raw")
"$wasm_merge" "$tmp_raw" main "$repo/sdk/wasi/deterministic_wasi.wasm" wasi_snapshot_preview1 -o "$out/js_validator_shimmed.wasm"

# Check no personal build-machine home paths leaked (#655; extism-js upstream ships /home/runner/ from its release CI)
if LC_ALL=C grep -qaE '[A-Za-z]:[\\/]Users[\\/]|/Users/' "$out/js_validator_shimmed.wasm"; then
  echo "js_validator_shimmed.wasm contains a local machine user path!" >&2
  exit 1
fi

ls -lh "$out/js_validator_shimmed.wasm"
