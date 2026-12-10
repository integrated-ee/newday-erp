# Slice 4 — reporting framework and the first standard reports

**Goal.** A company reads its books: a trial balance, the G/L detail, an income statement, a balance sheet and aged
receivables and payables, each from a report *definition* that is data (not code per report), on two time axes
(posting date and "as known at"), with every number explainable down to the journal lines behind it.

**Status.** Draft by the reporting test author, 1 Dec 2026 (night brief, #194 item 84). Agents build from it; Villem
reviews afterwards.

**Issues:** #88 (reporting framework: definitions, two time axes, explain per cell; coverage check) and the first
part of #95 (trial balance, G/L detail, income statement, balance sheet, aged receivables and payables). Cash flow,
KMD/VAT reconciliation, project profitability and balance confirmations stay open on #95.

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** result,
records or a typed error (`code`, field). Amounts in EUR, journal amounts debit positive. Every command scenario is
also simulated: the simulation returns exactly what execute saves and writes nothing (K3).

## Model

- **Module.** `NewDay.Modules.Reporting` (module `reporting`, core, country-neutral). It reads finance (accounts,
  fiscal years, global dimensions) and payments (open items) through their public types; they do not know it.
- **Definition** (versioned record `reporting.definition/{company}:{code}`, saved by `reporting.define-report`; the
  first save is version 1, each later save of the same code the next version). Fields: code, name (English, plus translations by language code, e.g. `et`),
  rows, columns, coverage (`None`, `BalanceSheet`, `IncomeStatement`, `All`) and an optional balance check formula.
  - **Rows**: code, label (+ translations), type `Heading` | `Accounts` | `Total` | `Formula`, account selector (account
    rows only), formula (total and formula rows only), flip sign, hide when zero, expand by account, optional
    dimension filter.
  - **Account selector**: comma-separated items: an account (`2410`), an inclusive ordinal range (`1000..1999`), a
    prefix (`24*`), a category (`category:Asset`, case-insensitive) or `*`. It picks accounts of the company's chart.
  - **Columns**: code, label (+ translations), type `Balance` | `OpeningBalance` | `NetChange` | `Debit` | `Credit` |
    `Formula`, period `Current` | `PriorYear` | `YearToDate`, formula (formula columns only), optional dimension
    filter, and (from #71, `docs/specs/year-end-close.md`) `closingEntries` `Include` (default) | `Exclude`:
    whether the column's amounts count closing entries.
  - **Formulas**: numbers, row codes (in row formulas) or column codes (in column formulas), `+ - * /`, unary minus,
    parentheses, `sum(A..B)` (every non-heading row from A to B in definition order), `sum(A, B, ...)`, `abs(x)` and
    `divnz(a, b)` (a / b, or 0 when b is 0). Not Turing-complete: no variables, no conditions, no recursion. `/` by
    zero makes the cell empty (null), and an empty operand makes the result empty. Results are rounded at the end to
    the base currency's precision, half away from zero.
  - Row and column codes: 1–20 characters, uppercase letters, digits and `_`, starting with a letter. Report codes:
    1–20 characters, uppercase letters, digits, `-` and `_`.
- **Standard reports** `TB`, `IS`, `BS` are built-in definitions every company has (reserved codes), by account
  category, so the core needs no country content:

  | Code | Rows | Columns |
  | --- | --- | --- |
  | `TB` | `ACCOUNTS` "Total": Accounts `*`, expand by account | `OPENING` OpeningBalance, `DEBIT` Debit, `CREDIT` Credit, `NET` NetChange, `CLOSING` Balance (all Current) |
  | `IS` | `INCOME` "Income": `category:Income`, flip, expand; `EXPENSES` "Expenses": `category:Expense`, expand; `RESULT` "Result for the period": Total `INCOME - EXPENSES` | `PERIOD` NetChange Current, `YTD` NetChange YearToDate (both `closingEntries: Exclude`, #71) |
  | `BS` | `ASSETS`: `category:Asset`, expand; `LIABILITIES`: `category:Liability`, flip, expand; `EQUITY`: `category:Equity`, flip, expand; `RESULT` "Result": `category:Income,category:Expense`, flip; `LIAB_EQUITY` "Liabilities and equity": Total `LIABILITIES + EQUITY + RESULT`. Coverage `BalanceSheet`, balance check `ASSETS - LIAB_EQUITY` | `BALANCE` Balance Current, `PRIOR` Balance PriorYear |

- **Running** (`ReportService`, a read; never a command): parameters are the period (`from`, optional: the first day
  of the fiscal year containing `to`; `to`), `knownAt` (optional) and global dimension filters. A cell's period:
  `Current` = [from, to]; `PriorYear` = [from − 1 year, to − 1 year]; `YearToDate` = [first day of the fiscal year
  containing to, to]. `Balance` takes every line posted on or before the period's last day, `OpeningBalance` every
  line before its first day, `NetChange` the lines within it, `Debit` the positive lines within it, `Credit` minus the
  negative lines within it. Only primary-ledger lines count. Flip sign negates every amount cell of the row (and of its
  expanded account rows); formulas use the amounts as shown. Where a formula column meets a formula row, the column's
  formula wins.
- **Result rows**: definition order; an expanded row first lists one row per picked account with at least one
  non-zero cell (code `{row}:{account}`, label the account's name, `account` and `parent` set; ordinal account order),
  then the row itself with the total of every picked account. A heading has no cells. A hide-when-zero row whose
  cells are all zero or empty is left out (formulas can still use it).
- **Two time axes.** The period axis is the posting date. The second axis, `knownAt`, keeps only entries whose command
  committed at or before that instant (the commit time explain shows for the command), so "March as it stood at
  close" is reproducible after corrections. Every result states `journalPosition`: the highest journal entry sequence
  committed by `knownAt` (or so far), whatever the filters. "Known at" is the commit **timestamp** of the command,
  not an event position as the design doc's "as-of axis" says (ADR 0019 states the departure; review of #88).
- **One consistent read per run** (review of #88). A run without `knownAt` fixes its read instant from the server's
  clock when it starts; the result's `knownAt` and every cell's query carry it, so explaining a cell later gives the
  cell's amount even after later postings. Every read of a run, and every page of one G/L detail (the cursor carries
  the instant), reads at that instant; on PostgreSQL a run's reads share one REPEATABLE READ transaction. An explicit
  `knownAt` (run, preview, G/L detail) must be at least 5 seconds before now: a command is stamped before it commits,
  so a more recent instant could still gain entries. Explaining a cell accepts the instant on its query.
- **Limits** (review of #88: a 4,000-character nested formula overflowed the stack). A formula has at most 1,000
  characters, 500 tokens (a number, a code, an operator, a bracket, a comma or `..` is one token; whitespace is
  none) and 32 levels of nesting (each open bracket, function bracket and unary minus adds a level); a definition has
  at most 500 rows and 50 columns; a formula depends on a chain of at most 32 formulas (a formula naming only
  account rows, or only non-formula columns, is 1 deep). Dates in requests are from 1 Jan 1900; aged bucket bounds
  are at most 36,500 days. These checks come before any other check of the same request.
- **Explain from every cell.** Every cell carries its query: the cell (row, column), measure (`Net`, `Debit`,
  `Credit`, or `Formula`), the picked accounts, the posting date range, `knownAt`, the dimension filters (run, row and
  column together), the sign flip, and for a formula cell its operand cells. `ExplainCellAsync` turns an amount cell's
  query into its total per account and its journal lines; each line's `(sequence, index)` is a kernel journal line
  target, which explain follows on to the command, actor and evidence. A formula cell explains to its operands, which
  are cells of the same result.
- **Coverage check.** With coverage set, every account of the covered categories must be picked by exactly one
  account row (`Total` and `Formula` rows map nothing). `reporting.define-report` refuses otherwise; a run lists
  accounts created later in `checks.unmappedAccounts` (a queue item for them comes later).
- **Preview.** `PreviewAsync` runs an unsaved definition (simulating a definition): its output on current data, the
  unmapped accounts and the balance check, saving nothing. It refuses a malformed definition with the same errors as
  `reporting.define-report`; coverage gaps are listed, not refused.
- **G/L detail**: per account (ordinal), the opening balance, the period's lines (posting date, then sequence, then
  index) with a running balance, debit and credit totals and the closing balance; paged by lines (`limit`, opaque
  `next` cursor); accounts without lines in the period but with a non-zero opening or closing balance are listed with
  no lines. Same `knownAt` and dimension filters as reports.
- **Aged receivables and payables**: from the payments open items. Receivables are items of parties of kind
  `customer`; payables every other party kind. At an as-of date D an item counts when posted on or before D and not
  reversed on or before D; what is open of it is its original amount minus its settlements dated on or before D that
  were not unapplied on or before D (item currency and base currency). Days overdue = D − due date (0 when not due);
  buckets "not due", then one per bound (default 30, 60, 90: `1-30`, `31-60`, `61-90`, `over-90`). Amounts are owed
  positive (payables negated). Each control account of the kind's items posted on or before D is reconciled: ledger balance at D
  (owed positive) against the sum of the listed items.

Test data, the **framework chart** (no country pack): company Demo, EUR, fiscal year 2026 (and 2025 where a scenario
needs it), accounts 1000 Bank, 1200 Receivables (Asset); 2100 Payables, 2410 VAT payable (Liability); 2900 Share
capital (Equity); 3000 Revenue, 3100 Other income (Income); 4000 Purchases, 4100 Salaries (Expense). Dimension `DEPT`
(values `SALES`, `ADMIN`) is global dimension 1; dimension `PROJ` (value `P1`) is not global. Entries (a test posting
module; one command each, committed 1 May 2026 09:01, 09:02, ... UTC):

| Entry | Date | Document | Lines |
| --- | --- | --- | --- |
| E1 | 5 Jan | CAP-1 | 1000 +2500.00, 2900 −2500.00 |
| E2 | 10 Mar | INV-1 | 1200 +1240.00 (party customer C), 3000 −1000.00 (DEPT SALES), 2410 −240.00 |
| E3 | 20 Mar | BILL-1 | 4000 +300.00 (DEPT ADMIN), 2100 −300.00 |
| E4 | 2 Apr | PAY-1 | 1000 +1240.00, 1200 −1240.00 (party C) |
| E5 | 15 Apr | SAL-1 | 4100 +800.00 (DEPT ADMIN), 1000 −800.00 |

## 1. Definitions

| # | Given | When | Then |
| --- | --- | --- | --- |
| R1 | Framework chart | `reporting.define-report` `PL` (rows `REV` `3*` flip, `EXP` `4*`, `NET` Formula `REV - EXP`; column `P` NetChange) | Record `reporting.definition/{company}:PL` version 1 with exactly the definition; the simulation previews version 1 and saves nothing |
| R2 | R1 | Define `PL` again with another name | Version 2; version 1 is unchanged in the record's history |
| R3 | R1 committed | The same command again (same command id) | A duplicate: one version |
| R4 | — | Code `pl`, empty, 21 characters or `P L` | Refused `report-definition.code-invalid` (`code`); code `TB`, `IS` or `BS` → `report-definition.code-reserved` (`code`); empty name → `report-definition.name-required` (`name`) |
| R5 | — | No rows / no columns | Refused `report-definition.no-rows` (`rows`) / `report-definition.no-columns` (`columns`) |
| R6 | — | Row code `1A`, `a`, `A-B`; column code `C 1` | Refused `report-definition.line-code-invalid` (`rows[i].code` / `columns[i].code`); two rows `REV` → `report-definition.duplicate-code` (`rows[1].code`); two columns `P` → same (`columns[1].code`) |
| R7 | — | Account row without selector; selectors `1000...1999`, `1999..1000`, `category:Assets`, `10 00`, `,` | Refused `report-definition.selector-invalid` (`rows[i].accounts`); a selector on a formula or heading row → same |
| R8 | — | Formula row without formula; formulas `REV -`, `(REV`, `REV EXP`, `sum(REV..)`, `max(REV)`; a formula on an account row; a formula column without formula | Refused `report-definition.formula-invalid` (`rows[i].formula` / `columns[i].formula`) |
| R9 | — | Row formula `REV - XYZ`; a formula naming a heading row; column formula `P - Q` without column `Q` | Refused `report-definition.formula-unknown-code` (`rows[i].formula` / `columns[i].formula`) |
| R10 | — | `A` = `B + 1`, `B` = `A * 2`; `A` = `A` | Refused `report-definition.formula-circular` (`rows[i].formula` of a row in the circle) |
| R11 | Framework chart | Coverage `BalanceSheet` with rows `1000..1999`, `2100..2499` (no 2900) | Refused `report-definition.account-not-covered` (`rows`, argument `account` 2900); rows `1*`, `1200`, ... → `report-definition.account-covered-twice` (`rows[1].accounts`, account 1200). Coverage `IncomeStatement` ignores balance sheet accounts; `All` needs every account |
| R12 | R11 corrected (rows `1*`, `2*`), saved | Accounts 1300 and 5000 (Asset) created; run | `checks.unmappedAccounts` = [5000]; 1300 is covered by `1*` and is not listed |
| R13 | — | Row or column dimension filter `NOPE=X` / `PROJ=P1` (not global) | Refused `report.dimension-not-found` / `report.dimension-not-global` (`rows[i].dimension.dimension` / `columns[i].dimension.dimension`) |
| R14 | — | Each limit at its bound, then one over: formula of 1,000 / 1,001 characters; 500 / 501 tokens; 32 / 33 levels of brackets, of unary minus, of `abs(`, of `(-` pairs (16 / 17); 500 / 501 rows; 50 / 51 columns; a chain of 32 / 33 formula rows (`F1 = REV`, `Fk = Fk-1`) or formula columns; a formula nested 2,000 and 100,000 deep | At the bound: saved, previewed, and the 32-deep chain computes (`F32` March −1000.00). Over it: refused `report-definition.formula-invalid` (`rows[i].formula` / `columns[i].formula`), `report-definition.too-many-rows` (`rows`), `report-definition.too-many-columns` (`columns`), `report-definition.formula-too-deep` (`rows[33].formula` / `columns[33].formula`); a preview refuses with the same errors; the process keeps running |

## 2. Running statements

| # | Given | When | Then |
| --- | --- | --- | --- |
| R20 | E1–E5 | `TB` 1–31 Mar 2026 | Rows (opening, debit, credit, net, closing): `ACCOUNTS:1000` Bank 2500.00, 0, 0, 0, 2500.00; `:1200` 0, 1240.00, 0, 1240.00, 1240.00; `:2100` 0, 0, 300.00, −300.00, −300.00; `:2410` 0, 0, 240.00, −240.00, −240.00; `:2900` −2500.00, 0, 0, 0, −2500.00; `:3000` 0, 0, 1000.00, −1000.00, −1000.00; `:4000` 0, 300.00, 0, 300.00, 300.00; `ACCOUNTS` 0, 1540.00, 1540.00, 0, 0. No rows for 3100 and 4100. Columns resolve to (–, 28 Feb), (1 Mar, 31 Mar) ×3, (–, 31 Mar) |
| R21 | E1–E5 | `IS` 1–30 Apr | (period, YTD): `INCOME:3000` 0, 1000.00; `INCOME` 0, 1000.00; `EXPENSES:4000` 0, 300.00; `EXPENSES:4100` 800.00, 800.00; `EXPENSES` 800.00, 1100.00; `RESULT` −800.00, −100.00; YTD column from 1 Jan |
| R22 | E1–E5 | `BS` to 30 Apr (from left out) | `ASSETS:1000` 2940.00 (no row for 1200: zero); `ASSETS` 2940.00; `LIABILITIES:2100` 300.00, `:2410` 240.00, `LIABILITIES` 540.00; `EQUITY:2900` 2500.00; `EQUITY` 2500.00; `RESULT` −100.00; `LIAB_EQUITY` 2940.00; prior year all 0; `checks.unbalancedColumns` empty; result `from` = 1 Jan 2026 |
| R23 | R21, R22 | — | The balance sheet's `RESULT` equals the income statement's YTD `RESULT` (year result reconciles) |
| R24 | Fiscal year 2025 open; E0 30 Jun 2025 `OTH-1` 1000 +100.00 / 3100 −100.00; E1–E5; E6 15 Jun 2026 `INV-2` 1200 +500.00 / 3000 −500.00 | Definition `CMP`: row `INC` `category:Income` flip expand; columns `CUR` NetChange, `PY` NetChange PriorYear, `VAR` `CUR - PY`, `PCT` `divnz(CUR - PY, PY) * 100`, `RAW` `VAR / PY`; run 1–30 Jun 2026 | `INC:3000` 500.00, 0, 500.00, 0, empty; `INC:3100` 0, 100.00, −100.00, −100.00, −1.00; `INC` 500.00, 100.00, 400.00, 400.00, 4.00; column `PY` resolves to 1–30 Jun 2025 |
| R25 | E1–E5 | Definition `OPT`: `H1` Heading; `SAL` `3000..3999` flip; `OTH` `3100` flip hide-zero; `EXP` `4*`; `NET` `SAL - EXP`; `ABSNET` `abs(NET)`; `SUMALL` `sum(SAL..EXP)`; `HALF` `(SAL - EXP) * 2 / 4`; `RND` `SAL / 400 * 3.33`; column `P` NetChange; run March, then April | March: `H1` no cells, `SAL` 1000.00, no `OTH` row, `EXP` 300.00, `NET` 700.00, `ABSNET` 700.00, `SUMALL` 1300.00, `HALF` 350.00, `RND` 8.33 (8.325 half away from zero). April: `SAL` 0, `EXP` 800.00, `NET` −800.00, `ABSNET` 800.00, `SUMALL` 800.00 |
| R26 | E1–E5 | `TB` March with `DEPT=ADMIN` | Only `ACCOUNTS:4000` (debit 300.00, closing 300.00) and `ACCOUNTS` (300.00): the filter keeps only lines with that value, so a filtered trial balance need not balance |
| R27 | E1–E5 | Definition `DEPTS`: rows `REV` `category:Income` flip, `EXP` `category:Expense`, `EXPADMIN` `category:Expense` with `DEPT=ADMIN`; columns `ALL`, `SALES` (`DEPT=SALES`), `ADMIN` (`DEPT=ADMIN`), all NetChange; run 1 Jan–30 Apr | `REV` 1000.00, 1000.00, 0; `EXP` 1100.00, 0, 1100.00; `EXPADMIN` 1100.00, 0, 1100.00 (row and column filters both apply) |
| R28 | — | Run code `NOPE`; from after to; dimension `NOPE=X`, `PROJ=P1`, `DEPT=NOPE`; a run without from, or `IS`, with `to` in 2030 (no fiscal year) | `ReportException` `report.not-found` (`code`); `report.period-invalid` (`from`); `report.dimension-not-found` (`dimensions[0].dimension`); `report.dimension-not-global` (same); `report.dimension-value-not-found` (`dimensions[0].value`); `report.no-fiscal-year` (`to`). From or to before 1 Jan 1900 (run, G/L detail) → `report.period-invalid` (`from` / `to`); 1 Jan 1900 is fine. A null entry in the dimension filters → `report.dimension-not-found` (`dimensions[i]`) |
| R29 | E1–E5 | `PreviewAsync` of R1's `PL` (not saved), March; then define it and run it | Preview: `REV` 1000.00, `EXP` 300.00, `NET` 700.00, version 0, nothing saved; the saved run gives the same rows with version 1. A preview of a malformed definition → `ReportException` with the R4–R10 errors; a preview with coverage `All` and rows `1*`, `2*` lists 3000, 3100, 4000, 4100 as unmapped instead of refusing |
| R30 | R1 v1 saved, then v2 with `EXP` `4000` only | Run `PL` April | `EXP` 0 (4100 not picked), version 2 |
| R31 | E1–E5 | Definition `CHK`: `A` `1*`, `L` `2*` flip, balance check `A - L`; run to 30 Apr | `checks.unbalancedColumns` = [the column]: equity and the result are missing |

## 3. Two time axes

E1–E5 commit on 1 May 2026 at 09:01–09:05 UTC. On 10 May at 12:00 the reversal of E2 (10 Mar, `INV-1`, every line
negated) commits, and at 12:01 the corrected E2b (10 Mar, `INV-1`: 1200 +1116.00, 3000 −900.00, 2410 −216.00).

| # | Given | When | Then |
| --- | --- | --- | --- |
| R40 | The above | `TB` March known at 1 May 10:00 UTC | As R20; `journalPosition` = E5's sequence |
| R41 | The above | `TB` March (now) | `:1200` debit 2356.00, credit 1240.00, closing 1116.00; `:3000` debit 1000.00, credit 1900.00, closing −900.00; `:2410` closing −216.00; `journalPosition` = E2b's sequence |
| R42 | The above | Known at exactly E3's commit time; one tick before | E3 counts (`:4000` 300.00); one tick earlier it does not (no `:4000` row) |
| R43 | The above | Known at 1 Jan 2026 (before every commit) | Only the `ACCOUNTS` row, all zero; `journalPosition` 0 |
| R44 | The above | Known at 1 May 10:00 given as 13:00 +03:00 | The same result (instants compare, not clock text) |
| R45 | E1–E5 | `TB` March without `knownAt` | The result's `knownAt` is the run's read instant (the server clock at the start of the run), and every cell's query carries it |
| R46 | E1–E5; during the run, after its first journal read, postings of 100.00 on 15 Feb and 10.00 on 15 Mar on 1000 commit (PostgreSQL: another writer keeps committing entries stamped an hour earlier) | `TB` March; `BS` to 31 Mar | Every account row: closing = opening + net, net = debit − credit; 1000 shows 2500.00 (none of the later postings); the balance sheet balances with assets 3740.00 |
| R47 | `TB` March run, then a posting on 15 Mar committed | Explain (`ACCOUNTS:1000`, `CLOSING`), (`ACCOUNTS:3000`, `CREDIT`), (`ACCOUNTS`, `DEBIT`) | Each explanation equals its cell and lists none of the later lines; explaining a cell of a run just made is not refused as too recent |
| R48 | — | Run, preview or G/L detail with `knownAt` now, 2 seconds ago, or an hour ahead; one minute ago | Refused `report.known-at-too-recent` (`knownAt`); one minute ago runs |

## 4. Explain from every cell

| # | Given | When | Then |
| --- | --- | --- | --- |
| R50 | E1–E5, `TB` March | Explain cell (`ACCOUNTS:1200`, `CLOSING`) | Query: measure Net, accounts [1200], from null, to 31 Mar, no flip, no operands. Explanation 1240.00: account 1200 Receivables 1240.00; one line, E2's line 0 (10 Mar, `INV-1`, 1240.00, party C). Kernel explain of that line names the command `testjournal.post` and actor `test-user` |
| R51 | `IS` April | Explain (`INCOME`, `YTD`) | Accounts [3000, 3100]; from 1 Jan; flip; amount 1000.00; account totals [3000 −1000.00] (3100 has no lines); one line, E2 line 1 |
| R52 | `IS` April | (`RESULT`, `YTD`) | Measure Formula, no accounts, operands (`INCOME`, `YTD`), (`EXPENSES`, `YTD`); their amounts 1000.00 and 1100.00 give −100.00. Explaining it → `ArgumentException` |
| R53 | Section 3 data, `TB` March now | (`ACCOUNTS:1200`, `DEBIT`) and (`ACCOUNTS:1200`, `CREDIT`) | Debit 2356.00 from E2's and E2b's lines only; credit 1240.00 from the reversal's line only |
| R54 | `TB` March with `DEPT=ADMIN` | (`ACCOUNTS:4000`, `CLOSING`) | Query carries `DEPT=ADMIN`; one line (E3 line 0) |
| R55 | `TB` March | (`ACCOUNTS`, `DEBIT`) with at most 1 line | Amount 1540.00, two account totals, one line listed, truncated |
| R56 | Section 3 data, `TB` March known at 1 May 10:00 | (`ACCOUNTS:1200`, `CLOSING`) | Only E2's line; the reversal and E2b are not listed |

## 5. G/L detail

| # | Given | When | Then |
| --- | --- | --- | --- |
| R60 | E1–E5 | G/L detail 1 Mar–30 Apr, accounts `1000..1999` | 1000 Bank: opening 2500.00; lines 2 Apr `PAY-1` +1240.00 (balance 3740.00), 15 Apr `SAL-1` −800.00 (2940.00); debit 1240.00, credit 800.00, closing 2940.00. 1200: opening 0; 10 Mar `INV-1` +1240.00 (1240.00, party C), 2 Apr −1240.00 (0); closing 0 |
| R61 | E1–E5 | G/L detail March, every account | 1000 listed with opening and closing 2500.00 and no lines; no 3100, 4100 |
| R62 | E1–E5 | Pages of 1 line, then 2, then 500 | The pages' lines, per account, in order, are exactly the single page's; every page carries the same account totals; the running balance continues across pages; the last page's `next` is null |
| R63 | Section 3 data | G/L detail March for 1200 known at 1 May 10:00 | One line (E2); closing 1240.00 |
| R64 | — | From after to; limit 0 or 5001; cursor `garbage` | `report.period-invalid` (`from`); `report.page-invalid` (`limit` / `after`) |
| R65 | E1–E5; page 1 of the G/L detail for 1000 (1 Jan–30 Apr, 1 line a page) read; then postings in February and March committed | The remaining pages | Every page states closing 2940.00; the lines are CAP-1, PAY-1, SAL-1 only and the last running balance is 2940.00 (the cursor reads at page 1's instant). On PostgreSQL pages of 1 and 2 lines give exactly the single page's 11 lines (the keyset query) |

## 6. Aged receivables and payables

Estonian pack (test data only), payments installed. Customers C "Acme OÜ" and D "Beta AS" (14 days), vendor V
"Tarnija AS" (14 days). SI-1 C 434.00 posted 5 Nov 2026 (due 19 Nov); SI-2 D 124.00 posted 1 Sep (due 15 Sep); SI-3
C 124.00 posted 25 Nov (due 9 Dec); PR-1 C 200.00 on 10 Nov applying SI-1; PI-1 V 1000.00 posted 5 Nov (due 19 Nov);
PM-1 V 400.00 on 12 Nov applying PI-1.

| # | Given | When | Then |
| --- | --- | --- | --- |
| R70 | The above | Aged receivables as of 30 Nov | Buckets `not-due`, `1-30`, `31-60`, `61-90`, `over-90`. Acme OÜ: [124.00, 234.00, 0, 0, 0], total 358.00, items SI-1 (234.00, 11 days, bucket 1), SI-3 (124.00, 0 days, bucket 0); Beta AS: [0, 0, 0, 124.00, 0] (SI-2, 76 days). Totals [124.00, 234.00, 0, 124.00, 0], total 482.00. Control 1200: ledger 482.00, aged 482.00, difference 0 |
| R71 | The above | As of 9 Nov | Acme OÜ: SI-1 434.00 not due (PR-1 and SI-3 are later); Beta AS: SI-2 bucket `31-60` (55 days); total 558.00 = ledger 1200 at 9 Nov |
| R72 | The above | As of 19 Nov / 20 Nov; as of 15 Oct / 16 Oct | SI-1 not due on its due date, `1-30` a day later; SI-2 30 days in `1-30`, 31 days in `31-60` |
| R73 | The above; the PR-1 settlement unapplied on 20 Nov | As of 15 Nov; as of 25 Nov | 15 Nov: SI-1 open 234.00, PR-1 not listed. 25 Nov: SI-1 434.00 and PR-1 −200.00 (due 10 Nov, 15 days, bucket 1), Acme OÜ bucket `1-30` 234.00; ledger still reconciles |
| R74 | The above | Aged payables as of 30 Nov | Tarnija AS: PI-1 600.00 owed, bucket `1-30`; control 2100: ledger 600.00 (−(−600.00)), difference 0 |
| R75 | USD at 0.92 from 1 Nov, 0.95 from 20 Nov; SI-4 D 124.00 USD posted 5 Nov (114.08); 62.00 USD received from D on 20 Nov applying SI-4 | Aged receivables as of 30 Nov | SI-4: currency USD, remaining 62.00, base 57.04; the realised gain 1.86 on 1200 keeps the ledger equal to the aged total (difference 0) |
| R76 | The above | Buckets [15, 45] | Buckets `not-due`, `1-15`, `16-45`, `over-45`; SI-1 in `1-15`, SI-2 in `over-45`. Buckets [], [30, 30], [60, 30], [0, 30], 11 bounds → `ReportException` `report.buckets-invalid` (`buckets`) |
| R77 | The above; a test posting of 1200 +50.00 / 3000 −50.00 with no open item on 28 Nov | Aged receivables as of 30 Nov | Control 1200: ledger 532.00, aged 482.00, difference 50.00 (shown, never hidden) |
| R78 | The above; PR-2 C 100.00 on 12 Nov unapplied, reversed on 14 Nov | As of 13 Nov; as of 15 Nov | 13 Nov: PR-2 −100.00 listed; 15 Nov: not listed; both reconcile |
| R79 | The above | Buckets [30, 2147483647] or [36501]; [30, 36500]; as of 1 Jan 0001 | `report.buckets-invalid` (`buckets`); buckets `not-due`, `1-30`, `31-36500`, `over-36500`; `report.period-invalid` (`asOf`) |

## 7. Surfaces

| # | Given | When | Then |
| --- | --- | --- | --- |
| R80 | — | Scope catalog | `reporting.define-report` needs `reporting.admin`; running, previewing and explaining reports, the G/L detail and aged reports need `reporting.read`, a scope of its own whose one pattern is `reporting.read` |
| R81 | Host with the demo company and SI-1 posted; the accountant signed in with `reporting.read` | `GET /reports/run/TB?from=2026-11-01&to=2026-11-30` | 200; JSON (camelCase) `ReportResult` with row `ACCOUNTS:1200` closing 434.00, `ACCOUNTS:3000` net −350.00 and the read instant in `knownAt`. Saved and standard reports run at `/reports/run/{code}`, so a code can never collide with another route |
| R82 | Same | Without a token; unknown code `NOPE`; a token without `reporting.read` on run, G/L detail, aged, preview and explain | 401; 404 `report.not-found`; 403 `auth.missing-scope` naming `reporting.read` |
| R83 | Same | `POST /reports/preview` (`definition`, `parameters`), `POST /reports/explain` (`query`, `maxLines`), `GET /reports/gl-detail?from&to&accounts&knownAt&dimension&limit&after`, `GET /reports/aged/{receivables,payables}?asOf&buckets=30,60,90`; `knownAt` ISO 8601 and `dimension=DEPT:ADMIN` (repeatable) on every report route | The same results as `ReportService` (preview 434.00 at version 0; explain of revenue net −350.00 with its one line (SI-1); G/L detail of 1200 with SI-1; aged total 434.00 with buckets 15, 45; `dimension=NOPE:X` → 400 `report.dimension-not-found` on `dimensions[0].dimension`); a `ReportException` becomes 400 with its errors |
| R84 | Same | `from=0001-01-01`; `buckets=30,2147483647`; `knownAt` now; a preview whose `parameters.dimensions` is `[null]` | 400 with a typed error each (`report.period-invalid` `from`; `report.buckets-invalid` `buckets`; `report.known-at-too-recent` `knownAt`), never 500 |
| R86 | Dev tenant | The accountant (role Accountant, permission set Bookkeeping) asks for `reporting.read` | Granted: the seeded Bookkeeping set gains the pattern `reporting.read` (and the dev seed adds it to existing databases, I49) |
| R87 | Company A with E1–E5; company B in the same tenant with the same account numbers and customer id, B-1 1000 +7.00 / 3000 −7.00 and B-2 1200 +5.00 (party C) / 3000 −5.00 in March; an invoice of 1240.00 to C in B | Every read in A and in B, in memory and on PostgreSQL | A's trial balance, journal position, explanations, G/L detail, definitions and aged report are as without B; B's show only B's (its trial balance totals 12.00; A's cell query asked in B explains B-2 only; `PL` defined in A is `report.not-found` in B; B's aged total 1240.00) |

## 8. Invariants (property tests)

| # | Property |
| --- | --- |
| R90 | Over random balanced entries: `TB`'s `ACCOUNTS` row is 0 in opening, net and closing, debit total = credit total; for every account row closing = opening + net and net = debit − credit; closing equals the account's ledger balance at `to` |
| R91 | `BS` never lists an unbalanced column, and its `RESULT` equals `IS`'s YTD `RESULT` when every entry is in the fiscal year and no closing entry is dated on or before `to` (condition added by `docs/specs/year-end-close.md`, #71) |
| R92 | For any instant T, a report known at T equals the same report on a kernel that committed only the commands committed by T |
| R93 | Every amount cell's explanation has the cell's amount, its lines (untruncated) total it (credit: negated; flip: negated), and its account totals sum to it; every formula cell equals its formula over its operand cells |
| R94 | The G/L detail's opening, debit, credit and closing per account equal `TB`'s, and its last running balance equals the closing balance |
| R95 | Over random invoices, payments, applications and unapplications (EUR and USD): at any as-of date every control account's difference is 0 and each party's total is the sum of its items |
| R96 | Running the same request twice gives identical results; a preview of a definition gives the same rows as running it after saving; definitions survive replay (K10) |

## Known limits

- ~~The G/L detail pages by keyset over journal lines; each page reads the account's index up to the cursor and sums
  opening balances from lines.~~ Done by #303 (`docs/specs/balance-projection.md`, ADR 0029): every balance, total and
  opening reads the monthly balance projection plus the lines of its partial months, and a G/L detail page reads the
  keyset index `journal_line_by_account` from the cursor, so it costs about its own lines.
- Aged reports read open items through the kernel's bounded state read and refuse past 200,000 items; the open-items
  read model (#251) removes the cap. Their control-account balances already come from the balance projection (#303).
- A report "known at" an instant long ago takes out every line in its range committed since then, so its cost grows
  with what committed after that instant (balance-projection open question 4).
- A command stamped a few milliseconds before a run's read instant but committing after it is not in the run, while an
  explanation of the run's cells made afterwards includes it (the window is the commit's duration; the 5-second rule
  keeps explicit instants out of it).

## Not in this slice

- Cash flow, KMD/VAT reconciliation, project profitability and balance confirmations (#95, later parts).
- XBRL, Excel, CSV and Parquet exports; scheduling and distribution (`reporting.schedule-report`); report snapshots.
- MCP tools `reporting.run` and `reporting.explain-cell` (REST only for now; follow-up issue).
- The et-gaap balance sheet and income statement forms: they belong in `Localization.EE` as definitions (EE pack
  version 11 when built).
- Performance targets in time (trial balance over 1 M lines in under 1 s). The monthly balance projection came with
  #303 (`docs/specs/balance-projection.md`); its tests bound what a read touches, not its duration.
- Expansion by dimension value, currency per column, comparison periods beyond prior year, tags on accounts.
- A queue item for accounts a statutory definition does not map (each run lists them).
- The VAT date axis (#88 lists it; the tax returns stream reads tax dates); unrealised exchange revaluation in aged
  reports.
- Report screens in the web app.

## Open questions (decided here)

1. **Second time axis.** #88 says "posting date and VAT date"; the night brief and the design doc say posting date and
   "as known at". Chosen: as known at, as the brief decides; the VAT date axis is left to the tax return framework.
2. **Known at = commit time of the command**, the time explain shows, compared as instants, inclusive. Why: it is what
   a person sees in the audit trail. The result also states the journal sequence it reflects.
3. **Reports are reads, not commands.** Running a report changes nothing, so it is a `ReportService` read;
   `reporting.define-report` is the only command. "Simulating a definition" is `PreviewAsync`.
4. **Standard reports are built in by account category** (`TB`, `IS`, `BS`, reserved codes), so every company has them
   with no country pack. Why: the core is country-neutral; the et-gaap forms come with the Estonian pack later.
5. **Define is activation.** There is no draft state: a definition that fails its coverage check cannot be saved;
   accounts added later are listed in each run. Why: one command and one state are enough until a queue exists.
6. **The balance sheet's result row takes every P&L balance up to the date**, so assets = liabilities + equity +
   result always holds. *Amended by `docs/specs/year-end-close.md` (#71, decision 7):* closing entries are included,
   so the row is the result of the years not yet closed by the date (a year counts as closed at a date only when its
   closing entry is dated on or before it), and closed results sit in equity (the year-end result account). It equals
   the income statement's YTD result when no earlier year is unclosed and no closing entry of the current year is
   dated on or before `to`. The standard `IS` excludes closing entries (column `closingEntries: Exclude`), so a closed
   year still shows its result.
7. **Formulas use amounts as shown** (after flip sign), and a formula column wins over a formula row. Why: people write
   "income − expenses" with both positive, as on the page.
8. **Expanded account rows come before their row**, which then carries the total; an account row whose cells are all
   zero is left out.
9. **Dimension filters are global dimensions only**; a refusal names the dimension otherwise. Why: the fast columns on
   the journal; dimension sets come with the projection.
10. **Receivables vs payables by party kind** (`customer` vs the rest). Why: open items carry no direction; every
    customer is a receivable party.
11. **Aged amounts are owed positive** and each control account is reconciled in the report; a difference is shown,
    never hidden. Unapplied payments and credit memos age by their own date.
12. **Account selector ranges compare account numbers ordinally**, as account numbers are text.
13. **Division by zero** in a formula makes the cell empty; `divnz` gives 0. Rounding once, at the end, half away from
    zero.
14. **Report reads need `reporting.read`** (review of #88; the first draft said reads need no scope).
    `reporting.define-report` needs `reporting.admin`.
15. **Coverage reads a chart projection** (implementation, ADR 0019). The define handler is pure and cannot list
    accounts, so the module folds the finance account events into a chart row per company. Why: the coverage check
    must run in the handler for simulate and execute to agree.
16. **Dimension filters in a definition are checked like run filters**, value included
    (`report.dimension-value-not-found` on `rows[i].dimension.value` / `columns[i].dimension.value`). A saved
    definition whose dimension stopped being global is refused when it runs, with the same error.
17. **A balance check that is empty** (a division by zero) counts as unbalanced. Why: the check must prove zero.
18. **`sum(B..A)` with B after A** sums the same rows as `sum(A..B)`. Why: the range is a set of rows; refusing the
    order would add an error people cannot see the reason for.
19. **The G/L detail cursor carries the running balance** (ADR 0019 item 4), so paging never re-reads earlier lines.
20. **Aged parties sort by name ordinally**, then by party, so the order is the same on every server.
21. **The journal position counts every entry of the company** committed by `knownAt`, whatever the filters (on
    PostgreSQL the highest `journal_entry.id`, which is not gapless).
22. **Limits on definitions** (review of #88, decided by the orchestrator, #194): see the model. Length, token and
    nesting limits use `report-definition.formula-invalid`; rows, columns and chains have codes of their own
    (`too-many-rows`, `too-many-columns`, `formula-too-deep`) because the fix differs.
23. **`reporting.read` is a scope with the one pattern `reporting.read`**, which permission sets grant like a command
    pattern (Bookkeeping and Everything include it). Why: scopes are granted from permission patterns; a scope with
    no pattern could never be granted.
24. **One read instant per run, REPEATABLE READ on PostgreSQL**; a run without `knownAt` states its instant in
    `knownAt` (a result never carries null there any more).
25. **An explicit `knownAt` is at least 5 seconds old** (`report.known-at-too-recent`); explaining a cell is exempt
    because its instant was fixed by a run.
26. **Saved and standard reports run at `/reports/run/{code}`** (was `/reports/{code}`), so codes like `GL-DETAIL`
    cannot collide with other report routes.
27. **Dates from 1 Jan 1900, bucket bounds up to 36,500 days, null dimension filters refused**: bad input is a typed
    400, never an exception from date arithmetic (500).
