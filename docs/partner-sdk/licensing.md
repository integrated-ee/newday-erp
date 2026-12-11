# Licensing for Partner Plugins

New Day ERP is licensed under **GNU AGPL-3.0-only** with a **Section 7 additional permission for WebAssembly plugins** (#653, #683).

## What this means for partners

- **Commercial / proprietary Wasm plugins are explicitly permitted:** Any WebAssembly plugin or partner module that interacts with New Day ERP solely through the published plugin interface — the WebAssembly ABI, host functions (`extism:host/user`), the partner plugin kits (`sdk/rust/newday-plugin-sdk`, `sdk/ts/newday-plugin-sdk`), deterministic WASI shim, and generated contract schemas — may be distributed under **any licence**, including closed-source commercial licences.
- **Core ERP modifications remain AGPL-3.0-only:** Modifications to New Day ERP's own server, kernel, contracts or built-in modules remain governed by AGPL-3.0-only.
- **Third-party runtime notices:** The host runtime (`Extism.Sdk` / `Extism.runtime.all`, BSD-3-Clause) and Ed25519 signing (`BouncyCastle.Cryptography`, MIT) are tracked in `THIRD-PARTY-NOTICES.md`.
