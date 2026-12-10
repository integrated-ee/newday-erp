# M5 proposed public signatures (#524)

The compiling form is `Stubs/InventoryM5.Stubs.cs` (namespace `NewDay.Modules.Inventory`). The implementation moves
each type into `src/NewDay.Modules.Inventory/` and deletes it here (CS0436). No existing command or event changes, so
there is no `M5PendingMembers.cs`. Trace edges belong to Inventory (decision 2), so a reseller without Manufacturing
traces lots too. If a shape is wrong, change it with the reviewer, not silently.

## NewDay.Modules.Inventory

- `static class InventoryTraceReadNames { const string Trace = "lot.trace"; }`: the read's name in the catalog.
- `static class InventoryTraceStreams { const string EdgeCategory = "inventory.trace-edge"; }`: the stream category
  of the edge rows (`trace-edge/{company}:{item}:{lot|serial}:{in|out}:{targetKind}:{target}`). The PostgreSQL MF159
  test deletes this category's rows from `stream`, `list_index_entry`, `list_index` and `sync_projection`, then restarts
  the kernel and expects the projection to be folded again from the log (ADR 0015 item 4, ADR 0018).
- `enum TraceEdgeKind { PurchaseReceipt, StockReceipt, OpeningReceipt, CountSurplus, SalesReturn, Output, Shipment,
  PurchaseReturn, Issue, CountShortage, Consumption }`: the first six are **in** edges, the rest **out** edges.
- `sealed record LotTraceRow(string Id, string? ParentId, int Depth, TraceEdgeKind Kind, string? DocumentNo,
  DateOnly FirstDate, DateOnly LastDate, string ItemNo, string? Lot, string? Serial, decimal Quantity,
  string? PartyKind, string? PartyId, string? PartyName, string? ProductionOrderNo, bool Untracked, bool Cycle,
  bool Repeat, bool Reversed)`: one row of `lot.trace`.
  - `Id` is unique within one trace, and stable across pages and page sizes. `ParentId` is null at depth 1.
  - The node of a row (item, lot, serial) is the edge's own node. For a consumption that is the consumed lot. For an
    output it is the output lot.
  - `ProductionOrderNo` is set on consumption and output rows. `DocumentNo` is the document on every other row.
  - `PartyKind` is `vendor` or `customer` (null otherwise).
  - `Untracked` marks the one row per untracked component or output.
  - `Cycle` marks a node already on the current path. `Repeat` marks a node expanded earlier on another branch.
    Neither is expanded.
  - `Reversed` rows have `Quantity` 0 and appear only with `includeReversed=true`.

## The read

`lot.trace` is a `QueryDefinition` (UI metadata: label en "Trace lot", et "Jälgi partiid").
- **Filters:** `itemNo`, `lot`, `serial`, `direction` (`forward`/`backward`), `maxDepth` (1–20, default 10) and
  `includeReversed` (`true`/`false`). Paging uses `limit` and `after`.
- **Rows:** the result is `LotTraceRow`s in depth-first pre-order.
- **Refusals:** each throws `QueryRefusedException` with a `TypedError`:
  - `trace.item-not-tracked` on `itemNo`;
  - `trace.lot-not-found` on `lot`;
  - `trace.depth-invalid` on `maxDepth`.
- **Page bound:** a page of n rows reads at most 4 × (n + 1) + 20 + 2 × maxDepth states. The tests measure this through
  `CountingStateStore`.

Order-level genealogy (MF182) is read through the existing `production.order` read. It is `ProductionOrderView.Inputs` and
`OutputsGenealogy` (`ProductionGenealogyEntry`), which are already on main.
