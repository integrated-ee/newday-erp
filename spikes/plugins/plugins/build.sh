#!/usr/bin/env bash
# Rebuilds the committed plugin artifacts in ../wasm/. CI and `dotnet test` never run this:
# they use the committed .wasm files, so the test machine needs only the .NET SDK.
#
# Needs:
#   - Rust (rustup) with the wasm32-unknown-unknown target:  rustup target add wasm32-unknown-unknown
#   - extism-js 1.x (https://github.com/extism/js-pdk/releases) and binaryen (wasm-merge, wasm-opt)
#     on PATH (https://github.com/WebAssembly/binaryen/releases)
#
# Usage: bash spikes/plugins/plugins/build.sh
set -euo pipefail

here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
out="$here/../wasm"
mkdir -p "$out"

echo "== Rust plugins"
# The committed builds must not carry the build machine's folders (#655): the panic locations of the dependencies
# would otherwise hold the cargo home, which is a personal folder. The cargo home and this source folder are mapped
# to fixed names. rustc compares the paths as cargo passes them, which on Windows is the Windows form, hence cygpath.
# CARGO_ENCODED_RUSTFLAGS separates the flags with 0x1f, so a folder name with a space in it still works. It also
# replaces any rustflags of the developer's own (RUSTFLAGS, cargo config): the committed builds use these flags only.
native() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
remap="$(printf '%s\x1f%s' \
  "--remap-path-prefix=$(native "${CARGO_HOME:-$HOME/.cargo}")=/cargo" \
  "--remap-path-prefix=$(native "$here/rust")=/plugins")"
(cd "$here/rust" && CARGO_ENCODED_RUSTFLAGS="$remap" cargo build --release --target wasm32-unknown-unknown --locked)
cp "$here/rust/target/wasm32-unknown-unknown/release/validator.wasm" "$out/validator_rust.wasm"
cp "$here/rust/target/wasm32-unknown-unknown/release/chaos.wasm" "$out/chaos_rust.wasm"
# The mapping misses without an error when cargo saw another path than the one mapped (a cargo home elsewhere than
# $HOME/.cargo, a symlinked folder, a failed cygpath). So the builds are searched for any home folder afterwards.
for f in "$out/validator_rust.wasm" "$out/chaos_rust.wasm"; do
  if LC_ALL=C grep -qaE '[A-Za-z]:[\\/]Users[\\/]|/Users/|/home/' "$f"; then
    echo "$f holds a home folder path: the path mapping missed. Set CARGO_HOME to cargo's real home and build again." >&2
    exit 1
  fi
done

echo "== JavaScript plugin"
(cd "$here/js" && extism-js src/index.js -i src/index.d.ts -o "$out/validator_js.wasm")

echo "== Artifacts"
(cd "$out" && sha256sum ./*.wasm | tee SHA256SUMS)
