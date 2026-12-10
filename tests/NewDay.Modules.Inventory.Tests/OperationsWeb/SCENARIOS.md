# #504 operations web: scenario coverage, choices and open questions

The source is `docs/specs/operations-web.md` (OW1–OW96), with its amendments to orders.md, inventory.md, filter-pickers.md,
reports-and-navigation-ui.md and ui-polish.md. The proposed public members are listed in `SIGNATURES.md` next to this file.

## Where each scenario is proved

C# test files:
- **Contract**: `tests/NewDay.Contracts.Tests/OperationsWebContractTests.cs`
- **REST**: `tests/NewDay.Contracts.Tests/OperationsWebRestTests.cs`
- **Host**: `tests/NewDay.Host.Tests/OperationsWebHostTests.cs` (Testcontainers)
- **Inv**: `tests/NewDay.Modules.Inventory.Tests/OperationsWeb/InventoryListTests.cs`
- **Ord**: `tests/NewDay.Modules.Orders.Tests/OperationsWeb/OrderListTests.cs`
- **Mfg**: `tests/NewDay.Modules.Manufacturing.Tests/OperationsWeb/ManufacturingListTests.cs`

Web test files:
- **Nav**: `web/src/shell/navigation.operationsWeb.test.ts`
- **Frame**: `web/src/shell/AppFrame.navigation.test.tsx`
- **Href**: `web/src/records/recordHref.operationsWeb.test.ts`
- **Page**: `web/src/shell/ViewPage.operationsWeb.test.tsx`
- **Create**: `web/src/views/listCreate.operationsWeb.test.ts`
- **Adapt**: `web/src/api/adapt.operationsWeb.test.ts`
- **Each**: `web/src/records/eachPlan.test.ts`

| Scenario | Proved in |
| --- | --- |
| OW1 entries, sections, RN61 with nine | Contract, `NavigationSectionsContractTests` |
| OW2, OW3 sidebar sections and entries | Contract (order of links per section), Nav, Frame |
| OW4 accountant: hidden entries; read answers 200 | Nav, Frame, Host (`bom.list`, `inventory-posting-setup.list` with her token), REST |
| OW5 Estonian headings and titles | Frame (RN71), Contract (en/et of every entry) |
| OW6, OW6a breadcrumb in navigation order | Nav |
| OW7 validateView, create false/true, lookupFilter names | Create, Contract |
| OW8 New per list, `create: false` | Contract (create per entry), Create, Page |
| OW10–OW13 items, locations, Edit | Inv, Contract (actions, option labels), REST (OW11) |
| OW14, OW15 stock documents | Inv |
| OW16–OW18 on hand, OpenField, position | Inv, Href, Page, Contract (OW17a catalog problem) |
| OW19, OW19a ledger range, documentEntity, [Link] | Inv (stock documents), Ord (GR, SH), Href, REST (old `from` refused), Contract (link hint) |
| OW20, OW22 posting setup lists | Inv, Ord |
| OW23 O(page) on every inventory list | Inv (at a test size) |
| OW30–OW33 purchase lists, Invoice from receipt | Ord, REST (OW30a), Contract (action prefill) |
| OW34 sales lists, Invoice from shipment | Ord, Contract |
| OW35–OW38 returns, Reverse, lookup | Ord, Contract, REST |
| OW39, OW39a, OW39b party names at read time, per-read cache | Ord (at a test size) |
| OW50–OW54 cost versions, version items, roll-up numbers | Mfg, REST (OW53), Contract (Roll up, itemNos reference) |
| OW54a Roll up only with Manufacturing | Contract |
| OW55, OW56, OW57 Activate all | Mfg (query, plan simulate = execute, SV entry, refusal at step 1), Each (plan building), Contract (`each`) |
| OW58 cap from the metadata | Each, Adapt |
| OW59 `limits.planMaxSteps` | REST (in-memory default), Host (default and configured), Adapt |
| OW60, OW61 standard costs and actions | Mfg, Contract |
| OW70–OW77 BOMs, routings, lookups, where-used | Mfg, Contract (actions with when hasDraft/hasCertified, lookups' filters), REST |
| OW78–OW80 work centers, rates, overhead rules | Mfg, Contract |
| OW90 tenancy | Inv, Ord, Mfg, REST |
| OW91 paging | Inv, Mfg (at a test size), plus every `RowsAsync` read (one row per page, cursor until none) |
| OW92 replay = state | Inv, Ord, Mfg (CsCheck properties) |
| OW93 simulate writes no index entry | Inv, Ord, Mfg |
| OW94 garbage cursor | REST |
| OW95 metadata (openField, link, labels, filterLookups) | Contract, `FilterPickersContractTests` |
| decision 11 *Hankija* | Ord (sweep of every et Label/Hint/Text/NextStep in the Orders assembly), `OrdersO3ContractTests` |

Every read in the module tests goes through `OperationsWebReads.RowsAsync`. It pages through every cursor and checks the
O(page) bound on each page (`PagedReadProbe.Bound`), or, for a filtering scan, at most `ListIndexReads.ScanBudget`
index rows a page.

## Existing tests changed

- `tests/NewDay.Modules.Orders.Tests/ReadModelTests.cs` (OR190): `from`/`to` → `orderDate` range.
- `tests/NewDay.Modules.Orders.Tests/O2/SalesReadModelTests.cs` (sales order list): `from`/`to` → `orderDate` range.
- `tests/NewDay.Modules.Inventory.Tests/ReadModelTests.cs` (~175): `from` → `postingDate` range.
- `tests/NewDay.Contracts.Tests/FilterPickersContractTests.cs` (FP3, FP4): the 20 new picker rows.
- `tests/NewDay.Contracts.Tests/NavigationSectionsContractTests.cs` (RN61): nine sections, the 21 new entries.
- `tests/NewDay.Contracts.Tests/OrdersO3ContractTests.cs:80`: *Konteeri tagastus hankijale*.
- `web/src/shell/AppFrame.navigation.test.tsx`: the changes are as follows.
  - RN65: nine headings, with Inventory and Manufacturing.
  - RN68: the accountant has no Manufacturing.
  - RN69: uses the nine names.
  - RN71: adds *Ladu* and *Tootmine*.
  - New OW2 and OW4 tests.

The existing U54 tests in `web/src/shell/navigation.test.ts` needed no change. Their cases hold under navigation order:
a main list comes first, a form never counts as the list, and an unknown query gives null. The new navigation-order
cases are in `navigation.operationsWeb.test.ts`.

## Choices (where the spec left room)

1. **OpenAPI and MCP per query (OW95)** are not asserted. OpenAPI describes queries generically at `/queries/{name}`
   (`run_query`), and MCP has no per-query tools, so "the MCP read tools list the new queries" has nothing per query to
   check.
2. **Sortable** is asserted only for lists whose default order is one column (it equals that column). For a composite
   order (newest first, posting date then number), only the default order is asserted.
3. **OW14 numbering**: the kernel numbers stock documents in posting order, so the spec's labels ST-1…ST-10 cannot all
   be produced as written. The test posts the spec's kinds and dates, then six more receipts so that ST-10 and ST-11
   exist. It computes the expected order and the `q=st-1` prefix set from the numbers drawn.
4. **Test sizes**: OW23 uses 300 items and 1,200 documents with pages of 100. OW39a uses 1,200 orders of 40 customers
   plus Zeta. OW39b uses 1,200 orders of C1. OW91 uses 30 rows per list, limit 7. The bounds asserted are the spec's
   (O(page), `ScanBudget`), so they do not weaken with size.
5. **OW51 CONTROLLER on hand is 0, not 5**: the M1 kit leaves out CONTROLLER's receipt GR-4 (specific costing is M2).
6. **OW54 numbers checked**: TABLE 69.583000 and TABLE-P 81.583000 agree with MF28/MF29. Material is 16.80 + 1.76 +
   3.90 = 22.46. MOH at 5% is 1.123. Labour is CNC 9.00 + ASSY 0.5 × 32.00 = 25.00. Machine is 15.00 and overhead
   6.00. TABLE-P is TABLE + 12.00.
7. **OW59 configured limit**: the test configures 400, not 100. The host's own setup plans (dev users, the demo
   company) are longer than 100 steps. The host also reads no MaxSteps from configuration today, so the test names a
   proposed setting `Kernel:MaxSteps` (see SIGNATURES.md). The in-memory REST test asserts the default 250.
8. **OW77 where-used** lists only versions in force: TABLE's draft V2 is not a row. This follows OW77's expected rows
   given OW70, and matches today's behaviour.
9. **Filter-bar membership** (the `*` marks in the lists table) is not asserted. Only the declared filters, ranges and
   search fields are.
10. **"No command is added" (OW95)** is not asserted beyond "every action names an existing command of a non-production
    module".
11. **Reads not in the spec's columns**: OW90's `?q=` check is skipped on `bom.where-used`, which has no search.
12. **OW32's PO-2 is in EUR**: USD has a rate only from 10 Nov, and the currency does not matter to the scenario.
13. **OW35**: PRT-2 is credited by the vendor's credit memo matched to the return. GR-1 is invoiced first so the credit
    is the ordinary one.
14. **Decision 11 sweep** covers Label, Hint, Text and NextStep attributes in the Orders assembly, whose et text must
    not contain *tarnija*. Vendor names are data and are not swept.
15. **Each in the web** is proved on a pure builder (`eachPlan.ts`, proposed) and on the HTTP client's plan methods.
    The rendering of the *Activate all* dialog (asked form, outcome table, Execute button) is not tested.

## Not covered

- OW96 (mock server and screenshots).
- The RecordView rendering of a related list's row links with `openField`. The rule itself is proved on `recordHref`
  and on the grid page, and RecordView uses the same function.
- U55 "This record does not exist" with *Back to Items* in the web. The module test shows the record is absent in the
  other company.
- OW61 as a rendered check: it relies on the existing ui-permissions mechanism (`actionsFor` with `permitted`).

## Open questions

1. `standard-cost.version-items?versionCode=<unknown>`: an empty list or a refusal? The spec only says "without
   versionCode", and the tests do not read an unknown version.
2. The configuration key for the host kernel's MaxSteps (OW59 "configured"): `Kernel:MaxSteps` is proposed.
3. Should the `Each` plan steps carry `commandId` inside `input`? The tests assume yes, since the plan body is
   `{ planId, steps: [{ command, input }] }` and `input` is the command payload.
