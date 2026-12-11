# Partner SDK & Developer Guide

Build extensions, vertical partner modules and UI extensions for **New Day ERP** using WebAssembly (Rust or TypeScript/JavaScript) — running on the exact same contracts, read sets, simulate/commit pipeline and UI engine as built-in modules.

## What you can build

1. **Extension hooks** ([`wasm-plugin-host`](../specs/wasm-plugin-host.md)):
   - **Validators** (enforcing or advisory warnings) on any core or partner command
   - **Defaulters** (with per-field ownership checks)
   - **Contributors** (emitting additional events or refusals atomically with the command)
   - **Providers** (exclusive/chained provider slots) and **decision-rule providers** (ADR 0041)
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

## Guides

- [Quickstart: Rust plugins](quickstart-rust.md)
- [Quickstart: TypeScript / JavaScript plugins](quickstart-typescript.md)
- [Building full partner modules](partner-modules.md)
- [UI extensions on generated views](ui-extensions.md)
- [Signing, packaging & CLI reference](signing-and-packaging.md)
- [Licensing (AGPL-3.0 + Section 7 permission)](licensing.md)
