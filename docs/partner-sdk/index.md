# Partner SDK & Developer Guide

Build extensions, vertical partner modules and UI extensions for **New Day ERP** using WebAssembly (Rust or TypeScript/JavaScript) — running on the exact same contracts, read sets, simulate/commit pipeline and UI engine as built-in modules.

## How extensions work

Every partner extension goes through the same pipeline — from local authoring to audited tenant installation and execution inside the kernel's `PlanRunner`:

```mermaid
flowchart LR
    A["Author plugin<br/>(Rust or TypeScript)"] --> B["Unit test locally<br/>(MockHost / createMockHost)"]
    B --> C["Compile to .wasm<br/>(cargo or esbuild + extism-js)"]
    C --> D["Test on Wasmtime<br/>(newday-plugin test)"]
    D --> E["Pack & Ed25519 sign<br/>(newday-plugin pack --merge-wasi)"]
    E --> F["Verify offline<br/>(newday-plugin verify)"]
    F --> G["Install in tenant<br/>(extensions.install, person-only)"]
    G --> H["Runs in PlanRunner<br/>(simulate = commit, REST/MCP/UI)"]
```

1. **Same contract, different trust level.** A loaded Wasm extension registers hooks, partner records, commands, events, queries and UI extensions through the exact same `IModuleBuilder` and `ContractSet` pipeline as built-in C# modules. Once installed, its commands automatically appear in OpenAPI 3.1, MCP tools and the generated React UI, and participate in simulate, idempotency, audit trails, policies and approvals.
2. **Hard sandbox boundary.** The host (`WasmPluginHost` on Extism / Wasmtime) runs every plugin with `WithWasi = false`, zero network/filesystem/environment access, and strict per-call ceilings (`PluginLimits.Ceiling`: 200M instruction fuel, 512 memory pages / 32 MiB, 10 s of running time; the time our database takes for the plugin's reads is not counted, and has 30 s of its own per call). A function that fails may run a second time with the same input before its error counts. Every host read goes through the active `IReadContext` so optimistic concurrency read sets stay exact, protected categories (`person-data.*`, `identity.*`, `extensions.*`, `number-series`) are never readable, and caller `Provenance` is stripped.
3. **Deterministic execution & replay.** Rust plugins compile directly to `wasm32-unknown-unknown` with no WASI imports. TypeScript/JavaScript plugins compile via `esbuild` + `extism-js` and merge `sdk/wasi/deterministic_wasi.wasm` (`--merge-wasi`), replacing WASI clock/random calls with host functions driven by the command's timestamp and `CommandId` seed so replay is bit-for-bit identical.
4. **Signed supply chain.** Packages are Ed25519-signed bundles containing the canonical manifest JSON and `.wasm` binary. `ExtensionPackageVerifier` verifies the signature against the tenant's `ExtensionTrustStore`, checks the SHA-256 binary digest, inspects all Wasm imports/exports, and enforces manifest schema and size limits before `extensions.install` commits.

## What you can build

1. **Extension hooks** ([`wasm-plugin-host`](../specs/wasm-plugin-host.md)):
   - **Validators** (enforcing or advisory warnings) on any core or partner command
   - **Defaulters** for the fields their manifest claims, on any command but those reserved for people (below)
   - **Contributors** (adding events of their own package, or refusing, atomically with the command)
   - **Providers** (exclusive/chained provider slots) and **decision-rule providers** (ADR 0041), on every slot but `company.member`, which only the server answers (rule `slot-host-only`)
   - **Sync reactors** (issuing atomic follow-up commands in the same plan)
2. **Full partner modules** ([Partner modules](partner-modules.md)):
   - Own versioned records with sequential deterministic schema migrations
   - Own commands, events, list queries, record views, navigation entries and OAuth scopes — automatically exported to REST, OpenAPI 3.1, MCP tools and the generated web UI
3. **UI extensions** ([UI extensions](ui-extensions.md)):
   - Add actions, related lists, named/collapsible sections, field ordering and hidden fields on any generated record view
   - Add/relabel/hide/reorder columns, add filters and toolbar actions on grid views, or add sections to form views — purely through metadata, never hand-written pages

## Non-negotiable rules for partners

- **Pure & deterministic:** Plugins have no network, no filesystem, no wall-clock time and no OS randomness. Replaying a command always produces bit-for-bit identical output and fuel.
- **Exact decimal money:** Every money and decimal field crosses the Wasm boundary as an invariant string (`"19.99"`). Always use `Decimal` from the plugin kit — never floating-point arithmetic for amounts.
- **Least privilege:** Every stream or record category your plugin reads must be listed in `permissions.readCategories`. Protected platform categories (`person-data.*`, `identity.*`, `extensions.*`, `number-series`) are never readable by partner plugins.
- **Provenance stays out of decisions:** `get_context()` deliberately omits caller `Provenance` so untrusted text cannot drive business logic.
- **Follow-ups are commands from outside:** What a sync reactor returns is read as strictly as a command sent over REST: a command the server offers, exact member names, every required member, nothing the command does not have, no more decimals than a member takes, and a new `commandId`. Anything else refuses the whole plan (`plugin.invalid-output`). A number may be sent as text, as your plugin receives it.
- **A defaulter fills in what it claims:** List the command's fields it fills in under the hook's `fields` in the manifest; an extension without them is not installed. A change to any other field, or to one the server fills, refuses the command, and the values are read as strictly as a follow-up's. Two extensions never claim the same field.
- **A contributor adds its own events:** Declare them under `events` in the manifest and add them to your extension's own stream, `<id>.log`, under the key `{companyId}:<your key>`. Each is stored with the `schemaVersion` its declaration has. Any other event, stream or company refuses the command (`plugin.invalid-output`). A contributor may also refuse the command itself. It adds no ledger lines and no records: anything in its answer beside `events` and `errors` is ignored.
- **Some commands are reserved for people:** No extension sends, or fills in fields of, commands about approvals (`approval.*`, `notice.*`), the policy (`policy.*`), who may do what (`identity.*`), people's data (`person-data.*`), schedules (`schedule.*`), extensions (`extensions.*`), which rule decides (`rule-binding.*`), features and releases (`feature.*`, `release-ring.*`), custom fields (`schema.*`), archiving a company (`company.archive`, `company.unarchive`) or correcting its country (`company.set-country`), and no extension id may start with one of these families.
- **Keep what others reported:** In slots that protect something, such as the period close blockers, return the `previous` answer with your own added. Dropping or weakening a part of it refuses the command (`kernel.provider-dropped-answer`). So does an answer the slot cannot use, such as a list with a `null` in it (`plugin.invalid-output`).

## Guides

- [Quickstart: Rust plugins](quickstart-rust.md)
- [Quickstart: TypeScript / JavaScript plugins](quickstart-typescript.md)
- [Building full partner modules](partner-modules.md)
- [UI extensions on generated views](ui-extensions.md)
- [Signing, packaging & CLI reference](signing-and-packaging.md)
- [Licensing (AGPL-3.0 + Section 7 permission)](licensing.md)
