# List usability 2 — search, sort and filters on every list

**Goal.** Villem, 2 Dec 2026: "Puudu on palju elementaarseid asju nagu filtreerimine listides." #245
(`docs/specs/slice-4/list-usability.md`) gave the six document and party lists search, sorting by a header and a filter
bar. Every other list still has none, or has server filters the screen never offers: open items cannot be narrowed to
purchase invoices or to what is due this week, the chart of accounts cannot be searched, a project, contract, contact
or quote is found only by scrolling. Open items show raw codes (`purchase-invoice`) and amounts wrap (`-11.86` over
`EUR`). This change gives every list with a grid view the same contract: search, sortable headers, a filter bar for
its option, yes/no and date filters, option labels in both languages, and money on one line, right-aligned.

**Status.** Draft by the test author, 2 Dec 2026; open questions carry the test author's choices (the orchestrator
decides and logs them on #194). Builds on `docs/specs/slice-4/list-usability.md` (#245, ids LU), whose contract, read
bounds, scan budget, cursor binding and screen behaviour (LU1–LU69) apply unchanged unless amended here. Amends LU1
(the "other queries" with no search), LU7 (its example list), LU61/LU62 (yes/no filters) and list-usability "Not in
this change" (search, sort and filters on the CRM lists, the chart of accounts, currencies, open items and setup lists).

**Issues.** #364; section 7 #327.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** read or action · **Then** rows, what the
person sees, or a typed error (`code`, `field`). Company EE with the Estonian pack. Labels are given en / et; every new
label exists in both. "Reads O(page)" is the bound of paged-read-models: a page of *n* rows takes at most
4 × (*n* + 1) + 20 states (`CountingStateStore`). A **filtering scan** is LU14's: batches of at least
`ListIndexReads.ScanBatch` rows, at most `ListIndexReads.ScanBudget` index rows per page, then an early page with a
cursor. Ids start at LV1.

## 1. The lists of this change

What each list declares on its row type (`[Searchable]`, `[Sortable]`, `[Filter]`, `[RangeFilter]`, LU section 1).
"(asc)" / "(desc)" marks the default order. Filters marked * are shown in the filter bar (an option or yes/no column,
or a range); the others are taken on REST and MCP only (open question 1).

| Query | `search` | `sortable` (default) | `filters` | `ranges` |
| --- | --- | --- | --- | --- |
| `open-item.list` | number, partyName, paymentReference | number, partyName, postingDate, dueDate (asc) | kind\*, partyId, currency, status\* | postingDate\*, dueDate\* |
| `account.list` | no, name | no (asc), name | category\*, blocked\*, directPosting\* | — |
| `currency.list` | code, name | code (asc) | — | — |
| `calendar.list` | code, name | code (asc) | — | — |
| `customer-posting-group.list` | code, description | code (asc) | — | — |
| `vendor-posting-group.list` | code, description | code (asc) | — | — |
| `product-posting-group.list` | code, description | code (asc) | — | — |
| `general-posting-setup.list` | businessGroup, productGroup | businessGroup (asc), productGroup | businessGroup, productGroup | — |
| `tax-category.list` | code, name | code (asc) | treatment\* | — |
| `accounting-period.list` | — | start (desc) | status\* | start\* |
| `number-series.list` | code, prefix | code (asc) | — | — |
| `project.list` | code, name | code (asc), name | billingMethod\* | — |
| `resource.list` | name | name (asc) | blocked\* | — |
| `project-entry.list` | projectCode, resourceName, description | date (desc), projectCode | projectCode, kind\*, billable\*, status\* | date\* |
| `contract.list` | code, description, customerName | code (asc), customerName, startDate | customerId, interval\* | startDate\* |
| `contact.list` | name, companyName, email | name (asc) | kind\*, companyContactId | — |
| `crm.opportunity-list` | name, contactName | name, expectedCloseDate (desc) | contactId, stage, ownerId, status\* | expectedCloseDate\* |
| `sales.quote-list` | number, customerName | number, customerName, quoteDate (desc), validUntil | customerId, opportunityId, status\* | quoteDate\*, validUntil\* |
| `e-invoice.inbound-list` | seller, number, purchaseInvoiceNo | receivedAt (desc) | status\* | — |
| `inbox.items` | fileName, sender | receivedAt (desc), fileName | status\*, kind | — |
| `schedule.list` | code, name | code (asc), name | enabled\*, lastOutcome\* | — |
| `identity.people` | name, email | name (asc), email | status\* | — |

The six lists of LU1 are unchanged. Every other query (related lists only: `crm.interaction-list`,
`account.journal-line-list`, `attachment.list`, `email.list`, `e-invoice.outbound-list`, `schedule.run-list`, and the
tenant-wide `company.list`) keeps empty `search`, `sortable` and `ranges` (open question 9).

**Orders.** A sort orders by the column, then by the list's key in the same direction: the document number in number
order (open items: series text, then the number numerically, paged-read-models L31; quotes: by quote number, the
series text then the number as a number, then by revision ascending, so SQ-2's revision 2, shown `SQ-2/2`, sorts
between SQ-1 and SQ-3, never by its shown text; a draft quote without a number before every number, then by id), the code or number
ordinal (master data and setup), else the row id; `sort=-x` is exactly the reverse of `sort=x`. One exception keeps
an approved order (ADR 0015 item 8, review m8 of #271): opportunities by expected close date are latest first, then by
name A to Z (upper-cased invariant, ordinal), then by id; that is the default and `sort=-expectedCloseDate`, and
`sort=expectedCloseDate` is its exact reverse. Names, descriptions
and other text compare upper-cased invariant, ordinal (LU open question 4), except **names of persons in a list
index's sort key**: open items by party (`partyName`) and quotes by customer (`customerName`) keep only the name's first
three characters, upper-cased (personal-data decision 3, ADR 0026 item 5), so they sort by that prefix, then by number
("Acme AS" and "Acme OÜ" mix by number; open question 11); codes, account numbers, project codes and
prefixes ordinal; dates and timestamps chronologically. Defaults keep today's orders where a spec pinned them (L21:
accounts by number, currencies by code, open items by due date; ui-polish U40–U46: setup by code, periods latest
first; paged-read-models open question 3: contacts by name, opportunities latest expected close first, quotes newest
first; inbound-channels IN14: inbox newest first; identity I31: people by name).

**Yes/no filters (new).** `[Filter]` on a `bool` member is an equality filter whose values are exactly `true` and
`false`; anything else (`yes`, `True`, `1`, empty) is 400 `query.invalid-filter` with the parameter as field (as LU5).
The screen shows it as a select *All* / *Kõik*, *Yes* / *Jah*, *No* / *Ei*.

**Options instead of codes.** Columns whose values are a fixed list carry `[Option]` labels so lists show words, the
filter bar offers them and REST refuses other values (LU5):

| Column | Options (value: en / et) |
| --- | --- |
| `open-item.list` kind | `sales-invoice`: Sales invoice / Müügiarve · `sales-credit-memo`: Sales credit memo / Müügi kreeditarve · `payment`: Payment / Makse · `purchase-invoice`: Purchase invoice / Ostuarve · `purchase-credit-memo`: Purchase credit memo / Ostu kreeditarve |
| `open-item.list` status | `open`: Open / Avatud · `closed`: Closed / Suletud · `reversed`: Reversed / Storneeritud |
| `inbox.items` status | `new`: New / Uus · `done`: Done / Valmis · `dismissed`: Dismissed / Kõrvale jäetud |
| `identity.people` status | `active`: Active / Aktiivne · `invited`: Invited / Kutsutud · `revoked`: Revoked / Eemaldatud |

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV1 | The shipped modules | Read `GET /contracts` (UI metadata `queries`) | Each list of the table has exactly its `search`, `sortable`, `defaultSort` (`"dueDate"`, `"-start"`, …), `filters` and `ranges`; the related-only queries above have empty `search`, `sortable` and `ranges` and no `defaultSort` |
| LV2 | — | Read the columns of the option table | Type `enum` with exactly those options in that order, every label in both languages and the Estonian label never the code |
| LV3 | — | Read `account.list` `blocked`, `directPosting`; `resource.list` `blocked`; `project-entry.list` `billable`; `schedule.list` `enabled` | Columns of type `boolean` that are `filters` |
| LV4 | A toy row with `[Filter] bool Blocked`, `[Searchable] string? Email` (nullable text) and `[Sortable] DateTimeOffset ReceivedAt` | `QueryDefinition.For` | Builds: `Filters` has `blocked`, `Searchable` has `email`, `Sortable` has `receivedAt` (a yes/no filter, search on optional text and a timestamp sort are allowed; LU3's refusals stand) |
| LV5 | `account.list` on REST | `?blocked=yes`; `?blocked=True`; `?blocked=` ; `?directPosting=1` | 400 `query.invalid-filter`, field `blocked` (`directPosting`) |
| LV6 | `open-item.list` on REST | `?kind=invoice`; `?kind=Sales-invoice`; `?status=paid`; `?dueDateFrom=1.11.2026`; `?postingDateTo=2026-02-30`; `?sort=amount`; `?sort=remaining` | 400 `query.invalid-filter` (fields `kind`, `kind`, `status`, `dueDateFrom`, `postingDateTo`); 400 `query.invalid-sort` (field `sort`, the message names `dueDate`) |
| LV7 | A list whose query searches nothing (`crm.interaction-list`) | `?q=call` | 400 `query.unknown-filter`, field `q` (LU7 with another example: the chart of accounts now searches) |
| LV8 | `project.list`, `accounting-period.list` on REST | `?interval=monthly` (a filter of another list); `?startFrom=2026-01-01` on `project.list`; `?q=2026` on `accounting-period.list` | 400 `query.unknown-filter` with that parameter as field |
| LV9 | `project.list?sort=name&limit=1` and its `X-Next-After` | The next page with the same query; the same cursor with `sort=-name`, `q=web` or `billingMethod=fixed-price` | The same query continues; the others 400 `query.invalid-paging` (field `after`): LU27 holds for lists read in memory too |

## 2. Search, sort and filters on the server

Every rule of list-usability section 2 holds for every list of the table: search matches word starts of the
searchable columns (LU10), keeps the list's order and pages with cursors; each row is returned once; an equality filter
keeps the rows whose column equals the value; a range keeps the rows whose date is within both ends, inclusive, either
end optional, `From` after `To` an empty list (LU32).

**The examples of open items** (section 2.1): company EE; customers *Acme OÜ* (C, 14 days) and *Acme AS* (D, 14 days; the same three-letter prefix ACM), vendor
*Tarnija AS* (V, 14 days); SI-1 to C posted 1 Nov (due 15 Nov, 124.00 EUR); SI-2 to D posted 3 Nov (due 17 Nov,
434.00 EUR); PI-1 from V posted 4 Nov (due 18 Nov, −62.00); SI-3 to C posted 10 Nov (due 24 Nov, 124.00 USD); PR-1
received from D on 12 Nov, 50.00, applied to nothing (due 12 Nov, −50.00); SI-4 to D posted 20 Nov (due 4 Dec) and
fully paid by PR-2 on 25 Nov (both closed).

### 2.1 Open items

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV10 | The examples | `open-item.list` with no parameters | PR-1, SI-1, SI-2, PI-1, SI-3: open items by due date then number (L31, unchanged), never SI-4 or PR-2 |
| LV11 | The examples | `kind=purchase-invoice`; `kind=payment`; `kind=sales-invoice` | PI-1; PR-1; SI-1, SI-2, SI-3 |
| LV12 | The examples | `kind=sales-invoice&status=closed`; `kind=payment&status=closed` | SI-4; PR-2 (status keeps choosing the open, closed or reversed items, L35) |
| LV13 | The examples | `dueDateFrom=2026-11-15&dueDateTo=2026-11-18`; only `dueDateTo=2026-11-15`; `dueDateFrom=2026-11-19` | SI-1, SI-2, PI-1; PR-1, SI-1; SI-3 |
| LV14 | The examples | `postingDateFrom=2026-11-03&postingDateTo=2026-11-10`; with `kind=sales-invoice` | SI-2, PI-1, SI-3 (in due-date order); SI-2, SI-3 |
| LV15 | The examples | `currency=USD`; `currency=EUR`; `currency=usd` | SI-3; the other four; none (currency codes are exact, not an error) |
| LV16 | The examples | `q=tarnija`; `q=as`; `q=acme`; `q=oü`; `q=si-`; `q=13` (SI-1's payment reference) | PI-1; PR-1, SI-2, PI-1; PR-1, SI-1, SI-2, SI-3; SI-1, SI-3; SI-1, SI-2, SI-3; SI-1 |
| LV17 | The examples | `sort=number`; `sort=-number`; `sort=partyName`; `sort=-partyName`; `sort=postingDate`; `sort=-dueDate` | PI-1, PR-1, SI-1, SI-2, SI-3 (number order: series text, then number); its exact reverse; PR-1, SI-1, SI-2, SI-3 (both Acmes: prefix ACM, then number), PI-1 (TAR); the exact reverse; SI-1, SI-2, PI-1, SI-3, PR-1; SI-3, PI-1, SI-2, PR-1, SI-1 |
| LV18 | The examples | `partyId=D&kind=payment`; `partyId=C&dueDateTo=2026-11-20` | PR-1; SI-1 |
| LV19 | 1 500 open sales invoices posted on days 1-15 to *Acme AS* (45 days) and on days 16-30 to *Acme OÜ* (14 days), and 3 purchase invoices of V | `kind=purchase-invoice` limit 20; each sortable column in both directions, limit 20; `dueDateFrom` = `dueDateTo` = one due date, limit 20 | The 3; the right first 20 rows of each order (by party: prefix, then number); that day's items in order; each first page reads O(page) (kind is a partition, each sort order a partition, a due-date range a key range of the due-date order) |
| LV20 | Random invoices, credit memos, purchase invoices, payments received and made (EUR and USD), applications, unapplications and reversals; customers *Acme OÜ* and *acme AS* | Any combination of `q`, `sort`, `kind`, `partyId`, `currency`, `status` and both date ranges, any limit, followed through every cursor | Exactly the rows of the list with the same `status` (and nothing else) that satisfy every condition, in the requested order (due date then number without a sort), each once; the replayed kernel reads the same (property) |

### 2.2 Chart of accounts and setup

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV21 | The chart 1000 Cash, 1200 Receivables (no direct posting), 1210 Doubtful receivables, 2100 Payables (no direct posting), 2410 VAT payable (blocked), 2800 Share capital, 3000 Revenue, 4000 Purchases | `account.list` `q=receiv`; `q=12`; `q=VAT`; `q=capital`; `q=eivables`; `q=` blank | 1200, 1210 (number order); 1200, 1210 (number prefix); 2410; 2800; none (not a word start); every account |
| LV22 | The same | `category=liability`; `blocked=true`; `blocked=false`; `directPosting=false`; `category=liability&directPosting=false`; `q=receiv&category=asset` | 2100, 2410; 2410; every account but 2410; 1200, 2100; 2100; 1200, 1210 |
| LV23 | The same | no sort; `sort=name`; `sort=-name`; `sort=-no` | By number; 1000, 1210, 2100, 4000, 1200, 3000, 2800, 2410 (by name upper-cased, ordinal: Cash, Doubtful receivables, Payables, Purchases, Receivables, Revenue, Share capital, VAT payable); the exact reverse; 4000 … 1000 |
| LV24 | Customer posting groups DOMESTIC and EU; tax categories STD (normal) and ZERO (zero-rated); number series SI and PI | `customer-posting-group.list?q=eu`; `tax-category.list?treatment=zero-rated`; `number-series.list?q=pi-` | EU; ZERO; PI (prefix `PI-`) |
| LV25 | Periods of 2026 (12, latest first) with June closed | `accounting-period.list?status=closed`; `?startFrom=2026-04-01&startTo=2026-06-30`; `?sort=start` | June; June, May, April; January … December |
| LV26 | General posting setup DOMESTIC×SERVICES, EU×SERVICES, DOMESTIC×GOODS | `general-posting-setup.list?q=eu`; `?sort=-businessGroup` | EU×SERVICES; EU first, then DOMESTIC×SERVICES, DOMESTIC×GOODS (product group descending within the business group) |

### 2.3 Projects, resources, time and expenses, contracts

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV27 | Projects WEB-1 "Acme web shop" (time and materials), FIX-1 "Acme support contract" (fixed price), MS-1 "Acme intranet" (milestones) | `project.list` `q=support`; `billingMethod=milestones`; `sort=-code`; `sort=name` | FIX-1; MS-1; WEB-1, MS-1, FIX-1; WEB-1 ("Acme web shop"), FIX-1, MS-1 |
| LV28 | Resources Mari Maasikas, Jaan Tamm (blocked) | `resource.list` `q=tamm`; `blocked=false` | Jaan Tamm; Mari Maasikas |
| LV29 | WEB-1's month (E1 2 Nov, X1 2 Nov expense, E2 3 Nov, E3 4 Nov, E4 5 Nov not billable), X1 and E2 approved | `project-entry.list` with no parameters; `kind=expense`; `billable=false`; `status=approved`; `dateFrom=2026-11-03&dateTo=2026-11-04`; `q=checkout`; `q=jaan` | Newest first (E4, E3, E2, then E1 and X1 by id); X1; E4; X1, E2; E3, E2; E3, E2; Jaan Tamm's entries |
| LV30 | Contracts CT-1 (Acme OÜ, monthly from 1 Nov), CT-2 (Beta OÜ, quarterly from 1 Oct), CT-3 (Acme OÜ, yearly from 1 Dec) | `contract.list` `interval=quarterly`; `startDateFrom=2026-11-01`; `sort=-startDate`; `q=beta`; `customerId=C&interval=yearly` | CT-2; CT-1, CT-3; CT-3, CT-1, CT-2; CT-2; CT-3 |
| LV31 | Random projects' entries (time and expense, billable or not, submitted, approved, rejected) and random contracts | Any combination of the list's search, sort, filters and range, any limit, through every cursor | Exactly the matching rows of the unfiltered list, in the requested order, each once (property) |

### 2.4 Contacts, opportunities, quotes

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV32 | Company contacts Põhja Puit OÜ (info@pohjapuit.ee) and Aknad AS (info@aknad.ee); person Mari Maasikas (mari@pohjapuit.ee) at Põhja Puit | `contact.list` `q=mari`; `q=pohjapuit`; `q=põhja`; `q=info`; `kind=person`; `q=aasikas` | Mari Maasikas; Mari Maasikas and Põhja Puit OÜ (`@` and `.` split words, so the e-mail domain is a word start, open question 6); the same two (Mari's company name is Põhja Puit OÜ); Aknad AS and Põhja Puit OÜ; Mari Maasikas; none (not a word start). Rows by name |
| LV33 | Opportunities "Website rebuild" (15 Dec), "ERP rollout" (31 Jan 2027), "Support" (30 Nov), "ERP rollout" won | `crm.opportunity-list` `q=erp`; `status=won`; `expectedCloseDateTo=2026-12-31`; `sort=name` | ERP rollout; ERP rollout; Website rebuild, Support (latest first); ERP rollout, Support, Website rebuild |
| LV34 | Quotes (numbered when issued) SQ-1 (*Acme OÜ*, 5 Nov, valid 30 Nov, declined), SQ-2 (*Acme AS*, 10 Nov, valid 20 Nov) revised and issued again as `SQ-2/2` (sent), SQ-3 (*Acme OÜ*, 12 Nov, valid 12 Dec, accepted) and a draft without a number (*Beta AS*, 15 Nov, valid 15 Dec) | `sales.quote-list` with no parameters; `status=sent`; `status=draft`; `quoteDateFrom=2026-11-06`; `validUntilTo=2026-11-30`; `sort=validUntil`; `sort=number`; `sort=-number`; `q=sq-1`; `q=sq-2`; `q=beta`; `q=acme`; `sort=customerName`; `sort=-customerName` | The draft, SQ-3, SQ-2/2, SQ-1 (newest first); SQ-2/2; the draft; the draft, SQ-3, SQ-2/2; SQ-2/2, SQ-1; SQ-2/2, SQ-1, SQ-3, the draft; the draft, SQ-1, SQ-2/2, SQ-3 (a quote without a number first; SQ-2/2 as SQ-2 revision 2); SQ-3, SQ-2/2, SQ-1, the draft; SQ-1; SQ-2/2; the draft; SQ-3, SQ-2/2, SQ-1; SQ-1, SQ-2/2, SQ-3 (prefix ACM, then number), the draft (BET); the exact reverse |
| LV35 | Random contacts, opportunities (names repeating, in mixed case, on shared dates) and quotes (issued, accepted, declined, revised and issued again; customers *Acme OÜ* and *acme AS*) | Any combination of each list's search, sort, filters and ranges, any limit, through every cursor | Exactly the matching rows of the unfiltered list, in the requested order, each once (property). Opportunities without a sort or with `sort=-expectedCloseDate`: latest expected close first, then name A to Z (upper-cased, ordinal), then id (m8); `sort=expectedCloseDate` the exact reverse; `sort=name` by name, then id |
| LV36 | 600 issued quotes of *Acme OÜ*, *Beta AS* and *Acme AS* on 30 dates | `sales.quote-list` `sort=customerName`, `sort=-customerName`, `sort=validUntil`, `sort=-validUntil`, `sort=number` limit 20 | The right first 20 (by customer: prefix, then number); each first page reads O(page) (sort partitions of the quote index) |

### 2.5 Inbox, inbound e-invoices, schedules, people

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV37 | Inbox items p1.pdf (upload, 10:00, dismissed) and statement.xml (mailbox from billing@vendor.example, 11:00, new); another company's other.csv | `inbox.items` `status=new`; `status=dismissed`; `q=billing`; `q=p1`; `q=other`; `sort=fileName`; `sort=-receivedAt` | statement.xml; p1.pdf; statement.xml (the sender's word start); p1.pdf; none (never another company's); p1.pdf, statement.xml; statement.xml, p1.pdf (the default) |
| LV38 | Schedules `exchange-rates` "Exchange rates" (enabled) and `month-end` "Month end" (paused) | `schedule.list` `enabled=false`; `enabled=true`; `q=month`; `sort=-code`; `sort=name` | month-end; exchange-rates; month-end; month-end, exchange-rates; exchange-rates, month-end |
| LV39 | admin@dev (active, Admin), accountant@dev (active, Accountant), an invitee (invited) on the real host | `identity.people` `q=accountant`; `status=invited`; `sort=-email` | accountant@dev; the invitee; by e-mail descending |
| LV41 | A-1001 at 10:00 and A-1002 at 11:00 from *Kontoritarbed OÜ* (received), an unreadable file at 12:00 and B-7 at 12:00 after it | `e-invoice.inbound-list` with no parameters, `sort=-receivedAt`, `sort=receivedAt` (limits 1, 3, 100); `status=unreadable`; `status=received`; `q=a-100`; `q=kontori`; `q=toritarbed`; a cursor of the default order with `sort=receivedAt` or `status=received` | B-7, the unreadable file, A-1002, A-1001 (newest first; ties by arrival in the sort's direction, so the later arrival first); the same; the exact reverse; the unreadable file; B-7, A-1002, A-1001; A-1002, A-1001; the three readable ones; none (not a word start); `FormatException` (400 `query.invalid-paging`, LU27) |
| LV42 | 302 inbound e-invoices a minute apart, 2 of them unreadable | The first page of 20 newest first; of `sort=receivedAt`; of `status=unreadable`; every page by 7 and by 13 | The newest 20, the oldest 20, the 2 unreadable newest first; every row once in order; each first page reads O(page) (a list index: the received-at key, a status partition) |
| LV43 | A-1001 received (the holder), an unreadable file, C-5 with a problem (needs attention) and the corrected A-1001 recorded as a duplicate | Discard the holder; reopen it; discard it again; accept the duplicate; convert it into a purchase invoice; discard C-5; reopen it. After each step read the list and each status list | Each step moves the e-invoice to its new status list in the same commit: discarded, received, discarded, received, converted, discarded, needs attention; every status list is exactly the e-invoices whose state has that status, in the whole list's order |
| LV44 | Random sequences of receives (with and without problems), unreadable files, recorded duplicates, discards, reopens, accepted duplicates and conversions over five e-invoices and two numbers | After each sequence read the list and each status list, live and on the replayed kernel | Each status list is exactly the e-invoices whose folded state has that status; the whole list holds every e-invoice once (property: the read model's status equals the fold's) |
| LV45 | PostgreSQL; four e-invoices (one discarded) read through every status and both orders; then the database as a version 2 deployment left it (the inbound order read model at version 2, some of its rows gone) | Start the kernel and catch up | The model is rebuilt from the log at version 3 and every page, whole and under each status, newest and oldest first, reads exactly as before (K10-style) |

### 2.6 Every list on REST

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV40 | The demo company with data in every list of the table (in memory) | For each list: its rows unfiltered (paged by 7); then each of its searchable columns with a word of a row, each filter with each value present, each range with bounds inside the data, each sortable column in both directions | A search, filter or range gives exactly the unfiltered rows that satisfy it, in the list's order; a sort gives every row once, ordered by the column; `-x` is the exact reverse of `x`; the unfiltered list is in its default order |

## 3. The list screen

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV50 | Every shipped grid view | Read `GET /views` | A view whose query has filters the screen can show (an equality filter on an option or yes/no column, or a range) names exactly those in `filters`: the equality filters in the query's order, then the ranges in the query's order. No view names another |
| LV51 | The shipped views | Read their `filters` | `open-item.list`: kind, status, postingDate, dueDate · `account.list`: category, blocked, directPosting · `tax-category.list`: treatment · `accounting-period.list`: status, start · `project.list`: billingMethod · `resource.list`: blocked · `project-entry.list`: kind, billable, status, date · `contract.list`: interval, startDate · `contact.list`: kind · `crm.opportunity-list`: status, expectedCloseDate · `sales.quote-list`: status, quoteDate, validUntil · `e-invoice.inbound-list`: status · `inbox.items`: status · `schedule.list`: enabled, lastOutcome · `identity.people`: status. The four document lists as LU62 |
| LV52 | *Open items* (real metadata) | Read the filter bar | *Kind* with *All* and the five kinds by label, *Status* with *All*, *Open*, *Closed*, *Reversed*, and the groups *Posting date* and *Due date* with *From* / *To*; picking *Purchase invoice* sends `kind=purchase-invoice`; *Due date* › *To* 15.11.2026 sends `dueDateTo=2026-11-15`. Estonian: *Liik* with *Kõik*, *Ostuarve*, …; *Maksetähtaeg* › *Alates* / *Kuni* |
| LV53 | *Chart of accounts*, *Resources* (real metadata) | Read and use a yes/no filter | *Blocked* is a select *All* / *Yes* / *No* (*Kõik* / *Jah* / *Ei*); *Yes* sends `blocked=true`, *No* `blocked=false`, *All* removes it |
| LV54 | Open items with kinds `purchase-invoice`, `sales-credit-memo` and `payment`, status `open` | Read the rows | The *Kind* cells read *Purchase invoice*, *Sales credit memo*, *Payment* (*Ostuarve*, *Müügi kreeditarve*, *Makse*) and *Status* *Open* (*Avatud*); no cell shows a raw code. A value outside the options (an item another module opened, open question 2) shows its code |
| LV55 | A list with money columns (open items *Amount*, *Open*), an item in USD | Read its money cell and the header | The amount and its currency on one line (`-11.86 USD`, never wrapped: the cell's `white-space` is `nowrap`, nothing inside it is a block), the cell and the header right-aligned (`text-align: right`) with the web app's stylesheet |
| LV56 | `/views/open-item.list?kind=payment&dueDateTo=2026-11-15&blocked=true&kind2=x` | Open it | *Kind* is *Payment*, *Due date* › *To* 15.11.2026, the first request carries exactly `kind=payment&dueDateTo=2026-11-15` (LU59–LU60: what the list does not take is dropped) |
| LV57 | A view with `filters` | `validateView` | An equality filter on a yes/no column is valid (amends LU61, which allowed option columns only); one on a text column without options stays `view.invalid-shape` at `filters[i].field` |
| LV58 | An address | `listParamsFromSearch` | A yes/no filter the view shows keeps `true` and `false` and drops anything else; an option filter keeps only its options |
| LV59 | A list showing its first page with a cursor | *Show more* is answered 400 `query.invalid-paging` (the cursor's row left the list, LV77) | The grid loads the list again from the first page, without `after`, and shows only that page; no error is shown and the refused cursor is not retried. Any other failure of a next page stays an error |

## 4. Personal data in list index partitions, and cursors

**The partition rule** (re-review M1 of #364, orchestrator decision; ADR 0026 item 9; personal-data decision 3). A list
index partition is text a module builds, e.g. `{company}|status:open|kind:payment` or `{company}|sort:partyName`. Before
the kernel looks for a person's texts in it (`personal-data.in-list-index`, any four-character piece of a sealed text of
the state, ignoring case), it masks only what cannot be personal data:

- every GUID (the company id that starts a partition, record ids);
- a sort partition's column, `|sort:{column}`, when an installed query declares that column `[Sortable]` (LV78);
- the word partition, `|words`, and, when an installed module declares a search source, the search partitions `|codes` and
  `|starts` (amended 22 Dec 2026, #122, docs/specs/global-search.md GS45). They are labels of the `search.*` indexes only: in
  any other index they are searched like any text;
- each filter's name, `|{name}:`, when an installed query declares that member `[Filter]` or `[RangeFilter]` (LV78);
- a filter value that is exactly one of the option values declared for that same filter (`status:open`,
  `kind:sales-invoice`, `kind:payment`, …: fixed codes, not a person's text); the code of another filter is not masked
  (LV79).

Everything else is searched as one string, never split on `|`, so a person's text is refused wherever it stands, also as
the value of a declared filter (LV70). A partition whose first part is not a GUID is searched from its start.

What the check is and is not (security re-review of #364): a safety net against mistakes of trusted in-process modules,
not a boundary against adversarial code (a plugin that base64-encodes or reverses a name gets past it; plugins are
bounded by the WebAssembly sandbox, design rule 6). It applies no Unicode normalisation (a composed and a decomposed
"õ" are different texts), and a whole name of three letters or fewer may appear (the prefix allowance of decision 3).

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV70 | A module listing people under `{company}\|email:{e-mail}`, `{company}\|owner:x-{name}-y`, or under the declared filters `{company}\|status:{name}` and `{company}\|kind:x-{name}` (values that are no option code) | Register Jane Doe (jane.doe@example.com), Mari Maasikas | Refused `personal-data.in-list-index`; nothing written (both kernels): a declared filter's name is masked, its value is not |
| LV71 | The same with the e-mail `jane\|doe@example.com` | Register | Refused: split on `\|` the value would read `jane` and a part `doe@example.com`; the whole partition is searched |
| LV72 | `{company}\|{name}`; `{name}\|sort:name`; `{name}` alone | Register Mari Maasikas | Refused: a part without a colon, or the first part, is the person's text |
| LV73 | `{company}\|status:open\|kind:sales-invoice\|sort:partyName\|sort:postingDate\|sort:number\|words`; on the open items, a private customer named Status, Number, Posting, Party, Payment, Open or Sales invoiced | Register; invoice the customer, record an unapplied payment and a payment applied to the invoice | Accepted and listed: the labels and option codes are masked; the open items list PR-1 open, SI-1 and PR-2 closed, under the customer's name |
| LV78 | `{company}\|maasikas:x`; `{company}\|sort:maasikas` (no installed query declares a filter or sort column `maasikas`); and `{company}\|status:open\|kind:sales-invoice\|postingDate:2026-11-05\|sort:postingDate\|sort:partyName\|sort:name` with those names declared | Register Mari Maasikas; register Status, Postingdate, Partyname under the declared one | The first two refused (an undeclared name in a label position is the person's text, orchestrator decision); the declared names, ranges and options are masked and the people listed |
| LV79 | "person" is an option of `kind` only; partitions `{company}\|owner:person`, `{company}\|status:person`, `{company}\|kind:person` | Register a person named "Person" | The first two refused (an option code is masked only as a value of its own filter); the last accepted |
| LV74 | `{company}\|sort:name` with the company id `abbacade-0000-4000-8000-00000000abba` | Register Abba, abba, abbacade; then abbacade under `{company}\|owner:{name}` | The first three accepted (the GUID is masked before the search); the last refused (the same letters as a filter value are the person's text) |

**Cursors of lists read in memory** (re-review m3; ADR 0026 item 2) hold only the last row's key (an id or a code), bound
to the tenant, the company, the list and the query.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV75 | Resources Mari Maasikas and Jaan Tamm; on PostgreSQL the people admin@dev, accountant@dev and an invitee | `resource.list?sort=-name&limit=1` (and `name`); `identity.people?sort=-email&limit=1` (and `email`, `name`, `-name`) | The cursor (`X-Next-After`), read as text, URL-decoded and as base64url, holds no name, no part of a name, no e-mail and no `@` |
| LV76 | Companies A and B, each with projects FIX-1 and WEB-1 | A's `project.list?sort=code&limit=1` cursor, used in A and in B | In A the next page is WEB-1; in B it is refused (`FormatException`, on REST 400 `query.invalid-paging`) |
| LV77 | WEB-1's month, all entries submitted | `project-entry.list?status=submitted&limit=1` gives E4 and a cursor; approve E4; read the next page with the cursor | Refused (400 `query.invalid-paging`); a fresh read starts at E3 (the web app reloads, LV59) |

## 5. Required filters (amendment for `docs/specs/planning.md`, #492)

Some grid queries cannot answer without certain filters: Planning's plan grids need `itemNo` and `locationCode`, and
refuse a read without them (`query.parameter-required`). Until now such a grid would show that refusal as an error
on first open. Everything else in sections 1 to 4 is unchanged.

- **Contract.** `[Filter]` gains `Required` (default false). UI metadata lists such filters in `filterRequired`. The
  query still refuses a read without them, so the server stays the only judge.
- **Screen.** While any required filter of the view is empty, the grid sends **no** list request and shows the preview
  text of production-web (PW115): *Fill in {field} to see this.* / *Selle nägemiseks täida {field}.*, with {field} the
  first empty required filter's label, in the view's filter order. *Clear filters* (LU55) clears the required filters
  too and shows the text again. Search, sort and the other filters keep their values in the address meanwhile.
- **Validation.** A view of a query with required filters must name each of them in `filters` (`validateView`:
  `view.invalid-shape` at `filters`, naming the missing one), so a person can always fill them in.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV80 | A query with `[Filter(Required = true)] itemNo` and `locationCode` | Generate the UI metadata | `filterRequired` is [`itemNo`, `locationCode`], in the query's order |
| LV81 | *Material requirements*, no address parameters | Open it | No list request is sent. The grid shows *Fill in Item to see this.* (et: *Selle nägemiseks täida Kaup.*) |
| LV82 | LV81 | Pick DOOR; then PLANT | After DOOR: *Fill in Location to see this.*, still no request. After PLANT: one request `itemNo=DOOR&locationCode=PLANT`, from page 1 |
| LV83 | LV82 | *Clear filters* | Both are cleared and the text of LV81 shows; no request is sent |
| LV84 | A view of that query whose `filters` leaves out `locationCode` | `validateView` | `view.invalid-shape` at `filters` (args `missing` locationCode) |

## 6. Single-date filters (amendment for `docs/specs/planning.md`, #544)

Some queries take a single calendar date parameter (not a From/To range): Planning's plan grids (`planning.requirements`,
`planning.proposals`) accept `asOf` (*Planning date* / *Planeerimise kuupäev*), defaulting on the server to
`ReadScope.Today` when omitted. Everything else in sections 1 to 5 is unchanged.

- **Contract.** Unchanged: a `[Filter]` (not `[RangeFilter]`) on a `DateOnly` column is already emitted in `filters`
  with column `type: "date"`.
- **Screen.** A view filter naming an equality filter on a `date` column shows one date input (`DateWidget`) labelled by
  the column's label. Entering a date sets `{field}=yyyy-MM-dd` in the address bar and sends it to the query; clearing
  it removes the parameter so the server uses its default. Non-ISO dates in the address bar are dropped (LU60); *Clear
  filters* clears it too (LU55).
- **Validation.** An equality filter of the query on a `date` column is valid in a grid view's `filters` (`validateView`,
  amends LU61/LV57).
- **Shipped views.** `LV50` and `LU62` include equality filters on `date` columns alongside option, yes/no, and
  lookup-backed filters, in the query's filter order. `planning.requirements` and `planning.proposals` ship
  `filters: ["itemNo", "locationCode", "asOf"]`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV85 | `planning.requirements` with `filters: ["itemNo", "locationCode", "asOf"]` | `validateView` | Valid (no issues); an equality filter on a plain text column without options or lookup stays `view.invalid-shape` |
| LV86 | Address `?itemNo=DOOR&locationCode=PLANT&asOf=2026-12-15`; `?itemNo=DOOR&locationCode=PLANT&asOf=2026-02-30` | `listParamsFromSearch` | First keeps `asOf=2026-12-15`; second drops invalid `asOf` |
| LV87 | *Material requirements* with `itemNo=DOOR&locationCode=PLANT` | Type `2026-12-15` in *Planning date* and blur | Sends `itemNo=DOOR&locationCode=PLANT&asOf=2026-12-15` and keeps `asOf=2026-12-15` in params |
| LV88 | LV87 | Clear *Planning date* and blur | Removes `asOf` and requests `itemNo=DOOR&locationCode=PLANT` (server defaults to `ReadScope.Today`) |
| LV89 | Shipped views `planning.requirements` and `planning.proposals` | Read `GET /views` | Both ship `filters: ["itemNo", "locationCode", "asOf"]` (matching LV50 and LU62) |

## 7. Language-aware name order and accent-insensitive search (amendment, #327)

#245 and this spec left names in upper-cased ordinal order and search accent-sensitive (list-usability open question 4,
paged-read-models open question 7): in an Estonian company Š, Ž, Õ, Ä, Ö, Ü sort after Z, and `pohja` does not find
*Põhja Puit OÜ*. This section gives every list and lookup the order of the **company's language** and makes every search
**accent-insensitive**. Everything else in sections 1 to 6 is unchanged; where they say "upper-cased invariant, ordinal"
for names and other text, read "in the company's collation" (codes, numbers, ids and dates keep their order).

- **Collation (kernel contract, country-neutral).** A `TextCollation` (Kernel.Abstractions) is a named, pure function
  from a text to a **sort key**: a text whose code point order (`ListIndexOrder`, PostgreSQL `COLLATE "C"`) is the
  language's alphabetical order, case ignored. It is computed when a list index entry is written (fold time), so a page
  stays one index range read on both kernels, and it never calls ICU or the machine's culture: the same text gives the
  same key on every runtime, OS and ICU version. A key never holds NUL or `ListKeys.Separator`, so compound keys
  (`{name}{Separator}{number}`) keep comparing part by part. The core ships one collation, `TextCollation.Invariant`
  (name `invariant`): exactly today's key, `ListKeys.Text` (upper-cased invariant, ordinal), so a company whose
  language has no collation sees no change.
- **The company's collation is a provider slot** (`TextCollations.Company`, `company.collation`, design rule 8, #549):
  chained, starting from `TextCollation.Invariant`; a localization pack answers for the companies of its country. The
  core names no language and no letter. The Estonian pack (`EstonianCollation`, name `et`) answers for companies whose
  country is its pack code; a company of another country in the same installation keeps the invariant order. Any
  installed module may refine the slot (a later provider in the chain wins), so the order is replaceable.
- **Estonian order** (CLDR `et`, primary strength): A B C D E F G H I J K L M N O P Q R S **Š Z Ž** T U V W **Õ Ä Ö Ü**
  X Y. Case is ignored. A letter with a mark that is not a letter of the alphabet (é, á, ç, ñ, å) sorts as its base
  letter. Space, digits and the ASCII characters below `A` sort before every letter, among themselves by code point
  (as today); any other character after the letters, by code point. A text that is the start of another sorts first.
  A composed and a decomposed letter (`õ` and `o` + U+0303) give the same key. Texts with equal keys (`Õun`, `ÕUN`;
  `Emile`, `Émile`) are ordered by the list's tie-breaker (section 1, "Orders"), so every order stays total.
- **Names of persons** keep only their first three characters in a key (personal-data decision 3): the collation
  orders that prefix (`ŠOK`, `ÕUN`), then the tie-breaker, exactly as section 1 says for the invariant order.
- **Lists read in memory** (resources, people, contracts by customer, …) sort their names with the same collation, so a
  list orders the same whether it is read from an index or in memory.
- **Accent-insensitive search (every company, every language).** A search text and the searched text are compared
  **folded**: upper-cased invariant after removing the marks that Unicode canonical decomposition (NFD) separates
  (`ListKeys.SearchFold`: `Põhja` → `POHJA`, `Šokolaad` → `SOKOLAAD`, `Ülle` → `ULLE`). The word-start rule (LU10,
  L24) is unchanged: `q=pohja` and `q=PÕHJA` find *Põhja Puit OÜ* and *Pohja Kala AS*; `q=hja` finds neither. Letters
  that do not decompose (ø, ł, æ, ß) are compared as they are (open question 13). Lookup word keys are folded too, so
  a lookup search stays a prefix read.
- **REST and MCP give the same order** (API/MCP parity): sorting and search happen on the server, so
  `GET /queries/{list}` and the MCP `query` tool (and `GET /lookup/{entity}` and `lookup`) answer the same rows in the
  same order for the same parameters.
- **Changing what a company collates by** (a pack or refining module installed or removed, a new collation version
  with another order) changes keys that are already written. The indexes keyed by the company collation belong to other
  modules than the collation, so they are not rebuilt by their own definition version: each `TextCollation` has a
  `Version` (raised with any change of a key), a provider names the collations it may answer (`ITextCollationSource`),
  and the kernel fingerprints the slot's providers in order (module, type, collation names and versions). The
  PostgreSQL kernel records the fingerprint with each collated index (`list_index`) and rebuilds the index from the
  stored states on the next start when it changed (ADR 0015 item 4), so the written keys equal the in-memory kernel's
  replay. A provider reads only data that never changes for a company (its country), so a company's collation never
  changes while the modules stay the same; the kernel remembers it per company once the company exists. A provider and
  its collation are pure in-process code (a WebAssembly plugin cannot provide one), and a key holding NUL or the
  separator is refused as an invalid index key (`kernel.invalid-index-key`). The indexes whose keys changed with #327
  also raised their definition version.

**The examples** (section 7): company EE with the Estonian pack; customers *Aknad AS*, *Saar OÜ*, *Šokolaad OÜ*,
*Zoja AS*, *Žanr OÜ*, *Tamm AS*, *Vaher OÜ*, *Õun AS*, *Ära OÜ*, *Ööbik AS*, *Ülle OÜ*, *Xenia AS*, *Yoga OÜ*
(three-character prefixes AKN, SAA, ŠOK, ZOJ, ŽAN, TAM, VAH, ÕUN, ÄRA, ÖÖB, ÜLL, XEN, YOG); today's order puts
TAM … YOG, ZOJ before Ä, Õ, Ö, Ü, then Š, Ž.

| # | Given | When | Then |
| --- | --- | --- | --- |
| LV90 | The Estonian collation | Sort Yoga, Xenia, Ülle, Ööbik, Ära, Õun, Wolf, Vaher, Tamm, Žanna, Zoja, Šokk, Saar, Ott, Aaviks by their keys | Aaviks, Ott, Saar, Šokk, Zoja, Žanna, Tamm, Vaher, Wolf, Õun, Ära, Ööbik, Ülle, Xenia, Yoga. `õun`, `Õun`, `ÕUN` have one key; `Po`+U+0303+`hja` and `Põhja` have one key; *Eha* < *Élise* < *Ella* (é as e); *4 Roosi* < *Aaviks*; *Saar* < *Saar AS* < *Saare*; *Pohja* < *Põhja* (Õ after W) |
| LV91 | `TextCollation.Invariant` | Its name; the key of any text | `invariant`; exactly `ListKeys.Text` of the text (today's key) |
| LV92 | Random texts of space, `-`, `.`, digits, the Estonian alphabet in both cases and é/É | Compare their Estonian keys (`ListIndexOrder`) | The order of the alphabet of LV90's rule, case ignored; the same text twice gives the same key; no key holds NUL or U+0001; a text and its upper-cased form have one key (property) |
| LV93 | — | `ListKeys.SearchFold`; `ListKeys.SearchMatches` and the lookup match with `q` = `pohja`, `PÕHJA`, `sokolaad`, `ulle`, `ou`, `oü`, `hja`, a decomposed `põhja` | `Põhja Puit OÜ` → `POHJA PUIT OU`; *Põhja Puit OÜ* and *Pohja Kala AS* match `pohja`, `PÕHJA` and the decomposed `põhja`; *Šokolaad OÜ* matches `sokolaad`; *Ülle OÜ* `ulle`; every OÜ matches `ou` and `oü`; nothing matches `hja` (not a word start). Folding is idempotent and leaves digits, spaces and punctuation as they are |
| LV94 | The examples | `customer.list` with no sort, `sort=name` (limits 2 and 100); `sort=-name` | Aknad, Saar, Šokolaad, Zoja, Žanr, Tamm, Vaher, Õun, Ära, Ööbik, Ülle, Xenia, Yoga (the default is by name); the exact reverse |
| LV95 | The examples; SI-1 to *Õun AS*, SI-2 to *Zoja AS*, SI-3 to *Tamm AS*, SI-4 to *Õun AS*, SI-5 to *Šokolaad OÜ* | `sales.invoice-list?sort=customerName`; `sort=-customerName` | SI-5, SI-2, SI-3, SI-1, SI-4 (Šokolaad, Zoja, Tamm, Õun; by number within Õun); the exact reverse |
| LV96 | Company EE and company LV (country without a collation) in one installation with the Estonian pack; in each the accounts 1000 *Arveldusarve*, 3000 *Tulud*, 3100 *Šokolaadimüük*, 3200 *Žiroarved*, 6000 *Ümardused*, 6100 *Õigusabi*, 6200 *Ärikulud*, 6300 *Ööpäevarahad* | `account.list?sort=name` in each | EE: 1000, 3100, 3200, 3000, 6100, 6200, 6300, 6000 (Arveldusarve, Šokolaadimüük, Žiroarved, Tulud, Õigusabi, Ärikulud, Ööpäevarahad, Ümardused). LV: 1000, 3000, 6200, 6100, 6300, 6000, 3100, 3200 (today's order) |
| LV97 | Resources *Tiit Tamm*, *Õie Org*, *Ülo Uus*, *Zoja Zeman*, *Saara Saar* (a list read in memory) | `resource.list?sort=name`; `sort=-name` | Saara Saar, Zoja Zeman, Tiit Tamm, Õie Org, Ülo Uus; the exact reverse |
| LV98 | The examples and *Põhja Puit OÜ*, *Pohja Kala AS*; SI-1 to *Põhja Puit OÜ* | `customer.list` `q=pohja`; `q=PÕHJA`; `q=sokolaad`; `q=ou`; `q=hja`; `lookup/customer?q=pohja`; `sales.invoice-list?q=pohja` | Pohja Kala AS, Põhja Puit OÜ (by name: POH before PÕH); the same; Šokolaad OÜ; Põhja Puit OÜ, Saar OÜ, Šokolaad OÜ, Žanr OÜ, Vaher OÜ, Õun AS (its word ÕUN folds to OUN), Ära OÜ, Ülle OÜ, Yoga OÜ, by name; none; both options; SI-1 |
| LV99 | The examples and a module that answers `company.collation` with another collation (A and Z swapped) after the Estonian pack | `customer.list?sort=name` | The other collation's order: the core does not decide the order; the slot does |
| LV100 | Random customers whose names repeat in mixed case and share three-letter prefixes (`Õun AS`, `õun OÜ`, `ÕUNAAED`, `Oun`, `Saar`, `SAAR AS`, `Šokk`, `Zoja`, `Žanr`, …) | `customer.list` by `name` and `-name`, any limit, through every cursor; twice; and on the replayed kernel | Every customer exactly once, by the Estonian key of the name's prefix, then by id; ties (equal keys) always in the same order; `-name` the exact reverse; both reads and the replay identical (property: deterministic, total order) |
| LV101 | PostgreSQL, the real host, the demo company (Estonian) with the examples and *Põhja Puit OÜ* | `GET /queries/customer.list?sort=name&limit=5` through `X-Next-After`; the MCP `query` tool with the same `name`, `sort` and `limit`; `GET /queries/customer.list?q=pohja` and `query` with `q=pohja`; `GET /lookup/customer?q=pohja` and `lookup` | The examples in LV94's order on REST; the tool answers exactly what the route answers, page by page (MP101); the search finds *Põhja Puit OÜ* on both; the lookup finds it on both |

## Read cost

- **List-index lists** (open items, accounts, currencies, contacts, opportunities, quotes, inbox, inbound e-invoices):
  each sortable column
  other than the default is a sort partition of the index (LU open question 1), so an unfiltered sorted first page reads
  O(page). Open items also get a `kind` partition in each of their indexes (open, closed, reversed) and keep `partyId`;
  a due-date range is a key range of the due-date order, so `kind`, a sort or a due-date range alone reads O(page)
  (LV19). Accounts by category, contacts by kind, opportunities and quotes by status are partitions where L22 already
  made them. Inbound e-invoices get a list index like the inbox (orchestrator, review M1 of #364): the received-at key,
  newest first, ties by arrival position; a `status` partition; search as a filtering scan (LV41, LV42). Today their
  list is paged from an order read model with no cap; the index makes the first page and a status O(page). Any other
  filter, a search or a posting-date range is checked on each row of the narrowest partition and is a **filtering scan**
  bounded by the scan budget (LU14), never a full read.
- **Lists read in memory** (setup lists, calendars, projects, resources, time and expenses, contracts, schedules,
  people): their small categories are read whole within the existing cap (paged-read-models
  "Not in this change"); search, filters and sort apply to that read and pages are cut from it. Past the cap they fail
  with `read.too-many-rows` as today (open question 5).

## Invariants touched (property-tested)

- Paging through any list with any search, sort, filter and limit returns every matching row exactly once, in its
  order (LV20, LV31, LV35, LV40, LV42); `-x` is the reverse of `x` (LV17, LV40, LV41).
- A filtering scan reads at most its budget per page (LU14, unchanged); a cursor continues only the query it was made
  for, also on lists read in memory (LV9), in its own company (LV76), while its row is listed (LV77), and holds no
  personal text (LV75).
- No list index partition holds a person's text, wherever in the partition it stands (LV70-LV74).
- The inbound list's read model status equals the folded state's status (LV43, LV44); a rebuild reads the same (LV45).
- Replay = state: the rebuilt kernel reads the same open item pages for every combination (LV20).
- Reads stay O(page) for open items by kind, by one sort or by a due-date range alone (LV19), for quote sorts (LV36),
  and for inbound e-invoices newest or oldest first and by status (LV42).
- Open items: the listed items per party and control account still reconcile to the ledger (paged-read-models L38).
- Every list order is total and deterministic in every collation: equal keys fall back on the list's tie-breaker, a
  read and its repetition and the replayed kernel give the same pages, `-x` is the reverse of `x` (LV92, LV100).
- The same order and the same search results on REST and MCP, on both kernels (LV101).

## Not in this change

- Filters that pick a record (customer, vendor, project, contact, currency) in the filter bar: `partyId`, `customerId`,
  `projectCode`, `currency` and the like stay REST and MCP filters, used by related lists and agents (open question 1).
- Filters on amounts (open items over 1 000, overdue by N days) and sorting by an amount.
- Search, sort and filters on related lists (LU open question 7) and on the related-only queries of section 1.
- Moving the in-memory lists (time and expenses, contracts, projects) to list indexes (open question 5).
- A list order per person (the order is the company's, written into index keys once per company), a company language
  setting other than its country's pack, and folding letters that do not decompose (open questions 13, 14).
- Saved filters and column choice.

## Open questions (with the test author's choices)

1. **Reference filters in the bar.** The issue lists "party" and "currency" among the open item filters. Chosen: they
   are REST/MCP filters (`partyId`, `currency`) but not in the filter bar, which shows option, yes/no and date filters
   only (LU61). A party or currency picker in the bar needs lookup-backed filters (a filter column that names its
   entity, the picker of ui-polish U30–U38 above a list). Recommend a follow-up issue; it is the next most asked-for
   filter.
2. **Open item kinds are options although other modules may open items.** `OpenItems.Open` lets another module name its
   own kind (the test payables module's `test-bill`). Chosen: the row declares the five kinds of the payments module as
   options; an item of another kind lists with its code (LV54) and cannot be filtered by kind (400, LV6). No shipped
   module opens other kinds. Alternative: kinds registered with labels by the module that opens them, generated into
   the metadata.
3. **Yes/no filters.** Chosen: `true` / `false` exactly, shown as a select; amends LU61. Customers' and vendors'
   *Blocked* are not added (their LU1 row is unchanged); a follow-up can add them with one attribute each.
4. **Defaults where no spec pinned an order.** Chosen: projects, calendars, contracts and schedules by code; resources by
   name; time and expenses newest first (date descending, then id); inbound e-invoices newest received first, ties by arrival
   (open question 7). Ties by the list's key (section 1).
5. **In-memory lists.** Chosen: no new list indexes for the setup lists, calendars, projects, resources, time and
   expenses, contracts, schedules and people (inbound e-invoices do get one, see Read cost); they apply search, filters and sort in memory within their cap. Time and
   expenses grow by a row per entry and will pass the cap first: recommend a follow-up to index them like the documents.
6. **Search on e-mail.** Chosen: `contact.list` searches the e-mail; the word split at punctuation makes `@` and `.`
   word boundaries, so `pohjapuit` finds `info@pohjapuit.ee`. Contacts are personal data: search is a filtering scan of
   the states (no new index key holds the e-mail), so crypto-shredding (#51) is unaffected. People are searched in memory.
7. **What counts as "the list's key" for ties** in lists without a number: the id (time and expenses, people,
   inbox items). Inbound e-invoices tie by arrival position (ADR 0026 item 6, review M1): items received at the same
   moment keep their arrival order in the sort's direction, the later arrival first newest first (LV41). Otherwise not
   visible to people; pinned through "`-x` is the reverse of `x`". Exception
   (orchestrator, 2 Dec, keeping approved review m8 / ADR 0015 item 8): opportunities on the same expected close date
   are by name A to Z (upper-cased invariant, ordinal), and the id breaks only remaining ties.
8. **Approved tests amended.** LU1 ("other lists say they search nothing": account, currency, open-item and contact
   lists now search), LU7 (its example `account.list?q=`), LU62 (a shipped yes/no filter), LU38 on PostgreSQL
   (`account.list?q=12`), Y81 (open item filters) and J64 (time and expenses filters) assert what this spec changes.
   The test author amended them to the new spec; the PR needs `villem-approved` under the approved-tests gate.
9. **Related-only queries** keep no search: they are shown only on a record, already filtered by it (LU open
   question 7). `crm.interaction-list` has no grid view of its own.
10. **Open items by party kind** (receivables vs payables) would serve accountants better than kind (payments are one
    kind for both). Chosen: kind, as the issue asks; a `partyKind` column and filter can follow.
11. **Name sorts over personal data (review m1).** Open items by party and quotes by customer sort by the name's
    three-character prefix, then by number (personal-data decision 3, ADR 0026 item 5): a list index key never holds a
    person's whole name. Lists read in memory (contracts by customer, resources and people by name) and the opportunity
    name (not personal data) sort by the whole name.
12. **Estonian order (#327).** The issue says Š, Ž, Õ, Ä, Ö, Ü sort "after Z, in that order". The Estonian alphabet
    (CLDR `et`, as ICU and every Estonian dictionary sort) puts Š, Z, Ž between S and T and Õ, Ä, Ö, Ü between W and
    X. Chosen: the alphabet (LV90). W is a letter of its own after V (CLDR today; older collations made W equal to V).
13. **Letters without a decomposition** (ø, ł, æ, ß, đ) are not folded by search (NFD only, no hand-written table in
    the core). Chosen: compared as they are; a pack-provided fold can follow if a country needs it.
14. **Where the company's collation comes from.** Chosen: the pack of the company's country answers the slot (no new
    stored setting, nothing to migrate, deterministic from the company state). A company language setting (an
    Estonian company that wants English order) can refine the same slot later. A per-person order is not possible for
    index keys, which are written once per company.
15. **The invariant order stays as it is** (é after Z in a company without a language collation), so keys and approved
    tests of other countries do not change. An accent-aware neutral default (é with e) is a follow-up.
