# #504 operations web: proposed public signatures

The tests of `docs/specs/operations-web.md` were written against the public surface that exists today. Where the spec
adds a member or type, the tests reach it without a compile-time dependency: they read rows, records and metadata as
JSON by their wire names, use reflection, cast in TypeScript, or import a module by a computed path. The implementation
must provide the following, or the matching tests must change with a spec clarification. Names in *italics* are
proposals that the implementer may rename. If you rename one, update the single place the tests use it, listed per item.

## Kernel and contracts (C#)

| Member | Shape | Used by |
| --- | --- | --- |
| `QueryDefinition.OpenField` | `string?`, the camelCase name of a row member that holds the id of a record of the query's entity. It is set through *`QueryDefinition WithOpenField(string member)`* or through an init-only `OpenField`. | `OperationsWebContractTests.WithOpenField` (reflection: it tries the method first, then the property) |
| Catalog check | `ModuleCatalog.Build` (or `ContractSet.Generate`) throws when `OpenField` names a member that the row type lacks. The message names the query and the member. | `OW17a_an_openField_member_the_row_lacks_is_a_catalog_problem_naming_the_query_and_the_member` |
| UI metadata `queries[].openField` | `string`, present only when the query sets it | contract tests OW95/OW17; web `adapt` |
| UI metadata `limits` | `{ "planMaxSteps": int }`: the running kernel's plan limit (`CommandPlan.DefaultMaxSteps` unless configured) | `OperationsWebRestTests.OW59_…`, `OperationsWebHostTests.OW59_…` |
| Host setting *`Kernel:MaxSteps`* | Configures the host's own `PostgresKernelOptions.MaxSteps`. The host reads no such value today. | `OperationsWebHostTests.OW59_limits_planMaxSteps_is_the_configured_kernels_limit` (`settings: ["Kernel:MaxSteps=400"]`) |
| `RecordAction.Each` | *`RecordActionEach(string Query, IReadOnlyDictionary<string,string> Filters, IReadOnlyDictionary<string,string> RowPrefill, IReadOnlyList<string> Asked)`*. On the wire it is `actions[].each: { query, filters, rowPrefill, asked }`. | contract test OW55 (`each` JSON) |
| `IModuleBuilder.ExtendRecord("cost-version", actions: …)` | existing; Manufacturing uses it for *Roll up* | contract OW54/OW54a |

### Rows (wire names, read as JSON)

| Query | Row members the tests read |
| --- | --- |
| `item.list` | `no`, `description`, `unit`, `productGroup`, `tracking`, `costingMethod`, `blocked` |
| `location.list` | `code`, `name`, `binsRequired`, `blocked` |
| `stock.document-list` | `no`, `kind`, `postingDate`, `locationCode`, `reversed` |
| `stock.on-hand`, `stock.position` | + `description`, `unit` (new); `costPending` (position) |
| `stock.ledger` | `documentNo`, `kind`, `postingDate`, `quantity`, hidden **`documentEntity`** (new; `""`/null for `standard-revaluation`) |
| `inventory-posting-setup.list`, `order-posting-setup.list` | `productGroup` and the four accounts by the names in the spec's lists table |
| `sales.order-list` / `purchase.order-list` | + **`customerName`** / **`vendorName`** |
| `sales.shipment-list` / `purchase.receipt-list` | + `customerName` / `vendorName` |
| `sales.return-list` | `no`, `customerName`, `postingDate`, `notCreditedQuantity`, `reversed` |
| `purchase.return-list` | `no`, `vendorName`, `postingDate`, `notCreditedValue`, `reversed` |
| `cost-version.list` | `code`, `description`, `effectiveDate` |
| `standard-cost.list` | `itemNo`, `description`, `costingMethod`, `activeVersion`, `activeFrom`, `activeTotal` |
| `standard-cost.version-items` | `itemNo`, `description`, `costingMethod`, `source`, `total`, `activeVersion`, `activeTotal`, `quantityOnHand`, `revaluation`, `active` (null for a non-standard item) |
| `bom.list`, `routing.list` | `itemNo`, `description`, `currentVersion`, `currentValidFrom`, `versions`, `hasDraft` |
| `work-center.list` | `code`, `name`, `kind`, `vendorName`, `labourRate`, `machineRate`, `blocked` |
| `overhead-rule.list` | `code`, `basis`, `rate`, `workCenterCode`, `scopeItemNo`, `scopeProductGroup`, `absorptionAccount`, `validFrom` |

Enums are kebab-case on the wire (`material-percent`, `roll-up`, `transfer-in`).

### Records (read through `RecordReads`, as JSON)

- `purchase-receipt`: hidden `canInvoice` (bool), `invoiceLines` (`PurchaseLine` shape: `description`, `quantity`,
  `unitPrice`, `receiptNo`, `receiptLineNo`, no `account`), `vendorId`, `currency`.
- `sales-shipment`: hidden `canInvoice`, `invoiceLines` (`SalesLine` shape: `shipmentNo`, `shipmentLineNo`, …),
  `customerId`, `currency`.
- `purchase-return` (new record): `no`, `vendor`, `postingDate`, `status`, `reversedOn`, `lines[]` as the spec.
- `sales-return` (new record): `no`, `customer`, `status`, `reversedOn`, `lines[]` with `creditedQuantity`,
  `notCreditedQuantity`.
- `bom`, `routing`: hidden `hasDraft`, `hasCertified` as the strings `"true"` / `"false"`, and `versions[]`
  (`versionCode`, `status`, `lines[]` with `componentItemNo`, `quantityPer`).
- `work-center` (new): `rates[]` with members `validFrom`, `labourRate`, `machineRate`.
- `overhead-rule` (new): `versions[]` with `validFrom`, `rate`, ….
- `cost-version` (new): `code`, `effectiveDate`. `standard-cost` (new, id = item no.): `itemNo`, `activeVersion`,
  `entries[]` with `version`.
- `order-posting-setup`: `grniAccount` and the other account members.

### Lookups

`sales-return` (no filters; id = label = number, detail = date); `bom-version`, `routing-version` (filters `itemNo`,
`status`; no `itemNo` → no option; id = label = version code, detail = `validFrom`).

## Web (TypeScript)

| Member | Shape | Used by |
| --- | --- | --- |
| `recordHref` | `recordHref(entity: string, row: Record<string, unknown>, query?: { openField?: string; columns: FieldMeta[] }): string \| undefined`. Without `openField` it uses `row.id`. With `openField`, the value of `row[openField]`, where empty means no link. When the `openField` column has `hints.link`, the entity comes from `row[link.entityField]` and the id from `row[link.idField]`, where an empty entity means no link. | `records/recordHref.operationsWeb.test.ts` (cast) |
| `listViewForEntity` | `(entity, views, queries, scopes?: readonly string[])`. It returns the first grid in navigation order (section `order`, then `navOrder`) among the visible ones. If every candidate is hidden, it returns the first one in navigation order. | `shell/navigation.operationsWeb.test.ts` (cast) |
| `ViewDefinition.create` | `ViewCreate \| false` | `views/listCreate.operationsWeb.test.ts`, `shell/ViewPage.operationsWeb.test.tsx` (cast) |
| `QueryMeta.openField` | `string?` | `api/adapt.operationsWeb.test.ts` |
| `ContractCatalog.limits` | `{ planMaxSteps: number }?`. Absent stays absent: the web never supplies its own number. | `api/adapt.operationsWeb.test.ts` |
| `RecordAction.each` | `{ query: string; filters: Record<string,string>; rowPrefill: Record<string,string>; asked: string[] }?` | `api/adapt.operationsWeb.test.ts` |
| *`web/src/records/eachPlan.ts`* | `buildEachPlan(args: { command; each; record: { id; values }; rows; asked: Record<string, unknown>; maxSteps: number; newId: () => string }): { kind: 'nothing' } \| { kind: 'too-many'; count; max } \| { kind: 'plan'; plan: { planId; steps: { command; input }[] } }`. Each `input` holds its own `commandId`. The module also exports `eachMessage(outcome, locale)`, which returns the en/et texts of OW57 and OW58. | `records/eachPlan.test.ts` (dynamic import by a computed path) |
| *`HttpApiClient.simulatePlan(plan, companyId)`* / *`executePlan(plan, companyId)`* | `POST /simulate` and `POST /plans`, both with the `X-Company-Id` header and the identical JSON body `{ planId, steps: [{ command, input }] }` | `records/eachPlan.test.ts` (cast) |
