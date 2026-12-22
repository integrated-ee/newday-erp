# Production orders in the web — order, posting and WIP lists, the production order record, absorption, lots and the costing method change

**Goal.** Villem runs production from the web app the way he runs sales and stock today. The *Manufacturing* section
opens with *Production orders*, *Production postings* and *Work in progress*. Every entry is a paged grid with
search, a filter bar, sort and pickers, and every row opens its record. The production order record shows:
- what was planned and what happened: components, operations and outputs;
- the cost by element, the WIP and what each unit cost;
- reservations and shortages, variances by type (standard outputs) and the order's postings.

The record offers the M2 commands the person may run and the order's status allows: release, consume, report time,
output, reverse, reserve, close, reopen, settle. The person also reaches:
- the absorption read and the fixed overhead settlement;
- the costing method change, with its effect shown before it commits;
- the lots of an item or location, and the correction of a lot's dimensions.

**Status.** Draft by the orchestrator's spec agent, 4 Dec 2026. It builds on:
- `operations-web.md` (#504), which it follows closely: `OpenField`, `create: false`, `Each`, thin form views, O(page);
- `reports-and-navigation-ui.md` (sections, `navOrder`, RN61) and `ui-polish.md` (U48 scope hides an entry, U54
  breadcrumb, U55 missing record);
- `paged-read-models.md` (list indexes, O(page)) and `list-usability-2.md` (search, sort and filter bar);
- `filter-pickers.md` (`[Filter(Lookup = …)]`, FP7) and `general-journal-ui.md` (GJU53 `[Link]`);
- `ui-permissions.md` (actions offered only when `/me/commands` lists them);
- the M2 read models and commands of `manufacturing.md` (§6–§12, §17, MF175–MF185, MF190–MF194, errata E1–E21);
- `command-warnings.md` (#324, spec PR #518): its `[Warnings]` read-member hint and its warning renderer.

Revised after the spec review of PR #519 (majors M1–M10, minors 1–24, Estonian terms): see "Decisions (orchestrator)".

**Merge order.** Manufacturing M3 (#516) merges before this change. This change then fixes the M3 tests that read
`ProductionOrderView` (its `Inputs`, `OutputsGenealogy` and `Warnings` members; "Tests that change"). M3 adds the en/et
labels of the members it adds itself; this spec labels the M2 members only.

**Amends** (in this commit where the text is in another spec):
- `operations-web.md`:
  - "Production orders (M2, placeholder)": replaced by a pointer to this spec;
  - OW3 and OW4: the *Manufacturing* entries for the admin and the accountant;
  - erratum E1: views and queries starting `production.` now ship;
  - "Not covered": its first bullet;
  - decision 2: the production entries have their own scopes.
- `manufacturing.md`:
  - "Read models": `production.order-list` filters and order; `production.posting-list`; `production.wip` (open
    orders); `production.unit-costs` (`orderNo` required); `production.absorption` (one row per month, a period
    range); `production.fixed-overhead-actual` (`period` as a date); `stock.lots` (location partition, opens
    `stock-lot`); `stock.reservations` (registered by Manufacturing);
  - "Scopes and web": the record's actions are those of this spec;
  - "Labels": *Reserveeri materjal*, *Vabasta reserveering*, and `stock.reserved`'s Estonian text says *reserveeritud*
    (decision 21).
- `filter-pickers.md` §1: the picker table gains this spec's pickers (section "Filter pickers" below).
- The shipped Estonian labels and texts that say *broneer…* say *reserveer…* (decision 21; labels only, no
  behaviour): `StockReservationChanged` *Reserveering muudetud*, `StockLotRow.Reserved` *Reserveeritud*,
  `StockReservationRow` *Reserveeringud*, `stock.reserved` *… ülejäänu on reserveeritud.*, and the production events
  *Tootmise materjal reserveeritud* and *Tootmise reserveering vabastatud*.

**Issues.** #517. The planning board and MRP are separate issues. M3+ screens (co-products, cycles, subcontracting,
lot trace) are not covered.

Notation as in `docs/specs/slice-1.md`: **Given** state · **When** read or action · **Then** rows, what the person sees,
or a typed error (`code`, `field`). Ids start at **PW1**. Labels are en / et; every new label exists in both.
Terms as `operations-web.md` defines them:
- **"Reads O(page)"**: paged-read-models' bound, a page of *n* rows takes at most 4 × (*n* + 1) + 20 states;
- a **filtering scan**: list-usability LU14 (batches of `ListIndexReads.ScanBatch`, at most `ScanBudget` index rows a
  page, then an early page with a cursor);
- **"Today"**: `ReadScope.Today`, the form's `$today`; each scenario names its date.

**Givens.** The givens of `manufacturing.md`:
- G-STOCK, G-MO1, G-K, G-V, G-COIL and GLUE (MF68);
- work centers, overhead rules, BOMs, routings, STD-2026 and posting setups;
- accounts 1500, 1520, 1530, 4010, 4051–4059, 4410, 4420, 4430, 4440;
- periods October 2026 closed, November 2026 to February 2027 open.

The customers and vendors are those of `orders.md` (C1 "Klient AS"). Item descriptions:

| Item | Description |
| --- | --- |
| BOARD | Board |
| SCREW | Screw |
| RESIN | Resin |
| TABLE | Table |
| KIT | Kit |
| TABLE-P | Painted table |
| STEEL | Steel |
| CONTROLLER | Controller |
| MACHINE | Machine |
| MACHINE-S | Machine (standard) |
| COIL-2000, COIL-1000, COIL-1250 | Steel coil 2 mm × 2000, × 1000, × 1250 |

Postings are numbered as when their given is posted alone:
- G-MO1 is MP-1 to MP-3;
- G-K posted after G-MO1 is MP-4 to MP-6;
- G-V posted alone is, by step: 1 MP-1, 2 MP-2, 3 MP-3, 4 MP-4, 6 MP-5, 7 MP-6, 8 MP-7, 10 MP-8, 11 MP-9, 12 MP-10,
  13 MP-11 (the reversal keeps MP-8), 15 MP-12, 16 MP-13 and MP-14.

**MO-80** is an order of PANEL (a test item, PRODUCTS, FIFO) whose component line 1 is COIL-2000 21 m at PLANT, as
MF234. **MO-85** and **MO-86** each have component line 1 COIL-1000 30 m at PLANT, as MF240.

**G-LIST and every other given are built with commands** (`production.create-order`, `release-order`, the postings,
`close-order`, `cancel-order`) through the kernel, never by writing states or index rows.

A second company "Teine OÜ" has its own TABLE BOM and an order MO-1 of its own. The users, as RN68 and ui-permissions
define them:
- the admin (`admin@dev`, every command);
- the accountant (`accountant@dev`, Bookkeeping: no `production.*`, `manufacturing.*`, `inventory.setup` or
  `item.*` command; `cost.adjust` only as the exact command);
- a test person "Shop floor" whose role allows `production.post-consumption`, `production.post-time` and
  `production.post-output` only.

## Model

### What M2 shipped and what is missing

| Area | Shipped on main (a5f1e12) | Missing for the web |
| --- | --- | --- |
| Order list | `production.order-list` (list index by company, status, item; number order ascending; hidden `from` / `to` on the start date; columns order no., item, status, start date, quantity) | Default order, search, description, location, due date, output; `startDate` as a range; pickers; a view |
| Order record | `production-order` (`ProductionOrderView`: no., item, status, components with reserved and shortage, operations, outputs with attributed cost, WIP by element, posting numbers, genealogy, warnings) | Labels on every member; header (location, dates, quantity, sharing, versions, standard, WIP figures); lines shaped for prefill; hidden action flags; related lists; **every action**; the warnings shown |
| Postings | `production-posting/{company}:{no}` state (`ProductionPostingState`), the name constants `production-posting` and `production.posting-list` | **No `production.posting-list` query and no `production-posting` record read**: both are specified here |
| WIP | `production.wip` (index over every cost stream, closed orders included; no labels); `production.wip-reconciliation` (reads every cost stream with `AllStatesWithinCapAsync`, cap 2,000) | Open orders by default; description; labels; a reconciliation that pages |
| Unit costs | `production.unit-costs` (`orderNo` optional; without it every cost stream; customer as a GUID) | `orderNo` required; customer name; the posting's number and date; labels; rows open the output posting |
| Absorption | `production.absorption` (`from` / `to` summed over the months, per work center and fixed rule; entity `work-center`); `production.fixed-overhead-actual` (`period` as `yyyy-MM`) | One row per month and a period range; a settlement state column instead of a list of typed errors; rows open the overhead rule; `period` as a date |
| Reservations | `stock.reservations` name constant and `StockReservationRow` | **No `stock.reservations` query**: specified here |
| Lots | `stock.lots` (`itemNo` required; entity `item`) | Lots of a location; a `stock-lot` record and its *Correct dimensions* action |
| Variances | `production.variances` name constant only | Not needed by these screens: the order record shows variances by type (decision 20) |
| Lookups | `work-center`, `bom-version`, `routing-version`, `item`, `location`, `lot` | `production-order`, `production-posting`, `overhead-rule`, `production-component-line`, `production-operation`, `production-output-line`, `production-component-lot` (MF194) |
| Contracts | M2 commands (MF190) | **No en/et label on any M2 command or field**, no `[Reference]`, no `[Option]` labels (MF190, MF194). The same for `item.change-costing-method`, `item.reverse-costing-method-change` and `lot.correct-attributes` |
| Web forms | Lines grids of objects | Arrays inside lines (`serials`, `lotAttributes`) and nested objects (`forUnit`, `lotAttributes`, `attributes`, `sources`) are left out of every generated form (`adapt.ts` `fromServerFields`). So serial numbers, units and lot dimensions cannot be entered in the web today, for stock receipts too |
| Warnings | `reservation.short` (order), `count.approver-is-counter` (stock document), `inventory.unreferenced-balance` (inventory and order posting setups) as hidden `warnings` members | The web never shows a record's warnings. `production.wip-mismatch` is a defined code that nothing raises |
| Field contract | An array field says `kind: array` and nothing about its items | The web cannot tell a list of text from a list of dates, ids or options |

No new business command is added. Contract changes:
- read rows, records, views, lookups and attributes;
- `[Label]`, `[Reference]`, `[Option]` and `[Hint]` added to the existing M2 command records (section "Labels and
  pickers on the M2 commands");
- **the item contract of array fields**: every field of `kind: array` whose items are scalars carries
  `items: { kind, options }` in UI metadata (`kind` one of `text`, `integer`, `number`, `date`, `uuid`, `enum`;
  `options` the enum values with their en/et labels, else null). An array of objects (a lines grid) carries no `items`
  (its members are fields as today). The TypeScript contract types in `web/src/api/generated` are regenerated;
- **`[KeepWhenEmpty]`**, a new member hint (Kernel.Abstractions, UI metadata `keepWhenEmpty: true`): an optional
  list member whose empty value means "keep what is there" (mechanism 3). It is set on `production.change-order`'s
  `components` and `operations` only;
- the read changes listed under **Amends**.

Six small UI mechanisms are added, each specified below:
- **scalar lists**;
- **object fields**;
- **empty lines left out where the contract says "keep when empty"**;
- **record warnings** (the shared renderer of `command-warnings.md`);
- **query preview**;
- **line-number pickers**.

### Sections and entries

The `manufacturing` section (*Manufacturing* / *Tootmine*, `order` 27) gains five entries. Every view id equals its
query name; every view is `kind: grid`.

| `navOrder` | View / query | Title en / et | Row opens | `scope` (hides the entry) | List *New* |
| --- | --- | --- | --- | --- | --- |
| 10 | `production.order-list` | Production orders / Tootmistellimused | `production-order` | — | `production.create-order` |
| 20 | `production.posting-list` | Production postings / Tootmiskanded | `production-posting` | — | none (`create: false`) |
| 30 | `production.wip` | Work in progress / Lõpetamata toodang | `production-order` | — | none (`create: false`) |
| 32 | `production.wip-reconciliation` | WIP reconciliation / Lõpetamata toodangu võrdlus | `production-order` | `cost.adjust` | none (`create: false`) |
| 35 | `production.absorption` | Absorption / Kapitaliseerimine | `overhead-rule` (`OpenField` `ruleCode`) | — | none (`create: false`) |
| 40–80 | BOMs, Routings, Where used, Work centers, Overhead rules (operations-web) | unchanged | | `manufacturing.setup` | unchanged |

- Hiding is navigation only (U48): every query answers every member of the company.
- The accountant's token carries `cost.adjust` (Bookkeeping allows the command), so she sees all five production
  entries. The shop-floor person sees four: no reconciliation.
- `ManufacturingViews.Grid` takes the scope per view; the M1 views keep `manufacturing.setup`.

### Thin form views

Each is `{ id, version: 1, kind: "form", title, command }` with no `sections`, the `defaults` given (`$today`), and
`preview: "journal-lines"` for posting commands. Field hints and query previews as listed.

| Form view (= command) | Title en / et | `defaults` | `preview` | Field hints, query preview |
| --- | --- | --- | --- | --- |
| `production.create-order` | New production order / Uus tootmistellimus | `startDate` | — | — |
| `production.release-order` | Release production order / Vabasta tootmistellimus | `postingDate` | — | — |
| `production.cancel-order` | Cancel production order / Tühista tootmistellimus | — | — | — |
| `production.report-progress` | Report progress / Teata valmidusastmest | `postingDate` | — | `progress` prefilled with the order's current progress, `Progress ?? 1` (1 before any report) |
| `production.reverse-posting` | Reverse production posting / Tühista tootmiskanne | `postingDate` | journal-lines | — |
| `production.reserve` | Reserve material / Reserveeri materjal | — | — | `componentLineNo`: line picker `production-component-line` { `orderNo`: `$orderNo` }; `lot`: `production-component-lot` { `orderNo`: `$orderNo`, `componentLineNo`: `$componentLineNo` } |
| `production.release-reservation` | Release reservation / Vabasta reserveering | — | — | `componentLineNo` as above |
| `production.close-order` | Close production order / Sulge tootmistellimus | `postingDate` | journal-lines | — |
| `production.reopen-order` | Reopen production order / Ava tootmistellimus uuesti | `postingDate` | journal-lines | — |
| `production.adjust-cost` | Update production cost / Uuenda tootmise kulu | — | journal-lines | — |
| `production.settle-variances` | Settle production variances / Arvelda tootmise hälbed | — | journal-lines | — |
| `production.settle-fixed-overhead` | Settle fixed overhead / Arvelda püsiüldkulud | — | journal-lines | query preview `production.fixed-overhead-actual` { `ruleCode`: `$ruleCode`, `period`: `$period` }, title *Actual fixed overhead* / *Tegelikud püsiüldkulud* |
| `item.change-costing-method` | Change costing method / Muuda kulumeetodit | `postingDate` | journal-lines | query preview `item.costing-method-change-effect` { `itemNo`: `$itemNo`, `date`: `$postingDate` }, title *Effect of the change* / *Muutuse mõju* |
| `item.reverse-costing-method-change` | Reverse costing method change / Tühista kulumeetodi muutus | `postingDate` | journal-lines | — |
| `lot.correct-attributes` | Correct lot dimensions / Paranda partii mõõtmeid | — | — | `lot`: `lookupFilter` { `itemNo`: `$itemNo` } (the `lot` lookup) |

### Forms with line grids

These are the generated forms of the command, with no view of their own beyond the thin form view's title and
`preview`. Their lines are prefilled from a hidden member of the order record, copied by name (`prefillFor`). The
form shows the journal-lines preview.

| Form view (= command) | Title en / et | `defaults` | Lines prefilled from | Line pickers |
| --- | --- | --- | --- | --- |
| `production.post-consumption` | Post consumption / Konteeri materjalikulu | `postingDate` | `consumptionLines` | `lines[].componentLineNo`: `production-component-line` { `orderNo`: `$orderNo` } |
| `production.post-time` | Post time / Konteeri tööaeg | `postingDate` | `timeLines` | `lines[].operationNo`: `production-operation` { `orderNo`: `$orderNo` } |
| `production.post-output` | Post output / Konteeri toodang | `postingDate` | `outputLines` | `lines[].outputLineNo`: `production-output-line` { `orderNo`: `$orderNo` } |
| `production.change-order` | Change production order / Muuda tootmistellimust | `postingDate` | `components` and `operations` (*Change lines* only; both `[KeepWhenEmpty]`, mechanism 3) | — |

What each hidden member holds, computed by the record read:
- **`consumptionLines`**: one line per planned component line whose open quantity (expected − consumed) is above 0, in
  line order: `componentLineNo`, `quantity` = open, `locationCode` = the line's location, and `lot` = the lot of its
  reservation when the reservation names exactly one lot. `itemNo` is left empty: a line names a planned component by
  its line, an unplanned one by its item (the handler ignores `itemNo` when `componentLineNo` is given).
- **`timeLines`**: one line per internal operation whose expected hours exceed its actual hours: `operationNo`,
  `hours` = expected − actual. Subcontracted operations are left out.
- **`outputLines`**: one line per output line whose planned quantity exceeds its output: `outputLineNo`,
  `quantity` = planned − output. `lot`, `serials` and `lotExpiry` are left empty: the person types them.

The person edits the lines before simulating. Serial numbers, units and lot dimensions are entered with the scalar
list and object field mechanisms.

### The six new UI mechanisms

**1. Scalar lists.** A field of `kind: array` whose `items.kind` is a scalar is no longer left out or shown as an empty
lines grid (`fromServerFields`). This holds at the top level and in a line. How it shows depends on `items.kind` and
on the field's `[Reference]`:

| Items | Shown as | Sent as |
| --- | --- | --- |
| `text` without a reference | a **text list** (`FieldMeta.type` `text-list`): one input taking the values separated by commas, spaces or line breaks | a JSON array of the trimmed, non-empty values in the typed order, duplicates kept (the server refuses them); an empty input leaves the member out |
| `enum` | a group of check boxes with the option labels | an array in option order; none ticked leaves the member out |
| `date` | a **date list**: a date picker that adds each picked day as a removable chip | an array of `yyyy-MM-dd` in picked order |
| `uuid` or `text` with a `[Reference]` whose lookup exists | the existing multi-picker (as `countedBy`, `itemNos`) | as today |
| `uuid` without a lookup | **hidden**: not shown, never sent (the server's default applies) | — |

A record shows a text or date list as its values joined by ", ", and an enum list as its option labels joined the same
way. `custom` is excluded: company custom fields keep their own handling (custom-fields CF55). `confirmedWarnings` of
`vat.file-return` and `vat.amend-return` is filled by the annex-warning flow and stays hidden.

Forms this newly affects (from `contracts/ui-metadata.json` on a5f1e12):

| Command | Member | Becomes |
| --- | --- | --- |
| `calendar.create`, `calendar.update` | `workingDays` | check boxes (weekdays) |
| `calendar.create`, `calendar.update` | `nonWorkingDays` | date list |
| `company.set-details` | `bankAccounts` | text list |
| `identity.assign-role`; `identity.invite-person` | `companies`; `roles[].companies` | hidden (uuid, no `company` lookup): left empty, the role applies to every company, as its hint says |
| `identity.define-permission-set` | `commands` | text list |
| `identity.define-role` | `permissionSets` | text list |
| `item.create`, `item.update` | `lotAttributes` | check boxes (width, thickness, length, weight) |
| `location.create`; `location.update` | `bins`; `addBins`, `blockBins`, `unblockBins` | text lists |
| `overhead-rule.set` | `expenseAccounts` | text list |
| `production.reserve` | `serials` | text list |
| `project-entry.approve`, `project.invoice-time-and-expenses` | `entryIds` | hidden (uuid, no lookup) |
| `project.invoice-billing-plan` | `lineCodes` | text list |
| `production.post-consumption`, `production.post-output`, `purchase.post-receipt`, `purchase.post-return-shipment`, `sales.post-shipment`, `sales.post-return-receipt`, `stock.post-receipt`, `stock.post-issue`, `stock.post-transfer`, `stock.move-bins` | `lines[].serials` | text list cell (tertiary, #478) |

**2. Object fields.** A member whose contract is an object of declared scalar members, at the top level or in a line,
is no longer left out.
- Its members become fields named `{object}.{member}` (cells in a line), labelled *{object label}: {member label}*.
  Example: *For unit: Serial number* / *Ühikule: Seerianumber*.
- In a line they are tertiary (behind *More line fields*, #478) unless the object is required.
- They are sent as one object holding the filled members. When every member is empty, an optional object is left out
  (null) and a required object is sent as `{}`, so the server answers with its own error.
- A prefill of the object (`attributes` ← the record's `attributes`) fills its fields by member name.
- References and options inside the object work as on any field: `forUnit.itemNo` is an item picker.
- Excluded: `custom` (CF55), objects with no declared members (`schema.add-field`'s `labels`, a map), and arrays of
  objects inside lines (`lines[].dimensions`, `rows[].translations`): those stay left out.

Forms this newly affects:

| Command | Member |
| --- | --- |
| `company.set-details` | `address` (street, street 2, postal code, city, region) |
| `cost.adjust`, `production.adjust-cost` | `sources` (from notice, to notice) |
| `lot.correct-attributes` | `attributes` (width, thickness, length, weight) |
| `overhead-rule.set` | `scope` (item, product group), `expenseFilter` (dimension, value) |
| `schedule.create`, `schedule.update` | `recurrence` (cron, time zone) |
| `standard-cost.set` | `elements` (the six elements and total) |
| `tax.create-category`, `tax.update-category` | `taxPoint` (basis, day of following month) |
| `production.post-consumption`, `production.post-time` | `lines[].forUnit` (item, lot, serial) |
| `production.post-output`, `purchase.post-receipt`, `stock.post-receipt` | `lines[].lotAttributes` (width, thickness, length, weight) |
| `reporting.define-report` | `rows[].dimension`, `columns[].dimension` (dimension, value) |

Where a designed form view already lays out one of these commands, its layout decides; the generated form shows the new
fields after the command's own.

**3. Empty lines left out where the contract says "keep when empty".** A lines member carrying `keepWhenEmpty`, with
no line left after blank lines are dropped, is left out of the command instead of being sent as `[]`. Every other lines
member is sent as today: an empty optional list is `[]` (so `project.update` still clears its lists) and an empty
required list is `[]` (the server answers with its own error). `[KeepWhenEmpty]` is set on `production.change-order`'s
`components` and `operations` only: an empty *Components* grid means "keep the lines, scaled" (MF53), not "no
components". The member's `[Hint]` says so (texts below).

**4. Record warnings.** This reuses `command-warnings.md`'s `[Warnings]` read-member hint and its warning renderer;
nothing new is added to `RecordReadDefinition`.
- A top-level record member marked `[Hidden, Warnings]` (type `IReadOnlyList<TypedError>`) renders as amber notices
  above the record's details, one per warning, worded by its code from the server texts en/et with its args (as
  refusals are, explain-palette-et E27).
- A warning's suggestion is a next-step button when `/me/commands` lists the command (E26), else plain text.
- One shared renderer serves command results (#324) and records (#517): whichever of the two is implemented first
  builds it, and the other reuses it.
- The records that show warnings: `production-order` (`reservation.short`), `stock-document`
  (`count.approver-is-counter`), `inventory-posting-setup` and `order-posting-setup` (`inventory.unreferenced-balance`,
  as OW20 already expects). Their `warnings` members gain `[Warnings]`.

**5. Query preview.** A form view may carry `queryPreview: { query, filters, title }`.
- `filters` maps the query's declared filters to `$field` (a top-level field of the command; a picked option sends its
  id) or a literal.
- While any `$field` is empty the panel says *Fill in {field} to see this.* / *Selle nägemiseks täida {field}.* Once all
  are filled, the form reads the query (limit 100, debounced as the simulation is) and shows its rows read-only under
  the fields, with the query's columns and the `title`.
- A refused read (`QueryRefusedException`) shows its error text in the panel. Nothing of it is sent with the command,
  and the panel never blocks *Simulate* or *Execute*.
- `validateView` refuses, reusing the existing codes and adding only `view.unknown-query`:
  - an unknown query: `view.unknown-query`, at `queryPreview.query`;
  - a filter the query does not declare: `view.unknown-filter`, at `queryPreview.filters.{name}`;
  - a `$field` the command does not have: `view.unknown-field`, at `queryPreview.filters.{name}`.

**6. Line-number pickers.** A view field hint `lookup` (with `lookupFilter`) may sit on an **integer** field, including
a line cell (`lines[].componentLineNo`).
- The picked option's id is the integer as text, and it is sent as a JSON number.
- A prefilled plain value is shown by asking the lookup with its filters (`GET /lookup/{entity}?{filters}`, every
  option of one order) and taking the option whose id **equals** the value exactly. A text search (`q=1`) is never
  used, because it would also match lines 10 and 11. When no option has that id, the value is shown as typed.
- An option id that does not parse as an integer is a view problem the web reports (`view.invalid-shape`, at the
  field's hint).
- `lookupFilter` may name `$orderNo`, a top-level field, from a line cell. Line cells cannot be referenced.

### The lists

Columns are the row record's members in order (wire name, type); `[Hidden]` members are not listed.
- **Search** matches word starts of the named columns (LU10).
- **Sort**: the default order and its exact reverse only (operations-web decision 6).
- **Filters** marked \* are in the filter bar. *Picker* means `[Filter(Lookup = …)]`.
- **Partitions** names the filters read as a list index partition (O(page)). Every other filter and the search are
  filtering scans.
- **Range** is a `[RangeFilter]` date (`{name}From`, `{name}To`).
- Every enum or option column carries `[Option]` labels in en and et (texts below).

| Query | Columns | Search | Default order | Filters | Partitions | Range |
| --- | --- | --- | --- | --- | --- | --- |
| `production.order-list` | `orderNo` text, `itemNo` text, **`description` (new)** text, **`locationCode` (new)** text, `status` enum, `startDate` date, **`dueDate` (new)** date?, `quantity` decimal(6), **`outputQuantity` (new)** decimal(6) | orderNo, itemNo, description | order no. descending, in number order (newest first) | status\*, itemNo (picker `item`), locationCode (picker `location`) | status, itemNo | startDate\* (replaces `from` / `to`; a filtering scan) |
| `production.posting-list` (new) | `no` text, `postingDate` date, `kind` enum, `orderNo` text, `value` money, `reversed` bool | no, orderNo | posting date desc, then number desc in number order | kind\*, orderNo (picker `production-order`), itemNo (picker `item`, hidden), reversed\* | kind, orderNo, itemNo | postingDate\* |
| `production.wip` | `orderNo`, `itemNo`, **`description` (new)** text, **`status` (new)** enum, `charged`, `attributed`, `wip` money, **`reversalDifference` (#910)** money, `costPending` bool | orderNo, itemNo | order no. descending | closed\* (bool; absent = false: open orders), orderNo (hidden) | closed | — |
| `production.wip-reconciliation` | `orderNo` text, `ledgerWip`, `charged`, `attributed`, `difference` money | orderNo | order no. descending | differenceOnly\* (bool), orderNo (hidden) | — (the WIP index, every order) | — |
| `production.absorption` | **`period` (new)** date (the month's first day), `workCenterCode` text, `ruleCode` text?, `hours` decimal(6), `labour`, `machine`, `overhead` money, `normalCapacityHours` decimal(6)?, `actualFixedOverhead` money?, `volumeVariance` money?, **`settlement` (new)** enum?, **`correctedHours` (#646)** decimal(6)?, **`correctedOverhead` (#646)** money?, **`returnedReduction` (#646)** money? (plus hidden `returns` grouped by original month) | — | period desc; in a month the work center rows by code, then the fixed rule rows by code | workCenterCode (picker `work-center`), ruleCode (picker `overhead-rule`) | — (a report over months, decision 7) | period\* (replaces `from` / `to`; default the last 12 months, at most 120, with or without `ruleCode`) |
| `production.unit-costs` (related list only) | **`documentNo` (new)** text, **`postingDate` (new)** date, `itemNo`, `lot`, `serial` text, `quantity` decimal(6), `direct`, `shared`, `attributed` money, `standard` money?, `variance` money?, `recognised` money, **`reversalDifference` (#910)** money?, **`reversedOn` (#910)** date?, `onHand` bool, `shipmentNo` text (link), **`customerName` (new)** text | — | output posting, line, unit | `orderNo` (**required**, hidden) | — (one order) | — |
| `stock.reservations` (new; related list only) | `itemNo`, `locationCode`, `orderNo` text, `componentLineNo` integer, `lot` text, `quantity` decimal(6), `creationSequence` integer | — | item, location, creation sequence, lot | `orderNo` (hidden), itemNo (picker `item`), locationCode (picker `location`) | orderNo, itemNo | — |
| `stock.lots` (related list only) | as shipped (`StockLotRow`) | — | width key, then item, lot, location (MF231); by location: item, width key, lot | `itemNo`, `locationCode` and the attribute filters (hidden) | itemNo; **locationCode (new)** | — |

Notes per list:
- **`production.order-list`**: `outputQuantity` is the output so far of output line 1. `description` is the item's,
  read when the page is read, once per distinct item within a page or scan (a per-read cache, as operations-web's party
  names, OW39a). No index key holds it. The status-and-item combination reads the item partition and checks the status
  (as shipped).
- **`production.posting-list`**: a list index over `production-posting/…` with partitions `{company}`,
  `{company}|kind:{kind}`, `{company}|order:{orderNo}` and `{company}|item:{itemNo}`, one entry per distinct item of
  the posting's lines. The key is (posting date, number); a range is a key range.
  - `value` is what the posting's lines posted, as posted: consumption the material value of its lines (provisional),
    time the labour, machine and hour-based overhead, output the value put into stock. Material overhead and per-unit
    overhead are in the entry, not in `value`.
  - `reversed` is true once `reversedOn` is set; a reversal rewrites the entry at the same key.
- **`production.wip`**: the shipped WIP index gains the partitions `{company}|closed:false` and `{company}|closed:true`.
  The index entry is written from the cost stream **and the order's status** (the indexer reads `production-order/…`
  when either changes): an entry is open when the cost stream is not closed and the order is released; a closed or
  cancelled order's entry is under `closed:true`. With no `closed` filter only open orders are listed, as
  `open-item.list` lists open items only (L35); `?closed=true` lists the closed and cancelled ones (decision 5). The
  `status` column is read from the same entry, not per row.
  - `charged`, `attributed` and `wip` are the shipped figures: `wip` = charged − attributed, where attributed is
    actual-cost outputs at recognised value, standard outputs at posted value plus settled variances, plus abnormal
    loss, plus the reversal difference that is booked. This is the ledger's WIP of the order once the workers are caught
    up (MF176).
  - `reversalDifference` *(#910, decided by the decision lead, 22 Dec 2026)*: what the units taken by the order's output
    reversals cost beyond the values those outputs were posted at, as of the last batch (`manufacturing.md`, *Reversal
    difference*). While the order is open it is part of `wip`; once the order is closed and that is costed, it is booked,
    so it is in `attributed` instead. 0.00 on a standard order and on an order closed with no good output (all of it is
    abnormal loss, E1). An order last costed before #910 shows 0.00 until its next batch.
  - The list shows *Booked when the order is closed* under a difference other than 0.00 while the order is not closed, and
    *Not booked yet* on a closed order until its close is costed (`costPending`, and the amount still in `wip`); so do the
    order record's header and its *Unit costs*.
  - An order whose cost stream does not exist yet (released, the worker not yet run) is not listed; its record shows
    *Cost pending* Yes. *Amended by #596* (`manufacturing.md`, *Amendment: month-end settlement and the WIP row*, A2):
    an order is listed from its release on, with charged, attributed and WIP 0.00 and `costPending` until the worker
    has applied its rows.
- **`production.wip-reconciliation`**: rows page over the WIP index (every order). Per page it reads the page's cost
  streams and settlements: O(page).
  - The ledger side is read **once per request**: the WIP accounts are those of the company's manufacturing posting
    setups (`manufacturing-account-uses/{company}`, one read). Their journal lines are read through the explain read
    (`IExplainReader.ExplainAsync` on a `BalanceTarget` of the account), at most `MaxLedgerPages` pages of
    `ExplainRequest.MaxEntriesLimit` entries per WIP account. Past that the read is refused with the shipped
    `production.wip-reconciliation-too-large` (decision 6).
  - `MaxLedgerPages` (shipped as the constant 1000) becomes an injectable option (`ProductionReadOptions`, default
    1000), so PW56 runs with a small cap instead of 1,000 pages of entries.
  - `differenceOnly=true` keeps rows whose difference ≠ 0.00 (a filtering scan).
- **`production.absorption`**: one row per month and work center, and per month and fixed overhead rule with hours or a
  settlement. The values per month are as shipped (MF183, MF242).
  - Without a range: the month of today and the 11 before it. A range of more than 120 months: 400
    `query.invalid-filter`, field `periodFrom`. `from` / `to` are gone (`query.unknown-filter`). The same holds with
    `ruleCode`.
  - `settlement` (fixed rule rows only):
    - `not-settled`: no settlement;
    - `stale`: the settled hours differ from the month's hours now;
    - `actual-changed`: the settled F_actual differs from the actual now, which was the warning
      `production.overhead-actual-changed`;
    - else `settled`.
  - The shipped `warnings` member is `[Hidden]` and kept for REST and MCP.
  - New filter `ruleCode`: only that rule's fixed rows in the range (default the last 12 months, at most 120), each
    month with hours or a settlement (from the rule's `FixedOverheadHoursRow`s and settlements). It is the overhead
    rule's related list.
  - `actualFixedOverhead` and `settlement` read the rule's expense accounts for the month as
    `production.fixed-overhead-actual` does (one explain read per expense account and month). The bound is master data
    × months × expense accounts, at most 120 months.
  - The query's entity becomes `overhead-rule`, `OpenField` `ruleCode`: work center rows are not links.
- **`production.unit-costs`**: rows as MF177. Changes:
  - `orderNo` is required (without it 400 `query.parameter-required`, field `orderNo`), so the read is O(outputs of
    one order);
  - `documentNo` and `postingDate` are the output posting's, from the movement rows;
  - `customerName` is read from the customer record per distinct customer, and the GUID stays as a hidden
    `customerId`;
  - `shipmentNo` carries `[Link("shipmentEntity", "shipmentNo")]` with a hidden `shipmentEntity` = `sales-shipment`
    when the shipment is known;
  - the entity becomes `production-posting`, `OpenField` `documentNo`: a row opens its output posting;
  - *(#910, decided by the decision lead, 22 Dec 2026)* a reversed output of an actual-cost order keeps its row, with
    `reversedOn` and `reversalDifference` (the rows add up to the order's). `quantity` is what was put out; its direct,
    shared, actual and recognised cost are 0.00, because the output costs nothing any more, and it is not on hand. Both
    members are null on every other row. The reversed outputs of a standard order and reversed cycle outputs have no
    difference of this kind and stay out of the list, as before.
- **`stock.reservations`**: registered by Manufacturing over Inventory's reservation rows (`inventory.reservation`, a
  list index with partitions `{company}|order:{orderNo}` and `{company}|item:{itemNo}`), one row per lot of a
  reservation (`StockReservationRow` as shipped). The entity is `production-order`, `OpenField` `orderNo`. Inventory
  never names a Manufacturing entity (MF196).
- **`stock.lots`**: `itemNo` is no longer required when `locationCode` is given. Then the read uses the new partition
  `{company}|location:{code}` of the width index (key item, width key, lot) and reads O(page). With neither: 400
  `query.parameter-required`, field `itemNo` (as MF231). Every other behaviour is as shipped (MF231, MF232). The entity
  becomes `stock-lot`, `OpenField` `lotId` (a new hidden member `{itemNo}:{lot}`).

### The production order record

`production-order` (Manufacturing). `TitleField` `no`, `NumberField` `no`, `StatusField` `status`, `History` true; its `warnings`
member is `[Hidden, Warnings]` (mechanism 4). The view type is reshaped (a read contract). Every member has en/et labels (texts below).
The read costs O(lines of the order): the order, its cost stream, its movement rows, its settlements, the item and the
components' stock streams (as shipped).

**Header**

| Member | Type | Shows |
| --- | --- | --- |
| `no`, `status` | text, enum | Title and status tag |
| `itemNo`, `description` | reference `item`, text | The output item (line 1) and its description |
| `locationCode` | reference `location` | The output and default component location |
| `quantity`, `outputQuantity` | decimal(6)? | Planned quantity; output so far (line 1). Null on a co-product order (M3: its quantity is 0, erratum E24); its outputs grid carries the quantities |
| `startDate`, `dueDate` | date, date? | |
| `sharing`, `progress` | enum, decimal(6)? | `progress` only on `equivalent-units` orders (null otherwise) |
| `bomVersion`, `routingVersion` | text, text? | |
| `costVersion`, `standardCost` | text?, decimal(6)? | The cost sheet's version and per-unit total; null for an actual-cost output |
| `charged`, `attributed`, `wip` | money | As `production.wip`. `attributed` is labelled *Cleared from WIP* / *Lõpetamata toodangust maha kantud*: it holds output, settled variances, abnormal loss and the booked reversal difference, not only what the outputs carry |
| `abnormalLoss`, `unsettledVariance` | money, money? | Abnormal loss posted from WIP; standard orders: Σ `variances.unsettled` (null otherwise) |
| `reversalDifference` | money | As `production.wip`; after `abnormalLoss`. The text under it is `production.wip`'s. *(#910, decided by the decision lead, 22 Dec 2026)* |
| `costPending` | bool | As `production.wip` (true also while the cost stream does not exist and a movement row does) |
| `variancesUnsettledFrom` | date? | Standard orders: the first day of the earliest period for which the order is unsettled, by the close blocker's rule (`production.variance-unsettled`): among periods that ended before today, and the close date's period of a closed order; *amended by #598 (`manufacturing.md` decision 93):* for a closed order, any period. Null when there is none |
| `dimensions` | list | The order's dimensions |

**Lines** (record grids, in this order)

| Member | Title en / et | Members |
| --- | --- | --- |
| `components` | Components / Komponendid | `lineNo`, `itemNo` (reference), `locationCode`, `expectedQuantity`, `consumedQuantity`, `openQuantity` (max(0, expected − consumed)), `reserved`, `shortage` decimal(6), `value` money (actual material value of the consumption, as shipped), `unplanned` bool |
| `operations` | Operations / Operatsioonid | `operationNo`, `workCenterCode`, `expectedHours`, `actualHours`, `crewSize` decimal(6), `subcontractPrice` decimal(6)? |
| `outputs` | Outputs / Toodang | `lineNo`, `itemNo`, `role` enum (`main` when the order has exactly one output line; otherwise each line's BOM role: `co-product`, `by-product`, `returned`), `plannedQuantity`, `outputQuantity` decimal(6) |
| `costByElement` | Cost by element / Kulu elementide kaupa | `element` enum, `charged`, `attributed`, `remaining` money: six rows in the element order (material, material-overhead, labour, machine, manufacturing-overhead, subcontracting); `attributed` is the outputs' actual attributed cost. The `charged` rows add up to the header's: a reversal counts at what the units it took cost, less the value the output was posted at *(#910)* |
| `variances` | Variances by type / Hälbed liikide kaupa | `type` enum, `amount`, `settled`, `unsettled` money: eight rows in the type order for a standard order; no rows otherwise. Definitions below |
| `inputs` | Consumed lots and serials / Kulutatud partiid ja seerianumbrid | `itemNo`, `lot`, `serial`, `quantity`: the shipped `Inputs`, the same rows in the same order (M3's included) |
| `produced` | Produced lots and serials / Toodetud partiid ja seerianumbrid | the same members: the shipped `OutputsGenealogy` renamed, the same rows in the same order |

The members are named as the commands' line members (`expectedQuantity`, `workCenterCode`, `expectedHours`,
`crewSize`, `subcontractPrice`), so *Change lines* copies them by name into `production.change-order`'s
`components` and `operations`.

**Variances by type.** `amount` and `unsettled` follow `ProductionVariances.Settle`'s own cumulative rule; the read
**calls that rule** (extracted from `Settle` as `ProductionVariances.Cumulative(state, end, decimals)`, used by both),
never a copy:
- `end` is the last day of the month of today, or of the close date's month on a closed order, whichever is later;
- `ProductionCosting.AsOf(state, end, decimals)` gives the outputs, the charge and whether the order is closed;
- on a closed order with no good output (no unfrozen output with quantity > 0), the whole charge goes to the rest types
  by element: material → material cost; material overhead and manufacturing overhead → overhead; labour → labour rate;
  machine → machine rate; subcontracting → subcontracting (MF105);
- otherwise `amount` = Σ the variances of the type over the unfrozen standard outputs;
- `settled` = Σ posted by the order's settlements (`ProductionVarianceState`, every period);
- `unsettled` = `amount` − `settled`.

**WIP identity.** Once the workers are caught up, `wip` = Σ `costByElement.remaining` − `abnormalLoss` −
(`reversalDifference` on a closed order, else 0) + (`unsettledVariance` or 0) *(#910, decided by the decision lead, 22 Dec
2026)*. The record shows both sides, so a person can see why the element view and the ledger
differ between settlements.

**Related lists** (in this order)

| Id | Title en / et | Query | Filter |
| --- | --- | --- | --- |
| `unit-costs` | Unit costs / Ühikute omahind | `production.unit-costs` | `orderNo` |
| `postings` | Postings / Kanded | `production.posting-list` | `orderNo` |
| `reservations` | Reservations / Reserveeringud | `stock.reservations` | `orderNo` |

**Hidden members** (`[Hidden]`, `"true"` / `"false"` text where a flag):
- `warnings` (`[Hidden, Warnings]`, mechanism 4);
- `canChange`: draft or released;
- `canCancel`: draft or released with no posting ever;
- `canReportProgress`: released and `equivalent-units`;
- `canUpdateCost`: `costPending` and the order is not cancelled;
- `hasReservations`: some component line has a reservation > 0;
- the flags are computed by **calling the handlers' own status predicates** (the checks `ProductionOrders` and
  `ProductionPostings` run before they refuse with `production.order-not-released`, `production.order-not-draft`,
  `production.order-closed`, `production.order-not-closed`, `production.order-has-postings` and
  `production.progress-not-used`), extracted as internal functions both use; never a second copy of the rule;
- `consumptionLines`, `timeLines`, `outputLines`;
- `progressPrefill`: `Progress ?? 1` on an `equivalent-units` order;
- `nextFromVersion` and `nextSources`: the next batch of the production costing worker for this order, by the
  worker's own rule (`ProductionCostingWorker`'s choice, erratum E14), never a copy. `nextSources` is
  `{ fromNotice, toNotice }` when notices come first, else null. `nextFromVersion` is the next movement row when rows
  come first, else null.

**Actions.** Each is offered only when `/me/commands` lists its command (ui-permissions) **and** its condition holds.

| Action en / et | Command | Prefill | Offered when |
| --- | --- | --- | --- |
| Change / Muuda | `production.change-order` | `orderNo`: `$self`, `postingDate`: `$today`, `startDate`, `dueDate` (`quantity` is not prefilled) | `canChange` = true |
| Change lines / Muuda ridu | `production.change-order` | `orderNo`: `$self`, `postingDate`: `$today`, `components`, `operations` | `canChange` = true |
| Release / Vabasta | `production.release-order` | `orderNo`: `$self`, `postingDate`: `$today` | `status` = draft |
| Cancel order / Tühista tellimus | `production.cancel-order` | `orderNo`: `$self` | `canCancel` = true |
| Post consumption / Konteeri materjalikulu | `production.post-consumption` | `orderNo`: `$self`, `postingDate`: `$today`, `lines`: `consumptionLines` | `status` = released |
| Post time / Konteeri tööaeg | `production.post-time` | `orderNo`: `$self`, `postingDate`: `$today`, `lines`: `timeLines` | `status` = released |
| Report progress / Teata valmidusastmest | `production.report-progress` | `orderNo`: `$self`, `postingDate`: `$today`, `progress`: the hidden `progressPrefill` (`Progress ?? 1`) | `canReportProgress` = true |
| Post output / Konteeri toodang | `production.post-output` | `orderNo`: `$self`, `postingDate`: `$today`, `lines`: `outputLines` | `status` = released |
| Reserve material / Reserveeri materjal | `production.reserve` | `orderNo`: `$self` | `status` = released |
| Release reservation / Vabasta reserveering | `production.release-reservation` | `orderNo`: `$self` | `hasReservations` = true |
| Close / Sulge | `production.close-order` | `orderNo`: `$self`, `postingDate`: `$today` | `status` = released |
| Reopen / Ava uuesti | `production.reopen-order` | `orderNo`: `$self`, `postingDate`: `$today` | `status` = closed |
| Update cost / Uuenda kulu | `production.adjust-cost` | `orderNo`: `$self`, `fromVersion`: `nextFromVersion`, `sources`: `nextSources` | `canUpdateCost` = true |
| Settle variances / Arvelda hälbed | `production.settle-variances` | `orderNo`: `$self`, `period`: `variancesUnsettledFrom` | `variancesUnsettledFrom` present |

- *Change* leaves `quantity` and the component and operation grids empty. An empty `quantity` keeps the quantity; a
  new one rescales the lines. The empty grids are left out (`[KeepWhenEmpty]`), so the server keeps the lines as they
  are, scaled when the quantity changes (MF53); lines edited earlier with *Change lines* stay as edited (PW30a).
  *Change lines* replaces the lines with the edited lists.
- The help comes from `[Hint]` on the contract, never from the view: on `quantity` *Leave empty to keep the quantity; a
  new quantity rescales the lines.* / *Jäta tühjaks, et kogus jääks samaks; uus kogus skaleerib read.*; on `components`
  and `operations` *Leave empty to keep the lines; fill in to replace them.* / *Jäta tühjaks, et read jääksid alles;
  täida, et need asendada.*
- `[RequiresReason]` commands (cancel, close, reopen, reverse) ask for the reason in their form (PV41).
- No action is offered on a cancelled order.
- No action is offered for `production.settle-fixed-overhead` here: it belongs to the overhead rule.

### The production posting record

`production-posting` (Manufacturing, new record read over `production-posting/…`). `TitleField` `no`, `NumberField`
`no`, `StatusField` `status`, `Journal` true: the posting's entry and its reversal's carry the MP number.

| Member | Type | Shows |
| --- | --- | --- |
| `no`, `status` | text, enum (`posted`, `reversed`) | |
| `orderNo` | reference `production-order` | A link to the order |
| `kind`, `postingDate`, `reversedOn` | enum, date, date? | |
| `lines` | grid | `line` integer, `itemNo` text?, `orderLine` integer (the component, operation or output line it names), `quantity` decimal(6), `hours` decimal(6), `labourHours` decimal(6), `lot` text?, `serials` text list, `forUnit` text? (the unit's lot or serial), `value` money (as posted, by line) |

Hidden flag `orderOpen`: `"true"` when the posting's order is released (neither closed nor cancelled), by the same
predicate `production.reverse-posting` checks before `production.order-closed`.

Action *Reverse* / *Tühista* → `production.reverse-posting` { `documentNo`: `$self`, `postingDate`: `$today` } when
`status` = posted **and** `orderOpen` = true. A posting of a closed order offers nothing; the person reopens the order
first (PW45).

### Absorption and fixed overhead on the overhead rule

The `overhead-rule` record (operations-web) gains:
- the hidden flag `fixed`: `"true"` when its version valid today, else its earliest version, is `fixed`;
- the related list *Absorption by month* / *Kapitaliseerimine kuude kaupa* = `production.absorption` by `ruleCode`;
- the action *Settle fixed overhead* / *Arvelda püsiüldkulud* → `production.settle-fixed-overhead` { `ruleCode`:
  `$self` } when `fixed` = true. The person picks `period` (the month's first day) and types
  `actualFixedOverhead`, reading it from the form's query preview of `production.fixed-overhead-actual` (decision 13).

`production.fixed-overhead-actual`'s `period` filter takes `yyyy-MM` as shipped **or** a date `yyyy-MM-dd`; any day
reads its month. So the form's `$period` (a date) works.

### Item, lots and reservations

**`item` record** (Inventory), view `ItemView` gains:
- `lotAttributes` (enum list, *Lot attributes* / *Partii tunnused*);
- `lengthIsQuantity` bool (*Quantity is length* / *Kogus on pikkus*);
- `methodChangedOn` date? (*Costing method changed on* / *Kulumeetod muudetud*), from `MethodChangeState`, null when
  there is no change to reverse.

Actions (Inventory, its own commands):
- *Change costing method* / *Muuda kulumeetodit* → `item.change-costing-method` { `itemNo`: `$self`, `postingDate`:
  `$today`, `to`: `=fifo` } when `costingMethod` = average. Only average → FIFO is supported
  (`item.method-change-not-supported`). The form shows the effect read (query preview) and the restatement entry
  (preview).
- *Reverse costing method change* / *Tühista kulumeetodi muutus* → `item.reverse-costing-method-change` { `itemNo`:
  `$self`, `postingDate`: `$today` } when `methodChangedOn` is present. A movement since the change is the server's
  refusal `item.moved-since-method-change`.
- *Edit* (OW12) gains `lotAttributes` in its prefill.

Related lists: Inventory adds *Lots* / *Partiid* = `stock.lots` by `itemNo`. Manufacturing adds, with
`ExtendRecord("item", related: …)`:
- *Production orders* / *Tootmistellimused* = `production.order-list` by `itemNo`;
- *Reserved for production* / *Tootmiseks reserveeritud* = `stock.reservations` by `itemNo` (the label `ItemAvailabilityRow`
  already uses).

**`location` record** gains the related list *Lots* / *Partiid* = `stock.lots` by `locationCode`.

**`stock-lot` record** (Inventory, new record read over `inventory.lot/…`). Id `{itemNo}:{lot}`, split at the first
`:` (item numbers never contain one). `TitleField` `lot`, `History` true: each attribute correction is a version.

| Member | Shows |
| --- | --- |
| `itemNo` (reference `item`), `lot`, `expiry` | |
| `width`, `thickness`, `length`, `weight`, `remainingLength` | As `stock.lots` |
| `lengthIsQuantity` | The item's |
| `onHand` | The lot's quantity over its locations |
| `locations` | Grid `locationCode`, `quantity` |
| `attributes` (hidden) | The lot's `LotAttributes`, for the prefill |
| `hasAttributes` (hidden) | `"true"` when the item has lot attributes |

Action *Correct dimensions* / *Paranda mõõtmeid* → `lot.correct-attributes` { `itemNo`: `itemNo`, `lot`: `lot`,
`attributes`: `attributes` } when `hasAttributes` = true. The reason is asked (`[RequiresReason]`).

### Labels and pickers on the M2 commands

MF190 and MF194 ask for en/et labels on every command and field and for pickers. M2 shipped neither. Attributes
only; no member, type or behaviour changes:
- **Command labels**: the *Labels* table of `manufacturing.md`, completed for the commands it leaves out (texts
  below).
- **`[Label]`** en/et on every member, nested line and object members included (texts below).
- **`[Reference]`** on:
  - `itemNo` and `forUnit.itemNo` → `item`; `locationCode` → `location`;
  - `orderNo` → `production-order`; `documentNo` of `production.reverse-posting` → `production-posting`;
  - `workCenterCode` → `work-center`; `ruleCode` → `overhead-rule`;
  - `restatementAccount` → `posting-account`; `lot.correct-attributes`'s `lot` → `lot`.
- **`[Option]`** labels: `sharing`, `to` (costing method) and `openingValue`.
- `actualFixedOverhead` is `[Money]`.
- `[Importance(Tertiary)]` on the line members a person rarely types: `bin`, `labourHours`, time `quantity`,
  `lotExpiry`.
- **`[Hint]`** en/et on `production.change-order`'s `quantity`, `components` and `operations` (texts below), and
  **`[KeepWhenEmpty]`** on its `components` and `operations` (mechanism 3). The help lives on the contract, never in a
  view, so REST, MCP and the web say the same.

The MCP tool schemas keep their property lists (MF191): a reference or label adds annotations only.

### Lookups

All are company-scoped and read O(limit) from list indexes, or O(lines of one order).

| Lookup | Module | Filters | Option: id · label · detail |
| --- | --- | --- | --- |
| `production-order` (new) | Manufacturing | none (a filter picker, FP7) | order no. · order no. · *{item} · {status label}* |
| `production-posting` (new) | Manufacturing | none | MP no. · MP no. · *{order} · {kind label} · {date}* |
| `overhead-rule` (new) | Manufacturing | none | code · code · *{basis label}* |
| `production-component-line` (new) | Manufacturing | `orderNo` (no option without it) | line no. · *{line} · {item}* · *open {quantity} at {location}* |
| `production-operation` (new) | Manufacturing | `orderNo` | operation no. · *{operation} · {work center}* · *{expected} h expected* |
| `production-output-line` (new) | Manufacturing | `orderNo` | line no. · *{line} · {item}* · *{output} of {planned}* |
| `production-component-lot` (new) | Manufacturing | `orderNo`, `componentLineNo` (no option without both) | lot · lot · *{available for the line} · {width} mm* |

`production-component-lot` lists the lots of the line's item at the line's location with available quantity, read
from `stock.lots`' item partition. "Available for the line" is the lot's available quantity plus the line's own
reservation of that lot (what the line may reserve, as the reservation rules say). Its bound: the order and the line's
stock stream (two reads), then a filtering scan of the item partition of at most `ScanBudget` index rows, returning at
most `limit` options. Lots at other locations are skipped by the scan; an item with more lots than the budget shows the
first `limit` it finds, and the typed text narrows them (`q` on the lot).

The line lookups (`production-component-line`, `production-operation`, `production-output-line`) read the one order
named by `orderNo`: O(lines of the order). With `q` they match the line number exactly or the item / work center by
word start; the form resolves a prefilled number by exact id (mechanism 6).

### Filter pickers (amends filter-pickers §1)

New rows of "The reference filters of the shipped lists". Every lookup has no filters (FP7).

| Query | Filter | Lookup | Label en / et |
| --- | --- | --- | --- |
| `production.order-list` | `itemNo` | `item` | Item / Kaup |
| `production.order-list` | `locationCode` | `location` | Location / Ladu |
| `production.posting-list` | `orderNo` | `production-order` | Production order / Tootmistellimus |
| `production.posting-list` | `itemNo` | `item` | Item / Kaup |
| `production.absorption` | `workCenterCode` | `work-center` | Work center / Töökeskus |
| `production.absorption` | `ruleCode` | `overhead-rule` | Overhead rule / Üldkulu reegel |
| `stock.reservations` | `itemNo` | `item` | Item / Kaup |
| `stock.reservations` | `locationCode` | `location` | Location / Ladu |

### Reads, tenancy, permissions and determinism

- **Indexes.** Every new list is a list index partitioned by `{company}` and the filters in its "Partitions" column.
  Other filters and search are filtering scans. A cursor is bound to its query and parameters (LV9).
- **Exceptions to O(page)**, each bounded and named (decisions 6 to 8):
  - `production.wip-reconciliation`: its ledger side, once per request;
  - `production.absorption`: master data × months, at most 120 months;
  - `production.unit-costs`: one order;
  - the two records: O(lines of the document).
  - No list reads a whole category with `AllStatesWithinCapAsync`; the shipped calls in `ProductionReads` go.
- **Tenancy.** Every read, record and lookup is company-scoped: partitions and record streams start with the
  company of `X-Company-Id`. A record id of another company is "This record does not exist" (U55).
- **Commands.** No new command, handler, event or posting. Every action runs an existing command through the
  simulate-first form (rule 3). "Today" is `ReadScope.Today` for current versions and for `variancesUnsettledFrom`.
- **Permissions.** The web offers an action only when `/me/commands` lists its command (U66–U70) and its condition
  holds. The server stays the judge. The accountant's list has no production command, so she reads everything and
  is offered no production action. Bookkeeping grants `cost.adjust` as the exact command, not `production.adjust-cost`
  or the settlements.

## 1. Navigation

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW1 | The shipped distribution | `GET /views` | The five views of the entries table exist with section `manufacturing`, their en/et titles, `navOrder` 10, 20, 30, 32, 35, the `scope` given (none, none, none, `cost.adjust`, none), `query` and `create`. RN61 holds: no two views of a section share a `navOrder`. No other view's `navOrder` changes |
| PW2 | The admin | Open *Manufacturing* | *Production orders*, *Production postings*, *Work in progress*, *WIP reconciliation*, *Absorption*, *BOMs*, *Routings*, *Where used*, *Work centers*, *Overhead rules* (amends OW3) |
| PW3 | The accountant; the shop-floor person | Read the sidebar | Accountant: a *Manufacturing* heading with *Production orders*, *Production postings*, *Work in progress*, *WIP reconciliation*, *Absorption* and no M1 entries (amends OW4). Shop floor: the same without *WIP reconciliation*. `GET /queries/production.wip-reconciliation` with the shop-floor token answers 200 (hiding is navigation only, U48) |
| PW4 | Estonian UI | Read the *Tootmine* section | *Tootmistellimused*, *Tootmiskanded*, *Lõpetamata toodang*, *Lõpetamata toodangu võrdlus*, *Kapitaliseerimine*, then *Kooslused* … *Üldkulu reeglid* |
| PW5 | The admin | Open `production-order/MO-1`, `production-posting/MP-1`, `stock-lot/COIL-2000:K-1` | Breadcrumbs *Production orders › MO-1* (not *Work in progress*: navigation order, U54), *Production postings › MP-1*; the lot has no list breadcrumb (no grid view lists `stock-lot`). `production-order/MO-99` (none): "This record does not exist." with *Back to Production orders* (U55) |
| PW6 | The views | `validateView` on every new grid and form view | No issue: columns and filters are fields of the query; every form view names an existing command with en and et titles; every `lookupFilter` names filters its lookup declares; every `queryPreview` names a query, its declared filters and fields of the command |
| PW7 | The admin; the accountant | The *New* button of each new list | *Production orders* shows *New production order* to the admin and nothing to the accountant (U69). The other four show none (`create: false`) |

## 2. Production order list

Given **G-LIST**: G-STOCK and these orders, all at PLANT.

Built with commands, in this order: create MO-1 to MO-6; release MO-1, MO-2, MO-3 and MO-5; post MO-1's and MO-2's
consumption and output (G-MO1, G-K); close MO-5 with reason "stop"; cancel MO-6 (never released).

| Order | Item | Quantity | Status | Start | Due | Output |
| --- | --- | --- | --- | --- | --- | --- |
| MO-1 | TABLE | 10 | released | 2 Nov | — | 10 |
| MO-2 | KIT | 10 | released | 2 Nov | — | 4 |
| MO-3 | MACHINE | 2 | released | 3 Nov | — | 0 |
| MO-4 | TABLE | 10 | draft | 25 Nov | 30 Nov | 0 |
| MO-5 | TABLE | 10 | closed | 4 Nov | — | 0 |
| MO-6 | TABLE-P | 5 | cancelled | 5 Nov | — | 0 |

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW10 | G-LIST | `production.order-list`; `?status=draft`; `?itemNo=TABLE`; `?q=kit`; `?startDateFrom=2026-11-04&startDateTo=2026-11-30`; `?sort=orderNo` | MO-6 *Painted table* *Cancelled* / *Tühistatud*, MO-5 … MO-1 *Table* PLANT *Released* / *Vabastatud* 2.11.2026 10 output 10; MO-4 (due 30.11.2026); MO-5, MO-4, MO-1; MO-2; MO-6, MO-5, MO-4; the exact reverse of the first (MO-1 first) |
| PW11 | — | `production.order-list?from=2026-11-02`; `?sort=startDate` | 400 `query.unknown-filter`, field `from`; 400 `query.invalid-sort`, field `sort` |
| PW12 | G-LIST | Activate the MO-1 row; *New*, item TABLE, location PLANT, quantity 10, start date today (20 Nov) left as given | `/records/production-order/MO-1`. The *New production order* form has *Start date* 20.11.2026, item and location pickers, *Cost sharing* *Planned share* / *Plaanitud osa*; execute creates MO-7 *Draft*, first on the list |
| PW13 | — | *New production order* with: TABLE quantity 0; BOARD; KIT while KIT is `average` | `production.quantity-invalid` on *Quantity*; `production.bom-missing` on *Item* with the next step *Certify BOM version* (admin) or its text only (U70); `production.average-output` on *Item* with the next step *Change costing method*. Each in en and et |
| PW14 | TABLE renamed "Dining table" | `production.order-list` | MO-1 shows *Dining table*: read when the page is read; no index key holds a description |
| PW15 | 10,000 orders of 40 items; 3 orders of item *Zeta* | The first, a middle and the last page of 100; `?status=released`; `?itemNo=TABLE`; `?q=zeta` | Reads O(page), with at most one item read per distinct item on the page. The search scans at most `ScanBudget` index rows a page, and following the cursors finds Zeta's 3 orders, each once (as OW39a) |

## 3. The production order record

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW20 | G-MO1, the workers caught up, today 1 Dec, November not settled | Open `production-order/MO-1` | **Header:** *Released*, TABLE *Table*, PLANT, quantity 10, output 10, start 2.11.2026, *Planned share*, BOM V1, routing V1, cost version STD-2026, standard 67.470000, charged 761.33, cleared from WIP 674.70, WIP 86.63, abnormal loss 0.00, unsettled variance 86.63, cost pending No, variances to settle from 1.11.2026. **Components** (MF175): 1 BOARD expected 40 consumed 42 open 0 reserved 0 shortage 0 168.00; 2 SCREW 160 160 0 0 0 16.00; 3 RESIN 5 5 0 0 0 40.00. **Operations:** 10 CNC 3.0 / 3.5 h crew 1; 20 ASSY 5.0 / 5.5. **Outputs:** 1 TABLE *Main product* / *Põhitoode* planned 10 output 10. **Cost by element:** material 224.00 / 224.00 / 0.00, material overhead 11.33 / 11.33 / 0.00, labour 281.00 / 281.00 / 0.00, machine 175.00 / 175.00 / 0.00, manufacturing overhead 70.00 / 70.00 / 0.00, subcontracting 0.00. **Variances** (MF86): material usage 8.00, material cost 2.00, labour rate 11.00, labour efficiency 30.00, machine rate 0.00, machine efficiency 25.00, overhead 10.63, subcontracting 0.00; settled 0.00 each. **Consumed:** BOARD 42, SCREW 160, RESIN L-R1 5; **produced:** TABLE T-1 10. **Unit costs:** MP-3 5.11.2026 TABLE T-1 10, actual 761.33, standard 674.70, variance 86.63, on hand Yes. **Postings:** MP-3, MP-2, MP-1. **Reservations:** none. The WIP identity holds: 0.00 − 0.00 + 86.63 = 86.63 |
| PW21 | PW20 | Read the actions as the admin; as the accountant | Admin: *Change*, *Change lines*, *Post consumption*, *Post time*, *Post output*, *Reserve material*, *Close*, *Settle variances*. Not offered: *Release*, *Cancel order*, *Reopen*, *Report progress* (planned sharing), *Release reservation* (none held), *Update cost* (nothing pending). Accountant: none, and the record reads the same |
| PW22 | Orders in every state: draft; released without postings; released with postings, `equivalent-units`, a reservation held, cost pending; closed with variances unsettled; cancelled | Read each record's actions as the admin | Draft: *Change*, *Change lines*, *Release*, *Cancel order*. Released, no postings: *Change*, *Change lines*, *Cancel order*, the four postings, *Reserve material*, *Close*. Released with postings: *Cancel order* gone; *Report progress*, *Release reservation* and *Update cost* added. Closed: *Reopen*, *Settle variances*. Cancelled: none |
| PW23 | Any order history from random creations, releases, postings, reversals, closes, reopens and cancellations (a property) | For every `production-order` and `production-posting` record and every action it offers, take its prefilled command, complete the fields the prefill leaves empty with valid values (a quantity of 1, an existing lot, a period the order has, a reason where `[RequiresReason]`), and simulate it | Never refused with `production.order-not-released`, `production.order-not-draft`, `production.order-closed`, `production.order-not-closed`, `production.order-has-postings` or `production.progress-not-used`. The test also asserts that the handler's status check was reached and passed (the simulation either commits or is refused by a later rule, never by a status code), so a refusal for a missing field cannot hide a status mismatch: what a record offers, its status allows |
| PW24 | G-LIST's MO-4 (draft), today 25 Nov | *Release*; *Simulate*; *Execute* | The *Release production order* form with MO-4 locked and posting date 25.11.2026. The simulation's result panel (the generated form's events list) shows *Production order released* and three *Production material reserved* / *Tootmise materjal reserveeritud* events: BOARD 40, SCREW 160, RESIN 5, each shortage 0. Execute: *Released*; components show reserved 40, 160, 5 and shortage 0; the actions change as PW22 |
| PW25 | An order of TABLE after STD-2026 is deactivated (no active standard) | *Release* | Refused `item.standard-cost-missing` (`orderNo`) with its en/et text and the next step *Activate standard cost* |
| PW26 | MO-1 released (G-STOCK), no posting, today 3 Nov | *Post consumption* | The form shows three lines: component line *1 · BOARD* 40 PLANT, *2 · SCREW* 160, *3 · RESIN* 5 with no lot (the reservation names none). The labels come from `production-component-line` (line-number pickers). The person sets BOARD to 42 and RESIN's lot to L-R1. The preview is MF57's entry MP-1: 1520 +226.50, 1520 +11.33, 1500 −168.00, −16.00, −42.50, 4430 −11.33. Execute: MP-1 heads *Postings*; components show consumed 42 / 160 / 5 and reserved 0 / 0 / 0 |
| PW27 | PW26, today 4 Nov | *Post time* | Lines *10 · CNC* 3.0 h and *20 · ASSY* 5.0 h (remaining expected). The person types 3.5 and 5.5. The preview is MF61's entry; after execute the operations show 3.5 and 5.5 |
| PW28 | PW27, today 5 Nov | *Post output* | Line *1 · TABLE* quantity 10 (remaining planned), *Lot* empty. The person types lot T-1. The preview is MF63: 1530 +674.70, 1520 −674.70 by element. Then *Post output* again with 1 more: refused `production.over-output` on `lines[0].quantity` (args planned 10, output 10, requested 1, allowed 10: *1 more is above the 10 allowed: 10 planned, 10 output so far.* / *Veel 1 on üle lubatud 10: plaanitud 10, toodetud seni 10.*) with the next step *Change production order* |
| PW29 | MO-1 released, 4 output (MF53), today 6 Nov | *Change*: *Quantity* empty (not prefilled), type 12, the grids left empty; then *Change*, quantity 3 | *Quantity*'s help reads *Leave empty to keep the quantity; a new quantity rescales the lines.* The command has no `components` and `operations` (left out). Components become BOARD 48, SCREW 192, RESIN 6; operations CNC 3.4 h and ASSY 6.0 h. Then refused `production.quantity-below-output` on *Quantity* (args `output` 4) |
| PW30 | MO-1 released | *Change lines*; set component line 2 to 150; execute | The form shows components 1–3 and operations 10, 20 copied by name; version 2 with SCREW 150; the others unchanged |
| PW30a | PW30 (SCREW edited to 150), today 7 Nov | *Change* with *Due date* 30 Nov only (quantity and the grids empty) | The command holds `orderNo`, `postingDate` and `dueDate` only. Version 3: due 30.11.2026; components and operations exactly as version 2 (SCREW 150 stays) |
| PW31 | MO-1 draft | Run `production.post-consumption` on MO-1 from the palette | Refused `production.order-not-released` (`orderNo`) with the next step *Release production order*; the record never offers it (PW22) |
| PW32 | G-MO1 (MP-3 dated 5 Nov), today 6 Nov | *Post time* with posting date 4 Nov | `production.backdated` on *Posting date* (args `lastDate` 2026-11-05): *The order already has a posting on 2026-11-05; post on or after that date.* / *Tellimusel on juba kanne kuupäevaga 2026-11-05; konteeri sellest kuupäevast alates.* Nothing written |
| PW33 | MO-1 released with MP-1 | *Cancel order* is not offered; `production.cancel-order` from the palette | Refused `production.order-has-postings` with the next step *Close production order* |
| PW34 | MO-1 released, no posting | *Cancel order* without a reason; with "duplicate" | The form requires *Reason* (client); with it MO-1 is *Cancelled*, no action is offered, and `production.order-list?status=cancelled` lists it |
| PW35 | MO-2 of G-K before MP-6 (MF103), today 6 Nov | *Close* with reason "stop"; then *Reopen* on 7 Nov | Closed: *Reopen* only; after the workers, *Unit costs* shows MP-5 actual 50.00. Reopened: *Released*; MP-5 back to 20.00 (MF104) |
| PW36 | MF106 states | *Reopen* dated before the close; *Close* dated before the last posting | `production.reopen-before-close`, `production.close-before-posting` on *Posting date* with their texts |
| PW37 | MO-1 posted with the production costing worker stopped | Open MO-1; *Update cost* | *Cost pending* Yes; the form has `orderNo` MO-1 and `fromVersion` the next row (no `sources`). The preview shows the batch's CA entry; execute; *Cost pending* follows the read (No once nothing is left). With a notice run pending before the next row (MF113's inbox), the form has `sources` { 1, 1 } and no `fromVersion`, as the worker would send |
| PW38 | An order of KIT (`equivalent-units`), released with postings, no progress reported | *Report progress*; then 0.25 | The form has *Progress* 1 prefilled (`Progress ?? 1`); after executing 0.25 the record shows *Progress* 0.250000 and the next *Report progress* prefills 0.25 |

## 4. Production postings

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW40 | G-MO1 and G-K (MP-1 3 Nov, MP-2 4 Nov, MP-3 5 Nov; MP-4 2 Nov, MP-5 3 Nov, MP-6 4 Nov) | `production.posting-list`; `?orderNo=MO-2`; `?kind=output`; `?itemNo=RESIN`; `?postingDateFrom=2026-11-04`; `?q=mp-1` | MP-3 5.11.2026 *Output* / *Toodang* MO-1 674.70, MP-6 *Output* MO-2 31.50, MP-2 *Time* / *Tööaeg* MO-1 526.00, MP-5 *Output* 21.00, MP-1 *Consumption* / *Materjalikulu* MO-1 226.50, MP-4 *Consumption* MO-2 52.50; MP-6, MP-5, MP-4; MP-3, MP-6, MP-5; MP-1, MP-4; MP-3, MP-6, MP-2; MP-1 |
| PW41 | PW40 | Open MP-1 | *Production postings › MP-1*: order MO-1 (a link), *Consumption*, 3.11.2026, *Posted* / *Konteeritud*. Lines: 1 BOARD line 1 42 168.00; 2 SCREW 2 160 16.00; 3 RESIN 3 5 L-R1 42.50. *Journal* shows entry MP-1 (MF57). *Reverse* is offered |
| PW42 | MF57 and MF58 (MO-1 before output), today 4 Nov | *Reverse* on MP-1 with reason "wrong lot" | `production.reverse-posting` prefilled with MP-1 and 4.11.2026. The preview is MF97's reversal: 1520 −226.50, −11.33; 4430 +11.33; 1500 +168.00, +16.00, +42.50. Execute: *Reversed* / *Tühistatud*, *Reversed on* / *Tühistatud kuupäeval* 4.11.2026, no *Reverse*; *Journal* shows both entries; `?reversed=true` lists MP-1. MO-1's components show consumed 0 again and **reserved 0** (M2: a reversal does not restore reservations), shortages BOARD 40, SCREW 160, RESIN 5, and three `reservation.short` notices; *Reserve material* reserves them again |
| PW43 | PW42 | `production.reverse-posting` MP-1 from the palette; MP-2 dated 2 Nov | `production.posting-already-reversed`; `production.reverse-before-posting` on *Posting date* |
| PW44 | MF79, SN-1 shipped to C1 | *Reverse* on SN-1's output posting | Refused `stock.insufficient` (`documentNo`, args serial SN-1) with its text |
| PW45 | MO-2 closed (PW35) | Open MP-5; run `production.reverse-posting` MP-5 from the palette | MP-5 offers no *Reverse* (`orderOpen` false). The palette run is refused `production.order-closed` with the next step *Reopen production order*. After *Reopen*, MP-5 offers *Reverse* |
| PW46 | 20,000 postings over 400 orders | The first, a middle and the last page of 100, unfiltered and with each partition and range | The right rows; reads O(page). With `reversed` or a search: a filtering scan (LU14) |

## 5. Work in progress and its reconciliation

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW50 | G-V steps 1–5 (MF91); G-MO1 before November's settlement; MO-2 closed and caught up (MF103) | `production.wip`; `?closed=true` | MO-10 *Machine* *Released* charged 1,800.01, attributed 520.00, WIP 1,280.01, cost pending No; MO-1 *Table* 761.33, 674.70, 86.63. MO-2 is not listed. With `closed=true`: MO-2 *Closed* WIP 0.00. Activating MO-10 opens `production-order/MO-10` |
| PW50a | MO-7 TABLE created and released, the production costing worker run (its cost stream exists), then cancelled with reason "duplicate" before any posting | `production.wip`; `?closed=true` | MO-7 is not in the default list; with `closed=true` it is listed *Cancelled* with WIP 0.00 |
| PW51 | PW50 | Open MO-10 | *Cost by element*: material 1,200.01 / 400.00 / 800.01; labour 600.00 / 120.00 / 480.00; the rest 0.00. WIP 1,280.01 = 800.01 + 480.00 − 0.00 + 0 (the identity; actual cost, no unsettled variance) |
| PW52 | G-MO1 with MP-1 and MP-2 costed (the cost stream exists); then MP-3 posted with the production costing worker stopped | `production.wip`; open MO-1 | MO-1 *Cost pending* Yes in the list and on the record; *Update cost* offered |
| PW53 | Any history, the workers caught up (a property) | Page through `production.wip` with and without `closed=true` | Σ `wip` over both = the WIP accounts' balance on production-referenced lines, per order and overall (MF176) |
| PW54 | Any history, the workers caught up | `production.wip-reconciliation`; `?differenceOnly=true` | Every order once, ledger WIP = charged − attributed, difference 0.00 (MF110); no row |
| PW55 | A test host whose production costing worker posts one CA line of MO-1 without its production reference (fault injection) | `production.wip-reconciliation?differenceOnly=true` | MO-1 with the difference; activating it opens MO-1 |
| PW56 | A test host with `ProductionReadOptions.MaxLedgerPages` 2 and a WIP account with three explain pages of entries | `production.wip-reconciliation` | 400 `production.wip-reconciliation-too-large` (args `account` 1520) with its en/et text: *WIP account 1520 has more entries than the reconciliation reads.* / *Lõpetamata toodangu kontol 1520 on rohkem kandeid, kui võrdlus loeb.* With the default (1000) the same history reads |
| PW57 | 10,000 orders, 9,990 closed | `production.wip` page of 100; `?closed=true` first and last page; `production.wip-reconciliation` page of 100 | WIP and the closed pages read O(page). The reconciliation's cost streams are O(page), plus its one ledger read (decision 6) |

**Reversal difference** *(#910, decided by the decision lead, 22 Dec 2026; the costing scenarios are `manufacturing.md`
MF351–MF372 and MF374)*

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW137 | MF356's order: 10 kits for 10.00; 4 posted at 4.00 and reversed on 6 Nov, which took kits that cost 8.00. MF359's standard order | The order record, `production.wip` and `production.unit-costs` after the reversal, after 10 out, after the close; and closed with no good output | Charged 14.00 throughout, in the header and by element. After the reversal WIP 14.00, *Reversal difference* 4.00. 10 out: cleared 10.00, WIP 4.00, remaining 4.00. Closed: cleared 14.00, WIP 0.00, remaining 4.00, *Reversal difference* 4.00. Closed with no good output: *Abnormal loss* 14.00, *Reversal difference* 0.00. The reversed output's row: quantity 4, costs 0.00, *Reversed on* 6 Nov, not on hand, the order's difference; the other rows have neither member. The standard order: no difference, no row for its reversed output, and its elements add up to 761.33. After any history of MF364, closed and reopened, the WIP identity holds and the rows add up to the order (a property) |
| PW138 | The real contracts; an order with a difference of 4.00, −4.00 and 0.00, open, closed and still to be costed, closed and booked, and closed and booked with a later cost pending | Render the record, its *Unit costs* and *Work in progress*, in English and Estonian | *Reversal difference* / *Tühistamise kuluvahe* stands after *Abnormal loss*. *Booked when the order is closed* / *Konteeritakse tellimuse sulgemisel* stands under it in all three places while the order is open and the amount is not 0.00; *Not booked yet* / *Veel konteerimata* while the closed order is still to be costed; nothing once the amount is booked, whatever comes later. In the list a click on the amount still opens the order |
| PW139 | The real host with both hosted cost workers; a person posts PW137's history over REST up to the first output, an agent reverses it, puts out 10 and closes the order over MCP | The three reads and `explain` of 4059, over REST and MCP, with the order open and closed | The same answers on both: *Reversal difference* 4.00, WIP 4.00, then 0.00. Explain names the reversed posting, its posted 4.00 and the units' 8.00 |

## 6. Absorption and fixed overhead

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW60 | G-MO1 with MF61 | `production.absorption?periodFrom=2026-11-01&periodTo=2026-11-30` | 1.11.2026 ASSY 5.5 h, labour 176.00, machine 0.00, overhead 0.00; 1.11.2026 CNC 3.5 h, 105.00, 175.00, 70.00 (MF183; work centers by code). No row opens a record |
| PW61 | MF242: OH-CNC `fixed`, normal 100 h, F_actual November 2,000.00, not yet settled; today 3 Dec | `production.absorption`; then `production.settle-fixed-overhead` OH-CNC period 1.11.2026 with 2,000.00 (MF242: nothing posts); read again | Without a range: December 2026 back to January 2026 (12 months). November has the ASSY and CNC rows and *OH-CNC* (CNC) 3.5 h, normal 100, actual fixed 2,000.00, volume variance 1,930.00, *Not settled* / *Arveldamata*. After the settlement November's OH-CNC row is *Settled* / *Arveldatud*. Activating the OH-CNC row opens `overhead-rule/OH-CNC`; the CNC and ASSY rows open nothing |
| PW62 | — | `production.absorption?from=2026-11-01`; `?periodFrom=2016-01-01&periodTo=2026-12-31` | 400 `query.unknown-filter` (`from`); 400 `query.invalid-filter`, field `periodFrom` (over 120 months) |
| PW63 | MF243: December, MO-90 60 h, MO-91 65 h, F_actual 2,000.00; today 2 Jan 2027 | Open `overhead-rule/OH-CNC`; *Settle fixed overhead*; period 1 Dec 2026 | *Absorption by month* lists November and December. The form has *Overhead rule* OH-CNC locked. Once *Period* is set, the *Actual fixed overhead* panel shows `production.fixed-overhead-actual` for 2026-12: 4300 2,000.00, settled empty. The person types 2,000.00; the preview is MF243's CA 31 Dec (1520 −240.00 MO-90, −260.00 MO-91, 4430 +500.00); execute. December's row: *Settled* |
| PW64 | PW63 with **no worker settling fixed overhead** (the fixed overhead worker stopped, so the states stay visible); then MF244's 5 h on MO-91 dated 30 Dec; then, after settling again, MF248's later 4300 posting dated in December | Read *Absorption by month* after each step | December *Stale* / *Aegunud* after the 5 h; *Settle fixed overhead* again posts only the difference (MF244: +36.92 MO-90, +63.08 MO-91) and December is *Settled*; after the 4300 posting December is *Actual changed* / *Tegelik muutunud*, read from the rule's expense accounts as `production.fixed-overhead-actual` reads them |
| PW65 | MOH-T (`material-percent`, variable) | Open `overhead-rule/MOH-T` | No *Settle fixed overhead*; *Absorption by month* is empty |

## 7. Villem's case through the web (manufacturing.md §10, G-V)

The person is the admin. The workers run after each step. "Today" is each step's date.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW70 | G-STOCK, today 2 Nov | *Production orders › New*: MACHINE, PLANT, 5, start 2 Nov; *Release* | MO-10 *Released*. Components 1 STEEL expected 10 reserved 10; 2 CONTROLLER 5 reserved 5. Operation 10 FIT 70.0 h. Cost version, standard and *Variances by type* empty (actual cost) |
| PW71 | PW70, 3 Nov (step 1) | *Post consumption*; remove line 2; execute | The form had *1 · STEEL* 10 and *2 · CONTROLLER* 5. Preview: 1520 +1,000.01 (MO-10, material), 1500 −1,000.01 (STEEL/PLANT); MP-1 |
| PW72 | 10 Nov (step 2) | *Post time*: line *10 · FIT* prefilled 70.0, typed 20 | Preview 1520 +600.00 (labour), 4410 −600.00; MP-2 |
| PW73 | 12 Nov (step 3) | *Post consumption*: keep line 2 only, quantity 1, *Serial numbers* "C-1"; open *More line fields*, *For unit: Item* MACHINE, *For unit: Serial number* SN-1 | The command's line is `{ componentLineNo: 2, quantity: 1, locationCode: "PLANT", serials: ["C-1"], forUnit: { itemNo: "MACHINE", serial: "SN-1" } }`. Preview 1520 +200.00, 1500 −200.00. MP-3's record shows the line with serials *C-1* and for unit *SN-1* |
| PW74 | 20 Nov (step 4) | *Post output*: line *1 · MACHINE* prefilled 5; type quantity 1 and *Serial numbers* "SN-1" | Preview 1530 +520.00 (MACHINE/PLANT), 1520 −520.00. *Unit costs*: MP-4 20.11.2026 MACHINE SN-1 1, direct 200.00, shared 320.00, actual 520.00, recognised 520.00, on hand Yes |
| PW75 | 25 Nov (step 5: SN-1 shipped to C1) | Read MO-10 and `production.wip` | *Unit costs* SN-1 on hand No, shipment *the step 5 shipment* (a link to `sales-shipment`), customer *Klient AS*. WIP list: MO-10 1,800.01 / 520.00 / 1,280.01 (MF91). November closes (MF91) |
| PW76 | After step 12 (25 Jan) | Read *Unit costs* | SN-1 200.00 / 560.00 / 760.00 shipped, Klient AS; SN-2 250.00 / 560.00 / 810.00 shipped; SN-3 200.00 / 560.01 / 760.01 on hand; SN-4 300.00 / 560.00 / 860.00 on hand (MF177). WIP 560.00 |
| PW77 | After step 12, today 5 Feb (step 13) | In *Postings* open MP-8 (8 Jan, *Time*); *Reverse* with reason "wrong hours"; then *Post time* FIT 15 h on MO-10 | MP-8 *Reversed*, *Reversed on* 5.2.2027. *Unit costs*: SN-1 730.00, SN-2 780.00, SN-3 730.01, SN-4 830.00 (step 13). MP-11 is the new time posting |
| PW78 | All steps (MF93), 28 Feb | *Close* MO-10 with reason "complete"; read the record, *Unit costs* and `production.wip?closed=true` | *Closed*, *Reopen* offered. *Unit costs*: SN-1 850.00, SN-2 900.00, SN-3 850.01 shipped; SN-4 950.00, SN-5 850.00 on hand; Σ actual 4,400.01 = charged. WIP 0.00, with MO-10 listed only under *closed* |
| PW79 | G-V with MACHINE-S (MF96), today 1 Dec | Read MO-10 after step 4; *Settle variances* | *Unit costs* SN-1 actual 520.00, standard 820.00, variance −300.00. *Variances by type*: labour efficiency −300.00, unsettled −300.00. *Variances to settle from* 1.11.2026. *Settle variances* is prefilled with period 1.11.2026; the preview is the 30 Nov CA (4054 −300.00, 1520 +300.00); execute; settled −300.00, unsettled 0.00, *Variances to settle from* empty |

## 8. Standard orders and their variances (G-MO1)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW80 | PW20 | *Settle variances* (period 1.11.2026) | The preview is MF87's CA dated 30 Nov: 4051 +8.00, 4052 +2.00, 4053 +11.00, 4054 +30.00, 4056 +25.00, 4057 +10.63, 1520 −86.63. After execute: WIP 0.00, unsettled 0.00, settled per type as MF86, *Settle variances* no longer offered. `production.wip` MO-1 WIP 0.00 |
| PW81 | MF116: November not settled, a 3 Dec time posting, today 2 Jan 2027 | `production.settle-variances` MO-1 for December from the palette; then *Settle variances* on the record | The palette run is refused `production.variance-previous-unsettled` (args `order` MO-1, `period` 2026-11: *Settle the variances of MO-1 for 2026-11 first.* / *Arvelda tellimuse MO-1 hälbed kõigepealt perioodiks 2026-11.*) with the next step *Settle production variances*. The record's action is prefilled with 1.11.2026 (the earliest), then with 1.12.2026 |
| PW82 | MF105: MO-5 TABLE released, consumption and time posted, no output | *Close*; read the record | The close settles the variances at once (the worker); *Variances by type*: material cost 224.00, overhead 81.33, labour rate 281.00, machine rate 175.00, all settled; WIP 0.00 |

## 9. Reservations, lots and dimensions (G-COIL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW85 | G-COIL; MO-80 released (MF234) | Open MO-80; open item COIL-2000 | MO-80 components: 1 COIL-2000 21 reserved 21 shortage 0; *Reservations*: COIL-2000 PLANT MO-80 line 1, no lot, 21. Item COIL-2000: *Lots* K-1 width 2000.000 thickness 2 length 60 weight 1,884 remaining 60 on hand 60 reserved 21 available 39; *Reserved for production* MO-80 21; *Production orders* MO-80. The item shows *Lot attributes* *Width, Thickness, Length, Weight* / *Laius, Paksus, Pikkus, Kaal* and *Quantity is length* Yes |
| PW86 | PW85 | *Reserve material*: pick the line; pick the lot; quantity 21 | The line picker offers *1 · COIL-2000* (*open 21 at PLANT*); the lot picker offers K-1 (*60 · 2000 mm*: available 39 plus the line's own 21). Execute: *Reservations* shows K-1 21 |
| PW87 | PW86 | *Reserve material* line 1 quantity 25 | Refused `reservation.over-expected` on *Quantity* (args `open` 21) with its text |
| PW88 | MF240: MO-85 and MO-86 released, MO-85 first | Open MO-86 | Amber notice *Line 1 is short of 28 COIL-1000.* / *Real 1 on puudu 28 kaupa COIL-1000.*; component shortage 28; reserved 2 |
| PW89 | MF241's count | Open MO-85, MO-86 | MO-85: reserved 22, shortage 8, notice *short of 8*; MO-86: reserved 0, shortage 30, notice *short of 30* |
| PW90 | PW86 | *Release reservation*, line 1 | Reserved 0, shortage 21, the notice shows; *Release reservation* no longer offered |
| PW91 | G-COIL | Open location PLANT, *Lots*; activate K-2 | COIL-1000 K-2 (1000, 30), COIL-1000 K-4 (1000, 2), COIL-1250 K-3 (1250, 24), COIL-2000 K-1 (2000, 60): item, then width, then lot. Activating K-2 opens `stock-lot/COIL-1000:K-2` |
| PW92 | G-COIL | Open `stock-lot/COIL-1250:K-3`; *Correct dimensions*; weight 468, reason "reweighed" | The record: COIL-1250, K-3, width 1250, thickness 2, length 24, weight 471, remaining 24, on hand 24 at PLANT. The form *Correct lot dimensions* / *Paranda partii mõõtmeid* has *Item* COIL-1250 and *Lot* K-3 locked and *Dimensions: Width* / *Mõõtmed: Laius* … *Dimensions: Weight* / *Mõõtmed: Kaal* prefilled. After execute, weight 468; *History* shows versions 1 and 2 (MF233) |
| PW93 | G-COIL | *Correct dimensions* on K-2, width 1010, reason "remeasured"; read COIL-1000's *Lots* | K-2 (1010) after K-4 (1000): the index entry moved in the same commit (MF231) |
| PW94 | G-COIL | The accountant opens `stock-lot/COIL-1250:K-3` | No *Correct dimensions*: Bookkeeping does not list `lot.correct-attributes` in `/me/commands`. The record reads the same |
| PW95 | — | `stock.lots` with neither `itemNo` nor `locationCode`; `?locationCode=PLANT&itemNo=COIL-2000` | 400 `query.parameter-required`, field `itemNo`; K-1 only (the item partition, location checked as shipped) |

## 10. The costing method change on the item

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW100 | SW (`average`), WIDGET (`fifo`) | Open both items | SW offers *Change costing method*; WIDGET does not. Neither offers *Reverse costing method change* |
| PW101 | MF68's GLUE, today 1 Jan 2027 | *Change costing method* on GLUE; *Opening value* *FIFO value* / *FIFO väärtus*, *Restatement account* 2900, reason "becomes an actual-cost output, material effect" | The form has *Item* GLUE locked, *New costing method* *FIFO*, posting date 1.1.2027. The *Effect of the change* panel shows GLUE PLANT 100, carrying 150.00, FIFO 200.00, difference 50.00. The panel reads again when the posting date changes. The preview: 1500 +50.00 (GLUE/PLANT), 2900 −50.00. Execute: *Costing method* *FIFO*, *Costing method changed on* 1.1.2027, *Reverse costing method change* offered, *Change costing method* gone |
| PW102 | PW101 | *Reverse costing method change* with reason | Preview 1500 −50.00, 2900 +50.00; afterwards *Moving average*, no *Costing method changed on*, *Change costing method* offered again |
| PW103 | PW101, then an issue of GLUE 1 | *Reverse costing method change* | Refused `item.moved-since-method-change` (`itemNo`) with its text |
| PW104 | MF69 | The form with posting date 15 Dec 2026; 1 Jan 2027 without restatement account; with 4000 | `item.restatement-date-invalid` on *Posting date*; `item.restatement-account-required` and `item.restatement-account-invalid` on *Restatement account*, each in en and et. The effect panel still shows (it reads whatever date is given) |
| PW105 | MF272: a pending SW shipment | *Change costing method* on SW | Refused `cost.pending` with its text; SW stays average |

## 11. The new UI mechanisms (web unit tests)

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW110 | The real contracts | Adapt every command of the two "newly affects" tables | Each member becomes what the tables say: `lines[].serials` a `text-list` cell; `lines[].forUnit.itemNo` (item picker), `.lot` and `.serial` tertiary cells labelled *For unit: …*; `lines[].lotAttributes.width` … tertiary cells; `item.update`'s `lotAttributes` a check box group with four options; `calendar.create`'s `workingDays` check boxes and `nonWorkingDays` a date list; `identity.assign-role`'s `companies` and `project-entry.approve`'s `entryIds` hidden; `stock.post-count`'s `countedBy` the multi-picker as before; `attributes.width` …, `sources.fromNotice`, `sources.toNotice`, `address.city` … top-level fields. `custom.*`, `lines[].dimensions` and `schema.add-field`'s `labels` are handled as before |
| PW111 | A text list cell | Type "C-1, C-2", "C-1 C-2", "C-1\nC-2", " ", ", ," | `["C-1","C-2"]` three times; the member left out twice |
| PW112 | Object fields | Leave every *For unit* cell empty; fill *For unit: Item* MACHINE and *For unit: Serial number* SN-1; prefill `attributes` { width: 1250, weight: 471 }; leave every member of a required object empty | `forUnit` left out; `{ itemNo: "MACHINE", serial: "SN-1" }`; the width and weight fields filled, thickness and length empty; the required object sent as `{}` |
| PW113 | `production.change-order` with empty *Components* and *Operations*; `project.update` with an empty optional list; `production.post-consumption` with every line removed | Serialize | `components` and `operations` are left out (`keepWhenEmpty`); `project.update`'s list is sent as `[]` (it still clears); `lines: []` is sent (required) and the server answers with its own error |
| PW114 | Records with warnings: MO-86 (PW88), a stock document with `count.approver-is-counter`, inventory posting setup GOODS and an order posting setup with `inventory.unreferenced-balance` | Render each record as the admin and as the accountant | Each shows an amber notice per warning above the details, in the session's language, with its suggestion as a button only when `/me/commands` lists the command (else the text). The notices come from the same renderer as command-result warnings (`command-warnings.md`) |
| PW115 | A form view with `queryPreview`; one naming an unknown query, an undeclared filter and a `$field` the command lacks | `validateView`; render the valid one with `$itemNo` empty, then filled, then a refused read | `view.unknown-query`, `view.unknown-filter`, `view.unknown-field` at their paths. Empty: *Fill in Item to see this.* / *Selle nägemiseks täida Kaup.*; filled: the rows; refused: its error text. The submitted body never holds the panel's rows |
| PW116 | `lines[].componentLineNo` with a `production-component-line` hint; an order with component lines 1, 2, 10 and 11; a prefilled line with `componentLineNo` 1 | Render; pick *10 · RESIN* in a new line; submit | Line 1 shows *1 · BOARD*, the option whose id is exactly 1 (not 10 or 11); the body has `"componentLineNo":1` and `"componentLineNo":10` as numbers. A lookup answering a non-integer id: `view.invalid-shape` at the hint |

## 12. Paging, tenancy and contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW120 | Demo OÜ and Teine OÜ (TABLE BOM and MO-1 of its own) | Every list of this spec in Demo OÜ, unfiltered and with each filter; every new lookup with `q=mo`; `/records/production-order/MO-1` | Never a row or option of Teine OÜ; MO-1 is Demo OÜ's. A Teine OÜ posting number or lot id in Demo OÜ is "This record does not exist" |
| PW121 | 20,000 rows per paged list (orders, postings, WIP, reservations, lots of one location) | Page through with limit 500 and `after`; read the last page | Every row once, in order; the last page has no `X-Next-After`; each page reads O(page), except the bounded reads of decisions 6–8 |
| PW122 | Random creations, releases, postings, reversals, reservations, counts, closes, reopens and corrections | Page through every new list and index on the live kernel and on its replay, on both kernels | Identical pages and cursors (property, as L26, L27) |
| PW123 | — | Simulate every action of this spec | Every list and record reads as before (simulate writes no index entry, L2) |
| PW124 | — | `?after=garbage` on every new list | 400 `query.invalid-paging` |
| PW125 | The shipped distribution | Generate contracts | Every M2 command and `item.change-costing-method`, `item.reverse-costing-method-change`, `lot.correct-attributes` has en and et labels on the command and every member, nested line and object members included. The references, options and hints of "Labels and pickers on the M2 commands" are present; `production.change-order`'s `components` and `operations` carry `keepWhenEmpty: true` and no other field of any command does. Every scalar array field carries `items` (e.g. `production.post-output` `lines[].serials` → `{ kind: text, options: null }`, `item.update` `lotAttributes` → `{ kind: enum, options: width, thickness, length, weight with en/et labels }`, `calendar.create` `nonWorkingDays` → `{ kind: date }`, `identity.assign-role` `companies` → `{ kind: uuid }`); a lines array carries none. `web/src/api/generated` is regenerated and has no diff after the build. The tool schemas' property lists are MF191's. The new queries, records and lookups are in UI metadata and OpenAPI with en/et labels on every column and option. `queries[].openField` is set on `production.absorption`, `production.unit-costs`, `stock.reservations` and `stock.lots`; the `warnings` members of the four records carry `[Warnings]`; `filterLookups` exactly as the filter-pickers table. No command is added. The MCP read tools list the new queries |
| PW126 | Mock server | `npm run dev:mock` | Serves the five views and a few rows each, MO-1 and MO-10 records with their related lists, MP-1, COIL-2000's lots and K-3, for the e2e tests below and the screenshot run |

## 13. End-to-end flows

On the mock server (Playwright, `web/e2e/production-web.spec.ts`). The mock answers simulations with canned results of
the scenarios cited.

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW130 | admin@dev | *Manufacturing › Production orders › New production order* TABLE 10; *Release*; *Post consumption* (keep the lines); *Post time*; *Post output* lot T-1 | Each form opens prefilled (PW24–PW28), simulates, executes and returns to the record; *Postings* lists three postings; the address never holds a name |
| PW131 | admin@dev, MO-10 | *Post consumption* with *Serial numbers* "C-1" and *For unit* SN-1; *Post output* with "SN-1" | The request bodies hold `serials: ["C-1"]`, `forUnit: { itemNo, serial }` and `serials: ["SN-1"]` (PW73, PW74) |
| PW132 | accountant@dev | Open *Production orders*, MO-1, MP-1, *Work in progress*; Ctrl+K "production" | The lists and records show; no record action, no *New*; the palette offers no production command |
| PW133 | admin@dev, Estonian | Open MO-86 | *Real 1 on puudu 28 kaupa COIL-1000.* and the Estonian headings of every grid |
| PW134 | admin@dev | GLUE › *Muuda kulumeetodit* | The effect panel's rows appear after the date is set; *Execute* posts PW101's body |
| PW135 | admin@dev | MP-1 › *Reverse* with a reason | The record shows *Reversed* afterwards and no *Reverse* |

On the real stack (`web/e2e-real/production.spec.ts`, Docker, the acceptance flow):

| # | Given | When | Then |
| --- | --- | --- | --- |
| PW136 | A fresh company with the EE pack, G-STOCK's items, BOM and routing of TABLE, STD-2026 active | G-MO1 through the web (PW130's steps), the workers running; open *Work in progress*; *Settle variances* for November after November ends | MO-1 WIP 86.63, then 0.00; the record's *Variances by type* as MF86; the trial balance's 1520 is 0.00 and 4051–4057 hold MF87's amounts |

## Tests that change

- **operations-web** navigation tests:
  - OW1: the views of the section;
  - OW3: *Manufacturing* lists the production entries first;
  - OW4: the accountant sees a *Manufacturing* heading;
  - the erratum E1 test that asserts no view or view query starting `production.`;
  - the `ManufacturingViews` test that keeps `navOrder` 10–30 free.
- **Order list tests**, in `tests/NewDay.Modules.Manufacturing.Tests`, that read `production.order-list` with `from` /
  `to` (now `startDateFrom` / `startDateTo`) or assume ascending number order (now newest first).
- **Absorption** tests MF183, MF242 and MF248: `from` / `to` become `periodFrom` / `periodTo`; one row per month; the
  `warnings` member stays, and `settlement` is new.
- **Unit costs** test MF177: `orderNo` is required; `customerName` and `documentNo` are new.
- **WIP** tests MF91, MF176 and MF181: closed orders need `closed=true`. **Reconciliation** test MF110: rows are paged
  by order no. descending.
- **Record** tests MF175, MF182, MF240 and MF241: the reshaped `production-order` view (member names
  `expectedQuantity`, `consumedQuantity`, `costByElement`, `produced`, …).
- **M3 tests (#516)** that read `ProductionOrderView`'s `Inputs`, `OutputsGenealogy` and `Warnings` (genealogy, lot
  trace and co-product record tests): `inputs` and `produced` carry the same rows in the same order; `warnings` is the
  same list. M3 merges first; this change fixes them.
- **Variance tests** of `ProductionVariances.Settle` (MF86, MF87, MF105, MF116): unchanged results after `Cumulative`
  is extracted and shared with the record read; new record assertions PW20, PW79, PW82.
- **WIP index tests**: the index entry is now also written on the order's status change (cancel, close, reopen),
  PW50a.
- **Reconciliation tests**: `MaxLedgerPages` is an injected option (PW56).
- **Estonian label tests** that assert a *broneer…* text (`StockReservationChanged`, `StockLotRow`,
  `StockReservationRow`, `stock.reserved`, the two production reservation events): now *reserveer…*.
- **Fixed overhead actual tests**: `period` also accepts a date.
- **Item record tests** (`ItemView`): `lotAttributes`, `lengthIsQuantity`, `methodChangedOn`, the Lots related list and
  the two Manufacturing related lists; *Edit*'s prefill gains `lotAttributes`.
- **Lots** test MF231: the query's entity is `stock-lot`; "without an item" is refused only without a location too.
- **Contract tests**:
  - `FilterPickersContractTests` (FP3, FP4): the new picker rows;
  - the M2 contract snapshot / OpenAPI tests: labels, references, options, hints;
  - the UI metadata tests of array fields: `items` on every scalar array (PW125); `keepWhenEmpty`;
  - `contracts/ui-metadata.json`, `contracts/openapi.json`, `contracts/mcp-tools.json` and `web/src/api/generated`
    regenerated;
  - the M2 tool schema tests keep MF191's property lists.
- **Web**:
  - `adapt.test.ts`: every case that asserts a scalar array or an object "left out" (`lines[].serials`,
    `lines[].forUnit`, `lotAttributes`, `attributes`, `sources`, `address`, …) now asserts what the mechanism 1 and 2
    tables say; new cases for date lists, check box groups, hidden uuid arrays, `custom` unchanged, `items` read from
    the contract (PW110);
  - `adapt.records.test.ts`: record display of text, date and enum lists; `[Warnings]` members;
  - `serialize.test.ts`: text and date lists, objects (all empty → left out, required → `{}`), `keepWhenEmpty` lines
    left out while other empty optional lists stay `[]` (PW111–PW113);
  - `validateView` tests: `queryPreview` with `view.unknown-query`, `view.unknown-filter`, `view.unknown-field`; integer
    lookup hints;
  - `FormRenderer` tests: line-number pickers resolved by exact id (PW116); the query preview panel (PW115);
  - `navigation.test.ts` and the mock data: the five production entries;
  - the record tests of `stock-document`, `inventory-posting-setup` and `order-posting-setup`: their warnings show
    (PW114).

## Invariants (property-tested)

- Every page of every new list returns each row once, in its order, and only rows of the caller's company (PW120,
  PW121).
- Replay = state for every new list index (posting list, reservations, the lots' location partition, the WIP
  open/closed partitions) (PW122). Simulate writes no index entry (PW123).
- What a record offers, its status allows: no offered action's simulation is refused for status (PW23).
- Σ WIP over the open and closed WIP rows = the WIP accounts' production-referenced balance, once the workers are caught
  up (PW53, MF176). On every order record, WIP = Σ remaining by element − abnormal loss − the reversal difference of a
  closed order + unsettled variance (PW20, PW51, PW137).
- Σ actual cost of an order's unit cost rows = Σ `costByElement.attributed` of the order record (both are what the
  outputs carry at actual cost); for a complete or closed order caught up, its total actual cost = `charged` less the
  abnormal loss and the reversal difference (PW78, MF93, PW137). Σ `reversalDifference` of the rows = the order's.
- On every standard order record, `variances.amount` per type equals what `production.settle-variances` would post
  cumulatively for the same end date, and `unsettledVariance` = Σ `unsettled` (one shared function, PW80, PW82).
- What a posting offers, its order allows: *Reverse* only while the order is released (PW23, PW45).
- RN61: one place per navigation entry, one title and order per section (PW1).

## Texts (en / et)

Sections, view and form titles, related lists and record action labels are in the tables above. New column, field and
message labels:

| Member | en | et |
| --- | --- | --- |
| `orderNo` / `description` / `locationCode` | Order no. / Description / Location | Tellimuse nr / Kirjeldus / Ladu |
| `startDate` / `dueDate` | Start date / Due date | Alguskuupäev / Tähtaeg |
| `quantity` / `outputQuantity` / `plannedQuantity` | Quantity / Output / Planned quantity | Kogus / Toodetud / Plaanitud kogus |
| `sharing` / `progress` | Cost sharing / Progress | Kulu jagamine / Valmidusaste |
| `bomVersion` / `routingVersion` / `costVersion` / `standardCost` | BOM version / Routing version / Cost version / Standard cost | Koosluse versioon / Marsruudi versioon / Kuluversioon / Standardkulu |
| `charged` / header `attributed` / `wip` / `remaining` | Charged / Cleared from WIP / Work in progress / Remaining | Kantud kulu / Lõpetamata toodangust maha kantud / Lõpetamata toodang / Jääk |
| `costByElement.attributed` | Attributed to output | Toodangule jaotatud |
| `abnormalLoss` / `unsettledVariance` / `variancesUnsettledFrom` | Abnormal loss / Unsettled variance / Variances to settle from | Ebatavalised tootmiskaod / Arveldamata hälve / Hälbed arveldamata alates |
| `reversalDifference` *(#910)* | Reversal difference | Tühistamise kuluvahe |
| Under a reversal difference that is not booked yet *(#910)*: order open / closed | Booked when the order is closed / Not booked yet | Konteeritakse tellimuse sulgemisel / Veel konteerimata |
| `costPending` | Cost pending | Kulu ootel |
| `expectedQuantity` / `consumedQuantity` / `openQuantity` / `reserved` / `shortage` / `value` / `unplanned` | Expected / Consumed / Open / Reserved / Shortage / Value / Unplanned | Oodatav / Kulutatud / Kulutamata / Reserveeritud / Puudujääk / Väärtus / Plaaniväline |
| `operationNo` / `workCenterCode` / `expectedHours` / `actualHours` / `crewSize` / `subcontractPrice` | Operation / Work center / Expected hours / Actual hours / Crew size / Subcontract price | Operatsioon / Töökeskus / Oodatavad tunnid / Tegelikud tunnid / Meeskonna suurus / Allhanke hind |
| `role` / `element` / `type` / `amount` / `settled` / `unsettled` | Role / Element / Type / Amount / Settled / Unsettled | Roll / Element / Liik / Summa / Arveldatud / Arveldamata |
| `no` (posting) / `kind` / `postingDate` / `reversed` / `reversedOn` / `orderLine` / `hours` / `labourHours` / `serials` / `forUnit` | Posting no. / Kind / Posting date / Reversed / Reversed on / Order line / Hours / Labour hours / Serial numbers / For unit | Kande nr / Liik / Kande kuupäev / Tühistatud / Tühistatud kuupäeval / Tellimuse rida / Tunnid / Töötunnid / Seerianumbrid / Ühikule |
| `ledgerWip` / `difference` / `differenceOnly` / `closed` | WIP in the ledger / Difference / Differences only / Closed orders | Pearaamatu lõpetamata toodang / Vahe / Ainult vahed / Suletud tellimused |
| `period` / `hours` / `labour` / `machine` / `overhead` / `normalCapacityHours` / `actualFixedOverhead` / `volumeVariance` / `settlement` / `ruleCode` | Month / Hours / Labour / Machine / Overhead / Normal capacity (h) / Actual fixed overhead / Volume variance / Settlement / Overhead rule | Kuu / Tunnid / Tööjõud / Masinatöö / Üldkulu / Normaalvõimsus (h) / Tegelikud püsiüldkulud / Mahuhälve / Arveldus / Üldkulu reegel |
| `documentNo` / `lot` / `serial` / `direct` / `shared` / unit cost `attributed` / `standard` / `variance` / `recognised` / `onHand` / `shipmentNo` / `customerName` | Posting no. / Lot / Serial number / Direct cost / Shared cost / Actual cost / Standard / Variance / Recognised / On hand / Shipment / Customer | Kande nr / Partii / Seerianumber / Otsekulu / Jagatud kulu / Tegelik omahind / Standard / Hälve / Kajastatud / Laos / Lähetus / Klient |
| `componentLineNo` / `creationSequence` | Component line / Creation sequence (the shipped label, unchanged) | Komponendi rida / Loomise järjekord |
| `lotAttributes` / `lengthIsQuantity` / `methodChangedOn` | Lot attributes / Quantity is length / Costing method changed on | Partii tunnused / Kogus on pikkus / Kulumeetod muudetud |
| `expiry` / `onHand` (lot) / `locations` | Expiry / On hand / Locations | Aegumine / Laos / Laod |
| Query preview, empty (`{field}`) | Fill in {field} to see this. | Selle nägemiseks täida {field}. |
| Help (`[Hint]`) of `quantity` on `production.change-order` | Leave empty to keep the quantity; a new quantity rescales the lines. | Jäta tühjaks, et kogus jääks samaks; uus kogus skaleerib read. |
| Help (`[Hint]`) of `components` and `operations` on `production.change-order` | Leave empty to keep the lines; fill in to replace them. | Jäta tühjaks, et read jääksid alles; täida, et need asendada. |

**Error and warning texts that change** (catalogue changes: the `[Text]` en/et of the shipped codes become these, with
their args; each handler or read already passes, or now passes, exactly the args listed):

| Code | Args | en | et |
| --- | --- | --- | --- |
| `reservation.short` (warning) | `line`, `item`, `shortage` (passed as shipped) | Line {line} is short of {shortage} {item}. | Real {line} on puudu {shortage} kaupa {item}. |
| `production.over-output` | `planned`, `output`, `requested`, `allowed` (passed as shipped) | {requested} more is above the {allowed} allowed: {planned} planned, {output} output so far. | Veel {requested} on üle lubatud {allowed}: plaanitud {planned}, toodetud seni {output}. |
| `production.backdated` | `lastDate` (passed as shipped) | The order already has a posting on {lastDate}; post on or after that date. | Tellimusel on juba kanne kuupäevaga {lastDate}; konteeri sellest kuupäevast alates. |
| `production.variance-previous-unsettled` | `order`, `period` (passed as shipped) | Settle the variances of {order} for {period} first. | Arvelda tellimuse {order} hälbed kõigepealt perioodiks {period}. |
| `production.wip-reconciliation-too-large` | `account` (passed as shipped) | WIP account {account} has more entries than the reconciliation reads. | Lõpetamata toodangu kontol {account} on rohkem kandeid, kui võrdlus loeb. |
| `stock.reserved` (Estonian only) | as shipped | as shipped | … ülejäänu on reserveeritud. (*broneeritud* → *reserveeritud*) |

The next steps (`[NextStep]`) stay as shipped. A text whose args are missing at run time shows the code's text without
the placeholders filled, as every text does.

**Command labels** (completing `manufacturing.md` *Labels*):

| Command | en | et |
| --- | --- | --- |
| `production.change-order` | Change production order | Muuda tootmistellimust |
| `production.cancel-order` | Cancel production order | Tühista tootmistellimus |
| `production.release-reservation`, `production.reserve`, `production.settle-variances`, `production.settle-fixed-overhead`, `production.adjust-cost` | as *Labels* | as *Labels* |
| `item.reverse-costing-method-change` | Reverse costing method change | Tühista kulumeetodi muutus |

**Command member labels:**

| Member | en | et |
| --- | --- | --- |
| `orderNo` | Production order | Tootmistellimus |
| `documentNo` (`production.reverse-posting`) | Production posting | Tootmiskanne |
| `itemNo`, `forUnit.itemNo` / `locationCode` / `bin` | Item / Location / Bin | Kaup / Ladu / Riiul |
| `startDate`, `dueDate`, `quantity`, `postingDate` | as the columns above | as the columns above |
| `sharing` / `bomAlternative` / `dimensions` | Cost sharing / BOM alternative / Dimensions | Kulu jagamine / Koosluse alternatiiv / Dimensioonid |
| `components` / `operations` / `lines` | Components / Operations / Lines | Komponendid / Operatsioonid / Read |
| `lineNo`, `expectedQuantity`, `operationNo`, `workCenterCode`, `expectedHours`, `crewSize`, `subcontractPrice` | as the record's | as the record's |
| `componentLineNo` / `outputLineNo` | Component line / Output line | Komponendi rida / Toodangu rida |
| `lot` / `serials` / `lotExpiry` / `lotAttributes` | Lot / Serial numbers / Lot expiry / Lot dimensions | Partii / Seerianumbrid / Partii aegumine / Partii mõõtmed |
| `forUnit`, `forUnit.lot`, `forUnit.serial` | For unit, Lot, Serial number | Ühikule, Partii, Seerianumber |
| `hours` / `labourHours` / time `quantity` | Hours / Labour hours / Units through | Tunnid / Töötunnid / Läbitud kogus |
| `progress` | Progress (0–1) | Valmidusaste (0–1) |
| `fromVersion` / `toVersion` / `sources` | From row / To row / Notice run | Alates reast / Kuni reani / Teadete vahemik |
| `period` / `ruleCode` / `actualFixedOverhead` | Period (first day) / Overhead rule / Actual fixed overhead | Periood (esimene päev) / Üldkulu reegel / Tegelikud püsiüldkulud |
| `to` / `openingValue` / `restatementAccount` | New costing method / Opening value / Restatement account | Uus kulumeetod / Algväärtus / Ümberarvestuse konto |
| `attributes` | Dimensions | Mõõtmed |

**Option labels** (`[Option]`, value: en / et):

| Column | Options |
| --- | --- |
| Order `status` | `draft` Draft / Mustand · `released` Released / Vabastatud · `closed` Closed / Suletud · `cancelled` Cancelled / Tühistatud |
| `sharing` | `planned` Planned share / Plaanitud osa · `equivalent-units` Equivalent units / Ekvivalentühikud |
| Posting `kind` | `consumption` Consumption / Materjalikulu · `time` Time / Tööaeg · `output` Output / Toodang |
| Posting `status` | `posted` Posted / Konteeritud · `reversed` Reversed / Tühistatud |
| Output `role` | `main` Main product / Põhitoode · `co-product` Co-product / Ühistoode · `by-product` By-product / Kõrvalsaadus · `returned` Returned component / Tagastatav komponent |
| `element` | `material` Material / Materjal · `material-overhead` Material overhead / Materjali üldkulu · `labour` Labour / Tööjõud · `machine` Machine / Masinatöö · `manufacturing-overhead` Manufacturing overhead / Tootmise üldkulu · `subcontracting` Subcontracting / Allhange |
| Variance `type` | `material-usage` Material usage / Materjali kasutuse hälve · `material-cost` Material cost / Materjali hinna hälve · `labour-rate` Labour rate / Tööjõu määra hälve · `labour-efficiency` Labour efficiency / Tööjõu efektiivsuse hälve · `machine-rate` Machine rate / Masinatöö määra hälve · `machine-efficiency` Machine efficiency / Masinatöö efektiivsuse hälve · `overhead` Overhead / Üldkulude hälve · `subcontracting` Subcontracting / Allhanke hälve |
| `settlement` | `not-settled` Not settled / Arveldamata · `settled` Settled / Arveldatud · `stale` Stale / Aegunud · `actual-changed` Actual changed / Tegelik muutunud |
| `to` (costing method) | as operations-web `costingMethod` |
| `openingValue` | `carrying` Carrying amount / Bilansiline väärtus · `fifo` FIFO value / FIFO väärtus |
| `lotAttributes` | `width` Width / Laius · `thickness` Thickness / Paksus · `length` Length / Pikkus · `weight` Weight / Kaal |

## Not covered

- **M3+ screens**:
  - co-product allocation and the by-product warning;
  - `cost.cycles` / `cost.cycle` and cycle settlement;
  - subcontract lines and `production.subcontract-proposals`;
  - `lot.trace`;
  - cutting patterns and remnants (M3);
  - `inventory.set-late-cost-rule`.
- The planning board and MRP (separate issues). There is no capacity or scheduling view.
- `production.variances` as a list (the record shows variances by type; decision 20) and `cogs.adjustments` as a page
  (it belongs with the income statement and reporting).
- The close workbench warning `production.wip-mismatch` (a defined code nothing raises; the close workbench page is
  its own issue). The reconciliation list shows the same differences.
- Sorting by other columns than the default order (operations-web decision 6).
- Designed layouts for production forms: they stay generated.
- A *New* menu with several commands on one list.
- Lots as a sidebar entry: `stock.lots` needs an item or location, so it is reached from those records.
- **Restoring reservations on a reversal.** M2 behaviour stands: reversing a consumption does not reserve the material
  again (PW42); the person runs *Reserve material*. Restoring them automatically is a possible later rule, which would
  be a business behaviour change and needs its own spec.

## Decisions (spec author)

For the orchestrator to rule on; each is the recommendation.

1. **Who sees the entries.** Production orders, postings, WIP and absorption are not hidden by scope: they are
   documents and accounting reads, as stock documents are (operations-web decision 2). The accountant now sees a
   *Manufacturing* heading (OW4 changes) and is offered no action. The WIP reconciliation is hidden behind
   `cost.adjust`, the scope of those who adjust cost.
2. **Places.** `navOrder` 10, 20 and 30 as reserved; the reconciliation at 32 and absorption at 35, before the M1
   setup lists.
3. **List orders.**
   - Production orders: newest first by number (MO is drawn at creation), as the other document lists.
   - Postings: posting date then number, newest first, so a date range is a key range.
   - WIP: order number descending.
4. **Order list ranges and columns.** `from` / `to` become `[RangeFilter] startDate` (as operations-web decision 5),
   a filtering scan over the number key. Description is read at read time with a per-read cache.
5. **WIP lists open orders unless `closed=true`.** As `open-item.list` (L35). A closed order caught up has WIP 0, so
   the default page shows what is in progress. Its figures stay the shipped ledger figures. The record shows the
   element view beside them with the WIP identity.
6. **Reconciliation as a list.** It pages by order over the WIP index and reads the ledger once per request, bounded by
   the shipped `production.wip-reconciliation-too-large`. A balance by production reference in the kernel would make
   it O(page); it is not in this change.
7. **Absorption per month.** One row per month and work center or fixed rule, with a period range (default the last 12
   months, at most 120). It is a report bounded by master data × months, outside the O(page) property. Fixed rows open
   the overhead rule, and a `settlement` column replaces the list of warnings.
8. **Unit costs need the order.** `orderNo` is required (O(one order)); it is a related list only. Rows open the output
   posting; the customer is shown by name.
9. **Reservations read.** `stock.reservations` is registered by Manufacturing over Inventory's reservation rows, so
   Inventory never names a production entity (MF196).
10. **Lots.** `stock.lots` gains a location partition so a location lists its lots. The new `stock-lot` record (id
    `{itemNo}:{lot}`) carries *Correct dimensions* and shows the attribute history.
11. **Actions and their conditions.**
    - Two actions on one command: *Change* keeps the lines (rescaled) and *Change lines* replaces them.
    - *Update cost* prefills the worker's own next batch.
    - *Settle variances* prefills the earliest unsettled period.
    - Each action has a hidden flag or a status condition; the PW23 property keeps them honest.
12. **Line prefills.** Consumption: the open quantity per planned line and the reservation's single lot. Time: the
    remaining expected hours of internal operations. Output: the remaining planned quantity. Lots and serials of
    outputs are always typed (BC and SAP default the same way).
13. **Fixed overhead settlement on the overhead rule.** The person types F_actual, reading it from the form's preview
    of `production.fixed-overhead-actual`. The form never fills a command field from a read (the handler takes F_actual
    as given, decision 56 of manufacturing).
14. **Six UI mechanisms** rather than designed screens: scalar lists, object fields, empty lines left out where the
    contract says "keep when empty", record warnings, query preview, line-number pickers.
    - Each is generic and fixes what the web could not send at all: serials and units, also for serial stock receipts.
    - Record warnings also show on stock documents and posting setups, which carried them hidden.
15. **Labels and pickers on the M2 commands.** Added as attributes, so MF190 and MF194 hold. No member or behaviour
    changes.
16. **Lookups.**
    - Picker lookups have no filters (FP7). `production-order` lists every order with its status in the detail; the
      handler refuses a wrong status.
    - The line and lot lookups for forms take `orderNo`.
17. **"Main product" role.** On a single-output order the line is shown as *Main product*; the stored role of a
    standard BOM's single output is `co-product`, which would mislead. On orders with several outputs (M3) each line
    shows its BOM role.
18. **Costing method change.** Offered on average items only, the one direction supported. *Reverse* is offered while a
    change exists; a movement since is the server's refusal, not a read of every stream.
19. **Lot and serial cells in posting grids are typed.** Only reservations pick lots (`production-component-lot`). A
    lot picker in a line would need line-cell lookup filters, which views cannot express.
20. **No `production.variances` list.** The order record's *Variances by type* covers the screens. The query stays
    unshipped on #151 for REST and MCP.
21. **Estonian terms.** As listed:
    - *lõpetamata toodang* (WIP), *hälve* (variance), *omahind* (unit cost), *kapitaliseerimine* (absorption, as the
      absorption account);
    - *ühistoode* (co-product, as the Estonian text of IAS 2.14), *kõrvalsaadus* (by-product), *hankija* (vendor);
    - *Ebatavalised tootmiskaod* (abnormal loss, the pack's account 4070 name);
    - *reserveering* / *reserveerima* for reservations everywhere, labels and error texts (the shipped *broneer…*
      labels are amended, **Amends**);
    - *Tühistatud kuupäeval* for `reversedOn`; *Tühista* for every reversal, `item.reverse-costing-method-change`
      included;
    - *Vabastatud* for a released order, matching *Vabasta tootmistellimus*.

## Decisions (orchestrator)

Rulings of 4 Dec 2026 on the code-reviewer's review of PR #519. Nothing was blocking; every major and minor is
accepted, and the spec above is revised to match. Logged on #194.

**Majors.**
- **M1, *Change* without a prefilled quantity.** *Change* prefills the dates only. `[Hint]` on the contract says an
  empty quantity keeps it and a new one rescales the lines. PW30a adds *Change lines*, then *Change* of the due date
  only: the edited lines stay.
- **M2, PW23 made honest.** The property completes the generated commands with valid values and a reason, includes
  `production.order-not-draft`, and asserts that the handler's status check was reached. The posting record gets the
  hidden `orderOpen`, and *Reverse* is offered only while it is true, so PW23 covers both records and PW45 holds.
- **M3, reversal and reservations.** M2 behaviour stands: a reversal does not restore reservations. PW42 now expects
  reserved 0, the shortages and three `reservation.short` notices. Restoring them is listed under "Not covered" as a
  possible later rule.
- **M4, texts.** The four texts PW28, PW32, PW81 and PW56 quote become catalogue changes, with their args, in the
  table "Error and warning texts that change". `reservation.short`'s text is there too.
- **M5, the array item contract.** UI metadata gives every scalar array field `items: { kind, options }`. It is listed
  under "Contract changes", asserted by PW125, and `web/src/api/generated` is regenerated.
- **M6, scope of mechanisms 1 to 3.**
  - Mechanisms 1 and 2 stay, with every form they newly affect listed.
  - Date arrays get a date list; uuid arrays get the lookup's multi-picker where a lookup exists and are hidden
    otherwise. `custom` is excluded.
  - Mechanism 3 is opt-in per member through `[KeepWhenEmpty]`, set on `production.change-order` only, so
    `project.update` keeps clearing its lists (PW113).
  - The adapt and serialize tests are in "Tests that change".
- **M7, cancelled orders on the WIP list.** The WIP list index entry reads the order's status too, so a cancelled
  order is out of the default list and in `closed=true` (PW50a).
- **M8, variances by type.** `amount` and `unsettledVariance` follow `ProductionVariances.Settle`'s cumulative rule,
  including the branch for a closed order with no output. The read calls the extracted function (`Cumulative`). PW82
  stands.
- **M9, merge order and M3.**
  - M3 (#516) merges first; this change fixes the M3 tests that read `Inputs`, `OutputsGenealogy` and `Warnings`.
  - `inputs` and `produced` keep exactly the same rows.
  - *Main product* only on single-output orders; the BOM role otherwise.
  - On co-product orders (quantity 0, erratum E24) `quantity` and `outputQuantity` are null.
  - M3 labels its own new members.
- **M10, record warnings.** Reuses #518's `[Warnings]` read-member hint and one shared renderer; `WarningsField` is
  dropped. Whichever of #324 and #517 is built first builds the renderer. `order-posting-setup` is added to the records
  that show warnings.

**Minors 1–24**, as the reviewer suggested. The main ones:
- **Absorption.** `ruleCode` reads the same range: by default the last 12 months, at most 120.
- **Reconciliation.**
  - Its bound names the explain reads: at most `MaxLedgerPages` pages of `ExplainRequest.MaxEntriesLimit` entries per
    WIP account.
  - `MaxLedgerPages` is an injectable option (PW56).
- **Givens.**
  - PW52's given has an existing cost stream.
  - G-LIST and every other given are built with commands.
- **Prefills and forms.**
  - *Report progress* prefills `Progress ?? 1`.
  - `validateView` reuses `view.unknown-filter` and `view.unknown-field` and adds only `view.unknown-query`; a
    non-integer line option is `view.invalid-shape`.
  - Help texts are `[Hint]` on the contract, never in a view.
- **Tests that change.** The missing entries are added: M3, variances, WIP index, reconciliation, Estonian labels,
  fixed overhead actual, item record, generated contracts, form renderer and navigation.
- **Invariants.** A new invariant: Σ `costByElement.attributed` = Σ the unit costs' actual cost.
- **Order record.**
  - The header's `attributed` is labelled *Cleared from WIP* / *Lõpetamata toodangust maha kantud*.
  - *Update cost* also needs the order not to be cancelled (`canUpdateCost`).
  - The hidden flags are computed by calling the handlers' own status predicates.
- **Scenarios.**
  - PW94 names its real reason: Bookkeeping lacks `lot.correct-attributes`.
  - PW92 shows the form title and the en/et object-field labels.
  - PW112 uses a valid `forUnit` (item and serial).
  - A required object with every member empty is sent as `{}`.
  - PW61 settles November with MF242's own command.
  - PW64 runs with no fixed overhead worker, so its states stay visible.
  - PW24 names the simulation's events panel.
- **Lookups.**
  - The line-number picker resolves a prefilled value by exact id, never by `q` (PW116).
  - The component-lot lookup states its bound: two reads and at most `ScanBudget` index rows.

**Estonian terms** (decision 21 revised):
- co-product *ühistoode* (IAS 2.14, Estonian text); by-product *kõrvalsaadus*;
- abnormal loss *Ebatavalised tootmiskaod*, as in the pack;
- `reversedOn` *Tühistatud kuupäeval*;
- `creationSequence` keeps the shipped *Creation sequence* / *Loomise järjekord*;
- reservations *reserveering* everywhere, UI and errors: the shipped *broneer…* labels and texts are amended;
- `item.reverse-costing-method-change` keeps *Reverse* / *Tühista* (*Reverse costing method change*).

## Errata

Readings the test author (#517) chose where the scenarios left room. The implementation follows them unless a ruling
says otherwise.

- **PW-E1. G-K before G-MO1.** Where a scenario combines G-K and G-MO1 (PW46, PW50–PW55, PW123), G-K's postings run
  first: SCREW's stock movements must be in date order (`stock.backdated`). The production posting numbers are read
  from the results; G-K's are the spec's MP-4 … MP-6 and G-MO1's the spec's MP-1 … MP-3. PW46 uses KIT quantity 1, so
  that SCREW is not fully reserved.
- **PW-E2. TABLE-P's description.** The test kit's TABLE-P is "Table, painted", not "Painted table". The lists assert
  the kit's text.
- **PW-E3. PW22's actions.** "The four postings" of a released order with no postings are consumption, time and output.
  *Report progress* follows `canReportProgress`: it is offered only on `equivalent-units` orders. A release reserves
  (PW24), so a released order that holds reservations also offers *Release reservation*. PW22's "released without
  postings" order has its reservations released before its actions are read.
- **PW-E4. PW30a's command.** *Change* prefills `startDate` and `dueDate`. The command therefore holds `orderNo`,
  `postingDate`, `startDate` and `dueDate`; "only" means the person's own edit. Version 3 is as PW30a says.
- **PW-E5. Reverse on a production posting.** "Status posted and the order open" is expressed with the existing action
  conditions: the action is offered when `orderOpen` = "true", unless `reversedOn` has a value.
- **PW-E6. WIDGET.** The test kit has no WIDGET. KIT, the kit's FIFO item, stands in for it in PW100.
- **PW-E7. Web shapes the tests declare.**
  - Mechanism 1: a text array without a reference is `type: 'text-list'`, and a date array is `'date-list'`. An enum
    array is `type: 'enum'` with `multiple: true` (check boxes). A uuid or text array with a reference stays the
    multi-picker (`reference` plus `multiple`). A uuid array without a reference is not in `fields`.
  - Mechanism 2: an object member is a field named `{object}.{member}` (a cell `{object}.{member}` in a line). Its label
    is "{object label}: {member label}" per language. In a line it is tertiary unless the object is required. The form
    payload uses those keys, and the serializer builds the object from them.
  - Mechanism 3: `FieldMeta.keepWhenEmpty`.
  - Mechanism 4: the record's `warnings` field is `type: 'lines'` with `hints: { hidden: true, warnings: true }` and no
    `fields`. The next-step button follows `CommandInfoContext.isAvailable`, as `ErrorDisplay` does (E26).
  - A form view's `fieldHints` for a line cell are keyed `lines[].{cell}` (for example `lines[].componentLineNo`).
  - A command enum field's `options` become `{ value, label }` objects when the members carry `[Option]` labels.
  - PW116 (ruling): a lookup answer with a non-integer id for an integer field is a runtime web problem. It is logged
    through the existing view-problem reporting (the console and the dev problems list, as other `view.*` runtime
    problems), and the picker offers no options for that row. Not tested.
- **PW-E8. PW56's fault.** The fault injection is a test module that posts a WIP line with or without an order
  reference (`ProductionWebPending.ManufacturingWith`). `MaxLedgerPages` is set through `ProductionReadOptions`.
- **PW-E9. PW3's shop-floor person.** The dev seed has no shop-floor user. The host test reads every production list
  with a token of scope `openid` only. Hiding *WIP reconciliation* is proven on the web's navigation function with the
  shipped scopes.
- **PW-E10. PW121's size.** The module tests page through the lists at test size: 60 orders and 150 lots, limits that
  force several pages. 20,000 rows are not created in a unit test.
- **PW-E11. PW122 on both kernels.** The property runs on the in-memory kernel and its replay. One fixed history runs on
  PostgreSQL (Testcontainers) against the in-memory kernel, for the indexes the workers do not write.
- **PW-E12. PW136's world.** The test runs on the EE pack's own manufacturing setup (ruling): 1520 WIP, every variance
  type on 4050, abnormal loss 4070, applied labour, machine and the overhead rules' absorption on 4400, the GOODS and
  PRODUCTS setups and the series MO and MP. It creates no accounts. The 4051–4059 and 4410–4440 numbers are the module
  tests' givens only. G-STOCK's purchase receipts are stock receipts at the same unit costs, because the WIP and
  variance figures depend only on the costs. The dates are entered in the forms. If the variance worker has already
  settled November when *Work in progress* is read (the real clock is past November), the test skips *Settle variances*
  and expects 0.00. The trial balance expands by account and keeps an account row when any cell is non-zero. 1520
  moved in November, so its row is there with closing balance 0.00, and 4050 closes at 86.63.
- **PW-E13. PW86's lot availability (ruling).** A reservation without a lot is item-level and reduces no lot's available
  quantity in the lot picker. The picker shows on hand per lot less that lot's own reservations, plus the line's own
  reservation (PW86's "available 39 plus the line's own 21"). The reservation command checks item-level shortage
  itself. Another order's reservation of the lot reduces it: after MO-81 reserves K-1 21, MO-80's picker shows K-1 at
  39.
- **PW-E14. PW22's closed order (ruling).** The close settles the variances at once (PW82), so a closed order has none
  unsettled and offers *Reopen* only. *Settle variances* is offered on a released order with unsettled variances
  (PW21). The given "closed with variances unsettled" is reachable only with the production worker stopped, and then
  the order also offers *Update cost*.
- **PW-E15. PW85's *Production orders* on the item.** The related list is `production.order-list` by `itemNo`, the item
  the orders make. MO-80 is therefore listed under its output item, not under COIL-2000, its component. The list's
  column is `orderNo`.
- **PW-E16. PW23's random coverage.** The random histories must reach only the actions that every sample reaches:
  *Change*, *Change lines*, *Release* and *Cancel order*. The scripted history covers every action whatever the seed.
- **PW-E17. PW121's stock.** The givens' 100 BOARD cover 25 orders at 4 each. The test receives 200 more, so all 60
  orders reserve their three components.
- **PW-E18. PW122 on PostgreSQL.** The fixed history reverses MO-2's output (MP-5), not MP-4. MP-4 made lot PG-T1, which
  the lists are expected to show.
- **PW-E19. `create` of a grid view.** It is `{ view }`, as in every shipped grid (OW7). The form view it names runs
  `production.create-order`. "`create: false`" means absent or false.
- **PW-E20. Queries and MCP (ruling).** Queries are not MCP tools in this system, and this increment adds no MCP tool.
  PW125's "The MCP read tools list the new queries" becomes: the new queries are in the UI metadata, and REST serves them
  through OpenAPI's one generic `/queries/{name}` path. `ProductionWebRestTests` reads each query.
- **PW-E21. Live simulation.** Forms have no *Simulate* button. Leaving a field simulates, so the web tests leave a field
  (`user.tab()`).
- **PW-E22. Submit buttons.** A form's submit button carries the command's label, not the action's: *Create production
  order*, *Release production order*, *Settle production variances*, *Reverse production posting*. The e2e tests click
  the record action by its label, then submit by the command's label.
- **PW-E23. Accessible names the e2e tests use.**
  - The simulation panel is a `complementary` landmark.
  - An item or location option starts with its name (*Table*, *Machine*, *Plant*), as the lookup labels do.
  - Line-cell labels are matched case-insensitively ("Lot, Line 1").
  - *Variances by type* is a `table`, and the trial balance's account cell is a `rowheader`.
  - The Estonian home heading is *Töölaud*.
- **PW-E24. PW134's form.** The query preview panel is the region *Muutuse mõju*. It is there before the posting date is
  set, without the GLUE/PLANT row. `item.change-costing-method` requires a reason, so the test fills *Põhjus*.
- **PW-E25. PW136's company.** `company.create` is followed by `countrypack.apply` (`packCode` EE), which brings the
  manufacturing setup of PW-E12. *Settle variances* keeps its prefilled period (`variancesUnsettledFrom`, PW79).
- **PW-E26. A standard order closed without output (review M1).** After MF105's close (PW82), `production.wip?closed=true`
  shows the order with WIP 0.00, and `production.wip-reconciliation` shows ledger WIP 0.00 with difference 0.00, as
  the record does. The PW53 property's histories include such orders (create, release, consume, time, close), and
  every step checks that no reconciliation row has a difference.
- **PW-E27. PW57 with standard orders.** The read bound 4 × (n + 1) + 20 states per page also holds for standard
  orders with output, whose variances are posted and settled. This applies to open and closed WIP pages and to the
  reconciliation.
- **PW-E28. The suggestion of `reservation.short` on the record.** The warning on the order record's `warnings` member
  suggests `production.reserve` (`ReserveProductionMaterial`). PW114's web button depends on it.
- **PW-E29. Line pickers and check boxes (review).**
  - A line picker offers only the options whose id is a whole number. Each other option is reported as
    `view.invalid-shape` at the field's hint, through the console like other view problems.
  - A prefilled line number resolves even when its option is past the lookup's default 20 options. The web asks for
    more, up to the lookup's maximum of 100.
  - An enum list is a `group` named by the field's label, with one check box per option, each named by its option
    label.
  - Record actions that share a command, such as *Change* and *Change lines*, render with distinct React keys.
- **PW-E30. PW56 per order (#515, manufacturing.md E89 and E90).** The reconciliation no longer reads the whole WIP
  account, so its cap is per order: PW56's given is G-K's order with 2 × 1,000 + 1 WIP entries carrying its production
  reference and `MaxLedgerPages` 2; the read is refused 400 `production.wip-reconciliation-too-large` with args `order`
  (the order) and `account` 1520, texts naming the order (manufacturing.md E90) and a next step; with the default (1000)
  the same history reads and the order's difference is 2,001.00. A history of unreferenced WIP entries alone (no orders,
  3 × 1,000 + 1 entries, `MaxLedgerPages` 2) is not refused, lists no rows, and a page reads within the bound of E89.
  The error table's row for `production.wip-reconciliation-too-large` gains the arg `order` and these texts.
- **PW-E31. WIP reconciliation summary for unreferenced WIP lines (#538).** `production.wip-reconciliation` attaches a
  `WipReconciliationSummary` to its `QueryPage` (REST header `X-Query-Summary` as ASCII-escaped JSON; MCP `summary`
  alongside `items`): `accountBalance` (from the kernel's O(1) `account_cost_object_balance` projection, not a journal
  scan), `referencedLedgerWip` (Σ of primary-ledger lines on the WIP accounts carrying a cost object),
  `unreferencedDifference` (`accountBalance - referencedLedgerWip`), per-account `accounts` with
  `explainUnreferenced` (`BalanceTarget(Account, WithoutCostObject: true)`), and `warnings` carrying
  `production.wip-unreferenced-balance` (args `account`, `balance`, next step to explain the account filtered to lines
  without a cost object) whenever an account's unreferenced difference is non-zero. The web grid displays the summary
  and opens the explain panel directly on `{ kind: 'balance', account, withoutCostObject: true }`.
- **PW-E32. Language-neutral lookup details and mock view drift check (#535).** Lookup details on `production-order`
  (`{item} · {qty} · {location}`), `production-posting` (`{order} · {date}`), `overhead-rule` (`{rate} / h`, `{rate} %`,
  `{rate}`), `production-component-line` (`{open} · {location}`), `production-operation` (`{expected} h`), and
  `production-output-line` (`{output} / {planned}`) contain no English prose so they read cleanly in Estonian as well.
  `web/mock/productionViews.json` is generated from the server's registered views and drift-checked by
  `ProductionWebContractTests`. `stock-lot`, `production-order`, and `production-posting` record reads try the raw route
  id before unescaping so literal `%` in ids is not double-unescaped. `FormRenderer` clears its `ExactLookup` cache on
  simulate/commit and `ExactLookup` falls back to exact-id search when an order has more than 100 lines.
