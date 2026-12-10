# ADR 0026: Search, sort and filters on every list — how the lists serve them

Status: accepted for #364 (spec `docs/specs/list-usability-2.md`). Date: 2026-12-02.
Decided by the implementer under the delegation of 5 Nov; Villem reviews afterwards.

**Context.** #245 (`docs/specs/slice-4/list-usability.md`) gave the six document and party lists search, sorting and a
filter bar on their list indexes. #364 gives every other list with a grid view the same contract. Two kinds of list
remain: those over a list index (open items, accounts, currencies, contacts, opportunities, quotes, inbox, and inbound
e-invoices over their read model, item 8) and those read whole in memory within a cap (setup lists, calendars, projects,
resources, time and expenses, contracts, schedules, people; spec open question 5, no new indexes).

**Decision.**

1. **One in-memory list helper.** `ListPaging.Page` (Kernel.Abstractions) applies to rows read whole exactly what the
   row type declares: `[Searchable]` members by word start (`ListKeys.SearchMatches`), `[Filter]` members by equality
   (exactly, ordinal; ids also as the same GUID in any notation; yes/no as `true` / `false`), `[RangeFilter]` dates
   inclusive, and the request's
   `[Sortable]` column (or the row type's default order) then the list's key in the same direction, so `-x` is the
   exact reverse of `x`. Text sorts upper-cased ordinal; a list passes its own key for codes (ordinal) and numbers.
   `ListPaging.Keep` is the same row check for the index lists, so both kinds agree on what matches.
2. **In-memory cursors are bound to their query** (LV9, LU27 for every list): `m2.` + a 16-hex FNV-1a hash of the
   tenant, the company, the row type, the sort and the request's search, filters and ranges + the last row's key only (its
   id or code, never a value it was sorted by, so no name or e-mail travels in an address or header; review m2). The next
   page resumes after that row in the sorted rows; a row no longer listed, or any other query, refuses the cursor
   (`FormatException`, on REST 400 `query.invalid-paging`), and the web app then reads the list again from its first
   page (review m4). The list index cursors (`s1.`) use the same hash of the request (`ListCursors.Hash`, filter values
   as given). The hash only keeps a cursor to its own query: it is not tamper-proof and grants nothing; a read sees only
   its scope's company, whatever the cursor says.
3. **Index lists: `ListIndexReads.ListScan`.** Like `DocumentScan` but with any default order: in the default order the
   narrowest filter's partition, with a date-first default key's range as a key range; in another order that column's
   `|sort:{column}` partition; everything else checked on each row (a filtering scan within the LU14 budget).
   `ListIndexScan.KeepAsync` checks a condition that reads another state (a contact's company name, an opportunity's
   contact name, LV32/LV33), with one read per referenced record per page.
4. **New partitions and index versions** (PostgreSQL rebuilds on the next start, ADR 0015 item 4):
   - `payments.open-item-list` v2: under each status, `|kind:{kind}` and sort partitions `number`, `partyName`,
     `postingDate` (due date stays the default key);
   - `finance.account-list` v2: `|sort:name`;
   - `crm.opportunity-list` v3 (v2 had another default key on this branch): `|sort:name` (name, then id). The default key stays ADR 0015 item 8's (the close date
     reversed, then the name, read ascending: latest first, then name A to Z, then id); `sort=expectedCloseDate` reads it
     descending, the exact reverse, and a close date range is a key range with its ends swapped. The opportunity name is
     not personal data, so its key holds the whole name (upper-cased, cut at 100 characters);
   - `crm.quote-list` v3 (v2 had the shown number on this branch): sort partitions `number`, `customerName`, `validUntil`, each then the number in number order
     and the revision (`SQ-1`, `SQ-1/2`, `SQ-2` … `SQ-10`; a draft without a number first), as the default key after the
     quote date (review M2);
   - `inbox.item-list` v2: `|sort:fileName`;
   - the read model `e-invoicing.inbound-order` v3 (item 8).
   Currencies and contacts sort by one column each and need no new partition.
5. **Personal data in sort keys.** A party's or customer's name in a sort key keeps only its first three characters
   (`ListKeys.PersonalText`, spec personal-data decision 3), as on the sales invoice list: open items by party and
   quotes by customer sort by that prefix, then by number. Contact e-mail is searched by a scan of the states, never
   held in a key (spec open question 6).
6. **Ties where the spec names no key.** Inbound e-invoices tie by arrival (their log position) in the sort's direction,
   so items of one moment keep the order they arrived in (LV41); the schedule list's default order is now the code (spec
   open question 4), no longer the name.
7. **Yes/no filters on REST.** A `[Filter]` on a `bool` member takes exactly `true` or `false`; anything else is 400
   `query.invalid-filter` (LV5). The web app shows it as *All* / *Yes* / *No* and keeps only `true` / `false` from the
   address (LV53, LV58).
8. **Inbound e-invoices list over their read model** (review M1, LV41, LV42). A list index lists a state, and an inbound
   e-invoice's state does not hold when it arrived (the commit time and log position are known only to the event log;
   adding them to `e-invoice.received` would change a stored event the approved tests pin). So the order read model
   `e-invoicing.inbound-order` (v3, rebuilt from the log on the next start) is the index: per company an `id` row with
   the e-invoice's place and status, and entries newest and oldest received first, for the company and under each status,
   keyed by the moment, then the log position. A status change moves its status entries; the status follows the state's
   fold, and the list checks each row's status on its state, so a row never shows under a status it does not have. A page
   reads its entries and the state of each listed row (O(page) unfiltered, by status, either direction); a search is a
   filtering scan within the LU14 budget; each vendor's name is read once per page. The rows hold no received text (no
   seller, number or amount), so no personal data. **Release note:** after the deploy the read model rebuilds from the
   log (v3) in the background; until it has caught up, the inbound e-invoice list shows only the e-invoices rebuilt so far.
9. **Partition labels and fixed codes are not personal data** (reviews m5, M1, m1 and the security re-review of #364). The
   kernel's list-index check searches the whole partition, and the sort key, for any four-character piece of a person's
   sealed texts (spec list-usability-2 section 4) after masking only what cannot be personal data: every GUID (the company
   and record ids), the word partition (`|words`), a sort partition's column (`|sort:{identifier}`) and each filter's name
   (`|{identifier}:`, identifier `[a-z][A-Za-z-]*`) **only when the installed queries declare it** (a `[Filter]`,
   `[RangeFilter]` or `[Sortable]` member's name as partitions spell it: the name itself, and for an id or number
   reference its kebab-case stem, `partyId` → `party`, `companyContactId` → `company-contact`, `invoiceNo` → `invoice`),
   and a declared filter's value that is one of **that filter's own** fixed codes: its `[Option]` values, or its
   `[FixedCodes]` (codes that are not offered as options because the list takes others too: the inbox kinds of
   `InboundKinds`, the default pipeline's stages). `|owner:person` stays searched although `person` is an option of
   another filter. The catalog builds the names and the codes per filter once, in `ModuleCatalog.Build`
   (`PartitionLabels`, `PartitionCodes`); the check masks each distinct partition once and looks each piece up in a set of
   the four-character windows (linear in the entries' length). An architecture test builds the partitions of every state
   of a seeded demo company and finds no label the catalog leaves unmasked, so a refactor that drops a `[Filter]` fails
   there. Nothing is split off unchecked, so an undeclared name (`|maasikas:x`, `|sort:maasikas`, LV78) and a person's
   text anywhere else, with or without `|`, are refused; a private customer named "Posting", "Number", "Open", "Sales" or
   "Payment" is invoiced, pays and is listed, and a name of the letters a–f is not refused for a GUID's hex.

   **What it is not.** A safety net for our own trusted, in-process modules, catching a key built from the wrong value; not
   a boundary against an adversarial plugin, which could encode a name (reverse it, transliterate it, hash it) past any
   such search. It does no Unicode normalisation (a decomposed "õ" is another text) and finds pieces of four characters,
   so a whole name of three letters or fewer (and the three-character sort prefix of decision 3) may appear in a key.
