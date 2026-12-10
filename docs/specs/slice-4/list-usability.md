# List usability — search, sort, filters, rows as links, keyboard

**Goal.** A Business Central user types to search a list, clicks a column header to sort it, filters on status
or a date range, opens a record in a new tab with Ctrl+click or the middle button, and moves through the rows
with the arrow keys. Today (#245) the lists have none of this. Paged lists (#271, `docs/specs/paged-read-models.md`)
already give every list a projected, sorted read model, newest documents first (L21), one filter per party (L22) and
word-start matching for lookups (L24); this change builds search, other sort orders and status and date filters on
the same list indexes, and makes the shared grid a list of real links with one Tab stop.

**Status.** Draft by the test author, 2 Dec 2026; the open questions below carry the test author's choices (the
orchestrator decides and logs them on #194). Builds on `docs/specs/paged-read-models.md` (#271) and
`docs/specs/ui-polish.md` (#292). Amends paged-read-models "Not in this change" (sorting by another column) and ADR
0008 item 5 (the `/queries` parameters).

**Issues.** #245.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** read or action · **Then** rows, what the
person sees, or a typed error (`code`, `field`). Company EE with the Estonian pack. Labels are given en / et; every new
label exists in both. "Reads O(page)" is the bound of paged-read-models: a page of *n* rows takes at most
4 × (*n* + 1) + 20 states (`CountingStateStore`). Ids start at LU1.

**What #271 and #292 already deliver (not repeated here).** Keyset paging with `limit` / `after` / `X-Next-After`;
invoices and credit memos newest first (posting date, then number, descending), customers and vendors by name;
`customerId` / `vendorId` / `invoiceNo` filters read their own partition; lookups match word starts; the credit memo
list view; landing on the record after a commit; breadcrumbs and tab titles.

**The data of the examples** (section 2): customers *Põhja Puit OÜ* (registration 10000001, 14 days), *Aknad ja
Uksed AS* (10000002, 30 days) and *Saare Kala OÜ* (10000003, 7 days); invoices SI-1 … SI-12 posted in number order
to Põhja Puit, Aknad, Saare Kala in turn (SI-1 Põhja Puit, SI-2 Aknad, SI-3 Saare Kala, SI-4 Põhja Puit, …), dated
SI-1 2026-10-25, SI-2 10-31, SI-3 11-01, SI-4 and SI-5 11-05, SI-6 11-10, SI-7 11-15, SI-8 11-20, SI-9 11-25,
SI-10 11-30, SI-11 12-01 and SI-12 11-02 (so number order is not date order); SI-2 credited by SC-1 on 12-02.
Newest first they read SI-11, SI-10, SI-9, SI-8, SI-7, SI-6, SI-5, SI-4, SI-12, SI-3, SI-2, SI-1.

## 1. The query contract

A list query declares what it can do on its row type (design rule 5: one definition; REST, MCP, OpenAPI and the UI
metadata are generated from it):

- `[Searchable]` on a text member: `?q=` searches it.
- `[Sortable]` on a member: `?sort={field}` (ascending) or `?sort=-{field}` (descending) orders by it;
  `[Sortable(SortOrder.Descending)]` (or `Ascending`) also marks the query's **default order**, which a read without
  `sort` uses. At most one member is the default.
- `[Filter]` on a member with `[Option]` values (a status) is an equality filter as before; its value must be one of
  the options.
- `[RangeFilter]` on a `DateOnly` member: `?{field}From=yyyy-MM-dd` and `?{field}To=yyyy-MM-dd`, both inclusive,
  either may be left out.

`QueryRequest` carries them as `Search`, `Sort` (`QuerySort(Field, Descending)`) and `Ranges` (field →
`QueryRange(From, To)`); equality filters stay in `Filters`. `QueryDefinition` exposes `Searchable`, `Sortable`,
`Ranges` and `DefaultSort`. Reserved parameters of `GET /queries/{name}`: `limit`, `after`, `q`, `sort`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LU1 | The shipped modules | Read `GET /contracts` (UI metadata `queries`) | Each query has `search` (its searchable columns), `sortable`, `defaultSort` (`"-postingDate"`, `"name"`; absent when none), `filters` (equality, as before) and `ranges`. The six lists of this change: see the table below. Other queries have empty `search`, `sortable` and `ranges` |
| LU2 | — | `QuerySort.Parse("name")`, `Parse("-postingDate")`; `Parse("")`, `Parse("-")`, `Parse("--x")`, `Parse(" name")`, `Parse("name,id")` | `("name", false)`, `("postingDate", true)`; the others `FormatException`. `ToParameter()` gives the text back |
| LU3 | A row type with two default sort members; `[RangeFilter]` on a `string`; `[Searchable]` on a `decimal` | `QueryDefinition.For<T>` | `ArgumentException` naming the query and the member |
| LU4 | Any list on REST | `?sort=total` (not sortable), `?sort=-` , `?sort=Name` (case matters) | 400 `query.invalid-sort`, field `sort`; the message names the sortable columns |
| LU5 | `sales.invoice-list` on REST | `?status=paid`, `?status=Posted` | 400 `query.invalid-filter`, field `status` (values are the options, exactly) |
| LU6 | `sales.invoice-list` on REST | `?postingDateFrom=2026-13-01`, `?postingDateTo=1.11.2026` | 400 `query.invalid-filter`, field `postingDateFrom` / `postingDateTo` |
| LU7 | A list without searchable columns (`account.list`) on REST | `?q=1200` | 400 `query.unknown-filter`, field `q` (an agent never takes an unsearched list for a searched one) |
| LU8 | — | OpenAPI `run_query` | Documents `q`, `sort` and the `{field}From` / `{field}To` ranges, and the two new error codes (queries are not MCP tools) |

**The lists of this change**

| Query | `search` | `sortable` (default) | `filters` | `ranges` |
| --- | --- | --- | --- | --- |
| `customer.list` | name, registrationNumber, vatNumber | name (asc) | — | — |
| `vendor.list` | name, registrationNumber, vatNumber | name (asc) | — | — |
| `sales.invoice-list` | number, customerName | number, customerName, postingDate (desc), dueDate | customerId, status | postingDate |
| `sales.credit-memo-list` | number, invoiceNo, customerName | number, customerName, postingDate (desc) | invoiceNo, customerId | postingDate |
| `purchase.invoice-list` | number, vendorName, vendorInvoiceNo | number, vendorName, postingDate (desc), dueDate | vendorId, status | postingDate |
| `purchase.credit-memo-list` | number, invoiceNo, vendorName, vendorCreditMemoNo | number, vendorName, postingDate (desc) | invoiceNo, vendorId | postingDate |

## 2. Search, sort and filters on the server

**Search** matches as lookups do (paged-read-models L24, `ListKeys.Matches`): a row matches when, in one of its
searchable fields, the text from a word start (words split at spaces and punctuation) starts with `q`,
case-insensitive; `q` is trimmed and empty means no search. Results keep the list's order (the default or `sort`),
are paged with cursors, each matching row once.

**Sort** by a column orders by it, then by the document number in number order (documents) or the id (parties), both
in the sort's direction: `sort=-x` is exactly the reverse of `sort=x`. Names compare as the list indexes compare them
(upper-cased invariant, ordinal; open question 4). `sort=number` is number order (SI-9 before SI-10).

| # | Given | When | Then |
| --- | --- | --- | --- |
| LU10 | The three customers | `customer.list` with `q` = `puit`; `PUIT`; `hja`; `oü`; `1000000`; `10000002`; `"  "` | Põhja Puit; Põhja Puit; none (not a word start); Põhja Puit and Saare Kala (by name); all three (registration number prefix); Aknad; all three (blank is no search) |
| LU11 | SI-1 … SI-12 | `sales.invoice-list` with `q=si-1`; `q=aknad`; `q=posted` | SI-11, SI-10, SI-12, SI-1 (newest first); Aknad's invoices newest first; none (status is not searched) |
| LU12 | 300 invoices, 120 to Aknad | `q=aknad`, `limit` 50, through the cursors | 3 pages (50, 50, 20); each of Aknad's invoices once, newest first; the last page has no `Next` |
| LU13 | 20 000 invoices to one customer and SI-20001 … SI-20003 to *Delta AS* | `q=si-20002`; `q=delta` | SI-20002 only; Delta's three, newest first; never `read.too-many-rows`. Search cost is not pinned (open question 2) |
| LU14 | 20 003 invoices | `q=zz&limit=1` (matches nothing); then `q=si-1999&limit=100` followed through every cursor | A **filtering scan** (a search, or a filter or range the partition read does not cover) reads the index in batches of at least `ListIndexReads.ScanBatch` (200) rows and at most `ListIndexReads.ScanBudget` (5 000) index rows per page. Past the budget the page ends early with the rows found so far, possibly none, and a cursor to continue (`Next`, `X-Next-After`), never an error: `q=zz` reads at most ⌈5 000 / 200⌉ = 25 batches and returns no rows and a cursor. Following the cursors finds SI-1999 and SI-19990 … SI-19999 once each, newest first; the last page has no cursor |
| LU20 | SI-1 … SI-12 | `sort=-postingDate`; no `sort` | Identical pages and cursors (the default is posting date descending, paged-read-models L21) |
| LU21 | Invoices on the same and different dates | `sort=postingDate` | Oldest first, then number ascending in number order: the exact reverse of LU20 |
| LU22 | SI-1 … SI-12 | `sort=customerName`; `sort=-customerName` | Aknad's (SI-2, SI-5, SI-8, SI-11), then Põhja Puit's (SI-1, SI-4, SI-7, SI-10), then Saare Kala's (SI-3, SI-6, SI-9, SI-12); the exact reverse |
| LU23 | SI-1 … SI-12 | `sort=number`; `sort=dueDate` | SI-1, SI-2, …, SI-9, SI-10, SI-11, SI-12; by due date, then number |
| LU24 | The three customers | `customer.list?sort=-name` | Saare Kala, Põhja Puit, Aknad |
| LU25 | 20 000 invoices on 40 dates | The first page of 100 with each sortable column, both directions | The right 100 rows; reads O(page) (each sort order is a partition of the list index, open question 1) |
| LU26 | Random invoices, credit memos and renames | Page through every sortable column in both directions with random limits | Every row exactly once, in the sort's order; `-x` the reverse of `x`; the replayed kernel reads the same (property) |
| LU27 | A first page of `sort=customerName&limit=2` and its cursor | The next page with the same query; the same cursor with another sort or direction, a search, a status, a customer, a date range, or on another list | The same query continues (SI-8, SI-11). Every other use is a `FormatException`, on REST 400 `query.invalid-paging` (field `after`): the cursor carries a hash of the partition, sort, range and search it was made for, so it never pages from a wrong position |
| LU30 | SI-1 … SI-12 with SI-2 credited | `status=credited`; `status=posted` | SI-2; the other eleven, newest first |
| LU31 | 20 000 posted invoices and 3 credited | `status=credited`, limit 100 | The 3; reads O(page) (status is a partition) |
| LU32 | SI-1 … SI-12 | `postingDateFrom=2026-11-01&postingDateTo=2026-11-30`; only `From`; only `To`; `From` after `To` | SI-10, SI-9, SI-8, SI-7, SI-6, SI-5, SI-4, SI-12, SI-3 (1 and 30 Nov included); with only `From` SI-11 too; with only `To` every invoice but SI-11; none (not an error) |
| LU33 | 20 000 invoices on 40 dates | `postingDateFrom` = `postingDateTo` = one of the dates, limit 100; and with `sort=postingDate` | That day's invoices only, in order; the first page reads O(page) (a range of the posting-date key) |
| LU34 | A credit memo list | `q=si-2` (its invoice number); `postingDateFrom` | SC-1 (searches `invoiceNo`); by posting date |
| LU34a | 200 credit memos of customer A, one of them of SI-7 | `sales.credit-memo-list?customerId=A&invoiceNo=SI-7` (likewise `purchase.credit-memo-list?vendorId=&invoiceNo=`) | That one credit memo, reading only the invoice's partition (O(page)), never the customer's 200 rows (open question 3) |
| LU35 | Random data | Any combination of `q`, `sort`, the list's equality filters and a posting date range, on `sales.invoice-list`, `sales.credit-memo-list`, `purchase.invoice-list` and `purchase.credit-memo-list`, followed through every cursor | Exactly the rows of the unfiltered list that satisfy every condition, in the requested order (the default without a sort), each once (property) |
| LU36 | SI-2 posted | `sales.post-credit-memo` SI-2 | In the same commit SI-2 leaves `status=posted` and is listed under `status=credited` (read your writes, L25) |
| LU37 | Purchase invoices of two vendors, one credited | `purchase.invoice-list` with `q` (vendor name, vendor invoice number), `status`, a posting date range and `sort=vendorName` | As LU10–LU32 for vendors |
| LU38 | The demo company on the real host with PostgreSQL; SI-1 … SI-5 to two customers | `GET /queries/sales.invoice-list` with `q`, `sort`, `status`, a posting date range and `customerId`, paged by `X-Next-After`; then a credit memo; then `sort=total`, `status=paid`, `account.list?q=` | As in memory (LU10–LU36), page by page; the credit memo moves the invoice from `posted` to `credited` at once; the refusals of LU4, LU5 and LU7 |
| LU39 | — | `ReadScope.PageAsync(request, index, ListIndexScan(partition, …))` with a partition of another company, a look-alike (`{company}x|…`) or empty | `ArgumentException`: a scan reads only the scope's company (`{company}` or `{company}|…`), as the lookup read already checks (defensive) |

## 3. The list screen (shared grid, views as data)

A grid view may name **filters** shown above the list: `"filters": [{ "field": "status" }, { "field": "postingDate" }]`.
An equality filter on an option column shows as a select (*All* / *Kõik* and the options); a range filter as a pair
of dates *From* / *Alates* and *To* / *Kuni* in a group labelled with the column. The search box shows on every list
whose query has searchable columns; sortable headers come from the query's `sortable`. The list's state (`q`, `sort`,
filters) lives in the address: `/views/sales.invoice-list?q=puit&sort=customerName&status=credited&postingDateFrom=2026-11-01`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LU50 | *Sales invoices* | Type `puit` in *Search* / *Otsi* (`searchbox`) | After a short pause (~250 ms after the last key) one request with `q=puit` (never one per key); the rows are the server's answer; clearing the box asks without `q`. A list whose query has no searchable columns has no search box |
| LU51 | *Sales invoices*, default order | Read the headers | *Posting date* has `aria-sort="descending"` (the query's `defaultSort`); sortable headers are buttons named by the column; *Total* and *Status* are plain headers without `aria-sort` |
| LU52 | LU51 | Click *Customer*; again; click *Posting date* twice | `sort=customerName` (*Customer* ascending, *Posting date* loses `aria-sort`); `sort=-customerName` (descending); `sort=postingDate`; then the default again, sent as no `sort` at all |
| LU53 | The view's filters status and postingDate | Pick *Credited* in *Status*; type `1.11.2026` and `30.11.2026` in *Posting date* › *From* / *To* | Requests with `status=credited`, then with `postingDateFrom=2026-11-01` and `postingDateTo=2026-11-30` (ISO); *All* removes `status` |
| LU54 | Any change of search, sort or a filter | The answer arrives | The list starts again at page 1 (no `after`); an answer to an earlier request never replaces a later one's rows |
| LU55 | A search or filter that matches nothing | Read the list | *No rows match the search or filters.* / *Otsingule või filtritele vastavaid ridu pole.*; without search or filters an empty list says *No rows.* as before. *Clear filters* / *Tühjenda filtrid* (shown only while a search or filter is set) empties them and keeps the sort |
| LU56 | A list whose entity has a record | Read a row | The first visible cell (the number, or the name) is a link `<a href="/records/{entity}/{id}">` (id URL-encoded). A plain click opens the record in the app (once); Ctrl/⌘+click, Shift+click and middle click on the link are left to the browser (a new tab or window) and do not also navigate the app; Ctrl/⌘+click or middle click elsewhere on the row opens the same address in a new tab |
| LU57 | A list of rows | Tab into it | The whole list is one Tab stop (see LU66 for the roles): one row has `tabindex=0` (the first, later the last one focused), every other row and every link or button inside a row `tabindex=-1`. ↓ / ↑ move to the next / previous row (stopping at the ends), Home / End to the first / last, Enter opens the focused row, Tab leaves the list |
| LU58 | *Sales invoices* | Read the page | The title shows once (the heading); the table is still named *Sales invoices* (`aria-labelledby` the heading), with no visible caption repeating it |
| LU59 | `/views/sales.invoice-list?q=puit&sort=customerName&status=credited&postingDateFrom=2026-11-01` | Open it (a link, a new tab, a reload) | The search box holds `puit`, *Customer* is sorted ascending, *Status* is *Credited*, *From* is 1.11.2026; the first request carries exactly those parameters |
| LU60 | Any list | Change the search, sort or a filter | The address follows (replacing the entry, so Back leaves the list); the default sort and empty values are not written. Parameters the list does not take (`?foo=1`, `?sort=total`, `?status=paid`, a bad date) are ignored and never sent |
| LU61 | A view with `filters` | `validateView` | A filter naming neither an equality filter nor a range of the query: `view.unknown-filter` at `filters[i].field`; an equality filter on a column without options: `view.invalid-shape` at `filters[i].field`; the same field twice: `view.duplicate-field`; `filters` on a form view or not an array of `{ field }`: `view.invalid-shape` at `filters` |
| LU62 | The shipped views | Read `GET /views` | `sales.invoice-list` and `purchase.invoice-list` have filters `status`, `postingDate`; the two credit memo lists `postingDate`; every view filter names a filter or range of its query |
| LU63 | Estonian UI | The same | *Otsi*, *Kõik*, *Alates*, *Kuni*, *Tühjenda filtrid*, the column labels in Estonian |
| LU64 | A customer record's related *Sales invoices* | Read and use it | Rows are links and keyboard-navigable as LU56–LU57 (the shared grid); it has no search box (open question 7) |
| LU65 | A list request still loading | A newer search, sort or filter, or the page closes | The older request is aborted (`AbortController`; `ApiClient.queryPage(…, signal)` passes the signal to `fetch`); only the newest answer is shown |
| LU66 | A grid whose rows open something (`onRowActivate` or `rowHref`) | Read its roles | `role="grid"` with `row`, `columnheader` and `gridcell`; the active row (the one Tab stop) is React state kept by row key, so new or re-ordered rows never take the Tab stop from it. A grid whose rows open nothing stays a plain `table` |
| LU67 | A related list on a record whose rows have an address but no open handler | ↓ then Enter | Follows the focused row's link (as a click on it) |
| LU68 | *Sales invoices* showing rows | A new search or filter whose request fails | *Could not load the rows.* and no rows: the old rows never show under the new search or filters |
| LU69 | A search whose page ended at the scan budget (LU14) | Read the list | The rows found so far and *Search further* / *Otsi edasi*, which asks for the next page with the cursor; *No rows match…* shows only when the server has no cursor left |

## Invariants touched (property-tested)

- Paging through any list with any search, sort, filter and limit returns every matching row exactly once, in its
  order, partial pages included (LU12, LU14, LU26, LU35); `-x` is the reverse of `x` (LU21, LU26).
- A filtering scan reads at most its budget per page (LU14); a cursor only continues the query it was made for (LU27);
  a scan stays in the scope's company (LU39).
- Replay = state: the rebuilt kernel reads the same pages for every sort and filter (LU26).
- Reads stay O(page) for one sort, one status or one date range alone (LU25, LU31, LU33).
- Simulate writes no index entry (paged-read-models L2; nothing new here).

## Not in this change

- Culture-aware (Estonian) name order: Š, Ž, Õ, Ä, Ö, Ü still sort after Z (open question 4).
- Search, sort and filters on the CRM lists, the chart of accounts, currencies, open items and setup lists (their
  metadata says none, so they show no search box and no sortable headers; links and keyboard apply to every list).
- A customer or vendor filter picker on the document lists (the record's related list does this), filters on amounts,
  saved filters, column choice, and searching related lists.
- Accent-insensitive search (`pohja` does not find *Põhja*).

## Open questions (with the test author's choices)

1. **How a sort order is served.** Chosen: each sortable column is its own partition of the list's index (e.g.
   `{company}|sort:customerName`), so an unfiltered sorted page reads O(page) (LU25). A sort combined with a filter or
   a search reads the narrower partition and checks the rest (paged-read-models open question 5: O(rows of that
   partition)); only the results of combinations are pinned (LU35), not their cost.
2. **Search cost.** Chosen: a search reads the list's partition in the requested order and keeps the matching rows;
   a person searching a list expects the list's order, which a word index (as lookups use) cannot give. Decided on
   review (orchestrator, 2 Dec): such a **filtering scan is bounded** (LU14): batches of at least 200 rows, at most
   5 000 index rows per page; past the budget the page ends early with a cursor, never an error, and the web app shows
   *Search further* (LU69). A request superseded in the browser is aborted (LU65). A word index per sort order comes
   when a tenant's searches need more than a few continuations.
3. **Status and date ranges as partitions.** Chosen: status is a partition (`|status:{value}`), so `status=credited`
   is O(page); a posting date range is a key range of the default (date-first) order, started with a cursor, so a
   range alone is O(page). **Which partition a combination reads:** in the posting date order the narrowest filter's
   partition: `invoiceNo` first (an invoice has one or two credit memos; paged-read-models open question 5), then the
   party (`customerId`/`vendorId`), then `status`, checking the
   others on each row; in another sort order that column's sort partition, checking every filter (open question 11).
   Other combinations are correct (LU35) and bounded by the scan budget (LU14), but not O(page).
4. **Estonian order (the issue's last point).** Not in this change: an index key would need a collation the core
   does not know (design rule 8: the core is country-neutral; the order belongs to the company's language, a
   localization setting), keys stable across ICU versions on both kernels, and a rebuild of every name index.
   Recommend a follow-up issue with a `collation` setting per company. The order stays upper-cased ordinal
   (paged-read-models open question 7).
5. **Wrong values.** Chosen: a status that is not an option, a malformed date or a sort the list cannot do is a 400
   with a typed error (`query.invalid-filter`, `query.invalid-sort`), never an empty or unsorted list an agent could
   take for an answer. `From` after `To` is an empty list, not an error (a person narrowing a range passes through
   it). The web app drops such values from the address instead of sending them (LU60).
6. **Explain from a list row by keyboard.** The amount's explain button is no longer a Tab stop (one Tab stop per
   list, LU57); it stays a mouse target, and the keyboard reaches Explain on the record. Alternative: ← / → into the
   row's cells (a full grid pattern), later if people ask.
7. **Related lists on records** get links and keyboard (shared grid) but no search, sort or filters: they are short
   and already filtered by the record.
8. **Search pause.** 250 ms after the last key, and Enter searches at once. The list never re-sorts or filters rows in
   the browser: every answer is the server's (paging stays correct).
9. **Sort parameter shape.** `sort={field}` / `sort=-{field}`, one column (BC sorts by one key from the header).
10. **No kernel migration (implementer, 2 Dec 2026).** The paged-read-models index schema already holds any number of
    partitions per index; the four document list indexes raise their definition version (1 → 2), so a PostgreSQL
    database rebuilds their entries from the stored states on the next start (ADR 0015 item 4). Partitions per document:
    `{company}` and one per filter (`|customer:`/`|vendor:`, `|status:`, `|invoice:`) at `{date}␁{number}`, and
    `|sort:{column}` at `{column key}␁{number}` (`ListKeys.DocumentEntries`, `ListIndexReads.DocumentScan`).
11. **A sort by another column with a filter (implementer).** Reads that column's sort partition and checks the filter,
    search and date range on each row (O(rows of the company) for a rare match), rather than reading the filter's
    partition whole and sorting it in memory (unbounded for a large customer). Only the posting date order uses the
    filter partitions and the date range as a key range.
12. **Empty filter values (implementer).** `status=` or `postingDateFrom=` with no value is a 400 `query.invalid-filter`
    like any value that is not an option or an ISO date; the web app never writes empty values (LU60).
13. **The purchase credit memo list view (implementer).** LU62 names a `purchase.credit-memo-list` view that did not
    exist; it is added (columns number, invoice, vendor, vendor credit memo no., posting date, total; filter posting
    date), after the purchase invoice list in navigation.
14. **Cursors are bound to their query (review, 2 Dec).** A cursor holds a hash of the partition, the sort and
    direction, the date range and the search it was made for; any other query refuses it (LU27). Amends ADR 0015 item 6
    (the cursor text) and ADR 0008 item 5 (the `/queries` parameters, amended in the ADR).
15. **Deploy note: the version-2 rebuild.** The four document list indexes move to definition version 2 (open
    question 10). On the first start after the deploy each PostgreSQL database rebuilds their entries under
    `LOCK TABLE stream IN SHARE MODE` (ADR 0015 item 4): commits wait while it runs, reads go on. Deploy without mixed
    versions and outside working hours for a large tenant.
16. **Index growth.** A sales or purchase invoice now has 6 index entries (`{company}`, the party, the status, and
    the number, name and due date sort partitions); a credit memo has one per filter and sort partition likewise.
    About 6 rows of `list_index_entry` per document, written in the document's commit.
17. **Grid semantics (review, 2 Dec).** A list whose rows open something is an ARIA `grid` (LU66) with the roving
    tabindex in React state; read-only grids stay tables. Tests that looked lists up as `table` / `cell` move to
    `grid` / `gridcell`.
