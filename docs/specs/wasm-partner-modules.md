# Partner modules: own records, commands and events through Wasm (#552)

**Goal.** A partner WebAssembly extension can add a complete new domain object — such as a quality inspection protocol — with its own versioned records, commands, events, projections, record migrations, list queries, record views, navigation entries and OAuth scopes, generated through the **exact same** kernel and contract generator (`ModuleCatalog` → `PlanRunner` → `ContractSet` → OpenAPI / MCP / UI metadata / REST read endpoints; design rules 5 and 6).

**Status.** Implemented on branch `feat/552-wasm-partner-modules` (builds on #35).

**Issue.** #552 (BC equivalent: table and codeunit objects of an extension).

## Decisions

1. **Manifest schema (`ExtensionPackageManifest` extended, backwards-compatible with #35).** An extension manifest gains optional partner-module sections:
   - `records`: list of `PartnerRecordDeclaration` (`category`, `entity`, `schemaVersion`, `title`, `fields`, `titleField`, `numberField`, `statusField`, `actions`, `migrations`, `list` query & navigation metadata).
   - `commands`: list of `PartnerCommandDeclaration` (`name`, `function`, `labels`, `hints`, `fields`, `scope`, `requiresReason`).
   - `events`: list of `PartnerEventDeclaration` (`name`, `schemaVersion`, `labels`, `hints`, `fields`).
   - `scopes`: list of `PartnerScopeDeclaration` (`name`, `description`, `commands`, `labels`).
   - `views`: optional extra raw view JSON strings (auto-generated list & record views are built automatically from `records` when `list` / `nav` is declared, or supplied explicitly).
2. **Strict namespace & category isolation.**
   - Every partner command, event, record category, entity and query name MUST be prefixed with the extension's namespace prefix (the module id or its first segment, e.g. extension `acme.quality` or `quality.inspection` owns categories starting with `quality.` or `acme.quality.`), checked at manifest verification and `ModuleCatalog.Build`.
   - A partner module's command handler or contributor may ONLY write events or save records into categories registered by THAT SAME partner module. Writing into any kernel or other module's category is refused (`kernel.reserved-stream`) in both `simulate` and `execute`. The same holds for a package that declares none of these (erratum #1012); an event its contributor adds is refused with `plugin.invalid-output` and the same rule ([wasm-plugin-host](wasm-plugin-host.md) WPH43).
   - Partner modules cannot register commands or events that collide with any existing core or partner contract name.
3. **First-class runtime primitives (`PartnerCommand`, `PartnerEvent`, `PartnerRecordState`).**
   - `PartnerCommand(Guid CommandId, string ContractName, JsonElement Payload) : Command(CommandId)` — immutable command carrying its contract name and validated JSON payload.
   - `PartnerEvent(string EventType, int SchemaVersion, JsonElement Payload) : Event` — immutable event carrying its contract name, schema version, and JSON payload.
   - `PartnerRecordState(string Category, int SchemaVersion, JsonElement Data)` — immutable versioned record state carrying its category, schema version, and JSON document.
   - Because these are plain immutable records, they flow through `InMemoryKernel`, `PostgresKernel`, `PlanRunner`, `AuditTrail`, `OverlayStateView`, `RecordDirectory`, and `Replay` without `Reflection.Emit` or dynamic assemblies.
4. **Same contract generator (`ContractSet`, `CommandReader`, `ReadMetadata`, `ReadEndpoints`, `OpenApiDocument`, `McpTools`).**
   - `ContractSet.Generate(catalog)` emits partner commands into `Commands` (JSON Schema 2020-12 with `x-labels`, `x-hints`, `FieldContract`s, OpenAPI `/commands/{name}`, provider-safe MCP tool schemas) and partner events into `Events`.
   - `CommandReader.Read(contract, input)` validates partner command JSON strictly against declared fields (required, types: `text`/`integer`/`number`/`boolean`/`date`/`uuid`/`enum`, scale, enum options, unknown fields disallowed, non-empty `commandId`) and returns a `PartnerCommand`.
   - Partner records register a `RecordReadDefinition` (dynamic) and a `QueryDefinition` (dynamic, backed by a kernel `RecordDirectory` per company) so `GET /records/{entity}/{id}`, `GET /queries/{name}` (with equality filters, text search `q`, sorting, and paging), `describe_read`, and UI metadata (`records`, `queries`, `views`) work identically to in-process modules.
5. **Deterministic partner record migrations (upcast on read).**
   - Each `PartnerRecordDeclaration` declares `schemaVersion` (≥ 1) and ordered `migrations` (`fromVersion`, `toVersion`, `steps`: `add-field` with default JSON value, `rename-field`, `remove-field`).
   - Reading an older stored `PartnerRecordState` (in a Wasm handler via `read_stream` / `read_stream_with_version`, or through `GET /records/{entity}/{id}` and `GET /queries/{name}`) deterministically upcasts it through the migration chain to `currentVersion` without mutating committed storage; the next save persists it at `currentVersion`.
   - Migration chains are validated at install/catalog-build time (contiguous versions, no cycles, valid step kinds).
6. **Scopes and navigation.**
   - `ScopeCatalog.WithScopes(IEnumerable<ScopeDefinition>)` merges partner-declared scopes using the same uniqueness and pattern validation as built-in scopes.
   - Partner record declarations with `nav` generate standard grid views (`kind: "grid"`, `section`, `navOrder`, `query`, `columns`) registered through `IModuleBuilder.View(...)`.
7. **End-to-end Rust sample (`sdk/rust/examples/quality-inspection`).**
   - Implements a complete **Quality Inspection Protocol** partner module (`quality.inspection` record, `quality.create-inspection` and `quality.complete-inspection` commands, `quality.inspection-created` and `quality.inspection-completed` events, list query, record view, navigation entry and scope).

## Scenarios

- **WPM1 — Partner module registers own record, commands and events in `ModuleCatalog`.** Given a signed `quality-inspection` Wasm bundle, when mounted via `WasmPluginModule`, then `ModuleCatalog.Build` succeeds with `quality.inspection` record, `quality.create-inspection` / `quality.complete-inspection` commands, `quality.inspection-created` / `quality.inspection-completed` events, query `quality.inspection.list`, record read `quality-inspection`, and grid view.
- **WPM2 — Partner command executes and simulates identically.** Given `quality.create-inspection` followed by `quality.complete-inspection`, when simulated then executed, then simulate and execute return identical saved records and events, simulate writes nothing, and execute persists version 1 then version 2 of `quality.inspection/{company}:{id}`.
- **WPM3 — Partner command validates business rules and refuses with typed error.** Given completing an already-completed inspection or passing an invalid score, when executed, then the Wasm handler refuses with a typed error (`quality.already-completed` / `quality.invalid-score`) and writes nothing.
- **WPM4 — Partner command reads own record via `read_stream_with_version` and records `VersionRead`.** Given `quality.complete-inspection` reading `quality.inspection/{company}:{id}`, then `StepResult.Reads` contains the exact `VersionRead` and a concurrent save invalidates it.
- **WPM5 — Strict category isolation.** Given a Wasm partner command handler that attempts to save a record into another module's category (`toy.settings` or `extensions.package`), when simulated or executed, then the kernel refuses with `kernel.reserved-stream` and writes nothing.
- **WPM6 — Namespace & duplicate contract collision refused at catalog build.** Given a partner manifest trying to declare a command or record category outside its module namespace or colliding with a core command (`toy.deposit`), then `ExtensionPackageVerifier` / `ModuleCatalog.Build` refuses it.
- **WPM7 — One contract: OpenAPI, MCP tools and UI metadata generated from the same manifest.** Given `ContractSet.Generate(catalog)` with `quality-inspection` mounted, then:
  - `OpenApiDocument` contains `POST /commands/quality.create-inspection` and `POST /commands/quality.complete-inspection` with typed properties and required fields;
  - `McpTools` contains `quality_create_inspection` and `quality_complete_inspection`;
  - UI metadata contains `commands`, `events`, `records` (`quality-inspection`), `queries` (`quality.inspection.list`), and `views` (`quality.inspection.list` with nav section and order).
- **WPM8 — `CommandReader.Read` strictly validates partner command payloads.** Given JSON input to `quality.create-inspection`:
  - valid JSON produces a `PartnerCommand` with the exact `CommandId` and payload;
  - missing required field, wrong field type, invalid enum option, unknown extra property, or empty `commandId` returns `contract.invalid-payload` naming the field.
- **WPM9 — Partner record read (`RecordReadDefinition`) serves `GET /records/{entity}/{id}` shape.** Given two saved quality inspections in company A and one in company B, when reading company A's inspection via the catalog's `RecordReadDefinition`, then it returns the record fields, version, and stream; company B's record is isolated (not found in company A).
- **WPM10 — Partner list query (`QueryDefinition`) supports filtering, search, sorting and paging.** Given multiple quality inspections in `quality.inspection.list`, when queried with `status=passed`, search `q`, and sort `-measuredScore`, then only matching company rows return in the requested order.
- **WPM11 — Partner record schema migration v1 → v2 upcasts deterministically on read and query.** Given a `quality.inspection` record stored at `schemaVersion: 1` (without `severity` and with legacy field `lot`), when loaded under a v2 manifest (`rename-field lot -> lotNo`, `add-field severity = "normal"`), then both the Wasm handler (`read_stream`) and the read surface (`RecordRead` / `Query`) observe `lotNo` and `severity: "normal"` at `schemaVersion: 2`.
- **WPM12 — Malformed migration chain refused at verification time.** Given a manifest with non-contiguous migration versions (e.g. v1 → v3 skipping v2), then `ExtensionPackageVerifier` refuses with `extensions.invalid-manifest`.
- **WPM13 — Partner scopes integrate into `ScopeCatalog`.** Given `quality-inspection`'s declared scope `quality.write` covering `quality.*`, when merged via `ScopeCatalog.Default.WithScopes(...)`, then `ScopeFor("quality.create-inspection")` returns `"quality.write"`, while duplicate scope names or conflicting patterns throw `ArgumentException`.
- **WPM14 — Hooks from another Wasm plugin work on partner commands.** Given a second Wasm validator targeting `quality.create-inspection`, when mounted alongside `quality-inspection`, then the validator runs before the partner handler and can veto the partner command (design rule 6).
- **WPM15 — `extensions.install` accepts and verifies a full partner module bundle.** Given a signed `quality-inspection` bundle, when installed via `extensions.install`, then simulate = execute succeeds and stores the manifest + Wasm package.
