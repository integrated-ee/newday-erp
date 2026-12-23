# Standard report set for release 1 (#95)

**Goal.** Release 1 ships the report set the design doc lists for a service business, and every figure ties back to
the books. #345 delivered the first part: trial balance, G/L detail, income statement, balance sheet, and aged
receivables and payables. This spec covers the rest:
- the journal listing (day book);
- the cash flow statement (indirect method);
- the VAT reconciliation across periods;
- project profitability;
- customer and vendor balance confirmations.

For each read the spec gives its parameters, columns, totals, drill-down and time axes, and the tests that prove it
ties to the trial balance, the ledger or the open items.

**Status.** Draft by the spec author, 22 Dec 2026, for Villem's approval (`villem-approved`). Revised the same day
after the `code-reviewer` review of 684067b (four majors, sixteen minors and the nits). Q2 and Q3 come from that
review. After approval, the test author starts (docs/process.md).

**Issue.** #95 (R1 Service business; depends on #88 and #67). It builds on:
- `docs/specs/slice-4/reporting.md` (#88: definitions, two time axes, explain, ids R1–R96);
- `docs/specs/reports-and-navigation-ui.md` (#365: the report pages, RN1–RN72);
- `docs/specs/balance-projection.md` (#303);
- `docs/specs/home-key-figures.md` (the cash marker);
- `docs/specs/vat-returns-web.md` (the per-period checks);
- the projects module (time ledger, project invoices, WIP);
- `docs/specs/paged-read-models.md` and ADRs 0019, 0030, 0041 and 0045.

Related work done elsewhere:
- export and scheduling: #96;
- report filters on any dimension, and a column per dimension value (`columnsBy`): #404 (PR #827,
  `docs/specs/dimensions-daily-use.md`, I14 and I15);
- fiscal years of 1–24 months: #541;
- aging at scale: #427;
- the source command on journal entries: #388;
- the annual report: #89;
- the migration checks that use these reports: #101;
- the customer statement document: #851.

**Design doc.** The source is *Documents, reporting, migration → Financial and statutory reporting*. Its table
*Standard report set, release 1* asks for each report what follows. No country is named here; the EE data in the
scenarios is test data only.

| Report | What the design doc asks |
| --- | --- |
| Trial balance | "per account, optionally per dimension"; ties to "Journal sums to zero" |
| G/L detail and journal listing | ties to the trial balance |
| Balance sheet | a definition in the statutory form; assets = liabilities + equity |
| Income statement | "by nature; by function as an option"; the year result ties to the balance sheet |
| Cash flow (indirect) | built from "Balance changes plus a cash-flow class per account"; ties to "Change in cash accounts" |
| Aged receivables and payables | settlements projection, as-of date, configurable buckets; ties to the control accounts |
| KMD with INF and VAT reconciliation | VAT fields on the journal; ties to the VAT accounts. "The KMD logic stays in the localization module" |
| Project profitability | built from "Journal with the project dimension, time ledger, WIP"; ties to the project WIP accounts |
| Customer and vendor balance confirmation | "Settlements; a read and a printable page. The document comes later" (corrected with Q1); ties to the aged report |

Also from the same section:
- *Two time axes*: the posting date and the time an entry was recorded.
- *Fast execution*: a trial balance over 12 months and 1M lines in under 1 s.
- Agents: "They never total raw lines themselves."

Three points read the design doc or one of Villem's decisions in a way he has not confirmed. The decision lead decided
them on Villem's delegation, 22 Dec 2026, open to his review (*Questions for Villem*):
- **Q1.** The design doc contradicted itself on balance confirmations. The report table had the confirmation in the
  release-1 set, rendered through document output, but the documents table lists the *balance confirmation* document
  under "Later" (releases 2–3). Release 1 has the read and a printable page; the document comes later, and the report
  table now says so.
- **Q2.** Villem's decision of 14 Dec 2026 moved the cash flow statement to release 2, and it can be read two ways. It
  is read as the statement in the annual report file only, so increments C–E are built in release 1. Villem is asked
  to check this reading.
- **Q3.** The design doc builds project profitability from "Journal with the project dimension, time ledger, WIP".
  This spec shows the G/L cost under the project's dimension value in its own column and counts it in the margin.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows,
output or a typed error (`code`, field). Amounts are in EUR, and journal amounts are debit positive. Every command
scenario is also simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## Increments

There are thirteen increments of one to three hours each. Each is one implementer's work and ends with its own system
documentation:
- `docs/system/components/<X>.md` for every project it changes;
- `Web.md` for a web change;
- `reference/` regenerated with `python3 tools/system-docs.py generate`.

| Increment | Projects | Scenarios | What it delivers |
| --- | --- | --- | --- |
| **A1. Journal lines in date order** | Kernel.Abstractions (`JournalLineOrder.Date` and its row sort), Kernel (in memory; PostgreSQL order, the index `journal_entry_date_id` replacing `journal_entry_date`) | SR15, SR131 | the kernel's journal line read in posting-date order, in both kernels |
| **A2. Journal listing read** | Reporting, Contracts | SR1–SR9, SR120, SR130 | `GET /reports/journal` / `get_journal_listing`: entries in posting-date order, paged by line, period totals |
| **B. Journal listing page** | Reporting (catalogue entry), web | SR10–SR14 | `/reports/journal` and its catalogue entry |
| **C. Cash-flow class on accounts** | Finance, Localization.EE, Contracts | SR20–SR27 | `cashFlowClass` on `account.create` / `account.update`, its validation and display; EE pack version 23 sets classes and marks 1000 and 1020 as cash |
| **D. Cash-flow selector and row measure** | Reporting, Contracts | SR30–SR36 | the decision rule `reporting.cash-flow-class`, the `cashflow:` account selector, and the row `measure` in definitions |
| **E. Cash flow statement** | Reporting | SR40–SR51, SR121, SR132 | the standard definition `CF` (reserved code) and its catalogue entry; it runs on the existing statement page |
| **F. VAT reconciliation read** | TaxReturns, Contracts | SR60–SR68, SR122, SR133 | `GET /vat/reconciliation/{returnCode}` / `get_vat_reconciliation`: the per-period checks over a range, totals and the VAT accounts' movement |
| **G. VAT reconciliation page** | Reporting (catalogue entry), web | SR70–SR73 | `/reports/vat-reconciliation` and its catalogue entry |
| **H1. Project profit rows** | Projects | SR88, SR89, SR123 (b) | the bucketed projections `projects.profit-month`, `projects.wip-months` and `projects.dimension-values` (ADR 0045), written in the commit and rebuilt by replay |
| **H2. Project profitability read** | Projects (read), Reporting (route), Contracts | SR80–SR87, SR90–SR92, SR97–SR99, SR123, SR134 | `GET /reports/project-profitability` / `get_project_profitability`, with the G/L cost and the WIP tie |
| **I. Project profitability page** | Reporting (catalogue entry), web | SR93–SR96 | `/reports/project-profitability` and its catalogue entry |
| **J1. Balance confirmation read** | Reporting, Contracts | SR100–SR108, SR112, SR124, SR125, SR135 | `GET /reports/balance-confirmation/{partyKind}/{partyId}` / `get_balance_confirmation` |
| **J2. Balance confirmation page** | Reporting (catalogue entry), web | SR109–SR111 | `/reports/balance-confirmation`, its catalogue entry, and the link from the aged report |

Order:
- A2 after A1, B after A2, D after C, E after D, G after F, H2 after H1, I after H2, and J2 after J1.
- The streams A–B, C–E, F–G, H–I and J are independent of each other.
- C–E are built in release 1 (Q2, decision 8).
- H counts the G/L cost in cost and margin, with its own column and flag (Q3, decision 10).
- A catalogue entry lands with its page (decision 16), so the catalogue never offers a report the web cannot open.
- SR115 and SR116 (catalogue order, parity) are checked by every increment that adds an entry or a route. SR117
  (Print and Download CSV) is checked by every page increment for its page.
- SR126 and SR127 (determinism, known at) are checked by every read increment.

## What exists on main

As of `ae329ee` (22 Dec 2026), the commit this spec branches from:

| Report | Server (`src/`) | Web (`web/src/`) | Proved by |
| --- | --- | --- | --- |
| Trial balance (`TB`) per account; per one dimension value through the run filter (global dimensions until #404's I14) | `NewDay.Modules.Reporting/StandardDefinitions.cs`, `ReportService.cs`, `DefinitionCompiler.cs`, `Formulas.cs` | `reports/StatementReport.tsx` | reporting R20, R26 |
| Balance sheet (`BS`, by category, with the prior year) and income statement (`IS`, by nature, period and year to date) | `StandardDefinitions.cs`, `ReportService.cs` | `reports/StatementReport.tsx` | R21, R22 |
| Company report definitions: any rows and columns, row and column dimension filters, formulas, coverage and balance checks, preview. An income statement by function is such a definition (R27) | `ReportDefinitions.cs`, `DefinitionCompiler.cs`, `Formulas.cs`, `ReportService.cs` | runs from the catalogue | R1–R31 |
| G/L detail | `GlDetail.cs`, `ReportService.cs` | `reports/GlDetailReport.tsx` | R60–R65, RN30–RN33 |
| Aged receivables and payables, with the control-account check | `Aged.cs`, `ReportService.cs` | `reports/AgedReport.tsx` | R70–R79, RN40–RN44 |
| Explain per cell (`CellQuery` → accounts → journal lines → command) | `ReportService.cs` (`ExplainCellAsync`) | `records/ExplainableAmount.tsx`, `reports/common.tsx` | R50–R56 |
| Report catalogue | `ReportCatalog.cs` | `reports/pages.tsx` | RN1, RN10 |
| Routes and MCP tools (`list_reports`, `run_report`, `get_gl_detail`, `get_aged_report`, `preview_report`, `explain_report_cell`) | `ReportingEndpoints.cs` | `api/reports.ts` | R80–R87, mcp-parity |
| Home key figures (money in bank and cash, open items, VAT) | `KeyFigures.cs`, `HomeModule.cs` | `home/` | home-key-figures |
| Annual report: the statutory balance sheet and income statement per fiscal year, and the XBRL file | `NewDay.Modules.Reporting/AnnualReports/` (the EE definition is in PR #823) | `annualReport/` | annual-report.md |
| KMD with INF (and VD): preview, filing, settlement, and checks per period (declared, booked, ledger) | `NewDay.Modules.TaxReturns/TaxReturnReader.cs`, `TaxReturnPreviews.cs`, `TaxSettlement.cs`; `NewDay.Localization.EE/EstonianVatReturn.cs`, `EstonianVdReturn.cs` | `vatReturns/` | vat-returns-web.md |
| A project's current position (hours, cost, invoiced, posted WIP) on its record | `NewDay.Modules.Projects/ProjectReadViews.cs`, `ProjectBilling.cs` | the generated record page | `slice-3/services.md` |

**Missing on main (this spec):**
- the journal listing;
- the cash flow statement;
- a VAT reconciliation across periods (the checks exist per period only; vat-returns-web lists it under "Not in this
  change");
- project profitability per project and period;
- customer and vendor balance confirmations.

**Partly met, and finished elsewhere or deliberately not here:**
- A trial balance per dimension already works for one value (R26). A column per dimension value is #404's
  (`columnsBy=CODE` on `run_report`, I15), and filters on any dimension are #404's too (I14).
- The income statement by function is a company definition (R27); no scheme is shipped (left out).
- The statutory-form balance sheet and income statement exist per fiscal year in the annual report (#89). At other
  dates the standard `BS` and `IS` apply (left out).

## Decisions

These are the spec author's decisions under Villem's delegation (5 Nov). The orchestrator logs them on #194 with
this spec's PR.

1. **A report definition where the figures are account cells, a typed read where they are not.** The issue asks for
   "each as a report definition". The cash flow is account balance changes, so it is a standard definition `CF` and
   gets explain, known at, dimension filters, comparison columns and company copies from the framework. The other four
   are not account cells, so each is a typed read with the same conventions (parameters, typed errors, totals,
   drill-down, reading only, `reporting.read`):
   - the journal listing is entries and lines;
   - the VAT reconciliation is declared boxes against tax lines;
   - project profitability is the time ledger, project invoices, WIP postings and the G/L cost under the project's
     value (decision 10);
   - the balance confirmation is open items.

   Each read's logic lives in the module that owns its facts:
   - the journal listing and the balance confirmation in Reporting;
   - the VAT reconciliation in TaxReturns, with its route next to `/vat/periods`;
   - project profitability in Projects: its projections and its read. Projects has no reference to the web host, so
     Reporting maps the route and calls the read, as it reads Payments for the aged report. Reporting gains a
     reference to Projects. It maps the route, and so declares the tool, only when the host's module catalogue
     includes the projects module (the check the home key figures make). Without that module the route is 404 and
     the tool does not exist (SR99).

   Each module owns its error codes. Reporting checks the parameters of the routes it maps (`report.*`), and TaxReturns
   checks its own (`vat.*`). A code another module owns passes through unchanged: `project.not-found` (*Errors*).
2. **The journal listing** lists every primary-ledger line with a posting date in the period:
   - Order is posting date, then entry sequence, then line index. A day book reads by date, and a back-dated entry
     belongs on its date.
   - The kernel gains the order `JournalLineOrder.Date` and the PostgreSQL index
     `journal_entry_date_id (company, posting_date, id)`, so a page costs O(page) on PostgreSQL (SR131). The same
     schema step drops `journal_entry_date (company, posting_date)`: the new index has the same leading columns, so it
     serves every query the old one served, and nothing names the old one.
   - Paging is by line, as the G/L detail does it (keyset, `limit` 1–5000, default 500). The kernel's
     `JournalLineCursor` serves unchanged; its account is not used in date order. An entry may continue on the next
     page, marked `continued`.
   - The totals always cover the whole period. They are read from the balance projection, like the trial balance's
     debit and credit columns, so they equal them.
   - There is no dimension filter, because filtered entries would not balance.
   - A line carries the dimension values that G/L detail lines carry. Until #404's I14 lands, these are its global
     dimension values. After I14, they are every value of the line's dimension set: I14 gives G/L detail lines and an
     account's journal lines the set's values, and the listing follows the same rule. Whichever of A2 and I14 lands
     second makes the listing do so. The page shows them as the G/L detail page does (DW11).
3. **Cash** is what the home key figures call money in bank and cash: the G/L accounts of bank accounts, plus accounts
   marked `cash` (home-key-figures decision 6). So the cash flow and the home page agree on what cash is, with one
   exception. A bank account may post to an income or expense account, because Banking checks only that the account
   exists, allows direct posting and is not blocked. The cash flow counts such an account in the result, and the home
   page counts it as money in bank (decision 5, SR36).
4. **The cash-flow class is master data on the G/L account.** The class is one of `WorkingCapital`, `Adjustment`,
   `Investing` or `Financing`. It is set with `account.update`, so it has a version history like every account change
   (design rule 4).
   - Empty means the default by category: working capital for assets and liabilities, financing for equity.
   - Income and expense accounts take no class: they make up the result.
   - Cash accounts are always cash.
   - Which class an account gets is the decision rule `reporting.cash-flow-class` (#549, *Replaceable rules*).
   - The next EE pack version (23, or the next free number when increment C lands) sets the classes of its chart:
     1700 Investing, 1790 Adjustment, 2000 and 2500 Financing.
   - The same pack version marks 1000 *Kassa* and 1020 *Arvelduskontod* as cash. home-key-figures decision 6 left
     this as "a pack decision"; it is taken here.
   - For existing companies these are guarded modifying pack steps (`account.update`), which wait for a person
     (auto-pack-updates). Finance's `SetupPackBuilder` gains two guarded steps beside the existing
     `account-update:{no}:no-direct-posting`:
     - `account-update:{no}:cash-flow-class` sets the pack's class. It runs only while the account exists, is not
       blocked, keeps the pack's name and category, and has no class.
     - `account-update:{no}:cash` marks the account as cash. It runs only while the account exists, is not blocked,
       keeps the pack's name and category, and is not marked.

     When its guard does not hold, a step counts as existing, so it is not in the plan and never shows as waiting
     (auto-pack-updates §2, *One planner for both paths*). A tenant's own change is left alone (SR27).
5. **Indirect method from balance changes.** The cash flow of a period is:
   - the result (income and expense accounts, sign flipped);
   - plus, per class, the balance change of the class's accounts, sign flipped.

   Every entry sums to zero, so the sections always add up to the change in cash. The definition's balance check
   `CASH_OPEN + NET - CASH_CLOSE` proves it, and a classification gap shows as an unbalanced column instead of a wrong
   figure. Both columns exclude closing entries (`closingEntries: Exclude`), as the `IS` columns do. Closing entries
   sum to zero on their own, so excluding them keeps the check, and the result is not moved into equity twice.

   Some limits of this presentation follow from it. The report shows them as they are and hides none of them:
   - **Flows are net per account and period.** A loan drawn and repaid within one period shows 0.00 under financing.
   - **Non-cash transactions show gross.** Equipment bought on credit shows as an investing outflow on the asset
     account and a working-capital inflow on the payable, though no cash moved. A statutory cash flow leaves both out.
   - **Exchange differences on cash in other currencies** go through the result, so they are part of the operating
     cash flow, not a line of their own.
   - **A bank account on an income or expense account** (decision 3) is in the result and never in cash, because
     a `cashflow:` selector never picks income or expense accounts. The cash flow still balances, but its cash differs
     from the home page's money in bank (SR36).
   - **Opening-balance entries inside the period** show as movements (*Not in this spec*).
6. **A row measure.** An account row may name its own measure (`Balance`, `OpeningBalance`, `NetChange`, `Debit` or
   `Credit`), which replaces the column's measure for that row. This lets the `CF` show cash at the start and at the
   end. A formula column still computes its cell from the row's other cells: the measure changes amount cells only.
7. **`CF` is reserved** like `TB`, `BS` and `IS`. A company definition saved as `CF` before this change keeps its
   record and history, but `run_report CF` runs the standard one and the catalogue lists only the standard one
   (standard codes resolve first, `ReportService`). The demo data and seeds have none.
8. **The management cash flow is built in release 1, the statutory one in release 2 (Q2).** On 14 Dec 2026
   Villem decided annual-report Q3 as recommended: "release 1: primary statements; numeric notes and cash flow in
   release 2". The design doc now says, under *XBRL annual report*: "Numeric notes and the cash flow statement come in
   release 2". This spec builds a management cash flow (`CF`) and nothing of the annual report. The decision lead read
   Villem's decision as being about the annual report file only, because the design doc's report table and #95 list the
   indirect cash flow in the release-1 report set. So C–E are built in release 1, and the XBRL cash flow stays in
   release 2. Villem is asked to check this reading: annual-report.md ties its deferred cash flow to "a cash-flow
   class per account", which is increment C here, so he may have meant all cash flow work. If he did, C–E move to
   release 2, and nothing else in this spec depends on them.
9. **The VAT reconciliation reuses the period checks.** For a range of periods of one return, it shows each period's
   checks, so each equals the period page (`get_tax_period`, vat-returns-web §4):
   - declared, booked and ledger;
   - the counting filing's declared side ("filed").

   These come from the tax-returns module's own code, the parts `TaxReturnReader.PeriodAsync` uses for one period:
   - `TaxReturnPreviews.Read` per period: the definition, the declared and booked sides, the status and the next step;
   - the ledger read of `TaxReturnReader` (`ReadLedgerAsync`):
     - settlement entries are recognised by document number and text from the settlements of every tax period state;
     - a line counts in a period when its tax date, or else its posting date, is in the period;
   - `TaxReturnReader`'s `Checks`: the box difference within the allowance, and the ledger equal to booked;
   - `TaxReturnPreviews.Warnings`, of which only `vat.reconciliation-unavailable` applies (*Read*, section 5).

   The range read makes one journal scan for all periods, where `get_tax_period` makes one per period. That scan uses
   the same cap (100,000 lines, a module option). `get_tax_period` counts a line in period P only when the line is
   posted on or after P's start less one year: its scan starts there (`TaxReturnReader.cs`, `ReadLedgerAsync`). The
   range scan starts at the first period's start less one year, and each period keeps its own lower bound. So each
   period's ledger side equals `get_tax_period`'s.

   It adds totals and, per check, the movement of the check's accounts over the range by posting date:
   - opening balance;
   - lines that are not settlement entries;
   - settlement entries;
   - closing balance;
   - the difference to the ledger side, which counts by tax date.

   The checks themselves are the localization's statutory data (`TaxReconciliationRule`), so this spec adds no rule
   kind. KMD logic stays in Localization.EE.
10. **Project profitability is earned revenue against cost, per project and month.** The design doc builds it from
    "Journal with the project dimension, time ledger, WIP".
    - Revenue is invoiced net (project invoices minus credit memos, by posting date) plus the WIP change (the project's
      WIP postings, by posting date).
    - Time-ledger cost is the cost of approved time and expense entries, by entry date: the time ledger's own, rounded
      per entry. Project entries post nothing to the G/L; only invoices and WIP postings do.
    - **G/L cost** is the cost posted in the G/L under the project's *identifying value*:
      - the identifying value is the first of the project's own dimension values, in the project's order, that report
        filters accept and that no other project of the company carries;
      - the G/L cost is the net change over the range of the `Expense` accounts' lines that carry the identifying
        value, closing entries excluded: the `IS` row `EXPENSES` (`PERIOD`) with `dimension` set to that value;
      - a project without an identifying value has no G/L cost (null).
    - **Cost** (Q3): time-ledger cost plus the G/L cost when the project has an identifying value. A
      project without one shows time-ledger cost only, and its flag `glCostIncluded` is false. The `glCost` column is
      shown in every case, beside `expenseCost`, so a cost that is both a purchase line and an expense entry is
      visible.
    - Months are whole calendar months, read from the projection rows
      `projects.profit-month/{company}:{yyyy-MM}:{bucket}` (ADR 0045). Like the period close's project rows
      (`ProjectCloseRows`), each month has 16 rows. A project's bucket is the unsigned 64-bit FNV-1a hash of its
      code's UTF-16 code units (offset basis 14695981039346656037, prime 1099511628211) modulo 16, written `00` to
      `15` (`ProjectCloseFolds.Bucket`). So month-end commands of many projects do not all write one row. The rows
      are written in the commit and rebuilt by replay, so a period costs O(16 × months + page).
    - The report shows the time ledger as it is now: an entry reversed later leaves its month.

    The journal is used three times:
    - for the G/L cost, read through the balance projection with the framework's dimension filter (decision 13);
    - to tie the WIP: the WIP accounts' net change against the projects' WIP postings over the range, and their
      balance at `to` against the projects' posted WIP at `to`. Any difference is shown. The design doc requires that
      "the project WIP total must equal the WIP accounts" (services decision 3);
    - for the drill-down: each project row carries the dimension values that report filters accept, and the page
      links to the `IS` filtered by them.
11. **A balance confirmation is the aged report's open-item logic for one party.** For a customer or vendor at a date,
    it lists the items open at that date, with totals per currency and in the base currency. Its total is the aged
    report's party total by construction (SR124). It reads only the party's partitions of the open-item list
    (`{company}|status:{s}|party:{id}`), so its cost follows the party's items, not the company's (SR135). Release 1
    has the read and a printable page; the document type comes later (Q1).
12. **Time axes.**
    - The journal listing and the `CF` take `knownAt`, with the framework's rules (R40–R48): the commit instant, at
      least 5 s old, and the first page fixes the instant.
    - **Known at filters journal lines only.** Master data is read as it is now: the chart (account names, categories,
      classes and cash marks), bank accounts and rule bindings. A class set after T therefore moves an account's
      figures from one class row to another in a `CF` known at T, while the total and the check stay the same. Master
      data as of T would need event-history reads, as below.
    - The VAT reconciliation, project profitability and balance confirmation read module state as it is now, like the
      aged report. A known-at for them needs event-history reads and is left out.
    - The balance confirmation's as-of is a business date, as the aged report's is.
13. **Dimension filters.** The `CF` takes the framework's dimension filters (`dimension=CODE:VALUE`) like every
    statement, through the shared report path. It therefore follows the framework: global dimensions until #404's
    I14, any dimension after it. Project profitability's G/L cost uses the same path. No new read maps dimension
    slots itself, and no scenario here expects `report.dimension-not-global`, which #404 retires. A filtered cash
    flow need not balance, as a filtered trial balance need not (R26), and the check shows it (SR46). The other reads
    take no dimension filter:
    - the journal listing, because of decision 2;
    - VAT, which is company-wide;
    - projects, which are their own dimension;
    - confirmations, which are per party.

    Columns per dimension value (`columnsBy=CODE`) are #404's (I15). They apply to the `CF` as to every definition
    run.
14. **Comparison periods.** The `CF` has `PERIOD` and `PRIOR` (the same dates a year earlier), as the `BS` has.
    Company copies can add `YearToDate` columns or formula variances. The typed reads compare by running another
    range. Project rows also carry the project's whole budget (cost and value) as the reference.
15. **Permissions.**
    - Every new read is on operation `reporting.read`, the same as the existing reports and the VAT period routes.
    - Setting a class is `account.update` under the scope that already holds it.
    - No new scope.
16. **The catalogue.** Entries are listed in this order:
    1. `TB`, `BS`, `IS`, `CF`;
    2. G/L detail, journal listing;
    3. aged receivables, aged payables;
    4. balance confirmation;
    5. VAT reconciliation, only when the tax-returns module is installed;
    6. project profitability, only when the projects module is installed;
    7. then the saved definitions by code.

    Installed means what the home key figures check. Each entry lands with its page.
17. **Print and the page's CSV, no other export.** The new pages get *Print* and *Download CSV*, as the existing
    report pages have them (RN50, RN51, SR117). Other formats (Excel, PDF) and scheduled delivery of these reads are
    #96's.

## Model

### Commands

| Command | Change | Actor, scope | Writes |
| --- | --- | --- | --- |
| `account.create` (C) | new optional `cashFlowClass` (`WorkingCapital`, `Adjustment`, `Investing`, `Financing`; null = by category), the record's last member, after `cash` | as today | `account.created` with `CashFlowClass` |
| `account.update` (C) | new `cashFlowClass` (`Optional<CashFlowClass?>`), the record's last member, after `cash`: left out keeps it, given null clears it, given a value sets it | as today | `account.updated` with `CashFlowClass` |
| `reporting.define-report` (D) | rows gain an optional `measure`; selectors of `Accounts` rows gain `cashflow:<Class>` | as today (`reporting.admin`) | as today |

Validation (C): after the command, an `Income` or `Expense` account with a class is refused with
`account.cash-flow-class-not-balance-sheet` (args `account`, `category`). The field is:
- `cashFlowClass` when the command sets the class;
- `category` when the command changes the category and the stored class remains.

A class value that is not one of the four is refused with `account.cash-flow-class-invalid` (field `cashFlowClass`),
as an undefined category is. A class on a cash account is kept and not used (the hint says so). A bank account's G/L
account is not known to Finance, so refusing it there could not be complete.

Labels (en / et):
- field: "Cash flow" / *Rahavoog*;
- `WorkingCapital`: "Working capital" / *Käibekapital*;
- `Adjustment`: "Non-cash adjustment" / *Mitterahaline korrigeerimine*;
- `Investing`: "Investing activities" / *Investeerimistegevus*;
- `Financing`: "Financing activities" / *Finantseerimistegevus*.

Hint:
- en: "Where changes in this balance sheet account go in the cash flow statement. Empty: working capital for assets and
  liabilities, financing for equity. A cash account (marked, or a bank account's G/L account) always counts as cash."
- et: *"Kuhu selle bilansikonto muutus rahavoogude aruandes läheb. Tühi: varad ja kohustised käibekapitali, omakapital
  finantseerimistegevusse. Rahakonto (märgitud või pangakonto pearaamatukonto) on alati raha."*

Validation (D):
- A `measure` on a row that is not `Accounts`, or a measure `Formula`, is refused with
  `report-definition.row-measure-invalid` (field `rows[i].measure`).
- A `cashflow:` selector whose class is not `Cash`, `WorkingCapital`, `Adjustment`, `Investing` or `Financing` is
  refused with `report-definition.selector-invalid` (field `rows[i].accounts`). The prefix and the class match
  case-insensitively, as `category:` and its value do (`AccountSelector`): `CASHFLOW:investing` is
  `cashflow:Investing`.
- **`cashflow:` is allowed only in the `Accounts` rows of a report definition whose coverage is `None`**, wherever such
  a definition is checked: `reporting.define-report`, `preview_report` and a run. `AccountSelector.Parse` learns
  where the selector stands. Everywhere else a `cashflow:` selector does not parse, and the caller refuses it with
  `report-definition.selector-invalid`:
  - in a definition whose coverage is `BalanceSheet` or `IncomeStatement` (field `rows[i].accounts`). The coverage
    check reads the chart as `ReportingChartState` holds it, with numbers and categories only, so it cannot resolve
    a class;
  - in the G/L detail's `accounts` (field `accounts`), whose chart (`ChartAccount`) has no class either;
  - in an annual-report definition's default mapping (field `defaultMapping[i].selector`).
    `AnnualReportDefinitionCheck.Check` refuses a default-mapping selector that does not parse there, so the
    definition gives no report, as a formula error does. On main, `AnnualReportDefinition.DefaultLine` skips such a
    selector without a word.
- In a run, each account's flow (cash or a class) is resolved once from the current chart, the bank accounts' G/L
  accounts and the rule (section 3). `ChartAccount` gains the resolved flow for definition runs only.
- `CF` joins the reserved codes (`report-definition.code-reserved`).

### Reads (REST, MCP, UI from one contract)

All are on operation `reporting.read`. Each is declared as an `EndpointContract` with `AgentReadable`, mapped with
`MapContract`, and so is in the OpenAPI, is an MCP read tool and has generated web types (mcp-parity, #578;
generated-module-routes, #376). Refusals are those of the existing report routes: 400 typed errors, 401, 403
`auth.missing-scope`, 404 company, 500 `read.too-many-rows`, 503. The VAT reconciliation also answers 404 for an
unknown return, as the VAT period routes do (`TaxPeriodRoutes`), and 503 when the server already reads as many as it
can at once (SRE11). Without the projects module, the project profitability route is not mapped (decision 1).

| Route | MCP tool | Module | Answers |
| --- | --- | --- | --- |
| `GET /reports/journal?from&to&knownAt&limit&after` | `get_journal_listing` | Reporting | `JournalListingPage` |
| `GET /reports/run/CF?from&to&knownAt&dimension` | `run_report` (exists) | Reporting | `ReportResult` |
| `GET /vat/reconciliation/{returnCode}?from&to` | `get_vat_reconciliation` | TaxReturns | `VatReconciliationReport` |
| `GET /reports/project-profitability?from&to&project&limit&after` | `get_project_profitability` | Projects (read), Reporting (route) | `ProjectProfitabilityPage` |
| `GET /reports/balance-confirmation/{partyKind}/{partyId}?asOf` | `get_balance_confirmation` | Reporting | `BalanceConfirmation` |

The member names are binding; the implementer may add documentation, not members:

```csharp
// Reporting (A2)
public sealed record JournalListingLine(int Index, string Account, string? AccountName, decimal Debit, decimal Credit,
    string? Description, PartyRef? Party, IReadOnlyList<DimensionValueRef> Dimensions, DateOnly? TaxDate);
public sealed record JournalListingEntry(long Sequence, DateOnly PostingDate, string? DocumentNo, string? Description,
    DateTimeOffset CommittedAt, bool Closing, bool Continued, IReadOnlyList<JournalListingLine> Lines);
public sealed record JournalListingPage(DateOnly From, DateOnly To, DateTimeOffset KnownAt, decimal Debit, decimal Credit,
    IReadOnlyList<JournalListingEntry> Entries, string? Next, long JournalPosition);

// Finance (C)
public enum CashFlowClass { WorkingCapital, Adjustment, Investing, Financing }
// account.created, account.updated and AccountState gain: public CashFlowClass? CashFlowClass { get; init; }

// Reporting (D)
public sealed record CashFlowClassRequest(CompanyId Company, string Account, string Name, AccountCategory Category,
    CashFlowClass? AccountClass) : IRuleRequest;
public sealed record CashFlowClassResult(CashFlowClass? Class, string Source);
// The built-in rule's Source is "account" or "default", and it always answers a class. Class is nullable so that a
// provider's answer without one reaches the check, which refuses it (SR34).
// contract names: reporting.cash-flow-class-request and reporting.cash-flow-class-result (rule-bindings decision 17)
// ReportRowDefinition gains: ReportColumnType? Measure = null

// TaxReturns (F)
public sealed record VatReconciliationCheckRow(string Code, IReadOnlyDictionary<string, string> Labels, decimal Declared,
    decimal? Filed, decimal Booked, decimal? Ledger, decimal BoxDifference, decimal? LedgerDifference, decimal Allowance,
    bool Reconciles);
public sealed record VatReconciliationPeriod(DateOnly Start, DateOnly End, TaxPeriodStatus Status, TaxReturnNextStep Next,
    IReadOnlyList<VatReconciliationCheckRow> Checks);
public sealed record VatReconciliationTotal(string Code, decimal Declared, decimal Filed, decimal Booked, decimal? Ledger);
public sealed record VatReconciliationAccounts(string Code, IReadOnlyList<string> Accounts, decimal Sign, decimal Opening,
    decimal? Movement, decimal? Settlements, decimal Closing, decimal? Ledger, decimal? TaxDateDifference);
public sealed record VatReconciliationReport(string ReturnCode, IReadOnlyDictionary<string, string> ReturnLabels,
    DateOnly From, DateOnly To, IReadOnlyList<VatReconciliationPeriod> Periods, IReadOnlyList<VatReconciliationTotal> Totals,
    IReadOnlyList<VatReconciliationAccounts> Accounts, bool Reconciles, IReadOnlyList<TypedError> Warnings);

// Projects (H1): projection rows, one per bucket
public sealed record ProjectProfitInMonth(string ProjectCode, decimal Hours, decimal TimeCost, decimal ExpenseCost,
    decimal Invoiced, decimal Credited, decimal WipChange);
public sealed record ProjectProfitMonthRow(string Month, IReadOnlyList<ProjectProfitInMonth> Projects);
public sealed record ProjectWipMonth(string Month, decimal WipChange);
public sealed record ProjectWipMonthsRow(IReadOnlyList<ProjectWipMonth> Months);
public sealed record ProjectDimensionValues(string ProjectCode, IReadOnlyList<DimensionValueRef> Values);
public sealed record ProjectDimensionValuesRow(IReadOnlyList<ProjectDimensionValues> Projects);

// Projects (H2): the read
public sealed record ProjectProfitabilityRow(string ProjectCode, string Name, Guid CustomerId, string? CustomerName,
    decimal Hours, decimal TimeCost, decimal ExpenseCost, decimal? GlCost, bool GlCostIncluded, decimal Cost,
    decimal Invoiced, decimal WipChange, decimal Revenue, decimal Margin, decimal? MarginPercent, decimal BudgetCost,
    decimal BudgetValue, IReadOnlyList<string> GlFilter, string? GlValue);
public sealed record ProjectProfitabilityTotals(decimal Hours, decimal TimeCost, decimal ExpenseCost, decimal GlCost,
    decimal Cost, decimal Invoiced, decimal WipChange, decimal Revenue, decimal Margin, decimal? MarginPercent);
public sealed record ProjectWipTie(IReadOnlyList<string> Accounts, decimal LedgerChange, decimal ProjectsChange,
    decimal Difference, decimal LedgerBalance, decimal ProjectsBalance, decimal BalanceDifference);
public sealed record ProjectProfitabilityPage(DateOnly From, DateOnly To, IReadOnlyList<ProjectProfitabilityRow> Projects,
    ProjectProfitabilityTotals Totals, ProjectWipTie? Wip, string? Next);

// Reporting (J1)
public sealed record BalanceConfirmationItem(string DocumentNo, string Kind, string Account, DateOnly DocumentDate,
    DateOnly DueDate, string Currency, decimal Amount, decimal Remaining, decimal RemainingAccounting);
public sealed record BalanceConfirmationTotal(string Currency, decimal Remaining, decimal RemainingAccounting);
public sealed record BalanceConfirmation(DateOnly AsOf, PartyRef Party, string? Name, AgedKind Side, string Currency,
    IReadOnlyList<BalanceConfirmationItem> Items, IReadOnlyList<BalanceConfirmationTotal> Totals, decimal Total);
```

Trust and personal-data attributes:
- Line texts, names and party references carry the attributes the G/L detail and the aged report already carry
  (agent-redaction, #576).
- A party name in a confirmation is the aged report's (*Read*, section 7).
- A customer name in project profitability is the project record view's.

### Errors

Each module owns its codes (decision 1). Rules of existing codes are unchanged.

| Code | Owner | Field | Rule | HTTP | When |
| --- | --- | --- | --- | --- | --- |
| `report.period-invalid` (exists) | Reporting | `from` / `to` / `asOf` | `period` | 400 | `from` after `to`; a date before 1900-01-01 |
| `report.page-invalid` (exists) | Reporting | `limit` / `after` | `page-size` / `page-cursor` | 400 | the limit is out of range; the cursor is malformed or from a read with other parameters |
| `report.known-at-too-recent` (exists) | Reporting | `knownAt` | `known-at-settled` | 400 | less than 5 s old |
| `report.period-not-whole-months` (new) | Reporting | `from` / `to` | `whole-months` | 400 | project profitability: `from` is not a first day of a month, or `to` is not a last day |
| `report.period-too-long` (new) | Reporting | `to` | `period-at-most-24-months` | 400 | project profitability over more than 24 months; args `max` (24) |
| `report.party-invalid` (new) | Reporting | `partyKind` / `partyId` | `party-customer-or-vendor` / `party-id-guid` | 400 | the kind is not `customer` or `vendor`; the id does not parse as a GUID (customer and vendor party ids are GUIDs in the `D` form, `SalesStreams.Party`, `PurchaseStreams.Party`) |
| `report-definition.row-measure-invalid` (new) | Reporting | `rows[i].measure` | `measure-on-account-row` | 400 | a measure on a row that is not `Accounts`, or `Formula` |
| `report-definition.selector-invalid` (exists) | Reporting | `rows[i].accounts` / `accounts` / `defaultMapping[i].selector` | `account-selector` | 400 | an unknown `cashflow:` class; `cashflow:` where it is not allowed (*Validation (D)*) |
| `report-definition.code-reserved` (exists) | Reporting | `code` | `reserved-code` | 400 | `CF` |
| `account.cash-flow-class-not-balance-sheet` (new) | Finance | `cashFlowClass` / `category` | `cash-flow-class-on-balance-sheet` | 400 (refused command) | a class on an income or expense account |
| `account.cash-flow-class-invalid` (new) | Finance | `cashFlowClass` | `cash-flow-class-defined` | 400 (refused command) | a class that is not one of the four (as `account.category-invalid`) |
| `kernel.rule-result-invalid` (exists) | Kernel | — | as today | 400 | a bound provider of `reporting.cash-flow-class` answers no class or an unknown one; the run gives no rows |
| `vat.return-unknown` (exists) | TaxReturns | `returnCode` | `return-offered` | **404** | the return is not offered to the company, as on the VAT period routes |
| `vat.reconciliation-range-invalid` (new) | TaxReturns | `from` / `to` | `reconciliation-range` | 400 | `from` after `to`; a date before 1900-01-01 |
| `vat.reconciliation-range-too-long` (new) | TaxReturns | `to` | `reconciliation-at-most-24-periods` | 400 | more than 24 periods; args `max` (24) |
| `vat.reconciliation-unavailable` (exists, a warning) | TaxReturns | `reconciliation` | `ledger-readable` | 200, in `warnings` | the ledger scan exceeds its cap; the ledger figures are null |
| `vat.reconciliation-no-period` (new, a warning; SRE9) | TaxReturns | `periods` | `range-has-period` | 200, in `warnings` | no period of the return starts in the range |
| `vat.reconciliation-no-checks` (new, a warning; SRE9) | TaxReturns | `reconciliation` | `return-has-checks` | 200, in `warnings` | the return has no settlement setup, or one without checks |
| `vat.amendment-pending` (exists, a warning; SRE9) | TaxReturns | `periods[i]` | `tax-return-amended` | 200, in `warnings` | a filed period has late documents; args `returnCode`, `periodStart`, `count` (the late documents); suggests `vat.amend-return` |
| `vat.reconciliation-filed-differs` (new, a warning; SRE9) | TaxReturns | `periods[i]` | `filed-equals-declared` | 200, in `warnings` | a filed period without a late document would be filed otherwise now; args `returnCode`, `periodStart`; suggests `vat.amend-return` |
| `vat.reconciliation-busy` (new; SRE11) | TaxReturns | — | `reconciliation-slots` | 503, `Retry-After: 10` | no place for one more range reconciliation became free in time |
| `project.not-found` (exists) | Projects | `project` | `project-exists` | 400 | the `project` filter names no project of the company. The answer is the company's report, so an unknown filter value is 400, not 404 |

Each error has `en` and `et` texts and a suggestion where one exists (for example `account.update` with
`cashFlowClass` null). A refused read answers its status with the errors: a `ReportException`, or the owning
module's equivalent (`TaxReturnReadException`).

## Givens

**Framework books (R-data):** reporting.md §1 givens:
- company Demo, EUR, fiscal year 2026, the framework chart;
- `DEPT` is global dimension 1 (`SALES`, `ADMIN`);
- E1–E5, committed 1 May 2026 09:01–09:05 UTC.

Added where a scenario says so:

| Entry | Date | Document | Lines | Committed |
| --- | --- | --- | --- | --- |
| E0 | 30 Jun 2025 | `OTH-1` | 1000 +100.00, 3100 −100.00 | before E1 (fiscal year 2025) |
| E9 | 1 Mar 2026 | `ADJ-1` | 4000 +50.00 (DEPT ADMIN), 2100 −50.00 | after E5 |
| E10 | 10 Mar 2026 | `ADJ-2` | 1000 +20.00, 3100 −20.00 | after E9 |
| E11 | 25 Mar 2026 | `ADJ-3` | 4000 +30.00 (DEPT ADMIN), 2100 −30.00 | in SR6, after its first page is read |

**Cash flow books (CF-data):** R-data, plus:
- accounts 1700 Equipment (Asset, class `Investing`), 1790 Accumulated depreciation (Asset, `Adjustment`), 2500
  Long-term loan (Liability, `Financing`) and 4300 Depreciation (Expense);
- 1000 Bank marked `cash`;
- every other account without a class.

Entries E1–E5, then:

| Entry | Date | Document | Lines | Committed |
| --- | --- | --- | --- | --- |
| E6 | 2 May 2026 | `LOAN-1` | 1000 +3000.00, 2500 −3000.00 | 1 Jun 2026 09:06 UTC |
| E7 | 10 May 2026 | `FA-1` | 1700 +2400.00, 1000 −2400.00 | 1 Jun 2026 09:07 UTC |
| E8 | 31 May 2026 | `DEP-1` | 4300 +100.00, 1790 −100.00 | 1 Jun 2026 09:08 UTC |

**Closed 2025 (Y-data):** CF-data with fiscal year 2025, E0, and account 2990 Year-end result (Equity) as the result
account. 2025 is closed by the year-end close (year-end-close.md), which posts its closing entry on 31 Dec 2025:
3100 +100.00, 2990 −100.00, closing.

**VAT books (VAT-data):** company Näidis OÜ, EUR, the Estonian pack (test data only; the reads are country-neutral):
- fiscal years 2026 and 2027;
- monthly VAT return `KMD` from November 2026, standard rate 24 %;
- customers Acme OÜ and Beta AS, vendor Tarnija AS;
- today is 15 Jan 2027.

| Document | Date | What | Lines |
| --- | --- | --- | --- |
| SI-11 | 10 Nov 2026 | sales invoice, Acme OÜ, 1000.00 + VAT 240.00 | 1200 +1240.00, 3000 −1000.00, 2410 −240.00 (tax line, tax date 10 Nov) |
| PI-11 | 12 Nov 2026 | purchase invoice, Tarnija AS, 500.00 + VAT 120.00 | 4000 +500.00, 1310 +120.00, 2100 −620.00 (tax line, tax date 12 Nov) |
| GJ-1 | 30 Nov 2026 | general journal, no tax line | 4100 +10.00, 2410 −10.00 |
| KMD-2026-11-1 | 30 Nov 2026 | November filed through the manual channel on 10 Dec 2026; its settlement entry (`KMD 2026-11`) | 2410 +240.00, 1310 −120.00, 1350 −120.00 |
| SI-12 | 5 Dec 2026 | sales invoice, Beta AS, 2000.00 + VAT 480.00 | 1200 +2480.00, 3000 −2000.00, 2410 −480.00 (tax date 5 Dec) |

**Project books (PP-data):** Näidis OÜ as above, projects installed:
- project posting setup: WIP account 1250 Unbilled work (Asset), WIP revenue account 3050 Revenue from unbilled
  work (Income), both created for the test;
- resource R1 at unit cost 30.00 and unit price 60.00.

Projects (time and expense):
- WEB "Web shop": customer Acme OÜ, task DEV billable, budget cost 1000.00 and value 2000.00, no dimensions;
- INT "Internal tools": customer Beta AS, task ADM not billable, no budget.

| Fact | What | Figures |
| --- | --- | --- |
| T1 | WEB DEV, R1, 10 Nov 2026, 8 h, approved | cost 240.00, value 480.00 |
| X1 | WEB DEV expense, 15 Nov 2026, approved, billable | cost 50.00, value 50.00 |
| T2 | WEB DEV, R1, 20 Nov 2026, 4 h, approved | cost 120.00, value 240.00 |
| T3 | WEB DEV, R1, 25 Nov 2026, 2 h, submitted, never approved | cost 60.00, value 120.00 |
| INV-P1 | `project.invoice-time-and-expenses` WEB up to 15 Nov, posting date 30 Nov | bills T1 and X1: net 530.00 |
| WIP-1 | `project.post-wip` WEB as of 30 Nov | WIP 240.00 (T2), change +240.00: 1250 +240.00 (party `project:WEB`), 3050 −240.00 |
| T4 | WEB DEV, R1, 5 Dec 2026, 6 h, approved | cost 180.00, value 360.00 |
| T5 | INT ADM, R1, 1 Dec 2026, 3 h, approved, not billable | cost 90.00 |
| INV-P2 | WEB up to 30 Nov, posting date 15 Dec | bills T2: net 240.00 |
| WIP-2 | WEB as of 31 Dec | WIP 360.00 (T4; T3 is not approved), change +120.00 |
| GJ-7 | general journal, 31 Dec 2026, no party | 1250 +10.00, 3050 −10.00 |

**Aged books (AG-data):** reporting.md §6 givens (Acme OÜ, Beta AS, Tarnija AS; SI-1, SI-2, SI-3, PR-1, PI-1, PM-1).
R75's SI-4 (USD) and R78's PR-2 are added where a scenario says so.

## 1. Journal listing (increments A1, A2 and B)

**Kernel** (increment A1). `FindJournalLinesAsync` (both kernels) takes the new order `JournalLineOrder.Date`: posting
date, then entry sequence, then line index. Each page continues after the cursor's posting date, sequence and index;
the cursor's account is not used in this order. The existing orders do not change.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR15 | R-data, then E9 and E10; the in-memory kernel and PostgreSQL | `FindJournalLinesAsync`, order `Date`, accounts null, 1 Mar – 30 Apr 2026, limit 3, each page after the last row's `JournalLineCursor.After` | Page 1: E9 lines 0–1, E2 line 0. Page 2: E2 lines 1–2, E10 line 0. Page 3: E10 line 1, E3 lines 0–1. Page 4: E4 lines 0–1, E5 line 0. Page 5: E5 line 1, a short page. Both kernels return the same rows |

**Read** (increment A2).
- **Parameters:** `from`, `to` (both required), `knownAt`, `limit` (1–5000, default 500), `after`.
- **Lines:** every primary-ledger line of the company with a posting date in [`from`, `to`], grouped by entry, ordered
  by posting date, then entry sequence, then line index.
- **Entry:** sequence, posting date, document number, the entry's text, commit instant, closing mark, and `continued`
  (its line 0 was on an earlier page).
- **Line:** index, account and the chart's name for it, debit or credit (the other is 0), the line's own text (null
  when it has none), party, dimension values (dimension code and value; decision 2), tax date.
- **Totals:** `debit` and `credit` of the whole period known at the read instant, from the balance projection
  (balance-projection.md), on every page.
- **Read instant:** without `knownAt`, the first page fixes the read instant. The cursor carries it, as the G/L
  detail's does (R60–R65). `journalPosition` is the run's journal position.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR1 | R-data | Journal listing 1 Mar – 30 Apr 2026 | Four entries, each with `closing` and `continued` false. **E2** (10 Mar, `INV-1`, committed 09:02): line 0 1200 Receivables debit 1240.00, party customer C; line 1 3000 Revenue credit 1000.00, DEPT SALES; line 2 2410 VAT payable credit 240.00. **E3** (20 Mar, `BILL-1`): 4000 Purchases debit 300.00, DEPT ADMIN; 2100 Payables credit 300.00. **E4** (2 Apr, `PAY-1`): 1000 Bank debit 1240.00; 1200 credit 1240.00, party C. **E5** (15 Apr, `SAL-1`): 4100 Salaries debit 800.00, DEPT ADMIN; 1000 credit 800.00. `debit` 3580.00, `credit` 3580.00, `next` null; `journalPosition` is E5's sequence. E1 (5 Jan) is not listed |
| SR2 | R-data | `TB` 1 Mar – 30 Apr 2026 | `ACCOUNTS` debit 3580.00, credit 3580.00: SR1's totals |
| SR3 | R-data, then E9 and E10 | Journal listing 1 Mar – 30 Apr | E9 (1 Mar) first, then E2 and E10 (both 10 Mar; E2 has the lower sequence), E3, E4, E5. `debit` and `credit` 3650.00 |
| SR4 | R-data | `limit` 4, then each `next` | Page 1: E2 lines 0–2 and E3 line 0. Page 2: E3 line 1 (`continued` true), E4 lines 0–1, E5 line 0. Page 3: E5 line 1 (`continued` true), `next` null. Every page has `debit` and `credit` 3580.00 and the same `knownAt` and `journalPosition`. The pages together are SR1's lines |
| SR5 | R-data | Known at 1 May 2026 09:03:30 UTC | E2 and E3 only; `debit` and `credit` 1540.00 (March, R20) |
| SR6 | R-data; SR4's page 1 read | E11 (25 Mar) committed, a date after page 1's cursor (E3 line 0, 20 Mar); then page 2 with page 1's `next` | As SR4's page 2: E11 is not listed and the totals are 3580.00, because the cursor keeps the first page's instant. A new read with `limit` 4 lists E11 between E3 and E4, on its second page, with totals 3610.00 on every page |
| SR7 | Y-data | Journal listing 1–31 Dec 2025 | The closing entry, `closing` true: 3100 debit 100.00, 2990 credit 100.00. Totals 100.00 equal `TB` December 2025 `ACCOUNTS` debit and credit |
| SR8 | R-data | `from` 1 May with `to` 30 Apr; `from` 31 Dec 1899; `limit` 0 or 5001; an `after` that is malformed or from a listing with another `from` or `to`; `knownAt` 2 s ago | `report.period-invalid` (`from`), twice; `report.page-invalid` (`limit`); `report.page-invalid` (`after`); `report.known-at-too-recent` (`knownAt`). Each is HTTP 400 |
| SR9 | Host; an accountant with `reporting.read`; a clerk without it; another company with entries | `GET /reports/journal?from=2026-03-01&to=2026-04-30&limit=4`, and the tool `get_journal_listing` with the same arguments | 200, deep equal to the tool's result (SR4's page 1). The clerk gets 403 `auth.missing-scope`. The other company's entries are never listed |

**Page** (increment B). `/reports/journal` follows the conventions of the report pages (reports-and-navigation-ui):
- it runs on *Run* or Enter;
- the address holds the parameters;
- it computes no amount (ADR 0004 §4);
- amounts are padded to 2 decimals, et `1 240,00`.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR10 | Any company | `/reports` | "Journal listing" / *Päevaraamat* (`journal-listing`, `period`) right after "G/L detail"; it opens `/reports/journal` |
| SR11 | R-data | From 1 Mar, to 30 Apr, *Run* | The address becomes `/reports/journal?from=2026-03-01&to=2026-04-30`. One block per entry: a heading (date `2026-03-10`, document, text, commit time, a *Closing* / *Sulgemiskanne* badge when closing), then its lines. A line shows the account number linking to the account record, the account name, the line text, a party link, dimension values, debit and credit. The footer shows *Debit* / *Deebet* 3,580.00 and *Credit* / *Kreedit* 3,580.00 (et `3 580,00`), as the server sent them |
| SR12 | R-data, page size 4 | *Show more* / *Näita rohkem* | The next page is appended. A continued entry repeats its heading, marked *(continued)* / *(jätkub)*. The button is gone when `next` is null |
| SR13 | SR11 | Click an amount | The line's explain panel opens (`{kind: 'line', sequence, line}`), as on the G/L detail |
| SR14 | — | An empty period; a refused read | "No entries in this period" / *Perioodis ei ole kandeid*; a refusal is shown at its field, as on the other report pages |

## 2. Cash-flow class on accounts (increment C)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR20 | Framework chart | `account.create` 1700 "Equipment", Asset, `cashFlowClass` `Investing` | `account.created` (1700, Equipment, Asset, direct posting) with `CashFlowClass` `Investing`; the state is version 1 with `Investing` |
| SR21 | SR20 | `account.update` 1700 with `cashFlowClass` given as null; then with `cashFlowClass` left out and nothing else; then with `Financing` | Version 2 with no class; accepted with no event; version 3 with `Financing` |
| SR22 | Framework chart | `account.create` 3200 "Interest income", Income, `cashFlowClass` `Financing`; `account.update` 3000 with `Investing`; `account.update` 2100 with the class value 9 | The first two are refused `account.cash-flow-class-not-balance-sheet` (`cashFlowClass`, args 3200 / 3000, `Income`); the third `account.cash-flow-class-invalid` (`cashFlowClass`) |
| SR23 | SR20 | `account.update` 1700 `category` Expense; then the same with `cashFlowClass` null | Refused `account.cash-flow-class-not-balance-sheet` (`category`); then accepted: Expense, no class |
| SR24 | An `account.created` stored before the member existed | Replay | The state's `CashFlowClass` is null |
| SR25 | SR20 | The account record and list; the create and change forms | Column and field "Cash flow" / *Rahavoog* with the class's label, empty when none. The forms offer the field with the hint (*Model*), generated from the contract with no hand-written form |
| SR26 | A new company with the EE pack (test data only) | Pack applied | 1700 `Investing`, 1790 `Adjustment`, 2000 and 2500 `Financing`; 1000 and 1020 marked `cash`; no other account has a class |
| SR27 | A company on EE pack version 22; its own 2500 set to `WorkingCapital`; its 1020 renamed "Pank" | The pack update to version 23 | The plan holds `account-update:1700:cash-flow-class`, `account-update:1790:cash-flow-class`, `account-update:2000:cash-flow-class` and `account-update:1000:cash`, each Held: modifying steps wait for a person (auto-pack-updates). `account-update:2500:cash-flow-class` is not in the plan, because 2500 has a class, and `account-update:1020:cash` is not, because 1020 no longer has the pack's name. Once a person applies the update: 1700 `Investing`, 1790 `Adjustment`, 2000 `Financing`, 2500 still `WorkingCapital`, 1000 marked cash, 1020 not marked |

## 3. The `cashflow:` selector and the row measure (increment D)

Resolution happens once per run, over the company's chart:
- `cashflow:Cash` picks the cash accounts (decision 3).
- Income and expense accounts are never picked by a `cashflow:` selector.
- Every other account is picked by the class that `reporting.cash-flow-class` answers. The slot is asked once per
  non-cash balance sheet account of the chart, in one rule session per run.

`cashflow:` selectors combine with others in a comma list (union), as `category:` selectors do. The prefix and the class
match case-insensitively. A `cashflow:` selector stands only in the `Accounts` rows of a definition whose coverage is
`None` (*Validation (D)*).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR30 | CF-data | Definition `X`: rows `C` `cashflow:Cash`, `W` `cashflow:WorkingCapital`, `A` `cashflow:Adjustment`, `I` `cashflow:Investing`, `F` `cashflow:Financing`, all expanded, no flip; column `B` Balance; run to 31 May 2026 | `C:1000` 3540.00 and `C` 3540.00. `W:2100` −300.00 and `W:2410` −240.00 (1200 is zero: no row); `W` −540.00. `A:1790` −100.00 and `A` −100.00. `I:1700` 2400.00 and `I` 2400.00. `F:2500` −3000.00, `F:2900` −2500.00 and `F` −5500.00 |
| SR31 | CF-data, but 1000 not marked; bank account `MAIN` with G/L account 1000 | SR30 | As SR30: a bank account's G/L account is cash |
| SR32 | CF-data, but 1000 not marked and no bank account | SR30 | `C` 0.00 with no account row. `W:1000` 3540.00 joins `W`: 3000.00 |
| SR33 | CF-data | (a) In a definition with coverage `None`, `Accounts` rows with `cashflow:Cash`, `1700,cashflow:Financing`, `cashflow:Investing,cashflow:Financing` and `CASHFLOW:investing`. (b) There, `cashflow:Profit`, `cashflow:` and `cashflow:Investing..`. (c) `cashflow:Investing` in a definition with coverage `BalanceSheet`, and in one with `IncomeStatement`, through `reporting.define-report` and `preview_report`. (d) `get_gl_detail` 1 Jan – 31 May 2026 with `accounts` `cashflow:Cash`. (e) A test localization's annual-report definition whose default mapping row at index 1 has the selector `cashflow:Investing`; prepare its report for 2026 | (a) Saved; the fourth picks 1700, as `cashflow:Investing` does. (b) Refused `report-definition.selector-invalid` (`rows[i].accounts`). (c) Refused the same (`rows[i].accounts`) by both. (d) Refused the same (`accounts`), HTTP 400. (e) Refused `report-definition.selector-invalid` (`defaultMapping[1].selector`): no report |
| SR34 | CF-data; a test provider bound to `reporting.cash-flow-class` with `rule-binding.set`, which answers `Financing` for 2100 and passes every other account on (`previous`) | SR30 | `W` holds only 2410: −240.00. `F:2100` −300.00 joins `F`: −5800.00. A provider (`t.by-account`) that answers `class` null, or a class outside the four, makes the run fail with `kernel.rule-result-invalid` (slot `reporting.cash-flow-class`, provider `t.by-account`), suggestion `rule-binding.set`, and no rows |
| SR35 | R-data | (a) A `measure` on a Heading, Formula or Total row, or the measure `Formula`. (b) Definition `M`: row `BANK` `1000` with measure `Balance`; row `REV` `3000`, flipped; columns `P` NetChange and `D` Formula `P * 2`; run 1–30 Apr | (a) Refused `report-definition.row-measure-invalid` (`rows[i].measure`). (b) `BANK`: P 2940.00 (its balance at 30 Apr), D 5880.00. `REV`: P 0.00, D 0.00. The cell query of `BANK` P is Net up to 30 Apr with no from date |
| SR36 | CF-data; bank account `CARD` with G/L account 4100 Salaries (Expense) | SR30; `CF` 1 Jan – 31 May 2026 (SR41); the home key figures as of 31 May 2026 | `X`: as SR30; 4100 is not in `C`, because a `cashflow:` selector never picks an expense account. `CF`: as SR41, with 4100 in `RESULT`, and balanced. Home: money in bank and cash 4340.00, which is 1000's 3540.00 plus 4100's 800.00. So the home figure differs from `CASH_CLOSE` 3540.00 by 4100's balance (decisions 3 and 5) |

## 4. The cash flow statement `CF` (increment E)

The standard definition `CF`, "Cash flow statement" / *Rahavoogude aruanne*. Coverage is `None`; the balance check
proves completeness (decision 5). The check is `CASH_OPEN + NET - CASH_CLOSE`.

| Row | Label (en / et) | Type | Accounts or formula | Options |
| --- | --- | --- | --- | --- |
| `RESULT` | Result for the period / *Perioodi tulem* | Accounts | `category:Income,category:Expense` | flip |
| `ADJUSTMENTS` | Non-cash adjustments / *Mitterahalised korrigeerimised* | Accounts | `cashflow:Adjustment` | flip, expand |
| `WORKING_CAPITAL` | Change in working capital / *Käibekapitali muutus* | Accounts | `cashflow:WorkingCapital` | flip, expand |
| `OPERATING` | Cash flow from operating activities / *Rahavood äritegevusest* | Total | `RESULT + ADJUSTMENTS + WORKING_CAPITAL` | |
| `INVESTING` | Cash flow from investing activities / *Rahavood investeerimistegevusest* | Accounts | `cashflow:Investing` | flip, expand |
| `FINANCING` | Cash flow from financing activities / *Rahavood finantseerimistegevusest* | Accounts | `cashflow:Financing` | flip, expand |
| `NET` | Net cash flow / *Rahavood kokku* | Total | `OPERATING + INVESTING + FINANCING` | |
| `CASH_OPEN` | Cash at the beginning of the period / *Raha perioodi alguses* | Accounts, measure `OpeningBalance` | `cashflow:Cash` | expand |
| `CASH_CLOSE` | Cash at the end of the period / *Raha perioodi lõpus* | Accounts, measure `Balance` | `cashflow:Cash` | expand |

Columns:
- `PERIOD` "Period" / *Periood*: NetChange, Current;
- `PRIOR` "Prior year" / *Eelmine aasta*: NetChange, PriorYear.

Both columns exclude closing entries (`closingEntries: Exclude`).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR40 | Any company | The catalogue; `CF`'s definition | `statement` `CF` (`period`) right after `IS`. The definition is exactly as in the table above |
| SR41 | CF-data | `CF` 1 Jan – 31 May 2026 | PERIOD (PRIOR is all 0.00 and resolves to 1 Jan – 31 May 2025): `RESULT` −200.00. `ADJUSTMENTS:1790` 100.00; `ADJUSTMENTS` 100.00. `WORKING_CAPITAL:2100` 300.00, `:2410` 240.00 (1200 is zero: no row); `WORKING_CAPITAL` 540.00. `OPERATING` 440.00. `INVESTING:1700` −2400.00; `INVESTING` −2400.00. `FINANCING:2500` 3000.00, `:2900` 2500.00; `FINANCING` 5500.00. `NET` 3540.00. `CASH_OPEN` 0.00 (no account row). `CASH_CLOSE:1000` 3540.00; `CASH_CLOSE` 3540.00. `checks.unbalancedColumns` is empty |
| SR42 | CF-data | `CF` 1–30 Apr 2026 | `RESULT` −800.00. `ADJUSTMENTS` 0.00. `WORKING_CAPITAL:1200` 1240.00; `WORKING_CAPITAL` 1240.00. `OPERATING` 440.00. `INVESTING` 0.00. `FINANCING` 0.00. `NET` 440.00. `CASH_OPEN:1000` 2500.00; `CASH_OPEN` 2500.00. `CASH_CLOSE:1000` 2940.00; `CASH_CLOSE` 2940.00. Balanced |
| SR43 | CF-data | `CF` to 31 May 2026, with no `from` | The result's `from` is 1 Jan 2026; the rows are as in SR41 |
| SR44 | CF-data | SR41; `IS`, `TB` and `BS` over the same dates | `RESULT` −200.00 = `IS` `RESULT` (PERIOD). `CASH_CLOSE − CASH_OPEN` 3540.00 = `TB` `ACCOUNTS:1000` NET. `CASH_CLOSE` = `BS` `ASSETS:1000` `BALANCE` at 31 May |
| SR45 | CF-data | SR41 known at 1 Jun 2026 09:06:30 UTC (E7 and E8 not yet committed) | `RESULT` −100.00. `ADJUSTMENTS` 0.00. `WORKING_CAPITAL` 540.00. `OPERATING` 440.00. `INVESTING` 0.00. `FINANCING:2500` 3000.00, `:2900` 2500.00; `FINANCING` 5500.00. `NET` 5940.00. `CASH_CLOSE` 5940.00. Balanced |
| SR46 | CF-data | SR41 with `dimension=DEPT:ADMIN` | `RESULT` −1100.00 (only the ADMIN lines of 4000 and 4100); every class row 0.00; `NET` −1100.00; `CASH_OPEN` and `CASH_CLOSE` 0.00. `checks.unbalancedColumns` = [`PERIOD`]: entries balance only as a whole (as R26) |
| SR47 | CF-data | Explain SR41's (`INVESTING:1700`, `PERIOD`); explain SR42's (`CASH_OPEN:1000`, `PERIOD`) | First: query measure Net, accounts [1700], from 1 Jan, to 31 May 2026, flip, closing entries excluded; amount −2400.00; account totals [1700 2400.00]; one line, E7's line 0 (10 May, `FA-1`), leading on to its command. Second: measure Net, accounts [1000], from null, to 31 Mar 2026, no flip, closing entries excluded; amount 2500.00; one line, E1's line 0. Both queries exclude closing entries, as both `CF` columns do |
| SR48 | CF-data and SR34's provider | SR41 | `WORKING_CAPITAL` 240.00. `OPERATING` 140.00. `FINANCING:2100` 300.00; `FINANCING` 5800.00. `NET` 3540.00. Balanced |
| SR49 | Y-data | `CF` 1 Jan – 31 Dec 2025 | `RESULT` 100.00. `ADJUSTMENTS`, `WORKING_CAPITAL` and `INVESTING` 0.00. `FINANCING` 0.00, because the closing line on 2990 is excluded. `NET` 100.00. `CASH_OPEN` 0.00. `CASH_CLOSE:1000` 100.00. Balanced |
| SR50 | Y-data | `CF` 1–30 Jun 2026 | PERIOD: every row 0.00 except `CASH_OPEN`, `CASH_CLOSE` and their `:1000` rows, 3640.00 each. PRIOR (1–30 Jun 2025): `RESULT` 100.00, `OPERATING` 100.00, `NET` 100.00, `CASH_OPEN` 0.00, `CASH_CLOSE:1000` and `CASH_CLOSE` 100.00. Both columns balanced |
| SR51 | — | `reporting.define-report` with code `CF`; a company definition saved as `CF` before this change | Refused `report-definition.code-reserved` (`code`). For the saved one, `run_report CF` runs the standard definition, the catalogue lists only the standard, and the saved record keeps its history |

## 5. VAT reconciliation across periods (increments F and G)

**Read** (increment F; see also *Errata to increment F*).
- **Parameters:** `returnCode`, `from` and `to`. The range is every period of the return definition, counted by its
  frequency from its first period, whose first day is on or after `from` and on or before `to`. Periods before the
  definition's first period are not in it. A period with nothing booked shows zeros. At most 24 periods.
- **Per period:**
  - start, end, status (`Open`, `Filed` or `Amended`) and next step (`File`, `Amend`, `None`);
  - per check of the return's settlement setup: `declared` (the return as it would be filed now), `filed` (the same
    sum over the counting filing's boxes; null without one), `booked`, `ledger`, `boxDifference` = declared − booked,
    `ledgerDifference` = ledger − booked, `allowance`, `reconciles`;
  - all computed as `get_tax_period` computes them, by the parts decision 9 names. A check reconciles when the box
    difference is within the allowance and the ledger equals booked exactly;
  - the ledger side of period P counts the lines that are not settlement entries, are posted on or after P's start
    less one year, and have a tax date (or else a posting date) in P. This is `get_tax_period`'s one-year window, kept
    per period.
- **Totals per check:** the sums of declared, filed (periods with a counting filing), booked and ledger.
- **The report's `reconciles`** (SRE9) is true only when all of these hold, and false otherwise:
  - the ledger was read: the scan is within the cap;
  - at least one check was compared;
  - every check of every period reconciles;
  - no filed period needs an amendment.
- **Accounts per check, over the range by posting date, times the check's sign:**
  - `opening`: the balance before the first period;
  - `movement`: lines that are not settlement entries;
  - `settlements`: lines of settlement entries, recognised as the ledger read recognises them: by the document
    number and text of a settlement of any tax period (#388 will make it exact);
  - `closing`: the balance at the last period's end;
  - `ledger`: the sum of the periods' ledger side;
  - `taxDateDifference` = movement − ledger: lines whose tax date and posting date fall on different sides of the
    range.
- **Cap:** the ledger, movement and settlements come from one scan of the checks' accounts, from a year before the
  first period's start on, with no upper bound. When the scan exceeds the cap (a module option, default 100,000
  lines), they are null for every check and one `vat.reconciliation-unavailable` warning (field `reconciliation`) is
  returned. Each check's `reconciles` then compares declared and booked only, as the preview does, and the report's is
  false (SRE9). The range's scan starts earlier than a later period's own scan, so the range can lose its ledger figures
  where that period's page still has them.
- **At once:** a server process reads at most 2 range reconciliations at once. A further one waits, and is refused when
  no place becomes free in time (SRE11).
- **Warnings:** one for each reason the report's `reconciles` is false that no check's row shows (SRE9). A difference
  shows in its row (`reconciles` false); it is not repeated as a warning.
- **Not read now:** no known at and no dimension filter (decisions 12, 13).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR60 | VAT-data | `get_vat_reconciliation` `KMD`, 1 Nov – 31 Dec 2026 | **November** (`Filed`, next `None`). `output-vat`: declared 240.00, filed 240.00, booked 240.00, ledger 250.00, box difference 0.00, ledger difference 10.00, allowance 0.01, reconciles false. `input-vat`: declared 120.00, filed 120.00, booked 120.00, ledger 120.00, differences 0.00, allowance 0.01, reconciles true. **December** (`Open`, next `File`). `output-vat`: declared 480.00, filed null, booked 480.00, ledger 480.00, differences 0.00, allowance 0.01, reconciles true. `input-vat`: all 0.00, filed null, allowance 0.00, reconciles true. **Totals**: `output-vat` declared 720.00, filed 240.00, booked 720.00, ledger 730.00; `input-vat` 120.00, 120.00, 120.00, 120.00. `reconciles` false. **Accounts**: `output-vat` (2410, 2411; sign −1): opening 0.00, movement 730.00, settlements −240.00, closing 490.00, ledger 730.00, tax-date difference 0.00. `input-vat` (1310; sign +1): opening 0.00, movement 120.00, settlements −120.00, closing 0.00, ledger 120.00, tax-date difference 0.00. No warnings |
| SR61 | VAT-data | `get_tax_period` `KMD` 2026-11-01 and 2026-12-01 | Each period's checks equal SR60's (declared, booked, ledger, allowance, reconciles) |
| SR62 | VAT-data with PI-12: Tarnija AS, 100.00 + VAT 24.00, posting date 4 Jan 2027, its VAT line's tax date 28 Dec 2026 | SR60 | December `input-vat`: declared, booked and ledger 24.00; allowance 0.01; reconciles true. Totals `input-vat`: 144.00, 120.00, 144.00, 144.00. Accounts `input-vat`: movement 120.00 (PI-12 is posted after the range), ledger 144.00, tax-date difference −24.00, closing 0.00 |
| SR63 | VAT-data | From 15 Nov to 31 Dec 2026 | December only. Accounts `output-vat` over 1–31 Dec: opening 10.00 (GJ-1 left over after the November settlement), movement 480.00, settlements 0.00, closing 490.00 |
| SR64 | VAT-data; the cap set to 1 line on the test host | SR60 | For both checks, `ledger`, `ledgerDifference`, `movement`, `settlements`, the ledger totals and `taxDateDifference` are null. Declared, filed, booked, opening and closing are as in SR60. One `vat.reconciliation-unavailable` warning (`reconciliation`). November `output-vat` now reconciles (declared and booked only); the report's `reconciles` is false (SRE9) |
| SR65 | VAT-data | `KMDX`; `from` after `to`; `from` 31 Dec 1899; a range of 25 monthly periods | `vat.return-unknown` (`returnCode`), HTTP 404; `vat.reconciliation-range-invalid` (`from`), twice; `vat.reconciliation-range-too-long` (`to`, max 24). The last three are HTTP 400 |
| SR66 | Host | `GET /vat/reconciliation/KMD?from=2026-11-01&to=2026-12-31`, and `get_vat_reconciliation` | Deep equal (SR60). 403 without `reporting.read` |
| SR67 | VAT-data | `get_gl_detail` 1 Nov – 31 Dec 2026 for 2410, 2411 and for 1310 | Their opening and closing balances, summed per check and times its sign, are SR60's opening and closing. The page's drill-down from a check's accounts goes there |
| SR68 | VAT-data; company Näidis Kaks OÜ in the same tenant with the same chart, return `KMD` from November 2026, and its own sales invoice SI-11 of 10 Nov 2026 to Acme OÜ (the same customer id): 5000.00 + VAT 1200.00 | SR60 in Näidis OÜ; the same read in Näidis Kaks OÜ, in memory and on PostgreSQL | Näidis OÜ's result is SR60's, as without the other company. Näidis Kaks OÜ's November `output-vat`: declared and booked 1200.00, ledger 1200.00; its accounts hold only its own lines |

**Page** (increment G; see also *Errata to increment G*).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR70 | The tax-returns module installed | `/reports` | "VAT reconciliation" / *Käibemaksu võrdlus* (`vat-reconciliation`, `period`) after "Balance confirmation"; it opens `/reports/vat-reconciliation` |
| SR71 | VAT-data | `KMD` (the only return with checks, preselected), from 1 Nov, to 31 Dec, *Run* | The address is `/reports/vat-reconciliation?returnCode=KMD&from=2026-11-01&to=2026-12-31`. One row per period and check: period, check label, declared, filed, booked, ledger, the two differences and a reconciles mark. Rows that do not reconcile are highlighted. Then the totals rows and the accounts section. A period links to `/vat-returns/KMD/2026-11-01`, and a check's accounts link to the G/L detail over the range. Captions, as on the period page where they exist: *Period* / *Periood*, *Status* / *Olek*, *Check* / *Kontroll*, *Declared* / *Deklareeritud*, *Filed* / *Esitatud*, *Booked* / *Kirjendatud dokumentidega*, *Ledger* / *Pearaamat*, *Box difference* / *Lahtrite vahe*, *Ledger difference* / *Pearaamatu vahe*, *Allowance* / *Lubatud vahe*, *Reconciles* / *Klapib*; *Opening balance* / *Algsaldo*, *Movement* / *Liikumine*, *Settlements* / *Tasaarveldused*, *Closing balance* / *Lõppsaldo*, *Tax date difference* / *Maksukuupäeva vahe* |
| SR72 | SR64 | The page | The warning's text once, above the table; unknown figures as empty cells |
| SR73 | No tax-returns module | `/reports`; `/reports/vat-reconciliation` | No entry; the page says the report is not available, as for an unknown report |

## 6. Project profitability (increments H1, H2 and I)

**Projections** (increment H1). Three synchronous projections by keys with the states before and after (ADR 0045).
Each is written in the commit, folded alike by simulate, and rebuilt by replay and on first use. A simulation returns
no projection rows (`ExecutionResult` holds none), so a test of the simulation reads the stored rows. Each splits its
rows into 16 buckets by project code (decision 10): 16 rows per company and month for `projects.profit-month`, and
16 per company for the other two. A row lists its projects in ordinal order of the code.

`projects.profit-month/{company}:{yyyy-MM}:{bucket}` (`ProjectProfitMonthRow`): per project of the bucket, six figures
in base currency, with hours to 2 decimals:

| Event | Month | Figures |
| --- | --- | --- |
| `project-entry.approved` | the entry's date | hours (time entries only), time cost or expense cost |
| `project-entry.reversed` (of an approved entry) | the entry's date | the same, subtracted |
| `project.invoiced` | its posting date | `invoiced` += net |
| `project.invoice-credited` | its posting date | `credited` += net |
| `project.wip-posted` | its posting date | `wipChange` += change |

A project whose figures are all zero in a month leaves that month's row. A row without projects holds an empty list.

`projects.wip-months/{company}:{bucket}` (`ProjectWipMonthsRow`): per month (`yyyy-MM`, ascending), the sum of the
changes of the bucket's WIP postings (`project.wip-posted`) with a posting date in that month. A month whose sum is
zero is left out. These 16 rows give the projects' posted WIP at any date.

`projects.dimension-values/{company}:{bucket}` (`ProjectDimensionValuesRow`): a record projection of the projects of
the bucket that have dimension values, each with its values in the project's own order, folded from the project
record's versions. With these 16 rows a read knows which values identify a project alone without reading every
project.

**Read** (increment H2).
- **Parameters:** `from` and `to`, whole months, at most 24; `project` (optional, one project code); `limit` (1–500,
  default 100); `after` (an opaque cursor).
- **Rows:** the projects with a non-zero projection figure or a non-zero G/L cost in the range (a budget alone does not
  list a project), by project code.
- **Per project:**
  - `hours`, `timeCost` and `expenseCost`;
  - `glValue`: the project's identifying value (decision 10), as `CODE:VALUE`, or null;
  - `glCost`: the net change over the range of the `Expense` accounts' lines that carry `glValue`, closing entries
    excluded; null when `glValue` is null;
  - `glCostIncluded`: whether `glCost` is part of `cost` (Q3). It is true whenever `glValue` is not null;
  - `cost` = time cost + expense cost, plus `glCost` when `glCostIncluded`;
  - `invoiced` = invoiced − credited;
  - `wipChange`;
  - `revenue` = invoiced + WIP change;
  - `margin` = revenue − cost;
  - `marginPercent` = margin / revenue × 100, rounded half away from zero to 2 decimals; null when revenue is 0 or
    less;
  - `budgetCost` and `budgetValue` (the project's whole budget);
  - name, customer, and `glFilter`: the project's dimension values that `run_report` filters accept, as
    `CODE:VALUE`. That means those of global dimensions until #404's I14, and all of them after it.
- **Totals:** every project in the range, not just the page. The total `glCost` is the sum of the projects' G/L costs
  that are not null.
- **WIP tie (`wip`):** company-wide, so null with a `project` filter.
  - The accounts are every WIP account in the project posting setup's version history.
  - `ledgerChange` is their net change in the range: one journal totals read, closing entries included.
  - `projectsChange` is the sum of `wipChange`.
  - `difference` = ledgerChange − projectsChange.
  - `ledgerBalance` is their balance at `to`: one balance read, closing entries included.
  - `projectsBalance` is the projects' posted WIP at `to`: the sum, over the 16 `projects.wip-months` rows, of the
    months up to `to`.
  - `balanceDifference` = ledgerBalance − projectsBalance: the net of the WIP-account lines up to `to` that
    `project.post-wip` did not post.
  - Both differences are shown, never hidden.
- **Not read now:** no known at and no dimension filter (decisions 12, 13).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR80 | PP-data | `get_project_profitability` 1–30 Nov 2026 | WEB: hours 12.00, time cost 360.00, expense cost 50.00, G/L value null, G/L cost null, `glCostIncluded` false, cost 410.00, invoiced 530.00, WIP change 240.00, revenue 770.00, margin 360.00, margin % 46.75, budget cost 1000.00, budget value 2000.00. INT is not listed. Totals as WEB, with G/L cost 0.00. `wip`: accounts [1250], ledger change 240.00, projects' change 240.00, difference 0.00; ledger balance 240.00, projects' balance 240.00, balance difference 0.00 |
| SR81 | PP-data | 1–31 Dec 2026 | INT: hours 3.00, time cost 90.00, expense cost 0.00, G/L cost null, cost 90.00, invoiced 0.00, WIP change 0.00, revenue 0.00, margin −90.00, margin % null, budget 0.00 and 0.00. WEB: hours 6.00, time cost 180.00, expense cost 0.00, G/L cost null, cost 180.00, invoiced 240.00, WIP change 120.00, revenue 360.00, margin 180.00, margin % 50.00. Totals: hours 9.00, time cost 270.00, expense cost 0.00, G/L cost 0.00, cost 270.00, invoiced 240.00, WIP change 120.00, revenue 360.00, margin 90.00, margin % 25.00. `wip`: ledger change 130.00 (WIP-2 and GJ-7), projects' change 120.00, difference 10.00; ledger balance 370.00, projects' balance 360.00, balance difference 10.00 |
| SR82 | PP-data | 1 Nov – 31 Dec 2026 | INT as in SR81. WEB: hours 18.00, time cost 540.00, expense cost 50.00, G/L cost null, cost 590.00, invoiced 770.00, WIP change 360.00, revenue 1130.00, margin 540.00, margin % 47.79. Totals: hours 21.00, time cost 630.00, expense cost 50.00, G/L cost 0.00, cost 680.00, invoiced 770.00, WIP change 360.00, revenue 1130.00, margin 450.00, margin % 39.82. `wip`: changes 370.00 and 360.00, difference 10.00; balances 370.00 and 360.00, difference 10.00. T3 (submitted only) counts nowhere |
| SR83 | PP-data; INV-P1 credited by CM-P1, posting date 10 Jan 2027 | January 2027; November 2026 | January: WEB invoiced −530.00, revenue −530.00, cost 0.00, margin −530.00, margin % null. November is unchanged (SR80) |
| SR84 | PP-data; T5 reversed on 4 Jan 2027 | December 2026 | INT is not listed (its December figures are now zero). Totals: hours 6.00, time cost 180.00, cost 180.00, invoiced 240.00, WIP change 120.00, revenue 360.00, margin 180.00, margin % 50.00 |
| SR85 | PP-data | SR82 with `limit` 1, then `next` | Page 1: INT. Page 2: WEB, `next` null. Both pages carry SR82's totals and `wip` |
| SR86 | PP-data | SR82 with `project` WEB | WEB only; totals are WEB's; `wip` null |
| SR87 | PP-data | `project` NOPE; `from` 2 Nov; `to` 30 Dec; 1 Dec 2026 – 31 Dec 2028; `from` 1 Dec with `to` 30 Nov; `limit` 0 or 501; a malformed `after` | `project.not-found` (`project`); `report.period-not-whole-months` (`from`); the same (`to`); `report.period-too-long` (`to`, max 24); `report.period-invalid` (`from`); `report.page-invalid` (`limit`); `report.page-invalid` (`after`). Each is HTTP 400 |
| SR88 | PP-data. WEB's bucket is `01` and INT's is `14` | Read the rows; simulate `project-entry.reverse` of T5 and read them again; then execute it | `projects.profit-month/{company}:2026-11:01`: WEB {12.00, 360.00, 50.00, 530.00, 0.00, 240.00}. `:2026-12:01`: WEB {6.00, 180.00, 0.00, 240.00, 0.00, 120.00}. `:2026-12:14`: INT {3.00, 90.00, 0.00, 0.00, 0.00, 0.00}. No other row of these months holds a project. `projects.wip-months/{company}:01`: 2026-11 240.00, 2026-12 120.00. The simulation returns the `project-entry.reversed` event, as executing does, and writes nothing: the rows read the same afterwards. After executing, `:2026-12:14` holds no project (SR84) |
| SR89 | PP-data committed before the projections existed (no rows) | The host starts with it; SR82 | The rows of all three projections are built on first use from the log, and SR82's figures follow |
| SR90 | PP-data | `TB` net change of 1250 for November, December, and November – December; `BS` balance of 1250 at 30 Nov and at 31 Dec 2026 | 240.00, 130.00 and 370.00: the `wip.ledgerChange` of SR80, SR81 and SR82. 240.00 and 370.00: the `wip.ledgerBalance` of SR80 and SR81 |
| SR91 | Host | `GET /reports/project-profitability?from=2026-11-01&to=2026-12-31`, and `get_project_profitability` | Deep equal (SR82). 403 without `reporting.read` |
| SR92 | PP-data with the global dimension `DEPT` (value `SALES`); WEB carries `DEPT:SALES` | SR82 | WEB's `glFilter` is [`DEPT:SALES`]. No other project carries it, so it is also WEB's `glValue`: G/L cost 0.00 (no expense line carries it), `glCostIncluded` true. INT's `glFilter` is empty and its `glValue` null. A value that also tags costs outside projects, as a department may, would add them (Q3) |
| SR97 | PP-data with the global dimension `PROJECT` (values `WEB`, `INT`); WEB carries `PROJECT:WEB` and INT `PROJECT:INT`. Purchase invoices from Tarnija AS: PI-P1, 20 Nov 2026, 4000 +100.00 (`PROJECT:WEB`), 1310 +24.00, 2100 −124.00; PI-P2, 5 Dec 2026, 4000 +30.00 (`PROJECT:INT`), 1310 +7.20, 2100 −37.20; PI-P3, 8 Jan 2027, 4000 +60.00 (`PROJECT:WEB`), 1310 +14.40, 2100 −74.40 | (a) 1 Nov – 31 Dec 2026. (b) January 2027. (c) INT changed with `project.update` to carry `PROJECT:WEB`; then (a) | (a) WEB: G/L value `PROJECT:WEB`, G/L cost 100.00, `glCostIncluded` true, cost 690.00 (540.00 + 50.00 + 100.00), margin 440.00, margin % 38.94. INT: G/L value `PROJECT:INT`, G/L cost 30.00, cost 120.00, margin −120.00, margin % null. Totals: G/L cost 130.00, cost 810.00, margin 320.00, margin % 28.32; the other totals as in SR82. WEB's G/L cost equals `run_report IS` 1 Nov – 31 Dec 2026 with `dimension=PROJECT:WEB`: `EXPENSES` `PERIOD` 100.00. (b) WEB is listed for its G/L cost alone: hours 0.00, time and expense cost 0.00, G/L cost 60.00, cost 60.00, revenue 0.00, margin −60.00, margin % null. (c) Both carry `PROJECT:WEB`, so neither has a G/L value: G/L cost null, `glCostIncluded` false, and the figures are SR82's |
| SR98 | PP-data; company Näidis Kaks OÜ in the same tenant, with its own resource R1 (unit cost 30.00, price 60.00), its own project WEB with a billable task, a 10 h time entry on it on 10 Nov 2026, approved, and its WIP of 600.00 posted as of 30 Nov 2026 on its own 1250 | SR80 in Näidis OÜ; the same read in Näidis Kaks OÜ; in memory and on PostgreSQL | Näidis OÜ's result is SR80's, as without the other company. Näidis Kaks OÜ: WEB hours 10.00, time cost 300.00, WIP change 600.00; its `wip` ties its own 1250 only (ledger change 600.00, difference 0.00). Neither company's rows hold the other's projects |
| SR99 | A host without the projects module | `GET /reports/project-profitability?from=2026-11-01&to=2026-11-30`; the MCP tool list; `/reports`; `/reports/project-profitability` | 404; no tool `get_project_profitability`; no catalogue entry (SR115); the page says the report is not available, as SR73 says it for the VAT reconciliation |

**Page** (increment I).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR93 | The projects module installed | `/reports` | "Project profitability" / *Projektide kasumlikkus* (`project-profitability`, `period`) after "VAT reconciliation"; it opens `/reports/project-profitability` |
| SR94 | PP-data | From November to December 2026 (month fields), *Run* | The address holds `from`, `to` and `project`. One row per project, with the project linking to its record. Columns *Customer* / *Klient*, *Hours* / *Tunnid*, *Time cost* / *Töö kulu*, *Expenses* / *Muud kulud*, *G/L cost* / *Pearaamatu kulu*, *Cost* / *Kulu kokku*, *Invoiced* / *Arveldatud*, *WIP change* / *Lõpetamata tööde muutus*, *Revenue* / *Tulu*, *Margin* / *Marginaal*, *Margin %* / *Marginaal %*, *Budget cost* / *Eelarve kulu*, *Budget value* / *Eelarve maht*. A null G/L cost shows "—" with the hint *Time ledger only: no dimension value identifies this project* / *Ainult tööaja kulu: projektil pole oma dimensiooniväärtust*. A G/L cost links to `/reports/run/IS` over the range with `dimension` set to the project's G/L value. Then the totals row, and the WIP section with a non-zero difference highlighted. *Show more* pages |
| SR95 | SR81 | The page | INT's margin % shows "—"; negative amounts in the usual negative style |
| SR96 | SR92 | WEB's *G/L* link | Opens `/reports/run/IS?from=2026-11-01&to=2026-12-31&dimension=DEPT:SALES` |

## 7. Balance confirmation (increments J1 and J2)

**Read** (increment J1).
- **Parameters:** `partyKind` (`customer` or `vendor`), `partyId` and `asOf`. `partyId` must parse as a GUID; it is
  read in the `D` form (lowercase, with hyphens), the form customer and vendor party references hold. The read does
  not look up the party's record: an id without items gives an empty confirmation (SR105).
- **Side:** receivables for a customer, payables for a vendor.
- **Items:** every item of the party open at `asOf`, by due date and then number. Each has document number, kind,
  control account, document date, due date, currency, original amount, and the remaining amount in its currency and
  in base currency. Open means as the aged report counts it (R70–R79): posted on or before `asOf`, not reversed by
  then, and not fully settled by settlements dated on or before `asOf` that were not unapplied by then. Amounts are
  owed positive, as the aged report shows them.
- **Totals:** per currency in ordinal order, and `total` in base currency.
- **Name:** the aged report's: the name on the party's newest item open at `asOf`. When none is open, the name on
  the party's newest item of any date; null when the party has no items.
- **Not read now:** no known at and no dimension filter.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR100 | AG-data | `get_balance_confirmation` customer C as of 30 Nov 2026 | Name Acme OÜ, side receivables. SI-1: sales invoice, 1200, 5 Nov, due 19 Nov, EUR, amount 434.00, remaining 234.00, base 234.00. SI-3: 25 Nov, due 9 Dec, 124.00, 124.00, 124.00. Totals: EUR 358.00 and 358.00. Total 358.00, which is R70's Acme OÜ total |
| SR101 | AG-data | Customer C as of 9 Nov | SI-1 remaining 434.00 only; total 434.00 (R71) |
| SR102 | AG-data | Vendor V as of 30 Nov | Side payables. PI-1: purchase invoice, 2100, 5 Nov, due 19 Nov, EUR, amount 1000.00, remaining 600.00. Total 600.00 (R74) |
| SR103 | AG-data with R75's SI-4 | Customer D as of 30 Nov | SI-2: 1 Sep, due 15 Sep, EUR 124.00, remaining 124.00, base 124.00. SI-4: 5 Nov, due 19 Nov, USD 124.00, remaining 62.00, base 57.04. Totals: EUR 124.00 / 124.00 and USD 62.00 / 57.04. Total 181.04, the aged report's Beta AS total |
| SR104 | AG-data with R78's PR-2 | Customer C as of 13 Nov | PR-2 first (due 12 Nov; amount and remaining −100.00), then SI-1 (remaining 234.00). Total 134.00 |
| SR105 | AG-data | Vendor V as of 1 Nov; a customer with no items | V: no items, no totals, total 0.00, name Tarnija AS (from PI-1, open only later). The customer: no items, total 0.00, name null |
| SR106 | — | `partyKind` `employee` or `project`; `partyId` `C-1` (not a GUID); `asOf` 1 Jan 0001 | `report.party-invalid` (`partyKind`); `report.party-invalid` (`partyId`); `report.period-invalid` (`asOf`). Each is HTTP 400 |
| SR107 | AG-data | Customer C and customer D as of 30 Nov | 358.00 + 124.00 = 482.00: R70's total and the control account 1200's ledger balance |
| SR108 | Host | `GET /reports/balance-confirmation/customer/{C}?asOf=2026-11-30`, and `get_balance_confirmation` | Deep equal (SR100). 403 without `reporting.read` |
| SR112 | AG-data; another company in the same tenant with a customer of the same id C and its own sales invoice X-1 of 999.00, open on 30 Nov 2026 | SR100 in each company, in memory and on PostgreSQL | The first company's result is SR100's, as without the other company. The other company's confirmation for C lists X-1 only, total 999.00 |

**Page** (increment J2).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR109 | AG-data | The aged receivables page as of 30 Nov | Each party row gains a link *Confirmation* / *Saldokinnitus* to `/reports/balance-confirmation/customer/{id}?asOf=2026-11-30`, beside the name, which still links to the party record (RN40, RN44). On aged payables the link is to `vendor` |
| SR110 | AG-data | `/reports/balance-confirmation`: party (a customer or vendor lookup), as of (default today), *Run* | The address is `/reports/balance-confirmation/customer/{id}?asOf=…`. The page shows the company, the party, the side, the as-of date, the items (*Document* / *Dokument*, *Document date* / *Dokumendi kuupäev*, *Due date* / *Maksetähtaeg*, *Currency* / *Valuuta*, *Amount* / *Summa*, *Remaining* / *Tasumata*, *Remaining (EUR)* / *Tasumata (EUR)*), the totals per currency and the total. A document number links to the open item's record. *Print* / *Prindi* prints the page without navigation |
| SR111 | Any company | `/reports` | "Balance confirmation" / *Saldokinnitus* (`balance-confirmation`, `as-of`) after "Aged payables"; it opens `/reports/balance-confirmation` |

## Catalogue and parity

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR115 | Every module installed; R1's `PL` saved | `ReportService.CatalogAsync()` | `statement` `TB`, `BS`, `IS`, `CF`; `gl-detail`; `journal-listing` (`period`); `aged-receivables`; `aged-payables`; `balance-confirmation` (`as-of`); `vat-reconciliation` (`period`); `project-profitability` (`period`); then `statement` `PL`. Without tax returns there is no `vat-reconciliation`; without projects there is no `project-profitability` |
| SR116 | A built host | The parity test (mcp-parity MP100) | Every new route has its tool, and no allow-list entry is added. Each tool runs its route's handler (the same authorization, redaction, paging and refusals) |
| SR117 | SR11, SR71, SR94 and SR110 shown, in en and in et | *Print* / *Prindi* and *Download CSV* / *Laadi alla CSV* on each of the four new pages | *Print* as RN50. The CSV is as RN51 (UTF-8 with a byte order mark, CRLF, en `,` and `.`, et `;` and `,`, header row of the shown captions, built by `web/src/reports/csv.ts` from the results). A paged read's file covers the whole range: as the G/L detail page does, the page first reads the pages not shown yet, in pages of the read's largest limit, with the G/L detail's cap and message. Files and lines: **journal listing** `journal-2026-03-01-2026-04-30.csv`, one line per journal line (date, entry, document, entry text, account, account name, line text, party, dimension values, debit, credit), then a total line with the period's debit and credit. **VAT reconciliation** `vat-reconciliation-KMD-2026-11-01-2026-12-31.csv`, one line per period and check, then the totals and the accounts lines. **Project profitability** `project-profitability-2026-11-01-2026-12-31.csv`, one line per project, then the totals and the WIP tie lines. **Balance confirmation** `balance-confirmation-customer-{id}-2026-11-30.csv`, one line per item, then one line per currency total and the total. Each page increment (B, G, I, J2) checks its own page |

## Invariants (property-tested)

| # | Property |
| --- | --- |
| SR120 | **Journal listing** over random books: random dates, back-dated commits, closing entries, several companies; any page size 1–50. The concatenated pages list every primary-ledger line of the company in the period exactly once, in (posting date, sequence, index) order. Every page's `debit` and `credit` equal the `TB`'s `ACCOUNTS` debit and credit for the period, and are equal to each other |
| SR121 | **Cash flow** over random books: random postings on accounts of every category, random cash markers, classes and bank accounts, closing entries. Without a dimension filter, every column of `CF` is balanced. `RESULT` = `IS` `RESULT`. `CASH_CLOSE − CASH_OPEN` = the `TB` net change of the cash accounts. Every non-cash balance sheet account with a movement appears under exactly one class row |
| SR122 | **VAT reconciliation** over random books, some of whose lines have a tax date more than a year after their posting date (decision 9), per check: opening + movement + settlements = closing. Opening and closing equal the `TB` opening and closing of the check's accounts times the sign. Each period's figures equal `get_tax_period`'s for that period when the range's scan is within the cap. The `ledger` total is the sum of the periods' ledger figures |
| SR123 | **Project profitability** over random sequences of approve, reverse, invoice, credit and WIP posting: (a) every figure equals a direct fold over the projects' entries and ledger events (an oracle in the test); (b) rows rebuilt by replay equal the committed rows to the cent; (c) without a `project` filter, `wip.difference` is the net of WIP-account lines not posted by `project.post-wip` (0 when none); (d) for a time-and-expense project whose approved billable work is all invoiced or in its last posted WIP, revenue over its life equals that work's value; (e) without a `project` filter, `wip.projectsBalance` is the sum of the changes of the WIP postings dated up to `to`, and `wip.balanceDifference` is the net of the WIP-account lines up to `to` not posted by `project.post-wip`; (f) with random dimension values on projects and on purchase and general journal lines, each project's `glValue` is carried by no other project, its `glCost` equals `run_report IS` `EXPENSES` (`PERIOD`) over the range with `dimension` set to `glValue`, and `cost` = time cost + expense cost + `glCost` exactly when `glCostIncluded` |
| SR124 | **Balance confirmation** over random items, settlements, unapplies and reversals, at any as-of: each party's total equals its party total in the aged report, and the sum over a side's parties equals the aged total |
| SR125 | **Aged receivables = open items.** With no item, settlement, unapply or reversal dated after `asOf`, the aged report of a side lists exactly the items the open-item list shows as open for that side, with the same remaining amounts. Its total is their `remainingAccounting` sum; so is each party's confirmation |
| SR126 | **Determinism and replay.** Each new read gives the same result when run twice on the same books, and the same result to the cent after `RebuildProjectionsAsync` |
| SR127 | **Known at.** The generator commits the master data first (chart, classes, cash marks, bank accounts, bindings) and then postings at random instants; it varies postings only, because known at filters journal lines only (decision 12). The journal listing and `CF` known at T equal the same reads on a copy of the books that holds the same master data and only the postings committed by T |

## Performance limits

Read costs are measured the existing way:
- in memory with `CountingKernelHistory` and `CountingStateStore` (home-key-figures HK60, paged-read-models);
- on PostgreSQL with `pg_stat_statements` in a container of its own (balance-projection BP19).

The design doc's targets (a 12-month trial balance over 1M lines in under 1 s) hold for the `CF` because it reads the
balance projection, not lines.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SR130 | A company with 10 entries outside March 2026, and one with 10,000; both with the same 20 entries (40 lines) in March | The first page of the journal listing for 1–31 Mar 2026 (limit 20), in memory | `CountingKernelHistory.EntriesRead` has the same count for both: March's 20 entries, plus at most the one entry that fixing the read instant touches (the newest, read by `BalanceReads.LateAsync`). No other entry outside March is read. The in-memory kernel reads the period's entries and pages them, so the O(page) bound is PostgreSQL's (SR131). The totals come from the balance projection (`ProjectionRows`) |
| SR131 | PostgreSQL: 24 and 96 months of 2,000 lines a month | The first page (500 lines) of the last month | Buffers over 96 months are at most 1.5 × those over 24 months + 32. The plan uses `journal_entry_date_id` and sorts nothing over the period |
| SR132 | PostgreSQL: 24 and 96 months of 500 lines a month, over six accounts that cover cash and every class | `CF` over the last 12 months with `PRIOR` | Buffers over 96 months are at most 1.5 × those over 24 + 32: projection rows, not lines |
| SR133 | VAT-data with 12 periods | SR60 over 12 periods | The read loads at most: the company streams; one scan of the tax period states (statuses and settlements, as the ledger read scans them); per period, the month's tax line rows and the credit memos the period read loads first; one journal scan of the checks' accounts within its cap; and one balance read each for opening and closing. The journal is scanned once, not once per period |
| SR134 | 10 and 1,000 projects active in the same 12 months, the same 20 on page 1 | Project profitability, page 1 (limit 20), in memory | Each company's read loads at most 16 × 12 + 16 + 16 + 2 × 20 + 6 states: the month rows (16 buckets × 12 months), the WIP months rows, the dimension values rows, the page's project records and their customers, the setup and its history. The kernel reads are the same for both: one balance read for the G/L costs and two for the WIP tie. The 1,000-project company's rows are larger, not more numerous |
| SR135 | A party with 3 items; 10 or 1,000 items of other parties | Its confirmation, in memory | The two companies read the same number of states: the party's partitions only, unlike the aged report, which reads every item within its cap (#427) |

## Replaceable rules (#549, ADR 0041)

There is one new decision rule.

| Decision | Slot | Request → result | Built-in rule | Check | An outside app |
| --- | --- | --- | --- | --- | --- |
| The cash-flow class of a non-cash balance sheet account | `reporting.cash-flow-class`: chained, declared with `IModuleBuilder.DecisionRule` in the Reporting module (en "Cash-flow class of an account", et *Konto rahavoo liik*) | `CashFlowClassRequest(Company, Account, Name, Category, AccountClass)` → `CashFlowClassResult(Class, Source)` | The account's class (source `account`); otherwise `WorkingCapital` for assets and liabilities and `Financing` for equity (source `default`) | Runs on provider steps only: a missing or unknown class is `kernel.rule-result-invalid` | Binds its own provider with `rule-binding.set` (for example, classing by account tags), or sets each account's class with `account.update`, a command with explicit outputs |

No other new decision:
- **Cash accounts** are data: the `cash` flag and bank accounts (decision 3).
- **Which items a confirmation lists** is the aged report's existing open-item computation.
- **Project figures** are what the projects module posted and approved; WIP valuation stays as `project.post-wip`
  computes it.
- **Which dimension value identifies a project** (decision 10) is a fixed rule here. The G/L cost counts in
  the margin (Q3), so a follow-up can make it a slot, for a company that marks its project dimension otherwise.
- **The VAT checks** are the localization's statutory data. They are not bindable (ADR 0041: statutory rules are
  not).
- **Aged buckets** are a parameter.

## API and MCP parity

Everything the new pages do is also a REST call and an MCP tool, generated from the same contracts:
- `get_journal_listing`, `get_vat_reconciliation`, `get_project_profitability` and `get_balance_confirmation` are read
  tools;
- the `CF` runs through `run_report` and is explained through `explain_report_cell`;
- `account.create` and `account.update` carry `cashFlowClass` in their REST payload, MCP command tool and UI metadata,
  from the one record.

Each read returns its totals, so an agent never totals raw lines itself (design doc, *Agents*). OpenAPI,
`mcp-tools.json`, the web's generated types (`web/src/api/generated`) and `docs/system/reference/` are regenerated, not
hand-written. SR9, SR66, SR91, SR108 and SR116 prove it. Without the projects module neither the route nor the tool
exists (SR99).

## Not in this spec

- **Export beyond the pages' CSV** (Excel, PDF) **and scheduled delivery** of any of these reads: #96.
- **The balance confirmation as a document** (rendered through document output, numbered, emailed, snapshot stored)
  comes later (Q1). **The customer statement document**, a release-1 type in the design doc's documents table, is
  #851; its data is the balance confirmation read.
- **A column per dimension value** (a trial balance or P&L per business line): #404 (`columnsBy`, I15).
- **Known at for the VAT reconciliation, project profitability and balance confirmation**, as for the aged report:
  they read module state as it is now.
- **The statutory cash flow and the statement of changes in equity** (XBRL): release 2 (annual-report Q3). So is a
  statutory presentation of the cash flow: non-cash transactions left out, exchange differences on cash as a line of
  their own (decision 5, Q2).
- **An income statement by function as a shipped definition**: companies define it (R27). The annual report's
  scheme 2 is left out there too.
- **The statutory-form balance sheet and income statement at any date**: the annual report gives them per fiscal
  year.
- **Budget columns**: budgets are left open on purpose (architecture, *Left open on purpose*). Comparisons beyond
  `PRIOR` are company copies of `CF`.
- **KMD and INF as framework definitions**: the KMD logic stays in the localization (design doc). A turnover check
  (declared taxable supplies against revenue accounts) needs a new localization rule kind.
- **More project profitability**:
  - by customer, task or resource;
  - life to date beyond 24 months (the project record shows the current totals);
  - a company setting that names the project dimension, instead of the identifying-value rule (Q3).
- **Opening-balance entries inside a cash flow period** show as movements; run the cash flow from the day after the
  cut-over.
- **On the journal listing:** a document-number filter (global search and explain find an entry by its number).
- **Balance confirmations for other party kinds** (employees, projects).
- **Aging at scale** (#427). The confirmation reads only the party's items; the aged report still reads every item
  within its cap.

## Errata to increment F (decided by the orchestrator, 22 Dec 2026)

From the test author's questions on section 5 (#95):

- **SRE1 (the first period).** The range starts at the *definition's* first period, read literally. A company that files
  from a later first period (`vat.set-first-period`) still gets the periods before it. Those it has not filed show as
  `Open`, as `get_tax_period` shows them.
- **SRE2 (`from` and `to`).** In the answer they echo the request; they are not the periods' bounds.
- **SRE3 (a range without a period)** is not refused. `periods`, `totals` and `accounts` are empty, and `reconciles` is
  false with the warning `vat.reconciliation-no-period` (changed by SRE9; it was true, without a warning).
- **SRE4 (the cap).** The module option is also the cap of `get_tax_period`'s own scan. The default is 100,000 lines for
  both.
- **SRE5 (one snapshot).** The balances and the lines come from one read of the journal (`ReadJournalBatchAsync`), so from
  one snapshot, and opening + movement + settlements = closing (SR122) also while others post.
  - The read asks for the cap and one more line, and never for a later page: the journal API cannot bind a later page to
    the first one's snapshot.
  - When it gets more than the cap, it drops the lines before it adds anything up (*Cap*, section 5).
  - The filed returns and the documents are read after that snapshot (stated after the review of #888). So one read can
    see what its journal part does not hold yet:
    - a filing that commits in between shows its period as filed, but its settlement is not in the accounts;
    - a document posted in between is booked but not in the ledger. It shows as a ledger difference, or hides one of the
      same amount.
  - The next read has both. The other order would be worse: a settlement posted after the filed returns were read would
    count as movement.
  - A paged scan inside one snapshot, and one snapshot for the journal and the documents, are #884.
- **SRE6 (a date that is missing or not a date)** is 400 `contract.invalid-payload` over REST, with `from` or `to` as its
  field.
- **SRE7 (`vat.reconciliation-range-invalid`)** always names `from`, where *Errors* says `from` / `to`. A range whose
  `to` is before 1900 also starts before 1900 or ends before it starts.
- **SRE8 (GJ-1 of VAT-data).** A general journal cannot post to a VAT account: `journal.post` refuses it
  (`journal.control-account`). The entry stands for any posting there that no document carries, so tests post it through
  a test module.

From the review of the implementation (#888), decided by the orchestrator, 22 Dec 2026. The codes, fields, rules and
texts of SRE9 are the test author's choice.

- **SRE9 (the report's `reconciles`)** covered less than a reader or an agent would think. It was true over the cap, for a
  return without checks, for a range without a period, and for a filed return that no longer matched the books. It is now
  true only under the four conditions of section 5. The checks' own `reconciles` does not change: it equals the period
  page's.
  - **A filed period needs an amendment** when it has late documents, or when its return as it would be filed now differs
    from the counting filing. That is when `next` is `Amend`, and also while a filing waits for the channel's answer,
    when `next` is `None`. Comparing `filed` with `declared` is not enough: a late sale at 0 % changes neither.
  - **Each reason that no check's row shows has a warning.** Fields, rules and args are in *Errors*. Their order is:
    1. `vat.reconciliation-no-period`, then alone: nothing else was read;
    2. `vat.reconciliation-no-checks`, or `vat.reconciliation-unavailable` over the cap;
    3. for each filed period that needs an amendment, oldest first, `vat.amendment-pending` when it has late documents,
       else `vat.reconciliation-filed-differs`. The `i` of `periods[i]` counts from 0 in the answer's `periods`.
  - **Texts** of the new codes (`vat.amendment-pending` keeps its own):

    | Code | Text | Next step |
    | --- | --- | --- |
    | `vat.reconciliation-no-period` | No period of this return starts in the range, so nothing was compared. / *Ükski selle deklaratsiooni periood ei alga selles vahemikus, seega ei võrreldud midagi.* | Choose a range that holds the first day of a period. / *Vali vahemik, millesse jääb mõne perioodi esimene päev.* |
    | `vat.reconciliation-no-checks` | This return has no checks against the tax accounts, so nothing was compared. / *Sellel deklaratsioonil pole kontrolle, mis võrdleksid seda maksukontodega, seega ei võrreldud midagi.* | — |
    | `vat.reconciliation-filed-differs` | The {returnCode} return filed for the period from {periodStart:date} differs from what the books declare now. / *Perioodi kohta alates {periodStart:date} esitatud deklaratsioon {returnCode} erineb sellest, mis raamatupidamise järgi praegu deklareeritaks.* | Amend the return for this period. / *Esita selle perioodi kohta parandusdeklaratsioon.* |

- **SRE10 (a period length that changes).** The versions of a return should have one period length (vat-returns-history
  decision 3), but a set that breaks the rule is still read, and no later period is left out.
  - The periods are counted from the definition's first one, as section 5 says, so they do not depend on `from`, and no
    day is in two of them. The next period starts on the day after a period ends. When the version in force on that day
    has no period starting then, the old length goes on: the next period is as long as the one that ended, until a
    period of the version in force can start (erratum #991 of vat-returns-history).
  - So a return that is monthly, and quarterly from 1 August, has its months until September and then the quarters from
    1 October. The period list, the period page and filing have the same periods (#908).
  - Every day from the return's first period on is in exactly one period, so a change of length leaves no tax out of the
    returns and causes no `taxDateDifference`.
- **SRE11 (how many are read at once; decided by the orchestrator, 22 Dec 2026).** A server process reads at most 2
  range reconciliations at once. The route, the tool, and all companies and tenants share the 2 places.
  - **Waiting.** A further one waits up to 30 seconds for a place, and nothing is read from the journal while it waits.
    Then it is refused with `vat.reconciliation-busy` (*Errors*): 503 with `Retry-After: 10`, without a field, args or a
    suggested command. The tool gives the same error, without the header.
  - **Options of the module's reads:** `MaxConcurrentReconciliations` (default 2, at least 1) and `ReconciliationWait`
    (default 30 seconds, from 0 to 1 hour; with 0 a further one is refused at once). Any other value throws
    `ArgumentOutOfRangeException`.
  - **These never wait:** an unknown return (404), a range that is not valid or is too long (400), and a range without a
    period (200). A return without checks does take a place.
  - **The place is free again** when the read ends or fails, or when its client goes away. The read ends with its
    documents, which come after the journal (SRE5). A client that goes away while it waits takes no place.
  - **Not limited:** `get_tax_period`, the period list and the home page.
  - **Texts:**

    | Code | Text | Next step |
    | --- | --- | --- |
    | `vat.reconciliation-busy` | The server is already reading as many VAT reconciliations as it can at once. / *Server loeb juba nii palju käibemaksu võrdlusi, kui korraga saab.* | Try again in a moment. / *Proovi hetke pärast uuesti.* |

| # | Given | When | Then |
| --- | --- | --- | --- |
| SRE9a | The November test data of slice-3 tax returns; KMD November filed (`manual`); then SI-9 to C dated 28 Nov, posted 10 Dec, 1 × 500.00 | KMD, 1–30 Nov 2026 | `Filed`, next `Amend`. `output-vat`: declared, booked and ledger 1017.00, filed 897.00, reconciles true. The report's `reconciles` is false, with one warning `vat.amendment-pending` (`periods[0]`, `count` 1). Before SI-9 it is true, without a warning |
| SRE9b | SRE9a; then the amendment; then SI-10 to C dated 27 Nov, posted 11 Dec, 1 × 100.00 | As SRE9a, after each | After the amendment: `Amended`, next `None`, filed 1017.00, true, no warning. After SI-10: `Amended`, next `Amend`, declared 1041.00, filed 1017.00, false, `vat.amendment-pending` (`count` 1) |
| SRE9c | KMD November filed through the electronic channel, no answer yet; then SI-9 | As SRE9a | `Filed`, next `None`, filed 897.00, declared 1017.00. False, `vat.amendment-pending` (`count` 1) |
| SRE9d | KMD November filed; then a sale at 0 % dated in November, posted in December | As SRE9a | Every check's filed equals its declared, and next is `Amend`. False, `vat.amendment-pending` |
| SRE9e | A filed period without a late document, whose return is computed otherwise now (the return's rules changed) | The return over that period | Next `Amend`. False, `vat.reconciliation-filed-differs` (`periods[0]`) |
| SRE9f | A return without checks (VD) | A range with periods | The periods without checks, no totals or accounts. False, `vat.reconciliation-no-checks` |
| SRE10a | A return that is monthly, and quarterly from 1 Aug 2026; 5.00 on the output tax account on 20 Nov that no document carries | June to December; then August to December | June, July, August, September and October–December; then August, September and October–December. The ledger difference of 5.00 shows in the October quarter, and there is no tax date difference; false |
| SRE10b | The same, quarterly from 1 July 2026 | June to December | June, July–September and October–December, with the 5.00 in the last |
| SRE10c | The same books; a return that is quarterly, and monthly from 1 Aug 2026 | June to December; then August to December | July–September, October, November and December; then October, November and December: August and September are in the July quarter, which starts before the range |
| SRE11a | One place, no wait. One reconciliation is being read, asked for by the route or by the tool | Another, by the route and by the tool: for the same company, for another company, and in another tenant | Each is refused at once with `vat.reconciliation-busy`, and none has read the journal. When the first one has ended, each is answered |
| SRE11b | Two places, no wait. Two reconciliations are being read | A third | Refused as in SRE11a |
| SRE11c | The default options. Two reconciliations are being read | A third | It waits, and has read nothing from the journal. When the two have ended, it is answered as they were |
| SRE11d | One place, a wait of 2 seconds. One reconciliation is being read, and does not end | Another | Refused as in SRE11a, after 2 seconds and not before |
| SRE11e | One place, no wait. One reconciliation is being read | An unknown return; `from` after `to`; more than 24 periods; a range without a period; a return without checks (VD) | 404, 400, 400 and 200, each as without the limit. The last is refused as in SRE11a |
| SRE11f | One place. One reconciliation is being read, and another waits | The first one fails, or its client goes away (the route's, the tool's) | The other is read then |
| SRE11g | One place. One reconciliation is being read, and others wait | The clients of those that wait go away, and then the first one's client | The next one is read at once |
| SRE11h | One place. One reconciliation has read the journal and is reading its documents, and another waits | — | The other is read only when the first has ended |
| SRE11i | One place, no wait. One reconciliation is being read | The period page, the period list and the home page | 200, each as without the limit |

## Errata to increment G (decided by the orchestrator, 22 Dec 2026)

From the test author's questions on the page of section 5 (#95). Each point follows the report pages' conventions
(reports-and-navigation-ui) unless it says why not.

- **SRG1 (place in the catalogue).** The entry is kind `vat-reconciliation`, without a code, right after *Aged payables*
  and before the saved definitions. *Balance confirmation* (J2) will stand between them. `ReportService` is given the
  installed modules (`ModuleCatalog`); without them there is no entry. It has no scope of its own: `GET /reports` needs
  `reporting.read`, like the page's own read. The sidebar and the palette do not change: the page belongs to *Reports*.
- **SRG2 (which return).** *Return* / *Deklaratsioon* offers the returns of `GET /vat/periods`, each once, in that list's
  order, by their names. The address's return is chosen, else the first one. That list does not say which returns have
  checks, so one without checks is offered too, and its answer says so (SRE9). With `returnCode`, `from` and `to` in the
  address the report does not wait for the list, and is shown also when the list cannot be read. A company without tax
  periods, and an address without a return: *No tax periods to file.* / *Esitamiseks pole maksuperioode.*, and nothing is
  asked.
- **SRG3 (opening the page).** As RN16 and RN17: the page runs when it opens, for the current month when the address names
  no dates, and writes `returnCode`, `from` and `to` to the address, in that order. `knownAt` and `dimension` are not sent
  (decisions 12 and 13).
- **SRG4 (the verdict)** stands above the table in a `role="status"` region, and is the server's `reconciles`:
  - true: *The return reconciles with the books.* / *Deklaratsioon klapib raamatupidamisega.*;
  - false: *It is not confirmed that the return reconciles with the books.* / *Pole kinnitatud, et deklaratsioon klapib
    raamatupidamisega.* It is true for a difference, and also when something was not compared.
  - When rows do not reconcile, their number follows: *Checks that do not reconcile: {count}.* / *Kontrolle, mis ei klapi:
    {count}.*
  - Then each warning once, in the server's order, in the UI language.
  - A body without `reconciles` is refused, never shown as either.
- **SRG5 (rows).** The columns are SR71's captions in their order, *Period* to *Reconciles*. Every row states its period,
  so a row can be read alone. A period without checks has one row, with its period and status.
  - The mark is a word, never colour alone: *Yes* / *Jah*, *No* / *Ei*. A check that reconciles while its ledger is unknown
    was compared in part, so it says *Yes, without the ledger* / *Jah, pearaamatuta*.
  - *Status* is the period page's (*Open*, *Filed*, *Amended*), with *Amendment due* / *Vajab parandamist* for a period
    that a warning names (`periods[i]`).
  - The totals rows are labelled *Total* / *Kokku* and the check. They have no differences, allowance or mark: the server
    sends none, and the page computes no amount.
  - The accounts section is a table *Movement on the tax accounts* / *Liikumine maksukontodel*: *Check*, *Accounts*,
    *Opening balance*, *Movement*, *Settlements*, *Closing balance*, *Ledger*, *Tax date difference*. It is left out
    without accounts, and the first table without periods.
- **SRG6 (links).**
  - A warning that names a period links to that period.
  - A check's accounts link to the G/L detail from the first period's start to the last period's end, not over the
    request's dates: the opening and closing balances are those of the periods (SR63, SR67).
  - A ledger difference that is not zero links to the G/L detail of the check's accounts over its own period. A box
    difference that is not zero links to its period, whose page explains the boxes. A link's accessible name holds the
    amount shown. A zero is no link.
  - The G/L detail is by posting date and the ledger side by tax date, so an entry can be outside the linked range; the
    tax date difference tells how much.
- **SRG7 (a busy server, SRE11).** The page shows the refusal's text and *Try again in {seconds} seconds.* / *Proovi uuesti
  {seconds} sekundi pärast.*, from `Retry-After`; without that header, the text's own next step. It does not ask again by
  itself: *Run* does, with the same parameters. `ReportRequestError` carries the seconds, and the host's CORS policy
  exposes `Retry-After`, since a browser hides it from the web app otherwise.
- **SRG8 (a long read).** While it waits the page shows *Loading…* / *Laadimine…* in a `role="status"` region, and no
  earlier figures, verdict, *Print* or *Download CSV*. Leaving the page or a new *Run* cancels the request, and a late
  answer is not shown. The focus stays where it was: on *Run*, or in the field where Enter was pressed.
- **SRG9 (not available, SR73).** A 404 without `vat.return-unknown` or `company.not-found` means the server has no such
  read: the page says so as for an unknown report. `vat.return-unknown` is a refusal and shows its text; the person can
  choose another return.
- **SRG10 (print and CSV, SR117).**
  - The page states the return's name and the range outside the form, since the printout leaves the form out. The verdict
    and the warnings are printed.
  - The file's fields are the shown ones. Its period is one field, `2026-11-01 – 2026-11-30`, in both languages; an
    amendment due follows the status in brackets, *Filed (Amendment due)*.
  - The accounts lines come after a header line of their own captions. Every line has as many fields as the first header;
    the missing ones are empty.
- **SRG11 (a narrow window).** At 320 px the tables scroll in their own boxes, and the page does not scroll sideways.

| # | Given | When | Then |
| --- | --- | --- | --- |
| SRG4a | SR60; SR64; SRE9a; SRE9e; SRE9f; a range without a period | The page, in en and in et | The verdict is the false one, never the true one. The reasons: one check; `vat.reconciliation-unavailable`; `vat.amendment-pending`; `vat.reconciliation-filed-differs`; `vat.reconciliation-no-checks`; `vat.reconciliation-no-period` |
| SRG4b | Every check reconciles, `reconciles` is false and there is no warning | The page | The false verdict |
| SRG6a | SR60 | November `output-vat`'s ledger difference 10.00; the accounts 2410, 2411 | `/reports/gl-detail?from=2026-11-01&to=2026-11-30&accounts=2410,2411`; the same over 1 Nov – 31 Dec |
| SRG6b | SR63 (from 15 Nov) | The accounts 2410, 2411 | The G/L detail from 1 Dec to 31 Dec |
| SRG7a | Both places taken, `Retry-After: 10` | The page; then *Run* | The refusal with *Try again in 10 seconds.*, no figures, one request; then a second request, and its answer |

## Errata to other specs and to code

These land with the increment named:
- **reports-and-navigation-ui RN1.** The catalogue list grows as SR115 says; each increment that adds an entry (B, E,
  G, I, J2) updates RN1.
- **reports-and-navigation-ui RN2.** "After the standard six by code" becomes "after the standard entries (SR115) by
  code": with every module installed there are eleven (B, E, G, I, J2, with RN1).
- **reports-and-navigation-ui RN10.** The list of links grows in SR115's order, each with its increment:
  - *Cash flow statement* → `/reports/run/CF`, after *Income statement* (E);
  - *Journal listing* → `/reports/journal`, after *G/L detail* (B);
  - after *Aged payables*: *Balance confirmation* → `/reports/balance-confirmation` (J2), *VAT reconciliation* →
    `/reports/vat-reconciliation` (G) and *Project profitability* → `/reports/project-profitability` (I).
- **slice-4/reporting R4 and R7.** `CF` joins the reserved codes of R4 (E). R7's selector forms gain `cashflow:<Class>`,
  allowed only in the `Accounts` rows of a definition whose coverage is `None`, and rows take an optional `measure`
  (D).
- **The G/L detail's `accounts` hint** (code). `GlDetailQuery.Accounts` reads "An account selector (as in a report
  row)". It becomes "An account selector, as in a report row, except `cashflow:`" (D), and the generated reference
  follows.
- **annual-report** (code and spec). `AnnualReportDefinitionCheck` refuses a default-mapping selector that does not
  parse, `cashflow:` included (`report-definition.selector-invalid`, `defaultMapping[i].selector`), so the definition
  gives no report. Until now `AnnualReportDefinition.DefaultLine` skipped such a selector (D).
- **auto-pack-updates.** Its table of builder methods gains the two guarded account steps of decision 4, both
  Modifying. Its table of the steps the shipped packs declare gains EE version 23 (C):
  `account-update:1700:cash-flow-class`, `account-update:1790:cash-flow-class`,
  `account-update:2000:cash-flow-class`, `account-update:2500:cash-flow-class`, `account-update:1000:cash` and
  `account-update:1020:cash`, each Modifying, with no `Requires`.
- **home-key-figures decision 6.** The EE pack now marks 1000 and 1020 as cash (C), so the home page's money in bank
  and cash includes *Kassa* once the pack update is confirmed.
- **dimensions-daily-use I14** (PR #827). The journal listing's lines join the reads that carry a line's set values
  (decision 2), whichever of A2 and I14 lands second.
- **The kernel schema** (code). A1's schema step drops `journal_entry_date (company, posting_date)`, which
  `journal_entry_date_id (company, posting_date, id)` covers (decision 2).

## Questions for Villem

1. **The balance confirmation as a document: in release 1, or later as the documents table says?** The design doc
   contradicted itself. The reporting table had customer and vendor balance confirmations in the release-1 set,
   "rendered through document output". The documents table lists the *balance confirmation* document type under
   "Later" (releases 2–3). This spec builds the read, a printable page and the link from the aged report either way.
   The answer only decides whether a follow-up issue joins release 1. That issue would add a new document type in the
   documents module, with a PDF, a number, email and a stored snapshot, in one or two increments.
   *Recommendation:* keep the document for later, as the documents table says. In release 1 an auditor's confirmation
   request is answered with the printed page or the read over MCP, and release 1's document work stays on the types
   its documents table lists.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   release 1 has the balance confirmation as a read and a printable page. The PDF document comes later, as the design
   doc's documents table says; its reporting table is corrected to match.
2. **The cash flow statement: the management cash flow (C–E) in release 1, and the statutory XBRL cash flow in
   release 2?** On 14 Dec 2026 Villem decided annual-report Q3 as recommended: "release 1: primary statements;
   numeric notes and cash flow in release 2". The design doc now says, under *XBRL annual report*: "Numeric notes and
   the cash flow statement come in release 2". The design doc's report table and #95 list the indirect cash flow in
   the release-1 report set. But annual-report.md ties its deferred statement to "a cash-flow class per account",
   which is increment C here. So the decision can be read two ways: only the XBRL statement waits, or all cash flow
   work does (decision 8).
   *Recommendation:* yes. Build the management `CF` (C–E) in release 1, and the statutory XBRL cash flow in release 2
   on top of C's classes. The management report answers a release-1 question (where did the cash go) from data
   release 1 already has, and the XBRL statement later reuses its classes. If the answer is no, C–E
   move to release 2, and nothing else in this spec depends on them.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   the management cash flow (C–E) is built in release 1, and the XBRL cash flow stays in release 2. Villem's decision
   of 14 Dec is about the annual report file, and the design doc's report table lists the management report. **Villem
   is asked to check this reading.** C–E do not wait for it.
3. **Project costs posted in the G/L: do they count in project profitability's margin?** The design doc builds
   project profitability from "Journal with the project dimension, time ledger, WIP". Purchase lines carry dimension
   values, as do general journal and bank lines. A subcontractor's invoice posted to an expense account under the
   project's value is a project cost that the time ledger does not hold. Counting it has two risks:
   - a cost recorded both as a purchase line under the project and as a billable expense entry counts twice;
   - a value that also tags costs outside projects (a department, SR92) adds them.

   *Recommendation:* cost = time-ledger cost plus the G/L cost under the project's identifying value, a dimension
   value of the project that no other project of the company carries (decision 10). A project without such a value
   shows time-ledger cost only, flagged (`glCostIncluded` false). The `glCost` column is shown in every case, beside
   `expenseCost`, so a double count is visible. H builds this now: the column and the flag are needed whatever the
   answer. If the answer is no, `cost` leaves the G/L cost out, `glCostIncluded` is always false, and only SR97's
   cost and margin change. A company setting that names the project dimension would be a later refinement.

   **Decision** (decided by the decision lead on Villem's delegation, 22 Dec 2026, open to Villem's review; [comment on #194](https://github.com/integrated-ee/newday-erp/issues/194#issuecomment-7948927507)):
   the G/L cost counts in project margin, as recommended, with its own column and flag. A subcontractor's invoice is a
   real project cost, and a double count stays visible.
