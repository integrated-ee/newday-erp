# Filter pickers — customer, vendor, party, project, contact and currency in the list filter bar

**Goal.** #364 (`docs/specs/list-usability-2.md`) gave every grid view a filter bar for option, yes/no and date
filters, and kept the filters that pick a record (`partyId`, `customerId`, `vendorId`, `projectCode`, `contactId`,
`currency`) as REST and MCP parameters only (its open question 1). In the web a person still cannot filter open items by
customer, invoices by vendor or time by project. This change makes such a filter a **picker in the filter bar**: a
typeahead over the lookup the field already uses, whose chosen record filters the list, keeps its id (never its name) in
the address and shows the record's name again after a reload. Open items also get a **receivables / payables** filter.

**Status.** Draft by the test author, 3 Dec 2026; the open questions below carry the test author's choices (the
orchestrator decides and logs them on #194). Builds on `docs/specs/list-usability-2.md` (#364, ids LV),
`docs/specs/slice-4/list-usability.md` (#245, ids LU), `docs/specs/paged-read-models.md` (#271, L24 word-start lookups)
and `docs/specs/ui-polish.md` (#292, lookups with filters). Amends LV1 (open items declare `partyKind`), LV50 and LV51
(views show their reference filters), LV57 and LU61 (an equality filter with a lookup is valid in a view), and
list-usability-2 "Not in this change" and its open questions 1 and 10.

**Issues.** #367.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** read or action · **Then** rows, what the
person sees, or a typed error (`code`, `field`). Company EE with the Estonian pack. Labels are given en / et; every new
label exists in both. "Reads O(page)" / "O(limit)" is the bound of paged-read-models: a page of *n* rows or options takes
at most 4 × (*n* + 1) + 20 states (`CountingStateStore`). Ids start at FP1.

## 1. Reference filters in the contract

A list query declares a filter that picks a record on its row type (design rule 5: one definition; REST, MCP, OpenAPI
and the UI metadata are generated from it):

- `[Filter(Lookup = "customer")]` on a member: an equality filter (`?customerId=`) whose value is the **id of an option
  of the lookup** `customer` (`GET /lookup/customer`). The member stays a filter exactly as before (same name, same
  values, same partitions); `Lookup` only says where its values come from.
- `QueryDefinition.FilterLookups` maps each such filter to its lookup entity. The UI metadata of every query carries
  `filterLookups`: an object filter name → lookup entity, `{}` when the query has none.
- The filter column's label (en and et) names the record, not its id (*Customer* / *Klient*, never *Customer id*): it is
  the picker's label in the bar.

**The reference filters of the shipped lists**

| Query | Filter | Lookup | Label en / et |
| --- | --- | --- | --- |
| `open-item.list` | `partyId` | `party` (new, section 2) | Party / Osapool |
| `open-item.list` | `currency` | `currency` | Currency / Valuuta |
| `sales.invoice-list` | `customerId` | `customer` | Customer / Klient |
| `sales.credit-memo-list` | `customerId` | `customer` | Customer / Klient |
| `sales.quote-list` | `customerId` | `customer` | Customer / Klient |
| `contract.list` | `customerId` | `customer` | Customer / Klient |
| `purchase.invoice-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `purchase.credit-memo-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `crm.opportunity-list` | `contactId` | `contact` | Contact / Kontakt |
| `project-entry.list` | `projectCode` | `project` | Project / Projekt |
| `stock.document-list` | `locationCode` | `location` | Location / Ladu |
| `stock.document-list` | `itemNo` | `item` | Item / Kaup |
| `stock.on-hand` | `itemNo` | `item` | Item / Kaup |
| `stock.on-hand` | `locationCode` | `location` | Location / Ladu |
| `stock.position` | `itemNo` | `item` | Item / Kaup |
| `stock.position` | `locationCode` | `location` | Location / Ladu |
| `stock.ledger` | `itemNo` | `item` | Item / Kaup |
| `stock.ledger` | `locationCode` | `location` | Location / Ladu |
| `standard-cost.list` | `activeVersion` | `cost-version` | Cost version / Kuluversioon |
| `sales.order-list` | `customerId` | `customer` | Customer / Klient |
| `sales.order-list` | `itemNo` | `item` | Item / Kaup |
| `sales.shipment-list` | `orderNo` | `sales-order` | Sales order / Müügitellimus |
| `sales.shipment-list` | `customerId` | `customer` | Customer / Klient |
| `sales.return-list` | `customerId` | `customer` | Customer / Klient |
| `purchase.order-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `purchase.order-list` | `itemNo` | `item` | Item / Kaup |
| `purchase.receipt-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `purchase.receipt-list` | `orderNo` | `purchase-order` | Purchase order / Ostutellimus |
| `purchase.return-list` | `vendorId` | `vendor` | Vendor / Hankija |
| `bom.where-used` | `componentItemNo` | `item` | Component / Komponent |
| `production.order-list` | `itemNo` | `item` | Item / Kaup |
| `production.order-list` | `locationCode` | `location` | Location / Ladu |
| `production.posting-list` | `orderNo` | `production-order` | Production order / Tootmistellimus |
| `production.posting-list` | `itemNo` | `item` | Item / Kaup |
| `production.absorption` | `workCenterCode` | `work-center` | Work center / Töökeskus |
| `production.absorption` | `ruleCode` | `overhead-rule` | Overhead rule / Üldkulu reegel |
| `stock.reservations` | `itemNo` | `item` | Item / Kaup |
| `stock.reservations` | `locationCode` | `location` | Location / Ladu |

The rows from `stock.document-list` on were added by `operations-web.md` (#504); the rows from `production.order-list`
on by `production-web.md` (#517).

Every other filter (e.g. `invoiceNo`, `opportunityId`, `ownerId`, `stage`, `companyContactId`, `bankAccount`,
`businessGroup`) has no lookup in this change ("Not in this change").

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP1 | A toy row with `[Filter(Lookup = "toy-customer")] string CustomerId` and an option filter `[Filter] Status` | `QueryDefinition.For` | `Filters` has `customerId` and `status` as before; `FilterLookups` is exactly `{ customerId: toy-customer }` |
| FP2 | A toy row whose `Lookup` is blank, is not an entity name (`Toy Customer`), or sits on a member with `[Option]` values | `QueryDefinition.For` | `ArgumentException` naming the query and the member (a filter is a select or a picker, never both) |
| FP3 | The shipped modules | Read `GET /contracts` (UI metadata `queries`) | Every query has `filterLookups`; the lists of the table have exactly their rows; every other query `{}` |
| FP4 | The same | Read the columns of the table's filters | Each has the table's label in both languages |
| FP5 | The same | Read `lookups` | Every entity a query's `filterLookups` names is a lookup of the metadata (a picker never asks a lookup that does not exist); `party` is among them with no filters |
| FP6 | A module whose query names `[Filter(Lookup = "nothing")]` and no module registers a lookup `nothing` | Generate the contracts | `ContractGenerationException`; its problems name the query, the member and `nothing` |
| FP7 | A query whose `[Filter(Lookup = "scoped-item")]` names a lookup that declares filters (`partyId`, like `open-item`) | Generate the contracts | `ContractGenerationException` naming the query, the member and `scoped-item`: the bar's picker asks a lookup with the typed text only, never with filters, so a lookup meant to be scoped cannot back a filter picker (review of #367) |

## 2. The party lookup

Open items belong to a customer or a vendor (`partyId` is either id). The **`party` lookup** (payments module) offers the
company's customers and vendors together: exactly the options of the `customer` and the `vendor` lookups for the same
text (the same id, label and detail: `C-0001 · 10000001`, so the number tells a customer from a vendor), in label order
(upper-cased invariant, ordinal), then by id; at most `limit`. It matches as every lookup (L24): an id that starts with
the text, or a word of the label or detail that does. It keeps **no index of its own**: it reads the customer and vendor
lookups, so no new index holds a person's name and crypto-shredding (#51) has nothing new to cover. It takes no filters.
Its read bound is the sum of the two lookups' bounds, 2 × (4 × (*n* + 1) + 20) for *n* options (review of #367).

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP10 | Customers *Acme OÜ* (C) and *Beta AS* (D), vendor *Tarnija AS* (V) | `lookup/party` with `q` empty; `q=tarn`; `q=beta`; `q=` the first 8 characters of V's id; `q=` V's whole id; `q=arnija` | Acme OÜ, Beta AS, Tarnija AS; Tarnija AS; Beta AS; Tarnija AS; Tarnija AS; none (not a word start) |
| FP11 | The same | Each option of `lookup/party?q=` | Equal (id, label, detail) to C's and D's option of `lookup/customer` and V's of `lookup/vendor` |
| FP12 | A company that is both: customer *Puit OÜ* and vendor *Puit OÜ* | `lookup/party?q=puit` | Two options, the customer's and the vendor's id, each with its own detail |
| FP13 | 300 customers, one vendor *Tarnija AS*; and 150 customers *Alfa nnn OÜ* with 150 vendors *Aru nnn AS* | `lookup/party?q=tarn` limit 20; `q` empty limit 20; `q=a` and `q=aru` limit 20 on the second company | Tarnija AS; 20 different customers' options, shown in label then id order, though not necessarily the alphabetically first 20 (the customer lookup's index keeps only a name's first three characters, personal-data decision 3, so names sharing them tie; L24, ADR 0015 item 10); 20 Alfas (every Alfa sorts before every Aru), in label then id order; 20 Arus. Each reads at most both lookups' bounds, 2 × (4 × 21 + 20) states |
| FP14 | Random customers and vendors with repeating names | Any `q`, limit 100 | Exactly the union of the customer and vendor lookups' options for `q`, in label then id order, each once (property) |
| FP15 | REST on the real host | `GET /lookup/party?q=tarn`; `GET /lookup/party?kind=vendor` | Tarnija AS; 400 `query.unknown-filter`, field `kind` |
| FP16 | Customer *Aknad ja Uksed AS*, vendor *Tarnija AS*, currency USD, project WEB-1, contact *Põhja Puit OÜ* on the real host | `GET /lookup/{customer, vendor, party, currency, project, contact}?q=` the record's id | The options include exactly one whose id equals it, with the record's label (how the bar shows the name after a reload, section 4) |

## 3. Open items by receivables or payables

`OpenItemListRow` gains `partyKind` (right after `kind`): the kind of the item's party, `customer` or `vendor`, an
option filter labelled *Receivables / payables* / *Nõuded / võlad* with the options `customer`: *Receivables* /
*Nõuded* and `vendor`: *Payables* / *Võlad*. It is a partition of each open item index (open, closed, reversed), like
`kind`, so `partyKind` alone reads O(page). An item of another module's party kind lists with its code and cannot be
chosen (LV54's rule for kinds). The open items view does not show it as a column (its party and kind say it).

The examples are list-usability-2 section 2.1's (customers *Acme OÜ* C and *Acme AS* D, vendor *Tarnija AS* V; SI-1,
SI-2, PI-1, SI-3 in USD, PR-1 unapplied, SI-4 and PR-2 closed) and **PM-1**, a payment of 20.00 made to V on 13 Nov,
applied to nothing (due 13 Nov, +20.00).

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP20 | The examples | `open-item.list` `partyKind=customer`; `partyKind=vendor` | PR-1, SI-1, SI-2, SI-3; PM-1, PI-1 (due date, then number) |
| FP21 | The examples | `partyKind=customer&kind=payment`; `partyKind=vendor&kind=payment`; `partyKind=vendor&kind=sales-invoice` | PR-1; PM-1; none: payments of either side, which `kind` alone cannot tell apart |
| FP22 | The examples | `partyKind=customer&status=closed`; `partyKind=vendor&status=closed`; `partyKind=customer&currency=USD`; `partyKind=customer&partyId=C`; `partyKind=vendor&partyId=C` | PR-2, SI-4; none; SI-3; SI-1, SI-3; none |
| FP23 | REST | `?partyKind=Customer`; `?partyKind=supplier`; `?partyKind=` | 400 `query.invalid-filter`, field `partyKind` |
| FP24 | 1 500 open sales invoices and 3 purchase invoices (LV19's data) | `partyKind=vendor` limit 20; `partyKind=customer` limit 20 | PI-1, PI-2, PI-3; the first 20 of the sales invoices in due-date order; each reads O(page) (a partition, not a scan) |
| FP25 | Random invoices, credit memos, purchase invoices, payments received and made, applications, unapplications and reversals | Any combination of `partyKind` with `q`, `sort`, `kind`, `partyId`, `currency`, `status` and both date ranges, any limit, through every cursor | Exactly the rows of the list with the same `status` whose party is of that kind and that satisfy every other condition, in the requested order, each once; the replayed kernel reads the same (property, extends LV20) |
| FP26 | A private customer (a person) named *Customer*, *Partykind* or *Receivables* | Invoice them; record a payment received, unapplied | Accepted and listed under `partyKind=customer` with their name: the partition label `partyKind` is a declared filter and `customer` one of its options, so the kernel masks both (list-usability-2 section 4); the name is never part of a partition |

## 4. The filter bar

A grid view names a reference filter in `filters` like any other (`{ "field": "customerId" }`). The bar shows it as a
**picker**: a combobox labelled with the filter column's label, which searches the filter's lookup as the person types
(the shared lookup widget: the options' label and detail, *Show options*, ArrowDown / ArrowUp, Enter, Escape, a typed
name or code taken on Tab as in forms). The list's state stays in the address as LU59–LU60: `?customerId={id}`.
The picker sends the typed text to the lookup as typed (`q`) and does no matching of its own: it relies on the lookup's
L24 matching, which takes the text from any word start across words, so `aknad ja uksed as` finds *Aknad ja Uksed AS*.

**Which views show which pickers** is derived from the metadata, not a list kept by hand: LV50's rule now reads "a view
whose query has filters the screen can show (an equality filter on an option or yes/no column, an equality filter with
a lookup, or a range) names exactly those in `filters`, the equality filters in the query's order, then the ranges".
The shipped views therefore show (amends LV51):

| View | `filters` |
| --- | --- |
| `open-item.list` | kind, partyKind, partyId, currency, status, postingDate, dueDate |
| `sales.invoice-list` | customerId, status, postingDate |
| `sales.credit-memo-list` | customerId, postingDate |
| `purchase.invoice-list` | vendorId, status, postingDate |
| `purchase.credit-memo-list` | vendorId, postingDate |
| `sales.quote-list` | customerId, status, quoteDate, validUntil |
| `contract.list` | customerId, interval, startDate |
| `crm.opportunity-list` | contactId, status, expectedCloseDate |
| `project-entry.list` | projectCode, kind, billable, status, date |

Every other view keeps LV51's filters. Related lists on a record have no bar (LU64), so a customer's own invoices never
show a customer picker.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP30 | *Sales invoices* (`customerId` → `customer`) | Read the bar | A combobox *Customer* / *Klient* before *Status* (the view's order); empty |
| FP31 | The same | Type `akn` in *Customer* | The `customer` lookup is asked with `akn` (no filters); the options show label and detail; the list is not asked again while typing |
| FP32 | FP31 | Pick *Aknad ja Uksed AS* (id `cust-2`) | One list request with `customerId=cust-2`, from page 1 (no `after`); the address gets `customerId=cust-2` (replacing the entry, LU60); the box shows *Aknad ja Uksed AS* at once, without asking the lookup for it again |
| FP33 | `/views/sales.invoice-list?customerId=cust-2` (a link, a new tab, a reload, Back) | Open it | The first list request carries `customerId=cust-2` without waiting for the name; the picker asks the lookup once with the id as text and shows the label of the option whose id **equals** it (not merely starts with it: `cust-20` is not `cust-2`). When the parameters change (Back to `cust-1`) it shows that record's name; when they no longer hold the filter, an empty box. A record picked while the name is still asked wins: the late answer is dropped, and when the value returns to `cust-2` the picker asks again and shows its name |
| FP34 | An address whose id the lookup does not offer (deleted, another company's, mistyped) | Open it | The list is still asked with that id (the server answers, typically *No rows match the search or filters.*); the box shows the id itself, never an error; clearing it works as FP35 |
| FP35 | A chosen customer | Empty the box and leave it (Tab); or *Clear filters* / *Tühjenda filtrid* | The request and the address drop `customerId`; with *Clear filters* every other filter and the search go too and the sort stays (LU55); the box is empty |
| FP36 | A chosen customer | Pick *Credited* in *Status*; type 1.11.2026 in *Posting date* › *From*; sort by *Customer* | Each request carries `customerId` with the others (`customerId=cust-2&status=credited&postingDateFrom=2026-11-01`, then with `sort=customerName`); the address holds them all; changing one never drops another |
| FP37 | The picker | Keyboard only: Tab to *Customer*, type `pu`, ArrowDown, Enter; then type `x` and Escape | The first option is picked and filters the list; Escape closes the options and keeps the choice, with no new list request |
| FP38 | The picker | Type `zzz` and Tab; or type `aknad ja uksed as` and Tab | *No match for “zzz”* and the list keeps its previous filter (the typed text is never sent to the list); the full name is taken as a pick (`customerId=cust-2`) |
| FP39 | The picker | Type a text the lookup has no option for | The options say *No matches.* / *Vasteid pole.*; nothing is chosen |
| FP40 | *Open items* (real metadata) | Read the bar; pick *Payables* in *Receivables / payables*; pick *Tarnija AS* in *Party*; pick USD in *Currency* | The selects and pickers of the table's order; requests with `partyKind=vendor`, then `&partyId={V}`, then `&currency=USD`. Estonian: *Nõuded / võlad* with *Kõik*, *Nõuded*, *Võlad*; *Osapool*; *Valuuta* |
| FP41 | An address `?customerId=%20%20` or a reference filter the view does not show (`?vendorId=v-1` on *Sales invoices*) | `listParamsFromSearch` | Dropped (LU60); a shown reference filter keeps any non-blank value, trimmed (the server decides whether it is an id) |
| FP42 | A view with `filters` | `validateView` | An equality filter whose query declares a lookup for it is valid (amends LU61, LV57); one on a text column with neither options nor a lookup (`invoiceNo`, `ownerId`) stays `view.invalid-shape` at `filters[i].field` |
| FP43 | The metadata of an older server without `filterLookups`, or with an entry that is not text or names no filter of the query | `adaptQuery` | No pickers: such entries are dropped, the rest kept as the server says |

## 5. Personal data

A party may be a person. Their name is personal data (personal-data decision 3); the bar never puts it where it would
outlive the screen.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP50 | A private customer *Mari Maasikas* | Pick her in *Customer*; reload | The address, every list request's parameters, the parameters the list reports to the page, `localStorage` and `sessionStorage` hold her id and never her name, any part of it or the typed text; the name is shown only in the box. The web app writes nothing about the choice to the console |
| FP51 | The same | The name is shown after a reload | It comes from the lookup (`GET /lookup/customer?q={id}`), whose request carries the id only |
| FP52 | Open items of a private customer | Read `open-item.list?partyKind=customer`, `?partyId={id}` | The partitions read are `{company}`-scoped codes and GUIDs (FP26); no new list index or lookup index holds a name (FP10's party lookup has none) |

## 6. On the mock server (web e2e)

The mock (`web/mock`) serves what the e2e tests below need, as the server does:

- vendors `vend-1` *Tarnija AS* (V-0001 · 10000011) and `vend-2` *Kontoritarbed OÜ* (V-0002 · 10000012) of `demo`, and
  their purchase invoices PI-1 (vend-1, posted 2026-11-04, due 11-18, 62.00 EUR), PI-2 (vend-2, 11-06, due 11-20,
  124.00 EUR) and PI-3 (vend-1, 11-08, due 11-22, 31.00 EUR), seeded on reset;
- `purchase.invoice-list` and `open-item.list` from the generated metadata, with the shipped views (section 4's filters);
  open items are one per sales invoice (status `open`; a credited one `closed`; party kind `customer`) and one per
  purchase invoice (negative amount, kind `purchase-invoice`, party kind `vendor`);
- the lookups `vendor`, `party` (customers and vendors, by label) and `currency`, matching as the server's (an id that
  starts with the text, or a word start of the label or detail, any case), so the bar can show a name after a reload.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP60 | SI-1 *Põhja Puit OÜ*, SI-2 *Aknad ja Uksed AS*, SI-3 *Põhja Puit OÜ* posted; PI-1 … PI-3 | *Open items* › *Party* type `akn`, pick *Aknad ja Uksed AS* | Only SI-2 is listed; the address has `partyId=cust-2` and neither *Aknad* nor *Uksed*. Reload: *Party* shows *Aknad ja Uksed AS* and the rows are the same. Empty *Party* and Tab: every open item again, no `partyId` |
| FP61 | The same | *Receivables / payables* › *Payables* | PI-1, PI-2, PI-3 and no sales invoice; `partyKind=vendor` in the address |
| FP62 | PI-1 … PI-3 | *Purchase invoices* › *Vendor* type `tarn`, pick *Tarnija AS* | PI-3, PI-1 (newest first); the address has `vendorId=vend-1` and no name. *Status* › *Posted* keeps the vendor |
| FP63 | The same, Estonian | Read the bar of *Ostuarved* and *Avatud kanded* | *Hankija*; *Osapool*, *Nõuded / võlad* |

## 7. Several values in one filter (amendment for `docs/specs/planning.md`, #492)

The plan grids of Planning (`planning.requirements`, `planning.proposals`) take several items in one `itemNo`, as
`stock.lots` already does (manufacturing MF231): one parameter, the values separated by commas. This section gives
such a filter a picker. Everything else in sections 1 to 6 is unchanged.

- **Contract.** `[Filter]` gains `Multiple` (default false). `[Filter(Lookup = "item", Multiple = true)]` declares an
  equality filter that takes 1–n values. UI metadata lists such filters in `filterMultiple` beside `filterLookups`. The
  query, not the picker, decides how many values it takes and refuses more (`query.parameter-invalid`, args `max`).
- **Picker.** A filter in `filterMultiple` shows the section 4 picker, and each pick adds a value as a removable chip
  (labelled by the option's label) instead of replacing the value. A value already chosen is not added twice. The
  request and the address carry the values in pick order, joined by commas, as one parameter
  (`?itemNo=DOOR,BLANK`). Removing the last chip drops the parameter. A reload reads the comma-separated values and
  asks the lookup once per value for its label (FP33's rule per value).
- **Values with a comma** cannot be chosen in such a picker: the option is shown disabled with its label. Item numbers
  and location codes contain none.

| # | Given | When | Then |
| --- | --- | --- | --- |
| FP70 | A query with `[Filter(Lookup = "item", Multiple = true)] itemNo` | Generate the UI metadata | `filterLookups` has `itemNo` → `item`; `filterMultiple` is [`itemNo`]. A filter without `Multiple` is not in it. A metadata entry naming no filter of the query is dropped, as FP43 |
| FP71 | *Material requirements* (planning.md MRP81), PLANT chosen | Pick *DOOR*, then *BLANK*, then *DOOR* again | Chips *DOOR*, *BLANK*; requests `itemNo=DOOR`, then `itemNo=DOOR,BLANK`; the third pick adds nothing. The address holds `itemNo=DOOR,BLANK` |
| FP72 | FP71 | Remove *DOOR*; then *BLANK* | `itemNo=BLANK`; then no `itemNo` (and the required-filter preview of list-usability-2 section 5 shows) |
| FP73 | `?itemNo=DOOR,BLANK&locationCode=PLANT` | Open it; reload | The first request carries both values without waiting for labels; the chips show each item's label once the lookup answers; an unknown value shows itself (FP34) |
| FP74 | 21 items picked on a query that takes 20 | The request | The server's `query.parameter-invalid` (`itemNo`, args `max` 20) shows as the list's error; the chips stay |

## Read cost

- A reference filter is the filter it was before: `customerId`, `vendorId`, `partyId`, `contactId` and `projectCode`
  read their partitions as L22 and LV19 say; `currency` is checked on each row of the narrowest partition (a filtering
  scan, LU14), as today.
- `partyKind` is a partition of each open item index (FP24). With another filter it reads the narrower partition and
  checks the other (paged-read-models open question 5).
- The bar asks the lookup once per typed text (as forms do) and once per reload to show a name (FP33): O(limit) each;
  the party lookup at most the customer and vendor lookups' bounds together (FP13).

## Invariants touched (property-tested)

- Paging through open items with any combination including `partyKind` returns exactly the matching rows once each, in
  order; replay = state (FP25).
- The party lookup offers exactly the customer and vendor lookups' options (FP14).
- No list index partition or lookup index holds a person's text (FP26, FP52; list-usability-2 section 4).
- Which views show which pickers follows from the metadata (FP3, amended LV50): no hand-kept list.

## Not in this change

- Pickers for `opportunityId`, `ownerId` (people are not a lookup yet), `stage`, `invoiceNo`, `companyContactId` (needs a
  company-only contact lookup), `bankAccount`, the posting groups of `general-posting-setup.list`, the activity log's
  `actorId`; each is one `Lookup` and one view entry later.
- Choosing several records at once (except §7); a picker scoped by another filter (the party picker narrowed to vendors when
  *Payables* is chosen, open question 3).
- The party kind as a column of the open items grid; documenting `filterLookups` in OpenAPI and the MCP query tools.
- Saved filters; pickers on related lists.

## Open questions (with the test author's choices)

1. **Where the lookup is declared.** Chosen: a named property of the existing `[Filter]` (`[Filter(Lookup =
   "customer")]`), generated into a query-level `filterLookups` map. Alternative: `[Reference("customer")]` on the row
   member, which already exists, but it also turns the column into a link (a visible `currency` or `projectCode` cell
   would start opening records, against LU56's first-cell link); a filter-only declaration changes nothing else.
2. **The party picker.** Chosen: a new `party` lookup that unions the customer and vendor lookups (no index of its own).
   Alternative: two pickers (*Customer*, *Vendor*) on open items, each sending `partyId`; rejected because two boxes
   could hold two values for one parameter.
3. **Scoping the party picker by *Receivables / payables*.** Chosen: not in this change; the number in the detail tells
   them apart. A follow-up can give `party` a `kind` filter and the view a `lookupFilter` from `$partyKind`.
4. **Labels of the party kind.** Chosen: *Receivables* / *Nõuded* and *Payables* / *Võlad* under *Receivables / payables*
   / *Nõuded / võlad*, as the issue says "receivables/payables". Alternative: *Customer* / *Klient* and *Vendor* /
   *Hankija* under *Party kind* / *Osapoole liik* (the CRM wording). Villem to confirm the Estonian.
5. **A name after a reload.** Chosen: the picker asks the filter's own lookup with the id as text and takes the option
   whose id equals it (every lookup matches an id prefix, L24), so no record type is needed and the party picker works
   though `party` has no record. When the lookup does not offer it, the box shows the id (FP34). Alternative: read
   `GET /records/{entity}/{id}`, which has no `party` record and returns far more personal data than a name.
6. **Picker labels from the filter column.** Chosen: the hidden id columns get proper labels in both languages (*Customer*
   / *Klient* instead of *Customer id*); they are hidden in grids, so nothing else shows them.
7. **Server logs.** The typed text goes to `GET /lookup/{entity}?q=` as it does from every form picker today; whether the
   host's request logs keep query strings is not changed here. Recommend a follow-up to make sure request logging never
   records `q` (a typed name).
8. **Approved tests amended.** `validateView.listUsability.test.ts` (LU61, on `main`): its example of a filter that cannot
   be shown was `customerId` on *Sales invoices*, which this spec makes a picker; the example moves to `invoiceNo` of
   *Sales credit memos*. The PR needs `villem-approved` under the approved-tests gate. The #364 tests amended (LV1, LV50,
   LV51, LV57) are not on `main` yet.
