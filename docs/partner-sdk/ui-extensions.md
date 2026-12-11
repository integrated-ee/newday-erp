# UI extensions on generated views

Partners and companies extend existing core or partner views purely through metadata — never hand-written React pages ([spec](../specs/ui-extensions.md), #553).

## Extending record views (`recordExtensions`)

Add to `ExtensionPackageManifest.recordExtensions` (for signed Wasm plugins), call `IModuleBuilder.ExtendRecord(entity, RecordExtension)` (for C# modules), or run `extensions.set-ui-extension` (for company-level customization):

- **`actions`**: command buttons bound to the record header (`prefill`, `whenField`/`whenEquals`, `unlessField`, `whenPresentField`, `personOnly`).
- **`related`**: related list queries mounted onto the record's Details tab.
- **`sections`**: named, localized (`en`/`et`), ordered field sections (`collapsed: true` renders a collapsible `<details>` block). Unsectioned fields stay in the default details layout.
- **`fieldOrder`**: explicit field display ordering (company overrides take priority over module ordering).
- **`hiddenFields`**: hides detail fields (header fields `titleField`, `numberField`, `statusField` and warning fields can never be hidden).

## Extending grid and form views (`viewExtensions`)

Add to `ExtensionPackageManifest.viewExtensions`, call `IModuleBuilder.ExtendView(ViewExtension)`, or configure per company via `extensions.set-ui-extension`:

- **Grid views**: `addColumns` (with optional `afterField` insertion and localized relabeling), `hideColumns`, `columnOrder`, `addFilters`, and toolbar `addListActions` (JSON object `prefill`).
- **Form views**: `addFormSections` (ordered sections on designed forms, checked against duplicate section IDs and duplicate fields).
