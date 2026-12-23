# Partner modules: own records, commands, events and scopes

A signed WebAssembly extension can define an entire vertical module (e.g. quality inspections, fleet management, warranty tracking) purely in its manifest + `.wasm` binary ([spec](../specs/wasm-partner-modules.md), #552).

See the complete working reference in `sdk/rust/examples/quality-inspection/`.

## Namespace & isolation rules

Every identifier declared by partner extension `<id>` (e.g. `acme.quality`) **must** start with `<id>.`:

| Object | Example | Ownership rule |
|---|---|---|
| Record category | `acme.quality.inspection` | Only `acme.quality` handlers may save records into it; keys must start with `{companyId}:` |
| Event stream | `acme.quality.log` | Registered automatically; only `acme.quality` may emit its own events into it |
| Commands | `acme.quality.create-inspection` | Generated into OpenAPI 3.1, MCP tools, UI metadata and `CommandReader` |
| Events | `acme.quality.inspection-created` | Versioned (`schemaVersion >= 1`); other plugins can hook sync reactors onto them |
| Queries | `acme.quality.inspection.list` | Supports equality filters, search (`?q=`), sorting (`?sort=`), date & numeric ranges |
| OAuth scopes | `acme.quality.write` | Patterns must start with `acme.quality.`; cannot shadow or overlap core scopes |

## Schema migrations

Declare sequential `migrations` (`1 → 2`, `2 → 3`, …) on each record using deterministic operations (`add-field`, `rename-field`, `remove-field`). Both `WasmPluginHost` reads and the read surface (`GET /records/...`, `GET /queries/...`) automatically upcast older stored record versions on read without mutating history.

## Security invariants

- Cross-company writes are refused (`partner-company-isolation`).
- Writes to core categories or another partner's categories are refused (`kernel.reserved-stream`; an event a contributor adds with `plugin.invalid-output` and the same rule).
- `record.restore-version` is refused on partner records (`partner-record-not-restorable`) so record state machines are only changed through partner commands.
- Partner commands participate fully in policy rules (`policy.update`), approvals, notices, `requiresReason`, audit trail and canonical idempotency.
