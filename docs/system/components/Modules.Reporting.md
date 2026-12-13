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
[home-key-figures.md](../../specs/home-key-figures.md) (HK*), [balance-projection.md](../../specs/balance-projection.md),
[generated-module-routes.md](../../specs/generated-module-routes.md).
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
| `reporting.chart/{company}` | sync projection of `account.created` and `account.updated` (ADR 0017) | `ReportingChartState`: every account with its category, ordinal order; read by the define handler for the coverage check |

The `home` module has no state of its own. It reads read models owned by other modules:
`payments.open-amounts/{company}` and `bank.account-uncleared/{company}` (ADR 0030), and the kernel's balance
projection (ADR 0029).

## Commands

| Command | What it does | Errors |
|---|---|---|
| `reporting.define-report` | Compiles the definition (`DefinitionCompiler.Compile`), then checks coverage against `reporting.chart`; saves the record. | `report-definition.code-invalid` (`^[A-Z0-9_-]{1,20}$`), `report-definition.code-reserved` (TB, BS, IS), `report-definition.name-required`, `report-definition.no-rows`, `report-definition.no-columns`, `report-definition.too-many-rows` (> 500), `report-definition.too-many-columns` (> 50), `report-definition.line-code-invalid` (`^[A-Z][A-Z0-9_]{0,19}$`), `report-definition.duplicate-code`, `report-definition.selector-invalid`, `report-definition.formula-invalid`, `report-definition.formula-unknown-code`, `report-definition.formula-circular`, `report-definition.formula-too-deep`, `report.dimension-not-found`, `report.dimension-not-global`, `report.dimension-value-not-found`, `report-definition.account-not-covered`, `report-definition.account-covered-twice` |

No ledger postings. A definition is corrected by defining it again (the next version); there is no delete.

## Events

None of its own. The chart projection consumes Finance's account events.

## Read side

`ReportService` (one instance per company read scope; reads only, deterministic for the same committed data and read
instant). Every journal read of one run is one batch (`ReadScope.Explain.ReadJournalBatchAsync`), one snapshot on
PostgreSQL, at the run's read instant (known-at, else now).

| Route (operation `reporting.read`) | MCP tool | What it answers |
|---|---|---|
| `GET /reports` | `list_reports` | catalogue: `TB`, `BS`, `IS`, G/L detail, aged receivables, aged payables, then the company's definitions by code. A statement asks for one date (`AsOf`) when every non-formula column is a balance, else a period. |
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
| `work` | membership only | counts capped at 100: `approvals` (policy queue index), `bank-entries`, `bank-proposals`, `inbox` (`inbox.items` status new), `e-invoices` (`e-invoice.inbound-list` status received), `follow-ups` (`follow-up.list` with `ownerId=$me`: the reader's own open follow-ups, 0 while the sales assistant is off; #582); each only when its module is installed; then `pack-updates` (#505) when the caller is permitted `countrypack.apply`: the company's packs whose automatic update is unread or whose status is `NeedsConfirmation` or `UpdateRefused` (the System modules page's status rules over `CompanyCountryPackReader.ReadStoredAsync`: stored state only, the last run's held keys instead of the planner), linked with the new link kind `Page` to `system-modules` |

Sections the caller may not read are null and not computed. Every figure carries a `KeyFigureLink` (list, record,
report, aged report, G/L detail, VAT period or queue). All ledger reads are one batch; balances come from the balance
projection, only partial months read journal lines.

**Views:** page `reporting.reports` (section Finance, nav order 40, scope `reporting.read`). The home page is a web
page reading `/home/key-figures`.

## Extension points

None declared or filled. A localization ships its statutory statements as report definitions (with a coverage
check); the standard reports need no country pack.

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

- No delete or deactivate of a report definition.
- Aged reports read every open item state of the company (cap 200,000 rows); key figures read one row plus a range.
- Key figures have no charts, trends, inventory or WIP figure (spec home-key-figures "Not in this change").
- The list reads behind `bank-account.list` and the chart still show balances to every member; only the home cash card
  is behind `reporting.read` (spec home-key-figures).
