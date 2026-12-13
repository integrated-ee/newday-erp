# Operations in the web — inventory, orders and manufacturing (M1) lists, records and sidebar entries

**Goal.** Villem opens the web app and works with inventory, orders and manufacturing master data the way he works
with invoices today: the sidebar has entries for items, locations, stock documents, stock on hand and its value,
sales and purchase orders, shipments, receipts and returns, cost versions and standard costs, and for BOMs, routings,
work centers and overhead rules. Every entry is a paged grid with search and a filter bar; every row opens its record;
records offer the actions their module specs promise (*Reverse*, *Invoice*, *Certify*, *Close version*, *Roll up*,
*Activate all*). Production orders (M2) get a reserved place, not lists.

**Status.** Draft by the orchestrator's spec agent, 4 Dec 2026; revised the same day after the code-reviewer's spec
review (2 blockers, 9 majors, 14 minors), with the orchestrator's rulings marked under "Decisions (orchestrator)".
Builds on `reports-and-navigation-ui.md` (views, sections, `navOrder`, RN60–RN71), `ui-polish.md` (U48 scope hides an
entry, U54 breadcrumb, U55 missing record), `paged-read-models.md` (list indexes, O(page)), `list-usability-2.md`
(search, sort and filter bar on every grid, option labels), `filter-pickers.md` (`[Filter(Lookup = …)]` pickers),
`general-journal-ui.md` (GJU53 `[Link]`), `ui-permissions.md` (actions offered only when `/me/commands` lists them) and
the read models of `inventory.md`, `orders.md`, `costing.md` and `manufacturing.md`.

**Amends** (in this commit where the text is in another spec):
- `reports-and-navigation-ui.md` RN61 (nine section ids), RN65 and RN71 (the headings, en and et);
- `filter-pickers.md` §1 (the picker table gains this spec's pickers; section "Filter pickers" below);
- `orders.md` "Read models" and `inventory.md` "Read models": the hidden `from` / `to` filters become date ranges
  (decision 5); orders.md "Labels": the vendor is *Hankija* (decision 11);
- `ui-polish.md` U54 (`listViewForEntity` picks by navigation order, minor 5).

**Issues.** #504. Production order lists stay on #151 (M2).

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** read or action · **Then** rows, what the person sees,
or a typed error (`code`, `field`). Ids start at **OW1**. Labels are en / et; every new label exists in both. "Reads
O(page)" is paged-read-models' bound: a page of *n* rows takes at most 4 × (*n* + 1) + 20 states. A **filtering
scan** is list-usability LU14's (batches of `ListIndexReads.ScanBatch`, at most `ScanBudget` index rows a page, then an
early page with a cursor). "Today" is `ReadScope.Today`; in the examples **20 Nov 2026**.

**Givens.** Company "Demo OÜ" with the givens of `inventory.md` (items WIDGET, PAINT, SCANNER, FILTER; locations MAIN
with bins A-01, A-02, and SHOP), `orders.md` (vendors V1 "Tarnija OÜ", V2 "Supplier Inc"; customers C1 "Klient AS",
C2 "Ostja OÜ"; G-PO) and `manufacturing.md` (work centers CNC, ASSY, FIT, SORT, PLANE, SUBPAINT; overhead rules
OH-CNC, MOH-T; items BOARD, SCREW, RESIN, TABLE, KIT, TABLE-P, STEEL, CONTROLLER, MACHINE, MACHINE-S, NUT; BOMs and
routings V1; cost version STD-2026; G-STOCK; periods October 2026 closed, November 2026 to February 2027 open). Every
route and filter in the scenarios uses the real item number (WIDGET, never W). A second company "Teine OÜ" has item
WIDGET-2, order SO-1 and return SRT-1 of its own. The admin (`admin@dev`, every scope) and the accountant
(`accountant@dev`, Bookkeeping) as in RN68.

## Model

### What exists and what is missing

| Module | Already on main | Missing for the web |
| --- | --- | --- |
| Inventory | Queries `item.list`, `location.list`, `stock.document-list`, `stock.on-hand`, `stock.position`, `stock.ledger` (list indexes); records `item`, `location` (with bins), `stock-document` (*Reverse*), `inventory-posting-setup`; lookup `cost-version`; the standard cost state (`cost-version`, `standard-cost` categories) | Grid views; search and filter declarations; a posting setup list; *Edit* on item, location and posting setup; on-hand, position and ledger rows open the right record; cost version and standard cost lists and records; *Activate all* |
| Orders | Queries `sales.order-list`, `sales.shipment-list`, `purchase.order-list`, `purchase.receipt-list` (list indexes); records `sales-order`, `sales-shipment`, `purchase-order`, `purchase-receipt` (receipt and shipment offer only *Reverse*); `order-posting-setup` record; lookup `purchase-return` | Grid views; party names; the `vendorId` filter declared on `purchase.order-list` and `purchase.receipt-list` (`OrderListAsync` reads it, the row does not declare it, so `?vendorId=` is `query.unknown-filter` today); *Invoice* on receipts and shipments (orders.md "Contracts and web"); return lists and records; the `sales-return` lookup (named by `sales.reverse-return-receipt`'s `[Reference]` but never registered); a posting setup list |
| Manufacturing | `bom` and `routing` records (no actions), `bom.where-used`, lookup `work-center` | Lists `bom.list`, `routing.list`, `work-center.list`, `overhead-rule.list`; records `work-center`, `overhead-rule`; the BOM and routing actions; *Roll up* on the cost version record |

No new command is added. Contract changes are read rows, records, views, lookups and attributes (`[Filter(Lookup)]`,
`[Link]`, `[Option]`, and `[Reference(item)]` on `standard-cost.roll-up`'s `itemNos`, as `stock.post-count`'s
`countedBy`). Three small UI mechanisms are added, each specified below: **`OpenField`** (a row opens a record whose id is
another member), **`create: false`** (a grid offers no *New*), and **`Each`** (a record action that runs one plan of one
command per row).

### Sections and entries

Two new sections: **`inventory`** *Inventory* / *Ladu*, `order` 25, and **`manufacturing`** *Manufacturing* /
*Tootmine*, `order` 27 (between Purchases 20 and Finance 30). Order documents join Sales and Purchases (decision 1).
Every view id equals its query name; every view is `kind: grid`.

| Section | `navOrder` | View / query | Title en / et | Row opens | `scope` (hides the entry) | List *New* |
| --- | --- | --- | --- | --- | --- | --- |
| `sales` | 25 | `sales.order-list` | Sales orders / Müügitellimused | `sales-order` | — | `sales.create-order` |
| `sales` | 27 | `sales.shipment-list` | Shipments / Lähetused | `sales-shipment` | — | none (`create: false`) |
| `sales` | 45 | `sales.return-list` | Customer returns / Kliendi tagastused | `sales-return` | — | `sales.post-return-receipt` |
| `purchases` | 15 | `purchase.order-list` | Purchase orders / Ostutellimused | `purchase-order` | — | `purchase.create-order` |
| `purchases` | 17 | `purchase.receipt-list` | Receipts / Kauba vastuvõtud | `purchase-receipt` | — | none (`create: false`) |
| `purchases` | 35 | `purchase.return-list` | Returns to vendors / Tagastused hankijatele | `purchase-return` | — | `purchase.post-return-shipment` |
| `inventory` | 10 | `item.list` | Items / Kaubad | `item` | — | `item.create` (entity rule) |
| `inventory` | 20 | `location.list` | Locations / Laod | `location` | — | `location.create` (entity rule) |
| `inventory` | 30 | `stock.document-list` | Stock documents / Laodokumendid | `stock-document` | — | `stock.post-receipt` |
| `inventory` | 40 | `stock.on-hand` | Stock on hand / Laoseis | `item` (`OpenField` `itemNo`) | — | none (`create: false`) |
| `inventory` | 50 | `stock.position` | Stock value / Laoväärtus | `item` (`OpenField` `itemNo`) | — | none (`create: false`) |
| `inventory` | 60 | `stock.ledger` | Stock ledger / Laoliikumised | the document's record (`OpenField` `documentNo` with `[Link]`) | — | none (`create: false`) |
| `inventory` | 70 | `cost-version.list` | Cost versions / Kuluversioonid | `cost-version` | `standard-cost.manage` | `standard-cost.create-version` |
| `inventory` | 75 | `standard-cost.list` | Standard costs / Standardkulud | `standard-cost` | `standard-cost.manage` | `standard-cost.set` |
| `inventory` | 80 | `inventory-posting-setup.list` | Inventory posting setup / Varude konteerimise seadistus | `inventory-posting-setup` | `inventory.setup` | `inventory.set-posting-setup` |
| `inventory` | 90 | `order-posting-setup.list` | Order posting setup / Tellimuste konteerimise seadistus | `order-posting-setup` | `inventory.setup` | `order.set-posting-setup` |
| `manufacturing` | 10, 20, 30 | reserved for M2 (#151): production orders, production postings, WIP | — | — | — | — |
| `manufacturing` | 40 | `bom.list` | BOMs / Kooslused | `bom` | `manufacturing.setup` | `bom.save-version` |
| `manufacturing` | 50 | `routing.list` | Routings / Marsruudid | `routing` | `manufacturing.setup` | `routing.save-version` |
| `manufacturing` | 60 | `bom.where-used` | Where used / Kasutuskohad | `bom` (`OpenField` `itemNo`) | `manufacturing.setup` | none (`create: false`) |
| `manufacturing` | 70 | `work-center.list` | Work centers / Töökeskused | `work-center` | `manufacturing.setup` | `work-center.create` (entity rule) |
| `manufacturing` | 80 | `overhead-rule.list` | Overhead rules / Üldkulu reeglid | `overhead-rule` | `manufacturing.setup` | `overhead-rule.set` |

A *New* naming a command other than `<entity>.create` names the **thin form view** of that command (next section); "entity
rule" is listCreate's fallback to `<entity>.create` (#221). Hiding is navigation only (U48): every query answers every
member of the company.

**Module ownership.** Inventory registers the inventory lists and records, `cost-version.list`, `standard-cost.list`,
`standard-cost.version-items` and the `cost-version` and `standard-cost` records with *Activate all*, *Set standard
cost* and *Activate* (its own commands); standard cost applies to purchased items too. Manufacturing adds *Roll up* to
the `cost-version` record with `IModuleBuilder.ExtendRecord("cost-version", actions: …)`, the mechanism the payments
module uses on the customer record; Inventory never names a Manufacturing command (decision 9). Orders registers the
order lists and records.

### Thin form views

Each is `{ id, version: 1, kind: "form", title, command }` with no `sections` (generated layout), the `defaults` given
(`$today`) and, for posting commands, `preview: "journal-lines"`. They exist so a list's *New* or a record action can
name a command with a title; the four version forms also carry a field hint.

| Form view (= command) | Title en / et | `defaults` | `preview` | Field hints |
| --- | --- | --- | --- | --- |
| `sales.create-order` | New sales order / Uus müügitellimus | `orderDate` | — | — |
| `sales.post-return-receipt` | New customer return / Uus kliendi tagastus | `postingDate` | journal-lines | — |
| `purchase.create-order` | New purchase order / Uus ostutellimus | `orderDate` | — | — |
| `purchase.post-return-shipment` | New return to vendor / Uus tagastus hankijale | `postingDate` | journal-lines | — |
| `stock.post-receipt` | New stock receipt / Uus laosissetulek | `postingDate` | journal-lines | — |
| `inventory.set-posting-setup` | Set inventory posting setup / Määra varude konteerimine | — | — | — |
| `order.set-posting-setup` | Set order posting setup / Määra tellimuste konteerimine | — | — | — |
| `standard-cost.create-version` | New cost version / Uus kuluversioon | `effectiveDate` | — | — |
| `standard-cost.set` | Set standard cost / Määra standardkulu | — | — | — |
| `standard-cost.activate` | Activate standard cost / Aktiveeri standardkulu | `postingDate` | journal-lines | — |
| `bom.save-version` | New BOM version / Uus koosluse versioon | `validFrom` | — | — |
| `routing.save-version` | New routing version / Uus marsruudi versioon | `validFrom` | — | — |
| `overhead-rule.set` | Set overhead rule / Määra üldkulu reegel | `validFrom` | — | — |
| `bom.certify` | Certify BOM version / Kinnita koosluse versioon | — | — | `versionCode: { lookup: "bom-version", lookupFilter: { itemNo: "$itemNo", status: "draft" } }` |
| `bom.close-version` | Close BOM version / Sulge koosluse versioon | — | — | the same with `status: "certified"` |
| `routing.certify` | Certify routing version / Kinnita marsruudi versioon | — | — | `lookup: "routing-version"`, `status: "draft"` |
| `routing.close-version` | Close routing version / Sulge marsruudi versioon | — | — | `lookup: "routing-version"`, `status: "certified"` |

### The three new UI mechanisms

**`OpenField` (row opens another record).** `QueryDefinition` gains `OpenField` (the camelCase name of a row member
whose value is the id of a record of the query's entity); UI metadata `queries[].openField`. `recordHref(entity, row)`
uses `row[openField]` when the query has one, else `row.id`; an empty or null value makes the row not a link. It applies
wherever rows are linked: the grid page (`pages.tsx`) and a record's related lists (`RecordView.tsx`). Set on
`stock.on-hand` and `stock.position` (`itemNo` → `item`), `bom.where-used` (`itemNo` → `bom`) and `stock.ledger`
(below). A catalog problem if
the member does not exist on the row type.

**`[Link]` on the stock ledger.** `StockLedgerRow` gains a hidden `documentEntity` member, derived at read time from
`kind` (no fold change): `receipt`, `issue`, `transfer-out`, `transfer-in`, `bin-move`, `bin-move-out`, `bin-move-in`,
`count`, `count-surplus`, `count-shortage`, `reversal` → `stock-document`; `purchase-receipt`, `price-difference` →
`purchase-receipt`; `shipment` → `sales-shipment`; `purchase-return` → `purchase-return`; `sales-return` →
`sales-return`; `standard-revaluation` → empty (no record: plain text). `documentNo` carries the existing
`[Link("documentEntity", "documentNo")]` (GJU53), so the cell links to the document's real record. The row opens the
same record: the query's `OpenField` is `documentNo`, and when the `OpenField` member carries `[Link]`, `recordHref`
takes the entity from the link's entity field and the id from its id field (an empty entity: the row is not a link).
This applies to the grid page and to the item record's *Stock ledger* related list.

**Erratum (review of #512, M1):** `reversal` and `price-difference` cannot be derived from `kind`: a reversal carries
the number of the document it reverses, which may be a stock document or an order document, and a price difference
carries the purchase invoice's (or credit memo's) number, not a receipt's. Both are resolved at read time, at most once
per distinct kind and document number of a page, through the chained provider slot `inventory.document-records`
(`StockDocumentRecordRequest`): `reversal` → the first of `stock-document`, `purchase-receipt`, `sales-shipment`,
`purchase-return`, `sales-return` whose stream exists for the number; `price-difference` → `purchase-invoice`, else
`purchase-credit-memo`. When none exists the entity is empty and the row is plain text.

**`create: false`.** A grid view's `create` may be `false`: the list offers no *New*, whatever its entity's commands
(listCreate returns none). `validateView` accepts `false` or `{ view }` and refuses `true` (`view.invalid-shape` at
`create`). Used on the lists marked "none" above.

**`Each` (one plan from a list).** `RecordAction` gains an optional `Each`: `{ query, filters, rowPrefill, asked }`.
- `query` and `filters` name a list read and its filter values (`$self` allowed); `rowPrefill` maps command fields to
  row members (`$row.itemNo`) or record sources as `Prefill` does; `asked` lists the command fields asked once in a
  small form before the plan is built (here `postingDate`, default `$today`).
- The web reads every page of the query. With no row it shows *Nothing to activate.* / *Pole midagi aktiveerida.* and
  sends nothing. With more rows than **`limits.planMaxSteps`** (UI metadata; the running kernel's plan limit,
  `CommandPlan.DefaultMaxSteps` = 250 unless configured, never a copied number) it shows the cap message (OW59) and sends
  nothing.
- Otherwise it builds one plan (a new `planId`, one new `commandId` per step, rows in the list's order), posts it to
  `POST /simulate`, and shows the outcome: per step the row's key and its entry, or, when refused, the first refused
  step's row key with the error text. *Execute* posts **the same plan body** (same `planId` and command ids) to
  `POST /plans`; a refused simulation offers no *Execute*. The kernel's own limit (reactor follow-ups counted) still
  applies; a plan it refuses is shown as refused and nothing is written.
- Offered only when `/me/commands` lists the command (ui-permissions).

### The lists

Columns are the row record's members in order (wire name, type); `[Hidden]` members are not listed. **Search** matches
word starts of the named columns (LU10). **Sort**: the default order and its exact reverse only (decision 6). **Filters**
marked \* are in the filter bar; *picker* means `[Filter(Lookup = …)]` (filter-pickers). **Partitions** names the filters
read as a list index partition (O(page)); every other filter and the search are filtering scans. **Range** is a
`[RangeFilter]` date (`{name}From`, `{name}To`), a key range of the date-first sort key. Every enum or option column
carries `[Option]` labels in en and et (texts below).

**Inventory**

| Query | Columns | Search | Default order | Filters | Partitions | Range |
| --- | --- | --- | --- | --- | --- | --- |
| `item.list` | `no` text, `description` text, `unit` text, `productGroup` text, `tracking` enum, `costingMethod` enum, `blocked` bool | no, description | no (asc, ordinal) | tracking\*, costingMethod\*, blocked\*, productGroup | — | — |
| `location.list` | `code`, `name` text, `binsRequired`, `blocked` bool | code, name | code (asc) | blocked\* | — | — |
| `stock.document-list` | `no` text, `kind` enum, `postingDate` date, `locationCode` text, `reversed` bool | no | posting date desc, then number in number order desc | kind\*, locationCode (picker `location`), itemNo (picker `item`, hidden), reversed\* | kind, locationCode, itemNo | postingDate\* (new) |
| `stock.on-hand` | `itemNo`, `description`, `unit`, `locationCode`, `bin`, `lot` text, `lotExpiry` date, `serial` text, `quantity` decimal(6) | itemNo, description, lot, serial | item, location, bin, lot, serial | itemNo (picker), locationCode (picker), bin, lot, serial | itemNo, locationCode | — |
| `stock.position` | `itemNo`, **`description` (new)**, **`unit` (new)**, `locationCode` text, `quantity` decimal(6), `value` money, `unitCost` decimal(6), `costPending` bool | itemNo, description | item, location | itemNo (picker), locationCode (picker), costPending\* | itemNo, locationCode | — |
| `stock.ledger` | `postingDate` date, `documentNo` text (link), `kind` enum, `itemNo`, `locationCode`, `bin`, `lot`, `serial` text, `quantity` decimal(6), `value` money, `cost` money, `costStatus` enum (`version` is not shown; `documentEntity` hidden) | documentNo | newest first (inventory.md) | itemNo (picker), locationCode (picker), documentNo | itemNo, locationCode, itemNo + locationCode, documentNo | postingDate\* (replaces `from` / `to`, decision 5) |
| `cost-version.list` (new) | `code`, `description` text, `effectiveDate` date | code, description | effective date desc, then code | — | — | — |
| `standard-cost.list` (new) | `itemNo`, `description` text, `costingMethod` enum, `activeVersion` text?, `activeFrom` date?, `activeTotal` decimal(6)? | itemNo, description | itemNo (asc) | costingMethod\*, activeVersion (picker `cost-version`) | activeVersion | — |
| `standard-cost.version-items` (new; related list of `cost-version`, not in the sidebar) | `itemNo`, `description` text, **`costingMethod` enum**, `source` enum, `total` decimal(6), `activeVersion` text?, `activeTotal` decimal(6)?, `quantityOnHand` decimal(6), `revaluation` money?, `active` bool? | itemNo, description | itemNo (asc, ordinal) | `versionCode` (required, hidden), costingMethod\*, active\* | versionCode | — |
| `inventory-posting-setup.list` (new) | `productGroup`, `inventoryAccount`, `adjustmentAccount`, `purchasePriceVarianceAccount`?, `standardRevaluationAccount`? (text) | productGroup | productGroup (asc) | — | — | — |
| `order-posting-setup.list` (new) | `productGroup`, `grniAccount`, `shippedNotInvoicedAccount`, `cogsAccount`, `priceDifferenceAccount` (text) | productGroup | productGroup (asc) | — | — | — |

- Stock value is per item and location (`stock.position`). A value per lot does not exist in the read models (a lot is a
  quantity bucket of an average or FIFO stream), so lots show quantities only (`stock.on-hand`).
- `standard-cost.version-items`: one row per item with an entry in the version. For an item that is not `standard`
  (a planned cost: SCREW, RESIN, …) `activeVersion`, `activeTotal`, `revaluation` and `active` are **null**; for a
  standard item `revaluation` is round(Q × new) − V summed over its stock positions (what activation would post) and
  `active` says whether this version is its active one. `costingMethod` and `description` come from the item, read once
  per row; the revaluation reads the item's positions, so a page reads O(page + positions of the page's items)
  (decision 8). Without `versionCode` the read is refused 400 `query.invalid-filter`, field `versionCode`
  (`QueryRefusedException`).
- The `inventory-posting-setup` record view gains `purchasePriceVarianceAccount` and `standardRevaluationAccount`.

**Orders**

| Query | Columns | Search | Default order | Filters | Partitions | Range |
| --- | --- | --- | --- | --- | --- | --- |
| `sales.order-list` | `no` text, `orderDate` date, **`customerName` (new)**, `currency` text, `netTotal` money, `status`, `shipmentStatus`, `invoiceStatus` enum, `changedSinceRelease` bool | no, customerName | newest first | customerId (picker `customer`), status\*, itemNo (picker `item`) | customerId, status, itemNo | orderDate\* (replaces `from` / `to`) |
| `sales.shipment-list` | `no`, `orderNo` text, **`customerName` (new)**, `postingDate` date, `reversed` bool | no, orderNo, customerName | newest first | orderNo (picker `sales-order`), customerId (picker), reversed\* | customerId, orderNo | postingDate\* (new) |
| `sales.return-list` (new) | `no`, `customerName` text, `postingDate` date, `notCreditedQuantity` decimal(6), `reversed` bool | no, customerName | posting date desc, then number desc | customerId (picker), reversed\* | customerId | postingDate\* |
| `purchase.order-list` | `no`, `orderDate`, **`vendorName` (new)**, `currency`, `netTotal`, `status`, `receiptStatus`, `invoiceStatus`, `changedSinceIssue` | no, vendorName | newest first | **vendorId (picker `vendor`; newly declared)**, status\*, itemNo (picker) | vendorId, status, itemNo | orderDate\* (replaces `from` / `to`) |
| `purchase.receipt-list` | `no`, `orderNo`, **`vendorName` (new)**, `postingDate`, `opening` bool, `reversed` bool | no, orderNo, vendorName | newest first | orderNo (picker `purchase-order`), **vendorId (picker; newly declared, the partition exists)**, reversed\* | vendorId, orderNo | postingDate\* (new) |
| `purchase.return-list` (new) | `no`, `vendorName` text, `postingDate` date, `notCreditedValue` money, `reversed` bool | no, vendorName | posting date desc, then number desc | vendorId (picker), reversed\* | vendorId | postingDate\* |

- The party id stays a hidden filter member of each row; the shown name is read from the customer or vendor record
  when the page is read, **once per distinct party id within a page or scan** (a per-read cache), so a page reads at most
  O(page) states and a search scan at most one party read per distinct party it meets (decision 7, OW39a).
- A return row's not-credited figure sums its lines: sales, returned quantity − `credited`; purchase,
  `notCreditedValue`.

New records:
- **`purchase-return`**: `no`, `vendor` (reference), `postingDate`, `status` (posted / reversed), `reversedOn`, `lines`
  (`lineNo`, `receiptNo`, `receiptLineNo`, `orderNo`, `itemNo`, `locationCode`, `bin`, `lot`, `serials`, `quantity`,
  `value`, `notCreditedQuantity`, `notCreditedValue`); `Journal = true`. *Reverse* / *Tühista* →
  `purchase.reverse-return-shipment` { `returnShipmentNo`: `$self`, `postingDate`: `$today` } when `status` = posted.
- **`sales-return`**: `no`, `customer` (reference), `postingDate`, `status`, `reversedOn`, `lines` (`lineNo`,
  `shipmentNo`, `shipmentLineNo`, `orderNo`, `itemNo`, `locationCode`, `bin`, `lot`, `serials`, `quantity`, `value`,
  `creditedQuantity`, `notCreditedQuantity`); `Journal = true`. *Reverse* / *Tühista* → `sales.reverse-return-receipt`
  { `returnReceiptNo`: `$self`, `postingDate`: `$today` } when `status` = posted.
- New lookup **`sales-return`** (id = label = number, detail the posting date), over a list index like
  `purchase-return`'s; no filters.

Changed records:
- **`purchase-receipt`** gains *Invoice* / *Arvelda* → `purchase.post-invoice` { `vendorId`: `vendorId`, `currency`:
  `currency`, `postingDate`: `$today`, `lines`: `invoiceLines` } when hidden `canInvoice` = `"true"` (posted and some
  line not invoiced). `invoiceLines` is a hidden member shaped as `PurchaseLine` (`description` = the item's
  description, `quantity` = the line's not-invoiced quantity, `unitPrice` = the order's unit price, `receiptNo`,
  `receiptLineNo`; no `account`), one per line with not-invoiced > 0; the existing prefill copies line fields by name
  (`prefillFor`). The person adds the vendor's invoice number and may change prices (the difference is the point of
  matching, orders.md).
- **`sales-shipment`** gains *Invoice* / *Arvelda* → `sales.post-invoice` { `customerId`: `customerId`, `currency`:
  `currency`, `postingDate`: `$today`, `lines`: `invoiceLines` } when `canInvoice` = `"true"`; `invoiceLines` shaped as
  `SalesLine` (`description`, `quantity` = not invoiced, `unitPrice` = the order's price, `shipmentNo`,
  `shipmentLineNo`).
- **Erratum (review of #512, m7):** in both `invoiceLines`, `description` is the **order line's** description (what
  the order said, which the person may have changed from the item's), not the item's; without the order line, the item
  number.
- **`item`** gains *Edit* / *Muuda* → `item.update` { `no`: `$self`, `description`, `unit`, `productGroup`,
  `tracking`, `costingMethod`, `blocked` }; **`location`** gains *Edit* / *Muuda* → `location.update` { `code`:
  `$self`, `name`, `blocked` } (bins through `addBins`, `blockBins`, `unblockBins` in the form).
- **`inventory-posting-setup`** gains *Edit* / *Muuda* → `inventory.set-posting-setup` { `productGroup`: `$self`,
  `inventoryAccount`, `adjustmentAccount`, `purchasePriceVarianceAccount`, `standardRevaluationAccount` } (Inventory);
  **`order-posting-setup`** gains *Edit* / *Muuda* → `order.set-posting-setup` { `productGroup`: `$self`, `grniAccount`,
  `shippedNotInvoicedAccount`, `cogsAccount`, `priceDifferenceAccount` } (Orders).

**Standard cost (Inventory)**
- **`cost-version`** record: `code`, `description`, `effectiveDate`; related list *Items* / *Kaubad* =
  `standard-cost.version-items` by `versionCode`. Actions:
  - *Activate all* / *Aktiveeri kõik* (Inventory): `standard-cost.activate` with `Each` { query
    `standard-cost.version-items`, filters { `versionCode`: `$self`, `costingMethod`: `standard`, `active`: `false` },
    rowPrefill { `itemNo`: `$row.itemNo`, `versionCode`: `$self` }, asked [`postingDate`] }: the standard items of the
    version not yet active in it, in item order;
  - *Roll up* / *Arvuta standardkulu* (Manufacturing, `ExtendRecord`): `standard-cost.roll-up` { `versionCode`:
    `$self` }; the person picks the items (`itemNos` gains `[Reference(item)]`).
- **`standard-cost`** record (id = item no.): `itemNo`, `activeVersion`, `activeFrom`, `entries` (version, source, the
  six elements single-level and rolled-up, total, active, the cost sheet's components and operations). Actions *Set
  standard cost* / *Määra standardkulu* → `standard-cost.set` { `itemNo`: `$self` }; *Activate* / *Aktiveeri* →
  `standard-cost.activate` { `itemNo`: `$self`, `postingDate`: `$today` }.

**Manufacturing (M1)**

| Query | Columns | Search | Default order | Filters | Partitions |
| --- | --- | --- | --- | --- | --- |
| `bom.list` (new) | `itemNo`, `description` text, `currentVersion` text?, `currentValidFrom` date?, `versions` integer, `hasDraft` bool | itemNo, description | itemNo (asc) | hasDraft\* | — |
| `routing.list` (new) | the same columns for routings | itemNo, description | itemNo (asc) | hasDraft\* | — |
| `bom.where-used` | `componentItemNo` text, `itemNo` text, `versionCode` text, `quantityPer` decimal(6) | — | component, item, version | componentItemNo (picker `item`) | componentItemNo |
| `work-center.list` (new) | `code`, `name` text, `kind` enum, `vendorName` text?, `labourRate` decimal(6)?, `machineRate` decimal(6)?, `blocked` bool | code, name | code (asc) | kind\*, blocked\* | — |
| `overhead-rule.list` (new) | `code` text, `basis` enum, `rate` decimal(6), `workCenterCode`, `scopeItemNo`, `scopeProductGroup` text?, `absorptionAccount` text, `validFrom` date | code | code (asc) | basis\* | — (`basis` depends on today's version: a scan) |

"Current" (BOM, routing) is the certified, not closed version with the greatest `validFrom` on or before today, else
null. A work center's rates and an overhead rule's columns are those of the version valid today, else of its earliest
version.

Records:
- **`work-center`** (new): `code`, `name`, `kind`, `vendor` (reference, subcontract only), `blocked`, `rates` (members
  named exactly `validFrom`, `labourRate`, `machineRate`, so `prefillFor` copies them by name into `work-center.update`'s
  `rates`), `dimensions`. *Edit* / *Muuda* → `work-center.update` { `code`: `$self`, `name`, `rates`, `dimensions`,
  `blocked` }.
- **`overhead-rule`** (new): `code`, `versions` (`validFrom`, `basis`, `rate`, `workCenterCode`, `scope`,
  `absorptionAccount`). *New version* / *Uus versioon* → `overhead-rule.set` { `code`: `$self`, `validFrom`: `$today` }.
- **`bom`** and **`routing`** gain hidden `hasDraft` and `hasCertified` (`"true"` / `"false"`, as `project`'s
  `hasBillingPlan`) and the actions *Certify* / *Kinnita* → `bom.certify` (`routing.certify`) { `itemNo`: `$self` } when
  `hasDraft` = true, and *Close version* / *Sulge versioon* → `bom.close-version` (`routing.close-version`) { `itemNo`:
  `$self` } when `hasCertified` = true; the version is picked in the thin form view. New lookups **`bom-version`** and
  **`routing-version`**: filters `itemNo` and `status`; id = label = version code, detail its `validFrom`; without
  `itemNo` they return no option (a version means nothing without its item), without `status` every version of the item.
- **`bom`** gains the related list *Used in* / *Kasutatakse* = `bom.where-used` by `componentItemNo`.

### Filter pickers (amends filter-pickers §1)

New rows of the table "The reference filters of the shipped lists". The column label names the record (FP4); a filter
column whose label today names its id (*Item no.*) gets the record's name. Every lookup has no filters (FP7).

| Query | Filter | Lookup | Label en / et |
| --- | --- | --- | --- |
| `stock.document-list` | `locationCode` | `location` | Location / Ladu |
| `stock.document-list` | `itemNo` | `item` | Item / Kaup |
| `stock.on-hand`, `stock.position`, `stock.ledger` | `itemNo` | `item` | Item / Kaup |
| `stock.on-hand`, `stock.position`, `stock.ledger` | `locationCode` | `location` | Location / Ladu |
| `standard-cost.list` | `activeVersion` | `cost-version` | Cost version / Kuluversioon |
| `sales.order-list` | `customerId` | `customer` | Customer / Klient |
| `sales.order-list`, `purchase.order-list` | `itemNo` | `item` | Item / Kaup |
| `sales.shipment-list` | `orderNo` | `sales-order` | Sales order / Müügitellimus |
| `sales.shipment-list`, `sales.return-list` | `customerId` | `customer` | Customer / Klient |
| `purchase.order-list`, `purchase.receipt-list`, `purchase.return-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `purchase.receipt-list` | `orderNo` | `purchase-order` | Purchase order / Ostutellimus |
| `bom.where-used` | `componentItemNo` | `item` | Component / Komponent |

(One row per query in the test table; a cell naming several queries stands for one row each.)

### Reads, tenancy and determinism

- Every new list is a list index partitioned by `{company}` and by the filters in its "Partitions" column
  (`{company}|{filter}:{value}`); other filters and search are filtering scans. A cursor is bound to its query and
  parameters (LV9). No list reads a whole category (`AllStatesWithinCapAsync` is not used).
- Every read and lookup is company-scoped: partitions and record streams start with the company of `X-Company-Id`; a
  record id of another company is "This record does not exist" (U55).
- Reads only: no new command, handler, event or posting. "Today" for current versions and rates is `ReadScope.Today`.
  Every action runs existing commands through the existing simulate-first forms, or (`Each`) one plan simulated before
  it executes (rule 3).
- `listViewForEntity` (U54) picks the first grid view listing the entity **in navigation order** (section `order`, then
  `navOrder`) among the views the person may see; when every such view is hidden by scope, the first in navigation order
  regardless (the breadcrumb is navigation, U48). Registration order no longer matters.

### Production orders (M2, placeholder)

The `manufacturing` section reserves `navOrder` 10 (`production.order-list`), 20 (`production.posting-list`) and 30
(`production.wip`) for #151. This change registers none of them, no view, query or record of production orders, and
no M2 command appears in a list or record of this change.

*Amended by `production-web.md` (#517):* the reserved places are filled there (production orders 10, production
postings 20, work in progress 30, plus WIP reconciliation 32 and absorption 35). OW1, OW3 and OW4 read with that spec's
PW1 to PW3.

## 1. Navigation

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW1 | The shipped distribution | `GET /views` | Every view of the entries table exists with exactly that section id, en/et title, section `order`, `navOrder`, `scope` and `query`; RN61 holds with nine section ids (`sales`, `purchases`, `inventory`, `manufacturing`, `finance`, `projects`, `crm`, `banking`, `setup`): no two views of a section share a `navOrder`, every view of a section carries the same title and order |
| OW2 | The shipped views; the admin | Open `/views/item.list` with nothing remembered | Sidebar headings *Sales*, *Purchases*, *Inventory*, *Manufacturing*, *Finance*, *Projects and services*, *CRM*, *Banking and inbox*, *Setup* (amends RN65); *Inventory* open with *Items* current; the others closed |
| OW3 | The admin | Open *Sales*, *Purchases*, *Inventory*, *Manufacturing* | Sales: Customers, Quotes, Sales orders, Shipments, Sales invoices, Sales credit memos, Customer returns. Purchases: Vendors, Purchase orders, Receipts, Purchase invoices, Purchase credit memos, Returns to vendors, Inbound e-invoices. Inventory: Items, Locations, Stock documents, Stock on hand, Stock value, Stock ledger, Cost versions, Standard costs, Inventory posting setup, Order posting setup. Manufacturing: BOMs, Routings, Where used, Work centers, Overhead rules. Nothing for production orders (*amended by production-web PW2:* Production orders, Production postings, Work in progress, WIP reconciliation and Absorption come first) (*amended by shop-floor-planning-board §1, #154:* Shop floor terminal at 15 and Planning board at 25) |
| OW4 | The accountant (no `inventory.setup`, `manufacturing.setup`, `standard-cost.manage`) | Read the sidebar | *Inventory* without cost versions, standard costs and the two posting setups; no *Manufacturing* heading (*amended by production-web PW3:* a *Manufacturing* heading with the five production entries and no M1 setup list). `GET /queries/bom.list` with her token answers 200 (hiding is navigation only, U48) |
| OW5 | Estonian UI (amends RN71) | Read the sidebar | *Avaleht*, *Müük*, *Ost*, *Ladu*, *Tootmine*, *Finants*, *Projektid ja teenused*, *Kliendisuhted*, *Pank ja sisendkaust*, *Seadistus*; every title of the entries table in Estonian (*Tagastused hankijatele*, …) |
| OW6 | The admin | Open `item/WIDGET`, `sales-order/SO-1`, `purchase-return/PRT-1`, `bom/TABLE`, `cost-version/STD-2026`, `standard-cost/TABLE` | Breadcrumbs *Items › WIDGET* (not *Stock on hand*, whatever the registration order), *Sales orders › SO-1*, *Returns to vendors › PRT-1*, *BOMs › TABLE*, *Cost versions › STD-2026*, *Standard costs › TABLE*; the sidebar marks that entry current and opens its section |
| OW6a | The accountant | Open `cost-version/STD-2026` | Breadcrumb *Cost versions › STD-2026* (the only list of the entity, hidden from her: the first in navigation order regardless) |
| OW7 | The views | `validateView` on every new grid and thin form view | No issue: columns and filters are fields of the query; every form view names an existing command and has an en and et title; every `lookupFilter` names filters its lookup declares (`itemNo`, `status`); `create` is `false` or a form view. A grid with `create: true` → `view.invalid-shape` at `create` |
| OW8 | The admin; the accountant | The *New* button of each list | The lists with a *New* in the entries table show it under the form view's title (*New sales order*, *New stock receipt*, …) or the create command's label; the lists marked none (shipments, receipts, on hand, stock value, ledger, where used) show none, though their entities have `item.create` etc.; the accountant sees *New* only where she may run the command |

## 2. Inventory

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW10 | Items WIDGET, PAINT, SCANNER, FILTER (SCANNER blocked) | `item.list`; `?q=paint`; `?tracking=lot`; `?blocked=true`; `?costingMethod=fifo`; `?sort=-no` | FILTER, PAINT, SCANNER, WIDGET; PAINT; PAINT; SCANNER; FILTER; the exact reverse. Options shown as *Lot* / *Partii*, *FIFO*, *Moving average* / *Libisev keskmine* |
| OW11 | — | `item.list?sort=description` | 400 `query.invalid-sort`, field `sort`, the message naming `no` (decision 6) |
| OW12 | WIDGET | Open the row; *Edit* | `/records/item/WIDGET` with related lists *On hand* and *Stock ledger*; `item.update` prefilled with WIDGET's fields; a new description shows on the record and the list |
| OW13 | MAIN (bins A-01, A-02), SHOP | `location.list`; open MAIN; *Edit* | MAIN, SHOP with *Bins required* Yes / No; the record lists A-01 and A-02; `location.update` prefilled with `code`, `name`, `blocked` |
| OW14 | ST-1 (receipt, MAIN, 1 Nov), ST-2 (issue, SHOP, 5 Nov, reversed), ST-3 (transfer MAIN → SHOP, 10 Nov), ST-10 (count, MAIN, 10 Nov) | `stock.document-list`; `?kind=transfer`; `?locationCode=SHOP`; `?postingDateFrom=2026-11-05&postingDateTo=2026-11-09`; `?reversed=true`; `?q=st-1` | ST-10, ST-3, ST-2, ST-1; ST-3; ST-3, ST-2 (a transfer is listed under both locations); ST-2; ST-2; ST-10, ST-1 (`st-1` is a prefix of ST-10) |
| OW15 | OW14 | *New* | The *New stock receipt* form with posting date today and the journal-lines preview; posting it lists the new document first |
| OW16 | WIDGET at MAIN/A-01 10; PAINT lot L1 (expiry 31 Dec 2026) at SHOP 4; SCANNER serials S-1, S-2 at MAIN/A-02 | `stock.on-hand`; `?itemNo=PAINT`; `?q=s-2` | PAINT SHOP lot L1 31.12.2026 4; SCANNER MAIN A-02 S-1 1; SCANNER MAIN A-02 S-2 1; WIDGET MAIN A-01 10 (item, location, bin, lot, serial order), each with description and unit; PAINT's row; S-2's row |
| OW17 | OW16 | Activate the row of S-2, on the grid page and in the *On hand* related list of `item/SCANNER` | Both open `/records/item/SCANNER` (`OpenField` `itemNo`), never `/records/item/{row id}` |
| OW17a | A toy query with `OpenField` `itemNo` and a row whose `itemNo` is empty | Render the grid | That row is not a link; the others are. A toy query naming an `OpenField` member its row type lacks → catalog problem naming the query and the member |
| OW18 | WIDGET at MAIN 10 for 125.00, WIDGET at SHOP 4 for 50.00, FILTER at MAIN with cost pending | `stock.position`; `?itemNo=WIDGET`; `?costPending=true` | FILTER … *Cost pending* Yes; WIDGET *Widget* PCS MAIN 10 125.00 12.500000; WIDGET SHOP 4 50.00 12.500000; WIDGET's two rows; FILTER's row. Activating a row opens `item/{itemNo}` |
| OW19 | The ledger of OW14 and INV92; GR-1 (purchase receipt, 1 Nov) and SH-1 (shipment, 5 Nov) of WIDGET | `stock.ledger?itemNo=WIDGET&postingDateFrom=2026-11-03`; activate an ST-3 row, the SH-1 row; the same in the item's *Stock ledger* related list | Lines of 3 Nov and later, newest first, *Transfer in* / *Ülekanne sisse* and *Shipment* / *Lähetus*; the ST-3 row and its document number open `stock-document/ST-3`, the SH-1 row `sales-shipment/SH-1`; with `postingDateFrom=2026-11-01` the GR-1 row opens `purchase-receipt/GR-1`; an `SV` (standard revaluation) row is plain text |
| OW19a | — | `stock.ledger?from=2026-11-03` | 400 `query.unknown-filter`, field `from` (decision 5) |
| OW20 | Inventory posting setups GOODS (1500, 4000) and PRODUCTS (1530, 4000, 4040, 4060) | `inventory-posting-setup.list`; open GOODS; *Edit* | GOODS 1500 4000 — —; PRODUCTS 1530 4000 4040 4060; the record with its warnings (`inventory.unreferenced-balance` when it applies); `inventory.set-posting-setup` prefilled with `productGroup` GOODS and the stored accounts |
| OW21 | OW20 | *New* on the list | The *Set inventory posting setup* form, empty |
| OW22 | Order posting setup GOODS (2110, 1510, 4010, 4020) | `order-posting-setup.list`; open GOODS; *Edit* | One row with the four accounts; the record; `order.set-posting-setup` prefilled |
| OW23 | 3 000 items, 20 000 on-hand rows, 20 000 ledger lines, 20 000 documents | The first, a middle and the last page of 100 of each inventory list, unfiltered and with each partitioned filter and range | The right rows; reads O(page). With a scan filter (`blocked`, `reversed`, `costPending`) or a search: at most `ScanBudget` index rows a page, then an early page with a cursor (LU69) |

## 3. Orders

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW30 | PO-1 (V1, 1 Nov, issued), PO-2 (V2, 3 Nov, draft, USD) | `purchase.order-list`; `?vendorId=V1`; `?status=draft`; `?orderDateFrom=2026-11-02`; `?q=supplier` | PO-2 *Supplier Inc* *Draft* / *Mustand*, PO-1 *Tarnija OÜ* *Issued* / *Saadetud*, received and invoiced *None* / *Puudub*; PO-1; PO-2; PO-2; PO-2 |
| OW30a | — | `purchase.order-list?from=2026-11-02`; `sales.order-list?to=2026-11-04` | 400 `query.unknown-filter`, fields `from`, `to` (decision 5) |
| OW31 | OW30 | Open PO-1; *Receive* | `purchase-order/PO-1` with its actions (orders.md); posting GR-1 puts it first on `purchase.receipt-list` with *Tarnija OÜ* |
| OW32 | GR-1 for PO-1 (W 10 × 12.50 and W 4 × 10.00), GR-2 for PO-2 (reversed) | `purchase.receipt-list?vendorId=V2`; `?reversed=true`; `?orderNo=PO-1`; `?postingDateFrom=2026-11-02` | GR-2; GR-2; GR-1; those of 2 Nov and later |
| OW33 | GR-1, nothing invoiced | *Invoice* on `purchase-receipt/GR-1` | The `purchase.post-invoice` form with vendor V1, currency EUR, posting date today and two lines: *Widget* 10 × 12.50 GR-1/1 and *Widget* 4 × 10.00 GR-1/2, no account; after the person adds the vendor's number, simulate and execute post as orders.md OR40; GR-1 then shows not invoiced 0 and no *Invoice* (`canInvoice` false). On GR-2 (reversed) *Invoice* is not offered |
| OW34 | SO-1 (C1, released), SO-2 (C2, draft), SH-1 shipping 5 W of SO-1 at 20.00 | `sales.order-list`; `?customerId=C2`; `sales.shipment-list`; open SH-1; *Invoice* | SO-2 *Ostja OÜ*, SO-1 *Klient AS*; SO-2; SH-1 *Klient AS* order SO-1; the record with *Reverse* and *Invoice*; `sales.post-invoice` prefilled with C1, EUR, today and one line *Widget* 5 × 20.00 SH-1/1 |
| OW35 | PRT-1: V1 returns 2 W of GR-1 (not credited, 25.00); PRT-2 returned and fully credited | `purchase.return-list`; `?vendorId=V1`; open PRT-1 | PRT-2, PRT-1 with not credited 0.00 and 25.00; both; the record lists GR-1 line 1, WIDGET, MAIN, A-01, 2, 25.00, not credited 2 / 25.00, and offers *Reverse* |
| OW36 | OW35 | *Reverse* on PRT-1, with reason; *Reverse* on PRT-2 | `purchase.reverse-return-shipment` prefilled with PRT-1 and today, simulated, executed; PRT-1 shows *Reversed* / *Tühistatud* and its date, and no *Reverse*. PRT-2: refused `purchase.return-credited` with its text |
| OW37 | SRT-1: C1 returns 1 W of SH-1, not credited | `sales.return-list`; open SRT-1; *Reverse* | SRT-1 *Klient AS* not credited 1; the record (credited 0, not credited 1); `sales.reverse-return-receipt` prefilled with SRT-1 and today |
| OW38 | SRT-1 | `GET /lookup/sales-return?q=srt` | SRT-1 with its date |
| OW39 | SO-1 of C1; then C1 renamed "Klient AS (uus)" | `sales.order-list` | SO-1 shows *Klient AS (uus)*: the name is read when the page is read; no list index sort key or partition holds a name (decision 7) |
| OW39a | 20 000 sales orders of 40 customers; one customer *Zeta OÜ* with 3 orders | `sales.order-list` page of 100; `?q=zeta` | The page reads O(page) with at most one customer read per distinct customer on it (≤ 40); the search scans at most `ScanBudget` index rows a page and reads each of the 40 customers at most once per page read; following the cursors finds Zeta's 3 orders, each once |
| OW39b | 20 000 sales orders of C1, 3 of C2 | `sales.order-list?customerId=C2` | C2's 3; reads O(page) |

## 4. Standard cost (Inventory section)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW50 | STD-2026 (effective 1 Nov) and STD-2027 (effective 1 Jan 2027) | `cost-version.list`; *New* | STD-2027, STD-2026; the *New cost version* form |
| OW51 | STD-2026 of the givens after G-STOCK only (BOARD 100 at 400.00, SCREW 1 000, RESIN 20, STEEL 100, CONTROLLER 5; nothing made yet) | Open `cost-version/STD-2026` | *Items*, in this order: BOARD standard set 4.000000, active STD-2026 4.000000, on hand 100, revaluation 0.00, active Yes; CONTROLLER specific set 200.000000, on hand 5, active version, revaluation and active empty; MACHINE-S standard roll-up 820.000000, on hand 0, revaluation 0.00, active Yes; NUT standard set 0.333333, 0, 0.00, Yes; RESIN FIFO set 7.600000, 20, empty; SCREW average set 0.100000, 1 000, empty; STEEL average set 100.000000, 100, empty; TABLE standard roll-up 67.470000, 0, 0.00, Yes; TABLE-P standard roll-up 79.470000, 0, 0.00, Yes |
| OW52 | Version STD-SET (effective 1 Jan 2027) with TABLE set to 70.000000; after G-MO1 TABLE is on hand 10 at PLANT valued 674.70 | `standard-cost.version-items?versionCode=STD-SET` | TABLE: standard, source set, 70.000000, active STD-2026 67.470000, on hand 10, revaluation 25.30, active No |
| OW53 | — | `standard-cost.version-items` without `versionCode` | 400 `query.invalid-filter`, field `versionCode` (`QueryRefusedException`) |
| OW54 | **Version STD-2027** (effective 1 Jan 2027), created today with entries set by hand: BOARD 4.200000, SCREW 0.110000 (planned), RESIN 7.800000 (planned); no TABLE or TABLE-P entry | *Roll up* on `cost-version/STD-2027`; pick TABLE-P | The `standard-cost.roll-up` form with `versionCode` STD-2027 and `itemNos` a list of item pickers; executing it rolls TABLE, then TABLE-P (components first), with the rates valid on 1 Jan 2027 (ASSY 32.00): TABLE material 22.460000 (BOARD 16.80, SCREW 1.76, RESIN 3.90), material-overhead 1.123000, labour 25.000000, machine 15.000000, manufacturing-overhead 6.000000, total 69.583000; TABLE-P material 69.583000, subcontracting 12.000000, total 81.583000. *Items* shows both with source roll-up |
| OW54a | The accountant with `standard-cost.manage` but not `manufacturing.setup`; a distribution without the Manufacturing module | Open `cost-version/STD-2027` | *Roll up* is offered when `/me/commands` lists `standard-cost.roll-up`; without the Manufacturing module the record has no *Roll up* and everything else works (the `ExtendRecord` is absent, Inventory never names the command) |
| OW55 | STD-2027 after OW54 (BOARD set, SCREW and RESIN planned, TABLE and TABLE-P rolled); BOARD 100 on hand at 400.00; periods to February 2027 open | *Activate all*, posting date 1 Jan 2027 | The web reads `standard-cost.version-items?versionCode=STD-2027&costingMethod=standard&active=false`: BOARD, TABLE, TABLE-P; **SCREW and RESIN are left out** (not standard). One plan of three `standard-cost.activate` steps in that order is simulated and shown: BOARD revaluation 20.00 (SV entry 1500 +20.00 / 4060 −20.00), TABLE 0.00, TABLE-P 0.00, total 20.00. *Execute* posts the same `planId` and command ids to `POST /plans`; afterwards the three rows show active Yes and a second *Activate all* finds nothing (OW57) |
| OW56 | OW55's state, posting date 31 Dec 2026 | *Activate all* | Simulation refused at its first step: *BOARD: …* the en/et text of `standard-cost.before-effective`; no *Execute*; nothing written |
| OW57 | STD-2026 (every standard item already active in it) | *Activate all* | *Nothing to activate.* / *Pole midagi aktiveerida.*; nothing sent |
| OW58 | A version with 251 standard items not active in it (`limits.planMaxSteps` 250) | *Activate all* | Nothing sent; *Activate all can take at most 250 items; this version has 251 to activate. Activate them one by one or ask an agent to split the plan.* / *Kõik korraga saab aktiveerida kuni 250 kaupa; selles versioonis on aktiveerida 251. Aktiveeri kaubad ükshaaval või lase agendil plaan osadeks jagada.* The number is the metadata's, not a constant of the web |
| OW58a | A plan whose simulation or execution carries warnings (amended by `command-warnings.md` CW55–CW57, #324) | *Activate all*; *Execute* | A count of the warnings above the table, each warning on its row (follow-ups' after the table, by command label), *Execute* still enabled; after executing *Done* and the warnings by row |
| OW59 | The kernel configured with `MaxSteps` 100 (test host) | `GET /contracts` UI metadata | `limits.planMaxSteps` is 100 |
| OW60 | Items BOARD, TABLE, TABLE-P, MACHINE-S, NUT with standards; WIDGET without | `standard-cost.list`; `?activeVersion=STD-2026`; open TABLE | BOARD, MACHINE-S, NUT, TABLE, TABLE-P (and the planned-cost items SCREW, RESIN, STEEL, CONTROLLER with empty active columns); the five standard ones; TABLE's entries per version with single-level and rolled-up elements and the cost sheet; *Set standard cost* / *Määra standardkulu* and *Activate* / *Aktiveeri* |
| OW61 | The accountant (no `standard-cost.activate`) | Open `cost-version/STD-2026` and `standard-cost/TABLE` | No *Activate all*, no *Activate* (ui-permissions) |

## 5. Manufacturing (M1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW70 | BOMs of the givens; TABLE has V1 certified from 1 Oct and V2 draft from 1 Nov | `bom.list`; `?hasDraft=true`; `?q=table` | KIT, MACHINE, MACHINE-S, TABLE, TABLE-P with current version V1 from 1 Oct, TABLE with 2 versions and *Has draft* Yes; TABLE; TABLE, TABLE-P |
| OW71 | OW70 | Open `bom/TABLE` | Versions V1 (certified: BOARD 4, SCREW 16, RESIN 0.5) and V2 (draft); *Certify* and *Close version*; *Used in*: TABLE-P V1 1 |
| OW72 | OW71 | *Certify* | The *Certify BOM version* form with `itemNo` TABLE; the picker asks `bom-version?itemNo=TABLE&status=draft` and offers V2 only; simulate, execute: V2 certified, *Certify* no longer offered |
| OW73 | OW72 | *Close version*, pick V1 | The picker offers V1 and V2; after closing V1 the list shows TABLE's current version V2 (from 1 Nov) |
| OW74 | A BOM whose versions are all closed | Open it | Neither *Certify* nor *Close version* |
| OW75 | — | `GET /lookup/bom-version?q=v`; `?itemNo=TABLE` | No option; V1, V2 (every status) |
| OW76 | Routings of TABLE, TABLE-P, MACHINE, MACHINE-S | `routing.list`; open `routing/TABLE`; *Certify*, *Close version* | As OW70–OW75 for `routing.certify`, `routing.close-version` and `routing-version` |
| OW77 | OW70 | `bom.where-used?componentItemNo=RESIN`; activate the KIT row; activate the TABLE-P row of *Used in* on `bom/TABLE` | KIT V1 0.5, TABLE V1 0.5; `bom/KIT` (`OpenField`); `bom/TABLE-P` (the same in a related list); the filter is an item picker labelled *Component* / *Komponent* |
| OW78 | Work centers of the givens; today 20 Nov | `work-center.list`; `?kind=subcontract`; open ASSY | ASSY 32.000000 / 0.000000 (the version valid today), CNC 30.000000 / 50.000000, FIT, PLANE, SORT, SUBPAINT (*Subcontract* / *Allhange*, subcontractor *Värvimine OÜ*, no rates); SUBPAINT; ASSY's rate versions 1 Oct 30.00 and 4 Nov 32.00 |
| OW79 | ASSY | *Edit*; append a rate version from 1 Dec; append instead one from 1 Nov | `work-center.update` prefilled with `code` and both stored rates (copied by name); the 1 Dec version is saved; the 1 Nov one is refused `work-center.rate-version-past`, field `rates[2].validFrom` (MF2) |
| OW80 | OH-CNC, MOH-T | `overhead-rule.list`; `?basis=material-percent`; open OH-CNC; *New version* | MOH-T *Material %* / *Materjali %* 5.000000 item TABLE 4430 1 Oct, OH-CNC *Work center hour* 20.000000 CNC 4430 1 Oct (code order: MOH-T, OH-CNC); MOH-T; the record's versions; `overhead-rule.set` prefilled with OH-CNC and today |

## 6. Paging, tenancy and contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| OW90 | Demo OÜ and Teine OÜ (WIDGET-2, SO-1, SRT-1 of its own) | Every list of this spec in Demo OÜ, unfiltered and with each filter; `lookup/sales-return?q=srt`, `lookup/bom-version?itemNo=WIDGET-2`, `lookup/routing-version?itemNo=WIDGET-2` | Never a row or option of Teine OÜ; `/records/item/WIDGET-2` in Demo OÜ is "This record does not exist" with *Back to Items* (U55) |
| OW91 | 20 000 rows per new list (work centers, BOMs, routings, returns, cost versions, standard costs, posting setups) | Page through with limit 500 and `after`; read the last page | Every row once, in order; the last page has no `X-Next-After`; each page reads O(page), except `standard-cost.version-items` (decision 8) |
| OW92 | Random saves, certifications, closes, returns, reversals and activations | Page through every new list on the live kernel and on its replay, on both kernels | Identical pages and cursors (property, as L26, L27) |
| OW93 | — | Simulate any command of this spec's actions, and an *Activate all* plan | Every list and record reads as before (simulate writes no index entry, L2) |
| OW94 | — | `?after=garbage` on any new list | 400 `query.invalid-paging` |
| OW95 | The shipped distribution | Generate contracts | The new queries, records and lookups are in UI metadata and OpenAPI with en/et labels on every column and option; `queries[].openField` on `stock.on-hand`, `stock.position`, `bom.where-used` and `stock.ledger`; `[Link]` on `stock.ledger`'s `documentNo`; `limits.planMaxSteps`; `filterLookups` exactly as the filter-pickers table (FP3, FP4); `standard-cost.roll-up`'s `itemNos` is a list of `item` references; no command is added; the MCP read tools list the new queries |
| OW96 | Mock server | `npm run dev:mock` | Serves the new views and a few rows per list, so the screenshot run shows the two new sections (no scenario of its own) |

## Tests that change

- `tests/NewDay.Modules.Orders.Tests/ReadModelTests.cs:39` (`from` / `to` on `purchase.order-list` → `orderDateFrom` /
  `orderDateTo`); `tests/NewDay.Modules.Orders.Tests/O2/SalesReadModelTests.cs:233` (the same on `sales.order-list`);
  `tests/NewDay.Modules.Inventory.Tests/ReadModelTests.cs:175` (`from` on `stock.ledger` → `postingDateFrom`).
  (`B/CostPendingCloseTests.cs` reads the `from` / `to` arguments of `period.close-blocked`, not a filter: unchanged.)
- `tests/NewDay.Contracts.Tests/FilterPickersContractTests.cs` (FP3, FP4): the new picker rows.
- The navigation tests of RN61, RN65 and RN71 (nine sections, the new headings); the U54 breadcrumb tests
  (navigation order).
- Every test asserting an Estonian vendor label of Orders (*Tarnija* → *Hankija*, decision 11).

## Invariants (property-tested)

- Every page of every list returns each row once, in its order, and only rows of the caller's company (OW91, OW92).
- Replay = state for every new list index (OW92); simulate writes no index entry (OW93).
- RN61 with nine sections: one place per navigation entry, one title and order per section (OW1).
- *Activate all* never sends a plan its simulation refused, and executes exactly the simulated plan (OW55, OW56).

## Texts (en / et)

Sections, view and form titles and record action labels are in the tables above. Columns reuse the labels already on the
rows and records; new ones:

| Member | en | et |
| --- | --- | --- |
| `customerName` / `vendorName` | Customer / Vendor | Klient / Hankija |
| `notCreditedQuantity` / `notCreditedValue` / `creditedQuantity` | Not credited / Not credited value / Credited | Kreediteerimata / Kreediteerimata väärtus / Kreediteeritud |
| `purchasePriceVarianceAccount` / `standardRevaluationAccount` | Purchase price variance / Standard revaluation | Ostuhinna hälve / Standardkulu ümberhindlus |
| `currentVersion` / `currentValidFrom` / `versions` / `hasDraft` | Current version / Valid from / Versions / Has draft | Kehtiv versioon / Kehtib alates / Versioone / Mustand olemas |
| `labourRate` / `machineRate` / work center `vendorName` | Labour rate / Machine rate / Subcontractor | Tööjõu määr / Masinatöö määr / Alltöövõtja |
| `scopeItemNo` / `scopeProductGroup` / `absorptionAccount` | Item / Product posting group / Absorption account | Kaup / Toote konteerimisgrupp / Kapitaliseerimise konto |
| `effectiveDate` | Effective date | Kehtivuse kuupäev |
| `activeVersion` / `activeFrom` / `activeTotal` | Active version / Active from / Active standard | Aktiivne versioon / Aktiivne alates / Aktiivne standard |
| `source` / `total` / `quantityOnHand` / `revaluation` / `active` | Source / New standard / On hand / Revaluation / Active | Allikas / Uus standard / Laos / Ümberhindlus / Aktiivne |
| Related lists *Used in*, *Items* | Used in / Items | Kasutatakse / Kaubad |
| *Activate all*: none to do | Nothing to activate. | Pole midagi aktiveerida. |
| *Activate all*: over the cap (`{max}`, `{count}`) | Activate all can take at most {max} items; this version has {count} to activate. Activate them one by one or ask an agent to split the plan. | Kõik korraga saab aktiveerida kuni {max} kaupa; selles versioonis on aktiveerida {count}. Aktiveeri kaubad ükshaaval või lase agendil plaan osadeks jagada. |
| *Activate all*: refused step (`{row}`, `{error}`) | {row}: {error} | {row}: {error} |

Option labels (`[Option]`, value: en / et):

| Column | Options |
| --- | --- |
| `tracking` | `none` None / Puudub · `lot` Lot / Partii · `serial` Serial number / Seerianumber · `lot-and-serial` Lot and serial number / Partii ja seerianumber |
| `costingMethod` | `average` Moving average / Libisev keskmine · `fifo` FIFO / FIFO · `standard` Standard / Standardkulu · `specific` Specific / Individuaalne |
| `stock.document-list` `kind` | `receipt` Receipt / Sissetulek · `issue` Issue / Väljaminek · `transfer` Transfer / Ülekanne · `bin-move` Bin move / Riiulivahetus · `count` Count / Inventuur |
| `stock.ledger` `kind` | `receipt` Receipt / Sissetulek · `issue` Issue / Väljaminek · `transfer-out` Transfer out / Ülekanne välja · `transfer-in` Transfer in / Ülekanne sisse · `bin-move` Bin move / Riiulivahetus · `bin-move-out` Bin move out / Riiulilt välja · `bin-move-in` Bin move in / Riiulile sisse · `count` Count / Inventuur · `count-surplus` Count surplus / Inventuuri ülejääk · `count-shortage` Count shortage / Inventuuri puudujääk · `reversal` Reversal / Tühistamine · `purchase-receipt` Purchase receipt / Kauba vastuvõtt · `price-difference` Price difference / Hinnavahe · `shipment` Shipment / Lähetus · `purchase-return` Return to vendor / Tagastus hankijale · `sales-return` Customer return / Kliendi tagastus · `standard-revaluation` Standard revaluation / Standardkulu ümberhindlus |
| `costStatus` | `pending` Pending / Ootel · `costed` Costed / Arvestatud |
| Purchase order `status` | `draft` Draft / Mustand · `issued` Issued / Saadetud · `cancelled` Cancelled / Tühistatud · `closed` Closed / Suletud |
| Sales order `status` | `draft` Draft / Mustand · `released` Released / Kinnitatud · `cancelled` Cancelled / Tühistatud · `closed` Closed / Suletud |
| `receiptStatus` / `shipmentStatus` / purchase `invoiceStatus` | `none` None / Puudub · `partial` Partial / Osaliselt · `full` Full / Täielikult |
| Sales `invoiceStatus` | `none` None / Puudub · `partial` Partial / Osaliselt · `invoiced` Invoiced / Arveldatud |
| Work center `kind` | `internal` Internal / Sisemine · `subcontract` Subcontract / Allhange |
| `basis` | `work-center-hour` Work center hour / Töökeskuse tund · `material-percent` Material % / Materjali % · `per-unit` Per unit / Ühiku kohta |
| `source` | `set` Set / Määratud · `roll-up` Roll-up / Arvutatud |

**Erratum (orchestrator, #512):** on `standard-cost.list` the `activeVersion` column is labelled *Cost version* /
*Kuluversioon*, as the filter-pickers table above (FP4) says; the *Active version* / *Aktiivne versioon* row of this
table applies to `standard-cost.version-items` and the `standard-cost` record only. FP4 wins.

## Not covered

- Production orders, postings, WIP, variances, cycles, lot trace and every other M2–M5 read (#151 and later): only the
  reserved places above. *Amended:* production orders, postings, WIP, its reconciliation and absorption are specified
  in `production-web.md` (#517); cycles, lot trace and the other M3–M5 reads stay out.
- `cost.pending`, `cost.layers`, `item.availability`, the open-order-line and not-invoiced lists as sidebar entries;
  they stay related lists or REST/MCP reads.
- `inventory.setup-warnings` as a page; the manufacturing posting setup and settings records and lists.
- Designed document layouts for orders (orders.md: with the "about eight core documents"); forms stay generated.
- Sorting by columns other than the default order (decision 6); a *New* menu with several create commands on one list
  (stock documents offer the receipt; issues, transfers, counts and bin moves come from the palette).
- *Activate all* over more than `limits.planMaxSteps` items (split by hand or by an agent).

## Decisions (orchestrator)

Rulings of 4 Dec 2026 on the spec review are marked **Ruled**; the others stand as recommended and are logged on #194.

1. **Where order documents go.** Sales-side documents in *Sales*, purchase-side in *Purchases*, in document-flow order;
   two new sections only, *Inventory* (25) and *Manufacturing* (27).
2. **Scopes that hide entries.** Documents, master data and stock lists by nothing; posting setups by `inventory.setup`;
   cost versions and standard costs by `standard-cost.manage`; BOMs, routings, where used, work centers and overhead
   rules by `manufacturing.setup`. *Amended by production-web decision 1:* production orders, postings, WIP and
   absorption by nothing; the WIP reconciliation by `cost.adjust`.
3. **Rows that open another record.** **Ruled (M1):** `OpenField` for on-hand, position and where-used; the stock ledger
   uses the existing `[Link(entityField, idField)]` with a hidden `documentEntity` derived from `kind` at read time, so
   order-document rows open their real records. Both apply to the grid page and related lists.
4. **Activate all.** **Ruled (B1, B2):** the `Each` mechanism; the cap is the kernel's plan limit exposed as
   `limits.planMaxSteps`, never copied (OW58, OW59); `standard-cost.version-items` gains `costingMethod`, and the row
   filter is explicit: standard items not yet active in the version (OW55).
5. **Date ranges.** **Ruled (M3):** hidden `from` / `to` become `[RangeFilter]` on the shown date; orders.md and
   inventory.md amended in this commit; the tests that change are listed above; `vendorId` on `purchase.order-list`
   (and `purchase.receipt-list`) is a newly declared filter.
6. **Sorting.** Default order and its reverse only in this change.
7. **Party names.** **Ruled (M9):** read at read time, cached per distinct party id within a page or scan (OW39a).
8. **`standard-cost.version-items` bound.** O(page + positions of the page's items), outside the O(page) property; non-standard
   rows carry null revaluation and active (**Ruled, M8**).
9. **Who registers the standard cost reads.** **Ruled (minor 13):** Inventory registers `cost-version.list`,
   `standard-cost.list`, `standard-cost.version-items` and both records, in the *Inventory* section, because standard
   cost applies to purchased items too. Manufacturing adds only *Roll up* through `ExtendRecord("cost-version", …)`,
   which exists for exactly this (payments extends the customer record); Inventory never names a Manufacturing command
   (OW54a).
10. **Order posting setup list.** Included.
11. **Vendor term.** **Ruled (M2, minor 14):** *Hankija* everywhere. Every Estonian Orders label and text that says
    *tarnija* says *hankija* (field labels *Hankija*, *Hankija saateleht*, *Hankija viide*; *Konteeri tagastus hankijale*,
    *Tühista tagastus hankijale*; event and error texts likewise); orders.md "Labels" amended. Vendor names (*Tarnija
    OÜ*) are data and stay.
12. **Pickers.** **Ruled (M2):** `[Filter(Lookup = …)]`, never `[Reference]`; filter-pickers §1 amended with the table
    above.
13. **Invoice on receipts and shipments.** **Ruled (M4):** the existing `purchase.post-invoice` and `sales.post-invoice`
    already take matched lines (`receiptNo` / `receiptLineNo`, `shipmentNo` / `shipmentLineNo`), so *Invoice* is added
    with a hidden `invoiceLines` member copied by name (OW33, OW34). Posting setup records get *Edit* / *Muuda*.
14. **No create.** **Ruled (M5):** `create: false` on grid views.
15. **Form titles and previews.** **Ruled (M6):** the thin form views table; posting forms carry
    `preview: "journal-lines"`.

## Errata (manufacturing M2, #151)

- **E1 (OW1/OW3, "Production orders (M2, placeholder)").** Manufacturing M2 ships production queries and records
  (`production.order-list`, `production.wip`, `production.absorption`, `production.fixed-overhead-actual`, the
  `production-order` record, ...) but no web list. The placeholder now holds for views only: `navOrder` 10, 20 and 30 of
  the `manufacturing` section stay reserved, and no view or navigation item of production orders ships (no view id and
  no view query starting `production.`). The "no production query or record" half is dropped.
- **E2 (production-web, #517).** Supersedes E1's views-only placeholder: `production-web.md` registers the views
  `production.order-list` (10), `production.posting-list` (20), `production.wip` (30), `production.wip-reconciliation`
  (32) and `production.absorption` (35) and their navigation items. The E1 test asserting no view query starting
  `production.` goes (production-web "Tests that change").
