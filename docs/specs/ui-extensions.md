# Spec: UI extensions — actions, sections and layout on generated views (#553)

## Goal

Partners (through signed WebAssembly extension manifests or in-process modules) and companies (through audited configuration commands) can extend generated record views, grid views and form views with:

- **Record actions** — command buttons bound to a record with prefill and conditional visibility (`whenField`/`whenEquals`, `unlessField`, `whenPresentField`).
- **Related lists** — partner or module list queries mounted onto existing core or partner records.
- **Record sections & field layout** — named, localized, ordered field sections (including collapsible sections), explicit field ordering (`fieldOrder`) and field hiding (`hiddenFields`) on generated record views.
- **Grid & form view layout** — adding, relabeling, hiding and reordering columns, adding toolbar `listActions` and filter-bar `filters` on grid views, and adding sections on form views.

All extensions are pure metadata merged into the same single-contract surface (`GET /contracts` UI metadata and `GET /views`) and rendered by the existing generic `RecordView`, `GridViewRenderer` and `FormRenderer` — never hand-written pages (design rule 5).

## Requirements

- **UIX1 (Record sections & layout metadata):** `RecordReadDefinition` supports `Sections` (`RecordSection`: `id`, localized `labels`, `fields`, `order`, `collapsed`), `FieldOrder` and `HiddenFields`. Empty lists are omitted from generated UI metadata so unextended records keep their exact wire shape.
- **UIX2 (ExtendRecord API):** `IModuleBuilder.ExtendRecord(entity, RecordExtension)` appends actions, related lists, sections, field ordering and hidden fields onto any registered record. If the target entity is not installed, `ModuleCatalog.Build` records a notice and skips the extension.
- **UIX3 (Record extension validation):** `ModuleCatalog` and `ReadMetadata` refuse duplicate section IDs, duplicate action commands, blank section IDs, sections without a non-blank `en` label, sections referencing fields absent from the record (except `custom.*` fields), and `HiddenFields` naming `titleField`, `numberField` or `statusField`.
- **UIX4 (ExtendView API & ViewExtensionApplier):** `IModuleBuilder.ExtendView(ViewExtension)` extends any registered `grid` or `form` view JSON deterministically via `ViewExtensionApplier.Apply`:
  - `AddColumns` appends new columns (or inserts after `afterField`) and applies optional localized relabels;
  - `HideColumns` removes listed columns;
  - `ColumnOrder` reorders existing columns (listed columns first in order, unlisted columns preserved after);
  - `AddListActions` appends toolbar actions (refusing duplicate command actions);
  - `AddFilters` appends filter-bar fields (deduplicated);
  - `AddFormSections` appends ordered sections onto form views (refusing duplicate section IDs).
- **UIX5 (Wasm partner manifest UI extensions):** `ExtensionPackageManifest` accepts optional `recordExtensions` and `viewExtensions`. `ExtensionPackageVerifier` validates every declaration at verification/install time, and `WasmPluginModule` mounts them onto `ModuleCatalog`.
- **UIX6 (Company-level UI extensions):** `ExtensionsModule` provides person-only, audited commands `extensions.set-ui-extension` and `extensions.remove-ui-extension` (under `setup.admin` / `extensions.*`), storing per-company record and view layout overrides in versioned record `extensions.ui/{company}:{targetKind}:{targetId}` (protected against `record.restore-version`). Simulate equals execute.
- **UIX7 (Company overlay on ContractSet):** `ContractSet.WithUiExtensions(recordExtensions)` overlays company-level record extensions onto `ToUiMetadata()` and updates `ContractSet.Version` deterministically (`~ui:<hash>`).
- **UIX8 (Web client rendering):** `RecordView` renders `meta.sections` ordered by `order` (collapsible `<details>` when `collapsed: true`), keeps unsectioned detail fields visible, applies `meta.fieldOrder`, hides `meta.hiddenFields` (never hiding `titleField`, `numberField`, `statusField` or warning fields), and renders extended `actions` and `related` lists with full `en`/`et` localization.
