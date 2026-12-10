# Paged read models — sorted lists, open items per party, no silent caps

**Goal.** Every list and picker shows every row, in its order, however large the company gets. Today lists read
up to 5000 states of a category into memory, sort them and page them (ADR 0008 item 3); past 5000 a list fails
with `read.too-many-rows` (slice-1-hardening review M3) and each page re-reads the whole category. The open items
of a customer or vendor are found by reading every item of the company, closed ones too. This change gives each
list a **projected, sorted read model** that a page reads with a keyset cursor, so a page costs its own rows.

**Status.** Draft by the test author, 10 Nov 2026; open questions decided below (ADR 0015), from the orchestrator's decisions on #256 and #251
(delegation of 5 Nov; logged on #194). Agents build from it; Villem reviews it afterwards. Amends ADR 0008 item 3
(lists read whole categories) and its lookup row ("contains"), chart-of-accounts A17 (lookup match), and payments
Y81 (the unfiltered open-item list).

**Issues.** #256 (lists read at most 5000 states in memory), #251 (open items: per-party read model instead of an
in-memory list capped at 5000).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** rows,
values or a typed error (`code`, rule). Company EE with the Estonian pack and the shipped modules unless stated.
"Reads O(page)" means: a page of *n* rows takes at most 4 × (*n* + 1) + 20 states from the state store
(`CountingStateStore`), whatever the number of rows of the company; it is a smoke test, not a time budget.

## What it is

- **List index (kernel).** `IModuleBuilder.ListIndex<TState>(name, category, entries)` registers a pure function
  from a stream (or record) of `category` and its committed state to the entries that list it:
  `ListIndexEntry(partition, sortKey)`; none to leave it out. The category may be an event-sourced projection, a
  record category (master data publishes no events, ADR 0006 item 4, so an event fold could not list it) or a keyed
  synchronous projection, of any module. The kernel writes the entries **in the commit transaction** of every
  change of such a state, moves them when they change and drops them when the state lists nowhere, exactly like a
  synchronous projection row (ADR 0006 item 8). Simulate writes nothing. Rebuilding states rebuilds the entries.
- **Reading.** `IStateStore.ListIndexAsync(tenant, ListIndexRead(index, partition, limit) { After, Descending,
  Prefix })` returns one page of `ListIndexRow(sortKey, StateRow)`: the partition's entries ordered by sort key
  (ordinal), then by stream key, both reversed when descending, starting after the cursor, only sort keys starting
  with the prefix. `ListIndexRow.Cursor` / `ListIndexCursor.Encode` / `Decode` give the opaque `after` text of
  `QueryPage.Next`. On PostgreSQL the entries are rows of their own table with an index on
  `(index, partition, sort_key COLLATE "C", stream key COLLATE "C")`, so a page is one bounded index range read.
- **Lists and lookups** of the modules read their indexes instead of `ReadScope.AllStatesWithinCapAsync`. Sort
  keys encode the list order (e.g. an inverted or zero-padded date and number), partitions encode the company and
  the list's filters (e.g. `{company}` and `{company}|customer:{id}`). How a module spells its keys is its own
  choice; the order and the O(page) cost below are the contract.
- **Open items per party (#251).** Payments indexes open items with remaining ≠ 0 that are not reversed, per
  company and per party, by due date then document number; settled, unapplied and reversed items move in the
  same commit as the settlement, the unapply or the reversal. Closed and reversed items have an index of their own.

## 1. The kernel's list index

| # | Given | When | Then |
| --- | --- | --- | --- |
| L1 | Modules registering list indexes | Build the catalog | An index over a record category, an event-sourced projection or a keyed sync projection (of any module) builds. Catalog problems: a name not shaped like a contract name, a name registered twice (naming both modules), a category nobody registers, a `TState` other than the category's state type |
| L2 | An index over a record category | A command saves a record that lists in partition P | In the same commit `ListIndexAsync(P)` returns it with its new version and state. **Simulate** of the same command leaves the index as it was; a plan whose later step is refused writes no entry |
| L3 | A record listed under (P, k) | A save changes its sort key to k′, or its partition to P′, or makes its entries empty | It is listed once under its new entry with its new version, never under the old one; with no entries it is in no partition |
| L4 | Partition P with entries under several sort keys, equal sort keys on different streams, and look-alike partitions (`P` and `P2`) | Read P ascending, descending, with a prefix, with a limit and the last row's cursor | Ascending: sort key ordinal, then stream key ordinal; descending: the exact reverse. A page holds at most `limit` rows after the cursor in the read direction; the prefix keeps only sort keys starting with it (ordinal, case-sensitive). Partitions never mix. `limit` < 1 is `ArgumentOutOfRangeException`; an unknown index `InvalidOperationException` |
| L5 | Any sort key and stream key text (letters, digits, `:`, `|`, `/`, non-ASCII) | `Decode(cursor.Encode())` | The same cursor; the text is URL-safe (letters, digits, `-`, `_`, `.`). Text `Encode` did not make is `FormatException` (400 `query.invalid-paging` on the read surface) |
| L6 | Random saves, renames, partition moves and removals | Page through each partition with random limits, both directions | Every listed state exactly once, in order: the same rows as sorting the committed states' entries (property) |
| L7 | Any committed history | Rebuild: the in-memory kernel's `Replay()`, PostgreSQL's `RebuildProjectionsAsync` | Every partition reads exactly as before (replay = state) |
| L8 | An entry with an empty partition or sort key, a NUL character in either, or two equal entries of one state | Simulate and execute the command | Refused `kernel.invalid-index-key` (rule `index-key-valid`) in both, identical results; the plan writes nothing |
| L9 | The same commands on the in-memory and the PostgreSQL kernel | Read every partition both ways with the same limits | Identical pages and cursors (property on PostgreSQL) |
| L10 | 20 000 states in one partition | Read the first, a middle and the last page of 100 | The right 100 rows each; the read returns 100 rows (not the category); the in-memory module lists of section 2 count it (O(page)) |
| L11 | Two commands that list two different states in the same partition | Commit them concurrently (PostgreSQL) | Both commit (index entries of different states do not conflict) and both are listed |

## 2. Lists read their read model

Lists in scope: `customer.list`, `vendor.list`, `contact.list`, `crm.opportunity-list`, `crm.interaction-list`,
`sales.quote-list`, `sales.invoice-list`, `sales.credit-memo-list`, `purchase.invoice-list`,
`purchase.credit-memo-list`, `open-item.list`, `account.list`, `currency.list`. There is no attachment list yet.

| # | Given | When | Then |
| --- | --- | --- | --- |
| L20 | A company with many rows in a list | Read any page of `limit` *n*, with or without its filters | Reads O(page); never `ReadLimitExceededException` / `read.too-many-rows`, at any size |
| L21 | Rows of every list | Read it | Orders as today (H12): sales and purchase invoices and credit memos newest first, posting date descending then number descending in number order (SI-10 before SI-9); customers and vendors by name ignoring case, then id; accounts by number (ordinal); currencies by code (ordinal); open items by due date, then number in number order (L31). CRM lists keep today's order (open question 3) |
| L22 | 20 000 invoices of customer A, 3 of customer B | `sales.invoice-list?customerId=B` (likewise `sales.credit-memo-list?customerId` and `invoiceNo`, `purchase.*?vendorId`, `open-item.list?partyId`, the CRM filters) | B's 3 invoices, newest first; reads O(page): a filter is a partition of the read model, never a scan of other parties' rows. A combination of two filters reads the narrower one's partition and checks the other (open question 5) |
| L23 | 20 000 invoices on 40 dates | Page through `sales.invoice-list` with `limit` 500 and `after` | 40 pages; every invoice exactly once, newest first; the newest is row 1 of page 1; the last page has no `Next` |
| L24 | 6000 customers, one named "Põhja Puit OÜ" and sorting last | `lookup/customer?q=puit` (likewise `sales-invoice`, `account`, `open-item`, every lookup over a list index) | Options whose **id starts with q, or one of whose label or detail words starts with q** (words split at spaces and punctuation), case-insensitive, in the lookup's display order, at most `limit`, each once; "Põhja Puit OÜ" is found though 5999 rows sort before it; `q=hja` does not find it (not a word start); reads O(limit). The options are the first matches **in word-key order** (the text from the matching word start), then shown in display order: with more than `limit` matches they are not necessarily the alphabetically first `limit` options, and since a search reads at most 4 pages of word keys, an option listed under many matching word keys can leave fewer than `limit` options although more match (ADR 0015 item 10) |
| L25 | A row on a list | Its state changes (an invoice credited, a customer renamed) | The next read shows the new values at the new position, once, in the same commit (read your writes) |
| L26 | Random postings, credit memos, customers and renames | Page through each list on the live kernel and on its replay | Identical pages (property) |
| L27 | The same commands on both kernels | Page through the sales lists | Identical pages and cursors |
| L28 | A cursor the list did not hand out | Read with it | `FormatException` (400 `query.invalid-paging`), as before |

## 3. Open items per party (#251)

| # | Given | When | Then |
| --- | --- | --- | --- |
| L30 | Customer C | Post SI-1 (due 19 Nov) | In the same commit SI-1 is on `open-item.list?partyId=C` with remaining 434.00; a payment received opens its own (negative) item there too |
| L31 | C with SI-2 due 19 Nov, SI-10 due 19 Nov, SI-3 due 12 Nov, PR-1 dated 10 Nov | `open-item.list?partyId=C` | PR-1, SI-3, SI-2, SI-10: due date ascending, then document number in number order (series text, then number) |
| L32 | SI-1 open 434.00 | A payment applied for 200.00, then for 234.00 | After the first, SI-1 is listed with remaining 234.00; after the second SI-1 and the payment leave the open items in the same commit (the payment's item too once fully applied) |
| L33 | L32 settled | `settlement.unapply` of the second settlement | SI-1 is back with remaining 234.00, at its due-date position, and the payment's item with its remaining |
| L34 | PR-1 applied to SI-1 in full | `payment.reverse` PR-1; then `settlement.unapply` of its settlement and `payment.reverse` PR-1 again | The first reverse is refused `payment.applied` (Y48) and the open items stay as they were; after the unapply SI-1 is back with 434.00 next to PR-1 with −434.00; after the reverse PR-1's item is not listed (reversed, on `status=reversed`) and SI-1 stays with its full remaining |
| L35 | Items of C, D and another company | `open-item.list` without `partyId`; with `status=open`; with `status=closed`; with `status=reversed` | Without `partyId`: the company's open items in L31 order, never another company's. No `status` or `open`: open items only (amends Y81, which listed closed items unfiltered). `closed` / `reversed`: those items, same order, from their own index; reads O(page) |
| L36 | 6000 closed items and SI-7 open | Lookup `open-item?q=si-7` (the settlement picker) | SI-7 (and other open numbers starting `SI-7`), never a closed or reversed item; in number order; at most `limit`; reads O(limit) |
| L37 | SI-1 open | Simulate `settlement.apply-payment` that would close it | The open items read as before |
| L38 | Random invoices, credit memos, purchase invoices, payments received and made (EUR and USD), applications, unapplications and reversals | Read the open items of every party and of the company, paged | Exactly the items with remaining ≠ 0 and not reversed, each once, in L31 order, with their remaining amounts; per party and control account their open base amounts sum to the ledger balance; the replayed kernel reads the same (property) |
| L39 | A customer with 6000 settled items and 3 open ones | `open-item.list?partyId=` that customer | The 3 open items; reads O(page) |
| L40 | Vendor V with purchase invoices PI-1, PI-2 | `open-item.list?partyId=V` | PI-1 and PI-2 with their negative remaining, by due date; a payment made applied to PI-1 removes it |

## 4. Over REST (PostgreSQL)

| # | Given | When | Then |
| --- | --- | --- | --- |
| L50 | Customer C with SI-1 … SI-3 on the real host | `GET /queries/open-item.list?partyId=C&limit=2`, then `after` = `X-Next-After`; then post `settlement.apply-payment` paying SI-2; read again | 2 + 1 rows by due date; after the payment SI-2 is gone at once |
| L51 | Customers "Põhja Puit OÜ", "Aknad ja Uksed AS" | `GET /lookup/customer?q=puit`; `?q=hja` | Põhja Puit OÜ; none |
| L52 | Vendor V with 3 purchase invoices on 3 dates | `GET /queries/purchase.invoice-list?vendorId=V&limit=2` and the next page | Newest first, 2 + 1, the last page without `X-Next-After` |
| L53 | — | `GET /queries/sales.invoice-list?after=garbage` | 400 `query.invalid-paging` |

## Invariants (property-tested)

- Paging through any partition or list with any limit returns every row exactly once, in its order (L6, L23, L38).
- The open items read model equals the open items of the item streams; per party and control account their open
  base amounts equal the ledger balance (L38).
- Replay = state: rebuilding gives identical pages (L7, L26, L38); both kernels give identical pages (L9, L27).
- Simulate writes no index entry (L2, L37).

## Not in this change

The scheduler's `schedule.list` (`schedule.run-list` moved to a list index, decision 6) and the setup lookups (posting groups, tax categories,
product groups, vendor posting groups) still read their small categories whole (open question 6); the tenant-wide
`company.list` too. Full-text search, sorting by another column, and party-scoped pickers (open question 8).

## Open questions (with the test author's recommendation; the orchestrator decides)

**Decided** (orchestrator, 10 Nov 2026; ADR 0015): 1 list index derived from committed states, PostgreSQL schema 4;
2 prefix and word-start matching (amends ADR 0008's "contains"); 3 contacts by name, interactions and quotes newest
first, opportunities by expected close date latest first (they carry no creation date); 4 the unfiltered open-item list
shows open items; 5 accepted; 6 `schedule.run-list` moves to the list index in this change, setup lookups later; 7
accepted; 8 company-wide picker, party scoping is a follow-up.

1. **Mechanism.** A state-derived list index in the kernel (above) or one keyed `SyncProjection` per list whose
   row key is the sort key? Recommend the index: master data are records and publish no events (ADR 0006 item 4),
   and an event-keyed row cannot move when the sort key changes (a rename, a settlement closing an item whose event
   does not carry the due date). Needs an ADR (0014) and schema version bump on PostgreSQL.
2. **Lookups match prefixes, not substrings.** A substring cannot use an ordered index. Recommend: id prefix, or
   prefix of any word of the label or detail, case-insensitive (L24); this amends ADR 0008's lookup row ("contains")
   and narrows A17 ("`q` matches number or name"; its own examples `RECEIV` and `24` still hold). Alternative: PostgreSQL trigram search, which the in-memory kernel would have to
   imitate.
3. **CRM list orders** are not pinned by any spec. Tests assert only every-row-once, parity and O(page) for them.
   Recommend pinning: contacts by name; opportunities, interactions and quotes newest first.
4. **The unfiltered open-item list** shows open items only (L35, amending Y81's "all"), because the customer
   record's related list passes only `partyId`. Closed and reversed items stay reachable with `status`.
5. **Two filters at once** read the narrower partition and check the other: O(rows of that filter), not O(page).
   Recommend accepting; a composite partition per filter pair can come when a combination is slow.
6. **Scheduler lists** (`schedule.run-list` grows by one row per run, X65) and the setup lookups still read whole
   categories. Recommend moving `schedule.run-list` in this change too (same index), setup lookups later.
7. **Name order "ignoring case"** is ordinal after upper-casing (invariant), the same as today's
   `StringComparer.OrdinalIgnoreCase`; it is not Estonian alphabetical order (Õ, Ä, Ö, Ü after Z). Recommend
   keeping it until a collation decision.
8. **The open-item picker is company-wide** (a lookup has no filters), so the payment form offers other parties'
   items; the command refuses them. A party-scoped picker needs lookup filters: a follow-up.
