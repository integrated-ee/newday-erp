# Custom-field overlay spike (#21)

Throwaway code that answers one question by measurement: can a tenant's custom fields be merged
into the JSON Schemas generated from the C# command records, and validated on every command,
without hurting latency? Results: [`docs/spikes/results/custom-field-overlay.md`](../../docs/spikes/results/custom-field-overlay.md).

## Run

Docker must be running (tests and the benchmark start a throwaway `postgres:17` container).

```
dotnet test
dotnet run -c Release --project src/Overlay.Bench               # everything, ~1 min
dotnet run -c Release --project src/Overlay.Bench -- --no-db    # in-memory measurements only
UPDATE_SNAPSHOTS=1 dotnet test                                  # rewrite the schema snapshots after a deliberate change
```

## Layout

| Path | What it holds |
| --- | --- |
| `src/Overlay/Contracts` | Sample commands (`CreateCustomer`, `CreateItem`, `PostSalesInvoice`), the static schema export (`StaticSchemas`, .NET 10 `JsonSchemaExporter`), MCP tool and OpenAPI emitters |
| `src/Overlay/Fields` | Field model and the `schema.*` commands, the pure `SchemaDecider`, `CompiledField` (one definition → its schema and its check), `EntityFields` |
| `src/Overlay/Tenancy` | `TenantOverlay` (compiled per tenant and schema version, merged schemas cached as UTF-8), `CommandValidator`, `OverlayCache`, `TenantStore` (PostgreSQL, one database per tenant), `IndexManager` and `CustomFilter` |
| `src/Overlay.Bench` | The measurements in the results doc |
| `tests/Overlay.Tests` | Validation per type, the oracle property test (compiled validator vs an independent JSON Schema validator), versioning and hide, cache invalidation and the concurrent add-field test, indexes and EXPLAIN, schema snapshots under `Snapshots/` |
