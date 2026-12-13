# Annual report: financial statements as data, and the Estonian XBRL file (#89)

**Goal.** From the posted books of a fiscal year the system produces the annual report's primary statements — the
balance sheet and the income statement, with the prior year as comparatives — checks them, and writes the XBRL
instance file that the authority's portal accepts. A person downloads the file and uploads it by hand. The core knows
statements, lines, account mappings, periods and comparatives, and nothing about any country. The Estonian pack
supplies the et-gaap statements, their taxonomy elements, the default mapping of its chart of accounts, and the
checks and file details the e-Business Register needs.

**Status.** Draft by the spec author, 13 Dec 2026, for #89. For Villem's approval (`villem-approved`); then
`code-reviewer` reviews it before the test author starts (process step 4).

**Issue.** #89. Depends on #88 (reporting framework, closed; built as `docs/specs/slice-4/reporting.md`) and reads
what #71 produces (`docs/specs/year-end-close.md`: closing entries, the `ClosingEntries` filter). Every company that
keeps its books in New Day from December 2026 files its 2026 report by 30 June 2027 (Commercial Code §179(4) for an
OÜ), so increments A and B are wanted well before then.

**Design doc.** *Documents, reporting, migration → Financial and statutory reporting → XBRL annual report*:
"release 1 generates the primary statements and the numeric notes we can compute. Narrative parts are completed in the
portal"; "Mapping as data: keyed by taxonomy version, element QName and context dimensions; the source is a report row
or an account selector, plus a sign. A new taxonomy year is a new mapping dataset in the localization module, not
code"; "Validation: Arelle … runs as a sidecar against the taxonomy before download"; "Submission: download the file,
then upload it in the portal". *Report definition model*: "a statutory statement must map every balance-sheet and P&L
account exactly once". *Estonian compliance → Annual report*: micro undertakings may submit the accounts without a
management report; "the upload overwrites data already entered in the forms"; `reporting.export-annual-xbrl`.
*Architecture → Extension points*: "Statutory reporting | Reporting framework, XBRL output, account-to-taxonomy mapping
as data | et-gaap taxonomy and mapping". Where this spec departs from the design doc's wording it says so in *Open
questions* (Q3, Q4, Q8).

Notation as in `docs/specs/slice-1.md`: **Given** state or events · **When** command or read · **Then** events, rows,
output or a typed error (`code`, field). Amounts in EUR; journal amounts debit positive. Every command scenario is also
simulated: the simulation returns exactly what execute writes and writes nothing (K3).

## Increments

Three increments, built in this order. Each is one implementer's work; each ends with its own system documentation.

| Increment | Projects | Scenarios | What it delivers |
| --- | --- | --- | --- |
| **A. Annual report framework (core)** | Reporting, Host (scope), Contracts, a test module in `tests/` | AR1–AR59, invariants AR100–AR105 | The definition and format slots, the account-line decision rule, the mapping and comparatives records with their commands, the computation (balance sheet and income statement, current and prior year), the checks, the generic XBRL 2.1 instance writer, the preview read and the file download over REST and MCP. Proved with a test definition `T-AR` and a test format |
| **B. Estonian annual report (et-gaap)** | Localization.EE, a conformance test project | EE1–EE29 | The et-gaap 2026 statements (balance sheet; income statement scheme 1) as data with their element names, the default mapping of the EE chart, the EE checks and file details, and a conformance test that validates generated files with Arelle against the taxonomy package fetched into a local cache (never committed) |
| **C. Web and the filing record** | Reporting, web | AR60–AR79 | The *Annual report* page (statements with explain, checks, mapping editor, comparatives entry, download), `annual-report.record-filing` and its history |

Cash flow, the statement of changes in equity and numeric notes are not in these increments (decision 16, Q3); a later
increment D would add them.

## Decisions

The spec author made these decisions under Villem's delegation (5 Nov). Each is logged on the decisions issue with
this spec's PR. The ones Villem should look at first are in *Open questions*.

1. **The framework lives in Reporting and is country-neutral.** It sits in `src/NewDay.Modules.Reporting` under
   `AnnualReports/` (commands `annual-report.*`, as the ledger's `year-end.*`). Nothing in it names a country, an
   authority, a taxonomy or a format; the architecture test that forbids country codes covers it. Everything
   country-specific comes through slots (decision 3), as tax returns do (`tax-returns.definitions`,
   `tax-returns.format`).
2. **An annual report definition is data a localization offers, not company master data.** Its statements and lines
   follow the law and the taxonomy, so a company does not edit them; a company changes only which accounts feed which
   line (decision 5) and the comparatives it enters (decision 9). A definition (`AnnualReportDefinition`) has:
   - `Code` (`^[A-Z0-9-]{1,20}$`) and labels (en, et);
   - `ValidFrom`: versions of one code are chosen as tax return versions are (decision 11);
   - `Taxonomy`: an opaque text the format understands (for example a taxonomy id and date), shown to people;
   - `FormatCode`: the format that writes the file (decision 3);
   - `Statements`, in order; each has a `Code` (`^[A-Z][A-Z0-9_]{0,19}$`), labels, a `Kind` (`BalanceAtEnd` or
     `ChangeOverYear`) and `Lines` in order;
   - `Checks`: equalities between two line codes of the definition, each with a code (decision 13);
   - `DefaultMapping`: account selectors (the reporting framework's `AccountSelector` syntax: numbers, ranges,
     prefixes, categories) to line codes, tried in order, the first match wins.

   A **line** has a `Code` (`^[A-Z][A-Z0-9_]{0,19}$`, unique in the definition), labels, an `Element` (an opaque text
   the format writes, for example a QName; the core only passes it on), a `Kind` and a `Sign`:
   - `Mapped`: the total of the accounts mapped to it;
   - `Total`: a formula over other lines of the same statement, in the reporting framework's formula grammar
     (`+ - *`, `sum(A..B)`, `sum(A, B)`, parentheses; no division);
   - `YearResult` (a balance sheet line, at most one per definition): the income statement's result of the year
     (decision 7), plus any accounts mapped to it;
   - `Heading`: a caption, no amount, no element.

   `Sign` is `Debit` (amount = net) or `Credit` (amount = −net) and applies to the mapped amounts of a `Mapped` or
   `YearResult` line. `Required` (bool) lines are written to the file even when zero.
3. **Three slots, declared by Reporting.**
   - `reporting.annual-report-definitions` (chained, initial empty; request: company, country): the definitions a
     company may use. Encodes law, so it is not a decision rule.
   - `reporting.annual-report-format` (chained, initial null; request: format code): the `IAnnualReportFormat` that
     writes the file. Pure and deterministic: same input, same bytes. Encodes law; not a decision rule.
   - `reporting.annual-report-line` (**decision rule**, #549, ADR 0041; declared with `IModuleBuilder.DecisionRule`):
     which line of a definition an account feeds. Request: company, definition code and version, account number and
     category. The built-in rule answers the company's mapping record (decision 5) when it names the account, else the
     definition's default mapping, else none. Its result check (rule-bindings decision 7) refuses a line code that is
     not a `Mapped` or `YearResult` line of that version, or a line of the wrong statement for the account's category
     (decision 6). An outside app binds its own provider with `rule-binding.set` (for example, mapping by account
     tags); its answer is checked the same way.
4. **The XBRL writer is generic and in the core.** XBRL 2.1 is an international standard, not a country's. Reporting
   ships `XbrlInstanceWriter`, a pure function from an `XbrlInstance` (schema reference, namespaces, entity scheme and
   identifier, contexts, unit, facts) to bytes, written with `System.Xml` (no new dependency). A localization's format
   builds the `XbrlInstance` from the computed report and its own data (schema reference, namespace, entity scheme,
   file name) and may add its own errors. The writer's output is canonical (decision 15).
5. **The company's mapping is a versioned record of overrides.** `annual-report.mapping/{company}:{definitionCode}`
   holds the rows `{account, line}` the company set; an account without a row takes the definition's default. It is
   keyed by the definition **code**, not its version, so overrides carry over to the next taxonomy year as long as the
   line codes stay (decision 11). History is the kernel's record versions (`record.versions`); `record.restore-version`
   is allowed, and a restored row that no longer fits is reported at read time (AR33), never silently dropped. It is
   changed with `annual-report.set-mapping` (scope `reporting.admin`, person or agent).
6. **A mapping must fit the account's statement.** Accounts of category asset, liability and equity feed balance
   sheet lines (`BalanceAtEnd` statements); income and expense accounts feed income statement lines (`ChangeOverYear`).
   `annual-report.set-mapping` refuses anything else (`annual-report.mapping-wrong-statement`), and the read reports a
   mapping that stopped fitting because the account's category changed (AR33). The sign does not need to fit: a
   contra account (accumulated depreciation, an asset with a credit balance) feeds its asset line and reduces it.
7. **Balance sheet amounts are taken before the year's own close.** A balance sheet column is the balance of each
   account at the year's last day **without the closing entries dated within that fiscal year**, and with every
   earlier one. Computed as the balance to the last day (`ClosingEntries.Include`) minus the net of the closing
   entries within [first day, last day] (`ClosingEntries.Only`). So:
   - the `YearResult` line shows the year's result whether or not the year has been closed (#71), and closing or
     reopening the year never changes the report or the file (AR100);
   - an equity account that a close credited in an earlier year (Estonia: 2990) holds results of earlier years not yet
     distributed, so it feeds the retained earnings line, not the year's result (EE default mapping, decision 19);
   - an income or expense account with a balance at the year's first day (an earlier year not closed, or lines dated
     before the first fiscal year) is on no line: the read reports `annual-report.earlier-result-not-closed` (AR31).

   An income statement column is the net change over the fiscal year with `ClosingEntries.Exclude`, as the standard
   `IS`. The `YearResult` line's value is the sum, over income and expense accounts, of that net, flipped (a profit is
   positive), plus any accounts the company mapped to it.
8. **The computation reuses the report engine.** The definition, the effective mapping and the fiscal year compile to
   one report definition (rows = lines, account rows listing the mapped accounts; columns = current and prior year
   with the periods and closing modes of decision 7) run by `ReportService` in one read batch at one read instant. So
   every amount carries a `CellQuery` and explains to the entry through `POST /reports/explain` (`explain_report_cell`),
   and the annual report and the reports agree by construction.
9. **Comparatives come from the books or from an entered record.** The prior year of fiscal year Y is the fiscal year
   that ends the day before Y starts.
   - When the company has an `annual-report.comparatives/{company}:{definitionCode}:{priorStart yyyy-MM-dd}` record,
     the prior column is that record (source `entered`), whole: the record's amounts for `Mapped` and `YearResult`
     lines, totals computed by the definition's formulas, no explain. This is for a company whose earlier years are
     not in New Day: it types in the figures of the report it filed last year.
   - Else, when a fiscal year ending the day before Y starts exists, the prior column is computed from the books as
     the current one (source `books`).
   - Else there is no prior column (source `none`) and the read warns `annual-report.no-comparatives` (a company's
     first year needs none).

   The record is set with `annual-report.set-comparatives` (scope `reporting.admin`), which carries the prior year's
   first and last day because that year may not exist as a fiscal year in New Day. A record and books for the same
   year: the record wins and the read warns `annual-report.comparatives-entered` (AR43).
10. **Every account with an amount must be mapped.** An account with a non-zero amount in a column computed from the
    books (balance for asset, liability and equity accounts; net change for income and expense accounts) and no line
    from the rule is an error `annual-report.account-unmapped`, one per account, in account order, naming the account,
    its name, the amount and the column, and suggesting `annual-report.set-mapping` with the definition and the
    account. Accounts with zero amounts need no mapping. This is the design doc's coverage check at read time, where
    the chart and the balances are known.
11. **Versions of a definition.** The slot may offer several definitions with one code: its versions, as tax returns
    (`TaxReturnVersions`). A report uses the version with the greatest `ValidFrom` on or before the read's `on` date
    (the date of filing; default the company's today), because the portal accepts the taxonomy in force when the file
    is uploaded, not the one of the fiscal year (Q5). `on` is an explicit input, so a read is still a function of its
    inputs. A version earlier than every `ValidFrom` is refused `annual-report.no-version` (field `on`).
12. **The fiscal year must have ended to file, not to look.** The preview works for any fiscal year and warns
    `annual-report.year-not-ended` while the year's last day is on or after the company's today, and
    `annual-report.year-not-closed` while the year is open in the ledger (#71). Neither stops the file being written;
    `annual-report.record-filing` refuses a year that has not ended.
13. **Errors stop the file; warnings do not.** The read returns the statements, every error and every warning. When
    there is at least one error, `file` is null and the download answers 400 with the errors. Errors: unmapped
    accounts (decision 10), a mapping that no longer fits (AR33), an earlier result not closed (decision 7), a failed
    definition check (`annual-report.check-failed`, one per check and column, args `check`, `left`, `right`,
    `difference`, `column`; a column's checks are not evaluated while that column has an unmapped account, a mapping
    that no longer fits or an earlier result not closed, because they would fail only for that reason), the format's
    own errors, and a missing filer registration number
    (`annual-report.filer-registration-required`, suggestion `company.update`). A failed check on an entered
    comparatives column is an error too: the file would not be accepted.
14. **The download is a read; filing is recorded by a person.** Generating the file writes nothing, so it is a read
    (`GET`), available to every caller with `reporting.read`, agents included: the design doc's
    `reporting.export-annual-xbrl` is this read, not a command (Q8). What changes state is
    `annual-report.record-filing` (increment C): a person states that they uploaded exactly this file; the event keeps
    the file (decision 17).
15. **Same books, same bytes.** The file is a pure function of: the committed journal at the read instant, the
    definition version, the effective mapping (record version and rule binding), the comparatives record version, the
    company's name and registration number, the fiscal year and `on`. The writer's output is canonical: UTF-8 without
    BOM, `\n` line ends, two-space indentation, a fixed namespace order, contexts in a fixed order with fixed ids
    (`CY_END`, `CY`, `PY_END`, `PY`), one unit `EUR`, facts in statement and line order (current before prior),
    amounts in invariant culture with exactly two decimals (`decimals="2"`), and no timestamp, generator version,
    read instant or random id anywhere in the file. The preview carries the file's `sha256:<hex>`.
16. **Scope: micro and small undertakings, primary statements only.** The definitions cover the balance sheet and the
    income statement by nature. The cash flow statement and the statement of changes in equity are not computed
    (Q3): a micro undertaking does not need them, and a small undertaking completes them in the portal after the
    upload. Notes, the management report, the profit allocation proposal, signatures and the submission itself are
    out of scope (*Not in this spec*).
17. **The filing record keeps the exact file.** `annual-report.filed-by-hand` carries the file name, media type,
    content and hash, the definition code and version, the fiscal year and `on`. Small (tens of kilobytes) and the only
    proof of what was filed if the books change later. A filing never locks anything: the books can still change
    (until the year is hard-closed), and the year's page then shows that the current file differs from the last one
    filed (AR72).
18. **Validation against the taxonomy is a test, not a run-time step, in these increments.** Increment A checks
    structure in-process (decisions 10 and 13). Increment B adds a conformance test that validates the EE scenarios'
    files with Arelle (Apache-2.0) against the taxonomy package. The taxonomy is fetched by a tool script from its
    official URL into a local cache outside the repository, pinned by SHA-256, and never committed or shipped (Q1).
    The run-time Arelle sidecar of the design doc is deferred (Q4).
19. **Estonia: what the pack supplies.** Localization.EE offers one definition code, `EE-ANNUAL`, version `ValidFrom`
    2026-01-01 for the et-gaap 2026 package (`et-gaap_2026-01-01.zip`, published at xbrl.eesti.ee, effective 1 Jan
    2026); the format `ee-xbrl`; the default mapping of its chart (EE section); the entity identifier scheme and the
    schema reference of the taxonomy's entry point; the file name; and its checks (EE section). The definition and its
    default mapping are data offered through the slot, not setup pack steps, so a new pack version is not needed and
    existing companies get them at once. A company that adds an account outside the shipped chart maps it, or the read
    lists it as unmapped.

## Model

### Commands

| Command | Fields | Actor, scope | Writes |
| --- | --- | --- | --- |
| `annual-report.set-mapping` | `definition` (code), `rows`: `[{account, line}]`; `line` null removes the company's row (back to the default) | person or agent, `reporting.admin` | a new version of `annual-report.mapping/{company}:{definition}`; nothing when no row changes |
| `annual-report.set-comparatives` | `definition`, `priorStart`, `priorEnd`, `amounts`: `[{line, amount}]` (empty list removes the record's amounts: a version with none, read as no record) | person or agent, `reporting.admin` | a new version of `annual-report.comparatives/{company}:{definition}:{priorStart}` |
| `annual-report.record-filing` (C) | `definition`, `fiscalYearStart`, `on`, `expectedHash` | **person only**, new scope `annual-report.file` | `annual-report.filed-by-hand` on `annual-report.year/{company}:{definition}:{fiscalYearStart}` |

`annual-report.set-mapping`:
- the definition is offered to the company (any version); else `annual-report.definition-unknown` (field `definition`);
- each row's account exists; else `account.not-found` (field `rows[i].account`);
- each row's line is a `Mapped` or `YearResult` line of the definition's **latest** version; else
  `annual-report.line-unknown` (field `rows[i].line`, args `line`, `definition`);
- the line's statement fits the account's category (decision 6); else `annual-report.mapping-wrong-statement` (field
  `rows[i].line`, args `account`, `category`, `line`, `statement`);
- no account twice in `rows`; else `annual-report.mapping-duplicate-account` (field `rows[i].account`);
- at most 2000 rows in the record after the change; else `annual-report.mapping-too-many-rows`.
  Rows are stored in account order. All errors are collected.

`annual-report.set-comparatives`:
- the definition is offered; else `annual-report.definition-unknown`;
- `priorStart` ≤ `priorEnd`, the period at most 18 months; else `annual-report.comparatives-period-invalid`
  (field `priorEnd`);
- each line is a `Mapped` or `YearResult` line of the latest version; else `annual-report.line-unknown`
  (field `amounts[i].line`); no line twice; else `annual-report.comparatives-duplicate-line`;
- amounts have at most two decimals; else `annual-report.amount-precision` (field `amounts[i].amount`).
  Amounts are entered as reported (signed per the line, as the filed report shows them), not as journal nets.

`annual-report.record-filing` (increment C):
- person only; else `annual-report.person-required` (rule `file-by-person`);
- the fiscal year exists and starts on `fiscalYearStart`; else `annual-report.fiscal-year-not-found`;
- its last day is before the company's today; else `annual-report.year-not-ended`;
- the report computed now (with `on`) has no errors; else those errors;
- its file hash equals `expectedHash`; else `annual-report.file-changed` (args `expected`, `actual`; suggestion: read
  the report again).
  It emits `annual-report.filed-by-hand` {definition, version (`ValidFrom`), fiscalYearStart, fiscalYearEnd, on,
  filingNo (1, 2, … per year), fileName, mediaType, content, sha256}. Filing again is allowed (the portal accepts a new
  upload); each gets the next number.

### Reads (REST, MCP, UI from one contract)

All on operation `reporting.read`, declared as `EndpointContract`s and mapped with `MapContract`, so each is in the
OpenAPI and is an MCP read tool (spec mcp-parity).

| Route | MCP tool | Answers |
| --- | --- | --- |
| `GET /annual-reports` | `list_annual_reports` | the definitions offered (code, labels, versions with `ValidFrom` and `Taxonomy`), and per fiscal year of the company: start, end, ended, ledger status, filings (number, date, hash), the latest filing's hash |
| `GET /annual-reports/{definition}/{fiscalYearStart}?on=&knownAt=` | `get_annual_report` | `AnnualReportPreview`: definition code and version, taxonomy, `on`, fiscal year and prior year (dates, comparatives source `books`/`entered`/`none`), statements with lines (code, element, labels, kind, current, prior, each amount with its `CellQuery` or null), errors, warnings, `file` ({fileName, mediaType, content, sha256}) or null, journal position, read instant |
| `GET /annual-reports/{definition}/{fiscalYearStart}/file?on=&knownAt=` | — (the file is `get_annual_report`'s `file.content`) | the file's bytes, `Content-Disposition: attachment` with the file name, the format's media type; 400 with the errors when the file cannot be written |
| `GET /annual-reports/{definition}/mapping?fiscalYearStart=` | `get_annual_report_mapping` | every account of the chart in account order: number, name, category, effective line (or none), source (`company`, `default`, `rule`, `none`), the company row if any, and its amounts in the given year (both columns, from the books); unmapped accounts with an amount flagged |

Errors of the reads: `annual-report.definition-unknown`, `annual-report.fiscal-year-not-found`,
`annual-report.no-version`, `report.known-at-too-recent`; HTTP 404 for an unknown definition or year, 400 otherwise.

### Slots and the format

```text
AnnualReportDefinitionRequest(CompanyId Company, string Country)
AnnualReportFormatRequest(string Code)
AnnualReportLineRequest(CompanyId Company, string Definition, DateOnly Version, string Account, AccountCategory Category)
AnnualReportLineResult(string? Line, AnnualReportLineSource Source)   // Company | Default | Rule | None

IAnnualReportFormat { string Code; AnnualReportFormatResult Write(AnnualReportFormatInput input); }
AnnualReportFormatInput(definition version, computed report (statements, lines, current and prior amounts,
                        fiscal year and prior year dates), filer (name, registration number, country), on)
AnnualReportFormatResult(AnnualReportFile? File, IReadOnlyList<TypedError> Errors)
AnnualReportFile(string FileName, string MediaType, string Content, string Sha256)
```

The format gets amounts already signed and totalled; it never reads the journal.

### Errors

Every error has English and Estonian texts and a next step (`[Text]`, `[NextStep]`).

| Code | Where | Rule | Args | Suggestion |
| --- | --- | --- | --- | --- |
| `annual-report.definition-unknown` | commands, reads | `definition-offered` | `definition` | none |
| `annual-report.no-version` | reads, filing | `version-in-force` | `definition`, `on`, `first` | none |
| `annual-report.fiscal-year-not-found` | reads, filing | `fiscal-year-exists` | `start` | `company.open-fiscal-year` |
| `annual-report.line-unknown` | commands | `line-mappable` | `line`, `definition` | none |
| `annual-report.mapping-wrong-statement` | `set-mapping`, read (AR33) | `mapping-fits-statement` | `account`, `category`, `line`, `statement` | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.mapping-line-retired` | read | `line-mappable` | `account`, `line`, `version` | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.mapping-duplicate-account`, `annual-report.mapping-too-many-rows` | `set-mapping` | `mapping-rows` | `account` / `count` | none |
| `annual-report.comparatives-period-invalid`, `annual-report.comparatives-duplicate-line`, `annual-report.amount-precision` | `set-comparatives` | `comparatives-valid` | `priorStart`, `priorEnd` / `line` / `amount` | none |
| `annual-report.account-unmapped` | read | `account-mapped` | `account`, `name`, `amount`, `column` (`current`, `prior`) | `annual-report.set-mapping` (`definition`, `account`) |
| `annual-report.earlier-result-not-closed` | read | `earlier-years-closed` | `amount`, `asOf` (the year's first day) | `year-end.close` (`start` of the previous year) |
| `annual-report.check-failed` | read | the check's code | `check`, `left`, `right`, `difference`, `column` | none |
| `annual-report.filer-registration-required` | read | `filer-registered` | — | `company.update` |
| `annual-report.person-required` | `record-filing` | `file-by-person` | — | none |
| `annual-report.year-not-ended` | warning on read; error on `record-filing` | `year-ended` | `end` | none |
| `annual-report.file-changed` | `record-filing` | `file-unchanged` | `expected`, `actual` | none |
| `annual-report.year-not-closed` (warning) | read | `year-closed` | `start` | `year-end.close` (`start`) |
| `annual-report.no-comparatives`, `annual-report.comparatives-entered` (warnings) | read | `comparatives` | `priorStart` | `annual-report.set-comparatives` |
| `annual-report.year-partly-booked` (warning) | read | `year-booked` | `firstEntry` | none |

`annual-report.year-partly-booked` warns when the company's earliest journal line is after the fiscal year's first
day: a company that moved to New Day during the year must have booked the months before (for example monthly summary
journals), or the income statement covers only part of the year.

## Givens (increment A)

The year-end close givens (`docs/specs/year-end-close.md` *Givens*), unchanged: company Demo, EUR, registration
number `TEST-0001`; accounts 1000 Bank, 1200 Receivables (asset); 2100 Payables, 2410 VAT payable (liability); 2900
Share capital, 2950 Retained earnings (equity); 3000 Revenue, 3100 Other income (income); 4000 Purchases, 4100
Salaries (expense). Fiscal years 2026 and 2027; entries E1–E5 and E7. The company's today is 15 Mar 2027 unless
stated; 2026 has ended and is open in the ledger (not year-end closed) unless stated.

A test module registers definition **`T-AR`** (`ValidFrom` 2020-01-01, taxonomy `test-2020`, format `t-xbrl`):

| Statement | Line | Kind | Sign | Element | Formula / default mapping |
| --- | --- | --- | --- | --- | --- |
| `BS` (BalanceAtEnd) | `CASH` | Mapped | Debit | `t:Cash` | default `1000..1099` |
| | `RECEIVABLES` | Mapped | Debit | `t:Receivables` | default `12*, 13*, 14*` |
| | `ASSETS` (required) | Total | | `t:Assets` | `CASH + RECEIVABLES` |
| | `PAYABLES` | Mapped | Credit | `t:Payables` | default `21*, 24*` |
| | `CAPITAL` | Mapped | Credit | `t:Capital` | default `2900` |
| | `RETAINED` | Mapped | Credit | `t:Retained` | default `2950` |
| | `RESULT` | YearResult | Credit | `t:YearResult` | — |
| | `EQUITY` | Total | | `t:Equity` | `CAPITAL + RETAINED + RESULT` |
| | `LIAB_EQ` (required) | Total | | `t:LiabilitiesAndEquity` | `PAYABLES + EQUITY` |
| `IS` (ChangeOverYear) | `REVENUE` | Mapped | Credit | `t:Revenue` | default `3000` |
| | `OTHER_INCOME` | Mapped | Credit | `t:OtherIncome` | default `31*` |
| | `MATERIALS` | Mapped | Credit | `t:Materials` | default `40*` |
| | `STAFF` | Mapped | Credit | `t:Staff` | default `41*` |
| | `PROFIT` (required) | Total | | `t:Profit` | `REVENUE + OTHER_INCOME + MATERIALS + STAFF` |

Checks: `balance-sheet-balances` `ASSETS = LIAB_EQ`; `result-matches` `RESULT = PROFIT`. Expenses carry `Credit`, so
they show as negative amounts and the result is their sum. The test format `t-xbrl` builds an `XbrlInstance` with
schema reference `http://example.test/t-2020.xsd`, entity scheme `http://example.test/id`, the registration number as
identifier, and file name `t-{registration}-{yyyy}.xbrl`, media type `application/xml`.

**2026 from the books (before any close):**

| Line | 2026 | Line | 2026 |
| --- | --- | --- | --- |
| `CASH` | 2940.00 | `REVENUE` | 1500.00 |
| `RECEIVABLES` | 620.00 | `OTHER_INCOME` | 0.00 |
| `ASSETS` | 3560.00 | `MATERIALS` | −300.00 |
| `PAYABLES` | 660.00 | `STAFF` | −800.00 |
| `CAPITAL` | 2500.00 | `PROFIT` | 400.00 |
| `RETAINED` | 0.00 | | |
| `RESULT` | 400.00 | | |
| `EQUITY` | 2900.00 | | |
| `LIAB_EQ` | 3560.00 | | |

## 1. Computing the statements (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR1 | Givens | `get_annual_report` `T-AR` 2026-01-01, `on` 2027-03-15 | Version 2020-01-01; statements `BS` then `IS` with the table above in the current column; prior source `none`, prior amounts null; warnings `annual-report.no-comparatives` (priorStart null), `annual-report.year-not-closed` (start 2026-01-01); errors empty; `file` not null |
| AR2 | Givens | AR1, explain `CASH` current | The `CellQuery` names account 1000, to 2026-12-31, the closing mode of decision 7; `explain_report_cell` gives 2940.00 = E1 2500.00 + E4 1240.00 − E5 800.00 |
| AR3 | Givens | Explain `RESULT` current | Explains to 3000 −1500.00, 4000 +300.00, 4100 +800.00 (nets over 2026, closing entries excluded), flipped: 400.00 |
| AR4 | Givens; YE10 (2026 closed, entry `YE2026-12`) | AR1 | The same statements and the same `file` byte for byte (decision 7); no `year-not-closed` warning |
| AR5 | AR4, then `year-end.reopen` (reversal posted) | AR1 | The same file as AR1 and AR4 |
| AR6 | Givens; fiscal year 2025 with E0 (30 Jun 2025: 1000 +100.00 / 3100 −100.00), closed (`YE2025-12`: 3100 +100.00 / 2950 −100.00) | AR1 | Current: `CASH` 3040.00, `ASSETS` 3660.00, `RETAINED` 100.00, `RESULT` 400.00, `EQUITY` 3000.00, `LIAB_EQ` 3660.00. Prior (source `books`, 2025-01-01–2025-12-31): `CASH` 100.00, `ASSETS` 100.00, `RETAINED` 0.00, `RESULT` 100.00, `LIAB_EQ` 100.00; `OTHER_INCOME` 100.00, `PROFIT` 100.00. No warnings about comparatives |
| AR7 | Givens; a journal on 31 Dec 2026: 4100 +50.00 (DEPT ADMIN) / 1000 −50.00 committed at T2 | AR1 with `knownAt` before T2; then without | First the AR1 statements; then `STAFF` −850.00, `PROFIT` 350.00, `CASH` 2890.00, `RESULT` 350.00; both files differ only in those facts |
| AR8 | Givens; a journal 15 Jan 2027: 1000 +70.00 / 3000 −70.00 | AR1 | Unchanged: 2027 is outside the year |
| AR9 | Givens; the company maps 2950 to `CAPITAL` (`set-mapping`) | AR6's read | `CAPITAL` 2600.00 current, 0 → `RETAINED` 0.00; totals unchanged; the file differs |
| AR10 | Givens; dimension filters exist on the company | AR1 | Unfiltered: the report always covers the whole company (no dimension parameter) |

## 2. Mapping (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR20 | Givens | `annual-report.set-mapping` `T-AR` rows [{2950, `CAPITAL`}] | Version 1 of `annual-report.mapping/{company}:T-AR` with that row; `get_annual_report_mapping` shows 2950 → `CAPITAL` source `company`, 1000 → `CASH` source `default` |
| AR21 | AR20 | `set-mapping` rows [{2950, `CAPITAL`}] | Nothing saved (no change); simulate returns no write |
| AR22 | AR20 | `set-mapping` rows [{2950, null}] | Version 2 without the row; 2950 → `RETAINED` source `default`. `record.versions` lists versions 1 and 2 with actor and time |
| AR23 | Givens | `set-mapping` rows [{3000, `CASH`}, {1000, `REVENUE`}, {9999, `CASH`}, {1200, `ASSETS`}, {1200, `CASH`}, {2100, `NOPE`}] | Refused, every error collected: `annual-report.mapping-wrong-statement` (rows[0].line, account 3000, category income, statement BS); the same for rows[1]; `account.not-found` (rows[2].account); `annual-report.line-unknown` (rows[3].line, `ASSETS` is a total); `annual-report.mapping-duplicate-account` (rows[4].account); `annual-report.line-unknown` (rows[5].line). Nothing saved |
| AR24 | Givens | `set-mapping` by a member without `reporting.admin` | 403 `auth.missing-scope` |
| AR25 | Givens | `set-mapping` by an agent with `reporting.admin` | Commits as AR20 (an agent may map; mapping is master data, not filing) |
| AR26 | Givens; the company binds `reporting.annual-report-line` to a test provider `t.by-name` that maps every account whose name contains "Bank" to `CASH` and otherwise returns `previous` | AR1 | As AR1; `get_annual_report_mapping` shows 1000 source `rule` |
| AR27 | AR26 with a provider that maps 3000 to `CASH` | AR1 | Refused `kernel.rule-result-invalid` (slot `reporting.annual-report-line`, provider `t.by-name`), suggestion `rule-binding.set`; no statements |

## 3. Checks (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR30 | Givens; account 1700 Equipment (asset) added; a journal 31 Dec 2026: 1700 +100.00 / 1000 −100.00 | AR1 | `file` null; errors exactly [`annual-report.account-unmapped` (field `mapping`, args account 1700, name Equipment, amount 100.00, column current; suggestion `annual-report.set-mapping` {definition T-AR, account 1700})]; the statements are still returned (`CASH` 2840.00, `ASSETS` 3460.00); the current column's checks are not evaluated (decision 13), so the unmapped amount is reported once |
| AR31 | Givens; fiscal year 2025 with E0, **not** closed | AR1 | Errors exactly [`annual-report.earlier-result-not-closed` (amount −100.00, asOf 2026-01-01, suggestion `year-end.close` 2025-01-01)]; the current column's checks are not evaluated; the prior column (2025, from the books) passes its checks. `file` null. After `year-end.close` 2025: AR6 |
| AR32 | Givens; account 1700 added with no amounts | AR1 | No error: a zero account need not be mapped |
| AR33 | Givens; account 1700 Equipment (asset) mapped to `CASH`; then 1700's category changed to expense (`account.update`, allowed while it has no lines) and 1700 +100.00 / 1000 −100.00 posted on 31 Dec 2026. Separately: a test version 2027-01-01 of `T-AR` without `RETAINED`, and the company's row 2950 → `RETAINED` | AR1; then AR1 with `on` 2027-03-15 under the second given | Error `annual-report.mapping-wrong-statement` (field `mapping`, account 1700, category expense, line `CASH`, statement BS); then error `annual-report.mapping-line-retired` (account 2950, line `RETAINED`, version 2027-01-01). Both suggest `annual-report.set-mapping`; `file` null. A wrong row on an account without amounts is listed by `get_annual_report_mapping` but is not an error of the report |
| AR34 | Givens; the company has no registration number | AR1 | Error `annual-report.filer-registration-required` (suggestion `company.update`); statements returned; `file` null |
| AR35 | Givens; the test format returns error `t.format-refused` | AR1 | That error in `errors`; `file` null |
| AR36 | Givens; today 20 Dec 2026 | AR1 | Warning `annual-report.year-not-ended` (end 2026-12-31) besides AR1's; `file` not null |
| AR37 | Givens; the company's earliest journal line is E1 on 5 Jan 2026 | AR1 | Warning `annual-report.year-partly-booked` (firstEntry 2026-01-05). With a line on 1 Jan 2026 or earlier: no warning |
| AR38 | Givens | `get_annual_report` `T-AR` 2026-02-01 | 404 `annual-report.fiscal-year-not-found` (start 2026-02-01) |
| AR39 | Givens | `get_annual_report` `NOPE` 2026-01-01; `T-AR` with `on` 2019-12-31 | 404 `annual-report.definition-unknown`; 400 `annual-report.no-version` (on 2019-12-31, first 2020-01-01) |

## 4. Comparatives (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR40 | Givens (no 2025 in the books) | `annual-report.set-comparatives` `T-AR` priorStart 2025-01-01, priorEnd 2025-12-31, amounts [`CASH` 900.00, `PAYABLES` 200.00, `CAPITAL` 2500.00, `RETAINED` −1900.00, `RESULT` 100.00, `REVENUE` 1000.00, `MATERIALS` −900.00] | Version 1 of `annual-report.comparatives/{company}:T-AR:2025-01-01` |
| AR41 | AR40 | AR1 | Prior source `entered` (2025-01-01–2025-12-31): `CASH` 900.00, `RECEIVABLES` 0.00, `ASSETS` 900.00, `PAYABLES` 200.00, `EQUITY` 700.00, `LIAB_EQ` 900.00, `PROFIT` 100.00; prior `CellQuery` null; no `no-comparatives` warning; the file has contexts `PY_END` and `PY` |
| AR42 | AR40 with `RETAINED` −2000.00 | AR1 | Errors `annual-report.check-failed` (`balance-sheet-balances`, column prior, left 900.00, right 800.00, difference 100.00); `file` null |
| AR43 | AR6's books (2025 in the books) and AR40's record | AR1 | Prior from the record; warning `annual-report.comparatives-entered` (priorStart 2025-01-01) |
| AR44 | AR40 | `set-comparatives` with amounts [] | Version 2 with no amounts; AR1 is back to source `none` (or `books` when 2025 exists) |
| AR45 | — | `set-comparatives` priorEnd before priorStart; a 19-month period; `ASSETS` (a total); `CASH` twice; 10.005 | `annual-report.comparatives-period-invalid`; the same; `annual-report.line-unknown`; `annual-report.comparatives-duplicate-line`; `annual-report.amount-precision` |

## 5. The file (increment A)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR50 | Givens | AR1's file | XBRL 2.1 instance: root `xbrli:xbrl` with the namespaces in fixed order; `link:schemaRef` `http://example.test/t-2020.xsd`; contexts `CY_END` (instant 2026-12-31) and `CY` (2026-01-01–2026-12-31), entity identifier `TEST-0001` scheme `http://example.test/id`; unit `EUR` (`iso4217:EUR`); facts in line order: BS lines on `CY_END`, IS lines on `CY`, `decimals="2"`, values `2940.00`, `-300.00`; a fact for every line with a non-zero amount and for every required line; no facts for `OTHER_INCOME` and `RETAINED` (zero, not required); no heading facts |
| AR51 | Givens | AR1 twice, and once with `knownAt` a minute later (nothing posted in between), and on another server instance | Byte-identical files and equal `sha256` |
| AR52 | AR6 | AR1's file | Adds contexts `PY_END` (2025-12-31) and `PY` (2025); each line's current fact comes before its prior fact |
| AR53 | Givens | `GET /annual-reports/T-AR/2026-01-01/file?on=2027-03-15` | 200, body equal to `file.content`'s UTF-8 bytes, `Content-Type: application/xml`, `Content-Disposition: attachment; filename="t-TEST-0001-2026.xbrl"`, `X-Content-Type-Options: nosniff` |
| AR54 | AR30 | The download | 400 with AR30's errors |
| AR55 | Givens | `get_annual_report` over MCP and over REST | Equal answers (same contract); the MCP tool list has `list_annual_reports`, `get_annual_report`, `get_annual_report_mapping`, and the command tools `annual-report.set-mapping` and `annual-report.set-comparatives` |
| AR56 | Givens; another company B with its own books | AR1 in company A | Nothing of B (isolation, as R87) |
| AR57 | Givens | Simulate `set-mapping` (AR20) | Returns the record version it would save; nothing written; `get_annual_report_mapping` unchanged. Reads see committed state only; a committed mapping change is undone by setting the row again (AR22) |
| AR58 | Givens; the company name contains `<&>"` | AR1's file | Well-formed XML (names escaped); the company name is not written to the file unless the format writes it (the test format does not) |
| AR59 | Givens; a `Mapped` line's accounts net to −0.004 after a rounding journal | AR1 | Amounts are sums of posted cents; no rounding is applied anywhere in the core |

## 6. Estonia (increment B)

### The definition `EE-ANNUAL`, version 2026-01-01

Taxonomy `et-gaap 2026-01-01`, format `ee-xbrl`. Line codes are ours and stay across taxonomy years; each line's
`Element` is the et-gaap QName of the corresponding item in the 2026 package's presentation of the balance sheet and
of income statement scheme 1 (*kasumiaruande skeem 1*), as the RTJ / Accounting Act schemes list them. The implementer
reads the QNames from the package; the conformance test (EE20) fails on any element the taxonomy does not define. The
labels are those of the taxonomy.

| Statement | Line | Kind, sign | Estonian label | Default mapping (EE chart) |
| --- | --- | --- | --- | --- |
| `BS` | `CASH` | Mapped, Debit | Raha | `1000..1099` |
| | `ST_INVESTMENTS` | Mapped, Debit | Lühiajalised finantsinvesteeringud | — |
| | `ST_RECEIVABLES` | Mapped, Debit | Nõuded ja ettemaksed | `1200..1499` |
| | `INVENTORIES` | Mapped, Debit | Varud | `1500..1599` |
| | `CURRENT_ASSETS` | Total | Käibevarad kokku | sum of the above |
| | `LT_INVESTMENTS` | Mapped, Debit | Pikaajalised finantsinvesteeringud | `1600..1649` |
| | `LT_RECEIVABLES` | Mapped, Debit | Pikaajalised nõuded ja ettemaksed | `1650..1699` |
| | `PPE` | Mapped, Debit | Materiaalsed põhivarad | `1700..1799` |
| | `INTANGIBLES` | Mapped, Debit | Immateriaalsed põhivarad | `1800..1899` |
| | `NONCURRENT_ASSETS` | Total | Põhivarad kokku | sum of the above four |
| | `ASSETS` (required) | Total | Varad kokku | `CURRENT_ASSETS + NONCURRENT_ASSETS` |
| | `ST_LOANS` | Mapped, Credit | Laenukohustused (lühiajalised) | `2000..2099` |
| | `ST_PAYABLES` | Mapped, Credit | Võlad ja ettemaksed | `2100..2499` |
| | `ST_PROVISIONS` | Mapped, Credit | Eraldised (lühiajalised) | — |
| | `CURRENT_LIABILITIES` | Total | Lühiajalised kohustused kokku | sum |
| | `LT_LOANS` | Mapped, Credit | Laenukohustused (pikaajalised) | `2500..2599` |
| | `LT_PAYABLES` | Mapped, Credit | Pikaajalised võlad ja ettemaksed | `2600..2699` |
| | `LT_PROVISIONS` | Mapped, Credit | Eraldised (pikaajalised) | `2700..2799` |
| | `NONCURRENT_LIABILITIES` | Total | Pikaajalised kohustused kokku | sum |
| | `LIABILITIES` | Total | Kohustused kokku | `CURRENT_LIABILITIES + NONCURRENT_LIABILITIES` |
| | `ISSUED_CAPITAL` | Mapped, Credit | Osakapital nimiväärtuses | `2800..2849` |
| | `STATUTORY_RESERVE` | Mapped, Credit | Kohustuslik reservkapital | `2850..2899` |
| | `RETAINED` | Mapped, Credit | Eelmiste perioodide jaotamata kasum (kahjum) | `2900..2999` (2990 included: decision 7) |
| | `YEAR_RESULT` | YearResult, Credit | Aruandeaasta kasum (kahjum) | — |
| | `EQUITY` | Total | Omakapital kokku | sum |
| | `LIAB_EQUITY` (required) | Total | Kohustused ja omakapital kokku | `LIABILITIES + EQUITY` |
| `IS` | `REVENUE` | Mapped, Credit | Müügitulu | `3000..3099` |
| | `OTHER_INCOME` | Mapped, Credit | Muud äritulud | `3100..3499` |
| | `INVENTORY_CHANGE` | Mapped, Credit | Valmis- ja lõpetamata toodangu varude jääkide muutus | `4400` |
| | `MATERIALS` | Mapped, Credit | Kaubad, toore, materjal ja teenused | `4000..4099` |
| | `OTHER_OPEX` | Mapped, Credit | Mitmesugused tegevuskulud | `4100..4199` |
| | `STAFF` | Mapped, Credit | Tööjõukulud | `4200..4299` |
| | `DEPRECIATION` | Mapped, Credit | Põhivarade kulum ja väärtuse langus | `4300..4399` |
| | `OTHER_EXPENSES` | Mapped, Credit | Muud ärikulud | `4600..4799`, `4900..4999` |
| | `OPERATING_PROFIT` | Total | Ärikasum (-kahjum) | sum of the above |
| | `INTEREST_EXPENSE` | Mapped, Credit | Intressikulud | — |
| | `OTHER_FINANCE` | Mapped, Credit | Muud finantstulud ja -kulud | `3500..3999`, `4500..4599` |
| | `PROFIT_BEFORE_TAX` | Total | Kasum (kahjum) enne tulumaksustamist | `OPERATING_PROFIT + INTEREST_EXPENSE + OTHER_FINANCE` |
| | `INCOME_TAX` | Mapped, Credit | Tulumaks | `4800..4899` |
| | `PROFIT` (required) | Total | Aruandeaasta kasum (kahjum) | `PROFIT_BEFORE_TAX + INCOME_TAX` |

Checks: `balance-sheet-balances` `ASSETS = LIAB_EQUITY`; `result-matches` `YEAR_RESULT = PROFIT`. This covers every
account of the EE chart (pack version 22) including 1310, 1350, 2110, 2411, 3510/3520, 4030–4080 and 4510/4520 by
their ranges; the exact list of lines (a line the 2026 balance sheet or scheme 1 has that this table lacks, such as
biological assets or investment property) is completed from the package in increment B, each with no default mapping.

**The `ee-xbrl` format** writes the instance with the core writer: the schema reference of the et-gaap 2026 entry
point for the statements above, the et-gaap namespace, the entity identifier scheme the e-Business Register expects
with the company's registry code, and file name `aastaaruanne-{registrikood}-{yyyy}.xbrl`. The schema reference URL,
the entity scheme, any required dimension members of the contexts, and the media type are read from the package and a
sample file of the portal in increment B and written into this spec as an erratum.

**EE checks** (the format's errors; English and Estonian texts):
- `localization.ee.annual-report-registry-code-required` (the company has no registration number) and
  `localization.ee.annual-report-registry-code-invalid` (not 8 digits), field `registrationNumber`, suggestion
  `company.update`. They replace the core's generic error for an EE company, as KMD's
  `localization.ee.kmd-registration-code-required` does.

### Scenarios

Givens EE: a new company with the EE pack applied, country EE, registry code `12345678`, fiscal year 2026; entries of
2026 (made-up amounts): share capital 2500.00 (1020 / 2800); sales 10000.00 + VAT 2400.00 (1200 / 3000
/ 2410), received in full; purchases 3000.00 (4000 / 2100), paid; wages 4000.00 gross (4200 / 2200, 2430, 2440, 2450),
social tax 1320.00 (4210 / 2420), all paid but December's taxes 1100.00 (2420/2430/2440/2450); a laptop 1200.00 (1700
/ 2100, paid) depreciated 400.00 (4300 / 1790); bank fees 60.00 (4500 / 1020). Today 15 Mar 2027.

| # | Given | When | Then |
| --- | --- | --- | --- |
| EE1 | Givens EE | `list_annual_reports` | Definition `EE-ANNUAL` (*Majandusaasta aruanne* / *Annual report*), version 2026-01-01, taxonomy `et-gaap 2026-01-01`; fiscal year 2026 ended, open |
| EE2 | Givens EE | `get_annual_report` `EE-ANNUAL` 2026-01-01 | Every account with an amount mapped by default (no errors); `ASSETS` = `LIAB_EQUITY`; `YEAR_RESULT` = `PROFIT`; `PPE` 800.00 (1700 1200.00 + 1790 −400.00); `ST_PAYABLES` includes the unpaid December taxes and 2410 |
| EE3 | Givens EE | The file | Well-formed; `link:schemaRef` the et-gaap 2026 entry point; entity identifier `12345678`; file name `aastaaruanne-12345678-2026.xbrl` |
| EE4 | Givens EE, no registry code | `get_annual_report` | Error `localization.ee.annual-report-registry-code-required`; `file` null. Code `1234567`: `localization.ee.annual-report-registry-code-invalid` |
| EE5 | Givens EE; 2026 closed (`year-end.close`: result to 2990) | The file | Byte-identical to EE3's (decision 7) |
| EE6 | EE5; 2027 with one sale, 2027 read with `on` 2028-03-15 | `get_annual_report` 2027 | Prior column from the books (2026); `RETAINED` current includes 2990's 2026 result; `YEAR_RESULT` current is 2027's result only |
| EE7 | Givens EE; account 1550 *Ettemaksed varude eest* added by the company | `get_annual_report` with an amount on 1550 | Mapped by default to `INVENTORIES` (range `1500..1599`); account 5000 (expense) with an amount: `annual-report.account-unmapped` (account 5000) |
| EE8 | Givens EE | `set-mapping` `EE-ANNUAL` [{4100, `OTHER_EXPENSES`}] | Committed; `OTHER_OPEX` and `OTHER_EXPENSES` move; `PROFIT` unchanged |
| EE9 | Givens EE, but the company moved to New Day on 10 Dec 2026: an opening balance journal dated 1 Jan 2026, monthly summary journals for January–November, then daily postings; 2025's figures entered with `set-comparatives` | `get_annual_report` 2026 | Prior source `entered`; no `comparatives-entered` warning (no 2025 books); no `year-partly-booked` warning. With the opening journal dated 10 Dec 2026 and no summaries: warning `annual-report.year-partly-booked` (firstEntry 2026-12-10) |
| EE20 | EE2, EE5, EE6, EE9 files | The conformance test: Arelle (pinned release) validates each file against the cached et-gaap 2026 package (pinned SHA-256) | No XBRL 2.1, Dimensions 1.0 or calculation-linkbase errors. When the cache is missing, the tool script fetches the package; offline without a cache the test fails with a message naming the script (it never silently passes) |
| EE21 | The package's calculation linkbase | The conformance test on a file whose `OPERATING_PROFIT` was altered by 1.00 | Arelle reports the calculation inconsistency (the test proves the validator is really checking) |
| EE29 | Core architecture test | — | No file under `src/NewDay.Modules.Reporting` names `EE`, `et-gaap`, `RIK`, `xbrl.eesti.ee` or an Estonian label |

## 7. Web and the filing record (increment C)

| # | Given | When | Then |
| --- | --- | --- | --- |
| AR60 | Givens | The *Annual report* page (`reporting.annual-report`, section Finance, *Majandusaasta aruanne*) | A year picker (fiscal years, newest ended first), the definition (when the company has several), the statements as tables with current and prior columns, warnings and errors above them, each error with its suggested action as a button (for `account-unmapped`: open the mapping editor at that account) |
| AR61 | AR60 | Click an amount | The explain panel of the Reports page (`explain_report_cell`) |
| AR62 | AR60 | *Download* | The file from the download route; disabled with the reason while there are errors |
| AR63 | AR60 | *Mapping* tab | Every account with line, source and amounts; filter "unmapped with amounts"; change a line → simulate `set-mapping` (the dialog shows the version to be saved), then commit; the statements reload |
| AR64 | AR60 | *Comparatives* tab | The prior year's `Mapped` and `YearResult` lines with input fields, the computed totals and the balance check as the person types (computed in the browser from the same formulas and shown again from the server after saving) |
| AR65 | Givens; the person has `annual-report.file` | *Record filing* (after downloading) | Simulates `annual-report.record-filing` with the preview's hash, shows the file name and hash, then commits: `annual-report.filed-by-hand` {definition EE-ANNUAL or T-AR, version, 2026-01-01, 2026-12-31, on, filingNo 1, fileName, mediaType, content, sha256} |
| AR66 | AR65 | `record-filing` by an agent | `annual-report.person-required` |
| AR67 | Givens; today 20 Dec 2026 | `record-filing` 2026 | `annual-report.year-not-ended` |
| AR68 | Givens; a posting changes 2026 after the person read the preview | `record-filing` with the old hash | `annual-report.file-changed` (expected, actual) |
| AR69 | AR30 | `record-filing` | `annual-report.account-unmapped` (the read's errors) |
| AR70 | AR65 | `record-filing` again with the current hash | `filingNo` 2 |
| AR71 | AR65 | `list_annual_reports` | 2026 lists filing 1 with date and hash; `GET /records/annual-report-year/{definition}:{start}` shows the filings, and the file of each can be downloaded as filed |
| AR72 | AR65; then a 2026 posting changes the file | AR60 | A notice: the current file differs from filing 1 (hashes differ) |
| AR73 | Givens | Labels | Every new label, error text and next step exists in English and Estonian (the label test) |

## Invariants (property-tested, increment A)

| # | Invariant |
| --- | --- |
| AR100 | For random books, closing, reopening and closing a year again never changes its annual report or file |
| AR101 | The same committed books, definition, mapping, comparatives and inputs give byte-identical files; reading twice, on two instances, or at a later `knownAt` with nothing committed in between changes nothing |
| AR102 | With every account mapped and every earlier year closed, `balance-sheet-balances` and `result-matches` hold for random balanced books (the journal sums to zero) |
| AR103 | Every amount from the books explains to exactly its value (as R93) |
| AR104 | Every account with an amount is either on exactly one line or reported as unmapped; never both, never twice |
| AR105 | Remapping an account between two lines of one statement leaves every required total unchanged |

## Not in this spec

- **Cash flow statement and statement of changes in equity.** Deferred (Q3). The indirect cash flow needs a
  cash-flow class per account and the non-cash movements (depreciation, accruals) the design doc names; the equity
  statement needs the movements of equity by kind (dividends, capital changes). A later increment D.
- **Notes**, numeric or narrative, **the management report**, the profit allocation proposal, the sworn auditor's
  report, signatures, and the report's general data (activity codes, employees, contact data). The person completes
  them in the portal after the upload (the upload overwrites the forms, so it comes first).
- **Submission.** No filing interface is documented; a person uploads the file in the e-Business Register.
- **Consolidated reports, IFRS reports, non-profit and foundation schemes, income statement scheme 2** (by function),
  medium and large undertakings.
- **Other languages in the file.** Only the Estonian version is filed; labels are the taxonomy's.
- **A run-time Arelle sidecar** (Q4).
- **Amounts in thousands or rounded to whole euros** (Q6).

## Open questions (with the author's recommendation)

| # | Question | Recommendation |
| --- | --- | --- |
| Q1 | **The taxonomy's licence.** xbrl.eesti.ee publishes the packages without a licence; the page says only that the materials belong to their author ("XBRL International"). The taxonomy is an annex of a Minister of Finance regulation (no. 99 of 13 Dec 2017), and legal acts are not protected by the Copyright Act (§5), but the package's own terms are not stated. Shipping the package in the product is not on CLAUDE.md's licence list. | Do **not** ship or commit the package. The product only writes the element names and the schema reference URL into the file. The conformance test fetches the package from its official URL into a local cache (pinned SHA-256). Villem asks RIK (or the ministry) for the terms before anything would package it (only needed for Q4). **needs Villem** for the question to RIK |
| Q2 | **Micro or small, and what each must contain.** The design doc says micro undertakings may submit the accounts only (RPS §14¹). Whether a small undertaking's file must also contain the cash flow and equity statements, or may leave them to the portal, is to be checked with RPS §14–§16 and RTJ 2. | Build micro and small on the same definition (the primary statements are the same schemes); verify the rule in increment B against the Accounting Act and record it as an erratum. The first filer is a micro undertaking |
| Q3 | **Numeric notes and the cash flow statement.** The design doc's release-1 scope is "primary statements and the numeric notes we can compute"; the issue scopes the balance sheet and income statement. | Defer numeric notes and the cash flow statement to increment D after the first filing; a change to the design doc's release-1 scope line, so **needs Villem** (one line: "release 1: primary statements; numeric notes and cash flow in release 2") |
| Q4 | **Arelle at run time.** The design doc puts an Arelle sidecar before download. It is Python, needs the taxonomy at run time (Q1) and adds a container to `aspire run`. | Validate in tests (EE20) for these increments; the product checks structure in-process. Add the sidecar only if RIK refuses files that pass our tests. A change to a design doc decision, so **needs Villem** |
| Q5 | **Which taxonomy version applies**, the one in force at upload or the one of the fiscal year? | At upload (`on`, default today): the portal validates against the taxonomy it runs. Verify with RIK's help desk in increment B; if wrong, switch the version choice to the fiscal year's last day (a one-line change in `AnnualReportVersions`) |
| Q6 | **Euros with cents or whole euros.** The portal's forms show whole euros; the taxonomy accepts decimals. Rounding leaves rounding differences between lines and totals. | Report cents (`decimals="2"`) so every total foots exactly. If the portal refuses or rounds badly, add rounding as an EE format option with a statutory rounding line, in an erratum |
| Q7 | **Entity identifier scheme, schema reference URL, required context dimensions, media type and file extension** of a file the portal accepts. | Read them from the package and a file downloaded from the portal (*tõmba fail*) in increment B, and record them in this spec as an erratum before the format is written |
| Q8 | **Name of the export.** The design doc's compliance table names `reporting.export-annual-xbrl`. Generating the file writes nothing, so it is a read here (`GET …/file`, `get_annual_report`), and the state change is `annual-report.record-filing`. | Keep the read; update the design doc's "Where it lands" cell to `get_annual_report` / `annual-report.record-filing` with this spec's approval (a wording change, `villem-approved`) |
| Q9 | **Should an agent be allowed to set the mapping?** | Yes (AR25): mapping is master data with version history and is checked at every read; recording a filing stays person-only |
| Q10 | **The 2990 default.** EE's year-end close credits 2990 *Aruandeaasta kasum*. Decision 7 maps 2990 to retained earnings, because before the year's own close it holds earlier years' undistributed results. | Keep. A company that transfers 2990 to 2900 by a journal after the owners' decision sees no difference in the report |

## Errata to other specs

- `docs/specs/slice-4/reporting.md` and `docs/system/components/Modules.Reporting.md`: Reporting gains the annual
  report (this spec), three slots, two records, one event stream and the scope `annual-report.file`
  (*Annual reports* / *Majandusaasta aruanded*, increment C).
- `docs/system/architecture.md`: the slot table and the decision rules list gain the three slots
  (`reporting.annual-report-line` as a decision rule).
- `docs/system/components/Localization.EE.md`: the `EE-ANNUAL` definition, the `ee-xbrl` format and their checks.
