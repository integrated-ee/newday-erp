# Reporting (`src/NewDay.Modules.Reporting`)

> Financial reports read from the ledger: report definitions (versioned master data with rows, columns and formulas),
> the standard trial balance, balance sheet and income statement, previews and cell explanations, the G/L detail, aged
> receivables and payables, and the home page's key figures. Read-only apart from `reporting.define-report`. People use
> the Reports page and the home page; agents use the MCP read tools generated from the routes. The project holds two
> hosted modules: `reporting` (definitions and `/reports/...`) and `home` (`/home/key-figures`). Depends on Finance
> (chart, fiscal years, dimensions, posting groups, tax categories), Payments (open items, open amounts), Banking (bank
> accounts, statements, uncleared entries), Tax returns (period to file) and the kernel's journal and balance reads.
> Country-neutral.

**Specs:** [slice-4/reporting.md](../../specs/slice-4/reporting.md) (R1–R96),
[reports-and-navigation-ui.md](../../specs/reports-and-navigation-ui.md) (catalogue RN1–RN2, Reports page RN62),
[standard-reports.md](../../specs/standard-reports.md) (decision 16, SR70, SR73, SRG1: the catalogue's VAT reconciliation, #95),
[home-key-figures.md](../../specs/home-key-figures.md) (HK*), [balance-projection.md](../../specs/balance-projection.md),
[generated-module-routes.md](../../specs/generated-module-routes.md),
[annual-report.md](../../specs/annual-report.md) (AR*, #89; increments A: the core framework, and C: the page and the filing record).
**ADRs:** [0019 reporting journal reads](../../adr/0019-reporting-journal-reads.md),
[0029 balance projection](../../adr/0029-balance-projection.md),
[0030 home key figures read models](../../adr/0030-home-key-figures-read-models.md).
**Reference:** [commands](../reference/reporting.md) (generated).

## Concepts

- **Report definition** — code, name, rows, columns, optional coverage check, optional balance check formula,
  translations. Versioned record; saving again makes the next version.
- **Row types** — `Heading` (caption only), `Accounts` (total of an account selector), `Total` and `Formula` (formula
  over other rows). Row options: flip sign, hide when zero, expand by account (one sub-row `{row}:{account}` per
  account), a dimension filter.
- **Column types** — `Balance` (to the period end), `OpeningBalance` (before the period start), `NetChange`, `Debit`,
  `Credit` (positive), `Formula` (over other columns of the row). Column period: `Current`, `PriorYear` (same period a
  year earlier), `YearToDate` (from the start of the fiscal year containing the run's last day).
- **Account selector** — comma-separated items: account number (`2410`), inclusive ordinal range (`1000..1999`),
  prefix (`24*`), category (`category:Asset`), or `*` (`AccountSelector`).
- **Formula** — numbers, codes, `+ - * /`, unary minus, parentheses, `sum(A..B)` (codes between A and B in definition
  order), `sum(A, B, …)`, `abs(x)`, `divnz(a, b)` (0 on division by zero). No variables, conditions or recursion. An
  empty operand or a division by zero gives an empty cell. Limits: 1000 characters, 500 tokens, nesting 32, formula
  chain 32 (`Formula`, `DefinitionCompiler`).
- **Coverage** — `BalanceSheet` (asset, liability, equity accounts), `IncomeStatement` (income, expense), `All`: each
  such account must be picked by exactly one account row.
- **Known at** — an instant: the report shows what was committed by then. Must be at least 5 seconds in the past.
- **Standard reports** — `TB`, `BS`, `IS`, built in by account category (`StandardDefinitions`); their codes are
  reserved.

## Streams and state

| Stream / record | Kind | State |
|---|---|---|
| `reporting.definition/{company}:{code}` | versioned record | `ReportDefinitionState` |
| `annual-report.mapping/{company}:{definition}` | versioned record | `AnnualReportMappingState`: the company's own account → line rows, sorted by account (at most 2000) |
| `annual-report.comparatives/{company}:{definition}:{fiscalYearStart}` | versioned record | `AnnualReportComparativesState`: the prior period's dates and the entered amounts per line |
| `annual-report.year/{company}:{definition}:{fiscalYearStart}` | event stream, projected to `AnnualReportYearState` | the filings a person recorded for a year with one definition, in order: number, filing date, definition version and the exact file |
| `annual-report.filed/{company}` | sync projection | `AnnualReportFiledRow`: the last fiscal year filed and its definition; while it is there `company.set-country` is refused (`annual-report.country-report-filed`, [parties](../../specs/slice-4/parties.md) section 9) |
| `reporting.chart/{company}` | sync projection of `account.created` and `account.updated` (ADR 0017) | `ReportingChartState`: every account with its category, ordinal order; read by the define handler for the coverage check |

The `home` module has no state of its own. It reads read models owned by other modules:
`payments.open-amounts/{company}` and `bank.account-uncleared/{company}` (ADR 0030), and the kernel's balance
projection (ADR 0029).

## Commands

| Command | What it does | Errors |
|---|---|---|
| `reporting.define-report` | Compiles the definition (`DefinitionCompiler.Compile`), then checks coverage against `reporting.chart`; saves the record. | `report-definition.code-invalid` (`^[A-Z0-9_-]{1,20}$`), `report-definition.code-reserved` (TB, BS, IS), `report-definition.name-required`, `report-definition.no-rows`, `report-definition.no-columns`, `report-definition.too-many-rows` (> 500), `report-definition.too-many-columns` (> 50), `report-definition.line-code-invalid` (`^[A-Z][A-Z0-9_]{0,19}$`), `report-definition.duplicate-code`, `report-definition.selector-invalid`, `report-definition.formula-invalid`, `report-definition.formula-unknown-code`, `report-definition.formula-circular`, `report-definition.formula-too-deep`, `report.dimension-not-found`, `report.dimension-not-global`, `report.dimension-value-not-found`, `report-definition.account-not-covered`, `report-definition.account-covered-twice` |
| `annual-report.set-mapping` | Upserts or (line null) removes the company's mapping rows of a definition, checked against its newest version; no change gives no event. | `annual-report.definition-unknown`, `account.not-found`, `annual-report.mapping-duplicate-account`, `annual-report.line-unknown`, `annual-report.mapping-wrong-statement`, `annual-report.mapping-too-many-rows` |
| `annual-report.set-comparatives` | Saves the prior year's figures of a fiscal year by line (for a first year in the system); an empty list removes them; the same figures again save nothing (no event). | `annual-report.definition-unknown`, `annual-report.fiscal-year-not-found`, `annual-report.comparatives-period-invalid` (prior start before the year, at most 18 months back), `annual-report.line-unknown`, `annual-report.comparatives-duplicate-line`, `annual-report.amount-precision` |
| `annual-report.record-filing` | Records that a person uploaded the report's file (`on`, `expectedHash`): computes the report again from the read context's ledger balances and emits the exact file it hashed. Recording again gives the next number. Declared `[RequiresSignedInPerson]` (#813, ADR 0063): the kernel refuses anyone but a person signed in now, before the handler, in simulate and execute; a schedule cannot hold it. | `annual-report.person-required` (the kernel's refusal: rule `file-by-person`, no field, no args), `annual-report.definition-unknown`, `annual-report.fiscal-year-not-found`, `annual-report.year-not-ended`, `annual-report.no-version` (in this order), the errors of the report itself, `annual-report.file-changed` (the file's hash is not `expectedHash`) |

`annual-report.set-mapping` and `annual-report.set-comparatives` are on scope `reporting.admin`,
`annual-report.record-filing` on its own scope `annual-report.file`; all three simulate like every command (pure
handlers; the definitions and the format come from the slots through the read context). A recorded filing is never
changed or removed: a report filed again is the next filing.

No ledger postings. A definition is corrected by defining it again (the next version); there is no delete.

## Events

`annual-report.filed-by-hand` (`AnnualReportFiledByHand`, on the year's stream): definition and version, the fiscal year,
the filing date, `filingNo` (1, 2, … per definition and year) and the file (name, media type, content, `sha256:` hash).
The chart projection consumes Finance's account events.

## Read side

`ReportService` (one instance per company read scope; reads only, deterministic for the same committed data and read
instant). Every journal read of one run is one batch (`ReadScope.Explain.ReadJournalBatchAsync`), one snapshot on
PostgreSQL, at the run's read instant (known-at, else now).

| Route (operation `reporting.read`) | MCP tool | What it answers |
|---|---|---|
| `GET /reports` | `list_reports` | catalogue: `TB`, `BS`, `IS`, G/L detail, aged receivables, aged payables, the VAT reconciliation (`vat-reconciliation`, a period; only with the tax returns module, whose `GET /vat/reconciliation/{returnCode}` answers it), then the company's definitions by code. A statement asks for one date (`AsOf`) when every non-formula column is a balance, else a period. |
| `GET /reports/run/{code}` | `run_report` | runs the saved definition (current version) or standard report for `from`/`to` (from defaults to the fiscal year start), `knownAt`, dimension filters. Each cell carries a `CellQuery` (accounts, dates, filters, measure, instant). Result includes the journal position and the checks (unmapped accounts, balance check). |
| `POST /reports/preview` | `preview_report` | runs an unsaved definition; coverage problems are listed in the checks instead of refused. Nothing is saved. A read tool since [mcp-parity](../../specs/mcp-parity.md) decision 7 (`AgentReadable`; its arguments are the body's `definition` and `parameters`). |
| `POST /reports/explain` | `explain_report_cell` | a cell's total per account, then its journal lines, at the cell's instant. |
| `GET /reports/gl-detail` | `get_gl_detail` | posted lines per account for a period with opening, debit, credit, closing and running balance; pages of 1–5000 lines; the opaque cursor carries the last line, running balance and the first page's instant, so every page reads the same journal. |
| `GET /reports/aged/{receivables\|payables}` | `get_aged_report` | open items as of a date from `payments.open-item` states (party kind `customer` = receivables, any other = payables), remaining after settlements in force on that date, days overdue from the due date, buckets (default 30/60/90; 1–10 ascending bounds, 1–36500 days), grouped by party; control-account check: ledger balance of each control account (`ReadScope.AccountBalancesAsync`) vs. the aged total. |
| `GET /home/key-figures` (operation `home.read`, every member) | `get_key_figures` | see below |

Request errors: `report.not-found`, `report.period-invalid` (dates before 1900-01-01, from after to),
`report.no-fiscal-year`, `report.known-at-too-recent`, `report.dimension-*`, `report.buckets-invalid`,
`report.page-invalid`. They surface as HTTP 400 with the typed errors; a read over the row cap as 500
`read.too-many-rows`.

**Key figures** (`KeyFiguresService`, spec home-key-figures). As of a date (default the company's today, 1900-01-01 to
9998-12-31):

| Section | Needs | Source |
|---|---|---|
| `cash` | `reporting.read` | balances of every bank account's G/L account and every cash account (each once); per bank account the latest statement on or before the date and uncleared entries now (`BankAccountFigures`) |
| `receivables`, `payables` | `reporting.read` | `payments.open-amounts` row minus items posted after the date; overdue and due within 7 days (the date included); control accounts from customer/vendor posting groups |
| `balanceSheet` | `reporting.read` | as `BS` column `BALANCE`, by account category |
| `profitAndLoss` | `reporting.read` | as `IS` for this month, the year to date, and the same periods a year back (null when no fiscal year contains the day) |
| `vat` | `reporting.read`, tax returns installed | the period to file next (`TaxReturnReader.PeriodToFileAsync`), movements on the tax categories' payable, deductible and reverse-charge accounts |
| `work` | membership only | counts capped at 100: `approvals` (policy queue index), `bank-entries`, `bank-proposals`, `inbox` (`inbox.items` status new), `e-invoices` (`e-invoice.inbound-list` status received), `follow-ups` (`follow-up.list` with `ownerId=$me`: the reader's own open follow-ups, 0 while the sales assistant is off; #582); a list query a work item reads that refuses (`QueryRefusedException`, `ReadLimitExceededException`: the list is larger than its read covers) shows the item as more than the cap ("100+") instead of failing the figures; each only when its module is installed; then `pack-updates` (#505) when the caller is permitted `countrypack.apply`: the company's packs whose automatic update is unread or whose status is `NeedsConfirmation` or `UpdateRefused` (the System modules page's status rules over `CompanyCountryPackReader.ReadStoredAsync`: stored state only, the last run's held keys instead of the planner), linked with the new link kind `Page` to `system-modules` |

Sections the caller may not read are null and not computed. Every figure carries a `KeyFigureLink` (list, record,
report, aged report, G/L detail, VAT period or queue). All ledger reads are one batch; balances come from the balance
projection, only partial months read journal lines.

**Views:** page `reporting.reports` (section Finance, nav order 40, scope `reporting.read`) and page
`reporting.annual-report` (section Finance, nav order 47, page `annual-report`, the same scope). The home page is a web
page reading `/home/key-figures`.

## Annual report (#89, increments A and C)

Spec [annual-report.md](../../specs/annual-report.md). A localization offers annual report definitions (statements
of lines with an element, a sign, default mapping selectors, formulas for totals and checks) and a file format; the
core computes and writes nothing country-specific.

- **Reads** (`AnnualReportReader`, all on `reporting.read`, REST and MCP alike):
  `GET /annual-reports` (`list_annual_reports`: definitions with versions, fiscal years with ledger status,
  each year's `filings` (definition, number, date, hash) and `latestHash`, the hash of the newest of them),
  `GET /annual-reports/{definition}/{fiscalYearStart}?on&knownAt` (`get_annual_report`: the preview),
  `GET /annual-reports/{definition}/{fiscalYearStart}/file` (`download_annual_report`: the file as an attachment with
  `X-Content-Type-Options: nosniff`, 400 with the errors when there is none) and
  `GET /annual-reports/{definition}/mapping?fiscalYearStart` (`get_annual_report_mapping`: every account, its line and
  where it comes from, flagged when unmapped with an amount). An unknown definition or fiscal year answers 404; other
  refusals 400. `fiscalYearStart` in the path is parsed as yyyy-MM-dd by the handler (no route constraint: the literal
  `mapping` segment wins over the parameter).
- **Computation** (`AnnualReportComputation.Compute`, pure): the version in force on the filing date (`on`); each
  account's line from the `reporting.annual-report-line` decision rule; per column two legs from the books (opening
  balance up to the day before the year, including closing entries; the year's movement, excluding them) or the
  entered comparatives; the year result line takes minus the income and expense movement. Totals and checks are
  formulas over the statement's lines. Every amount carries its `CellQuery` legs, so `explain_report_cell` explains it.
  A total line carries its `formula` and the preview the version's `checks`, so a client can compute the same totals
  over figures a person is typing (AR64); `Golden/formula-cases.json` holds the cases both evaluators must pass.
  Errors: `annual-report.account-unmapped`, `annual-report.mapping-wrong-statement`, `annual-report.mapping-line-retired`,
  `annual-report.earlier-result-not-closed`, `annual-report.check-failed` (difference = left − right); warnings
  `year-not-ended`, `year-partly-booked`, `no-comparatives`, `comparatives-entered`, `year-not-closed` (only with the
  ledger module, whose `YearEndState` it reads: hence the project reference to Ledger).
- **One snapshot**: all legs, the totals of each month of the year and the journal position come from one
  `ReadScope.Explain.ReadJournalBatchAsync` at the read instant (`knownAt`, at least 5 s back, else now); the preview
  returns `journalPosition` and `readAt`. Only when the first month is empty and a later one is not
  (`year-partly-booked`), one more batch of day totals of that month, at the same instant, finds `firstEntry`.
- **File**: `XbrlInstanceWriter` writes a deterministic XBRL instance (fixed namespace order, contexts `CY_END`, `CY`,
  `PY_END`, `PY` and numbered member contexts, unit `iso4217:EUR`, `decimals="2"`, invariant amounts, `\n` line
  ends, UTF-8 without BOM); `AnnualReportFile.Of` hashes it (`sha256:`). Reading saves nothing.
- **One preparation for the read and the filing** (`AnnualReportPreparation`): resolving the definition, the year and the
  version, the prior column, the rule requests and writing the file are the same code; only the source of the balances
  differs (the read's journal batch, the handler's `IReadContext.LedgerBalances`). So the hash the page shows is the one
  the command computes on the same books, and a posting in between that changes the file refuses the filing.
- **Filings** (`AnnualReportFilings`): the handler, the fold of the year's stream, the list's summaries and the record
  read `annual-report-year` (`GET /records/annual-report-year/{definition}:{yyyy-MM-dd}`: every filing with its file as
  filed; history on). Within a definition the newest filing is the one with the highest
  number, also when it was recorded with an earlier date than the one before; the filing dates (then the code) only order
  the definitions of a year among themselves.
- **Definition check** (`AnnualReportDefinitionCheck.Check`, pure, run on the version in force by the preparation, so by
  the read, the file and the filing): each total whose formula divides, uses a function other than `sum`, does not parse or
  names a line its statement does not have is `annual-report.formula-invalid`, and each total that needs itself is
  `annual-report.formula-circular` (field `statements[i].lines[j].formula`, args `definition`, `line`, `formula`). Any of
  them gives no report. `AnnualReportDefinitionTests` (architecture tests) runs it over every definition the distribution
  offers.
- **Texts**: the messages name the column and the account's category as arguments with fixed values; their words per
  language are `[ArgText]` on the error code, so every screen shows "aruandeaastal" and not "current".
- **Errors** `annual-report.format-unavailable` (no installed module writes the definition's format) and
  `annual-report.format-invalid` (the format built an XBRL instance `XbrlInstanceWriter.Check` refuses: reserved or
  duplicate namespace prefix, undeclared prefix, unknown context, an amount with more than two decimals; or it answered neither a file nor an error; the read
  reports it instead of failing). The file route sends `application/xml` when the format says so, otherwise
  `application/octet-stream`.

## Extension points

| Slot | Kind | Filled by |
|---|---|---|
| `reporting.annual-report-definitions` | chained; request company and country, answer the definitions offered | a localization |
| `reporting.annual-report-format` | chained; request a format code, answer an `IAnnualReportFormat` | a localization (e.g. via `XbrlInstanceWriter`) |
| `reporting.annual-report-line` | decision rule (#549); request account, category, company row, default line and the mappable lines; answer line and source | built-in: the company's row, else the definition's default mapping; a rule answering a line that is not mappable or of the wrong statement is refused (`kernel.rule-result-invalid`) |

A localization also ships its statutory statements as report definitions (with a coverage check); the standard
reports need no country pack.

## Workers and integrations

None.

## Invariants

| Invariant | Proved by |
|---|---|
| The trial balance balances and each account adds up | `ReportingPropertyTests.R90_…` |
| The balance sheet balances; its result is the year-to-date result | `ReportingPropertyTests.R91_…` |
| A report known at T equals the report of what was committed by T | `ReportingPropertyTests.R92_…`, `KnownAtTests`, `ReadInstantTests` |
| Every cell explains to exactly its amount | `ReportingPropertyTests.R93_…`, `CellExplainTests` |
| The G/L detail ties to the trial balance | `ReportingPropertyTests.R94_…`, `GlDetailTests` |
| Aged reports reconcile to the control accounts at every date | `ReportingPropertyTests.R95_…`, `AgedTests` |
| A preview gives the same rows as the saved definition | `ReportingPropertyTests.R96_…` |
| Another company's data never shows | `IsolationTests.R87_*` |
| Annual report: amounts are the exact cents of their accounts and explain to their legs; every account with an amount is on one line or reported once; balanced, closed books pass the checks | `ArPropertyTests.AR59_…`, `AR102_…`–`AR105_…` |
| Annual report file is byte-stable (same books, other instance, later known-at, close/reopen) | `ArPropertyTests.AR100_…`, `AR101_…`, `ArFileTests.AR50_…` (golden file) |
| The filing handler computes the preview's file byte for byte on the same books, and refuses another hash | `ArFilingTests`, `ArFilingPostgresTests`, `ArPropertyTests` (increment C) |
| The browser's comparatives totals equal the server's | `ArFormulaParityTests` and `web/src/annualReport/totals.test.ts` over the same cases |
| Every key figure equals the report it links to | `KeyFiguresParityPropertyTests.HK50_…`, `KeyFiguresPostgresTests` |
| Key figures stay within their read cost; projections are guarded | `KeyFiguresReadCostTests`, `KeyFiguresProjectionGuardTests` |

## Closing entries (#71)

Spec: [year-end close](../../specs/year-end-close.md) decision 7, increment A, and the reporting and home key figures
errata.

- A report column has `closingEntries` (`ClosingEntriesColumn`: `Include`, the default and what a definition saved
  before reads as, or `Exclude`; labels Include / Arvesta, Exclude / Jäta välja). Each column's amounts, its
  `CellQuery.ClosingEntries` (the kernel mode) and its explanation follow it; formula cells carry their column's mode.
- The standard `IS` excludes closing entries in `PERIOD` and `YTD`, so a closed year's income statement is unchanged;
  `BS` and `TB` include them.
- `CellLine.Closing` and `GlDetailLine.Closing` mark lines of closing entries in explanations and the G/L detail.
- Home key figures: `ProfitAndLoss` excludes closing entries (as `IS`), `BalanceSheet` includes them (as `BS`).

## Known limits and follow-ups

- Annual report: the one country definition is Estonia's `EE-ANNUAL` ([Localization.EE](Localization.EE.md)); a company of
  another country sees an empty list until a localization offers one.
- The record `annual-report-year` is readable by every member of the company, like `tax-period`: record reads have no
  scope of their own.
- No delete or deactivate of a report definition.
- The G/L detail takes posting dates only, while the ledger side of the VAT reconciliation is by tax date. An entry whose
  two dates are in different periods is therefore missing from, or extra in, the G/L detail that the reconciliation page
  links to; the page says so, and its *Tax date difference* tells how much (standard-reports SRG6).
- Aged reports read every open item state of the company (cap 200,000 rows); key figures read one row plus a range.
- Key figures have no charts, trends, inventory or WIP figure (spec home-key-figures "Not in this change").
- The list reads behind `bank-account.list` and the chart still show balances to every member; only the home cash card
  is behind `reporting.read` (spec home-key-figures).
