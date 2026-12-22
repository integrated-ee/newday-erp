# Reports and grouped navigation — report pages in the web app, a sidebar in sections

**Goal.** A bookkeeper opens *Reports*, picks the trial balance, a balance sheet, an income statement, the G/L detail
or aged receivables and payables, sets the period or date, reads the rows as the server totals them, and clicks any
amount to see the journal lines behind it, or an account to see its G/L detail. Every report can be linked, reloaded,
printed and downloaded as CSV. The sidebar, today a flat list of about 30 lists, becomes a Business Central style menu
in sections (Sales, Purchases, Finance, Projects and services, CRM, Banking and inbox, Setup) that fold open and shut,
remember how they were left, show only what the person may open, and work by keyboard and on a phone.

**Status.** Draft by the test author, 2 Dec 2026; the open questions below carry the test author's choices (the
orchestrator decides and logs them on #194). Builds on `docs/specs/slice-4/reporting.md` (#88, #95: the report
routes and results), `docs/specs/ui-polish.md` (U48: sections and scope on views; U54: the current list; U57: the
phone menu) and `docs/specs/slice-4/list-usability.md` (LU59, LU60: parameters live in the address). Amends ui-polish
U48 (currencies move from Setup to Finance; every shipped list now has a section), ui-polish U10 (the credit memo list
is in the Sales section), ui-polish open question 9 (sections are ordered by their `order`, lists inside a section by
`navOrder`), and the reporting spec's "Not in this slice" (report screens in the web app).

**Issues.** #365. Gives the General journals page of #363 its place in the navigation (Finance, `navOrder` 20) without
specifying that page; list filters (#364) are not touched.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** read or action · **Then** rows, what the
person sees, or a typed error (`code`, `field`). Ids start at RN1. Labels are given en / et; every new label exists in
both. "The page asks" means the web app's request through `ReportsClient` (below), which the web tests fake.

**The data of the examples** is the reporting spec's: the framework chart (1000 Bank, 1200 Receivables, 2100
Payables, 2410 VAT payable, 2900 Share capital, 3000 Revenue, 3100 Other income, 4000 Purchases, 4100 Salaries),
entries E1–E5 of 2026, and its section 6 for aged reports (Acme OÜ, Beta AS, Tarnija AS). The report responses in
the web tests are what the server answers for R20 (TB March), R21 (IS April), R22 (BS 30 Apr), R50/R55 (explain),
R60/R61 (G/L detail) and R70/R74/R75/R76/R77 (aged): the reporting module's public records (`ReportResult`,
`GlDetailPage`, `AgedReport`, `CellExplanation`) serialized with `ContractJson` (camelCase, enums kebab-case, amounts
as JSON numbers, dates `yyyy-MM-dd`).

## Model

- **Report catalogue (server).** `ReportService.CatalogAsync()` and `GET /reports` (scope `reporting.read`, like
  every report route) list what the company can run, as `ReportCatalogEntry(Kind, Code, Name, Translations,
  Parameters)`:
  - `Kind`: `statement` (a definition run at `/reports/run/{code}`), `gl-detail`, `aged-receivables`,
    `aged-payables`, `vat-reconciliation` (standard-reports SR70).
  - `Code`: the definition's code for a statement, null otherwise.
  - `Name` (English) and `Translations` (`ReportText` list, as definitions carry them).
  - `Parameters`: `as-of` when the report is read at one date (a statement whose every non-formula column is a
    `Balance`; the aged reports), else `period` (from and to).

  Order: `TB`, `BS`, `IS`, G/L detail, aged receivables, aged payables, VAT reconciliation (only with the tax-returns
  module), then the company's saved definitions by code
  (ordinal). Saved definitions of another company are never listed.
- **Translated results (server).** `ReportResult`, `ReportResultColumn` and `ReportResultRow` gain `Translations`
  (`ReportText` list; empty when the definition has none): the definition's name, column and row captions in other
  languages, so an Estonian page shows *Algsaldo*, not *Opening balance*. An expanded account row's label is the
  account's name and has no translations. Additive: old clients ignore the member.
- **Pages (web).** `/reports` (the catalogue), `/reports/run/{code}` (a statement), `/reports/gl-detail`,
  `/reports/aged/receivables` and `/reports/aged/payables`. The address holds the parameters under the server's own
  names: `from`, `to` (statements, G/L detail), `accounts` (G/L detail), `asOf`, `buckets` (aged), and, passed
  through unchanged when present, `knownAt` and `dimension` (repeatable `CODE:VALUE`). A report runs when the page
  opens and when *Run* / *Käivita* is pressed (or Enter in a field); a run replaces the address (Back leaves the
  report, as LU60). Following a link from a report to another report or a record adds a history entry.
- **`ReportsClient` (web, `web/src/api/reports.ts`).** `listReports`, `runReport`, `glDetail`, `agedReport` and
  `explainReportCell`, implemented by `HttpApiClient` on the routes above (company header, token, `parseJsonExact`
  so amounts stay exact text). A typed 400, 403 or 404 rejects with `ReportRequestError` carrying the status and the
  server's `errors`. A cell's `query` is opaque to the web app: explain sends it back exactly as it came.
- **Navigation as data.** A view's `section` gains `order` (the section's place; lower first) and a view gains
  `navOrder` (its place in its section). A new view kind `page` puts an app page in the navigation: `{ id, version,
  kind: "page", title, page, section, navOrder, scope, keywords }`, where `page` names a page the web app has
  (`reports` → `/reports`). The reporting module ships the page view `reporting.reports`.
- **Mock server.** `web/mock` serves the report routes with this spec's example data and the shipped sections, so
  `npm run dev:mock` and the screenshot run show the pages (no scenario of its own).

### Sections and their entries

Every shipped grid or page view carries one of these sections (same id, title and order in every view):

| Section `id` | Title en / et | `order` | Entries by `navOrder` | `scope` |
| --- | --- | --- | --- | --- |
| `sales` | Sales / Müük | 10 | 10 `customer.list`, 20 `sales.quote-list`, 30 `sales.invoice-list`, 40 `sales.credit-memo-list` | — |
| `purchases` | Purchases / Ost | 20 | 10 `vendor.list`, 20 `purchase.invoice-list`, 30 `purchase.credit-memo-list`, 40 `e-invoice.inbound-list` | — |
| `inventory` | Inventory / Ladu | 25 | as in operations-web.md (items, locations, stock documents and positions, the stock ledger, standard cost, posting setups) | see operations-web.md |
| `manufacturing` | Manufacturing / Tootmine | 27 | as in operations-web.md (BOMs, routings, where used, work centers, overhead rules) | `manufacturing.setup` on where used; see operations-web.md |
| `finance` | Finance / Finants | 30 | 10 `account.list`, 20 `journal.list` General journals (#363), 25 `journal.recurring-list` Recurring journals (#366, recurring-journal-ui RJ70), 30 `open-item.list`, 40 `reporting.reports` (page *Reports* / *Aruanded*), 45 `tax-returns.vat-returns` (page *VAT returns*, #373), 50 `currency.list` | `reporting.reports`, `tax-returns.vat-returns`: `reporting.read`; the others none |
| `projects` | Projects and services / Projektid ja teenused | 40 | 10 `project.list`, 20 `resource.list`, 30 `project-entry.list`, 40 `contract.list` | — |
| `crm` | CRM / Kliendisuhted | 50 | 10 `contact.list`, 20 `crm.opportunity-list` | — |
| `banking` | Banking and inbox / Pank ja sisendkaust | 60 | 10 `inbox.items`, 20 `bank-account.list`, 30 `bank-entry.list`, 40 `bank-entry.proposals`, 50 `bank-statement.list`, 60 `bank.statement-upload`, 70 `payment-file.list` (bank pages, #370) | — |
| `setup` | Setup / Seadistus | 90 | 10 `customer-posting-group.list`, 20 `vendor-posting-group.list`, 30 `product-posting-group.list`, 40 `general-posting-setup.list`, 50 `tax-category.list`, 60 `accounting-period.list`, 70 `number-series.list`, 80 `calendar.list`, 85 `documents.company-logo` (page *Company logo*, #503, invoice-logo-and-address CL34), 90 `identity.people`, 100 `schedule.list`, 110 `activity.list` (Activity log, #368) | `documents.company-logo`: `documents.admin`; `identity.people`: `identity.admin`; `activity.list`: none (every member, provenance-and-activity-log open question 6); every other: `setup.admin` |

## 1. Report catalogue and translated results (server)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN1 | Framework chart; R1's `PL` saved ("Profit and loss", no translations); another company has saved `XYZ` | `ReportService.CatalogAsync()` | Seven entries in this order, and an eighth with the tax-returns module: `statement` `TB` "Trial balance" (et *Proovibilanss*, `period`); `statement` `BS` "Balance sheet" (*Bilanss*, `as-of`); `statement` `IS` "Income statement" (*Kasumiaruanne*, `period`); `gl-detail` (code null) "G/L detail" (*Pearaamatu kanded*, `period`); `aged-receivables` "Aged receivables" (*Nõuete vanuseline analüüs*, `as-of`); `aged-payables` "Aged payables" (*Võlgade vanuseline analüüs*, `as-of`); with the tax-returns module `vat-reconciliation` "VAT reconciliation" (*Käibemaksu võrdlus*, `period`; standard-reports SR70); `statement` `PL` "Profit and loss" (no translations, `period`). Never `XYZ` |
| RN2 | Saved `BAL` (columns `B` Balance, `P` Balance PriorYear, `D` Formula `B - P`); `MIX` (columns `B` Balance, `N` NetChange); `QQ` with name translated et "Kvartal" | Catalogue | `BAL` `as-of` (formula columns do not count); `MIX` `period`; `QQ` carries `[{ language: et, text: Kvartal }]`. After the standard entries by code: `BAL`, `MIX`, `QQ` |
| RN3 | Host with the demo company; the accountant with `reporting.read` | `GET /reports`; without a token; with a token without `reporting.read` | 200: a JSON array of the catalogue, camelCase, kinds and parameters kebab-case (`"kind": "gl-detail"`, `"parameters": "as-of"`); 401; 403 `auth.missing-scope` naming `reporting.read` |
| RN4 | E1–E5; `PL` saved with name et "Kasum", row `REV` et "Tulud", column `P` et "Periood" | `TB` March; `PL` March | `TB`: result translations [et *Proovibilanss*]; columns' translations *Algsaldo*, *Deebet*, *Kreedit*, *Muutus*, *Lõppsaldo*; row `ACCOUNTS` [et *Kokku*]; every expanded account row (`ACCOUNTS:1000` …) an empty list. `PL`: name [et *Kasum*], `REV` [et *Tulud*], `P` [et *Periood*], `EXP` and `NET` empty. Over REST the members are named `translations` |

## 2. Reports and statements (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN10 | The catalogue of RN1; a person with `reporting.read` | Open `/reports` | Heading *Reports* / *Aruanded*; a list named by the heading with one link per entry, in catalogue order, named in the UI language: *Trial balance* → `/reports/run/TB`, *Balance sheet* → `/reports/run/BS`, *Income statement* → `/reports/run/IS`, *G/L detail* → `/reports/gl-detail`, *Aged receivables* → `/reports/aged/receivables`, *Aged payables* → `/reports/aged/payables`, *VAT reconciliation* → `/reports/vat-reconciliation` (standard-reports SR70), *Profit and loss* → `/reports/run/PL` (no translation: the English name, also in Estonian). In Estonian: *Proovibilanss*, *Bilanss*, … |
| RN11 | A person without `reporting.read` | Open `/reports` or `/reports/run/TB` | No request; *You do not have permission to read reports.* / *Sul pole õigust aruandeid vaadata.* A server 403 on any report request shows the same text |
| RN12 | R20 (TB March) | Open `/reports/run/TB?from=2026-03-01&to=2026-03-31` | One request `runReport("TB", { from: 2026-03-01, to: 2026-03-31 })`. Heading *Trial balance*; *From* 2026-03-01, *To* 2026-03-31. A table named by the heading: first column *Description* / *Nimetus*, then *Opening balance*, *Debit*, *Credit*, *Net change*, *Closing balance* (the result's columns, translated). Rows in the server's order, an account row labelled `{account} {name}`: *1000 Bank* 2,500.00 0.00 0.00 0.00 2,500.00; *1200 Receivables* 0.00 1,240.00 0.00 1,240.00 1,240.00; … *4000 Purchases*; *Total* 0.00 1,540.00 1,540.00 0.00 0.00. Amounts padded to 2 decimals, never rounded, negatives with a minus (-300.00); et `2 500,00` |
| RN13 | R20; a saved `OPT` with heading `H1`, account rows, formula rows | Read the rows | An expanded account row (it has `parent`) is indented: `data-level="2"`; every other row `data-level="1"`. A row other rows name as `parent`, and every `total` or `formula` row, is a total: `data-total="true"` (bold, a rule above); account rows are not. A heading (no cells) shows its label across the row (`data-heading="true"`) and has no amount cells |
| RN14 | `OPT`'s `RAW` cell is empty (division by zero, amount null) | Read it | The cell is empty: no 0.00, no button |
| RN15 | R22 (BS to 30 Apr); then the same with `checks.unbalancedColumns` [`PRIOR`], `checks.unmappedAccounts` [`5000`] and `checks.accountsMappedTwice` [`1200`] | Open `/reports/run/BS?to=2026-04-30` | One date field *As of* / *Seisuga* (2026-04-30), no *From*; the request has `to` and no `from`. Columns *Balance*, *Prior year*. The second result also shows (`role="status"`) *The report does not balance in: Prior year.* / *Aruanne ei ole tasakaalus veergudes: Eelmine aasta.*, *Accounts not in the report: 5000.* / *Aruandest puuduvad kontod: 5000.* and *Accounts counted twice: 1200.* / *Kaks korda arvestatud kontod: 1200.* A balanced result shows none of them |
| RN16 | The company's today is 15 Apr 2026 | Open `/reports/run/TB`; `/reports/run/BS`; `/reports/aged/receivables`; `/reports/gl-detail` | TB and G/L detail run for the current month (`from` 2026-04-01, `to` 2026-04-30); BS for `to` 2026-04-15; aged for `asOf` 2026-04-15. The address is replaced with them (`?from=2026-04-01&to=2026-04-30`), so a reload or a link shows the same report |
| RN17 | `/reports/run/TB?from=2026-03-01&to=2026-03-31` shown | Change *From* to 2026-04-01 and *To* to 2026-04-30; press *Run* / *Käivita* (or Enter in a field) | One new request with exactly those dates; the address becomes `/reports/run/TB?from=2026-04-01&to=2026-04-30`, replacing the entry (Back goes to the page before the report). Changing a field alone asks nothing |
| RN18 | — | The server refuses a run with `report.period-invalid` (`from`); `/reports/run/NOPE` answers 404 `report.not-found` | The refusal's message in the UI language (*The period's start must not be after its end.* / its et text from the contract messages) and no rows (never the previous result's). Unknown report: *This report does not exist.* / *Seda aruannet pole olemas.* with a link *Back to Reports* / *Tagasi aruannete juurde* to `/reports`; likewise `/reports/aged/{anything but receivables or payables}`, without a request |
| RN19 | — | Open `/reports/run/TB?from=2026-03-01&to=2026-03-31&knownAt=2026-05-01T10:00:00Z&dimension=DEPT:ADMIN&foo=1` | The request carries `knownAt` 2026-05-01T10:00:00Z and the dimension `DEPT` = `ADMIN`, nothing for `foo`; *Run* keeps `knownAt` and `dimension` in the address. The page says *As known at {time}* / *Teadaolev seis {time}* and *Dimension DEPT: ADMIN* / *Dimensioon DEPT: ADMIN* |
| RN20 | R20 shown | Click the *Closing balance* amount of *1200 Receivables* | `explainReportCell(query, maxLines 200)` with that cell's `query` exactly as the result carried it (including its `knownAt`). A dialog *1200 Receivables · Closing balance* shows 1,240.00 EUR; *By account* / *Kontode kaupa*: 1200 Receivables 1,240.00; *Journal lines* / *Kanderead*: 2026-03-10, INV-1, 1200, 1,240.00 and the party as a link named by its record type (*Customer* / *Klient*) to `/records/customer/C` (a party kind without a record is plain text). A truncated explanation (R55) adds *Not every line is shown: the first {count} are listed.* / *Kõiki ridu ei näidata: loetletud on esimesed {count}.* Escape closes it and the focus returns to the amount |
| RN21 | R21 (IS April) shown | Click *Result for the period* · *Year to date* (-100.00, a formula cell) | No explain request for it. The dialog lists *Computed from* / *Arvutatud*: buttons *Income · Year to date* 1,000.00 and *Expenses · Year to date* 1,100.00 (the operand cells of the same result); clicking one explains that cell (its own `query`) |
| RN22 | R20 shown from `/reports/run/TB?from=2026-03-01&to=2026-03-31` | Read *1200 Receivables* | The row label is a link to `/reports/gl-detail?from=2026-03-01&to=2026-03-31&accounts=1200` (the result's `from` and `to`). For BS (R22) *1000 Bank* links with the resolved `from` 2026-01-01 and `to` 2026-04-30. A `knownAt` or `dimension` in the address is carried; the run's own read instant (`result.knownAt` when the address has none) is not, since the server refuses an explicit instant under 5 seconds old (R48). Rows without `account` (*Total*, formulas) are not links |
| RN23 | The RN20 dialog | Click the line's amount 1,240.00 | The record explain panel opens on that journal line (`explain({ kind: "line", sequence: "2", line: 0 })`): the command, who posted it and the evidence, as on a record |
| RN24 | Estonian UI, R20 | Read the page | *Proovibilanss*, *Alates*, *Kuni*, *Käivita*, *Nimetus*, *Algsaldo*, *Deebet*, *Kreedit*, *Muutus*, *Lõppsaldo*, *Kokku*, `2 500,00` |

## 3. G/L detail (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN30 | R60 | Open `/reports/gl-detail?from=2026-03-01&to=2026-04-30&accounts=1000..1999` | One request `glDetail({ from, to, accounts: "1000..1999", limit: 200 })`. Fields *From*, *To*, *Accounts* / *Kontod* (holding `1000..1999`, hint *e.g. 1200, 1000..1999 or 12\** / *nt 1200, 1000..1999 või 12\**). One region per account, named by its heading *1000 Bank* (a link to `/records/account/1000`): *Opening balance* / *Algsaldo* 2,500.00; lines with *Date*, *Document*, *Description*, *Debit*, *Credit*, *Balance*: 2026-04-02 PAY-1 debit 1,240.00 balance 3,740.00; 2026-04-15 SAL-1 credit 800.00 balance 2,940.00; *Total* / *Kokku* debit 1,240.00 credit 800.00; *Closing balance* / *Lõppsaldo* 2,940.00. The date is each line's row header. Then *1200 Receivables* with its lines; the 10 Mar line names party C as a link *Customer* / *Klient* to `/records/customer/C` |
| RN31 | A G/L detail whose first page ends inside account 1000 (`next` set) | Press *Show more* / *Näita rohkem* | The next request has `after` = the cursor and the same parameters; the new lines continue under the same *1000 Bank* (one region per account, never two), the account's totals unchanged; without `next` there is no *Show more* |
| RN32 | R61 (1000 has a balance, no lines in March); a period with nothing | Read it | *1000 Bank*: opening 2,500.00, *No entries in the period.* / *Perioodis kandeid pole.*, closing 2,500.00. No accounts at all: *No accounts with entries or balances in the period.* / *Perioodis pole kandeid ega saldosid.* |
| RN33 | RN30 | Click a line's debit or credit amount | The record explain panel opens on that journal line (`{ kind: "line", sequence, line: index }`), as RN23 |

## 4. Aged receivables and payables (web)

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN40 | R70 | Open `/reports/aged/receivables?asOf=2026-11-30` | One request `agedReport("receivables", { asOf: 2026-11-30 })`. Heading *Aged receivables* / *Nõuete vanuseline analüüs*, *As of* 2026-11-30. Columns *Customer* / *Klient*, *Not due* / *Tähtaeg saabumata*, *1–30*, *31–60*, *61–90*, *Over 90* / *Üle 90*, *Total* / *Kokku* (bucket captions made from `fromDays` / `toDays`, not the server's English label). *Acme OÜ* (a link to `/records/customer/C`) 124.00 234.00 0.00 0.00 0.00 358.00; *Beta AS* 0.00 0.00 0.00 124.00 0.00 124.00; *Total* 124.00 234.00 0.00 124.00 0.00 482.00 |
| RN41 | R70; R75 (SI-4 in USD) | Press *Show documents* / *Näita dokumente* (in the party's label cell) on *Acme OÜ* (`aria-expanded` false → true) | Its items in rows under it; an item's label cell holds the document link, the due date and the days overdue (*{days} days overdue* / *{days} päeva üle tähtaja*), then one cell per bucket (only its own filled) and the total: *SI-1* (a link to `/records/open-item/SI-1`), due 2026-11-19, 11 days: cells empty, 234.00, empty, empty, empty, 234.00; *SI-3*, due 2026-12-09, 0 days, 124.00 in *Not due*. Collapsed, the items are not shown. An item in another currency also shows its own amount in its label cell: SI-4 *62.00 USD* and 57.04 in its bucket; an item in the base currency shows no currency |
| RN42 | R70; R77 (ledger 532.00, aged 482.00) | Read *Reconciliation with the ledger* / *Võrdlus pearaamatuga* | A table named by its heading, columns *Account* / *Konto*, *Ledger*, *Aged items*, *Difference*; one row per control account: *1200* (a link to `/records/account/1200`), *Ledger* / *Pearaamat* 482.00, *Aged items* / *Kirjed* 482.00, *Difference* / *Vahe* 0.00. With R77: difference 50.00 and *The ledger and the aged items differ on 1200 by 50.00.* / *Pearaamat ja kirjed erinevad kontol 1200 50,00 võrra.* (never hidden) |
| RN43 | R76 | Open `…/aged/receivables?asOf=2026-11-30&buckets=15,45` | The request has buckets [15, 45]; *Bucket limits (days)* / *Vahemike piirid (päevades)* holds `15,45`; columns *Not due*, *1–15*, *16–45*, *Over 45*. Without `buckets` the field shows `30,60,90` and the request sends none; typing `15,45` and *Run* asks with [15, 45] |
| RN44 | R74 | Open `/reports/aged/payables?asOf=2026-11-30` (Estonian) | *Võlgade vanuseline analüüs*; party column *Hankija*; *Tarnija AS* links to `/records/vendor/V`; 600,00 in *1–30*; reconciliation *2100* |

## 5. Print and CSV

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN50 | Any report shown | Press *Print* / *Prindi* | `window.print()`; the print layout leaves out the top bar, the sidebar, the parameter fields and the buttons (CSS `@media print`, checked by the screenshot run, not by unit tests) |
| RN51 | R20 shown (en); the same in et | Press *Download CSV* / *Laadi alla CSV* | A file `TB-2026-03-01-2026-03-31.csv` (an as-of statement: `BS-2026-04-30.csv`; aged: `aged-receivables-2026-11-30.csv`; G/L detail: `gl-detail-2026-03-01-2026-04-30.csv`), type `text/csv`, UTF-8 with a byte order mark, every line (the last too) ended by CRLF. Header row: the shown column captions; one line per shown row (label, then the amounts). en: `,` between fields and `.` decimals (`1000 Bank,2500.00,0.00,…`); et: `;` between fields and `,` decimals (`1000 Bank;2500,00;0,00;…`). Amounts padded to 2 decimals, never rounded, no thousands separators; dates `yyyy-MM-dd`; a heading line is its label and empty fields; an empty cell is empty; a field holding the separator, a quote or a line break is quoted, quotes doubled (RFC 4180). G/L detail (header *Account, Date, Document, Description, Debit, Credit, Balance*): per account an opening line, one line per journal line, a closing line with the period's debit and credit totals; aged: one line per party, then the total. Built by `web/src/reports/csv.ts` from the result, never from the page's text |

## 6. Grouped navigation

| # | Given | When | Then |
| --- | --- | --- | --- |
| RN60 | The shipped distribution | Read `GET /views` | Every grid and page view in the table above has that section (id, en/et title, `order`), `navOrder` and `scope`. `currency.list` is in Finance without a scope (amends U48); the credit memo list in Sales (amends U10); the chart of accounts in Finance |
| RN61 | The shipped distribution | Every grid or page view | Has a section, one of the nine ids (seven, plus `inventory` and `manufacturing` from operations-web.md); every view of one section id carries the same title and `order`; no two views of a section share a `navOrder` (a new list must take a place) |
| RN62 | The reporting module | Read its views | The page view `reporting.reports`: `kind` `page`, `page` `reports`, title *Reports* / *Aruanded*, section Finance, `navOrder` 40, `scope` `reporting.read`, keywords en *report, trial balance, balance sheet, income statement, aged*, et *aruanne, proovibilanss, bilanss, kasumiaruanne, võlgnevused* |
| RN63 | — | `validateView` of a page view | Valid with a known `page` and no `command`, `query`, `columns`, `sections`. `page` unknown (`ledger`) → `view.unknown-page` at `page`; missing → `view.invalid-shape` at `page`; a page view with `query` → `view.invalid-shape` at `query`; `section.order` or `navOrder` not a whole number → `view.invalid-shape` at `section.order` / `navOrder`; `navOrder` on a form view → `view.invalid-shape` at `navOrder` |
| RN64 | Views in any registration order | `navigationSections` | Views without a section first (untitled), then sections by `order` (a section without one after those with one), ties in the order of their first view; inside a section by `navOrder` (views without one last, in their order). Page views are entries, linking to their page (`navPath`); form views never. A view whose `scope` the person lacks is left out; an empty section is not returned |
| RN65 | The shipped views; the admin (every scope) | Open `/views/sales.invoice-list` with nothing remembered | The sidebar: *Home* first, then the section headings *Sales*, *Purchases*, *Inventory*, *Manufacturing* (operations-web.md OW2), *Finance*, *Projects and services*, *CRM*, *Banking and inbox*, *Setup*. Each heading is a button (`aria-expanded`, `aria-controls` naming its list). *Sales* is open (`aria-expanded="true"`, its links shown, *Sales invoices* `aria-current="page"`); every other section is closed (its links not rendered, or `hidden`). At *Home* every section is closed. A record (`/records/vendor/V`) opens the section of its list (Purchases); a report page (`/reports/run/TB`) opens Finance with *Reports* current |
| RN66 | *Sales* open, *Finance* closed | Click *Finance*; then go (palette, link) to `/views/vendor.list` | *Finance* opens, *Sales* stays open; going to the vendor list opens *Purchases* too. Clicking an open heading closes it |
| RN67 | Finance opened and Sales closed by the person | Reload the app (or open it in a new tab of the same browser) | The same sections are open (stored in `localStorage` under `newday.nav.sections` as `{ "<section id>": true \| false }`), plus the current page's. A stored value that is not valid JSON or not an object of booleans is ignored (the defaults of RN65) |
| RN68 | The accountant (`reporting.read`, no `setup.admin`, no `identity.admin`) | Read the sidebar | No *Setup* heading at all; *Finance* lists *Chart of accounts*, *Open items*, *Reports*, *Currencies*. Without `reporting.read` there is no *Reports* link. A section none of whose entries the person may see is not shown. Hiding is navigation only (as U48). The web app's dev users (`admin@dev`, `accountant@dev`) carry `reporting.read`, as the server's seed does (R86) |
| RN69 | The sidebar | Use the keyboard | Tab reaches *Home*, then every section heading button, and the links of open sections only; Enter and Space toggle a heading; the focus stays on it |
| RN70 | Phone width (390 px) | Open *Menu* / *Menüü* | The drawer has the same section headings, open and closed as in the sidebar; toggling there is remembered the same way; picking a link closes the drawer (U57) |
| RN71 | Estonian UI | Read the sidebar | *Avaleht*, *Müük*, *Ost*, *Ladu*, *Tootmine* (operations-web.md OW5), *Finants*, *Projektid ja teenused*, *Kliendisuhted*, *Pank ja sisendkaust*, *Seadistus*; *Aruanded* under *Finants* |
| RN72 | The page view `reporting.reports` | Ctrl+K *reports* / *aruanded* / *trial balance* | *Reports* is offered and opens `/reports`; a person without `reporting.read` is not offered it |

## Invariants touched (property-tested)

- RN61: every shipped navigation entry has exactly one place (one of the nine sections, a unique `navOrder`), and
  every view of a section agrees on its title and order.
- RN64: the sidebar order depends only on `order` and `navOrder` (and first appearance for ties), never on which module
  registered first; a view the person may not see is never shown.
- The report pages compute no amount (ADR 0004 §4): every amount shown, explained or exported is the server's text,
  only formatted (RN12, RN20, RN51). Explain sends the server's cell query back unchanged (RN20).
- Company scoping of the catalogue (RN1).

## Not in this change

- Defining or editing report definitions in the web app (`reporting.define-report` stays an API and palette command);
  a preview screen for definitions (`POST /reports/preview` stays API-only).
- Pickers for `knownAt` and dimensions (both pass through from the address, RN19); comparison periods beyond the
  definition's own columns (BS shows *Prior year* and IS *Year to date* because their definitions have them; there is
  no comparison parameter on the server).
- Quick period choices (*This month*, *Last year*), saving report parameters per person, scheduling and e-mailing
  reports, PDF export (the browser's print to PDF does it), Excel files.
- Report data in the mock server beyond the example data; the MCP tools `reporting.run` and `reporting.explain-cell`
  (reporting spec, follow-up).
- The General journals page (#363) and list filters (#364); bank pages in *Banking and inbox* (none exist yet).
- Form views (*New sales invoice*) in the sidebar: forms stay in the palette and on their lists.
- The report routes in `contracts/openapi.json`: hosted module routes are not generated yet (open question 9).

## Open questions (with the test author's choices)

1. **Where the list of reports comes from.** Chosen: a server catalogue (`GET /reports`), because saved definitions
   exist only on the server and their names and translations are data; the web app hard-codes no report.
   Alternative: the web app lists the six standard reports and saved definitions wait.
2. **Estonian captions of results.** Chosen: results carry the definition's translations (RN4). Alternative: the run
   takes a language and answers translated labels; rejected because a result is also an API answer for agents.
3. **Period or date.** Chosen: the catalogue says `period` or `as-of` (RN2): a statement of only balances (BS) asks for
   one date; the server already resolves `from` to the fiscal year start when it is left out.
4. **Defaults.** Chosen: the current month for period reports, today for date reports, in the company's time zone, and
   written to the address (RN16). Alternative: the last closed period; there is no read for it yet.
5. **Runs on *Run*, not on every change.** Chosen: a report reruns only on *Run* or Enter (RN17), unlike list filters
   (LU53), because a report run is heavier than a list page and half-typed dates would run it.
6. **Drill-down without the run's instant.** Chosen: the G/L detail link carries only a `knownAt` the address had
   (RN22); the run's own read instant would be refused for 5 seconds (R48). The explain dialog does use the cell's
   instant (explain is exempt), so its lines equal the cell; the G/L detail opened later may include later postings.
7. **CSV format follows the UI language** (RN51): et `;` and decimal comma, so a double click opens it in an Estonian
   Excel; en `,` and decimal point. Alternative: always RFC 4180 with a dot, for machines (the API is for machines).
8. **Section membership.** Chosen as in the table: quotes under Sales (sales documents, though the CRM module owns
   them); inbound e-invoices under Purchases (they become purchase invoices); contracts under Projects and services
   (recurring service billing); calendars, people and schedules under Setup. Currencies move to Finance and lose the
   `setup.admin` scope so the accountant sees exchange rates; calendars and schedules gain `setup.admin` and people
   `identity.admin` (they were shown to everyone).
9. **Report types in the web app are written by hand** (`web/src/api/reports.ts`), like `Explanation`, because hosted
   module routes are not in the generated OpenAPI yet; the web fixtures are the server's JSON for the reporting spec's
   numbers, and RN3/RN4 pin the new members on the server. A follow-up generates the report routes into
   `contracts/openapi.json`.
10. **Order as data.** Chosen: `section.order` and `navOrder` on the views (RN60, RN64), so a partner's plugin can
    place its lists without web code, and the order no longer depends on module registration order.
11. **Collapsed by default.** Chosen: with nothing remembered only the current page's section is open (RN65), as the
    issue asks; seven headings fit a laptop screen without scrolling.
12. **Remembered per browser, not per person** (`localStorage`, RN67): no server state for a menu; people who share a
    browser share it.
13. **G/L detail page size 200** (RN30): the server allows 1–5000 (default 500); 200 lines render quickly and *Show
    more* continues.
